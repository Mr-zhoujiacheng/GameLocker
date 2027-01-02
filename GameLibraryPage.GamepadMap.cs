using System.Runtime.CompilerServices;
using static GameLocker.Controls.GamepadMapVisuals;
using GameLocker.Controls;
using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace GameLocker;

public sealed partial class GameLibraryPage
{
    private enum LibraryMappingMode { Off, Session, Automatic }

    private sealed record MapRuleCardVisual(Border Card, Border TintOverlay);
    private static readonly ConditionalWeakTable<Control, MapRuleCardVisual> MapRuleActionOwners = new();

    private static readonly GamepadButtons[] CanonicalSourceOrder =
    [
        GamepadButtons.A, GamepadButtons.B, GamepadButtons.X, GamepadButtons.Y,
        GamepadButtons.LeftShoulder, GamepadButtons.RightShoulder,
        GamepadButtons.LeftTrigger, GamepadButtons.RightTrigger,
        GamepadButtons.BackLeft, GamepadButtons.BackRight, GamepadButtons.BackLeft2, GamepadButtons.BackRight2,
        GamepadButtons.LeftThumb, GamepadButtons.RightThumb,
        GamepadButtons.DPadUp, GamepadButtons.DPadDown, GamepadButtons.DPadLeft, GamepadButtons.DPadRight,
        GamepadButtons.View, GamepadButtons.Menu, GamepadButtons.Guide,
        GamepadButtons.RightStickUp, GamepadButtons.RightStickDown, GamepadButtons.RightStickLeft, GamepadButtons.RightStickRight
    ];

    private MapRuleCardVisual? _highlightedMapRuleCard;
    private bool _gamepadMapEditorOpen;
    private bool _gamepadMapRebuildQueued;
    private GamepadButtons _selectedMapSource = GamepadButtons.A;
    private Guid? _userExplicitlyChoseOffGameId;

    // 录制态字段（页面级生命周期受控，切卡/退页/失焦自动清理）
    private Action<GamepadButtons>? _captureMappingSource;
    private Action<GamepadButtons>? _previewMappingSource;
    private Action? _cancelMappingCapture;
    private GamepadButtons _pendingMappingSource;
    private GamepadButtons _calibratingMapBackButton;
    private bool _listeningForMappingKey;
    private bool _captureHooksAttached;
    private Window? _captureActivatedWindow;
    private long _captureStartedAtMs;
    private int _heldModifierFlags;
    private int _soloModifierVk;
    private int _soloModifierMods;
    private Action<bool>? _syncMapRunningVisual;
    private Action<string>? _updateKeyCapturePreview;
    private Action<int, int>? _commitCapturedKey;
    private Action<int, int>? _commitCalibratedBackKey;
    private Action? _takeoverStateChangedHandler;

    private static readonly object MappingPersistLock = new();
    private static Task _mappingPersistTail = Task.CompletedTask;

    internal bool IsCapturing => _cancelMappingCapture is not null || _calibratingMapBackButton != GamepadButtons.None;

    internal void CaptureButtons(GamepadButtons buttons)
    {
        if (_captureMappingSource is not null)
        {
            _pendingMappingSource |= buttons;
            _previewMappingSource?.Invoke(_pendingMappingSource);
        }
        else if (buttons.HasFlag(GamepadButtons.B))
        {
            _cancelMappingCapture?.Invoke();
        }
    }

    internal void NotifyAllReleased()
    {
        if (_pendingMappingSource != GamepadButtons.None && _captureMappingSource is { } commit)
        {
            var captured = _pendingMappingSource;
            _pendingMappingSource = GamepadButtons.None;
            commit(captured);
        }
    }

    private void DetachTakeoverStateChangedHandler()
    {
        if (_takeoverStateChangedHandler is { } handler)
        {
            HandheldBackTakeoverService.StateChanged -= handler;
            _takeoverStateChangedHandler = null;
        }
    }

    private void ResetGamepadMapViewState()
    {
        DetachTakeoverStateChangedHandler();
        StopGamepadMapCapture();
        SetHighlightedMapRuleCard(null);
        _syncMapRunningVisual = null;
        _gamepadMapEditorOpen = false;
        _gamepadMapRebuildQueued = false;
        _selectedMapSource = GamepadButtons.A;
    }

    private void SyncHighlightedMapRuleCardFor(Control? control)
    {
        if (control is not null && MapRuleActionOwners.TryGetValue(control, out var visual))
            SetHighlightedMapRuleCard(visual);
        else
            SetHighlightedMapRuleCard(null);
    }

    private void SetHighlightedMapRuleCard(MapRuleCardVisual? next)
    {
        if (ReferenceEquals(_highlightedMapRuleCard, next)) return;
        if (_highlightedMapRuleCard is { } prev)
        {
            prev.Card.BorderBrush = LauncherPageTheme.Border;
            prev.Card.BorderThickness = new Thickness(1);
            prev.TintOverlay.Opacity = 0;
        }
        _highlightedMapRuleCard = next;
        if (next is not null)
        {
            next.Card.BorderBrush = LauncherPageTheme.AccentBorder;
            next.Card.BorderThickness = new Thickness(1);
            next.TintOverlay.Opacity = 0.15;
        }
    }

    private static LibraryMappingMode GetLibraryMappingMode(GameLibraryEntry game) =>
        game.Profile.AutoApplyMappings ? LibraryMappingMode.Automatic
        : GameLibrarySessions.IsMappingEnabledForSession(game.Id) ? LibraryMappingMode.Session
        : LibraryMappingMode.Off;

    private static GamepadMapping[] GetValidGameMappings(GameLibraryEntry entry)
    {
        return entry.Profile.Mappings
            .Where(GamepadRemapService.CanSendToGame)
            .DistinctBy(m => m.Source)
            .OrderBy(m =>
            {
                var idx = Array.IndexOf(CanonicalSourceOrder, m.Source);
                return idx >= 0 ? idx : 100 + CountBits((uint)m.Source);
            })
            .ThenBy(m => (int)m.Source)
            .ToArray();
    }

    private static int CountBits(uint value)
    {
        var count = 0;
        while (value != 0)
        {
            value &= value - 1;
            count++;
        }
        return count;
    }

    private void OpenGamepadMapEditor(GamepadButtons? preselect = null)
    {
        if (_game is not { } game) return;
        StopGamepadMapCapture();
        if (preselect is { } btn && btn != GamepadButtons.None)
        {
            _selectedMapSource = btn;
        }
        else if (_selectedMapSource == GamepadButtons.None)
        {
            var existing = GetValidGameMappings(game);
            _selectedMapSource = existing.Length > 0 ? existing[0].Source : GamepadButtons.A;
        }
        _gamepadMapEditorOpen = true;
        ScheduleRebuildGamepadMapSectionOnly(focusContent: true);
    }

    private void CloseGamepadMapEditor(bool deferRebuild = false)
    {
        if (!_gamepadMapEditorOpen) return;
        StopGamepadMapCapture();
        _gamepadMapEditorOpen = false;
        if (deferRebuild)
            ScheduleRebuildGamepadMapSectionOnly(focusContent: true);
        else
            RebuildGamepadMapSectionOnly(focusContent: true);
    }

    /// <summary>从按钮 Click 等交互事件触发重绘时延后到下一 UI 帧再替换视觉树，避免 WinUI 正在结束按钮点击/ToolTip 状态时因控件被同步移除抛 0x80070490。</summary>
    private void ScheduleRebuildGamepadMapSectionOnly(bool focusContent = true)
    {
        if (_gamepadMapRebuildQueued) return;
        _gamepadMapRebuildQueued = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            _gamepadMapRebuildQueued = false;
            RebuildGamepadMapSectionOnly(focusContent);
        });
    }

    private void RebuildGamepadMapSectionOnly(bool focusContent = true)
    {
        _gamepadMapRebuildQueued = false;
        var mapIndex = FindDetailSectionIndex(GameLibraryCardIds.GamepadMap);
        if (_game is not { } game || mapIndex < 0) return;
        var section = _detailSections[mapIndex];
        if (!section.IsBuilt && _detailSection != mapIndex) return;
        DetachTakeoverStateChangedHandler();
        StopGamepadMapCapture();
        if (_detailSection == mapIndex)
        {
            RestoreDetailCursorVisual();
            _detailCursor = null;
            _detailCursorOnNavBar = false;
        }

        var body = new StackPanel
        {
            Spacing = 12,
            Padding = new Thickness(0, 0, 0, DetailNavigation.Height + 24)
        };
        section.PrimaryFocusTarget = BuildGamepadMapSection(body, game);
        section.IsBuilt = true;
        section.CachedNavRows = null;
        var currentTheme = SettingsService.Current.EffectiveTileTheme;
        GameThemeVisuals.ApplyPanelDetailsTo(body, currentTheme);
        GameThemeVisuals.ApplyTypography(body, currentTheme);
        section.View.Content = body;
        section.View.ChangeView(null, 0, null, disableAnimation: true);
        UpdateDetailBackHint();
        if (focusContent && _detailSection == mapIndex) FocusDetailContent();
    }

    private Control BuildGamepadMapSection(StackPanel body, GameLibraryEntry game)
    {
        SetHighlightedMapRuleCard(null);
        _syncMapRunningVisual = null;
        if (_gamepadMapEditorOpen)
        {
            var editorHost = CreateDetailContentStack(subView: true);
            var editorPrimary = BuildGamepadMapEditorView(editorHost, game);
            body.Children.Add(editorHost);
            return editorPrimary;
        }

        body.Children.Add(BuildCompactHeroStrip(game));
        var content = CreateDetailContentStack();
        var primary = BuildGamepadMapMainView(content, game);
        body.Children.Add(content);
        return primary;
    }

    // =========================================================================
    // 1. 映射卡片主视图：顶部操作栏 + 三态生效直切卡 + 暗色高对比手柄总览图 + 键帽规则列表
    // =========================================================================

    private Control BuildGamepadMapMainView(StackPanel host, GameLibraryEntry game)
    {
        var latest = _games.Find(g => g.Id == game.Id) ?? game;
        var mappings = GetValidGameMappings(latest);
        var theme = SettingsService.Current.EffectiveTileTheme;
        var btnRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 10));

        // 1) 顶部主操作栏：编辑/配置键位映射 + 清空按钮（有规则时显示）
        var topRow = new Grid { ColumnSpacing = 8 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var actionTitleText = new TextBlock
        {
            Text = mappings.Length > 0 ? "编辑键位映射" : "配置键位映射",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.OnAccent,
            VerticalAlignment = VerticalAlignment.Center
        };
        var actionSubText = new TextBlock
        {
            Text = mappings.Length > 0
                ? $"已配置 {mappings.Length} 条键鼠规则 · 点选图示或手柄录入"
                : "可视化手柄选键 · 支持组合键、长按保持与键鼠输出",
            FontSize = 10.5,
            Foreground = LauncherPageTheme.OnAccent,
            Opacity = 0.85,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var primaryBtn = new Button
        {
            Content = new StackPanel
            {
                Spacing = 2,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 7,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Children =
                        {
                            new FontIcon
                            {
                                Glyph = "\uE7FC",
                                FontSize = 14,
                                Foreground = LauncherPageTheme.OnAccent,
                                VerticalAlignment = VerticalAlignment.Center
                            },
                            actionTitleText
                        }
                    },
                    actionSubText
                }
            },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            MinHeight = 48,
            Padding = new Thickness(14, 7, 14, 7),
            CornerRadius = btnRadius,
            Background = LauncherPageTheme.Accent,
            Foreground = LauncherPageTheme.OnAccent,
            BorderBrush = LauncherPageTheme.Accent,
            BorderThickness = new Thickness(1)
        };
        AutomationProperties.SetName(primaryBtn, actionTitleText.Text);
        primaryBtn.Click += (_, _) =>
        {
            var cur = GetValidGameMappings(_games.Find(g => g.Id == game.Id) ?? game);
            var pick = cur.Length > 0 ? cur[0].Source : GamepadButtons.A;
            OpenGamepadMapEditor(pick);
        };
        topRow.Children.Add(primaryBtn);

        var clearBtn = new Button
        {
            MinWidth = 48,
            MinHeight = 48,
            Padding = new Thickness(12, 7, 12, 7),
            CornerRadius = btnRadius,
            Background = LauncherPageTheme.Card,
            Foreground = LauncherPageTheme.Danger,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Visibility = mappings.Length > 0 ? Visibility.Visible : Visibility.Collapsed,
            Content = new FontIcon { Glyph = "\uE74D", FontSize = 15, Foreground = LauncherPageTheme.Danger }
        };
        AutomationProperties.SetName(clearBtn, "清空全部映射");
        ToolTipService.SetToolTip(clearBtn, "清空本游戏的全部手柄映射规则");
        clearBtn.Click += async (_, _) =>
        {
            var curEntry = _games.Find(g => g.Id == game.Id) ?? game;
            var curCount = GetValidGameMappings(curEntry).Length;
            if (curCount > 0)
                await ConfirmClearAllMappingsAsync(curEntry, curCount);
        };
        Grid.SetColumn(clearBtn, 1);
        topRow.Children.Add(clearBtn);

        host.Children.Add(topRow);

        // 2) 三态生效方式控制卡（一键切换 关闭 / 本次启用 / 前台自动，无需进弹窗）
        host.Children.Add(BuildGamepadMapModeCard(latest, mappings));

        // 3) 暗色高对比手柄总览图（鼠标/触屏点任意按键直达改键；手柄方向键直接跨过不卡焦点）
        var (overviewStage, refreshOverview) = BuildGamepadMapOverviewStage(latest, mappings);
        host.Children.Add(overviewStage);

        // 4) 已配置映射规则区
        var badgeRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 6));
        var countPillText = new TextBlock
        {
            Text = $"{mappings.Length} 条",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = mappings.Length > 0 ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk
        };
        var countPill = new Border
        {
            Padding = new Thickness(7, 1.5, 7, 1.5),
            CornerRadius = badgeRadius,
            Background = mappings.Length > 0 ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface,
            BorderBrush = mappings.Length > 0 ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = countPillText
        };

        var rulesHeader = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 2, 0, 0) };
        rulesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rulesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rulesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rulesHeader.Children.Add(CreateSectionHeader("映射规则", "\uE8AB"));
        Grid.SetColumn(countPill, 1);
        rulesHeader.Children.Add(countPill);

        var tipLabel = new TextBlock
        {
            Text = "支持长按保持与组合键优先",
            FontSize = 10.5,
            Foreground = LauncherPageTheme.MutedInk,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = mappings.Length > 0 ? Visibility.Visible : Visibility.Collapsed
        };
        Grid.SetColumn(tipLabel, 2);
        rulesHeader.Children.Add(tipLabel);
        host.Children.Add(rulesHeader);

        var guide = new StackPanel { Spacing = 6 };
        guide.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            Children =
            {
                new FontIcon { Glyph = "\uE765", FontSize = 14, Foreground = LauncherPageTheme.Accent, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = "按游戏定制手柄键鼠输出", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Ink }
            }
        });
        guide.Children.Add(new TextBlock
        {
            Text = "点按上方手柄示意图中的任意按键，或点击「配置键位映射」，即可将该游戏的单个按键、双键组合（如 LB+A）或右摇杆方向绑定为键盘按键（如 Shift 冲刺、F5 快存）或鼠标点击/滚轮。切出游戏或呼出卡包时会自动停止注入，避免误触。",
            FontSize = 12,
            LineHeight = 19,
            Foreground = LauncherPageTheme.MutedInk,
            TextWrapping = TextWrapping.Wrap
        });
        var emptyGuideCard = CreateDetailCard(guide);
        emptyGuideCard.Visibility = mappings.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        host.Children.Add(emptyGuideCard);

        var rulesStack = new StackPanel
        {
            Spacing = 8,
            Visibility = mappings.Length > 0 ? Visibility.Visible : Visibility.Collapsed
        };
        var ruleRows = new List<(Border Card, Button EditBtn, Button DeleteBtn)>(mappings.Length);

        void OnRuleDeletedInPlace(Border card, GamepadButtons deletedSource)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
            {
                if (_game?.Id != game.Id || _gamepadMapEditorOpen || !rulesStack.IsLoaded) return;
                var idx = ruleRows.FindIndex(r => ReferenceEquals(r.Card, card));
                if (idx < 0) return;

                var mapIndex = FindDetailSectionIndex(GameLibraryCardIds.GamepadMap);
                var hadFocusInDeletedCard = mapIndex >= 0
                    && _detailSection == mapIndex
                    && (ReferenceEquals(_detailCursor, ruleRows[idx].DeleteBtn)
                        || ReferenceEquals(_detailCursor, ruleRows[idx].EditBtn));

                Button? nextFocusBtn = null;
                if (ruleRows.Count > 1)
                {
                    var neighbor = idx + 1 < ruleRows.Count ? ruleRows[idx + 1] : ruleRows[idx - 1];
                    nextFocusBtn = neighbor.DeleteBtn.IsEnabled ? neighbor.DeleteBtn : neighbor.EditBtn;
                }

                SetHighlightedMapRuleCard(null);
                ruleRows.RemoveAt(idx);
                rulesStack.Children.Remove(card);

                var currentEntry = _games.Find(g => g.Id == game.Id) ?? game;
                var remaining = GetValidGameMappings(currentEntry);
                var hasAny = remaining.Length > 0;

                actionTitleText.Text = hasAny ? "编辑键位映射" : "配置键位映射";
                actionSubText.Text = hasAny
                    ? $"已配置 {remaining.Length} 条键鼠规则 · 点选图示或手柄录入"
                    : "可视化手柄选键 · 支持组合键、长按保持与键鼠输出";
                AutomationProperties.SetName(primaryBtn, actionTitleText.Text);
                clearBtn.Visibility = hasAny ? Visibility.Visible : Visibility.Collapsed;

                countPillText.Text = $"{remaining.Length} 条";
                countPillText.Foreground = hasAny ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
                countPill.Background = hasAny ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
                countPill.BorderBrush = hasAny ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
                tipLabel.Visibility = hasAny ? Visibility.Visible : Visibility.Collapsed;

                emptyGuideCard.Visibility = hasAny ? Visibility.Collapsed : Visibility.Visible;
                rulesStack.Visibility = hasAny ? Visibility.Visible : Visibility.Collapsed;

                refreshOverview(remaining);
                _syncMapRunningVisual?.Invoke(_heroGameRunning);

                if (mapIndex >= 0)
                {
                    _detailSections[mapIndex].CachedNavRows = null;
                    if (_detailSection == mapIndex && (hadFocusInDeletedCard || _detailCursor is null))
                    {
                        SetDetailCursor(nextFocusBtn ?? primaryBtn, scrollIntoView: false);
                        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                        {
                            if (_game?.Id == game.Id && !_gamepadMapEditorOpen && !IsDetailTransitionActive)
                                _detailGlow?.Refresh();
                        });
                    }
                }
            });
        }

        foreach (var mapping in mappings)
        {
            var (card, editBtn, deleteBtn) = BuildMappingRuleCard(latest, mapping, OnRuleDeletedInPlace);
            ruleRows.Add((card, editBtn, deleteBtn));
            rulesStack.Children.Add(card);
        }
        host.Children.Add(rulesStack);

        return primaryBtn;
    }

    private Border BuildGamepadMapModeCard(GameLibraryEntry game, GamepadMapping[] mappings)
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        var light = LauncherAppearance.UsesLightPages(theme);
        var chipRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 8));
        var badgeRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 5));

        var stack = new StackPanel { Spacing = 10 };

        // 顶行：状态圆点 + 标题 + 实时生效徽标
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var stateDot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                CreateSectionHeader("生效方式", "\uE7E8"),
                stateDot
            }
        };
        header.Children.Add(titleRow);

        var badgeText = new TextBlock { FontSize = 10.5, FontWeight = FontWeights.SemiBold };
        var badgeBorder = new Border
        {
            CornerRadius = badgeRadius,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(7, 2, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = badgeText
        };
        Grid.SetColumn(badgeBorder, 1);
        header.Children.Add(badgeBorder);
        stack.Children.Add(header);

        // 三态分段按钮行
        var modeGrid = new Grid { ColumnSpacing = 6 };
        modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var modeSpecs = new (LibraryMappingMode Mode, string Label, string Sub, string Glyph, string Tip)[]
        {
            (LibraryMappingMode.Off, "关闭", "暂停注入", "\uE711", "停用该游戏的手柄键鼠映射，保留已配置的规则"),
            (LibraryMappingMode.Session, "本次启用", "退出后关", "\uE823", "仅在本次运行 GameLocker 期间对该游戏启用，退出软件后自动关闭"),
            (LibraryMappingMode.Automatic, "前台自动", "进游戏生效", "\uE73E", "检测到该游戏处于前台时自动启用映射，切到其它软件自动暂停")
        };

        var modeButtons = new (LibraryMappingMode Mode, Button Button, FontIcon Icon, TextBlock Title, TextBlock Sub)[modeSpecs.Length];
        var noticeHost = new StackPanel { Visibility = Visibility.Collapsed };

        void SyncModeVisuals(LibraryMappingMode currentMode, GamepadMapping[] currentMappings)
        {
            var hasRules = currentMappings.Length > 0;
            var activeAndReady = currentMode != LibraryMappingMode.Off && hasRules;

            if (!hasRules && currentMode != LibraryMappingMode.Off)
            {
                var warnBrush = LauncherPageTheme.ReadableStatus(LauncherPageTheme.Warning);
                stateDot.Fill = warnBrush;
                badgeText.Text = currentMode == LibraryMappingMode.Automatic ? "自动 · 待配规则" : "本次 · 待配规则";
                badgeText.Foreground = warnBrush;
                badgeBorder.Background = new SolidColorBrush(Color.FromArgb(light ? (byte)0x1E : (byte)0x28, 0xFF, 0xB3, 0x47));
                badgeBorder.BorderBrush = warnBrush;
            }
            else if (activeAndReady)
            {
                var green = LauncherPageTheme.Success.Color;
                stateDot.Fill = _heroGameRunning ? LauncherPageTheme.Success : LauncherPageTheme.Accent;
                badgeText.Text = _heroGameRunning
                    ? "游戏运行生效中"
                    : (currentMode == LibraryMappingMode.Automatic ? "前台自动待命" : "本次运行已启用");
                badgeText.Foreground = _heroGameRunning ? LauncherPageTheme.Success : LauncherPageTheme.Accent;
                badgeBorder.Background = _heroGameRunning
                    ? new SolidColorBrush(Color.FromArgb(light ? (byte)0x20 : (byte)0x2A, green.R, green.G, green.B))
                    : LauncherPageTheme.AccentTint;
                badgeBorder.BorderBrush = _heroGameRunning
                    ? new SolidColorBrush(Color.FromArgb(0x88, green.R, green.G, green.B))
                    : LauncherPageTheme.AccentBorder;
            }
            else
            {
                stateDot.Fill = LauncherPageTheme.MutedInk;
                badgeText.Text = hasRules ? "已停用" : "未配置";
                badgeText.Foreground = LauncherPageTheme.MutedInk;
                badgeBorder.Background = LauncherPageTheme.Surface;
                badgeBorder.BorderBrush = LauncherPageTheme.Border;
            }

            foreach (var entry in modeButtons)
            {
                var selected = entry.Mode == currentMode;
                var restBorder = selected ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
                var restThickness = selected ? new Thickness(1, 1, 1, 2) : new Thickness(1);
                entry.Button.Background = selected ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
                entry.Button.BorderThickness = restThickness;
                RestControlBorders.Remove(entry.Button);
                RestControlBorders.Add(entry.Button, new RestBorder(restBorder, restThickness));
                entry.Button.BorderBrush = ReferenceEquals(_detailCursor, entry.Button) ? LauncherPageTheme.Accent : restBorder;

                entry.Icon.Foreground = selected ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
                entry.Title.Foreground = selected ? LauncherPageTheme.Ink : LauncherPageTheme.MutedInk;
                entry.Title.FontWeight = selected ? FontWeights.Bold : FontWeights.SemiBold;
                entry.Sub.Foreground = selected ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
                entry.Sub.Opacity = selected ? 0.95 : 0.78;
                AutomationProperties.SetItemStatus(entry.Button, selected ? "当前已选" : "");
            }

            noticeHost.Children.Clear();
            if (FindConflictingSummonHint(currentMappings) is { } conflictHint)
            {
                noticeHost.Children.Add(BuildInlineNoticeStrip("\uE7BA", conflictHint, warning: true));
                noticeHost.Visibility = Visibility.Visible;
            }
            else if (currentMappings.Any(m => m.TargetKind == MappingTargetKind.Mouse))
            {
                noticeHost.Children.Add(BuildInlineNoticeStrip("\uE962", "含鼠标输出规则：触发时鼠标指针需位于游戏窗口内", warning: false));
                noticeHost.Visibility = Visibility.Visible;
            }
            else
            {
                noticeHost.Visibility = Visibility.Collapsed;
            }
        }

        for (var i = 0; i < modeSpecs.Length; i++)
        {
            var spec = modeSpecs[i];
            var icon = new FontIcon { Glyph = spec.Glyph, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            var label = new TextBlock { Text = spec.Label, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            var sub = new TextBlock
            {
                Text = spec.Sub,
                FontSize = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var btn = new Button
            {
                Content = new StackPanel
                {
                    Spacing = 2,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 5,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Children = { icon, label }
                        },
                        sub
                    }
                },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                MinHeight = 46,
                Padding = new Thickness(6, 5, 6, 5),
                CornerRadius = chipRadius
            };
            AutomationProperties.SetName(btn, $"生效方式：{spec.Label}");
            ToolTipService.SetToolTip(btn, spec.Tip);

            var targetMode = spec.Mode;
            btn.Click += (_, _) =>
            {
                var currentEntry = _games.Find(g => g.Id == game.Id) ?? game;
                if (GetLibraryMappingMode(currentEntry) == targetMode) return;
                if (targetMode == LibraryMappingMode.Off)
                    _userExplicitlyChoseOffGameId = currentEntry.Id;
                else if (_userExplicitlyChoseOffGameId == currentEntry.Id)
                    _userExplicitlyChoseOffGameId = null;

                if (SaveLibraryMappingState(currentEntry, currentEntry.Profile.Mappings, targetMode) is { } savedEntry)
                {
                    SyncModeVisuals(targetMode, GetValidGameMappings(savedEntry));
                    if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
                }
            };

            modeButtons[i] = (spec.Mode, btn, icon, label, sub);
            Grid.SetColumn(btn, i);
            modeGrid.Children.Add(btn);
        }

        SyncModeVisuals(GetLibraryMappingMode(game), mappings);
        _syncMapRunningVisual = _ =>
        {
            var latestEntry = _games.Find(g => g.Id == game.Id) ?? game;
            SyncModeVisuals(GetLibraryMappingMode(latestEntry), GetValidGameMappings(latestEntry));
        };
        stack.Children.Add(modeGrid);
        stack.Children.Add(noticeHost);

        return CreateDetailCard(stack);
    }

    private static string? FindConflictingSummonHint(GamepadMapping[] mappings)
    {
        if (mappings.Length == 0) return null;
        var s = SettingsService.Current;
        foreach (var m in mappings)
        {
            if (s.GameLibraryEnabled && App.Main?.ClawButtonStatus != MsiClawButton.State.Listening && s.GameLibrarySummonCombo != GamepadButtons.None && m.Source == s.GameLibrarySummonCombo)
                return $"「{GamepadService.Describe(m.Source)}」与卡包呼出键相同，长按 1 秒会呼出游戏卡包";
            if (s.SummonCombo != GamepadButtons.None && m.Source == s.SummonCombo)
                return $"「{GamepadService.Describe(m.Source)}」与启动器呼出键相同，长按 1 秒会呼出主窗口";
            if (s.SystemEnabled && s.DockSummonCombo != GamepadButtons.None && m.Source == s.DockSummonCombo)
                return $"「{GamepadService.Describe(m.Source)}」与底栏呼出键相同，长按 1 秒会呼出底栏";
        }
        return null;
    }

    private static Border BuildInlineNoticeStrip(string glyph, string message, bool warning)
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        var radius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 7));
        var fg = warning ? LauncherPageTheme.Warning : LauncherPageTheme.MutedInk;
        var bg = warning
            ? new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xB3, 0x47))
            : LauncherPageTheme.Surface;
        var border = warning
            ? new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xB3, 0x47))
            : LauncherPageTheme.Border;

        var row = new Grid { ColumnSpacing = 7 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 11.5, Foreground = fg, VerticalAlignment = VerticalAlignment.Center });
        var tb = new TextBlock
        {
            Text = message,
            FontSize = 11,
            Foreground = fg,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(tb, 1);
        row.Children.Add(tb);

        return new Border
        {
            CornerRadius = radius,
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 6, 9, 6),
            Child = row
        };
    }

    /// <summary>主卡片上的高对比手柄键位总览台：鼠标/触屏点选任意按键直达该键编辑器，手柄方向键不陷进 17 个热区。</summary>
    private (Border Stage, Action<GamepadMapping[]> Refresh) BuildGamepadMapOverviewStage(GameLibraryEntry game, GamepadMapping[] mappings)
    {
        var bySource = mappings.ToDictionary(m => m.Source);
        GamepadMapping? Find(GamepadButtons source) => bySource.GetValueOrDefault(source);

        var canvas = new Canvas();
        var diagram = new GamepadMapDiagram(canvas, forceDarkStageInk: true);
        diagram.Update(Find, GamepadButtons.None);
        diagram.SourceSelected += btn => OpenGamepadMapEditor(btn);

        var view = new Viewbox
        {
            Child = canvas,
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 720
        };

        var stageStack = new StackPanel { Spacing = 8 };

        var stageHeader = new Grid { ColumnSpacing = 8 };
        stageHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        stageHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var stageTitleRow = new Grid { ColumnSpacing = 6, VerticalAlignment = VerticalAlignment.Center };
        stageTitleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        stageTitleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        stageTitleRow.Children.Add(new FontIcon
        {
            Glyph = "\uE7FC",
            FontSize = 12,
            Foreground = LauncherPageTheme.Accent,
            VerticalAlignment = VerticalAlignment.Center
        });
        var stageTitleText = new TextBlock
        {
            Text = $"手柄键位总览 · {diagram.BrandDisplayName}",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromArgb(0xF0, 0xF1, 0xF5, 0xFB)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(stageTitleText, 1);
        stageTitleRow.Children.Add(stageTitleText);
        stageHeader.Children.Add(stageTitleRow);
        var stageTip = new TextBlock
        {
            Text = "点按按键或背键可直接改键",
            FontSize = 10.5,
            Foreground = new SolidColorBrush(Color.FromArgb(0xB2, 0xC6, 0xD4, 0xE8)),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(stageTip, 1);
        stageHeader.Children.Add(stageTip);
        stageStack.Children.Add(stageHeader);
        stageStack.Children.Add(view);

        // 组合键与右摇杆方向不在 17 个实体单键热区上，底部以胶囊条直观补齐展示
        var extraWrap = new GameLibraryWrapPanel { Margin = new Thickness(0, 2, 0, 0), Visibility = Visibility.Collapsed };
        void RebuildExtraChips(GamepadMapping[] currentMappings)
        {
            extraWrap.Children.Clear();
            var extraMappings = currentMappings.Where(m => !diagram.Zones.Any(z => z.Button == m.Source)).ToArray();
            foreach (var extra in extraMappings)
            {
                var chip = new Button
                {
                    Padding = new Thickness(8, 3.5, 8, 3.5),
                    Margin = new Thickness(0, 0, 6, 6),
                    MinHeight = 0,
                    MinWidth = 0,
                    CornerRadius = new CornerRadius(6),
                    Background = new SolidColorBrush(Color.FromArgb(0x36, 0x2E, 0x6B, 0xE6)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x88, 0x8F, 0xC2, 0xFF)),
                    BorderThickness = new Thickness(1),
                    Content = new TextBlock
                    {
                        Text = $"{GamepadService.Describe(extra.Source)} → {GamepadMapDiagram.TargetTextOf(extra)}",
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(Microsoft.UI.Colors.White)
                    }
                };
                var src = extra.Source;
                chip.Click += (_, _) => OpenGamepadMapEditor(src);
                extraWrap.Children.Add(chip);
            }
            extraWrap.Visibility = extraMappings.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        RebuildExtraChips(mappings);
        stageStack.Children.Add(extraWrap);

        var darkStage = CreateDarkDiagramStageBorder(stageStack);
        darkStage.Tag = "SkipDetailGamepadNav";
        var overviewArrangeQueued = false;
        var overviewPendingWidth = 0.0;
        var overviewLastArrangedWidth = 0.0;
        void QueueOverviewArrange(double rawWidth)
        {
            if (rawWidth <= 28) return;
            overviewPendingWidth = rawWidth - 20;
            if (Math.Abs(overviewPendingWidth - overviewLastArrangedWidth) < 1) return;
            if (overviewArrangeQueued) return;
            overviewArrangeQueued = true;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
            {
                overviewArrangeQueued = false;
                if (!darkStage.IsLoaded || overviewPendingWidth <= 0) return;
                overviewLastArrangedWidth = overviewPendingWidth;
                diagram.Arrange(overviewPendingWidth, Find);
            });
        }
        darkStage.Loaded += (_, _) => QueueOverviewArrange(darkStage.ActualWidth);
        darkStage.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width > 28 && Math.Abs(e.NewSize.Width - e.PreviousSize.Width) >= 1)
                QueueOverviewArrange(e.NewSize.Width);
        };

        void RefreshOverview(GamepadMapping[] updatedMappings)
        {
            bySource = updatedMappings.ToDictionary(m => m.Source);
            diagram.Update(Find, GamepadButtons.None);
            RebuildExtraChips(updatedMappings);
            var arrangeWidth = darkStage.ActualWidth > 28 ? darkStage.ActualWidth - 20 : overviewLastArrangedWidth;
            if (arrangeWidth > 0)
            {
                overviewLastArrangedWidth = arrangeWidth;
                diagram.Arrange(arrangeWidth, Find);
            }
        }

        return (darkStage, RefreshOverview);
    }

    private (Border Card, Button EditBtn, Button DeleteBtn) BuildMappingRuleCard(
        GameLibraryEntry game,
        GamepadMapping mapping,
        Action<Border, GamepadButtons> onDeleted)
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        var cardRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 10));
        var btnRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 8));

        var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(12, 9, 12, 9) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 左侧：[手柄源键帽组] → [目标键鼠键帽]
        var bindingFlow = new GameLibraryWrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var sourceChipGroup = BuildGamepadSourceChips(mapping.Source);
        sourceChipGroup.Margin = new Thickness(0, 2, 7, 2);
        bindingFlow.Children.Add(sourceChipGroup);

        bindingFlow.Children.Add(new FontIcon
        {
            Glyph = "\uE72A",
            FontSize = 10.5,
            Foreground = LauncherPageTheme.MutedInk,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 2, 7, 2)
        });

        var targetBadge = BuildTargetOutputBadge(mapping);
        targetBadge.Margin = new Thickness(0, 2, 0, 2);
        bindingFlow.Children.Add(targetBadge);
        grid.Children.Add(bindingFlow);

        // 右侧：改键 + 删除
        var editBtn = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = "\uE70F", FontSize = 11.5, Foreground = LauncherPageTheme.Accent },
                    new TextBlock { Text = "改键", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Ink }
                }
            },
            MinHeight = 32,
            Padding = new Thickness(9, 4, 9, 4),
            CornerRadius = btnRadius,
            Background = LauncherPageTheme.AccentTint,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1, 1, 1, 2),
            VerticalAlignment = VerticalAlignment.Center
        };
        var sourceLabel = GamepadService.Describe(mapping.Source);
        var targetLabel = GamepadMapDiagram.TargetTextOf(mapping);
        AutomationProperties.SetName(editBtn, $"改键 {sourceLabel} → {targetLabel}");
        editBtn.Click += (_, _) => OpenGamepadMapEditor(mapping.Source);

        var deleteBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE74D", FontSize = 12.5, Foreground = LauncherPageTheme.Danger },
            MinWidth = 34,
            MinHeight = 32,
            Padding = new Thickness(7, 4, 7, 4),
            CornerRadius = btnRadius,
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(deleteBtn, $"删除 {sourceLabel} 映射");
        ToolTipService.SetToolTip(deleteBtn, $"删除 {sourceLabel} → {targetLabel}");

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { editBtn, deleteBtn }
        };
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        var tintOverlay = new Border
        {
            CornerRadius = cardRadius,
            Background = LauncherPageTheme.AccentTint,
            Opacity = 0,
            IsHitTestVisible = false
        };
        var root = new Grid();
        root.Children.Add(tintOverlay);
        root.Children.Add(grid);

        var card = new Border
        {
            CornerRadius = cardRadius,
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Child = root
        };

        deleteBtn.Click += (_, _) =>
        {
            var latest = _games.Find(g => g.Id == game.Id) ?? game;
            var nextRules = latest.Profile.Mappings.Where(m => m.Source != mapping.Source).ToArray();
            if (SaveLibraryMappingState(latest, nextRules, GetLibraryMappingMode(latest)) is not null)
            {
                deleteBtn.IsEnabled = false;
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
                onDeleted(card, mapping.Source);
            }
        };

        var visual = new MapRuleCardVisual(card, tintOverlay);
        MapRuleActionOwners.Add(editBtn, visual);
        MapRuleActionOwners.Add(deleteBtn, visual);

        void BindHoverAndFocus(Button btn)
        {
            btn.GotFocus += (_, _) => SetHighlightedMapRuleCard(visual);
            btn.LostFocus += (_, _) => SyncHighlightedMapRuleCardFor(_detailCursor);
            btn.PointerEntered += (_, _) => SetHighlightedMapRuleCard(visual);
            btn.PointerExited += (_, _) => SyncHighlightedMapRuleCardFor(_detailCursor);
        }
        BindHoverAndFocus(editBtn);
        BindHoverAndFocus(deleteBtn);

        return (card, editBtn, deleteBtn);
    }

    private async Task ConfirmClearAllMappingsAsync(GameLibraryEntry game, int count)
    {
        if (await ShowConfirmDialogAsync(
                "清空手柄映射",
                $"确定清空「{game.DisplayName}」已配置的全部 {count} 条手柄键鼠映射规则？",
                "清空",
                subtitle: "清空后将恢复游戏默认手柄输入",
                glyph: "\uE74D",
                tone: DialogTone.Danger,
                badgeText: $"共 {count} 条映射规则") != ContentDialogResult.Primary) return;

        if (_game?.Id != game.Id) return;

        var latest = _games.Find(g => g.Id == game.Id) ?? game;
        if (SaveLibraryMappingState(latest, [], GetLibraryMappingMode(latest)) is not null)
        {
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
            RebuildGamepadMapSectionOnly(focusContent: true);
        }
    }

    // =========================================================================
    // 2. 内联可视化键位编辑器（免弹窗全高展示 · 改动即时落盘 · 支持单修饰键与屏幕键盘真实键位捕获）
    // =========================================================================

    private Control BuildGamepadMapEditorView(StackPanel host, GameLibraryEntry game)
    {
        var latest = _games.Find(g => g.Id == game.Id) ?? game;
        var theme = SettingsService.Current.EffectiveTileTheme;
        var btnRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 8));
        var chipRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 7));

        var draft = latest.Profile.Mappings
            .Where(GamepadRemapService.CanSendToGame)
            .DistinctBy(m => m.Source)
            .ToDictionary(m => m.Source, m => m.Clone());

        if (_selectedMapSource == GamepadButtons.None)
            _selectedMapSource = draft.Count > 0 ? draft.Keys.First() : GamepadButtons.A;

        var suppressExtraCombo = false;
        var editorArrangeQueued = false;
        var editorPendingWidth = 0.0;
        var editorLastArrangedWidth = 0.0;

        // 1) 顶部标题与完成按钮卡
        var topHeaderGrid = new Grid { ColumnSpacing = 10 };
        topHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topHeaderGrid.Children.Add(CreateCardIconHeader("可视化键位编辑", "改动自动保存 · 按 B 返回映射概览", "\uE7FC"));

        var doneTopBtn = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new FontIcon { Glyph = "\uE73E", FontSize = 12, Foreground = LauncherPageTheme.OnAccent },
                    new TextBlock { Text = "完成", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.OnAccent }
                }
            },
            MinHeight = 36,
            Padding = new Thickness(12, 5, 12, 5),
            CornerRadius = btnRadius,
            Background = LauncherPageTheme.Accent,
            BorderBrush = LauncherPageTheme.Accent,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(doneTopBtn, "完成映射编辑");
        doneTopBtn.Click += (_, _) => CloseGamepadMapEditor(deferRebuild: true);
        Grid.SetColumn(doneTopBtn, 1);
        topHeaderGrid.Children.Add(doneTopBtn);
        host.Children.Add(CreateDetailCard(topHeaderGrid));

        // 2) 源按键选择区：手柄录入按钮 + 摇杆/组合键下拉框 + 可点击手柄图
        var pickSourceIcon = new FontIcon { Glyph = "\uE7FC", FontSize = 13, Foreground = LauncherPageTheme.Accent, VerticalAlignment = VerticalAlignment.Center };
        var pickSourceLabel = new TextBlock
        {
            Text = "按手柄选键",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var pickSourceBtn = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { pickSourceIcon, pickSourceLabel }
            },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinHeight = 38,
            Padding = new Thickness(10, 6, 10, 6),
            CornerRadius = btnRadius,
            Background = LauncherPageTheme.AccentTint,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1, 1, 1, 2)
        };
        AutomationProperties.SetName(pickSourceBtn, "按手柄录入源按键");

        var extraCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinHeight = 38,
            PlaceholderText = "摇杆方向 / 组合键"
        };
        AutomationProperties.SetName(extraCombo, "选择摇杆方向或组合键");
        AttachComboCloseGuard(extraCombo);

        var sourceToolbar = new Grid { ColumnSpacing = 8 };
        sourceToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sourceToolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
        sourceToolbar.Children.Add(pickSourceBtn);
        Grid.SetColumn(extraCombo, 1);
        sourceToolbar.Children.Add(extraCombo);

        var canvas = new Canvas();
        var diagram = new GamepadMapDiagram(canvas, forceDarkStageInk: true);
        var diagramView = new Viewbox
        {
            Child = canvas,
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 720
        };
        var sourceHintText = new TextBlock
        {
            Text = "点按手柄图上的按键或背键，或点击「按手柄选键」按下单键 / 组合键。",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromArgb(0xC6, 0xD2, 0xDE, 0xF0)),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        var darkDiagramStage = CreateDarkDiagramStageBorder(new StackPanel
        {
            Spacing = 8,
            Children = { diagramView, sourceHintText }
        });

        // 直接平铺工具栏 + 全宽手柄舞台，取消外层双套 CreateDetailCard，编辑图与概览图保持同样宽大
        host.Children.Add(sourceToolbar);
        host.Children.Add(darkDiagramStage);

        // 3) 当前选中按键的输出绑定卡
        var bindingChipsHost = new GameLibraryWrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var removeRuleBtn = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children =
                {
                    new FontIcon { Glyph = "\uE74D", FontSize = 12, Foreground = LauncherPageTheme.Danger },
                    new TextBlock { Text = "清除该键", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Danger }
                }
            },
            MinHeight = 32,
            Padding = new Thickness(9, 4, 9, 4),
            CornerRadius = chipRadius,
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(removeRuleBtn, "删除当前手柄键映射");

        var bindingHeader = new Grid { ColumnSpacing = 8 };
        bindingHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bindingHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bindingHeader.Children.Add(bindingChipsHost);
        Grid.SetColumn(removeRuleBtn, 1);
        bindingHeader.Children.Add(removeRuleBtn);

        var backCalibText = new TextBlock
        {
            FontSize = 11.5,
            Foreground = LauncherPageTheme.MutedInk,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        var backCalibBtnLabel = new TextBlock
        {
            Text = "校准物理背键",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink
        };
        var backCalibBtn = new Button
        {
            Content = backCalibBtnLabel,
            MinHeight = 32,
            Padding = new Thickness(10, 4, 10, 4),
            CornerRadius = chipRadius,
            Background = LauncherPageTheme.AccentTint,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1, 1, 1, 2)
        };
        var backCalibClearBtn = new Button
        {
            Content = new TextBlock { Text = "清除校准", FontSize = 12, Foreground = LauncherPageTheme.MutedInk },
            MinHeight = 32,
            Padding = new Thickness(9, 4, 9, 4),
            CornerRadius = chipRadius,
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1)
        };
        var backCalibBanner = new Border
        {
            CornerRadius = chipRadius,
            Padding = new Thickness(10, 8, 10, 8),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    backCalibText,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        Children = { backCalibBtn, backCalibClearBtn }
                    }
                }
            }
        };

        var captureStatusBanner = new Border
        {
            CornerRadius = chipRadius,
            Padding = new Thickness(10, 7, 10, 7),
            Background = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xB3, 0x47)),
            BorderBrush = LauncherPageTheme.Warning,
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed
        };
        var captureStatusText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Warning,
            TextWrapping = TextWrapping.Wrap
        };
        captureStatusBanner.Child = captureStatusText;

        // 键盘录入 + 屏幕键盘按钮行
        var captureKeyIcon = new FontIcon { Glyph = "\uE765", FontSize = 13, Foreground = LauncherPageTheme.OnAccent, VerticalAlignment = VerticalAlignment.Center };
        var captureKeyLabel = new TextBlock
        {
            Text = "录入键盘按键",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.OnAccent,
            VerticalAlignment = VerticalAlignment.Center
        };
        var captureKeyBtn = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { captureKeyIcon, captureKeyLabel }
            },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinHeight = 38,
            Padding = new Thickness(12, 6, 12, 6),
            CornerRadius = btnRadius,
            Background = LauncherPageTheme.Accent,
            BorderBrush = LauncherPageTheme.Accent,
            BorderThickness = new Thickness(1)
        };
        AutomationProperties.SetName(captureKeyBtn, "录入键盘按键");

        var oskBtn = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = "\uE75B", FontSize = 13, Foreground = LauncherPageTheme.Accent, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "屏幕键盘", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Ink, VerticalAlignment = VerticalAlignment.Center }
                }
            },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinHeight = 38,
            Padding = new Thickness(12, 6, 12, 6),
            CornerRadius = btnRadius,
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1)
        };
        AutomationProperties.SetName(oskBtn, "打开屏幕键盘选键");
        ToolTipService.SetToolTip(oskBtn, "打开全键位屏幕键盘点选目标按键（掌机无物理键盘时使用）");

        var keyActionRow = new Grid { ColumnSpacing = 8 };
        keyActionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        keyActionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        keyActionRow.Children.Add(captureKeyBtn);
        Grid.SetColumn(oskBtn, 1);
        keyActionRow.Children.Add(oskBtn);

        // 掌机常用游戏键 4×3 快捷直绑栅格
        var quickKeysGrid = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        for (var c = 0; c < 4; c++)
            quickKeysGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var quickKeyRowCount = (QuickGameKeys.Length + 3) / 4;
        for (var r = 0; r < quickKeyRowCount; r++)
            quickKeysGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var quickKeyChips = new (int Vk, int Mods, Button Button, TextBlock Text)[QuickGameKeys.Length];
        var quickMouseChips = new (int Code, Button Button, TextBlock Text)[QuickMouseButtons.Length];
        for (var i = 0; i < QuickGameKeys.Length; i++)
        {
            var qk = QuickGameKeys[i];
            var tb = new TextBlock
            {
                Text = qk.ShortLabel,
                FontSize = 11.5,
                FontFamily = GameThemeVisuals.HintFont(theme),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var chip = new Button
            {
                Content = tb,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                MinHeight = 32,
                Padding = new Thickness(4, 3, 4, 3),
                CornerRadius = chipRadius
            };
            AutomationProperties.SetName(chip, $"绑定输出：{qk.ShortLabel}");
            ToolTipService.SetToolTip(chip, qk.Tip);
            var vk = qk.Vk;
            var mods = qk.Mods;
            chip.Click += (_, _) => ApplyTargetBinding(new GamepadMapping
            {
                Source = _selectedMapSource,
                TargetKind = MappingTargetKind.Key,
                TargetKey = vk,
                TargetMods = mods
            });
            Grid.SetRow(chip, i / 4);
            Grid.SetColumn(chip, i % 4);
            quickKeysGrid.Children.Add(chip);
            quickKeyChips[i] = (vk, mods, chip, tb);
        }

        // 鼠标输出 4 列快捷直绑栅格
        var mouseHeader = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 2, 0, 0) };
        mouseHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mouseHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        mouseHeader.Children.Add(new TextBlock
        {
            Text = "鼠标输出",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.MutedInk,
            VerticalAlignment = VerticalAlignment.Center
        });
        var mouseTipText = new TextBlock
        {
            Text = "指针需在游戏窗内",
            FontSize = 10.5,
            Foreground = LauncherPageTheme.MutedInk,
            Opacity = 0.85,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(mouseTipText, 1);
        mouseHeader.Children.Add(mouseTipText);

        // 按行等宽排布（首行 4 格，末行不足 4 格时自动均分整行宽度，消除右下角孤立空位）
        var mouseGrid = new StackPanel { Spacing = 6 };
        const int mousePerRow = 4;
        for (var rowStart = 0; rowStart < QuickMouseButtons.Length; rowStart += mousePerRow)
        {
            var countInRow = Math.Min(mousePerRow, QuickMouseButtons.Length - rowStart);
            var rowGrid = new Grid { ColumnSpacing = 6 };
            for (var c = 0; c < countInRow; c++)
            {
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var i = rowStart + c;
                var qm = QuickMouseButtons[i];
                var tb = new TextBlock
                {
                    Text = qm.ShortLabel,
                    FontSize = 11.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var chip = new Button
                {
                    Content = tb,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    MinHeight = 32,
                    Padding = new Thickness(4, 3, 4, 3),
                    CornerRadius = chipRadius
                };
                var fullMouseName = KeySendService.MouseLabel(qm.Code);
                AutomationProperties.SetName(chip, $"绑定输出：{fullMouseName}");
                ToolTipService.SetToolTip(chip, $"{fullMouseName}（触发时鼠标指针需位于游戏窗口内）");
                var code = qm.Code;
                chip.Click += (_, _) => ApplyTargetBinding(new GamepadMapping
                {
                    Source = _selectedMapSource,
                    TargetKind = MappingTargetKind.Mouse,
                    TargetMouse = code
                });
                Grid.SetColumn(chip, c);
                rowGrid.Children.Add(chip);
                quickMouseChips[i] = (code, chip, tb);
            }
            mouseGrid.Children.Add(rowGrid);
        }

        var targetCardStack = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                bindingHeader,
                backCalibBanner,
                captureStatusBanner,
                new Border { Height = 1, Background = LauncherPageTheme.Border, Opacity = 0.45 },
                new TextBlock
                {
                    Text = "键盘输出（支持单键、独立 Shift/Ctrl/Alt 与组合键）",
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = LauncherPageTheme.MutedInk
                },
                keyActionRow,
                quickKeysGrid,
                mouseHeader,
                mouseGrid
            }
        };
        host.Children.Add(CreateDetailCard(targetCardStack));

        // 4) 底部返回按钮（与存档设置/Opti 设置风格统一）
        var backBottomBtn = SecondaryIconButton("完成并返回映射概览", "\uE72B", () =>
        {
            CloseGamepadMapEditor(deferRebuild: true);
            return Task.CompletedTask;
        });
        backBottomBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
        AutomationProperties.SetName(backBottomBtn, "完成映射编辑并返回");
        host.Children.Add(backBottomBtn);

        // ---- 内部交互与即时同步逻辑 ----
        GamepadMapping? FindDraft(GamepadButtons source) => draft.GetValueOrDefault(source);

        double CurrentDiagramWidth() =>
            darkDiagramStage.ActualWidth > 28 ? darkDiagramStage.ActualWidth - 20 : editorLastArrangedWidth;

        void StyleQuickChip(Button chip, TextBlock text, bool active)
        {
            var restBorder = active ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
            var restThickness = active ? new Thickness(1, 1, 1, 2) : new Thickness(1);
            chip.Background = active ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            chip.BorderThickness = restThickness;
            RestControlBorders.Remove(chip);
            RestControlBorders.Add(chip, new RestBorder(restBorder, restThickness));
            chip.BorderBrush = ReferenceEquals(_detailCursor, chip) ? LauncherPageTheme.Accent : restBorder;
            text.Foreground = active ? LauncherPageTheme.Accent : LauncherPageTheme.Ink;
            text.FontWeight = active ? FontWeights.Bold : FontWeights.SemiBold;
            AutomationProperties.SetItemStatus(chip, active ? "当前已绑定" : "");
        }

        void RefreshEditorVisuals(bool arrangeDiagram = true)
        {
            var prevBackVis = backCalibBanner.Visibility;
            var prevBackClearEnabled = backCalibClearBtn.IsEnabled;
            var prevRemoveEnabled = removeRuleBtn.IsEnabled;

            var mapping = FindDraft(_selectedMapSource);

            // 1) 更新手柄录制按钮与键盘录制按钮视觉
            var capturingSource = _captureMappingSource is not null;
            pickSourceLabel.Text = capturingSource ? "取消手柄录入" : "按手柄选键";
            pickSourceIcon.Foreground = capturingSource ? LauncherPageTheme.Warning : LauncherPageTheme.Accent;
            var pickRestBorder = capturingSource ? LauncherPageTheme.Warning : LauncherPageTheme.AccentBorder;
            pickSourceBtn.Background = capturingSource
                ? new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xB3, 0x47))
                : LauncherPageTheme.AccentTint;
            RestControlBorders.Remove(pickSourceBtn);
            RestControlBorders.Add(pickSourceBtn, new RestBorder(pickRestBorder, new Thickness(1, 1, 1, 2)));
            pickSourceBtn.BorderBrush = ReferenceEquals(_detailCursor, pickSourceBtn) ? LauncherPageTheme.Accent : pickRestBorder;
            AutomationProperties.SetName(pickSourceBtn, capturingSource ? "取消手柄录入" : "按手柄录入源按键");

            var capturingKey = _listeningForMappingKey;
            captureKeyLabel.Text = capturingKey ? "取消键盘录入" : "录入键盘按键";
            var capKeyFg = capturingKey ? LauncherPageTheme.Warning : LauncherPageTheme.OnAccent;
            var capKeyRestBorder = capturingKey ? LauncherPageTheme.Warning : LauncherPageTheme.Accent;
            captureKeyIcon.Foreground = capKeyFg;
            captureKeyLabel.Foreground = capKeyFg;
            captureKeyBtn.Background = capturingKey
                ? new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xB3, 0x47))
                : LauncherPageTheme.Accent;
            RestControlBorders.Remove(captureKeyBtn);
            RestControlBorders.Add(captureKeyBtn, new RestBorder(capKeyRestBorder, new Thickness(1)));
            captureKeyBtn.BorderBrush = ReferenceEquals(_detailCursor, captureKeyBtn) ? LauncherPageTheme.Accent : capKeyRestBorder;
            AutomationProperties.SetName(captureKeyBtn, capturingKey ? "取消键盘录入" : "录入键盘按键");

            if (ReferenceEquals(_detailCursor, pickSourceBtn) || ReferenceEquals(_detailCursor, captureKeyBtn))
                UpdateDetailActionHint(_detailCursor);

            if (!capturingSource && !capturingKey && _calibratingMapBackButton == GamepadButtons.None)
            {
                captureStatusBanner.Visibility = Visibility.Collapsed;
                sourceHintText.Text = "点按手柄图上的按键或背键，或点击「按手柄选键」按下单键 / 组合键。";
            }

            // 1.5) 选中背键时展示物理背键校准栏（ROG 自动免校准，其他掌机支持 HID / 键盘信号一键校准）
            var isBack = GamepadService.IsSingleBackButton(_selectedMapSource);
            backCalibBanner.Visibility = isBack ? Visibility.Visible : Visibility.Collapsed;
            if (isBack)
            {
                var calibratingThis = _calibratingMapBackButton == _selectedMapSource;
                backCalibText.Text = calibratingThis
                    ? "请按下要绑定的物理背键（支持掌机 HID 背键或 F13–F24 等固件键，按 Esc 取消）…"
                    : BackButtonInputService.DescribeSignal(_selectedMapSource, diagram.Brand);
                backCalibBtnLabel.Text = calibratingThis ? "取消校准" : "校准物理背键";
                var hasCustom = BackButtonInputService.GetConfiguredSignal(_selectedMapSource) is not null;
                backCalibClearBtn.IsEnabled = hasCustom && !calibratingThis;
                backCalibClearBtn.Opacity = backCalibClearBtn.IsEnabled ? 1.0 : 0.42;
            }
            if ((!isBack && (ReferenceEquals(_detailCursor, backCalibBtn) || ReferenceEquals(_detailCursor, backCalibClearBtn)))
                || (isBack && !backCalibClearBtn.IsEnabled && ReferenceEquals(_detailCursor, backCalibClearBtn)))
            {
                SetDetailCursor(captureKeyBtn, scrollIntoView: false);
            }

            // 2) 更新当前选中源按键与输出预览徽标
            bindingChipsHost.Children.Clear();
            var srcChips = BuildGamepadSourceChips(_selectedMapSource);
            srcChips.Margin = new Thickness(0, 2, 7, 2);
            bindingChipsHost.Children.Add(srcChips);
            bindingChipsHost.Children.Add(new FontIcon
            {
                Glyph = "\uE72A",
                FontSize = 10.5,
                Foreground = LauncherPageTheme.MutedInk,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 2, 7, 2)
            });
            var outBadge = mapping is not null
                ? BuildTargetOutputBadge(mapping)
                : BuildUnboundOutputBadge();
            outBadge.Margin = new Thickness(0, 2, 0, 2);
            bindingChipsHost.Children.Add(outBadge);

            var canRemove = mapping is not null;
            if (!canRemove && ReferenceEquals(_detailCursor, removeRuleBtn))
                SetDetailCursor(captureKeyBtn, scrollIntoView: false);
            removeRuleBtn.IsEnabled = canRemove;
            removeRuleBtn.Opacity = canRemove ? 1.0 : 0.38;

            if (backCalibBanner.Visibility != prevBackVis
                || backCalibClearBtn.IsEnabled != prevBackClearEnabled
                || removeRuleBtn.IsEnabled != prevRemoveEnabled)
            {
                var mapIdx = FindDetailSectionIndex(GameLibraryCardIds.GamepadMap);
                if (mapIdx >= 0) _detailSections[mapIdx].CachedNavRows = null;
            }

            // 3) 同步常用键盘键与鼠标芯片选中态
            var isKeyTarget = mapping is { TargetKind: MappingTargetKind.Key };
            var targetVk = isKeyTarget ? mapping!.TargetKey : 0;
            var normMods = isKeyTarget
                ? (mapping!.TargetMods & ~KeySendService.ModFlag(targetVk))
                : -1;
            foreach (var qk in quickKeyChips)
            {
                var active = isKeyTarget && targetVk == qk.Vk && normMods == qk.Mods;
                StyleQuickChip(qk.Button, qk.Text, active);
            }
            var targetMouseCode = mapping is { TargetKind: MappingTargetKind.Mouse } mouseMap ? mouseMap.TargetMouse : 0;
            foreach (var qm in quickMouseChips)
            {
                var active = targetMouseCode != 0 && targetMouseCode == qm.Code;
                StyleQuickChip(qm.Button, qm.Text, active);
            }

            // 4) 同步摇杆方向与组合键下拉框（包含预设项 + 已保存的自定义组合键）
            var extraList = new List<(GamepadButtons Source, string Label)>(PresetExtraSources);
            foreach (var customSource in draft.Keys.Append(_selectedMapSource).Distinct())
            {
                if (customSource == GamepadButtons.None) continue;
                if (diagram.Zones.Any(z => z.Button == customSource)) continue;
                if (extraList.Any(x => x.Source == customSource)) continue;
                extraList.Add((customSource, GamepadService.Describe(customSource)));
            }

            suppressExtraCombo = true;
            var selectedExtraIdx = -1;
            var sameKeys = extraCombo.Items.Count == extraList.Count;
            if (sameKeys)
            {
                for (var i = 0; i < extraList.Count; i++)
                {
                    if (extraCombo.Items[i] is not ComboBoxItem { Tag: GamepadButtons existingTag } || existingTag != extraList[i].Source)
                    {
                        sameKeys = false;
                        break;
                    }
                }
            }

            if (sameKeys)
            {
                // 原地刷新文案，绝不销毁正在展示或刚选中的 ComboBoxItem（避免 WinUI ComboBox 抛 0x80070490）
                for (var i = 0; i < extraList.Count; i++)
                {
                    var item = extraList[i];
                    var suffix = draft.TryGetValue(item.Source, out var bound)
                        ? $" → {GamepadMapDiagram.TargetTextOf(bound)}"
                        : "";
                    var text = item.Label + suffix;
                    var comboItem = (ComboBoxItem)extraCombo.Items[i];
                    if (!Equals(comboItem.Content, text)) comboItem.Content = text;
                    if (item.Source == _selectedMapSource) selectedExtraIdx = i;
                }
            }
            else if (!extraCombo.IsDropDownOpen)
            {
                // 仅当选项键集合确实变化且下拉未展开时才重建，先清 SelectedIndex 再 Clear
                extraCombo.SelectedIndex = -1;
                extraCombo.Items.Clear();
                for (var i = 0; i < extraList.Count; i++)
                {
                    var item = extraList[i];
                    var suffix = draft.TryGetValue(item.Source, out var bound)
                        ? $" → {GamepadMapDiagram.TargetTextOf(bound)}"
                        : "";
                    extraCombo.Items.Add(new ComboBoxItem
                    {
                        Content = item.Label + suffix,
                        Tag = item.Source
                    });
                    if (item.Source == _selectedMapSource) selectedExtraIdx = i;
                }
            }
            else
            {
                for (var i = 0; i < extraList.Count; i++)
                    if (extraList[i].Source == _selectedMapSource) selectedExtraIdx = i;
            }
            if (extraCombo.SelectedIndex != selectedExtraIdx && selectedExtraIdx < extraCombo.Items.Count)
                extraCombo.SelectedIndex = selectedExtraIdx;
            suppressExtraCombo = false;

            // 5) 同步手柄图状态与引线（布局前 ActualWidth==0 时跳过预排，交由 Loaded/SizeChanged 按真实宽度排一次）
            diagram.Update(FindDraft, _selectedMapSource);
            if (arrangeDiagram)
            {
                var arrangeWidth = CurrentDiagramWidth();
                if (arrangeWidth > 0)
                {
                    editorLastArrangedWidth = arrangeWidth;
                    diagram.Arrange(arrangeWidth, FindDraft);
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                    {
                        if (_gamepadMapEditorOpen && darkDiagramStage.IsLoaded && !IsDetailTransitionActive)
                            _detailGlow?.Refresh();
                    });
                }
            }
        }

        void PersistDraft(bool addedFirstRule)
        {
            var currentEntry = _games.Find(g => g.Id == game.Id) ?? game;
            var currentMode = GetLibraryMappingMode(currentEntry);
            // 首次为该游戏添加第一条映射规则且用户未主动选过「关闭」时，自动切为「前台自动」省去二次开启
            if (addedFirstRule && currentMode == LibraryMappingMode.Off && _userExplicitlyChoseOffGameId != currentEntry.Id)
                currentMode = LibraryMappingMode.Automatic;

            SaveLibraryMappingState(currentEntry, draft.Values.ToArray(), currentMode);
        }

        void SelectSource(GamepadButtons source, bool fromGamepadCapture)
        {
            if (source == GamepadButtons.None) return;
            StopGamepadMapCapture();
            _selectedMapSource = source;
            RefreshEditorVisuals(arrangeDiagram: false);
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);

            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!_gamepadMapEditorOpen || _selectedMapSource != source || !captureKeyBtn.IsLoaded) return;
                if (fromGamepadCapture)
                    SetDetailCursor(captureKeyBtn, scrollIntoView: true);
                else
                    _detailGlow?.Refresh();
            });
        }

        void ApplyTargetBinding(GamepadMapping mapping)
        {
            if (mapping.Source == GamepadButtons.None || !GamepadRemapService.CanSendToGame(mapping)) return;
            var wasEmpty = draft.Count == 0;
            StopGamepadMapCapture();
            draft[mapping.Source] = mapping;
            PersistDraft(addedFirstRule: wasEmpty);
            RefreshEditorVisuals();
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
        }

        void OnTakeoverStateChanged()
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_gamepadMapEditorOpen && backCalibBanner.IsLoaded && GamepadService.IsSingleBackButton(_selectedMapSource))
                    RefreshEditorVisuals(arrangeDiagram: false);
            });
        }
        DetachTakeoverStateChangedHandler();
        Action takeoverHandler = OnTakeoverStateChanged;
        _takeoverStateChangedHandler = takeoverHandler;
        HandheldBackTakeoverService.StateChanged += takeoverHandler;
        host.Unloaded += (_, _) =>
        {
            HandheldBackTakeoverService.StateChanged -= takeoverHandler;
            if (ReferenceEquals(_takeoverStateChangedHandler, takeoverHandler))
                _takeoverStateChangedHandler = null;
        };
        backCalibBtn.Click += (_, _) =>
        {
            if (!GamepadService.IsSingleBackButton(_selectedMapSource)) return;
            var targetBack = _selectedMapSource;
            if (_calibratingMapBackButton == targetBack)
            {
                StopGamepadMapCapture();
                RefreshEditorVisuals(arrangeDiagram: false);
                return;
            }
            StopGamepadMapCapture();
            _calibratingMapBackButton = targetBack;
            _captureStartedAtMs = Environment.TickCount64;
            _commitCalibratedBackKey = (vk, mods) =>
            {
                if (_calibratingMapBackButton != targetBack) return;
                StopGamepadMapCapture();
                BackButtonInputService.SetConfiguredSignal(targetBack, BackButtonInputService.FormatKeySignal(vk, mods));
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
                RefreshEditorVisuals(arrangeDiagram: false);
            };
            _cancelMappingCapture = () =>
            {
                StopGamepadMapCapture();
                RefreshEditorVisuals(arrangeDiagram: false);
            };
            AttachGamepadMapCaptureHooks();
            if (App.Main is { } main)
            {
                main.HandheldButtons.BeginCapture(id => DispatcherQueue.TryEnqueue(() =>
                {
                    if (_calibratingMapBackButton != targetBack) return;
                    if (HandheldButtonService.IsMsiClawButton(id)) return;
                    StopGamepadMapCapture();
                    BackButtonInputService.SetConfiguredSignal(targetBack, id);
                    if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
                    RefreshEditorVisuals(arrangeDiagram: false);
                }));
                main.KeyboardHook.BeginCapture(
                    (vk, mods) => DispatcherQueue.TryEnqueue(() => _commitCalibratedBackKey?.Invoke(vk, mods)),
                    () => DispatcherQueue.TryEnqueue(() =>
                    {
                        if (_calibratingMapBackButton != targetBack) return;
                        StopGamepadMapCapture();
                        RefreshEditorVisuals(arrangeDiagram: false);
                    }));
            }
            OnScreenKeyboard.SetKeyCaptureCallback((vk, mods) =>
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_calibratingMapBackButton != targetBack) return;
                    if (vk == 0x1B) _cancelMappingCapture?.Invoke();
                    else _commitCalibratedBackKey?.Invoke(vk, mods);
                }));
            Focus(FocusState.Programmatic);
            RefreshEditorVisuals(arrangeDiagram: false);
        };

        backCalibClearBtn.Click += (_, _) =>
        {
            if (!GamepadService.IsSingleBackButton(_selectedMapSource)) return;
            StopGamepadMapCapture();
            BackButtonInputService.SetConfiguredSignal(_selectedMapSource, null);
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
            RefreshEditorVisuals(arrangeDiagram: false);
        };

        diagram.SourceSelected += btn => SelectSource(btn, fromGamepadCapture: false);

        void QueueEditorArrange(double rawWidth)
        {
            if (rawWidth <= 28) return;
            editorPendingWidth = rawWidth - 20;
            if (Math.Abs(editorPendingWidth - editorLastArrangedWidth) < 1) return;
            if (editorArrangeQueued) return;
            editorArrangeQueued = true;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
            {
                editorArrangeQueued = false;
                if (!_gamepadMapEditorOpen || !darkDiagramStage.IsLoaded || editorPendingWidth <= 0) return;
                editorLastArrangedWidth = editorPendingWidth;
                diagram.Arrange(editorPendingWidth, FindDraft);
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    if (_gamepadMapEditorOpen && darkDiagramStage.IsLoaded && !IsDetailTransitionActive)
                        _detailGlow?.Refresh();
                });
            });
        }

        darkDiagramStage.Loaded += (_, _) => QueueEditorArrange(darkDiagramStage.ActualWidth);
        darkDiagramStage.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width > 28 && Math.Abs(e.NewSize.Width - e.PreviousSize.Width) >= 1)
                QueueEditorArrange(e.NewSize.Width);
        };

        extraCombo.SelectionChanged += (_, _) =>
        {
            if (suppressExtraCombo) return;
            if (extraCombo.SelectedItem is ComboBoxItem { Tag: GamepadButtons source })
            {
                // 延后到下一 UI 帧再同步编辑态，让 WinUI ComboBox 先完整结束弹层关闭与选中态切换
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
                {
                    if (_gamepadMapEditorOpen && extraCombo.IsLoaded)
                        SelectSource(source, fromGamepadCapture: false);
                });
            }
        };

        pickSourceBtn.Click += (_, _) =>
        {
            if (_captureMappingSource is not null)
            {
                StopGamepadMapCapture();
                RefreshEditorVisuals(arrangeDiagram: false);
                return;
            }
            StopGamepadMapCapture();
            AttachGamepadMapCaptureHooks();
            _captureMappingSource = captured => SelectSource(captured, fromGamepadCapture: true);
            App.Main?.SetBackButtonPreview(true);
            _previewMappingSource = held =>
            {
                var desc = GamepadService.Describe(held);
                sourceHintText.Text = $"正在录入：{desc}（松开全部按键确认）";
                captureStatusText.Text = $"已按下手柄键：{desc} — 松开全部按键即可选定（可继续同时按下组合键）";
                captureStatusBanner.Visibility = Visibility.Visible;
            };
            _cancelMappingCapture = () =>
            {
                StopGamepadMapCapture();
                RefreshEditorVisuals(arrangeDiagram: false);
            };
            RefreshEditorVisuals(arrangeDiagram: false);
            sourceHintText.Text = "请按下要映射的手柄单键、组合键或右摇杆方向，松开后确认（Esc 取消）。";
            captureStatusText.Text = "正在等待手柄输入… 按下任意单键、组合键（如 LB+A）或推右摇杆，松开后确认";
            captureStatusBanner.Visibility = Visibility.Visible;
        };

        void BeginKeyboardKeyCapture(bool openOnScreenKeyboard)
        {
            if (_selectedMapSource == GamepadButtons.None) return;
            if (_listeningForMappingKey && !openOnScreenKeyboard)
            {
                StopGamepadMapCapture();
                RefreshEditorVisuals(arrangeDiagram: false);
                return;
            }

            StopGamepadMapCapture();
            _listeningForMappingKey = true;
            _captureStartedAtMs = Environment.TickCount64;
            _heldModifierFlags = 0;
            _soloModifierVk = 0;
            _soloModifierMods = 0;

            AttachGamepadMapCaptureHooks();

            var idleBanner = $"正在为「{GamepadService.Describe(_selectedMapSource)}」录入键盘键：请按任意键（支持独立 Shift/Ctrl/Alt 或组合键，手柄 B 取消）";
            _updateKeyCapturePreview = preview =>
            {
                captureStatusText.Text = string.IsNullOrEmpty(preview)
                    ? idleBanner
                    : $"正在录入键盘输出：{preview}（手柄 B 取消）";
                captureStatusBanner.Visibility = Visibility.Visible;
            };
            _commitCapturedKey = (vk, mods) =>
            {
                if (!_listeningForMappingKey) return;
                ApplyTargetBinding(new GamepadMapping
                {
                    Source = _selectedMapSource,
                    TargetKind = MappingTargetKind.Key,
                    TargetKey = vk,
                    TargetMods = mods & ~KeySendService.ModFlag(vk)
                });
            };
            _cancelMappingCapture = () =>
            {
                StopGamepadMapCapture();
                RefreshEditorVisuals(arrangeDiagram: false);
            };

            // 直接通过全局键盘钩子 + Raw Input 捕获物理键盘（彻底免疫中文输入法 VK_PROCESSKEY、焦点丢失与系统热键抢占），
            // 同时保留屏幕键盘与页面 PreviewKeyDown 双重兜底。
            App.Main?.KeyboardHook.BeginCapture(
                (vk, mods) => DispatcherQueue.TryEnqueue(() => _commitCapturedKey?.Invoke(vk, mods)),
                onCancel: null,
                onPreview: preview => DispatcherQueue.TryEnqueue(() =>
                {
                    if (_listeningForMappingKey) _updateKeyCapturePreview?.Invoke(preview);
                }),
                allowStandaloneModifier: true,
                escapeCancels: false,
                armOemGuard: false);

            if (openOnScreenKeyboard)
            {
                var dockRight = App.Main?.GameLibraryDockPosition.Side != DockSide.Right;
                OnScreenKeyboard.ShowForKeyCapture(dockRight, (vk, mods) =>
                    DispatcherQueue.TryEnqueue(() => _commitCapturedKey?.Invoke(vk, mods)));
            }
            else
            {
                OnScreenKeyboard.SetKeyCaptureCallback((vk, mods) =>
                    DispatcherQueue.TryEnqueue(() => _commitCapturedKey?.Invoke(vk, mods)));
            }

            Focus(FocusState.Programmatic);
            RefreshEditorVisuals(arrangeDiagram: false);
            captureStatusText.Text = idleBanner;
            captureStatusBanner.Visibility = Visibility.Visible;
        }

        captureKeyBtn.Click += (_, _) => BeginKeyboardKeyCapture(openOnScreenKeyboard: false);
        oskBtn.Click += (_, _) => BeginKeyboardKeyCapture(openOnScreenKeyboard: true);

        removeRuleBtn.Click += (_, _) =>
        {
            StopGamepadMapCapture();
            if (draft.Remove(_selectedMapSource))
            {
                PersistDraft(addedFirstRule: false);
                RefreshEditorVisuals();
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
            }
        };

        RefreshEditorVisuals();
        return pickSourceBtn;
    }

    // =========================================================================
    // 3. 键帽徽标构建、持久化落盘与页面级键盘/窗口激活捕获钩子
    // =========================================================================

    private GameLibraryEntry? SaveLibraryMappingState(
        GameLibraryEntry game,
        IEnumerable<GamepadMapping> mappings,
        LibraryMappingMode selectedMode)
    {
        var cleanMappings = mappings
            .Where(GamepadRemapService.CanSendToGame)
            .DistinctBy(m => m.Source)
            .Select(m => m.Clone())
            .ToArray();

        var index = _games.FindIndex(entry => entry.Id == game.Id);
        if (index < 0)
        {
            SetStatus("这款游戏已从仓库中移除");
            return null;
        }

        var autoApply = selectedMode == LibraryMappingMode.Automatic;
        var saved = _games[index] with
        {
            Profile = _games[index].Profile with
            {
                Mappings = cleanMappings,
                AutoApplyMappings = autoApply
            }
        };

        _games[index] = saved;
        if (_game?.Id == saved.Id) _game = saved;

        GameLibrarySessions.SetMappingEnabledForSession(saved.Id, selectedMode == LibraryMappingMode.Session);
        GameLibrarySessions.Update(_games);
        SetStatus(null);

        var targetId = saved.Id;
        var persistSnapshot = cleanMappings.Select(m => m.Clone()).ToArray();
        var dq = DispatcherQueue;
        lock (MappingPersistLock)
        {
            _mappingPersistTail = _mappingPersistTail.ContinueWith(_ =>
            {
                try
                {
                    var ok = GameLibraryStore.Update(targetId, current => current with
                    {
                        Profile = current.Profile with
                        {
                            Mappings = persistSnapshot,
                            AutoApplyMappings = autoApply
                        }
                    });
                    if (!ok)
                        dq.TryEnqueue(() => SetStatus("这款游戏已从仓库中移除"));
                }
                catch (Exception error)
                {
                    dq.TryEnqueue(() => SetStatus($"无法保存手柄映射。{error.Message}"));
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        return saved;
    }

    private void AttachGamepadMapCaptureHooks()
    {
        if (_captureHooksAttached) return;
        _captureHooksAttached = true;
        PreviewKeyDown += OnGamepadMapCapturePreviewKeyDown;
        PreviewKeyUp += OnGamepadMapCapturePreviewKeyUp;
        _captureActivatedWindow = _externalHostWindow ?? App.Main;
        if (_captureActivatedWindow is not null)
            _captureActivatedWindow.Activated += OnGamepadMapWindowActivated;
    }

    private void StopGamepadMapCapture()
    {
        var hadKeyboardCapture = _listeningForMappingKey || _calibratingMapBackButton != GamepadButtons.None;
        if (_calibratingMapBackButton != GamepadButtons.None)
        {
            _calibratingMapBackButton = GamepadButtons.None;
            App.Main?.HandheldButtons.EndCapture();
        }
        if (hadKeyboardCapture)
        {
            App.Main?.KeyboardHook.EndCapture();
            App.Main?.KeyboardHook.SetSuspended(false);
        }

        OnScreenKeyboard.SetKeyCaptureCallback(null);

        if (_captureMappingSource != null) App.Main?.SetBackButtonPreview(false);
        _captureMappingSource = null;
        _previewMappingSource = null;
        _pendingMappingSource = GamepadButtons.None;
        _cancelMappingCapture = null;
        _listeningForMappingKey = false;
        _heldModifierFlags = 0;
        _soloModifierVk = 0;
        _soloModifierMods = 0;
        _updateKeyCapturePreview = null;
        _commitCapturedKey = null;
        _commitCalibratedBackKey = null;

        if (_captureHooksAttached)
        {
            _captureHooksAttached = false;
            PreviewKeyDown -= OnGamepadMapCapturePreviewKeyDown;
            PreviewKeyUp -= OnGamepadMapCapturePreviewKeyUp;
            if (_captureActivatedWindow is not null)
            {
                _captureActivatedWindow.Activated -= OnGamepadMapWindowActivated;
                _captureActivatedWindow = null;
            }
        }
    }

    private void OnGamepadMapWindowActivated(object sender, WindowActivatedEventArgs e)
    {
        if (IsCapturing && e.WindowActivationState == WindowActivationState.Deactivated && !OnScreenKeyboard.IsVisible)
            _cancelMappingCapture?.Invoke();
    }

    private void OnGamepadMapCapturePreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_captureMappingSource is not null)
        {
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                _cancelMappingCapture?.Invoke();
            }
            return;
        }

        if (_calibratingMapBackButton != GamepadButtons.None)
        {
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                _cancelMappingCapture?.Invoke();
                return;
            }
            if (!KeySendService.TryResolveCaptureKey((int)e.Key, e.KeyStatus.ScanCode, e.KeyStatus.IsExtendedKey, out var calibVk, out var calibExtra))
                return;
            if (e.KeyStatus.WasKeyDown && calibVk is 0x0D or 0x20 && Environment.TickCount64 - _captureStartedAtMs < 400)
            {
                e.Handled = true;
                return;
            }
            e.Handled = true;
            var calibMod = KeySendService.ModFlag(calibVk);
            if (calibMod != 0)
            {
                _heldModifierFlags |= calibMod;
                return;
            }
            _commitCalibratedBackKey?.Invoke(calibVk, _heldModifierFlags | calibExtra);
            return;
        }

        if (!_listeningForMappingKey) return;

        if (!KeySendService.TryResolveCaptureKey((int)e.Key, e.KeyStatus.ScanCode, e.KeyStatus.IsExtendedKey, out var vk, out var extraMods))
            return;
        if (e.KeyStatus.WasKeyDown && vk is 0x0D or 0x20 && Environment.TickCount64 - _captureStartedAtMs < 400)
        {
            e.Handled = true;
            return;
        }
        e.Handled = true;

        var modFlag = KeySendService.ModFlag(vk);
        if (modFlag != 0)
        {
            _heldModifierFlags |= modFlag;
            _soloModifierVk = KeySendService.NormalizeStandaloneModifierVk(vk);
            _soloModifierMods = _heldModifierFlags & ~KeySendService.ModFlag(_soloModifierVk);
            var preview = _soloModifierMods != 0
                ? $"{KeySendService.Describe(_soloModifierVk, _soloModifierMods)}（松开即绑定，或继续按其它键组合）"
                : $"{KeySendService.VkName(_soloModifierVk)}（松开即绑定 {KeySendService.VkName(_soloModifierVk)}，或继续按其它键组合）";
            _updateKeyCapturePreview?.Invoke(preview);
            return;
        }

        _soloModifierVk = 0;
        _soloModifierMods = 0;
        _commitCapturedKey?.Invoke(vk, _heldModifierFlags | extraMods);
    }

    private void OnGamepadMapCapturePreviewKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (_calibratingMapBackButton != GamepadButtons.None)
        {
            if (KeySendService.TryResolveCaptureKey((int)e.Key, e.KeyStatus.ScanCode, e.KeyStatus.IsExtendedKey, out var calibVk, out _))
            {
                var calibMod = KeySendService.ModFlag(calibVk);
                if (calibMod != 0) { _heldModifierFlags &= ~calibMod; e.Handled = true; }
            }
            return;
        }

        if (!_listeningForMappingKey) return;
        e.Handled = true;

        if (!KeySendService.TryResolveCaptureKey((int)e.Key, e.KeyStatus.ScanCode, e.KeyStatus.IsExtendedKey, out var vk, out _))
            return;

        var modFlag = KeySendService.ModFlag(vk);
        if (modFlag != 0)
        {
            _heldModifierFlags &= ~modFlag;
            // 未按过其它主键时，松开全部修饰键即直接绑定独立修饰键或双修饰组合（如 L3 → Shift 冲刺、Alt+Shift）
            if (_soloModifierVk != 0 && _heldModifierFlags == 0)
            {
                var soloVk = _soloModifierVk;
                var extraMods = _soloModifierMods;
                _soloModifierVk = 0;
                _soloModifierMods = 0;
                _commitCapturedKey?.Invoke(soloVk, extraMods);
            }
            else if (_heldModifierFlags == 0)
            {
                _updateKeyCapturePreview?.Invoke("");
            }
        }
    }
}
