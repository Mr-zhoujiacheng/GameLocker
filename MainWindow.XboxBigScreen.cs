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
    private int _xboxEnterSeq;
    private bool _xboxEntering;
    private bool _settingsOpenedFromBigScreen;
    private bool _resetLauncherToMainAfterHide;
    private bool _activateXboxHomeAfterHide;

    private bool ShouldSuppressDefaultXbox =>
        XboxFullScreenStartupService.ShouldSuppressDefaultXboxHome(
            SettingsService.Current.XboxBigScreenMode, IsInXboxBigScreen, _xboxEntering);

    internal bool IsInXboxBigScreen => _xboxHomeWindow is { IsClosed: false };
    internal bool IsBigScreenModeActive => SettingsService.Current.XboxBigScreenMode || IsInXboxBigScreen;
    internal Guid? XboxBigScreenSelectedGameId => _xboxHomeWindow is { IsClosed: false } w ? w.SelectedGameId : null;
    internal bool IsXboxHomeSummonSource(nint source) =>
        _xboxHomeWindow is { IsClosed: false, IsHomePage: true } home
        && (source == home.Hwnd || (source != _hwnd && home.IsWindowForeground));
    internal bool IsXboxHomeAcceptingGamepad => !_shown && !_closingBigScreenGame && _xboxHomeWindow is { IsClosed: false, IsWindowForeground: true };
    internal string? XboxBigScreenError { get; private set; }

    internal void CompleteXboxStartup(XboxBigScreenHomeWindow startupHome)
    {
        _xboxHomeWindow = startupHome;
        try { EnterXboxBigScreenMode(requestSystemFse: true, startupStatus: "正在加载游戏库…"); }
        catch (Exception ex)
        {
            DebugLog.Write("[Xbox FSE] 启动全屏游戏库失败：" + ex);
            ExitXboxBigScreenMode(showClassic: true);
        }
    }

    internal void ActivateXboxHomeOnStartup()
    {
        if (_exiting || !SettingsService.Current.XboxBigScreenMode) return;
        if (_xboxHomeWindow is { IsClosed: false } home)
        {
            home.ActivateForeground();
            return;
        }

        EnterXboxBigScreenMode(requestSystemFse: true);
    }

    private void StartXboxFseMonitoring()
    {
        try
        {
            _xboxActivateEvent = XboxFullScreenStartupService.OpenActivationEvent();
            if (_xboxActivateEvent is not null)
            {
                _xboxActivateWait = ThreadPool.RegisterWaitForSingleObject(_xboxActivateEvent, (_, _) =>
                {
                    if (!_exiting) DispatcherQueue.TryEnqueue(ActivateXboxHomeOnStartup);
                }, null, -1, executeOnlyOnce: false);
            }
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
                        XboxFullScreenStartupService.EnsureRegistrationSynced(true, SettingsService.ResolveInstalledExecutablePath() ?? Environment.ProcessPath, checkHomePackage: true);
                        XboxFullScreenStartupService.CloseDefaultXboxHomeProcesses();
                        EnterXboxBigScreenMode(requestSystemFse: false);
                        StartXboxFseForegroundGuard();
                    }
                    else if (IsInXboxBigScreen || _xboxEntering)
                    {
                        XboxFullScreenStartupService.CloseDefaultXboxHomeProcesses();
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
        _xboxEnterSeq++;
        _xboxEntering = false;
        _xboxHomeWindow = null;
        AppSettings.IsBigScreenSessionActive = false;
        StopXboxFseForegroundGuard();
        SyncXboxHomeGamepadRouting();
        if (!_exiting)
        {
            ApplyBackground();
            if (!XboxFullScreenStartupService.IsSystemFseActive())
                SuspendDesktopShellOverlaysForFse(false);
        }
    }

    private void CloseXboxHomeWindow()
    {
        _xboxEnterSeq++;
        _xboxEntering = false;
        var win = _xboxHomeWindow;
        _xboxHomeWindow = null;
        AppSettings.IsBigScreenSessionActive = false;
        if (win is { IsClosed: false })
        {
            try { win.Close(); } catch { }
        }
        SyncXboxHomeGamepadRouting();
    }

    /// <summary>全屏主题切换后同步刷新主窗口（设置页/卡包/主页）与大屏窗口主题。</summary>
    internal void NotifyBigScreenThemeChanged()
    {
        if (_exiting) return;
        if (SettingsService.Current.IsBigScreenThemeOverrideActive)
            ApplyBackground();
        if (_xboxHomeWindow is { IsClosed: false } home)
            home.RefreshTheme();
    }

    /// <summary>
    /// 实时前台拦截（0ms 零延迟）：在 XBOX 大屏幕模式开启期间，一旦系统 FSE 拉起默认 Xbox 客户端窗口，
    /// 立刻隐藏并关闭默认 Xbox 界面进程，把 Game Locker 全屏主页推至前台，确保每次打开看到的都是软件本体。
    /// </summary>
    private void OnXboxFseForegroundWindowChanged()
    {
        if (_exiting || !ShouldSuppressDefaultXbox) return;
        if (!IsInXboxBigScreen && !XboxFullScreenStartupService.IsSystemFseActive()) return;
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == _hwnd || fg == _xboxHomeWindow?.Hwnd) return;
        if (!IsDefaultXboxHomeWindow(fg)) return;

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_exiting || !ShouldSuppressDefaultXbox) return;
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
    /// 进入系统级 Xbox 全屏体验或开机直达后的 30 秒快速前台守护：
    /// 以 150ms 间隔持续拦截并关闭系统顺带拉起的默认 Xbox 应用（覆盖冷开机后延迟 15~25 秒拉起的 Xbox WebView 窗口），确保 Game Locker 本体稳居前台。
    /// </summary>
    private void StartXboxFseForegroundGuard()
    {
        _xboxFseGuardUntilMs = Environment.TickCount64 + 30000;
        if (_xboxFseGuardTimer is null)
        {
            _xboxFseGuardTimer = DispatcherQueue.CreateTimer();
            _xboxFseGuardTimer.Interval = TimeSpan.FromMilliseconds(150);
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
                || name.Equals("XboxApp", StringComparison.OrdinalIgnoreCase)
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
            ApplyBackground();
            ApplySidebarLayout();
            SyncGameLibraryGamepad();
            SyncEdgeGesture();
            ShowLauncherFromTray();
            return;
        }

        // 在开启系统级 FSE 之前先弹出全屏加载过渡动画，覆盖注册与切换姿态时的缓冲等待
        if (_xboxHomeWindow is null || _xboxHomeWindow.IsClosed)
            _xboxHomeWindow = new XboxBigScreenHomeWindow(embeddedInMain: true, showStartup: true, startupStatus: "正在开启大屏幕模式…");
        else
            _xboxHomeWindow.SetStartupStatus("正在开启大屏幕模式…");
        _xboxHomeWindow.ActivateForeground();
        await Task.Delay(50);

        var result = await XboxFullScreenStartupService.SetEnabledAsync(true, exePath, switchOsPostureNow: true);
        if (!result.Ok)
        {
            XboxBigScreenError = result.Message;
            if (result.OpenOnce)
                EnterXboxBigScreenMode(requestSystemFse: false, startupStatus: "正在加载游戏库…");
            else
                CloseXboxHomeWindow();
            FloatingToastService.Show(result.Message, warning: true);
            return;
        }

        SettingsService.Update(s => s.XboxBigScreenMode = true);
        AppSettings.IsBigScreenSessionActive = true;
        ApplyBackground();
        await SyncSystemFeatureForXboxBigScreenAsync(true);
        EnterXboxBigScreenMode(requestSystemFse: false, startupStatus: "正在加载游戏库…");
        if (!result.PackageRegistered)
        {
            XboxBigScreenError = result.Message;
            FloatingToastService.Show(result.Message, warning: true);
        }
        if (result.EnteredFse || XboxFullScreenStartupService.IsSystemFseActive())
            StartXboxFseForegroundGuard();
    }

    /// <summary>进入 XBOX 大屏幕模式：打开无边框全屏游戏库主页窗口，同时将主软件固定为右侧停靠、卡包固定为左侧停靠。</summary>
    public void EnterXboxBigScreenMode() => EnterXboxBigScreenMode(requestSystemFse: true);

    internal void EnterXboxBigScreenMode(bool requestSystemFse, string? startupStatus = null)
    {
        if (_exiting) return;

        // 先立即拉起带过渡动画的全屏窗口，避免托盘进入 / 系统切换 / 页面初始化期间出现黑屏或卡顿等待。
        var isFreshWindow = _xboxHomeWindow is null || _xboxHomeWindow.IsClosed;
        if (isFreshWindow)
        {
            _xboxHomeWindow = new XboxBigScreenHomeWindow(
                embeddedInMain: true,
                showStartup: true,
                startupStatus: startupStatus ?? "正在进入大屏幕模式…");
        }
        else if (!string.IsNullOrWhiteSpace(startupStatus))
        {
            _xboxHomeWindow!.SetStartupStatus(startupStatus);
        }

        var home = _xboxHomeWindow!;
        AppSettings.IsBigScreenSessionActive = true;
        home.ActivateForeground();

        // 若已在进入过渡流程中（例如 TryEnterGamingHome 触发了系统 FSE 状态回调），复用当前过渡窗口不重复启动。
        if (_xboxEntering && !isFreshWindow)
            return;

        // 确保主软件窗口恢复为标准侧边栏形态（右侧停靠主页 / 左侧停靠卡包），并同步应用对应的全屏软件主题
        if (_fullscreen) _fullscreen = false;
        if (_inGameLibrary) SetGameLibraryActive(false);
        ApplyBackground();
        ApplySidebarLayout();
        SyncGameLibraryGamepad();
        SyncEdgeGesture();
        HideToTray(animate: false);

        SuspendDesktopShellOverlaysForFse(true);
        PowerModeService.SetEfficiencyMode(false);
        _edgeGesture?.SetStripVisible(true);

        if (SettingsService.Current.XboxBigScreenMode && SettingsService.Current.SystemEnabled)
            _ = SyncSystemFeatureForXboxBigScreenAsync(true);

        var seq = ++_xboxEnterSeq;
        _xboxEntering = true;
        _ = ContinueEnterXboxBigScreenAsync(seq, home, requestSystemFse);
    }

    private async Task ContinueEnterXboxBigScreenAsync(int seq, XboxBigScreenHomeWindow home, bool requestSystemFse)
    {
        var enteredFseNow = false;
        try
        {
            // 先让合成器渲染过渡动画首帧，避免耗时同步操作阻塞动画起播。
            await Task.Delay(50);
            if (_exiting || seq != _xboxEnterSeq || home.IsClosed) return;

            var bigScreenEnabled = SettingsService.Current.XboxBigScreenMode;
            var exePath = bigScreenEnabled ? (SettingsService.ResolveInstalledExecutablePath() ?? Environment.ProcessPath) : null;

            enteredFseNow = await Task.Run(() =>
            {
                var entered = false;
                if (requestSystemFse && !XboxFullScreenStartupService.IsSystemFseActive())
                {
                    // 登录时主页配置可能尚未同步，先核验并同步主页包，确保优先直达 Game Locker 而非原版 Xbox。
                    if (bigScreenEnabled)
                        XboxFullScreenStartupService.EnsureRegistrationSynced(true, exePath, checkHomePackage: true);
                    entered = XboxFullScreenStartupService.TryEnterGamingHome();
                    if (!entered)
                        DebugLog.Write("[Xbox FSE] 系统暂不可切换，打开全屏游戏库。");
                }
                // 无论是开机直达还是从托盘手动进入大屏幕模式，都隐藏并关闭系统默认 Xbox 界面进程。
                XboxFullScreenStartupService.CloseDefaultXboxHomeProcesses();
                return entered;
            });

            if (_exiting || seq != _xboxEnterSeq || home.IsClosed) return;

            if (enteredFseNow || XboxFullScreenStartupService.IsSystemFseActive() || SettingsService.Current.XboxBigScreenMode)
                StartXboxFseForegroundGuard();

            home.SetStartupStatus("正在加载游戏库…");
            home.RefreshOnShow();
            home.ActivateForeground();
            SyncXboxHomeGamepadRouting();
        }
        catch (Exception ex)
        {
            DebugLog.Write("[Xbox FSE] 进入大屏幕模式失败：" + ex);
            XboxBigScreenError = "进入大屏幕模式失败：" + ex.Message;
            if (!_exiting && seq == _xboxEnterSeq)
            {
                ExitXboxBigScreenMode(showClassic: true, exitSystemFse: enteredFseNow || XboxFullScreenStartupService.IsSystemFseActive());
                FloatingToastService.Show("进入大屏幕游戏库失败：" + ex.Message, warning: true);
            }
        }
        finally
        {
            if (seq == _xboxEnterSeq)
                _xboxEntering = false;
        }
    }

    /// <summary>退出 XBOX 大屏幕模式，若当前处于系统级 Xbox 全屏体验则同步切回 Windows 桌面。</summary>
    public void ExitXboxBigScreenMode(bool showClassic = false) =>
        ExitXboxBigScreenMode(showClassic, exitSystemFse: true);

    internal void ExitXboxBigScreenMode(bool showClassic, bool exitSystemFse)
    {
        _settingsOpenedFromBigScreen = false;
        _resetLauncherToMainAfterHide = false;
        _activateXboxHomeAfterHide = false;
        StopXboxFseForegroundGuard();

        if (exitSystemFse && XboxFullScreenStartupService.IsSystemFseActive() && XboxFullScreenStartupService.CanSetSystemFse())
            XboxFullScreenStartupService.TrySetSystemFse(false);

        CloseXboxHomeWindow();
        SuspendDesktopShellOverlaysForFse(false);
        ApplyBackground();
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

    /// <summary>从全屏大屏主页打开设置：直接以原生右侧停靠主窗口打开设置页，返回时直接回到全屏页面。</summary>
    internal void OpenSettingsFromXboxBigScreen()
    {
        _settingsOpenedFromBigScreen = true;
        _resetLauncherToMainAfterHide = false;
        ShowLauncherFromTray();
        while (LauncherFrame.Content is not MainPage and not SettingsPage && LauncherFrame.CanGoBack)
            LauncherFrame.GoBack();
        if (LauncherFrame.Content is not SettingsPage)
            LauncherFrame.Navigate(typeof(SettingsPage));
    }

    internal void ReturnToXboxBigScreen(bool animate = true, bool resetLauncherToMain = false)
    {
        _settingsOpenedFromBigScreen = false;
        _resetLauncherToMainAfterHide = resetLauncherToMain;
        _activateXboxHomeAfterHide = IsInXboxBigScreen;
        HideToTray(animate);
    }
}
