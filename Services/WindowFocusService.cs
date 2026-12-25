using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace GameLocker.Services;

/// <summary>
/// 统一的前台焦点抢占服务（呼出软件本体 / 游戏卡包专用）。
/// 在无法暂停的联网游戏、反作弊游戏、全屏/无边框窗口游戏中，仅靠 Activate + 单次 SetForegroundWindow
/// 很容易被 Windows 前台锁（ForegroundLockTimeout）或反作弊/UIPI 拦截。
/// 这里按延迟与副作用从低到高分层升级，只要窗口成为前台立即停止：
/// 1) 保证窗口可见、非最小化并维持 TOPMOST，先直调 SetForegroundWindow；
/// 2) 非阻塞 SwitchToThisWindow(fAltTab: true) + 重申 TOPMOST / SetForegroundWindow（游戏内最常 <1ms 直接命中，避免被高负载游戏线程拖慢）；
/// 3) 发送带扩展键与内部注入标记的 Alt（VK_MENU）解锁系统前台锁，再切前台并安全抬起（未切走时补 0xFC 防止游戏误开菜单栏）；
/// 4) 仅当以上快速路径均未命中时，再安全挂接当前线程到前台线程输入队列（带 IsHungAppWindow 保护）；
/// 5) 若存在已运行的提权助手（监控 / Claw / 功耗）且允许跨 UIPI 协助，最后交由助手切前台。
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowFocusService
{
    internal readonly record struct FocusResult(bool Focused, string Stage);

    /// <summary>内部合成键盘事件标记（与 KeyboardHookService 共用，避免低级钩子/RawInput 误拦截）</summary>
    internal static readonly nint InjectMarker = (nint)0x474C4B53; // "GLKS"

    private const uint ASFW_ANY = 0xFFFFFFFF;
    private const uint LSFW_UNLOCK = 2;
    private const uint GA_ROOT = 2;
    private const int SW_SHOW = 5;
    private const int SW_RESTORE = 9;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_ASYNCWINDOWPOS = 0x4000;
    private static readonly nint HWND_TOPMOST = new(-1);

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const ushort VK_MENU = 0x12;
    private const ushort VK_NONE_CANCEL = 0xFC;
    private const int VK_LBUTTON = 0x01;
    private const int VK_RBUTTON = 0x02;

    /// <summary>判断 <paramref name="hwnd"/>（或其顶层根窗口）当前是否已处于前台。</summary>
    internal static bool IsWindowForeground(nint hwnd)
    {
        if (hwnd == 0) return false;
        var fg = GetForegroundWindow();
        if (fg == 0) return false;
        if (fg == hwnd) return true;
        return GetAncestor(fg, GA_ROOT) == hwnd;
    }

    /// <summary>当前鼠标左右键是否处于物理按下态（用于在呼出保护期内区分“用户主动点回游戏”与“游戏自动抢回焦点”）。</summary>
    internal static bool IsPointerButtonDown() =>
        (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0 || (GetAsyncKeyState(VK_RBUTTON) & 0x8000) != 0;

    /// <summary>
    /// 强力将 <paramref name="hwnd"/> 置顶并获取前台焦点。
    /// 任一阶段成功后立刻返回，尽量减少额外输入或层级抖动。
    /// </summary>
    internal static FocusResult ForceForeground(nint hwnd, bool aggressive = false, bool allowElevatedAssist = true)
    {
        if (hwnd == 0 || !IsWindow(hwnd)) return new(false, "invalid");

        EnsureVisibleAndTopmost(hwnd);
        if (IsWindowForeground(hwnd)) return new(true, "already");

        // 阶段 1：直接激活（若本进程刚收到 WM_HOTKEY 或已获授权，此处立即命中）
        AllowSetForegroundWindow(ASFW_ANY);
        LockSetForegroundWindow(LSFW_UNLOCK);
        ActivateNative(hwnd);
        if (IsWindowForeground(hwnd)) return new(true, "direct");

        // 阶段 2：优先尝试非阻塞 SwitchToThisWindow + 重申 TOPMOST（游戏内通常 <1ms 命中，
        // 避免先走 AttachThreadInput 或提权助手 IPC 等待导致呼出首帧卡顿 140ms+）
        SwitchToThisWindow(hwnd, fAltTab: true);
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        ActivateNative(hwnd);
        if (IsWindowForeground(hwnd)) return new(true, "switch");

        // 阶段 3：用带 InjectMarker 的扩展 Alt 键解锁 Windows 200 秒前台锁
        if (TryAltUnlockAndActivate(hwnd)) return new(true, "alt-unlock");

        // 阶段 4：将当前线程安全挂接到前台线程输入队列借用前台权（跳过卡死窗口，避免拖死 UI）
        if (TryAttachAndActivate(hwnd)) return new(true, "attach");

        // 阶段 5：主进程未提权且前台为管理员权限游戏时，交由已运行的提权助手跨 UIPI 切前台
        if (allowElevatedAssist && ElevatedFocusAssist.TryAssistForeground(hwnd, timeoutMs: aggressive ? 60 : 30))
        {
            ActivateNative(hwnd);
            if (IsWindowForeground(hwnd)) return new(true, "elevated-assist");
        }

        if (aggressive)
        {
            // 部分全屏/无边框游戏切换前台存在数毫秒异步延迟，短暂让出时间片再确认一次
            Thread.Sleep(8);
            if (IsWindowForeground(hwnd)) return new(true, "switch-settled");
            SwitchToThisWindow(hwnd, fAltTab: false);
            ActivateNative(hwnd);
            if (IsWindowForeground(hwnd)) return new(true, "switch-direct");
        }

        return new(IsWindowForeground(hwnd), IsWindowForeground(hwnd) ? "final" : "failed");
    }

    /// <summary>
    /// 提权助手专用：把当前前台权授予 <paramref name="parentPid"/> 并将父进程窗口 <paramref name="hwnd"/> 切到前台。
    /// </summary>
    internal static bool AssistForegroundFromHelper(nint hwnd, int parentPid)
    {
        if (hwnd == 0 || !IsWindow(hwnd)) return false;
        GrantForegroundToProcess(parentPid);
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        if (!IsWindowVisible(hwnd)) ShowWindow(hwnd, SW_SHOW);
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);

        if (SetForegroundWindow(hwnd) && IsWindowForeground(hwnd)) return true;
        SwitchToThisWindow(hwnd, fAltTab: true);
        SetForegroundWindow(hwnd);
        if (IsWindowForeground(hwnd)) return true;
        if (TryAltUnlockAndActivate(hwnd, grantPid: parentPid)) return true;
        if (TryAttachAndActivate(hwnd, grantPid: parentPid)) return true;

        Thread.Sleep(8);
        return IsWindowForeground(hwnd);
    }

    /// <summary>
    /// 提权助手专用：仅提升父进程浮窗 <paramref name="hwnd"/> 的 TOPMOST 层级，不激活也不抢占游戏前台焦点。
    /// 用于管理员权限全屏游戏在前台时跨 UIPI 维持性能监控条的置顶显示。
    /// </summary>
    internal static bool AssistTopmostFromHelper(nint hwnd)
    {
        if (hwnd == 0 || !IsWindow(hwnd) || !IsWindowVisible(hwnd)) return false;
        // 必须带 SWP_ASYNCWINDOWPOS：父进程浮窗线程正在等待协作回执，同步 SetWindowPos 会引发跨线程消息死锁。
        return SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
    }

    /// <summary>
    /// 提权助手专用：在通知父进程之前提前借用前台线程权限并执行 AllowSetForegroundWindow(parentPid)。
    /// </summary>
    internal static void GrantForegroundToProcess(int parentPid)
    {
        if (parentPid <= 4) return;
        AllowSetForegroundWindow((uint)parentPid);
        var fg = GetForegroundWindow();
        if (fg == 0 || IsHungAppWindow(fg)) return;
        var cur = GetCurrentThreadId();
        var fgThread = GetWindowThreadProcessId(fg, out _);
        if (fgThread == 0 || fgThread == cur) return;
        var attached = AttachThreadInput(cur, fgThread, true);
        try
        {
            AllowSetForegroundWindow((uint)parentPid);
        }
        finally
        {
            if (attached) AttachThreadInput(cur, fgThread, false);
        }
    }

    private static void EnsureVisibleAndTopmost(nint hwnd)
    {
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        if (!IsWindowVisible(hwnd)) ShowWindow(hwnd, SW_SHOW);
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    private static void ActivateNative(nint hwnd)
    {
        BringWindowToTop(hwnd);
        SetForegroundWindow(hwnd);
        SetActiveWindow(hwnd);
        SetFocus(hwnd);
    }

    private static bool TryAttachAndActivate(nint hwnd, int grantPid = 0)
    {
        var fg = GetForegroundWindow();
        if (fg == 0 || fg == hwnd || IsHungAppWindow(fg)) return IsWindowForeground(hwnd);

        var cur = GetCurrentThreadId();
        var fgThread = GetWindowThreadProcessId(fg, out _);
        var root = GetAncestor(fg, GA_ROOT);
        var rootThread = root != 0 && root != fg && !IsHungAppWindow(root)
            ? GetWindowThreadProcessId(root, out _)
            : 0;
        var targetThread = GetWindowThreadProcessId(hwnd, out _);

        var attachedFg = fgThread != 0 && fgThread != cur && AttachThreadInput(cur, fgThread, true);
        var attachedRoot = rootThread != 0 && rootThread != cur && rootThread != fgThread
            && AttachThreadInput(cur, rootThread, true);
        var attachedTarget = targetThread != 0 && targetThread != cur && targetThread != fgThread && targetThread != rootThread
            && AttachThreadInput(cur, targetThread, true);
        try
        {
            if (grantPid > 4) AllowSetForegroundWindow((uint)grantPid);
            else AllowSetForegroundWindow(ASFW_ANY);
            if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
            else ShowWindow(hwnd, SW_SHOW);
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
            ActivateNative(hwnd);
        }
        finally
        {
            if (attachedTarget) AttachThreadInput(cur, targetThread, false);
            if (attachedRoot) AttachThreadInput(cur, rootThread, false);
            if (attachedFg) AttachThreadInput(cur, fgThread, false);
        }
        return IsWindowForeground(hwnd);
    }

    private static bool TryAltUnlockAndActivate(nint hwnd, int grantPid = 0)
    {
        // 若用户当前物理按着 Alt，不要替用户发送抬起，直接利用已有的 Alt 状态切前台。
        var altAlreadyDown = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
        var sentDown = false;
        if (!altAlreadyDown)
        {
            sentDown = SendKey(VK_MENU, KEYEVENTF_EXTENDEDKEY);
        }
        try
        {
            if (grantPid > 4) AllowSetForegroundWindow((uint)grantPid);
            else AllowSetForegroundWindow(ASFW_ANY);
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
            ActivateNative(hwnd);
            if (!IsWindowForeground(hwnd))
            {
                SwitchToThisWindow(hwnd, fAltTab: true);
                SetForegroundWindow(hwnd);
            }
        }
        finally
        {
            if (sentDown)
            {
                // 如果最终没抢走焦点，先补发一个未分配虚拟键阻止原游戏收到孤立 Alt 抬起而激活菜单栏。
                if (!IsWindowForeground(hwnd))
                {
                    SendKey(VK_NONE_CANCEL, 0);
                    SendKey(VK_NONE_CANCEL, KEYEVENTF_KEYUP);
                }
                SendKey(VK_MENU, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP);
            }
        }
        return IsWindowForeground(hwnd);
    }

    private static bool SendKey(ushort vk, uint flags)
    {
        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = 0,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = InjectMarker
                }
            }
        };
        return SendInput(1, [input], Marshal.SizeOf<INPUT>()) == 1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [DllImport("user32.dll")] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint gaFlags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint dwProcessId);
    [DllImport("user32.dll")] private static extern bool LockSetForegroundWindow(uint uLockCode);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(nint hwnd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint SetActiveWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint SetFocus(nint hwnd);
    [DllImport("user32.dll")] private static extern void SwitchToThisWindow(nint hwnd, bool fAltTab);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
}
