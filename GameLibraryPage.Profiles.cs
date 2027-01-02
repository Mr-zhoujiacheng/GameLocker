using System.Runtime.CompilerServices;
using GameLocker.Controls;
using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace GameLocker;

public sealed partial class GameLibraryPage
{
    private sealed record SaveCardVisual(Border Card, Border TintOverlay);
    private sealed record SaveActionBinding(SaveCardVisual Visual, string RecordKey, bool IsDelete);
    private static readonly ConditionalWeakTable<Control, SaveActionBinding> SaveActionOwners = new();

    private SaveCardVisual? _highlightedSaveCard;
    private bool _saveSettingsOpen;
    private bool _saveOperationBusy;
    private bool _saveRecordsPendingRefresh;
    private CancellationTokenSource? _saveListCts;
    private CancellationTokenSource? _oneClickStatusResetCts;
    private GameLibrarySaveSettingsControl? _activeSaveSettingsControl;
    private GameLibraryPerformanceControl? _cachedPerformanceControl;
    private Panel? _cachedPerformanceHost;
    private GameLibraryPerformanceControl? _activePerformanceControl;
    private string? _resolvedSavePathSummary;
    private StackPanel? _saveRecordsHost;
    private TextBlock? _saveCountBadgeText;
    private Button? _oneClickSaveButton;
    private FontIcon? _oneClickSaveGlyph;
    private TextBlock? _oneClickSaveTitle;
    private TextBlock? _oneClickSaveSubtext;

    private static string SaveRecordKey(LibrarySaveRecord record) =>
        $"{record.IsCloud}|{record.Provider}|{record.Location}|{record.FileName}";

    private void InvalidateSaveNavCache()
    {
        var saveIndex = FindDetailSectionIndex(GameLibraryCardIds.Save);
        if (saveIndex >= 0)
            _detailSections[saveIndex].CachedNavRows = null;
    }

    private void ResetSaveViewState()
    {
        CancelSaveListFetch();
        CancelOneClickStatusReset();
        SetHighlightedSaveCard(null);
        _activeSaveSettingsControl?.CancelPendingOperations();
        _activeSaveSettingsControl = null;
        _saveSettingsOpen = false;
        _saveRecordsPendingRefresh = false;
        _resolvedSavePathSummary = null;
        _saveRecordsHost = null;
        _saveCountBadgeText = null;
        _oneClickSaveButton = null;
        _oneClickSaveGlyph = null;
        _oneClickSaveTitle = null;
        _oneClickSaveSubtext = null;
    }

    private void OnSaveSectionActivated()
    {
        if (!_saveRecordsPendingRefresh || _saveSettingsOpen || _game is not { } game) return;
        _saveRecordsPendingRefresh = false;
        RefreshSaveRecordsAsync(game);
    }

    private void SyncHighlightedSaveCardFor(Control? control)
    {
        if (control is not null && SaveActionOwners.TryGetValue(control, out var binding))
            SetHighlightedSaveCard(binding.Visual);
        else
            SetHighlightedSaveCard(null);
    }

    private void SetHighlightedSaveCard(SaveCardVisual? next)
    {
        if (ReferenceEquals(_highlightedSaveCard, next)) return;
        if (_highlightedSaveCard is { } prev)
        {
            prev.Card.BorderBrush = LauncherPageTheme.Border;
            prev.Card.BorderThickness = new Thickness(1);
            prev.TintOverlay.Opacity = 0;
        }
        _highlightedSaveCard = next;
        if (next is not null)
        {
            next.Card.BorderBrush = LauncherPageTheme.AccentBorder;
            next.Card.BorderThickness = new Thickness(1);
            next.TintOverlay.Opacity = 0.16;
        }
    }

    private void CancelSaveListFetch()
    {
        _saveListCts?.Cancel();
        _saveListCts?.Dispose();
        _saveListCts = null;
    }

    private void CancelOneClickStatusReset()
    {
        _oneClickStatusResetCts?.Cancel();
        _oneClickStatusResetCts?.Dispose();
        _oneClickStatusResetCts = null;
    }

    private void OpenSaveSettings()
    {
        if (_game is null || _saveSettingsOpen) return;
        CancelSaveListFetch();
        CancelOneClickStatusReset();
        _saveSettingsOpen = true;
        RebuildSaveSectionOnly(focusContent: true);
    }

    private void CloseSaveSettings()
    {
        if (!_saveSettingsOpen) return;
        _activeSaveSettingsControl?.CancelPendingOperations();
        _activeSaveSettingsControl = null;
        _saveSettingsOpen = false;
        RebuildSaveSectionOnly(focusContent: true);
    }

    private Control BuildSaveSettingsPage(StackPanel host, GameLibraryEntry game)
    {
        host.Children.Add(CreateSubViewHeaderBar(
            "存档设置",
            "\uE74E",
            CloseSaveSettings,
            out var topBackBtn,
            subtitle: game.DisplayName));

        _activeSaveSettingsControl?.CancelPendingOperations();
        var control = new GameLibrarySaveSettingsControl();
        control.Bind(game, _resolvedSavePathSummary, async saveDirectory =>
        {
            var latest = _games.Find(g => g.Id == game.Id) ?? game;
            if (GameLibraryStore.Update(latest.Id, current => current with
            {
                Profile = current.Profile with { SaveDirectory = saveDirectory }
            }))
            {
                Reload();
                GameLibrarySessions.Update(_games);
                _resolvedSavePathSummary = null;
            }
            await Task.CompletedTask;
        });
        control.SettingsChanged += InvalidateSaveNavCache;
        _activeSaveSettingsControl = control;
        host.Children.Add(control);

        var backButton = SecondaryIconButton("返回存档列表", "\uE72B", () =>
        {
            CloseSaveSettings();
            return Task.CompletedTask;
        });
        backButton.HorizontalContentAlignment = HorizontalAlignment.Center;
        host.Children.Add(backButton);
        return topBackBtn;
    }

    private Control BuildSaveCard(StackPanel card, GameLibraryEntry game, GameLibraryProfile profile)
    {
        // 1. 顶部操作区：一键存档（内置目标与进度状态）+ 设置入口
        var topRow = new Grid { ColumnSpacing = 8 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var saveGlyph = new FontIcon { Glyph = "\uE74E", FontSize = 14, Foreground = LauncherPageTheme.OnAccent, VerticalAlignment = VerticalAlignment.Center };
        var saveTitle = new TextBlock { Text = "一键存档", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.OnAccent, VerticalAlignment = VerticalAlignment.Center };
        var saveSubtext = new TextBlock
        {
            Text = BuildIdleSaveSubtext(),
            FontSize = 10.5,
            Foreground = LauncherPageTheme.OnAccent,
            Opacity = 0.82,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var saveContent = new StackPanel
        {
            Spacing = 1,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children = { saveGlyph, saveTitle }
                },
                saveSubtext
            }
        };
        var oneClickButton = new Button
        {
            Content = saveContent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MinHeight = 46,
            Padding = new Thickness(12, 6, 12, 6),
            CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(SettingsService.Current.EffectiveTileTheme, 10)),
            Background = LauncherPageTheme.Accent,
            Foreground = LauncherPageTheme.OnAccent,
            BorderBrush = LauncherPageTheme.Accent,
            BorderThickness = new Thickness(1)
        };
        AutomationProperties.SetName(oneClickButton, "一键存档");
        oneClickButton.Click += async (_, _) => await RunOneClickSaveAsync(game);
        _oneClickSaveButton = oneClickButton;
        _oneClickSaveGlyph = saveGlyph;
        _oneClickSaveTitle = saveTitle;
        _oneClickSaveSubtext = saveSubtext;
        topRow.Children.Add(oneClickButton);

        var settingsButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = "\uE713", FontSize = 14, Foreground = LauncherPageTheme.Accent },
                    new TextBlock { Text = "设置", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Ink }
                }
            },
            MinHeight = 46,
            Padding = new Thickness(14, 6, 14, 6),
            CornerRadius = new CornerRadius(10),
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1)
        };
        AutomationProperties.SetName(settingsButton, "存档设置");
        settingsButton.Click += (_, _) => OpenSaveSettings();
        Grid.SetColumn(settingsButton, 1);
        topRow.Children.Add(settingsButton);

        card.Children.Add(topRow);

        // 2. 自动存档开关（简化说明）
        card.Children.Add(BuildAutoSaveToggleCard());

        // 3. 全部存档列表（无刷新按钮，云端同步状态收进计数胶囊）
        var countText = new TextBlock
        {
            Text = "0 份",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Accent
        };
        _saveCountBadgeText = countText;
        var countPill = new Border
        {
            Padding = new Thickness(7, 1.5, 7, 1.5),
            CornerRadius = new CornerRadius(6),
            Background = LauncherPageTheme.AccentTint,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = countText
        };
        card.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 2, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { CreateSectionHeader("全部存档", "\uE74E"), countPill }
        });

        var recordsHost = new StackPanel { Spacing = 8 };
        _saveRecordsHost = recordsHost;
        card.Children.Add(recordsHost);

        if (_deferSummonWork || _prewarmingGameDetail)
            _saveRecordsPendingRefresh = true;
        else
            RefreshSaveRecordsAsync(game);
        return oneClickButton;
    }

    private Button BuildAutoSaveToggleCard()
    {
        var track = new Border
        {
            Width = 40,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center
        };
        var knob = new Ellipse
        {
            Width = 14,
            Height = 14,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        var switchHost = new Grid { Width = 40, Height = 20, VerticalAlignment = VerticalAlignment.Center };
        switchHost.Children.Add(track);
        switchHost.Children.Add(knob);

        var stateLabel = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };

        void SyncVisual(bool enabled)
        {
            track.Background = enabled ? LauncherPageTheme.Accent : LauncherPageTheme.Surface;
            track.BorderBrush = enabled ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
            knob.Fill = enabled ? LauncherPageTheme.OnAccent : LauncherPageTheme.Ink;
            knob.Margin = enabled ? new Thickness(23, 0, 0, 0) : new Thickness(3, 0, 0, 0);
            stateLabel.Text = enabled ? "已开启" : "已关闭";
            stateLabel.Foreground = enabled ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
        }

        SyncVisual(SettingsService.Current.GameLibraryAutoBackup);

        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconBadge = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(SettingsService.Current.EffectiveTileTheme, 8)),
            Background = LauncherPageTheme.AccentTint,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = "\uE895", FontSize = 14, Foreground = LauncherPageTheme.Accent }
        };
        row.Children.Add(iconBadge);

        var textCol = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        textCol.Children.Add(new TextBlock
        {
            Text = "自动存档",
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink
        });
        textCol.Children.Add(new TextBlock
        {
            Text = "退出游戏时自动备份",
            FontSize = 11,
            Foreground = LauncherPageTheme.MutedInk
        });
        Grid.SetColumn(textCol, 1);
        row.Children.Add(textCol);

        var rightCol = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { stateLabel, switchHost }
        };
        Grid.SetColumn(rightCol, 2);
        row.Children.Add(rightCol);

        var toggleButton = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 9, 12, 9),
            CornerRadius = new CornerRadius(10),
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1)
        };
        AutomationProperties.SetName(toggleButton, "自动存档开关");
        toggleButton.Click += (_, _) =>
        {
            var next = !SettingsService.Current.GameLibraryAutoBackup;
            try
            {
                SettingsService.Update(s => s.GameLibraryAutoBackup = next);
                GameLibrarySessions.OnAutoBackupSettingChanged();
                SyncVisual(next);
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
            }
            catch
            {
                stateLabel.Text = "保存失败";
                stateLabel.Foreground = LauncherPageTheme.Danger;
            }
        };
        return toggleButton;
    }

    private static string BuildIdleSaveSubtext()
    {
        var settings = SettingsService.Current;
        var keep = settings.GameLibraryBackupKeep <= 0 ? 5 : settings.GameLibraryBackupKeep;
        if (settings.GameLibraryBackupMode == BackupMode.Cloud)
            return CloudBackupProvider.IsSignedIn
                ? $"云端（{CloudBackupProvider.DisplayName}）· 保留 {keep} 份"
                : $"云端（{CloudBackupProvider.DisplayName}未登录）";
        return $"本地 · 保留 {keep} 份";
    }

    private void SetOneClickButtonState(string title, string subtext, string glyph = "\uE74E", int resetAfterMs = 0)
    {
        CancelOneClickStatusReset();
        var btn = _oneClickSaveButton;
        var titleBlock = _oneClickSaveTitle;
        var subtextBlock = _oneClickSaveSubtext;
        var glyphIcon = _oneClickSaveGlyph;
        if (titleBlock is not null) titleBlock.Text = title;
        if (subtextBlock is not null) subtextBlock.Text = subtext;
        if (glyphIcon is not null) glyphIcon.Glyph = glyph;

        if (resetAfterMs <= 0) return;
        var cts = new CancellationTokenSource();
        _oneClickStatusResetCts = cts;
        var token = cts.Token;
        _ = Task.Delay(resetAfterMs, token).ContinueWith(_ =>
        {
            if (token.IsCancellationRequested) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (token.IsCancellationRequested || _saveOperationBusy || !ReferenceEquals(_oneClickSaveButton, btn)) return;
                if (btn is not null) ToolTipService.SetToolTip(btn, null);
                if (titleBlock is not null) titleBlock.Text = "一键存档";
                if (subtextBlock is not null) subtextBlock.Text = BuildIdleSaveSubtext();
                if (glyphIcon is not null) glyphIcon.Glyph = "\uE74E";
            });
        }, TaskScheduler.Default);
    }

    private async Task RunOneClickSaveAsync(GameLibraryEntry game)
    {
        if (_saveOperationBusy) return;
        var btn = _oneClickSaveButton;
        var subtext = _oneClickSaveSubtext;
        bool IsCurrentSaveView() =>
            _game?.Id == game.Id && !_saveSettingsOpen && ReferenceEquals(_oneClickSaveButton, btn);

        _saveOperationBusy = true;
        if (btn is not null)
        {
            btn.IsEnabled = false;
            ToolTipService.SetToolTip(btn, null);
        }
        SetOneClickButtonState("正在存档", "定位中…", "\uE895");
        try
        {
            var latest = _games.Find(g => g.Id == game.Id) ?? game;
            var result = await SaveBackupService.BackupLibraryGameAsync(latest, isAuto: false, progress =>
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (IsCurrentSaveView() && subtext is not null) subtext.Text = progress;
                }));
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
            if (IsCurrentSaveView())
            {
                if (btn is not null) ToolTipService.SetToolTip(btn, null);
                SetOneClickButtonState("已存档", $"{result.Record.SourceLabel} · {SaveBackupService.FormatSize(result.Record.Size)}", "\uE73E", resetAfterMs: 2600);
                RefreshSaveRecordsAsync(latest);
            }
        }
        catch (Exception error)
        {
            DebugLog.Write($"[游戏库] 一键存档失败({game.DisplayName})：{error.GetType().Name}: {error.Message}");
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
            if (IsCurrentSaveView())
            {
                if (btn is not null) ToolTipService.SetToolTip(btn, error.Message);
                SetOneClickButtonState("存档失败", error.Message, "\uE7BA", resetAfterMs: 3600);
            }
            if (_game?.Id == game.Id)
                SetStatus($"存档失败：{error.Message}");
        }
        finally
        {
            _saveOperationBusy = false;
            if (IsCurrentSaveView() && btn is not null)
                btn.IsEnabled = true;
        }
    }

    private async void RefreshSaveRecordsAsync(GameLibraryEntry game)
    {
        CancelSaveListFetch();
        var host = _saveRecordsHost;
        var countText = _saveCountBadgeText;
        if (host is null) return;

        var cts = new CancellationTokenSource();
        _saveListCts = cts;
        var ct = cts.Token;

        // 1. 立即读取本地存档并渲染
        IReadOnlyList<LibrarySaveRecord> localRecords = [];
        try
        {
            localRecords = await Task.Run(() => SaveBackupService.ListLibraryLocalBackups(game), ct);
        }
        catch (OperationCanceledException) { return; }
        catch { }

        if (ct.IsCancellationRequested || !ReferenceEquals(_saveRecordsHost, host)) return;
        var hasCloud = HasAnySignedInCloud();
        RenderSaveRecords(host, countText, game, localRecords, cloudLoading: hasCloud);

        // 2. 后台缓存存档路径摘要供设置页展示
        _ = Task.Run(async () =>
        {
            try
            {
                var location = await SaveBackupService.ResolveLibrarySaveLocationAsync(game);
                var summary = location.Paths.Count > 0
                    ? $"自动识别：{location.Paths[0]}" + (location.Paths.Count > 1 ? $" 等 {location.Paths.Count} 个目录" : "")
                    : "未自动识别，可手动指定";
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!ct.IsCancellationRequested && _game?.Id == game.Id)
                        _resolvedSavePathSummary = summary;
                });
            }
            catch { }
        }, ct);

        // 3. 已登录网盘时后台拉取云端存档并合并
        if (!hasCloud) return;

        try
        {
            var cloudResult = await SaveBackupService.ListLibraryCloudBackupsAsync(game, ct);
            if (ct.IsCancellationRequested || !ReferenceEquals(_saveRecordsHost, host)) return;

            var merged = localRecords.Concat(cloudResult.Items)
                .OrderByDescending(r => r.Created)
                .ToArray();
            RenderSaveRecords(host, countText, game, merged, cloudLoading: false, cloudWarning: cloudResult.Warning);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested || !ReferenceEquals(_saveRecordsHost, host)) return;
            RenderSaveRecords(host, countText, game, localRecords, cloudLoading: false, cloudWarning: ex.Message);
        }
    }

    private static bool HasAnySignedInCloud() =>
        TianyiCloudService.CurrentAccount() is not null || BaiduCloudService.CurrentAccount() is not null;

    private void RenderSaveRecords(
        StackPanel host,
        TextBlock? countText,
        GameLibraryEntry game,
        IReadOnlyList<LibrarySaveRecord> records,
        bool cloudLoading,
        string? cloudWarning = null)
    {
        string? anchoredKey = null;
        var anchoredIsDelete = false;
        var hadCursorInHost = false;
        if (_detailCursor is { } currentCursor)
        {
            if (SaveActionOwners.TryGetValue(currentCursor, out var actionBinding))
            {
                anchoredKey = actionBinding.RecordKey;
                anchoredIsDelete = actionBinding.IsDelete;
            }
            hadCursorInHost = IsDescendantOf(currentCursor, host) || !currentCursor.IsLoaded;
        }

        SetHighlightedSaveCard(null);
        host.Children.Clear();
        if (countText is not null)
        {
            countText.Text = cloudLoading
                ? $"{records.Count} 份 · 同步云端…"
                : !string.IsNullOrWhiteSpace(cloudWarning)
                    ? $"{records.Count} 份 · 云端异常"
                    : $"{records.Count} 份";
            ToolTipService.SetToolTip(countText, string.IsNullOrWhiteSpace(cloudWarning) ? null : cloudWarning);
        }

        Button? matchedButton = null;
        if (records.Count == 0)
        {
            var emptyStack = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(8, 12, 8, 12) };
            emptyStack.Children.Add(new FontIcon
            {
                Glyph = "\uE74E",
                FontSize = 22,
                Foreground = LauncherPageTheme.MutedInk,
                Opacity = 0.7,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            emptyStack.Children.Add(new TextBlock
            {
                Text = cloudLoading ? "正在读取云端存档…" : "暂无存档",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = LauncherPageTheme.Ink,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            if (!cloudLoading)
            {
                emptyStack.Children.Add(new TextBlock
                {
                    Text = "点击上方「一键存档」立即备份",
                    FontSize = 11,
                    Foreground = LauncherPageTheme.MutedInk,
                    TextAlignment = TextAlignment.Center
                });
            }
            host.Children.Add(CreateDetailCard(emptyStack));
        }
        else
        {
            foreach (var record in records)
            {
                var (card, restoreBtn, deleteBtn) = CreateSaveRecordCard(game, record);
                host.Children.Add(card);
                if (anchoredKey is not null && SaveRecordKey(record) == anchoredKey)
                    matchedButton = anchoredIsDelete ? deleteBtn : restoreBtn;
            }
        }

        InvalidateSaveNavCache();
        if (hadCursorInHost)
        {
            if (CurrentDetailCardId == GameLibraryCardIds.Save && !_saveSettingsOpen && !_detailCursorOnNavBar)
            {
                var anchor = (Control?)matchedButton ?? _oneClickSaveButton;
                if (anchor is not null)
                {
                    SetDetailCursor(anchor, scrollIntoView: false);
                    if (!anchor.IsLoaded)
                    {
                        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                        {
                            if (ReferenceEquals(_detailCursor, anchor) && !_detailCursorOnNavBar && !IsDetailTransitionActive)
                                _detailGlow?.Refresh();
                        });
                    }
                }
            }
            else
            {
                RestoreDetailCursorVisual();
                _detailCursor = null;
            }
        }
    }

    private (Border Card, Button RestoreButton, Button DeleteButton) CreateSaveRecordCard(GameLibraryEntry game, LibrarySaveRecord record)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var infoStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };

        var successColor = LauncherPageTheme.Success.Color;
        var lightTheme = LauncherAppearance.UsesLightPages(SettingsService.Current.EffectiveTileTheme);
        var localBadgeBg = new SolidColorBrush(Color.FromArgb(lightTheme ? (byte)0x20 : (byte)0x24, successColor.R, successColor.G, successColor.B));
        var localBadgeBorder = new SolidColorBrush(Color.FromArgb(lightTheme ? (byte)0x7A : (byte)0x70, successColor.R, successColor.G, successColor.B));

        // 顶行：本地 / 云端 徽标 + 自动标签 + 相对时间
        var badgeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        badgeRow.Children.Add(new Border
        {
            Padding = new Thickness(6, 1.5, 6, 1.5),
            CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(SettingsService.Current.EffectiveTileTheme, 5)),
            Background = record.IsCloud
                ? LauncherPageTheme.AccentTint
                : localBadgeBg,
            BorderBrush = record.IsCloud
                ? LauncherPageTheme.AccentBorder
                : localBadgeBorder,
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children =
                {
                    new FontIcon
                    {
                        Glyph = record.IsCloud ? "\uE753" : "\uE8B7",
                        FontSize = 10,
                        Foreground = record.IsCloud ? LauncherPageTheme.Accent : LauncherPageTheme.Success,
                        VerticalAlignment = VerticalAlignment.Center
                    },
                    new TextBlock
                    {
                        Text = record.SourceLabel,
                        FontSize = 10,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = record.IsCloud ? LauncherPageTheme.Accent : LauncherPageTheme.Success,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            }
        });

        if (record.Trigger == "auto")
        {
            badgeRow.Children.Add(new Border
            {
                Padding = new Thickness(5, 1.5, 5, 1.5),
                CornerRadius = new CornerRadius(5),
                Background = LauncherPageTheme.Surface,
                BorderBrush = LauncherPageTheme.Border,
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = "自动",
                    FontSize = 10,
                    Foreground = LauncherPageTheme.MutedInk,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
        }

        badgeRow.Children.Add(new TextBlock
        {
            Text = FormatRelativeSaveTime(record.Created),
            FontSize = 10.5,
            Foreground = LauncherPageTheme.MutedInk,
            VerticalAlignment = VerticalAlignment.Center
        });
        infoStack.Children.Add(badgeRow);

        // 时间戳
        infoStack.Children.Add(new TextBlock
        {
            Text = record.Created.ToString("yyyy-MM-dd HH:mm:ss"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink
        });

        // 简洁大小/文件数信息
        var detailText = record.FileCount is > 0
            ? $"{SaveBackupService.FormatSize(record.Size)} · {record.FileCount} 文件"
            : SaveBackupService.FormatSize(record.Size);
        var detailBlock = new TextBlock
        {
            Text = detailText,
            FontSize = 11,
            Foreground = LauncherPageTheme.MutedInk,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        ToolTipService.SetToolTip(detailBlock, record.IsCloud ? $"{record.CloudFolder}/{record.FileName}" : record.Location);
        infoStack.Children.Add(detailBlock);

        grid.Children.Add(infoStack);

        // 右侧按钮组：还原 + 删除（状态直接显示在各自按钮内）
        var restoreIcon = new FontIcon { Glyph = "\uE777", FontSize = 12, Foreground = LauncherPageTheme.Accent };
        var restoreLabel = new TextBlock { Text = "还原", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Ink };
        var restoreBtn = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { restoreIcon, restoreLabel }
            },
            MinHeight = 34,
            Padding = new Thickness(10, 5, 10, 5),
            CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(SettingsService.Current.EffectiveTileTheme, 8)),
            Background = LauncherPageTheme.AccentTint,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(restoreBtn, $"还原 {record.Created:MM-dd HH:mm} {record.SourceLabel}存档");

        var deleteIcon = new FontIcon { Glyph = "\uE74D", FontSize = 12, Foreground = LauncherPageTheme.Danger };
        var deleteLabel = new TextBlock { Text = "删除", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Danger };
        var deleteBtn = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { deleteIcon, deleteLabel }
            },
            MinHeight = 34,
            Padding = new Thickness(10, 5, 10, 5),
            CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(SettingsService.Current.EffectiveTileTheme, 8)),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(deleteBtn, $"删除 {record.Created:MM-dd HH:mm} {record.SourceLabel}存档");

        restoreBtn.Click += async (_, _) => await RestoreSaveRecordAsync(game, record, restoreBtn, restoreLabel, restoreIcon);
        deleteBtn.Click += async (_, _) => await DeleteSaveRecordAsync(game, record, deleteBtn, deleteLabel);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { restoreBtn, deleteBtn }
        };
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        grid.Padding = new Thickness(14, 11, 14, 11);

        var saveCardRadius = GameThemeVisuals.PanelCornerRadius(SettingsService.Current.EffectiveTileTheme, 10);
        var tintOverlay = new Border
        {
            CornerRadius = new CornerRadius(Math.Max(0, saveCardRadius - 1)),
            Background = LauncherPageTheme.AccentTint,
            Opacity = 0,
            IsHitTestVisible = false
        };
        var cardRoot = new Grid();
        cardRoot.Children.Add(tintOverlay);
        cardRoot.Children.Add(grid);

        var card = new Border
        {
            CornerRadius = new CornerRadius(saveCardRadius),
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Child = cardRoot
        };

        var visual = new SaveCardVisual(card, tintOverlay);
        var recordKey = SaveRecordKey(record);
        SaveActionOwners.Add(restoreBtn, new SaveActionBinding(visual, recordKey, IsDelete: false));
        SaveActionOwners.Add(deleteBtn, new SaveActionBinding(visual, recordKey, IsDelete: true));

        void BindDualSelection(Button btn)
        {
            btn.GotFocus += (_, _) => SetHighlightedSaveCard(visual);
            btn.LostFocus += (_, _) => SyncHighlightedSaveCardFor(_detailCursor);
            btn.PointerEntered += (_, _) => SetHighlightedSaveCard(visual);
            btn.PointerExited += (_, _) => SyncHighlightedSaveCardFor(_detailCursor);
        }
        BindDualSelection(restoreBtn);
        BindDualSelection(deleteBtn);

        return (card, restoreBtn, deleteBtn);
    }

    private async Task RestoreSaveRecordAsync(GameLibraryEntry game, LibrarySaveRecord record, Button button, TextBlock label, FontIcon icon)
    {
        if (_saveOperationBusy) return;

        if (await ShowConfirmDialogAsync(
                "还原存档",
                $"确定将「{game.DisplayName}」还原到此备份快照？",
                "还原",
                subtitle: $"{record.Created:yyyy-MM-dd HH:mm:ss} · {record.SourceLabel}",
                glyph: "\uE777",
                tone: DialogTone.Accent,
                badgeText: $"备份大小 {SaveBackupService.FormatSize(record.Size)}",
                detailNote: "请先退出游戏再还原。操作前会自动备份一份当前本地存档作为保护快照。") != ContentDialogResult.Primary) return;

        if (_saveOperationBusy || _game?.Id != game.Id || _saveSettingsOpen) return;

        _saveOperationBusy = true;
        button.IsEnabled = false;
        ToolTipService.SetToolTip(button, null);
        label.Text = "还原中…";
        try
        {
            var latest = _games.Find(g => g.Id == game.Id) ?? game;
            await SaveBackupService.RestoreLibraryGameAsync(latest, record, progress =>
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_game?.Id == game.Id && !_saveSettingsOpen && button.IsLoaded)
                        label.Text = progress;
                }));
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
            if (_game?.Id == game.Id && !_saveSettingsOpen && button.IsLoaded)
            {
                ToolTipService.SetToolTip(button, null);
                icon.Glyph = "\uE73E";
                label.Text = "已还原";
                _ = ResetButtonAfterDelayAsync(button, label, icon, "还原", "\uE777", 2400);
            }
        }
        catch (Exception error)
        {
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
            if (_game?.Id == game.Id && !_saveSettingsOpen && button.IsLoaded)
            {
                ToolTipService.SetToolTip(button, error.Message);
                icon.Glyph = "\uE7BA";
                label.Text = error.Message.Length <= 8 ? error.Message : "还原失败";
                _ = ResetButtonAfterDelayAsync(button, label, icon, "还原", "\uE777", 3000);
            }
        }
        finally
        {
            _saveOperationBusy = false;
            if (_game?.Id == game.Id && !_saveSettingsOpen && button.IsLoaded)
                button.IsEnabled = true;
        }
    }

    private async Task DeleteSaveRecordAsync(GameLibraryEntry game, LibrarySaveRecord record, Button button, TextBlock label)
    {
        if (_saveOperationBusy) return;

        if (await ShowConfirmDialogAsync(
                "删除存档",
                $"确定永久删除 {record.Created:yyyy-MM-dd HH:mm:ss} 的存档备份？",
                "删除",
                subtitle: $"{game.DisplayName} · {record.SourceLabel}",
                glyph: "\uE74D",
                tone: DialogTone.Danger,
                badgeText: $"备份大小 {SaveBackupService.FormatSize(record.Size)}",
                detailNote: "删除后无法恢复，不会影响游戏当前正在使用的本地存档文件。") != ContentDialogResult.Primary) return;

        if (_saveOperationBusy || _game?.Id != game.Id || _saveSettingsOpen) return;

        _saveOperationBusy = true;
        button.IsEnabled = false;
        ToolTipService.SetToolTip(button, null);
        label.Text = "删除中…";
        try
        {
            await SaveBackupService.DeleteLibraryBackupAsync(record);
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
            if (_game?.Id == game.Id && !_saveSettingsOpen)
                RefreshSaveRecordsAsync(game);
        }
        catch (Exception error)
        {
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
            if (_game?.Id == game.Id && !_saveSettingsOpen && button.IsLoaded)
            {
                ToolTipService.SetToolTip(button, error.Message);
                label.Text = "删除失败";
                button.IsEnabled = true;
                _ = Task.Delay(2500).ContinueWith(_ => DispatcherQueue.TryEnqueue(() =>
                {
                    if (_game?.Id == game.Id && !_saveSettingsOpen && button.IsLoaded)
                    {
                        ToolTipService.SetToolTip(button, null);
                        label.Text = "删除";
                    }
                }));
            }
        }
        finally
        {
            _saveOperationBusy = false;
        }
    }

    private async Task ResetButtonAfterDelayAsync(Button button, TextBlock label, FontIcon icon, string defaultLabel, string defaultGlyph, int delayMs)
    {
        await Task.Delay(delayMs);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (button.IsLoaded)
            {
                ToolTipService.SetToolTip(button, null);
                label.Text = defaultLabel;
                icon.Glyph = defaultGlyph;
            }
        });
    }

    private static string FormatRelativeSaveTime(DateTime created)
    {
        var span = DateTime.Now - created;
        if (span.TotalMinutes < 1) return "刚刚";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} 分钟前";
        if (created.Date == DateTime.Today) return $"今天 {created:HH:mm}";
        if (created.Date == DateTime.Today.AddDays(-1)) return $"昨天 {created:HH:mm}";
        if (span.TotalDays < 7) return $"{(int)span.TotalDays} 天前";
        return created.ToString("MM-dd");
    }

    internal void RefreshVisibleGameStatus()
    {
        if (_game is not null && CurrentDetailCardId == GameLibraryCardIds.Performance)
            _activePerformanceControl?.RefreshGameStatus();
    }

    private void DetachCachedPerformanceControl()
    {
        if (_cachedPerformanceControl is not { } control)
        {
            _cachedPerformanceHost = null;
            return;
        }
        if (_cachedPerformanceHost is { } trackedHost)
        {
            try { trackedHost.Children.Remove(control); } catch { }
            _cachedPerformanceHost = null;
        }
        if (control.Parent is Panel parent)
        {
            try { parent.Children.Remove(control); } catch { }
        }
        if (VisualTreeHelper.GetParent(control) is Panel visualParent)
        {
            try { visualParent.Children.Remove(control); } catch { }
        }
    }

    private void BindPerformanceControl(GameLibraryPerformanceControl control, GameLibraryEntry game)
    {
        control.Bind(game, () => _heroGameRunning, async (useCustom, customProfile) =>
        {
            GameLibraryEntry? updatedEntry = null;
            if (GameLibraryStore.Update(game.Id, current =>
            {
                updatedEntry = current with
                {
                    Profile = current.Profile with
                    {
                        UseCustomPerformance = useCustom,
                        CustomPerformance = customProfile?.Copy()
                    }
                };
                return updatedEntry;
            }))
            {
                if (updatedEntry is not null)
                {
                    var idx = _games.FindIndex(g => g.Id == game.Id);
                    if (idx >= 0) _games[idx] = updatedEntry;
                    if (_game?.Id == game.Id)
                        _game = updatedEntry;
                }
                GameLibrarySessions.Update(_games);
                var latest = updatedEntry ?? _games.Find(g => g.Id == game.Id) ?? game;
                await GameLibrarySessions.SyncRunningGamePerformanceAsync(latest);
            }
        });
    }

    private Control BuildPerformanceCard(StackPanel card, GameLibraryEntry game, GameLibraryProfile profile)
    {
        _activePerformanceControl?.SetActive(false);
        DetachCachedPerformanceControl();
        var control = _cachedPerformanceControl ??= new GameLibraryPerformanceControl();
        BindPerformanceControl(control, game);
        try
        {
            card.Children.Add(control);
            _cachedPerformanceHost = card;
        }
        catch (Exception ex)
        {
            DebugLog.Write("[卡包] 复用性能控件挂接失败，已重建实例：" + ex.Message);
            _cachedPerformanceControl = null;
            _cachedPerformanceHost = null;
            control = new GameLibraryPerformanceControl();
            _cachedPerformanceControl = control;
            BindPerformanceControl(control, game);
            card.Children.Add(control);
            _cachedPerformanceHost = card;
        }
        _activePerformanceControl = control;
        if (_deferSummonWork || _prewarmingGameDetail)
            _pendingDetailSectionActivate = true;
        else
            control.SetActive(CurrentDetailCardId == GameLibraryCardIds.Performance);
        return control.PrimaryFocusTarget;
    }
}
