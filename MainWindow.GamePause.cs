using GameLocker.Services;

namespace GameLocker;

public sealed partial class MainWindow
{
    private LaunchService.PauseTarget? _pauseTarget;
    private nint _preferredSummonSource;
    private nint _onlineGameWindow;
    private int _onlineGamePid;
    private int _lastOnlineNotifiedPid;
    private int _summonVersion;
    private AutomaticGamePause? _resumingPause;
    private bool _awaitingPanelFocus;
    private nint _summonSourceWindow;
    private long _summonFocusProtectUntil;
    private int _summonReclaimCount;
    private Guid? _summonKnownGameId;
    private bool _summonInGame;
    private const long SummonFocusProtectMs = 800;

    partial void SyncSummonInGameState(nint source, bool openingLibrary, bool detectedInGame);
    private const int MaxSummonReclaims = 3;

    private enum SummonPage { Current, Launcher, Library }

    private bool IsInSummonFocusProtection =>
        _shown && !_exiting && _summonFocusProtectUntil > Environment.TickCount64;

    /// <summary>
    /// 呼出后的短时焦点保护：若在无法暂停的游戏中呼出软件或卡包后，原游戏窗口在保护期内自动抢回前台
    /// （且用户并未点击鼠标切换窗口），允许立即将焦点抢回本窗口，确保优先获得焦点。
    /// </summary>
    private bool ShouldReclaimSummonFocus(nint foreground, bool pointerButtonDown)
    {
        if (!_shown || _exiting || pointerButtonDown) return false;
        if (_summonReclaimCount >= MaxSummonReclaims) return false;
        if (Environment.TickCount64 >= _summonFocusProtectUntil) return false;
        if (foreground == _hwnd) return false;
        return foreground == 0 || (_summonSourceWindow != 0 && foreground == _summonSourceWindow);
    }

    private void ClearSummonFocusProtection()
    {
        _summonSourceWindow = 0;
        _summonFocusProtectUntil = 0;
        _summonReclaimCount = 0;
    }

    // B、返回按钮、反向滑回、专用键和录制组合键明确退出卡包时，共用恢复按钮的松键等待、会话校验和焦点恢复。
    private bool TryResumeOnLibraryBack(bool animate = false)
    {
        if (!_shown || !_inGameLibrary || LibraryInputBlocked ||
            ForegroundWatcherService.AutomaticPause is not { FromDetail: false } pause) return false;
        ResumePausedGame(pause, animate);
        return true;
    }

    // 主软件明确返回/收起时（B、热键切换、开始菜单切换、反向滑/下滑、右键空白收起），自动暂停同步恢复游戏；
    // 失焦、切窗或从游戏详情页手动发起的暂停（FromDetail: true）仍保留暂停状态。
    private bool TryResumeOnLauncherBack(bool animate = true)
    {
        if (!_shown || _inGameLibrary ||
            ForegroundWatcherService.AutomaticPause is not { FromDetail: false } pause) return false;
        ResumePausedGame(pause, animate);
        return true;
    }

    // 重复呼出或反向滑回时退出当前卡包，自动暂停同步恢复游戏；若为联网游戏未挂起，则收起卡包并将焦点交回游戏。
    private bool TryReturnFromLibrary(bool animate = false)
    {
        if (_resumingPause is not null || _dismissingGameLibrary) return true;
        if (!_shown || !_inGameLibrary) return false;
        if (!LibraryInputBlocked && !TryResumeOnLibraryBack(animate))
        {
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
        return true;
    }

    // 大屏窗口在游戏中仍会驻留。原厂面板抢焦点时，专用键也要检查按下前的窗口。
    // 在全屏模式游戏库主页中：选中具体游戏时允许呼出卡包（隐藏详情卡片）；
    // 选中「全部游戏」或未选中具体游戏时禁止呼出卡包。
    private bool BlockLibraryOnXboxHome()
    {
        if (_xboxHomeWindow is not { IsClosed: false, IsHomePage: true } home) return false;
        if (!home.IsWindowForeground && (_preferredSummonSource == 0 || _preferredSummonSource != home.Hwnd))
            return false;
        if (home.SelectedGameId is not null) return false;
        _preferredSummonSource = 0;
        return true;
    }

    private bool PreparePanelInput(SummonPage page)
    {
        var openingLibrary = page == SummonPage.Library || (page == SummonPage.Current && _inGameLibrary);
        // 边缘滑入和恢复上次页面也会直接走这里，必须在查找暂停目标和切换页面前拦截。
        if (openingLibrary && BlockLibraryOnXboxHome()) return false;

        // 卡包导航、窗口重排都可能抢先改变前台。卡片选择和暂停必须使用呼出前的同一个窗口。
        var preferredSource = _preferredSummonSource;
        _preferredSummonSource = 0;
        var currentForeground = GetForegroundWindow();
        var source = preferredSource != 0 && preferredSource != _hwnd
            && IsWindowVisibleForLaunch(preferredSource) && !IsIconic(preferredSource)
            ? preferredSource
            : currentForeground;
        LaunchService.PauseTarget? target = null;
        Guid? knownGameId = null;
        nint onlineWindow = 0;
        var onlinePid = 0;
        var xboxHomeHwnd = _xboxHomeWindow is { IsClosed: false } xh ? xh.Hwnd : 0;
        // 重开卡包、切换页面或切回来时复用同一次暂停，不先恢复再挂起。
        if (ForegroundWatcherService.AutomaticPause is null && source != _hwnd && source != xboxHomeHwnd && SettingsService.Current.PauseGameOnSummon)
        {
            try { target = GameLibrarySessions.FindPauseTarget(source); }
            catch (Exception ex) { DebugLog.Write("[自动暂停] 识别游戏失败：" + ex.Message); }
            knownGameId = target?.GameId;
            if (target is { IsOnline: true } online)
            {
                // 联网/反作弊游戏不挂起进程，保持运行并聚焦到面板，避免断线或触发风控。
                onlineWindow = online.Window;
                onlinePid = online.Pid;
                DebugLog.Write($"[自动暂停] 呼出 {page} 来源=0x{source:X} PID={online.Pid} 识别为联网游戏（{online.OnlineReason}），跳过挂起仅聚焦面板");
                target = null;
            }
            else
            {
                DebugLog.Write($"[自动暂停] 呼出 {page} 来源=0x{source:X} 目标PID={target?.Pid ?? 0}");
            }
        }

        var detectedInGame = target is not null
            || onlineWindow != 0
            || ForegroundWatcherService.AutomaticPause is not null;
        _summonInGame = detectedInGame;
        SyncSummonInGameState(source, openingLibrary: false, detectedInGame);
        _summonKnownGameId = knownGameId;
        try
        {
            if (openingLibrary && !PrepareGameLibraryForSummon(source)) return false;
        }
        finally
        {
            _summonKnownGameId = null;
        }
        if (openingLibrary)
            SyncSummonInGameState(source, openingLibrary: true, _summonInGame);
        if (page == SummonPage.Launcher && _inGameLibrary) ShowMainPage();

        ++_summonVersion;
        _awaitingPanelFocus = true;
        _summonSourceWindow = source != _hwnd ? source : 0;
        _summonFocusProtectUntil = Environment.TickCount64 + SummonFocusProtectMs;
        _summonReclaimCount = 0;
        SetGamepadRouting(false);
        GamepadRemapService.ReleaseAllHeld();
        _pauseTarget = target;
        _onlineGameWindow = onlineWindow;
        _onlineGamePid = onlinePid;
        return true;
    }

    private void SyncPanelInput()
    {
        var pause = ForegroundWatcherService.AutomaticPause;
        if (pause is null) HidePauseOverlay();
        else if (!pause.IsAlive || (!pause.FromDetail && !SettingsService.Current.PauseGameOnSummon)
            || !SyncPauseOverlay(pause)) ReleasePanelPause();
        if (!_shown || !IsLauncherForeground || IsIconic(_hwnd) || !IsWindowVisibleForLaunch(_hwnd))
        {
            SetGamepadRouting(false);
            return;
        }
        if (_routing) return;
        _awaitingPanelFocus = false;
        ++_summonVersion; // 获得焦点后取消本次呼出的剩余重试，避免用户切窗后又被拉回。
        // 先完成前台切换并解除 AttachThreadInput，再挂起游戏，避免阻塞窗口激活。
        if (_pauseTarget is { } target)
        {
            _pauseTarget = null;
            if (SettingsService.Current.PauseGameOnSummon)
            {
                var paused = false;
                try { paused = ForegroundWatcherService.TryPauseGame(target); }
                catch (Exception ex) { DebugLog.Write("[自动暂停] 挂起失败：" + ex.Message); }
                DebugLog.Write($"[自动暂停] 面板已聚焦 PID={target.Pid} 暂停={paused}");
                if (paused && ForegroundWatcherService.AutomaticPause is { } started && !SyncPauseOverlay(started))
                {
                    ReleasePanelPause();
                    paused = false;
                }
                if (!paused) FloatingToastService.Show("游戏未能暂停，仍可能响应手柄", warning: true);
            }
        }
        else if (_onlineGamePid != 0 && _lastOnlineNotifiedPid != _onlineGamePid)
        {
            _lastOnlineNotifiedPid = _onlineGamePid;
            FloatingToastService.Show("已识别联网游戏，保持运行并聚焦到面板", warning: false);
        }
        SetGamepadRouting(true);
    }

    internal bool PauseFromDetail(LaunchService.PauseTarget target)
    {
        if (_exiting || !_shown || !IsLauncherForeground || target.GameId is null
            || ForegroundWatcherService.AutomaticPause is not null) return false;
        try
        {
            GamepadRemapService.ReleaseAllHeld();
            if (!ForegroundWatcherService.TryPauseGame(target, fromDetail: true)) return false;
            if (ForegroundWatcherService.AutomaticPause is { } pause && SyncPauseOverlay(pause))
            {
                HideToTray(animate: false);
                return ForegroundWatcherService.AutomaticPause == pause;
            }
        }
        catch (Exception ex) { DebugLog.Write("[手动暂停] " + ex.Message); }
        ReleasePanelPause();
        return false;
    }

    internal void ReleasePanelPause()
    {
        _awaitingPanelFocus = false;
        _pauseTarget = null;
        ForegroundWatcherService.ResumeAutomaticPause();
        if (ForegroundWatcherService.AutomaticPause is null) HidePauseOverlay();
    }

    /// <summary>
    /// 从主页/组件操作主动收起启动器回到游戏或桌面：
    /// 若当前处于呼出面板触发的自动暂停（FromDetail == false），先同步恢复游戏并关闭暂停遮罩再隐藏，
    /// 避免软件收起后游戏仍停在冻结状态，也避免小黄鸭/Frayxel 捕获挂起中的游戏进程引发崩溃。
    /// 详情页手动发起的暂停（FromDetail == true）保持不变。
    /// </summary>
    internal void HideToTrayAndResumeGame(bool animate = true)
    {
        if (ForegroundWatcherService.AutomaticPause is { FromDetail: false })
            ReleasePanelPause();
        if (_shown) HideToTray(animate);
    }

    /// <summary>线程安全版本：可在后台/异步服务中安全调用，确保在 UI 线程完成解冻并收起启动器。</summary>
    internal Task HideToTrayAndResumeGameAsync(bool animate = false)
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            HideToTrayAndResumeGame(animate);
            return Task.CompletedTask;
        }
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.TryEnqueue(() =>
            {
                try { HideToTrayAndResumeGame(animate); }
                finally { tcs.TrySetResult(); }
            }))
        {
            tcs.TrySetResult();
        }
        return tcs.Task;
    }

    internal async void ResumePausedGame(AutomaticGamePause pause, bool animate = false)
    {
        if (_exiting || _resumingPause == pause || pause != ForegroundWatcherService.AutomaticPause) return;
        _resumingPause = pause;
        try
        {
            var deadline = Environment.TickCount64 + 800;
            while (Gamepad.Current != GamepadButtons.None && Environment.TickCount64 < deadline)
                await Task.Delay(16);
            if (_exiting || pause != ForegroundWatcherService.AutomaticPause) return;
            var returnFocus = pause.IsAlive && (IsLauncherForeground || IsPauseOverlayForeground);
            ReleasePanelPause();
            if (ForegroundWatcherService.AutomaticPause is not null)
            {
                FloatingToastService.Show("未能恢复游戏，请重试", warning: true);
                return;
            }
            if (_shown && _inGameLibrary) CloseLibraryPanel(animate);
            else if (_shown) HideToTray(animate);
            if (returnFocus && OwnsPauseWindow(pause)) SetForegroundWindow(pause.Window);
        }
        finally { _resumingPause = null; }
    }

    private void ReturnPanelInput()
    {
        ++_summonVersion;
        _awaitingPanelFocus = false;
        ClearSummonFocusProtection();
        _pauseTarget = null;
        _onlineGameWindow = 0;
        _onlineGamePid = 0;
        // 普通收起和失焦保留暂停，手动暂停仍需按「恢复游戏」。
        if (ForegroundWatcherService.AutomaticPause is { } pause &&
            !SyncPauseOverlay(pause, activate: IsLauncherForeground)) ReleasePanelPause();
    }
}
