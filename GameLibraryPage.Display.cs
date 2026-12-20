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
    private GpuDisplayService.DisplayState? _displayState;
    private bool _displayProbing;
    private bool _displayRebuildQueued;
    private Guid? _displayLoadedGameId;
    private CancellationTokenSource? _displaySyncCts;
    private readonly Dictionary<Slider, Action<int>> _displaySliderSteppers = [];

    private void OnDisplaySectionActivated()
    {
        if (_game is not { } game) return;
        if (_displayState is null || _displayLoadedGameId != game.Id)
            _ = RefreshDisplayStateAsync(game.Id, rebuildOnComplete: true);
    }

    private void ScheduleRebuildDisplaySectionOnly(bool focusContent = false)
    {
        if (_displayRebuildQueued) return;
        _displayRebuildQueued = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            _displayRebuildQueued = false;
            RebuildDisplaySectionOnly(focusContent);
        });
    }

    private void RebuildDisplaySectionOnly(bool focusContent = false)
    {
        _displayRebuildQueued = false;
        var index = FindDetailSectionIndex(GameLibraryCardIds.Display);
        if (_game is not { } game || index < 0) return;

        var section = _detailSections[index];
        if (!section.IsBuilt && _detailSection != index) return;
        var keepScroll = section.View.VerticalOffset;
        if (_detailSection == index)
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
        section.PrimaryFocusTarget = BuildDisplaySection(body, game);
        section.IsBuilt = true;
        section.CachedNavRows = null;
        var currentTheme = SettingsService.Current.TileTheme;
        GameThemeVisuals.ApplyPanelDetailsTo(body, currentTheme);
        GameThemeVisuals.ApplyTypography(body, currentTheme);
        section.View.Content = body;
        if (keepScroll > 0)
            section.View.ChangeView(null, keepScroll, null, disableAnimation: true);
        if (focusContent && _detailSection == index)
            FocusDetailContent();
    }

    private async Task RefreshDisplayStateAsync(Guid gameId, bool rebuildOnComplete)
    {
        if (_displayProbing) return;
        _displayProbing = true;
        _displayLoadedGameId = gameId;
        try
        {
            var state = await Task.Run(() => GpuDisplayService.Read());
            _displayState = state;
            if (rebuildOnComplete && _game?.Id == gameId)
                DispatcherQueue.TryEnqueue(() => RebuildDisplaySectionOnly(focusContent: false));
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[画面] 探测显示状态失败：{ex.Message}");
        }
        finally
        {
            _displayProbing = false;
        }
    }

    private void SaveDisplayProfile(Guid gameId, Func<GameDisplayProfile, GameDisplayProfile> edit, bool debounceSync = false)
    {
        try
        {
            GameLibraryEntry? updatedEntry = null;
            if (!GameLibraryStore.Update(gameId, current =>
            {
                var existing = current.Profile.DisplayProfile ?? new GameDisplayProfile();
                var next = edit(existing);
                // 默认即按游戏生效：只要存在任意自定义色彩项即视为启用
                next = next with { Enabled = next.HasColorOverrides };
                updatedEntry = current with { Profile = current.Profile with { DisplayProfile = next } };
                return updatedEntry;
            })) return;

            _games = GameLibraryStore.Load();
            if (_game?.Id == gameId)
                _game = _games.Find(g => g.Id == gameId) ?? _game;
            GameLibrarySessions.Update(_games);

            // 严格仅对当前游戏生效：未运行时绝不改动桌面显示；仅在该游戏运行时同步应用
            if (updatedEntry is not null && _heroGameRunning && _game?.Id == gameId)
            {
                if (debounceSync)
                    QueueDisplaySync(updatedEntry);
                else
                    _ = GameDisplaySession.SyncRunningGameAsync(updatedEntry);
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[画面] 保存画面预设失败：{ex.Message}");
            SetStatus($"保存画面设置失败：{ex.Message}");
        }
    }

    private void QueueDisplaySync(GameLibraryEntry game)
    {
        _displaySyncCts?.Cancel();
        _displaySyncCts?.Dispose();
        var cts = new CancellationTokenSource();
        _displaySyncCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(120, cts.Token);
                await GameDisplaySession.SyncRunningGameAsync(game);
            }
            catch (OperationCanceledException) { }
        });
    }

    private static int CountDisplayOverrides(GameDisplayProfile profile)
    {
        var count = 0;
        if (profile.Brightness.HasValue) count++;
        if (profile.Contrast.HasValue) count++;
        if (profile.Saturation.HasValue) count++;
        if (profile.Hue.HasValue) count++;
        if (profile.Temperature.HasValue) count++;
        if (profile.Sharpness.HasValue) count++;
        if (profile.Gamma.HasValue) count++;
        return count;
    }

    private Control BuildDisplaySection(StackPanel body, GameLibraryEntry game)
    {
        _displaySliderSteppers.Clear();
        if (_displayLosslessSettingsOpen)
        {
            var settingsHost = new StackPanel { Spacing = 12, Padding = new Thickness(16, 14, 16, 0) };
            var settingsPrimary = BuildDisplayLosslessSettingsPage(settingsHost, game);
            body.Children.Add(settingsHost);
            return settingsPrimary;
        }
        body.Children.Add(BuildCompactHeroStrip(game));
        var content = new StackPanel
        {
            Spacing = 12,
            Padding = new Thickness(16, 0, 16, 0),
            Margin = new Thickness(0, -40, 0, 0)
        };
        var primary = BuildDisplayCard(content, game);
        body.Children.Add(content);
        return primary;
    }

    private Control BuildDisplayCard(StackPanel host, GameLibraryEntry game)
    {
        var latest = _games.Find(g => g.Id == game.Id) ?? game;
        var profile = latest.Profile.DisplayProfile ?? new GameDisplayProfile();
        var state = _displayState;
        if (state is null && !_displayProbing)
            _ = RefreshDisplayStateAsync(game.Id, rebuildOnComplete: true);

        var theme = SettingsService.Current.TileTheme;
        var light = LauncherAppearance.UsesLightPages(theme);
        var actionRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 8));
        var badgeRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 5));
        var tileRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 9));

        var hdr = state?.Hdr;
        var hdrSupported = hdr?.Supported == true;
        var overrideCount = CountDisplayOverrides(profile);
        var hasAnyCustom = overrideCount > 0 || profile.AutoHdr || profile.AutoLossless;
        var isRunning = _heroGameRunning;

        var losslessWidget = ConfigService.FindLosslessWidget() ?? new LaunchItem
        {
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.LosslessScaling,
            Name = "小黄鸭"
        };
        var losslessInstalled = LosslessScalingService.IsInstalled(losslessWidget);

        // =====================================================================
        // 1) 顶部操作行：左边大按钮「恢复默认」 + 右边显示器小按钮（打开显卡驱动软件）
        // =====================================================================
        var topRow = new Grid { ColumnSpacing = 8 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var resetTitleText = new TextBlock
        {
            Text = "恢复默认",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = hasAnyCustom ? LauncherPageTheme.OnAccent : LauncherPageTheme.MutedInk,
            VerticalAlignment = VerticalAlignment.Center
        };
        var resetIcon = new FontIcon
        {
            Glyph = "\uE777",
            FontSize = 14,
            Foreground = hasAnyCustom ? LauncherPageTheme.OnAccent : LauncherPageTheme.MutedInk,
            VerticalAlignment = VerticalAlignment.Center
        };
        var resetSubText = new TextBlock
        {
            Text = BuildResetSubtext(profile, overrideCount),
            FontSize = 10.5,
            Foreground = hasAnyCustom ? LauncherPageTheme.OnAccent : LauncherPageTheme.MutedInk,
            Opacity = hasAnyCustom ? 0.88 : 0.82,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var resetBtn = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            Height = 46,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            CornerRadius = actionRadius,
            Padding = new Thickness(12, 4, 12, 4),
            Background = hasAnyCustom ? LauncherPageTheme.Accent : LauncherPageTheme.Card,
            BorderBrush = hasAnyCustom ? LauncherPageTheme.Accent : LauncherPageTheme.Border,
            BorderThickness = new Thickness(1, 1, 1, 2),
            IsEnabled = hasAnyCustom,
            Content = new StackPanel
            {
                Spacing = 1,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 7,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Children = { resetIcon, resetTitleText }
                    },
                    resetSubText
                }
            }
        };
        AutomationProperties.SetName(resetBtn, "恢复默认画面设置");
        ToolTipService.SetToolTip(resetBtn, "清空当前游戏的自动 HDR、小黄鸭插帧及全部色彩自定义（不影响桌面与其他游戏）");
        resetBtn.Click += (_, _) =>
        {
            SaveDisplayProfile(game.Id, _ => new GameDisplayProfile());
            SetStatus("已恢复本游戏默认画面设置");
            ScheduleRebuildDisplaySectionOnly(focusContent: false);
        };
        topRow.Children.Add(resetBtn);

        var driverBtn = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            Content = new FontIcon { Glyph = "\uE7F4", FontSize = 16, Foreground = LauncherPageTheme.Ink },
            Width = 46,
            Height = 46,
            Padding = new Thickness(0),
            CornerRadius = actionRadius,
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1, 1, 1, 2)
        };
        var driverTipName = state?.BackendId switch
        {
            "amd-adlx" => "打开 AMD 显卡驱动软件",
            "nvidia-nvapi" => "打开 NVIDIA 控制面板 / NVIDIA App",
            "intel-igcl" => "打开 Intel 显卡控制中心",
            _ => "打开显卡驱动控制软件"
        };
        AutomationProperties.SetName(driverBtn, driverTipName);
        ToolTipService.SetToolTip(driverBtn, driverTipName);
        driverBtn.Click += (_, _) =>
        {
            var res = GpuDisplayService.OpenDriverSoftware(state?.BackendId, state?.VendorLabel);
            SetStatus(res.Message);
        };
        Grid.SetColumn(driverBtn, 1);
        topRow.Children.Add(driverBtn);
        host.Children.Add(topRow);

        // =====================================================================
        // 2) 自动功能开关组：自动 HDR + 小黄鸭插帧（右侧带「设置」按钮）
        // =====================================================================
        var scopePillText = new TextBlock
        {
            Text = hasAnyCustom ? (isRunning ? "本游戏已实时生效" : "仅本游戏 · 启动后生效") : "跟随系统默认",
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = hasAnyCustom ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk
        };
        var scopePill = new Border
        {
            CornerRadius = badgeRadius,
            Background = hasAnyCustom ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface,
            BorderBrush = hasAnyCustom ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(7, 2, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = scopePillText
        };

        var countPillText = new TextBlock
        {
            Text = overrideCount > 0 ? $"{overrideCount} 项已改" : "默认",
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = overrideCount > 0 ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk
        };
        var countPill = new Border
        {
            Padding = new Thickness(7, 1.5, 7, 1.5),
            CornerRadius = badgeRadius,
            Background = overrideCount > 0 ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface,
            BorderBrush = overrideCount > 0 ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = countPillText
        };

        void RefreshHeaderState()
        {
            var latestProfile = (_games.Find(g => g.Id == game.Id) ?? game).Profile.DisplayProfile ?? new GameDisplayProfile();
            var n = CountDisplayOverrides(latestProfile);
            var any = n > 0 || latestProfile.AutoHdr || latestProfile.AutoLossless;

            resetBtn.IsEnabled = any;
            resetBtn.Background = any ? LauncherPageTheme.Accent : LauncherPageTheme.Card;
            resetBtn.BorderBrush = any ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
            resetIcon.Foreground = any ? LauncherPageTheme.OnAccent : LauncherPageTheme.MutedInk;
            resetTitleText.Foreground = any ? LauncherPageTheme.OnAccent : LauncherPageTheme.MutedInk;
            resetSubText.Text = BuildResetSubtext(latestProfile, n);
            resetSubText.Foreground = any ? LauncherPageTheme.OnAccent : LauncherPageTheme.MutedInk;
            resetSubText.Opacity = any ? 0.88 : 0.82;

            countPillText.Text = n > 0 ? $"{n} 项已改" : "默认";
            countPillText.Foreground = n > 0 ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
            countPill.Background = n > 0 ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            countPill.BorderBrush = n > 0 ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;

            scopePillText.Text = any ? (_heroGameRunning ? "本游戏已实时生效" : "仅本游戏 · 启动后生效") : "跟随系统默认";
            scopePillText.Foreground = any ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
            scopePill.Background = any ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            scopePill.BorderBrush = any ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
        }

        // 开关卡 1：自动 HDR
        var hdrColor = hdrSupported
            ? Color.FromArgb(0xFF, 0x22, 0xC5, 0x5E)
            : Color.FromArgb(0xFF, 0xF5, 0x9E, 0x0B);
        var hdrToggle = new ToggleSwitch
        {
            IsOn = profile.AutoHdr,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Tag = GameThemeVisuals.PanelOptionTag
        };
        AutomationProperties.SetName(hdrToggle, "自动开启 HDR");
        hdrToggle.Toggled += (_, _) =>
        {
            var on = hdrToggle.IsOn;
            SaveDisplayProfile(game.Id, p => p with { AutoHdr = on });
            SetStatus(on ? "已为本游戏开启自动 HDR（进游戏开启，关游戏关闭）" : "已关闭本游戏的自动 HDR");
            RefreshHeaderState();
        };

        var hdrRow = BuildDisplayToggleCard(
            iconGlyph: "\uE706",
            iconColor: hdrSupported ? Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8) : Color.FromArgb(0xFF, 0xF5, 0x9E, 0x0B),
            title: "自动 HDR",
            badgeText: hdr is null ? "检测中" : (hdrSupported ? (hdr.Enabled ? "已开启" : "支持") : "当前屏不支持"),
            badgeColor: hdrColor,
            subtitle: hdrSupported
                ? "进入此游戏时自动开启系统 HDR，关闭游戏时自动关闭 HDR"
                : "当前面板为 SDR；开启后若接 HDR 显示器将自动生效",
            rightControls: hdrToggle,
            badgeRadius: badgeRadius,
            light: light);
        host.Children.Add(hdrRow);

        // 开关卡 2：小黄鸭插帧（左侧加宽大卡）+ 右侧独立「设置」按钮控件
        var duckColor = Color.FromArgb(0xFF, 0xFB, 0xBF, 0x24);
        var losslessToggle = new ToggleSwitch
        {
            IsOn = profile.AutoLossless,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Tag = GameThemeVisuals.PanelOptionTag
        };
        AutomationProperties.SetName(losslessToggle, "自动开启小黄鸭插帧");
        losslessToggle.Toggled += (_, _) =>
        {
            var on = losslessToggle.IsOn;
            SaveDisplayProfile(game.Id, p => p with { AutoLossless = on });
            SetStatus(on
                ? (losslessInstalled ? "已为本游戏开启自动小黄鸭插帧" : "已开启自动小黄鸭插帧（请点右侧「设置」指定安装路径）")
                : "已关闭本游戏的自动小黄鸭插帧");
            RefreshHeaderState();
        };

        var losslessBadgeColor = losslessInstalled
            ? Color.FromArgb(0xFF, 0x22, 0xC5, 0x5E)
            : Color.FromArgb(0xFF, 0x94, 0xA3, 0xB8);
        var losslessCard = BuildDisplayToggleCard(
            iconGlyph: "\uE768",
            iconColor: duckColor,
            title: "小黄鸭软件",
            badgeText: losslessInstalled ? "已安装" : "未检测到",
            badgeColor: losslessBadgeColor,
            subtitle: "开启后，在进入此游戏时自动启动小黄鸭并开启插帧",
            rightControls: losslessToggle,
            badgeRadius: badgeRadius,
            light: light,
            padding: new Thickness(14, 14, 14, 14),
            minHeight: 68);

        var cardCorner = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 12));
        var losslessSettingsBtn = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            CornerRadius = cardCorner,
            Width = 74,
            MinHeight = 68,
            Padding = new Thickness(6, 10, 6, 10),
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Content = new StackPanel
            {
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new FontIcon
                    {
                        Glyph = "\uE713",
                        FontSize = 17,
                        Foreground = LauncherPageTheme.Ink,
                        HorizontalAlignment = HorizontalAlignment.Center
                    },
                    new TextBlock
                    {
                        Text = "设置",
                        FontSize = 12,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = LauncherPageTheme.Ink,
                        HorizontalAlignment = HorizontalAlignment.Center
                    }
                }
            }
        };
        AutomationProperties.SetName(losslessSettingsBtn, "小黄鸭参数设置");
        ToolTipService.SetToolTip(losslessSettingsBtn, "打开小黄鸭参数设置页面");
        losslessSettingsBtn.Click += (_, _) => OpenDisplayLosslessSettings();

        var losslessRow = new Grid { ColumnSpacing = 8 };
        losslessRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        losslessRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        losslessRow.Children.Add(losslessCard);
        Grid.SetColumn(losslessSettingsBtn, 1);
        losslessRow.Children.Add(losslessSettingsBtn);
        host.Children.Add(losslessRow);

        // =====================================================================
        // 3) 当前画面状态 2×2 概览卡（对齐 OptiScaler / 性能 卡片）
        // =====================================================================
        var statusStack = new StackPanel { Spacing = 10 };
        var statusHeader = new Grid { ColumnSpacing = 8 };
        statusHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var runColor = isRunning ? Color.FromArgb(0xFF, 0x22, 0xC5, 0x5E) : Color.FromArgb(0xFF, 0x94, 0xA3, 0xB8);
        var runFg = isRunning && light ? Color.FromArgb(0xFF, 0x15, 0x80, 0x3D) : runColor;

        statusHeader.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Border
                {
                    Width = 22, Height = 22,
                    CornerRadius = new CornerRadius(6),
                    Background = new SolidColorBrush(Color.FromArgb(0x24, 0x22, 0xD3, 0xEE)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x22, 0xD3, 0xEE)),
                    BorderThickness = new Thickness(1),
                    Child = new FontIcon
                    {
                        Glyph = "\uE7F4",
                        FontSize = 11.5,
                        Foreground = new SolidColorBrush(light ? Color.FromArgb(0xFF, 0x0E, 0x74, 0x90) : Color.FromArgb(0xFF, 0x67, 0xE8, 0xF9)),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                },
                new TextBlock
                {
                    Text = "当前画面状态",
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = LauncherPageTheme.Ink,
                    VerticalAlignment = VerticalAlignment.Center
                },
                new Border
                {
                    CornerRadius = badgeRadius,
                    Background = new SolidColorBrush(Color.FromArgb(light ? (byte)0x20 : (byte)0x26, runColor.R, runColor.G, runColor.B)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, runColor.R, runColor.G, runColor.B)),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(6, 1.5, 6, 1.5),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 5,
                        Children =
                        {
                            new Ellipse { Width = 5.5, Height = 5.5, Fill = new SolidColorBrush(runColor), VerticalAlignment = VerticalAlignment.Center },
                            new TextBlock
                            {
                                Text = isRunning ? "游戏运行中" : "未启动",
                                FontSize = 10,
                                FontWeight = FontWeights.SemiBold,
                                Foreground = new SolidColorBrush(runFg)
                            }
                        }
                    }
                }
            }
        });
        Grid.SetColumn(scopePill, 1);
        statusHeader.Children.Add(scopePill);
        statusStack.Children.Add(statusHeader);

        var metricGrid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        metricGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metricGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metricGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        metricGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var backendVal = state is null ? "检测中…" : (state.Supported ? state.BackendName : "不可用");
        var monitorVal = state?.MonitorName is { Length: > 0 } m ? m : "未检测到";
        var hdrVal = hdr is null
            ? "检测中…"
            : hdr.Supported
                ? $"{(hdr.Enabled ? "已开启" : "已关闭")} · {hdr.ColorModeLabel}{(hdr.BitsPerChannel > 0 ? $" {hdr.BitsPerChannel}-bit" : "")}"
                : $"不支持 · {hdr.ColorModeLabel}{(hdr.BitsPerChannel > 0 ? $" {hdr.BitsPerChannel}-bit" : "")}";
        var customSummaryVal = !hasAnyCustom
            ? "未自定义（沿用系统）"
            : BuildCompactPresetSummary(profile, overrideCount);

        var m1 = BuildDisplayMetricTile("显卡后端", "\uE950", backendVal, tileRadius);
        var m2 = BuildDisplayMetricTile("目标显示器", "\uE7F4", monitorVal, tileRadius);
        var m3 = BuildDisplayMetricTile("HDR 能力", "\uE706", hdrVal, tileRadius);
        var m4 = BuildDisplayMetricTile("预设范围", "\uE7FC", customSummaryVal, tileRadius);

        metricGrid.Children.Add(m1);
        Grid.SetColumn(m2, 1); metricGrid.Children.Add(m2);
        Grid.SetRow(m3, 1); metricGrid.Children.Add(m3);
        Grid.SetRow(m4, 1); Grid.SetColumn(m4, 1); metricGrid.Children.Add(m4);
        statusStack.Children.Add(metricGrid);

        host.Children.Add(CreateDetailCard(statusStack));

        // =====================================================================
        // 4) 色彩与画面调整区（2 列精致卡片格 + 左侧 3px 强调条）
        // =====================================================================
        var sectionHeaderRow = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 2, 0, 0) };
        sectionHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        sectionHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        sectionHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sectionHeaderRow.Children.Add(CreateSectionHeader("画面调整", "\uE790"));

        Grid.SetColumn(countPill, 1);
        sectionHeaderRow.Children.Add(countPill);

        var scopeTip = new TextBlock
        {
            Text = isRunning ? "当前调整实时生效 · 退出恢复" : "仅对本游戏生效 · 不会改动桌面",
            FontSize = 10.5,
            Foreground = LauncherPageTheme.MutedInk,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(scopeTip, 2);
        sectionHeaderRow.Children.Add(scopeTip);
        host.Children.Add(sectionHeaderRow);

        var adjustStack = new StackPanel { Spacing = 8 };
        if (state is null)
        {
            adjustStack.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Padding = new Thickness(2, 10, 2, 10),
                Children =
                {
                    new ProgressRing { IsActive = true, Width = 18, Height = 18 },
                    new TextBlock
                    {
                        Text = "正在检测当前显卡驱动支持的显示调整项…",
                        FontSize = 12,
                        Foreground = LauncherPageTheme.MutedInk,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            });
        }
        else if (!state.Supported || state.Controls.Length == 0)
        {
            adjustStack.Children.Add(new Border
            {
                Background = LauncherPageTheme.Surface,
                BorderBrush = LauncherPageTheme.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = tileRadius,
                Padding = new Thickness(12, 11, 12, 11),
                Child = new TextBlock
                {
                    Text = $"当前显卡驱动暂未提供可调显示项：{state.Message}",
                    FontSize = 12,
                    Foreground = LauncherPageTheme.MutedInk,
                    TextWrapping = TextWrapping.Wrap
                }
            });
        }
        else
        {
            var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var controls = state.Controls;
            var rows = (controls.Length + 1) / 2;
            for (var r = 0; r < rows; r++)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            for (var i = 0; i < controls.Length; i++)
            {
                var tile = BuildDisplayControlTile(game.Id, state.BackendId, controls[i], profile, tileRadius, badgeRadius, RefreshHeaderState);
                var rowIdx = i / 2;
                var colIdx = i % 2;
                Grid.SetRow(tile, rowIdx);
                Grid.SetColumn(tile, colIdx);
                if (controls.Length % 2 == 1 && i == controls.Length - 1)
                    Grid.SetColumnSpan(tile, 2);
                grid.Children.Add(tile);
            }
            adjustStack.Children.Add(grid);
        }

        adjustStack.Children.Add(new TextBlock
        {
            Text = isRunning
                ? "当前游戏正在运行：调整会即时生效，退出游戏或切回桌面后自动恢复原值。手柄左右方向键可微调。"
                : "默认仅对当前游戏生效：未启动游戏时修改不会影响桌面显示，进入此游戏后自动应用，退出后自动恢复。",
            FontSize = 11,
            LineHeight = 16,
            Foreground = LauncherPageTheme.MutedInk,
            Opacity = 0.84,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 2, 2, 0)
        });

        host.Children.Add(CreateDetailCard(adjustStack));
        return resetBtn;
    }

    private static string BuildResetSubtext(GameDisplayProfile profile, int overrideCount)
    {
        var parts = new List<string>();
        if (profile.AutoHdr) parts.Add("自动 HDR");
        if (profile.AutoLossless) parts.Add("小黄鸭");
        if (overrideCount > 0) parts.Add($"{overrideCount} 项画质");
        return parts.Count == 0
            ? "当前已是默认 · 仅对本游戏生效"
            : $"已设置 {string.Join(" + ", parts)} · 点击清空";
    }

    private static string BuildCompactPresetSummary(GameDisplayProfile profile, int overrideCount)
    {
        var parts = new List<string>();
        if (overrideCount > 0) parts.Add($"{overrideCount} 项画质");
        if (profile.AutoHdr) parts.Add("HDR");
        if (profile.AutoLossless) parts.Add("小黄鸭");
        return parts.Count == 0 ? "未自定义（沿用系统）" : string.Join(" + ", parts);
    }

    private static Border BuildDisplayToggleCard(
        string iconGlyph,
        Color iconColor,
        string title,
        string badgeText,
        Color badgeColor,
        string subtitle,
        UIElement rightControls,
        CornerRadius badgeRadius,
        bool light,
        Thickness? padding = null,
        double minHeight = 0)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconBox = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(Color.FromArgb(light ? (byte)0x20 : (byte)0x28, iconColor.R, iconColor.G, iconColor.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, iconColor.R, iconColor.G, iconColor.B)),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon
            {
                Glyph = iconGlyph,
                FontSize = 16,
                Foreground = new SolidColorBrush(iconColor),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        grid.Children.Add(iconBox);

        var titleLine = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            Children =
            {
                new TextBlock
                {
                    Text = title,
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = LauncherPageTheme.Ink,
                    VerticalAlignment = VerticalAlignment.Center
                },
                new Border
                {
                    CornerRadius = badgeRadius,
                    Background = new SolidColorBrush(Color.FromArgb(light ? (byte)0x1E : (byte)0x24, badgeColor.R, badgeColor.G, badgeColor.B)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, badgeColor.R, badgeColor.G, badgeColor.B)),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(6, 1, 6, 1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = badgeText,
                        FontSize = 9.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(badgeColor)
                    }
                }
            }
        };

        var textCol = new StackPanel
        {
            Spacing = 2.5,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                titleLine,
                new TextBlock
                {
                    Text = subtitle,
                    FontSize = 11.5,
                    Foreground = LauncherPageTheme.MutedInk,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            }
        };
        Grid.SetColumn(textCol, 1);
        grid.Children.Add(textCol);

        Grid.SetColumn((FrameworkElement)rightControls, 2);
        grid.Children.Add(rightControls);

        var card = CreateDetailCard(grid);
        if (padding is { } p) card.Padding = p;
        if (minHeight > 0) card.MinHeight = minHeight;
        return card;
    }

    private static Border BuildDisplayMetricTile(string label, string glyph, string value, CornerRadius radius)
    {
        return new Border
        {
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = radius,
            Padding = new Thickness(10, 8, 10, 8),
            Child = new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 5,
                        Children =
                        {
                            new FontIcon { Glyph = glyph, FontSize = 10.5, Foreground = LauncherPageTheme.MutedInk, VerticalAlignment = VerticalAlignment.Center },
                            new TextBlock { Text = label, FontSize = 10.5, Foreground = LauncherPageTheme.MutedInk, VerticalAlignment = VerticalAlignment.Center }
                        }
                    },
                    new TextBlock
                    {
                        Text = value,
                        FontSize = 12.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = LauncherPageTheme.Ink,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    }
                }
            }
        };
    }

    private Border BuildDisplayControlTile(
        Guid gameId,
        string backendId,
        GpuDisplayService.ControlSpec spec,
        GameDisplayProfile profile,
        CornerRadius tileRadius,
        CornerRadius badgeRadius,
        Action onChanged)
    {
        var saved = profile.GetValue(spec.Kind);
        var hasOverride = saved.HasValue;
        var initialValue = Math.Clamp(saved ?? spec.Default, spec.Min, spec.Max);

        var leftBar = new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(1.5),
            Background = LauncherPageTheme.Accent,
            Margin = new Thickness(0, 6, 0, 6),
            HorizontalAlignment = HorizontalAlignment.Left,
            Opacity = hasOverride ? 1.0 : 0.0
        };

        var valueText = new TextBlock
        {
            Text = FormatDisplayValue(initialValue, spec.Unit),
            FontSize = 12.5,
            FontWeight = FontWeights.Bold,
            Foreground = hasOverride ? LauncherPageTheme.Accent : LauncherPageTheme.Ink,
            VerticalAlignment = VerticalAlignment.Center
        };

        var resetBtn = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            Content = new FontIcon { Glyph = "\uE7A7", FontSize = 10, Foreground = LauncherPageTheme.MutedInk },
            Width = 22,
            Height = 22,
            Padding = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
            CornerRadius = badgeRadius,
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            IsEnabled = hasOverride,
            Opacity = hasOverride ? 1.0 : 0.35
        };
        AutomationProperties.SetName(resetBtn, $"重置{spec.Label}");
        ToolTipService.SetToolTip(resetBtn, $"恢复{spec.Label}为默认（{FormatDisplayValue(spec.Default, spec.Unit)}）");

        var top = new Grid { ColumnSpacing = 6 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var labelRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new FontIcon
                {
                    Glyph = GlyphForDisplayControl(spec.Kind),
                    FontSize = 12,
                    Foreground = hasOverride ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk,
                    VerticalAlignment = VerticalAlignment.Center
                },
                new TextBlock
                {
                    Text = spec.Label,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = LauncherPageTheme.Ink,
                    VerticalAlignment = VerticalAlignment.Center
                },
                new Border
                {
                    CornerRadius = badgeRadius,
                    Background = LauncherPageTheme.Card,
                    BorderBrush = LauncherPageTheme.Border,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(4.5, 0.5, 4.5, 0.5),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = spec.SourceBadge,
                        FontSize = 9,
                        Foreground = LauncherPageTheme.MutedInk
                    }
                }
            }
        };
        var iconEl = (FontIcon)labelRow.Children[0];
        top.Children.Add(labelRow);
        Grid.SetColumn(valueText, 1);
        top.Children.Add(valueText);
        Grid.SetColumn(resetBtn, 2);
        top.Children.Add(resetBtn);

        var slider = new Slider
        {
            Minimum = spec.Min,
            Maximum = spec.Max,
            StepFrequency = spec.Step,
            SmallChange = spec.Step,
            LargeChange = Math.Max(spec.Step, (spec.Max - spec.Min) / 10),
            Value = initialValue,
            IsThumbToolTipEnabled = false,
            Margin = new Thickness(0, -2, 0, -4)
        };
        AutomationProperties.SetName(slider, spec.Label);
        ToolTipService.SetToolTip(slider, spec.Description);

        var rangeRow = new Grid();
        rangeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rangeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rangeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rangeRow.Children.Add(new TextBlock
        {
            Text = FormatDisplayValue(spec.Min, spec.Unit),
            FontSize = 9.5,
            Foreground = LauncherPageTheme.MutedInk,
            Opacity = 0.65
        });
        var defText = new TextBlock
        {
            Text = $"默认 {FormatDisplayValue(spec.Default, spec.Unit)}",
            FontSize = 9.5,
            Foreground = LauncherPageTheme.MutedInk,
            Opacity = 0.72,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        Grid.SetColumn(defText, 1);
        rangeRow.Children.Add(defText);
        var maxText = new TextBlock
        {
            Text = FormatDisplayValue(spec.Max, spec.Unit),
            FontSize = 9.5,
            Foreground = LauncherPageTheme.MutedInk,
            Opacity = 0.65,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        Grid.SetColumn(maxText, 2);
        rangeRow.Children.Add(maxText);

        var cardBorder = new Border
        {
            Background = hasOverride ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface,
            BorderBrush = hasOverride ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = tileRadius
        };

        var inner = new StackPanel
        {
            Spacing = 2,
            Padding = new Thickness(11, 8, 10, 7),
            Children = { top, slider, rangeRow }
        };
        var shell = new Grid();
        shell.Children.Add(leftBar);
        shell.Children.Add(inner);
        cardBorder.Child = shell;

        var suppressEvent = false;
        void ApplyVisualAndSave(int val, bool isCustom)
        {
            valueText.Text = FormatDisplayValue(val, spec.Unit);
            valueText.Foreground = isCustom ? LauncherPageTheme.Accent : LauncherPageTheme.Ink;
            iconEl.Foreground = isCustom ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
            leftBar.Opacity = isCustom ? 1.0 : 0.0;
            cardBorder.Background = isCustom ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            cardBorder.BorderBrush = isCustom ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
            resetBtn.IsEnabled = isCustom;
            resetBtn.Opacity = isCustom ? 1.0 : 0.35;

            SaveDisplayProfile(gameId, p =>
            {
                var updated = p.WithValue(spec.Kind, isCustom ? val : null);
                return isCustom ? updated with { Backend = backendId } : updated;
            }, debounceSync: isCustom);
            onChanged();
        }

        slider.ValueChanged += (_, e) =>
        {
            if (suppressEvent) return;
            var val = (int)Math.Round(e.NewValue);
            ApplyVisualAndSave(val, isCustom: true);
        };

        resetBtn.Click += (_, _) =>
        {
            suppressEvent = true;
            slider.Value = spec.Default;
            suppressEvent = false;
            ApplyVisualAndSave(spec.Default, isCustom: false);
        };

        _displaySliderSteppers[slider] = delta =>
        {
            var next = Math.Clamp((int)Math.Round(slider.Value) + delta * spec.Step, spec.Min, spec.Max);
            if (next == (int)Math.Round(slider.Value)) return;
            slider.Value = next;
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
        };

        return cardBorder;
    }

    private static string GlyphForDisplayControl(DisplayAdjustmentKind kind) => kind switch
    {
        DisplayAdjustmentKind.Brightness => "\uE706",
        DisplayAdjustmentKind.Contrast => "\uE793",
        DisplayAdjustmentKind.Saturation => "\uE790",
        DisplayAdjustmentKind.Hue => "\uE7AD",
        DisplayAdjustmentKind.Temperature => "\uE9CA",
        DisplayAdjustmentKind.Sharpness => "\uE773",
        DisplayAdjustmentKind.Gamma => "\uE9D9",
        _ => "\uE790"
    };

    private static string FormatDisplayValue(int value, string unit) =>
        string.IsNullOrEmpty(unit) ? value.ToString() : $"{value}{unit}";
}
