using System.Diagnostics;
using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Dispatching;

namespace GameLocker;

public sealed partial class MainWindow
{
    private XboxBigScreenHomeWindow? _xboxHomeWindow;
    private bool _fseDesktopSuspended;
    private EventWaitHandle? _xboxActivateEvent;
    private RegisteredWaitHandle? _xboxActivateWait;
    private DispatcherQueueTimer? _xboxFseGuardTimer;
    private long _xboxFseGuardUntilMs;
    private long _xboxKillWindowStartMs;
    private int _xboxKillCountInWindow;

    internal bool IsInXboxBigScreen => _xboxHomeWindow is { IsClosed: false };
    internal Guid? XboxBigScreenSelectedGameId => _xboxHomeWindow is { IsClosed: false } w ? w.SelectedGameId : null;
    internal bool IsXboxHomeAcceptingGamepad => !_shown && _xboxHomeWindow is { IsClosed: false, IsWindowForeground: true };
    internal string? XboxBigScreenError { get; private set; }

    private void StartXboxFseMonitoring()
    {
        try
        {
            _xboxActivateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, XboxFullScreenStartupService.ActivateEventName);
            _xboxActivateWait = ThreadPool.RegisterWaitForSingleObject(_xboxActivateEvent, (_, _) =>
            {
                if (_exiting) return;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_exiting) return;
                    EnterXboxBigScreenMode(requestSystemFse: false);
                });
            }, null, -1, executeOnlyOnce: false);
        }
        catch (Exception ex) { DebugLog.Write("[Xbox FSE] 唤醒事件注册失败：" + ex.Message); }

        XboxFullScreenStartupService.StartMonitoring(active =>
        {
            if (_exiting) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_exiting) return;
                SuspendDesktopShellOverlaysForFse(active);
                if (active)
                {
                    if (SettingsService.Current.XboxBigScreenMode)
                    {
                        XboxFullScreenStartupService.EnsureRegistrationSynced(true, SettingsService.ResolveInstalledExecutablePath() ?? Environment.ProcessPath);
                        XboxFullScreenStartupService.CloseDefaultXboxHomeProcesses();
                        EnterXboxBigScreenMode(requestSystemFse: false);
                        StartXboxFseForegroundGuard();
                    }
                }
                else
                {
                    StopXboxFseForegroundGuard();
                    if (IsInXboxBigScreen)
                        ExitXboxBigScreenMode(showClassic: false, exitSystemFse: false);
                }
            });
        });

        if (XboxFullScreenStartupService.IsSystemFseActive())
            SuspendDesktopShellOverlaysForFse(true);

        ForegroundWatcherService.ForegroundWindowChanged += OnXboxFseForegroundWindowChanged;
    }

    private void StopXboxFseMonitoring()
    {
        ForegroundWatcherService.ForegroundWindowChanged -= OnXboxFseForegroundWindowChanged;
        StopXboxFseForegroundGuard();
        CloseXboxHomeWindow();
        XboxFullScreenStartupService.StopMonitoring();
        try { _xboxActivateWait?.Unregister(null); } catch { }
        _xboxActivateWait = null;
        try { _xboxActivateEvent?.Dispose(); } catch { }
        _xboxActivateEvent = null;
    }

    internal void SyncXboxHomeGamepadRouting()
    {
        if (_exiting) return;
        Gamepad.RoutingEnabled = _routing || IsXboxHomeAcceptingGamepad;
    }

    internal void OnXboxHomeWindowClosed(XboxBigScreenHomeWindow window)
    {
        if (!ReferenceEquals(_xboxHomeWindow, window)) return;
        _xboxHomeWindow = null;
        StopXboxFseForegroundGuard();
        SyncXboxHomeGamepadRouting();
        if (!_exiting && !XboxFullScreenStartupService.IsSystemFseActive())
            SuspendDesktopShellOverlaysForFse(false);
    }

    private void CloseXboxHomeWindow()
    {
        var win = _xboxHomeWindow;
        _xboxHomeWindow = null;
        if (win is { IsClosed: false })
        {
            try { win.Close(); } catch { }
        }
        SyncXboxHomeGamepadRouting();
    }

    /// <summary>
    /// 实时前台拦截（0ms 零延迟）：在 XBOX 大屏幕模式开启期间，一旦系统 FSE 拉起默认 Xbox 客户端窗口，
    /// 立刻隐藏并关闭默认 Xbox 界面进程，把 Game Locker 全屏主页推至前台，确保每次打开看到的都是软件本体。
    /// </summary>
    private void OnXboxFseForegroundWindowChanged()
    {
        if (_exiting || !SettingsService.Current.XboxBigScreenMode) return;
        if (!IsInXboxBigScreen && !XboxFullScreenStartupService.IsSystemFseActive()) return;
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == _hwnd || fg == _xboxHomeWindow?.Hwnd) return;
        if (!IsDefaultXboxHomeWindow(fg)) return;

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_exiting || !SettingsService.Current.XboxBigScreenMode) return;
            SuppressDefaultXboxAndFocusHome(fg);
        });
    }

    private void SuppressDefaultXboxAndFocusHome(nint xboxWindow)
    {
        var now = Environment.TickCount64;
        if (now - _xboxKillWindowStartMs > 10000)
        {
            _xboxKillWindowStartMs = now;
            _xboxKillCountInWindow = 0;
        }
        // 防死循环节流：若系统 10 秒内反复拉起超过 6 次则退回隐藏，避免 CPU 抖动
        if (_xboxKillCountInWindow < 6)
        {
            var closed = XboxFullScreenStartupService.CloseDefaultXboxHomeProcesses(xboxWindow);
            if (closed > 0) _xboxKillCountInWindow += closed;
        }
        else if (xboxWindow != IntPtr.Zero)
        {
            ShowWindowAsync(xboxWindow, SW_MINIMIZE);
        }

        if (!IsInXboxBigScreen && XboxFullScreenStartupService.IsSystemFseActive())
        {
            EnterXboxBigScreenMode(requestSystemFse: false);
            return;
        }

        var home = _xboxHomeWindow;
        if (!_shown && home is { IsClosed: false })
        {
            home.ActivateForeground();
            SyncXboxHomeGamepadRouting();
        }
    }

    /// <summary>
    /// 进入系统级 Xbox 全屏体验后的 10 秒快速前台守护：
    /// 以 120ms 间隔持续拦截并关闭系统顺带拉起的默认 Xbox 应用，确保 Game Locker 本体稳居前台。
    /// </summary>
    private void StartXboxFseForegroundGuard()
    {
        _xboxFseGuardUntilMs = Environment.TickCount64 + 10000;
        if (_xboxFseGuardTimer is null)
        {
            _xboxFseGuardTimer = DispatcherQueue.CreateTimer();
            _xboxFseGuardTimer.Interval = TimeSpan.FromMilliseconds(120);
            _xboxFseGuardTimer.Tick += (_, _) => TickXboxFseForegroundGuard();
        }
        _xboxFseGuardTimer.Start();
        TickXboxFseForegroundGuard();
    }

    private void StopXboxFseForegroundGuard() => _xboxFseGuardTimer?.Stop();

    private void TickXboxFseForegroundGuard()
    {
        var home = _xboxHomeWindow;
        if (_exiting || home is null || home.IsClosed || Environment.TickCount64 > _xboxFseGuardUntilMs)
        {
            StopXboxFseForegroundGuard();
            return;
        }
        // 用户主动呼出了右侧主页或左侧卡包时，不再把焦点抢回底层的全屏主页。
        if (_shown) return;

        var fg = GetForegroundWindow();
        if (fg != IntPtr.Zero && fg != home.Hwnd && fg != _hwnd && IsDefaultXboxHomeWindow(fg))
        {
            SuppressDefaultXboxAndFocusHome(fg);
            return;
        }

        if (!home.IsWindowForeground && !WindowFocusService.IsPointerButtonDown())
        {
            SuppressDefaultXboxAndFocusHome(IntPtr.Zero);
        }
    }

    private static bool IsDefaultXboxHomeWindow(nint hwnd)
    {
        try
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return false;
            using var proc = Process.GetProcessById((int)pid);
            var name = proc.ProcessName;
            return name.Equals("XboxPcApp", StringComparison.OrdinalIgnoreCase)
                || name.Equals("XboxPcAppFeO", StringComparison.OrdinalIgnoreCase)
                || name.Equals("XboxPcAppCE", StringComparison.OrdinalIgnoreCase)
                || name.Equals("XboxPcAppFT", StringComparison.OrdinalIgnoreCase)
                || (name.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(GetXboxWindowTitle(hwnd), "Xbox", StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, System.Text.StringBuilder text, int maxCount);

    private static string GetXboxWindowTitle(nint hwnd)
    {
        var sb = new System.Text.StringBuilder(128);
        return GetWindowTextW(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }

    private void SuspendDesktopShellOverlaysForFse(bool inFse)
    {
        if (_fseDesktopSuspended == inFse) return;
        _fseDesktopSuspended = inFse;
        try { DockHost.SetGameMode(inFse); } catch { }
        try { StatusBarHost.SetGameMode(inFse); } catch { }
    }

    /// <summary>开启大屏幕模式时自动关闭「设置 → 系统」功能（顶栏+底栏），关闭大屏幕模式后按原状态恢复。</summary>
    private static async Task SyncSystemFeatureForXboxBigScreenAsync(bool bigScreenEnabled)
    {
        var changed = false;
        if (bigScreenEnabled)
        {
            SettingsService.Update(s =>
            {
                s.XboxBigScreenSavedSystemEnabled ??= s.SystemEnabled;
                if (s.SystemEnabled)
                {
                    s.SystemEnabled = false;
                    changed = true;
                }
            });
        }
        else
        {
            SettingsService.Update(s =>
            {
                if (s.XboxBigScreenSavedSystemEnabled is { } saved)
                {
                    if (s.SystemEnabled != saved)
                    {
                        s.SystemEnabled = saved;
                        changed = true;
                    }
                    s.XboxBigScreenSavedSystemEnabled = null;
                }
            });
        }

        if (changed)
        {
            try { await StatusBarHost.ApplyAsync(); } catch (Exception ex) { DebugLog.Write("[Xbox FSE] 同步系统顶栏失败：" + ex.Message); }
            try { await DockHost.ApplyAsync(); } catch (Exception ex) { DebugLog.Write("[Xbox FSE] 同步系统底栏失败：" + ex.Message); }
        }
    }

    /// <summary>响应常规设置「开启 XBOX 大屏幕模式」开关：开启时关闭系统功能+固定右停靠/左卡包+打开大屏主页；关闭时无阻塞即时恢复。</summary>
    internal async Task SetXboxBigScreenModeEnabledAsync(bool enabled)
    {
        if (_exiting) return;
        XboxBigScreenError = null;
        var exePath = SettingsService.ResolveInstalledExecutablePath() ?? Environment.ProcessPath;

        if (!enabled)
        {
            SettingsService.Update(s => s.XboxBigScreenMode = false);
            StopXboxFseForegroundGuard();
            await XboxFullScreenStartupService.SetEnabledAsync(false, exePath, switchOsPostureNow: true);
            await SyncSystemFeatureForXboxBigScreenAsync(false);
            CloseXboxHomeWindow();
            SuspendDesktopShellOverlaysForFse(false);
            if (_fullscreen) _fullscreen = false;
            ApplySidebarLayout();
            SyncGameLibraryGamepad();
            SyncEdgeGesture();
            ShowLauncherFromTray();
            return;
        }

        var result = await XboxFullScreenStartupService.SetEnabledAsync(true, exePath, switchOsPostureNow: true);
        if (!result.Ok)
        {
            XboxBigScreenError = result.Message;
            FloatingToastService.Show(result.Message, warning: true);
            return;
        }

        SettingsService.Update(s => s.XboxBigScreenMode = true);
        await SyncSystemFeatureForXboxBigScreenAsync(true);
        EnterXboxBigScreenMode(requestSystemFse: false);
        if (result.EnteredFse || XboxFullScreenStartupService.IsSystemFseActive())
            StartXboxFseForegroundGuard();
    }

    /// <summary>进入 XBOX 大屏幕模式：打开无边框全屏游戏库主页窗口，同时将主软件固定为右侧停靠、卡包固定为左侧停靠。</summary>
    public void EnterXboxBigScreenMode() => EnterXboxBigScreenMode(requestSystemFse: true);

    internal void EnterXboxBigScreenMode(bool requestSystemFse)
    {
        if (_exiting) return;

        var enteredFseNow = false;
        if (requestSystemFse
            && XboxFullScreenStartupService.IsSystemFseSupported()
            && XboxFullScreenStartupService.CanSetSystemFse()
            && !XboxFullScreenStartupService.IsSystemFseActive())
        {
            XboxFullScreenStartupService.EnsureRegistrationSynced(true, SettingsService.ResolveInstalledExecutablePath() ?? Environment.ProcessPath);
            var (ok, _) = XboxFullScreenStartupService.TrySetSystemFse(true);
            enteredFseNow = ok;
        }
        if (SettingsService.Current.XboxBigScreenMode)
            XboxFullScreenStartupService.CloseDefaultXboxHomeProcesses();

        if (SettingsService.Current.XboxBigScreenMode && SettingsService.Current.SystemEnabled)
            _ = SyncSystemFeatureForXboxBigScreenAsync(true);

        // 确保主软件窗口恢复为标准侧边栏形态（右侧停靠主页 / 左侧停靠卡包），保持原生样式不变
        if (_fullscreen) _fullscreen = false;
        if (_inGameLibrary) SetGameLibraryActive(false);
        ApplySidebarLayout();
        SyncGameLibraryGamepad();
        SyncEdgeGesture();
        HideToTray(animate: false);

        SuspendDesktopShellOverlaysForFse(true);
        PowerModeService.SetEfficiencyMode(false);

        if (_xboxHomeWindow is null || _xboxHomeWindow.IsClosed)
            _xboxHomeWindow = new XboxBigScreenHomeWindow(embeddedInMain: true);

        _xboxHomeWindow.RefreshOnShow();
        _xboxHomeWindow.ActivateForeground();
        _edgeGesture?.SetStripVisible(true);
        SyncXboxHomeGamepadRouting();

        if (enteredFseNow || XboxFullScreenStartupService.IsSystemFseActive())
            StartXboxFseForegroundGuard();
    }

    /// <summary>退出 XBOX 大屏幕模式，若当前处于系统级 Xbox 全屏体验则同步切回 Windows 桌面。</summary>
    public void ExitXboxBigScreenMode(bool showClassic = false) =>
        ExitXboxBigScreenMode(showClassic, exitSystemFse: true);

    internal void ExitXboxBigScreenMode(bool showClassic, bool exitSystemFse)
    {
        StopXboxFseForegroundGuard();

        if (exitSystemFse && XboxFullScreenStartupService.IsSystemFseActive() && XboxFullScreenStartupService.CanSetSystemFse())
            XboxFullScreenStartupService.TrySetSystemFse(false);

        CloseXboxHomeWindow();
        SuspendDesktopShellOverlaysForFse(false);
        ApplySidebarLayout();
        SyncEdgeGesture();

        if (showClassic)
        {
            if (LauncherFrame.Content is null) LauncherFrame.Navigate(typeof(MainPage));
            ShowLauncherFromTray();
        }
        else if (_shown)
        {
            HideToTray(animate: false);
        }
    }

    /// <summary>从全屏大屏主页打开设置：直接以原生右侧停靠主窗口打开设置页。</summary>
    internal void OpenSettingsFromXboxBigScreen()
    {
        ShowLauncherFromTray();
        if (LauncherFrame.Content is not SettingsPage)
            LauncherFrame.Navigate(typeof(SettingsPage));
    }

    /// <summary>从全屏大屏主页唤出左侧原生卡包（自动排除详情卡片，直接展示当前选中游戏的其他功能卡片）。</summary>
    internal void SummonGameLibraryForBigScreen(Guid? gameId = null)
    {
        if (_exiting) return;
        ShowFromTray(SummonPage.Library);
        var targetId = gameId ?? XboxBigScreenSelectedGameId;
        if (targetId is { } id)
        {
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (GameLibraryFrame.Content is GameLibraryPage lib)
                    lib.OpenGameById(id);
            });
        }
    }
}
