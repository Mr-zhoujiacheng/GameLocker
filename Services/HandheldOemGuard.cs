using System.Runtime.InteropServices;
using System.Text;

namespace GameLocker.Services;

/// <summary>
/// 多品牌掌机原厂覆盖层/控制中心抑制器：
/// 当用户按下已录制的掌机专用按键或原厂模拟热键时，短时监控并自动收起原厂软件弹出的叠加层/控制面板
/// （ROG 奥创 / 控制中心、联想 Legion Space、一号本 OneXConsole、AYANEO AYASpace、GPD MotionAssistant、MSI Center M 等），
/// 避免“按一次同时弹出 GameLocker 和原厂界面”的双重触发。
/// </summary>
internal sealed class HandheldOemGuard
{
    private const int BeforePressMs = 500;
    private const int AfterPressMs = 2800;

    private static readonly HashSet<string> OemProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        // ASUS ROG Ally / Ally X
        "ArmouryCrate.exe",
        "ArmouryCrateSE.exe",
        "ArmouryCrate.UserSessionHelper.exe",
        "ArmouryCrateKeyControl.exe",
        "AsusCommandCenter.exe",
        "CommandCenter.exe",
        "ACSE.exe",
        "ArmourySocketServer.exe",
        // Lenovo Legion Go
        "LegionSpace.exe",
        "LegionSpaceApp.exe",
        "LegionSidebar.exe",
        "LegionQuickSettings.exe",
        // OneXPlayer (一号本)
        "OneXConsole.exe",
        "OneXConsoleUI.exe",
        "OneXPlayer.exe",
        "OXPGameCenter.exe",
        "OneXSidebar.exe",
        // AYANEO
        "AYASpace.exe",
        "AYASpace2.exe",
        "AYASpaceOverlay.exe",
        "AYASpaceQuick.exe",
        // GPD
        "MotionAssistant.exe",
        "WinControls.exe",
        // MSI Claw
        "MSI Center M.exe",
        "MSI_Center_M.exe",
        "MSICenterM.exe"
    };

    private static readonly HashSet<string> GameBarProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "GameBar.exe",
        "GameBarFTServer.exe",
        "GameBarElevatedFT_Alias.exe",
        "XboxGameBar.exe",
        "XboxGameBarWidgets.exe",
        "GameBarPresenceWriter.exe"
    };

    private static readonly HashSet<string> OskProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "osk.exe",
        "TabTip.exe"
    };

    private readonly Func<nint, bool, bool, bool> _isOemWindow;
    private readonly Func<nint, bool, bool> _suppressWindow;
    private readonly Action? _onSuppressed;
    private readonly object _gate = new();
    private readonly Dictionary<nint, long> _lastAttempts = [];
    private nint _foreground;
    private nint _previous;
    private nint _excluded;
    private long _changedAt;
    private long _until;
    private bool _includeGameBar;
    private bool _includeOsk;

    internal int SuppressionCount { get; private set; }

    internal HandheldOemGuard(
        Func<nint, bool, bool, bool> isOemWindow,
        Func<nint, bool, bool> suppressWindow,
        Action? onSuppressed = null)
    {
        _isOemWindow = isOemWindow;
        _suppressWindow = suppressWindow;
        _onSuppressed = onSuppressed;
    }

    internal static bool IsGameBarProcess(string exe)
    {
        if (string.IsNullOrWhiteSpace(exe)) return false;
        var name = Path.GetFileName(exe.Trim());
        if (GameBarProcessNames.Contains(name)) return true;
        var lower = name.ToLowerInvariant();
        return lower.StartsWith("gamebar", StringComparison.Ordinal)
            || lower.StartsWith("xboxgamebar", StringComparison.Ordinal);
    }

    internal static bool IsOemProcess(string exe, bool includeGameBar = false, bool includeOsk = false)
    {
        if (string.IsNullOrWhiteSpace(exe)) return false;
        var name = Path.GetFileName(exe.Trim());
        if (OemProcessNames.Contains(name)) return true;
        if (includeGameBar && IsGameBarProcess(name)) return true;
        if (includeOsk && OskProcessNames.Contains(name)) return true;
        // 兼容各版本命名变体（如 ArmouryCrateSE_xxx.exe / OneXConsole_xxx.exe / LegionSpace_xxx.exe / AYASpace_xxx.exe）
        var lower = name.ToLowerInvariant();
        return lower.StartsWith("armourycrate", StringComparison.Ordinal)
            || lower.StartsWith("onexconsole", StringComparison.Ordinal)
            || lower.StartsWith("legionspace", StringComparison.Ordinal)
            || lower.StartsWith("ayaspace", StringComparison.Ordinal)
            || lower.StartsWith("msicenterm", StringComparison.Ordinal);
    }

    internal static bool IsOemSurface(string path, string title, string? hostedExe = null,
        bool includeGameBar = false, bool includeOsk = false)
    {
        var name = Path.GetFileName(path);
        if (IsOemProcess(name, includeGameBar, includeOsk)) return true;
        if (name.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (hostedExe is not null && IsOemProcess(hostedExe, includeGameBar, includeOsk))
                return true;
            var t = title.Trim();
            if (t.Equals("Armoury Crate", StringComparison.OrdinalIgnoreCase)
                || t.Equals("Armoury Crate SE", StringComparison.OrdinalIgnoreCase)
                || t.Equals("Legion Space", StringComparison.OrdinalIgnoreCase)
                || t.Equals("MSI Center M", StringComparison.OrdinalIgnoreCase)
                || t.Equals("OneXConsole", StringComparison.OrdinalIgnoreCase)
                || t.Equals("AYASpace", StringComparison.OrdinalIgnoreCase))
                return true;
            if (includeGameBar && (t.Equals("Xbox Game Bar", StringComparison.OrdinalIgnoreCase)
                || t.Equals("Game Bar", StringComparison.OrdinalIgnoreCase)
                || t.Equals("游戏栏", StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        if (includeGameBar)
        {
            if (name.Equals("MSI_Center_M_Server.exe", StringComparison.OrdinalIgnoreCase))
                return true;
            var t = title.Trim();
            var isQuickSettingsTitle = t.Contains("Quick Settings", StringComparison.OrdinalIgnoreCase)
                || t.Contains("快捷设置") || t.Contains("快速设置") || t.Contains("快速設定");
            if (isQuickSettingsTitle)
            {
                if (path.Contains(@"\MSI\MSI Center M\", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (name.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)
                    && hostedExe is not null && IsOemProcess(hostedExe, includeGameBar: false, includeOsk: false))
                    return true;
            }
        }
        return false;
    }

    internal bool Active(long now)
    {
        lock (_gate) return _until > now;
    }

    internal bool GameBarActive(long now)
    {
        lock (_gate) return _until > now && _includeGameBar && _excluded == 0;
    }

    internal void Cancel()
    {
        lock (_gate)
        {
            _until = 0;
            _includeGameBar = false;
            _includeOsk = false;
            _lastAttempts.Clear();
        }
    }

    /// <summary>在按键触发瞬间开启短时原厂面板抑制期，返回按键前的原前台窗口以便需要时恢复焦点。</summary>
    internal nint Begin(nint currentForeground, long now, bool includeGameBar = false, bool includeOsk = false)
    {
        lock (_gate)
        {
            _until = now + AfterPressMs;
            _includeGameBar = includeGameBar;
            _includeOsk = includeOsk;
            _lastAttempts.Clear();
            _excluded = 0;
            if (currentForeground == 0 || !_isOemWindow(currentForeground, includeGameBar, includeOsk))
                return 0;
            // 若用户按专用键之前就一直开着该原厂窗口（>500ms），不误收起它
            if (_foreground == currentForeground && now - _changedAt > BeforePressMs)
            {
                _excluded = currentForeground;
                return 0;
            }
            return _foreground == currentForeground ? _previous : _foreground;
        }
    }

    internal void Observe(nint hwnd, bool foreground, long now)
    {
        if (foreground)
        {
            lock (_gate)
            {
                if (_foreground != hwnd)
                {
                    _previous = _foreground;
                    _foreground = hwnd;
                    _changedAt = now;
                }
            }
        }
        TrySuppress(hwnd, now);
    }

    internal bool TrySuppress(nint hwnd, long now)
    {
        bool includeGameBar, includeOsk, isRetry;
        lock (_gate)
        {
            if (hwnd == 0 || _until == 0 || now >= _until || hwnd == _excluded) return false;
            if (_lastAttempts.TryGetValue(hwnd, out var last) && now - last < 80) return true;
            includeGameBar = _includeGameBar;
            includeOsk = _includeOsk;
            isRetry = _lastAttempts.ContainsKey(hwnd);
        }

        if (!_isOemWindow(hwnd, includeGameBar, includeOsk)) return false;
        if (!_suppressWindow(hwnd, isRetry)) return false;

        lock (_gate)
        {
            SuppressionCount++;
            _lastAttempts[hwnd] = now;
        }
        try { _onSuppressed?.Invoke(); }
        catch { }
        return true;
    }

    internal void Sweep(long now, Action<Action<nint>> enumerate)
    {
        if (!Active(now)) return;
        enumerate(hwnd => TrySuppress(hwnd, now));
    }

    /// <summary>收起原厂覆盖层或主面板窗口（不结束非 GameBar 原厂进程，保留用户手动打开的能力）。</summary>
    internal static bool SuppressWindowNative(nint hwnd, bool retry)
    {
        var (isGameBar, pid) = InspectGameBarWindow(hwnd);
        if (isGameBar)
        {
            // Xbox Game Bar 为 AppContainer（低完整性）多层 UWP 叠加层，Win11 24H2+ 常忽略普通 WM_CLOSE/SW_HIDE；
            // 先尝试关闭/隐藏，并直接结束该 GameBar 进程实例以立即撤掉全屏暗化遮罩（系统按需自动拉起，不影响后续手动使用）。
            var closed = PostMessageW(hwnd, 0x0010 /* WM_CLOSE */, 0, 0);
            var hidden = ShowWindowAsync(hwnd, 0 /* SW_HIDE */);
            if (GetForegroundWindow() == hwnd)
            {
                keybd_event(0x1B /* VK_ESCAPE */, 0, 0, 0);
                keybd_event(0x1B /* VK_ESCAPE */, 0, 2 /* KEYEVENTF_KEYUP */, 0);
            }
            var killed = TryTerminateGameBarProcess(pid);
            DebugLog.Write($"[原厂屏蔽] 收起 Game Bar hwnd={hwnd} pid={pid} retry={retry} closed={closed} hidden={hidden} killed={killed}");
            return closed || hidden || killed;
        }

        // 无边框浮层（如 ROG 控制中心/OneXConsole 侧边栏）带 WS_EX_TOOLWINDOW 或 WS_POPUP 时，
        // 最小化可能被原厂忽略；重试时直接 SW_HIDE 或 SW_FORCEMINIMIZE。
        var exStyle = GetWindowLongPtrW(hwnd, -20).ToInt64();
        var style = GetWindowLongPtrW(hwnd, -16).ToInt64();
        var isOverlay = (exStyle & 0x80) != 0 || ((style & 0x80000000L) != 0 && (style & 0x00C00000L) == 0);
        int cmd = retry
            ? (isOverlay ? 0 /* SW_HIDE */ : 11 /* SW_FORCEMINIMIZE */)
            : (isOverlay ? 0 /* SW_HIDE */ : 7 /* SW_SHOWMINNOACTIVE */);
        var sent = ShowWindowAsync(hwnd, cmd);
        if (retry && isOverlay)
            PostMessageW(hwnd, 0x0100 /* WM_KEYDOWN */, 0x1B /* VK_ESCAPE */, 0);
        DebugLog.Write($"[原厂屏蔽] 收起原厂面板 hwnd={hwnd} overlay={isOverlay} retry={retry} cmd={cmd} sent={sent}");
        return sent;
    }

    /// <summary>主动清扫当前会话中已拉起的 GameBar.exe 叠加层进程（仅在按键触发后的短时屏蔽期内调用）。</summary>
    internal static int TerminateActiveGameBarProcesses()
    {
        var count = 0;
        foreach (var procName in new[] { "GameBar", "XboxGameBar" })
        {
            try
            {
                foreach (var proc in System.Diagnostics.Process.GetProcessesByName(procName))
                {
                    using (proc)
                    {
                        try
                        {
                            if (proc.HasExited) continue;
                            proc.Kill();
                            count++;
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }
        if (count > 0)
            DebugLog.Write($"[原厂屏蔽] 已关闭弹出的 GameBar 进程数={count}");
        return count;
    }

    private static bool TryTerminateGameBarProcess(uint pid)
    {
        if (pid <= 4 || pid == (uint)Environment.ProcessId) return false;
        try
        {
            using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
            if (!IsGameBarProcess(proc.ProcessName + ".exe")) return false;
            if (proc.HasExited) return true;
            proc.Kill();
            return true;
        }
        catch { return false; }
    }

    private static (bool IsGameBar, uint Pid) InspectGameBarWindow(nint hwnd)
    {
        if (hwnd == 0) return (false, 0);
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid <= 4) return (false, 0);
        var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == 0) return (false, pid);
        try
        {
            var sb = new StringBuilder(512);
            var cap = (uint)sb.Capacity;
            if (!QueryFullProcessImageNameW(h, 0, sb, ref cap)) return (false, pid);
            return (IsGameBarProcess(sb.ToString(0, (int)cap)), pid);
        }
        finally { CloseHandle(h); }
    }

    [DllImport("user32.dll")] private static extern nint GetWindowLongPtrW(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, nuint dwExtraInfo);
    [DllImport("kernel32.dll")] private static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(nint process, uint flags, StringBuilder buf, ref uint size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
}
