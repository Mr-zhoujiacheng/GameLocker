using System.Runtime.InteropServices;

namespace GameLocker.Services;

/// <summary>Global observation for non-activating dock windows; the UI thread owns all gesture state.</summary>
internal static class DockInputHook
{
    public static Action<int, int, nint>? LeftDown;
    public static Action<int, int>? LeftMove;
    public static Action<int, int, nint>? LeftUp;
    public static Action<int, int, nint>? Hover;
    internal static Action<PromotedGesture>? PromotedTouch;
    internal static Action<string>? Trace;

    internal readonly record struct PromotedGesture(int StartX, int StartY, int FarthestX, int FarthestY,
        int EndX, int EndY, nint StartWindow, nint EndWindow, long StartedAt, long EndedAt);

    private static PromotedGesture _promoted;

    public static event Action<int, int>? Moved;
    public static event Action<int, int, int>? Pressed;

    private static nint _hook;
    private static Thread? _thread;
    private static HookProc? _proc;
    private static nint[] _dockWindows = [];
    private static bool _mouseCaptured;
    private static bool _promotedCaptured;

    public static void SetWindows(nint[] windows) => Volatile.Write(ref _dockWindows, windows);

    public static void Start()
    {
        if (_thread is not null) return;
        _thread = new Thread(Run) { IsBackground = true, Name = "DockInputHook" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    private static void Run()
    {
        _proc = Callback;
        _hook = SetWindowsHookEx(14, _proc, GetModuleHandle(null), 0);
        if (_hook == 0)
        {
            DebugLog.Write("[底栏] 鼠标钩子安装失败，err=" + Marshal.GetLastWin32Error());
            return;
        }
        while (GetMessage(out var msg, 0, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
        UnhookWindowsHookEx(_hook);
    }

    // Windows uses this signature for mouse messages promoted from touch or pen. Bit 7 distinguishes touch from pen.
    internal static bool IsPromotedTouch(nint extraInfo) => ((ulong)extraInfo.ToInt64() & 0xFFFFFF80UL) == 0xFF515780UL;

    internal static nint SurfaceAt(int x, int y)
    {
        var hit = WindowFromPoint(new POINT(x, y));
        if (hit == 0) return 0;
        var root = GetAncestor(hit, 2); // GA_ROOT, so WinUI content child is matched to its parent dock.
        if (root == 0) root = hit;
        foreach (var hwnd in Volatile.Read(ref _dockWindows))
            if (hwnd == root || IsChild(hwnd, hit) || GetWindow(root, 4) == hwnd) return hwnd;
        return DockPreviewHost.OwnsWindow(root) ? root : 0;
    }

    private static nint Callback(int code, nint wParam, nint lParam)
    {
        if (code < 0) return CallNextHookEx(_hook, code, wParam, lParam);
        var message = wParam.ToInt32();
        if (message is not (WM_LBUTTONDOWN or WM_LBUTTONUP or WM_MOUSEMOVE or WM_RBUTTONDOWN))
            return CallNextHookEx(_hook, code, wParam, lParam);

        try
        {
            var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            var (x, y) = (data.pt.X, data.pt.Y);
            var windows = Volatile.Read(ref _dockWindows);
            var surface = windows.Length == 0 ? 0 : SurfaceAt(x, y);
            bool onDock = surface != 0 && Array.IndexOf(windows, surface) >= 0;
            if ((message is WM_LBUTTONDOWN or WM_LBUTTONUP) && (surface != 0 || _mouseCaptured || _promotedCaptured))
                Trace?.Invoke($"ll={message:X} ({x},{y}) surface=0x{surface:X} extra=0x{data.dwExtraInfo:X}");
            if (IsPromotedTouch(data.dwExtraInfo))
            {
                // Raw HID handles touch on our surfaces. Remember only the promoted sequence that began there.
                // Never suppress an unrelated mouse, pen, touchpad or input in another app.
                if (message == WM_LBUTTONDOWN)
                {
                    _promotedCaptured = surface != 0;
                    _promoted = new(x, y, x, y, x, y, surface, surface, Environment.TickCount64, 0);
                }
                if (message is WM_LBUTTONDOWN or WM_LBUTTONUP or WM_MOUSEMOVE)
                {
                    bool suppress = _promotedCaptured;
                    if (suppress && message != WM_LBUTTONDOWN && FartherFromStart(x, y))
                        _promoted = _promoted with { FarthestX = x, FarthestY = y };
                    if (message == WM_LBUTTONUP)
                    {
                        _promotedCaptured = false;
                        if (suppress) PromotedTouch?.Invoke(_promoted with
                        {
                            EndX = x, EndY = y, EndWindow = surface, EndedAt = Environment.TickCount64
                        });
                    }
                    return suppress ? 1 : CallNextHookEx(_hook, code, wParam, lParam);
                }
                return surface != 0 ? 1 : CallNextHookEx(_hook, code, wParam, lParam);
            }

            if (message is WM_LBUTTONDOWN or WM_RBUTTONDOWN)
            {
                try { Pressed?.Invoke(message, x, y); } catch { }
            }
            switch (message)
            {
                case WM_LBUTTONDOWN:
                    _mouseCaptured = onDock;
                    LeftDown?.Invoke(x, y, surface);
                    // Let the non-activating dock receive its own mouse input. Swallowing
                    // the entire click can leave foreground permission with the old app.
                    break;
                case WM_LBUTTONUP:
                    var captured = _mouseCaptured;
                    _mouseCaptured = false;
                    if (captured) LeftUp?.Invoke(x, y, surface);
                    break;
                case WM_MOUSEMOVE when _mouseCaptured:
                    LeftMove?.Invoke(x, y);
                    break;
                case WM_MOUSEMOVE:
                    Hover?.Invoke(x, y, surface);
                    try { Moved?.Invoke(x, y); } catch { }
                    break;
            }
        }
        catch (Exception ex) { DebugLog.Write("[底栏] 鼠标处理失败：" + ex.Message); }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    private static bool FartherFromStart(int x, int y)
    {
        double dx = (double)x - _promoted.StartX;
        double dy = (double)y - _promoted.StartY;
        double previousX = (double)_promoted.FarthestX - _promoted.StartX;
        double previousY = (double)_promoted.FarthestY - _promoted.StartY;
        return dx * dx + dy * dy > previousX * previousX + previousY * previousY;
    }

    private const int WM_MOUSEMOVE = 0x0200;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONDOWN = 0x0204;

    private delegate nint HookProc(int code, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT(int x, int y)
    {
        public int X = x;
        public int Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData, flags, time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam, lParam;
        public uint time;
        public POINT pt;
        public uint privateData;
    }

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(POINT point);
    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(nint parent, nint child);
    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int hook, HookProc proc, nint module, uint threadId);
    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll", EntryPoint = "GetMessageW")]
    private static extern int GetMessage(out MSG msg, nint hwnd, uint filterMin, uint filterMax);
    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static extern nint DispatchMessage(ref MSG msg);
}
