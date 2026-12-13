using System.Runtime.InteropServices;
using System.Text;
using Interop.UIAutomationClient;
using Microsoft.Win32;

namespace GameLocker.Services;

/// <summary>后台恢复托盘应用，并处理用户主动点击顶栏托盘按钮的操作。</summary>
internal static class TrayIconService
{
    private const string OverflowWindowClass = "TopLevelWindowForOverflowXamlIsland";
    private const string LegacyOverflowWindowClass = "NotifyIconOverflowWindow";
    private const int ExpandCollapsePatternId = 10005;
    private static IntPtr _trayPreviousForeground;

    public static bool IsSystemTrayOpen() =>
        IsWindowVisible(FindWindowW(OverflowWindowClass, null)) ||
        IsWindowVisible(FindWindowW(LegacyOverflowWindowClass, null));

    /// <summary>调用任务栏自己的折叠按钮，避免把键盘焦点送到第一个托盘图标。</summary>
    public static async Task SetSystemTrayOpenAsync(bool open)
    {
        if (IsSystemTrayOpen() == open) return;
        var taskbar = FindWindowW("Shell_TrayWnd", null);
        if (taskbar == IntPtr.Zero) return;
        if (open)
        {
            var foreground = GetForegroundWindow();
            _trayPreviousForeground = foreground != taskbar ? foreground : IntPtr.Zero;
        }

        try
        {
            // Explorer 的 UIA 调用跨进程，不能阻塞顶栏的指针反馈。
            var invoked = await Task.Run(() => IsSystemTrayOpen() == open || TryInvokeOverflowButton(taskbar, open));
            if (!invoked && !await TryTrayShortcutAsync(taskbar, open))
            {
                DebugLog.Write($"[顶栏] 系统托盘操作未执行 open={open} 任务栏可见={IsWindowVisible(taskbar)}");
                return;
            }

            // 收起动画结束前，面板窗口仍可见。等实际状态变化后才能处理下一次点击。
            var deadline = Environment.TickCount64 + 600;
            var focusRestored = false;
            do
            {
                if (!open && !focusRestored && GetForegroundWindow() == taskbar)
                {
                    var target = _trayPreviousForeground;
                    if (target == IntPtr.Zero || !IsWindowVisible(target)) target = GetShellWindow();
                    focusRestored = target != IntPtr.Zero && SetForegroundWindow(target);
                }
                if (IsSystemTrayOpen() == open) return;
                await Task.Delay(15);
            } while (Environment.TickCount64 < deadline);
            DebugLog.Write($"[顶栏] 托盘状态未变化 open={open} UIA={invoked}");
        }
        catch (COMException ex)
        {
            DebugLog.Write("[顶栏] 系统托盘操作失败：" + ex.Message);
        }
    }

    // 部分 Explorer 版本隐藏任务栏后没有可枚举的自动化树。先用 Win+B 让系统定位通知区域。
    private static async Task<bool> TryTrayShortcutAsync(IntPtr taskbar, bool open)
    {
        if (IsSystemTrayOpen() == open) return true;
        if (!open)
        {
            var cls = ClassName(GetForegroundWindow());
            return (cls is OverflowWindowClass or LegacyOverflowWindowClass) && KeySendService.Send(0x1B, 0) == 2;
        }
        if (GetForegroundWindow() != _trayPreviousForeground && GetForegroundWindow() != taskbar) return false;
        if (KeySendService.Send('B', KeySendService.ModWin) != 4) return false;
        for (var i = 0; i < 12; i++)
        {
            await Task.Delay(30);
            if (IsSystemTrayOpen()) return true;
            if (GetForegroundWindow() != taskbar) continue;
            // 焦点到达任务栏后自动化树可能已经恢复。不要把回车送给游戏或一个普通托盘图标。
            if (await Task.Run(() => TryInvokeOverflowButton(taskbar, true))) return true;
            if (IsSystemTrayOpen()) return true;
            var safe = await Task.Run(() =>
            {
                var focus = new CUIAutomation().GetFocusedElement();
                return focus is not null && IsOverflowButton(focus);
            });
            return safe && GetForegroundWindow() == taskbar && !IsSystemTrayOpen()
                && KeySendService.Send(0x0D, 0) == 2;
        }
        return IsSystemTrayOpen();
    }

    private static bool TryInvokeOverflowButton(IntPtr taskbar, bool open)
    {
        var automation = new CUIAutomation();
        var all = automation.CreateTrueCondition();
        bool TryRoot(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            try
            {
                var root = automation.ElementFromHandle(hwnd);
                if (root is null) return false;
                var candidates = root.FindAll(TreeScope.TreeScope_Descendants, all);
                for (var i = 0; i < candidates.Length; i++)
                {
                    try
                    {
                        var button = candidates.GetElement(i);
                        if (!IsOverflowButton(button)) continue;
                        if (IsSystemTrayOpen() == open) return true;
                        if (button.GetCurrentPattern(ExpandCollapsePatternId) is IUIAutomationExpandCollapsePattern expand)
                        {
                            if (open) expand.Expand();
                            else expand.Collapse();
                            return true;
                        }
                        if (InvokeDefaultAction(button, CancellationToken.None)) return true;
                    }
                    catch (COMException) { } // Explorer 重新布局时旧节点可能已失效
                }
            }
            catch (COMException) { }
            return false;
        }

        // 隐藏的主窗口可能返回空树，且不同版本的 XAML 桥接窗口层级不同。
        var roots = new List<IntPtr>();
        EnumChildWindows(taskbar, (hwnd, _) =>
        {
            if (ClassName(hwnd) is "Windows.UI.Composition.DesktopWindowContentBridge"
                or "Microsoft.UI.Content.DesktopChildSiteBridge" or "Windows.UI.Input.InputSite.WindowClass"
                or "TrayNotifyWnd")
                roots.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        return roots.Any(TryRoot) || TryRoot(taskbar);
    }

    private static bool IsOverflowButton(IUIAutomationElement element)
    {
        var id = element.CurrentAutomationId;
        if (id is "OverflowButton" or "SystemTrayOverflowButton" or "SystemTrayChevron") return true;
        if (id == "NotifyItemIcon") return false;
        var name = NormalizeName(element.CurrentName ?? "").Trim('\u200e', '\u200f').Trim();
        if (name.EndsWith("(Win+B)", StringComparison.OrdinalIgnoreCase)) name = name[..^7].TrimEnd();
        return name is "显示隐藏的图标" or "显示隐藏图标" or "显示隐藏的图标按钮" or "顯示隱藏的圖示"
            or "隐藏的图标" or "隱藏的圖示" or "隐藏图标菜单"
            || name.Equals("Show hidden icons", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Hidden icons menu", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool RequiresNativeRestore(string? executable) => Path.GetFileName(executable) is { } name
        && (name.Equals("QQ.exe", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Weixin.exe", StringComparison.OrdinalIgnoreCase)
            || name.Equals("WeChat.exe", StringComparison.OrdinalIgnoreCase));

    internal enum BackgroundWake { NoIcon, Requested, Unavailable }

    /// <summary>只对已核实的图标执行应用回调或 UIA 默认动作。</summary>
    internal static BackgroundWake WakeInBackground(string? executable, IReadOnlySet<int> pids,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(executable) || pids.Count == 0) return BackgroundWake.NoIcon;
        try
        {
            var registered = GetIconIdentities(executable, pids, token).Where(id =>
                Shell_NotifyIconGetRect(ref id, out var rect) >= 0 && rect.right > rect.left && rect.bottom > rect.top)
                .ToList();
            if (registered.Count == 0) return BackgroundWake.NoIcon;

            if (TryPostAppCallback(executable, pids, registered, token)) return BackgroundWake.Requested;

            // 其余应用只调用系统当前已公开的图标控件，不点展开按钮、不模拟鼠标。
            var taskbar = FindWindowW("Shell_TrayWnd", null);
            if (taskbar == IntPtr.Zero || !IsWindowVisible(taskbar)) return BackgroundWake.Unavailable;
            var automation = new CUIAutomation();
            var bar = automation.ElementFromHandle(taskbar);
            if (bar is null) return BackgroundWake.Unavailable;
            var roots = NotificationRoots(automation, bar, taskbar, token);
            var icon = FindByIdentity(automation, roots, registered, token);
            return icon is not null && InvokeDefaultAction(icon, token) ? BackgroundWake.Requested : BackgroundWake.Unavailable;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            LaunchService.Diag($"托盘后台唤醒失败: {ex.Message}");
            return BackgroundWake.Unavailable;
        }
    }

    private enum TrayHost { Unknown, Electron, Qt }

    private static TrayHost DetectTrayHost(NOTIFYICONIDENTIFIER icon)
    {
        var windowClass = ClassName(icon.hWnd);
        if (windowClass == "Electron_NotifyIconHostWindow") return TrayHost.Electron;
        if (icon.uID == 0 && windowClass.StartsWith("Qt", StringComparison.Ordinal)
            && windowClass.Contains("TrayIconMessageWindowClass", StringComparison.Ordinal)) return TrayHost.Qt;
        return TrayHost.Unknown;
    }

    // 回调格式来自 Electron 的 notify_icon_host.cc 和 Qt 的 qwindowssystemtrayicon.cpp。
    // 只对已核实且没有歧义的图标投递，不按 exe 名称猜测回调格式。
    private static bool TryPostAppCallback(string executable, IReadOnlySet<int> pids,
        List<NOTIFYICONIDENTIFIER> registered, CancellationToken token)
    {
        if (registered.Count != 1) return false;
        var icon = registered[0];
        var host = DetectTrayHost(icon);
        if (host == TrayHost.Unknown) return false;

        token.ThrowIfCancellationRequested();
        GetWindowThreadProcessId(icon.hWnd, out var pid);
        if (pid == 0 || !pids.Contains((int)pid) || !ExecutableMatches(pid, executable)) return false;
        AllowSetForegroundWindow(pid);
        if (host == TrayHost.Electron)
        {
            // 传统格式：wParam = 图标 ID，lParam = WM_LBUTTONDOWN。
            return PostMessageW(icon.hWnd, 0x8001, (IntPtr)icon.uID, (IntPtr)0x0201);
        }

        // Qt 使用 NOTIFYICON_VERSION_4。默认派发 NIN_SELECT（单击）；微信保留原有双击行为。
        const uint qtNotifyIcon = 0x8000 + 101;
        const int ninSelect = 0x0400;
        if (RequiresNativeRestore(executable))
        {
            if (!PostMessageW(icon.hWnd, qtNotifyIcon, IntPtr.Zero, (IntPtr)0x0203)) return false;
            // Qt 的双击处理会吞掉紧随其后的单击通知，并清除标志。
            PostMessageW(icon.hWnd, qtNotifyIcon, IntPtr.Zero, (IntPtr)ninSelect);
            return true;
        }
        return PostMessageW(icon.hWnd, qtNotifyIcon, IntPtr.Zero, (IntPtr)ninSelect);
    }

    private static List<IUIAutomationElement> NotificationRoots(IUIAutomation automation,
        IUIAutomationElement bar, IntPtr taskbar, CancellationToken token)
    {
        var roots = new List<IUIAutomationElement>();
        var notify = FindWindowExW(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
        if (notify != IntPtr.Zero)
        {
            try
            {
                var root = automation.ElementFromHandle(notify);
                if (root is not null) roots.Add(root);
            }
            catch (COMException) { }
        }
        var all = bar.FindAll(TreeScope.TreeScope_Subtree, automation.CreateTrueCondition());
        for (var i = 0; i < all.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var el = all.GetElement(i);
                var cls = el.CurrentClassName ?? "";
                var name = NormalizeName(el.CurrentName ?? "");
                if (cls.StartsWith("SystemTray", StringComparison.OrdinalIgnoreCase)
                    || cls.Equals("TrayNotifyWnd", StringComparison.OrdinalIgnoreCase)
                    || (el.CurrentControlType != ButtonControlTypeId
                        && (name.Equals("通知区域", StringComparison.OrdinalIgnoreCase)
                            || name.Equals("Notification Area", StringComparison.OrdinalIgnoreCase))))
                    roots.Add(el);
            }
            catch (COMException) { }
        }
        return roots;
    }

    private static List<NOTIFYICONIDENTIFIER> GetIconIdentities(string executable,
        IReadOnlySet<int> pids, CancellationToken token)
    {
        var result = new List<NOTIFYICONIDENTIFIER>();
        var ids = new HashSet<uint>();
        using var settings = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
        if (settings is null) return result;
        foreach (var name in settings.GetSubKeyNames())
        {
            token.ThrowIfCancellationRequested();
            using var key = settings.OpenSubKey(name);
            if (key?.GetValue("ExecutablePath") is not string registered
                || key.GetValue("UID") is not int uid) continue;
            if (registered.StartsWith('{') && registered.IndexOf('}') is var end && end > 0
                && Guid.TryParse(registered[..(end + 1)], out var folder))
            {
                if (SHGetKnownFolderPath(ref folder, 0, IntPtr.Zero, out var buffer) != 0) continue;
                try { registered = Marshal.PtrToStringUni(buffer) + registered[(end + 1)..]; }
                finally { Marshal.FreeCoTaskMem(buffer); }
            }
            if (Environment.ExpandEnvironmentVariables(registered).Equals(executable, StringComparison.OrdinalIgnoreCase))
                ids.Add(unchecked((uint)uid));
        }
        if (ids.Count == 0) return result;
        var verifiedPids = new HashSet<uint>();
        foreach (var pid in pids)
        {
            token.ThrowIfCancellationRequested();
            if (ExecutableMatches((uint)pid, executable)) verifiedPids.Add((uint)pid);
        }
        if (verifiedPids.Count == 0) return result;

        var size = (uint)Marshal.SizeOf<NOTIFYICONIDENTIFIER>();
        EnumWindows((hwnd, _) =>
        {
            if (token.IsCancellationRequested) return false;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (!verifiedPids.Contains(pid)) return true;
            foreach (var uid in ids)
                result.Add(new NOTIFYICONIDENTIFIER { cbSize = size, hWnd = hwnd, uID = uid });
            return true;
        }, IntPtr.Zero);
        token.ThrowIfCancellationRequested();
        return result;
    }

    private static bool ExecutableMatches(uint pid, string executable) =>
        string.Equals(AppWindows.ExePathOf((int)pid), executable, StringComparison.OrdinalIgnoreCase);

    private static IUIAutomationElement? FindByIdentity(IUIAutomation automation,
        IEnumerable<IUIAutomationElement> roots, List<NOTIFYICONIDENTIFIER> identities, CancellationToken token)
    {
        var rectangles = new List<tagRECT>();
        foreach (var identity in identities)
        {
            token.ThrowIfCancellationRequested();
            var id = identity;
            if (Shell_NotifyIconGetRect(ref id, out var rect) == 0
                && rect.right > rect.left && rect.bottom > rect.top) rectangles.Add(rect);
        }
        if (rectangles.Count == 0) return null;
        IUIAutomationElement? match = null;
        var matches = new HashSet<(int, int, int, int)>();
        foreach (var root in roots)
        {
            token.ThrowIfCancellationRequested();
            IUIAutomationElementArray all;
            try { all = root.FindAll(TreeScope.TreeScope_Subtree, automation.CreateTrueCondition()); }
            catch (COMException) { continue; }
            for (var i = 0; i < all.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var el = all.GetElement(i);
                    if (el.CurrentIsOffscreen != 0 || el.CurrentControlType != ButtonControlTypeId
                        || !string.Equals(el.CurrentAutomationId, "NotifyItemIcon", StringComparison.Ordinal)
                        || !(el.CurrentClassName ?? "").StartsWith("SystemTray", StringComparison.OrdinalIgnoreCase)) continue;
                    var r = el.CurrentBoundingRectangle;
                    var x = r.left + (r.right - r.left) / 2;
                    var y = r.top + (r.bottom - r.top) / 2;
                    if (r.right <= r.left || r.bottom <= r.top
                        || !rectangles.Any(s => x >= s.left && x < s.right && y >= s.top && y < s.bottom
                            && (s.left + (s.right - s.left) / 2) >= r.left
                            && (s.left + (s.right - s.left) / 2) < r.right
                            && (s.top + (s.bottom - s.top) / 2) >= r.top
                            && (s.top + (s.bottom - s.top) / 2) < r.bottom)) continue;
                    matches.Add((r.left, r.top, r.right, r.bottom));
                    match = el;
                }
                catch (COMException) { }
            }
        }
        if (matches.Count != 1) return null;
        LaunchService.Diag("    [托盘] 按进程窗口 + 系统图标 ID 核对位置命中");
        return match;
    }

    private static string NormalizeName(string text) => string.Join(" ",
        text.Normalize(NormalizationForm.FormKC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static bool InvokeDefaultAction(IUIAutomationElement icon, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (icon.GetCurrentPattern(InvokePatternId) is IUIAutomationInvokePattern invoke)
        {
            invoke.Invoke();
            return true;
        }
        if (icon.GetCurrentPattern(LegacyPatternId) is IUIAutomationLegacyIAccessiblePattern legacy)
        {
            legacy.DoDefaultAction();
            return true;
        }
        return false;
    }

    private static string ClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        return GetClassNameW(hwnd, sb, sb.Capacity) <= 0 ? "" : sb.ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NOTIFYICONIDENTIFIER
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public Guid guidItem;
    }

    [DllImport("shell32.dll")] private static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER identifier, out tagRECT rect);
    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderPath(ref Guid folder, uint flags, IntPtr token, out IntPtr path);

    private const int InvokePatternId = 10000;
    private const int LegacyPatternId = 10020;
    private const int ButtonControlTypeId = 50000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowW(string? cls, string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string? cls, string? name);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint processId);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc lpEnumFunc, IntPtr lParam);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
}
