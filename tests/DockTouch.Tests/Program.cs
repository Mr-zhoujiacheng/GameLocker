using System.Runtime.InteropServices;
namespace GameLocker.Services;
internal static class DebugLog { internal static void Write(string value) => Console.WriteLine(value); }
internal static class DockPreviewHost { internal static bool OwnsWindow(nint hwnd) => false; }
internal static partial class TouchInputHook
{
    private static void Check(bool result, string name)
    {
        if (!result) throw new Exception($"FAIL: {name}");
        Console.WriteLine($"PASS: {name}");
    }
    private static TouchDevice MakeDevice(uint orientation, ScreenRect bounds) => new TouchDevice(IntPtr.Zero, default, new(), 0, 0)
    { MappingResolved = true, Route = new(bounds, orientation) };
    [DllImport("hid.dll")]
    private static extern int HidP_InitializeReportForID(int type, byte id, IntPtr pp, IntPtr report, uint size);
    [DllImport("hid.dll")]
    private static extern int HidP_SetUsages(int type, ushort page, ushort link, ushort[] usages, ref uint count, IntPtr pp, IntPtr report, uint size);
    [DllImport("hid.dll")]
    private static extern int HidP_SetUsageValue(int type, ushort page, ushort link, ushort usage, uint value, IntPtr pp, IntPtr report, uint size);
    private static void VerifyNativeReport(IntPtr handle)
    {
        uint ppSize = 0;
        GetRawInputDeviceInfo(handle, RidiPreparsedData, IntPtr.Zero, ref ppSize);
        var pp = Marshal.AllocHGlobal((int)ppSize);
        try
        {
            Check(GetRawInputDeviceInfo(handle, RidiPreparsedData, pp, ref ppSize) != uint.MaxValue && HidP_GetCaps(pp, out _) == HidpSuccess, "native preparsed data");
            HidP_GetCaps(pp, out var caps);
            var buttonCount = caps.InputButtons;
            var buttons = new HidButtonCaps[buttonCount];
            Check(HidP_GetButtonCaps(0, buttons, ref buttonCount, pp) == HidpSuccess, "native button caps");
            var tip = buttons.First(b => b.Page == UsagePageDigitizer && b.Contains(UsageTipSwitch));
            var valuesCount = caps.InputValues;
            var values = new HidValueCaps[valuesCount];
            Check(HidP_GetValueCaps(0, values, ref valuesCount, pp) == HidpSuccess, "native value caps");
            var report = Marshal.AllocHGlobal(caps.InputLength);
            try
            {
                Check(HidP_InitializeReportForID(0, tip.ReportId, pp, report, caps.InputLength) == HidpSuccess, "initialize report using native descriptor");
                uint count = 1;
                Check(HidP_SetUsages(0, tip.Page, tip.Collection, new[]{UsageTipSwitch}, ref count, pp, report, caps.InputLength) == HidpSuccess, "set tip in native HID report");
                foreach (var id in new[]{UsageX, UsageY})
                {
                    var axis = values.First(v => v.ReportId == tip.ReportId && v.Collection == tip.Collection && v.Page == UsagePageDesktop && v.Contains(id));
                    Check(HidP_SetUsageValue(0, axis.Page, axis.Collection, id, (uint)axis.LogicalMax, pp, report, caps.InputLength) == HidpSuccess, $"set axis {id} in native HID report");
                }
                using var device = LoadDevice(handle)!;
                Check(device.TryReadReport(report, caps.InputLength, out _, out _) && device.ReportContacts.Any(c => c.Tip && c.X == 1 && c.Y == 1), "decode actual descriptor's synthesized report");
            }
            finally { Marshal.FreeHGlobal(report); }
        }
        finally { Marshal.FreeHGlobal(pp); }
    }
    private static async Task VerifyActivationQueueAsync()
    {
        var queue = new DockActivationQueue();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var previousCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = queue.RunAsync(async token =>
        {
            using var registration = token.Register(() => previousCancelled.TrySetResult());
            entered.SetResult();
            await release.Task;
            token.ThrowIfCancellationRequested();
        });
        var timeout = TimeSpan.FromSeconds(5);
        await entered.Task.WaitAsync(timeout);

        int superseded = 0, latest = 0;
        var actions = Enumerable.Range(0, 50).Select(_ => queue.RunAsync(_ =>
        {
            Interlocked.Increment(ref superseded);
            return Task.CompletedTask;
        })).ToArray();
        var last = queue.RunAsync(_ =>
        {
            Interlocked.Increment(ref latest);
            return Task.CompletedTask;
        });
        await previousCancelled.Task.WaitAsync(timeout);
        Check(latest == 0, "the latest activation waits for the running action to unwind");
        release.SetResult();
        await Task.WhenAll(actions.Append(first).Append(last)).WaitAsync(timeout);
        Check(superseded == 0 && latest == 1, "50 superseded clicks cannot run ahead of the latest activation");

        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = queue.RunAsync(async token =>
        {
            running.SetResult();
            await Task.Delay(Timeout.Infinite, token);
        });
        await running.Task.WaitAsync(timeout);
        queue.Cancel();
        await cancelled.WaitAsync(timeout);
        await queue.RunAsync(_ => { latest++; return Task.CompletedTask; }).WaitAsync(timeout);
        Check(latest == 2, "a non-window click can cancel pending activation without disabling later clicks");
    }

    private static async Task Main(string[] args)
    {
        await VerifyActivationQueueAsync();
        var gesture = new DockTouchGesture();
        gesture.Begin(-1250, 300, 2);
        Check(!gesture.Update(-1230, 300), "small movement at 200% DPI remains a tap candidate");
        Check(gesture.Update(-1226, 300), "scaled boundary starts a drag");
        Check(gesture.Update(-1250, 300), "dragging back to the starting point cannot trigger a tap");
        gesture.Cancel();
        Check(!gesture.Update(-1100, 300), "cancelled contact cannot continue dragging");
        gesture.Begin(100, 100, 1);
        Check(gesture.Update(100, 125), "release-only movement can start a drag");
        Check(DockInputHook.IsPromotedTouch((nint)unchecked((int)0xFF5157A3)), "recognize touch source marker and contact ID bits");
        Check(!DockInputHook.IsPromotedTouch((nint)unchecked((int)0xFF515703)), "pen stays on the ordinary input path");
        Check(!DockInputHook.IsPromotedTouch(0), "ordinary mouse is not promoted touch");

        Check(SetThreadDpiAwarenessContext(PerMonitorV2) != IntPtr.Zero, "set PMv2");
        var pointers = EnumeratePointerDevices();
        Console.WriteLine($"Pointer devices: {pointers.Length}, touch devices: {pointers.Count(p => p.Type == PointerDeviceTouch)}, displays: {GetSystemMetrics(80)}");
        Check(Marshal.SizeOf<PointerDeviceInfo>() == 1080 && Marshal.SizeOf<ScreenRect>() == 16 && Marshal.SizeOf<HidCaps>() == 64 && Marshal.SizeOf<HidValueCaps>() == 72, "x64 native layout");
        Start();
        Check(SpinWait.SpinUntil(() => _rawRegistered, 2000), "sink registration");
        if (args.Contains("--native-device"))
        {
            foreach (var p in pointers.Where(p => p.Type == PointerDeviceTouch && CanRoutePointerDevice(p.Device)))
            {
                if (GetInterfacePath(p.Device) is not null) VerifyNativeReport(p.Device);
                var route = ResolveDisplay(p.Device);
                Check(route is { Bounds.IsValid: true }, "verified Windows touchscreen has valid display bounds");
                Console.WriteLine($"Windows route: {route}");
            }
        }
        Stop();
        Check(!_rawRegistered, "sink cleanup");
        var left = new ScreenRect(-1920, -100, 0, 980);
        Check(new DisplayRoute(left, 1).Map(1, 1) == (-1, 979), "negative origin and inclusive lower-right pixel");
        Check(new DisplayRoute(left, 2).Map(0, 0) == (-1, -100), "rotation 90 degrees");
        Check(new DisplayRoute(left, 3).Map(0, 0) == (-1, 979), "rotation 180 degrees");
        Check(new DisplayRoute(left, 4).Map(0, 0) == (-1920, 979), "rotation 270 degrees");
        using var a = MakeDevice(1, left);
        using var b = MakeDevice(1, new(0, 0, 2560, 1600));
        var events = new List<string>();
        Down += (x, y) => events.Add($"D:{x},{y}");
        Move += (x, y) => events.Add($"M:{x},{y}");
        Up += (x, y) => events.Add($"U:{x},{y}");
        Cancelled += () => events.Add("C");
        void Report(IntPtr handle, TouchDevice device, int? count, long now, params Contact[] slots)
        {
            device.ReportContacts.Clear();
            device.ReportContacts.AddRange(slots);
            AcceptReport(handle, device, count, false, now);
        }
        var ha = (IntPtr)1;
        var hb = (IntPtr)2;
        Report(ha, a, 2, 100, new Contact(42, true, 0, 0));
        Check(events.Count == 0, "wait for hybrid continuation");
        Report(ha, a, 0, 101, new Contact(43, true, 1, 1));
        Check(events.SequenceEqual(new[]{"D:-1920,-100"}), "hybrid first contact on left display");
        Report(hb, b, 1, 102, new Contact(42, true, 1, 1));
        Report(ha, a, 2, 103, new Contact(43, true, 1, 1), new Contact(42, true, 1, 0));
        Report(ha, a, 2, 104, new Contact(42, false, null, null), new Contact(43, true, 0, 0));
        Report(hb, b, 1, 105, new Contact(42, true, .5, .5));
        Check(events.SequenceEqual(new[]{"D:-1920,-100", "M:-1,-100", "U:-1,-100"}), "ID stable across slot changes and devices; held contact not promoted");
        Report(hb, b, 0, 106, new Contact(0, false, null, null));
        Report(hb, b, 1, 107, new Contact(42, true, 1, 1));
        Report(hb, b, 2, 108, new Contact(42, true, 1, 1));
        ExpireFrame(hb, b, 358);
        Check(events.TakeLast(2).SequenceEqual(new[]{"D:2559,1599", "C"}), "incomplete frame cancels right-display gesture without Up");
        Report(hb, b, 1, 359, new Contact(42, true, .5, .5));
        Check(events.Last() == "C", "same held contact remains suppressed after loss");
        Report(hb, b, 1, 360, new Contact(42, false, null, null));
        Report(hb, b, null, 361, new Contact(45, true, 0, 0));
        Report(hb, b, null, 362, new Contact(46, true, 1, 1));
        Report(hb, b, null, 363, new Contact(45, false, null, null));
        Check(events.TakeLast(2).SequenceEqual(new[]{"D:0,0", "U:0,0"}), "legacy serial updates with no contact count");
        Report(ha, a, 1, 364, new Contact(50, true, 0, 0));
        Report(ha, a, 1, 365, new Contact(50, false, null, null, Confident: false));
        Check(events.TakeLast(2).SequenceEqual(new[]{"D:-1920,-100", "C"}), "confidence rejection cancels release gesture");
        Report(ha, a, 1, 366, new Contact(51, true, 0, 0));
        Report(ha, a, 1, 367, new Contact(51, false, 1, 1));
        Check(events.TakeLast(2).SequenceEqual(new[]{"D:-1920,-100", "U:-1,979"}), "final release position without a move event");
        Report(ha, a, 1, 368, new Contact(52, true, 1, 1));
        Report(ha, a, 1, 369, new Contact(52, false, 0, 0));
        Check(events.TakeLast(2).SequenceEqual(new[]{"D:-1,979", "U:-1,979"}), "zero filler on tip-off keeps last position");
    }
}
