using GameLocker.Services;

namespace GameLocker;

public sealed partial class MainWindow
{
    private LaunchService.PauseTarget? _pauseTarget;
    private nint _onlineGameWindow;
    private int _onlineGamePid;
    private int _lastOnlineNotifiedPid;
    private int _summonVersion;
    private AutomaticGamePause? _resumingPause;
    private bool _awaitingPanelFocus;

    private enum SummonPage { Current, Launcher, Library }

    // B、返回按钮、反向滑回、专用键和录制组合键明确退出卡包时，共用恢复按钮的松键等待、会话校验和焦点恢复。
    private bool TryResumeOnLibraryBack(bool animate = false)
    {
        if (!_shown || !_inGameLibrary || LibraryInputBlocked ||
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
            CloseLibraryPanel(animate: true);
            if (returnToOnline != 0 && IsWindowVisibleForLaunch(returnToOnline) && !IsIconic(returnToOnline))
                SetForegroundWindow(returnToOnline);
        }
        return true;
    }

    private bool PreparePanelInput(SummonPage page)
    {
        // 卡包导航、窗口重排都可能抢先改变前台。卡片选择和暂停必须使用呼出前的同一个窗口。
        var source = GetForegroundWindow();
        LaunchService.PauseTarget? target = null;
        nint onlineWindow = 0;
        var onlinePid = 0;
        // 重开卡包、切换页面或切回来时复用同一次暂停，不先恢复再挂起。
        if (ForegroundWatcherService.AutomaticPause is null && source != _hwnd && SettingsService.Current.PauseGameOnSummon)
        {
            try { target = GameLibrarySessions.FindPauseTarget(source); }
            catch (Exception ex) { DebugLog.Write("[自动暂停] 识别游戏失败：" + ex.Message); }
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

        if (page == SummonPage.Library && !PrepareGameLibraryForSummon(source)) return false;
        if (page == SummonPage.Launcher && _inGameLibrary) ShowMainPage();

        ++_summonVersion;
        _awaitingPanelFocus = true;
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
        _pauseTarget = null;
        _onlineGameWindow = 0;
        _onlineGamePid = 0;
        // 普通收起和失焦保留暂停，手动暂停仍需按「恢复游戏」。
        if (ForegroundWatcherService.AutomaticPause is { } pause &&
            !SyncPauseOverlay(pause, activate: IsLauncherForeground)) ReleasePanelPause();
    }
}
