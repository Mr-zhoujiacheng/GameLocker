using System.Runtime.InteropServices;

namespace GameLocker.Services;

/// <summary>
/// Intel 核显（Arc / Iris Xe）的驱动级读数：走 Intel IGCL（ControlLib.dll，随显卡驱动安装）。
/// 实测要点：
/// - ctlInit 的 Version 是"结构版本"，必须传 0；flags 必须带 CTL_INIT_FLAG_USE_LEVEL_ZERO(1)，
///   否则频率/温度这类遥测接口不可用（传 0 时温度枚举直接报缺少 Level Zero）。
/// - ctlFrequencyGetState 的 Version 同样必须传 0（传 1 报 UNSUPPORTED_VERSION）。
/// - 温度传感器由驱动决定：多数核显驱动不提供（枚举成功但数量为 0），此时温度返回 NaN；
///   频率域一般都有，可拿到当前核心频率。
/// 初始化只尝试一次，失败后保持不可用，不影响每秒采样。
/// </summary>
internal static class IntelGpuTemp
{
    /// <summary>传感器类型：GLOBAL=0（整个设备最高温）、GPU=1（GPU 核心最高温）</summary>
    private const int SensorGlobal = 0;
    private const int SensorGpu = 1;

    /// <summary>CTL_INIT_FLAG_USE_LEVEL_ZERO：频率/温度等遥测接口需要</summary>
    private const uint InitFlagUseLevelZero = 1;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct InitArgs
    {
        public uint Size;
        public byte Version;
        public uint AppVersion;
        public uint Flags;
        public uint SupportedVersion;
        public Guid ApplicationUid;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct TempProperties
    {
        public uint Size;
        public byte Version;
        public int Type;
        public double MaxTemperature;
    }

    private const int FrequencyDomainGpu = 0;

    // Intel igcl_api.h: bool 为 1 字节；enum / int32_t 为 4 字节。
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct FreqProperties
    {
        public uint Size;
        public byte Version;
        public int Type;
        public byte CanControl;
        public double Min;
        public double Max;
    }

    // 官方 ctl_power_properties_t 没有 type / GPU 标识，不能按域数量推断来源。
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct PowerProperties
    {
        public uint Size;
        public byte Version;
        public byte CanControl;
        public int DefaultLimit;
        public int MinLimit;
        public int MaxLimit;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct FreqState
    {
        public uint Size;
        public byte Version;
        public double CurrentVoltage;
        public double Request;
        public double Tdp;
        public double Efficient;
        public double Actual;
        public uint ThrottleReasons;
    }

    // igcl_api.h x64：设备标识为 Windows LUID；完整结构大小 320 字节。
    [StructLayout(LayoutKind.Explicit, Size = 320)]
    private struct DeviceProperties
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public byte Version;
        [FieldOffset(8)] public IntPtr DeviceId;
        [FieldOffset(16)] public uint DeviceIdSize;
        [FieldOffset(64)] public uint VendorId;
        [FieldOffset(188)] public uint AdapterFlags;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DevicePropertiesDelegate(IntPtr device, ref DeviceProperties properties);

    public static string? AdapterKey { get { lock (Gate) { EnsureReady(); return _adapterKey; } } }
    public static bool IsIntegrated { get { lock (Gate) { EnsureReady(); return _isIntegrated; } } }
    public static string IdentityStatus { get; private set; } = "未尝试";
    private static string? _adapterKey;
    private static bool _isIntegrated;

    private sealed class IntelDeviceEntry
    {
        public IntPtr Device;
        public string? AdapterKey;
        public bool IsIntegrated;
        public IntPtr TempSensor;
        public readonly List<IntPtr> FreqDomains = [];
        public bool HasPowerBaseline;
        public double LastEnergy;
        public double LastEnergyTs;
        public double LastPower = double.NaN;
    }

    private static readonly Dictionary<string, IntelDeviceEntry> DevicesByKey = new(StringComparer.OrdinalIgnoreCase);
    private static IntelDeviceEntry? _defaultDevice;

    public static bool HasAdapter(string? adapterKey)
    {
        if (string.IsNullOrEmpty(adapterKey)) return false;
        lock (Gate)
        {
            EnsureReady();
            return DevicesByKey.ContainsKey(adapterKey);
        }
    }

    public static bool IsIntegratedAdapter(string? adapterKey)
    {
        lock (Gate)
        {
            EnsureReady();
            if (!string.IsNullOrEmpty(adapterKey) && DevicesByKey.TryGetValue(adapterKey, out var entry))
                return entry.IsIntegrated;
            return _isIntegrated;
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int InitDelegate(ref InitArgs args, out IntPtr apiHandle);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int EnumDevicesDelegate(IntPtr apiHandle, ref uint count, IntPtr devices);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int EnumSensorsDelegate(IntPtr device, ref uint count, IntPtr sensors);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SensorPropertiesDelegate(IntPtr sensor, ref TempProperties properties);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SensorStateDelegate(IntPtr sensor, out double temperature);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int EnumFrequencyDelegate(IntPtr device, ref uint count, IntPtr domains);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int FrequencyPropertiesDelegate(IntPtr domain, ref FreqProperties properties);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int PowerPropertiesDelegate(IntPtr domain, ref PowerProperties properties);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int FrequencyStateDelegate(IntPtr domain, ref FreqState state);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int EnumPowerDelegate(IntPtr device, ref uint count, IntPtr domains);

    private const int UnitsFrequencyMhz = 0;
    private const int UnitsTemperatureCelsius = 5;
    private const int UnitsEnergyJoules = 6;
    private const int UnitsTimeSeconds = 7;

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct TelemetryItem
    {
        [FieldOffset(0)] public byte Supported;
        [FieldOffset(4)] public int Units;
        [FieldOffset(8)] public int Type;
        [FieldOffset(16)] public int Int32Value;
        [FieldOffset(16)] public uint UInt32Value;
        [FieldOffset(16)] public long Int64Value;
        [FieldOffset(16)] public ulong UInt64Value;
        [FieldOffset(16)] public float FloatValue;
        [FieldOffset(16)] public double DoubleValue;
    }

    // Intel igcl_api.h ctl_power_telemetry_t，MSVC x64 默认对齐验证：
    // 保留完整 native 大小，未声明的尾部仍留给驱动写入；Version=0 不请求扩展指标。
    [StructLayout(LayoutKind.Explicit, Size = 1024)]
    private struct PowerTelemetry
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public byte Version;
        [FieldOffset(8)] public TelemetryItem Timestamp;
        [FieldOffset(32)] public TelemetryItem GpuEnergy;
        [FieldOffset(56)] public TelemetryItem GpuVoltage;
        [FieldOffset(80)] public TelemetryItem GpuCurrentClockFrequency;
        [FieldOffset(104)] public TelemetryItem GpuCurrentTemperature;
    }

    private static bool TryReadTelemetryValue(TelemetryItem item, int expectedUnits, out double value)
    {
        value = double.NaN;
        if (item.Supported == 0) return false;
        if (expectedUnits >= 0 && item.Units != expectedUnits) return false;
        double v = item.Type switch
        {
            4 => item.Int32Value,
            5 => item.UInt32Value,
            6 => item.Int64Value,
            7 => item.UInt64Value,
            8 => item.FloatValue,
            9 => item.DoubleValue,
            _ => double.NaN
        };
        if (!double.IsFinite(v)) return false;
        value = v;
        return true;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int PowerTelemetryDelegate(IntPtr device, ref PowerTelemetry telemetry);

    // 官方 igcl_api.h 的 x64 默认对齐：IntType 为 bool + 填充 + 4 个 int，共 20 字节；
    // EnumType 含 uint64_t，令 property_info 联合体按 8 字节对齐并补齐到 24 字节。
    [StructLayout(LayoutKind.Explicit, Size = 20)]
    private struct FrameIntInfo
    {
        [FieldOffset(0)] public byte DefaultEnable;
        [FieldOffset(4)] public int Minimum;
        [FieldOffset(8)] public int Maximum;
        [FieldOffset(12)] public int Step;
        [FieldOffset(16)] public int DefaultValue;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct FramePropertyInfo
    {
        [FieldOffset(0)] public FrameIntInfo IntType;
        [FieldOffset(0)] public ulong SupportedTypes;
        [FieldOffset(8)] public uint DefaultType;
    }

    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct FrameFeatureDetails
    {
        [FieldOffset(0)] public int FeatureType;
        [FieldOffset(4)] public int ValueType;
        [FieldOffset(8)] public FramePropertyInfo Value;
        [FieldOffset(32)] public int CustomValueSize;
        [FieldOffset(40)] public IntPtr CustomValue;
        [FieldOffset(48)] public byte PerAppSupport;
        [FieldOffset(56)] public long ConflictingFeatures;
        [FieldOffset(64)] public short FeatureMiscSupport;
        [FieldOffset(66)] public short Reserved;
        [FieldOffset(68)] public short Reserved1;
        [FieldOffset(70)] public short Reserved2;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct FrameCapabilities
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public byte Version;
        [FieldOffset(8)] public uint Count;
        [FieldOffset(16)] public IntPtr Details;
    }

    [StructLayout(LayoutKind.Explicit, Size = 8)]
    private struct FrameValue
    {
        [FieldOffset(0)] public byte Enable;
        [FieldOffset(4)] public int Value;
        [FieldOffset(0)] public uint EnumValue;
    }

    [StructLayout(LayoutKind.Explicit, Size = 56)]
    private struct FrameGetSet
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public byte Version;
        [FieldOffset(8)] public int FeatureType;
        [FieldOffset(16)] public IntPtr ApplicationName;
        [FieldOffset(24)] public sbyte ApplicationNameLength;
        [FieldOffset(25)] public byte Set;
        [FieldOffset(28)] public int ValueType;
        [FieldOffset(32)] public FrameValue Value;
        [FieldOffset(40)] public int CustomValueSize;
        [FieldOffset(48)] public IntPtr CustomValue;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int FrameCapabilitiesDelegate(IntPtr device, ref FrameCapabilities capabilities);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int FrameGetSetDelegate(IntPtr device, ref FrameGetSet feature);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryW(string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);

    private static readonly object Gate = new();
    private static bool _tried;
    private static IntPtr _module;
    private static IntPtr _frameDevice;
    private static SensorStateDelegate? _getState;
    private static FrequencyStateDelegate? _getFreqState;
    private static PowerTelemetryDelegate? _getPowerTelemetry;

    /// <summary>温度初始化结果，写入诊断文件便于在掌机上排查</summary>
    public static string Status { get; private set; } = "未尝试";

    /// <summary>频率初始化结果，写入诊断文件</summary>
    public static string ClockStatus { get; private set; } = "未尝试";

    /// <summary>功率域初始化结果，写入诊断文件</summary>
    public static string PowerStatus { get; private set; } = "未尝试";

    /// <summary>最近一次能量计数器读数（诊断用：判断是计数器不走还是换算问题）</summary>
    public static string PowerDetail { get; private set; } = "";

    /// <summary>Intel 3D 限帧能力探测结果（功能类型/值类型/范围/应用模式），写入诊断文件</summary>
    public static string FrameLimitDetail { get; private set; } = "未探测";

    private static IntelDeviceEntry? ResolveEntryLocked(string? adapterKey)
    {
        if (!string.IsNullOrEmpty(adapterKey) && DevicesByKey.TryGetValue(adapterKey, out var matched))
            return matched;
        if (!string.IsNullOrEmpty(adapterKey) && DevicesByKey.Count > 0)
            return null;
        return _defaultDevice;
    }

    private static bool TryQueryTelemetryLocked(IntPtr device, out PowerTelemetry telemetry)
    {
        telemetry = new PowerTelemetry { Size = (uint)Marshal.SizeOf<PowerTelemetry>(), Version = 0 };
        if (_getPowerTelemetry is null || device == IntPtr.Zero) return false;
        try { return _getPowerTelemetry(device, ref telemetry) == 0; }
        catch { return false; }
    }

    /// <summary>读取 GPU 温度（℃）：优先 ctlTemperatureGetState，不可用时回退 ctlPowerTelemetryGet.gpuCurrentTemperature</summary>
    public static double Read(string? adapterKey = null)
    {
        lock (Gate)
        {
            EnsureReady();
            var entry = ResolveEntryLocked(adapterKey);
            if (entry is null) return double.NaN;
            if (_getState is not null && entry.TempSensor != IntPtr.Zero)
            {
                try
                {
                    var ret = _getState(entry.TempSensor, out var celsius);
                    Status = ret == 0 ? $"最近温度读数={celsius:0.#} ℃" : "温度读取失败：" + Describe(ret);
                    if (ret == 0 && celsius is > 0 and < 150) return celsius;
                }
                catch (Exception ex) { Status = "温度读取异常：" + ex.Message; }
            }
            if (TryQueryTelemetryLocked(entry.Device, out var telemetry)
                && TryReadTelemetryValue(telemetry.GpuCurrentTemperature, UnitsTemperatureCelsius, out var tVal)
                && tVal is > 0 and < 150)
            {
                Status = $"遥测温度={tVal:0.#} ℃";
                return tVal;
            }
            return double.NaN;
        }
    }

    /// <summary>读取 GPU 核心频率（MHz）：优先 ctlFrequencyGetState（多域取最大有效值），回退 ctlPowerTelemetryGet.gpuCurrentClockFrequency</summary>
    public static double ReadClock(string? adapterKey = null)
    {
        lock (Gate)
        {
            EnsureReady();
            var entry = ResolveEntryLocked(adapterKey);
            if (entry is null) return double.NaN;
            if (_getFreqState is not null && entry.FreqDomains.Count > 0)
            {
                try
                {
                    var best = double.NaN;
                    var lastRet = 0;
                    foreach (var domain in entry.FreqDomains)
                    {
                        var state = new FreqState
                        {
                            Size = (uint)Marshal.SizeOf<FreqState>(),
                            Version = 0
                        };
                        var ret = _getFreqState(domain, ref state);
                        lastRet = ret;
                        if (ret != 0 || state.Actual is not (> 0 and < 5000)) continue;
                        if (double.IsNaN(best) || state.Actual > best) best = state.Actual;
                    }
                    if (!double.IsNaN(best))
                    {
                        ClockStatus = $"最近核心频率={best:0} MHz";
                        return Math.Round(best);
                    }
                    if (lastRet != 0) ClockStatus = "频率读取失败：" + Describe(lastRet);
                }
                catch (Exception ex) { ClockStatus = "频率读取异常：" + ex.Message; }
            }
            if (TryQueryTelemetryLocked(entry.Device, out var telemetry)
                && TryReadTelemetryValue(telemetry.GpuCurrentClockFrequency, UnitsFrequencyMhz, out var clk)
                && clk is > 0 and < 5000)
            {
                ClockStatus = $"遥测核心频率={clk:0} MHz";
                return Math.Round(clk);
            }
            return double.NaN;
        }
    }

    /// <summary>读取 GPU 芯片功耗（W）：gpuEnergyCounter（J）/ timeStamp（s）差分；不可用返回 NaN</summary>
    public static double ReadPower(string? adapterKey = null)
    {
        lock (Gate)
        {
            EnsureReady();
            var entry = ResolveEntryLocked(adapterKey);
            if (_getPowerTelemetry is null || entry is null || entry.Device == IntPtr.Zero) return double.NaN;
            try
            {
                var telemetry = new PowerTelemetry { Size = (uint)Marshal.SizeOf<PowerTelemetry>(), Version = 0 };
                var ret = _getPowerTelemetry(entry.Device, ref telemetry);
                if (ret != 0)
                {
                    entry.HasPowerBaseline = false;
                    PowerDetail = "ctlPowerTelemetryGet 失败：" + Describe(ret);
                    return double.NaN;
                }
                return UpdatePower(entry, telemetry);
            }
            catch (Exception ex)
            {
                entry.HasPowerBaseline = false;
                PowerDetail = "GPU 遥测异常：" + ex.Message;
                return double.NaN;
            }
        }
    }

    private static double UpdatePower(IntelDeviceEntry entry, PowerTelemetry telemetry)
    {
        var energy = telemetry.GpuEnergy;
        var time = telemetry.Timestamp;
        if (!TryReadTelemetryValue(energy, UnitsEnergyJoules, out var energyJ)
            || !TryReadTelemetryValue(time, UnitsTimeSeconds, out var timeS)
            || energyJ < 0 || timeS < 0)
        {
            entry.HasPowerBaseline = false;
            PowerDetail = $"GPU 遥测不可用：energy(supported/type/unit)={energy.Supported}/{energy.Type}/{energy.Units}，time={time.Supported}/{time.Type}/{time.Units}";
            return double.NaN;
        }
        var deltaEnergy = energyJ - entry.LastEnergy;
        var deltaTime = timeS - entry.LastEnergyTs;
        var result = double.NaN;
        var reason = "首帧基线";
        if (entry.HasPowerBaseline)
        {
            if (deltaTime >= 0.15 && deltaEnergy >= 0)
            {
                result = deltaEnergy / deltaTime;
                reason = "GPU 能量差分";
                if (double.IsFinite(result) && result is >= 0 and < 600)
                    entry.LastPower = Math.Round(result, 1);
            }
            else if (deltaTime > 0 && deltaTime < 0.15 && !double.IsNaN(entry.LastPower))
            {
                return entry.LastPower;
            }
            else
            {
                reason = "时间戳未前进或计数器回退，重建基线";
            }
        }
        entry.LastEnergy = energyJ;
        entry.LastEnergyTs = timeS;
        entry.HasPowerBaseline = true;
        PowerDetail = $"{reason}：gpuEnergy(J)={energyJ:0.###} time(s)={timeS:0.###} ΔJ={deltaEnergy:0.###} Δs={deltaTime:0.###} W={result:0.###}";
        return double.IsFinite(result) && result is >= 0 and < 600 ? Math.Round(result, 1) : double.NaN;
    }

    internal static FrameLimitService.State ReadFrameLimit()
    {
        lock (Gate)
        {
            try
            {
                var (range, getSet, _) = GetFrameLimitSupport();
                var value = AccessFrameFeature(getSet, 2, 2, false, default).Value;
                if (value.Enable != 0 && (value.Value < range.Minimum || value.Value > range.Maximum
                    || ((long)value.Value - range.Minimum) % range.Step != 0))
                    throw new InvalidOperationException("Intel 驱动返回了超出能力范围的限帧值");
                return new(true, "Intel IGCL", value.Enable == 0 ? 0 : value.Value,
                    "Intel 驱动全局限帧 · 仅 Intel 渲染的程序生效，独立游戏配置可覆盖；部分游戏需重启",
                    range.Minimum, range.Maximum, range.Step);
            }
            catch (Exception ex)
            {
                return new(false, "Intel IGCL", 0, "Intel 全局限帧不可用：" + ex.Message);
            }
        }
    }

    internal static void WriteFrameLimit(int fps)
    {
        lock (Gate)
        {
            var (range, getSet, hasMode) = GetFrameLimitSupport();
            if (fps != 0 && (fps < range.Minimum || fps > range.Maximum
                || ((long)fps - range.Minimum) % range.Step != 0))
                throw new ArgumentOutOfRangeException(nameof(fps),
                    $"Intel 锁帧范围为 {range.Minimum}–{range.Maximum} FPS，步长 {range.Step}，或关闭");

            // 保存原始 Enable 和 Value；关闭时保留原值，不修改其他 3D 设置。
            var old = AccessFrameFeature(getSet, 2, 2, false, default).Value;
            // 全局锁帧必须让驱动处于「全局」模式（2）；逐应用模式下写全局值不会生效。
            // 枚举值：0=NONE、1=PER_APP、2=GLOBAL
            var modeBefore = -1;
            if (hasMode && fps != 0)
            {
                try
                {
                    modeBefore = (int)AccessFrameFeature(getSet, 15, 4, false, default).Value.EnumValue;
                    if (modeBefore != 2)
                    {
                        AccessFrameFeature(getSet, 15, 4, true, new FrameValue { EnumValue = 2 });
                        var modeAfter = (int)AccessFrameFeature(getSet, 15, 4, false, default).Value.EnumValue;
                        FrameLimitDetail += $" 应用模式 {modeBefore}→{modeAfter}";
                        if (modeAfter != 2) modeBefore = -1;
                    }
                    else modeBefore = -1;
                }
                catch (Exception ex)
                {
                    FrameLimitDetail += " 切换全局模式失败：" + ex.Message;
                    modeBefore = -1;
                }
            }
            var desired = new FrameValue { Enable = fps == 0 ? (byte)0 : (byte)1, Value = fps == 0 ? old.Value : fps };
            try
            {
                AccessFrameFeature(getSet, 2, 2, true, desired);
                var actual = AccessFrameFeature(getSet, 2, 2, false, default).Value;
                if ((actual.Enable != 0) != (desired.Enable != 0)
                    || (desired.Enable != 0 && actual.Value != desired.Value))
                    throw new InvalidOperationException("Intel 驱动限帧读回值与请求不一致");
            }
            catch (Exception ex)
            {
                var recovery = "已尝试恢复原始状态";
                try
                {
                    AccessFrameFeature(getSet, 2, 2, true, old);
                    var restored = AccessFrameFeature(getSet, 2, 2, false, default).Value;
                    if (restored.Enable != old.Enable || restored.Value != old.Value)
                        recovery = "已尝试恢复，但原始状态读回不一致";
                    if (modeBefore >= 0)
                        AccessFrameFeature(getSet, 15, 4, true, new FrameValue { EnumValue = (uint)modeBefore });
                }
                catch (Exception restoreError) { recovery = "恢复原始状态失败：" + restoreError.Message; }
                throw new InvalidOperationException("Intel 限帧写入失败：" + ex.Message + "；" + recovery, ex);
            }
        }
    }

    private static (FrameIntInfo Range, FrameGetSetDelegate GetSet, bool HasMode) GetFrameLimitSupport()
    {
        EnsureReady();
        if (IntPtr.Size != 8) throw new PlatformNotSupportedException("Intel IGCL 限帧仅支持 64 位进程");
        if (_frameDevice == IntPtr.Zero) throw new InvalidOperationException("无唯一可用的 Intel 设备：" + Status);
        var getCaps = GetProc<FrameCapabilitiesDelegate>("ctlGetSupported3DCapabilities")
            ?? throw new EntryPointNotFoundException("ControlLib.dll 缺少 ctlGetSupported3DCapabilities");
        var getSet = GetProc<FrameGetSetDelegate>("ctlGetSet3DFeature")
            ?? throw new EntryPointNotFoundException("ControlLib.dll 缺少 ctlGetSet3DFeature");
        var caps = new FrameCapabilities { Size = (uint)Marshal.SizeOf<FrameCapabilities>(), Version = 0 };
        var ret = getCaps(_frameDevice, ref caps);
        if (ret != 0) throw new InvalidOperationException("Intel 3D 能力计数读取失败：" + Describe(ret));
        if (caps.Count == 0) throw new NotSupportedException("驱动未提供 3D 功能");
        var count = caps.Count;
        var stride = Marshal.SizeOf<FrameFeatureDetails>();
        var bytes = checked((int)count * stride);
        var buffer = Marshal.AllocHGlobal(bytes);
        try
        {
            // 第二次调用前清零整个数组，避免把未初始化的自定义指针交给驱动。
            Marshal.Copy(new byte[bytes], 0, buffer, bytes);
            caps.Details = buffer;
            ret = getCaps(_frameDevice, ref caps);
            if (ret != 0) throw new InvalidOperationException("Intel 3D 能力读取失败：" + Describe(ret));
            if (caps.Count > count) throw new InvalidOperationException("Intel 3D 能力数量发生变化，请刷新后重试");
            FrameIntInfo? range = null;
            var hasMode = false;
            var entries = new List<string>();
            for (var i = 0; i < caps.Count; i++)
            {
                var feature = Marshal.PtrToStructure<FrameFeatureDetails>(IntPtr.Add(buffer, checked(i * stride)));
                entries.Add($"f{feature.FeatureType}/v{feature.ValueType}");
                if (feature.FeatureType == 2 && feature.ValueType == 2) range = feature.Value.IntType;
                if (feature.FeatureType == 15 && feature.ValueType == 4) hasMode = true;
            }
            FrameLimitDetail = $"设备={(_frameDevice == IntPtr.Zero ? "无" : "OK")} 能力=[{string.Join(",", entries)}]"
                + $" 命中f2/v2={(range is null ? "否" : "是")} 应用模式能力={hasMode}";
            if (range is { } detailRange)
                FrameLimitDetail += $" 范围={detailRange.Minimum}-{detailRange.Maximum}/{detailRange.Step}";
            if (range is not { } supported || supported.Minimum <= 0
                || supported.Maximum < supported.Minimum || supported.Step <= 0)
                throw new NotSupportedException("驱动未提供有效的整数限帧范围和正数步长");
            var appMode = -1;
            if (hasMode)
            {
                try { appMode = (int)AccessFrameFeature(getSet, 15, 4, false, default).Value.EnumValue; }
                catch (Exception ex) { FrameLimitDetail += " 读应用模式失败：" + ex.Message; }
            }
            FrameLimitDetail += $" 应用模式={appMode}";
            return (supported, getSet, hasMode);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static FrameGetSet AccessFrameFeature(FrameGetSetDelegate getSet, int feature, int valueType, bool set, FrameValue value)
    {
        // 官方要求空字符串表示全局；必须是非空指针，不能以 null 代替空 ANSI 字符串。
        var application = Marshal.StringToHGlobalAnsi(string.Empty);
        try
        {
            var request = new FrameGetSet
            {
                Size = (uint)Marshal.SizeOf<FrameGetSet>(), Version = 0, FeatureType = feature,
                ApplicationName = application, ApplicationNameLength = 0, Set = set ? (byte)1 : (byte)0,
                ValueType = valueType, Value = value
            };
            var ret = getSet(_frameDevice, ref request);
            if (ret != 0) throw new InvalidOperationException($"Intel 功能 {feature} {(set ? "写入" : "读取")}失败：" + Describe(ret));
            return request;
        }
        finally { Marshal.FreeHGlobal(application); }
    }

    private static T? GetProc<T>(string name) where T : Delegate
    {
        var p = GetProcAddress(_module, name);
        return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(p);
    }

    private static void EnsureReady()
    {
        if (_tried) return;
        _tried = true;
        try
        {
            _module = LoadLibraryW(System.IO.Path.Combine(Environment.SystemDirectory, "ControlLib.dll"));
            if (_module == IntPtr.Zero)
            {
                var error = Marshal.GetLastWin32Error();
                Status = ClockStatus = PowerStatus = $"加载 ControlLib.dll 失败：Win32={error}（{new System.ComponentModel.Win32Exception(error).Message}）";
                return;
            }

            var init = GetProc<InitDelegate>("ctlInit");
            var enumDevices = GetProc<EnumDevicesDelegate>("ctlEnumerateDevices");
            var enumSensors = GetProc<EnumSensorsDelegate>("ctlEnumTemperatureSensors");
            var getProperties = GetProc<SensorPropertiesDelegate>("ctlTemperatureGetProperties");
            _getState = GetProc<SensorStateDelegate>("ctlTemperatureGetState");
            var enumFreq = GetProc<EnumFrequencyDelegate>("ctlEnumFrequencyDomains");
            _getFreqState = GetProc<FrequencyStateDelegate>("ctlFrequencyGetState");
            var getFreqProperties = GetProc<FrequencyPropertiesDelegate>("ctlFrequencyGetProperties");
            _getPowerTelemetry = GetProc<PowerTelemetryDelegate>("ctlPowerTelemetryGet");
            if (init is null || enumDevices is null)
            {
                Status = ClockStatus = PowerStatus = "ControlLib.dll 缺少基础接口";
                return;
            }
            if (enumSensors is null || getProperties is null || _getState is null)
                Status = "ControlLib.dll 缺少温度接口";
            if (enumFreq is null || _getFreqState is null)
                ClockStatus = "ControlLib.dll 缺少频率接口";

            var args = new InitArgs
            {
                Size = (uint)Marshal.SizeOf<InitArgs>(),
                Version = 0,
                AppVersion = 0x0001_0001,
                Flags = InitFlagUseLevelZero
            };
            var ret = init(ref args, out var api);
            if (ret != 0 || api == IntPtr.Zero)
            {
                // 老驱动可能不认 Level Zero 标志：退回 flags=0 再试一次（此时一般只有温度接口可用）
                args = new InitArgs
                {
                    Size = (uint)Marshal.SizeOf<InitArgs>(),
                    Version = 0,
                    AppVersion = 0x0001_0001
                };
                ret = init(ref args, out api);
                if (ret != 0 || api == IntPtr.Zero)
                {
                    var msg = "ctlInit 失败：" + Describe(ret);
                    Status = ClockStatus = PowerStatus = msg;
                    return;
                }
                ClockStatus = "ctlInit 未启用 Level Zero，频率不可用";
            }

            uint count = 0;
            var devRet = enumDevices(api, ref count, IntPtr.Zero);
            if (devRet != 0 || count == 0)
            {
                var msg = devRet != 0 ? "设备枚举失败：" + Describe(devRet) : "未发现 Intel 显卡设备";
                Status = ClockStatus = PowerStatus = msg;
                return;
            }
            var devices = Marshal.AllocHGlobal(IntPtr.Size * (int)count);
            try
            {
                var deviceCount = count;
                devRet = enumDevices(api, ref deviceCount, devices);
                if (devRet != 0 || deviceCount == 0)
                {
                    Status = ClockStatus = PowerStatus = $"设备枚举不可用（数量 {deviceCount}，返回码 0x{devRet:X8}）";
                    return;
                }

                var getDeviceProperties = GetProc<DevicePropertiesDelegate>("ctlGetDeviceProperties");
                var idLogs = new List<string>();
                var clockLogs = new List<string>();
                var tempLogs = new List<string>();

                for (var idx = 0; idx < deviceCount; idx++)
                {
                    var device = Marshal.ReadIntPtr(devices, idx * IntPtr.Size);
                    if (device == IntPtr.Zero) continue;

                    var entry = new IntelDeviceEntry { Device = device };
                    if (getDeviceProperties is not null)
                    {
                        var luid = Marshal.AllocHGlobal(8);
                        try
                        {
                            Marshal.WriteInt64(luid, 0);
                            var properties = new DeviceProperties
                            {
                                Size = (uint)Marshal.SizeOf<DeviceProperties>(), Version = 0,
                                DeviceId = luid, DeviceIdSize = 8
                            };
                            var propertyResult = getDeviceProperties(device, ref properties);
                            var low = unchecked((uint)Marshal.ReadInt32(luid));
                            var high = unchecked((uint)Marshal.ReadInt32(luid, 4));
                            if (propertyResult == 0 && properties.VendorId == 0x8086
                                && properties.DeviceIdSize == 8 && (low != 0 || high != 0))
                            {
                                entry.AdapterKey = FormattableString.Invariant($"luid_0x{high:x8}_0x{low:x8}_phys_0");
                                entry.IsIntegrated = (properties.AdapterFlags & 1) != 0;
                                DevicesByKey[entry.AdapterKey] = entry;
                                idLogs.Add($"{entry.AdapterKey}(核显={entry.IsIntegrated})");
                            }
                            else idLogs.Add($"dev{idx}:不可用(0x{propertyResult:X8},v=0x{properties.VendorId:X4})");
                        }
                        finally { Marshal.FreeHGlobal(luid); }
                    }
                    else idLogs.Add("缺少 ctlGetDeviceProperties");

                    // 频率域：收集所有 GPU 域（支持多 Tile / Arc / Core Ultra 多频率域）
                    if (enumFreq is not null && getFreqProperties is not null && _getFreqState is not null)
                    {
                        uint freqCount = 0;
                        var freqRet = enumFreq(device, ref freqCount, IntPtr.Zero);
                        if (freqRet == 0 && freqCount > 0)
                        {
                            var domains = Marshal.AllocHGlobal(checked(IntPtr.Size * (int)freqCount));
                            try
                            {
                                var n = freqCount;
                                freqRet = enumFreq(device, ref n, domains);
                                if (freqRet == 0 && n <= freqCount)
                                {
                                    for (var k = 0; k < n; k++)
                                    {
                                        var domain = Marshal.ReadIntPtr(domains, k * IntPtr.Size);
                                        var props = new FreqProperties { Size = (uint)Marshal.SizeOf<FreqProperties>(), Version = 0 };
                                        var propRet = getFreqProperties(domain, ref props);
                                        if (propRet != 0 || props.Type != FrequencyDomainGpu || domain == IntPtr.Zero) continue;
                                        entry.FreqDomains.Add(domain);
                                    }
                                }
                            }
                            finally { Marshal.FreeHGlobal(domains); }
                        }
                        clockLogs.Add($"dev{idx}:域{entry.FreqDomains.Count}/{freqCount}(0x{freqRet:X8})");
                    }

                    // 温度传感器：优先 GPU 核心最高温，其次设备全局最高温
                    if (enumSensors is not null && getProperties is not null && _getState is not null)
                    {
                        uint sensorCount = 0;
                        var tempRet = enumSensors(device, ref sensorCount, IntPtr.Zero);
                        var bestRank = int.MaxValue;
                        var selectedType = -1;
                        if (tempRet == 0 && sensorCount > 0)
                        {
                            var sensors = Marshal.AllocHGlobal(checked(IntPtr.Size * (int)sensorCount));
                            try
                            {
                                var n = sensorCount;
                                tempRet = enumSensors(device, ref n, sensors);
                                if (tempRet == 0 && n <= sensorCount)
                                {
                                    for (var k = 0; k < n; k++)
                                    {
                                        var sensor = Marshal.ReadIntPtr(sensors, k * IntPtr.Size);
                                        var props = new TempProperties { Size = (uint)Marshal.SizeOf<TempProperties>(), Version = 0 };
                                        var propRet = getProperties(sensor, ref props);
                                        if (propRet != 0 || sensor == IntPtr.Zero) continue;
                                        var rank = props.Type switch { SensorGpu => 0, SensorGlobal => 1, _ => 99 };
                                        if (rank == 99 || rank >= bestRank) continue;
                                        bestRank = rank;
                                        selectedType = props.Type;
                                        entry.TempSensor = sensor;
                                    }
                                }
                            }
                            finally { Marshal.FreeHGlobal(sensors); }
                        }
                        tempLogs.Add($"dev{idx}:type={selectedType}/{sensorCount}(0x{tempRet:X8})");
                    }

                    if (_defaultDevice is null)
                        _defaultDevice = entry;
                }

                // 仅在唯一 Intel 设备时保留单设备帧限句柄与默认属性兼容
                if (deviceCount == 1 && _defaultDevice is not null)
                {
                    _frameDevice = _defaultDevice.Device;
                    _adapterKey = _defaultDevice.AdapterKey;
                    _isIntegrated = _defaultDevice.IsIntegrated;
                }
                else if (_defaultDevice is not null)
                {
                    _adapterKey = _defaultDevice.AdapterKey;
                    _isIntegrated = _defaultDevice.IsIntegrated;
                }

                IdentityStatus = idLogs.Count == 0 ? "无设备" : string.Join("；", idLogs);
                ClockStatus = clockLogs.Count == 0
                    ? "ControlLib.dll 缺少频率接口，将尝试 PowerTelemetry"
                    : "已枚举：" + string.Join("；", clockLogs) + (_getPowerTelemetry is not null ? "（支持 PowerTelemetry 回退）" : "");
                Status = tempLogs.Count == 0
                    ? "ControlLib.dll 缺少温度接口，将尝试 PowerTelemetry"
                    : "已枚举：" + string.Join("；", tempLogs) + (_getPowerTelemetry is not null ? "（支持 PowerTelemetry 回退）" : "");
                PowerStatus = _getPowerTelemetry is not null
                    ? $"使用 ctlPowerTelemetryGet（设备数 {deviceCount}）"
                    : "GPU 功耗不可用：缺少 ctlPowerTelemetryGet";
            }
            finally { Marshal.FreeHGlobal(devices); }
        }
        catch (Exception ex)
        {
            Status = ClockStatus = PowerStatus = "IGCL 异常：" + ex.Message;
        }
    }

    /// <summary>把 IGCL 返回码翻译成可读原因，写进诊断方便在掌机上排查</summary>
    private static string Describe(int ret) => ret switch
    {
        0 => "成功但数量为 0",
        0x40000019 => "0x40000019 缺少 Level Zero 组件",
        0x40000009 => "0x40000009 不支持该结构版本",
        0x40000007 => "0x40000007 资源不可用",
        _ => $"0x{ret:X8}"
    };
}
