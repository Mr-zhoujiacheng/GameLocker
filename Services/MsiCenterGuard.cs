namespace GameLocker.Services;

/// <summary>
/// WMI 事件可被多个进程同时收到。只处理与本次 Claw 键关联的 Center M 主窗口。
/// 事件来自键盘钩子线程，开关与焦点恢复在 UI 线程。
/// </summary>
internal sealed class MsiCenterGuard(Func<nint, bool> isMainWindow, Func<nint, bool, bool> minimize)
{
    private const int BeforePressMs = 500;
    private const int AfterPressMs = 2000;
    private readonly object _gate = new();
    private nint _foreground, _previous, _excluded;
    private long _changedAt, _until, _lastAttempt;
    private nint _lastWindow;
    internal int SuppressionCount { get; private set; }

    internal static bool IsCenterProcess(string exe) =>
        exe.ToUpperInvariant() is "MSI CENTER M.EXE" or "MSI_CENTER_M.EXE" or "MSICENTERM.EXE";

    internal static bool IsMainTitle(string title) =>
        !title.Contains("Quick Settings", StringComparison.OrdinalIgnoreCase)
        && !title.Contains("快捷设置") && !title.Contains("快速设置") && !title.Contains("快速設定");

    // 商店版可能由系统外框托管，实际进程在子窗口里。未知宿主不能单凭窗口标题匹配。
    internal static bool IsCenterSurface(string path, string title, bool owned, string? hostedExe = null)
    {
        if (!IsMainTitle(title)) return false;
        var name = Path.GetFileName(path);
        var mainCaption = string.Equals(title.Trim(), "MSI Center M", StringComparison.OrdinalIgnoreCase);
        if (owned && !mainCaption) return false;
        if (IsCenterProcess(name)) return true;
        if (name.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
            return hostedExe is not null && IsCenterProcess(hostedExe);
        return mainCaption && path.Contains(@"\MSI\MSI Center M\", StringComparison.OrdinalIgnoreCase)
            && name.Equals("MSI_Center_M_Server.exe", StringComparison.OrdinalIgnoreCase);
    }

    // 助手轮询已存在的顶层窗口，补上先于按键通知显示或未获得前台的原厂界面。
    internal void CheckWindows(nint foreground, bool pressed, long now, Action<Action<nint>> enumerate)
    {
        if (pressed) Begin(foreground, now);
        Observe(foreground, true, now);
        if (!Active(now)) return;
        enumerate(hwnd =>
        {
            if (hwnd != foreground) TrySuppress(hwnd, now);
        });
    }

    internal bool Active(long now)
    {
        lock (_gate) return _until > now;
    }

    internal void Cancel()
    {
        lock (_gate) _until = 0;
    }

    // 原厂订阅有可能先到。保留前一个前台窗口，以便回到原游戏再执行正常的卡包呼出。
    internal nint Begin(nint current, long now)
    {
        lock (_gate)
        {
            _until = now + AfterPressMs;
            _lastWindow = 0;
            _excluded = 0;
            if (current == 0 || !isMainWindow(current)) return 0;
            if (_foreground == current && now - _changedAt > BeforePressMs)
            {
                _excluded = current; // 用户先前已打开的窗口
                return 0;
            }
            return _foreground == current ? _previous : _foreground;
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
        lock (_gate)
        {
            if (hwnd == 0 || _until == 0 || now >= _until || hwnd == _excluded) return false;
            if (_lastWindow == hwnd && now - _lastAttempt < 80) return true;
            if (!isMainWindow(hwnd) || !minimize(hwnd, _lastWindow == hwnd)) return false;
            SuppressionCount++;
            _lastWindow = hwnd;
            _lastAttempt = now;
            return true;
        }
    }
}
