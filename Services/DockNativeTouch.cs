using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace GameLocker.Services;

/// <summary>Windows-calibrated pointer fallback for contacts the global HID sink cannot route.</summary>
internal static class DockNativeTouch
{
    private const uint PointerUpdate = 0x0245;
    private const uint PointerDown = 0x0246;
    private const uint PointerUp = 0x0247;
    private const uint CaptureChanged = 0x024C;
    private const uint Destroy = 0x0082;
    private const uint Touch = 2;
    private const uint Primary = 0x2000;
    private const uint Canceled = 0x8000;
    private const nuint SubclassId = 0xDC71;
    private static readonly SubclassProc Subclass = WindowProc;
    private static uint _pointer;
    private static nint _surface;

    public static void Attach(nint hwnd)
    {
        if (hwnd == 0) return;
        var thread = GetCurrentThreadId();
        foreach (var candidate in DockDropTarget.Candidates(hwnd).Distinct())
        {
            if (GetWindowThreadProcessId(candidate, out _) == thread && !SetWindowSubclass(candidate, Subclass, SubclassId, 0))
                DebugLog.Write($"[底栏] 无法连接窗口触控 0x{candidate:X}");
        }
    }

    // Some WinUI input bridges deliver a routed event without delivering a pointer message to the dock HWND.
    public static void AttachXaml(FrameworkElement root, nint hwnd)
    {
        uint? captured = null;
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            uint pointerId = e.Pointer.PointerId;
            if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch)
                DockHost.TraceInput($"xaml down id={pointerId} dock=0x{hwnd:X} captured={captured}");
            if (pointerId == captured
                || e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Touch
                || !GetPointerInfo(pointerId, out var point) || (point.Flags & Primary) == 0
                || DockInputHook.SurfaceAt(point.Pixel.X, point.Pixel.Y) != hwnd) return;

            // A new primary contact supersedes a capture whose release never arrived.
            if (captured is uint previous)
            {
                captured = null;
                DockHost.CancelNativeTouch(previous);
                root.ReleasePointerCaptures();
            }
            if (!root.CapturePointer(e.Pointer)) return;
            if (!DockHost.TryBeginNativeTouch(pointerId, point.Pixel.X, point.Pixel.Y, hwnd, Environment.TickCount64))
            {
                root.ReleasePointerCapture(e.Pointer);
                return;
            }
            captured = pointerId;
            e.Handled = true;
        }), true);
        root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            uint pointerId = e.Pointer.PointerId;
            if (captured != pointerId) return;
            if (GetPointerInfo(pointerId, out var point)) DockHost.MoveNativeTouch(pointerId, point.Pixel.X, point.Pixel.Y);
            e.Handled = true;
        }), true);
        root.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) =>
        {
            uint pointerId = e.Pointer.PointerId;
            if (captured != pointerId) return;
            bool released = GetPointerInfo(pointerId, out var point) && (point.Flags & Canceled) == 0;
            captured = null;
            root.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
            if (released) DockHost.EndNativeTouch(pointerId, point.Pixel.X, point.Pixel.Y);
            else DockHost.CancelNativeTouch(pointerId);
        }), true);
        var cancelled = new PointerEventHandler((_, e) =>
        {
            uint pointerId = e.Pointer.PointerId;
            if (captured != pointerId) return;
            captured = null;
            DockHost.CancelNativeTouch(pointerId);
        });
        root.AddHandler(UIElement.PointerCanceledEvent, cancelled, true);
        root.AddHandler(UIElement.PointerCaptureLostEvent, cancelled, true);
    }

    private static nint WindowProc(nint hwnd, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == Destroy) RemoveWindowSubclass(hwnd, Subclass, id);
        try
        {
            if (message == 0x007E) DockHost.DisplayChanged(); // WM_DISPLAYCHANGE
            if (Handle(hwnd, message, wParam)) return 0;
        }
        catch (Exception ex) { DebugLog.Write("[底栏] 原生触摸处理失败：" + ex); }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    public static bool Handle(nint hwnd, uint message, nint wParam)
    {
        if (message == Destroy && _surface == hwnd)
        {
            Cancel();
            return false;
        }
        if (message is not (PointerDown or PointerUpdate or PointerUp or CaptureChanged)) return false;
        uint id = (uint)(wParam.ToInt64() & 0xFFFF);
        if (message is PointerDown or PointerUp or CaptureChanged)
            DockHost.TraceInput($"wm={message:X} id={id} hwnd=0x{hwnd:X} tracked={_pointer}");
        if (message == PointerDown)
        {
            if (!GetPointerInfo(id, out var down) || down.Type != Touch || (down.Flags & Primary) == 0) return false;
            var origin = DockInputHook.SurfaceAt(down.Pixel.X, down.Pixel.Y);
            if (origin == 0) return false;
            if (_pointer != 0) Cancel();
            if (!DockHost.TryBeginNativeTouch(id, down.Pixel.X, down.Pixel.Y, origin, Environment.TickCount64)) return false;
            _pointer = id;
            _surface = hwnd;
            return true;
        }
        if (_pointer == 0 || id != _pointer) return false;
        if (message == CaptureChanged || !GetPointerInfo(id, out var point) || (point.Flags & Canceled) != 0)
        {
            Cancel();
            return true;
        }
        if (message == PointerUp)
        {
            _pointer = 0;
            _surface = 0;
            DockHost.EndNativeTouch(id, point.Pixel.X, point.Pixel.Y);
        }
        else DockHost.MoveNativeTouch(id, point.Pixel.X, point.Pixel.Y);
        return true;
    }

    private static void Cancel()
    {
        uint pointer = _pointer;
        _pointer = 0;
        _surface = 0;
        if (pointer != 0) DockHost.CancelNativeTouch(pointer);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointerInfo
    {
        public uint Type, Id, FrameId, Flags;
        public nint SourceDevice, TargetWindow;
        public Point Pixel, Himetric, PixelRaw, HimetricRaw;
        public uint Time, HistoryCount;
        public int InputData;
        public uint KeyStates;
        public ulong PerformanceCount;
        public uint ButtonChangeType;
    }

    private delegate nint SubclassProc(nint hwnd, uint message, nint wParam, nint lParam, nuint id, nuint data);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPointerInfo(uint pointerId, out PointerInfo pointerInfo);
    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(nint hwnd, SubclassProc proc, nuint id, nuint data);
    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc proc, nuint id);
    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nint wParam, nint lParam);
}
