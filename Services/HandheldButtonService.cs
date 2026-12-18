using Microsoft.Win32;
using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;

namespace GameLocker.Services;

/// <summary>
/// 掌机专用按键统一监听服务：支持通过 Raw Input HID（无需管理员权限）与厂商 WMI 事件监听
/// ROG Ally / Ally X、MSI Claw、GPD、一号本（OneXPlayer）、联想拯救者（Legion Go）、AYANEO 等掌机的专用按键。
/// </summary>
internal sealed class HandheldButtonService : IDisposable
{
    internal const string MsiClawLeftId = "msi:claw-left";
    internal const string MsiClawRightId = "msi:claw-right";

    private const uint WM_INPUT = 0x00FF;
    private const uint WM_QUIT = 0x0012;
    private const uint RIM_TYPEHID = 2;
    private const uint RID_INPUT = 0x10000003;
    private const uint RIDI_DEVICEINFO = 0x2000000B;
    private const uint RIDEV_INPUTSINK = 0x00000100;
    private const uint RIDEV_REMOVE = 0x00000001;
    private const ushort PageConsumer = 0x000C;
    private const ushort UsageConsumerControl = 0x0001;
    private const ushort PageAsusVendor = 0xFF31;
    private const uint VidAsus = 0x0B05;

    private static readonly HashSet<uint> HandheldVendorIds =
    [
        0x0B05, // ASUS / ROG Ally / Ally X
        0x0DB0, // MSI Claw
        0x1462, // MSI
        0x2F24, // GPD / OneXPlayer / AYANEO
        0x0483, // STMicroelectronics (GPD / OneXPlayer / AYANEO)
        0x1A86, // QinHeng (OneXPlayer)
        0x2563, // ShanWan (OneXPlayer / GPD)
        0x10C4, // Silicon Labs (OneXPlayer)
        0x17EF, // Lenovo Legion Go
        0x2DC8  // 8BitDo / handheld controllers
    ];

    // 常规媒体/音量/亮度键不作为掌机专用键触发，避免日常调音量/亮度误触。
    private static readonly HashSet<ushort> IgnoredConsumerUsages =
    [
        0x0000,
        0x006F, 0x0070, // Brightness Up / Down
        0x00B5, 0x00B6, 0x00B7, 0x00CD, // Scan Next / Prev / Stop / Play-Pause
        0x00E2, 0x00E9, 0x00EA // Mute / Volume Up / Volume Down
    ];

    internal static readonly string Model = ReadModel();
    internal static readonly string DetectedBrand = DetectBrand();

    private static string ReadModel()
    {
        try { return Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName", "") as string ?? ""; }
        catch { return ""; }
    }
    internal static readonly bool IsMsiClawHardware = DetectedBrand == "MSI Claw";

    private readonly object _gate = new();
    private readonly Dictionary<string, long> _debounce = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<nint, DeviceState> _devices = [];
    private readonly HashSet<(uint Vid, uint Pid, ushort Page)> _boundEndpoints = [];
    private volatile bool _running;
    private volatile bool _disposed;
    private volatile bool _wantsActive;
    private volatile bool _wantsMsiWmi;
    private Action<string>? _captureCallback;
    private Thread? _hidThread;
    private uint _hidThreadId;
    private nint _hwnd;
    private WndProc? _wndProc;
    private readonly string _className = $"GLHandheldBtn_{Guid.NewGuid():N}";
    private CancellationTokenSource? _msiWmiCts;

    internal event Action<string>? ButtonPressed;
    internal event Action<string, GamepadButtons, bool>? BackChanged;
    private CancellationTokenSource? _profileRead;
    private nint _profileDevice;
    private long _lastProfileProbeMs;

    private sealed class DeviceState
    {
        public uint VendorId;
        public uint ProductId;
        public ushort UsagePage;
        public ushort Usage;
        public HandheldBackReports.Protocol Protocol;
        public GamepadButtons Held;
        public byte[]? LastPayload;
        public long WindowStartMs;
        public int WindowCount;
        public bool Noisy;
    }

    internal static bool IsMsiClawLeft(string? id) =>
        string.Equals(id, MsiClawLeftId, StringComparison.OrdinalIgnoreCase);

    internal static bool IsMsiClawRight(string? id) =>
        string.Equals(id, MsiClawRightId, StringComparison.OrdinalIgnoreCase);

    internal static bool IsMsiClawButton(string? id) =>
        id is { Length: > 0 } && id.StartsWith("msi:", StringComparison.OrdinalIgnoreCase);

    internal static bool IsMsiVendorHidNoise(uint vid, ushort usagePage) =>
        usagePage >= 0xFF00 && vid is 0x0DB0 or 0x1462;

    internal static bool IsMsiVendorHidId(string? id) =>
        TryParseHidId(id, out var vid, out _, out var page, out _) && IsMsiVendorHidNoise(vid, page);

    internal static bool IsValidId(string? id) =>
        !string.IsNullOrWhiteSpace(id) &&
        (id.Equals(MsiClawLeftId, StringComparison.OrdinalIgnoreCase)
            || id.Equals(MsiClawRightId, StringComparison.OrdinalIgnoreCase)
            || TryParseHidId(id, out _, out _, out _, out _));

    internal static string FormatHidId(uint vid, uint pid, ushort usagePage, ushort code) =>
        $"hid:{vid:X4}:{pid:X4}:{usagePage:X4}:{code:X4}";

    internal static bool TryParseHidId(string? id, out uint vid, out uint pid, out ushort usagePage, out ushort code)
    {
        vid = pid = 0;
        usagePage = code = 0;
        if (string.IsNullOrWhiteSpace(id) || !id.StartsWith("hid:", StringComparison.OrdinalIgnoreCase))
            return false;
        var parts = id.Split(':');
        return parts.Length == 5
            && uint.TryParse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out vid)
            && uint.TryParse(parts[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out pid)
            && ushort.TryParse(parts[3], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out usagePage)
            && ushort.TryParse(parts[4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code);
    }

    internal static string Describe(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "未设置";
        if (id.Equals(MsiClawLeftId, StringComparison.OrdinalIgnoreCase)) return "MSI Claw 左键";
        if (id.Equals(MsiClawRightId, StringComparison.OrdinalIgnoreCase)) return "MSI Claw 右键";
        if (TryParseHidId(id, out var vid, out _, out var page, out var code))
        {
            if (vid == VidAsus && page == PageAsusVendor)
            {
                return code switch
                {
                    0x0038 => "ROG 奥创键",
                    0x00A6 => "ROG 控制中心键",
                    0x00A5 => "ROG 专用键 0xA5",
                    0x00A4 => "ROG 专用键 0xA4",
                    _ => $"ROG 专用键 0x{code:X2}"
                };
            }
            var brand = BrandForVendor(vid);
            if (page == PageConsumer)
            {
                return code switch
                {
                    0x0040 => $"{brand}菜单键",
                    0x0223 => $"{brand}主页键",
                    0x0183 => $"{brand}媒体键",
                    0x0192 or 0x0194 or 0x019E => $"{brand}功能键",
                    _ => $"{brand}快捷键 0x{code:X2}"
                };
            }
            return $"{brand}专用键 0x{code:X2}";
        }
        return id;
    }

    internal static string BrandForVendor(uint vid) => vid switch
    {
        0x0B05 => "ROG ",
        0x0DB0 or 0x1462 => "MSI ",
        0x17EF => "拯救者 ",
        0x1A86 or 0x10C4 => DetectedBrand is { Length: > 0 } b ? b + " " : "一号本 ",
        0x2F24 or 0x0483 or 0x2563 => DetectedBrand is { Length: > 0 } b ? b + " " : "掌机 ",
        _ => DetectedBrand is { Length: > 0 } b ? b + " " : "掌机 "
    };

    internal static string DetectBrandFromStrings(string maker, string model, string board)
    {
        static string Compact(string v) => string.Concat(v.Where(char.IsLetterOrDigit)).ToUpperInvariant();
        var m = Compact(maker);
        var p = Compact(model);
        var b = Compact(board);
        var all = m + " " + p + " " + b;
        if ((m.StartsWith("MICROSTAR", StringComparison.Ordinal) || m == "MSI") && (p.Contains("CLAW") || b is "MS1T41" or "MS1T42" or "MS1T52" or "MS1T8K" or "MS1T91"))
            return "MSI Claw";
        if ((m.Contains("ASUS") || p.Contains("ROG")) && (p.Contains("ALLY") || p.Contains("RC71L") || p.Contains("RC72L") || p.Contains("RC73")))
            return "ROG";
        if (m.Contains("GPD") || p.StartsWith("G161") || p.StartsWith("G162"))
            return "GPD";
        if (all.Contains("ONEXPLAYER") || all.Contains("ONENETBOOK") || all.Contains("ONEXFLY"))
            return "一号本";
        if (m.Contains("LENOVO") && (p.Contains("LEGIONGOS") || p is "83L3" or "83N6" or "83Q2" or "83Q3"))
            return "拯救者 Go S";
        if (m.Contains("LENOVO") && (p.Contains("LEGIONGO") || p is "83E1" or "83N0" or "83N1"))
            return "拯救者";
        if (all.Contains("AYANEO"))
            return "AYANEO";
        return "";
    }

    private static string DetectBrand()
    {
        try
        {
            using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            return DetectBrandFromStrings(
                bios?.GetValue("SystemManufacturer") as string ?? "",
                bios?.GetValue("SystemProductName") as string ?? "",
                bios?.GetValue("BaseBoardProduct") as string ?? "");
        }
        catch { return ""; }
    }

    /// <summary>根据当前绑定状态同步监听生命周期（未绑定且未录制时不占用后台线程）。</summary>
    internal void Sync(bool needHid, bool needMsiWmi, IEnumerable<string>? boundIds = null)
    {
        if (_disposed) return;
        lock (_gate)
        {
            _wantsActive = needHid;
            _wantsMsiWmi = needMsiWmi;
            _boundEndpoints.Clear();
            if (boundIds is not null)
            {
                foreach (var id in boundIds)
                {
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    if (TryParseHidId(id, out var vid, out var pid, out var page, out _))
                        _boundEndpoints.Add((vid, pid, page));
                }
            }
            // 已绑定的设备端点取消静音，避免游戏中手柄/陀螺仪流量误触发降噪后永久失效
            foreach (var dev in _devices.Values)
            {
                if (_boundEndpoints.Contains((dev.VendorId, dev.ProductId, dev.UsagePage)))
                    dev.Noisy = false;
            }
            UpdateWorkersLocked();
        }
    }

    /// <summary>录制快捷键期间开启全通道（HID + MSI WMI）捕获，命中首个掌机专用键后回调。</summary>
    internal void BeginCapture(Action<string> onCaptured)
    {
        if (_disposed) return;
        lock (_gate)
        {
            _captureCallback = onCaptured;
            foreach (var dev in _devices.Values)
            {
                dev.Noisy = false;
                dev.WindowCount = 0;
            }
            UpdateWorkersLocked();
        }
    }

    internal void EndCapture()
    {
        lock (_gate)
        {
            _captureCallback = null;
            UpdateWorkersLocked();
        }
    }

    private void UpdateWorkersLocked()
    {
        var capturing = _captureCallback is not null;
        var runHid = !_disposed && (_wantsActive || capturing);
        var runMsi = !_disposed && IsMsiClawHardware && (_wantsMsiWmi || capturing);

        if (runHid && !_running && _hidThread is null)
        {
            _running = true;
            _hidThread = new Thread(HidThreadProc) { IsBackground = true, Name = "GameLocker.HandheldHid" };
            _hidThread.SetApartmentState(ApartmentState.MTA);
            _hidThread.Start();
        }
        else if (!runHid && _running)
        {
            StopHidThreadLocked();
        }

        if (runMsi && _msiWmiCts is null)
        {
            var cts = new CancellationTokenSource();
            _msiWmiCts = cts;
            _ = Task.Run(() => ListenMsiWmiAsync(cts));
        }
        else if (!runMsi && _msiWmiCts is not null)
        {
            _msiWmiCts.Cancel();
            _msiWmiCts = null;
        }
    }

    private void StopHidThreadLocked()
    {
        _running = false;
        var tid = _hidThreadId;
        if (tid != 0) PostThreadMessage(tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
    }

    private void HidThreadProc()
    {
        try
        {
            PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
            _hidThreadId = GetCurrentThreadId();
            _wndProc = HidWndProc;
            var hInst = GetModuleHandle(null);
            var wc = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = hInst,
                lpszClassName = _className
            };
            if (RegisterClassEx(ref wc) == 0) return;

            _hwnd = CreateWindowEx(0, _className, "", 0, 0, 0, 0, 0, new IntPtr(-3), IntPtr.Zero, hInst, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero) return;

            var registered = RegisterHandheldHidDevices(_hwnd);
            DebugLog.Write($"[掌机键] HID 监听已启动 brand={DetectedBrand} endpoints={registered.Count}");

            try
            {
                while (_running && GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
            }
            finally
            {
                UnregisterHidDevices(registered);
                DestroyWindow(_hwnd);
                _hwnd = IntPtr.Zero;
                UnregisterClass(_className, hInst);
                foreach (var dev in _devices.Values) UpdateHeld(dev, 0);
                StopProfileRead();
                lock (_gate) _devices.Clear();
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[掌机键] HID 线程异常：{ex.Message}");
        }
        finally
        {
            lock (_gate)
            {
                // 校准结束后立即保存会重新请求监听，必须等旧窗口注销后才能重建。
                bool restart = !_running && !_disposed && (_wantsActive || _captureCallback is not null);
                _hidThreadId = 0;
                _running = false;
                _hidThread = null;
                if (restart) UpdateWorkersLocked();
            }
        }
    }

    private List<(ushort Page, ushort Usage)> RegisterHandheldHidDevices(nint hwnd)
    {
        var targets = new HashSet<(ushort Page, ushort Usage)>
        {
            (PageConsumer, UsageConsumerControl)
        };
        if (IsMsiClawHardware) targets.Add((0xFFA0, 1)); // 仅用于监听手柄重新枚举
        if (DetectedBrand == "ROG")
        {
            targets.Add((PageAsusVendor, 0x0076));
            targets.Add((PageAsusVendor, 0x0080));
        }

        try
        {
            uint count = 0;
            var itemSize = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();
            if (GetRawInputDeviceList(IntPtr.Zero, ref count, itemSize) == 0 && count > 0)
            {
                var buffer = Marshal.AllocHGlobal((int)(count * itemSize));
                try
                {
                    if (GetRawInputDeviceList(buffer, ref count, itemSize) != uint.MaxValue)
                    {
                        for (var i = 0; i < count; i++)
                        {
                            var entry = Marshal.PtrToStructure<RAWINPUTDEVICELIST>(buffer + i * (int)itemSize);
                            if (entry.dwType != RIM_TYPEHID) continue;
                            if (!TryReadHidDeviceInfo(entry.hDevice, out var vid, out var pid, out var page, out var usage))
                                continue;
                            if (IsMsiClawHardware && IsMsiVendorHidNoise(vid, page))
                            {
                                if (vid == 0x0DB0 && pid == 0x1901 && page == 0xFFA0 && usage == 1)
                                    ProbeClawProfile(entry.hDevice);
                                continue;
                            }
                            var protocol = IdentifyBackInterface(entry.hDevice, vid, pid, page);
                            if ((page >= 0xFF00 && HandheldVendorIds.Contains(vid)) ||
                                (protocol != HandheldBackReports.Protocol.Unknown && page == 1 && usage is 4 or 5))
                            {
                                targets.Add((page, usage));
                                lock (_gate)
                                {
                                    _devices[entry.hDevice] = new DeviceState
                                    {
                                        VendorId = vid,
                                        ProductId = pid,
                                        UsagePage = page,
                                        Usage = usage,
                                        Protocol = protocol
                                    };
                                    if (protocol != HandheldBackReports.Protocol.Unknown)
                                        DebugLog.Write($"[背键] HID {vid:X4}:{pid:X4} 页={page:X4} 协议={protocol}");
                                }
                            }
                        }
                    }
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
        }
        catch (Exception ex) { DebugLog.Write($"[掌机键] 枚举 HID 设备失败：{ex.Message}"); }

        var ok = new List<(ushort Page, ushort Usage)>();
        foreach (var (page, usage) in targets)
        {
            var dev = new RAWINPUTDEVICE
            {
                usUsagePage = page,
                usUsage = usage,
                dwFlags = RIDEV_INPUTSINK | 0x2000, // RIDEV_DEVNOTIFY
                hwndTarget = hwnd
            };
            if (RegisterRawInputDevices([dev], 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
                ok.Add((page, usage));
        }
        return ok;
    }

    private static void UnregisterHidDevices(List<(ushort Page, ushort Usage)> list)
    {
        if (list.Count == 0) return;
        var devices = list.Select(item => new RAWINPUTDEVICE
        {
            usUsagePage = item.Page,
            usUsage = item.Usage,
            dwFlags = RIDEV_REMOVE,
            hwndTarget = IntPtr.Zero
        }).ToArray();
        RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
    }

    private nint HidWndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == 0x00FE && wParam == 1 && IsMsiClawHardware &&
            TryReadHidDeviceInfo(lParam, out var vid, out var pid, out var page, out var usage) &&
            vid == 0x0DB0 && pid == 0x1901 && page == 0xFFA0 && usage == 1)
            ProbeClawProfile(lParam);
        if (msg == 0x00FE && wParam == 2) // WM_INPUT_DEVICE_CHANGE / GIDC_REMOVAL
        {
            if (_profileDevice == lParam) StopProfileRead();
            DeviceState? removed;
            lock (_gate) _devices.Remove(lParam, out removed);
            if (removed is not null) UpdateHeld(removed, 0);
        }
        if (msg == WM_INPUT && _running)
        {
            try { HandleRawInput(lParam); }
            catch { }
            return IntPtr.Zero;
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void HandleRawInput(nint hRawInput)
    {
        uint size = 0;
        var headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
        if (GetRawInputData(hRawInput, RID_INPUT, IntPtr.Zero, ref size, headerSize) != 0 || size <= headerSize || size > 4096)
            return;
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetRawInputData(hRawInput, RID_INPUT, buf, ref size, headerSize) != size) return;
            var header = Marshal.PtrToStructure<RAWINPUTHEADER>(buf);
            if (header.dwType != RIM_TYPEHID || header.hDevice == IntPtr.Zero) return;

            var dwSizeHid = Marshal.ReadInt32(buf, (int)headerSize);
            var dwCount = Marshal.ReadInt32(buf, (int)headerSize + 4);
            if (dwSizeHid <= 0 || dwSizeHid > 65 || dwCount <= 0) return;
            var dataOffset = (int)headerSize + 8;
            if (dataOffset + dwSizeHid > (int)size) return;

            DeviceState? state;
            bool isBoundEndpoint;
            bool isCapturing;
            lock (_gate)
            {
                if (!_devices.TryGetValue(header.hDevice, out state))
                {
                    if (!TryReadHidDeviceInfo(header.hDevice, out var vid, out var pid, out var page, out var usage))
                        return;
                    state = new DeviceState { VendorId = vid, ProductId = pid, UsagePage = page, Usage = usage, Protocol = IdentifyBackInterface(header.hDevice, vid, pid, page) };
                    _devices[header.hDevice] = state;
                }
                isBoundEndpoint = _boundEndpoints.Contains((state.VendorId, state.ProductId, state.UsagePage));
                isCapturing = _captureCallback is not null;
            }

            if (IsMsiClawHardware && IsMsiVendorHidNoise(state.VendorId, state.UsagePage)) return;
            if (state.Protocol != HandheldBackReports.Protocol.Unknown)
            {
                // 连续状态帧中包含摇杆和传感器数据，不能走通用降噪和 300 ms 呼出键去抖。
                var data = new byte[dwSizeHid];
                var count = Math.Min(dwCount, ((int)size - dataOffset) / dwSizeHid);
                for (int r = 0; r < count; r++)
                {
                    Marshal.Copy(buf + dataOffset + r * dwSizeHid, data, 0, dwSizeHid);
                    UpdateHeld(state, HandheldBackReports.Decode(state.Protocol, data, state.Held));
                }
                return;
            }
            if (!isBoundEndpoint && state.Noisy) return;
            var now = Environment.TickCount64;
            if (!isBoundEndpoint && state.UsagePage != PageAsusVendor && state.UsagePage != PageConsumer)
            {
                // 持续高频上报的遥测/陀螺仪/电量 HID 通道自动屏蔽，避免误触发（绝不屏蔽已绑定的按键端点）
                if (now - state.WindowStartMs > 1000)
                {
                    state.WindowStartMs = now;
                    state.WindowCount = 1;
                }
                else if (++state.WindowCount > (isCapturing ? 25 : 40))
                {
                    state.Noisy = true;
                    return;
                }
            }

            // 游戏中高负载时单个 WM_INPUT 可能批量包含多条 HID 报告（dwCount > 1），逐条解析避免丢键
            var maxCount = Math.Min(dwCount, ((int)size - dataOffset) / dwSizeHid);
            var report = new byte[dwSizeHid];
            for (var r = 0; r < maxCount; r++)
            {
                Marshal.Copy(buf + dataOffset + r * dwSizeHid, report, 0, dwSizeHid);
                var id = ParseHidReport(state.VendorId, state.ProductId, state.UsagePage, report, state.LastPayload, IsMsiClawHardware);
                state.LastPayload = (byte[])report.Clone();
                if (id is not null) EmitButton(id, now);
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    /// <summary>从原始 HID 报告解析掌机专用按键 ID；松开/空闲/常规媒体键/遥测稳态包返回 null。</summary>
    private static HandheldBackReports.Protocol IdentifyBackInterface(nint device, uint vid, uint pid, ushort page)
    {
        var protocol = HandheldBackReports.Identify(vid, pid, page, Model);
        // Go S 的 IMU 与按键共用 VID/PID，只有接口 06 的 32 字节报告是手柄状态。
        if (protocol == HandheldBackReports.Protocol.LegionS
            && !HandheldBackReports.DevicePath(device).Contains("&MI_06", StringComparison.OrdinalIgnoreCase))
            return HandheldBackReports.Protocol.Unknown;
        return protocol;
    }

    private void StopProfileRead()
    {
        lock (_gate)
        {
            _profileRead?.Cancel();
            _profileRead?.Dispose();
            _profileRead = null;
            _profileDevice = 0;
            MsiBackProfile.Current = null;
        }
    }

    internal static (string Path, uint Firmware) FindClawController()
    {
        if (!IsMsiClawHardware) throw new InvalidOperationException("当前设备不是微星 Claw。");
        uint count = 0;
        var stride = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();
        if (GetRawInputDeviceList(0, ref count, stride) != 0 || count == 0)
            throw new InvalidOperationException("未检测到手柄，请检查控制模式。");
        var buffer = Marshal.AllocHGlobal(checked((int)(count * stride)));
        var found = new List<(string, uint)>();
        try
        {
            var total = GetRawInputDeviceList(buffer, ref count, stride);
            if (total == uint.MaxValue) throw new InvalidOperationException("设备列表已变化，请重新检测。");
            for (int i = 0; i < total; i++)
            {
                var entry = Marshal.PtrToStructure<RAWINPUTDEVICELIST>(buffer + i * (int)stride);
                if (entry.dwType != RIM_TYPEHID) continue;
                var info = new RID_DEVICE_INFO { cbSize = (uint)Marshal.SizeOf<RID_DEVICE_INFO>() };
                var size = info.cbSize;
                if (GetRawInputDeviceInfo(entry.hDevice, RIDI_DEVICEINFO, ref info, ref size) == uint.MaxValue ||
                    info.hid is not { dwVendorId: 0x0DB0, dwProductId: 0x1901, usUsagePage: 0xFFA0, usUsage: 1 }) continue;
                var path = HandheldBackReports.DevicePath(entry.hDevice);
                if (path.Contains("VID_0DB0&PID_1901", StringComparison.OrdinalIgnoreCase))
                    found.Add((path, info.hid.dwVersionNumber));
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        if (found.Count != 1) throw new InvalidOperationException(found.Count == 0
            ? "没有找到微星 XInput 接口。请在 MSI Center M 切换到手柄模式后重试。"
            : "找到多个微星手柄，请断开外接手柄再试。");
        return found[0];
    }

    private void ProbeClawProfile(nint device)
    {
        var info = new RID_DEVICE_INFO { cbSize = (uint)Marshal.SizeOf<RID_DEVICE_INFO>() };
        var size = info.cbSize;
        var now = Environment.TickCount64;
        lock (_gate)
        {
            if (_profileRead is not null) return;
            if (MsiBackProfile.Current is not null && _profileDevice == device) return;
            if (now - _lastProfileProbeMs < 5000) return;
            _lastProfileProbeMs = now;
        }
        if (GetRawInputDeviceInfo(device, RIDI_DEVICEINFO, ref info, ref size) == uint.MaxValue) return;
        var path = HandheldBackReports.DevicePath(device);
        var firmware = info.hid.dwVersionNumber;
        DebugLog.Write($"[背键] Claw 0DB0:1901 固件={firmware:X4} 可查询={MsiBackProfile.HasKnownLayout(firmware)}");
        var cts = new CancellationTokenSource();
        lock (_gate)
        {
            _profileDevice = device;
            _profileRead = cts;
        }
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var profile = await MsiBackProfile.ReadAsync(path, firmware, token);
                lock (_gate)
                    if (!token.IsCancellationRequested && profile is not null) MsiBackProfile.Current = profile;
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                DebugLog.Write($"[背键] Claw 配置查询未完成，保留键盘识别和校准：{ex.GetType().Name} 0x{ex.HResult:X8}");
            }
            catch (Exception) when (token.IsCancellationRequested) { }
            finally
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_profileRead, cts))
                    {
                        _profileRead = null;
                        cts.Dispose();
                    }
                }
            }
        });
    }

    private void UpdateHeld(DeviceState state, GamepadButtons next)
    {
        var changes = state.Held ^ next;
        if (changes == 0) return;
        state.Held = next;
        foreach (var button in BackButtonInputService.AllBackButtons)
        {
            if ((button & changes) == 0) continue;
            var down = (button & next) != 0;
            var id = FormatHidId(state.VendorId, state.ProductId, state.UsagePage,
                (ushort)(0xF000 + Array.IndexOf(BackButtonInputService.AllBackButtons, button)));
            Action<string>? capture;
            lock (_gate) capture = _captureCallback;
            if (down && capture is not null) capture(id);
            else BackChanged?.Invoke(id, button, down);
        }
    }

    internal static string? ParseHidReport(uint vid, uint pid, ushort usagePage, byte[] report, byte[]? previous, bool isMsiClawHardware = false)
    {
        if (report.Length == 0) return null;

        // Claw 前键走 WMI，背键走独立的键盘接口，配置通道回包不能拿来录制。
        if (isMsiClawHardware && IsMsiVendorHidNoise(vid, usagePage)) return null;

        // 1) ASUS ROG Ally / Ally X 专用 HID 通道（0xFF31）：报告头 0x5A + 按键码（0x38 AC / 0xA6 CC / 0xA5、0xA4 只供显式校准）
        if (vid == VidAsus && usagePage == PageAsusVendor)
        {
            byte code = 0;
            if (report.Length >= 2 && report[0] == 0x5A && report[1] != 0)
                code = report[1];
            else if (report.Length == 1 && report[0] is 0x38 or 0xA6 or 0xA5 or 0xA4)
                code = report[0];
            if (code is 0x38 or 0xA6 or 0xA5 or 0xA4)
                return FormatHidId(vid, pid, usagePage, code);
            return null;
        }

        // 2) Consumer Control（0x000C）：16 位 Usage 码，忽略音量/亮度/媒体播放控制键
        if (usagePage == PageConsumer)
        {
            ushort usage = report.Length >= 3
                ? (ushort)(report[1] | (report[2] << 8))
                : report.Length == 2 ? (ushort)(report[0] | (report[1] << 8)) : report[0];
            if (usage == 0 || IgnoredConsumerUsages.Contains(usage)) return null;
            if (previous is not null && previous.SequenceEqual(report)) return null;
            return FormatHidId(vid, pid, usagePage, usage);
        }

        // 3) 其他掌机厂商 HID（>= 0xFF00，如一号本 / GPD / Legion / AYANEO）：
        //    必须已有上一帧基线且至少出现 0 -> 非零的离散按键上升沿，避免进入录制时首包稳态/传感器数据包被误录成按键。
        if (usagePage < 0xFF00 || !HandheldVendorIds.Contains(vid)) return null;
        if (previous is null || previous.Length != report.Length || previous.SequenceEqual(report)) return null;
        var payloadStart = report.Length > 1 ? 1 : 0;
        var nonZeroIndex = -1;
        byte nonZeroValue = 0;
        var nonZeroCount = 0;
        var risingEdges = 0;
        for (var i = payloadStart; i < Math.Min(report.Length, 12); i++)
        {
            if (report[i] == 0) continue;
            nonZeroCount++;
            if (previous[i] == 0)
            {
                risingEdges++;
                if (nonZeroIndex < 0)
                {
                    nonZeroIndex = i;
                    nonZeroValue = report[i];
                }
            }
        }
        // 全零（抬起）、无上升沿（传感器数值连续波动）或载荷过杂（遥测数据包）一律忽略
        if (risingEdges is 0 or > 2 || nonZeroCount is 0 or > 3 || nonZeroIndex < 0) return null;
        var signature = (ushort)(((report[0] & 0x0F) << 12) | ((nonZeroIndex & 0x0F) << 8) | nonZeroValue);
        return FormatHidId(vid, pid, usagePage, signature);
    }

    private async Task ListenMsiWmiAsync(CancellationTokenSource cts)
    {
        var token = cts.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var watcher = new ManagementEventWatcher(@"\\.\root\WMI", "SELECT * FROM MSI_Event");
                watcher.Stopped += (_, _) => stopped.TrySetResult();
                watcher.EventArrived += (_, e) =>
                {
                    try
                    {
                        if (token.IsCancellationRequested || e.NewEvent["MSIEvt"] is not { } value) return;
                        var low = Convert.ToUInt32(value) & 0xFF;
                        if (low == 0x29) EmitButton(MsiClawLeftId, Environment.TickCount64);
                        else if (low == 0x58) EmitButton(MsiClawRightId, Environment.TickCount64);
                    }
                    catch { }
                };
                watcher.Start();
                await stopped.Task.WaitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                DebugLog.Write($"[掌机键] MSI WMI 监听暂不可用：{ex.Message}");
                return;
            }
        }
    }

    internal void EmitExternalButton(string id) => EmitButton(id, Environment.TickCount64);

    private void EmitButton(string id, long now)
    {
        Action<string>? capture;
        lock (_gate)
        {
            if (_debounce.TryGetValue(id, out var last) && now - last < 300) return;
            _debounce[id] = now;
            capture = _captureCallback;
        }
        if (capture is not null)
        {
            try { capture(id); }
            catch { }
            return;
        }
        try { ButtonPressed?.Invoke(id); }
        catch { }
    }

    private static bool TryReadHidDeviceInfo(nint hDevice, out uint vid, out uint pid, out ushort usagePage, out ushort usage)
    {
        vid = pid = 0;
        usagePage = usage = 0;
        var info = new RID_DEVICE_INFO { cbSize = (uint)Marshal.SizeOf<RID_DEVICE_INFO>() };
        var size = info.cbSize;
        if (GetRawInputDeviceInfo(hDevice, RIDI_DEVICEINFO, ref info, ref size) == uint.MaxValue
            || info.dwType != RIM_TYPEHID)
            return false;
        vid = info.hid.dwVendorId;
        pid = info.hid.dwProductId;
        usagePage = info.hid.usUsagePage;
        usage = info.hid.usUsage;
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Thread? thread;
        lock (_gate)
        {
            _captureCallback = null;
            _wantsActive = false;
            _wantsMsiWmi = false;
            _msiWmiCts?.Cancel();
            _msiWmiCts = null;
            StopHidThreadLocked();
            thread = _hidThread;
        }
        if (thread is not null && thread != Thread.CurrentThread)
            thread.Join(1500);
    }

    // ---- P/Invoke ----
    private delegate nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize, style;
        public nint lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public nint hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam, lParam;
        public uint time;
        public int ptX, ptY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICELIST
    {
        public nint hDevice;
        public uint dwType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public nint hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER
    {
        public uint dwType;
        public uint dwSize;
        public nint hDevice;
        public nint wParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RID_DEVICE_INFO_HID
    {
        public uint dwVendorId;
        public uint dwProductId;
        public uint dwVersionNumber;
        public ushort usUsagePage;
        public ushort usUsage;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct RID_DEVICE_INFO
    {
        [FieldOffset(0)] public uint cbSize;
        [FieldOffset(4)] public uint dwType;
        [FieldOffset(8)] public RID_DEVICE_INFO_HID hid;
        [FieldOffset(28)] public uint _pad; // 保证总长 >= 32 字节以容纳 RID_DEVICE_INFO 联合体
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputDeviceList(nint pRawInputDeviceList, ref uint puiNumDevices, uint cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputDeviceInfo(nint hDevice, uint uiCommand, ref RID_DEVICE_INFO pData, ref uint pcbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(nint hRawInput, uint uiCommand, nint pData, ref uint pcbSize, uint cbSizeHeader);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool UnregisterClass(string lpClassName, nint hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern nint DefWindowProc(nint hwnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG lpMsg, nint hWnd, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern bool PeekMessage(out MSG lpMsg, nint hWnd, uint min, uint max, uint remove);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessage(uint idThread, uint msg, nint wParam, nint lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? lpModuleName);
}
