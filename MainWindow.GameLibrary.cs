using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;

namespace GameLocker;

public sealed partial class MainWindow
{
    private bool _gameLibrarySideConflict;
    private bool _dismissingGameLibrary;
    private bool _closingBigScreenGame;
    private int _edgeRequest;
    private int _parkedLibraryVersion;
    private GameLibraryPage? _pendingLibraryRelease;

    // UI 忙时只执行最后一次滑入意图，不积压过期的导航、激活和布局操作。
    private void QueueEdgeSummon(SummonPage page)
    {
        var request = Interlocked.Increment(ref _edgeRequest);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_exiting || request != Volatile.Read(ref _edgeRequest) || LibraryInputBlocked || _closingBigScreenGame) return;
            try
            {
                if (page == SummonPage.Library)
                {
                    if (GameLibraryEdgeAvailable && (!_inGameLibrary || !_shown || !IsLauncherForeground))
                        ShowFromTray(SummonPage.Library);
                }
                else if (SettingsService.Current.EdgeGestureSummon && (_inGameLibrary || !_shown || !IsLauncherForeground))
                    ShowLauncherFromTray();
            }
            catch (Exception ex) { DebugLog.Write($"[边缘切换] {page} {ex}"); }
        });
    }
    private MsiClawButton? _clawButton;
    private readonly MsiClawSession _clawSession = new();
    internal MsiClawButton.State ClawButtonStatus { get; private set; }
    private Frame Root => _inGameLibrary ? GameLibraryFrame : LauncherFrame;

    private DockSide LauncherDockSideForLibrary => SettingsService.Current.XboxBigScreenMode
        ? DockSide.Right
        : SettingsService.Current.StartMenuMode
        ? StartMenuEdge() switch
        {
            SummonEdge.Left => DockSide.Left,
            SummonEdge.Right => DockSide.Right,
            _ => DockSide.Center
        }
        : SettingsService.Current.SidebarSide;

    internal (DockSide Side, bool Conflict) GameLibraryDockPosition => SettingsService.Current.XboxBigScreenMode
        ? (DockSide.Left, false)
        : GameLibrarySummonSettings.ResolveSide(
            SettingsService.Current.GameLibraryDockSide, LauncherDockSideForLibrary);

    internal bool IsGameLibrarySideAvailable(GameLibrarySide side) =>
        !GameLibrarySummonSettings.ResolveSide(side, LauncherDockSideForLibrary).Conflict;

    private static bool WantsGameLibraryEdge(AppSettings settings) =>
        (settings.GameLibraryEnabled && settings.GameLibraryEdgeSummon)
        || (settings.XboxBigScreenMode && (settings.GameLibraryEdgeSummon || settings.EdgeGestureSummon));

    internal bool GameLibraryEdgeAvailable => _edgePolicyReady && WantsGameLibraryEdge(SettingsService.Current)
        && !GameLibraryDockPosition.Conflict;

    private SummonEdge LauncherGestureEdge()
    {
        if (SettingsService.Current.XboxBigScreenMode) return SummonEdge.Right;
        if (SettingsService.Current.StartMenuMode) return StartMenuEdge();
        if (_fullscreen || (_inGameLibrary && _restoreFullscreenAfterGameLibrary)) return SummonEdge.Top;
        return SettingsService.Current.SidebarSide switch
        {
            DockSide.Left => SummonEdge.Left,
            DockSide.Right => SummonEdge.Right,
            _ => SummonEdge.Top
        };
    }

    internal void SyncGameLibraryGamepad()
    {
        SyncClawButton();
        SyncKeyboardHook();
        SyncHandheldButtons();
        ApplyCardCombo();
    }

    private volatile bool _previewBackButtons;
    internal bool IsMappingSourcePreview => _previewBackButtons;

    internal void SetBackButtonPreview(bool enabled)
    {
        if (_previewBackButtons == enabled) return;
        _previewBackButtons = enabled;
        SyncBackButtonListeners(immediateRestore: false);
    }

    internal void SyncBackButtonListeners() => SyncBackButtonListeners(immediateRestore: true);

    private void SyncBackButtonListeners(bool immediateRestore)
    {
        if (_exiting) return;
        SyncKeyboardHook();
        var active = _previewBackButtons ? GamepadService.BackButtonMask : GamepadRemapService.ActiveBackButtons;
        HandheldBackTakeoverService.SyncDemand(
            wantActive: active != GamepadButtons.None,
            activeBackButtons: active,
            configuredSignals: SettingsService.Current.BackButtonSignals,
            immediateRestore: immediateRestore);
    }

    internal void SyncHandheldButtons()
    {
        if (_exiting) return;
        var settings = SettingsService.Current;
        var libraryActive = settings.GameLibraryEnabled || settings.XboxBigScreenMode;
        var launcherId = settings.LauncherHandheldButton;
        var libraryId = libraryActive ? settings.EffectiveGameLibraryHandheldButton : "";
        var backHidIds = BackButtonInputService.GetRequiredHidIds(settings.BackButtonSignals);
        var needBackHid = BackButtonInputService.NeedsHidListener(
            settings.BackButtonSignals,
            HandheldButtonService.DetectedBrand,
            _previewBackButtons || GamepadRemapService.ActiveBackButtons != 0);
        var needHid = (!string.IsNullOrWhiteSpace(launcherId) && !HandheldButtonService.IsMsiClawButton(launcherId))
            || (!string.IsNullOrWhiteSpace(libraryId) && !HandheldButtonService.IsMsiClawButton(libraryId))
            || needBackHid;
        var clawHelperHandlesMsi = MsiClawButton.Supported && settings.DeviceButtonActive;
        var needMsiWmi = !clawHelperHandlesMsi && (HandheldButtonService.IsMsiClawButton(launcherId)
            || HandheldButtonService.IsMsiClawButton(libraryId));
        var boundIds = new List<string>(2 + backHidIds.Length) { launcherId, libraryId };
        boundIds.AddRange(backHidIds);
        HandheldButtons.Sync(needHid, needMsiWmi, boundIds);
    }

    private readonly Dictionary<string, GamepadButtons> _heldHidBackButtons = new();

    private void OnHandheldBackChanged(string id, GamepadButtons physical, bool down)
    {
        if (_exiting) return;
        if (!down)
        {
            // 校准或设置可能在按住期间改变，必须释放按下时实际路由的键。
            if (_heldHidBackButtons.Remove(id, out var held)) Gamepad.SetExternalButtonState(held, false);
            return;
        }
        var s = SettingsService.Current;
        var libraryId = s.GameLibraryEnabled || s.XboxBigScreenMode ? s.EffectiveGameLibraryHandheldButton : "";
        if (string.Equals(id, s.LauncherHandheldButton, StringComparison.OrdinalIgnoreCase)
            || string.Equals(id, libraryId, StringComparison.OrdinalIgnoreCase))
        {
            OnHandheldButtonPressed(id);
            return;
        }
        var button = BackButtonInputService.ResolveHidButton(id, s.BackButtonSignals, physical);
        if (button == GamepadButtons.None || !_heldHidBackButtons.TryAdd(id, button)) return;
        DebugLog.Write($"[背键] HID {id} → {button}");
        Gamepad.SetExternalButtonState(button, true);
    }

    private void OnHandheldButtonPressed(string id)
    {
        if (_exiting) return;
        var settings = SettingsService.Current;
        var libraryActive = settings.GameLibraryEnabled || settings.XboxBigScreenMode;
        var libraryId = libraryActive ? settings.EffectiveGameLibraryHandheldButton : "";
        var matchesLibrary = libraryActive
            && string.Equals(libraryId, id, StringComparison.OrdinalIgnoreCase);
        var matchesLauncher = string.Equals(settings.LauncherHandheldButton, id, StringComparison.OrdinalIgnoreCase);
        if (!matchesLibrary && !matchesLauncher)
        {
            var backButton = BackButtonInputService.ResolveHidButton(
                id,
                settings.BackButtonSignals,
                GamepadButtons.None,
                settings.LauncherHandheldButton,
                libraryId);
            if (backButton != GamepadButtons.None)
                Gamepad.PulseExternalButton(backButton);
            return;
        }
        if (IsCapturingNow()) return;

        // 立刻开启原厂覆盖层屏蔽期；若绑定 MSI 右键则同步屏蔽 Xbox Game Bar；
        // 若原厂界面抢在按键回调前 500ms 内浮起，仅把原游戏句柄作为来源传入，不再 SetForegroundWindow(prior)
        // 把焦点交回游戏，防止与随后抢占本窗口焦点产生竞态。
        var fg = GetForegroundWindow();
        var isClawRight = HandheldButtonService.IsMsiClawRight(id);
        var prior = KeyboardHook.ArmOemGuard(fg, includeGameBar: isClawRight);
        _preferredSummonSource = !_shown ? prior : 0;

        if (matchesLibrary)
        {
            DebugLog.Write($"[掌机键] 触发卡包 id={id}");
            SummonGameLibrary();
            return;
        }
        if (matchesLauncher)
        {
            DebugLog.Write($"[掌机键] 触发本体 id={id}");
            SummonFromHotkey();
        }
    }

    private void ApplyCardCombo()
    {
        var settings = SettingsService.Current;
        var libraryActive = settings.GameLibraryEnabled || settings.XboxBigScreenMode;
        Gamepad.SetGameLibrarySummonCombo(libraryActive && string.IsNullOrWhiteSpace(settings.EffectiveGameLibraryHandheldButton)
            ? settings.GameLibrarySummonCombo : GamepadButtons.None);
    }

    internal void SyncClawButton(bool retry = false)
    {
        if (!MsiClawButton.Supported || _exiting) return;
        var settings = SettingsService.Current;
        if (_clawButton is null)
        {
            _clawButton = new MsiClawButton(
                () => DispatcherQueue.TryEnqueue(OnClawButton),
                () => DispatcherQueue.TryEnqueue(OnClawRightButton),
                () => DispatcherQueue.TryEnqueue(OnClawRightLongButton));
            PowerResumeWatcher.Resumed += ReconnectClawButton;
        }
        var enabled = settings.DeviceButtonActive;
        try { _clawButton.ReceiveFromHelper(enabled); }
        catch (Exception ex)
        {
            DebugLog.Write("[Claw 键] 无法建立按键信号 " + ex.Message);
            _clawSession.SetEnabled(false);
            ClawButtonStatus = MsiClawButton.State.Failed;
            if (Root.Content is GameLibrarySettingsPage page) page.UpdateShortcutUi();
            else if (Root.Content is KeybindPage kb) kb.RefreshShortcutLabels();
            return;
        }
        _clawSession.SetEnabled(enabled, retry, takeoverOem: settings.MsiClawLeftActive);
        if (!enabled || !settings.MsiClawLeftActive) KeyboardHook.CenterGuard.Cancel();
        RefreshClawButtonStatus();
    }

    private void ReconnectClawButton() => DispatcherQueue.TryEnqueue(() =>
    {
        if (_exiting) return;
        _clawSession.Reconnect();
    });

    private void RefreshClawButtonStatus()
    {
        if (_clawButton is null) return;
        var state = _clawSession.Current;
        if (ClawButtonStatus == state) return;
        ClawButtonStatus = state;
        ApplyCardCombo();
        DebugLog.Write($"[Claw 键] 接管状态={state}");
        if (Root.Content is GameLibrarySettingsPage page) page.UpdateShortcutUi();
        else if (Root.Content is KeybindPage kb) kb.RefreshShortcutLabels();
    }

    private void OnClawButton()
    {
        var settings = SettingsService.Current;
        if (_exiting || !settings.DeviceButtonActive) return;
        if (_clawSession.Current != MsiClawButton.State.Listening)
        {
            DebugLog.Write($"[Claw 键] 忽略按键：当前接管状态={_clawSession.Current}");
            return;
        }
        if (IsCapturingNow())
        {
            HandheldButtons.EmitExternalButton(HandheldButtonService.MsiClawLeftId);
            return;
        }
        var foreground = GetForegroundWindow();
        var now = Environment.TickCount64;
        var prior = KeyboardHook.CenterGuard.Begin(foreground, now);
        var conflict = KeyboardHook.CenterGuard.TrySuppress(foreground, now);
        DebugLog.Write($"[Claw 键] 左键触发 前台={foreground} 原厂面板={conflict} 卡包={_inGameLibrary && _shown}");
        _preferredSummonSource = conflict && !_shown ? prior : 0;
        if ((settings.GameLibraryEnabled || settings.XboxBigScreenMode) && HandheldButtonService.IsMsiClawLeft(settings.EffectiveGameLibraryHandheldButton))
            SummonGameLibrary();
        else if (HandheldButtonService.IsMsiClawLeft(settings.LauncherHandheldButton))
            SummonFromHotkey();
    }

    private void OnClawRightButton()
    {
        var settings = SettingsService.Current;
        if (_exiting || !settings.DeviceButtonActive) return;
        if (_clawSession.Current != MsiClawButton.State.Listening)
        {
            DebugLog.Write($"[Claw 键] 忽略右键：当前接管状态={_clawSession.Current}");
            return;
        }
        if (IsCapturingNow())
        {
            HandheldOemGuard.TerminateActiveGameBarProcesses();
            HandheldButtons.EmitExternalButton(HandheldButtonService.MsiClawRightId);
            return;
        }
        var foreground = GetForegroundWindow();
        var prior = KeyboardHook.ArmOemGuard(foreground, includeGameBar: true);
        DebugLog.Write($"[Claw 键] 右键触发 前台={foreground} 卡包={_inGameLibrary && _shown}");
        _preferredSummonSource = !_shown ? prior : 0;
        if ((settings.GameLibraryEnabled || settings.XboxBigScreenMode) && HandheldButtonService.IsMsiClawRight(settings.EffectiveGameLibraryHandheldButton))
            SummonGameLibrary();
        else if (HandheldButtonService.IsMsiClawRight(settings.LauncherHandheldButton))
            SummonFromHotkey();
    }

    private void OnClawRightLongButton()
    {
        var settings = SettingsService.Current;
        if (_exiting || !settings.MsiClawLeftActive || IsCapturingNow()) return;
        DebugLog.Write("[Claw 键] 右键长按触发（0x2A），转发系统任务视图 (Win+Tab)");
        KeySendService.Send(0x09 /* VK_TAB */, KeySendService.ModWin);
    }

    private bool RestoreCardAfterCenter(nint foreground)
    {
        if (!_shown || !_inGameLibrary || _clawButton is null ||
            !KeyboardHook.CenterGuard.TrySuppress(foreground, Environment.TickCount64)) return false;
        if (GetForegroundWindow() == foreground)
        {
            BringToForeground(aggressive: true);
            SyncPanelInput();
        }
        return true;
    }

    internal async Task SetGameLibraryEnabledAsync(bool enabled)
    {
        var settings = SettingsService.Current;
        var previous = settings.GameLibraryEnabled;
        try { SettingsService.Update(s => s.GameLibraryEnabled = enabled); }
        catch { settings.GameLibraryEnabled = previous; throw; }
        SyncGameLibraryGamepad();
        SyncEdgeGesture();

        var wantsPolicy = settings.EdgeGestureSummon || WantsGameLibraryEdge(settings);
        if (wantsPolicy != _edgePolicyReady && !await ApplyEdgeGesturePreferencesAsync(null, null))
            FloatingToastService.Show(EdgeGesturePolicyError ?? "边缘呼出暂不可用，请在设置中重试。", warning: true);
        if (enabled) SummonGameLibrary();
    }

    private long _lastLibrarySummonMs;
    private BigScreenLibrarySummon? _pendingBigScreenSummon;

    internal readonly record struct BigScreenLibrarySummon(
        Guid GameId,
        bool HideOverviewCard,
        bool AssumedRunning,
        string? InitialCardId = null,
        bool OpenModBrowse = false,
        bool ReturnToBigScreenFromModBrowse = false);

    internal void OpenGameModZoneFromBigScreen(Guid gameId)
    {
        if (_exiting || IsCapturingNow()) return;
        _pendingBigScreenSummon = new BigScreenLibrarySummon(
            gameId,
            HideOverviewCard: true,
            AssumedRunning: false,
            InitialCardId: GameLibraryCardIds.Mod,
            OpenModBrowse: true,
            ReturnToBigScreenFromModBrowse: true);
        ShowFromTray(SummonPage.Library);
    }

    internal void SummonGameLibrary()
    {
        if (_exiting || _closingBigScreenGame || (!SettingsService.Current.GameLibraryEnabled && !SettingsService.Current.XboxBigScreenMode && !IsInXboxBigScreen) || IsCapturingNow()) return;
        // 卡包已打开时优先允许收起；未打开时检查大屏主页是否因选中「全部游戏」禁止呼出。
        if ((!_shown || !_inGameLibrary) && BlockLibraryOnXboxHome()) return;
        // 跨通道 350ms 防抖：避免 HID / WMI / 键盘钩子同时到达时瞬间呼出又立刻收起
        var now = Environment.TickCount64;
        if (now - _lastLibrarySummonMs < 350) return;
        _lastLibrarySummonMs = now;
        if (TryReturnFromLibrary()) return;
        ShowFromTray(SummonPage.Library);
    }

    private BigScreenLibrarySummon? ResolveBigScreenLibrarySummon(nint foregroundBeforeSummon)
    {
        var games = GameLibraryStore.Load();
        if (games.Count == 0) return null;

        // 1. 直接在全屏模式游戏库中呼出：必须根据当前选中的游戏显示，并隐藏详情卡片；
        //    选中「全部游戏」或未选中具体游戏时禁止呼出。
        if (IsXboxHomeSummonSource(foregroundBeforeSummon))
        {
            var selectedId = XboxBigScreenSelectedGameId;
            if (selectedId is not { } id || !games.Any(g => g.Id == id)) return null;
            return new BigScreenLibrarySummon(id, HideOverviewCard: true, AssumedRunning: false);
        }

        // 2. 游戏当中（暂停中的游戏、前台游戏窗口、后台运行中的库内游戏）：
        //    正常根据游戏呼出完整卡包（保留详情卡片）。
        if (ForegroundWatcherService.AutomaticPause?.GameId is { } pausedId && games.Any(g => g.Id == pausedId))
            return new BigScreenLibrarySummon(pausedId, HideOverviewCard: false, AssumedRunning: true);

        if (_summonKnownGameId is { } knownId && games.Any(g => g.Id == knownId))
            return new BigScreenLibrarySummon(knownId, HideOverviewCard: false, AssumedRunning: true);

        if (LaunchService.MatchUniqueLibraryGame(games, foregroundBeforeSummon) is { } matchedGame)
            return new BigScreenLibrarySummon(matchedGame.Id, HideOverviewCard: false, AssumedRunning: true);

        if (LaunchService.FindRunningLibraryGame(games, foregroundBeforeSummon) is { } runningGame)
            return new BigScreenLibrarySummon(runningGame.Id, HideOverviewCard: false, AssumedRunning: true);

        // 3. 在全屏游戏库上方打开右侧主界面/设置页且无游戏运行时，沿用背后选中的游戏并隐藏详情卡片。
        if (foregroundBeforeSummon == _hwnd && _xboxHomeWindow is { IsClosed: false, IsHomePage: true })
        {
            var selectedId = XboxBigScreenSelectedGameId;
            if (selectedId is { } id && games.Any(g => g.Id == id))
                return new BigScreenLibrarySummon(id, HideOverviewCard: true, AssumedRunning: false);
        }

        // 全屏模式下彻底隐藏侧边栏游戏库：既不在游戏当中又未在全屏游戏库选中游戏时，禁止呼出。
        return null;
    }

    private bool PrepareGameLibraryForSummon(nint foregroundBeforeSummon)
    {
        BigScreenLibrarySummon? bigScreenTarget = _pendingBigScreenSummon;
        _pendingBigScreenSummon = null;
        if (bigScreenTarget is null && IsBigScreenModeActive)
        {
            bigScreenTarget = ResolveBigScreenLibrarySummon(foregroundBeforeSummon);
            if (bigScreenTarget is null) return false;
        }
        if (bigScreenTarget is { AssumedRunning: true })
            _summonInGame = true;

        if (!_inGameLibrary)
        {
            if (GameLibraryFrame.Content is not GameLibraryPage &&
                !GameLibraryFrame.NavigateToType(typeof(GameLibraryPage), null, new FrameNavigationOptions
            {
                IsNavigationStackEnabled = false,
                TransitionInfoOverride = new SuppressNavigationTransitionInfo()
            })) return false;
            SetGameLibraryActive(true);
        }
        if (GameLibraryFrame.Content is GameLibraryPage page)
            page.PrepareForSummon(foregroundBeforeSummon, deferHeavyWork: CanAnimateSummon, bigScreenTarget: bigScreenTarget);
        return true;
    }

    internal void DismissGameLibrary(GameLibraryPage page, bool controllerBack = false)
    {
        if (_exiting || !_shown || !IsCurrentPage(page)) return;
        if (TryResumeOnLibraryBack(animate: !controllerBack)) return;
        var returnToOnline = _onlineGameWindow;
        _onlineGameWindow = 0;
        _onlineGamePid = 0;
        var onlineAlive = returnToOnline != 0 && IsWindowVisibleForLaunch(returnToOnline) && !IsIconic(returnToOnline);
        if (!onlineAlive && IsInXboxBigScreen)
            _activateXboxHomeAfterHide = true;
        CloseLibraryPanel(animate: true);
        if (onlineAlive)
            SetForegroundWindow(returnToOnline);
    }

    /// <summary>
    /// 全屏模式下从卡包点击「关闭游戏」时立刻开启退出遮罩并同步隐藏卡包（无滑出动画、不抢焦），
    /// 彻底杜绝关闭期间或退出完成后卡包再次浮出又收起的闪烁问题。
    /// </summary>
    internal void BeginBigScreenGameClose(GameLibraryPage page, GameLibraryEntry game)
    {
        if (_exiting) return;
        _closingBigScreenGame = true;
        var home = _xboxHomeWindow is { IsClosed: false } w ? w : null;
        home?.NotifyGameClosingFromLibrary(game.Id);
        GameLaunchTransitionService.BeginClosing(game, home?.Hwnd ?? IntPtr.Zero);
        if (ForegroundWatcherService.AutomaticPause?.GameId == game.Id)
            ReleasePanelPause();
        _onlineGameWindow = 0;
        _onlineGamePid = 0;
        _activateXboxHomeAfterHide = false;
        if (_shown && IsCurrentPage(page))
            CloseLibraryPanel(animate: false);
        SyncXboxHomeGamepadRouting();
    }

    /// <summary>全屏模式下通过卡包关闭游戏结束后的统一收尾：在遮罩后方拉起全屏主页并平滑淡出遮罩。</summary>
    internal void CompleteBigScreenGameClose(GameLibraryEntry game, bool stopped, string? errorMessage = null)
    {
        _closingBigScreenGame = false;
        if (_exiting) return;
        if (stopped)
        {
            var home = _xboxHomeWindow is { IsClosed: false } w ? w : null;
            home?.NotifyGameClosedFromLibrary(game.Id);
            home?.ActivateForeground();
            GameLaunchTransitionService.CompleteClosing(home?.Hwnd ?? IntPtr.Zero);
        }
        else
        {
            GameLaunchTransitionService.DismissFast();
            var message = string.IsNullOrWhiteSpace(errorMessage)
                ? $"未能完全关闭 {game.DisplayName}，请检查游戏窗口。"
                : $"关闭游戏失败：{errorMessage}";
            FloatingToastService.Show(message, warning: true);
        }
        SyncXboxHomeGamepadRouting();
    }

    private bool LibraryInputBlocked => IsCapturingNow() || Root.Content is GameLibraryPage { HasOpenDialog: true };

    private void CloseLibraryPanel(bool animate)
    {
        _dismissingGameLibrary = true;
        GameLibraryFrame.IsHitTestVisible = false;
        HideToTray(animate);
    }

    private void SetGameLibraryActive(bool active)
    {
        if (_inGameLibrary == active) return;
        StopMoveAnimation();
        _summonPending = false;
        ++_parkedLibraryVersion;
        _dismissingGameLibrary = false;
        _inGameLibrary = active;
        GameLibraryFrame.IsHitTestVisible = true;
        ResetPageInput();

        var moveOffscreenBeforeSwap = _shown && _summoning && CanAnimateSummon;
        if (active)
        {
            _pendingLibraryRelease = null;
            (LauncherFrame.Content as MainPage)?.SetBackground(true);
            _restoreFullscreenAfterGameLibrary = _fullscreen;
            _preparingSummon = CanAnimateSummon;
            try
            {
                if (_fullscreen) ToggleFullscreen();
                else ApplySidebarLayout();
            }
            finally { _preparingSummon = false; }
            if (moveOffscreenBeforeSwap)
                MoveWindowTo(OffscreenPos(_homePos, AppWindow.Size));
            LauncherFrame.Visibility = Visibility.Collapsed;
            GameLibraryFrame.Visibility = Visibility.Visible;
        }
        else
        {
            // 左右连续切换或游戏内收起卡包时保留已构建的页面实例 30 秒（暂停后台任务），再次呼出同一游戏可秒开；
            // 超时未再呼出时再释放内存。
            if (GameLibraryFrame.Content is GameLibraryPage page)
            {
                if (_shown && _summoning && page.ParkLibraryGrid())
                {
                    _ = ReleaseParkedLibraryAsync(page, _parkedLibraryVersion, 15000);
                }
                else if (!page.HasOpenDialog && !page.IsCapturing)
                {
                    page.SuspendForParkedReuse();
                    _ = ReleaseParkedLibraryAsync(page, _parkedLibraryVersion, 30000);
                }
                else if (_shown && _summoning && CanAnimateSummon)
                {
                    page.SuspendForDeferredRelease();
                    _pendingLibraryRelease = page;
                }
                else GameLibraryFrame.Content = null;
            }
            else GameLibraryFrame.Content = null;
            var restoreFullscreen = _restoreFullscreenAfterGameLibrary;
            _restoreFullscreenAfterGameLibrary = false;
            _preparingSummon = moveOffscreenBeforeSwap;
            try
            {
                if (restoreFullscreen && !SettingsService.Current.StartMenuMode && !_fullscreen) ToggleFullscreen();
                else ApplySidebarLayout();
            }
            finally { _preparingSummon = false; }
            if (moveOffscreenBeforeSwap)
                MoveWindowTo(OffscreenPos(_homePos, AppWindow.Size));
            LauncherFrame.Visibility = Visibility.Visible;
            GameLibraryFrame.Visibility = Visibility.Collapsed;
        }
    }

    private void SchedulePrewarmGameLibrary()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(1200).ConfigureAwait(false);
            if (_exiting) return;
            try { GameLibraryStore.Load(); } catch { }
            if (_exiting) return;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (_exiting || _inGameLibrary || GameLibraryFrame.Content is GameLibraryPage) return;
                if (!SettingsService.Current.GameLibraryEnabled && !SettingsService.Current.XboxBigScreenMode && !IsInXboxBigScreen) return;
                try
                {
                    GameLibraryPage.NextInstanceIsPrewarm = true;
                    GameLibraryFrame.NavigateToType(typeof(GameLibraryPage), null, new FrameNavigationOptions
                    {
                        IsNavigationStackEnabled = false,
                        TransitionInfoOverride = new SuppressNavigationTransitionInfo()
                    });
                }
                catch (Exception ex)
                {
                    DebugLog.Write("[卡包] 启动预热失败：" + ex.Message);
                }
                finally
                {
                    GameLibraryPage.NextInstanceIsPrewarm = false;
                }
            });
        });
    }

    private void FlushPendingLibraryRelease()
    {
        if (_inGameLibrary || _pendingLibraryRelease is not { } page) return;
        _pendingLibraryRelease = null;
        if (ReferenceEquals(GameLibraryFrame.Content, page))
        {
            if (page.HasOpenDialog || page.IsCapturing) GameLibraryFrame.Content = null;
            else page.TrimParkedResources();
        }
    }

    private async Task ReleaseParkedLibraryAsync(GameLibraryPage page, int version, int delayMs = 15000)
    {
        await Task.Delay(delayMs);
        if (_exiting || _inGameLibrary || version != _parkedLibraryVersion) return;
        if (ReferenceEquals(GameLibraryFrame.Content, page))
        {
            // 释放游戏详情内容与封面内存，但保留轻量 GameLibraryPage 壳体与已解析 XAML，避免再次呼出时冷启动卡顿。
            if (page.HasOpenDialog || page.IsCapturing) GameLibraryFrame.Content = null;
            else page.TrimParkedResources();
        }
    }

    internal void ShowLauncherFromTray() => ShowFromTray(SummonPage.Launcher);
}
