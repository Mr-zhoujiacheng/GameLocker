using System.Runtime.InteropServices;

namespace GameLocker.Services;

/// <summary>底栏和边缘手势共用的全局触摸输入通道。每个进程只登记一个触摸屏原始输入窗口。</summary>
internal static partial class TouchInputHook
{
    /// <summary>首触点按下（屏幕物理像素）。</summary>
    public static event Action<int, int>? Down;
    /// <summary>同一触点移动（屏幕物理像素）。</summary>
    public static event Action<int, int>? Move;
    /// <summary>同一触点抬起（屏幕物理像素）。</summary>
    public static event Action<int, int>? Up;
    /// <summary>当前触点丢失。取消手势而不将其视为一次抬手或点击。</summary>
    public static event Action? Cancelled;

    private const uint WmInput = 0x00FF;
    private const uint WmInputDeviceChange = 0x00FE;
    private const uint WmPointerDeviceChange = 0x0238;
    private const uint WmDisplayChange = 0x007E;
    private const uint WmTimer = 0x0113;
    private const uint WmQuit = 0x0012;
    /// <summary>别处确认这次点击是新的一次接触：让 sink 线程丢掉可能挂着的旧接触。</summary>
    private const uint WmAbandonOwner = 0x8000 + 0x21;
    private const uint RidevRemove = 0x00000001;
    private const uint RidevInputSink = 0x00000100;
    private const uint RidevDevNotify = 0x00002000;
    private const uint RidInput = 0x10000003;
    private const uint RimTypeHid = 2;
    private const long GidcRemoval = 2;
    private const uint FrameTimerInterval = 100;
    private const long IncompleteFrameTimeout = 250;
    private const int MaxRawInputBytes = 1_048_576;
    private static readonly uint RawHeaderSize = (uint)Marshal.SizeOf<RawInputHeader>();
    private static readonly object StartGate = new();
    private static readonly string SinkClassName = $"GLDockTouchSink_{Guid.NewGuid():N}";
    private static readonly WndProcDelegate SinkProc = SinkWndProc;
    private static Thread? _thread;
    private static volatile bool _running;
    private static volatile uint _threadId;

    // The following state is confined to the sink thread.
    private static IntPtr _sink, _rawBuffer;
    private static uint _rawCapacity;
    private static bool _classRegistered;
    private static volatile bool _rawRegistered;
    private static UIntPtr _frameTimer;
    private static readonly Dictionary<IntPtr, TouchDevice?> Devices = new();
    private static ContactOwner? _owner;
    private static (int X, int Y) _last;
    private static int _logCount;

    private readonly record struct ContactOwner(IntPtr Device, long Id);

    public static void Start()
    {
        lock (StartGate)
        {
            if (_thread?.IsAlive == true) return;
            _running = true;
            var thread = new Thread(Run) { IsBackground = true, Name = "TouchInputSink" };
            thread.SetApartmentState(ApartmentState.MTA);
            _thread = thread;
            thread.Start();
        }
    }

    public static void Stop()
    {
        Thread? thread;
        lock (StartGate)
        {
            _running = false;
            thread = _thread;
            var id = _threadId;
            if (id != 0) PostThreadMessage(id, WmQuit, IntPtr.Zero, IntPtr.Zero);
        }
        if (thread is not null && thread != Thread.CurrentThread) thread.Join(2000);
    }

    private static void Run()
    {
        try
        {
            // Use physical coordinates even if the hosting thread/process changes its DPI context.
            SetThreadDpiAwarenessContext(PerMonitorV2);
            // Create the message queue before publishing the thread ID to Stop().
            PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
            _threadId = GetCurrentThreadId();
            if (!_running) return;
            CreateSink();
            int status;
            while (_running && (status = GetMessage(out var msg, IntPtr.Zero, 0, 0)) != 0)
            {
                if (status < 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        catch (Exception ex) { Log("触摸 sink 失败：" + ex.Message); }
        finally
        {
            CancelOwner();
            Cleanup();
            _threadId = 0;
            _running = false;
        }
    }

    private static void CreateSink()
    {
        var instance = GetModuleHandle(null);
        var cls = new WindowClass
        {
            Size = (uint)Marshal.SizeOf<WindowClass>(),
            WndProc = Marshal.GetFunctionPointerForDelegate(SinkProc),
            Instance = instance,
            ClassName = SinkClassName
        };
        if (RegisterClassEx(ref cls) == 0)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        _classRegistered = true;

        const int wsExToolWindow = 0x00000080, wsExNoActivate = 0x08000000;
        const int wsPopup = unchecked((int)0x80000000);
        _sink = CreateWindowEx(wsExToolWindow | wsExNoActivate, SinkClassName, "", wsPopup,
            -32000, -32000, 1, 1, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (_sink == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        ShowWindow(_sink, 4 /* SW_SHOWNOACTIVATE */);

        if (!RegisterTouch(RidevInputSink | RidevDevNotify, _sink))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        _rawRegistered = true;
        if (!RegisterPointerDeviceNotifications(_sink, false)) Log("无法注册触摸设备映射变更通知");
        _frameTimer = SetTimer(_sink, (UIntPtr)1, FrameTimerInterval, IntPtr.Zero);
        Log($"shared touch sink registered hwnd=0x{_sink.ToInt64():X}");
    }

    private static bool RegisterTouch(uint flags, IntPtr target) => RegisterRawInputDevices(
        [new RawInputDevice { Page = UsagePageDigitizer, Usage = UsageTouchScreen, Flags = flags, Target = target }],
        1, (uint)Marshal.SizeOf<RawInputDevice>());

    private static void Cleanup()
    {
        foreach (var device in Devices.Values) device?.Dispose();
        Devices.Clear();
        if (_rawBuffer != IntPtr.Zero) Marshal.FreeHGlobal(_rawBuffer);
        _rawBuffer = IntPtr.Zero;
        _rawCapacity = 0;
        if (_rawRegistered) RegisterTouch(RidevRemove, IntPtr.Zero);
        _rawRegistered = false;
        InvalidatePointerRouting();
        if (_sink != IntPtr.Zero)
        {
            if (_frameTimer != UIntPtr.Zero) KillTimer(_sink, _frameTimer);
            DestroyWindow(_sink);
            _sink = IntPtr.Zero;
        }
        _frameTimer = UIntPtr.Zero;
        if (_classRegistered) UnregisterClass(SinkClassName, GetModuleHandle(null));
        _classRegistered = false;
    }

    private static IntPtr SinkWndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (_running)
        {
            try
            {
                switch (message)
                {
                    case WmInput:
                        ParseRawInput(lParam);
                        break;
                    case WmInputDeviceChange:
                        if (wParam.ToInt64() == GidcRemoval)
                        {
                            if (Devices.Remove(lParam, out var removed)) removed?.Dispose();
                            if (_owner is { } owner && owner.Device == lParam) CancelOwner();
                        }
                        else if (Devices.TryGetValue(lParam, out var device) && device is null)
                            Devices.Remove(lParam);
                        InvalidatePointerRouting();
                        ForgetUnresolvedRoutes();
                        return IntPtr.Zero;
                    case WmPointerDeviceChange:
                    case WmDisplayChange:
                        InvalidatePointerRouting();
                        CancelOwner();
                        foreach (var current in Devices.Values)
                        {
                            if (current is null) continue;
                            // Preserve IDs for held fingers so a remap cannot masquerade as a fresh Down.
                            DiscardPendingFrame(current);
                            current.MappingResolved = false;
                            current.Route = null;
                        }
                        break;
                    case WmTimer when unchecked((ulong)wParam.ToInt64()) == _frameTimer.ToUInt64():
                        var now = Environment.TickCount64;
                        foreach (var (handle, current) in Devices)
                            if (current is not null) ExpireFrame(handle, current, now);
                        return IntPtr.Zero;
                    case WmAbandonOwner:
                        CancelOwner();
                        return IntPtr.Zero;
                }
            }
            catch (Exception ex)
            {
                if (_owner is { } owner && Devices.TryGetValue(owner.Device, out var active) && active is not null)
                    DiscardPendingFrame(active);
                CancelOwner();
                Log("触摸解析异常：" + ex.GetType().Name + ": " + ex.Message);
            }
        }
        // Win32 requires DefWindowProc for foreground RIM_INPUT so it can clean up the message.
        return message == WmInput && (wParam.ToInt64() & 0xff) != 0
            ? IntPtr.Zero : DefWindowProc(hwnd, message, wParam, lParam);
    }

    private static void ForgetUnresolvedRoutes()
    {
        foreach (var device in Devices.Values)
            if (device is not null && device.Route is null) device.MappingResolved = false;
    }

    private static void ParseRawInput(IntPtr input)
    {
        uint size = 0;
        var dataOffset = RawHeaderSize + 8;
        if (GetRawInputData(input, RidInput, IntPtr.Zero, ref size, RawHeaderSize) != 0
            || size < dataOffset || size > MaxRawInputBytes) return;
        if (size > _rawCapacity)
        {
            var capacity = Math.Max(size, Math.Min((uint)MaxRawInputBytes, Math.Max(4096, _rawCapacity * 2)));
            var buffer = Marshal.AllocHGlobal((int)capacity);
            if (_rawBuffer != IntPtr.Zero) Marshal.FreeHGlobal(_rawBuffer);
            _rawBuffer = buffer;
            _rawCapacity = capacity;
        }
        if (GetRawInputData(input, RidInput, _rawBuffer, ref size, RawHeaderSize) != size) return;
        var header = Marshal.PtrToStructure<RawInputHeader>(_rawBuffer);
        if (header.Type != RimTypeHid || header.Device == IntPtr.Zero) return;
        var bytesPerReport = Marshal.ReadInt32(_rawBuffer, (int)RawHeaderSize);
        var reportCount = Marshal.ReadInt32(_rawBuffer, (int)RawHeaderSize + 4);
        if (bytesPerReport <= 0 || reportCount <= 0 || dataOffset + (long)bytesPerReport * reportCount > size)
        {
            if (Devices.TryGetValue(header.Device, out var damaged) && damaged is not null)
                LoseContact(header.Device, damaged);
            return;
        }

        if (!Devices.TryGetValue(header.Device, out var device))
        {
            device = LoadDevice(header.Device);
            Devices.Add(header.Device, device);
            if (device is null) Log($"无法读取触摸设备描述符 0x{header.Device.ToInt64():X}");
        }
        if (device is null) return;

        var report = _rawBuffer + (int)dataOffset;
        for (var i = 0; i < reportCount; i++, report += bytesPerReport)
        {
            if (!_running) return;
            try
            {
                if (device.TryReadReport(report, (uint)bytesPerReport, out var count, out var snapshot))
                    AcceptReport(header.Device, device, count, snapshot, Environment.TickCount64);
            }
            catch (InvalidDataException ex)
            {
                LoseContact(header.Device, device);
                Log(ex.Message);
            }
        }
    }

    private static void AcceptReport(IntPtr handle, TouchDevice device, int? count, bool snapshot, long now)
    {
        ExpireFrame(handle, device, now);
        if (count is > 0)
        {
            // A nonzero count begins a complete frame. It includes explicit tip-off records.
            if (device.ExpectedContacts != 0) LoseContact(handle, device);
            device.ExpectedContacts = count.Value;
            device.FrameStarted = now;
        }
        if (device.ExpectedContacts != 0)
        {
            // In hybrid mode continuation packets advertise zero (or omit the count).
            var take = Math.Min(device.ExpectedContacts - device.Frame.Count, device.ReportContacts.Count);
            for (var i = 0; i < take; i++) device.Frame.Add(device.ReportContacts[i]);
            if (device.Frame.Count < device.ExpectedContacts) return;
            device.ExpectedContacts = 0;
            if (device.Frame.Any(contact => contact.Id == long.MinValue)
                || device.Frame.Select(contact => contact.Id).Distinct().Count() != device.Frame.Count)
            {
                LoseContact(handle, device);
                return;
            }
            ProcessContacts(handle, device, device.Frame, snapshot: true, emptyFrame: false);
            device.Frame.Clear();
        }
        else if (count == 0)
        {
            // Some descriptors send an empty frame on lift without an explicit tip-off slot.
            // Nonempty zero-count packets without a pending frame may be orphaned continuations.
            if (device.ReportContacts.Any(contact => contact.Tip)) return;
            ProcessContacts(handle, device, device.Frame, snapshot: true, emptyFrame: true);
        }
        else
        {
            // Legacy serial descriptors without Contact Count carry one contact update at a time.
            ProcessContacts(handle, device, device.ReportContacts, snapshot, emptyFrame: false);
        }
    }

    private static void ProcessContacts(IntPtr handle, TouchDevice device, List<Contact> contacts, bool snapshot,
        bool emptyFrame)
    {
        var hadOwner = _owner.HasValue;
        if (_owner is { } owner && owner.Device == handle)
        {
            var index = contacts.FindIndex(contact => contact.Id == owner.Id);
            if (index >= 0)
            {
                var contact = contacts[index];
                if (!contact.Confident) CancelOwner();
                else if (!contact.Tip)
                {
                    // Some legacy descriptors zero both axes on tip-off. Preserve the last point
                    // in that case. A valid final position otherwise belongs to Up itself.
                    if (contact.X is { } upX && contact.Y is { } upY && (upX != 0 || upY != 0)
                        && device.Route is { } upRoute)
                        _last = upRoute.Map(upX, upY);
                    ReleaseOwner();
                }
                else if (contact.X is { } x && contact.Y is { } y && device.Route is { } route)
                {
                    var point = route.Map(x, y);
                    if (point != _last)
                    {
                        _last = point;
                        Invoke(Move, point.X, point.Y);
                    }
                }
                else CancelOwner();
            }
            else if (emptyFrame) ReleaseOwner();
            else if (snapshot) CancelOwner();
        }

        // Never transfer a gesture to a contact already held on either screen. Only new contacts
        // can become the first contact, and a frame ending the previous gesture does not start another.
        if (!hadOwner && !emptyFrame)
        {
            foreach (var contact in contacts)
            {
                if (!contact.Tip || !contact.Confident || contact.Id == long.MinValue || device.ActiveContacts.Contains(contact.Id)
                    || contact.X is not { } x || contact.Y is not { } y) continue;
                if (!device.MappingResolved)
                {
                    device.Route = ResolveDisplay(handle);
                    device.MappingResolved = true;
                    if (device.Route is null) Log($"无法确认触摸设备 0x{handle.ToInt64():X} 对应的显示器");
                }
                if (device.Route is not { } route) break;
                _last = route.Map(x, y);
                _owner = new ContactOwner(handle, contact.Id);
                Invoke(Down, _last.X, _last.Y);
                break;
            }
        }
        if (snapshot) device.ActiveContacts.Clear();
        foreach (var contact in contacts)
        {
            if (contact.Id == long.MinValue) continue;
            if (contact.Tip) device.ActiveContacts.Add(contact.Id);
            else device.ActiveContacts.Remove(contact.Id);
        }
    }

    private static void ExpireFrame(IntPtr handle, TouchDevice device, long now)
    {
        if (device.ExpectedContacts != 0 && now - device.FrameStarted >= IncompleteFrameTimeout)
            LoseContact(handle, device);
    }

    private static void LoseContact(IntPtr handle, TouchDevice device)
    {
        DiscardPendingFrame(device);
        if (_owner is { } owner && owner.Device == handle) CancelOwner();
    }

    private static void DiscardPendingFrame(TouchDevice device)
    {
        device.ExpectedContacts = 0;
        device.Frame.Clear();
    }

    private static void ReleaseOwner()
    {
        _owner = null;
        Invoke(Up, _last.X, _last.Y);
    }

    private static void CancelOwner()
    {
        if (_owner is null) return;
        _owner = null;
        if (Cancelled is not { } handlers) return;
        foreach (Action handler in handlers.GetInvocationList())
        {
            try { handler(); }
            catch (Exception ex) { Log("触摸取消回调异常：" + ex.Message); }
        }
    }

    /// <summary>
    /// 另一条输入通道（触摸提升出来的鼠标消息）已经确认这是新的一次点击：
    /// 放弃还挂着的旧接触。抬起报告在前台切换时可能整个丢掉，若不放弃，
    /// HID 侧会把后面每一次点击都当成"同一根手指还在动"，表现为点图标一直没反应。
    /// 接触状态只属于 sink 线程，这里投递消息让它自己去清。
    /// </summary>
    internal static void AbandonOwner()
    {
        var sink = _sink;
        if (sink != IntPtr.Zero && _running) PostMessage(sink, WmAbandonOwner, IntPtr.Zero, IntPtr.Zero);
    }

    private static void Invoke(Action<int, int>? handlers, int x, int y)
    {
        if (handlers is null) return;
        foreach (Action<int, int> handler in handlers.GetInvocationList())
        {
            try { handler(x, y); }
            catch (Exception ex) { Log("触摸回调异常：" + ex.Message); }
        }
    }

    private static void Log(string text)
    {
        if (_logCount++ >= 40) return;
        try { DebugLog.Write("[触摸] " + text); } catch { }
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GameLocker");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "touch.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {text}{Environment.NewLine}");
        }
        catch { }
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort Page, Usage;
        public uint Flags;
        public IntPtr Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint Type, Size;
        public IntPtr Device, WParam;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Size, Style;
        public IntPtr WndProc;
        public int ClassExtra, WindowExtra;
        public IntPtr Instance, Icon, Cursor, Background;
        public string? MenuName, ClassName;
        public IntPtr SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public IntPtr Window;
        public uint Id;
        public IntPtr WParam, LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WindowClass windowClass);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool UnregisterClass(string className, IntPtr instance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName,
        int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetMessage(out Message message, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PeekMessage(out Message message, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DispatchMessage(ref Message message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostThreadMessage(uint thread, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    private static extern bool RegisterPointerDeviceNotifications(IntPtr hwnd, bool notifyRange);
    [DllImport("user32.dll")]
    private static extern UIntPtr SetTimer(IntPtr hwnd, UIntPtr id, uint milliseconds, IntPtr callback);
    [DllImport("user32.dll")]
    private static extern bool KillTimer(IntPtr hwnd, UIntPtr id);
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RawInputDevice[] devices, uint count, uint size);
    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(IntPtr input, uint command, IntPtr data, ref uint size, uint headerSize);
}
