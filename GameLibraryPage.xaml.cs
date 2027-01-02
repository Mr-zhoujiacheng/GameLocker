using GameLocker.Controls;
using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Numerics;
using Windows.Foundation;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;
using WinRT.Interop;

namespace GameLocker;

public sealed partial class GameLibraryPage : Page
{
    private static readonly SelectedCoverVisibility CoverVisibility = new();
    private static readonly SolidColorBrush FavoriteHeartBrush = new(Color.FromArgb(255, 255, 92, 119));
    private static readonly SolidColorBrush AchievementGoldBrush = new(Color.FromArgb(255, 255, 209, 102));
    private static readonly SolidColorBrush ClearBrush = new(Microsoft.UI.Colors.Transparent);

    private List<GameLibraryEntry> _games = [];
    private string? _lastVisibleLibrarySignature;
    private bool _libraryGridDirty = true;
    private GameLibraryEntry? _game;
    private Guid? _selectedId;
    private bool _favoritesOnly;
    private bool _refreshingLibrary;
    private bool _readingLibraryDrop;
    private bool _launching;
    private bool _closingGame;
    private bool _heroGameRunning;
    private bool _runStateCheckBusy;
    private long _launchGraceUntilMs;
    private Microsoft.UI.Xaml.Shapes.Ellipse? _heroStatusDot;
    private TextBlock? _heroStatusText;
    private Button? _heroActionButton;
    private Button? _heroCloseButton;
    private ColumnDefinition? _heroCloseColumn;
    private bool _checkingPause;
    private static bool _manualPauseConfirmed;
    // 跨卡包收起/重建记住每个游戏上次停留的卡片以及收起前正在浏览的游戏，再次呼出直接回到上次所在卡片。
    private static readonly Dictionary<Guid, string> LastDetailCardByGame = [];
    private FontIcon? _heroActionGlyph;
    private TextBlock? _heroActionLabel;
    private FontIcon? _heroCloseGlyph;
    private TextBlock? _heroCloseLabel;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _detailRunStateTimer;
    private ContentDialog? _dialog;
    internal bool HasOpenDialog => _dialog is not null;
    internal bool IsShowingRunningGame => _game is not null && _heroGameRunning;
    internal bool IsDialogHostOnly { get; set; }
    internal event Action? HostedDialogClosed;
    private Window? _externalHostWindow;
    private Action<string?>? _externalStatus;
    private Action? _externalLibraryChanged;
    private CancellationTokenSource? _newsCts;
    private CancellationTokenSource? _achievementsCts;
    private CancellationTokenSource? _mediaCts;
    internal static bool NextInstanceIsPrewarm;
    private bool _isPrewarming;
    private bool _pendingScrapeAfterSummon;
    private TileTheme? _appliedTheme;
    private bool _hasPendingSummon;
    private nint _pendingSummonForeground;
    private MainWindow.BigScreenLibrarySummon? _pendingBigScreenSummon;
    private nint _lastSummonForeground;
    private bool _hideOverviewCard;
    private bool _hideOnlineCards;
    private static bool IsBigScreenMode =>
        SettingsService.Current.XboxBigScreenMode || App.Main?.IsInXboxBigScreen == true;
    private string _statusMessage = "";
    private bool _statusToastActive;
    private bool _statusIsWarning;
    private bool _statusIsSuccess;
    private bool _restoreDetailNavAfterToast;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _statusToastTimer;

    public GameLibraryPage()
    {
        _isPrewarming = NextInstanceIsPrewarm;
        NextInstanceIsPrewarm = false;
        InitializeComponent();
        SelectLibraryTab(favoritesOnly: false);
        GameGrid.Loaded += (_, _) => QueueGameGridLayout();
        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
        InitializeSpotlight();
        InitializeDetailSections();
        if (_isPrewarming)
            SchedulePrewarmReusableControls();
    }

    private void SchedulePrewarmReusableControls()
    {
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_cachedPerformanceControl is null)
            {
                try { _cachedPerformanceControl = new GameLibraryPerformanceControl(); }
                catch { }
            }
        });
    }

    private bool _prewarmingGameDetail;
    private List<Action>? _pendingOverviewLoads;
    private int _onlineProbeSeq;

    private void EnqueueOverviewLoad(Action loadAction)
    {
        if (!_deferSummonWork && !_prewarmingGameDetail)
        {
            loadAction();
            return;
        }
        (_pendingOverviewLoads ??= []).Add(loadAction);
    }

    private void OnOverviewSectionActivated()
    {
        if (_pendingOverviewLoads is not { Count: > 0 } loads) return;
        _pendingOverviewLoads = null;
        foreach (var load in loads)
        {
            try { load(); }
            catch { }
        }
    }

    private bool IsGameDetailReusable(GameLibraryEntry game)
    {
        if (_game?.Id != game.Id || _builtGame is not { } built || built.Id != game.Id)
            return false;
        if (_detailSections.Length == 0 || _detailSection < 0 || _detailSection >= _detailSections.Length)
            return false;
        var activeSection = _detailSections[_detailSection];
        if (!activeSection.IsBuilt || activeSection.View.Content is null)
            return false;
        if (ReferenceEquals(built, game))
            return true;
        return string.Equals(built.DisplayName, game.DisplayName, StringComparison.Ordinal)
            && string.Equals(built.Hero, game.Hero, StringComparison.OrdinalIgnoreCase)
            && built.Favorite == game.Favorite
            && string.Equals(built.GameExecutable, game.GameExecutable, StringComparison.OrdinalIgnoreCase)
            && string.Equals(built.InstallDirectory, game.InstallDirectory, StringComparison.OrdinalIgnoreCase)
            && string.Equals(built.Profile.SaveDirectory, game.Profile.SaveDirectory, StringComparison.OrdinalIgnoreCase)
            && built.Profile.UseCustomPerformance == game.Profile.UseCustomPerformance
            && Equals(built.Profile.CustomPerformance, game.Profile.CustomPerformance)
            && Equals(built.Profile.DisplayProfile, game.Profile.DisplayProfile)
            && built.Profile.AutoApplyMappings == game.Profile.AutoApplyMappings
            && built.Profile.Mappings.Length == game.Profile.Mappings.Length;
    }

    private void ResetSectionViewStateById(string cardId)
    {
        switch (cardId)
        {
            case GameLibraryCardIds.Save:
                ResetSaveViewState();
                break;
            case GameLibraryCardIds.Performance:
                DetachCachedPerformanceControl();
                _activePerformanceControl = null;
                break;
            case GameLibraryCardIds.Trainer:
                ResetTrainerViewState();
                break;
            case GameLibraryCardIds.OptiScaler:
                ResetOptiViewState();
                break;
            case GameLibraryCardIds.Display:
                ResetDisplayViewState();
                break;
            case GameLibraryCardIds.GamepadMap:
                ResetGamepadMapViewState();
                break;
            case GameLibraryCardIds.Mod:
                ResetModViewState();
                break;
        }
    }

    /// <summary>
    /// 驻留复用超时后裁剪重资源（非当前卡片、网格项与视频），保留当前游戏的已构建激活卡片与可复用性能控件，
    /// 即使长时间未呼出再次按热键也能直接命中秒开路径，消除二次冷启动卡顿。
    /// </summary>
    internal void TrimParkedResources()
    {
        SuspendForParkedReuse();
        _pendingScrapeAfterSummon = false;
        var activeSection = _game is not null && _detailSection >= 0 && _detailSection < _detailSections.Length
            ? _detailSections[_detailSection]
            : null;
        if (activeSection is not { IsBuilt: true, View.Content: not null })
        {
            _game = null;
            _builtGame = null;
            _selectedId = null;
            activeSection = null;
        }
        foreach (var section in _detailSectionPool.Values)
        {
            if (ReferenceEquals(section, activeSection)) continue;
            if (section.IsBuilt || section.View.Content is not null)
                ResetSectionViewStateById(section.Id);
            section.IsBuilt = false;
            section.PrimaryFocusTarget = null;
            section.CachedNavRows = null;
            section.View.Content = null;
            section.View.Visibility = Visibility.Collapsed;
        }
        if (activeSection is null)
        {
            DetachCachedPerformanceControl();
            _activePerformanceControl = null;
            ResetSaveViewState();
            ResetTrainerViewState();
            ResetOptiViewState();
            ResetDisplayViewState();
            ResetGamepadMapViewState();
            ResetModViewState();
        }
        if (GameGrid is not null)
        {
            GameGrid.ItemsSource = null;
            _lastVisibleLibrarySignature = null;
            _libraryGridDirty = true;
        }
        DisposeSpotlightPlayer();
    }

    /// <summary>
    /// 后台静默预热指定游戏的卡包首屏卡片（仅在主窗口隐藏且未在呼出时调用）：
    /// 预先完成卡片视觉树构建、主题细节应用与 Hero 纹理异步解码，不启动轮询定时器或网络拉取，
    /// 让玩家首次按下快捷键呼出该游戏卡包时直接命中复用快路径，零首帧卡顿。
    /// </summary>
    internal void PrewarmForGame(GameLibraryEntry game, bool hideOverviewCard, bool assumedRunning)
    {
        if (_dialog is not null || IsCapturing || App.Main?.IsShown == true) return;
        if (_games.Count == 0)
        {
            try { _games = GameLibraryStore.Load(); }
            catch { }
        }
        var current = _games.Find(g => g.Id == game.Id) ?? game;
        var nextHideOnline = ResolveHideOnlineCardsFast(current, foregroundWindow: 0, assumedRunning: assumedRunning, out _);
        if (IsGameDetailReusable(current)
            && _hideOverviewCard == hideOverviewCard
            && _hideOnlineCards == nextHideOnline
            && _heroGameRunning == assumedRunning)
        {
            return;
        }

        _prewarmingGameDetail = true;
        try
        {
            if (IsBigScreenMode)
            {
                LibraryView.Visibility = Visibility.Collapsed;
                LibraryView.IsHitTestVisible = false;
                LibraryNavigation.Visibility = Visibility.Collapsed;
            }
            EnsureThemeApplied(SettingsService.Current.TileTheme);
            _hideOverviewCard = hideOverviewCard;
            _hideOnlineCards = nextHideOnline;
            if (current.HeroPath is { Length: > 0 } heroPath)
                _ = GameLibraryMediaCache.GetOrCreateHeroSurface(heroPath);
            OpenGame(
                current,
                animate: false,
                assumedRunning: assumedRunning,
                precomputedHideOnline: nextHideOnline);
            _pendingDetailSectionActivate = true;
            _pendingRevealDetailGlow = true;
        }
        catch (Exception ex)
        {
            DebugLog.Write("[卡包] 游戏预热失败：" + ex.Message);
        }
        finally
        {
            _prewarmingGameDetail = false;
        }
    }

    private int _summonLookup;
    private bool _gridLayoutQueued;
    private bool _deferSummonWork;
    private bool _pendingDetailSectionActivate;
    private GameLibraryEntry? _pendingRunStateMonitorGame;
    private (int Version, nint Source)? _deferredBackgroundLookup;

    internal bool ParkLibraryGrid()
    {
        if (_game is not null || _dialog is not null || IsCapturing) return false;
        ++_summonLookup;
        _deferSummonWork = false;
        _pendingDetailSectionActivate = false;
        _pendingRunStateMonitorGame = null;
        _deferredBackgroundLookup = null;
        _spotlightDebounceTimer?.Stop();
        StopSpotlightCloudPulse();
        StopSpotlightVideo();
        return true;
    }

    internal void SuspendForDeferredRelease()
    {
        ++_summonLookup;
        ++_detailBuildSeq;
        ++_onlineProbeSeq;
        _deferSummonWork = false;
        _pendingDetailSectionActivate = false;
        _pendingRevealDetailGlow = false;
        _pendingRunStateMonitorGame = null;
        _deferredBackgroundLookup = null;
        _spotlightDebounceTimer?.Stop();
        StopSpotlightCloudPulse();
        StopSpotlightVideo();
        StopDetailRunStateMonitor();
        StopTrainerMonitor();
        StopOptiMonitor();
        _detailNavigationMotion?.Stop();
        _detailNavigationMotion = null;
        _detailNavRetractTimer?.Stop();
        _activePerformanceControl?.SetActive(false);
    }

    /// <summary>收起卡包后短时挂起复用：停止后台轮询/视频与异步拉取，保留已构建的卡片视觉树，再次呼出同一游戏可秒开。</summary>
    internal void SuspendForParkedReuse()
    {
        ++_summonLookup;
        ++_detailBuildSeq;
        ++_onlineProbeSeq;
        _deferSummonWork = false;
        _pendingDetailSectionActivate = false;
        _pendingRevealDetailGlow = false;
        _pendingRunStateMonitorGame = null;
        _deferredBackgroundLookup = null;
        _spotlightDebounceTimer?.Stop();
        StopSpotlightCloudPulse();
        StopSpotlightVideo();
        StopDetailRunStateMonitor();
        StopTrainerMonitor();
        StopOptiMonitor();
        _detailNavigationMotion?.Stop();
        _detailNavigationMotion = null;
        _detailNavRetractTimer?.Stop();
        CancelNewsFetch();
        CancelAchievementsFetch();
        CancelMediaFetch();
        CancelInstallSizeFetch();
        CancelSaveListFetch();
        _activePerformanceControl?.SetActive(false);
    }

    internal void PrepareForSummon(
        nint foregroundWindow,
        bool deferHeavyWork = false,
        MainWindow.BigScreenLibrarySummon? bigScreenTarget = null)
    {
        _isPrewarming = false;
        _deferSummonWork = deferHeavyWork;
        _pendingDetailSectionActivate = false;
        _pendingRevealDetailGlow = false;
        _pendingRunStateMonitorGame = null;
        _deferredBackgroundLookup = null;
        var bigScreen = bigScreenTarget.HasValue || IsBigScreenMode;
        if (bigScreen)
        {
            // 全屏模式下彻底隐藏侧边栏游戏库，避免首次导航或切换瞬间露底。
            LibraryView.Visibility = Visibility.Collapsed;
            LibraryView.IsHitTestVisible = false;
            LibraryNavigation.Visibility = Visibility.Collapsed;
        }
        if (!IsLoaded)
        {
            _hasPendingSummon = true;
            _pendingSummonForeground = foregroundWindow;
            _pendingBigScreenSummon = bigScreenTarget;
            return;
        }
        if (_dialog is not null) return;
        GameLibrarySessions.PlaytimeUpdated -= OnGamePlaytimeUpdated;
        GameLibrarySessions.PlaytimeUpdated += OnGamePlaytimeUpdated;
        GameLibrarySessions.SaveBackupsChanged -= OnGameSaveBackupsChanged;
        GameLibrarySessions.SaveBackupsChanged += OnGameSaveBackupsChanged;
        GameSaveSyncTracker.StateChanged -= OnSpotlightSaveSyncStateChanged;
        GameSaveSyncTracker.StateChanged += OnSpotlightSaveSyncStateChanged;
        SettingsService.Changed -= OnSpotlightSettingsChanged;
        SettingsService.Changed += OnSpotlightSettingsChanged;
        if (!bigScreen)
        {
            ApplySpotlightBackgroundMode(XboxBackgroundPreference.Load());
            UpdateSpotlightModVisibility();
            UpdateSpotlightCloudSaveIndicator(_spotlightGame);
        }
        EnsureThemeApplied(SettingsService.Current.TileTheme);
        Reload(refreshGrid: false);
        TryOpenRunningGameForSummon(foregroundWindow, bigScreenTarget);
        if (_deferSummonWork)
            _pendingScrapeAfterSummon = true;
        else
            GameLibraryScraper.Enqueue(_games, () => DispatcherQueue.TryEnqueue(OnScrapeUpdated));
    }

    internal void CompleteSummonWork()
    {
        if (!_deferSummonWork) return;
        _deferSummonWork = false;
        if (!IsLoaded || _dialog is not null) return;
        var lookupVersion = _summonLookup;
        // 让出 1 帧给 GPU 入场动画收尾与亚克力恢复，再启动硬件探测与卡片预热，避免落地瞬间卡顿。
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!IsLoaded || _dialog is not null || _deferSummonWork || lookupVersion != _summonLookup) return;
            if (_pendingRunStateMonitorGame is { } monitorGame)
            {
                _pendingRunStateMonitorGame = null;
                if (_game?.Id == monitorGame.Id) StartDetailRunStateMonitor(monitorGame);
            }
            if (_pendingDetailSectionActivate)
            {
                if (_game is not null) ActivateCurrentDetailSection();
                else _pendingDetailSectionActivate = false;
            }
            if (_pendingRevealDetailGlow)
            {
                _pendingRevealDetailGlow = false;
                if (_game is not null) RevealDetailGlowAfterTransition();
            }
            if (_pendingScrapeAfterSummon)
            {
                _pendingScrapeAfterSummon = false;
                GameLibraryScraper.Enqueue(_games, () => DispatcherQueue.TryEnqueue(OnScrapeUpdated));
            }
            if (_deferredBackgroundLookup is { } pending && _game is null && pending.Version == _summonLookup)
            {
                _deferredBackgroundLookup = null;
                _ = FindBackgroundGameAsync(_games.ToArray(), pending.Source, pending.Version);
            }
            if (_game is null && _spotlightGame is { } target)
                UpdateSpotlight(target, scheduleVideo: true);
            else if (_game is not null)
                ScheduleWarmRemainingDetailSections(_detailBuildSeq);
        });
    }

    private void ScheduleBackgroundOnlineProbe(GameLibraryEntry game, nint foregroundWindow, bool assumedRunning)
    {
        var probeSeq = ++_onlineProbeSeq;
        var gameId = game.Id;
        var runningPid = ResolveRunningPidForOnlineProbe(game, foregroundWindow, assumedRunning);
        var exePath = game.GameExecutable ?? game.Executable ?? game.Target;
        var displayName = game.DisplayName;
        var matchName = game.MatchName;
        var installDir = game.InstallDirectory;
        var genre = game.Metadata?.Genre;
        _ = Task.Run(() =>
        {
            var detected = OnlineGameDetector.DetectForCardPack(
                runningPid, exePath, displayName, matchName, installDir, genre);
            if (!detected.IsOnline) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (probeSeq != _onlineProbeSeq || _game?.Id != gameId || _hideOnlineCards) return;
                DebugLog.Write($"[卡包] 后台确认联网游戏，隐藏存档/修改器卡片：{displayName}（{detected.Reason ?? "联网特征"}）");
                _hideOnlineCards = true;
                if (SyncDetailSections()) RefreshDetailContent();
            });
        });
    }

    private bool TryOpenRunningGameForSummon(
        nint foregroundWindow,
        MainWindow.BigScreenLibrarySummon? bigScreenTarget = null)
    {
        var version = ++_summonLookup;
        _lastSummonForeground = foregroundWindow;
        if (bigScreenTarget is { } target)
        {
            var game = _games.Find(g => g.Id == target.GameId);
            if (game is null)
            {
                App.Main?.DismissGameLibrary(this);
                return false;
            }
            var nextHideOnline = ResolveHideOnlineCardsFast(game, foregroundWindow, target.AssumedRunning, out var needsProbe);
            var modeChanged = _hideOverviewCard != target.HideOverviewCard || _hideOnlineCards != nextHideOnline;
            _hideOverviewCard = target.HideOverviewCard;
            _hideOnlineCards = nextHideOnline;
            if (!modeChanged && IsGameDetailReusable(game))
            {
                if (target.AssumedRunning)
                {
                    ApplyHeroRunningState(game, running: true);
                    StartDetailRunStateMonitor(game);
                }
                else
                {
                    ApplyHeroRunningState(game, running: false);
                }
                if (SyncDetailSections()) RefreshDetailContent();
                if (!string.IsNullOrEmpty(target.InitialCardId))
                {
                    var targetIdx = FindDetailSectionIndex(target.InitialCardId);
                    if (targetIdx >= 0)
                    {
                        if (_detailSection != targetIdx) SwitchDetailSection(targetIdx, focusContent: true);
                        if (target.OpenModBrowse && !_heroGameRunning && CurrentDetailCardId == GameLibraryCardIds.Mod)
                            OpenModBrowseView(game, returnToBigScreen: target.ReturnToBigScreenFromModBrowse);
                    }
                }
                if (_deferSummonWork)
                {
                    _pendingDetailSectionActivate = true;
                    _pendingRevealDetailGlow = true;
                }
                else
                {
                    ActivateCurrentDetailSection();
                    if (_detailCursor is null && !_detailCursorOnNavBar) FocusDetailContent();
                }
                if (needsProbe) ScheduleBackgroundOnlineProbe(game, foregroundWindow, target.AssumedRunning);
                return true;
            }
            OpenGame(game, animate: false, assumedRunning: target.AssumedRunning,
                initialCardId: target.InitialCardId, openModBrowse: target.OpenModBrowse,
                modBrowseReturnToBigScreen: target.ReturnToBigScreenFromModBrowse,
                precomputedHideOnline: nextHideOnline);
            if (needsProbe) ScheduleBackgroundOnlineProbe(game, foregroundWindow, target.AssumedRunning);
            return true;
        }

        // 非全屏模式：按用户配置显示完整卡包（含详情卡片）
        var overviewReset = _hideOverviewCard;
        _hideOverviewCard = false;

        var running = ForegroundWatcherService.AutomaticPause?.GameId is { } pausedId
            ? _games.Find(game => game.Id == pausedId)
            : LaunchService.MatchUniqueLibraryGame(_games, foregroundWindow);
        if (running is null)
        {
            // 全屏模式下彻底隐藏侧边栏游戏库：无有效目标时直接收起，不回退列表页。
            if (IsBigScreenMode)
            {
                App.Main?.DismissGameLibrary(this);
                return false;
            }
            // 未进入游戏时呼出卡包默认回到主页；若停留在已退出游戏的详情页上，直接切回主页。
            if (_game is not null && !IsDetailGameRunning(_game))
                ResetDetailToLibraryHome();
            else if (_game is not null)
            {
                var nextHideOnline = ResolveHideOnlineCardsFast(_game, 0, assumedRunning: false, out var needsIdleProbe);
                var onlineChanged = _hideOnlineCards != nextHideOnline;
                _hideOnlineCards = nextHideOnline;
                if (overviewReset || onlineChanged || SyncDetailSections())
                    RefreshDetailContent();
                if (needsIdleProbe) ScheduleBackgroundOnlineProbe(_game, 0, assumedRunning: false);
            }
            // 枚举全部窗口和进程不可阻塞侧边栏首帧；滑入动画期间延后到落地后执行。
            if (_game is null)
            {
                EnsureLibraryGridRefreshed();
                if (_deferSummonWork) _deferredBackgroundLookup = (version, foregroundWindow);
                else _ = FindBackgroundGameAsync(_games.ToArray(), foregroundWindow, version);
            }
            return false;
        }
        var runningHideOnline = ResolveHideOnlineCardsFast(running, foregroundWindow, assumedRunning: true, out var needsRunningProbe);
        var runningOnlineChanged = _hideOnlineCards != runningHideOnline;
        _hideOnlineCards = runningHideOnline;
        if (!overviewReset && !runningOnlineChanged && IsGameDetailReusable(running))
        {
            ApplyHeroRunningState(running, running: true);
            if (SyncDetailSections()) RefreshDetailContent();
            StartDetailRunStateMonitor(running);
            if (_deferSummonWork)
            {
                _pendingDetailSectionActivate = true;
                _pendingRevealDetailGlow = true;
            }
            else
            {
                ActivateCurrentDetailSection();
                if (_detailCursor is null && !_detailCursorOnNavBar) FocusDetailContent();
            }
            if (needsRunningProbe) ScheduleBackgroundOnlineProbe(running, foregroundWindow, assumedRunning: true);
            return true;
        }
        OpenGame(running, animate: false, assumedRunning: true, precomputedHideOnline: runningHideOnline);
        if (needsRunningProbe) ScheduleBackgroundOnlineProbe(running, foregroundWindow, assumedRunning: true);
        return true;
    }

    private async Task FindBackgroundGameAsync(GameLibraryEntry[] games, nint source, int version)
    {
        try
        {
            var selected = _selectedId;
            await Task.Delay(75);
            if (version != _summonLookup || !IsLoaded || App.Main?.IsCurrentPage(this) != true) return;
            var match = await Task.Run(() => LaunchService.FindRunningLibraryGame(games, source));
            if (match is null || version != _summonLookup || !IsLoaded || App.Main is not { IsShown: true } main
                || !main.IsCurrentPage(this) || _game is not null || _dialog is not null || selected != _selectedId
                || SearchBarHost.Visibility == Visibility.Visible) return;
            if (_games.Find(g => g.Id == match.Id) is { } current)
                OpenGame(current, animate: false, assumedRunning: true);
        }
        catch (Exception ex) { DebugLog.Write("[卡包] 查找运行中游戏失败：" + ex.Message); }
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        if (IsDialogHostOnly)
        {
            ApplyThemeVisuals(SettingsService.Current.TileTheme);
            return;
        }
        if (_isPrewarming && !_hasPendingSummon)
        {
            EnsureThemeApplied(SettingsService.Current.TileTheme);
            SchedulePrewarmReusableControls();
            return;
        }
        _isPrewarming = false;
        GameLibrarySessions.PlaytimeUpdated -= OnGamePlaytimeUpdated;
        GameLibrarySessions.PlaytimeUpdated += OnGamePlaytimeUpdated;
        GameLibrarySessions.SaveBackupsChanged -= OnGameSaveBackupsChanged;
        GameLibrarySessions.SaveBackupsChanged += OnGameSaveBackupsChanged;
        GameSaveSyncTracker.StateChanged -= OnSpotlightSaveSyncStateChanged;
        GameSaveSyncTracker.StateChanged += OnSpotlightSaveSyncStateChanged;
        SettingsService.Changed -= OnSpotlightSettingsChanged;
        SettingsService.Changed += OnSpotlightSettingsChanged;
        if (!IsBigScreenMode)
            ApplySpotlightBackgroundMode(XboxBackgroundPreference.Load());
        if (_hasPendingSummon)
        {
            _hasPendingSummon = false;
            var fg = _pendingSummonForeground;
            _pendingSummonForeground = 0;
            var bigScreenTarget = _pendingBigScreenSummon;
            _pendingBigScreenSummon = null;
            // 直接呼出到具体游戏或全屏模式时跳过看不见的侧边栏 GameGrid 列表构建与封面解码，大幅加速首次呼出。
            Reload(refreshGrid: false);
            EnsureThemeApplied(SettingsService.Current.TileTheme);
            if (_dialog is null && TryOpenRunningGameForSummon(fg, bigScreenTarget))
            {
                if (_deferSummonWork) _pendingScrapeAfterSummon = true;
                else GameLibraryScraper.Enqueue(_games, () => DispatcherQueue.TryEnqueue(OnScrapeUpdated));
                return;
            }
            EnsureLibraryGridRefreshed();
            if (_deferSummonWork) _pendingScrapeAfterSummon = true;
            else GameLibraryScraper.Enqueue(_games, () => DispatcherQueue.TryEnqueue(OnScrapeUpdated));
        }
        else
        {
            Reload(refreshGrid: !IsBigScreenMode);
            GameLibraryScraper.Enqueue(_games, () => DispatcherQueue.TryEnqueue(OnScrapeUpdated));
            EnsureThemeApplied(SettingsService.Current.TileTheme);
        }
        if (_game is { } openGame) StartDetailRunStateMonitor(openGame);
        FocusLibrary();
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        ++_summonLookup;
        if (IsCapturing) _cancelMappingCapture?.Invoke();
        _viewTransitionSeq++;
        _detailTransitionSeq++;
        _detailViewTransitionActive = false;
        _detailCardTransitionActive = false;
        GameLibrarySessions.PlaytimeUpdated -= OnGamePlaytimeUpdated;
        GameLibrarySessions.SaveBackupsChanged -= OnGameSaveBackupsChanged;
        GameSaveSyncTracker.StateChanged -= OnSpotlightSaveSyncStateChanged;
        SettingsService.Changed -= OnSpotlightSettingsChanged;
        StopSpotlightCloudPulse();
        CancelNewsFetch();
        CancelAchievementsFetch();
        CancelMediaFetch();
        CancelInstallSizeFetch();
        CancelSaveListFetch();
        ResetTrainerViewState();
        ResetOptiViewState();
        ResetDisplayViewState();
        ResetGamepadMapViewState();
        ResetModViewState();
        DisposeSpotlightPlayer();
        _activeSaveSettingsControl?.CancelPendingOperations();
        _activePerformanceControl?.SetActive(false);
        DetachCachedPerformanceControl();
        StopDetailRunStateMonitor();
        _detailNavigationMotion?.Stop();
        _detailNavigationMotion = null;
        _detailNavRetractTimer?.Stop();
        _statusToastTimer?.Stop();
        _statusToastActive = false;
        _statusMessage = "";
        _restoreDetailNavAfterToast = false;
    }

    private void OnGameSaveBackupsChanged(Guid gameId)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (App.Main?.IsCurrentPage(this) != true) return;
            if (_game is { } openGame && openGame.Id == gameId && !_saveSettingsOpen)
                RefreshSaveRecordsAsync(openGame);
        });
    }

    private void OnGamePlaytimeUpdated(Guid gameId)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                if (App.Main?.IsCurrentPage(this) != true) return;
                Reload();
                if (_game?.Id == gameId && _dialog is null && !_saveSettingsOpen && CurrentDetailCardId == GameLibraryCardIds.Overview) RefreshDetailContent();
            }
            catch (Exception ex) { DebugLog.Write("[卡包] 刷新游玩时长异常：" + ex); }
        });
    }

    private void OnScrapeUpdated()
    {
        if (App.Main?.IsCurrentPage(this) != true) return;
        var previousDisplayName = _game?.DisplayName;
        var previousCover = _game?.CoverPath;
        var previousHero = _game?.HeroPath;
        var previousDesc = _game?.Metadata?.Description;
        Reload();
        if (_game is { } current
            && _dialog is null
            && !_saveSettingsOpen
            && !_optiSettingsOpen
            && !_gamepadMapEditorOpen
            && !IsModInSubView
            && CurrentDetailCardId == GameLibraryCardIds.Overview
            && (!string.Equals(previousDisplayName, current.DisplayName, StringComparison.Ordinal)
                || !string.Equals(previousCover, current.CoverPath, StringComparison.Ordinal)
                || !string.Equals(previousHero, current.HeroPath, StringComparison.Ordinal)
                || !string.Equals(previousDesc, current.Metadata?.Description, StringComparison.Ordinal)))
        {
            RefreshDetailContent();
        }
    }

    internal void ApplyThemeForDialogHost()
    {
        if (IsDialogHostOnly)
            ApplyThemeVisuals(SettingsService.Current.TileTheme);
    }

    internal void HandleHostedDialogGamepad(GamepadButtons buttons)
    {
        if (_dialog is not { } dialog) return;

        if (buttons.HasFlag(GamepadButtons.B) || buttons.HasFlag(GamepadButtons.View))
        {
            var host = (DependencyObject?)_dialogBackgroundHost ?? dialog;
            if (FindOpenComboBox(host) is { } openCombo)
            {
                HandleOpenComboGamepad(openCombo, buttons, inDialog: true);
                if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Back);
                return;
            }
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Back);
            try { dialog.Hide(); } catch { }
            return;
        }

        if (SettingsService.Current.UiSoundEnabled)
        {
            if (buttons.HasFlag(GamepadButtons.A) || buttons.HasFlag(GamepadButtons.X))
                UiSound.Play(UiSoundKind.Confirm);
            else if ((buttons & GamepadService.DirectionMask) != GamepadButtons.None)
                UiSound.Play(UiSoundKind.Move);
        }

        HandleDialogGamepad(dialog, buttons);
    }

    internal async Task OpenHostedAddDialogAsync(
        IReadOnlyList<string>? droppedFiles,
        Window? hostWindow,
        Action<string?> onStatus,
        Action onLibraryChanged)
    {
        if (_dialog is not null || XamlRoot is null) return;
        _externalHostWindow = hostWindow;
        _externalStatus = onStatus;
        _externalLibraryChanged = onLibraryChanged;
        ApplyThemeVisuals(SettingsService.Current.TileTheme);
        try
        {
            _games = GameLibraryStore.Load();
            await OpenAddAsync(droppedFiles);
        }
        finally
        {
            _externalHostWindow = null;
            _externalStatus = null;
            _externalLibraryChanged = null;
        }
    }

    internal async Task OpenHostedManageDialogAsync(
        GameLibraryEntry game,
        Window? hostWindow,
        Action<string?> onStatus,
        Action onLibraryChanged)
    {
        if (_dialog is not null || XamlRoot is null) return;
        _externalHostWindow = hostWindow;
        _externalStatus = onStatus;
        _externalLibraryChanged = onLibraryChanged;
        ApplyThemeVisuals(SettingsService.Current.TileTheme);
        try
        {
            _games = GameLibraryStore.Load();
            var fresh = _games.Find(g => g.Id == game.Id) ?? game;
            await OpenManageDialogAsync(fresh);
        }
        finally
        {
            _externalHostWindow = null;
            _externalStatus = null;
            _externalLibraryChanged = null;
        }
    }

    internal async Task ShowHostedInfoDialogAsync(
        string title,
        string? subtitle,
        string glyph,
        UIElement content,
        Window? hostWindow)
    {
        if (_dialog is not null || XamlRoot is null) return;
        _externalHostWindow = hostWindow;
        ApplyThemeVisuals(SettingsService.Current.TileTheme);
        try
        {
            var dialog = new ContentDialog
            {
                Title = CreateDialogHeader(title, subtitle, glyph),
                Content = new ScrollViewer { Content = content, MaxHeight = DialogMaxScrollHeight(168) },
                CloseButtonText = "关闭"
            };
            await ShowDialogAsync(dialog);
        }
        finally
        {
            _externalHostWindow = null;
        }
    }

    private void Reload(bool refreshGrid = true)
    {
        try
        {
            _games = GameLibraryStore.Load();
            if (_game is not null) _game = _games.Find(game => game.Id == _game.Id);
            if (IsDialogHostOnly)
            {
                _externalLibraryChanged?.Invoke();
                return;
            }
            if (refreshGrid && !IsBigScreenMode)
                RefreshLibrary();
            else
                _libraryGridDirty = true;
        }
        catch (Exception error) { SetStatus($"无法读取仓库。{error.Message}"); }
    }

    private void EnsureLibraryGridRefreshed()
    {
        if (IsBigScreenMode) return;
        if (_libraryGridDirty || GameGrid.ItemsSource is null)
            RefreshLibrary();
    }

    private void RefreshLibrary()
    {
        if (GameGrid is null || SearchBox is null) return;
        _libraryGridDirty = false;
        UpdateTabCounts();
        var selected = (GameGrid.SelectedItem as GameLibraryEntry)?.Id ?? _selectedId;
        var query = SearchBarHost.Visibility == Visibility.Visible ? SearchBox.Text.Trim() : "";
        var visible = _games.Where(game => (!_favoritesOnly || game.Favorite)
                && (game.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                    || game.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                    || (game.Metadata?.Name?.Contains(query, StringComparison.CurrentCultureIgnoreCase) ?? false)
                    || (game.Metadata?.OriginalName?.Contains(query, StringComparison.CurrentCultureIgnoreCase) ?? false)))
            .OrderBy(game => game.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var initialPick = visible.Find(game => game.Id == selected)
            ?? FindLastPlayedGame(visible)
            ?? visible.FirstOrDefault();
        var signature = BuildVisibleLibrarySignature(visible);
        var listChanged = !string.Equals(_lastVisibleLibrarySignature, signature, StringComparison.Ordinal);
        _refreshingLibrary = true;
        try
        {
            if (listChanged || GameGrid.ItemsSource is null)
            {
                _lastVisibleLibrarySignature = signature;
                GameGrid.ItemsSource = visible;
            }
            if (!ReferenceEquals(GameGrid.SelectedItem, initialPick)
                && (GameGrid.SelectedItem as GameLibraryEntry)?.Id != initialPick?.Id)
                GameGrid.SelectedItem = initialPick;
        }
        finally { _refreshingLibrary = false; }

        LibraryHintBar.Visibility = _game is null ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_game is null)
        {
            // 切到「喜欢」分页时，有喜欢游戏则预览选中项，暂无喜欢游戏时仍保持上次游玩/当前游戏的顶部预览视频
            var spotlightTarget = initialPick ?? (_games.Count > 0 ? (_spotlightGame ?? FindLastPlayedGame() ?? _games.FirstOrDefault()) : null);
            UpdateSpotlight(spotlightTarget, scheduleVideo: spotlightTarget is not null && !_deferSummonWork);
            DispatcherQueue.TryEnqueue(UpdateCardSelectionMotion);
        }
        if (visible.Count == 0)
        {
            if (_favoritesOnly && !_games.Any(game => game.Favorite))
            {
                EmptyIcon.Glyph = "\uEB51";
                EmptyTitle.Text = "还没有喜欢的游戏";
                EmptyText.Text = "进入任意游戏详情页点击右上角心形，即可加入喜欢列表。";
                AddButton.Visibility = Visibility.Collapsed;
            }
            else if (_games.Count == 0)
            {
                EmptyIcon.Glyph = "\uE7FC";
                EmptyTitle.Text = "仓库还是空的";
                EmptyText.Text = "拖入游戏程序或快捷方式，或扫描 Steam、Epic 等已安装平台。";
                AddButton.Visibility = Visibility.Visible;
            }
            else
            {
                EmptyIcon.Glyph = "\uE721";
                EmptyTitle.Text = "没有找到匹配的游戏";
                EmptyText.Text = "可以换个关键词试试，或按 B 键关闭搜索框。";
                AddButton.Visibility = Visibility.Collapsed;
            }
        }
    }

    private static string BuildVisibleLibrarySignature(List<GameLibraryEntry> visible)
    {
        if (visible.Count == 0) return "";
        var sb = new System.Text.StringBuilder(visible.Count * 64);
        foreach (var g in visible)
        {
            sb.Append(g.Id.ToString("N")).Append('|')
              .Append(g.DisplayName).Append('|')
              .Append(g.SquareCoverPath ?? "").Append('|')
              .Append(g.HeroPath ?? "").Append('|')
              .Append(g.Favorite ? '1' : '0').Append('|')
              .Append(g.IsAvailable ? '1' : '0').Append('|')
              .Append(g.LastLaunched?.ToUnixTimeSeconds() ?? 0).Append('|')
              .Append(g.LocalPlaytimeSeconds).Append('|')
              .Append(g.PlatformPlaytimeMinutes ?? 0).Append(';');
        }
        return sb.ToString();
    }

    private void UpdateTabCounts()
    {
        var favCount = _games.Count(game => game.Favorite);
        AllTab.Content = _games.Count > 0 ? $"全部 {_games.Count}" : "全部";
        FavoritesTab.Content = favCount > 0 ? $"喜欢 {favCount}" : "喜欢";
    }

    private void SelectLibraryTab(bool favoritesOnly)
    {
        _favoritesOnly = favoritesOnly;
        var selected = favoritesOnly ? FavoritesTab : AllTab;
        var other = favoritesOnly ? AllTab : FavoritesTab;
        ApplyLibraryTabVisuals();
        AutomationProperties.SetItemStatus(selected, "当前已选");
        AutomationProperties.SetItemStatus(other, "");
        PreviousLibraryTab.IsEnabled = favoritesOnly;
        NextLibraryTab.IsEnabled = !favoritesOnly;
        RefreshLibrary();
    }

    private void LibraryTabClicked(object sender, RoutedEventArgs e)
    {
        var favoritesOnly = ReferenceEquals(sender, FavoritesTab);
        if (favoritesOnly != _favoritesOnly) SelectLibraryTab(favoritesOnly);
    }

    private void PreviousCardClicked(object sender, RoutedEventArgs e) => SwitchCard(-1);
    private void NextCardClicked(object sender, RoutedEventArgs e) => SwitchCard(1);

    private void CoverLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Grid cover) return;
        var parent = VisualTreeHelper.GetParent(cover);
        while (parent is not null and not GridViewItem) parent = VisualTreeHelper.GetParent(parent);
        if (parent is GridViewItem item)
        {
            BindSelectedVisibility(cover, "SelectedBorder", item);
            BindSelectedVisibility(cover, "CoverMeta", item);
        }

        SyncCoverVisuals(cover);
        UpdateCardSelectionMotion();
    }

    private void CoverDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        if (sender is Grid cover) SyncCoverVisuals(cover);
    }

    private void SyncCoverVisuals(Grid cover)
    {
        if (cover.DataContext is not GameLibraryEntry game) return;
        AutomationProperties.SetName(cover, game.DisplayName);
        if (cover.FindName("CardTitleText") is TextBlock cardTitle)
            cardTitle.Text = game.DisplayName;
        if (cover.FindName("PosterHost") is Grid poster)
        {
            poster.Children.Clear();
            SquareGameCover.AddTo(poster, game.SquareCoverPath);
        }
        if (cover.FindName("FavoriteBadge") is FrameworkElement favBadge)
            favBadge.Visibility = game.Favorite ? Visibility.Visible : Visibility.Collapsed;

        if (cover.FindName("PlatformBadge") is Border platformBadge && cover.FindName("PlatformBadgeText") is TextBlock platformText)
        {
            if (!game.IsAvailable)
            {
                platformText.Text = game.UnavailableLabel;
                platformBadge.Visibility = Visibility.Visible;
            }
            else
            {
                platformBadge.Visibility = Visibility.Collapsed;
            }
        }

        if (cover.FindName("CoverMeta") is TextBlock meta)
        {
            var totalSeconds = Math.Max(game.LocalPlaytimeSeconds, (game.PlatformPlaytimeMinutes ?? 0) * 60);
            var playtimeShort = totalSeconds >= 60 ? GameLibraryPlatformDataService.FormatPlaytime(totalSeconds) : null;
            meta.Text = string.Join(" · ", new[]
            {
                string.IsNullOrWhiteSpace(game.Platform) ? "本地" : ShortPlatformLabel(game.Platform),
                playtimeShort ?? game.Metadata?.Year
            }.Where(value => !string.IsNullOrWhiteSpace(value)));
        }
        ApplyCardThemeVisuals(cover, SettingsService.Current.TileTheme);
    }


    private static void BindSelectedVisibility(Grid root, string name, GridViewItem item)
    {
        if (root.FindName(name) is not FrameworkElement element) return;
        element.SetBinding(UIElement.VisibilityProperty, new Binding
        {
            Source = item,
            Path = new PropertyPath(nameof(GridViewItem.IsSelected)),
            Converter = CoverVisibility
        });
    }

    private static string ShortPlatformLabel(string? platform) => platform switch
    {
        "Xbox / Microsoft Store" => "Xbox",
        "Ubisoft Connect" => "Ubisoft",
        _ => platform ?? ""
    };

    private sealed class SelectedCoverVisibility : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language) =>
            value is true ? Visibility.Visible : Visibility.Collapsed;

        public object ConvertBack(object value, Type targetType, object parameter, string language) =>
            throw new NotSupportedException();
    }

    private void CoverDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_game is not null || _dialog is not null || sender is not Grid { DataContext: GameLibraryEntry game }
            || !ReferenceEquals(GameGrid.SelectedItem, game)) return;
        OpenGame(game);
        e.Handled = true;
    }

    private void GameGridSizeChanged(object sender, SizeChangedEventArgs e) => QueueGameGridLayout();

    private void QueueGameGridLayout()
    {
        if (_gridLayoutQueued) return;
        _gridLayoutQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _gridLayoutQueued = false;
            if (IsLoaded && App.Main?.IsCurrentPage(this) == true) ApplyGameGridLayout(GameGrid.ActualWidth);
        });
    }

    private void ApplyGameGridLayout(double width)
    {
        if (width <= 0 || GameGrid.ItemsPanelRoot is not ItemsWrapGrid panel) return;
        const double minimumColumnWidth = 124;
        const double horizontalCoverMargin = 14;
        const double verticalCoverMargin = 14;
        var columns = Math.Clamp((int)(width / minimumColumnWidth), 2, 5);
        var itemWidth = Math.Floor(width / columns);
        var side = Math.Max(1, itemWidth - horizontalCoverMargin);
        if (panel.ItemWidth != itemWidth) panel.ItemWidth = itemWidth;
        if (panel.ItemHeight != side + verticalCoverMargin) panel.ItemHeight = side + verticalCoverMargin;
        if (panel.MaximumRowsOrColumns != columns) panel.MaximumRowsOrColumns = columns;
    }

    internal void OpenGameById(Guid id)
    {
        if (!IsLoaded) return;
        Reload();
        if (_games.Find(g => g.Id == id) is { } target)
            OpenGame(target, animate: false);
    }

    private static int ResolveRunningPidForOnlineProbe(GameLibraryEntry game, nint foregroundWindow, bool assumedRunning)
    {
        if (ForegroundWatcherService.AutomaticPause is { } paused && paused.GameId == game.Id && paused.Pid > 4)
            return paused.Pid;
        if (assumedRunning && foregroundWindow != 0)
        {
            _ = GetWindowThreadProcessId(foregroundWindow, out var pid);
            if (pid > 4 && pid != Environment.ProcessId)
                return (int)pid;
        }
        return 0;
    }

    private static bool ResolveHideOnlineCardsFast(
        GameLibraryEntry game,
        nint foregroundWindow,
        bool assumedRunning,
        out bool needsBackgroundProbe)
    {
        needsBackgroundProbe = false;
        if (GameLibrarySessions.IsObservedOnline(game.Id))
            return true;

        var runningPid = ResolveRunningPidForOnlineProbe(game, foregroundWindow, assumedRunning);
        var detected = OnlineGameDetector.DetectForCardPackFast(
            runningPid,
            game.GameExecutable ?? game.Executable ?? game.Target,
            game.DisplayName,
            game.MatchName,
            game.InstallDirectory,
            game.Metadata?.Genre,
            out needsBackgroundProbe);
        if (detected.IsOnline)
            DebugLog.Write($"[卡包] 隐藏联网游戏存档/修改器卡片：{game.DisplayName}（{detected.Reason ?? "联网特征"}）");
        return detected.IsOnline;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    private void OpenGame(
        GameLibraryEntry game,
        bool animate = true,
        bool assumedRunning = false,
        string? initialCardId = null,
        bool openModBrowse = false,
        bool modBrowseReturnToBigScreen = false,
        bool? precomputedHideOnline = null)
    {
        StopSpotlightVideo();
        StopSpotlightCloudPulse();
        _restoreDetailNavAfterToast = false;
        _selectedId = game.Id;
        if (GameGrid.ItemsSource is not null) GameGrid.SelectedItem = game;
        _game = game;
        var needsOnlineProbe = false;
        _hideOnlineCards = precomputedHideOnline
            ?? ResolveHideOnlineCardsFast(game, assumedRunning ? _lastSummonForeground : 0, assumedRunning, out needsOnlineProbe);
        _heroGameRunning = assumedRunning || ForegroundWatcherService.AutomaticPause?.GameId == game.Id;
        ResetSaveViewState();
        ResetTrainerViewState();
        ResetOptiViewState();
        ResetDisplayViewState();
        ResetGamepadMapViewState();
        ResetModViewState();
        SyncDetailSections();
        var requestedIdx = !string.IsNullOrEmpty(initialCardId) ? FindDetailSectionIndex(initialCardId) : -1;
        var savedCardId = LastDetailCardByGame.TryGetValue(game.Id, out var rememberedCard) ? rememberedCard : null;
        var rememberedIdx = savedCardId is not null ? FindDetailSectionIndex(savedCardId) : -1;
        _detailSection = requestedIdx >= 0 ? requestedIdx : (rememberedIdx >= 0 ? rememberedIdx : 0);
        if (!string.IsNullOrEmpty(CurrentDetailCardId)
            && !(_hideOverviewCard && string.Equals(savedCardId, GameLibraryCardIds.Overview, StringComparison.OrdinalIgnoreCase))
            && !(_heroGameRunning && string.Equals(savedCardId, GameLibraryCardIds.Mod, StringComparison.OrdinalIgnoreCase))
            && !(_hideOnlineCards && (string.Equals(savedCardId, GameLibraryCardIds.Save, StringComparison.OrdinalIgnoreCase)
                || string.Equals(savedCardId, GameLibraryCardIds.Trainer, StringComparison.OrdinalIgnoreCase))))
            LastDetailCardByGame[game.Id] = CurrentDetailCardId;
        var enterModBrowseDirectly = openModBrowse && !_heroGameRunning && CurrentDetailCardId == GameLibraryCardIds.Mod;
        if (enterModBrowseDirectly)
        {
            _modSubView = ModSubView.Browse;
            _modBrowseReturnToBigScreen = modBrowseReturnToBigScreen;
        }
        RefreshDetailContent();
        ApplyHeroRunningState(game, running: assumedRunning);
        if (enterModBrowseDirectly)
            EnsureModBrowseLoaded(game);
        if (animate)
        {
            SetDetailNavExpanded(false, animate: false);
            AnimateEnterDetailView(animate: true);
            SetDetailNavExpanded(true, animate: true, autoRetract: false);
        }
        else
        {
            AnimateEnterDetailView(animate: false);
            SetDetailNavExpanded(true, animate: false, autoRetract: false);
        }
        if (!_prewarmingGameDetail)
        {
            if (needsOnlineProbe)
                ScheduleBackgroundOnlineProbe(game, assumedRunning ? _lastSummonForeground : 0, assumedRunning);
            EnsureHeroWallpaper(game);
            EnsureMetadataDetails(game);
        }
        UpdateLibraryStatusVisibility();
    }

    private void EnsureHeroWallpaper(GameLibraryEntry game)
    {
        if (game.HeroPath is not null) return;
        var targetId = game.Id;
        GameLibraryScraper.EnqueueHero(game, () => DispatcherQueue.TryEnqueue(() =>
        {
            if (App.Main?.IsCurrentPage(this) != true) return;
            Reload();
            if (_game?.Id == targetId && !_saveSettingsOpen && !_optiSettingsOpen && !_gamepadMapEditorOpen && !IsModInSubView && CurrentDetailCardId != GameLibraryCardIds.Performance) RefreshDetailContent();
        }));
    }

    private void EnsureMetadataDetails(GameLibraryEntry game)
    {
        if (game.Metadata is { Developer.Length: > 0 } && game.Metadata.ControllerSupport is { Length: > 0 }) return;
        var targetId = game.Id;
        GameLibraryScraper.EnqueueDetails(game, () => DispatcherQueue.TryEnqueue(() =>
        {
            if (App.Main?.IsCurrentPage(this) != true) return;
            Reload();
            if (_game?.Id == targetId && _dialog is null && !_saveSettingsOpen && CurrentDetailCardId == GameLibraryCardIds.Overview) RefreshDetailContent();
        }));
    }

    internal void SwitchCard(int delta)
    {
        if (_dialog is not null || IsModWebModalOpen) return;
        if (_game is not null)
        {
            if (delta != 0 && _detailSections.Length > 1)
            {
                ShowDetailNavigationTemporarily();
                SwitchDetailSection((_detailSection + Math.Sign(delta) + _detailSections.Length) % _detailSections.Length, direction: Math.Sign(delta));
            }
            return;
        }

        var favoritesOnly = delta > 0;
        if (delta == 0 || favoritesOnly == _favoritesOnly) return;
        SelectLibraryTab(favoritesOnly);
        FocusLibrary();
    }

    private Control BuildOverview(StackPanel card, GameLibraryEntry game)
    {
        // 1. 无边框全出血长背景壁纸直接融入页面上方（左侧标题与信息，右侧成就在上/游玩在下，底部开始游戏）
        var primaryButton = BuildHeroBanner(card, game, out var heroAchievementBadge, out var heroAchievementText, out var playtimeInfo);

        // 下方内容区统一 16px 左右边距与响应式最大宽度，向上轻叠 24px 承接壁纸底部羽化尾段，彻底消除分界线
        var content = CreateDetailContentStack(subView: false, topOverlap: -24);

        // 2. 关于这款游戏（内嵌手柄支持、近两周游玩、本地空间占用、开发商速览标签 + 简介）
        if (!string.IsNullOrWhiteSpace(game.Description) || game.Metadata is not null
            || !string.IsNullOrWhiteSpace(game.InstallDirectory) || playtimeInfo.RecentTwoWeeksSeconds > 0)
            BuildAboutCard(content, game, playtimeInfo);

        // 3. 游戏成就（仅平台导入游戏显示，位于游戏新闻上方；手动添加的游戏不显示成就）
        if (game.IsPlatformGame)
            BuildAchievementsSection(content, game, heroAchievementBadge, heroAchievementText);

        // 4. 游戏新闻（平台游戏只拉对应平台官方新闻，非平台使用第三方源，最新排第一）
        BuildNewsSection(content, game);

        // 5. 游戏截图相册（聚合 Steam 本地截图与系统截图/录屏，支持横向翻看与大图预览）
        BuildScreenshotsSection(content, game);

        card.Children.Add(content);
        return primaryButton;
    }

    /// <summary>
    /// 创建真正融入页面背景的透明羽化宽屏壁纸层：
    /// 利用 CompositionMaskBrush 将壁纸底部平滑羽化至 0% 不透明度，无论主题深浅或磨砂玻璃背景都零接缝融合。
    /// </summary>
    private static Grid CreateSeamlessHeroBackdrop(string? heroPath, double minHeight, bool compact = false)
    {
        var host = new Grid { MinHeight = minHeight, IsHitTestVisible = false };
        if (heroPath is not null)
        {
            var surfaceHost = new Grid { IsHitTestVisible = false };
            LoadedImageSurface? surface = null;
            CompositionSurfaceBrush? imageBrush = null;
            CompositionLinearGradientBrush? maskBrush = null;
            CompositionMaskBrush? maskedBrush = null;
            SpriteVisual? sprite = null;

            void Mount()
            {
                if (sprite is not null || surfaceHost.ActualWidth <= 0 || surfaceHost.ActualHeight <= 0) return;
                try
                {
                    var compositor = ElementCompositionPreview.GetElementVisual(surfaceHost).Compositor;
                    surface = GameLibraryMediaCache.GetOrCreateHeroSurface(heroPath);
                    if (surface is null) return;
                    imageBrush = compositor.CreateSurfaceBrush(surface);
                    imageBrush.Stretch = CompositionStretch.UniformToFill;
                    imageBrush.HorizontalAlignmentRatio = 0.5f;
                    imageBrush.VerticalAlignmentRatio = compact ? 0.35f : 0.28f;

                    maskBrush = compositor.CreateLinearGradientBrush();
                    maskBrush.MappingMode = CompositionMappingMode.Relative;
                    maskBrush.StartPoint = new Vector2(0f, 0f);
                    maskBrush.EndPoint = new Vector2(0f, 1f);
                    // 多段平滑缓出羽化曲线：末段斜率趋近于 0，消除线性折点造成的马赫带与硬边
                    if (compact)
                    {
                        maskBrush.ColorStops.Add(compositor.CreateColorGradientStop(0.00f, Color.FromArgb(238, 255, 255, 255)));
                        maskBrush.ColorStops.Add(compositor.CreateColorGradientStop(0.16f, Color.FromArgb(228, 255, 255, 255)));
                        maskBrush.ColorStops.Add(compositor.CreateColorGradientStop(0.32f, Color.FromArgb(196, 255, 255, 255)));
                        maskBrush.ColorStops.Add(compositor.CreateColorGradientStop(0.46f, Color.FromArgb(150, 255, 255, 255)));
                        maskBrush.ColorStops.Add(compositor.CreateColorGradientStop(0.60f, Color.FromArgb(96, 255, 255, 255)));
                        maskBrush.ColorStops.Add(compositor.CreateColorGradientStop(0.72f, Color.FromArgb(50, 255, 255, 255)));
                        maskBrush.ColorStops.Add(compositor.CreateColorGradientStop(0.83f, Color.FromArgb(20, 255, 255, 255)));
                        maskBrush.ColorStops.Add(compositor.CreateColorGradientStop(0.92f, Color.FromArgb(5, 255, 255, 255)));
                        maskBrush.ColorStops.Add(compositor.CreateColorGradientStop(1.00f, Color.FromArgb(0, 255, 255, 255)));
                    }
                    else
                    {
                        maskBrush.ColorStops.Add(compositor.CreateColorGradientStop(0.00f, Color.FromArgb(255, 255, 255, 255)));
                        maskBrush.ColorStops.Add(compositor.CreateColorGradientStop(0.18f, Color.FromArgb(255, 255, 255, 255)));
                        maskBrush.ColorStops.Add(compositor.CreateColorGradientStop(0.34f, Color.FromArgb(244, 255, 255, 255)));
                        maskBrush.ColorStops.Add(compositor.CreateColorGradientStop(0.48f, Color.FromArgb(216, 255, 255, 255)));
                        maskBrush.ColorStops.Add(compositor.CreateColorGradientStop(0.60f, Color.FromArgb(170, 255, 255, 255)));
                        maskBrush.ColorStops.Add(compositor.CreateColorGradientStop(0.71f, Color.FromArgb(114, 255, 255, 255)));
                        maskBrush.ColorStops.Add(compositor.CreateColorGradientStop(0.80f, Color.FromArgb(64, 255, 255, 255)));
                        maskBrush.ColorStops.Add(compositor.CreateColorGradientStop(0.88f, Color.FromArgb(28, 255, 255, 255)));
                        maskBrush.ColorStops.Add(compositor.CreateColorGradientStop(0.94f, Color.FromArgb(9, 255, 255, 255)));
                        maskBrush.ColorStops.Add(compositor.CreateColorGradientStop(1.00f, Color.FromArgb(0, 255, 255, 255)));
                    }

                    maskedBrush = compositor.CreateMaskBrush();
                    maskedBrush.Source = imageBrush;
                    maskedBrush.Mask = maskBrush;

                    sprite = compositor.CreateSpriteVisual();
                    sprite.Brush = maskedBrush;
                    sprite.Size = new Vector2((float)surfaceHost.ActualWidth, (float)surfaceHost.ActualHeight);
                    ElementCompositionPreview.SetElementChildVisual(surfaceHost, sprite);
                }
                catch { }
            }

            surfaceHost.Loaded += (_, _) => Mount();
            surfaceHost.SizeChanged += (_, e) =>
            {
                if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;
                if (sprite is null) Mount();
                if (sprite is not null) sprite.Size = new Vector2((float)e.NewSize.Width, (float)e.NewSize.Height);
            };
            surfaceHost.Unloaded += (_, _) =>
            {
                ElementCompositionPreview.SetElementChildVisual(surfaceHost, null);
                sprite?.Dispose(); sprite = null;
                maskedBrush?.Dispose(); maskedBrush = null;
                maskBrush?.Dispose(); maskBrush = null;
                imageBrush?.Dispose(); imageBrush = null;
                surface = null; // 共享 Hero 纹理交由 GameLibraryMediaCache 统一复用与 LRU 回收
            };
            host.Children.Add(surfaceHost);

            // 轻柔文字承托暗纱：透明度严格与底图羽化曲线同步衰减，杜绝中下段发黑“横带”
            var scrimBrush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            if (compact)
            {
                scrimBrush.GradientStops.Add(new GradientStop { Offset = 0.00, Color = Color.FromArgb(36, 10, 13, 20) });
                scrimBrush.GradientStops.Add(new GradientStop { Offset = 0.22, Color = Color.FromArgb(72, 10, 13, 20) });
                scrimBrush.GradientStops.Add(new GradientStop { Offset = 0.42, Color = Color.FromArgb(112, 10, 13, 20) });
                scrimBrush.GradientStops.Add(new GradientStop { Offset = 0.58, Color = Color.FromArgb(76, 10, 13, 20) });
                scrimBrush.GradientStops.Add(new GradientStop { Offset = 0.74, Color = Color.FromArgb(28, 10, 13, 20) });
                scrimBrush.GradientStops.Add(new GradientStop { Offset = 0.88, Color = Color.FromArgb(6, 10, 13, 20) });
                scrimBrush.GradientStops.Add(new GradientStop { Offset = 1.00, Color = Color.FromArgb(0, 10, 13, 20) });
            }
            else
            {
                scrimBrush.GradientStops.Add(new GradientStop { Offset = 0.00, Color = Color.FromArgb(20, 10, 13, 20) });
                scrimBrush.GradientStops.Add(new GradientStop { Offset = 0.24, Color = Color.FromArgb(30, 10, 13, 20) });
                scrimBrush.GradientStops.Add(new GradientStop { Offset = 0.44, Color = Color.FromArgb(70, 10, 13, 20) });
                scrimBrush.GradientStops.Add(new GradientStop { Offset = 0.60, Color = Color.FromArgb(104, 10, 13, 20) });
                scrimBrush.GradientStops.Add(new GradientStop { Offset = 0.73, Color = Color.FromArgb(74, 10, 13, 20) });
                scrimBrush.GradientStops.Add(new GradientStop { Offset = 0.84, Color = Color.FromArgb(32, 10, 13, 20) });
                scrimBrush.GradientStops.Add(new GradientStop { Offset = 0.92, Color = Color.FromArgb(9, 10, 13, 20) });
                scrimBrush.GradientStops.Add(new GradientStop { Offset = 1.00, Color = Color.FromArgb(0, 10, 13, 20) });
            }
            host.Children.Add(new Border
            {
                IsHitTestVisible = false,
                Background = scrimBrush
            });
        }
        else
        {
            // 无壁纸时的柔和强调色顶部氛围晕染，同样采用平滑缓出曲线归零融入背景
            var accent = LauncherPageTheme.Accent.Color;
            host.Children.Add(new Border
            {
                IsHitTestVisible = false,
                Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(54, accent.R, accent.G, accent.B) },
                        new GradientStop { Offset = 0.22, Color = Color.FromArgb(42, accent.R, accent.G, accent.B) },
                        new GradientStop { Offset = 0.45, Color = Color.FromArgb(24, accent.R, accent.G, accent.B) },
                        new GradientStop { Offset = 0.68, Color = Color.FromArgb(10, accent.R, accent.G, accent.B) },
                        new GradientStop { Offset = 0.86, Color = Color.FromArgb(3, accent.R, accent.G, accent.B) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0, accent.R, accent.G, accent.B) }
                    }
                }
            });
        }
        return host;
    }

    private Control BuildHeroBanner(
        StackPanel parent,
        GameLibraryEntry game,
        out Border? heroAchievementBadge,
        out TextBlock? heroAchievementText,
        out GamePlaytimeInfo playtimeInfo)
    {
        var heroPath = game.HeroPath;
        var hasHero = heroPath is not null;
        var isLoadingHero = !hasHero && GameLibraryScraper.IsHeroPending(game.Id);
        var lightNoHero = !hasHero && LauncherAppearance.UsesLightPages(SettingsService.Current.TileTheme);

        var hero = new Grid { MinHeight = 250 };
        hero.Children.Add(CreateSeamlessHeroBackdrop(heroPath, minHeight: 250));

        // 后台补刮壁纸时的轻提示（仅拉取中显示）
        if (isLoadingHero)
        {
            hero.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(16, 12, 0, 0),
                Padding = new Thickness(9, 3.5, 9, 3.5),
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.FromArgb(120, 10, 13, 20)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(42, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = "正在获取背景壁纸…",
                    FontSize = 10.5,
                    Foreground = new SolidColorBrush(Color.FromArgb(228, 240, 244, 250))
                }
            });
        }

        // 前景文字与操作区：无任何外框，直接融在壁纸羽化过渡带里
        var primaryInk = lightNoHero ? LauncherPageTheme.Ink : new SolidColorBrush(Microsoft.UI.Colors.White);
        var secondaryInk = lightNoHero ? LauncherPageTheme.MutedInk : new SolidColorBrush(Color.FromArgb(216, 232, 240, 250));
        var quietInk = lightNoHero ? LauncherPageTheme.MutedInk : new SolidColorBrush(Color.FromArgb(184, 214, 224, 238));

        var overlay = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MaxWidth = DetailContentMaxWidth,
            Padding = new Thickness(16, 56, 16, 30),
            Spacing = 8
        };

        // 顶部左右两栏：左侧为标题与游戏信息，右侧底部对齐展示游玩时间与平台成就总数
        var headerGrid = new Grid { ColumnSpacing = 12 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftInfo = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Bottom };

        // 1) 融于画面的大标题（+ 淡雅原名）
        var titleBlock = new StackPanel { Spacing = 1 };
        titleBlock.Children.Add(new TextBlock
        {
            Text = game.DisplayName,
            FontSize = 23,
            FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = primaryInk
        });
        var originalName = game.Metadata?.OriginalName;
        if (!string.IsNullOrWhiteSpace(originalName)
            && !string.Equals(originalName.Trim(), game.DisplayName.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            titleBlock.Children.Add(new TextBlock
            {
                Text = originalName,
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = quietInk
            });
        }
        leftInfo.Children.Add(titleBlock);

        // 2) 精简融洽的内联游戏信息（一个柔雾平台微标 + 干净排版文字）
        var infoStack = new StackPanel { Spacing = 4 };
        var metaRow = new GameLibraryWrapPanel();
        metaRow.Children.Add(new Border
        {
            Margin = new Thickness(0, 0, 8, 2),
            Padding = new Thickness(7, 1.5, 7, 1.5),
            CornerRadius = new CornerRadius(5),
            Background = lightNoHero ? LauncherPageTheme.AccentTint : new SolidColorBrush(Color.FromArgb(52, 255, 255, 255)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(game.Platform) ? "本地游戏" : ShortPlatformLabel(game.Platform),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = primaryInk
            }
        });
        var metaDetails = string.Join("  ·  ", new[] { game.Metadata?.Year, game.Metadata?.Genre }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        if (metaDetails.Length > 0)
        {
            metaRow.Children.Add(new TextBlock
            {
                Text = metaDetails,
                FontSize = 12,
                Foreground = secondaryInk,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 1, 0, 2)
            });
        }
        infoStack.Children.Add(metaRow);

        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        var statusDot = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 6, Height = 6,
            Fill = game.IsAvailable ? LauncherPageTheme.Success : LauncherPageTheme.Warning,
            VerticalAlignment = VerticalAlignment.Center
        };
        statusRow.Children.Add(statusDot);
        var statusText = new TextBlock
        {
            Text = game.IsAvailable ? "可启动" : game.UnavailableLabel,
            FontSize = 11.5,
            Foreground = quietInk,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        statusRow.Children.Add(statusText);
        _heroStatusDot = statusDot;
        _heroStatusText = statusText;
        infoStack.Children.Add(statusRow);
        leftInfo.Children.Add(infoStack);
        headerGrid.Children.Add(leftInfo);

        // 2.5) 壁纸右侧统计区：成就在上、游玩时间在下（非平台游戏不显示成就）
        playtimeInfo = GameLibraryPlatformDataService.GetPlaytime(game);
        var playtimeLabel = playtimeInfo.TotalSeconds > 0
            ? $"游玩 {GameLibraryPlatformDataService.FormatPlaytime(playtimeInfo.TotalSeconds)}"
            : "尚未游玩";

        var statPillBg = lightNoHero ? LauncherPageTheme.Surface : new SolidColorBrush(Color.FromArgb(124, 10, 14, 22));
        var statPillBorder = lightNoHero ? LauncherPageTheme.Border : new SolidColorBrush(Color.FromArgb(56, 255, 255, 255));

        var heroStatsCol = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom
        };

        heroAchievementBadge = null;
        heroAchievementText = null;
        if (game.IsPlatformGame)
        {
            var achText = new TextBlock
            {
                Text = "",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = primaryInk,
                VerticalAlignment = VerticalAlignment.Center
            };
            var achPill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                Padding = new Thickness(9, 4, 10, 4),
                CornerRadius = new CornerRadius(7),
                Background = statPillBg,
                BorderBrush = statPillBorder,
                BorderThickness = new Thickness(1),
                Visibility = Visibility.Collapsed,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    Children =
                    {
                        new FontIcon
                        {
                            Glyph = "\uE735",
                            FontSize = 11.5,
                            Foreground = AchievementGoldBrush,
                            VerticalAlignment = VerticalAlignment.Center
                        },
                        achText
                    }
                }
            };
            if (GameLibraryPlatformDataService.TryGetCachedAchievements(game.Id, out var cachedAch)
                && cachedAch.TotalCount > 0)
            {
                achText.Text = $"成就 {cachedAch.UnlockedCount} / {cachedAch.TotalCount}";
                achPill.Visibility = Visibility.Visible;
            }
            heroStatsCol.Children.Add(achPill);
            heroAchievementBadge = achPill;
            heroAchievementText = achText;
        }

        var playtimePill = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(9, 4, 10, 4),
            CornerRadius = new CornerRadius(7),
            Background = statPillBg,
            BorderBrush = statPillBorder,
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new FontIcon
                    {
                        Glyph = "\uE823",
                        FontSize = 11.5,
                        Foreground = lightNoHero ? LauncherPageTheme.Accent : new SolidColorBrush(Color.FromArgb(236, 152, 214, 255)),
                        VerticalAlignment = VerticalAlignment.Center
                    },
                    new TextBlock
                    {
                        Text = playtimeLabel,
                        FontSize = 11.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = primaryInk,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            }
        };
        var playtimeSourceTip = playtimeInfo.FromPlatform
            ? $"来源：{playtimeInfo.SourceLabel} 游玩记录"
            : "由 GameLocker 自动记录本地游玩时长";
        var recentTip = playtimeInfo.RecentTwoWeeksSeconds > 0
            ? $"近两周 {GameLibraryPlatformDataService.FormatPlaytime(playtimeInfo.RecentTwoWeeksSeconds)} · {playtimeSourceTip}"
            : playtimeSourceTip;
        ToolTipService.SetToolTip(playtimePill, recentTip);
        heroStatsCol.Children.Add(playtimePill);
        Grid.SetColumn(heroStatsCol, 1);
        headerGrid.Children.Add(heroStatsCol);
        overlay.Children.Add(headerGrid);

        // 3) 融洽柔和的主操作条（光泽渐变「开始游戏」+ 半透明玻璃感「♥」「⚙」）
        var actionBar = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 3, 0, 0) };
        actionBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actionBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actionBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var playButton = HeroLaunchButton(
            game.IsAvailable ? "开始游戏" : "定位启动入口",
            game.IsAvailable ? "\uE768" : "\uE8DA",
            async () =>
            {
                if (_heroGameRunning) await ToggleDetailPauseAsync(game);
                else if (game.IsAvailable) await LaunchAsync(game);
                else await RepairAsync(game);
            },
            out var playGlyph,
            out var playLabel,
            warning: !game.IsAvailable);
        _heroActionButton = playButton;
        _heroActionGlyph = playGlyph;
        _heroActionLabel = playLabel;
        _lastHeroRunVisualKey = null;
        var actions = new Grid();
        actions.ColumnDefinitions.Add(new ColumnDefinition());
        _heroCloseColumn = new ColumnDefinition { Width = new GridLength(0) };
        actions.ColumnDefinitions.Add(_heroCloseColumn);
        actions.Children.Add(playButton);
        var close = HeroLaunchButton("关闭游戏", "\uE711", () => StopGameAsync(game), out var closeGlyph, out var closeLabel);
        close.Visibility = Visibility.Collapsed;
        close.Margin = new Thickness(4, 0, 0, 0);
        _heroCloseButton = close;
        _heroCloseGlyph = closeGlyph;
        _heroCloseLabel = closeLabel;
        ApplyHeroCloseButtonStyle(close, closeGlyph, closeLabel);
        if (_heroGameRunning && _game?.Id == game.Id)
            ApplyHeroRunningState(game, true);
        Grid.SetColumn(close, 1);
        actions.Children.Add(close);
        actionBar.Children.Add(actions);

        var favoriteBtn = HeroGlassIconButton(
            game.Favorite ? "\uEB52" : "\uEB51",
            game.Favorite ? "取消喜欢" : "喜欢游戏",
            () => ChangeGame(game, item => item with { Favorite = !item.Favorite }),
            highlight: game.Favorite,
            highlightBrush: FavoriteHeartBrush,
            lightSurface: lightNoHero);
        Grid.SetColumn(favoriteBtn, 1);
        actionBar.Children.Add(favoriteBtn);

        var manageBtn = HeroGlassIconButton(
            "\uE9E9",
            "安装与管理",
            () => OpenManageDialogAsync(game),
            lightSurface: lightNoHero);
        Grid.SetColumn(manageBtn, 2);
        actionBar.Children.Add(manageBtn);

        overlay.Children.Add(actionBar);
        hero.Children.Add(overlay);

        parent.Children.Add(hero);
        StartDetailRunStateMonitor(game);
        return playButton;
    }

    private Button HeroLaunchButton(string label, string glyph, Func<Task> action,
        out FontIcon glyphIcon, out TextBlock labelBlock, bool warning = false)
    {
        glyphIcon = new FontIcon { Glyph = glyph, FontSize = 13.5 };
        labelBlock = new TextBlock { Text = label, FontSize = 14, FontWeight = FontWeights.SemiBold };
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { glyphIcon, labelBlock }
        };
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinHeight = 40,
            Padding = new Thickness(6, 7, 6, 7),
            CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(SettingsService.Current.TileTheme, 10)),
            Background = CreateHeroLaunchBrush(warning: warning, running: false),
            Foreground = warning ? LauncherPageTheme.Warning : LauncherPageTheme.OnAccent,
            BorderBrush = warning ? LauncherPageTheme.Warning : new SolidColorBrush(Color.FromArgb(84, 255, 255, 255)),
            BorderThickness = new Thickness(1)
        };
        AutomationProperties.SetName(button, label);
        BindAsyncAction(button, action);
        return button;
    }

    private static Brush CreateHeroLaunchBrush(bool warning, bool running)
    {
        if (running)
        {
            return new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0.0, Color = Color.FromArgb(238, 220, 53, 69) },
                    new GradientStop { Offset = 1.0, Color = Color.FromArgb(204, 185, 28, 28) }
                }
            };
        }
        if (warning)
        {
            return new SolidColorBrush(Color.FromArgb(64,
                LauncherPageTheme.Warning.Color.R,
                LauncherPageTheme.Warning.Color.G,
                LauncherPageTheme.Warning.Color.B));
        }
        var accent = LauncherPageTheme.Accent.Color;
        return new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop { Offset = 0.0, Color = Color.FromArgb(236, accent.R, accent.G, accent.B) },
                new GradientStop { Offset = 1.0, Color = Color.FromArgb(196, accent.R, accent.G, accent.B) }
            }
        };
    }

    /// <summary>
    /// 为「关闭游戏」按钮应用按主题适配的高对比度样式：
    /// 绯红暗刃 / 波普漫画 / 暖纸等红系强调色主题下，避开与左侧主操作键同色撞红，
    /// 改用深曜黑底 + 暖琥珀余烬描边与图标，一眼区分主次与危险操作。
    /// </summary>
    private void ApplyHeroCloseButtonStyle(Button close, FontIcon? glyph, TextBlock? label)
    {
        var theme = SettingsService.Current.TileTheme;
        Brush bg;
        Brush restBorder;
        Brush focusBorder;
        Brush glyphBrush;
        Brush labelBrush;
        Thickness borderThickness;

        switch (theme)
        {
            case TileTheme.CrimsonObsidian:
                bg = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.0, Color = Color.FromArgb(0xEA, 26, 23, 36) },
                        new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xF5, 14, 13, 22) }
                    }
                };
                restBorder = new SolidColorBrush(Color.FromArgb(216, 255, 155, 84));
                focusBorder = new SolidColorBrush(Color.FromArgb(255, 255, 186, 118));
                glyphBrush = new SolidColorBrush(Color.FromArgb(255, 255, 168, 92));
                labelBrush = new SolidColorBrush(Color.FromArgb(255, 255, 246, 238));
                borderThickness = new Thickness(1.2);
                break;

            case TileTheme.PopComic:
                bg = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.0, Color = Color.FromArgb(0xF2, 30, 33, 43) },
                        new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xF8, 18, 20, 27) }
                    }
                };
                restBorder = new SolidColorBrush(Color.FromArgb(230, 255, 214, 89));
                focusBorder = new SolidColorBrush(Color.FromArgb(255, 255, 232, 128));
                glyphBrush = new SolidColorBrush(Color.FromArgb(255, 255, 224, 102));
                labelBrush = new SolidColorBrush(Microsoft.UI.Colors.White);
                borderThickness = new Thickness(1.5);
                break;

            case TileTheme.WarmPaper:
                bg = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.0, Color = Color.FromArgb(0xEA, 40, 30, 24) },
                        new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xF5, 27, 20, 16) }
                    }
                };
                restBorder = new SolidColorBrush(Color.FromArgb(216, 255, 168, 92));
                focusBorder = new SolidColorBrush(Color.FromArgb(255, 255, 196, 128));
                glyphBrush = new SolidColorBrush(Color.FromArgb(255, 255, 184, 112));
                labelBrush = new SolidColorBrush(Color.FromArgb(255, 255, 248, 240));
                borderThickness = new Thickness(1.2);
                break;

            default:
                bg = CreateHeroLaunchBrush(warning: false, running: true);
                restBorder = new SolidColorBrush(Color.FromArgb(110, 255, 168, 174));
                focusBorder = LauncherPageTheme.Accent;
                glyphBrush = new SolidColorBrush(Microsoft.UI.Colors.White);
                labelBrush = new SolidColorBrush(Microsoft.UI.Colors.White);
                borderThickness = new Thickness(1);
                break;
        }

        close.Background = bg;
        close.Foreground = labelBrush;
        if (glyph is not null) glyph.Foreground = glyphBrush;
        if (label is not null) label.Foreground = labelBrush;
        RestControlBorders.Remove(close);
        RestControlBorders.Add(close, new RestBorder(restBorder, borderThickness));
        close.BorderThickness = borderThickness;
        close.BorderBrush = ReferenceEquals(_detailCursor, close) ? focusBorder : restBorder;
    }

    private void StartDetailRunStateMonitor(GameLibraryEntry game)
    {
        if (_prewarmingGameDetail) return;
        if (_deferSummonWork)
        {
            _pendingRunStateMonitorGame = game;
            return;
        }
        _pendingRunStateMonitorGame = null;
        if (_detailRunStateTimer is null)
        {
            _detailRunStateTimer = DispatcherQueue.CreateTimer();
            _detailRunStateTimer.Interval = TimeSpan.FromMilliseconds(1200);
            _detailRunStateTimer.Tick += (_, _) =>
            {
                if (!IsLoaded || App.Main?.IsShown != true) return;
                if (_game is { } current) _ = RefreshHeroRunningStateAsync(current);
            };
        }
        _detailRunStateTimer.Start();
        _ = RefreshHeroRunningStateAsync(game);
    }

    private void StopDetailRunStateMonitor() => _detailRunStateTimer?.Stop();

    private static readonly SolidColorBrush HeroRunningGreenBrush = new(Color.FromArgb(255, 34, 197, 94));
    private static readonly SolidColorBrush HeroActionRestBorderBrush = new(Color.FromArgb(84, 255, 255, 255));
    private (Guid GameId, bool Running, bool Paused, bool Launching, bool Closing, bool Available, Models.TileTheme Theme, Button? ActionBtn)? _lastHeroRunVisualKey;

    /// <summary>当前卡片的游戏是否正在运行：优先用运行态轮询结果，未命中时再即时确认一次。</summary>
    private bool IsDetailGameRunning(GameLibraryEntry game)
    {
        if (_heroGameRunning || ForegroundWatcherService.AutomaticPause?.GameId == game.Id) return true;
        try { return LaunchService.IsLibraryGameRunning(game); }
        catch { return false; }
    }

    private async Task RefreshHeroRunningStateAsync(GameLibraryEntry game)
    {
        if (_runStateCheckBusy || _closingGame || _game?.Id != game.Id || !IsLoaded || App.Main?.IsShown != true) return;
        _runStateCheckBusy = true;
        try
        {
            var running = ForegroundWatcherService.AutomaticPause?.GameId == game.Id
                || await Task.Run(() => LaunchService.IsLibraryGameRunning(game));
            if (_closingGame || _game?.Id != game.Id) return;
            if (running) _launchGraceUntilMs = 0;
            var wasRunning = _heroGameRunning;
            ApplyHeroRunningState(game, running);
            if (wasRunning != running)
                _syncMapRunningVisual?.Invoke(running);
            if (wasRunning && !running)
            {
                // 游戏刚退出时刷新本地成就缓存，便于下次查看最新进度
                GameLibraryPlatformDataService.InvalidateAchievements(game.Id);
            }
        }
        catch { }
        finally { _runStateCheckBusy = false; }
    }

    internal void RefreshPauseState()
    {
        if (_game is { } game && !_closingGame) ApplyHeroRunningState(game, _heroGameRunning);
    }

    private void ApplyHeroRunningState(GameLibraryEntry game, bool running)
    {
        var paused = ForegroundWatcherService.AutomaticPause?.GameId == game.Id;
        running |= paused;
        var wasRunning = _heroGameRunning;
        _heroGameRunning = running;
        if (wasRunning != running && _game?.Id == game.Id)
        {
            if (running) ResetModViewState();
            if (SyncDetailSections()) RefreshDetailContent();
        }
        UpdateDetailBackHint();
        var launching = !running && (_launching || Environment.TickCount64 < _launchGraceUntilMs);
        var visualKey = (game.Id, running, paused, launching, _closingGame, game.IsAvailable, SettingsService.Current.TileTheme, _heroActionButton);
        if (_lastHeroRunVisualKey == visualKey) return;
        _lastHeroRunVisualKey = visualKey;

        if (_heroStatusDot is { } dot)
        {
            dot.Fill = paused ? LauncherPageTheme.Warning : running
                ? HeroRunningGreenBrush
                : launching ? LauncherPageTheme.Accent
                : (game.IsAvailable ? LauncherPageTheme.Success : LauncherPageTheme.Warning);
        }
        if (_heroStatusText is { } statusText)
        {
            statusText.Text = _closingGame ? "关闭中"
                : paused ? "已暂停"
                : running ? "已运行"
                : launching ? "启动中"
                : (game.IsAvailable ? "可启动" : game.UnavailableLabel);
        }
        if (_heroActionButton is { } btn && _heroActionGlyph is { } glyph && _heroActionLabel is { } label)
        {
            var warning = !running && !launching && !game.IsAvailable;
            if (_heroCloseButton is { } close && _heroCloseColumn is { } column)
            {
                if (!running && ReferenceEquals(_detailCursor, close)) SetDetailCursor(btn, scrollIntoView: false);
                column.Width = running ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
                btn.Margin = running ? new Thickness(0, 0, 4, 0) : new Thickness(0);
                close.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
                close.IsEnabled = btn.IsEnabled = !_closingGame;
                ApplyHeroCloseButtonStyle(close, _heroCloseGlyph, _heroCloseLabel);
            }
            glyph.Glyph = running ? (paused ? "\uE768" : "\uE769") : (game.IsAvailable ? "\uE768" : "\uE8DA");
            label.Text = paused ? "恢复游戏"
                : running ? "暂停游戏"
                : launching ? "正在启动…"
                : (game.IsAvailable ? "开始游戏" : "定位启动入口");
            btn.Background = CreateHeroLaunchBrush(warning, running: false);
            btn.Foreground = warning ? LauncherPageTheme.Warning : LauncherPageTheme.OnAccent;
            var restBorder = warning ? LauncherPageTheme.Warning : HeroActionRestBorderBrush;
            RestControlBorders.Remove(btn);
            RestControlBorders.Add(btn, new RestBorder(restBorder, new Thickness(1)));
            btn.BorderBrush = ReferenceEquals(_detailCursor, btn) ? LauncherPageTheme.Accent : restBorder;
            AutomationProperties.SetName(btn, label.Text);
            if (ReferenceEquals(_detailCursor, btn))
                UpdateDetailActionHint(btn);
        }
    }

    private async Task ToggleDetailPauseAsync(GameLibraryEntry game)
    {
        if (_closingGame || _checkingPause || App.Main is not { } main) return;
        if (ForegroundWatcherService.AutomaticPause is { } pause)
        {
            if (pause.GameId == game.Id) main.ResumePausedGame(pause);
            else SetStatus("请先恢复已暂停的游戏。");
            return;
        }
        _checkingPause = true;
        try
        {
            if (!_manualPauseConfirmed && !SettingsService.Current.PauseGameOnSummon)
            {
                if (await ShowConfirmDialogAsync("暂停游戏？", "暂停会挂起游戏进程。请先保存进度，避免在联网对战、反作弊或读写存档时使用。",
                    "暂停游戏", tone: DialogTone.Warning, badgeText: "仅建议离线单机使用") != ContentDialogResult.Primary) return;
                _manualPauseConfirmed = true;
            }
            var games = _games.ToArray();
            var target = await Task.Run(() => LaunchService.FindDetailPauseTarget(games, game.Id));
            if (_closingGame || _game?.Id != game.Id || !main.IsCurrentPage(this) || !main.IsLauncherForeground) return;
            if (target is null)
            {
                SetStatus("没有找到可暂停的游戏窗口，请先将游戏切回前台再呼出卡包。");
                return;
            }
            if (target.IsOnline)
            {
                if (await ShowConfirmDialogAsync(
                    "检测到联网 / 反作弊游戏",
                    $"该游戏已识别为联网或反作弊保护游戏（{target.OnlineReason ?? "联网模式"}）。强制挂起进程可能导致断线或触发反作弊限制，确定仍要手动暂停吗？",
                    "仍然暂停", tone: DialogTone.Warning, badgeText: "不建议暂停联网游戏") != ContentDialogResult.Primary)
                    return;
            }
            if (!main.PauseFromDetail(target)) SetStatus("未能暂停游戏，请检查游戏窗口和运行权限。");
        }
        finally { _checkingPause = false; }
    }

    private async Task StopGameAsync(GameLibraryEntry game)
    {
        if (_closingGame || _checkingPause || !_heroGameRunning) return;
        _closingGame = true;
        _launchGraceUntilMs = 0;
        SetStatus(null);
        StopDetailRunStateMonitor();
        var stopped = false;
        string? stopError = null;
        var bigScreenClose = IsBigScreenMode && App.Main is not null;
        if (bigScreenClose)
        {
            // 全屏模式下立即拉起退出遮罩并同步隐藏卡包（无滑出动画、不抢焦），避免关闭期间或结束后卡包再次浮出。
            App.Main!.BeginBigScreenGameClose(this, game);
        }
        else
        {
            ApplyHeroRunningState(game, running: true);
        }
        try
        {
            // 先让游戏线程恢复，才能处理正常关闭请求并保存进度。
            if (!bigScreenClose && ForegroundWatcherService.AutomaticPause?.GameId == game.Id)
                App.Main?.ReleasePanelPause();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(14));
            stopped = await Task.Run(() => LaunchService.StopLibraryGameAsync(game, timeout.Token));
        }
        catch (OperationCanceledException)
        {
            try { stopped = await Task.Run(() => !LaunchService.IsLibraryGameRunning(game)); }
            catch { stopped = false; }
        }
        catch (Exception error)
        {
            try { stopped = await Task.Run(() => !LaunchService.IsLibraryGameRunning(game)); }
            catch { stopped = false; }
            if (!stopped) stopError = error.Message;
        }

        if (bigScreenClose)
        {
            if (stopped)
            {
                GameLibraryPlatformDataService.InvalidateAchievements(game.Id);
                if (_game?.Id == game.Id) _heroGameRunning = false;
            }
            _closingGame = false;
            App.Main?.CompleteBigScreenGameClose(game, stopped, stopError);
            return;
        }

        try
        {
            if (_game?.Id != game.Id) return;
            GameLibraryPlatformDataService.InvalidateAchievements(game.Id);
            _closingGame = false;
            ApplyHeroRunningState(game, running: !stopped);
            if (!stopped)
            {
                SetStatus(string.IsNullOrWhiteSpace(stopError)
                    ? $"未能完全关闭 {game.DisplayName}，请检查游戏窗口。"
                    : $"关闭游戏失败：{stopError}");
            }
        }
        finally
        {
            _closingGame = false;
            if (_game?.Id == game.Id) StartDetailRunStateMonitor(game);
        }
    }

    private Grid BuildCompactHeroStrip(GameLibraryEntry game)
    {
        var heroPath = game.HeroPath;
        var lightNoHero = heroPath is null && LauncherAppearance.UsesLightPages(SettingsService.Current.TileTheme);
        // 116px 羽化跑道：标题停在上方 72px，下方 44px 平滑羽化并自然延伸到内容卡片后方
        var strip = new Grid { Height = 116 };
        strip.Children.Add(CreateSeamlessHeroBackdrop(heroPath, minHeight: 116, compact: true));

        strip.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MaxWidth = DetailContentMaxWidth,
            VerticalAlignment = VerticalAlignment.Bottom,
            Padding = new Thickness(16, 10, 16, 44),
            Child = new TextBlock
            {
                Text = game.DisplayName,
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                FontFamily = GameThemeVisuals.HeadingFont(SettingsService.Current.TileTheme),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
                Foreground = lightNoHero ? LauncherPageTheme.Ink : new SolidColorBrush(Microsoft.UI.Colors.White)
            }
        });
        return strip;
    }

    private Button HeroGlassIconButton(string glyph, string label, Func<Task> action,
        bool highlight = false, Brush? highlightBrush = null, bool lightSurface = false)
    {
        var activeBrush = highlightBrush ?? LauncherPageTheme.Accent;
        var activeColor = activeBrush is SolidColorBrush sb ? sb.Color : LauncherPageTheme.Accent.Color;
        Brush bg = highlight
            ? new SolidColorBrush(Color.FromArgb(lightSurface ? (byte)0x28 : (byte)0x48, activeColor.R, activeColor.G, activeColor.B))
            : lightSurface ? LauncherPageTheme.Surface : new SolidColorBrush(Color.FromArgb(76, 12, 16, 24));
        Brush border = highlight
            ? activeBrush
            : lightSurface ? LauncherPageTheme.Border : new SolidColorBrush(Color.FromArgb(62, 255, 255, 255));
        Brush fg = highlight
            ? activeBrush
            : lightSurface ? LauncherPageTheme.Ink : new SolidColorBrush(Color.FromArgb(242, 255, 255, 255));

        var button = new Button
        {
            Width = 40,
            Height = 40,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(SettingsService.Current.TileTheme, 10)),
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            Content = new FontIcon
            {
                Glyph = glyph,
                FontSize = 16,
                Foreground = fg
            }
        };
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
        BindAsyncAction(button, action);
        return button;
    }

    private void BuildAchievementsSection(
        StackPanel parent,
        GameLibraryEntry game,
        Border? heroAchievementBadge,
        TextBlock? heroAchievementText)
    {
        var section = new StackPanel { Spacing = 8 };
        section.Children.Add(CreateSectionHeader("游戏成就", "\uE734"));

        var achievementsHost = new StackPanel { Spacing = 8 };
        section.Children.Add(achievementsHost);
        parent.Children.Add(section);

        if (GameLibraryPlatformDataService.TryGetCachedAchievements(game.Id, out var cached))
            RenderAchievements(achievementsHost, game, cached, heroAchievementBadge, heroAchievementText);
        else
            EnqueueOverviewLoad(() => _ = LoadAchievementsAsync(
                game, achievementsHost, heroAchievementBadge, heroAchievementText, forceRefresh: false));
    }

    private async Task LoadAchievementsAsync(
        GameLibraryEntry game,
        StackPanel host,
        Border? heroAchievementBadge,
        TextBlock? heroAchievementText,
        bool forceRefresh)
    {
        CancelAchievementsFetch();
        var cancelCts = new CancellationTokenSource();
        _achievementsCts = cancelCts;
        var cancelToken = cancelCts.Token;
        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancelToken, timeoutCts.Token);

        var loadingGold = LauncherPageTheme.ReadableStatus(AchievementGoldBrush);
        host.Children.Clear();
        host.Children.Add(CreateDetailCard(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new FontIcon { Glyph = "\uE735", FontSize = 13, Foreground = loadingGold, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = "正在读取平台成就数据…", FontSize = 12, Foreground = LauncherPageTheme.MutedInk, VerticalAlignment = VerticalAlignment.Center }
            }
        }));

        try
        {
            var summary = await GameLibraryPlatformDataService.GetAchievementsAsync(game, linked.Token, forceRefresh);
            if (cancelToken.IsCancellationRequested || _game?.Id != game.Id) return;
            RenderAchievements(host, game, summary, heroAchievementBadge, heroAchievementText);
        }
        catch (OperationCanceledException) when (cancelToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (cancelToken.IsCancellationRequested || _game?.Id != game.Id) return;
            DebugLog.Write($"[平台成就] 加载失败：{error.Message}");
            RenderAchievements(host, game, null, heroAchievementBadge, heroAchievementText);
        }
    }

    private void RenderAchievements(
        StackPanel host,
        GameLibraryEntry game,
        GameAchievementSummary? summary,
        Border? heroAchievementBadge,
        TextBlock? heroAchievementText)
    {
        host.Children.Clear();

        if (summary is null || summary.TotalCount == 0)
        {
            if (heroAchievementBadge is not null) heroAchievementBadge.Visibility = Visibility.Collapsed;
            host.Children.Add(CreateDetailCard(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new FontIcon { Glyph = "\uE734", FontSize = 13, Foreground = LauncherPageTheme.MutedInk, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock
                    {
                        Text = summary?.StatusMessage ?? "暂未读取到该游戏的平台成就信息",
                        FontSize = 12,
                        Foreground = LauncherPageTheme.MutedInk,
                        TextWrapping = TextWrapping.Wrap,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            }));
            return;
        }

        // 同步更新壁纸右侧成就数量徽章（位于游玩时间上方）
        if (heroAchievementBadge is not null && heroAchievementText is not null)
        {
            heroAchievementText.Text = $"成就 {summary.UnlockedCount} / {summary.TotalCount}";
            heroAchievementBadge.Visibility = Visibility.Visible;
        }

        // 1) 总进度摘要卡（整张卡片可被手柄选中，点击/按 A 直接打开全部成就弹窗）
        var summaryBody = new StackPanel { Spacing = 8 };
        var topRow = new Grid { ColumnSpacing = 8 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var summaryGold = LauncherPageTheme.ReadableStatus(AchievementGoldBrush);
        var countRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        countRow.Children.Add(new FontIcon { Glyph = "\uE735", FontSize = 13.5, Foreground = summaryGold, VerticalAlignment = VerticalAlignment.Center });
        countRow.Children.Add(new TextBlock
        {
            Text = $"已解锁 {summary.UnlockedCount} / {summary.TotalCount}",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            VerticalAlignment = VerticalAlignment.Center
        });
        countRow.Children.Add(new Border
        {
            Padding = new Thickness(6, 1.5, 6, 1.5),
            CornerRadius = new CornerRadius(5),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = $"{ShortPlatformLabel(summary.PlatformName)} 成就",
                FontSize = 10,
                Foreground = LauncherPageTheme.MutedInk
            }
        });
        topRow.Children.Add(countRow);

        var rightHint = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        rightHint.Children.Add(new TextBlock
        {
            Text = $"{Math.Round(summary.ProgressPercent):0}%",
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            Foreground = LauncherPageTheme.Accent,
            VerticalAlignment = VerticalAlignment.Center
        });
        rightHint.Children.Add(new TextBlock
        {
            Text = "全部 ▸",
            FontSize = 11,
            Foreground = LauncherPageTheme.MutedInk,
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(rightHint, 1);
        topRow.Children.Add(rightHint);
        summaryBody.Children.Add(topRow);

        // 进度条轨道
        var trackGrid = new Grid
        {
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = LauncherPageTheme.Surface
        };
        var accent = LauncherPageTheme.Accent.Color;
        var fillBar = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Offset = 0.0, Color = accent },
                    new GradientStop { Offset = 1.0, Color = LauncherPageTheme.ReadableColor(Color.FromArgb(255, 255, 209, 102)) }
                }
            }
        };
        void UpdateFillWidth(double width)
        {
            if (width <= 0) return;
            fillBar.Width = summary.UnlockedCount == 0
                ? 0
                : Math.Max(6, Math.Round(width * summary.ProgressPercent / 100.0));
        }
        trackGrid.SizeChanged += (_, e) => UpdateFillWidth(e.NewSize.Width);
        trackGrid.Loaded += (_, _) => UpdateFillWidth(trackGrid.ActualWidth);
        trackGrid.Children.Add(fillBar);
        summaryBody.Children.Add(trackGrid);

        var summaryCard = new Button
        {
            Content = summaryBody,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(14, 12, 14, 12),
            CornerRadius = new CornerRadius(11),
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1.5)
        };
        AutomationProperties.SetName(summaryCard, $"已解锁 {summary.UnlockedCount} / {summary.TotalCount} 个成就，查看全部");
        ToolTipService.SetToolTip(summaryCard, "点击或在手柄按 A 查看全部成就");
        summaryCard.Click += async (_, _) => await OpenAllAchievementsDialogAsync(game, summary);
        host.Children.Add(summaryCard);

        // 2) 单行横向成就卡片轨道（展示最近解锁与待解锁精选，支持手柄横向翻看）
        const int maxPreview = 12;
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Padding = new Thickness(16, 4, 16, 8)
        };
        foreach (var item in summary.Items.Take(maxPreview))
            row.Children.Add(CreateAchievementCard(game, summary, item));

        if (summary.TotalCount > maxPreview)
        {
            var moreBtn = new Button
            {
                Width = 144,
                Height = 86,
                Padding = new Thickness(12, 10, 12, 10),
                CornerRadius = new CornerRadius(10),
                Background = LauncherPageTheme.Card,
                BorderBrush = LauncherPageTheme.Border,
                BorderThickness = new Thickness(1.5),
                Content = new StackPanel
                {
                    Spacing = 5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new FontIcon { Glyph = "\uE76C", FontSize = 15, Foreground = LauncherPageTheme.Accent },
                        new TextBlock
                        {
                            Text = $"全部 {summary.TotalCount} 个成就",
                            FontSize = 12,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = LauncherPageTheme.Ink
                        }
                    }
                }
            };
            AutomationProperties.SetName(moreBtn, $"查看全部 {summary.TotalCount} 个成就");
            moreBtn.Click += async (_, _) => await OpenAllAchievementsDialogAsync(game, summary);
            row.Children.Add(moreBtn);
        }

        var rail = new ScrollViewer
        {
            Margin = new Thickness(-16, 0, -16, 0),
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = row
        };
        host.Children.Add(rail);
    }

    private Button CreateAchievementCard(GameLibraryEntry game, GameAchievementSummary summary, GameAchievementItem item)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        grid.Children.Add(CreateAchievementIconBox(item, size: 46));

        var textCol = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new Grid { ColumnSpacing = 6 };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        titleRow.Children.Add(new TextBlock
        {
            Text = item.Name,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            Foreground = item.Unlocked ? LauncherPageTheme.Ink : LauncherPageTheme.MutedInk
        });

        var statusLabel = item.Unlocked
            ? (item.UnlockedAt is { } dt ? dt.ToLocalTime().ToString("MM/dd") : "已解锁")
            : "未解锁";
        var statusText = new TextBlock
        {
            Text = statusLabel,
            FontSize = 10,
            FontWeight = item.Unlocked ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = item.Unlocked ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(statusText, 1);
        titleRow.Children.Add(statusText);
        textCol.Children.Add(titleRow);

        textCol.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(item.Description) ? (item.Unlocked ? "已达成该成就" : "达成条件未公开") : item.Description,
            FontSize = 11,
            LineHeight = 15.5,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = LauncherPageTheme.MutedInk
        });

        Grid.SetColumn(textCol, 1);
        grid.Children.Add(textCol);

        var cardBtn = new Button
        {
            Content = grid,
            Width = 248,
            Height = 86,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(11, 10, 12, 10),
            CornerRadius = new CornerRadius(10),
            Background = LauncherPageTheme.Card,
            BorderBrush = item.Unlocked ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border,
            BorderThickness = new Thickness(1.5),
            Opacity = item.Unlocked ? 1.0 : 0.82
        };
        AutomationProperties.SetName(cardBtn, $"{(item.Unlocked ? "已解锁成就" : "未解锁成就")}：{item.Name}");
        ToolTipService.SetToolTip(cardBtn, item.UnlockedAt is { } ts
            ? $"{item.Name}\n{item.Description}\n解锁于 {ts.ToLocalTime():yyyy/MM/dd HH:mm}"
            : $"{item.Name}\n{item.Description}");
        cardBtn.Click += async (_, _) => await OpenAllAchievementsDialogAsync(game, summary, item.ApiName);
        return cardBtn;
    }

    private static Border CreateAchievementIconBox(GameAchievementItem item, double size)
    {
        var goldBrush = LauncherPageTheme.ReadableStatus(AchievementGoldBrush);
        var box = new Grid { Width = size, Height = size };
        box.Children.Add(new FontIcon
        {
            Glyph = item.Unlocked ? "\uE735" : "\uE72E",
            FontSize = size * 0.42,
            Foreground = item.Unlocked ? goldBrush : LauncherPageTheme.MutedInk,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (item.IconUri is { } uri)
        {
            box.Children.Add(new Image
            {
                Source = new BitmapImage(uri) { DecodePixelWidth = (int)(size * 2) },
                Stretch = Stretch.UniformToFill,
                Opacity = item.Unlocked ? 1.0 : 0.45
            });
        }

        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(SettingsService.Current.TileTheme, 8)),
            Background = LauncherPageTheme.Surface,
            BorderBrush = item.Unlocked ? goldBrush : LauncherPageTheme.Border,
            BorderThickness = new Thickness(item.Unlocked ? 1.2 : 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = box
        };
    }

    private async Task OpenAllAchievementsDialogAsync(
        GameLibraryEntry game,
        GameAchievementSummary summary,
        string? focusApiName = null)
    {
        if (_dialog is not null || XamlRoot is null) return;

        var root = new StackPanel { Spacing = 10, MinWidth = 350 };
        var filterRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var listPanel = new StackPanel { Spacing = 6, Padding = new Thickness(4, 4, 4, 4) };
        var scroll = new ScrollViewer
        {
            MaxHeight = 400,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = listPanel
        };

        var lockedCount = Math.Max(0, summary.TotalCount - summary.UnlockedCount);
        var allTab = new Button { Content = $"全部 ({summary.TotalCount})", Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(7), FontSize = 11.5 };
        var unlockedTab = new Button { Content = $"已解锁 ({summary.UnlockedCount})", Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(7), FontSize = 11.5 };
        var lockedTab = new Button { Content = $"未解锁 ({lockedCount})", Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(7), FontSize = 11.5 };

        Button? initialFocusRow = null;

        void ScrollRowIntoView(FrameworkElement rowEl, bool center)
        {
            if (scroll.ViewportHeight <= 0 || rowEl.ActualHeight <= 0) return;
            try
            {
                var top = rowEl.TransformToVisual(listPanel).TransformPoint(new Point(0, 0)).Y;
                double next;
                if (center)
                {
                    next = Math.Clamp(top - (scroll.ViewportHeight - rowEl.ActualHeight) / 2.0, 0, scroll.ScrollableHeight);
                }
                else
                {
                    const double pad = 12;
                    if (top - pad < scroll.VerticalOffset)
                        next = Math.Max(0, top - pad);
                    else if (top + rowEl.ActualHeight + pad > scroll.VerticalOffset + scroll.ViewportHeight)
                        next = Math.Min(scroll.ScrollableHeight, top + rowEl.ActualHeight + pad - scroll.ViewportHeight);
                    else
                        return;
                }
                scroll.ChangeView(null, next, null, disableAnimation: false);
            }
            catch { }
        }

        void RenderFilter(int mode, string? targetApiName = null)
        {
            Button[] tabs = [allTab, unlockedTab, lockedTab];
            for (var i = 0; i < tabs.Length; i++)
            {
                var selected = i == mode;
                tabs[i].Background = selected ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
                tabs[i].BorderBrush = selected ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
                tabs[i].BorderThickness = new Thickness(1);
                tabs[i].Foreground = selected ? LauncherPageTheme.Ink : LauncherPageTheme.MutedInk;
                tabs[i].FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            }

            listPanel.Children.Clear();
            initialFocusRow = null;
            var filtered = mode switch
            {
                1 => summary.Items.Where(i => i.Unlocked),
                2 => summary.Items.Where(i => !i.Unlocked),
                _ => summary.Items
            };
            var count = 0;
            foreach (var item in filtered)
            {
                count++;
                var row = new Grid { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(CreateAchievementIconBox(item, size: 38));

                var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                var titleLine = new Grid { ColumnSpacing = 6 };
                titleLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                titleLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                titleLine.Children.Add(new TextBlock
                {
                    Text = item.Name,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = item.Unlocked ? LauncherPageTheme.Ink : LauncherPageTheme.MutedInk
                });
                var badgeText = new TextBlock
                {
                    Text = item.Unlocked
                        ? (item.UnlockedAt is { } dt ? dt.ToLocalTime().ToString("yyyy/MM/dd") : "已解锁")
                        : "未解锁",
                    FontSize = 10.5,
                    Foreground = item.Unlocked ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(badgeText, 1);
                titleLine.Children.Add(badgeText);
                info.Children.Add(titleLine);

                if (!string.IsNullOrWhiteSpace(item.Description))
                {
                    info.Children.Add(new TextBlock
                    {
                        Text = item.Description,
                        FontSize = 11,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = LauncherPageTheme.MutedInk
                    });
                }
                Grid.SetColumn(info, 1);
                row.Children.Add(info);

                var isTarget = !string.IsNullOrEmpty(targetApiName)
                    && string.Equals(item.ApiName, targetApiName, StringComparison.OrdinalIgnoreCase);
                var restBorder = item.Unlocked ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
                var restOpacity = item.Unlocked ? 1.0 : 0.78;

                var rowBtn = new Button
                {
                    Content = row,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(9, 7, 10, 7),
                    CornerRadius = new CornerRadius(8),
                    Background = isTarget ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface,
                    BorderBrush = isTarget ? LauncherPageTheme.Accent : restBorder,
                    BorderThickness = new Thickness(1),
                    Opacity = isTarget ? 1.0 : restOpacity
                };
                AutomationProperties.SetName(rowBtn, $"{(item.Unlocked ? "已解锁" : "未解锁")}：{item.Name}");
                rowBtn.GotFocus += (_, _) =>
                {
                    rowBtn.Background = LauncherPageTheme.AccentTint;
                    rowBtn.BorderBrush = LauncherPageTheme.Accent;
                    rowBtn.Opacity = 1.0;
                    ScrollRowIntoView(rowBtn, center: false);
                    AnimateFocusScale(rowBtn, focused: true);
                };
                rowBtn.LostFocus += (_, _) =>
                {
                    rowBtn.Background = LauncherPageTheme.Surface;
                    rowBtn.BorderBrush = restBorder;
                    rowBtn.Opacity = restOpacity;
                    AnimateFocusScale(rowBtn, focused: false);
                };

                if (isTarget) initialFocusRow = rowBtn;
                listPanel.Children.Add(rowBtn);
            }

            if (count == 0)
            {
                listPanel.Children.Add(new TextBlock
                {
                    Text = mode == 1 ? "还没有已解锁的成就" : "全部成就已解锁！",
                    FontSize = 12,
                    Foreground = LauncherPageTheme.MutedInk,
                    Margin = new Thickness(4, 12, 4, 12)
                });
            }
            if (initialFocusRow is null)
                scroll.ChangeView(null, 0, null, disableAnimation: true);
        }

        allTab.Click += (_, _) => RenderFilter(0);
        unlockedTab.Click += (_, _) => RenderFilter(1);
        lockedTab.Click += (_, _) => RenderFilter(2);
        filterRow.Children.Add(allTab);
        filterRow.Children.Add(unlockedTab);
        filterRow.Children.Add(lockedTab);
        RenderFilter(0, focusApiName);

        root.Children.Add(filterRow);
        root.Children.Add(scroll);

        var dialog = new ContentDialog
        {
            Title = CreateDialogHeader(game.DisplayName, $"已解锁 {summary.UnlockedCount} / {summary.TotalCount} 个平台成就", "\uE735"),
            Content = root,
            CloseButtonText = "关闭"
        };

        if (initialFocusRow is { } focusRow)
        {
            dialog.Opened += (_, _) =>
            {
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    focusRow.Focus(FocusState.Programmatic);
                    ScrollRowIntoView(focusRow, center: true);
                    AnimateFocusScale(focusRow, focused: true, pulse: true);
                });
            };
        }

        await ShowDialogAsync(dialog);
    }

    private void CancelAchievementsFetch()
    {
        var previous = Interlocked.Exchange(ref _achievementsCts, null);
        if (previous is null) return;
        try { previous.Cancel(); }
        catch { }
        finally { previous.Dispose(); }
    }

    private void BuildNewsSection(StackPanel parent, GameLibraryEntry game)
    {
        var section = new StackPanel { Spacing = 8 };
        section.Children.Add(CreateSectionHeader("游戏新闻", "\uE789"));

        var newsHost = new StackPanel { Spacing = 8 };
        section.Children.Add(newsHost);
        parent.Children.Add(section);

        EnqueueOverviewLoad(() => _ = LoadNewsAsync(game, newsHost, forceRefresh: false));
    }

    private async Task LoadNewsAsync(GameLibraryEntry game, StackPanel host, bool forceRefresh)
    {
        CancelNewsFetch();
        var cancelCts = new CancellationTokenSource();
        _newsCts = cancelCts;
        var cancelToken = cancelCts.Token;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancelToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(22));

        host.Children.Clear();
        host.Children.Add(CreateDetailCard(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new FontIcon { Glyph = "\uE946", FontSize = 13, Foreground = LauncherPageTheme.Accent, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = "正在获取游戏新闻与官方公告…", FontSize = 12, Foreground = LauncherPageTheme.MutedInk, VerticalAlignment = VerticalAlignment.Center }
            }
        }));

        try
        {
            var items = await GameLibraryNewsService.FetchAsync(game, timeoutCts.Token, forceRefresh);
            if (cancelToken.IsCancellationRequested || _game?.Id != game.Id) return;
            RenderNewsList(host, game, items, cancelToken);
        }
        catch (OperationCanceledException) when (cancelToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (cancelToken.IsCancellationRequested || _game?.Id != game.Id) return;
            DebugLog.Write($"[游戏新闻] 加载失败：{error.Message}");
            RenderNewsList(host, game, [], cancelToken);
        }
    }

    private void RenderNewsList(StackPanel host, GameLibraryEntry game, IReadOnlyList<GameNewsItem> items, CancellationToken token)
    {
        host.Children.Clear();
        if (items.Count == 0)
        {
            var emptyRow = new Grid { ColumnSpacing = 8 };
            emptyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            emptyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            emptyRow.Children.Add(new TextBlock
            {
                Text = game.IsPlatformGame
                    ? $"暂未找到 {ShortPlatformLabel(game.Platform)} 平台官方新闻"
                    : "暂未找到相关游戏新闻或网络不可用",
                FontSize = 12,
                Foreground = LauncherPageTheme.MutedInk,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });
            var retry = new Button
            {
                Content = "重试",
                Padding = new Thickness(10, 4, 10, 4),
                CornerRadius = new CornerRadius(6),
                FontSize = 11.5,
                Background = LauncherPageTheme.Surface,
                BorderBrush = LauncherPageTheme.Border,
                BorderThickness = new Thickness(1)
            };
            retry.Click += (_, _) => _ = LoadNewsAsync(game, host, forceRefresh: true);
            Grid.SetColumn(retry, 1);
            emptyRow.Children.Add(retry);
            host.Children.Add(CreateDetailCard(emptyRow));
            return;
        }

        var fallbackBmp = !string.IsNullOrWhiteSpace(game.HeroPath)
            ? GameLibraryMediaCache.GetOrCreateBitmap(game.HeroPath, decodePixelWidth: 540)
            : (!string.IsNullOrWhiteSpace(game.CoverPath)
                ? GameLibraryMediaCache.GetOrCreateBitmap(game.CoverPath, decodePixelWidth: 540)
                : null);

        // 单行横向滑动轨道：每张卡片宽度按可视区自动算为 (宽 - 26) / 1.5，精确呈现「一个半新闻」并向右延伸
        var cards = new List<Button>(items.Count);
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Padding = new Thickness(16, 4, 16, 8)
        };
        foreach (var item in items)
        {
            var card = CreateNewsCard(item, fallbackBmp, token);
            cards.Add(card);
            row.Children.Add(card);
        }

        var rail = new ScrollViewer
        {
            Margin = new Thickness(-16, 0, -16, 0),
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = row
        };

        void ApplyOneAndHalfCardWidth(double width)
        {
            if (width <= 0) return;
            // 左边距 16 + 卡片间距 10 = 26；可视区正好容纳 1.5 张卡片（完整第 1 张 + 半张第 2 张露在右侧）
            var cardWidth = Math.Clamp(Math.Floor((width - 26) / 1.5), 240, 440);
            foreach (var card in cards) card.Width = cardWidth;
        }
        rail.SizeChanged += (_, e) => ApplyOneAndHalfCardWidth(e.NewSize.Width);
        rail.Loaded += (_, _) => ApplyOneAndHalfCardWidth(rail.ActualWidth);
        host.Children.Add(rail);
    }

    private Button CreateNewsCard(GameNewsItem item, ImageSource? fallbackBmp, CancellationToken token)
    {
        var newsRadius = GameThemeVisuals.PanelCornerRadius(SettingsService.Current.TileTheme, 12);
        var root = new Grid
        {
            CornerRadius = new CornerRadius(Math.Max(0, newsRadius - 1)),
            Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x0C, 0x12, 0x20))
        };

        // 全屏同款全出血封面图 + 电影感底部可读渐变遮罩
        var poster = new Image
        {
            Source = fallbackBmp,
            Stretch = Stretch.UniformToFill,
            Opacity = 0.92,
            Visibility = fallbackBmp is not null ? Visibility.Visible : Visibility.Collapsed
        };
        root.Children.Add(poster);
        if (item.ImageUri is { } uri)
            _ = ShowSidebarNewsImageAsync(poster, LoadSidebarNewsImageAsync(uri, token, decodeWidth: 560));

        root.Children.Add(new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x78, 0x08, 0x0C, 0x16) },
                    new GradientStop { Offset = 0.36, Color = Color.FromArgb(0x36, 0x08, 0x0C, 0x16) },
                    new GradientStop { Offset = 0.66, Color = Color.FromArgb(0xC8, 0x08, 0x0C, 0x16) },
                    new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xF2, 0x06, 0x0A, 0x12) }
                }
            }
        });

        var overlay = new Grid { Padding = new Thickness(12, 10, 12, 12) };
        overlay.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        overlay.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        overlay.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var dateLabel = GameLibraryNewsService.FormatRelativeDate(item.PublishedAt);
        var badgeText = string.IsNullOrEmpty(dateLabel) ? item.Source : $"{item.Source} · {dateLabel}";
        var badge = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(8, 2.5, 8, 2.5),
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Color.FromArgb(0xB4, 0x0B, 0x11, 0x1E)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new FontIcon
                    {
                        Glyph = "\uE8A1",
                        FontSize = 10,
                        Foreground = item.IsOfficial ? LauncherPageTheme.Accent : new SolidColorBrush(Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8)),
                        VerticalAlignment = VerticalAlignment.Center
                    },
                    new TextBlock
                    {
                        Text = badgeText,
                        FontSize = 10,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(Color.FromArgb(0xF2, 0xF4, 0xF8, 0xFF)),
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            }
        };
        Grid.SetRow(badge, 0);
        overlay.Children.Add(badge);

        var bottomStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Bottom };
        bottomStack.Children.Add(new TextBlock
        {
            Text = item.Title,
            FontSize = 13.5,
            FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xF8, 0xFA, 0xFF))
        });
        if (!string.IsNullOrWhiteSpace(item.Summary))
        {
            bottomStack.Children.Add(new TextBlock
            {
                Text = item.Summary.Trim(),
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
                Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 0xD8, 0xE6, 0xF8))
            });
        }
        Grid.SetRow(bottomStack, 2);
        overlay.Children.Add(bottomStack);
        root.Children.Add(overlay);

        var cardBtn = new Button
        {
            Content = root,
            Width = 296,
            Height = 166,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(13),
            Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x0C, 0x12, 0x20)),
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1.2)
        };
        AutomationProperties.SetName(cardBtn, $"{item.Source}：{item.Title}");
        ToolTipService.SetToolTip(cardBtn, "点击或在手柄按 A 预览新闻全文");
        cardBtn.Click += async (_, _) => await OpenNewsPreviewDialogAsync(item);
        return cardBtn;
    }

    private async Task OpenNewsPreviewDialogAsync(GameNewsItem item)
    {
        if (_dialog is not null || XamlRoot is null) return;

        using var previewCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = previewCts.Token;

        var root = new StackPanel { Spacing = 10, MinWidth = 350 };

        var metaRow = new Grid { ColumnSpacing = 8 };
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        metaRow.Children.Add(new Border
        {
            Padding = new Thickness(7, 2, 7, 2),
            CornerRadius = new CornerRadius(5),
            Background = item.IsOfficial ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface,
            BorderBrush = item.IsOfficial ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = item.Source,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = item.IsOfficial ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk
            }
        });

        if (item.PublishedAt is { } published)
        {
            var dateText = new TextBlock
            {
                Text = published.ToLocalTime().ToString("yyyy/MM/dd HH:mm"),
                FontSize = 11,
                Foreground = LauncherPageTheme.MutedInk,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(dateText, 2);
            metaRow.Children.Add(dateText);
        }
        root.Children.Add(metaRow);

        var loadingHint = new TextBlock
        {
            Text = "正在载入完整中文正文…",
            FontSize = 11,
            Foreground = LauncherPageTheme.Accent,
            Visibility = Visibility.Collapsed
        };
        root.Children.Add(loadingHint);

        var bodyText = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(item.Summary) ? (item.FullContent ?? "暂无正文内容") : item.Summary,
            FontSize = 13,
            LineHeight = 22,
            TextWrapping = TextWrapping.Wrap,
            Foreground = LauncherPageTheme.Ink
        };

        var scroll = new ScrollViewer
        {
            MaxHeight = 400,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new Border
            {
                Padding = new Thickness(12, 10, 12, 10),
                CornerRadius = new CornerRadius(9),
                Background = LauncherPageTheme.Surface,
                BorderBrush = LauncherPageTheme.Border,
                BorderThickness = new Thickness(1),
                Child = bodyText
            }
        };
        root.Children.Add(scroll);

        var dialog = new ContentDialog
        {
            Title = CreateDialogHeader(item.Title, item.Source, "\uE946"),
            Content = root,
            CloseButtonText = "关闭"
        };

        // 弹窗打开后按需将完整英文正文译为简体中文并就地替换
        if (!string.IsNullOrWhiteSpace(item.FullContent))
        {
            dialog.Opened += async (_, _) =>
            {
                loadingHint.Visibility = Visibility.Visible;
                try
                {
                    var localized = await GameLibraryNewsService.GetLocalizedFullContentAsync(item, token);
                    if (!token.IsCancellationRequested && !string.IsNullOrWhiteSpace(localized))
                        bodyText.Text = localized;
                }
                catch { }
                finally
                {
                    if (!token.IsCancellationRequested)
                        loadingHint.Visibility = Visibility.Collapsed;
                }
            };
        }

        try { await ShowDialogAsync(dialog); }
        finally
        {
            try { previewCts.Cancel(); } catch { }
        }
    }

    private void CancelNewsFetch()
    {
        var previous = Interlocked.Exchange(ref _newsCts, null);
        if (previous is null) return;
        try { previous.Cancel(); }
        catch { }
        finally { previous.Dispose(); }
    }

    private void CancelMediaFetch()
    {
        var previous = Interlocked.Exchange(ref _mediaCts, null);
        if (previous is null) return;
        try { previous.Cancel(); }
        catch { }
        finally { previous.Dispose(); }
    }

    private void BuildAboutCard(StackPanel parent, GameLibraryEntry game, GamePlaytimeInfo playtimeInfo)
    {
        var stack = new StackPanel { Spacing = 8 };
        var titleRow = new Grid { ColumnSpacing = 8 };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleRow.Children.Add(CreateSectionHeader("关于这款游戏", "\uE946"));

        var previewHint = new TextBlock
        {
            Text = "查看详情 ▸",
            FontSize = 11,
            Foreground = LauncherPageTheme.MutedInk,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(previewHint, 1);
        titleRow.Children.Add(previewHint);
        stack.Children.Add(titleRow);

        // 极简速览标签行：手柄支持 · 近两周游玩 · 本地空间占用 · 开发商
        var specsRow = new GameLibraryWrapPanel();
        if (!string.IsNullOrWhiteSpace(game.Metadata?.ControllerSupport))
            specsRow.Children.Add(CreateQuickInfoChip("\uE7FC", game.Metadata.ControllerSupport, highlight: true));
        if (playtimeInfo.RecentTwoWeeksSeconds > 0)
            specsRow.Children.Add(CreateQuickInfoChip("\uE823", $"近两周 {GameLibraryPlatformDataService.FormatPlaytime(playtimeInfo.RecentTwoWeeksSeconds)}"));

        Border? sizeChip = null;
        TextBlock? sizeChipText = null;
        if (GameLibraryPlatformDataService.TryGetCachedInstallSize(game.Id, out var cachedBytes) && cachedBytes is > 0)
        {
            specsRow.Children.Add(CreateQuickInfoChip("\uEDA2", $"占用 {GameLibraryPlatformDataService.FormatFileSize(cachedBytes.Value)}"));
        }
        else if (!string.IsNullOrWhiteSpace(game.InstallDirectory) || string.Equals(game.Platform, "Steam", StringComparison.OrdinalIgnoreCase))
        {
            sizeChip = CreateQuickInfoChip("\uEDA2", "", out sizeChipText);
            sizeChip.Visibility = Visibility.Collapsed;
            specsRow.Children.Add(sizeChip);
        }

        if (!string.IsNullOrWhiteSpace(game.Metadata?.Developer))
            specsRow.Children.Add(CreateQuickInfoChip("\uE77B", game.Metadata.Developer));

        if (specsRow.Children.Count > 0)
            stack.Children.Add(specsRow);

        if (!string.IsNullOrWhiteSpace(game.Description))
        {
            stack.Children.Add(new TextBlock
            {
                Text = game.Description,
                FontSize = 12.5,
                LineHeight = 20.5,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 4,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = LauncherPageTheme.MutedInk
            });
        }

        // 整张「关于这款游戏」卡片作为单个手柄可选中的按钮容器，点击/按 A 在站内弹窗预览
        var aboutCard = new Button
        {
            Content = stack,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(14, 12, 14, 12),
            CornerRadius = new CornerRadius(11),
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1.5)
        };
        AutomationProperties.SetName(aboutCard, $"关于这款游戏：{game.DisplayName}");
        ToolTipService.SetToolTip(aboutCard, "点击或在手柄按 A 预览游戏详情");
        aboutCard.Click += async (_, _) => await OpenAboutPreviewDialogAsync(game, playtimeInfo);

        parent.Children.Add(aboutCard);

        if (sizeChip is not null && sizeChipText is not null)
        {
            var chipRef = sizeChip;
            var textRef = sizeChipText;
            EnqueueOverviewLoad(() => _ = LoadInstallSizeAsync(game, chipRef, textRef));
        }
    }

    private async Task OpenAboutPreviewDialogAsync(GameLibraryEntry game, GamePlaytimeInfo playtimeInfo)
    {
        if (_dialog is not null || XamlRoot is null) return;

        var root = new StackPanel { Spacing = 10, MinWidth = 350 };

        if (!string.IsNullOrWhiteSpace(game.Metadata?.OriginalName)
            && !string.Equals(game.Metadata.OriginalName.Trim(), game.DisplayName.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            root.Children.Add(new TextBlock
            {
                Text = game.Metadata.OriginalName,
                FontSize = 12,
                Foreground = LauncherPageTheme.MutedInk
            });
        }

        var chips = new GameLibraryWrapPanel();
        chips.Children.Add(CreateQuickInfoChip("\uE7FC", string.IsNullOrWhiteSpace(game.Platform) ? "本地游戏" : ShortPlatformLabel(game.Platform)));
        if (!string.IsNullOrWhiteSpace(game.Metadata?.ControllerSupport))
            chips.Children.Add(CreateQuickInfoChip("\uE7FC", game.Metadata.ControllerSupport, highlight: true));
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Developer))
            chips.Children.Add(CreateQuickInfoChip("\uE77B", game.Metadata.Developer));
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Year))
            chips.Children.Add(CreateQuickInfoChip("\uE787", $"{game.Metadata.Year} 年"));
        if (!string.IsNullOrWhiteSpace(game.Metadata?.Genre))
            chips.Children.Add(CreateQuickInfoChip("\uE8EC", game.Metadata.Genre));
        if (playtimeInfo.TotalSeconds > 0)
            chips.Children.Add(CreateQuickInfoChip("\uE823", $"总计 {GameLibraryPlatformDataService.FormatPlaytime(playtimeInfo.TotalSeconds)}"));
        if (playtimeInfo.RecentTwoWeeksSeconds > 0)
            chips.Children.Add(CreateQuickInfoChip("\uE823", $"近两周 {GameLibraryPlatformDataService.FormatPlaytime(playtimeInfo.RecentTwoWeeksSeconds)}"));
        if (GameLibraryPlatformDataService.TryGetCachedInstallSize(game.Id, out var bytes) && bytes is > 0)
            chips.Children.Add(CreateQuickInfoChip("\uEDA2", $"占用 {GameLibraryPlatformDataService.FormatFileSize(bytes.Value)}"));
        root.Children.Add(chips);

        var descText = string.IsNullOrWhiteSpace(game.Description) ? "暂无游戏简介。" : game.Description;
        root.Children.Add(new ScrollViewer
        {
            MaxHeight = 360,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new Border
            {
                Padding = new Thickness(12, 10, 12, 10),
                CornerRadius = new CornerRadius(9),
                Background = LauncherPageTheme.Surface,
                BorderBrush = LauncherPageTheme.Border,
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = descText,
                    FontSize = 13,
                    LineHeight = 22,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = LauncherPageTheme.Ink
                }
            }
        });

        await ShowDialogAsync(new ContentDialog
        {
            Title = CreateDialogHeader(game.DisplayName, "游戏详情与本地统计", "\uE7FC"),
            Content = root,
            CloseButtonText = "关闭"
        });
    }

    private static Border CreateQuickInfoChip(string glyph, string text, bool highlight = false) =>
        CreateQuickInfoChip(glyph, text, out _, highlight);

    private static Border CreateQuickInfoChip(string glyph, string text, out TextBlock textBlock, bool highlight = false)
    {
        textBlock = new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = highlight ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = highlight ? LauncherPageTheme.Accent : LauncherPageTheme.Ink,
            VerticalAlignment = VerticalAlignment.Center
        };
        return new Border
        {
            Margin = new Thickness(0, 0, 6, 4),
            Padding = new Thickness(8, 3, 9, 3),
            CornerRadius = new CornerRadius(6),
            Background = highlight ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface,
            BorderBrush = highlight ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new FontIcon
                    {
                        Glyph = glyph,
                        FontSize = 11,
                        Foreground = highlight ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk,
                        VerticalAlignment = VerticalAlignment.Center
                    },
                    textBlock
                }
            }
        };
    }

    private CancellationTokenSource? _installSizeCts;

    private void CancelInstallSizeFetch()
    {
        var previous = Interlocked.Exchange(ref _installSizeCts, null);
        if (previous is null) return;
        try { previous.Cancel(); } catch { }
        try { previous.Dispose(); } catch { }
    }

    private async Task LoadInstallSizeAsync(GameLibraryEntry game, Border chip, TextBlock label)
    {
        CancelInstallSizeFetch();
        var cts = new CancellationTokenSource();
        _installSizeCts = cts;
        var token = cts.Token;
        try
        {
            var bytes = await GameLibraryPlatformDataService.GetInstallSizeBytesAsync(game, token);
            if (token.IsCancellationRequested || _game?.Id != game.Id || bytes is not > 0) return;
            label.Text = $"占用 {GameLibraryPlatformDataService.FormatFileSize(bytes.Value)}";
            chip.Visibility = Visibility.Visible;
        }
        catch { }
    }

    private void BuildScreenshotsSection(StackPanel parent, GameLibraryEntry game)
    {
        var section = new StackPanel { Spacing = 8 };
        var header = new Grid();
        header.Children.Add(CreateSectionHeader("游戏截图", "\uEB9F"));

        var openFolderBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(8, 3, 8, 3),
            CornerRadius = new CornerRadius(7),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new FontIcon { Glyph = "\uE838", FontSize = 11, Foreground = LauncherPageTheme.MutedInk, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "截图目录", FontSize = 11, Foreground = LauncherPageTheme.MutedInk, VerticalAlignment = VerticalAlignment.Center }
                }
            }
        };
        AutomationProperties.SetName(openFolderBtn, "打开截图目录");
        openFolderBtn.Click += async (_, _) =>
        {
            try
            {
                var folder = GameLibraryPlatformDataService.GetDefaultScreenshotFolder(game);
                if (Directory.Exists(folder))
                    await Launcher.LaunchFolderPathAsync(folder);
            }
            catch (Exception error) { SetStatus($"无法打开截图目录。{error.Message}"); }
        };

        var shotsHost = new StackPanel { Spacing = 8 };
        header.Children.Add(openFolderBtn);

        section.Children.Add(header);
        section.Children.Add(shotsHost);
        parent.Children.Add(section);

        EnqueueOverviewLoad(() => _ = LoadScreenshotsAsync(game, shotsHost));
    }

    private async Task LoadScreenshotsAsync(GameLibraryEntry game, StackPanel host)
    {
        CancelMediaFetch();
        var cancelCts = new CancellationTokenSource();
        _mediaCts = cancelCts;
        var cancelToken = cancelCts.Token;
        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancelToken, timeoutCts.Token);

        try
        {
            var items = await GameLibraryPlatformDataService.GetScreenshotsAsync(game, linked.Token);
            if (cancelToken.IsCancellationRequested || _game?.Id != game.Id) return;
            RenderScreenshots(host, game, items);
        }
        catch (OperationCanceledException) when (cancelToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (cancelToken.IsCancellationRequested || _game?.Id != game.Id) return;
            DebugLog.Write($"[游戏截图] 扫描失败：{error.Message}");
            RenderScreenshots(host, game, []);
        }
    }

    private void RenderScreenshots(StackPanel host, GameLibraryEntry game, IReadOnlyList<GameScreenshotItem> items)
    {
        host.Children.Clear();
        if (items.Count == 0)
        {
            host.Children.Add(CreateDetailCard(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new FontIcon { Glyph = "\uE722", FontSize = 13, Foreground = LauncherPageTheme.MutedInk, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock
                    {
                        Text = "暂无本地截图 · 游戏中按 F12（Steam）或 Win+Alt+PrtScn 截屏后将自动显示在这里",
                        FontSize = 11.5,
                        Foreground = LauncherPageTheme.MutedInk,
                        TextWrapping = TextWrapping.Wrap,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            }));
            return;
        }

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Padding = new Thickness(16, 4, 16, 8)
        };
        for (var i = 0; i < items.Count; i++)
            row.Children.Add(CreateScreenshotCard(game, items, i));

        var rail = new ScrollViewer
        {
            Margin = new Thickness(-16, 0, -16, 0),
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = row
        };
        host.Children.Add(rail);
    }

    private Button CreateScreenshotCard(GameLibraryEntry game, IReadOnlyList<GameScreenshotItem> all, int index)
    {
        var item = all[index];
        var surface = new Grid { Width = 196, Height = 114, Background = LauncherPageTheme.Surface };

        if (!item.IsVideo)
        {
            try
            {
                surface.Children.Add(new Image
                {
                    Source = new BitmapImage(new Uri(item.ThumbnailPath)) { DecodePixelWidth = 392 },
                    Stretch = Stretch.UniformToFill
                });
            }
            catch { }
        }
        else
        {
            surface.Children.Add(new FontIcon
            {
                Glyph = "\uE714",
                FontSize = 26,
                Foreground = LauncherPageTheme.Accent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        // 底部柔和暗纱 + 日期与来源标签
        var shotCaptionGrid = new Grid { ColumnSpacing = 6 };
        shotCaptionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        shotCaptionGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        shotCaptionGrid.Children.Add(new TextBlock
        {
            Text = item.IsVideo ? "录屏" : item.Source,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromArgb(236, 255, 255, 255)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            HorizontalAlignment = HorizontalAlignment.Left
        });
        var shotTimeText = new TextBlock
        {
            Text = item.CapturedAt > DateTimeOffset.MinValue ? item.CapturedAt.ToLocalTime().ToString("MM/dd HH:mm") : "",
            FontSize = 10,
            Foreground = new SolidColorBrush(Color.FromArgb(204, 224, 232, 244)),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        Grid.SetColumn(shotTimeText, 1);
        shotCaptionGrid.Children.Add(shotTimeText);
        var shotRadius = GameThemeVisuals.PanelCornerRadius(SettingsService.Current.TileTheme, 10);
        surface.Children.Add(new Border
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Padding = new Thickness(8, 16, 8, 6),
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0.0, Color = Color.FromArgb(0, 0, 0, 0) },
                    new GradientStop { Offset = 1.0, Color = Color.FromArgb(186, 6, 9, 14) }
                }
            },
            Child = shotCaptionGrid
        });

        var clipHost = new Border
        {
            CornerRadius = new CornerRadius(Math.Max(0, shotRadius - 1)),
            Child = surface
        };

        var cardBtn = new Button
        {
            Content = clipHost,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(shotRadius),
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1)
        };
        AutomationProperties.SetName(cardBtn, $"{item.Source} {item.CapturedAt.ToLocalTime():MM/dd HH:mm}");
        ToolTipService.SetToolTip(cardBtn, item.IsVideo ? "使用系统播放器打开录屏" : "点击预览大图");
        cardBtn.Click += async (_, _) =>
        {
            if (item.IsVideo)
                await OpenLocalFileAsync(item.FilePath);
            else
                await OpenScreenshotViewerDialogAsync(game, all, index);
        };
        return cardBtn;
    }

    private async Task OpenScreenshotViewerDialogAsync(GameLibraryEntry game, IReadOnlyList<GameScreenshotItem> items, int initialIndex)
    {
        if (_dialog is not null || XamlRoot is null) return;

        var imageItems = items.Where(i => !i.IsVideo).ToList();
        if (imageItems.Count == 0) return;
        var currentIndex = Math.Clamp(imageItems.FindIndex(i => i.FilePath == items[initialIndex].FilePath), 0, imageItems.Count - 1);

        var root = new StackPanel { Spacing = 10, MinWidth = 360 };
        var previewImage = new Image { MaxHeight = 360, Stretch = Stretch.Uniform };
        var imageFrame = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Child = previewImage
        };
        var captionText = new TextBlock
        {
            FontSize = 11.5,
            Foreground = LauncherPageTheme.MutedInk,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var navRow = new Grid { ColumnSpacing = 8 };
        navRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        navRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        navRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var prevBtn = new Button
        {
            Content = "◀ 上一张",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(7),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1)
        };
        var nextBtn = new Button
        {
            Content = "下一张 ▶",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(7),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1)
        };
        var openBtn = new Button
        {
            Content = "打开原图",
            CornerRadius = new CornerRadius(7),
            Background = LauncherPageTheme.AccentTint,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1)
        };
        Grid.SetColumn(nextBtn, 1);
        Grid.SetColumn(openBtn, 2);
        navRow.Children.Add(prevBtn);
        navRow.Children.Add(nextBtn);
        navRow.Children.Add(openBtn);

        void ShowAt(int idx)
        {
            currentIndex = (idx + imageItems.Count) % imageItems.Count;
            var shot = imageItems[currentIndex];
            try { previewImage.Source = new BitmapImage(new Uri(shot.FilePath)); }
            catch { previewImage.Source = null; }
            var timeStr = shot.CapturedAt > DateTimeOffset.MinValue ? shot.CapturedAt.ToLocalTime().ToString("yyyy/MM/dd HH:mm") : "";
            captionText.Text = $"{currentIndex + 1} / {imageItems.Count} · {shot.Source}{(timeStr.Length > 0 ? $" · {timeStr}" : "")}";
            prevBtn.IsEnabled = imageItems.Count > 1;
            nextBtn.IsEnabled = imageItems.Count > 1;
        }

        prevBtn.Click += (_, _) => ShowAt(currentIndex - 1);
        nextBtn.Click += (_, _) => ShowAt(currentIndex + 1);
        openBtn.Click += async (_, _) => await OpenLocalFileAsync(imageItems[currentIndex].FilePath);
        ShowAt(currentIndex);

        root.Children.Add(imageFrame);
        root.Children.Add(captionText);
        root.Children.Add(navRow);

        await ShowDialogAsync(new ContentDialog
        {
            Title = CreateDialogHeader(game.DisplayName, $"截图预览 · 共 {imageItems.Count} 张", "\uEB9F"),
            Content = root,
            CloseButtonText = "关闭"
        });
    }

    private async Task OpenLocalFileAsync(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            await Launcher.LaunchFileAsync(file);
        }
        catch (Exception error) { SetStatus($"无法打开文件。{error.Message}"); }
    }

    private async Task OpenManageDialogAsync(GameLibraryEntry game)
    {
        if (_dialog is not null || XamlRoot is null) return;

        var theme = SettingsService.Current.TileTheme;
        var cardRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 10));
        var pillRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 6));
        Func<Task>? nextAction = null;
        var stack = new StackPanel { Spacing = 10, MinWidth = DialogContentWidth };

        // 启动入口状态与路径卡
        var targetTop = new Grid { ColumnSpacing = 8 };
        targetTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        targetTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        targetTop.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new FontIcon
                {
                    Glyph = "\uE71B",
                    FontSize = 12,
                    Foreground = game.IsAvailable ? LauncherPageTheme.Accent : LauncherPageTheme.Warning,
                    VerticalAlignment = VerticalAlignment.Center
                },
                new TextBlock
                {
                    Text = "启动入口",
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = LauncherPageTheme.Ink,
                    VerticalAlignment = VerticalAlignment.Center
                }
            }
        });
        var availBadge = new Border
        {
            CornerRadius = pillRadius,
            Padding = new Thickness(8, 2, 8, 2),
            Background = LauncherPageTheme.Card,
            BorderThickness = new Thickness(1),
            BorderBrush = game.IsAvailable ? LauncherPageTheme.Success : LauncherPageTheme.Warning,
            Child = new TextBlock
            {
                Text = game.IsAvailable ? "入口有效" : game.UnavailableLabel,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = game.IsAvailable ? LauncherPageTheme.Success : LauncherPageTheme.Warning
            }
        };
        Grid.SetColumn(availBadge, 1);
        targetTop.Children.Add(availBadge);

        var targetCardBody = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                targetTop,
                new Border
                {
                    CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(theme, 7)),
                    Padding = new Thickness(9, 6, 9, 6),
                    Background = LauncherPageTheme.Card,
                    BorderBrush = LauncherPageTheme.Border,
                    BorderThickness = new Thickness(1),
                    Child = new TextBlock
                    {
                        Text = game.IsLocalShortcut && !game.IsAvailable ? game.Executable ?? game.Target : game.LaunchTarget,
                        FontSize = 11.5,
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true,
                        Foreground = LauncherPageTheme.MutedInk
                    }
                }
            }
        };
        if (!game.IsPlatformGame && !game.IsAvailable)
            targetCardBody.Children.Add(new TextBlock
            {
                Text = "找不到游戏程序。请检查游戏目录或磁盘，移动游戏后可用「重新选择入口」指定新位置，已有记录会保留。",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 11.5,
                Foreground = LauncherPageTheme.Warning
            });
        var hasLauncher = LaunchService.HasLauncherEntry(game);
        var canBypassLauncher = LaunchService.CanBypassLauncher(game, out var realGameExe);
        if (!string.IsNullOrWhiteSpace(game.Arguments) || !string.IsNullOrWhiteSpace(game.WorkingDirectory) || hasLauncher)
        {
            var extraRow = new GameLibraryWrapPanel();
            if (!string.IsNullOrWhiteSpace(game.Arguments))
                extraRow.Children.Add(CreateQuickInfoChip("\uE756", $"参数：{game.Arguments}"));
            if (!string.IsNullOrWhiteSpace(game.WorkingDirectory))
                extraRow.Children.Add(CreateQuickInfoChip("\uE8B7", $"目录：{Path.GetFileName(Path.TrimEndingDirectorySeparator(game.WorkingDirectory))}"));
            if (canBypassLauncher && !string.IsNullOrWhiteSpace(realGameExe))
            {
                extraRow.Children.Add(CreateQuickInfoChip("\uE768", $"游戏本体：{Path.GetFileName(realGameExe)}"));
                if (game.Profile.BypassLauncher)
                    extraRow.Children.Add(CreateQuickInfoChip("\uE945", "已开启跳过启动器直启"));
            }
            else if (hasLauncher)
            {
                extraRow.Children.Add(CreateQuickInfoChip("\uE946", "启动器游戏 · 进一次游戏后自动识别本体"));
            }
            targetCardBody.Children.Add(extraRow);
        }
        stack.Children.Add(new Border
        {
            CornerRadius = cardRadius,
            Padding = new Thickness(12, 10, 12, 10),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Child = targetCardBody
        });

        ContentDialog? dialog = null;
        Button DialogAction(string label, string subtitle, string glyph, Func<Task> action, bool danger = false) =>
            CreateDialogActionTile(label, subtitle, glyph, () =>
            {
                nextAction = action;
                dialog?.Hide();
                return Task.CompletedTask;
            }, danger: danger);

        var items = new List<(string Label, string Subtitle, string Glyph, Func<Task> Action)>
        {
            ("编辑游戏资料", "名称、简介与启动项", "\uE70F", () => EditGameAsync(_games.Find(g => g.Id == game.Id) ?? game)),
            ("匹配资料壁纸", "在线搜索海报与简介", "\uE721", () => ScrapeManuallyAsync(_games.Find(g => g.Id == game.Id) ?? game)),
            ("选择背景壁纸", "自定义详情宽屏底图", "\uE91B", () => PickHeroAsync(_games.Find(g => g.Id == game.Id) ?? game)),
            ("选择本地封面", "自定义游戏海报", "\uEB9F", () => PickCoverAsync(_games.Find(g => g.Id == game.Id) ?? game)),
            ("方形封面", "选择方图或恢复默认", "\uE8B9", () => PickSquareCoverAsync(_games.Find(g => g.Id == game.Id) ?? game)),
            ("重新选择入口", "修复失效路径或更换启动程序", "\uE8DA", () => RepairAsync(_games.Find(g => g.Id == game.Id) ?? game))
        };
        if (canBypassLauncher)
        {
            items.Add(game.Profile.BypassLauncher
                ? ("关闭直启本体", "恢复为先打开游戏启动器", "\uE777", () => ToggleBypassLauncherAsync(_games.Find(g => g.Id == game.Id) ?? game))
                : ("跳过启动器直启", "点击开始直接启动游戏本体", "\uE768", () => ToggleBypassLauncherAsync(_games.Find(g => g.Id == game.Id) ?? game)));
            if (game.Profile.BypassLauncher)
                items.Add(("打开游戏启动器", "用于更新版本或切换账号", "\uE8A7", () => LaunchOriginalLauncherAsync(_games.Find(g => g.Id == game.Id) ?? game)));
        }

        var actionsGrid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        actionsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actionsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var rowCount = (items.Count + 1) / 2;
        for (var r = 0; r < rowCount; r++)
            actionsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (var i = 0; i < items.Count; i++)
        {
            var btn = DialogAction(items[i].Label, items[i].Subtitle, items[i].Glyph, items[i].Action);
            Grid.SetRow(btn, i / 2);
            Grid.SetColumn(btn, i % 2);
            if (i == items.Count - 1 && items.Count % 2 == 1) Grid.SetColumnSpan(btn, 2);
            actionsGrid.Children.Add(btn);
        }
        stack.Children.Add(actionsGrid);

        stack.Children.Add(new Border { Height = 1, Background = LauncherPageTheme.Border, Opacity = 0.28, Margin = new Thickness(0, 2, 0, 2) });
        stack.Children.Add(DialogAction("从仓库移除", "仅移除记录，保留本地游戏与存档", "\uE74D",
            () => RemoveAsync(_games.Find(g => g.Id == game.Id) ?? game), danger: true));

        var sourceTag = string.IsNullOrWhiteSpace(game.Platform) ? "本地游戏" : ShortPlatformLabel(game.Platform);
        dialog = new ContentDialog
        {
            Title = CreateDialogHeader("安装与管理", $"{game.DisplayName} · {sourceTag}", "\uE9E9"),
            Content = new ScrollViewer { Content = stack, MaxHeight = DialogMaxScrollHeight(168) },
            CloseButtonText = "关闭"
        };

        await ShowDialogAsync(dialog);
        if (nextAction is not null) await nextAction();
    }

    private Task ToggleBypassLauncherAsync(GameLibraryEntry game)
    {
        var next = !game.Profile.BypassLauncher;
        GameLibraryStore.Update(game.Id, current => current with
        {
            Profile = current.Profile with { BypassLauncher = next }
        });
        Reload();
        SetStatus(next
            ? $"已开启「{game.DisplayName}」跳过启动器直启；如需更新游戏，可在安装与管理中点「打开游戏启动器」。"
            : $"已恢复「{game.DisplayName}」通过启动器启动。");
        return Task.CompletedTask;
    }

    private async Task LaunchOriginalLauncherAsync(GameLibraryEntry game)
    {
        if (_launching) return;
        if (App.Main is not { } main) return;
        _launching = true;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try
        {
            var hide = !main.IsFullscreen;
            if (hide) await main.HideForLaunchAsync(timeout.Token);
            else main.PrepareForExternalLaunch();
            var result = await Task.Run(() => LaunchService.LaunchLibraryLauncherAsync(game, timeout.Token));
            if (!result.Success) SetStatus($"打开启动器失败：{result.Message}");
            else SetStatus(null);
        }
        catch (Exception ex)
        {
            SetStatus($"打开启动器失败：{ex.Message}");
        }
        finally { _launching = false; }
    }

    private static Border CreateDetailCard(UIElement child) => new()
    {
        CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(SettingsService.Current.TileTheme, 10)),
        Padding = new Thickness(14, 12, 14, 12),
        Background = LauncherPageTheme.Card,
        BorderBrush = LauncherPageTheme.Border,
        BorderThickness = new Thickness(1),
        Child = child
    };

    private static StackPanel CreateSectionHeader(string title, string? glyph = null)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (!string.IsNullOrWhiteSpace(glyph))
        {
            panel.Children.Add(new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(GameThemeVisuals.PanelCornerRadius(SettingsService.Current.TileTheme, 6)),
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
            });
        }
        else
        {
            panel.Children.Add(new Border
            {
                Width = 3,
                Height = 14,
                CornerRadius = new CornerRadius(1.5),
                Background = LauncherPageTheme.Accent,
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = LauncherPageTheme.Ink,
            VerticalAlignment = VerticalAlignment.Center
        });
        return panel;
    }

    private static Grid CreateCardIconHeader(string title, string subtitle, string glyph)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        grid.Children.Add(new Border
        {
            Width = 3, Height = 30, CornerRadius = new CornerRadius(1.5),
            Background = LauncherPageTheme.Accent, VerticalAlignment = VerticalAlignment.Center
        });
        var badge = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(7),
            Background = LauncherPageTheme.AccentTint,
            BorderBrush = LauncherPageTheme.AccentBorder, BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = glyph, FontSize = 15, Foreground = LauncherPageTheme.Accent }
        };
        Grid.SetColumn(badge, 1);
        grid.Children.Add(badge);

        var textStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock { Text = title, FontSize = 14.5, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Ink });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            textStack.Children.Add(new TextBlock
            {
                Text = subtitle, FontSize = 11.5, Foreground = LauncherPageTheme.MutedInk,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        Grid.SetColumn(textStack, 2);
        grid.Children.Add(textStack);
        return grid;
    }

    private static Border CreateMetaPill(string text, bool overPhoto, bool accent = false, bool warning = false)
    {
        Brush bg;
        Brush border;
        Brush fg;
        if (warning)
        {
            bg = new SolidColorBrush(Color.FromArgb(42, 255, 196, 84));
            border = LauncherPageTheme.Warning;
            fg = LauncherPageTheme.Warning;
        }
        else if (overPhoto)
        {
            bg = accent ? new SolidColorBrush(Color.FromArgb(72, LauncherPageTheme.Accent.Color.R, LauncherPageTheme.Accent.Color.G, LauncherPageTheme.Accent.Color.B))
                : new SolidColorBrush(Color.FromArgb(64, 255, 255, 255));
            border = accent ? LauncherPageTheme.AccentBorder : new SolidColorBrush(Color.FromArgb(64, 255, 255, 255));
            fg = new SolidColorBrush(Color.FromArgb(245, 255, 255, 255));
        }
        else
        {
            bg = accent ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
            border = accent ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border;
            fg = LauncherPageTheme.Ink;
        }

        return new Border
        {
            Margin = new Thickness(0, 0, 5, 5),
            Padding = new Thickness(7, 2.5, 7, 2.5),
            CornerRadius = new CornerRadius(6),
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            Child = new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = fg }
        };
    }

    private static HyperlinkButton CreateCompactLink(string label, Uri uri) => new()
    {
        Content = $"{label} ↗",
        NavigateUri = uri,
        Padding = new Thickness(8, 4, 8, 4),
        Margin = new Thickness(0, 2, 6, 0),
        FontSize = 11.5
    };

    private Button PrimaryActionButton(string label, string glyph, Func<Task> action, bool warning = false)
    {
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = glyph, FontSize = 13 },
                new TextBlock { Text = label, FontSize = 13.5, FontWeight = FontWeights.SemiBold }
            }
        };
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinHeight = 40,
            Padding = new Thickness(14, 7, 14, 7),
            CornerRadius = new CornerRadius(8),
            Background = warning ? LauncherPageTheme.AccentTint : LauncherPageTheme.Accent,
            Foreground = warning ? LauncherPageTheme.Warning : LauncherPageTheme.OnAccent,
            BorderBrush = warning ? LauncherPageTheme.Warning : LauncherPageTheme.Accent,
            BorderThickness = new Thickness(1)
        };
        AutomationProperties.SetName(button, label);
        BindAsyncAction(button, action);
        return button;
    }

    private Button KeyCapActionButton(string label, string glyph, Func<Task> action)
    {
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = glyph, FontSize = 13, Foreground = LauncherPageTheme.Accent },
                new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Ink }
            }
        };
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinHeight = 38,
            Padding = new Thickness(12, 6, 12, 6),
            CornerRadius = new CornerRadius(8),
            Background = LauncherPageTheme.AccentTint,
            BorderBrush = LauncherPageTheme.AccentBorder,
            BorderThickness = new Thickness(1, 1, 1, 2)
        };
        AutomationProperties.SetName(button, label);
        BindAsyncAction(button, action);
        return button;
    }

    private Button SecondaryIconButton(string label, string glyph, Func<Task> action)
    {
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            HorizontalAlignment = HorizontalAlignment.Left,
            Children =
            {
                new FontIcon { Glyph = glyph, FontSize = 13.5, Foreground = LauncherPageTheme.Accent },
                new TextBlock
                {
                    Text = label, FontSize = 12.5, FontWeight = FontWeights.SemiBold,
                    Foreground = LauncherPageTheme.Ink, TextTrimming = TextTrimming.CharacterEllipsis
                }
            }
        };
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            MinHeight = 38,
            Padding = new Thickness(11, 7, 10, 7),
            CornerRadius = new CornerRadius(8),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1)
        };
        AutomationProperties.SetName(button, label);
        BindAsyncAction(button, action);
        return button;
    }

    private Button DangerActionButton(string label, string glyph, Func<Task> action)
    {
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = glyph, FontSize = 13, Foreground = LauncherPageTheme.Danger },
                new TextBlock { Text = label, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = LauncherPageTheme.Danger }
            }
        };
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinHeight = 36,
            Padding = new Thickness(12, 6, 12, 6),
            CornerRadius = new CornerRadius(8),
            Background = LauncherPageTheme.Surface,
            BorderBrush = LauncherPageTheme.Danger,
            BorderThickness = new Thickness(1)
        };
        AutomationProperties.SetName(button, label);
        BindAsyncAction(button, action);
        return button;
    }

    private void BindAsyncAction(Button button, Func<Task> action)
    {
        button.Click += async (_, _) =>
        {
            try { await action(); }
            catch (Exception error) { SetStatus(error.Message); }
        };
    }

    private async Task LaunchAsync(GameLibraryEntry game)
    {
        if (_launching || App.Main is not { } main) return;
        if (!game.IsAvailable)
        {
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Error);
            SetStatus($"{game.UnavailableLabel}，请重新选择入口。");
            return;
        }
        _launching = true;
        if (SettingsService.Current.UiSoundEnabled)
        {
            var isBigScreen = main.IsFullscreen || SettingsService.Current.XboxBigScreenMode;
            var profile = isBigScreen
                ? SettingsService.Current.BigScreenTheme switch
                {
                    BigScreenTheme.Xbox => UiSoundProfile.Xbox,
                    BigScreenTheme.Switch => UiSoundProfile.Switch,
                    _ => UiSoundProfile.PlayStation
                }
                : UiSoundProfile.Default;
            UiSound.Play(isBigScreen ? UiSoundKind.LaunchGame : UiSoundKind.Confirm, profile);
        }
        SetStatus(null);
        if (_game?.Id == game.Id) ApplyHeroRunningState(game, running: _heroGameRunning);
        var hide = SettingsService.Current.HideAfterLaunch && !SettingsService.Current.StartMenuMode;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try
        {
            // 先展开游戏壁纸过渡遮盖（不抢焦点），再收起启动器并启动游戏
            GameLaunchTransitionService.Begin(game, WinRT.Interop.WindowNative.GetWindowHandle(main));
            await Task.Delay(160, timeout.Token);
            if (hide) await main.HideForLaunchAsync(timeout.Token);
            else main.PrepareForExternalLaunch();
            var result = await Task.Run(() => LaunchService.LaunchLibraryGameAsync(game, timeout.Token));
            if (!result.Success) throw new InvalidOperationException(result.Message);
            SetStatus(null);
            _launchGraceUntilMs = Environment.TickCount64 + 6000;
            GameLibrarySessions.NotifyLaunched(game);
            try { GameLibraryStore.Update(game.Id, item => item.RecordLaunch(DateTimeOffset.Now)); Reload(); }
            catch (Exception error) { SetStatus($"游戏已启动，最近启动记录保存失败。{error.Message}"); }
            if (_game?.Id == game.Id) StartDetailRunStateMonitor(_game);
        }
        catch (Exception error)
        {
            _launchGraceUntilMs = 0;
            GameLaunchTransitionService.DismissFast();
            if (main.IsCurrentPage(this))
            {
                if (hide) main.ShowFromTray();
                else main.RestoreAfterExternalLaunchFailure();
            }
            SetStatus(error is OperationCanceledException ? "启动已取消或超时" : error.Message);
        }
        finally
        {
            _launching = false;
            if (_game?.Id == game.Id) ApplyHeroRunningState(_game, running: _heroGameRunning);
        }
    }

    private uint? _hintPressPointerId;
    private Point _hintPressOrigin;

    private void OnDetailHintBarPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(DetailActionHintBar);
        if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse
            && !point.Properties.IsLeftButtonPressed)
            return;

        _hintPressPointerId = e.Pointer.PointerId;
        _hintPressOrigin = point.Position;
        DetailHintContent.Opacity = 0.72;
        DetailActionHintBar.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnDetailHintBarPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_hintPressPointerId != e.Pointer.PointerId) return;
        _hintPressPointerId = null;
        DetailHintContent.Opacity = 1.0;
        DetailActionHintBar.ReleasePointerCapture(e.Pointer);
        e.Handled = true;

        var pos = e.GetCurrentPoint(DetailActionHintBar).Position;
        var dx = pos.X - _hintPressOrigin.X;
        var dy = pos.Y - _hintPressOrigin.Y;
        var inside = pos.X >= -14 && pos.X <= DetailActionHintBar.ActualWidth + 14
            && pos.Y >= -14 && pos.Y <= DetailActionHintBar.ActualHeight + 14;
        if (!inside || (dx * dx + dy * dy) > 24 * 24) return;

        if (_detailNavSwipedAt != long.MinValue && Environment.TickCount64 - _detailNavSwipedAt < 280) return;
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Back);
        if (_game is not null)
        {
            if (_saveSettingsOpen) { CloseSaveSettings(); return; }
            if (_optiSettingsOpen) { CloseOptiSettings(); return; }
            if (_displayLosslessSettingsOpen) { CloseDisplayLosslessSettings(); return; }
            if (_gamepadMapEditorOpen) { CloseGamepadMapEditor(); return; }
            if (IsModInSubView)
            {
                CloseModSubView();
                return;
            }
        }
        GoBack();
    }

    private void OnHintBarPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (_hintPressPointerId != e.Pointer.PointerId) return;
        _hintPressPointerId = null;
        if (DetailHintContent is not null) DetailHintContent.Opacity = 1.0;
    }

    internal void GoBackFromGesture() => GoBack();

    private void GoBack() => GoBack(dismissWhileGameRunning: true);

    /// <param name="dismissWhileGameRunning">
    /// 卡片对应的库内游戏正在运行（游戏中呼出卡片）时，返回键直接隐藏仓库回到游戏，
    /// 不再退回仓库主页；桌面上没有运行该游戏时照常返回仓库主页。
    /// </param>
    private void GoBack(bool dismissWhileGameRunning, bool controllerBack = false)
    {
        if (TryCloseOpenComboBox()) return;
        if (TryCloseModCategoryFlyout()) return;
        if (_dialog is not null) { _dialog.Hide(); return; }
        if (IsModWebModalOpen) { CloseModWebModal(cancelled: true, userInitiated: true); return; }
        if (IsCapturing)
        {
            _cancelMappingCapture?.Invoke();
            return;
        }
        if (_game is not null && CurrentDetailCardId == GameLibraryCardIds.Save && _saveSettingsOpen)
        {
            CloseSaveSettings();
            return;
        }
        if (_game is not null && CurrentDetailCardId == GameLibraryCardIds.OptiScaler && _optiSettingsOpen)
        {
            CloseOptiSettings();
            return;
        }
        if (_game is not null && CurrentDetailCardId == GameLibraryCardIds.Display && _displayLosslessSettingsOpen)
        {
            CloseDisplayLosslessSettings();
            return;
        }
        if (_game is not null && CurrentDetailCardId == GameLibraryCardIds.GamepadMap && _gamepadMapEditorOpen)
        {
            CloseGamepadMapEditor();
            return;
        }
        if (_game is not null && CurrentDetailCardId == GameLibraryCardIds.Mod && IsModInSubView)
        {
            CloseModSubView(controllerBack);
            return;
        }
        if (_game is null)
        {
            if (SearchBarHost.Visibility == Visibility.Visible)
            {
                CloseSearch();
            }
            else App.Main?.DismissGameLibrary(this, controllerBack);
            return;
        }
        if (IsBigScreenMode || (dismissWhileGameRunning && IsDetailGameRunning(_game)))
        {
            App.Main?.DismissGameLibrary(this, controllerBack);
            return;
        }
        _game = null;
        _hideOnlineCards = false;
        EnsureLibraryGridRefreshed();
        UpdateLibraryStatusVisibility();
        BeginCloseDetailContent();
        AnimateExitDetailView(FinalizeClearDetailContent);
        ResumeSpotlightForCurrentSelection();
        FocusLibrary();
    }

    private void ResetDetailToLibraryHome()
    {
        if (_game is null) return;
        if (IsBigScreenMode)
        {
            App.Main?.DismissGameLibrary(this);
            return;
        }
        _activeSaveSettingsControl?.CancelPendingOperations();
        _activeSaveSettingsControl = null;
        _saveSettingsOpen = false;
        _optiSettingsOpen = false;
        _displayLosslessSettingsOpen = false;
        if (_gamepadMapEditorOpen) StopGamepadMapCapture();
        _gamepadMapEditorOpen = false;
        if (IsModInSubView) ResetModViewState();
        _game = null;
        _hideOnlineCards = false;
        EnsureLibraryGridRefreshed();
        ClearDetailContent();
        GameView.Visibility = Visibility.Collapsed;
        GameView.IsHitTestVisible = false;
        ResetCardVisual(GameView);
        LibraryNavigation.Visibility = Visibility.Visible;
        LibraryView.Visibility = Visibility.Visible;
        LibraryView.IsHitTestVisible = true;
        ResetCardVisual(LibraryView);
        UpdateLibraryStatusVisibility();
        ResumeSpotlightForCurrentSelection();
        FocusLibrary();
    }

    internal void FocusLibrary()
    {
        if (!IsLoaded || App.Main?.IsCurrentPage(this) != true) return;
        if (_game is not null)
        {
            if (_detailCursor is null && !_detailCursorOnNavBar) FocusDetailContent();
            return;
        }
        if (GameGrid.SelectedItem is not { } selected)
        {
            if (AddButton.Visibility == Visibility.Visible) AddButton.Focus(FocusState.Programmatic);
            else AddToolbarButton.Focus(FocusState.Programmatic);
            return;
        }
        GameGrid.ScrollIntoView(selected);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!IsLoaded || App.Main?.IsCurrentPage(this) != true || _dialog is not null
                || _game is not null || GameGrid.SelectedItem != selected) return;
            if (GameGrid.ContainerFromItem(selected) is Control control) control.Focus(FocusState.Programmatic);
            else GameGrid.Focus(FocusState.Programmatic);
        });
    }

    internal void HandleGamepad(GamepadButtons buttons)
    {
        if (XamlRoot is null) return;
        // 若当前有展开中的 ComboBox 下拉框，优先由其消费所有按键（B 仅收起下拉框，不退出设置/弹窗）
        if (FindOpenComboBox() is { } openCombo)
        {
            HandleOpenComboGamepad(openCombo, buttons, inDialog: _dialog is not null);
            return;
        }
        if (_modCategoryFlyoutOpen)
        {
            HandleModCategoryFlyoutGamepad(buttons);
            return;
        }
        if (buttons.HasFlag(GamepadButtons.B)) { GoBack(dismissWhileGameRunning: true, controllerBack: true); return; }
        if (_dialog is { } dialog) { HandleDialogGamepad(dialog, buttons); return; }
        var trigger = buttons & (GamepadButtons.LeftTrigger | GamepadButtons.RightTrigger);
        if (trigger is GamepadButtons.LeftTrigger or GamepadButtons.RightTrigger)
        {
            SwitchCard(trigger == GamepadButtons.LeftTrigger ? -1 : 1);
            return;
        }
        if (_game is not null)
        {
            if (HandleDetailGamepad(buttons)) return;
        }
        if (_game is null)
        {
            if (buttons.HasFlag(GamepadButtons.X)) { _ = OpenAddAsync(); return; }
            if (buttons.HasFlag(GamepadButtons.Y))
            {
                if (GameGrid.SelectedItem is GameLibraryEntry detailTarget) OpenGame(detailTarget);
                return;
            }
            if (buttons.HasFlag(GamepadButtons.Menu)) { OpenSearch(); return; }
        }
        var focus = FocusManager.GetFocusedElement(XamlRoot);
        if (buttons.HasFlag(GamepadButtons.A))
        {
            if (focus is ToggleButton toggle)
            {
                if (toggle.IsEnabled) toggle.IsChecked = toggle.IsChecked != true;
                return;
            }
            if (focus is ButtonBase button && Invoke(button)) return;
            if (focus is ComboBox combo) { combo.IsDropDownOpen = !combo.IsDropDownOpen; return; }
            if (focus is not TextBox and not ComboBox && _game is null && GameGrid.SelectedItem is GameLibraryEntry selected)
            {
                StopSpotlightVideo();
                _ = selected.IsAvailable ? LaunchAsync(selected) : RepairAsync(selected);
            }
            return;
        }
        var direction = GamepadDirection(buttons);
        if (direction == FocusNavigationDirection.None) return;
        FocusManager.TryMoveFocus(direction, new FindNextElementOptions { SearchRoot = this });
        if (_game is null && FocusManager.GetFocusedElement(XamlRoot) is GridViewItem { Content: GameLibraryEntry focused })
            GameGrid.SelectedItem = focused;
    }

    private static ScrollViewer? FindFirstScrollableViewer(DependencyObject? root)
    {
        if (root is null) return null;
        if (root is ScrollViewer sv && sv.ScrollableHeight > 0) return sv;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindFirstScrollableViewer(VisualTreeHelper.GetChild(root, i));
            if (found is not null) return found;
        }
        return null;
    }

    private static FocusNavigationDirection GamepadDirection(GamepadButtons buttons) =>
        (buttons & GamepadService.DirectionMask) switch
        {
            GamepadButtons.DPadUp => FocusNavigationDirection.Up,
            GamepadButtons.DPadDown => FocusNavigationDirection.Down,
            GamepadButtons.DPadLeft => FocusNavigationDirection.Left,
            GamepadButtons.DPadRight => FocusNavigationDirection.Right,
            _ => FocusNavigationDirection.None
        };

    private static bool Invoke(ButtonBase button)
    {
        if ((FrameworkElementAutomationPeer.CreatePeerForElement(button)?.GetPattern(PatternInterface.Invoke)) is not IInvokeProvider invoke)
            return false;
        if (button.IsEnabled) invoke.Invoke();
        return true;
    }

    private void SearchClicked(object sender, RoutedEventArgs e)
    {
        if (SearchBarHost.Visibility == Visibility.Visible) CloseSearch();
        else OpenSearch();
    }

    private void ClearSearchClicked(object sender, RoutedEventArgs e) => CloseSearch();

    private void OpenSearch()
    {
        if (_game is not null || _dialog is not null) return;
        SearchBarHost.Visibility = Visibility.Visible;
        SearchButton.Background = LauncherPageTheme.AccentTint;
        SearchButton.BorderBrush = LauncherPageTheme.AccentBorder;
        SearchBox.Focus(FocusState.Keyboard);
        SearchBox.SelectAll();
    }

    private void CloseSearch()
    {
        SearchBarHost.Visibility = Visibility.Collapsed;
        SearchBox.Text = "";
        ApplyThemeVisuals(SettingsService.Current.TileTheme);
        RefreshLibrary();
        FocusLibrary();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchBarHost.Visibility == Visibility.Visible) RefreshLibrary();
    }

    private void PageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        if (Environment.TickCount64 - _lastComboClosedTickMs < 140)
        {
            e.Handled = true;
            return;
        }
        GoBack();
        e.Handled = true;
    }

    private void GameGridKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_game is not null || _dialog is not null
            || FocusManager.GetFocusedElement(XamlRoot) is not GridViewItem { Content: GameLibraryEntry game }) return;
        if (e.Key == VirtualKey.Enter)
        {
            StopSpotlightVideo();
            _ = game.IsAvailable ? LaunchAsync(game) : RepairAsync(game);
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Y)
        {
            OpenGame(game);
            e.Handled = true;
        }
    }

    private async void AddClicked(object sender, RoutedEventArgs e) => await OpenAddAsync();

    private FileOpenPicker Picker(params string[] extensions)
    {
        var picker = new FileOpenPicker();
        var owner = _externalHostWindow ?? App.Main;
        if (owner is not null)
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
        foreach (var extension in extensions) picker.FileTypeFilter.Add(extension);
        return picker;
    }

    private async Task RepairAsync(GameLibraryEntry game)
    {
        try
        {
            var file = await Picker(".exe", ".lnk", ".url").PickSingleFileAsync();
            if (file is null) return;
            if (GameLibraryImport.FromFile(file.Path) is not { IsAvailable: true } newTarget)
            {
                SetStatus("入口不可用，请选择游戏主程序或指向它的有效快捷方式。");
                return;
            }
            await ChangeGame(game, entry => entry.WithLaunchEntry(newTarget));
        }
        catch (Exception error) { SetStatus(error.Message); }
    }

    private async Task EditGameAsync(GameLibraryEntry game)
    {
        var isExe = Path.GetExtension(game.Target).Equals(".exe", StringComparison.OrdinalIgnoreCase);
        var name = CreateDialogTextBox(game.DisplayName, "输入游戏显示名称…");
        var description = CreateDialogTextBox(game.Description ?? "", "输入游戏简介或个人备注…", multiline: true, minHeight: 78);
        var arguments = CreateDialogTextBox(game.Arguments ?? "", "例如：-fullscreen -dx11");
        var directory = CreateDialogTextBox(game.WorkingDirectory ?? "", "留空则默认使用程序所在目录");

        var basicStack = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                CreateDialogLabeledField("显示名称", name, "仅用于显示，留空恢复默认名"),
                CreateDialogLabeledField("游戏简介", description, "选填")
            }
        };

        var root = new StackPanel
        {
            Spacing = 10,
            MinWidth = DialogContentWidth,
            Children =
            {
                CreateDialogSectionCard("基础资料", "自定义展示名称与详情页简介", "\uE8A1", basicStack)
            }
        };

        if (isExe)
        {
            var launchStack = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    CreateDialogLabeledField("启动参数", arguments, "选填"),
                    CreateDialogLabeledField("工作目录", directory, "选填")
                }
            };
            root.Children.Add(CreateDialogSectionCard("启动选项", "仅对本地 .exe 启动入口生效", "\uE756", launchStack));
        }

        var sourceTag = string.IsNullOrWhiteSpace(game.Platform) ? "本地游戏" : ShortPlatformLabel(game.Platform);
        var dialog = new ContentDialog
        {
            Title = CreateDialogHeader("编辑游戏资料", $"{game.DisplayName} · {sourceTag}", "\uE70F"),
            Content = new ScrollViewer { Content = root, MaxHeight = DialogMaxScrollHeight(168) },
            PrimaryButtonText = "保存",
            CloseButtonText = "取消"
        };
        if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
        await ChangeGame(game, current => current with
        {
            CustomName = name.Text.Trim() == current.DisplayName ? current.CustomName : Optional(name.Text),
            CustomDescription = description.Text == (current.Description ?? "") ? current.CustomDescription : description.Text,
            Arguments = isExe ? Optional(arguments.Text) : current.Arguments,
            WorkingDirectory = isExe ? Optional(directory.Text) : current.WorkingDirectory
        });
    }

    private async Task RemoveAsync(GameLibraryEntry game)
    {
        if (await ShowConfirmDialogAsync(
                "从仓库移除",
                $"确定移除「{game.DisplayName}」的游戏库记录？",
                "移除",
                subtitle: "不会影响硬盘中的游戏本体与存档",
                glyph: "\uE74D",
                tone: DialogTone.Danger,
                detailNote: "仅移除 GameLocker 仓库条目，本地游戏文件与存档备份均会完整保留，可随时重新导入。") != ContentDialogResult.Primary)
            return;
        try
        {
            GameLibraryStore.Remove(game.Id);
            if (IsDialogHostOnly)
            {
                Reload();
                GameLibrarySessions.Update(_games);
                return;
            }
            GoBack(dismissWhileGameRunning: false);
            Reload();
            GameLibrarySessions.Update(_games);
            FocusLibrary();
        }
        catch (Exception error) { SetStatus(error.Message); }
    }

    private Task<bool> ChangeGame(GameLibraryEntry game, Func<GameLibraryEntry, GameLibraryEntry> edit)
    {
        try
        {
            if (!GameLibraryStore.Update(game.Id, edit))
            {
                SetStatus("这款游戏已从库中移除");
                return Task.FromResult(false);
            }
            Reload();
            GameLibrarySessions.Update(_games);
            if (!IsDialogHostOnly) RefreshDetailContent();
            SetStatus(null);
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
            return Task.FromResult(true);
        }
        catch (Exception error)
        {
            SetStatus(error.Message);
            return Task.FromResult(false);
        }
    }

    private Task<ContentDialogResult> ShowDialogAsync(string title, object content, string primary) =>
        ShowDialogAsync(new ContentDialog { Title = title, Content = content, PrimaryButtonText = primary, CloseButtonText = "取消" });

    private async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        if (_dialog is not null || XamlRoot is null) return ContentDialogResult.None;
        dialog.XamlRoot = XamlRoot;
        _dialogOverrideResult = null;
        ApplyThemeToDialog(dialog);
        _dialog = dialog;
        if (!IsDialogHostOnly)
        {
            StopSpotlightVideo();
            _detailGlow?.Hide();
        }
        try
        {
            var result = await dialog.ShowAsync();
            return _dialogOverrideResult ?? result;
        }
        finally
        {
            CleanupDialogGamepad(dialog);
            _dialogOverrideResult = null;
            _dialog = null;
            if (IsDialogHostOnly) HostedDialogClosed?.Invoke();
            if (!IsDialogHostOnly)
            {
                if (_game is not null && _detailCursor is { IsLoaded: true } cursor)
                    _detailGlow?.Show(cursor);
                else if (_game is null)
                    ResumeSpotlightForCurrentSelection();
            }
        }
    }

    private static TextBlock Body(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap,
        Foreground = (Brush)Application.Current.Resources["LauncherPageInk"] };

    private Button ActionButton(string label, Func<Task> action)
    {
        var button = CreateActionButton(label);
        BindAsyncAction(button, action);
        return button;
    }

    private static Button CreateActionButton(string label) =>
        new()
        {
            Content = label,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinHeight = 36,
            CornerRadius = new CornerRadius(8),
            Background = LauncherPageTheme.Surface,
            Foreground = LauncherPageTheme.Ink,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1)
        };

    private static string? Optional(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private void SetStatus(string? value)
    {
        if (IsDialogHostOnly)
        {
            _externalStatus?.Invoke(value);
            return;
        }
        _statusToastTimer?.Stop();
        var text = string.IsNullOrWhiteSpace(value) ? "" : value.Trim();
        if (text.Length == 0)
        {
            ClearStatusToast();
            return;
        }

        _statusMessage = text;
        _statusToastActive = true;
        _statusIsWarning = text.Contains("失败", StringComparison.Ordinal)
            || text.Contains("无法", StringComparison.Ordinal)
            || text.Contains("失效", StringComparison.Ordinal)
            || text.Contains("超时", StringComparison.Ordinal)
            || text.Contains("未找到", StringComparison.Ordinal)
            || text.Contains("移除", StringComparison.Ordinal)
            || text.Contains("变更", StringComparison.Ordinal)
            || text.Contains("异常", StringComparison.Ordinal)
            || text.Contains("未能", StringComparison.Ordinal);
        _statusIsSuccess = !_statusIsWarning && (text.Contains("已添加", StringComparison.Ordinal)
            || text.Contains("已更新", StringComparison.Ordinal)
            || text.Contains("已完成", StringComparison.Ordinal)
            || text.Contains("成功", StringComparison.Ordinal));

        if (_game is not null && _detailNavExpanded)
        {
            _restoreDetailNavAfterToast = true;
            SetDetailNavExpanded(false, animate: true);
        }

        UpdateLibraryStatusVisibility();

        if (_statusToastTimer is null)
        {
            _statusToastTimer = DispatcherQueue.CreateTimer();
            _statusToastTimer.Interval = TimeSpan.FromSeconds(2);
            _statusToastTimer.IsRepeating = false;
            _statusToastTimer.Tick += (_, _) => ClearStatusToast();
        }
        _statusToastTimer.Start();
    }

    private void ClearStatusToast()
    {
        _statusToastTimer?.Stop();
        var restoreNav = _restoreDetailNavAfterToast;
        _restoreDetailNavAfterToast = false;
        _statusMessage = "";
        _statusToastActive = false;
        _statusIsWarning = false;
        _statusIsSuccess = false;
        UpdateLibraryStatusVisibility();
        if (restoreNav && _game is not null && !_detailNavExpanded)
            SetDetailNavExpanded(true, animate: true, autoRetract: false);
    }
}
