using System.Diagnostics;
using System.Globalization;
using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;
using Path = System.IO.Path;

namespace GameLocker;

public sealed partial class GameLibraryPage
{
    private bool _optiSettingsOpen;
    private bool _optiBusy;
    private bool _optiPendingRestart;
    private CancellationTokenSource? _optiCts;
    private CancellationTokenSource? _optiSliderDebounceCts;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _optiMonitorTimer;
    private GameOptiState? _currentOptiState;
    private Guid? _optiStateGameId;
    private int _optiOpSeq;
    private bool _optiPollInFlight;
    private int _optiPollSeq;
    private int _optiSyncUpscalerCount;
    private int _optiUpscalerCommitSeq;
    private readonly SemaphoreSlim _optiWriteGate = new(1, 1);
    private int _optiWriteSeq;

    private Button? _optiPrimaryButton;
    private FontIcon? _optiPrimaryGlyph;
    private TextBlock? _optiPrimaryTitle;
    private TextBlock? _optiPrimarySubtext;
    private Button? _optiRestoreButton;
    private Border? _optiStatusBanner;
    private TextBlock? _optiStatusText;
    private ProgressBar? _optiProgressBar;
    private TextBlock? _optiSyncBadgeText;
    private Border? _optiSyncBadgeBorder;
    private Border? _optiFsr4MissingPanel;
    private TextBlock? _optiFsr4MissingTip;
    private TextBlock? _optiFsr4StatusText;

    // 已注入实时状态总览控件引用（修改任一参数后即时刷新，无需重建页面）
    private TextBlock? _optiLiveUpscalerValue;
    private Action? _refreshOptiUpscalerControls;
    private TextBlock? _optiLiveFrameGenValue;
    private TextBlock? _optiLiveSharpnessValue;
    private TextBlock? _optiLiveOverlayValue;
    private TextBlock? _optiLiveApplyBadgeText;
    private Border? _optiLiveApplyBadgeBorder;
    private TextBlock? _optiLiveSyncTipText;
    private Action<bool>? _setOptiRestartVisible;
    private Action<bool>? _syncOptiOverlayToggle;
    private string? _optiPrimaryIdleTitle;

    private sealed record OptiStatusBrushes(
        SolidColorBrush GreenFg,
        SolidColorBrush GreenBg,
        SolidColorBrush GreenBorder,
        SolidColorBrush AmberFg,
        SolidColorBrush AmberBg,
        SolidColorBrush AmberBorder);

    private OptiStatusBrushes? _optiLightStatusBrushes;
    private OptiStatusBrushes? _optiDarkStatusBrushes;

    // 联动引用：开启帧生成时自动把 auto/nofg 切换为通用可用管道并同步下拉框
    private ComboBox? _optiFgInputCombo;
    private ComboBox? _optiFgOutputCombo;
    private bool _optiSuppressComboEvents;

    private OptiStatusBrushes GetOptiStatusBrushes(bool light)
    {
        if (light && _optiLightStatusBrushes is not null) return _optiLightStatusBrushes;
        if (!light && _optiDarkStatusBrushes is not null) return _optiDarkStatusBrushes;
        var green = Color.FromArgb(0xFF, 0x10, 0xB9, 0x81);
        var amber = Color.FromArgb(0xFF, 0xF5, 0x9E, 0x0B);
        var brushes = new OptiStatusBrushes(
            GreenFg: new SolidColorBrush(light ? Color.FromArgb(0xFF, 0x04, 0x78, 0x57) : Color.FromArgb(0xFF, 0x34, 0xD3, 0x99)),
            GreenBg: new SolidColorBrush(Color.FromArgb(light ? (byte)0x20 : (byte)0x2B, green.R, green.G, green.B)),
            GreenBorder: new SolidColorBrush(Color.FromArgb(0x99, green.R, green.G, green.B)),
            AmberFg: new SolidColorBrush(light ? Color.FromArgb(0xFF, 0xB4, 0x53, 0x09) : Color.FromArgb(0xFF, 0xFB, 0xBF, 0x24)),
            AmberBg: new SolidColorBrush(Color.FromArgb(light ? (byte)0x22 : (byte)0x2E, amber.R, amber.G, amber.B)),
            AmberBorder: new SolidColorBrush(Color.FromArgb(0xAA, amber.R, amber.G, amber.B)));
        if (light) _optiLightStatusBrushes = brushes;
        else _optiDarkStatusBrushes = brushes;
        return brushes;
    }

    private void InvalidateOptiNavRows()
    {
        var optiIndex = FindDetailSectionIndex(GameLibraryCardIds.OptiScaler);
        if (optiIndex >= 0 && optiIndex < _detailSections.Length)
            _detailSections[optiIndex].CachedNavRows = null;
    }

    private static DateTime ReadOptiIniWriteTimeUtc(GameOptiState? state)
    {
        if (state is not { IniExists: true, IniPath.Length: > 0 }) return DateTime.MinValue;
        try { return File.Exists(state.IniPath) ? File.GetLastWriteTimeUtc(state.IniPath) : DateTime.MinValue; }
        catch { return DateTime.MinValue; }
    }

    private static async Task<(GameOptiState State, DateTime IniWriteUtc)> LoadOptiStateWithTimestampAsync(GameLibraryEntry game)
    {
        var state = await GameLibraryOptiService.LoadStateAsync(game).ConfigureAwait(false);
        var iniWriteUtc = ReadOptiIniWriteTimeUtc(state);
        return (state, iniWriteUtc);
    }

    private void SetCurrentOptiState(GameOptiState? state, Guid gameId, DateTime? iniWriteUtc = null)
    {
        _currentOptiState = state;
        _optiStateGameId = state is null ? null : gameId;
        if (iniWriteUtc.HasValue)
        {
            _optiLastIniWriteUtc = iniWriteUtc.Value;
        }
        else if (state is { IniExists: true, IniPath.Length: > 0 } captured)
        {
            _ = Task.Run(() => ReadOptiIniWriteTimeUtc(captured)).ContinueWith(t =>
            {
                if (!t.IsCompletedSuccessfully) return;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_game?.Id == gameId && ReferenceEquals(_currentOptiState, captured))
                        _optiLastIniWriteUtc = t.Result;
                });
            });
        }
        else
        {
            _optiLastIniWriteUtc = DateTime.MinValue;
        }
    }

    private static GameLibraryOptiConfig CloneOptiConfig(GameLibraryOptiConfig src) => new()
    {
        TargetExePath = src.TargetExePath,
        Channel = src.Channel,
        VersionTag = src.VersionTag,
        LocalPackage = src.LocalPackage,
        DllName = src.DllName,
        Fsr4Files = src.Fsr4Files,
        Fsr4VersionTag = src.Fsr4VersionTag,
        Menu = src.Menu.Clone()
    };

    private void ResetOptiViewState()
    {
        CancelOptiOperations();
        CancelOptiSliderDebounce();
        StopOptiMonitor();
        _optiSettingsOpen = false;
        _optiBusy = false;
        _optiPendingRestart = false;
        _currentOptiState = null;
        _optiStateGameId = null;
        _optiLastIniWriteUtc = DateTime.MinValue;
        _optiNeedsInitialRefresh = false;
        _optiSyncUpscalerCount = 0;
        _optiUpscalerCommitSeq++;
        _optiPrimaryButton = null;
        _optiPrimaryGlyph = null;
        _optiPrimaryTitle = null;
        _optiPrimarySubtext = null;
        _optiRestoreButton = null;
        _optiStatusBanner = null;
        _optiStatusText = null;
        _optiProgressBar = null;
        _optiSyncBadgeText = null;
        _optiSyncBadgeBorder = null;
        _optiFsr4MissingPanel = null;
        _optiFsr4MissingTip = null;
        _optiFsr4StatusText = null;
        _optiLiveUpscalerValue = null;
        _refreshOptiUpscalerControls = null;
        _optiLiveFrameGenValue = null;
        _optiLiveSharpnessValue = null;
        _optiLiveOverlayValue = null;
        _optiLiveApplyBadgeText = null;
        _optiLiveApplyBadgeBorder = null;
        _optiLiveSyncTipText = null;
        _setOptiRestartVisible = null;
        _syncOptiOverlayToggle = null;
        _optiFgInputCombo = null;
        _optiFgOutputCombo = null;
    }

    private DateTime _optiLastIniWriteUtc;
    private bool _optiNeedsInitialRefresh;

    private void OnOptiSectionActivated()
    {
        if (_game is not { } game || _optiSettingsOpen || _optiBusy) return;
        if (_optiNeedsInitialRefresh)
        {
            _optiNeedsInitialRefresh = false;
            _ = RefreshOptiStateAsync(game, rebuildOnComplete: true);
            return;
        }
        var state = _currentOptiState;
        if (state is null || _optiStateGameId != game.Id || !state.IsInjected) return;
        if (_optiMonitorTimer is null && !string.IsNullOrWhiteSpace(state.ExeName))
            StartOptiMonitor(game);
        else if (_optiMonitorTimer is not null && !_optiMonitorTimer.IsRunning)
            _optiMonitorTimer.Start();

        if (state.IsGameRunning && state.SupportsLiveUpscaler)
            _ = SyncOptiUpscalerAsync(state);

        var opSeq = _optiOpSeq;
        var lastIniWriteUtc = _optiLastIniWriteUtc;
        var exeName = state.ExeName;
        var iniPath = state.IniPath;
        var wasRunning = state.IsGameRunning;
        _ = Task.Run(async () =>
        {
            var running = !string.IsNullOrWhiteSpace(exeName) && OptiScalerService.IsProcessAlive(exeName);
            DateTime iniWrite;
            try { iniWrite = File.Exists(iniPath) ? File.GetLastWriteTimeUtc(iniPath) : DateTime.MinValue; }
            catch { iniWrite = DateTime.MinValue; }
            if (running == wasRunning && iniWrite == lastIniWriteUtc) return;
            var (fresh, freshIniWriteUtc) = await LoadOptiStateWithTimestampAsync(game).ConfigureAwait(false);
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_game?.Id != game.Id || _optiSettingsOpen || _optiBusy || _optiOpSeq != opSeq) return;
                SetCurrentOptiState(fresh, game.Id, freshIniWriteUtc);
                RebuildOptiSectionOnly(focusContent: CurrentDetailCardId == GameLibraryCardIds.OptiScaler && !_detailCursorOnNavBar);
            });
        });
    }

    private void CancelOptiOperations()
    {
        _optiOpSeq++;
        var prev = Interlocked.Exchange(ref _optiCts, null);
        if (prev is null) return;
        try { prev.Cancel(); }
        catch { }
        finally { prev.Dispose(); }
    }

    private void CancelOptiSliderDebounce()
    {
        var prev = Interlocked.Exchange(ref _optiSliderDebounceCts, null);
        if (prev is null) return;
        try { prev.Cancel(); }
        catch { }
        finally { prev.Dispose(); }
    }

    private void StopOptiMonitor()
    {
        _optiPollSeq++;
        _optiPollInFlight = false;
        _optiMonitorTimer?.Stop();
        _optiMonitorTimer = null;
    }

    private void StartOptiMonitor(GameLibraryEntry game)
    {
        StopOptiMonitor();
        if (_currentOptiState is not { IsInjected: true, ExeName.Length: > 0 } state) return;
        var exeName = state.ExeName;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(1000);
        timer.IsRepeating = true;
        timer.Tick += async (_, _) =>
        {
            if (_game?.Id != game.Id || _currentOptiState is null || !_currentOptiState.IsInjected)
            {
                StopOptiMonitor();
                return;
            }
            if (CurrentDetailCardId != GameLibraryCardIds.OptiScaler)
            {
                timer.Stop();
                return;
            }
            if (_optiBusy || _optiPollInFlight) return;
            var pollSeq = ++_optiPollSeq;
            _optiPollInFlight = true;
            try
            {
                var running = await Task.Run(() => OptiScalerService.IsProcessAlive(exeName));
                if (_game?.Id != game.Id || _currentOptiState != state || _optiMonitorTimer != timer || _optiBusy || pollSeq != _optiPollSeq)
                    return;
                if (running && state.IsGameRunning && state.SupportsLiveUpscaler && CurrentDetailCardId == GameLibraryCardIds.OptiScaler && !_optiSettingsOpen)
                    await SyncOptiUpscalerAsync(state);
                if (_game?.Id != game.Id || _currentOptiState != state || _optiMonitorTimer != timer || _optiBusy || pollSeq != _optiPollSeq)
                    return;
                if (running != _currentOptiState.IsGameRunning)
                {
                    if (!running) _optiPendingRestart = false;
                    var (fresh, freshIniUtc) = await LoadOptiStateWithTimestampAsync(game);
                    if (_game?.Id != game.Id || _currentOptiState != state || _optiMonitorTimer != timer || _optiBusy || pollSeq != _optiPollSeq)
                        return;
                    SetCurrentOptiState(fresh, game.Id, freshIniUtc);
                    if (!_optiSettingsOpen && CurrentDetailCardId == GameLibraryCardIds.OptiScaler)
                        RebuildOptiSectionOnly(focusContent: false);
                }
            }
            finally
            {
                if (pollSeq == _optiPollSeq)
                    _optiPollInFlight = false;
            }
        };
        _optiMonitorTimer = timer;
        if (CurrentDetailCardId == GameLibraryCardIds.OptiScaler)
            timer.Start();
    }

    private void OpenOptiSettings()
    {
        if (_game is null || _optiSettingsOpen || _optiBusy) return;
        _optiSettingsOpen = true;
        RebuildOptiSectionOnly(focusContent: true);
    }

    private void CloseOptiSettings()
    {
        if (!_optiSettingsOpen) return;
        _optiSettingsOpen = false;
        RebuildOptiSectionOnly(focusContent: true);
    }

    private Control BuildOptiSection(StackPanel body, GameLibraryEntry game)
    {
        if (_optiSettingsOpen)
        {
            var settingsContent = CreateDetailContentStack(subView: true);
            var settingsPrimary = BuildOptiSettingsPage(settingsContent, game);
            body.Children.Add(settingsContent);
            return settingsPrimary;
        }

        body.Children.Add(BuildCompactHeroStrip(game));
        var content = CreateDetailContentStack();
        var primary = BuildOptiCard(content, game);
        body.Children.Add(content);
        return primary;
    }

    private void RebuildOptiSectionOnly(bool focusContent = true)
    {
        var optiIndex = FindDetailSectionIndex(GameLibraryCardIds.OptiScaler);
        if (_game is not { } game || optiIndex < 0) return;
        var section = _detailSections[optiIndex];
        if (!section.IsBuilt && _detailSection != optiIndex) return;
        if (_detailSection == optiIndex)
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
        section.PrimaryFocusTarget = BuildOptiSection(body, game);
        section.IsBuilt = true;
        section.CachedNavRows = null;
        section.View.Content = body;
        var currentTheme = SettingsService.Current.EffectiveTileTheme;
        GameThemeVisuals.ApplyPanelDetailsTo(body, currentTheme);
        GameThemeVisuals.ApplyTypography(body, currentTheme);
        section.View.ChangeView(null, 0, null, disableAnimation: true);
        if (focusContent && _detailSection == optiIndex) FocusDetailContent();
    }

    /// <summary>标签统一使用方形（极小主题化圆角，拒绝椭圆胶囊）。</summary>
    private static CornerRadius GetOptiSquareBadgeRadius()
    {
        var theme = SettingsService.Current.EffectiveTileTheme;
        return theme switch
        {
            TileTheme.Cyberpunk or TileTheme.PixelArcade or TileTheme.RetroCrt => new CornerRadius(0),
            TileTheme.MechaWorkshop => new CornerRadius(2),
            TileTheme.CrimsonObsidian => new CornerRadius(2.5),
            _ => new CornerRadius(3)
        };
    }

    private static CornerRadius GetOptiControlRadius(double defaultRadius = 8) =>
        new(GameThemeVisuals.PanelCornerRadius(SettingsService.Current.EffectiveTileTheme, defaultRadius));

    // ---- 主卡片：一键注入 / 还原 / 设置 + 已注入状态总览 / 未注入 Wiki + 面板实时同步 ----

    private Control BuildOptiCard(StackPanel card, GameLibraryEntry game)
    {
        _syncOptiOverlayToggle = null;
        var state = _currentOptiState;
        if (state is null || _optiStateGameId != game.Id)
        {
            var cfg = GameLibraryOptiService.LoadConfig(game.Id);
            state = new GameOptiState { Config = cfg, Menu = cfg.Menu.Clone() };
            SetCurrentOptiState(state, game.Id, DateTime.MinValue);
            if (_deferSummonWork || _prewarmingGameDetail)
                _optiNeedsInitialRefresh = true;
            else
            {
                _optiNeedsInitialRefresh = false;
                _ = RefreshOptiStateAsync(game, rebuildOnComplete: true);
            }
        }

        var isInjected = state.IsInjected;
        var canRestore = state.HasBackup;
        var isUnsupported = !isInjected && state.Inspection?.Status == "❌";
        var lightTheme = LauncherAppearance.UsesLightPages(SettingsService.Current.EffectiveTileTheme);
        var dangerInk = new SolidColorBrush(lightTheme
            ? Color.FromArgb(0xFF, 0xB9, 0x1C, 0x1C)
            : Color.FromArgb(0xFF, 0xFC, 0xA5, 0xA5));
        var dangerBg = new SolidColorBrush(lightTheme
            ? Color.FromArgb(0x22, 0xDC, 0x26, 0x26)
            : Color.FromArgb(0x30, 0xEF, 0x44, 0x44));
        var dangerBorder = new SolidColorBrush(lightTheme
            ? Color.FromArgb(0xCC, 0xDC, 0x26, 0x26)
            : Color.FromArgb(0xCC, 0xF8, 0x71, 0x71));

        // 1. 顶部操作行：一键注入 / 已注入 + 还原 + 设置
        var topRow = new Grid { ColumnSpacing = 8 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var primaryGlyph = new FontIcon
        {
            Glyph = isInjected ? "\uE73E" : (isUnsupported ? "\uE7BA" : "\uE8C8"),
            FontSize = 14,
            Foreground = isInjected
                ? LauncherPageTheme.Accent
                : (isUnsupported ? dangerInk : LauncherPageTheme.OnAccent),
            VerticalAlignment = VerticalAlignment.Center
        };
        var primaryTitle = new TextBlock
        {
            Text = isInjected ? "已注入" : "一键注入",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = isInjected
                ? LauncherPageTheme.Ink
                : (isUnsupported ? dangerInk : LauncherPageTheme.OnAccent),
            VerticalAlignment = VerticalAlignment.Center
        };
        var primarySubtext = new TextBlock
        {
            Text = BuildOptiPrimarySubtext(state),
            FontSize = 10.5,
            Foreground = isInjected
                ? LauncherPageTheme.MutedInk
                : (isUnsupported ? dangerInk : LauncherPageTheme.OnAccent),
            Opacity = isInjected ? 0.92 : (isUnsupported ? 0.92 : 0.84),
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var primaryContent = new StackPanel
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
                    Children = { primaryGlyph, primaryTitle }
                },
                primarySubtext
            }
        };
        var actionRadius = GetOptiControlRadius(8);
        var primaryBtn = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            Content = primaryContent,
            MinHeight = 46,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            CornerRadius = actionRadius,
            Background = isInjected
                ? LauncherPageTheme.AccentTint
                : (isUnsupported ? dangerBg : LauncherPageTheme.Accent),
            BorderBrush = isInjected
                ? LauncherPageTheme.Accent
                : (isUnsupported ? dangerBorder : LauncherPageTheme.Accent),
            BorderThickness = new Thickness(1, 1, 1, 2),
            Padding = new Thickness(12, 5, 12, 5)
        };
        AutomationProperties.SetName(primaryBtn, isInjected ? "已注入 OptiScaler（点此重新注入）" : "一键注入 OptiScaler");
        primaryBtn.Click += async (_, _) => await HandleOptiPrimaryClickAsync(game);
        topRow.Children.Add(primaryBtn);

        _optiPrimaryButton = primaryBtn;
        _optiPrimaryGlyph = primaryGlyph;
        _optiPrimaryTitle = primaryTitle;
        _optiPrimarySubtext = primarySubtext;

        var restoreBtn = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new FontIcon
                    {
                        Glyph = "\uE777",
                        FontSize = 13,
                        Foreground = canRestore ? LauncherPageTheme.Ink : LauncherPageTheme.MutedInk
                    },
                    new TextBlock
                    {
                        Text = "还原",
                        FontSize = 13,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = canRestore ? LauncherPageTheme.Ink : LauncherPageTheme.MutedInk
                    }
                }
            },
            Height = 46,
            MinWidth = 76,
            Padding = new Thickness(12, 0, 12, 0),
            CornerRadius = actionRadius,
            Background = LauncherPageTheme.Card,
            BorderBrush = canRestore ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border,
            BorderThickness = new Thickness(1, 1, 1, 2),
            IsEnabled = canRestore && !_optiBusy,
            Opacity = canRestore ? 1.0 : 0.42
        };
        AutomationProperties.SetName(restoreBtn, "还原 OptiScaler 注入");
        ToolTipService.SetToolTip(restoreBtn, canRestore ? "删除注入文件并复原备份的原 DLL" : "当前游戏暂无可还原的注入备份");
        restoreBtn.Click += async (_, _) => await HandleOptiRestoreClickAsync(game);
        Grid.SetColumn(restoreBtn, 1);
        topRow.Children.Add(restoreBtn);
        _optiRestoreButton = restoreBtn;

        var settingsBtn = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            Content = new FontIcon { Glyph = "\uE713", FontSize = 15, Foreground = LauncherPageTheme.Ink },
            Width = 46,
            Height = 46,
            Padding = new Thickness(0),
            CornerRadius = actionRadius,
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1, 1, 1, 2)
        };
        AutomationProperties.SetName(settingsBtn, "OptiScaler 设置");
        ToolTipService.SetToolTip(settingsBtn, "组件版本、代理 DLL、FSR4 模型与主程序路径设置");
        settingsBtn.Click += (_, _) => OpenOptiSettings();
        Grid.SetColumn(settingsBtn, 2);
        topRow.Children.Add(settingsBtn);

        card.Children.Add(topRow);

        // 2. 进度/同步状态条（默认隐藏）
        var statusText = new TextBlock
        {
            FontSize = 12,
            Foreground = LauncherPageTheme.Ink,
            TextWrapping = TextWrapping.Wrap
        };
        var progressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Height = 4,
            Visibility = Visibility.Collapsed
        };
        var statusBanner = new Border
        {
            CornerRadius = GetOptiControlRadius(10),
            Background = LauncherPageTheme.AccentTint,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9, 12, 9),
            Visibility = Visibility.Collapsed,
            Child = new StackPanel { Spacing = 6, Children = { statusText, progressBar } }
        };
        _optiStatusBanner = statusBanner;
        _optiStatusText = statusText;
        _optiProgressBar = progressBar;
        card.Children.Add(statusBanner);

        // 3. 未注入显示醒目 Wiki 适配性卡片；已注入后隐藏 Wiki，改为展示「当前 Opti 参数生效状态」实时总览！
        if (isInjected)
        {
            card.Children.Add(BuildOptiLiveStatusCard(game, state));
            StartOptiMonitor(game);
        }
        else
        {
            StopOptiMonitor();
            _optiLiveUpscalerValue = null;
            _refreshOptiUpscalerControls = null;
            _optiLiveFrameGenValue = null;
            _optiLiveSharpnessValue = null;
            _optiLiveOverlayValue = null;
            _optiLiveApplyBadgeText = null;
            _optiLiveApplyBadgeBorder = null;
            _optiLiveSyncTipText = null;
            _setOptiRestartVisible = null;
            card.Children.Add(BuildOptiSummaryCard(state));
        }

        // 4. 下方 OptiScaler 菜单同步面板（与 OptiScaler.ini 实时同步；未注入时暗色锁定）
        var badgeRadius = GetOptiSquareBadgeRadius();
        var syncBadgeText = new TextBlock
        {
            Text = isInjected ? "已同步 OptiScaler.ini" : "注入后解锁调节",
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = isInjected ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk
        };
        _optiSyncBadgeText = syncBadgeText;
        var syncBadge = new Border
        {
            CornerRadius = badgeRadius,
            Background = isInjected ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface,
            BorderBrush = isInjected ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 3, 8, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Child = syncBadgeText
        };
        _optiSyncBadgeBorder = syncBadge;

        var panelHeader = new Grid();
        panelHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        panelHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        panelHeader.Children.Add(CreateSectionHeader("Opti 菜单控制", "\uE9E9"));
        Grid.SetColumn(syncBadge, 1);
        panelHeader.Children.Add(syncBadge);
        card.Children.Add(panelHeader);

        if (!isInjected)
        {
            // 未注入时不平铺整屏灰掉的长控制列表，改为紧凑功能导览卡，视觉清爽无死灰感
            var guideStack = new StackPanel { Spacing = 9 };
            guideStack.Children.Add(new TextBlock
            {
                Text = "点击上方「一键注入」后，可直接在卡片内调节以下功能：",
                FontSize = 11.8,
                Foreground = LauncherPageTheme.MutedInk,
                TextWrapping = TextWrapping.Wrap
            });
            guideStack.Children.Add(CreateModGuideFeatureRow(
                new FontIcon { Glyph = "\uE7F4", FontSize = 13.5, Foreground = LauncherPageTheme.Accent },
                LauncherPageTheme.Accent.Color,
                "实时超分替换",
                "按 DX11/DX12/Vulkan 管线自由切换 XeSS / FSR2 / FSR3 / FSR4 / DLSS"));
            guideStack.Children.Add(CreateModGuideFeatureRow(
                new FontIcon { Glyph = "\uE9D9", FontSize = 13.5, Foreground = LauncherPageTheme.Success },
                LauncherPageTheme.Success.Color,
                "帧生成与延迟优化",
                "支持 OptiFG / DLSSG / FSRFG 帧生成、倍率与 HUD 防闪烁"));
            guideStack.Children.Add(CreateModGuideFeatureRow(
                new FontIcon { Glyph = "\uE790", FontSize = 13.5, Foreground = LauncherPageTheme.ReadableStatus(LauncherPageTheme.Warning) },
                LauncherPageTheme.Warning.Color,
                "锐化、输出缩放与 FPS 浮层",
                "内置 RCAS 锐化、分辨率缩放与实时性能浮层热键联动"));
            card.Children.Add(CreateDetailCard(guideStack));
            return primaryBtn;
        }

        var controlsHost = new StackPanel { Spacing = 10 };

        controlsHost.Children.Add(BuildOptiUpscalerCard(game, state, isInjected));
        controlsHost.Children.Add(BuildOptiFrameGenCard(game, state, isInjected));
        controlsHost.Children.Add(BuildOptiSharpnessAndScalingCard(game, state, isInjected));
        controlsHost.Children.Add(BuildOptiFramerateAndOverlayCard(game, state, isInjected));
        controlsHost.Children.Add(BuildOptiIniActionRow(game, state));

        card.Children.Add(controlsHost);
        UpdateOptiLiveStatusDashboard(state);
        return primaryBtn;
    }

    // ---- 已注入状态总览卡片（替代 Wiki 卡片，直观展示画质、帧生成、锐化缩放、浮层与生效方式） ----

    private Border BuildOptiLiveStatusCard(GameLibraryEntry game, GameOptiState state)
    {
        var light = LauncherAppearance.UsesLightPages(SettingsService.Current.EffectiveTileTheme);
        var badgeRadius = GetOptiSquareBadgeRadius();
        var running = state.IsGameRunning;

        var runColor = running
            ? Color.FromArgb(0xFF, 0x10, 0xB9, 0x81)
            : Color.FromArgb(0xFF, 0x64, 0x74, 0x8B);
        var runFg = running
            ? (light ? Color.FromArgb(0xFF, 0x04, 0x78, 0x57) : Color.FromArgb(0xFF, 0x34, 0xD3, 0x99))
            : (light ? Color.FromArgb(0xFF, 0x47, 0x55, 0x69) : Color.FromArgb(0xFF, 0x94, 0xA3, 0xB8));

        var stack = new StackPanel { Spacing = 9 };

        // 顶部状态栏：运行状态 + 代理 DLL + 右侧方形状态标签
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Ellipse
                {
                    Width = 8,
                    Height = 8,
                    Fill = new SolidColorBrush(runColor),
                    VerticalAlignment = VerticalAlignment.Center
                },
                new TextBlock
                {
                    Text = "当前 Opti 参数状态",
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = LauncherPageTheme.Ink,
                    VerticalAlignment = VerticalAlignment.Center
                },
                new Border
                {
                    CornerRadius = badgeRadius,
                    Background = new SolidColorBrush(Color.FromArgb(light ? (byte)0x20 : (byte)0x2B, runColor.R, runColor.G, runColor.B)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x88, runColor.R, runColor.G, runColor.B)),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(6, 1.5, 6, 1.5),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = running ? "游戏运行中" : "未启动",
                        FontSize = 10,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(runFg)
                    }
                }
            }
        };
        header.Children.Add(leftHeader);

        var applyBadgeText = new TextBlock
        {
            FontSize = 10.5,
            FontWeight = FontWeights.Bold
        };
        var applyBadge = new Border
        {
            CornerRadius = badgeRadius,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(7, 2.5, 7, 2.5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = applyBadgeText
        };
        _optiLiveApplyBadgeText = applyBadgeText;
        _optiLiveApplyBadgeBorder = applyBadge;
        Grid.SetColumn(applyBadge, 1);
        header.Children.Add(applyBadge);
        stack.Children.Add(header);

        // 2×2 参数状态格（实时显示修改后的画质超分、帧生成、锐化缩放、浮层与锁帧）
        var statusGrid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        statusGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var (upTile, upVal) = BuildOptiStatusMetricTile("画质超分", "\uE7F4");
        var (fgTile, fgVal) = BuildOptiStatusMetricTile("帧生成", "\uE945");
        var (shTile, shVal) = BuildOptiStatusMetricTile("锐化与缩放", "\uE790");
        var (ovTile, ovVal) = BuildOptiStatusMetricTile("浮层与锁帧", "\uE9D9");
        _optiLiveUpscalerValue = upVal;
        _optiLiveFrameGenValue = fgVal;
        _optiLiveSharpnessValue = shVal;
        _optiLiveOverlayValue = ovVal;

        statusGrid.Children.Add(upTile);
        Grid.SetColumn(fgTile, 1);
        statusGrid.Children.Add(fgTile);
        Grid.SetRow(shTile, 1);
        statusGrid.Children.Add(shTile);
        Grid.SetRow(ovTile, 1);
        Grid.SetColumn(ovTile, 1);
        statusGrid.Children.Add(ovTile);
        stack.Children.Add(statusGrid);

        // 生效机制提示文本（告知哪些支持运行中热键实时生效、哪些需重启游戏）
        var syncTipText = new TextBlock
        {
            FontSize = 11,
            Foreground = LauncherPageTheme.MutedInk,
            TextWrapping = TextWrapping.Wrap
        };
        _optiLiveSyncTipText = syncTipText;
        stack.Children.Add(syncTipText);

        if (state.UpgradableProxy is { } proxy)
        {
            stack.Children.Add(BuildOptiCompactLiveButton("启用卡片实时超分", "\uE945", async () =>
            {
                if (_optiBusy || _game?.Id != game.Id || _currentOptiState != state) return;
                var opSeq = ++_optiOpSeq;
                _optiBusy = true;
                try
                {
                    await Task.Run(() =>
                    {
                        if (OptiScalerService.IsProcessAlive(state.ExeName))
                            throw new InvalidOperationException("请在游戏退出后再启用");
                        OptiLiveUpscaler.UpgradeProxy(proxy);
                    });
                    if (_game?.Id == game.Id && _optiOpSeq == opSeq)
                        await RefreshOptiStateAsync(game, rebuildOnComplete: true);
                }
                catch (Exception ex)
                {
                    if (_game?.Id == game.Id && _optiOpSeq == opSeq)
                        ShowOptiStatus("启用失败：" + ex.Message, null, autoHideMs: 4500);
                }
                finally
                {
                    if (_optiOpSeq == opSeq) _optiBusy = false;
                }
            }));
        }

        // 直接读取运行中的引擎，保持卡片焦点。
        _setOptiRestartVisible = null;
        if (running)
        {
            var liveRow = new Grid { ColumnSpacing = 6 };
            void AddAction(Button button)
            {
                Grid.SetColumn(button, liveRow.ColumnDefinitions.Count);
                liveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                liveRow.Children.Add(button);
            }

            if (state.SupportsLiveUpscaler)
            {
                var syncBtn = BuildOptiCompactLiveButton("同步超分", "\uE895", () => SyncOptiUpscalerAsync(state, force: true));
                AutomationProperties.SetName(syncBtn, "同步当前超分引擎与 FSR4 画质档");
                AddAction(syncBtn);
            }

            var fpsToggleBtn = BuildOptiCompactLiveButton("切 FPS 浮层", "\uE7C4", async () =>
            {
                var ok = await GameLibraryOptiService.SendLiveHotkeyToGameAsync(state.ExeName, state.Menu.FpsShortcutVk);
                if (_game?.Id == game.Id && !_optiSettingsOpen)
                    ShowOptiStatus(ok ? "已向游戏发送 FPS 浮层热键 (PgUp)" : "未找到游戏主窗口", null, autoHideMs: 2600);
            });
            AutomationProperties.SetName(fpsToggleBtn, "实时切换游戏内 FPS 浮层");
            AddAction(fpsToggleBtn);

            var restartBtn = BuildOptiCompactLiveButton("重启生效", "\uE72C", async () =>
            {
                await HandleOptiRestartGameAsync(game, state);
            });
            AutomationProperties.SetName(restartBtn, "重启游戏应用最新 OptiScaler 参数");
            restartBtn.Background = LauncherPageTheme.AccentTint;
            restartBtn.BorderBrush = LauncherPageTheme.Accent;
            // 同时增减按钮和等宽列，避免两项时第三列仍占用列间距。
            _setOptiRestartVisible = visible =>
            {
                if (visible == liveRow.Children.Contains(restartBtn)) return;
                if (visible)
                {
                    AddAction(restartBtn);
                }
                else
                {
                    var wasFocused = ReferenceEquals(_detailCursor, restartBtn);
                    liveRow.Children.Remove(restartBtn);
                    liveRow.ColumnDefinitions.RemoveAt(liveRow.ColumnDefinitions.Count - 1);
                    if (wasFocused && CurrentDetailCardId == GameLibraryCardIds.OptiScaler && !_detailCursorOnNavBar)
                    {
                        if (liveRow.Children.OfType<Button>().FirstOrDefault() is { } fallback)
                            SetDetailCursor(fallback, scrollIntoView: false);
                        else
                            FocusDetailContent();
                    }
                }
                InvalidateOptiNavRows();
            };
            _setOptiRestartVisible(_optiPendingRestart);

            stack.Children.Add(liveRow);
        }

        return WrapOptiSectionCard(stack);
    }

    private static (Border Tile, TextBlock ValueText) BuildOptiStatusMetricTile(string label, string glyph)
    {
        var valueText = new TextBlock
        {
            Text = "-",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var tile = new Border
        {
            CornerRadius = GetOptiControlRadius(7),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 7, 9, 7),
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
                            new FontIcon { Glyph = glyph, FontSize = 11, Foreground = LauncherPageTheme.Accent },
                            new TextBlock { Text = label, FontSize = 10.5, Foreground = LauncherPageTheme.MutedInk }
                        }
                    },
                    valueText
                }
            }
        };
        return (tile, valueText);
    }

    private static Button BuildOptiCompactLiveButton(string text, string glyph, Func<Task> action)
    {
        var btn = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            Content = new Viewbox
            {
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    Children =
                    {
                        new FontIcon { Glyph = glyph, FontSize = 11.5, Foreground = LauncherPageTheme.Ink },
                        new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Ink }
                    }
                }
            },
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Height = 34,
            MinWidth = 0,
            Padding = new Thickness(6, 0, 6, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = GetOptiControlRadius(8),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1)
        };
        btn.Click += async (_, _) => await action();
        return btn;
    }

    private void UpdateOptiLiveStatusDashboard(GameOptiState state)
    {
        var menu = state.Menu;
        var light = LauncherAppearance.UsesLightPages(SettingsService.Current.EffectiveTileTheme);
        var brushes = GetOptiStatusBrushes(light);

        if (_optiLiveUpscalerValue is not null)
        {
            var upName = state.DisplayUpscaler.ToLowerInvariant() switch
            {
                "" => state.CurrentUpscaler is null ? "未连接" : "未激活",
                "other" => "其他引擎",
                "fsr21" => "AMD FSR 2.1",
                "fsr22" => "AMD FSR 2.2",
                "dlss" => "NVIDIA DLSS",
                "ffx" or "fsr31" => "AMD FSR 3.1",
                "fsr4" => $"AMD FSR 4 ({Fsr4PresetShortLabel(state.DisplayPreset)})",
                "xess" => "Intel XeSS",
                _ => "自动"
            };
            _optiLiveUpscalerValue.Text = upName;
        }

        if (_optiLiveFrameGenValue is not null)
        {
            if (!menu.FrameGenEnabled)
            {
                _optiLiveFrameGenValue.Text = "已关闭";
                _optiLiveFrameGenValue.Foreground = LauncherPageTheme.MutedInk;
            }
            else
            {
                var fgIn = FgShortLabel(menu.FgInput);
                var fgOut = FgShortLabel(menu.FgOutput);
                var mult = FgMultShortLabel(menu.FgMultiplier);
                _optiLiveFrameGenValue.Text = mult.Length > 0
                    ? $"已开启 · {fgIn}→{fgOut} · {mult}"
                    : $"已开启 · {fgIn}→{fgOut}";
                _optiLiveFrameGenValue.Foreground = brushes.GreenFg;
            }
        }

        if (_optiLiveSharpnessValue is not null)
        {
            var parts = new List<string>();
            if (menu.OverrideSharpness) parts.Add($"锐化 {Math.Round(menu.Sharpness * 100):0}%");
            if (menu.CasEnabled) parts.Add("CAS 开");
            if (menu.OutputScalingEnabled) parts.Add($"缩放 {menu.OutputScalingMultiplier:0.00}x");
            _optiLiveSharpnessValue.Text = parts.Count > 0 ? string.Join(" · ", parts) : "游戏默认 (未覆写)";
        }

        if (_optiLiveOverlayValue is not null)
        {
            var fpsPart = menu.ShowFps
                ? $"FPS 开 ({FpsTypeShortLabel(menu.FpsOverlayType)} · {FpsPosShortLabel(menu.FpsOverlayPos)})"
                : "FPS 浮层关";
            var limitPart = menu.FramerateLimit > 0 ? $"锁 {menu.FramerateLimit} 帧" : "不限帧";
            _optiLiveOverlayValue.Text = $"{fpsPart} · {limitPart}";
        }

        if (_optiLiveApplyBadgeText is not null && _optiLiveApplyBadgeBorder is not null)
        {
            var hasLiveIssue = state.SupportsLiveUpscaler
                && state.UpscalerResult is not (null or OptiSwitchResult.Applied);
            if (state.IsGameRunning && (_optiPendingRestart || hasLiveIssue))
            {
                _optiLiveApplyBadgeText.Text = state.SupportsLiveUpscaler
                    ? state.UpscalerResult switch
                    {
                        OptiSwitchResult.Pending => "等待游戏响应",
                        OptiSwitchResult.NoBridge => "等待实时连接",
                        OptiSwitchResult.Inactive => "超分未激活",
                        OptiSwitchResult.Unsupported => "需重启或补全模型",
                        _ => "需重启生效"
                    }
                    : "需重启生效";
                _optiLiveApplyBadgeText.Foreground = brushes.AmberFg;
                _optiLiveApplyBadgeBorder.Background = brushes.AmberBg;
                _optiLiveApplyBadgeBorder.BorderBrush = brushes.AmberBorder;
            }
            else
            {
                _optiLiveApplyBadgeText.Text = !state.IsGameRunning ? "启动即生效"
                    : !state.SupportsLiveUpscaler ? "INI 已同步"
                    : state.CurrentUpscaler is { Engine.Length: > 0 } ? "超分已同步" : "等待超分";
                _optiLiveApplyBadgeText.Foreground = brushes.GreenFg;
                _optiLiveApplyBadgeBorder.Background = brushes.GreenBg;
                _optiLiveApplyBadgeBorder.BorderBrush = brushes.GreenBorder;
            }
        }

        _setOptiRestartVisible?.Invoke(_optiPendingRestart);

        if (_optiLiveSyncTipText is not null)
        {
            if (state.IsGameRunning)
            {
                if (!state.SupportsLiveUpscaler)
                {
                    var verText = string.IsNullOrWhiteSpace(state.InstalledVersionShort)
                        ? ChannelLabel(state.InstalledChannel)
                        : state.InstalledVersionShort;
                    _optiLiveSyncTipText.Text = _optiPendingRestart
                        ? $"已写入 OptiScaler.ini（{verText}），请点击「重启生效」或在游戏中按 Insert 切换。"
                        : $"当前版本（{verText}）通过 OptiScaler.ini 同步参数；如需运行中卡片实时切换，可在设置中选用 v0.9.5。";
                }
                else
                {
                    var isFsr4Wanted = string.Equals(state.Menu.Upscaler, "fsr4", StringComparison.OrdinalIgnoreCase);
                    var tip = state.UpscalerResult switch
                    {
                        OptiSwitchResult.Pending => "等待游戏应用超分选择。首次切到 FSR4 可能需 2–3 秒编译模型。",
                        OptiSwitchResult.Applied => "游戏已确认超分选择。",
                        OptiSwitchResult.Inactive => "请先在游戏画质设置中启用受支持的超分（如 DLSS/FSR/XeSS），再点选引擎。",
                        OptiSwitchResult.Unsupported => isFsr4Wanted
                            ? (!state.IsFsr4ReadyForConfig
                                ? $"所选 FSR4 模型（{Fsr4VariantShortLabel(state.Config.Fsr4Files)}）尚未部署，请先点击下方「立即部署 FSR4 模型」。"
                                : "游戏启动时未启用 FSR4 开关，现已补写 Fsr4Update 与 INT8 配置，请点击「重启生效」。")
                            : "所选引擎或模型不可用，已显示游戏实际使用的超分。",
                        OptiSwitchResult.NoBridge => "未收到游戏端实时数据，已写入 OptiScaler.ini，重启游戏后生效。",
                        _ => state.CurrentUpscaler is null ? "正在连接游戏端超分组件…" : "直接点选下方引擎，卡片自动同步游戏当前的超分状态。"
                    };
                    _optiLiveSyncTipText.Text = tip + (_optiPendingRestart && state.UpscalerResult != OptiSwitchResult.Unsupported ? " 其他设置仍需重启生效。" : "");
                }
            }
            else
            {
                _optiLiveSyncTipText.Text = state.UpgradableProxy is not null
                    ? "已检测到兼容的 v0.9.5。启用后只更新代理文件，保留现有配置和备份。"
                    : $"代理 {state.ActiveProxyDll} · 下次启动游戏时读取 OptiScaler.ini。";
            }
        }
    }

    // ---- 未注入时的醒目 Wiki 适配性卡片（方形标签） ----

    private Border BuildOptiSummaryCard(GameOptiState state)
    {
        var insp = state.Inspection;
        var light = LauncherAppearance.UsesLightPages(SettingsService.Current.EffectiveTileTheme);
        var badgeRadius = GetOptiSquareBadgeRadius();

        string badgeGlyph;
        string headline;
        string pillText;
        string summaryHint;
        Color accentColor;
        Color fgColor;
        bool emphasizeCard;

        if (!state.HasExecutable)
        {
            badgeGlyph = "\uE7BA";
            headline = "未定位游戏主程序";
            pillText = "待选择";
            summaryHint = "点击右上角「设置」手动选择游戏 .exe 后自动检测 Wiki 适配性";
            accentColor = Color.FromArgb(0xFF, 0xF5, 0x9E, 0x0B);
            fgColor = light ? Color.FromArgb(0xFF, 0xB4, 0x53, 0x09) : Color.FromArgb(0xFF, 0xFB, 0xBF, 0x24);
            emphasizeCard = false;
        }
        else if (insp is null)
        {
            badgeGlyph = "\uE895";
            headline = "正在检测 Wiki 适配性…";
            pillText = "检测中";
            summaryHint = "正在匹配 OptiScaler 官方兼容列表";
            accentColor = Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8);
            fgColor = light ? Color.FromArgb(0xFF, 0x03, 0x69, 0xA1) : Color.FromArgb(0xFF, 0x7D, 0xD3, 0xFC);
            emphasizeCard = false;
        }
        else if (insp.Status == "✅")
        {
            badgeGlyph = "\uE73E";
            headline = "支持适配";
            pillText = "Wiki 已验证";
            summaryHint = !string.IsNullOrWhiteSpace(insp.Inputs)
                ? $"Wiki 确认支持，可放心一键注入 · 支持输入：{insp.Inputs}"
                : "OptiScaler Wiki 已确认支持，可放心一键注入";
            accentColor = Color.FromArgb(0xFF, 0x10, 0xB9, 0x81);
            fgColor = light ? Color.FromArgb(0xFF, 0x04, 0x78, 0x57) : Color.FromArgb(0xFF, 0x34, 0xD3, 0x99);
            emphasizeCard = true;
        }
        else if (insp.Status == "❌")
        {
            badgeGlyph = "\uE711";
            headline = "不建议注入";
            pillText = "Wiki 不支持";
            summaryHint = "OptiScaler Wiki 标记该游戏不支持（可能闪退或触发反作弊），不建议注入";
            accentColor = Color.FromArgb(0xFF, 0xEF, 0x44, 0x44);
            fgColor = light ? Color.FromArgb(0xFF, 0xB9, 0x1C, 0x1C) : Color.FromArgb(0xFF, 0xFC, 0xA5, 0xA5);
            emphasizeCard = true;
        }
        else if (insp.Status == "💥")
        {
            badgeGlyph = "\uE7BA";
            headline = "存在兼容冲突 · 谨慎注入";
            pillText = "Wiki 有冲突";
            summaryHint = "OptiScaler Wiki 标记该游戏存在已知兼容问题，请先查看下方提示";
            accentColor = Color.FromArgb(0xFF, 0xF5, 0x9E, 0x0B);
            fgColor = light ? Color.FromArgb(0xFF, 0xB4, 0x53, 0x09) : Color.FromArgb(0xFF, 0xFB, 0xBF, 0x24);
            emphasizeCard = true;
        }
        else
        {
            badgeGlyph = "\uE946";
            headline = "Wiki 暂未收录";
            pillText = "未收录";
            summaryHint = "暂未在兼容列表中查到记录，注入前会自动备份，可随时一键还原";
            accentColor = Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8);
            fgColor = light ? Color.FromArgb(0xFF, 0x03, 0x69, 0xA1) : Color.FromArgb(0xFF, 0x7D, 0xD3, 0xFC);
            emphasizeCard = false;
        }

        var accentBrush = new SolidColorBrush(accentColor);
        var fgBrush = new SolidColorBrush(fgColor);
        var tintFill = new SolidColorBrush(Color.FromArgb(emphasizeCard ? (byte)(light ? 0x1C : 0x26) : (byte)0x12, accentColor.R, accentColor.G, accentColor.B));
        var pillBorder = new SolidColorBrush(Color.FromArgb(emphasizeCard ? (byte)0xB0 : (byte)0x55, accentColor.R, accentColor.G, accentColor.B));

        var bannerGrid = new Grid { ColumnSpacing = 9 };
        bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconChip = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = badgeRadius,
            Background = new SolidColorBrush(Color.FromArgb(light ? (byte)0x26 : (byte)0x38, accentColor.R, accentColor.G, accentColor.B)),
            BorderBrush = pillBorder,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon
            {
                Glyph = badgeGlyph,
                FontSize = 13,
                Foreground = fgBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        bannerGrid.Children.Add(iconChip);

        var titleCol = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        titleCol.Children.Add(new TextBlock
        {
            Text = headline,
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Foreground = fgBrush,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        titleCol.Children.Add(new TextBlock
        {
            Text = summaryHint,
            FontSize = 11,
            Foreground = LauncherPageTheme.Ink,
            Opacity = emphasizeCard ? 0.90 : 0.72,
            TextWrapping = TextWrapping.Wrap
        });
        Grid.SetColumn(titleCol, 1);
        bannerGrid.Children.Add(titleCol);

        var wikiBadge = new Border
        {
            CornerRadius = badgeRadius,
            Background = new SolidColorBrush(Color.FromArgb(emphasizeCard ? (byte)(light ? 0x24 : 0x34) : (byte)0x16, accentColor.R, accentColor.G, accentColor.B)),
            BorderBrush = pillBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 3, 8, 3),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = pillText,
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = fgBrush
            }
        };
        Grid.SetColumn(wikiBadge, 2);
        bannerGrid.Children.Add(wikiBadge);

        var bannerBox = new Border
        {
            CornerRadius = GetOptiControlRadius(6),
            Background = tintFill,
            BorderBrush = new SolidColorBrush(Color.FromArgb(emphasizeCard ? (byte)0x66 : (byte)0x28, accentColor.R, accentColor.G, accentColor.B)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8, 10, 8),
            Child = bannerGrid
        };

        var stack = new StackPanel { Spacing = 7 };
        stack.Children.Add(bannerBox);

        var metaParts = new List<string>();
        if (state.HasExecutable)
            metaParts.Add($"程序: {Path.GetFileName(state.ExePath)}");
        if (!string.IsNullOrWhiteSpace(state.ActiveProxyDll))
            metaParts.Add($"代理 DLL: {state.ActiveProxyDll}");
        metaParts.Add($"渠道: {ChannelLabel(state.Config.Channel)}");
        stack.Children.Add(new TextBlock
        {
            Text = string.Join(" · ", metaParts),
            FontSize = 11,
            Foreground = LauncherPageTheme.MutedInk,
            TextWrapping = TextWrapping.Wrap
        });

        if (!string.IsNullOrWhiteSpace(insp?.Note))
        {
            stack.Children.Add(new TextBlock
            {
                Text = $"Wiki 备注：{insp.Note}",
                FontSize = 11,
                Foreground = emphasizeCard && insp.Status is "❌" or "💥" ? fgBrush : LauncherPageTheme.MutedInk,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 3,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        var cardLayout = new Grid();
        cardLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4, GridUnitType.Pixel) });
        cardLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var outerRadius = GameThemeVisuals.PanelCornerRadius(SettingsService.Current.EffectiveTileTheme, 10);
        var barRadius = Math.Max(0, outerRadius - 1);
        var accentBar = new Border
        {
            Background = accentBrush,
            CornerRadius = new CornerRadius(barRadius, 0, 0, barRadius)
        };
        cardLayout.Children.Add(accentBar);

        var inner = new Border
        {
            Padding = new Thickness(11, 10, 12, 10),
            Child = stack
        };
        Grid.SetColumn(inner, 1);
        cardLayout.Children.Add(inner);

        return new Border
        {
            CornerRadius = new CornerRadius(outerRadius),
            Background = LauncherPageTheme.Card,
            BorderBrush = emphasizeCard ? pillBorder : LauncherPageTheme.Border,
            BorderThickness = new Thickness(emphasizeCard ? 1.5 : 1),
            Child = cardLayout
        };
    }

    // 超分和插帧共用等宽选项。选中态只更新颜色，轮廓由主题统一设置。
    private Grid BuildOptiOptionRow((string Value, string Label)[] options, string name, bool enabled,
        Func<string> selected, Action<string> onSelect, out Action refresh)
    {
        var row = new Grid { ColumnSpacing = 6 };
        var buttons = new List<(string Value, Button Button, TextBlock Label)>();

        void Refresh()
        {
            var current = selected();
            foreach (var (value, button, label) in buttons)
            {
                var active = string.Equals(current, value, StringComparison.OrdinalIgnoreCase);
                var border = active ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
                button.Background = active ? LauncherPageTheme.Accent : LauncherPageTheme.Surface;
                label.Foreground = active ? LauncherPageTheme.OnAccent : LauncherPageTheme.Ink;
                // 手柄焦点离开时要还原最新选中态的边框。
                if (RestControlBorders.Remove(button))
                    RestControlBorders.Add(button, new RestBorder(border, button.BorderThickness));
                button.BorderBrush = ReferenceEquals(_detailCursor, button) ? LauncherPageTheme.Accent : border;
            }
        }

        foreach (var (value, text) in options)
        {
            var label = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold };
            var button = new Button
            {
                Tag = GameThemeVisuals.PanelOptionTag,
                Content = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Child = label },
                Height = 34,
                MinWidth = 0,
                Padding = new Thickness(3, 0, 3, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                CornerRadius = GetOptiControlRadius(8),
                BorderThickness = new Thickness(1),
                IsEnabled = enabled
            };
            AutomationProperties.SetName(button, $"{name} {text}");
            button.Click += (_, _) =>
            {
                if (!enabled) return;
                onSelect(value);
                Refresh();
            };
            Grid.SetColumn(button, row.ColumnDefinitions.Count);
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(button);
            buttons.Add((value, button, label));
        }
        refresh = Refresh;
        Refresh();
        return row;
    }

    // ---- 面板子卡 1：画质超分 ----

    private Border BuildOptiUpscalerCard(GameLibraryEntry game, GameOptiState state, bool enabled)
    {
        var menu = state.Menu;
        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(BuildOptiCardTitle("画质超分 (Upscaler)", "\uE7F4"));

        stack.Children.Add(BuildOptiOptionRow(OptiScalerService.UpscalerOptions, "超分引擎", enabled,
            () => state.DisplayUpscaler, value =>
            {
                menu.Upscaler = value;
                RefreshFsr4Tip();
                CommitOptiUpscaler(game, state);
            }, out var refreshUpscaler));

        void RefreshFsr4Tip()
        {
            var isFsr4Wanted = string.Equals(menu.Upscaler, "fsr4", StringComparison.OrdinalIgnoreCase)
                               || string.Equals(state.DisplayUpscaler, "fsr4", StringComparison.OrdinalIgnoreCase);
            var variantLabel = Fsr4VariantShortLabel(state.Config.Fsr4Files);
            var missing = enabled && isFsr4Wanted && !state.IsFsr4ReadyForConfig;

            if (_optiFsr4StatusText is not null)
            {
                _optiFsr4StatusText.Visibility = enabled && isFsr4Wanted ? Visibility.Visible : Visibility.Collapsed;
                if (enabled && isFsr4Wanted)
                {
                    _optiFsr4StatusText.Text = state.IsFsr4ReadyForConfig
                        ? (state.HasFsr4Files
                            ? $"FSR4 模型：{variantLabel}（已部署）"
                            : $"FSR4 模型：{variantLabel}（内置多模型）")
                        : $"FSR4 模型：{variantLabel}（未部署）";
                }
            }

            if (_optiFsr4MissingPanel is not null && _optiFsr4MissingTip is not null)
            {
                var nextVis = missing ? Visibility.Visible : Visibility.Collapsed;
                if (_optiFsr4MissingPanel.Visibility != nextVis)
                {
                    _optiFsr4MissingPanel.Visibility = nextVis;
                    InvalidateOptiNavRows();
                }
                if (missing)
                {
                    _optiFsr4MissingTip.Text = $"当前所选 FSR4 模型（{variantLabel}）尚未部署到游戏目录，部署后即可启用 FSR4。";
                }
            }
        }

        var fsr4PresetCombo = BuildOptiComboBox(OptiScalerService.Fsr4PresetOptions, state.DisplayPreset, enabled, "FSR4 画质档");
        fsr4PresetCombo.SelectionChanged += (_, _) =>
        {
            if (!enabled || _optiSuppressComboEvents || fsr4PresetCombo.SelectedValue is not string val) return;
            menu.Fsr4Preset = val;
            if (state.DisplayUpscaler == "fsr4" || menu.Upscaler == "fsr4" && state.UpscalerRequest.HasValue)
            {
                menu.Upscaler = "fsr4";
                CommitOptiUpscaler(game, state);
            }
            else CommitOptiMenuChange(game, state, immediate: true, requiresRestartIfRunning: false);
        };
        stack.Children.Add(BuildOptiLabeledRow("FSR4 画质档", "使用 FSR4 时生效", fsr4PresetCombo));

        var fsr4StatusText = new TextBlock
        {
            FontSize = 11,
            Foreground = LauncherPageTheme.MutedInk,
            Visibility = Visibility.Collapsed
        };
        _optiFsr4StatusText = fsr4StatusText;
        stack.Children.Add(fsr4StatusText);

        var fsr4MissingTip = new TextBlock
        {
            Text = "提示：当前游戏目录尚未部署所选 FSR4 模型 DLL。",
            FontSize = 11,
            Foreground = LauncherPageTheme.ReadableStatus(LauncherPageTheme.Warning),
            TextWrapping = TextWrapping.Wrap
        };
        _optiFsr4MissingTip = fsr4MissingTip;
        var deployFsr4Btn = BuildOptiCompactLiveButton("立即部署 FSR4 模型", "\uE896", async () =>
        {
            await HandleOptiDeployFsr4ClickAsync(game, state);
        });
        deployFsr4Btn.Background = LauncherPageTheme.AccentTint;
        deployFsr4Btn.BorderBrush = LauncherPageTheme.Accent;
        var fsr4MissingPanel = new Border
        {
            CornerRadius = GetOptiControlRadius(8),
            Background = LauncherPageTheme.Surface,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x88, 0xF5, 0x9E, 0x0B)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8, 10, 8),
            Visibility = Visibility.Collapsed,
            Child = new StackPanel { Spacing = 8, Children = { fsr4MissingTip, deployFsr4Btn } }
        };
        _optiFsr4MissingPanel = fsr4MissingPanel;
        stack.Children.Add(fsr4MissingPanel);
        _refreshOptiUpscalerControls = () =>
        {
            refreshUpscaler();
            RefreshFsr4Tip();
            SelectComboValueSilently(fsr4PresetCombo, state.DisplayPreset);
        };

        RefreshFsr4Tip();
        return WrapOptiSectionCard(stack);
    }

    // ---- 面板子卡 2：帧生成 ----

    private Border BuildOptiFrameGenCard(GameLibraryEntry game, GameOptiState state, bool enabled)
    {
        var menu = state.Menu;
        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(BuildOptiCardTitle("帧生成 (Frame Generation)", "\uE945"));

        stack.Children.Add(BuildOptiToggleRow(
            "启用帧生成",
            "开启时若输入/输出为自动，将自动配置 OptiFG → FSRFG",
            menu.FrameGenEnabled,
            enabled,
            next =>
            {
                var pipelineChanged = false;
                menu.FrameGenEnabled = next;
                if (next)
                {
                    // OptiScaler 默认 FGInput/FGOutput=auto 等价于 nofg，首次开启自动配好通用可用通道
                    if (IsAutoOrOff(menu.FgInput))
                    {
                        menu.FgInput = "upscaler";
                        SelectComboValueSilently(_optiFgInputCombo, menu.FgInput);
                        pipelineChanged = true;
                    }
                    if (IsAutoOrOff(menu.FgOutput))
                    {
                        menu.FgOutput = "fsrfg";
                        SelectComboValueSilently(_optiFgOutputCombo, menu.FgOutput);
                        pipelineChanged = true;
                    }
                    menu.OverlayMenu = true;
                    _syncOptiOverlayToggle?.Invoke(true);
                }

                CommitOptiMenuChange(game, state, immediate: true, requiresRestartIfRunning: pipelineChanged);

                if (state.IsGameRunning)
                {
                    if (pipelineChanged)
                    {
                        ShowOptiStatus("已自动配置帧生成管道 (OptiFG → FSRFG) 并写入 INI，请点击「重启生效」载入", null, autoHideMs: 4200);
                    }
                    else
                    {
                        _ = SendLiveToggleAndNotifyAsync(game.Id, state.ExeName, menu.FgShortcutVk,
                            next ? "已向运行中的游戏发送开启帧生成热键 (End)" : "已向运行中的游戏发送关闭帧生成热键 (End)");
                    }
                }
            }));

        var ioGrid = new Grid { ColumnSpacing = 8 };
        ioGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ioGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var fgInputCombo = BuildOptiComboBox(GameLibraryOptiService.FgInputOptions, menu.FgInput, enabled, "帧生成输入源");
        _optiFgInputCombo = fgInputCombo;
        fgInputCombo.SelectionChanged += (_, _) =>
        {
            if (!enabled || _optiSuppressComboEvents || fgInputCombo.SelectedValue is not string val) return;
            menu.FgInput = val;
            CommitOptiMenuChange(game, state, immediate: true, requiresRestartIfRunning: true);
        };
        var fgOutputCombo = BuildOptiComboBox(GameLibraryOptiService.FgOutputOptions, menu.FgOutput, enabled, "帧生成输出后端");
        _optiFgOutputCombo = fgOutputCombo;
        fgOutputCombo.SelectionChanged += (_, _) =>
        {
            if (!enabled || _optiSuppressComboEvents || fgOutputCombo.SelectedValue is not string val) return;
            menu.FgOutput = val;
            CommitOptiMenuChange(game, state, immediate: true, requiresRestartIfRunning: true);
        };

        var inBox = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = "输入源 (FGInput)", FontSize = 11, Foreground = LauncherPageTheme.MutedInk },
                fgInputCombo
            }
        };
        var outBox = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = "输出后端 (FGOutput)", FontSize = 11, Foreground = LauncherPageTheme.MutedInk },
                fgOutputCombo
            }
        };
        ioGrid.Children.Add(inBox);
        Grid.SetColumn(outBox, 1);
        ioGrid.Children.Add(outBox);
        stack.Children.Add(ioGrid);

        stack.Children.Add(new TextBlock { Text = "插帧倍数 (DLSSG / XeFG)", FontSize = 11, Foreground = LauncherPageTheme.MutedInk });
        stack.Children.Add(BuildOptiOptionRow(OptiScalerService.FgMultiplierOptions, "帧生成倍数", enabled,
            () => menu.FgMultiplier, value =>
            {
                menu.FgMultiplier = value;
                CommitOptiMenuChange(game, state, immediate: true, requiresRestartIfRunning: true);
            }, out _));

        stack.Children.Add(BuildOptiToggleRow(
            "OptiFG HUD 防闪烁",
            "减少 UI 界面在插帧时的重影与闪烁",
            menu.OptiFgHudFix,
            enabled,
            next =>
            {
                menu.OptiFgHudFix = next;
                CommitOptiMenuChange(game, state, immediate: true, requiresRestartIfRunning: true);
            }));

        return WrapOptiSectionCard(stack);
    }

    // ---- 面板子卡 3：锐化与输出缩放 ----

    private Border BuildOptiSharpnessAndScalingCard(GameLibraryEntry game, GameOptiState state, bool enabled)
    {
        var menu = state.Menu;
        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(BuildOptiCardTitle("锐化与分辨率缩放", "\uE790"));

        var sharpValueText = new TextBlock
        {
            Text = $"{Math.Round(menu.Sharpness * 100):0}%",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            FontFamily = new FontFamily("Consolas"),
            Foreground = LauncherPageTheme.Accent,
            VerticalAlignment = VerticalAlignment.Center
        };
        var sharpSlider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            StepFrequency = 5,
            SmallChange = 5,
            LargeChange = 10,
            Value = Math.Round(Math.Clamp(menu.Sharpness, 0.0, 1.0) * 100),
            IsEnabled = enabled && menu.OverrideSharpness,
            IsThumbToolTipEnabled = false,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(sharpSlider, "锐化强度滑块");
        sharpSlider.ValueChanged += (_, e) =>
        {
            if (!enabled) return;
            menu.Sharpness = Math.Clamp(e.NewValue / 100.0, 0.0, 1.0);
            sharpValueText.Text = $"{Math.Round(e.NewValue):0}%";
            CommitOptiMenuChange(game, state, immediate: false, requiresRestartIfRunning: true);
        };
        var sharpBlock = BuildOptiSliderBlock("锐化强度", sharpValueText, sharpSlider, "0%", "100%");
        sharpBlock.Opacity = enabled && menu.OverrideSharpness ? 1.0 : 0.48;

        stack.Children.Add(BuildOptiToggleRow(
            "覆写画面锐化",
            "启用后接管游戏自带锐化强度",
            menu.OverrideSharpness,
            enabled,
            next =>
            {
                menu.OverrideSharpness = next;
                sharpSlider.IsEnabled = enabled && next;
                sharpBlock.Opacity = enabled && next ? 1.0 : 0.48;
                CommitOptiMenuChange(game, state, immediate: true, requiresRestartIfRunning: true);
            }));
        stack.Children.Add(sharpBlock);

        stack.Children.Add(BuildOptiToggleRow(
            "RCAS / CAS 对比度锐化",
            "AMD FidelityFX 对比度自适应锐化",
            menu.CasEnabled,
            enabled,
            next =>
            {
                menu.CasEnabled = next;
                CommitOptiMenuChange(game, state, immediate: true, requiresRestartIfRunning: true);
            }));

        var scaleValueText = new TextBlock
        {
            Text = $"{menu.OutputScalingMultiplier:0.00}x",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            FontFamily = new FontFamily("Consolas"),
            Foreground = LauncherPageTheme.Accent,
            VerticalAlignment = VerticalAlignment.Center
        };
        var scaleSlider = new Slider
        {
            Minimum = 50,
            Maximum = 200,
            StepFrequency = 5,
            SmallChange = 5,
            LargeChange = 10,
            Value = Math.Round(Math.Clamp(menu.OutputScalingMultiplier, 0.50, 2.00) * 100),
            IsEnabled = enabled && menu.OutputScalingEnabled,
            IsThumbToolTipEnabled = false,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(scaleSlider, "输出缩放倍率滑块");
        scaleSlider.ValueChanged += (_, e) =>
        {
            if (!enabled) return;
            menu.OutputScalingMultiplier = Math.Clamp(e.NewValue / 100.0, 0.50, 2.00);
            scaleValueText.Text = $"{menu.OutputScalingMultiplier:0.00}x";
            CommitOptiMenuChange(game, state, immediate: false, requiresRestartIfRunning: true);
        };
        var scaleBlock = BuildOptiSliderBlock("缩放倍率", scaleValueText, scaleSlider, "0.50x", "2.00x");
        scaleBlock.Opacity = enabled && menu.OutputScalingEnabled ? 1.0 : 0.48;

        stack.Children.Add(BuildOptiToggleRow(
            "输出分辨率缩放 (OutputScaling)",
            "按比例超采样或降采样输出分辨率",
            menu.OutputScalingEnabled,
            enabled,
            next =>
            {
                menu.OutputScalingEnabled = next;
                scaleSlider.IsEnabled = enabled && next;
                scaleBlock.Opacity = enabled && next ? 1.0 : 0.48;
                CommitOptiMenuChange(game, state, immediate: true, requiresRestartIfRunning: true);
            }));
        stack.Children.Add(scaleBlock);

        return WrapOptiSectionCard(stack);
    }

    // ---- 面板子卡 4：帧率上限、FPS 浮层与显卡伪装 ----

    private Border BuildOptiFramerateAndOverlayCard(GameLibraryEntry game, GameOptiState state, bool enabled)
    {
        var menu = state.Menu;
        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(BuildOptiCardTitle("帧率限制与浮层", "\uE9D9"));

        var fpsHeader = new Grid();
        fpsHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fpsHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        fpsHeader.Children.Add(new TextBlock { Text = "帧率上限 (FramerateLimit)", FontSize = 11.5, Foreground = LauncherPageTheme.MutedInk });
        var fpsValueLabel = new TextBlock
        {
            Text = menu.FramerateLimit <= 0 ? "不限制" : $"{menu.FramerateLimit} FPS",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Accent
        };
        Grid.SetColumn(fpsValueLabel, 1);
        fpsHeader.Children.Add(fpsValueLabel);
        stack.Children.Add(fpsHeader);

        var fpsOptions = GameLibraryOptiService.FrameratePresets
            .Select(v => (v.ToString(CultureInfo.InvariantCulture), v == 0 ? "不限" : v.ToString(CultureInfo.InvariantCulture)))
            .ToArray();
        stack.Children.Add(BuildOptiOptionRow(fpsOptions, "帧率上限", enabled,
            () => menu.FramerateLimit.ToString(CultureInfo.InvariantCulture),
            raw =>
            {
                if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var preset)) return;
                menu.FramerateLimit = preset;
                fpsValueLabel.Text = menu.FramerateLimit <= 0 ? "不限制" : $"{menu.FramerateLimit} FPS";
                CommitOptiMenuChange(game, state, immediate: true, requiresRestartIfRunning: true);
            }, out _));

        stack.Children.Add(BuildOptiToggleRow(
            "内置 FPS 浮层",
            "游戏运行中将同步触发 PgUp 热键实时开关浮层",
            menu.ShowFps,
            enabled,
            next =>
            {
                menu.ShowFps = next;
                CommitOptiMenuChange(game, state, immediate: true, requiresRestartIfRunning: false);
                if (state.IsGameRunning)
                {
                    _ = SendLiveToggleAndNotifyAsync(game.Id, state.ExeName, menu.FpsShortcutVk,
                        next ? "已同步 INI 并实时触发游戏内 FPS 浮层 (PgUp)" : "已同步 INI 并关闭游戏内 FPS 浮层 (PgUp)");
                }
            }));

        // FPS 浮层位置与样式
        var overlayGrid = new Grid { ColumnSpacing = 8 };
        overlayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        overlayGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var fpsPosCombo = BuildOptiComboBox(GameLibraryOptiService.FpsOverlayPosOptions, menu.FpsOverlayPos, enabled, "FPS 浮层位置");
        fpsPosCombo.SelectionChanged += (_, _) =>
        {
            if (!enabled || _optiSuppressComboEvents || fpsPosCombo.SelectedValue is not string val) return;
            menu.FpsOverlayPos = val;
            CommitOptiMenuChange(game, state, immediate: true, requiresRestartIfRunning: true);
        };
        var fpsTypeCombo = BuildOptiComboBox(GameLibraryOptiService.FpsOverlayTypeOptions, menu.FpsOverlayType, enabled, "FPS 浮层样式");
        fpsTypeCombo.SelectionChanged += (_, _) =>
        {
            if (!enabled || _optiSuppressComboEvents || fpsTypeCombo.SelectedValue is not string val) return;
            menu.FpsOverlayType = val;
            CommitOptiMenuChange(game, state, immediate: true, requiresRestartIfRunning: true);
        };

        overlayGrid.Children.Add(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = "浮层位置 (FpsOverlayPos)", FontSize = 11, Foreground = LauncherPageTheme.MutedInk },
                fpsPosCombo
            }
        });
        var typeBox = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = "浮层模式 (FpsOverlayType)", FontSize = 11, Foreground = LauncherPageTheme.MutedInk },
                fpsTypeCombo
            }
        };
        Grid.SetColumn(typeBox, 1);
        overlayGrid.Children.Add(typeBox);
        stack.Children.Add(overlayGrid);

        stack.Children.Add(BuildOptiToggleRow(
            "允许游戏内呼出 Opti 菜单",
            "开启后支持帧生成及游戏内 Insert 菜单同步",
            menu.OverlayMenu,
            enabled,
            next =>
            {
                menu.OverlayMenu = next;
                CommitOptiMenuChange(game, state, immediate: true, requiresRestartIfRunning: true);
            },
            out var syncOverlayToggle));
        _syncOptiOverlayToggle = syncOverlayToggle;

        stack.Children.Add(BuildOptiToggleRow(
            "显卡伪装 (DLSS Spoofing)",
            "非 N 卡向游戏伪装 RTX 显卡以解锁 DLSS 选项",
            menu.DxgiSpoofing,
            enabled,
            next =>
            {
                menu.DxgiSpoofing = next;
                CommitOptiMenuChange(game, state, immediate: true, requiresRestartIfRunning: true);
            }));

        var menuScaleCombo = BuildOptiComboBox(GameLibraryOptiService.MenuScaleOptions, menu.MenuScale, enabled, "游戏内菜单缩放");
        menuScaleCombo.SelectionChanged += (_, _) =>
        {
            if (!enabled || _optiSuppressComboEvents || menuScaleCombo.SelectedValue is not string val) return;
            menu.MenuScale = val;
            CommitOptiMenuChange(game, state, immediate: true, requiresRestartIfRunning: true);
        };
        stack.Children.Add(BuildOptiLabeledRow("游戏内菜单缩放", "调整 Insert 菜单字体大小", menuScaleCombo));

        return WrapOptiSectionCard(stack);
    }

    private Grid BuildOptiIniActionRow(GameLibraryEntry game, GameOptiState state)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var reloadBtn = SecondaryIconButton("同步读取 INI", "\uE72C", async () =>
        {
            await RefreshOptiStateAsync(game, rebuildOnComplete: true);
            if (_game?.Id == game.Id && !_optiSettingsOpen)
                ShowOptiStatus("已从游戏目录重新同步 OptiScaler.ini 参数", progress: null, autoHideMs: 2400);
        });
        AutomationProperties.SetName(reloadBtn, "刷新状态 重新读取 OptiScaler.ini");
        row.Children.Add(reloadBtn);

        var openIniBtn = SecondaryIconButton("打开 OptiScaler.ini", "\uE8A5", () =>
        {
            if (File.Exists(state.IniPath))
            {
                try { Process.Start(new ProcessStartInfo(state.IniPath) { UseShellExecute = true }); }
                catch { }
            }
            else if (Directory.Exists(state.GameDir))
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{state.GameDir}\"") { UseShellExecute = true }); }
                catch { }
            }
            return Task.CompletedTask;
        });
        Grid.SetColumn(openIniBtn, 1);
        row.Children.Add(openIniBtn);
        return row;
    }

    // ---- 内嵌设置页（原 OptiScaler 组件设置迁移至此） ----

    private Control BuildOptiSettingsPage(StackPanel host, GameLibraryEntry game)
    {
        var state = _currentOptiState;
        var cfg = state?.Config ?? GameLibraryOptiService.LoadConfig(game.Id);

        host.Children.Add(CreateSubViewHeaderBar(
            "OptiScaler 设置",
            "\uE713",
            CloseOptiSettings,
            out _,
            subtitle: game.DisplayName));

        // 1. 目标游戏主程序 (.exe)
        var exeCardStack = new StackPanel { Spacing = 8 };
        exeCardStack.Children.Add(BuildOptiCardTitle("目标游戏主程序", "\uE756"));
        var exePathLabel = new TextBlock
        {
            Text = !string.IsNullOrWhiteSpace(cfg.TargetExePath)
                ? $"手动指定：{cfg.TargetExePath}"
                : (!string.IsNullOrWhiteSpace(state?.ExePath)
                    ? $"自动识别：{state.ExePath}"
                    : "未自动识别到游戏主程序，请手动选择 .exe"),
            FontSize = 11.5,
            Foreground = LauncherPageTheme.MutedInk,
            TextWrapping = TextWrapping.Wrap
        };
        exeCardStack.Children.Add(exePathLabel);

        var exeBtnRow = new Grid { ColumnSpacing = 8 };
        exeBtnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        exeBtnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var pickExeBtn = SecondaryIconButton("选择游戏 .exe", "\uE8E5", async () =>
        {
            try
            {
                var picker = Picker(".exe");
                var file = await picker.PickSingleFileAsync();
                if (file is null || !_optiSettingsOpen || _game?.Id != game.Id) return;
                cfg.TargetExePath = file.Path;
                QueueOptiConfigSave(game.Id, cfg);
                exePathLabel.Text = $"手动指定：{file.Path}";
                await RefreshOptiStateAsync(game, rebuildOnComplete: false);
                if (_optiSettingsOpen && _game?.Id == game.Id && SettingsService.Current.UiSoundEnabled)
                    UiSound.Play(UiSoundKind.Confirm);
            }
            catch { }
        });
        exeBtnRow.Children.Add(pickExeBtn);

        var resetExeBtn = SecondaryIconButton("自动识别", "\uE72C", async () =>
        {
            if (!_optiSettingsOpen || _game?.Id != game.Id) return;
            cfg.TargetExePath = null;
            QueueOptiConfigSave(game.Id, cfg);
            await RefreshOptiStateAsync(game, rebuildOnComplete: false);
            if (!_optiSettingsOpen || _game?.Id != game.Id) return;
            exePathLabel.Text = !string.IsNullOrWhiteSpace(_currentOptiState?.ExePath)
                ? $"自动识别：{_currentOptiState.ExePath}"
                : "未自动识别到游戏主程序，请手动选择 .exe";
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
        });
        Grid.SetColumn(resetExeBtn, 1);
        exeBtnRow.Children.Add(resetExeBtn);
        exeCardStack.Children.Add(exeBtnRow);
        host.Children.Add(WrapOptiSectionCard(exeCardStack));

        // 2. 版本渠道与多版本包管理
        var pkgStack = new StackPanel { Spacing = 10 };
        pkgStack.Children.Add(BuildOptiCardTitle("注入包与多版本管理", "\uE896"));

        var channelCombo = BuildOptiComboBox(OptiScalerService.VersionChannelOptions, cfg.Channel, enabled: true, "OptiScaler 版本渠道");
        var versionCombo = new ComboBox
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinWidth = 148,
            CornerRadius = GetOptiControlRadius(8),
            DisplayMemberPath = "Label",
            SelectedValuePath = "Value"
        };
        AttachComboCloseGuard(versionCombo);
        AutomationProperties.SetName(versionCombo, "OptiScaler 具体版本");

        var localActionRow = new Grid { ColumnSpacing = 8 };
        localActionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        localActionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var localActionStatus = new TextBlock
        {
            FontSize = 11,
            Foreground = LauncherPageTheme.MutedInk,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };

        var versionLoadSeq = 0;
        var suppressVersionSelection = false;
        async Task ReloadChannelVersionsAsync(string channel, string desiredValue)
        {
            var seq = ++versionLoadSeq;
            var isLocal = string.Equals(channel, "local", StringComparison.OrdinalIgnoreCase);
            localActionRow.Visibility = isLocal ? Visibility.Visible : Visibility.Collapsed;
            if (!isLocal) localActionStatus.Visibility = Visibility.Collapsed;

            if (isLocal)
            {
                var locals = await Task.Run(() => OptiScalerService.GetLocalPackageOptions());
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_optiSettingsOpen || _game?.Id != game.Id || seq != versionLoadSeq) return;
                    suppressVersionSelection = true;
                    try
                    {
                        if (locals.Length == 0)
                        {
                            versionCombo.IsEnabled = false;
                            versionCombo.ItemsSource = new[] { new OptiComboItem("", "暂无本地包，请导入或放入目录") };
                            versionCombo.SelectedIndex = 0;
                            localActionStatus.Text = "可导入多个 .zip / .7z / .rar 包或放入解压目录，随时切换不同版本。";
                            localActionStatus.Visibility = Visibility.Visible;
                            return;
                        }
                        var items = locals.Select(o => new OptiComboItem(o.Value, o.Label)).ToList();
                        versionCombo.IsEnabled = true;
                        versionCombo.ItemsSource = items;
                        var match = !string.IsNullOrWhiteSpace(desiredValue)
                            ? items.FindIndex(i => string.Equals(i.Value, desiredValue, StringComparison.OrdinalIgnoreCase)
                                                   || string.Equals(Path.GetFileName(i.Value), Path.GetFileName(desiredValue), StringComparison.OrdinalIgnoreCase))
                            : 0;
                        versionCombo.SelectedIndex = match >= 0 ? match : 0;
                        if (versionCombo.SelectedValue is string picked && !string.Equals(cfg.LocalPackage, picked, StringComparison.OrdinalIgnoreCase))
                        {
                            cfg.LocalPackage = picked;
                            QueueOptiConfigSave(game.Id, cfg);
                        }
                        localActionStatus.Text = $"已识别 {items.Count} 个本地 OptiScaler 包（切换版本时会自动干净还原旧版）";
                        localActionStatus.Visibility = Visibility.Visible;
                    }
                    finally { suppressVersionSelection = false; }
                });
                return;
            }

            suppressVersionSelection = true;
            versionCombo.IsEnabled = true;
            versionCombo.ItemsSource = new[] { new OptiComboItem(desiredValue, string.IsNullOrEmpty(desiredValue) ? "最新版（加载中…）" : desiredValue) };
            versionCombo.SelectedIndex = 0;
            suppressVersionSelection = false;
            try
            {
                var options = await OptiScalerService.GetVersionOptionsAsync(channel);
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_optiSettingsOpen || _game?.Id != game.Id || seq != versionLoadSeq) return;
                    suppressVersionSelection = true;
                    try
                    {
                        var items = options.Select(o => new OptiComboItem(o.Value, o.Label)).ToList();
                        if (items.Count == 0) items.Add(new OptiComboItem("", "最新版"));
                        if (channel == "stable")
                        {
                            var existingV095 = items.FirstOrDefault(i => i.Value.Equals("v0.9.5", StringComparison.OrdinalIgnoreCase));
                            var hasCheck = existingV095?.Label.Contains('✓') ?? false;
                            items.RemoveAll(i => i.Value.Equals("v0.9.5", StringComparison.OrdinalIgnoreCase));
                            items.Insert(Math.Min(1, items.Count), new OptiComboItem("v0.9.5",
                                hasCheck ? "v0.9.5（卡片实时超分）  ✓" : "v0.9.5（卡片实时超分）"));
                        }
                        versionCombo.ItemsSource = items;
                        var match = items.FindIndex(i => string.Equals(i.Value, desiredValue, StringComparison.OrdinalIgnoreCase));
                        versionCombo.SelectedIndex = match >= 0 ? match : 0;
                    }
                    finally { suppressVersionSelection = false; }
                });
            }
            catch { }
        }

        var importLocalBtn = SecondaryIconButton("导入本地包", "\uE8E5", async () =>
        {
            try
            {
                var file = await Picker(".zip", ".7z", ".rar").PickSingleFileAsync();
                if (file is null || !_optiSettingsOpen || _game?.Id != game.Id) return;
                localActionStatus.Text = $"正在导入并校验 {file.Name}…";
                localActionStatus.Visibility = Visibility.Visible;
                var (ok, storedPath, msg) = await OptiScalerService.ImportLocalPackageAsync(file.Path);
                if (!_optiSettingsOpen || _game?.Id != game.Id) return;
                if (SettingsService.Current.UiSoundEnabled)
                    UiSound.Play(ok ? UiSoundKind.Confirm : UiSoundKind.Error);
                localActionStatus.Text = msg;
                localActionStatus.Visibility = Visibility.Visible;
                if (ok)
                {
                    cfg.Channel = "local";
                    cfg.LocalPackage = storedPath;
                    cfg.VersionTag = "";
                    QueueOptiConfigSave(game.Id, cfg);
                    await ReloadChannelVersionsAsync("local", storedPath);
                }
            }
            catch (Exception ex)
            {
                if (_optiSettingsOpen && _game?.Id == game.Id)
                {
                    localActionStatus.Text = "导入失败：" + ex.Message;
                    localActionStatus.Visibility = Visibility.Visible;
                }
            }
        });
        localActionRow.Children.Add(importLocalBtn);

        var localFolderBtn = SecondaryIconButton("打开本地包目录", "\uE838", () =>
        {
            OptiScalerService.OpenLocalFolder();
            return Task.CompletedTask;
        });
        Grid.SetColumn(localFolderBtn, 1);
        localActionRow.Children.Add(localFolderBtn);
        localActionRow.Visibility = string.Equals(cfg.Channel, "local", StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible
            : Visibility.Collapsed;

        channelCombo.SelectionChanged += (_, _) =>
        {
            if (channelCombo.SelectedValue is not string ch) return;
            cfg.Channel = ch;
            if (!string.Equals(ch, "local", StringComparison.OrdinalIgnoreCase))
                cfg.VersionTag = "";
            QueueOptiConfigSave(game.Id, cfg);
            _ = ReloadChannelVersionsAsync(ch, string.Equals(ch, "local", StringComparison.OrdinalIgnoreCase) ? (cfg.LocalPackage ?? "") : "");
        };
        versionCombo.SelectionChanged += (_, _) =>
        {
            if (suppressVersionSelection || !versionCombo.IsEnabled || versionCombo.SelectedValue is not string val) return;
            if (string.Equals(cfg.Channel, "local", StringComparison.OrdinalIgnoreCase))
            {
                cfg.LocalPackage = val;
                cfg.VersionTag = "";
            }
            else
            {
                cfg.VersionTag = val;
            }
            QueueOptiConfigSave(game.Id, cfg);
        };

        pkgStack.Children.Add(BuildOptiLabeledRow("版本渠道", "正式版 / 测试版 / 中文版 / 本地包", channelCombo));
        pkgStack.Children.Add(BuildOptiLabeledRow("指定版本", "支持多版本并存，切换注入自动清理旧版", versionCombo));
        pkgStack.Children.Add(localActionRow);
        pkgStack.Children.Add(localActionStatus);
        var initialDesiredVer = string.Equals(cfg.Channel, "local", StringComparison.OrdinalIgnoreCase)
            ? (cfg.LocalPackage ?? "")
            : cfg.VersionTag;
        _ = ReloadChannelVersionsAsync(cfg.Channel, initialDesiredVer);

        var dllCombo = BuildOptiComboBox(OptiScalerService.ProxyOptions, cfg.DllName, enabled: true, "注入代理 DLL");
        dllCombo.SelectionChanged += (_, _) =>
        {
            if (dllCombo.SelectedValue is not string dll) return;
            cfg.DllName = dll;
            QueueOptiConfigSave(game.Id, cfg);
        };
        pkgStack.Children.Add(BuildOptiLabeledRow("代理 DLL 名", "自动模式按 Wiki 建议选择", dllCombo));

        if (state?.HasExecutable == true)
        {
            var applyVersionBtn = SecondaryIconButton(
                state.IsInjected ? "切换为此版本并重新注入" : "按所选版本立即注入",
                "\uE8C8",
                async () =>
                {
                    CloseOptiSettings();
                    await HandleOptiPrimaryClickAsync(game);
                });
            applyVersionBtn.Background = LauncherPageTheme.AccentTint;
            applyVersionBtn.BorderBrush = LauncherPageTheme.Accent;
            pkgStack.Children.Add(applyVersionBtn);
        }
        host.Children.Add(WrapOptiSectionCard(pkgStack));

        // 3. FSR4 模型文件设置
        var fsr4Stack = new StackPanel { Spacing = 10 };
        fsr4Stack.Children.Add(BuildOptiCardTitle("FSR4 附加模型", "\uE8B7"));

        var fsr4FilesCombo = BuildOptiComboBox(OptiScalerService.Fsr4FilesOptions, cfg.Fsr4Files, enabled: true, "FSR4 模型变体");
        var fsr4VerCombo = new ComboBox
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinWidth = 148,
            CornerRadius = GetOptiControlRadius(8),
            DisplayMemberPath = "Label",
            SelectedValuePath = "Value"
        };
        AttachComboCloseGuard(fsr4VerCombo);
        AutomationProperties.SetName(fsr4VerCombo, "FSR4 模型版本");

        var fsr4LoadSeq = 0;
        var suppressFsr4VerSelection = false;
        async Task ReloadFsr4VersionsAsync(string variant, string desiredTag)
        {
            var seq = ++fsr4LoadSeq;
            var isXmx = string.Equals(variant, OptiScalerService.XmxVariant, StringComparison.OrdinalIgnoreCase);
            fsr4VerCombo.IsEnabled = !isXmx;
            if (isXmx)
            {
                var xmxOpts = await OptiScalerService.GetFsr4VersionOptionsAsync(OptiScalerService.XmxVariant);
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_optiSettingsOpen || _game?.Id != game.Id || seq != fsr4LoadSeq) return;
                    suppressFsr4VerSelection = true;
                    try
                    {
                        var label = xmxOpts.Length > 0 ? xmxOpts[0].Label : $"FSR4 OR DLSS4 ({OptiScalerService.XmxTag})";
                        fsr4VerCombo.ItemsSource = new[] { new OptiComboItem(OptiScalerService.XmxTag, label) };
                        fsr4VerCombo.SelectedIndex = 0;
                    }
                    finally { suppressFsr4VerSelection = false; }
                });
                return;
            }
            suppressFsr4VerSelection = true;
            fsr4VerCombo.ItemsSource = new[] { new OptiComboItem(desiredTag, string.IsNullOrEmpty(desiredTag) ? "最新版（加载中…）" : desiredTag) };
            fsr4VerCombo.SelectedIndex = 0;
            suppressFsr4VerSelection = false;
            try
            {
                var options = await OptiScalerService.GetFsr4VersionOptionsAsync(variant);
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_optiSettingsOpen || _game?.Id != game.Id || seq != fsr4LoadSeq) return;
                    suppressFsr4VerSelection = true;
                    try
                    {
                        var items = options.Select(o => new OptiComboItem(o.Value, o.Label)).ToList();
                        if (items.Count == 0) items.Add(new OptiComboItem("", "最新版"));
                        fsr4VerCombo.ItemsSource = items;
                        var match = items.FindIndex(i => string.Equals(i.Value, desiredTag, StringComparison.OrdinalIgnoreCase));
                        fsr4VerCombo.SelectedIndex = match >= 0 ? match : 0;
                    }
                    finally { suppressFsr4VerSelection = false; }
                });
            }
            catch { }
        }

        fsr4FilesCombo.SelectionChanged += (_, _) =>
        {
            if (fsr4FilesCombo.SelectedValue is not string v) return;
            cfg.Fsr4Files = v;
            cfg.Fsr4VersionTag = string.Equals(v, OptiScalerService.XmxVariant, StringComparison.OrdinalIgnoreCase)
                ? OptiScalerService.XmxTag
                : "";
            QueueOptiConfigSave(game.Id, cfg);
            _ = ReloadFsr4VersionsAsync(v, cfg.Fsr4VersionTag);
        };
        fsr4VerCombo.SelectionChanged += (_, _) =>
        {
            if (suppressFsr4VerSelection || !fsr4VerCombo.IsEnabled || fsr4VerCombo.SelectedValue is not string tag) return;
            cfg.Fsr4VersionTag = tag;
            QueueOptiConfigSave(game.Id, cfg);
        };

        fsr4Stack.Children.Add(BuildOptiLabeledRow("模型精度", "INT8 通用 / FP8 限 90 系 / XMX 限 Intel", fsr4FilesCombo));
        fsr4Stack.Children.Add(BuildOptiLabeledRow("FSR4 版本", "支持独立部署到已注入的游戏目录", fsr4VerCombo));
        if (state?.IsInjected == true)
        {
            var deployNowBtn = SecondaryIconButton("立即部署所选 FSR4 模型到游戏", "\uE896", async () =>
            {
                CloseOptiSettings();
                var fresh = _currentOptiState ?? state;
                fresh.Config.Fsr4Files = cfg.Fsr4Files;
                fresh.Config.Fsr4VersionTag = cfg.Fsr4VersionTag;
                await HandleOptiDeployFsr4ClickAsync(game, fresh);
            });
            fsr4Stack.Children.Add(deployNowBtn);
        }
        _ = ReloadFsr4VersionsAsync(cfg.Fsr4Files, cfg.Fsr4VersionTag);
        host.Children.Add(WrapOptiSectionCard(fsr4Stack));

        // 4. 快捷目录与返回
        var dirRow = new Grid { ColumnSpacing = 8 };
        dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var openCacheBtn = SecondaryIconButton("打开缓存与备份目录", "\uE8B7", () =>
        {
            OptiScalerService.OpenFolder();
            return Task.CompletedTask;
        });
        dirRow.Children.Add(openCacheBtn);

        var openGameDirBtn = SecondaryIconButton("打开游戏目录", "\uE838", () =>
        {
            var dir = _currentOptiState?.GameDir;
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true }); }
                catch { }
            }
            return Task.CompletedTask;
        });
        openGameDirBtn.IsEnabled = !string.IsNullOrWhiteSpace(_currentOptiState?.GameDir) && Directory.Exists(_currentOptiState.GameDir);
        Grid.SetColumn(openGameDirBtn, 1);
        dirRow.Children.Add(openGameDirBtn);
        host.Children.Add(dirRow);

        var backButton = SecondaryIconButton("返回 Opti 面板", "\uE72B", () =>
        {
            CloseOptiSettings();
            return Task.CompletedTask;
        });
        backButton.HorizontalContentAlignment = HorizontalAlignment.Center;
        host.Children.Add(backButton);

        return pickExeBtn;
    }

    // ---- 异步加载、注入、还原、重启应用与实时写入 ----

    private async Task RefreshOptiStateAsync(GameLibraryEntry game, bool rebuildOnComplete)
    {
        CancelOptiOperations();
        var opSeq = _optiOpSeq;
        var cts = new CancellationTokenSource();
        _optiCts = cts;
        var token = cts.Token;
        try
        {
            var (state, iniWriteUtc) = await LoadOptiStateWithTimestampAsync(game);
            if (token.IsCancellationRequested || _optiOpSeq != opSeq || _game?.Id != game.Id) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (token.IsCancellationRequested || _optiOpSeq != opSeq || _game?.Id != game.Id) return;
                SetCurrentOptiState(state, game.Id, iniWriteUtc);
                if (rebuildOnComplete && !_optiSettingsOpen)
                    RebuildOptiSectionOnly(focusContent: CurrentDetailCardId == GameLibraryCardIds.OptiScaler && !_detailCursorOnNavBar);
            });
        }
        catch { }
    }

    private async Task HandleOptiPrimaryClickAsync(GameLibraryEntry game)
    {
        if (_optiBusy || _game?.Id != game.Id) return;
        GameOptiState state;
        if (_currentOptiState is not null && _optiStateGameId == game.Id)
        {
            state = _currentOptiState;
        }
        else
        {
            var (loaded, iniWriteUtc) = await LoadOptiStateWithTimestampAsync(game);
            if (_optiBusy || _game?.Id != game.Id) return;
            state = loaded;
            SetCurrentOptiState(state, game.Id, iniWriteUtc);
        }

        if (!state.HasExecutable)
        {
            var res = await ShowConfirmDialogAsync(
                "未定位游戏主程序",
                "未能自动找到该游戏的可执行文件（.exe），需要手动指定后才能注入 OptiScaler。",
                "去设置",
                subtitle: game.DisplayName,
                glyph: "\uE7BA",
                tone: DialogTone.Warning,
                detailNote: "前往设置页选择游戏安装目录下的主程序文件（如 *-Win64-Shipping.exe）。");
            if (res == ContentDialogResult.Primary && !_optiBusy && _game?.Id == game.Id) OpenOptiSettings();
            return;
        }

        if (state.IsInjected)
        {
            var confirm = await ShowConfirmDialogAsync(
                "重新注入 OptiScaler",
                $"「{game.DisplayName}」当前已注入 OptiScaler，是否按最新配置覆盖更新组件文件？",
                "重新注入",
                subtitle: $"当前代理：{state.ActiveProxyDll}",
                glyph: "\uE8C8",
                tone: DialogTone.Accent,
                badgeText: "已注入状态");
            if (confirm != ContentDialogResult.Primary || _optiBusy || _game?.Id != game.Id) return;
        }
        else if (state.Inspection?.Status == "❌")
        {
            var warn = await ShowConfirmDialogAsync(
                "不建议注入 OptiScaler",
                $"OptiScaler Wiki 标记「{game.DisplayName}」暂不支持适配，强行注入可能导致闪退、无法启动或触发反作弊拦截。",
                "仍要注入",
                subtitle: "兼容性风险提示",
                glyph: "\uE7BA",
                tone: DialogTone.Danger,
                badgeText: "Wiki 标记不支持",
                detailNote: !string.IsNullOrWhiteSpace(state.Inspection.Note) ? $"Wiki 备注：{state.Inspection.Note}" : null);
            if (warn != ContentDialogResult.Primary || _optiBusy || _game?.Id != game.Id) return;
        }

        CancelOptiOperations();
        var opSeq = _optiOpSeq;
        var cts = new CancellationTokenSource();
        _optiCts = cts;
        _optiBusy = true;
        SetOptiButtonsBusy(true, "正在注入…");
        ShowOptiStatus("准备注入 OptiScaler…", progress: null);

        try
        {
            var (ok, message) = await GameLibraryOptiService.InjectAsync(
                game,
                state,
                (text, progress) => DispatcherQueue.TryEnqueue(() =>
                {
                    if (_optiOpSeq == opSeq && _game?.Id == game.Id)
                        ShowOptiStatus(text, progress);
                }),
                cts.Token);

            if (_optiOpSeq != opSeq || _game?.Id != game.Id) return;

            if (SettingsService.Current.UiSoundEnabled)
                UiSound.Play(ok ? UiSoundKind.Confirm : UiSoundKind.Error);

            var (fresh, freshIniUtc) = await LoadOptiStateWithTimestampAsync(game);
            if (_optiOpSeq != opSeq || _game?.Id != game.Id) return;

            _optiPendingRestart = false;
            SetCurrentOptiState(fresh, game.Id, freshIniUtc);
            _optiBusy = false;
            if (!_optiSettingsOpen)
            {
                RebuildOptiSectionOnly(focusContent: CurrentDetailCardId == GameLibraryCardIds.OptiScaler && !_detailCursorOnNavBar);
                ShowOptiStatus(message, progress: null, autoHideMs: ok ? 3600 : 5000);
            }
        }
        catch (Exception ex)
        {
            if (_optiOpSeq == opSeq)
            {
                _optiBusy = false;
                if (_game?.Id == game.Id)
                {
                    SetOptiButtonsBusy(false);
                    ShowOptiStatus("注入失败：" + ex.Message, progress: null, autoHideMs: 5000);
                }
            }
        }
    }

    private async Task HandleOptiRestoreClickAsync(GameLibraryEntry game)
    {
        if (_optiBusy || _game?.Id != game.Id) return;
        var state = _currentOptiState;
        if (state is null || _optiStateGameId != game.Id || !state.HasBackup) return;

        var confirm = await ShowConfirmDialogAsync(
            "还原 OptiScaler 注入",
            $"确定移除「{game.DisplayName}」目录中注入的 OptiScaler 组件文件？",
            "还原",
            subtitle: "恢复游戏原始目录状态",
            glyph: "\uE777",
            tone: DialogTone.Warning,
            detailNote: "将自动恢复注入前备份的原版 DLL 文件，不会影响游戏存档与本体数据。");
        if (confirm != ContentDialogResult.Primary || _optiBusy || _game?.Id != game.Id) return;

        CancelOptiOperations();
        var opSeq = _optiOpSeq;
        _optiBusy = true;
        SetOptiButtonsBusy(true, "正在还原…");
        ShowOptiStatus("正在还原备份文件…", progress: null);

        try
        {
            var (ok, message) = await GameLibraryOptiService.RestoreAsync(game, state);
            if (_optiOpSeq != opSeq || _game?.Id != game.Id) return;

            if (SettingsService.Current.UiSoundEnabled)
                UiSound.Play(ok ? UiSoundKind.Confirm : UiSoundKind.Error);

            var (fresh, freshIniUtc) = await LoadOptiStateWithTimestampAsync(game);
            if (_optiOpSeq != opSeq || _game?.Id != game.Id) return;

            _optiPendingRestart = false;
            SetCurrentOptiState(fresh, game.Id, freshIniUtc);
            _optiBusy = false;
            if (!_optiSettingsOpen)
            {
                RebuildOptiSectionOnly(focusContent: CurrentDetailCardId == GameLibraryCardIds.OptiScaler && !_detailCursorOnNavBar);
                ShowOptiStatus(message, progress: null, autoHideMs: 3600);
            }
        }
        catch (Exception ex)
        {
            if (_optiOpSeq == opSeq)
            {
                _optiBusy = false;
                if (_game?.Id == game.Id)
                {
                    SetOptiButtonsBusy(false);
                    ShowOptiStatus("还原失败：" + ex.Message, progress: null, autoHideMs: 5000);
                }
            }
        }
    }

    private async Task HandleOptiRestartGameAsync(GameLibraryEntry game, GameOptiState state)
    {
        if (_optiBusy || _game?.Id != game.Id) return;
        var confirm = await ShowConfirmDialogAsync(
            "重启游戏应用配置",
            $"是否立即关闭并重新启动「{game.DisplayName}」，以加载最新的 OptiScaler.ini 参数？",
            "重启游戏",
            subtitle: "部分核心参数需重启生效",
            glyph: "\uE72C",
            tone: DialogTone.Accent,
            detailNote: "重启将重新载入帧生成管道、浮层样式等尚未生效的配置。");
        if (confirm != ContentDialogResult.Primary || _optiBusy || _game?.Id != game.Id) return;

        CancelOptiOperations();
        var opSeq = _optiOpSeq;
        _optiBusy = true;
        SetOptiButtonsBusy(true);
        ShowOptiStatus("正在重启游戏以应用最新 OptiScaler.ini 参数…", null);
        try
        {
            var (ok, message) = await GameLibraryOptiService.RestartGameToApplyAsync(game, state);
            if (_optiOpSeq != opSeq || _game?.Id != game.Id) return;

            if (SettingsService.Current.UiSoundEnabled)
                UiSound.Play(ok ? UiSoundKind.Confirm : UiSoundKind.Error);
            if (ok) _optiPendingRestart = false;

            var (fresh, freshIniUtc) = await LoadOptiStateWithTimestampAsync(game);
            if (_optiOpSeq != opSeq || _game?.Id != game.Id) return;

            SetCurrentOptiState(fresh, game.Id, freshIniUtc);
            _optiBusy = false;
            if (!_optiSettingsOpen)
            {
                RebuildOptiSectionOnly(focusContent: CurrentDetailCardId == GameLibraryCardIds.OptiScaler && !_detailCursorOnNavBar);
                ShowOptiStatus(message, null, autoHideMs: 3600);
            }
        }
        catch (Exception ex)
        {
            if (_optiOpSeq == opSeq)
            {
                _optiBusy = false;
                if (_game?.Id == game.Id)
                {
                    SetOptiButtonsBusy(false);
                    ShowOptiStatus("重启游戏失败：" + ex.Message, null, autoHideMs: 4000);
                }
            }
        }
    }

    private async Task SendLiveToggleAndNotifyAsync(Guid gameId, string exeName, ushort vk, string successText)
    {
        var sent = await GameLibraryOptiService.SendLiveHotkeyToGameAsync(exeName, vk);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_game?.Id != gameId || _optiSettingsOpen) return;
            ShowOptiStatus(sent ? successText : "已写入 OptiScaler.ini（未检测到游戏主窗口，重启游戏后生效）", null, autoHideMs: 3000);
        });
    }

    private async Task HandleOptiDeployFsr4ClickAsync(GameLibraryEntry game, GameOptiState state)
    {
        if (_optiBusy || _game?.Id != game.Id) return;
        var closeRunning = false;
        var exeName = state.ExeName;
        var isRunning = !string.IsNullOrWhiteSpace(exeName)
            && await Task.Run(() => OptiScalerService.IsProcessAlive(exeName));
        if (_optiBusy || _game?.Id != game.Id) return;
        if (isRunning)
        {
            var confirm = await ShowConfirmDialogAsync(
                "部署 FSR4 模型",
                $"「{game.DisplayName}」正在运行，部署 FSR4 模型 DLL 需要先关闭游戏。",
                "关闭并部署",
                subtitle: $"FSR4 模型：{Fsr4VariantShortLabel(state.Config.Fsr4Files)}",
                glyph: "\uE896",
                tone: DialogTone.Accent,
                detailNote: "部署后将自动启用 OptiScaler.ini 中的 Fsr4Update 与 INT8 开关，不影响现有备份。");
            if (confirm != ContentDialogResult.Primary || _optiBusy || _game?.Id != game.Id) return;
            closeRunning = true;
        }

        CancelOptiOperations();
        var opSeq = _optiOpSeq;
        var cts = new CancellationTokenSource();
        _optiCts = cts;
        _optiBusy = true;
        SetOptiButtonsBusy(true, "正在部署 FSR4…");
        ShowOptiStatus("正在准备 FSR4 模型…", progress: null);

        try
        {
            var (ok, message) = await GameLibraryOptiService.DeployFsr4ModelAsync(
                game,
                state,
                closeRunning,
                (text, progress) => DispatcherQueue.TryEnqueue(() =>
                {
                    if (_optiOpSeq == opSeq && _game?.Id == game.Id)
                        ShowOptiStatus(text, progress);
                }),
                cts.Token);

            if (_optiOpSeq != opSeq || _game?.Id != game.Id) return;

            if (SettingsService.Current.UiSoundEnabled)
                UiSound.Play(ok ? UiSoundKind.Confirm : UiSoundKind.Error);

            var (fresh, freshIniUtc) = await LoadOptiStateWithTimestampAsync(game);
            if (_optiOpSeq != opSeq || _game?.Id != game.Id) return;

            _optiPendingRestart = false;
            SetCurrentOptiState(fresh, game.Id, freshIniUtc);
            _optiBusy = false;
            if (!_optiSettingsOpen)
            {
                RebuildOptiSectionOnly(focusContent: CurrentDetailCardId == GameLibraryCardIds.OptiScaler && !_detailCursorOnNavBar);
                ShowOptiStatus(message, progress: null, autoHideMs: ok ? 3800 : 5200);
            }
        }
        catch (Exception ex)
        {
            if (_optiOpSeq == opSeq)
            {
                _optiBusy = false;
                if (_game?.Id == game.Id)
                {
                    SetOptiButtonsBusy(false);
                    ShowOptiStatus("部署 FSR4 失败：" + ex.Message, progress: null, autoHideMs: 5000);
                }
            }
        }
    }

    private void CommitOptiUpscaler(GameLibraryEntry game, GameOptiState state)
    {
        if (state.IsGameRunning)
        {
            if (state.SupportsLiveUpscaler)
            {
                var commitSeq = ++_optiUpscalerCommitSeq;
                var exePath = state.ExePath;
                var upscaler = state.Menu.Upscaler;
                var fsr4Preset = state.Menu.Fsr4Preset;
                state.UpscalerRequest = null;
                state.UpscalerResult = OptiSwitchResult.Pending;
                CommitOptiMenuChange(game, state, immediate: true, requiresRestartIfRunning: false);

                _ = Task.Run(() => OptiLiveUpscaler.Send(exePath, upscaler, fsr4Preset)).ContinueWith(t =>
                {
                    var req = t.IsCompletedSuccessfully ? t.Result : null;
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (commitSeq != _optiUpscalerCommitSeq || _currentOptiState != state || _game?.Id != game.Id)
                            return;
                        state.UpscalerRequest = req;
                        state.UpscalerResult = req.HasValue ? OptiSwitchResult.Pending : OptiSwitchResult.NoBridge;
                        if (req is { } request)
                        {
                            _ = CheckOptiSwitchAsync(state, request);
                        }
                        else
                        {
                            _optiPendingRestart = true;
                            _refreshOptiUpscalerControls?.Invoke();
                            UpdateOptiLiveStatusDashboard(state);
                        }
                    });
                });
                return;
            }

            state.UpscalerRequest = null;
            state.UpscalerResult = null;
            CommitOptiMenuChange(game, state, immediate: true, requiresRestartIfRunning: true);
            ShowOptiStatus("已写入 OptiScaler.ini，请点击「重启生效」或在游戏中按 Insert 切换", null, autoHideMs: 3600);
            return;
        }

        CommitOptiMenuChange(game, state, immediate: true, requiresRestartIfRunning: false);
        if (string.Equals(state.Menu.Upscaler, "fsr4", StringComparison.OrdinalIgnoreCase)
            && !state.IsFsr4ReadyForConfig)
            ShowOptiStatus($"已写入 FSR4 配置，点击下方「立即部署 FSR4 模型」可自动下载 {Fsr4VariantShortLabel(state.Config.Fsr4Files)}", null, autoHideMs: 4200);
    }

    private async Task CheckOptiSwitchAsync(GameOptiState state, OptiLiveUpscaler.Request request)
    {
        // 游戏暂停或首次加载 FSR4 模型（约 2–3 秒）时多轮查询，切换卡片不撤销已经投递的选择。
        for (var i = 0; i < 30; i++)
        {
            await Task.Delay(150);
            if (_currentOptiState != state || state.UpscalerRequest != request) return;
            await SyncOptiUpscalerAsync(state);
        }
    }

    private async Task SyncOptiUpscalerAsync(GameOptiState state, bool force = false)
    {
        if (state != _currentOptiState || !state.IsGameRunning || !state.SupportsLiveUpscaler) return;
        if (!force && _optiSyncUpscalerCount > 0) return;
        var gameId = _optiStateGameId;
        var exePath = state.ExePath;
        var request = state.UpscalerRequest;
        _optiSyncUpscalerCount++;
        try
        {
            var (result, actual) = await Task.Run(() =>
            {
                var r = request is { } req ? OptiLiveUpscaler.ReadResult(req) : (OptiSwitchResult?)null;
                if (r == OptiSwitchResult.Pending)
                    return (r, (OptiLiveUpscaler.Snapshot?)null);
                return (r, OptiLiveUpscaler.ReadCurrent(exePath));
            });
            if (state != _currentOptiState || _optiStateGameId != gameId || _game?.Id != gameId) return;
            if (result == OptiSwitchResult.Pending) return;
            if (request is not null && state.UpscalerRequest != request) return;
            if (!force && result is null && actual == state.CurrentUpscaler && state.UpscalerResult.HasValue) return;
            state.CurrentUpscaler = actual;
            state.UpscalerRequest = null;
            state.UpscalerResult = actual switch
            {
                null => OptiSwitchResult.NoBridge,
                { Engine.Length: 0 } => OptiSwitchResult.Inactive,
                _ => result ?? OptiSwitchResult.Applied
            };
            // 若实时切换返回 Unsupported（例如游戏启动时 Fsr4Update/INT8 尚未开启），
            // OptiScaler.ini 已同步补写，提示用户可直接「重启生效」。
            if (state.UpscalerResult is OptiSwitchResult.Unsupported or OptiSwitchResult.NoBridge)
                _optiPendingRestart = true;
            _refreshOptiUpscalerControls?.Invoke();
            UpdateOptiLiveStatusDashboard(state);
        }
        finally
        {
            _optiSyncUpscalerCount = Math.Max(0, _optiSyncUpscalerCount - 1);
        }
    }

    private void CommitOptiMenuChange(GameLibraryEntry game, GameOptiState state, bool immediate, bool requiresRestartIfRunning)
    {
        state.Config.Menu = state.Menu.Clone();
        if (requiresRestartIfRunning && state.IsGameRunning)
            _optiPendingRestart = true;
        UpdateOptiLiveStatusDashboard(state);

        if (immediate)
        {
            CancelOptiSliderDebounce();
            WriteOptiMenuNow(game, state);
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
            return;
        }

        CancelOptiSliderDebounce();
        var cts = new CancellationTokenSource();
        _optiSliderDebounceCts = cts;
        var token = cts.Token;
        _ = Task.Delay(160, token).ContinueWith(_ =>
        {
            if (token.IsCancellationRequested) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (token.IsCancellationRequested || _game?.Id != game.Id) return;
                WriteOptiMenuNow(game, state);
            });
        });
    }

    private void QueueOptiConfigSave(Guid gameId, GameLibraryOptiConfig config)
    {
        var snapshot = CloneOptiConfig(config);
        _ = Task.Run(async () =>
        {
            await _optiWriteGate.WaitAsync().ConfigureAwait(false);
            try { GameLibraryOptiService.SaveConfig(gameId, snapshot); }
            catch { }
            finally { _optiWriteGate.Release(); }
        });
    }

    private void WriteOptiMenuNow(GameLibraryEntry game, GameOptiState state)
    {
        var gameId = game.Id;
        var configSnapshot = CloneOptiConfig(state.Config);
        var menuSnapshot = state.Menu.Clone();
        var isInjected = state.IsInjected;
        var iniPath = state.IniPath;
        var enableFsr4 = state.HasFsr4Files || state.HasBuiltInFsr4
                         || string.Equals(menuSnapshot.Upscaler, "fsr4", StringComparison.OrdinalIgnoreCase);
        var writeSeq = ++_optiWriteSeq;

        _ = Task.Run(async () =>
        {
            var ok = false;
            var iniWriteUtc = DateTime.MinValue;
            await _optiWriteGate.WaitAsync().ConfigureAwait(false);
            try
            {
                GameLibraryOptiService.SaveConfig(gameId, configSnapshot);
                if (!isInjected || string.IsNullOrWhiteSpace(iniPath)) return;
                ok = GameLibraryOptiService.WriteMenuToIni(
                    iniPath, menuSnapshot, configSnapshot.Fsr4Files, configSnapshot.Fsr4VersionTag, enableFsr4);
                if (ok && File.Exists(iniPath))
                {
                    try { iniWriteUtc = File.GetLastWriteTimeUtc(iniPath); } catch { }
                }
            }
            catch { }
            finally
            {
                _optiWriteGate.Release();
            }

            DispatcherQueue.TryEnqueue(() =>
            {
                if (writeSeq != _optiWriteSeq || _game?.Id != gameId) return;
                if (iniWriteUtc != DateTime.MinValue)
                    _optiLastIniWriteUtc = iniWriteUtc;
                if (_optiSyncBadgeText is not null)
                    _optiSyncBadgeText.Text = ok ? "已同步 OptiScaler.ini" : "写入 INI 失败";
                if (ReferenceEquals(_currentOptiState, state))
                    UpdateOptiLiveStatusDashboard(state);
            });
        });
    }

    private void SelectComboValueSilently(ComboBox? combo, string value)
    {
        if (combo?.ItemsSource is not IEnumerable<OptiComboItem> items) return;
        var list = items.ToList();
        var idx = list.FindIndex(i => string.Equals(i.Value, value, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;
        _optiSuppressComboEvents = true;
        try { combo.SelectedIndex = idx; }
        finally { _optiSuppressComboEvents = false; }
    }

    private void SetOptiButtonsBusy(bool busy, string? busyTitle = null)
    {
        if (_optiPrimaryButton is not null) _optiPrimaryButton.IsEnabled = !busy;
        if (_optiRestoreButton is not null)
            _optiRestoreButton.IsEnabled = !busy && (_currentOptiState?.HasBackup ?? false);
        if (_optiPrimaryTitle is not null)
        {
            if (busy && busyTitle is not null)
            {
                _optiPrimaryIdleTitle ??= _optiPrimaryTitle.Text;
                _optiPrimaryTitle.Text = busyTitle;
            }
            else if (!busy && _optiPrimaryIdleTitle is not null)
            {
                _optiPrimaryTitle.Text = _optiPrimaryIdleTitle;
                _optiPrimaryIdleTitle = null;
            }
        }
    }

    private void ShowOptiStatus(string message, double? progress, int autoHideMs = 0)
    {
        if (_optiStatusBanner is null || _optiStatusText is null || _optiProgressBar is null) return;
        _optiStatusText.Text = message;
        if (progress is { } p)
        {
            _optiProgressBar.Visibility = Visibility.Visible;
            _optiProgressBar.Value = Math.Clamp(p * 100.0, 0, 100);
        }
        else
        {
            _optiProgressBar.Visibility = Visibility.Collapsed;
        }
        _optiStatusBanner.Visibility = Visibility.Visible;

        if (autoHideMs > 0)
        {
            var captured = message;
            _ = Task.Delay(autoHideMs).ContinueWith(_ => DispatcherQueue.TryEnqueue(() =>
            {
                if (_optiStatusBanner is not null && _optiStatusText?.Text == captured && !_optiBusy)
                    _optiStatusBanner.Visibility = Visibility.Collapsed;
            }));
        }
    }

    // ---- 控件构建与标签格式化辅助 ----

    private sealed record OptiComboItem(string Value, string Label);

    private static bool IsAutoOrOff(string? value) =>
        string.IsNullOrWhiteSpace(value)
        || value.Equals("auto", StringComparison.OrdinalIgnoreCase)
        || value.Equals("nofg", StringComparison.OrdinalIgnoreCase);

    private static string BuildOptiPrimarySubtext(GameOptiState state)
    {
        if (!state.HasExecutable) return "未检测到 .exe · 请在设置中选择";
        if (state.IsInjected)
        {
            var ver = !string.IsNullOrWhiteSpace(state.InstalledVersionShort)
                ? state.InstalledVersionShort
                : state.InstalledPackageLabel;
            var mode = state.SupportsLiveUpscaler
                ? "实时超分"
                : (!string.IsNullOrWhiteSpace(state.InstalledChannel) ? ChannelLabel(state.InstalledChannel) : "");
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(ver)) parts.Add(ver);
            if (!string.IsNullOrWhiteSpace(state.ActiveProxyDll)) parts.Add(state.ActiveProxyDll);
            if (!string.IsNullOrWhiteSpace(mode)) parts.Add(mode);
            return parts.Count > 0 ? string.Join(" · ", parts) : "点此重新注入/切换版本";
        }
        var targetVer = string.Equals(state.Config.Channel, "local", StringComparison.OrdinalIgnoreCase)
            ? (!string.IsNullOrWhiteSpace(state.Config.LocalPackage) ? Path.GetFileName(state.Config.LocalPackage) : "本地包")
            : (!string.IsNullOrWhiteSpace(state.Config.VersionTag)
                ? $"{ChannelLabel(state.Config.Channel)} {state.Config.VersionTag}"
                : ChannelLabel(state.Config.Channel));
        return state.Inspection?.Status switch
        {
            "✅" => $"支持适配 · {state.ActiveProxyDll} · {targetVer}",
            "❌" => $"不建议注入 · Wiki 标记不支持",
            "💥" => $"有兼容冲突 · {state.ActiveProxyDll} · 谨慎注入",
            _ => $"{state.ActiveProxyDll} · {targetVer}"
        };
    }

    private static string Fsr4VariantShortLabel(string? variant) => OptiScalerService.NormalizeFsr4Variant(variant) switch
    {
        "fp8" => "FP8 (RDNA4)",
        "xmx" => "XMX (Intel)",
        _ => "INT8"
    };

    private static string ChannelLabel(string? channel) => (channel ?? "").ToLowerInvariant() switch
    {
        "beta" => "测试版",
        "zh" => "中文版",
        "local" => "本地包",
        _ => "正式版"
    };

    private static string Fsr4PresetShortLabel(string? preset) => (preset ?? "").ToLowerInvariant() switch
    {
        "0" => "原生 AA",
        "1" => "质量",
        "2" => "平衡",
        "3" => "性能",
        "4" => "DRS",
        "5" => "超级性能",
        _ => "自动"
    };

    private static string FgShortLabel(string? val) => (val ?? "").ToLowerInvariant() switch
    {
        "upscaler" => "OptiFG",
        "dlssg" => "DLSSG",
        "fsrfg" => "FSRFG",
        "fsrfg30" => "FSRFG 3.0",
        "xefg" => "XeFG",
        "nukems" => "Nukem",
        "nvngxfg" => "NvngxFG",
        "dlssgwithnvngx" => "DLSSG+Nv",
        "nofg" => "关",
        _ => "自动"
    };

    private static string FgMultShortLabel(string? mult) => (mult ?? "").ToLowerInvariant() switch
    {
        "1" => "2X",
        "2" => "3X",
        "3" => "4X",
        "4" => "5X",
        "5" => "6X",
        _ => ""
    };

    private static string FpsPosShortLabel(string? pos) => (pos ?? "").ToLowerInvariant() switch
    {
        "1" => "右上",
        "2" => "左下",
        "3" => "右下",
        _ => "左上"
    };

    private static string FpsTypeShortLabel(string? type) => (type ?? "").ToLowerInvariant() switch
    {
        "1" => "简约",
        "2" => "详细",
        "3" => "详细+曲线",
        "4" => "完整",
        "5" => "完整+曲线",
        "6" => "Reflex",
        _ => "仅帧率"
    };

    private static Border WrapOptiSectionCard(UIElement child) => new()
    {
        CornerRadius = GetOptiControlRadius(10),
        Background = LauncherPageTheme.Card,
        BorderBrush = LauncherPageTheme.Border,
        BorderThickness = new Thickness(1),
        Padding = new Thickness(12, 11, 12, 11),
        Child = child
    };

    private static StackPanel BuildOptiCardTitle(string title, string glyph) => new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 8,
        VerticalAlignment = VerticalAlignment.Center,
        Children =
        {
            new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = GetOptiControlRadius(6),
                Background = LauncherPageTheme.AccentTint,
                BorderBrush = LauncherPageTheme.AccentBorder,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new FontIcon
                {
                    Glyph = glyph,
                    FontSize = 11.5,
                    Foreground = LauncherPageTheme.Accent,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            },
            new TextBlock
            {
                Text = title,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = LauncherPageTheme.Ink,
                VerticalAlignment = VerticalAlignment.Center
            }
        }
    };

    private ComboBox BuildOptiComboBox((string Value, string Label)[] options, string currentValue, bool enabled, string accessibleName)
    {
        var items = options.Select(o => new OptiComboItem(o.Value, o.Label)).ToList();
        var combo = new ComboBox
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            ItemsSource = items,
            DisplayMemberPath = nameof(OptiComboItem.Label),
            SelectedValuePath = nameof(OptiComboItem.Value),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinWidth = 132,
            CornerRadius = GetOptiControlRadius(8),
            IsEnabled = enabled
        };
        var idx = items.FindIndex(i => string.Equals(i.Value, currentValue ?? "", StringComparison.OrdinalIgnoreCase));
        combo.SelectedIndex = idx >= 0 ? idx : 0;
        AttachComboCloseGuard(combo);
        AutomationProperties.SetName(combo, accessibleName);
        return combo;
    }

    private static Grid BuildOptiLabeledRow(string title, string subtitle, FrameworkElement control)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(198, GridUnitType.Pixel) });

        var textCol = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        textCol.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink
        });
        textCol.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 10.5,
            Foreground = LauncherPageTheme.MutedInk,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        row.Children.Add(textCol);

        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    private static Border BuildOptiSliderBlock(string label, TextBlock valueText, Slider slider, string? minHint = null, string? maxHint = null)
    {
        slider.IsThumbToolTipEnabled = false;
        slider.Margin = new Thickness(0, -2, 0, -4);

        var header = new Grid { ColumnSpacing = 6 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(valueText, 1);
        header.Children.Add(valueText);

        var inner = new StackPanel { Spacing = 3, Children = { header, slider } };
        if (!string.IsNullOrEmpty(minHint) || !string.IsNullOrEmpty(maxHint))
        {
            var rangeRow = new Grid();
            if (!string.IsNullOrEmpty(minHint))
                rangeRow.Children.Add(new TextBlock { Text = minHint, FontSize = 9.5, Foreground = LauncherPageTheme.MutedInk, Opacity = 0.72 });
            if (!string.IsNullOrEmpty(maxHint))
                rangeRow.Children.Add(new TextBlock { Text = maxHint, FontSize = 9.5, Foreground = LauncherPageTheme.MutedInk, Opacity = 0.72, HorizontalAlignment = HorizontalAlignment.Right });
            inner.Children.Add(rangeRow);
        }

        return new Border
        {
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = GetOptiControlRadius(8),
            Padding = new Thickness(10, 8, 10, 8),
            Child = inner
        };
    }

    private static Button BuildOptiToggleRow(string title, string subtitle, bool initial, bool enabled, Action<bool> onChanged)
        => BuildOptiToggleRow(title, subtitle, initial, enabled, onChanged, out _);

    private static Button BuildOptiToggleRow(string title, string subtitle, bool initial, bool enabled, Action<bool> onChanged, out Action<bool> syncExternal)
    {
        var current = initial;
        var theme = SettingsService.Current.EffectiveTileTheme;
        var sharpTrack = theme is TileTheme.Cyberpunk or TileTheme.PixelArcade or TileTheme.RetroCrt
            or TileTheme.MechaWorkshop or TileTheme.CrimsonObsidian;
        var track = new Border
        {
            Width = 38,
            Height = 20,
            CornerRadius = new CornerRadius(sharpTrack ? 2 : 10),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center
        };
        var knob = new Border
        {
            Width = 14,
            Height = 14,
            CornerRadius = new CornerRadius(sharpTrack ? 1 : 7),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        var switchHost = new Grid { Width = 38, Height = 20, VerticalAlignment = VerticalAlignment.Center };
        switchHost.Children.Add(track);
        switchHost.Children.Add(knob);

        var stateLabel = new TextBlock
        {
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };

        void Sync(bool on)
        {
            current = on;
            track.Background = on ? LauncherPageTheme.Accent : LauncherPageTheme.Surface;
            track.BorderBrush = on ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
            knob.Background = on ? LauncherPageTheme.OnAccent : LauncherPageTheme.Ink;
            knob.Margin = on ? new Thickness(21, 0, 0, 0) : new Thickness(3, 0, 0, 0);
            stateLabel.Text = on ? "已开启" : "已关闭";
            stateLabel.Foreground = on ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
        }
        Sync(current);
        syncExternal = Sync;

        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var textCol = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        textCol.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink
        });
        textCol.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 10.5,
            Foreground = LauncherPageTheme.MutedInk,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        row.Children.Add(textCol);

        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { stateLabel, switchHost }
        };
        Grid.SetColumn(right, 1);
        row.Children.Add(right);

        var btn = new Button
        {
            Tag = GameThemeVisuals.PanelOptionTag,
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 8, 10, 8),
            CornerRadius = GetOptiControlRadius(8),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            IsEnabled = enabled
        };
        AutomationProperties.SetName(btn, $"{title}开关");
        btn.Click += (_, _) =>
        {
            if (!enabled) return;
            current = !current;
            Sync(current);
            onChanged(current);
        };
        return btn;
    }
}
