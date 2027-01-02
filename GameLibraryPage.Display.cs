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
    private readonly SemaphoreSlim _displayProfileSaveGate = new(1, 1);
    private CancellationTokenSource? _displayProfileSaveDebounceCts;
    private (Guid GameId, GameDisplayProfile Profile)? _pendingDisplayProfileSave;
    private bool? _displayLosslessInstalledCache;
    private SolidColorBrush? _displayLosslessActiveBorderBrush;

    private void OnDisplaySectionActivated()
    {
        if (_game is not { } game) return;
        if (_displayState is null || _displayLoadedGameId != game.Id)
            _ = RefreshDisplayStateAsync(game.Id, rebuildOnComplete: true);
    }

    private void ScheduleRebuildDisplaySectionOnly(bool focusContent = false, bool resetScroll = false)
    {
        if (_displayRebuildQueued) return;
        _displayRebuildQueued = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            _displayRebuildQueued = false;
            RebuildDisplaySectionOnly(focusContent, resetScroll);
        });
    }

    private void RebuildDisplaySectionOnly(bool focusContent = false, bool resetScroll = false)
    {
        _displayRebuildQueued = false;
        var index = FindDetailSectionIndex(GameLibraryCardIds.Display);
        if (_game is not { } game || index < 0) return;

        var section = _detailSections[index];
        if (!section.IsBuilt && _detailSection != index) return;
        var keepScroll = resetScroll ? 0 : section.View.VerticalOffset;
        var wasOnDisplayContent = _detailSection == index && !_detailCursorOnNavBar;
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
        var currentTheme = SettingsService.Current.EffectiveTileTheme;
        GameThemeVisuals.ApplyPanelDetailsTo(body, currentTheme);
        GameThemeVisuals.ApplyTypography(body, currentTheme);
        section.View.Content = body;
        if (resetScroll)
        {
            section.View.ChangeView(null, 0, null, disableAnimation: true);
        }
        else if (keepScroll > 0)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (ReferenceEquals(section.View.Content, body))
                    section.View.ChangeView(null, keepScroll, null, disableAnimation: true);
            });
        }
        if ((focusContent || wasOnDisplayContent) && _detailSection == index)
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
            if (rebuildOnComplete)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_game is not { } currentGame) return;
                    _displayLoadedGameId = currentGame.Id;
                    if (!_displayLosslessSettingsOpen)
                        RebuildDisplaySectionOnly(focusContent: CurrentDetailCardId == GameLibraryCardIds.Display && !_detailCursorOnNavBar);
                });
            }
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
            var idx = _games.FindIndex(g => g.Id == gameId);
            var current = idx >= 0 ? _games[idx] : (_game?.Id == gameId ? _game : null);
            if (current is null) return;

            var existing = current.Profile.DisplayProfile ?? new GameDisplayProfile();
            var next = edit(existing);
            // 默认即按游戏生效：只要存在任意自定义色彩项即视为启用
            next = next with { Enabled = next.HasColorOverrides };
            var updatedEntry = current with { Profile = current.Profile with { DisplayProfile = next } };

            if (idx >= 0) _games[idx] = updatedEntry;
            if (_game?.Id == gameId) _game = updatedEntry;
            GameLibrarySessions.Update(_games);

            if (_pendingDisplayProfileSave is { } prevPending && prevPending.GameId != gameId)
                _ = Task.Run(() => WriteDisplayProfileAsync(prevPending.GameId, prevPending.Profile));
            _pendingDisplayProfileSave = (gameId, next);
            CancelDisplayProfileSaveDebounce();
            if (debounceSync)
            {
                var cts = new CancellationTokenSource();
                _displayProfileSaveDebounceCts = cts;
                var token = cts.Token;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(220, token).ConfigureAwait(false);
                        await WriteDisplayProfileAsync(gameId, next).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { }
                });
            }
            else
            {
                _ = Task.Run(() => WriteDisplayProfileAsync(gameId, next));
            }

            // 严格仅对当前游戏生效：未运行时绝不改动桌面显示；仅在该游戏运行时同步应用
            if (_heroGameRunning && _game?.Id == gameId)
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

    private void CancelDisplayProfileSaveDebounce()
    {
        var prev = Interlocked.Exchange(ref _displayProfileSaveDebounceCts, null);
        if (prev is null) return;
        try { prev.Cancel(); }
        catch { }
        finally { prev.Dispose(); }
    }

    private void FlushPendingDisplayProfileSave()
    {
        CancelDisplayProfileSaveDebounce();
        var pending = _pendingDisplayProfileSave;
        _pendingDisplayProfileSave = null;
        if (pending is { } p)
            _ = Task.Run(() => WriteDisplayProfileAsync(p.GameId, p.Profile));
    }

    private async Task WriteDisplayProfileAsync(Guid gameId, GameDisplayProfile profile)
    {
        await _displayProfileSaveGate.WaitAsync().ConfigureAwait(false);
        try
        {
            GameLibraryStore.Update(gameId, current =>
                current with { Profile = current.Profile with { DisplayProfile = profile } });
            if (_pendingDisplayProfileSave is { } pending
                && pending.GameId == gameId
                && ReferenceEquals(pending.Profile, profile))
            {
                _pendingDisplayProfileSave = null;
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[画面] 写入画面预设失败：{ex.Message}");
        }
        finally
        {
            _displayProfileSaveGate.Release();
        }
    }

    private void QueueDisplaySync(GameLibraryEntry game)
    {
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        var prev = Interlocked.Exchange(ref _displaySyncCts, cts);
        if (prev is not null)
        {
            try { prev.Cancel(); }
            catch { }
            finally { prev.Dispose(); }
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(120, token).ConfigureAwait(false);
                if (token.IsCancellationRequested) return;
                await GameDisplaySession.SyncRunningGameAsync(game).ConfigureAwait(false);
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
            var settingsHost = CreateDetailContentStack(subView: true);
            var settingsPrimary = BuildDisplayLosslessSettingsPage(settingsHost, game);
            body.Children.Add(settingsHost);
            return settingsPrimary;
        }
        body.Children.Add(BuildCompactHeroStrip(game));
        var content = CreateDetailContentStack();
        var primary = BuildDisplayCard(content, game);
        body.Children.Add(content);
        return primary;
    }

    private Control BuildDisplayCard(StackPanel host, GameLibraryEntry game)
    {
        var latest = _games.Find(g => g.Id == game.Id) ?? game;
        var profile = latest.Profile.DisplayProfile ?? new GameDisplayProfile();
        var state = _displayState;
        if (!_deferSummonWork && !_prewarmingGameDetail && state is null && !_displayProbing)
            _ = RefreshDisplayStateAsync(game.Id, rebuildOnComplete: true);

        var theme = SettingsService.Current.EffectiveTileTheme;
        var light = LauncherAppearance.UsesLightPages(theme);
        var actionRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 8));
        var badgeRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 5));
        var tileRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 9));
        var iconRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 8));
        var cardCorner = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 12));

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
        var losslessInstalled = _displayLosslessInstalledCache ?? false;
        var losslessActiveBorder = _displayLosslessActiveBorderBrush ??= new SolidColorBrush(Color.FromArgb(0x99, 0xFB, 0xBF, 0x24));
        var tileResetActions = new List<Action>();
        var suppressToggleEvents = false;
        ToggleSwitch? hdrToggleRef = null;
        ToggleSwitch? losslessToggleRef = null;
        Action? refreshHeaderRef = null;

        // =====================================================================
        // 1) 顶部主操作栏：恢复默认 + 显卡驱动软件（46px 立体描边，对齐 Opti / MOD 卡片）
        // =====================================================================
        var topRow = new Grid { ColumnSpacing = 8 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var resetTitleText = new TextBlock
        {
            Text = hasAnyCustom ? "恢复默认画面" : "当前为默认画面",
            FontSize = 13.8,
            FontWeight = FontWeights.SemiBold,
            Foreground = hasAnyCustom ? LauncherPageTheme.OnAccent : LauncherPageTheme.MutedInk,
            VerticalAlignment = VerticalAlignment.Center
        };
        var resetIcon = new FontIcon
        {
            Glyph = hasAnyCustom ? "\uE777" : "\uE73E",
            FontSize = 13.5,
            Foreground = hasAnyCustom ? LauncherPageTheme.OnAccent : LauncherPageTheme.MutedInk,
            VerticalAlignment = VerticalAlignment.Center
        };
        var resetSubText = new TextBlock
        {
            Text = BuildResetSubtext(profile, overrideCount),
            FontSize = 10.4,
            Foreground = hasAnyCustom ? LauncherPageTheme.OnAccent : LauncherPageTheme.MutedInk,
            Opacity = hasAnyCustom ? 0.88 : 0.78,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var resetBtn = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            MinHeight = 46,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            CornerRadius = actionRadius,
            Padding = new Thickness(12, 5, 12, 5),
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
            suppressToggleEvents = true;
            try
            {
                if (hdrToggleRef is not null) hdrToggleRef.IsOn = false;
                if (losslessToggleRef is not null) losslessToggleRef.IsOn = false;
                foreach (var resetTile in tileResetActions)
                    resetTile();
            }
            finally { suppressToggleEvents = false; }

            SaveDisplayProfile(game.Id, _ => new GameDisplayProfile());
            refreshHeaderRef?.Invoke();
            SetStatus("已恢复本游戏默认画面设置");
            if (ReferenceEquals(_detailCursor, resetBtn) && hdrToggleRef is not null)
                SetDetailCursor(hdrToggleRef, scrollIntoView: false);
        };
        topRow.Children.Add(resetBtn);

        var (vendorLabel, vendorAccent) = GetGpuVendorVisual(state?.BackendId, state?.VendorLabel);
        var driverBtn = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            Height = 46,
            MinWidth = 78,
            Padding = new Thickness(11, 0, 11, 0),
            CornerRadius = actionRadius,
            Background = LauncherPageTheme.Card,
            Foreground = LauncherPageTheme.Ink,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1, 1, 1, 2),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = "\uE7F4", FontSize = 13.5, Foreground = new SolidColorBrush(vendorAccent) },
                    new TextBlock { Text = vendorLabel, FontSize = 12.6, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Ink }
                }
            }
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
        var backendIdSnapshot = state?.BackendId;
        var vendorLabelSnapshot = state?.VendorLabel;
        driverBtn.Click += async (_, _) =>
        {
            var res = await Task.Run(() => GpuDisplayService.OpenDriverSoftware(backendIdSnapshot, vendorLabelSnapshot));
            if (_game?.Id == game.Id)
                SetStatus(res.Message);
        };
        Grid.SetColumn(driverBtn, 1);
        topRow.Children.Add(driverBtn);
        host.Children.Add(topRow);

        // =====================================================================
        // 2) 自动增强开关组：自动 HDR + 小黄鸭插帧（统一高度与主题切角，开启高亮边框）
        // =====================================================================
        var countPillText = new TextBlock
        {
            Text = overrideCount > 0 ? $"{overrideCount} 项已调" : "默认",
            FontSize = 10.2,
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

        var presetTileValueText = new TextBlock
        {
            Text = BuildCompactPresetSummary(profile, overrideCount),
            FontSize = 12.4,
            FontWeight = FontWeights.SemiBold,
            Foreground = hasAnyCustom ? LauncherPageTheme.Accent : LauncherPageTheme.Ink,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        Border? hdrCardRef = null;
        Border? losslessCardRef = null;

        void RefreshHeaderState()
        {
            var latestProfile = (_games.Find(g => g.Id == game.Id) ?? game).Profile.DisplayProfile ?? new GameDisplayProfile();
            var n = CountDisplayOverrides(latestProfile);
            var any = n > 0 || latestProfile.AutoHdr || latestProfile.AutoLossless;

            resetBtn.IsEnabled = any;
            resetBtn.Background = any ? LauncherPageTheme.Accent : LauncherPageTheme.Card;
            var resetRestBorder = any ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
            resetBtn.BorderBrush = resetRestBorder;
            RestControlBorders.Remove(resetBtn);
            RestControlBorders.Add(resetBtn, new RestBorder(resetRestBorder, resetBtn.BorderThickness));
            resetIcon.Glyph = any ? "\uE777" : "\uE73E";
            resetIcon.Foreground = any ? LauncherPageTheme.OnAccent : LauncherPageTheme.MutedInk;
            resetTitleText.Text = any ? "恢复默认画面" : "当前为默认画面";
            resetTitleText.Foreground = any ? LauncherPageTheme.OnAccent : LauncherPageTheme.MutedInk;
            resetSubText.Text = BuildResetSubtext(latestProfile, n);
            resetSubText.Foreground = any ? LauncherPageTheme.OnAccent : LauncherPageTheme.MutedInk;
            resetSubText.Opacity = any ? 0.88 : 0.78;

            countPillText.Text = n > 0 ? $"{n} 项已调" : "默认";
            countPillText.Foreground = n > 0 ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
            countPill.Background = n > 0 ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            countPill.BorderBrush = n > 0 ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;

            presetTileValueText.Text = BuildCompactPresetSummary(latestProfile, n);
            presetTileValueText.Foreground = any ? LauncherPageTheme.Accent : LauncherPageTheme.Ink;

            if (hdrCardRef is not null)
                hdrCardRef.BorderBrush = latestProfile.AutoHdr ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
            if (losslessCardRef is not null)
                losslessCardRef.BorderBrush = latestProfile.AutoLossless ? losslessActiveBorder : LauncherPageTheme.Border;
        }
        refreshHeaderRef = RefreshHeaderState;

        // 开关卡 1：自动 HDR
        var hdrColor = hdrSupported
            ? Color.FromArgb(0xFF, 0x22, 0xC5, 0x5E)
            : Color.FromArgb(0xFF, 0xF5, 0x9E, 0x0B);
        var hdrIconColor = hdrSupported
            ? Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8)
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
        hdrToggleRef = hdrToggle;
        AutomationProperties.SetName(hdrToggle, "自动开启 HDR");
        hdrToggle.Toggled += (_, _) =>
        {
            if (suppressToggleEvents) return;
            var on = hdrToggle.IsOn;
            SaveDisplayProfile(game.Id, p => p with { AutoHdr = on });
            SetStatus(on ? "已为本游戏开启自动 HDR（进游戏开启，关游戏关闭）" : "已关闭本游戏的自动 HDR");
            RefreshHeaderState();
        };

        var hdrGlyphVisual = new TextBlock
        {
            Text = "HDR",
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(hdrIconColor),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var hdrRow = BuildDisplayToggleCard(
            iconElement: hdrGlyphVisual,
            iconColor: hdrIconColor,
            iconRadius: iconRadius,
            title: "自动 HDR",
            badgeText: hdr is null ? "检测中" : (hdrSupported ? (hdr.Enabled ? "已开启" : "支持") : "SDR 面板"),
            badgeColor: hdrColor,
            subtitle: hdrSupported
                ? "进游戏自动开 HDR，退游戏自动关闭"
                : "当前为 SDR 屏；外接 HDR 屏时自动生效",
            rightControls: hdrToggle,
            badgeRadius: badgeRadius,
            light: light,
            padding: new Thickness(13, 12, 13, 12),
            minHeight: 66);
        if (profile.AutoHdr) hdrRow.BorderBrush = LauncherPageTheme.AccentBorder;
        hdrCardRef = hdrRow;
        host.Children.Add(hdrRow);

        // 开关卡 2：小黄鸭插帧（定制小黄鸭矢量图标 + 右侧对齐参数按钮）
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
        losslessToggleRef = losslessToggle;
        AutomationProperties.SetName(losslessToggle, "自动开启小黄鸭插帧");
        losslessToggle.Toggled += (_, _) =>
        {
            if (suppressToggleEvents) return;
            var on = losslessToggle.IsOn;
            SaveDisplayProfile(game.Id, p => p with { AutoLossless = on });
            SetStatus(on
                ? (losslessInstalled ? "已为本游戏开启自动小黄鸭插帧" : "已开启自动小黄鸭插帧（请点右侧「参数」指定安装路径）")
                : "已关闭本游戏的自动小黄鸭插帧");
            RefreshHeaderState();
        };

        var losslessBadgeColor = losslessInstalled
            ? Color.FromArgb(0xFF, 0x22, 0xC5, 0x5E)
            : Color.FromArgb(0xFF, 0x94, 0xA3, 0xB8);
        Border? losslessBadgeBorder = null;
        TextBlock? losslessBadgeText = null;
        var losslessUsesFrayxel = LosslessScalingService.UsesFrayxel(losslessWidget);
        var losslessReadyLabel = losslessUsesFrayxel ? "内置就绪" : "已安装";
        var losslessMissingLabel = losslessUsesFrayxel ? "运行时缺失" : "未检测到";
        var frayxelColor = Color.FromArgb(0xFF, 0x29, 0xE8, 0xCE);
        var losslessCard = BuildDisplayToggleCard(
            iconElement: losslessUsesFrayxel ? CreateFrayxelIcon(22) : CreateLosslessDuckIcon(22),
            iconColor: losslessUsesFrayxel ? frayxelColor : duckColor,
            iconRadius: iconRadius,
            title: losslessUsesFrayxel ? "Frayxel 插帧" : "小黄鸭插帧",
            badgeText: _displayLosslessInstalledCache.HasValue ? (losslessInstalled ? losslessReadyLabel : losslessMissingLabel) : "检测中",
            badgeColor: losslessBadgeColor,
            subtitle: losslessUsesFrayxel
                ? "进游戏自动启动内置 Frayxel 开源光流插帧"
                : "进游戏自动启动小黄鸭并开启帧生成",
            rightControls: losslessToggle,
            badgeRadius: badgeRadius,
            light: light,
            padding: new Thickness(13, 12, 13, 12),
            minHeight: 66,
            onBadgeCreated: (b, t) =>
            {
                losslessBadgeBorder = b;
                losslessBadgeText = t;
            });
        if (profile.AutoLossless) losslessCard.BorderBrush = losslessActiveBorder;
        losslessCardRef = losslessCard;

        var losslessWidgetSnapshot = losslessWidget.Clone();
        _ = Task.Run(() => LosslessScalingService.IsInstalled(losslessWidgetSnapshot)).ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully) return;
            var installed = t.Result;
            DispatcherQueue.TryEnqueue(() =>
            {
                _displayLosslessInstalledCache = installed;
                losslessInstalled = installed;
                if (_game?.Id != game.Id || _displayLosslessSettingsOpen || losslessBadgeBorder is null || losslessBadgeText is null)
                    return;
                var c = installed ? Color.FromArgb(0xFF, 0x22, 0xC5, 0x5E) : Color.FromArgb(0xFF, 0x94, 0xA3, 0xB8);
                var fg = LauncherPageTheme.ReadableColor(c);
                losslessBadgeText.Text = installed ? losslessReadyLabel : losslessMissingLabel;
                losslessBadgeText.Foreground = new SolidColorBrush(fg);
                losslessBadgeBorder.Background = new SolidColorBrush(Color.FromArgb(light ? (byte)0x1E : (byte)0x24, c.R, c.G, c.B));
                losslessBadgeBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, fg.R, fg.G, fg.B));
            });
        });

        var losslessSettingsBtn = new Button
        {
            CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 10)),
            Width = 70,
            MinHeight = 66,
            Padding = new Thickness(6, 8, 6, 8),
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1, 1, 1, 2),
            Content = new StackPanel
            {
                Spacing = 3,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new FontIcon
                    {
                        Glyph = "\uE713",
                        FontSize = 15.5,
                        Foreground = LauncherPageTheme.Ink,
                        HorizontalAlignment = HorizontalAlignment.Center
                    },
                    new TextBlock
                    {
                        Text = "参数",
                        FontSize = 11.5,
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
        // 3) 显示输出状态 2×2 仪表盘卡（去重精简，高对比度语义图标）
        // =====================================================================
        var statusStack = new StackPanel { Spacing = 10 };
        var statusHeader = new Grid { ColumnSpacing = 8 };
        statusHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var runColor = isRunning ? Color.FromArgb(0xFF, 0x22, 0xC5, 0x5E) : Color.FromArgb(0xFF, 0x94, 0xA3, 0xB8);
        var runFg = LauncherPageTheme.ReadableColor(runColor);

        statusHeader.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Border
                {
                    Width = 24, Height = 24,
                    CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 6)),
                    Background = new SolidColorBrush(Color.FromArgb(0x24, 0x22, 0xD3, 0xEE)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x22, 0xD3, 0xEE)),
                    BorderThickness = new Thickness(1),
                    Child = new FontIcon
                    {
                        Glyph = "\uE7F4",
                        FontSize = 12,
                        Foreground = new SolidColorBrush(light ? Color.FromArgb(0xFF, 0x0E, 0x74, 0x90) : Color.FromArgb(0xFF, 0x67, 0xE8, 0xF9)),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                },
                new TextBlock
                {
                    Text = "显示输出状态",
                    FontSize = 13.4,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = LauncherPageTheme.Ink,
                    VerticalAlignment = VerticalAlignment.Center
                }
            }
        });

        var runPill = new Border
        {
            CornerRadius = badgeRadius,
            Background = new SolidColorBrush(Color.FromArgb(light ? (byte)0x1E : (byte)0x24, runColor.R, runColor.G, runColor.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, runColor.R, runColor.G, runColor.B)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(7, 2, 7, 2),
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
                        Text = isRunning ? "运行中 · 实时生效" : "未启动 · 仅本游戏",
                        FontSize = 10,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(runFg)
                    }
                }
            }
        };
        Grid.SetColumn(runPill, 1);
        statusHeader.Children.Add(runPill);
        statusStack.Children.Add(statusHeader);

        var metricGrid = new Grid { ColumnSpacing = 7, RowSpacing = 7 };
        metricGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metricGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metricGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        metricGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var backendVal = state is null ? "检测中…" : (state.Supported ? state.BackendName : "不可用");
        var monitorVal = state?.MonitorName is { Length: > 0 } m ? m : "未检测到";
        var hdrVal = hdr is null
            ? "检测中…"
            : hdr.Supported
                ? $"HDR {(hdr.Enabled ? "开" : "关")}{(hdr.BitsPerChannel > 0 ? $" · {hdr.BitsPerChannel}-bit" : "")}"
                : $"{hdr.ColorModeLabel}{(hdr.BitsPerChannel > 0 ? $" · {hdr.BitsPerChannel}-bit" : "")}";

        var m1 = BuildDisplayMetricTile("显卡后端", "\uE950", vendorAccent, backendVal, tileRadius);
        var m2 = BuildDisplayMetricTile("显示器", "\uE7F4", Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8), monitorVal, tileRadius);
        var m3 = BuildDisplayMetricTile("色彩输出", "\uE706", hdrSupported ? Color.FromArgb(0xFF, 0x22, 0xC5, 0x5E) : Color.FromArgb(0xFF, 0x94, 0xA3, 0xB8), hdrVal, tileRadius);
        var m4 = BuildDisplayMetricTile("当前预设", "\uE790", Color.FromArgb(0xFF, 0xA8, 0x79, 0xFF), presetTileValueText, tileRadius);

        metricGrid.Children.Add(m1);
        Grid.SetColumn(m2, 1); metricGrid.Children.Add(m2);
        Grid.SetRow(m3, 1); metricGrid.Children.Add(m3);
        Grid.SetRow(m4, 1); Grid.SetColumn(m4, 1); metricGrid.Children.Add(m4);
        statusStack.Children.Add(metricGrid);

        host.Children.Add(CreateDetailCard(statusStack));

        // =====================================================================
        // 4) 色彩与画面调整区（2 列精致卡片格 + 语义图标色 + 左侧 3px 强调条）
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
            Text = isRunning ? "实时生效 · 退出自动还原" : "进游戏自动应用 · 不影响桌面",
            FontSize = 10.5,
            Foreground = LauncherPageTheme.MutedInk,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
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
                var tile = BuildDisplayControlTile(game.Id, state.BackendId, controls[i], profile, tileRadius, badgeRadius, theme, RefreshHeaderState, out var resetTile);
                tileResetActions.Add(resetTile);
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

        adjustStack.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(2, 2, 2, 0),
            Children =
            {
                new FontIcon
                {
                    Glyph = "\uE946",
                    FontSize = 11,
                    Foreground = LauncherPageTheme.MutedInk,
                    Opacity = 0.72,
                    VerticalAlignment = VerticalAlignment.Center
                },
                new TextBlock
                {
                    Text = "支持手柄左右键精细微调 · 退出游戏自动恢复系统原值",
                    FontSize = 10.8,
                    Foreground = LauncherPageTheme.MutedInk,
                    Opacity = 0.78,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                }
            }
        });

        host.Children.Add(CreateDetailCard(adjustStack));
        return hasAnyCustom ? resetBtn : hdrToggle;
    }

    private static (string Label, Color Accent) GetGpuVendorVisual(string? backendId, string? vendorLabel)
    {
        if (string.Equals(backendId, "amd-adlx", StringComparison.OrdinalIgnoreCase)
            || vendorLabel?.Contains("AMD", StringComparison.OrdinalIgnoreCase) == true)
            return ("AMD", LauncherPageTheme.ReadableColor(Color.FromArgb(0xFF, 0xF8, 0x71, 0x71)));
        if (string.Equals(backendId, "nvidia-nvapi", StringComparison.OrdinalIgnoreCase)
            || vendorLabel?.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) == true)
            return ("NVIDIA", LauncherPageTheme.ReadableColor(Color.FromArgb(0xFF, 0x4A, 0xDE, 0x80)));
        if (string.Equals(backendId, "intel-igcl", StringComparison.OrdinalIgnoreCase)
            || vendorLabel?.Contains("Intel", StringComparison.OrdinalIgnoreCase) == true)
            return ("Intel", LauncherPageTheme.ReadableColor(Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8)));
        return ("驱动", LauncherPageTheme.ReadableColor(Color.FromArgb(0xFF, 0x22, 0xD3, 0xEE)));
    }

    /// <summary>定制小黄鸭（Lossless Scaling）原生矢量图标，清晰耐看且无 SVG 跨窗体 COM 风险。</summary>
    private static UIElement CreateFrayxelIcon(double size = 22) => new Image
    {
        Width = size,
        Height = size,
        Stretch = Stretch.Uniform,
        Source = new Microsoft.UI.Xaml.Media.Imaging.SvgImageSource(new Uri("ms-appx:///Assets/Frayxel.svg"))
    };

    private static UIElement CreateLosslessDuckIcon(double size = 22)
    {
        var canvas = new Canvas { Width = 36, Height = 36 };
        var bodyGold = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xD5, 0x4A));
        var wingGold = new SolidColorBrush(Color.FromArgb(0xFF, 0xF5, 0x9E, 0x0B));
        var beakOrange = new SolidColorBrush(Color.FromArgb(0xFF, 0xFB, 0x92, 0x3C));
        var eyeDark = new SolidColorBrush(Color.FromArgb(0xFF, 0x14, 0x26, 0x2E));

        // 尾羽
        var tail = new Polygon
        {
            Points = new PointCollection
            {
                new Windows.Foundation.Point(26, 19),
                new Windows.Foundation.Point(33, 15.5),
                new Windows.Foundation.Point(30.2, 23)
            },
            Fill = bodyGold
        };
        canvas.Children.Add(tail);

        // 鸭身
        var body = new Ellipse { Width = 20.5, Height = 15, Fill = bodyGold };
        Canvas.SetLeft(body, 9.5);
        Canvas.SetTop(body, 15.5);
        canvas.Children.Add(body);

        // 翅膀点缀
        var wing = new Ellipse { Width = 10.5, Height = 6, Fill = wingGold, Opacity = 0.78 };
        Canvas.SetLeft(wing, 15);
        Canvas.SetTop(wing, 20.5);
        canvas.Children.Add(wing);

        // 鸭嘴
        var beak = new Polygon
        {
            Points = new PointCollection
            {
                new Windows.Foundation.Point(13.5, 11.2),
                new Windows.Foundation.Point(4.5, 13.6),
                new Windows.Foundation.Point(13.5, 16.0)
            },
            Fill = beakOrange
        };
        canvas.Children.Add(beak);

        // 鸭头
        var head = new Ellipse { Width = 12.8, Height = 12.8, Fill = bodyGold };
        Canvas.SetLeft(head, 12.2);
        Canvas.SetTop(head, 6.2);
        canvas.Children.Add(head);

        // 眼睛
        var eye = new Ellipse { Width = 2.6, Height = 2.6, Fill = eyeDark };
        Canvas.SetLeft(eye, 15.6);
        Canvas.SetTop(eye, 10.4);
        canvas.Children.Add(eye);

        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = canvas
        };
    }

    private static string BuildResetSubtext(GameDisplayProfile profile, int overrideCount)
    {
        var parts = new List<string>();
        if (profile.AutoHdr) parts.Add("自动 HDR");
        if (profile.AutoLossless) parts.Add("小黄鸭");
        if (overrideCount > 0) parts.Add($"{overrideCount} 项画质");
        return parts.Count == 0
            ? "未改动任何参数 · 拖动下方滑块即时定制"
            : $"已启用 {string.Join(" + ", parts)} · 点击清空还原";
    }

    private static string BuildCompactPresetSummary(GameDisplayProfile profile, int overrideCount)
    {
        var parts = new List<string>();
        if (overrideCount > 0) parts.Add($"{overrideCount} 项画质");
        if (profile.AutoHdr) parts.Add("HDR");
        if (profile.AutoLossless) parts.Add("小黄鸭");
        return parts.Count == 0 ? "系统默认" : string.Join(" + ", parts);
    }

    private static Border BuildDisplayToggleCard(
        UIElement iconElement,
        Color iconColor,
        CornerRadius iconRadius,
        string title,
        string badgeText,
        Color badgeColor,
        string subtitle,
        UIElement rightControls,
        CornerRadius badgeRadius,
        bool light,
        Thickness? padding = null,
        double minHeight = 0,
        Action<Border, TextBlock>? onBadgeCreated = null)
    {
        var grid = new Grid { ColumnSpacing = 11 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconBox = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = iconRadius,
            Background = new SolidColorBrush(Color.FromArgb(light ? (byte)0x20 : (byte)0x26, iconColor.R, iconColor.G, iconColor.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, iconColor.R, iconColor.G, iconColor.B)),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = iconElement
        };
        grid.Children.Add(iconBox);

        var badgeFg = LauncherPageTheme.ReadableColor(badgeColor);
        var badgeTextBlock = new TextBlock
        {
            Text = badgeText,
            FontSize = 9.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(badgeFg)
        };
        var badgeBorder = new Border
        {
            CornerRadius = badgeRadius,
            Background = new SolidColorBrush(Color.FromArgb(light ? (byte)0x1E : (byte)0x24, badgeColor.R, badgeColor.G, badgeColor.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, badgeFg.R, badgeFg.G, badgeFg.B)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 1, 6, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = badgeTextBlock
        };
        onBadgeCreated?.Invoke(badgeBorder, badgeTextBlock);

        var titleLine = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            Children =
            {
                new TextBlock
                {
                    Text = title,
                    FontSize = 13.6,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = LauncherPageTheme.Ink,
                    VerticalAlignment = VerticalAlignment.Center
                },
                badgeBorder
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
                    FontSize = 11.2,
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

    private static Border BuildDisplayMetricTile(string label, string glyph, Color glyphAccent, string value, CornerRadius radius)
    {
        var valueBlock = new TextBlock
        {
            Text = value,
            FontSize = 12.4,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        ToolTipService.SetToolTip(valueBlock, value);
        return BuildDisplayMetricTile(label, glyph, glyphAccent, valueBlock, radius);
    }

    private static Border BuildDisplayMetricTile(string label, string glyph, Color glyphAccent, TextBlock valueBlock, CornerRadius radius)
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
                            new FontIcon { Glyph = glyph, FontSize = 10.5, Foreground = new SolidColorBrush(glyphAccent), VerticalAlignment = VerticalAlignment.Center },
                            new TextBlock { Text = label, FontSize = 10.4, Foreground = LauncherPageTheme.MutedInk, VerticalAlignment = VerticalAlignment.Center }
                        }
                    },
                    valueBlock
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
        TileTheme theme,
        Action onChanged,
        out Action resetTile)
    {
        var saved = profile.GetValue(spec.Kind);
        var hasOverride = saved.HasValue;
        var initialValue = Math.Clamp(saved ?? spec.Default, spec.Min, spec.Max);
        var controlAccent = AccentColorForDisplayControl(spec.Kind);
        var controlAccentBrush = new SolidColorBrush(controlAccent);
        var customBorderBrush = new SolidColorBrush(Color.FromArgb(0x88, controlAccent.R, controlAccent.G, controlAccent.B));

        var leftBar = new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(GameThemeVisuals.UsesSquareWindowCorners(theme) ? 0 : 1.5),
            Background = controlAccentBrush,
            Margin = new Thickness(0, 6, 0, 6),
            HorizontalAlignment = HorizontalAlignment.Left,
            Opacity = hasOverride ? 1.0 : 0.0
        };

        var valueText = new TextBlock
        {
            Text = FormatDisplayValue(initialValue, spec.Unit),
            FontSize = 12.6,
            FontWeight = FontWeights.Bold,
            Foreground = hasOverride ? controlAccentBrush : LauncherPageTheme.Ink,
            VerticalAlignment = VerticalAlignment.Center
        };

        var resetBtn = new Button
        {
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
            Opacity = hasOverride ? 1.0 : 0.30
        };
        AutomationProperties.SetName(resetBtn, $"重置{spec.Label}");
        ToolTipService.SetToolTip(resetBtn, $"恢复{spec.Label}为默认（{FormatDisplayValue(spec.Default, spec.Unit)}）");

        var top = new Grid { ColumnSpacing = 6 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconEl = new FontIcon
        {
            Glyph = GlyphForDisplayControl(spec.Kind),
            FontSize = 12,
            Foreground = hasOverride ? controlAccentBrush : LauncherPageTheme.MutedInk,
            VerticalAlignment = VerticalAlignment.Center
        };
        var labelRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                iconEl,
                new TextBlock
                {
                    Text = spec.Label,
                    FontSize = 12.6,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = LauncherPageTheme.Ink,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            }
        };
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
        ToolTipService.SetToolTip(slider, $"{spec.Description}（{spec.SourceBadge}）");

        var rangeRow = new Grid();
        rangeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rangeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rangeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rangeRow.Children.Add(new TextBlock
        {
            Text = FormatDisplayValue(spec.Min, spec.Unit),
            FontSize = 9.5,
            Foreground = LauncherPageTheme.MutedInk,
            Opacity = 0.60
        });
        var defText = new TextBlock
        {
            Text = $"默认 {FormatDisplayValue(spec.Default, spec.Unit)}",
            FontSize = 9.5,
            Foreground = LauncherPageTheme.MutedInk,
            Opacity = 0.70,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        Grid.SetColumn(defText, 1);
        rangeRow.Children.Add(defText);
        var maxText = new TextBlock
        {
            Text = FormatDisplayValue(spec.Max, spec.Unit),
            FontSize = 9.5,
            Foreground = LauncherPageTheme.MutedInk,
            Opacity = 0.60,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        Grid.SetColumn(maxText, 2);
        rangeRow.Children.Add(maxText);

        var cardBorder = new Border
        {
            Background = hasOverride ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface,
            BorderBrush = hasOverride ? customBorderBrush : LauncherPageTheme.Border,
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
        void ApplyVisualOnly(int val, bool isCustom)
        {
            valueText.Text = FormatDisplayValue(val, spec.Unit);
            valueText.Foreground = isCustom ? controlAccentBrush : LauncherPageTheme.Ink;
            iconEl.Foreground = isCustom ? controlAccentBrush : LauncherPageTheme.MutedInk;
            leftBar.Opacity = isCustom ? 1.0 : 0.0;
            cardBorder.Background = isCustom ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            cardBorder.BorderBrush = isCustom ? customBorderBrush : LauncherPageTheme.Border;
            resetBtn.IsEnabled = isCustom;
            resetBtn.Opacity = isCustom ? 1.0 : 0.30;
        }

        void ApplyVisualAndSave(int val, bool isCustom)
        {
            ApplyVisualOnly(val, isCustom);

            SaveDisplayProfile(gameId, p =>
            {
                var updated = p.WithValue(spec.Kind, isCustom ? val : null);
                return isCustom ? updated with { Backend = backendId } : updated;
            }, debounceSync: isCustom);
            onChanged();
        }

        resetTile = () =>
        {
            suppressEvent = true;
            try
            {
                slider.Value = spec.Default;
                ApplyVisualOnly(spec.Default, isCustom: false);
            }
            finally { suppressEvent = false; }
        };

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

    private static Color AccentColorForDisplayControl(DisplayAdjustmentKind kind) => LauncherPageTheme.ReadableColor(kind switch
    {
        DisplayAdjustmentKind.Brightness => Color.FromArgb(0xFF, 0xFB, 0xBF, 0x24),
        DisplayAdjustmentKind.Contrast => Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8),
        DisplayAdjustmentKind.Saturation => Color.FromArgb(0xFF, 0xF4, 0x72, 0xB6),
        DisplayAdjustmentKind.Hue => Color.FromArgb(0xFF, 0xC0, 0x84, 0xFC),
        DisplayAdjustmentKind.Temperature => Color.FromArgb(0xFF, 0xFB, 0x92, 0x3C),
        DisplayAdjustmentKind.Sharpness => Color.FromArgb(0xFF, 0x2D, 0xD4, 0xBF),
        DisplayAdjustmentKind.Gamma => Color.FromArgb(0xFF, 0x81, 0x8C, 0xF8),
        _ => Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8)
    });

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
