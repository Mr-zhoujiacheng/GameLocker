using GameLocker.Services;

namespace GameLocker;

public sealed partial class MainWindow
{
    private LaunchService.PauseTarget? _pauseTarget;
    private int _summonVersion;
    private long _resumeDeadline;
    private AutomaticGamePause? _resumingPause;
    private bool _awaitingPanelFocus;

    private enum SummonPage { Current, Launcher, Library }

    private bool PreparePanelInput(SummonPage page)
    {
        // 卡包导航、窗口重排都可能抢先改变前台。卡片选择和暂停必须使用呼出前的同一个窗口。
        var source = GetForegroundWindow();
        LaunchService.PauseTarget? target = null;
        var manual = ForegroundWatcherService.AutomaticPause is { FromDetail: true };
        if (!manual && source != _hwnd && SettingsService.Current.PauseGameOnSummon)
        {
            try { target = GameLibrarySessions.FindPauseTarget(source); }
            catch (Exception ex) { DebugLog.Write("[自动暂停] 识别游戏失败：" + ex.Message); }
            DebugLog.Write($"[自动暂停] 呼出 {page} 来源=0x{source:X} 目标PID={target?.Pid ?? 0}");
        }

        if (page == SummonPage.Library && !PrepareGameLibraryForSummon(source)) return false;
        if (page == SummonPage.Launcher && _inGameLibrary) ShowMainPage();

        ++_summonVersion;
        _awaitingPanelFocus = true;
        _resumeDeadline = 0;
        SetGamepadRouting(false);
        GamepadRemapService.ReleaseAllHeld();
        _pauseTarget = target;
        // 切换主页和游戏库时保留同一次自动暂停。
        if (!manual && source != _hwnd) ForegroundWatcherService.ResumeAutomaticPause();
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
            if (ForegroundWatcherService.AutomaticPause is { FromDetail: false } && !IsPauseOverlayForeground
                && Environment.TickCount64 >= _resumeDeadline)
                ReleasePanelPause();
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
        _resumeDeadline = 0;
        ForegroundWatcherService.ResumeAutomaticPause();
        if (ForegroundWatcherService.AutomaticPause is null) HidePauseOverlay();
    }

    internal async void ResumePausedGame(AutomaticGamePause pause)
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
            if (_shown) HideToTray(animate: false);
            if (returnFocus && OwnsPauseWindow(pause)) SetForegroundWindow(pause.Window);
        }
        finally { _resumingPause = null; }
    }

    private async void ReturnPanelInput()
    {
        var version = ++_summonVersion;
        _awaitingPanelFocus = false;
        _pauseTarget = null;
        if (ForegroundWatcherService.AutomaticPause is null) return;
        if (ForegroundWatcherService.AutomaticPause is { FromDetail: true } manual)
        {
            if (!SyncPauseOverlay(manual, activate: true)) ReleasePanelPause();
            return;
        }
        // B 或组合键可能还没松开。摇杆漂移不能让游戏一直挂起。
        _resumeDeadline = Environment.TickCount64 + 800;
        while (Gamepad.Current != GamepadButtons.None && Environment.TickCount64 < _resumeDeadline)
        {
            await Task.Delay(16);
            if (_exiting || _shown || version != _summonVersion) return;
        }
        ReleasePanelPause();
    }
}
