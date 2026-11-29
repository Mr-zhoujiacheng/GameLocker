using System.Runtime.InteropServices;

namespace GameLocker.Services;

internal static partial class TouchInputHook
{
    // All rectangles and event coordinates are physical pixels under the app's PerMonitorV2 manifest.
    private readonly record struct DisplayRoute(ScreenRect Bounds, uint Orientation)
    {
        public (int X, int Y) Map(double x, double y)
        {
            (x, y) = Orientation switch
            {
                2 => (1 - y, x),        // DISPLAYCONFIG_ROTATION_ROTATE90
                3 => (1 - x, 1 - y),
                4 => (y, 1 - x),
                _ => (x, y)
            };
            return (Bounds.Left + (int)Math.Round(x * (Bounds.Width - 1)),
                Bounds.Top + (int)Math.Round(y * (Bounds.Height - 1)));
        }
    }

    private static volatile System.Collections.Concurrent.ConcurrentDictionary<IntPtr, bool> _pointerRouting = new();

    // Replace the cache so an in-flight probe cannot publish a stale result into the next topology.
    private static void InvalidatePointerRouting() => _pointerRouting = new();

    /// <summary>Whether the global raw sink can handle this WM_POINTER source device.</summary>
    public static bool CanRoutePointerDevice(IntPtr sourceDevice)
    {
        if (!_running || !_rawRegistered || sourceDevice == IntPtr.Zero) return false;
        return _pointerRouting.GetOrAdd(sourceDevice, ProbeRawRoute);
    }

    private static bool ProbeRawRoute(IntPtr sourceDevice)
    {
        if (!GetPointerDevice(sourceDevice, out var pointer) || pointer.Type != PointerDeviceTouch
            || pointer.Device != sourceDevice) return false;
        var sourcePath = GetInterfacePath(sourceDevice);
        var entryBytes = (uint)Marshal.SizeOf<RawDeviceEntry>();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            uint count = 0;
            if (GetRawInputDeviceList(null, ref count, entryBytes) != 0 || count is 0 or > 65_536) return false;
            var devices = new RawDeviceEntry[count];
            var found = GetRawInputDeviceList(devices, ref count, entryBytes);
            if (found > devices.Length) continue;
            IntPtr pathMatch = IntPtr.Zero;
            var ambiguous = false;
            for (var i = 0; i < found; i++)
            {
                var candidate = devices[i];
                if (candidate.Type != RimTypeHid) continue;
                if (sourceDevice == candidate.Device) return HasRawRoute(candidate.Device);
                if (sourcePath is null || !StringComparer.OrdinalIgnoreCase.Equals(sourcePath,
                        GetInterfacePath(candidate.Device))) continue;
                if (pathMatch != IntPtr.Zero && pathMatch != candidate.Device) ambiguous = true;
                pathMatch = candidate.Device;
            }
            return !ambiguous && pathMatch != IntPtr.Zero && HasRawRoute(pathMatch);
        }
        return false;
    }

    private static bool HasRawRoute(IntPtr rawDevice)
    {
        var previous = SetThreadDpiAwarenessContext(PerMonitorV2);
        try
        {
            if (ResolveDisplay(rawDevice) is null) return false;
            using var device = LoadDevice(rawDevice);
            return device is not null;
        }
        finally
        {
            if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous);
        }
    }

    private static DisplayRoute? ResolveDisplay(IntPtr rawDevice)
    {
        if (GetPointerDevice(rawDevice, out var direct)
            && direct.Type == PointerDeviceTouch && direct.Device == rawDevice)
            return ReadDisplay(direct);

        var pointerDevices = EnumeratePointerDevices();
        foreach (var pointer in pointerDevices)
        {
            if (pointer.Type == PointerDeviceTouch && pointer.Device == rawDevice)
                return ReadDisplay(pointer);
        }

        // Windows does not document that the handle namespaces always coincide. A full HID interface
        // path identifies the top-level collection, including its instance and collection numbers.
        var path = GetInterfacePath(rawDevice);
        PointerDeviceInfo? matched = null;
        var ambiguous = false;
        if (path is not null)
        {
            foreach (var pointer in pointerDevices)
            {
                if (pointer.Type != PointerDeviceTouch || !StringComparer.OrdinalIgnoreCase.Equals(path,
                        GetInterfacePath(pointer.Device))) continue;
                if (matched.HasValue && matched.Value.Device != pointer.Device) ambiguous = true;
                matched = pointer;
            }
        }
        if (!ambiguous && matched is { } match) return ReadDisplay(match);

        // For an unresolved device, a physical desktop with one screen has no competing target.
        // Pointer enumeration order, VID/PID, cursor position and the primary flag are not identities.
        return TryGetOnlyDisplay(out var bounds) ? new DisplayRoute(bounds, 1) : null;
    }

    private static DisplayRoute? ReadDisplay(PointerDeviceInfo pointer)
    {
        if (pointer.Monitor == IntPtr.Zero || !TryGetMonitorBounds(pointer.Monitor, out var bounds))
            return TryGetOnlyDisplay(out var only) ? new DisplayRoute(only, pointer.Orientation) : null;

        // Accept a mapped extent only if it lies on the verified monitor in desktop coordinates.
        // The monitor bounds supply the correct origin when the API returns a local display rectangle.
        if (GetPointerDeviceRects(pointer.Device, out _, out var mapped) && mapped.IsValid && bounds.Contains(mapped))
            bounds = mapped;
        return new DisplayRoute(bounds, pointer.Orientation);
    }

    private static PointerDeviceInfo[] EnumeratePointerDevices()
    {
        // The count may change between calls when a digitizer is attached or removed.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            uint count = 0;
            if (!GetPointerDevices(ref count, null) || count is 0 or > 256) break;
            var devices = new PointerDeviceInfo[count];
            if (GetPointerDevices(ref count, devices) && count <= devices.Length)
            {
                if (count != devices.Length) Array.Resize(ref devices, (int)count);
                return devices;
            }
        }
        return Array.Empty<PointerDeviceInfo>();
    }

    private static string? GetInterfacePath(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return null;
        uint characters = 0;
        if (GetRawInputDeviceInfo(handle, RidiDeviceName, IntPtr.Zero, ref characters) != 0
            || characters is 0 or > 32_768) return null;
        var capacity = characters;
        var buffer = Marshal.AllocHGlobal(checked((int)capacity * sizeof(char)));
        try
        {
            var length = GetRawInputDeviceInfo(handle, RidiDeviceName, buffer, ref characters);
            if (length is 0 or uint.MaxValue || length > capacity) return null;
            return Marshal.PtrToStringUni(buffer, (int)length)?.TrimEnd('\0');
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static bool TryGetOnlyDisplay(out ScreenRect bounds)
    {
        bounds = default;
        // EnumDisplayMonitors can include mirroring-driver pseudo-monitors. SM_CMONITORS counts only
        // actual display monitors. Require both APIs to agree to avoid guessing during a topology change.
        if (GetSystemMetrics(80 /* SM_CMONITORS */) != 1) return false;
        var result = default(ScreenRect);
        var count = 0;
        var success = EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            count++;
            if (count == 1) TryGetMonitorBounds(monitor, out result);
            return true;
        }, IntPtr.Zero);
        bounds = result;
        return success && count == 1 && bounds.IsValid;
    }

    private static bool TryGetMonitorBounds(IntPtr monitor, out ScreenRect bounds)
    {
        var info = new NativeMonitorInfo { Size = (uint)Marshal.SizeOf<NativeMonitorInfo>() };
        var success = GetMonitorInfo(monitor, ref info);
        bounds = info.Monitor;
        return success && bounds.IsValid;
    }

    private const uint PointerDeviceTouch = 3;
    private static readonly IntPtr PerMonitorV2 = (IntPtr)(-4);

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ScreenRect(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Right - Left;
        public int Height => Bottom - Top;
        public bool IsValid => Width > 0 && Height > 0;
        public bool Contains(ScreenRect other) => other.Left >= Left && other.Top >= Top
            && other.Right <= Right && other.Bottom <= Bottom;
    }

    // WCHAR productString[520] is inline. An opaque UTF-16 field preserves its size without marshaling strings.
    [StructLayout(LayoutKind.Sequential)]
    private struct PointerDeviceInfo
    {
        public uint Orientation;
        public IntPtr Device;
        public uint Type;
        public IntPtr Monitor;
        public uint StartingCursorId;
        public ushort MaxActiveContacts;
        public ProductString Product;
    }

    [StructLayout(LayoutKind.Sequential, Size = 1040)]
    private struct ProductString { private ushort _alignment; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMonitorInfo
    {
        public uint Size;
        public ScreenRect Monitor, Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawDeviceEntry
    {
        public IntPtr Device;
        public uint Type;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputDeviceList([Out] RawDeviceEntry[]? devices, ref uint count, uint entrySize);
    [DllImport("user32.dll")]
    private static extern bool GetPointerDevice(IntPtr device, out PointerDeviceInfo info);
    [DllImport("user32.dll")]
    private static extern bool GetPointerDevices(ref uint count, [Out] PointerDeviceInfo[]? devices);
    [DllImport("user32.dll")]
    private static extern bool GetPointerDeviceRects(IntPtr device, out ScreenRect deviceRect, out ScreenRect displayRect);
    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", ExactSpelling = true)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref NativeMonitorInfo info);
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
