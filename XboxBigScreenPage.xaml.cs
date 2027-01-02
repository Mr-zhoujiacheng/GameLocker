using System.Net.NetworkInformation;
using System.Numerics;
using System.Runtime.CompilerServices;
using GameLocker.Controls;
using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.Streaming.Adaptive;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;
using WinRT.Interop;

namespace GameLocker;

/// <summary>
/// XBOX 大屏幕模式全屏主页（PS5 主机风格，无边框无标题）：
/// - 全出血动态游戏壁纸 + 预告视频背景；
/// - 上方一排横向游戏封面卡片；
/// - 下方专注呈现选中游戏的完整详情页面（简介、奖杯成就、最新资讯、游戏截图）；
/// - 大屏主页选中具体游戏时，呼出卡包按当前选中游戏显示并隐藏「详情」卡片；选中「全部游戏」时禁止呼出；切到游戏中后正常按游戏呼出完整卡包；
/// - 右侧由原生软件主页（MainPage）固定靠右停靠滑出，不改变样式也不叠额外控件。
/// </summary>
public sealed partial class XboxBigScreenPage : Page
{
    private enum TopTab { Games, Favorites }
    private enum StripTileKind { Game, AddGame, AllGames }
    private enum FocusZone { TopBar, GameRow, AllGamesPreviewActions, DetailActions, DetailRow1, DetailRow2News, DetailRow3Media }

    private static readonly SolidColorBrush AccentBrush = new(Color.FromArgb(0xFF, 0x60, 0xC8, 0xFF));
    private static readonly SolidColorBrush ActiveTabInk = new(Color.FromArgb(0xFF, 0x0C, 0x18, 0x2A));
    private static readonly SolidColorBrush FocusRingBrush = new(Color.FromArgb(0xF8, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush SoftFocusRingBrush = new(Color.FromArgb(0x72, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush HaloGlowBrush = new(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush TopBarFocusFill = new(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush InactiveTabInk = new(Color.FromArgb(0x8A, 0xE6, 0xEE, 0xFA));
    private static readonly SolidColorBrush SecondaryPillIdleBorder = new(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush MutedInkBrush = new(Color.FromArgb(0xA8, 0xDC, 0xE6, 0xF5));
    private static readonly SolidColorBrush PureWhiteBrush = new(Color.FromArgb(0xFF, 0xF8, 0xFA, 0xFF));
    private static readonly SolidColorBrush HeartPinkBrush = new(Color.FromArgb(0xFF, 0xFF, 0x5C, 0x77));
    private static readonly SolidColorBrush RunningGreenBrush = new(Color.FromArgb(0xFF, 0x4C, 0xD9, 0x9A));
    private static readonly SolidColorBrush CloudUploadingBrush = new(Color.FromArgb(0xFF, 0x60, 0xC8, 0xFF));
    private static readonly SolidColorBrush CloudFailedBrush = new(Color.FromArgb(0xFF, 0xFF, 0x6B, 0x6B));
    private static readonly SolidColorBrush CloudWarnBrush = new(Color.FromArgb(0xFF, 0xFF, 0xB3, 0x47));
    private static readonly SolidColorBrush CloudIdleBrush = new(Color.FromArgb(0xB8, 0xDC, 0xE8, 0xF8));
    private static readonly SolidColorBrush CloudUploadingBorderBrush = new(Color.FromArgb(0x66, 0x60, 0xC8, 0xFF));
    private static readonly SolidColorBrush CloudFailedBorderBrush = new(Color.FromArgb(0x66, 0xFF, 0x6B, 0x6B));
    private static readonly SolidColorBrush ClearBrush = new(Microsoft.UI.Colors.Transparent);

    // 详情统计卡静态缓存画刷（避免每次切换游戏创建 10 个 Brush COM 对象）
    private static readonly SolidColorBrush StatsTrophyIconFg = new(Color.FromArgb(0xFF, 0xFF, 0xD8, 0x73));
    private static readonly SolidColorBrush StatsTrophyBadgeBg = new(Color.FromArgb(0x26, 0xFF, 0xD1, 0x66));
    private static readonly SolidColorBrush StatsTrophyBadgeBorder = new(Color.FromArgb(0x46, 0xFF, 0xD8, 0x78));
    private static readonly SolidColorBrush StatsTrophySubDotFill = new(Color.FromArgb(0xCC, 0xFF, 0xD1, 0x66));
    private static readonly SolidColorBrush StatsTrophyValFg = new(Color.FromArgb(0xFF, 0xFF, 0xDC, 0x80));
    private static readonly SolidColorBrush StatsTrophyUnitFg = new(Color.FromArgb(0xD8, 0xFF, 0xE4, 0xA2));
    private static readonly SolidColorBrush StatsTrophyPillBg = new(Color.FromArgb(0x22, 0xFF, 0xD1, 0x66));
    private static readonly SolidColorBrush StatsTrophyPillBorder = new(Color.FromArgb(0x3C, 0xFF, 0xD8, 0x78));
    private static readonly SolidColorBrush StatsTrophyPillFg = new(Color.FromArgb(0xFF, 0xFF, 0xE5, 0x9C));
    private static readonly RadialGradientBrush StatsTrophyAmbientGlowBrush = new()
    {
        Center = new Windows.Foundation.Point(0.86, 0.14),
        GradientOrigin = new Windows.Foundation.Point(0.86, 0.14),
        RadiusX = 0.64,
        RadiusY = 0.95,
        GradientStops =
        {
            new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x28, 0xFF, 0xD1, 0x66) },
            new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x00, 0xFF, 0xD1, 0x66) }
        }
    };

    private static readonly SolidColorBrush StatsMemoryIconFg = new(Color.FromArgb(0xFF, 0xFF, 0xB8, 0x7A));
    private static readonly SolidColorBrush StatsMemoryBadgeBg = new(Color.FromArgb(0x28, 0xFF, 0x9C, 0x64));
    private static readonly SolidColorBrush StatsMemoryBadgeBorder = new(Color.FromArgb(0x46, 0xFF, 0xB4, 0x7E));
    private static readonly SolidColorBrush StatsMemorySubDotFill = new(Color.FromArgb(0xCC, 0xFF, 0xAE, 0x72));
    private static readonly SolidColorBrush StatsMemoryValFg = new(Color.FromArgb(0xFF, 0xFF, 0xCE, 0x9E));
    private static readonly SolidColorBrush StatsMemoryUnitFg = new(Color.FromArgb(0xD8, 0xFF, 0xDE, 0xBE));
    private static readonly SolidColorBrush StatsMemoryPillBg = new(Color.FromArgb(0x24, 0xFF, 0x9E, 0x68));
    private static readonly SolidColorBrush StatsMemoryPillBorder = new(Color.FromArgb(0x3E, 0xFF, 0xB6, 0x82));
    private static readonly SolidColorBrush StatsMemoryPillFg = new(Color.FromArgb(0xFF, 0xFF, 0xDF, 0xBF));
    private static readonly RadialGradientBrush StatsMemoryAmbientGlowBrush = new()
    {
        Center = new Windows.Foundation.Point(0.86, 0.14),
        GradientOrigin = new Windows.Foundation.Point(0.86, 0.14),
        RadiusX = 0.64,
        RadiusY = 0.95,
        GradientStops =
        {
            new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x28, 0xFF, 0x9E, 0x68) },
            new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x00, 0xFF, 0x9E, 0x68) }
        }
    };

    // 原生 PS5 标志性正方形大圆角封面比例：固定 140×140 画布，未选中 GPU 缩放到 100×100，切换零触发布局重排
    private const double UnselectedTileSize = 100.0;
    private const double SelectedTileSize = 140.0;
    private const double UnselectedTileScale = UnselectedTileSize / SelectedTileSize;
    private const double StripTileSpacing = 4.0;
    // 顶部横排：Xbox 固定单屏展示 7 款游戏并与下方四联 Bento 卡片左右齐平（无尾卡、不滚屏）；PS5 / Switch 最多展示 10 款
    private const int MaxStripGames = 10;
    private const int XboxMaxStripGames = 7;
    private int ActiveMaxStripGames => IsXboxTheme ? XboxMaxStripGames : MaxStripGames;
    private bool ShowStripTailTile => !IsXboxTheme;

    // SvgImageSource 属于 DependencyObject，必须按页面实例隔离，避免跨窗口/重建复用引发原生 COM 异常。
    private readonly Dictionary<string, SvgImageSource> _platformSvgCache = new(StringComparer.OrdinalIgnoreCase);

    private sealed class StripTileSlot
    {
        public required StripTileKind Kind { get; init; }
        public required Button Button { get; init; }
        public required Border HaloBorder { get; init; }
        public required Border FocusRing { get; init; }
        public required Border ShadowBackplate { get; init; }
        public required Grid ArtHost { get; init; }
        public required Border InnerRim { get; init; }
        public Border? RunningBadge { get; init; }
        public Border? XboxTitleBar { get; init; }
        public Guid? GameId { get; init; }
        public Storyboard? HaloStoryboard { get; set; }
        public bool TransitionsAttached { get; set; }
        public bool IsPointerOver { get; set; }
    }

    private sealed class TileTransformState
    {
        public bool TransitionsAttached;
        public bool SizeHooked;
        public double Scale = double.NaN;
        public double TranslateY = double.NaN;
        public double Opacity = double.NaN;
    }

    private static readonly ConditionalWeakTable<Button, TileTransformState> TileTransformStates = new();

    private TopTab _topTab = TopTab.Games;
    private FocusZone _focusZone = FocusZone.GameRow;

    private List<GameLibraryEntry> _allGames = [];
    private List<GameLibraryEntry> _filteredGames = [];
    private List<GameLibraryEntry> _visibleGames = [];
    private bool _hasOverflowGames;
    private readonly List<Button> _stripButtons = [];
    private readonly List<StripTileSlot> _stripSlots = [];
    private readonly List<Button> _topBarButtons = [];
    private readonly List<Button> _detailActionButtons = [];

    private int _selectedStripIndex;
    private Guid? _selectedGameId;
    private int _topBarFocusIndex;
    private int _detailActionFocusIndex;
    private int _lastSwitchDirection = 1;
    private long _pointerSoundVersion;

    private bool _backdropUsingA = true;
    private string? _lastBackdropPath;
    private bool _videoMuted = true;
    private bool _useVideoBackground = true;
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _uiQueue;
    private MediaPlayer? _backdropPlayer;
    private IMediaPlaybackSource? _backdropSource;
    private CancellationTokenSource? _trailerCts;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _trailerDebounceTimer;
    private Guid? _playingVideoGameId;

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _clockTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _runStateTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _toastTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _detailRebuildTimer;
    private GameLibraryEntry? _pendingDetailGame;
    private Guid? _renderedDetailGameId;
    private Guid? _detailHeaderGameId;
    private HashSet<Guid> _runningGameIds = [];
    private GameLibraryEntry? _lastLaunchedGame;
    private long _lastLaunchedAtMs;
    private Guid? _lastReturnTransitionGameId;
    private long _lastReturnTransitionAtMs;
    private int _runningScanBusy;
    private Storyboard? _detailTransitionStoryboard;
    private Storyboard? _expandStoryboard;
    private Storyboard? _cloudPulseStoryboard;
    private Brush _cloudIdleBorderBrush = SecondaryPillIdleBorder;
    private bool _cloudManualSyncBusy;
    private bool _detailExpanded;
    private bool _launching;
    private bool _closingGame;
    private bool _currentGameRunning;
    private bool _gamepadConnected;
    private bool _headerStatsShowingMemory;
    private GameMemorySummary? _headerMemorySummary;
    private string? _headerInstallSizeLabel;

    private CancellationTokenSource? _overviewLoadCts;
    private int _storeChangeQueued;

    internal bool HasOpenDialog => LibraryDialogHost.HasOpenDialog;
    internal Guid? SelectedGameId => _allGamesOpen ? null : SelectedGame?.Id;
    internal Window? HostWindow { get; set; }
    internal Action? HostOpenSettings { get; set; }
    internal Action? HostHide { get; set; }

    private StripTileSlot? SelectedStripSlot =>
        _selectedStripIndex >= 0 && _selectedStripIndex < _stripSlots.Count
            ? _stripSlots[_selectedStripIndex]
            : null;

    private GameLibraryEntry? StripSelectedGame =>
        _selectedStripIndex >= 0 && _selectedStripIndex < _visibleGames.Count
            ? _visibleGames[_selectedStripIndex]
            : null;

    private GameLibraryEntry? SelectedGame => _libraryDetailGame ?? StripSelectedGame;

    public XboxBigScreenPage()
    {
        InitializeComponent();
        _uiQueue = DispatcherQueue;
        LibraryDialogHost.IsDialogHostOnly = true;
        LibraryDialogHost.HostedDialogClosed += () => _uiQueue.TryEnqueue(ResumeAmbientVideo);

        _topBarButtons.AddRange([
            GamesTabButton, FavoritesTabButton,
            MuteVideoButton, BackgroundModeButton, SearchIconButton, SettingsIconButton
        ]);
        InitializeAllGamesControls();

        _trailerDebounceTimer = DispatcherQueue.CreateTimer();
        _trailerDebounceTimer.Interval = TimeSpan.FromMilliseconds(900);
        _trailerDebounceTimer.IsRepeating = false;
        _trailerDebounceTimer.Tick += (_, _) =>
        {
            if (CanPlayTrailer && SelectedGame is { } game)
                _ = LoadAmbientTrailerAsync(game);
        };

        _clockTimer = DispatcherQueue.CreateTimer();
        _clockTimer.Interval = TimeSpan.FromSeconds(10);
        _clockTimer.Tick += (_, _) => { if (_pageActive) RefreshSystemStatus(); };

        _runStateTimer = DispatcherQueue.CreateTimer();
        _runStateTimer.Interval = TimeSpan.FromSeconds(3);
        _runStateTimer.Tick += (_, _) => TriggerRunningStateScanAsync();

        _detailRebuildTimer = DispatcherQueue.CreateTimer();
        // 手柄长按每 130ms 连发一次。等封面停稳再创建三排卡片和启动后台请求。
        _detailRebuildTimer.Interval = TimeSpan.FromMilliseconds(220);
        _detailRebuildTimer.IsRepeating = false;
        _detailRebuildTimer.Tick += (_, _) => FlushPendingDetail();

        _toastTimer = DispatcherQueue.CreateTimer();
        _toastTimer.Interval = TimeSpan.FromMilliseconds(2600);
        _toastTimer.IsRepeating = false;
        _toastTimer.Tick += (_, _) => HideToast();

        // 恢复鼠标/触摸点击反馈音效（与 MainWindow 保持一致的去重机制）
        RootGrid.AddHandler(UIElement.PointerPressedEvent,
            new PointerEventHandler((_, _) => _pointerSoundVersion = UiSound.PlayVersion), handledEventsToo: true);
        RootGrid.AddHandler(UIElement.TappedEvent,
            new TappedEventHandler(OnRootTapped), handledEventsToo: true);

        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
        GameStripScroll.ViewChanged += (_, _) =>
        {
            if (IsSwitchTheme) UpdateSwitchTitlePosition();
        };
        SwitchSelectedTitleHost.SizeChanged += (_, _) =>
        {
            if (IsSwitchTheme) UpdateSwitchTitlePosition();
        };

        // Switch 2 底部白色胶囊系统按钮悬停时在正下方浮现柔和蓝字提示
        foreach (var dockBtn in new[]
        {
            SwitchDockPlayBtn, SwitchDockStopBtn, SwitchDockFavoriteBtn, SwitchDockDetailsBtn,
            SwitchDockAllGamesBtn, SwitchDockModBtn, SwitchDockManageBtn, SwitchDockSearchBtn, SwitchDockSettingsBtn
        })
        {
            var captured = dockBtn;
            captured.PointerEntered += (_, _) =>
            {
                if (IsSwitchTheme && IsCollapsedCustomHome)
                    UpdateSwitchDockActiveLabel(captured);
            };
            captured.PointerExited += (_, _) =>
            {
                if (IsSwitchTheme && IsCollapsedCustomHome)
                {
                    var focusedDock = _focusZone == FocusZone.DetailActions
                        && _detailActionFocusIndex >= 0
                        && _detailActionFocusIndex < _detailActionButtons.Count
                        ? _detailActionButtons[_detailActionFocusIndex]
                        : null;
                    UpdateSwitchDockActiveLabel(focusedDock);
                }
            };
        }
    }

    private UiSoundProfile ActiveSoundProfile => _bigScreenTheme switch
    {
        BigScreenTheme.Xbox => UiSoundProfile.Xbox,
        BigScreenTheme.Switch => UiSoundProfile.Switch,
        _ => UiSoundProfile.PlayStation
    };

    private void OnRootTapped(object sender, TappedRoutedEventArgs e)
    {
        if (!SettingsService.Current.UiSoundEnabled || _pointerSoundVersion != UiSound.PlayVersion) return;
        for (var cur = e.OriginalSource as DependencyObject; cur is not null; cur = VisualTreeHelper.GetParent(cur))
        {
            if (cur is Button btn)
            {
                // 由 LaunchSelectedGameAsync 播放专属 LaunchGame 音效
                if (ReferenceEquals(btn, PlayPrimaryButton)
                    || ReferenceEquals(btn, XboxBentoPlayBtn)
                    || ReferenceEquals(btn, SwitchDockPlayBtn)
                    || ReferenceEquals(btn, XboxDetailPlayBtn)
                    || ReferenceEquals(btn, SwitchDetailPlayBtn))
                    return;

                if (ReferenceEquals(btn, StopGameButton)
                    || ReferenceEquals(btn, XboxBentoStopBtn)
                    || ReferenceEquals(btn, SwitchDockStopBtn)
                    || ReferenceEquals(btn, XboxDetailStopBtn)
                    || ReferenceEquals(btn, SwitchDetailStopBtn)
                    || btn.Name.Contains("Back", StringComparison.OrdinalIgnoreCase)
                    || btn.Name.Contains("Close", StringComparison.OrdinalIgnoreCase)
                    || btn.Name.Contains("Clear", StringComparison.OrdinalIgnoreCase))
                {
                    PlayUiSound(UiSoundKind.Back);
                    return;
                }
                if (ReferenceEquals(btn, MuteVideoButton) || ReferenceEquals(btn, BackgroundModeButton)
                    || ReferenceEquals(btn, XboxNavMuteBtn) || ReferenceEquals(btn, XboxNavBgModeBtn)
                    || ReferenceEquals(btn, GamesTabButton) || ReferenceEquals(btn, FavoritesTabButton)
                    || ReferenceEquals(btn, XboxNavGamesBtn) || ReferenceEquals(btn, XboxNavFavoritesBtn)
                    || ReferenceEquals(btn, SwitchNavGamesBtn) || ReferenceEquals(btn, SwitchNavFavoritesBtn)
                    || ReferenceEquals(btn, FavoriteActionButton)
                    || ReferenceEquals(btn, SwitchDockFavoriteBtn)
                    || ReferenceEquals(btn, XboxDetailFavoriteBtn)
                    || ReferenceEquals(btn, SwitchDetailFavoriteBtn)
                    || btn.Name.Contains("Tab", StringComparison.OrdinalIgnoreCase))
                {
                    PlayUiSound(UiSoundKind.Select);
                    return;
                }
                PlayUiSound(UiSoundKind.Confirm);
                return;
            }
        }
    }

    private void PlayUiSound(UiSoundKind kind)
    {
        if (SettingsService.Current.UiSoundEnabled)
            UiSound.Play(kind, ActiveSoundProfile);
    }

    private Brush GetThemeAccentBrush() => ThemeAccentBrush;

    private Brush GetThemeIdleBorderBrush() => ThemeCardIdleBorderBrush;

    private Brush GetThemeSoftBorderBrush() => ThemeSoftFocusRingBrush;

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        GameLibrarySessions.PlaytimeUpdated -= OnGamePlaytimeUpdated;
        GameLibrarySessions.PlaytimeUpdated += OnGamePlaytimeUpdated;
        GameLibraryStore.Changed -= OnLibraryStoreChanged;
        GameLibraryStore.Changed += OnLibraryStoreChanged;
        GameSaveSyncTracker.StateChanged -= OnSaveSyncStateChanged;
        GameSaveSyncTracker.StateChanged += OnSaveSyncStateChanged;
        SettingsService.Changed -= OnSettingsChangedForCloudSave;
        SettingsService.Changed += OnSettingsChangedForCloudSave;

        SetDetailExpanded(false, animate: false);
        AttachHostActivity();
        DebugLog.Write($"[Xbox FSE] 大屏主页加载完成，游戏数={_allGames.Count}");
    }

    private double GetCollapsedDetailOffset()
    {
        var stageH = MainStage.ActualHeight > 100 ? MainStage.ActualHeight : 684.0;
        return _bigScreenTheme switch
        {
            // Xbox：底部紧凑操作区与 Fluent 统计卡，把大片上半屏留给动态游戏背景与底齐磁贴行
            BigScreenTheme.Xbox => Math.Clamp(Math.Round(stageH - 224.0), 230.0, 470.0),
            // Switch：大号图标居中展示，底部清爽呈现操作按钮与统计卡（大标题由上方青色标条承担）
            BigScreenTheme.Switch => Math.Clamp(Math.Round(stageH - 188.0), 260.0, 500.0),
            // PS5：顶部留出大片壁纸呼吸空间，底部呈现完整标题+操作按钮 + 第一排半遮盖露头
            _ => Math.Clamp(Math.Round(stageH - 242.0), 190.0, 448.0)
        };
    }

    private void OnMainStageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        MainStage.Clip = new RectangleGeometry
        {
            Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height)
        };
        if (IsXboxTheme && UpdateXboxStripMetrics(e.NewSize.Width, e.NewSize.Height) && _stripSlots.Count > 0)
            RelayoutXboxStripTiles();
        if (!_detailExpanded)
        {
            TopRowTransform.TranslateY = GetCollapsedTopRowOffset();
            DetailStageTransform.TranslateY = GetCollapsedDetailOffset();
        }
        if (IsSwitchTheme) UpdateSwitchTitlePosition();
    }

    private void OnMainStagePointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (_allGamesOpen || HasOpenDialog || SelectedGame is null) return;
        var delta = e.GetCurrentPoint(MainStage).Properties.MouseWheelDelta;
        if (!_detailExpanded && delta < 0)
        {
            _focusZone = FocusZone.DetailRow1;
            SetDetailExpanded(true, animate: true);
            UpdateFocusVisuals();
            e.Handled = true;
        }
        else if (_detailExpanded && _libraryDetailGame is null && delta > 0)
        {
            var scrollOffset = IsCustomDetailActive
                ? (IsSwitchTheme ? SwitchDetailContentScroll.VerticalOffset : XboxDetailContentScroll.VerticalOffset)
                : DetailRowsScroll.VerticalOffset;
            if (scrollOffset <= 2)
            {
                _focusZone = FocusZone.GameRow;
                SetDetailExpanded(false, animate: true);
                UpdateFocusVisuals();
                e.Handled = true;
            }
        }
    }

    private void SetDetailExpanded(bool expanded, bool animate = true)
    {
        var wasExpanded = _detailExpanded;
        _detailExpanded = expanded;
        if (expanded)
        {
            if (UsesCustomHomeStage)
            {
                CancelXboxBentoStatsLoad();
                ResetCustomHomeActionFocusVisuals(animate: false);
            }
            SyncCustomHomeStageVisibility(updateBackdropOpacity: true);
            if (UsesCustomHomeStage)
            {
                EnterCustomDetailView(SelectedGame);
            }
            else
            {
                EnsureDetailStagePopulatedForGame(SelectedGame);
                UpdateDetailRowsViewportLayout(preserveCurrentPage: false);
            }
        }
        else
        {
            CancelCustomDetailLoads();
            SyncCustomHomeStageVisibility(updateBackdropOpacity: true);
            if (HintShoulderLabel is not null && !_allGamesOpen)
                HintShoulderLabel.Text = "切换分类";
            if (IsSwitchTheme) StopAmbientVideo();
            if (IsXboxTheme && SelectedGame is { } cur)
                ScheduleXboxBentoStatsLoad(cur);
        }
        var targetDetailY = expanded ? 4.0 : GetCollapsedDetailOffset();
        var targetTopRowY = expanded ? -260.0 : GetCollapsedTopRowOffset();
        var targetTopRowOpacity = expanded ? 0.0 : 1.0;
        var targetScrimOpacity = expanded ? 0.0 : 1.0;

        TopRowStage.IsHitTestVisible = !expanded;
        if (!expanded)
            ScrollDetailSectionVertically(0);

        RebuildDetailActionButtonsList();

        // Stop 会恢复属性基值，先保留当前画面，让中途反向也能从当前位置接续。
        var fromDetailY = DetailStageTransform.TranslateY;
        var fromTopRowY = TopRowTransform.TranslateY;
        var fromTopRowOpacity = TopRowStage.Opacity;
        var fromScrimOpacity = PeekBottomScrim.Opacity;
        _expandStoryboard?.Stop();
        _expandStoryboard = null;

        DetailStageTransform.TranslateY = targetDetailY;
        TopRowTransform.TranslateY = targetTopRowY;
        TopRowStage.Opacity = targetTopRowOpacity;
        PeekBottomScrim.Opacity = UsesCustomHomeStage ? 0.0 : targetScrimOpacity;
        if (!animate || wasExpanded == expanded) return;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var sb = new Storyboard { FillBehavior = FillBehavior.Stop };
        var durDetail = new Duration(TimeSpan.FromMilliseconds(340));
        var durTop = new Duration(TimeSpan.FromMilliseconds(260));
        AddAnim(sb, DetailStageTransform, "TranslateY", targetDetailY, durDetail, ease, from: fromDetailY);
        AddAnim(sb, TopRowTransform, "TranslateY", targetTopRowY, durTop, ease, from: fromTopRowY);
        AddAnim(sb, TopRowStage, "Opacity", targetTopRowOpacity, durTop, ease, from: fromTopRowOpacity);
        if (!UsesCustomHomeStage)
            AddAnim(sb, PeekBottomScrim, "Opacity", targetScrimOpacity, new Duration(TimeSpan.FromMilliseconds(220)), ease, from: fromScrimOpacity);
        _expandStoryboard = sb;
        sb.Begin();
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        GameLibrarySessions.PlaytimeUpdated -= OnGamePlaytimeUpdated;
        GameLibraryStore.Changed -= OnLibraryStoreChanged;
        GameSaveSyncTracker.StateChanged -= OnSaveSyncStateChanged;
        SettingsService.Changed -= OnSettingsChangedForCloudSave;
        StopCloudPulseAnimation();
        DetachHostActivity();
    }

    private void StopAllTileAnimations()
    {
        foreach (var slot in _stripSlots)
        {
            slot.HaloStoryboard?.Stop();
            slot.HaloStoryboard = null;
        }
        StopCloudPulseAnimation();
    }

    internal void SetGamepadConnected(bool connected)
    {
        _gamepadConnected = connected;
        var brush = connected ? RunningGreenBrush : MutedInkBrush;
        if (GamepadStatusIcon is not null) GamepadStatusIcon.Foreground = brush;
        if (XboxGamepadIcon is not null)
            XboxGamepadIcon.Foreground = connected
                ? XboxGamepadActiveBrush
                : MutedInkBrush;
    }

    internal void RefreshOnShow()
    {
        if (!IsLoaded || !_pageActive) return;
        var wantTheme = SettingsService.Current.BigScreenTheme;
        var themeChanged = _bigScreenTheme != wantTheme
            || (wantTheme == BigScreenTheme.Switch && _switchDaytime != SwitchThemeClock.IsDaytimeNow());
        ApplyBigScreenTheme(wantTheme, rebuildContent: themeChanged);
        ApplyBackgroundMode(XboxBackgroundPreference.Load());
        BottomHintBarHost.Visibility = SettingsService.Current.TabletMode ? Visibility.Collapsed : Visibility.Visible;
        LibraryDialogHost.ApplyThemeForDialogHost();
        RefreshSystemStatus();
        ReloadAllData(onlyIfChanged: true);
        if (_allGamesOpen)
        {
            UpdateAllGamesBackdrop(immediate: true);
            UpdateAllGamesFocusVisuals(scrollIntoView: false);
        }
        else
        {
            if (SelectedGame is { } game)
            {
                if (!IsSwitchTheme || !IsCollapsedCustomHome)
                    UpdateCloudSaveStatusIndicator(game);
                RebuildDetailActionButtonsList();
                if (!IsCollapsedCustomHome && (_pendingDetailGame is not null || _overviewLoadCts == null || _renderedDetailGameId != game.Id))
                    RenderBottomDetailOverview(game);
                else if (IsXboxTheme && IsCollapsedCustomHome)
                    ScheduleXboxBentoStatsLoad(game);
            }
            UpdateFocusVisuals();
            ResumeAmbientVideo();
        }
        if (!HasOpenDialog) Focus(FocusState.Programmatic);
    }

    private void OnGamePlaytimeUpdated(Guid gameId)
    {
        _uiQueue.TryEnqueue(() =>
        {
            if (!IsLoaded || !_pageActive) return;
            ReloadAllData(onlyIfChanged: true);
        });
    }

    private void RefreshSystemStatus()
    {
        RefreshSwitchDayNightIfNeeded();
        var nowStr = DateTime.Now.ToString("HH:mm");
        ClockText.Text = nowStr;
        XboxClockText.Text = nowStr;
        SwitchClockText.Text = nowStr;
        AllGamesClockText.Text = nowStr;

        var gpBrush = _gamepadConnected ? RunningGreenBrush : MutedInkBrush;
        GamepadStatusIcon.Foreground = gpBrush;
        XboxGamepadIcon.Foreground = _gamepadConnected
            ? XboxGamepadActiveBrush
            : MutedInkBrush;
        try
        {
            string netGlyph;
            Brush netFg;
            if (NetworkService.IsWifiConnected())
            {
                netGlyph = "\uE701";
                netFg = NetworkActiveBrush;
            }
            else if (NetworkInterface.GetIsNetworkAvailable())
            {
                netGlyph = "\uE839";
                netFg = NetworkActiveBrush;
            }
            else
            {
                netGlyph = "\uE783";
                netFg = MutedInkBrush;
            }
            NetworkStatusIcon.Glyph = netGlyph;
            NetworkStatusIcon.Foreground = netFg;
            XboxNetworkIcon.Glyph = netGlyph;
            XboxNetworkIcon.Foreground = netFg;
            SwitchNetworkIcon.Glyph = netGlyph;
            SwitchNetworkIcon.Foreground = IsSwitchLightSurfaceActive
                ? (ReferenceEquals(netFg, MutedInkBrush) ? SwitchLightMutedInkBrush : SwitchLightInkBrush)
                : netFg;
        }
        catch
        {
            NetworkStatusIcon.Glyph = "\uE783";
            NetworkStatusIcon.Foreground = MutedInkBrush;
            XboxNetworkIcon.Glyph = "\uE783";
            XboxNetworkIcon.Foreground = MutedInkBrush;
            SwitchNetworkIcon.Glyph = "\uE783";
            SwitchNetworkIcon.Foreground = IsSwitchLightSurfaceActive ? SwitchLightMutedInkBrush : MutedInkBrush;
        }

        try
        {
            var pct = BatteryService.GetPercent();
            if (pct is { } level)
            {
                BatteryStatusPanel.Visibility = Visibility.Visible;
                XboxBatteryPanel.Visibility = Visibility.Visible;
                SwitchBatteryPanel.Visibility = Visibility.Visible;
                var clamped = Math.Clamp(level, 0, 100);
                var onAc = BatteryService.GetOnAc() == true;
                Brush fillBrush = onAc
                    ? new LinearGradientBrush
                    {
                        StartPoint = new Windows.Foundation.Point(0, 0),
                        EndPoint = new Windows.Foundation.Point(1, 0),
                        GradientStops =
                        {
                            new GradientStop { Offset = 0, Color = Color.FromArgb(0xFF, 0x38, 0xDF, 0x88) },
                            new GradientStop { Offset = 1, Color = Color.FromArgb(0xFF, 0x62, 0xF5, 0xA8) }
                        }
                    }
                    : clamped <= 15
                        ? new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0x5A, 0x5F))
                        : clamped <= 25
                            ? new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xC8, 0x45))
                            : new SolidColorBrush(Color.FromArgb(0xF4, 0xFF, 0xFF, 0xFF));
                var boltVis = onAc ? Visibility.Visible : Visibility.Collapsed;
                var pctText = $"{clamped}%";

                BatteryFillBar.Width = Math.Max(clamped > 0 ? 2.5 : 0.0, clamped / 100.0 * 19.6);
                BatteryFillBar.Background = fillBrush;
                BatteryBoltIcon.Visibility = boltVis;
                BatteryStatusText.Text = pctText;

                XboxBatteryFillBar.Width = Math.Max(clamped > 0 ? 2.2 : 0.0, clamped / 100.0 * 18.0);
                XboxBatteryFillBar.Background = fillBrush;
                XboxBatteryBoltIcon.Visibility = boltVis;
                XboxBatteryText.Text = pctText;

                SwitchBatteryFillBar.Width = Math.Max(clamped > 0 ? 2.5 : 0.0, clamped / 100.0 * 20.4);
                // Switch 2 标志性翠绿电量芯（低电量时切红/黄警示）
                SwitchBatteryFillBar.Background = clamped <= 15 || clamped <= 25
                    ? fillBrush
                    : SwitchBatteryGreenFill;
                SwitchBatteryBoltIcon.Visibility = boltVis;
                SwitchBatteryText.Text = pctText;
            }
            else
            {
                BatteryStatusPanel.Visibility = Visibility.Collapsed;
                XboxBatteryPanel.Visibility = Visibility.Collapsed;
                SwitchBatteryPanel.Visibility = Visibility.Collapsed;
            }
        }
        catch
        {
            BatteryStatusPanel.Visibility = Visibility.Collapsed;
            XboxBatteryPanel.Visibility = Visibility.Collapsed;
            SwitchBatteryPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void EnsureInitialLibraryLoaded()
    {
        if (!IsLoaded || _stripSlots.Count > 0) return;
        ApplyBigScreenTheme(SettingsService.Current.BigScreenTheme, rebuildContent: false);
        ApplyBackgroundMode(XboxBackgroundPreference.Load());
        BottomHintBarHost.Visibility = SettingsService.Current.TabletMode ? Visibility.Collapsed : Visibility.Visible;
        LibraryDialogHost.ApplyThemeForDialogHost();
        RefreshSystemStatus();
        ReloadAllData(onlyIfChanged: false, allowInactive: true);
        UpdateFocusVisuals();
    }

    private void ReloadAllData(bool onlyIfChanged = false, bool allowInactive = false)
    {
        if (!_pageActive && !allowInactive) return;
        try
        {
            var games = GameLibraryStore.Load();
            if (onlyIfChanged && _stripSlots.Count > 0 && _allGames.SequenceEqual(games))
            {
                TriggerRunningStateScanAsync();
                return;
            }
            _allGames = games;
        }
        catch (Exception ex)
        {
            _allGames = [];
            ShowToast("无法读取游戏库：" + ex.Message, isWarning: true);
        }

        GameLibraryScraper.Enqueue(_allGames, () => _uiQueue.TryEnqueue(OnScrapeUpdated));
        RefreshXboxProfileSummaryAsync();
        RebuildTopTabsVisual();
        RebuildVisibleListAndStrip();
        TriggerRunningStateScanAsync();
    }

    private void OnLibraryStoreChanged()
    {
        if (Interlocked.Exchange(ref _storeChangeQueued, 1) != 0) return;
        if (!_uiQueue.TryEnqueue(() =>
        {
            Interlocked.Exchange(ref _storeChangeQueued, 0);
            OnScrapeUpdated();
        }))
        {
            Interlocked.Exchange(ref _storeChangeQueued, 0);
        }
    }

    private void OnScrapeUpdated()
    {
        if (!IsLoaded || !_pageActive) return;
        var prevGame = SelectedGame;
        var prevHero = prevGame?.HeroPath;
        var prevCover = prevGame?.CoverPath;
        var prevDesc = prevGame?.Description;
        var prevMeta = prevGame?.Metadata;
        try
        {
            var games = GameLibraryStore.Load();
            if (_allGames.SequenceEqual(games)) return;
            _allGames = games;
        }
        catch { return; }

        RefreshXboxProfileSummaryAsync();
        RebuildVisibleListAndStrip(preserveSelection: true);
        // 普通封面行已在 RebuildVisibleListAndStrip 中刷新过详情。
        if (!_allGamesOpen && _libraryDetailGame is { } cur && cur.Id == prevGame?.Id
            && (!string.Equals(prevHero, cur.HeroPath, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(prevCover, cur.CoverPath, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(prevDesc, cur.Description, StringComparison.Ordinal)
                || !Equals(prevMeta, cur.Metadata)))
        {
            UpdateBackdropForGame(cur, scheduleVideo: false);
            if (IsCustomDetailActive) RenderCustomDetailForGame(cur, forceReload: true);
            else RenderBottomDetailOverview(cur);
        }
    }

    private void RebuildTopTabsVisual()
    {
        var isGames = _topTab == TopTab.Games;
        StyleTopTab(GamesTabButton, GamesTabLabel, GamesTabIndicator, isGames);
        StyleTopTab(FavoritesTabButton, FavoritesTabLabel, FavoritesTabIndicator, !isGames);

        // Xbox 顶部居中极简图标切换（游戏 / 喜欢）
        XboxNavGamesIcon.Foreground = isGames ? PureWhiteBrush : InactiveTabInk;
        XboxNavFavoritesIcon.Glyph = !isGames ? "\uEB52" : "\uEB51";
        XboxNavFavoritesIcon.Foreground = !isGames ? HeartPinkBrush : InactiveTabInk;

        // Switch 2 顶部左上轻柔分段胶囊标签（浅色主页深炭文字，暗色详情层亮青/粉文字）
        if (IsSwitchLightSurfaceActive)
        {
            SwitchNavGamesLabel.Foreground = isGames ? SwitchLightInkBrush : SwitchLightMutedInkBrush;
            SwitchNavFavoritesLabel.Foreground = !isGames ? SwitchLightInkBrush : SwitchLightMutedInkBrush;
        }
        else
        {
            SwitchNavGamesLabel.Foreground = isGames ? SwitchTabGamesActiveInk : InactiveTabInk;
            SwitchNavFavoritesLabel.Foreground = !isGames ? SwitchTabFavActiveInk : InactiveTabInk;
        }
        SwitchNavGamesLabel.FontWeight = isGames ? FontWeights.SemiBold : FontWeights.Normal;
        SwitchNavFavoritesLabel.FontWeight = !isGames ? FontWeights.SemiBold : FontWeights.Normal;

        UpdateTopBarFocus();
    }

    private static void StyleTopTab(Button btn, TextBlock label, Border indicator, bool active)
    {
        label.Foreground = active ? PureWhiteBrush : InactiveTabInk;
        label.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        indicator.Opacity = active ? 1.0 : 0.0;
        btn.Foreground = active ? PureWhiteBrush : InactiveTabInk;
    }

    private void RebuildVisibleListAndStrip(bool preserveSelection = true)
    {
        var wasOnAllGamesTile = SelectedStripSlot?.Kind == StripTileKind.AllGames;
        var wasOnAddGameTile = SelectedStripSlot?.Kind == StripTileKind.AddGame;
        var query = SearchBoxHost.Visibility == Visibility.Visible ? SearchBox.Text.Trim() : "";

        // 排序：最近游玩排最前面，其次按名称排序；Xbox 固定单屏展示 6 款（无尾卡），PS5 / Switch 最多展示 10 款
        _filteredGames = _allGames
            .Where(g => (_topTab != TopTab.Favorites || g.Favorite)
                && (string.IsNullOrEmpty(query)
                    || g.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                    || g.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                    || (g.Metadata?.OriginalName?.Contains(query, StringComparison.CurrentCultureIgnoreCase) ?? false)))
            .OrderByDescending(g => g.LastLaunched ?? DateTimeOffset.MinValue)
            .ThenBy(g => g.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var maxStrip = ActiveMaxStripGames;
        _hasOverflowGames = _filteredGames.Count > maxStrip;
        _visibleGames = _hasOverflowGames
            ? _filteredGames.Take(maxStrip).ToList()
            : _filteredGames.ToList();

        var totalStripSlots = ShowStripTailTile ? _visibleGames.Count + 1 : _visibleGames.Count;
        if (ShowStripTailTile && preserveSelection && wasOnAllGamesTile && _hasOverflowGames)
        {
            _selectedStripIndex = _visibleGames.Count;
        }
        else if (ShowStripTailTile && preserveSelection && wasOnAddGameTile && !_hasOverflowGames)
        {
            _selectedStripIndex = _visibleGames.Count;
        }
        else if (preserveSelection && _selectedGameId is { } targetId)
        {
            var found = _visibleGames.FindIndex(g => g.Id == targetId);
            if (found >= 0) _selectedStripIndex = found;
            else _selectedStripIndex = 0;
        }
        else if (totalStripSlots == 0 || _selectedStripIndex < 0 || _selectedStripIndex >= totalStripSlots)
        {
            _selectedStripIndex = 0;
        }

        BuildGameStrip();

        if (_allGamesOpen)
        {
            for (var i = 0; i < _stripSlots.Count; i++)
                ApplyStripTileState(_stripSlots[i], i, selected: i == _selectedStripIndex, animate: false);
            RebuildAllGamesGrid(preserveSelection: true);
            UpdateAllGamesBackdrop(immediate: true);
            return;
        }

        if (_libraryDetailGame is { } activeDetail)
        {
            for (var i = 0; i < _stripSlots.Count; i++)
                ApplyStripTileState(_stripSlots[i], i, selected: i == _selectedStripIndex, animate: false);
            var refreshed = _allGames.Find(g => g.Id == activeDetail.Id);
            if (refreshed is not null)
            {
                var statsChanged = refreshed.LocalPlaytimeSeconds != activeDetail.LocalPlaytimeSeconds
                    || refreshed.LaunchCount != activeDetail.LaunchCount
                    || refreshed.LastLaunched != activeDetail.LastLaunched
                    || !Equals(refreshed.Metadata, activeDetail.Metadata)
                    || !string.Equals(refreshed.Description, activeDetail.Description, StringComparison.Ordinal)
                    || !string.Equals(refreshed.HeroPath, activeDetail.HeroPath, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(refreshed.CoverPath, activeDetail.CoverPath, StringComparison.OrdinalIgnoreCase);
                _libraryDetailGame = refreshed;
                UpdateGameDetailHeader(refreshed);
                if (statsChanged)
                {
                    UpdateBackdropForGame(refreshed, scheduleVideo: false);
                    RenderBottomDetailOverview(refreshed);
                }
            }
            else
            {
                ReturnFromLibraryDetailToAllGames();
            }
            return;
        }

        UpdateSelectionDisplay(scrollIntoView: false);
    }

    private void BuildGameStrip()
    {
        StopAllTileAnimations();
        _stripButtons.Clear();
        _stripSlots.Clear();
        GameStripPanel.Children.Clear();

        if (IsXboxTheme)
            UpdateXboxStripMetrics();

        for (var i = 0; i < _visibleGames.Count; i++)
        {
            var slot = CreatePs5GameTile(_visibleGames[i], i);
            _stripSlots.Add(slot);
            _stripButtons.Add(slot.Button);
            GameStripPanel.Children.Add(slot.Button);
        }

        if (ShowStripTailTile)
        {
            var tailSlot = _hasOverflowGames
                ? CreateAllGamesTile(_visibleGames.Count, _filteredGames.Count)
                : CreateAddGameTile(_visibleGames.Count);
            _stripSlots.Add(tailSlot);
            _stripButtons.Add(tailSlot.Button);
            GameStripPanel.Children.Add(tailSlot.Button);
        }

        GameStripPanel.Margin = IsXboxTheme
            ? new Thickness(48.0 - XboxStripCanvasPad, 10, 48.0 - XboxStripCanvasPad, 14)
            : new Thickness(52, 10, 52, 14);
        GameStripScroll.HorizontalScrollMode = IsXboxTheme ? ScrollMode.Disabled : ScrollMode.Enabled;
        if (IsXboxTheme)
            GameStripScroll.ChangeView(0, null, null, disableAnimation: true);

        GameStripPanel.Height = TileSelectedSize + 12;
        GameStripPanel.Width = _stripSlots.Count > 0
            ? (IsXboxTheme
                ? _xboxStripVisualWidth + XboxStripCanvasPad * 2.0
                : (_stripSlots.Count - 1) * (TileUnselectedSize + TileSpacing) + TileSelectedSize)
            : 0;
        UpdateThemeStageMargins();

        PrewarmStripHeroBitmaps();
    }

    private void PrewarmStripHeroBitmaps()
    {
        var generation = ++_prewarmGeneration;
        var paths = _visibleGames
            .Select(g => g.HeroPath ?? g.CoverPath)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (paths.Count == 0) return;

        // 低优先级逐张预热顶部 10 款游戏背景图，避免左右快速切换封面时临时解码卡顿
        var idx = 0;
        void Step()
        {
            if (!_pageActive || generation != _prewarmGeneration || !IsLoaded || idx >= paths.Count) return;
            _ = GameLibraryMediaCache.GetOrCreateBitmap(paths[idx++], decodePixelWidth: 1920);
            if (idx < paths.Count)
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Step);
        }
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Step);
    }

    private SvgImageSource? TryGetPlatformIconSource(string? platform)
    {
        if (string.IsNullOrWhiteSpace(platform)) return null;
        var key = platform.Trim();
        string? file = null;
        if (key.Contains("steam", StringComparison.OrdinalIgnoreCase)) file = "steam";
        else if (key.Contains("xbox", StringComparison.OrdinalIgnoreCase) || key.Contains("microsoft", StringComparison.OrdinalIgnoreCase)) file = "xbox";
        else if (key.Contains("epic", StringComparison.OrdinalIgnoreCase)) file = "epicgames";
        else if (key.Contains("gog", StringComparison.OrdinalIgnoreCase)) file = "gogdotcom";
        else if (key.Contains("ubisoft", StringComparison.OrdinalIgnoreCase) || key.Contains("uplay", StringComparison.OrdinalIgnoreCase)) file = "ubisoft";
        else if (key.Contains("ea", StringComparison.OrdinalIgnoreCase)) file = "ea";
        else if (key.Contains("battle", StringComparison.OrdinalIgnoreCase)) file = "battledotnet";
        else if (key.Contains("wegame", StringComparison.OrdinalIgnoreCase)) file = "wegame";
        if (file is null) return null;

        if (!_platformSvgCache.TryGetValue(file, out var svg))
        {
            svg = new SvgImageSource(new Uri($"ms-appx:///Assets/GameLibraryPlatforms/{file}.svg"));
            _platformSvgCache[file] = svg;
        }
        return svg;
    }

    private StripTileSlot CreatePs5GameTile(GameLibraryEntry game, int index)
    {
        var artRadius = TileArtCornerRadius;
        var artHost = new Grid
        {
            Margin = new Thickness(7),
            CornerRadius = new CornerRadius(artRadius),
            Background = IsSwitchTheme ? SwitchTileSurfaceBrush : ThemeCardSurfaceBrush
        };

        if (IsSwitchTheme)
        {
            artHost.Children.Add(new FontIcon
            {
                Glyph = "\uE7FC",
                FontSize = 28,
                Foreground = SwitchSecondaryInkBrush,
                Opacity = 0.28,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        else
        {
            artHost.Children.Add(new Border
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0, Color = Color.FromArgb(0xFF, 0x1E, 0x2B, 0x46) },
                        new GradientStop { Offset = 1, Color = Color.FromArgb(0xFF, 0x0C, 0x11, 0x1D) }
                    }
                }
            });
            artHost.Children.Add(new FontIcon
            {
                Glyph = "\uE7FC",
                FontSize = 26,
                Foreground = MutedInkBrush,
                Opacity = 0.44,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        SquareGameCover.AddTo(artHost, game.SquareCoverPath, decodeWidth: IsSwitchTheme || IsXboxTheme ? 512 : 360);

        // 非 Switch 浅色主题叠加极轻底边柔暗角；Switch 2 保持通透明亮卡片质感
        if (!IsSwitchTheme)
        {
            artHost.Children.Add(new Border
            {
                IsHitTestVisible = false,
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0.72),
                    EndPoint = new Windows.Foundation.Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x00, 0x04, 0x07, 0x0E) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x42, 0x04, 0x07, 0x0E) }
                    }
                }
            });
        }

        // Xbox 2024+ 标志性：选中主磁贴底部内嵌磨砂暗条展示游戏名称（对标原生 Starfield 主磁贴）
        Border? xboxTitleBar = null;
        if (IsXboxTheme)
        {
            xboxTitleBar = new Border
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                Padding = new Thickness(12, 8, 12, 9),
                Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x0D, 0x11, 0x16)),
                Opacity = 0,
                IsHitTestVisible = false,
                OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(160) },
                Child = new TextBlock
                {
                    Text = game.DisplayName,
                    FontSize = 14.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = PureWhiteBrush,
                    MaxLines = 1,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            };
            artHost.Children.Add(xboxTitleBar);
        }

        // 极细 0.8px 内描边（Switch 2 用柔和微灰描边区分纯白卡面，PS/Xbox 用玻璃高光描边）
        var innerRim = new Border
        {
            CornerRadius = new CornerRadius(artRadius),
            BorderThickness = new Thickness(0.8),
            IsHitTestVisible = false,
            BorderBrush = IsSwitchTheme
                ? SwitchBorderBrush
                : (Brush)new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x44, 0xFF, 0xFF, 0xFF) },
                        new GradientStop { Offset = 0.35, Color = Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x0C, 0xFF, 0xFF, 0xFF) }
                    }
                }
        };
        artHost.Children.Add(innerRim);

        // 左上角运行中绿点指示
        var runningBadge = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(Color.FromArgb(0xC2, 0x07, 0x10, 0x14)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x68, 0x4C, 0xD9, 0x9A)),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(7, 7, 0, 0),
            Visibility = _runningGameIds.Contains(game.Id) ? Visibility.Visible : Visibility.Collapsed,
            IsHitTestVisible = false,
            Child = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = RunningGreenBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        artHost.Children.Add(runningBadge);

        if (game.Favorite)
        {
            artHost.Children.Add(new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Background = new SolidColorBrush(Color.FromArgb(0xB4, 0x08, 0x0C, 0x16)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(0.8),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 7, 7, 0),
                IsHitTestVisible = false,
                Child = new FontIcon
                {
                    Glyph = "\uEB52",
                    FontSize = 10,
                    Foreground = HeartPinkBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
        }

        var slot = WrapPs5TileShell(artHost, innerRim, index, StripTileKind.Game, game.Id, runningBadge, xboxTitleBar: xboxTitleBar);
        ToolTipService.SetToolTip(slot.Button, game.DisplayName);

        slot.Button.Click += (_, _) =>
        {
            var wasSelected = _selectedStripIndex == index && _focusZone == FocusZone.GameRow;
            _focusZone = FocusZone.GameRow;
            SelectStripIndex(index, scrollIntoView: true);
            if (wasSelected) _ = LaunchSelectedGameAsync();
        };
        slot.Button.DoubleTapped += (_, _) => _ = LaunchSelectedGameAsync();
        return slot;
    }

    private StripTileSlot CreateAddGameTile(int index)
    {
        var circular = false;
        var inset = 7.0;
        var artRadius = TileArtCornerRadius;
        var artHost = new Grid
        {
            Margin = new Thickness(inset),
            CornerRadius = new CornerRadius(artRadius),
            Background = _bigScreenTheme switch
            {
                BigScreenTheme.Xbox => new SolidColorBrush(Color.FromArgb(0xEA, 0x22, 0x26, 0x2B)),
                BigScreenTheme.Switch => SwitchTileSurfaceBrush,
                _ => (Brush)new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(0.3, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x66, 0x14, 0x1D, 0x30) },
                        new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x86, 0x09, 0x0E, 0x1A) }
                    }
                }
            }
        };

        artHost.Children.Add(new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Border
                {
                    Width = IsSwitchTheme ? 50 : 42,
                    Height = IsSwitchTheme ? 50 : 42,
                    CornerRadius = new CornerRadius(IsSwitchTheme ? 25 : 21),
                    Background = IsSwitchTheme
                        ? new SolidColorBrush(IsSwitchLightSurfaceActive
                            ? Color.FromArgb(0x16, 0x1A, 0x90, 0xE8)
                            : Color.FromArgb(0x24, 0x32, 0xD6, 0xF5))
                        : new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF)),
                    BorderBrush = IsSwitchTheme
                        ? new SolidColorBrush(IsSwitchLightSurfaceActive
                            ? Color.FromArgb(0x40, 0x1A, 0x90, 0xE8)
                            : Color.FromArgb(0x52, 0x32, 0xD6, 0xF5))
                        : new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Child = new FontIcon
                    {
                        Glyph = "\uE710",
                        FontSize = IsSwitchTheme ? 20 : 17,
                        Foreground = IsSwitchTheme ? SwitchTitleAccentBrush : PureWhiteBrush,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                },
                new TextBlock
                {
                    Text = IsSwitchTheme ? "添加软件" : "添加游戏",
                    FontSize = IsSwitchTheme ? 15 : 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = IsSwitchTheme ? SwitchPrimaryInkBrush : new SolidColorBrush(Color.FromArgb(0xC8, 0xE6, 0xF0, 0xFF)),
                    HorizontalAlignment = HorizontalAlignment.Center
                }
            }
        });

        var innerRim = new Border
        {
            CornerRadius = new CornerRadius(artRadius),
            BorderThickness = new Thickness(0.8),
            IsHitTestVisible = false,
            BorderBrush = IsSwitchTheme
                ? SwitchBorderBrush
                : (Brush)new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF) }
                    }
                }
        };
        artHost.Children.Add(innerRim);

        var slot = WrapPs5TileShell(artHost, innerRim, index, StripTileKind.AddGame, gameId: null, runningBadge: null, circular: circular);
        slot.Button.Click += (_, _) =>
        {
            _focusZone = FocusZone.GameRow;
            SelectStripIndex(index, scrollIntoView: true);
            _ = OpenAddGameMenuAsync();
        };
        return slot;
    }

    private StripTileSlot WrapPs5TileShell(Grid artHost, Border innerRim, int index, StripTileKind kind, Guid? gameId, Border? runningBadge, bool circular = false, Border? xboxTitleBar = null)
    {
        var circPad = circular ? 19.0 : 0.0;
        var haloR = circular ? (TileSelectedSize - circPad * 2) * 0.5 : TileHaloCornerRadius;
        var ringR = circular ? (TileSelectedSize - circPad * 2 - 4) * 0.5 : TileFocusRingCornerRadius;
        var shadowR = circular ? (TileSelectedSize - circPad * 2 - 10) * 0.5 : TileArtCornerRadius + 1.5;

        var haloBorder = new Border
        {
            Margin = new Thickness(circPad),
            CornerRadius = new CornerRadius(haloR),
            BorderBrush = ThemeHaloGlowBrush,
            BorderThickness = new Thickness(IsSwitchTheme ? 2.6 : (IsXboxTheme ? 2.2 : 2.0)),
            Opacity = 0,
            IsHitTestVisible = false
        };
        var focusRing = new Border
        {
            Margin = new Thickness(circPad + 2),
            CornerRadius = new CornerRadius(ringR),
            BorderBrush = ClearBrush,
            BorderThickness = new Thickness(TileFocusBorderThickness),
            IsHitTestVisible = false
        };

        // 底部柔影背板（Switch 2 昼夜柔雾投影；Xbox 暗缝衬底；PS5 柔和底影）
        var shadowBackplate = new Border
        {
            Margin = circular
                ? new Thickness(circPad + 5)
                : IsSwitchTheme
                    ? new Thickness(7, 11, 7, 2)
                    : IsXboxTheme
                        ? new Thickness(5)
                        : new Thickness(6, 10, 6, 1),
            CornerRadius = new CornerRadius(shadowR),
            Background = IsSwitchTheme
                ? new SolidColorBrush(IsSwitchLightSurfaceActive
                    ? Color.FromArgb(0x20, 0x00, 0x00, 0x00)
                    : Color.FromArgb(0x58, 0x00, 0x00, 0x00))
                : IsXboxTheme
                    ? new SolidColorBrush(Color.FromArgb(0xE8, 0x0C, 0x0F, 0x11))
                    : new SolidColorBrush(Color.FromArgb(0x60, 0x00, 0x00, 0x00)),
            Opacity = IsSwitchTheme ? 0.65 : (IsXboxTheme ? 0.88 : 0.55),
            IsHitTestVisible = false
        };

        var root = new Grid();
        root.Children.Add(shadowBackplate);
        root.Children.Add(haloBorder);
        root.Children.Add(focusRing);
        root.Children.Add(artHost);

        var btn = new Button
        {
            Style = (Style)Resources["PsGameTileButtonStyle"],
            Width = TileSelectedSize,
            Height = TileSelectedSize,
            VerticalAlignment = VerticalAlignment.Top,
            CenterPoint = new Vector3(0f, 0f, 0f),
            Scale = new Vector3((float)TileUnselectedScale, (float)TileUnselectedScale, 1f),
            Content = root,
            Tag = index
        };

        var slot = new StripTileSlot
        {
            Kind = kind,
            Button = btn,
            HaloBorder = haloBorder,
            FocusRing = focusRing,
            ShadowBackplate = shadowBackplate,
            ArtHost = artHost,
            InnerRim = innerRim,
            RunningBadge = runningBadge,
            XboxTitleBar = xboxTitleBar,
            GameId = gameId
        };

        btn.PointerEntered += (_, _) =>
        {
            slot.IsPointerOver = true;
            if (index != _selectedStripIndex)
                btn.Opacity = 1.0;
        };
        btn.PointerExited += (_, _) =>
        {
            slot.IsPointerOver = false;
            if (index != _selectedStripIndex)
                btn.Opacity = IsSwitchTheme ? 0.97 : 0.90;
        };

        return slot;
    }

    private void SelectStripIndex(int index, bool scrollIntoView)
    {
        if (_stripSlots.Count == 0) return;
        var next = Math.Clamp(index, 0, _stripSlots.Count - 1);
        var changed = next != _selectedStripIndex;
        if (changed)
        {
            if (DebugLog.Enabled)
                DebugLog.Write($"[Xbox FSE] 切换封面 {_selectedStripIndex} -> {next}，详情待刷新={_pendingDetailGame != null}，视频源={_backdropSource != null}");
            _lastSwitchDirection = next > _selectedStripIndex ? 1 : -1;
        }
        _selectedStripIndex = next;
        UpdateSelectionDisplay(scrollIntoView, animateTransition: changed, updateFocusRings: false);
        UpdateFocusVisuals();
        PlayUiSound(UiSoundKind.Move);
    }

    private void ScrollStripTileIntoView(int index)
    {
        if (IsXboxTheme || index < 0 || index >= _stripSlots.Count) return;
        try
        {
            var pitch = TileUnselectedSize + TileSpacing;
            var tileLeft = 52.0 + index * pitch;
            var tileRight = tileLeft + TileSelectedSize;
            var viewportW = GameStripScroll.ViewportWidth > 100
                ? GameStripScroll.ViewportWidth
                : (MainStage.ActualWidth > 100 ? MainStage.ActualWidth : 1280.0);
            var scrollableW = GameStripScroll.ScrollableWidth;
            if (scrollableW <= 1.0)
            {
                if (GameStripScroll.HorizontalOffset > 1.0)
                    GameStripScroll.ChangeView(0, null, null, disableAnimation: false);
                return;
            }

            var curScroll = GameStripScroll.HorizontalOffset;
            // 仅在选中磁贴逼近视口左右安全边距时再平滑滚屏，保留相邻 1 张磁贴预览视野，避免在可见范围内移动时无谓重绘滚屏。
            var lookahead = Math.Min(pitch + 52.0, viewportW * 0.28);
            double desired = curScroll;
            if (tileRight + lookahead > curScroll + viewportW)
                desired = tileRight + lookahead - viewportW;
            else if (tileLeft - lookahead < curScroll)
                desired = tileLeft - lookahead;

            desired = Math.Clamp(desired, 0.0, scrollableW);
            if (Math.Abs(desired - curScroll) > 1.0)
                GameStripScroll.ChangeView(desired, null, null, disableAnimation: false);
        }
        catch { }
    }

    private void UpdateSelectionDisplay(bool scrollIntoView, bool animateTransition = false, bool updateFocusRings = true)
    {
        for (var i = 0; i < _stripSlots.Count; i++)
        {
            ApplyStripTileState(_stripSlots[i], i, selected: i == _selectedStripIndex, animate: animateTransition, updateRing: updateFocusRings);
        }

        if (scrollIntoView && _selectedStripIndex >= 0 && _selectedStripIndex < _stripSlots.Count)
            ScrollStripTileIntoView(_selectedStripIndex);

        if (_visibleGames.Count == 0)
        {
            CancelOverviewLoads();
            CancelXboxBentoStatsLoad();
            _detailRebuildTimer?.Stop();
            _pendingDetailGame = null;
            _renderedDetailGameId = null;
            SetDetailExpanded(false, animate: false);
            UpdateSwitchTitleContent(null);
            PeekBottomScrim.Visibility = Visibility.Collapsed;
            GameDetailView.Visibility = Visibility.Collapsed;
            AllGamesPreviewView.Visibility = Visibility.Collapsed;
            EmptyLibraryView.Visibility = Visibility.Visible;
            EmptyLibraryTitle.Text = _topTab == TopTab.Favorites ? "还没有喜欢的游戏" : "还没有收录游戏";
            EmptyLibrarySubtitle.Text = _topTab == TopTab.Favorites
                ? "在「游戏」页签中点击心形收藏，即可把常玩游戏固定到「喜欢」。"
                : "一键自动扫描 Steam / Xbox / Epic / GOG 等已安装游戏，或直接拖入游戏 .exe / 快捷方式。";
            SyncCustomHomeStageVisibility();
            UpdateBackdropForGame(null, scheduleVideo: false);
            return;
        }

        var game = StripSelectedGame;
        if (game is null)
        {
            CancelOverviewLoads();
            CancelXboxBentoStatsLoad();
            _detailRebuildTimer?.Stop();
            _pendingDetailGame = null;
            _renderedDetailGameId = null;
            SetDetailExpanded(false, animate: false);
            PeekBottomScrim.Visibility = Visibility.Collapsed;
            GameDetailView.Visibility = Visibility.Collapsed;

            // Switch 2 极简原生交互：切到末尾「全部软件 / 添加软件」磁贴时封面行原地不动（不上下跳动），
            // 不展示 PS5 预览页，顶部蓝字平滑切换标题，底部保持纯净胶囊快捷坞，按 A 直接打开「全部软件」页面。
            if (IsSwitchTheme)
            {
                EmptyLibraryView.Visibility = Visibility.Collapsed;
                AllGamesPreviewView.Visibility = Visibility.Collapsed;
                UpdateSwitchTitleContent(null);
                UpdateSwitchDockMode(hasSelectedGame: false);
                SyncCustomHomeStageVisibility();
                HideAllGamesBackdrop(animate: false);
                BackdropImageA.Opacity = 0;
                BackdropImageB.Opacity = 0;
                StopAmbientVideo();
                RebuildDetailActionButtonsList();
                return;
            }

            UpdateSwitchTitleContent(null);
            if (SelectedStripSlot?.Kind == StripTileKind.AllGames)
            {
                EmptyLibraryView.Visibility = Visibility.Collapsed;
                AllGamesPreviewView.Visibility = Visibility.Visible;
                SyncCustomHomeStageVisibility();
                UpdateAllGamesPreviewView();
                ShowAllGamesBackdrop(animate: animateTransition);
                return;
            }
            AllGamesPreviewView.Visibility = Visibility.Collapsed;
            EmptyLibraryView.Visibility = Visibility.Visible;
            EmptyLibraryTitle.Text = "添加更多游戏到游戏库";
            EmptyLibrarySubtitle.Text = "按 A 或点击下方按钮扫描本机各平台游戏，或手动选择 .exe / 快捷方式。";
            SyncCustomHomeStageVisibility();
            StopAmbientVideo();
            return;
        }

        _selectedGameId = game.Id;
        if (IsSwitchTheme) UpdateSwitchDockMode(hasSelectedGame: true);
        var scrimVis = UsesCustomHomeStage ? Visibility.Collapsed : Visibility.Visible;
        if (PeekBottomScrim.Visibility != scrimVis) PeekBottomScrim.Visibility = scrimVis;
        if (EmptyLibraryView.Visibility != Visibility.Collapsed) EmptyLibraryView.Visibility = Visibility.Collapsed;
        if (AllGamesPreviewView.Visibility != Visibility.Collapsed) AllGamesPreviewView.Visibility = Visibility.Collapsed;
        if (GameDetailView.Visibility != Visibility.Visible) GameDetailView.Visibility = Visibility.Visible;

        UpdateGameDetailHeader(game);
        SyncCustomHomeStageVisibility();
        UpdateBackdropForGame(game, scheduleVideo: true, animateTransition: animateTransition);

        if (IsCollapsedCustomHome)
        {
            // Xbox / Switch 折叠主页态不渲染隐藏的三排详情流与新闻/截图，切到详情展开态时再按需构建，确保切游戏零掉帧。
            CancelOverviewLoads();
            CancelXboxBentoStatsLoad();
            _pendingDetailGame = game;
            _detailRebuildTimer?.Stop();
            if (animateTransition)
            {
                if (_pageActive) _detailRebuildTimer?.Start();
            }
            else if (_pageActive)
            {
                App.Main?.ScheduleBigScreenLibraryPrewarm(game.Id, assumedRunning: false, delayMs: 260);
                if (IsXboxTheme) ScheduleXboxBentoStatsLoad(game);
            }
        }
        else if (animateTransition)
        {
            // 快速连按左右切封面时防抖重建下方三排详情流，避免连续创建/销毁视觉树造成掉帧
            CancelOverviewLoads();
            _pendingDetailGame = game;
            _detailTransitionStoryboard?.Stop();
            DetailShelfStage.Opacity = 0;
            DetailShelfStage.IsHitTestVisible = false;
            _detailRebuildTimer?.Stop();
            if (_pageActive) _detailRebuildTimer?.Start();
        }
        else
        {
            _detailRebuildTimer?.Stop();
            _pendingDetailGame = null;
            RenderBottomDetailOverview(game);
        }
    }

    private void EnsureDetailStagePopulatedForGame(GameLibraryEntry? game)
    {
        if (game is null) return;
        if (_detailHeaderGameId != game.Id)
            UpdateGameDetailHeader(game, forceFullDetailHeader: true);
        if (_renderedDetailGameId != game.Id || _pendingDetailGame is not null)
        {
            _detailRebuildTimer?.Stop();
            _pendingDetailGame = null;
            RenderBottomDetailOverview(game);
        }
    }

    private void FlushPendingDetail()
    {
        if (!_pageActive || _pendingDetailGame is not { } pending) return;
        _detailRebuildTimer?.Stop();
        if (!IsLoaded || _allGamesOpen || SelectedGame?.Id != pending.Id)
        {
            _pendingDetailGame = null;
            return;
        }
        if (IsCollapsedCustomHome)
        {
            App.Main?.ScheduleBigScreenLibraryPrewarm(pending.Id, assumedRunning: false, delayMs: 40);
            if (IsXboxTheme) ScheduleXboxBentoStatsLoad(pending);
            return;
        }
        _pendingDetailGame = null;
        RenderBottomDetailOverview(pending);
        PlayGameSwitchTransition(_lastSwitchDirection, animateHeader: false);
        if (DebugLog.Enabled) DebugLog.Write($"[Xbox FSE] 封面 {_selectedStripIndex} 详情已刷新");
    }

    private void ApplyStripTileState(StripTileSlot slot, int index, bool selected, bool animate, bool updateRing = true)
    {
        float targetX;
        if (IsXboxTheme)
        {
            var artSel = TileSelectedSize - XboxTileArtInset * 2.0;
            var artUnsel = artSel * TileUnselectedScale;
            var artGap = _xboxArtGap;
            var inset = selected ? XboxTileArtInset : XboxTileArtInset * TileUnselectedScale;
            var artX = XboxStripCanvasPad + (index <= _selectedStripIndex
                ? index * (artUnsel + artGap)
                : (index - 1) * (artUnsel + artGap) + (artSel + artGap));
            targetX = (float)(artX - inset);
        }
        else
        {
            var pitch = TileUnselectedSize + TileSpacing;
            var extra = TileSelectedSize - TileUnselectedSize;
            targetX = (float)(index <= _selectedStripIndex ? index * pitch : index * pitch + extra);
        }
        var targetY = (float)GetStripTileRestY(selected);
        var targetScale = selected ? 1f : (float)TileUnselectedScale;
        var targetOpacity = selected ? 1.0 : (slot.IsPointerOver ? 1.0 : (IsSwitchTheme ? 0.97 : 0.90));

        var targetZ = selected ? 12 : 1;
        if (Canvas.GetZIndex(slot.Button) != targetZ)
            Canvas.SetZIndex(slot.Button, targetZ);
        var targetBackplateOpacity = IsSwitchTheme ? (selected ? 0.92 : 0.52) : (selected ? 0.90 : 0.55);
        if (Math.Abs(slot.ShadowBackplate.Opacity - targetBackplateOpacity) > 0.005)
            slot.ShadowBackplate.Opacity = targetBackplateOpacity;
        if (slot.XboxTitleBar is not null)
        {
            var titleOp = IsXboxTheme && selected ? 1.0 : 0.0;
            if (Math.Abs(slot.XboxTitleBar.Opacity - titleOp) > 0.01)
                slot.XboxTitleBar.Opacity = titleOp;
        }
        if (updateRing)
            UpdateStripSlotRing(slot, selected);

        var btn = slot.Button;
        if (!animate)
        {
            if (slot.TransitionsAttached)
            {
                btn.TranslationTransition = null;
                btn.ScaleTransition = null;
                btn.OpacityTransition = null;
                slot.TransitionsAttached = false;
            }
            btn.Translation = new Vector3(targetX, targetY, 0f);
            btn.Scale = new Vector3(targetScale, targetScale, 1f);
            btn.Opacity = targetOpacity;
            return;
        }

        // 原生 WinUI 3 GPU Composition 隐式过渡：零 Storyboard 分配、零布局重排、连按自动接续物理插值
        if (!slot.TransitionsAttached)
        {
            btn.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(200) };
            btn.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(200) };
            btn.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(180) };
            slot.TransitionsAttached = true;
        }
        var nextTrans = new Vector3(targetX, targetY, 0f);
        if (btn.Translation != nextTrans) btn.Translation = nextTrans;
        var nextScale = new Vector3(targetScale, targetScale, 1f);
        if (btn.Scale != nextScale) btn.Scale = nextScale;
        if (Math.Abs(btn.Opacity - targetOpacity) > 0.005) btn.Opacity = targetOpacity;
    }

    private void UpdateStripSlotRing(StripTileSlot slot, bool selected)
    {
        var focusedInRow = selected && _focusZone == FocusZone.GameRow;
        var ringBrush = focusedInRow
            ? ThemeFocusRingBrush
            : (selected ? ThemeSoftFocusRingBrush : ClearBrush);
        if (!ReferenceEquals(slot.FocusRing.BorderBrush, ringBrush))
            slot.FocusRing.BorderBrush = ringBrush;

        var haloBrush = ThemeHaloGlowBrush;
        if (!ReferenceEquals(slot.HaloBorder.BorderBrush, haloBrush))
            slot.HaloBorder.BorderBrush = haloBrush;

        if (focusedInRow && _pageActive)
        {
            if (slot.HaloStoryboard is null)
            {
                slot.HaloBorder.Opacity = 0.86;
                var pulse = new DoubleAnimation
                {
                    From = 0.88,
                    To = 0.34,
                    Duration = new Duration(TimeSpan.FromMilliseconds(1450)),
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                };
                Storyboard.SetTarget(pulse, slot.HaloBorder);
                Storyboard.SetTargetProperty(pulse, "Opacity");
                var sb = new Storyboard();
                sb.Children.Add(pulse);
                slot.HaloStoryboard = sb;
                sb.Begin();
            }
        }
        else if (slot.HaloStoryboard is not null || slot.HaloBorder.Opacity > 0.001)
        {
            slot.HaloStoryboard?.Stop();
            slot.HaloStoryboard = null;
            slot.HaloBorder.Opacity = 0;
        }
    }

    private static void AnimateTileTransform(Button btn, double scale, double translateY, double opacity, bool animate)
    {
        // WinUI 禁止在同一按钮上混用 RenderTransform 和 CenterPoint / Scale / Translation。
        // 详情卡和全部游戏卡统一在这里设置缩放中心和位移；挂载 SizeChanged 保证首帧布局后仍精准居中缩放，防止向右下偏移裁切边框。
        var state = TileTransformStates.GetOrCreateValue(btn);
        if (!state.SizeHooked)
        {
            state.SizeHooked = true;
            btn.SizeChanged += static (s, e) =>
            {
                if (s is Button b && e.NewSize.Width > 1 && e.NewSize.Height > 1)
                {
                    var c = new Vector3((float)(e.NewSize.Width * 0.5), (float)(e.NewSize.Height * 0.5), 0f);
                    if (b.CenterPoint != c) b.CenterPoint = c;
                }
            };
        }

        var unchanged = !double.IsNaN(state.Scale)
            && Math.Abs(state.Scale - scale) < 0.002
            && Math.Abs(state.TranslateY - translateY) < 0.2
            && Math.Abs(state.Opacity - opacity) < 0.005;

        var cw = (float)(btn.ActualWidth > 1 ? btn.ActualWidth : (double.IsNaN(btn.Width) ? 0 : btn.Width)) * 0.5f;
        var ch = (float)(btn.ActualHeight > 1 ? btn.ActualHeight : (double.IsNaN(btn.Height) ? 0 : btn.Height)) * 0.5f;
        var center = new Vector3(cw, ch, 0f);
        if (btn.CenterPoint != center) btn.CenterPoint = center;

        if (!animate)
        {
            if (state.TransitionsAttached)
            {
                btn.ScaleTransition = null;
                btn.TranslationTransition = null;
                btn.OpacityTransition = null;
                state.TransitionsAttached = false;
            }
            btn.Scale = new Vector3((float)scale, (float)scale, 1f);
            btn.Translation = new Vector3(0f, (float)translateY, 0f);
            btn.Opacity = opacity;
            state.Scale = scale;
            state.TranslateY = translateY;
            state.Opacity = opacity;
            return;
        }

        if (unchanged) return;

        if (!state.TransitionsAttached)
        {
            btn.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(160) };
            btn.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(160) };
            btn.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(160) };
            state.TransitionsAttached = true;
        }

        state.Scale = scale;
        state.TranslateY = translateY;
        state.Opacity = opacity;
        btn.Scale = new Vector3((float)scale, (float)scale, 1f);
        btn.Translation = new Vector3(0f, (float)translateY, 0f);
        btn.Opacity = opacity;
    }

    private void PlayGameSwitchTransition(int direction, bool animateHeader = true)
    {
        try
        {
            _detailTransitionStoryboard?.Stop();
            var dir = direction >= 0 ? 1.0 : -1.0;

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var sb = new Storyboard { FillBehavior = FillBehavior.Stop };
            if (animateHeader)
            {
                var headerDur = new Duration(TimeSpan.FromMilliseconds(260));
                AddAnim(sb, DetailHeaderTransform, "TranslateX", 0, headerDur, ease, from: dir * 26);
                AddAnim(sb, DetailHeaderStage, "Opacity", 1.0, headerDur, ease, from: 0);
            }
            var shelfDur = new Duration(TimeSpan.FromMilliseconds(200));
            AddAnim(sb, DetailShelfTransform, "TranslateX", 0, shelfDur, ease, from: dir * 22);
            AddAnim(sb, DetailShelfTransform, "TranslateY", 0, shelfDur, ease, from: 14);
            AddAnim(sb, DetailShelfStage, "Opacity", 1.0, shelfDur, ease, from: 0);

            _detailTransitionStoryboard = sb;
            sb.Begin();
        }
        catch { }
    }

    private static void AddAnim(Storyboard sb, DependencyObject target, string prop, double to, Duration duration, EasingFunctionBase ease, double? from = null, int beginMs = 0, bool enableDependent = false)
    {
        var anim = new DoubleAnimation
        {
            To = to,
            Duration = duration,
            EasingFunction = ease,
            BeginTime = beginMs > 0 ? TimeSpan.FromMilliseconds(beginMs) : TimeSpan.Zero,
            EnableDependentAnimation = enableDependent
        };
        if (from.HasValue) anim.From = from.Value;
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, prop);
        sb.Children.Add(anim);
    }

    private void UpdateGameDetailHeader(GameLibraryEntry game, bool forceFullDetailHeader = false)
    {
        var playtime = GameLibraryPlatformDataService.GetPlaytime(game);

        // Switch 折叠主页不显示 PS5 详情头与云存档徽标，跳过整组隐藏控件更新，展开详情时再完整同步
        if (IsSwitchTheme && IsCollapsedCustomHome && !forceFullDetailHeader)
        {
            _detailHeaderGameId = null;
            _currentGameRunning = _runningGameIds.Contains(game.Id);
            UpdateXboxAndSwitchHomeData(game, playtime);
            RebuildDetailActionButtonsList();
            return;
        }

        _detailHeaderGameId = game.Id;
        if (DetailGameTitle.Text != game.DisplayName)
            DetailGameTitle.Text = game.DisplayName;
        var platformLabel = string.IsNullOrWhiteSpace(game.Platform) ? "本地游戏" : game.Platform;
        if (DetailPlatformText.Text != platformLabel)
            DetailPlatformText.Text = platformLabel;
        if (TryGetPlatformIconSource(game.Platform) is { } platformSvg)
        {
            if (!ReferenceEquals(DetailPlatformIcon.Source, platformSvg))
                DetailPlatformIcon.Source = platformSvg;
            if (DetailPlatformIcon.Visibility != Visibility.Visible)
                DetailPlatformIcon.Visibility = Visibility.Visible;
        }
        else
        {
            if (DetailPlatformIcon.Source is not null) DetailPlatformIcon.Source = null;
            if (DetailPlatformIcon.Visibility != Visibility.Collapsed)
                DetailPlatformIcon.Visibility = Visibility.Collapsed;
        }

        var metaParts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Genre)) metaParts.Add(game.Metadata.Genre);
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Year)) metaParts.Add(game.Metadata.Year);
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Developer)) metaParts.Add(game.Metadata.Developer);
        var metaLine = string.Join("  ·  ", metaParts);
        if (DetailMetaLine.Text != metaLine)
            DetailMetaLine.Text = metaLine;

        var (playNum, playUnit) = GameLibraryPlatformDataService.FormatPlaytimeParts(playtime.TotalSeconds);
        StatsPlaytimeNumber.Text = playNum;
        StatsPlaytimeUnit.Text = playUnit;
        StatsLastPlayedValue.Text = game.LastLaunched is { } dt
            ? $"上次游玩 · {FormatRelativeTime(dt)}"
            : (playtime.RecentTwoWeeksSeconds >= 60
                ? $"近两周 · {GameLibraryPlatformDataService.FormatPlaytime(playtime.RecentTwoWeeksSeconds)}"
                : "尚未开启旅程");

        _headerInstallSizeLabel = GameLibraryPlatformDataService.TryGetCachedInstallSize(game.Id, out var sizeBytes) && sizeBytes is > 0
            ? $"占用 {GameLibraryPlatformDataService.FormatFileSize(sizeBytes.Value)}"
            : null;

        if (GameLibraryPlatformDataService.SupportsLocalAchievements(game))
        {
            if (GameLibraryPlatformDataService.TryGetCachedAchievements(game.Id, out var ach))
            {
                if (ach.TotalCount > 0)
                    ApplyHeaderStatsTrophyMode(game, ach);
                else
                    ApplyHeaderStatsMemoryMode(game, GameLibraryPlatformDataService.BuildGameMemories(game, playtime));
            }
            else
            {
                ApplyHeaderStatsTrophyMode(game, summary: null);
            }
        }
        else
        {
            ApplyHeaderStatsMemoryMode(game, GameLibraryPlatformDataService.BuildGameMemories(game, playtime));
        }

        FavoriteActionIcon.Glyph = game.Favorite ? "\uEB52" : "\uEB51";
        var favBrush = game.Favorite ? HeartPinkBrush : PureWhiteBrush;
        if (!ReferenceEquals(FavoriteActionIcon.Foreground, favBrush))
            FavoriteActionIcon.Foreground = favBrush;
        FavoriteActionLabel.Text = game.Favorite ? "已喜欢" : "喜欢";

        UpdateCloudSaveStatusIndicator(game);
        ApplyCachedRunningState(updateCustomHome: false);
        UpdateXboxAndSwitchHomeData(game, playtime);
        if (IsCustomDetailActive)
            UpdateCustomDetailHeader(game);
        RebuildDetailActionButtonsList();
    }

    private void ApplyHeaderStatsTrophyMode(GameLibraryEntry game, GameAchievementSummary? summary)
    {
        var modeChanged = _headerStatsShowingMemory || !ReferenceEquals(StatsRightIcon.Foreground, StatsTrophyIconFg);
        _headerStatsShowingMemory = false;
        _headerMemorySummary = null;

        if (modeChanged)
        {
            StatsRightIcon.Glyph = "\uE734";
            StatsRightIcon.Foreground = StatsTrophyIconFg;
            StatsRightIconBadge.Background = StatsTrophyBadgeBg;
            StatsRightIconBadge.BorderBrush = StatsTrophyBadgeBorder;
            StatsRightLabel.Text = "奖杯与成就";
            StatsRightSubDot.Fill = StatsTrophySubDotFill;
            StatsRightAmbientGlow.Background = StatsTrophyAmbientGlowBrush;
            StatsAchievementValue.Foreground = StatsTrophyValFg;
            StatsRightPrimaryUnit.Foreground = StatsTrophyUnitFg;
            StatsRightBadge.Background = StatsTrophyPillBg;
            StatsRightBadge.BorderBrush = StatsTrophyPillBorder;
            StatsRightBadgeText.Foreground = StatsTrophyPillFg;
        }

        if (summary is null)
        {
            StatsAchievementValue.Text = "同步中";
            StatsAchievementValue.FontSize = 18;
            StatsRightPrimaryUnit.Text = "";
            StatsRightBadge.Visibility = Visibility.Collapsed;
            StatsTrophyProgressTrack.Visibility = Visibility.Collapsed;
        }
        else
        {
            var pct = Math.Clamp(summary.ProgressPercent, 0, 100);
            StatsAchievementValue.Text = $"{pct:0}";
            StatsAchievementValue.FontSize = 25;
            StatsRightPrimaryUnit.Text = "%";
            StatsRightBadgeText.Text = $"{summary.UnlockedCount}/{summary.TotalCount}";
            StatsRightBadge.Visibility = Visibility.Visible;
            StatsTrophyProgressTrack.Visibility = Visibility.Visible;
            StatsTrophyProgressFill.Visibility = pct > 0 ? Visibility.Visible : Visibility.Collapsed;
            StatsTrophyProgressFillCol.Width = new GridLength(Math.Max(0.01, pct), GridUnitType.Star);
            StatsTrophyProgressRestCol.Width = new GridLength(Math.Max(0.01, 100 - pct), GridUnitType.Star);
        }

        RefreshHeaderStatsSubCaption(game);
    }

    private void ApplyHeaderStatsMemoryMode(GameLibraryEntry game, GameMemorySummary memory)
    {
        var modeChanged = !_headerStatsShowingMemory || !ReferenceEquals(StatsRightIcon.Foreground, StatsMemoryIconFg);
        _headerStatsShowingMemory = true;
        _headerMemorySummary = memory;

        if (modeChanged)
        {
            StatsRightIcon.Glyph = "\uE81C";
            StatsRightIcon.Foreground = StatsMemoryIconFg;
            StatsRightIconBadge.Background = StatsMemoryBadgeBg;
            StatsRightIconBadge.BorderBrush = StatsMemoryBadgeBorder;
            StatsRightLabel.Text = "游戏回忆";
            StatsRightSubDot.Fill = StatsMemorySubDotFill;
            StatsRightAmbientGlow.Background = StatsMemoryAmbientGlowBrush;
            StatsAchievementValue.Foreground = StatsMemoryValFg;
            StatsRightPrimaryUnit.Foreground = StatsMemoryUnitFg;
            StatsRightBadge.Background = StatsMemoryPillBg;
            StatsRightBadge.BorderBrush = StatsMemoryPillBorder;
            StatsRightBadgeText.Foreground = StatsMemoryPillFg;
            StatsTrophyProgressTrack.Visibility = Visibility.Collapsed;
        }

        if (memory.PlayCount > 0)
        {
            StatsAchievementValue.Text = memory.PlayCount.ToString();
            StatsAchievementValue.FontSize = 25;
            StatsRightPrimaryUnit.Text = "次游玩";
            StatsRightBadgeText.Text = memory.MilestoneTitle;
            StatsRightBadge.Visibility = Visibility.Visible;
        }
        else
        {
            StatsAchievementValue.Text = "等待启程";
            StatsAchievementValue.FontSize = 18;
            StatsRightPrimaryUnit.Text = "";
            StatsRightBadge.Visibility = Visibility.Collapsed;
        }

        RefreshHeaderStatsSubCaption(game);
    }

    private void UpdateHeaderInstallSize(GameLibraryEntry game, long bytes)
    {
        _headerInstallSizeLabel = $"占用 {GameLibraryPlatformDataService.FormatFileSize(bytes)}";
        RefreshHeaderStatsSubCaption(game);
    }

    private void RefreshHeaderStatsSubCaption(GameLibraryEntry game)
    {
        if (_headerStatsShowingMemory)
        {
            var mem = _headerMemorySummary;
            if (mem is { CompanionDays: > 0 } && !string.IsNullOrEmpty(_headerInstallSizeLabel))
                StatsInstallSizeValue.Text = $"相伴 {mem.CompanionDays} 天 · {_headerInstallSizeLabel}";
            else if (mem is { CompanionDays: > 0 })
                StatsInstallSizeValue.Text = mem.ActiveDays > 1
                    ? $"相伴 {mem.CompanionDays} 天 · 活跃 {mem.ActiveDays} 天"
                    : $"已相伴 {mem.CompanionDays} 天";
            else if (!string.IsNullOrEmpty(_headerInstallSizeLabel))
                StatsInstallSizeValue.Text = _headerInstallSizeLabel;
            else
                StatsInstallSizeValue.Text = game.IsPlatformGame ? $"{game.Platform} · 自动记录回忆" : "本地珍藏 · 自动记录回忆";
        }
        else
        {
            StatsInstallSizeValue.Text = !string.IsNullOrEmpty(_headerInstallSizeLabel)
                ? _headerInstallSizeLabel
                : $"{game.Platform ?? "平台"} 成就进度";
        }

        SyncXboxBentoAchievementCard();
    }

    private void RebuildDetailActionButtonsList()
    {
        _detailActionButtons.Clear();
        if (IsXboxTheme && !_detailExpanded && _libraryDetailGame is null)
        {
            _detailActionButtons.Add(XboxBentoPlayBtn);
            _detailActionButtons.Add(XboxBentoBrowseBtn);
            _detailActionButtons.Add(XboxBentoAchievementBtn);
            _detailActionButtons.Add(XboxBentoSettingsBtn);
            if (XboxBentoStopBtn.Visibility == Visibility.Visible) _detailActionButtons.Add(XboxBentoStopBtn);
        }
        else if (IsSwitchTheme && !_detailExpanded && _libraryDetailGame is null)
        {
            if (SwitchDockPlayBtn.Visibility == Visibility.Visible) _detailActionButtons.Add(SwitchDockPlayBtn);
            if (SwitchDockStopBtn.Visibility == Visibility.Visible) _detailActionButtons.Add(SwitchDockStopBtn);
            if (SwitchDockFavoriteBtn.Visibility == Visibility.Visible) _detailActionButtons.Add(SwitchDockFavoriteBtn);
            if (SwitchDockDetailsBtn.Visibility == Visibility.Visible) _detailActionButtons.Add(SwitchDockDetailsBtn);
            if (SwitchDockAllGamesBtn.Visibility == Visibility.Visible) _detailActionButtons.Add(SwitchDockAllGamesBtn);
            if (SwitchDockModBtn.Visibility == Visibility.Visible) _detailActionButtons.Add(SwitchDockModBtn);
            if (SwitchDockManageBtn.Visibility == Visibility.Visible) _detailActionButtons.Add(SwitchDockManageBtn);
            if (SwitchDockSearchBtn.Visibility == Visibility.Visible) _detailActionButtons.Add(SwitchDockSearchBtn);
            if (SwitchDockSettingsBtn.Visibility == Visibility.Visible) _detailActionButtons.Add(SwitchDockSettingsBtn);
        }
        else
        {
            _detailActionButtons.Add(PlayPrimaryButton);
            if (StopGameButton.Visibility == Visibility.Visible) _detailActionButtons.Add(StopGameButton);
            _detailActionButtons.Add(FavoriteActionButton);
            _detailActionButtons.Add(GameSettingsActionButton);
            if (ModActionButton.Visibility == Visibility.Visible) _detailActionButtons.Add(ModActionButton);
            if (CloudSaveStatusButton.Visibility == Visibility.Visible) _detailActionButtons.Add(CloudSaveStatusButton);
        }
        _detailActionFocusIndex = Math.Clamp(_detailActionFocusIndex, 0, Math.Max(0, _detailActionButtons.Count - 1));
    }

    private void ApplyCachedRunningState(bool updateCustomHome = true)
    {
        foreach (var slot in _stripSlots)
        {
            if (slot.RunningBadge is null || slot.GameId is not { } id) continue;
            var vis = _runningGameIds.Contains(id) ? Visibility.Visible : Visibility.Collapsed;
            if (slot.RunningBadge.Visibility != vis)
                slot.RunningBadge.Visibility = vis;
        }

        if (_allGamesOpen)
            RefreshAllGamesRunningState();

        var game = SelectedGame;
        if (game is null) return;
        var running = _runningGameIds.Contains(game.Id);
        _currentGameRunning = running;
        var modInPack = GameLibraryCardCatalog.IsCardInPack(SettingsService.Current.GameLibraryCardPack, GameLibraryCardIds.Mod);
        DetailRunningBadge.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        StopGameButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        ModActionButton.Visibility = (!running && modInPack) ? Visibility.Visible : Visibility.Collapsed;
        PlayPrimaryLabel.Text = running ? "继续游戏" : "开始游玩";
        PlayPrimaryIcon.Glyph = "\uE768";
        if (updateCustomHome)
        {
            UpdateXboxAndSwitchHomeData(game);
            RebuildDetailActionButtonsList();
            if (IsCustomDetailActive)
            {
                UpdateCustomDetailHeader(game);
                UpdateCustomDetailFocusVisuals(scrollIntoView: false);
            }
        }
    }

    private void TriggerRunningStateScanAsync()
    {
        if (!IsLoaded || !_pageActive) return;
        if (Interlocked.CompareExchange(ref _runningScanBusy, 1, 0) != 0) return;

        var generation = _activityGeneration;
        var candidates = new List<GameLibraryEntry>(_visibleGames.Count + 1);
        candidates.AddRange(_visibleGames);
        var ids = _visibleGames.Select(g => g.Id).ToHashSet();
        if (_libraryDetailGame is { } lib && ids.Add(lib.Id))
            candidates.Add(lib);
        if (_allGamesOpen)
        {
            foreach (var card in _allGamesCards)
                if (ids.Add(card.Game.Id))
                    candidates.Add(card.Game);
        }

        _ = Task.Run(() =>
        {
            try
            {
                var active = LaunchService.ScanRunningLibraryGames(candidates, () => generation != _activityGeneration);
                if (generation != _activityGeneration) return;
                _uiQueue.TryEnqueue(() =>
                {
                    if (!IsLoaded || !_pageActive || generation != _activityGeneration || _runningGameIds.SetEquals(active)) return;
                    var previousRunning = _runningGameIds;
                    _runningGameIds = active;
                    ApplyCachedRunningState();

                    // 检测全屏模式下之前正在运行的游戏刚刚退出：触发返回游戏库的平滑过渡遮罩
                    if (App.Main?.IsShown != true)
                    {
                        foreach (var prevId in previousRunning)
                        {
                            if (active.Contains(prevId)) continue;
                            var exitedGame = _visibleGames.Find(g => g.Id == prevId)
                                ?? (_libraryDetailGame?.Id == prevId ? _libraryDetailGame : null)
                                ?? (_lastLaunchedGame?.Id == prevId ? _lastLaunchedGame : null)
                                ?? GameLibraryStore.Load().Find(g => g.Id == prevId);
                            if (exitedGame is not null)
                            {
                                TryPlayReturnTransition(exitedGame);
                                break;
                            }
                        }
                    }
                });
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _runningScanBusy, 0);
            }
        });
    }

    private void UpdateBackdropForGame(GameLibraryEntry? game, bool scheduleVideo, bool animateTransition = true)
    {
        HideAllGamesBackdrop(animate: animateTransition);
        if (game is null)
        {
            _lastBackdropPath = null;
            BackdropImageA.Opacity = 0;
            BackdropImageB.Opacity = 0;
            StopAmbientVideo();
            return;
        }

        var heroPath = game.HeroPath;
        var backdropPath = heroPath ?? game.CoverPath;
        if (heroPath is null && _pageActive)
        {
            var id = game.Id;
            GameLibraryScraper.EnqueueHero(game, () => _uiQueue.TryEnqueue(() =>
            {
                if (!IsLoaded || !_pageActive) return;
                OnScrapeUpdated();
                if (SelectedGame?.Id == id)
                {
                    var latest = GameLibraryStore.Load().Find(g => g.Id == id);
                    if (latest?.HeroPath is not null) UpdateBackdropForGame(latest, scheduleVideo: false, animateTransition: true);
                }
            }));
        }

        if (!string.Equals(_lastBackdropPath, backdropPath, StringComparison.OrdinalIgnoreCase))
        {
            _lastBackdropPath = backdropPath;
            var bmp = !string.IsNullOrEmpty(backdropPath)
                ? GameLibraryMediaCache.GetOrCreateBitmap(backdropPath, decodePixelWidth: 1920)
                : null;

            if (bmp is not null)
            {
                var target = _backdropUsingA ? BackdropImageB : BackdropImageA;
                var other = _backdropUsingA ? BackdropImageA : BackdropImageB;
                _backdropUsingA = !_backdropUsingA;
                target.Source = bmp;
                var targetOpacity = heroPath is not null ? ThemeHeroBackdropOpacity : ThemeCoverFallbackOpacity;
                // 原生 GPU OpacityTransition 交叉淡入淡出：连按零闪烁、零 Storyboard 创建
                target.Opacity = targetOpacity;
                other.Opacity = 0;
            }
            else
            {
                BackdropImageA.Opacity = 0;
                BackdropImageB.Opacity = 0;
            }
        }

        // 壁纸异步补齐时不要打断当前游戏正在等待或加载的预告片。
        if (!scheduleVideo || _playingVideoGameId == game.Id) return;
        StopAmbientVideo();
        if (CanPlayTrailer)
            _trailerDebounceTimer?.Start();
    }

    private async Task LoadAmbientTrailerAsync(GameLibraryEntry game)
    {
        if (!CanPlayTrailer || SelectedGame?.Id != game.Id) return;
        StopAmbientVideo();
        var cts = new CancellationTokenSource();
        _trailerCts = cts;
        var token = cts.Token;
        _playingVideoGameId = game.Id;

        try
        {
            Uri? playbackUri = null;
            var isHls = false;

            if (GameLibraryVideoCache.TryGetLocalPlayback(game.Id) is { } local)
            {
                playbackUri = local.PlaybackUri;
                isHls = local.IsHls;
            }
            else
            {
                var info = await GameLibraryScraper.FetchTrailerAsync(game, token);
                if (token.IsCancellationRequested || info is null || SelectedGame?.Id != game.Id) return;
                if (!Uri.TryCreate(info.Url, UriKind.Absolute, out playbackUri)) return;
                isHls = info.Url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase);
            }

            if (token.IsCancellationRequested || !CanPlayTrailer || playbackUri is null || SelectedGame?.Id != game.Id) return;

            IMediaPlaybackSource? source;
            if (isHls)
            {
                var adaptive = await AdaptiveMediaSource.CreateFromUriAsync(playbackUri).AsTask(token);
                if (token.IsCancellationRequested)
                {
                    adaptive.MediaSource?.Dispose();
                    return;
                }
                source = adaptive.Status == AdaptiveMediaSourceCreationStatus.Success
                    ? MediaSource.CreateFromAdaptiveMediaSource(adaptive.MediaSource)
                    : MediaSource.CreateFromUri(playbackUri);
            }
            else
            {
                source = MediaSource.CreateFromUri(playbackUri);
            }

            if (token.IsCancellationRequested || !CanPlayTrailer || SelectedGame?.Id != game.Id)
            {
                (source as IDisposable)?.Dispose();
                return;
            }

            if (_backdropPlayer is null)
            {
                _backdropPlayer = new MediaPlayer
                {
                    IsLoopingEnabled = true,
                    IsMuted = _videoMuted,
                    AutoPlay = false
                };
                _backdropPlayer.PlaybackSession.PlaybackStateChanged += OnBackdropPlaybackChanged;
                BackdropVideo.SetMediaPlayer(_backdropPlayer);
            }

            _backdropSource = source;
            if (DebugLog.Enabled) DebugLog.Write($"[Xbox FSE] 封面 {_selectedStripIndex} 开始加载视频，HLS={isHls}");
            _backdropPlayer.IsMuted = _videoMuted;
            _backdropPlayer.Source = source;
            _backdropPlayer.Play();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            DebugLog.Write($"[大屏幕] 加载游戏预告片失败：{ex.Message}");
        }
        finally
        {
            if (_trailerCts == cts && _backdropSource is null) StopAmbientVideo();
        }
    }

    private void OnBackdropPlaybackChanged(MediaPlaybackSession session, object args)
    {
        // 播放状态由媒体线程回调。排队期间可能已切换片源，或页面已卸载。
        _uiQueue.TryEnqueue(() =>
        {
            if (!IsLoaded || !_useVideoBackground || _backdropPlayer is null || _playingVideoGameId is not { } id ||
                SelectedGame?.Id != id || _backdropSource is null) return;
            try
            {
                if (_backdropPlayer.PlaybackSession.PlaybackState != MediaPlaybackState.Playing) return;
                if (!_pageActive)
                {
                    PauseAmbientVideo();
                    return;
                }
                RestoreTrailerPosition(id);
                BackdropVideoHost.Opacity = IsSwitchTheme ? 0.34 : 0.78;
                MuteVideoButton.Visibility = Visibility.Visible;
                MuteVideoIcon.Glyph = _videoMuted ? "\uE74F" : "\uE767";
                XboxNavMuteBtn.Visibility = Visibility.Visible;
                XboxNavMuteIcon.Glyph = MuteVideoIcon.Glyph;
            }
            catch (System.Runtime.InteropServices.COMException ex)
            {
                DebugLog.Write($"[Xbox FSE] 视频状态回调失败 0x{ex.HResult:X8}");
            }
        });
    }

    private void StopAmbientVideo()
    {
        _trailerDebounceTimer?.Stop();
        _trailerCts?.Cancel();
        _trailerCts?.Dispose();
        _trailerCts = null;
        _playingVideoGameId = null;
        BackdropVideoHost.Opacity = 0;
        MuteVideoButton.Visibility = Visibility.Collapsed;
        XboxNavMuteBtn.Visibility = Visibility.Collapsed;
        if (_topBarFocusIndex < _topBarButtons.Count
            && (_topBarButtons[_topBarFocusIndex] == MuteVideoButton || _topBarButtons[_topBarFocusIndex] == XboxNavMuteBtn))
            MoveTopBarFocus(1);
        var source = _backdropSource;
        _backdropSource = null;
        if (source is null) return;
        // 打开中的片源可能无法暂停，仍需尝试解除绑定。
        try { _backdropPlayer?.Pause(); }
        catch (Exception ex) { DebugLog.Write($"[Xbox FSE] 视频暂停失败 0x{ex.HResult:X8}"); }
        try
        {
            if (_backdropPlayer is not null) _backdropPlayer.Source = null;
            (source as IDisposable)?.Dispose();
        }
        catch (Exception ex) { DebugLog.Write($"[Xbox FSE] 视频解绑失败 0x{ex.HResult:X8}"); }
    }

    private void DisposeBackdropPlayer()
    {
        StopAmbientVideo();
        var player = _backdropPlayer;
        _backdropPlayer = null;
        if (player is null) return;
        try { player.PlaybackSession.PlaybackStateChanged -= OnBackdropPlaybackChanged; }
        catch (Exception ex) { DebugLog.Write($"[Xbox FSE] 视频回调解绑失败 0x{ex.HResult:X8}"); }
        try { BackdropVideo.SetMediaPlayer(null); }
        catch (Exception ex) { DebugLog.Write($"[Xbox FSE] 视频控件解绑失败 0x{ex.HResult:X8}"); }
        try { player.Dispose(); }
        catch (Exception ex) { DebugLog.Write($"[Xbox FSE] 视频播放器释放失败 0x{ex.HResult:X8}"); }
    }

    // ---- 手柄与键盘统一导航 ----

    internal void HandleGamepad(GamepadButtons buttons)
    {
        if (!IsLoaded) return;
        if (LibraryDialogHost.HasOpenDialog)
        {
            LibraryDialogHost.HandleHostedDialogGamepad(buttons);
            return;
        }

        if (_allGamesOpen)
        {
            HandleAllGamesGamepad(buttons);
            return;
        }

        if (IsCustomDetailActive)
        {
            HandleCustomDetailGamepad(buttons);
            return;
        }

        // 全局主机快捷键：
        // - LB / RB 切换「游戏 / 喜欢」分类
        // - 不拦截 LT / RT，确保用户自己录制的左右呼出组合键（如 LT+RT、掌机键等）原样生效
        if (buttons.HasFlag(GamepadButtons.LeftShoulder) || buttons.HasFlag(GamepadButtons.RightShoulder))
        {
            ToggleGamesFavoritesTab();
            return;
        }
        if (buttons.HasFlag(GamepadButtons.Menu)) { PlayUiSound(UiSoundKind.Confirm); OnSettingsClicked(this, new RoutedEventArgs()); return; }
        if (buttons.HasFlag(GamepadButtons.X)) { PlayUiSound(UiSoundKind.Confirm); _ = OpenAddGameMenuAsync(); return; }
        if (buttons.HasFlag(GamepadButtons.Y)) { ToggleSearchBar(); return; }

        if (buttons.HasFlag(GamepadButtons.B) || buttons.HasFlag(GamepadButtons.View))
        {
            HandleBack(allowExit: !buttons.HasFlag(GamepadButtons.B));
            return;
        }

        switch (_focusZone)
        {
            case FocusZone.TopBar:
                if (buttons.HasFlag(GamepadButtons.DPadLeft) || buttons.HasFlag(GamepadButtons.DPadRight))
                {
                    PlayUiSound(UiSoundKind.Move);
                    MoveTopBarFocus(buttons.HasFlag(GamepadButtons.DPadLeft) ? -1 : 1);
                }
                else if (buttons.HasFlag(GamepadButtons.DPadDown))
                {
                    PlayUiSound(UiSoundKind.Move);
                    _focusZone = FocusZone.GameRow;
                    UpdateFocusVisuals();
                }
                else if (buttons.HasFlag(GamepadButtons.A))
                {
                    ActivateTopBarButton(_topBarButtons[_topBarFocusIndex]);
                }
                break;

            case FocusZone.GameRow:
                if (buttons.HasFlag(GamepadButtons.DPadLeft))
                {
                    if (_stripButtons.Count > 0)
                        SelectStripIndex((_selectedStripIndex - 1 + _stripButtons.Count) % _stripButtons.Count, scrollIntoView: true);
                }
                else if (buttons.HasFlag(GamepadButtons.DPadRight))
                {
                    if (_stripButtons.Count > 0)
                        SelectStripIndex((_selectedStripIndex + 1) % _stripButtons.Count, scrollIntoView: true);
                }
                else if (buttons.HasFlag(GamepadButtons.DPadUp))
                {
                    PlayUiSound(UiSoundKind.Move);
                    _focusZone = FocusZone.TopBar;
                    _topBarFocusIndex = IsXboxTheme || IsSwitchTheme
                        ? (_topTab == TopTab.Games ? 1 : 2)
                        : (_topTab == TopTab.Games ? 0 : 1);
                    UpdateFocusVisuals();
                }
                else if (buttons.HasFlag(GamepadButtons.DPadDown))
                {
                    if (SelectedGame is not null)
                    {
                        PlayUiSound(UiSoundKind.Move);
                        _focusZone = FocusZone.DetailActions;
                        _detailActionFocusIndex = 0;
                        if (!UsesCustomHomeStage)
                            SetDetailExpanded(true, animate: true);
                        else
                            RebuildDetailActionButtonsList();
                        UpdateFocusVisuals();
                    }
                    else if (IsSwitchTheme && _visibleGames.Count > 0)
                    {
                        PlayUiSound(UiSoundKind.Move);
                        _focusZone = FocusZone.DetailActions;
                        _detailActionFocusIndex = 0;
                        RebuildDetailActionButtonsList();
                        UpdateFocusVisuals();
                    }
                    else if (SelectedStripSlot?.Kind == StripTileKind.AllGames)
                    {
                        PlayUiSound(UiSoundKind.Move);
                        _focusZone = FocusZone.AllGamesPreviewActions;
                        _allGamesPreviewActionIndex = 0;
                        UpdateFocusVisuals();
                    }
                }
                else if (buttons.HasFlag(GamepadButtons.A))
                {
                    if (SelectedGame is not null)
                        _ = LaunchSelectedGameAsync();
                    else if (SelectedStripSlot?.Kind == StripTileKind.AllGames)
                        OpenAllGamesOverlay();
                    else
                    {
                        PlayUiSound(UiSoundKind.Confirm);
                        _ = OpenAddGameMenuAsync();
                    }
                }
                break;

            case FocusZone.AllGamesPreviewActions:
                if (buttons.HasFlag(GamepadButtons.DPadUp))
                {
                    PlayUiSound(UiSoundKind.Move);
                    _focusZone = FocusZone.GameRow;
                    UpdateFocusVisuals();
                }
                else if ((buttons.HasFlag(GamepadButtons.DPadLeft) || buttons.HasFlag(GamepadButtons.DPadRight)) && _allGamesPreviewButtons.Count > 1)
                {
                    PlayUiSound(UiSoundKind.Move);
                    _allGamesPreviewActionIndex = (_allGamesPreviewActionIndex + 1) % _allGamesPreviewButtons.Count;
                    UpdateFocusVisuals();
                }
                else if (buttons.HasFlag(GamepadButtons.A))
                {
                    if (_allGamesPreviewActionIndex == 0)
                    {
                        OpenAllGamesOverlay();
                    }
                    else
                    {
                        PlayUiSound(UiSoundKind.Confirm);
                        _ = OpenAddGameMenuAsync();
                    }
                }
                break;

            case FocusZone.DetailActions:
                if (buttons.HasFlag(GamepadButtons.DPadUp))
                {
                    if (_libraryDetailGame is not null)
                    {
                        PlayUiSound(UiSoundKind.Back);
                        ReturnFromLibraryDetailToAllGames();
                    }
                    else
                    {
                        PlayUiSound(UiSoundKind.Move);
                        _focusZone = FocusZone.GameRow;
                        SetDetailExpanded(false, animate: true);
                        UpdateFocusVisuals();
                    }
                }
                else if (buttons.HasFlag(GamepadButtons.DPadDown))
                {
                    if (UsesCustomHomeStage && !_detailExpanded && SelectedGame is not null)
                    {
                        PlayUiSound(UiSoundKind.Move);
                        _focusZone = FocusZone.DetailRow1;
                        _row1FocusIndex = 0;
                        SetDetailExpanded(true, animate: true);
                        UpdateFocusVisuals();
                    }
                    else if (_row1Cards.Count > 0)
                    {
                        PlayUiSound(UiSoundKind.Move);
                        _focusZone = FocusZone.DetailRow1;
                        _row1FocusIndex = Math.Clamp(_row1FocusIndex, 0, _row1Cards.Count - 1);
                        UpdateFocusVisuals();
                    }
                }
                else if (buttons.HasFlag(GamepadButtons.DPadLeft) && _detailActionButtons.Count > 0)
                {
                    PlayUiSound(UiSoundKind.Move);
                    _detailActionFocusIndex = (_detailActionFocusIndex - 1 + _detailActionButtons.Count) % _detailActionButtons.Count;
                    UpdateFocusVisuals();
                }
                else if (buttons.HasFlag(GamepadButtons.DPadRight) && _detailActionButtons.Count > 0)
                {
                    PlayUiSound(UiSoundKind.Move);
                    _detailActionFocusIndex = (_detailActionFocusIndex + 1) % _detailActionButtons.Count;
                    UpdateFocusVisuals();
                }
                else if (buttons.HasFlag(GamepadButtons.A))
                {
                    ActivateDetailAction(_detailActionButtons[_detailActionFocusIndex]);
                }
                break;

            case FocusZone.DetailRow1:
                if (buttons.HasFlag(GamepadButtons.DPadUp))
                {
                    _focusZone = FocusZone.DetailActions;
                    ScrollDetailSectionVertically(0);
                    if (UsesCustomHomeStage && _libraryDetailGame is null)
                        SetDetailExpanded(false, animate: true);
                    UpdateFocusVisuals();
                    PlayUiSound(UiSoundKind.Move);
                }
                else if (buttons.HasFlag(GamepadButtons.DPadDown))
                {
                    if (_row2NewsCards.Count > 0)
                    {
                        _focusZone = FocusZone.DetailRow2News;
                        _row2FocusIndex = Math.Clamp(_row2FocusIndex, 0, _row2NewsCards.Count - 1);
                        UpdateFocusVisuals();
                        PlayUiSound(UiSoundKind.Move);
                    }
                }
                else if ((buttons.HasFlag(GamepadButtons.DPadLeft) || buttons.HasFlag(GamepadButtons.DPadRight)) && _row1Cards.Count > 1)
                {
                    _row1FocusIndex = (_row1FocusIndex + 1) % _row1Cards.Count;
                    UpdateFocusVisuals();
                    PlayUiSound(UiSoundKind.Move);
                }
                else if (buttons.HasFlag(GamepadButtons.A) && _row1FocusIndex >= 0 && _row1FocusIndex < _row1Cards.Count)
                {
                    PlayUiSound(UiSoundKind.Confirm);
                    _row1Cards[_row1FocusIndex].Activate();
                }
                break;

            case FocusZone.DetailRow2News:
                if (buttons.HasFlag(GamepadButtons.DPadUp))
                {
                    _focusZone = FocusZone.DetailRow1;
                    UpdateFocusVisuals();
                    PlayUiSound(UiSoundKind.Move);
                }
                else if (buttons.HasFlag(GamepadButtons.DPadDown))
                {
                    if (_row3MediaCards.Count > 0)
                    {
                        _focusZone = FocusZone.DetailRow3Media;
                        _row3FocusIndex = Math.Clamp(_row3FocusIndex, 0, _row3MediaCards.Count - 1);
                        UpdateFocusVisuals();
                        PlayUiSound(UiSoundKind.Move);
                    }
                }
                else if (buttons.HasFlag(GamepadButtons.DPadLeft) && _row2NewsCards.Count > 0)
                {
                    _row2FocusIndex = (_row2FocusIndex - 1 + _row2NewsCards.Count) % _row2NewsCards.Count;
                    UpdateFocusVisuals();
                    PlayUiSound(UiSoundKind.Move);
                }
                else if (buttons.HasFlag(GamepadButtons.DPadRight) && _row2NewsCards.Count > 0)
                {
                    _row2FocusIndex = (_row2FocusIndex + 1) % _row2NewsCards.Count;
                    UpdateFocusVisuals();
                    PlayUiSound(UiSoundKind.Move);
                }
                else if (buttons.HasFlag(GamepadButtons.A) && _row2FocusIndex >= 0 && _row2FocusIndex < _row2NewsCards.Count)
                {
                    PlayUiSound(UiSoundKind.Confirm);
                    _row2NewsCards[_row2FocusIndex].Activate();
                }
                break;

            case FocusZone.DetailRow3Media:
                if (buttons.HasFlag(GamepadButtons.DPadUp))
                {
                    _focusZone = FocusZone.DetailRow2News;
                    UpdateFocusVisuals();
                    PlayUiSound(UiSoundKind.Move);
                }
                else if (buttons.HasFlag(GamepadButtons.DPadLeft) && _row3MediaCards.Count > 0)
                {
                    _row3FocusIndex = (_row3FocusIndex - 1 + _row3MediaCards.Count) % _row3MediaCards.Count;
                    UpdateFocusVisuals();
                    PlayUiSound(UiSoundKind.Move);
                }
                else if (buttons.HasFlag(GamepadButtons.DPadRight) && _row3MediaCards.Count > 0)
                {
                    _row3FocusIndex = (_row3FocusIndex + 1) % _row3MediaCards.Count;
                    UpdateFocusVisuals();
                    PlayUiSound(UiSoundKind.Move);
                }
                else if (buttons.HasFlag(GamepadButtons.A) && _row3FocusIndex >= 0 && _row3FocusIndex < _row3MediaCards.Count)
                {
                    PlayUiSound(UiSoundKind.Confirm);
                    _row3MediaCards[_row3FocusIndex].Activate();
                }
                break;
        }
    }

    private void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (HasOpenDialog) return;
        if (AllGamesSearchHost.Visibility == Visibility.Visible && AllGamesSearchBox.FocusState != FocusState.Unfocused)
        {
            if (e.Key == VirtualKey.Escape)
            {
                CloseAllGamesSearchBar();
                e.Handled = true;
            }
            return;
        }
        if (SearchBoxHost.Visibility == Visibility.Visible && SearchBox.FocusState != FocusState.Unfocused)
        {
            if (e.Key == VirtualKey.Escape)
            {
                CloseSearchBar();
                e.Handled = true;
            }
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Left: HandleGamepad(GamepadButtons.DPadLeft); e.Handled = true; break;
            case VirtualKey.Right: HandleGamepad(GamepadButtons.DPadRight); e.Handled = true; break;
            case VirtualKey.Up: HandleGamepad(GamepadButtons.DPadUp); e.Handled = true; break;
            case VirtualKey.Down: HandleGamepad(GamepadButtons.DPadDown); e.Handled = true; break;
            case VirtualKey.Enter:
            case VirtualKey.Space:
                HandleGamepad(GamepadButtons.A);
                e.Handled = true;
                break;
            case VirtualKey.Escape:
            case VirtualKey.Back:
                if (_allGamesOpen)
                    HandleGamepad(GamepadButtons.B);
                else
                    HandleBack(allowExit: e.Key == VirtualKey.Escape);
                e.Handled = true;
                break;
            case VirtualKey.F:
                if (_allGamesOpen) ToggleAllGamesSearchBar();
                else ToggleSearchBar();
                e.Handled = true;
                break;
        }
    }

    private void HandleBack(bool allowExit)
    {
        if (_libraryDetailGame is not null)
        {
            if (_focusZone is FocusZone.DetailRow1 or FocusZone.DetailRow2News or FocusZone.DetailRow3Media)
            {
                _focusZone = FocusZone.DetailActions;
                ScrollDetailSectionVertically(0);
                UpdateFocusVisuals();
                PlayUiSound(UiSoundKind.Back);
                return;
            }
            PlayUiSound(UiSoundKind.Back);
            ReturnFromLibraryDetailToAllGames();
            return;
        }
        if (SearchBoxHost.Visibility == Visibility.Visible)
        {
            PlayUiSound(UiSoundKind.Back);
            CloseSearchBar();
            return;
        }
        if (_focusZone != FocusZone.GameRow || _detailExpanded)
        {
            _focusZone = FocusZone.GameRow;
            SetDetailExpanded(false, animate: true);
            UpdateFocusVisuals();
            PlayUiSound(UiSoundKind.Back);
            return;
        }
        // B 在主页停留，只有 View / Esc 可从这里退出大屏幕模式。
        if (!allowExit) return;
        PlayUiSound(UiSoundKind.Back);
        if (HostHide is not null) HostHide();
        else App.Main?.ExitXboxBigScreenMode(showClassic: false, exitSystemFse: true);
    }

    private void ToggleGamesFavoritesTab()
    {
        _libraryDetailGame = null;
        _topTab = _topTab == TopTab.Games ? TopTab.Favorites : TopTab.Games;
        _selectedStripIndex = 0;
        _focusZone = FocusZone.GameRow;
        SetDetailExpanded(false, animate: true);
        RebuildTopTabsVisual();
        RebuildVisibleListAndStrip(preserveSelection: false);
        UpdateFocusVisuals();
        PlayUiSound(UiSoundKind.Select);
    }

    private void UpdateFocusVisuals()
    {
        if (IsCustomDetailActive)
        {
            UpdateCustomDetailFocusVisuals(scrollIntoView: false);
            return;
        }
        UpdateTopBarFocus();

        for (var i = 0; i < _stripSlots.Count; i++)
        {
            UpdateStripSlotRing(_stripSlots[i], selected: i == _selectedStripIndex);
        }

        Button? focusedSwitchDockBtn = null;
        for (var i = 0; i < _detailActionButtons.Count; i++)
        {
            var btn = _detailActionButtons[i];
            var focused = _focusZone == FocusZone.DetailActions && i == _detailActionFocusIndex;
            var isPrimary = ReferenceEquals(btn, PlayPrimaryButton);
            var isSwitchDock = IsSwitchTheme && !_detailExpanded && _libraryDetailGame is null;

            if (isSwitchDock)
            {
                if (focused) focusedSwitchDockBtn = btn;
                var isPlay = ReferenceEquals(btn, SwitchDockPlayBtn);
                var targetBorder = focused ? ThemeFocusRingBrush : ClearBrush;
                if (!ReferenceEquals(btn.BorderBrush, targetBorder))
                    btn.BorderBrush = targetBorder;
                var targetThickness = focused ? 3.0 : 0.0;
                if (Math.Abs(btn.BorderThickness.Left - targetThickness) > 0.05)
                    btn.BorderThickness = new Thickness(targetThickness);
                if (!isPlay)
                {
                    var targetBg = focused
                        ? (IsSwitchLightSurfaceActive ? SwitchDockFocusedWhiteBg : SwitchDockFocusedDarkBg)
                        : ClearBrush;
                    if (!ReferenceEquals(btn.Background, targetBg))
                        btn.Background = targetBg;
                }
                var targetZ = focused ? 10 : 1;
                if (Canvas.GetZIndex(btn) != targetZ) Canvas.SetZIndex(btn, targetZ);
                AnimateTileTransform(btn, focused ? 1.10 : 1.0, focused ? -2.0 : 0.0, 1.0, animate: true);
            }
            else if (IsXboxTheme && !_detailExpanded && _libraryDetailGame is null)
            {
                var idleBorder = ReferenceEquals(btn, XboxBentoStopBtn)
                    ? CloudFailedBorderBrush
                    : XboxBentoIdleBorderBrush;
                var targetBorder = focused ? ThemeFocusRingBrush : idleBorder;
                if (!ReferenceEquals(btn.BorderBrush, targetBorder))
                    btn.BorderBrush = targetBorder;
                var targetThickness = focused ? 3.0 : 1.0;
                if (Math.Abs(btn.BorderThickness.Left - targetThickness) > 0.05)
                    btn.BorderThickness = new Thickness(targetThickness);
                var targetZ = focused ? 10 : 1;
                if (Canvas.GetZIndex(btn) != targetZ) Canvas.SetZIndex(btn, targetZ);
                AnimateTileTransform(btn, focused ? 1.03 : 1.0, focused ? -4.0 : 0.0, 1.0, animate: true);
            }
            else
            {
                var idleBorder = isPrimary
                    ? ClearBrush
                    : (ReferenceEquals(btn, CloudSaveStatusButton) ? _cloudIdleBorderBrush : ThemeSecondaryIdleBorderBrush);
                var targetBorder = focused
                    ? (isPrimary ? (IsXboxTheme || IsSwitchTheme ? PureWhiteBrush : GetThemeAccentBrush()) : ThemeFocusRingBrush)
                    : idleBorder;
                if (!ReferenceEquals(btn.BorderBrush, targetBorder))
                    btn.BorderBrush = targetBorder;
                var targetThickness = focused ? 2.5 : (isPrimary ? 0.0 : 1.0);
                if (Math.Abs(btn.BorderThickness.Left - targetThickness) > 0.05)
                    btn.BorderThickness = new Thickness(targetThickness);
            }
        }
        if (IsSwitchTheme && IsCollapsedCustomHome)
            UpdateSwitchDockActiveLabel(focusedSwitchDockBtn);

        UpdateAllGamesPreviewActionVisuals();

        var inDetailRow = _focusZone is FocusZone.DetailRow1 or FocusZone.DetailRow2News or FocusZone.DetailRow3Media;
        if (!IsCollapsedCustomHome && _pendingDetailGame is null)
            UpdateDetailRowsFocusVisuals(scrollIntoView: inDetailRow);

        var focusedAction = _focusZone == FocusZone.DetailActions
            && _detailActionFocusIndex >= 0
            && _detailActionFocusIndex < _detailActionButtons.Count
            ? _detailActionButtons[_detailActionFocusIndex]
            : null;
        var confirm = _focusZone switch
        {
            FocusZone.GameRow => SelectedStripSlot?.Kind switch
            {
                StripTileKind.AllGames => "查看全部游戏",
                StripTileKind.AddGame => "添加游戏",
                _ => SelectedGame is null ? "添加游戏" : (_currentGameRunning ? "继续游戏" : "开始游玩")
            },
            FocusZone.DetailActions when ReferenceEquals(focusedAction, PlayPrimaryButton)
                || ReferenceEquals(focusedAction, XboxBentoPlayBtn)
                || ReferenceEquals(focusedAction, SwitchDockPlayBtn) => _currentGameRunning ? "继续游戏" : "开始游玩",
            FocusZone.DetailActions when ReferenceEquals(focusedAction, StopGameButton)
                || ReferenceEquals(focusedAction, XboxBentoStopBtn)
                || ReferenceEquals(focusedAction, SwitchDockStopBtn) => "关闭游戏",
            FocusZone.DetailActions when ReferenceEquals(focusedAction, ModActionButton)
                || ReferenceEquals(focusedAction, SwitchDockModBtn) => "打开 MOD 专区",
            FocusZone.DetailActions when ReferenceEquals(focusedAction, XboxBentoAchievementBtn)
                || ReferenceEquals(focusedAction, SwitchDockDetailsBtn) => "查看详情",
            FocusZone.DetailActions when ReferenceEquals(focusedAction, XboxBentoBrowseBtn)
                || ReferenceEquals(focusedAction, SwitchDockAllGamesBtn) => "浏览全部游戏",
            FocusZone.DetailActions when ReferenceEquals(focusedAction, XboxBentoSettingsBtn)
                || ReferenceEquals(focusedAction, SwitchDockManageBtn) => "管理游戏",
            FocusZone.DetailActions when ReferenceEquals(focusedAction, SwitchDockSearchBtn) => "搜索游戏",
            FocusZone.DetailActions when ReferenceEquals(focusedAction, SwitchDockSettingsBtn) => "系统设置",
            FocusZone.AllGamesPreviewActions => _allGamesPreviewActionIndex == 0 ? "查看全部游戏" : "添加游戏",
            FocusZone.DetailRow1 or FocusZone.DetailRow2News or FocusZone.DetailRow3Media => "打开查看",
            _ => "确认"
        };
        if (HintConfirmLabel.Text != confirm)
            HintConfirmLabel.Text = confirm;
    }

    private void MoveTopBarFocus(int direction)
    {
        if (_topBarButtons.Count == 0) return;
        // 仅声音按钮随视频播放状态出现或隐藏。
        for (var step = 0; step < _topBarButtons.Count; step++)
        {
            _topBarFocusIndex = (_topBarFocusIndex + direction + _topBarButtons.Count) % _topBarButtons.Count;
            if (_topBarButtons[_topBarFocusIndex].Visibility == Visibility.Visible)
                break;
        }
        UpdateTopBarFocus();
    }

    private void UpdateTopBarFocus()
    {
        for (var i = 0; i < _topBarButtons.Count; i++)
        {
            var btn = _topBarButtons[i];
            var focused = _focusZone == FocusZone.TopBar && i == _topBarFocusIndex;
            var isActiveXboxTab = (btn == XboxNavGamesBtn && _topTab == TopTab.Games)
                || (btn == XboxNavFavoritesBtn && _topTab == TopTab.Favorites);
            var isActiveSwitchTab = (btn == SwitchNavGamesBtn && _topTab == TopTab.Games)
                || (btn == SwitchNavFavoritesBtn && _topTab == TopTab.Favorites);

            var borderBrush = focused ? ThemeFocusRingBrush : ClearBrush;
            if (!ReferenceEquals(btn.BorderBrush, borderBrush))
                btn.BorderBrush = borderBrush;
            if (Math.Abs(btn.BorderThickness.Left - 2.0) > 0.05)
                btn.BorderThickness = new Thickness(2.0);

            Brush bg;
            if (focused) bg = ThemeTopBarFocusFill;
            else if (isActiveXboxTab) bg = XboxActiveTabBg;
            else if (isActiveSwitchTab) bg = IsSwitchLightSurfaceActive ? SwitchLightActiveTabBg : SwitchDarkActiveTabBg;
            else bg = ClearBrush;

            if (!ReferenceEquals(btn.Background, bg))
                btn.Background = bg;
        }
    }

    private void ActivateTopBarButton(Button btn)
    {
        if (btn == SwitchDayNightButton)
            OnSwitchDayNightClicked(btn, new RoutedEventArgs());
        else if (btn == GamesTabButton || btn == FavoritesTabButton
            || btn == XboxNavGamesBtn || btn == XboxNavFavoritesBtn
            || btn == SwitchNavGamesBtn || btn == SwitchNavFavoritesBtn)
            OnTopTabClicked(btn, new RoutedEventArgs());
        else if (btn == XboxNavAllGamesBtn) OpenAllGamesOverlay();
        else if (btn == MuteVideoButton || btn == XboxNavMuteBtn) { PlayUiSound(UiSoundKind.Select); OnToggleMuteClicked(btn, new RoutedEventArgs()); }
        else if (btn == BackgroundModeButton || btn == XboxNavBgModeBtn) { PlayUiSound(UiSoundKind.Select); OnBackgroundModeClicked(btn, new RoutedEventArgs()); }
        else if (btn == SearchIconButton || btn == XboxNavSearchBtn) OnSearchIconClicked(btn, new RoutedEventArgs());
        else if (btn == SettingsIconButton || btn == XboxNavSettingsBtn) { PlayUiSound(UiSoundKind.Confirm); OnSettingsClicked(btn, new RoutedEventArgs()); }
    }

    private void ActivateDetailAction(Button btn)
    {
        if (ReferenceEquals(btn, PlayPrimaryButton) || ReferenceEquals(btn, XboxBentoPlayBtn) || ReferenceEquals(btn, SwitchDockPlayBtn))
            _ = LaunchSelectedGameAsync();
        else if (ReferenceEquals(btn, StopGameButton) || ReferenceEquals(btn, XboxBentoStopBtn) || ReferenceEquals(btn, SwitchDockStopBtn))
        { PlayUiSound(UiSoundKind.Back); _ = StopSelectedGameAsync(); }
        else if (ReferenceEquals(btn, FavoriteActionButton) || ReferenceEquals(btn, SwitchDockFavoriteBtn))
            OnToggleFavoriteClicked(this, new RoutedEventArgs());
        else if (ReferenceEquals(btn, XboxBentoAchievementBtn) || ReferenceEquals(btn, SwitchDockDetailsBtn))
            OnXboxExpandDetailsClicked(btn, new RoutedEventArgs());
        else if (ReferenceEquals(btn, XboxBentoBrowseBtn) || ReferenceEquals(btn, SwitchDockAllGamesBtn))
            OpenAllGamesOverlay();
        else if (ReferenceEquals(btn, ModActionButton) || ReferenceEquals(btn, SwitchDockModBtn))
        { PlayUiSound(UiSoundKind.Confirm); OnModActionClicked(this, new RoutedEventArgs()); }
        else if (ReferenceEquals(btn, GameSettingsActionButton) || ReferenceEquals(btn, XboxBentoSettingsBtn) || ReferenceEquals(btn, SwitchDockManageBtn))
        { PlayUiSound(UiSoundKind.Confirm); OnGameSettingsActionClicked(this, new RoutedEventArgs()); }
        else if (ReferenceEquals(btn, CloudSaveStatusButton))
        { PlayUiSound(UiSoundKind.Confirm); OnCloudSaveStatusClicked(this, new RoutedEventArgs()); }
        else if (ReferenceEquals(btn, SwitchDockSearchBtn))
            OnSearchIconClicked(btn, new RoutedEventArgs());
        else if (ReferenceEquals(btn, SwitchDockSettingsBtn))
        { PlayUiSound(UiSoundKind.Confirm); OnSettingsClicked(this, new RoutedEventArgs()); }
    }

    // ---- 顶栏与基础操作事件 ----

    private void OnTopTabClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        _libraryDetailGame = null;
        _topTab = tag == "Favorites" ? TopTab.Favorites : TopTab.Games;
        _selectedStripIndex = 0;
        _focusZone = FocusZone.GameRow;
        SetDetailExpanded(false, animate: true);
        RebuildTopTabsVisual();
        RebuildVisibleListAndStrip(preserveSelection: false);
        UpdateFocusVisuals();
        PlayUiSound(UiSoundKind.Select);
    }

    private void OnSearchIconClicked(object sender, RoutedEventArgs e) => ToggleSearchBar();

    private void ToggleSearchBar()
    {
        if (_libraryDetailGame is not null)
        {
            if (_focusZone is FocusZone.DetailRow1 or FocusZone.DetailRow2News or FocusZone.DetailRow3Media)
            {
                _focusZone = FocusZone.DetailActions;
                ScrollDetailSectionVertically(0);
                UpdateFocusVisuals();
                PlayUiSound(UiSoundKind.Back);
                return;
            }
            PlayUiSound(UiSoundKind.Back);
            ReturnFromLibraryDetailToAllGames();
            return;
        }
        if (SearchBoxHost.Visibility == Visibility.Visible)
        {
            PlayUiSound(UiSoundKind.Back);
            CloseSearchBar();
        }
        else
        {
            PlayUiSound(UiSoundKind.Select);
            SearchBoxHost.Visibility = Visibility.Visible;
            SyncThemeTopBarVisibility();
            SearchBox.Focus(FocusState.Programmatic);
        }
    }

    private void CloseSearchBar()
    {
        SearchBox.Text = "";
        SearchBoxHost.Visibility = Visibility.Collapsed;
        SyncThemeTopBarVisibility();
        RebuildVisibleListAndStrip(preserveSelection: true);
        Focus(FocusState.Programmatic);
    }

    private void OnClearSearchClicked(object sender, RoutedEventArgs e) => CloseSearchBar();

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e) =>
        RebuildVisibleListAndStrip(preserveSelection: false);

    private void ApplyBackgroundMode(bool useVideo)
    {
        _useVideoBackground = useVideo;
        var glyph = useVideo ? "\uE714" : "\uE8B9";
        BackgroundModeIcon.Glyph = glyph;
        XboxNavBgModeIcon.Glyph = glyph;
        var label = useVideo ? "当前为视频背景，切换到图片" : "当前为图片背景，切换到视频";
        AutomationProperties.SetName(BackgroundModeButton, label);
        ToolTipService.SetToolTip(BackgroundModeButton, label);
        AutomationProperties.SetName(XboxNavBgModeBtn, label);
        ToolTipService.SetToolTip(XboxNavBgModeBtn, label);
        if (!useVideo)
        {
            _resumePoint = null;
            DisposeBackdropPlayer();
        }
    }

    private void OnBackgroundModeClicked(object sender, RoutedEventArgs e)
    {
        ApplyBackgroundMode(!_useVideoBackground);
        if (CanPlayTrailer && SelectedGame is { } game)
            _ = LoadAmbientTrailerAsync(game);
        if (!XboxBackgroundPreference.Save(_useVideoBackground))
        {
            ShowToast("背景已切换，未能保存偏好", isWarning: true);
            return;
        }
        ShowToast(_useVideoBackground ? "视频背景 · 无视频时显示图片" : "图片背景");
    }

    private void OnToggleMuteClicked(object sender, RoutedEventArgs e)
    {
        _videoMuted = !_videoMuted;
        if (_backdropPlayer is not null) _backdropPlayer.IsMuted = !_pageActive || _videoMuted;
        var glyph = _videoMuted ? "\uE74F" : "\uE767";
        MuteVideoIcon.Glyph = glyph;
        XboxNavMuteIcon.Glyph = glyph;
    }

    private void OnSettingsClicked(object sender, RoutedEventArgs e)
    {
        if (HostOpenSettings is not null) HostOpenSettings();
        else App.Main?.OpenSettingsFromXboxBigScreen();
    }

    private void OnToggleFavoriteClicked(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { } game) return;
        var nextFav = !game.Favorite;
        try
        {
            GameLibraryStore.Update(game.Id, cur => cur with { Favorite = nextFav });
            ReloadAllData();
            ShowToast(nextFav ? $"已将「{game.DisplayName}」加入喜欢" : $"已取消喜欢「{game.DisplayName}」");
            PlayUiSound(UiSoundKind.Select);
        }
        catch (Exception ex) { ShowToast("更新收藏失败：" + ex.Message, isWarning: true); }
    }

    private void OnModActionClicked(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { } game) return;
        if (!GameLibraryCardCatalog.IsCardInPack(SettingsService.Current.GameLibraryCardPack, GameLibraryCardIds.Mod))
        {
            ApplyCachedRunningState();
            UpdateFocusVisuals();
            return;
        }
        if (_runningGameIds.Contains(game.Id) || ForegroundWatcherService.AutomaticPause?.GameId == game.Id)
        {
            ShowToast("游戏运行中，关闭游戏后再进入 MOD 专区。", isWarning: true);
            return;
        }
        App.Main?.OpenGameModZoneFromBigScreen(game.Id);
    }

    private void OnGameSettingsActionClicked(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { } game) return;
        _ = OpenGameDetailSettingsAsync(game);
    }

    private void OnSaveSyncStateChanged(Guid gameId)
    {
        _uiQueue.TryEnqueue(() =>
        {
            if (!IsLoaded || SelectedGame is not { } game || game.Id != gameId) return;
            UpdateCloudSaveStatusIndicator(game);
            RebuildDetailActionButtonsList();
            UpdateFocusVisuals();
        });
    }

    private void OnSettingsChangedForCloudSave()
    {
        _uiQueue.TryEnqueue(() =>
        {
            if (!IsLoaded) return;
            var configuredTheme = SettingsService.Current.BigScreenTheme;
            if (_bigScreenTheme != configuredTheme)
                ApplyBigScreenTheme(configuredTheme, rebuildContent: true);
            ApplyCachedRunningState();
            if (!IsSwitchTheme || !IsCollapsedCustomHome)
                UpdateCloudSaveStatusIndicator(SelectedGame);
            RebuildDetailActionButtonsList();
            UpdateFocusVisuals();
        });
    }

    private bool IsOnlineGameForCloudSaveFast(GameLibraryEntry game, out bool needsBackgroundProbe)
    {
        needsBackgroundProbe = false;
        if (GameLibrarySessions.IsObservedOnline(game.Id))
            return true;
        return OnlineGameDetector.DetectForCardPackFast(
            0,
            game.GameExecutable ?? game.Executable ?? game.Target,
            game.DisplayName,
            game.MatchName,
            game.InstallDirectory,
            game.Metadata?.Genre,
            out needsBackgroundProbe).IsOnline;
    }

    private void UpdateCloudSaveStatusIndicator(GameLibraryEntry? game)
    {
        if (CloudSaveStatusButton is null) return;
        if (game is null || !SettingsService.Current.GameLibraryAutoBackup)
        {
            CloudSaveStatusButton.Visibility = Visibility.Collapsed;
            _cloudIdleBorderBrush = SecondaryPillIdleBorder;
            StopCloudPulseAnimation();
            SyncXboxBentoCloudButton();
            if (IsCustomDetailActive && game is not null) UpdateCustomDetailHeader(game);
            return;
        }

        if (IsOnlineGameForCloudSaveFast(game, out var needsBackgroundProbe))
        {
            CloudSaveStatusButton.Visibility = Visibility.Collapsed;
            _cloudIdleBorderBrush = SecondaryPillIdleBorder;
            StopCloudPulseAnimation();
            SyncXboxBentoCloudButton();
            if (IsCustomDetailActive) UpdateCustomDetailHeader(game);
            return;
        }

        if (needsBackgroundProbe)
        {
            var probeGame = game;
            _ = Task.Run(() =>
            {
                var detected = OnlineGameDetector.DetectForCardPack(
                    0,
                    probeGame.GameExecutable ?? probeGame.Executable ?? probeGame.Target,
                    probeGame.DisplayName,
                    probeGame.MatchName,
                    probeGame.InstallDirectory,
                    probeGame.Metadata?.Genre);
                if (!detected.IsOnline) return;
                _uiQueue.TryEnqueue(() =>
                {
                    if (!IsLoaded || SelectedGame?.Id != probeGame.Id) return;
                    UpdateCloudSaveStatusIndicator(probeGame);
                    RebuildDetailActionButtonsList();
                    UpdateFocusVisuals();
                });
            });
        }

        CloudSaveStatusButton.Visibility = Visibility.Visible;
        var info = GameSaveSyncTracker.GetState(game);
        if (info.State == GameSaveSyncState.Idle)
            GameSaveSyncTracker.EnqueueProbeIfIdle(game);

        CloudSaveMainIcon.Glyph = info.IsCloud ? "\uE753" : "\uE74E";
        var targetLabel = info.IsCloud ? $"云存档（{info.ProviderName ?? CloudBackupProvider.DisplayName}）" : "本地自动存档";
        var timeSuffix = info.UpdatedAtUtc is { } utc ? $" · {FormatCloudSyncTime(utc)}" : "";

        string tooltip;
        switch (info.State)
        {
            case GameSaveSyncState.Pending:
            case GameSaveSyncState.Uploading:
                CloudSaveMainIcon.Foreground = CloudUploadingBrush;
                CloudSaveBadgeHost.Visibility = Visibility.Visible;
                CloudSaveBadgeIcon.Glyph = "\uE74A";
                CloudSaveBadgeIcon.Foreground = CloudUploadingBrush;
                _cloudIdleBorderBrush = CloudUploadingBorderBrush;
                tooltip = $"{targetLabel} · {info.Detail ?? (info.IsCloud ? "上传中…" : "备份中…")}";
                StartCloudPulseAnimation();
                break;

            case GameSaveSyncState.Synced:
                StopCloudPulseAnimation();
                CloudSaveMainIcon.Foreground = PureWhiteBrush;
                CloudSaveBadgeHost.Visibility = Visibility.Visible;
                CloudSaveBadgeIcon.Glyph = "\uE73E";
                CloudSaveBadgeIcon.Foreground = RunningGreenBrush;
                _cloudIdleBorderBrush = SecondaryPillIdleBorder;
                tooltip = $"{targetLabel} · {(info.IsCloud ? "已上传" : "已备份")}{timeSuffix}";
                break;

            case GameSaveSyncState.Failed:
                StopCloudPulseAnimation();
                CloudSaveMainIcon.Foreground = CloudFailedBrush;
                CloudSaveBadgeHost.Visibility = Visibility.Visible;
                CloudSaveBadgeIcon.Glyph = "\uE711";
                CloudSaveBadgeIcon.Foreground = CloudFailedBrush;
                _cloudIdleBorderBrush = CloudFailedBorderBrush;
                tooltip = $"{targetLabel} · {(info.IsCloud ? "上传失败" : "备份失败")}：{info.Detail ?? "请重试"}（按 A 或点击重试）";
                break;

            case GameSaveSyncState.NotSignedIn:
                StopCloudPulseAnimation();
                CloudSaveMainIcon.Foreground = CloudWarnBrush;
                CloudSaveBadgeHost.Visibility = Visibility.Visible;
                CloudSaveBadgeIcon.Glyph = "\uE7BA";
                CloudSaveBadgeIcon.Foreground = CloudWarnBrush;
                _cloudIdleBorderBrush = SecondaryPillIdleBorder;
                tooltip = $"{targetLabel} · 网盘未登录，请在卡包「存档」中扫码登录";
                break;

            default:
                StopCloudPulseAnimation();
                CloudSaveMainIcon.Foreground = CloudIdleBrush;
                CloudSaveBadgeHost.Visibility = Visibility.Collapsed;
                _cloudIdleBorderBrush = SecondaryPillIdleBorder;
                tooltip = $"{targetLabel} · 自动存档已开启，尚未{(info.IsCloud ? "上传" : "备份")}（按 A 或点击立即备份）";
                break;
        }

        AutomationProperties.SetName(CloudSaveStatusButton, tooltip);
        ToolTipService.SetToolTip(CloudSaveStatusButton, tooltip);
        SyncXboxBentoCloudButton();
        if (IsCustomDetailActive && game is not null)
            UpdateCustomDetailHeader(game);
    }

    private void StartCloudPulseAnimation()
    {
        if (!_pageActive || CloudSaveMainIcon is null) return;
        if (_cloudPulseStoryboard is not null) return;
        var pulse = new DoubleAnimation
        {
            From = 1.0,
            To = 0.42,
            Duration = new Duration(TimeSpan.FromMilliseconds(750)),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(pulse, CloudSaveMainIcon);
        Storyboard.SetTargetProperty(pulse, "Opacity");
        var sb = new Storyboard();
        sb.Children.Add(pulse);
        _cloudPulseStoryboard = sb;
        sb.Begin();
    }

    private void StopCloudPulseAnimation()
    {
        if (_cloudPulseStoryboard is not null)
        {
            _cloudPulseStoryboard.Stop();
            _cloudPulseStoryboard = null;
        }
        if (CloudSaveMainIcon is not null)
            CloudSaveMainIcon.Opacity = 1.0;
    }

    private static string FormatCloudSyncTime(DateTimeOffset utc)
    {
        var local = utc.ToLocalTime();
        return local.Date == DateTime.Now.Date
            ? local.ToString("HH:mm")
            : local.ToString("MM/dd HH:mm");
    }

    private void OnCloudSaveStatusClicked(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { } game) return;
        var info = GameSaveSyncTracker.GetState(game);
        switch (info.State)
        {
            case GameSaveSyncState.Pending:
            case GameSaveSyncState.Uploading:
                ShowToast($"{(info.IsCloud ? "云存档上传中" : "自动存档备份中")} · {info.Detail ?? "请稍候…"}");
                return;
            case GameSaveSyncState.NotSignedIn:
                ShowToast($"自动存档已选云端模式，请先在卡包「存档」中登录{info.ProviderName ?? CloudBackupProvider.DisplayName}", isWarning: true);
                return;
            case GameSaveSyncState.Synced:
            {
                var time = info.UpdatedAtUtc is { } utc ? $" · {FormatCloudSyncTime(utc)}" : "";
                ShowToast($"{(info.IsCloud ? "云存档已上传" : "自动存档已备份")} · {info.ProviderName ?? "本地"}{time}");
                return;
            }
            case GameSaveSyncState.Failed:
            case GameSaveSyncState.Idle:
                _ = TriggerManualCloudSaveAsync(game);
                return;
        }
    }

    private async Task TriggerManualCloudSaveAsync(GameLibraryEntry game)
    {
        if (_cloudManualSyncBusy) return;
        _cloudManualSyncBusy = true;
        try
        {
            var isCloud = SettingsService.Current.GameLibraryBackupMode == BackupMode.Cloud;
            ShowToast(isCloud ? $"正在上传「{game.DisplayName}」云存档…" : $"正在备份「{game.DisplayName}」存档…");
            var result = await SaveBackupService.BackupLibraryGameAsync(game, isAuto: false);
            ShowToast($"「{game.DisplayName}」{result.Summary}");
        }
        catch (Exception ex)
        {
            ShowToast($"存档同步失败：{ex.Message}", isWarning: true);
        }
        finally
        {
            _cloudManualSyncBusy = false;
        }
    }

    private async Task OpenGameDetailSettingsAsync(GameLibraryEntry game)
    {
        if (HasOpenDialog || XamlRoot is null) return;
        await LibraryDialogHost.OpenHostedManageDialogAsync(
            game,
            HostWindow ?? App.Main,
            msg =>
            {
                if (!string.IsNullOrWhiteSpace(msg))
                    ShowToast(msg, isWarning: msg.Contains("失败") || msg.Contains("无法") || msg.Contains("不可用") || msg.Contains("移除"));
            },
            () => DispatcherQueue.TryEnqueue(() =>
            {
                if (!IsLoaded) return;
                ReloadAllData();
                if (SelectedGame is { } cur)
                {
                    UpdateBackdropForGame(cur, scheduleVideo: false);
                    if (IsCustomDetailActive) RenderCustomDetailForGame(cur, forceReload: true);
                    else RenderBottomDetailOverview(cur);
                }
            }));
    }

    private void OnPlayPrimaryClicked(object sender, RoutedEventArgs e) => _ = LaunchSelectedGameAsync();
    private void OnStopGameClicked(object sender, RoutedEventArgs e) => _ = StopSelectedGameAsync();
    private void OnAddGameClicked(object sender, RoutedEventArgs e) => _ = OpenAddGameMenuAsync();

    private async Task LaunchSelectedGameAsync()
    {
        if (_launching || SelectedGame is not { } game) return;
        _launching = true;
        try
        {
            PlayUiSound(UiSoundKind.LaunchGame);
            ShowToast(LaunchService.WillOpenLauncher(game)
                ? $"正在打开「{game.DisplayName}」启动器…"
                : $"正在启动「{game.DisplayName}」…");
            GameLaunchTransitionService.Begin(game);
            await Task.Delay(160);
            GameLibrarySessions.Arm(game.Id, performance: true);
            var result = await LaunchService.LaunchLibraryGameAsync(game, CancellationToken.None);
            if (!result.Success)
            {
                GameLaunchTransitionService.DismissFast();
                PlayUiSound(UiSoundKind.Error);
                ShowToast($"启动失败：{result.Message}", isWarning: true);
                return;
            }
            GameLibrarySessions.NotifyLaunched(game);
            App.Main?.ScheduleBigScreenLibraryPrewarm(game.Id, assumedRunning: true, delayMs: 2200);
            try { GameLibraryStore.Update(game.Id, cur => cur.RecordLaunch(DateTimeOffset.Now)); }
            catch { }
            _selectedGameId = game.Id;
            _lastLaunchedGame = game;
            _lastLaunchedAtMs = Environment.TickCount64;
            if (_libraryDetailGame is not null)
                _launchedFromLibraryDetail = true;

            if (!LaunchService.WillOpenLauncher(game))
            {
                _runningGameIds.Add(game.Id);
                ApplyCachedRunningState();
            }
            TriggerRunningStateScanAsync();
            if (SettingsService.Current.HideAfterLaunch)
                App.Main?.HideToTray(animate: false);
        }
        catch (Exception ex)
        {
            GameLaunchTransitionService.DismissFast();
            ShowToast("启动失败：" + ex.Message, isWarning: true);
        }
        finally
        {
            _launching = false;
        }
    }

    private nint HostWindowHwnd => HostWindow is { } host
        ? WinRT.Interop.WindowNative.GetWindowHandle(host)
        : IntPtr.Zero;

    private void TryPlayReturnTransition(GameLibraryEntry game)
    {
        if (GameLaunchTransitionService.IsActive) return;
        var now = Environment.TickCount64;
        if (_lastReturnTransitionGameId == game.Id && now - _lastReturnTransitionAtMs < 4000)
            return;
        _lastReturnTransitionGameId = game.Id;
        _lastReturnTransitionAtMs = now;
        if (_lastLaunchedGame?.Id == game.Id)
            _lastLaunchedGame = null;
        GameLaunchTransitionService.BeginReturn(game, HostWindowHwnd);
    }

    internal void NotifyGameClosingFromLibrary(Guid gameId)
    {
        _lastReturnTransitionGameId = gameId;
        _lastReturnTransitionAtMs = Environment.TickCount64;
    }

    internal void NotifyGameClosedFromLibrary(Guid gameId)
    {
        _lastReturnTransitionGameId = gameId;
        _lastReturnTransitionAtMs = Environment.TickCount64;
        _runningGameIds.Remove(gameId);
        if (_lastLaunchedGame?.Id == gameId) _lastLaunchedGame = null;
        ApplyCachedRunningState();
        TriggerRunningStateScanAsync();
    }

    private async Task StopSelectedGameAsync()
    {
        if (_closingGame || SelectedGame is not { } game) return;
        _closingGame = true;
        try
        {
            ShowToast($"正在关闭「{game.DisplayName}」…");
            var hostHwnd = HostWindowHwnd;
            _lastReturnTransitionGameId = game.Id;
            _lastReturnTransitionAtMs = Environment.TickCount64;
            GameLaunchTransitionService.BeginClosing(game, hostHwnd);
            var stopped = await LaunchService.StopLibraryGameAsync(game);
            if (stopped)
            {
                _runningGameIds.Remove(game.Id);
                if (_lastLaunchedGame?.Id == game.Id) _lastLaunchedGame = null;
                GameLaunchTransitionService.CompleteClosing(hostHwnd);
            }
            else
            {
                GameLaunchTransitionService.DismissFast();
            }
            ShowToast(stopped ? $"已关闭「{game.DisplayName}」" : "未能自动关闭游戏进程，请手动退出", isWarning: !stopped);
            ApplyCachedRunningState();
            TriggerRunningStateScanAsync();
        }
        catch (Exception ex)
        {
            GameLaunchTransitionService.DismissFast();
            ShowToast("关闭失败：" + ex.Message, isWarning: true);
        }
        finally { _closingGame = false; }
    }

    private Task OpenAddGameMenuAsync(IReadOnlyList<string>? droppedFiles = null)
    {
        if (HasOpenDialog || XamlRoot is null) return Task.CompletedTask;
        return LibraryDialogHost.OpenHostedAddDialogAsync(
            droppedFiles,
            HostWindow ?? App.Main,
            msg =>
            {
                if (!string.IsNullOrWhiteSpace(msg))
                    ShowToast(msg, isWarning: msg.Contains("失败") || msg.Contains("无法") || msg.Contains("未发现"));
            },
            () => DispatcherQueue.TryEnqueue(() =>
            {
                if (!IsLoaded) return;
                _topTab = TopTab.Games;
                if (_allGamesOpen)
                {
                    _allGamesFilterFavorites = false;
                    UpdateAllGamesHeaderTabVisuals();
                }
                ReloadAllData();
            }));
    }

    private void OnPageDragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
            e.AcceptedOperation = DataPackageOperation.Copy;
    }

    private async void OnPageDrop(object sender, DragEventArgs e)
    {
        if (HasOpenDialog || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var paths = items.Select(i => i.Path).Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
            if (paths.Length == 0) return;
            await OpenAddGameMenuAsync(paths);
        }
        catch (Exception ex) { ShowToast("拖入导入失败：" + ex.Message, isWarning: true); }
    }

    // ---- Toast 反馈 ----

    internal void ShowToast(string message, bool isWarning = false)
    {
        ApplyToastTheme();
        StatusToastText.Text = message;
        StatusToastIcon.Glyph = isWarning ? "\uE7BA" : "\uE946";
        StatusToastIcon.Foreground = isWarning
            ? new SolidColorBrush(IsSwitchLightSurfaceActive
                ? Color.FromArgb(0xFF, 0xD9, 0x77, 0x06)
                : Color.FromArgb(0xFF, 0xFF, 0xB3, 0x47))
            : ThemeAccentBrush;
        HintKeysRow.Visibility = Visibility.Collapsed;
        StatusToastRow.Visibility = Visibility.Visible;
        BottomHintBarHost.Visibility = Visibility.Visible;
        _toastTimer?.Stop();
        if (_pageActive) _toastTimer?.Start();
    }

    private void HideToast()
    {
        StatusToastRow.Visibility = Visibility.Collapsed;
        HintKeysRow.Visibility = Visibility.Visible;
        BottomHintBarHost.Visibility = SettingsService.Current.TabletMode ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string FormatRelativeTime(DateTimeOffset playedAt)
    {
        var diff = DateTimeOffset.Now - playedAt;
        if (diff.TotalMinutes < 2) return "刚刚";
        if (diff.TotalHours < 1) return $"{Math.Max(1, (int)diff.TotalMinutes)} 分钟前";
        if (diff.TotalHours < 24) return $"{(int)diff.TotalHours} 小时前";
        if (diff.TotalDays < 2) return "昨天";
        if (diff.TotalDays < 7) return $"{(int)diff.TotalDays} 天前";
        var local = playedAt.LocalDateTime;
        return local.Year == DateTime.Now.Year ? $"{local.Month}月{local.Day}日" : $"{local:yyyy/M/d}";
    }
}
