using System.Runtime.InteropServices;
using GameLocker.Models;

namespace GameLocker.Services;

/// <summary>
/// 显卡驱动级显示调整统一服务：
/// - AMD Radeon：ADLX（amdadlx64.dll）IADLXDisplayCustomColor（色调 / 饱和度 / 亮度 / 对比度 / 色温）
/// - NVIDIA：NVAPI（nvapi64.dll）数字振动（DVC）+ 色调（HUE），亮度 / 对比度 / 伽马配合 Windows Gamma Ramp
/// - Intel：IGCL（ControlLib.dll）3×3 CSC 色彩矩阵（饱和度 / 色调 / 亮度 / 对比度）+ 锐化（Sharpness）
/// - 通用回退：Windows GDI Gamma Ramp（亮度 / 对比度 / 伽马）
/// </summary>
internal static class GpuDisplayService
{
    internal sealed record ControlSpec(
        DisplayAdjustmentKind Kind,
        string Label,
        string Description,
        int Min,
        int Max,
        int Step,
        int Default,
        int Current,
        string Unit,
        string SourceBadge);

    internal sealed record DisplayState(
        string BackendId,
        string BackendName,
        string VendorLabel,
        string MonitorName,
        string GdiDeviceName,
        bool Supported,
        string Message,
        ControlSpec[] Controls,
        WindowsHdrService.HdrDisplayState Hdr);

    internal sealed class DisplaySnapshot
    {
        public string BackendId { get; init; } = "";
        public string GdiDeviceName { get; init; } = "";
        public Dictionary<DisplayAdjustmentKind, int> Values { get; } = [];
        public ushort[]? OriginalGammaRamp { get; init; }
        public bool UsedGamma { get; set; }
    }

    private interface IDisplayBackend
    {
        string Id { get; }
        string Name { get; }
        string VendorLabel { get; }
        bool Probe(string gdiDeviceName, out string monitorName, out string error, out ControlSpec[] controls);
        (bool Ok, string Message) Apply(string gdiDeviceName, IReadOnlyDictionary<DisplayAdjustmentKind, int> values, DisplaySnapshot? baseline);
    }

    private static readonly object Gate = new();
    private static readonly object CacheGate = new();
    private static DisplayState? _cached;
    private static readonly GammaRampState GammaState = new();

    internal static DisplayState? Cached
    {
        get { lock (CacheGate) return _cached; }
    }

    internal static DisplayState Read(nint hwnd = 0)
    {
        lock (Gate)
        {
            var hdr = WindowsHdrService.GetState(hwnd);
            var gdiName = hdr.GdiDeviceName;
            var primaryVendor = DetectAdapterVendorForDisplay(gdiName);
            var ordered = OrderBackends(primaryVendor);

            var errors = new List<string>();
            foreach (var backend in ordered)
            {
                try
                {
                    if (backend.Probe(gdiName, out var monName, out var err, out var controls) && controls.Length > 0)
                    {
                        var finalName = !string.IsNullOrWhiteSpace(hdr.MonitorName) && hdr.MonitorName != "未检测到显示器"
                            ? hdr.MonitorName
                            : monName;
                        var state = new DisplayState(
                            backend.Id,
                            backend.Name,
                            backend.VendorLabel,
                            finalName,
                            gdiName,
                            Supported: true,
                            Message: $"已连接 {backend.Name}（{controls.Length} 项可调）",
                            Controls: controls,
                            Hdr: hdr);
                        lock (CacheGate) _cached = state;
                        DebugLog.Write($"[画面] 探测成功：backend={backend.Id} vendor={primaryVendor} display={gdiName} controls={controls.Length} hdr={hdr.Supported}/{hdr.Enabled}");
                        return state;
                    }
                    if (!string.IsNullOrWhiteSpace(err)) errors.Add($"{backend.Name}: {err}");
                }
                catch (Exception ex)
                {
                    errors.Add($"{backend.Name}: {ex.Message}");
                    DebugLog.Write($"[画面] 探测后端 {backend.Id} 异常：{ex.Message}");
                }
            }

            var fallback = new DisplayState(
                "none", "未检测到可用后端", primaryVendor,
                hdr.MonitorName, gdiName, false,
                errors.Count > 0 ? string.Join("；", errors) : "未找到可用的显卡显示调整接口",
                [], hdr);
            lock (CacheGate) _cached = fallback;
            return fallback;
        }
    }

    internal static DisplaySnapshot? CaptureSnapshot(nint hwnd = 0)
    {
        lock (Gate)
        {
            var state = Read(hwnd);
            if (!state.Supported) return null;
            var snap = new DisplaySnapshot
            {
                BackendId = state.BackendId,
                GdiDeviceName = state.GdiDeviceName,
                OriginalGammaRamp = GammaRampApi.ReadRamp(state.GdiDeviceName)
            };
            foreach (var c in state.Controls)
                snap.Values[c.Kind] = c.Current;
            return snap;
        }
    }

    internal static (bool Ok, string Message) ApplyProfile(GameDisplayProfile profile, nint hwnd = 0, DisplaySnapshot? baseline = null)
    {
        lock (Gate)
        {
            var state = Read(hwnd);
            if (!state.Supported) return (false, state.Message);

            var values = new Dictionary<DisplayAdjustmentKind, int>();
            foreach (var spec in state.Controls)
            {
                var desired = profile.GetValue(spec.Kind);
                if (desired.HasValue)
                    values[spec.Kind] = Math.Clamp(desired.Value, spec.Min, spec.Max);
            }
            if (values.Count == 0)
                return (true, "未自定义显示参数，保持系统默认");

            var backend = FindBackend(state.BackendId);
            if (backend is null) return (false, "当前显示后端不可用");

            if (baseline is not null && values.Keys.Any(k => k is DisplayAdjustmentKind.Brightness or DisplayAdjustmentKind.Contrast or DisplayAdjustmentKind.Gamma))
                baseline.UsedGamma = true;

            var result = backend.Apply(state.GdiDeviceName, values, baseline);
            DebugLog.Write($"[画面] 应用预设 backend={backend.Id} count={values.Count} ok={result.Ok} msg={result.Message}");
            return result;
        }
    }

    internal static (bool Ok, string Message) ApplySingle(DisplayAdjustmentKind kind, int value, string? preferredBackendId = null, nint hwnd = 0)
    {
        lock (Gate)
        {
            var state = Read(hwnd);
            if (!state.Supported) return (false, state.Message);
            var spec = state.Controls.FirstOrDefault(c => c.Kind == kind);
            if (spec is null) return (false, "当前显卡驱动不支持调整此项目");
            var clamped = Math.Clamp(value, spec.Min, spec.Max);
            var backend = FindBackend(preferredBackendId is { Length: > 0 } ? preferredBackendId : state.BackendId)
                ?? FindBackend(state.BackendId);
            if (backend is null) return (false, "当前显示后端不可用");
            var result = backend.Apply(state.GdiDeviceName, new Dictionary<DisplayAdjustmentKind, int> { [kind] = clamped }, null);
            DebugLog.Write($"[画面] 单项调整 backend={backend.Id} kind={kind} val={clamped} ok={result.Ok} msg={result.Message}");
            return result;
        }
    }

    internal static (bool Ok, string Message) RestoreSnapshot(DisplaySnapshot snapshot)
    {
        lock (Gate)
        {
            try
            {
                var backend = FindBackend(snapshot.BackendId);
                if (backend is not null && snapshot.Values.Count > 0)
                {
                    var result = backend.Apply(snapshot.GdiDeviceName, snapshot.Values, snapshot);
                    if (snapshot.UsedGamma && snapshot.OriginalGammaRamp is { Length: 768 } ramp)
                        GammaRampApi.WriteRamp(snapshot.GdiDeviceName, ramp);
                    DebugLog.Write($"[画面] 恢复快照 backend={snapshot.BackendId} ok={result.Ok}");
                    return result;
                }
                if (snapshot.UsedGamma && snapshot.OriginalGammaRamp is { Length: 768 } fallbackRamp)
                {
                    GammaRampApi.WriteRamp(snapshot.GdiDeviceName, fallbackRamp);
                    return (true, "已恢复系统 Gamma 设置");
                }
                return (true, "无需恢复");
            }
            catch (Exception ex)
            {
                DebugLog.Write($"[画面] 恢复快照失败：{ex.Message}");
                return (false, "恢复画面设置失败：" + ex.Message);
            }
        }
    }

    internal static (bool Ok, string Message) ResetDefaults(nint hwnd = 0)
    {
        lock (Gate)
        {
            var state = Read(hwnd);
            if (!state.Supported) return (false, state.Message);
            var defaults = new Dictionary<DisplayAdjustmentKind, int>();
            foreach (var spec in state.Controls)
                defaults[spec.Kind] = spec.Default;
            var backend = FindBackend(state.BackendId);
            if (backend is null) return (false, "当前显示后端不可用");
            GammaState.Reset();
            if (backend is IntelIgclBackend)
            {
                var intelRes = IntelIgclBackend.ResetPipeline(state.GdiDeviceName);
                if (intelRes.Ok)
                {
                    DebugLog.Write($"[画面] 已恢复 Intel 默认显示配置：{intelRes.Message}");
                    return intelRes;
                }
            }
            return backend.Apply(state.GdiDeviceName, defaults, null);
        }
    }

    /// <summary>打开当前显示器对应的显卡驱动控制软件（AMD Adrenalin / NVIDIA 控制面板或 NVIDIA App / Intel 显卡软件）。</summary>
    internal static (bool Ok, string Message) OpenDriverSoftware(string? backendId = null, string? vendorHint = null)
    {
        var hint = $"{backendId} {vendorHint}".ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(hint.Trim()))
        {
            var cached = Cached;
            hint = $"{cached?.BackendId} {cached?.VendorLabel}".ToUpperInvariant();
        }

        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var candidates = new List<(string Label, string Target, bool IsShell)>();

        void AddAmd()
        {
            candidates.Add(("AMD Software: Adrenalin Edition", Path.Combine(pf, "AMD", "CNext", "CNext", "RadeonSoftware.exe"), false));
            candidates.Add(("AMD Software", Path.Combine(pf, "AMD", "CNext", "CNext", "RSServCmd.exe"), false));
        }

        void AddNvidia()
        {
            candidates.Add(("NVIDIA App", Path.Combine(pf, "NVIDIA Corporation", "NVIDIA App", "CEF", "NVIDIA App.exe"), false));
            candidates.Add(("NVIDIA 控制面板", @"shell:AppsFolder\NVIDIACorp.NVIDIAControlPanel_56jybvy8sckqj!NVIDIACorp.NVIDIAControlPanel", true));
            candidates.Add(("NVIDIA 控制面板", Path.Combine(pf, "NVIDIA Corporation", "Control Panel Client", "nvcplui.exe"), false));
        }

        void AddIntel()
        {
            candidates.Add(("Intel Graphics Software", Path.Combine(pf, "Intel", "Intel Graphics Software", "IntelGraphicsSoftware.exe"), false));
            candidates.Add(("英特尔显卡控制中心", @"shell:AppsFolder\AppUp.IntelGraphicsExperience_8j3eq9eme6ctt!App", true));
            candidates.Add(("英特尔显卡控制中心", Path.Combine(pf, "Intel", "Intel(R) Graphics Command Center", "igfxEM.exe"), false));
        }

        if (hint.Contains("AMD") || hint.Contains("RADEON"))
        {
            AddAmd(); AddNvidia(); AddIntel();
        }
        else if (hint.Contains("NVIDIA") || hint.Contains("NVAPI") || hint.Contains("GEFORCE"))
        {
            AddNvidia(); AddIntel(); AddAmd();
        }
        else if (hint.Contains("INTEL") || hint.Contains("IGCL"))
        {
            AddIntel(); AddNvidia(); AddAmd();
        }
        else
        {
            AddAmd(); AddNvidia(); AddIntel();
        }

        foreach (var (label, target, isShell) in candidates)
        {
            try
            {
                if (!isShell && !File.Exists(target)) continue;
                if (isShell)
                {
                    var psi = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = target,
                        UseShellExecute = true
                    };
                    System.Diagnostics.Process.Start(psi);
                }
                else
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = target,
                        UseShellExecute = true
                    });
                }
                DebugLog.Write($"[画面] 已打开显卡驱动软件：{label} ({target})");
                return (true, $"已打开 {label}");
            }
            catch (Exception ex)
            {
                DebugLog.Write($"[画面] 启动显卡驱动软件失败 {label}: {ex.Message}");
            }
        }
        return (false, "未找到已安装的显卡驱动软件（AMD / NVIDIA / Intel）");
    }

    private static IDisplayBackend? FindBackend(string id) => id switch
    {
        "amd-adlx" => AmdBackend,
        "nvidia-nvapi" => NvidiaBackend,
        "intel-igcl" => IntelBackend,
        "windows-gamma" => GammaBackend,
        _ => null
    };

    private static readonly AmdAdlxBackend AmdBackend = new();
    private static readonly NvidiaNvapiBackend NvidiaBackend = new();
    private static readonly IntelIgclBackend IntelBackend = new();
    private static readonly WindowsGammaBackend GammaBackend = new();

    private static IDisplayBackend[] OrderBackends(string vendorHint)
    {
        var v = vendorHint.ToUpperInvariant();
        if (v.Contains("NVIDIA"))
            return [NvidiaBackend, AmdBackend, IntelBackend, GammaBackend];
        if (v.Contains("AMD") || v.Contains("ATI") || v.Contains("RADEON"))
            return [AmdBackend, NvidiaBackend, IntelBackend, GammaBackend];
        if (v.Contains("INTEL"))
            return [IntelBackend, NvidiaBackend, AmdBackend, GammaBackend];
        return [AmdBackend, NvidiaBackend, IntelBackend, GammaBackend];
    }

    private static string DetectAdapterVendorForDisplay(string gdiDeviceName)
    {
        try
        {
            var dd = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>(), DeviceName = "", DeviceString = "", DeviceID = "", DeviceKey = "" };
            string? primaryFallback = null;
            for (uint i = 0; EnumDisplayDevices(null, i, ref dd, 0); i++)
            {
                if (!string.IsNullOrWhiteSpace(gdiDeviceName)
                    && string.Equals(dd.DeviceName?.TrimEnd('\0'), gdiDeviceName, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(dd.DeviceString))
                {
                    return dd.DeviceString.TrimEnd('\0');
                }
                if (primaryFallback is null && (dd.StateFlags & 0x4) != 0 && !string.IsNullOrWhiteSpace(dd.DeviceString))
                    primaryFallback = dd.DeviceString.TrimEnd('\0');
                dd.Size = Marshal.SizeOf<DisplayDevice>();
            }
            if (!string.IsNullOrWhiteSpace(primaryFallback)) return primaryFallback;
        }
        catch { }
        return "";
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DisplayDevice lpDisplayDevice, uint dwFlags);

    // =========================================================================
    // 1. AMD ADLX Backend (amdadlx64.dll)
    //    Vtable indices verified against GPUOpen-LibrariesAndSDKs/ADLX:
    //    - IADLXSystem: [3] GetDisplaysServices
    //    - IADLXDisplayServices: [4] GetDisplays, [16] GetCustomColor
    //    - IADLXDisplayList: [5] Begin, [6] End, [11] At_DisplayList
    //    - IADLXDisplay: [6] Name
    //    - IADLXDisplayCustomColor:
    //        [3..6]   IsHueSupported / GetHueRange / GetHue / SetHue
    //        [7..10]  IsSaturationSupported / GetSaturationRange / GetSaturation / SetSaturation
    //        [11..14] IsBrightnessSupported / GetBrightnessRange / GetBrightness / SetBrightness
    //        [15..18] IsContrastSupported / GetContrastRange / GetContrast / SetContrast
    //        [19..22] IsTemperatureSupported / GetTemperatureRange / GetTemperature / SetTemperature
    // =========================================================================
    private sealed class AmdAdlxBackend : IDisplayBackend
    {
        public string Id => "amd-adlx";
        public string Name => "AMD ADLX";
        public string VendorLabel => "AMD Radeon";

        public bool Probe(string gdiDeviceName, out string monitorName, out string error, out ControlSpec[] controls)
        {
            monitorName = "";
            error = "";
            controls = [];
            try
            {
                using var session = new AdlxColorSession();
                monitorName = session.DisplayName;
                var list = new List<ControlSpec>();
                TryAdd(list, session, DisplayAdjustmentKind.Brightness, "亮度", "调整显示器整体亮度（AMD ADLX）", 11, 12, 13, "", 0);
                TryAdd(list, session, DisplayAdjustmentKind.Contrast, "对比度", "增强明暗层次与画面反差（AMD ADLX）", 15, 16, 17, "", 100);
                TryAdd(list, session, DisplayAdjustmentKind.Saturation, "饱和度", "提升或降低色彩鲜艳度（AMD ADLX）", 7, 8, 9, "", 100);
                TryAdd(list, session, DisplayAdjustmentKind.Hue, "色调", "整体色相偏移角度（AMD ADLX）", 3, 4, 5, "°", 0);
                TryAdd(list, session, DisplayAdjustmentKind.Temperature, "色温", "调整画面冷暖倾向（AMD ADLX）", 19, 20, 21, "K", 6500);
                controls = list.ToArray();
                if (controls.Length == 0) error = "当前显示器不支持 AMD 自定义颜色";
                return controls.Length > 0;
            }
            catch (DllNotFoundException) { error = "未安装 amdadlx64.dll"; return false; }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        private static void TryAdd(List<ControlSpec> list, AdlxColorSession s, DisplayAdjustmentKind kind,
            string label, string desc, int slotSupported, int slotRange, int slotGet, string unit, int fallbackDefault)
        {
            if (!s.ReadProperty(slotSupported, slotRange, slotGet, out var range, out var current)) return;
            var def = fallbackDefault >= range.Minimum && fallbackDefault <= range.Maximum
                ? fallbackDefault
                : (range.Minimum + range.Maximum) / 2;
            list.Add(new ControlSpec(kind, label, desc, range.Minimum, range.Maximum, Math.Max(1, range.Step), def, current, unit, "ADLX"));
        }

        public (bool Ok, string Message) Apply(string gdiDeviceName, IReadOnlyDictionary<DisplayAdjustmentKind, int> values, DisplaySnapshot? baseline)
        {
            try
            {
                using var session = new AdlxColorSession();
                var applied = 0;
                foreach (var (kind, value) in values)
                {
                    var (slotSupported, slotRange, slotSet) = kind switch
                    {
                        DisplayAdjustmentKind.Hue => (3, 4, 6),
                        DisplayAdjustmentKind.Saturation => (7, 8, 10),
                        DisplayAdjustmentKind.Brightness => (11, 12, 14),
                        DisplayAdjustmentKind.Contrast => (15, 16, 18),
                        DisplayAdjustmentKind.Temperature => (19, 20, 22),
                        _ => (-1, -1, -1)
                    };
                    if (slotSet < 0) continue;
                    if (session.WriteProperty(slotSupported, slotRange, slotSet, value)) applied++;
                }
                return applied > 0 ? (true, $"已通过 AMD ADLX 应用 {applied} 项显示调整") : (false, "AMD 驱动未接受所选显示调整");
            }
            catch (Exception ex) { return (false, "AMD ADLX 调整失败：" + ex.Message); }
        }

        private sealed class AdlxColorSession : IDisposable
        {
            private const ulong InitializeVersion = (2UL << 48) | 125UL;
            private IntPtr _library, _system, _displayServices, _displayList, _display, _customColor;
            private bool _ownsInit;
            private TerminateDelegate? _terminate;

            [StructLayout(LayoutKind.Sequential)]
            public struct IntRange { public int Minimum; public int Maximum; public int Step; }

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int InitDel(ulong version, out IntPtr system);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int TerminateDelegate();
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetObjDel(IntPtr self, out IntPtr obj);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetCustomColorDel(IntPtr self, IntPtr display, out IntPtr color);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint ListPosDel(IntPtr self);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ListAtDel(IntPtr self, uint index, out IntPtr obj);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int NameDel(IntPtr self, out IntPtr namePtr);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int IsSupportedDel(IntPtr self, out byte supported);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetRangeDel(IntPtr self, out IntRange range);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetIntDel(IntPtr self, out int value);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetIntDel(IntPtr self, int value);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ReleaseDel(IntPtr self);

            public string DisplayName { get; } = "AMD 显示器";

            public AdlxColorSession()
            {
                try
                {
                    var path = Path.Combine(Environment.SystemDirectory, "amdadlx64.dll");
                    if (!File.Exists(path)) throw new DllNotFoundException(path);
                    _library = NativeLibrary.Load(path);
                    var init = Marshal.GetDelegateForFunctionPointer<InitDel>(NativeLibrary.GetExport(_library, "ADLXInitialize"));
                    _terminate = Marshal.GetDelegateForFunctionPointer<TerminateDelegate>(NativeLibrary.GetExport(_library, "ADLXTerminate"));
                    var st = init(InitializeVersion, out _system);
                    if (st is not (0 or 1 or 2) || _system == IntPtr.Zero)
                        throw new InvalidOperationException($"ADLX 初始化失败（{st}）");
                    _ownsInit = st != 2;

                    Check(Call<GetObjDel>(_system, 3)(_system, out _displayServices), "获取显示服务");
                    Check(Call<GetObjDel>(_displayServices, 4)(_displayServices, out _displayList), "获取显示器列表");
                    var begin = Call<ListPosDel>(_displayList, 5)(_displayList);
                    var end = Call<ListPosDel>(_displayList, 6)(_displayList);
                    for (var i = begin; i < end; i++)
                    {
                        IntPtr d = IntPtr.Zero, cc = IntPtr.Zero;
                        try
                        {
                            if (!Ok(Call<ListAtDel>(_displayList, 11)(_displayList, i, out d)) || d == IntPtr.Zero) continue;
                            if (!Ok(Call<GetCustomColorDel>(_displayServices, 16)(_displayServices, d, out cc)) || cc == IntPtr.Zero) continue;
                            _display = d; d = IntPtr.Zero;
                            _customColor = cc; cc = IntPtr.Zero;
                            if (Ok(Call<NameDel>(_display, 6)(_display, out var namePtr)) && namePtr != IntPtr.Zero)
                            {
                                var name = Marshal.PtrToStringAnsi(namePtr);
                                if (!string.IsNullOrWhiteSpace(name)) DisplayName = name;
                            }
                            return;
                        }
                        finally { Rel(cc); Rel(d); }
                    }
                    throw new InvalidOperationException("未找到支持自定义颜色的 AMD 显示器");
                }
                catch { Dispose(); throw; }
            }

            public bool ReadProperty(int slotSupported, int slotRange, int slotGet, out IntRange range, out int current)
            {
                range = default;
                current = 0;
                if (!Ok(Call<IsSupportedDel>(_customColor, slotSupported)(_customColor, out var sup)) || sup == 0) return false;
                if (!Ok(Call<GetRangeDel>(_customColor, slotRange)(_customColor, out range))) return false;
                if (range.Maximum <= range.Minimum) return false;
                if (!Ok(Call<GetIntDel>(_customColor, slotGet)(_customColor, out current))) return false;
                return true;
            }

            public bool WriteProperty(int slotSupported, int slotRange, int slotSet, int value)
            {
                if (!Ok(Call<IsSupportedDel>(_customColor, slotSupported)(_customColor, out var sup)) || sup == 0) return false;
                if (!Ok(Call<GetRangeDel>(_customColor, slotRange)(_customColor, out var range))) return false;
                var clamped = Math.Clamp(value, range.Minimum, range.Maximum);
                return Ok(Call<SetIntDel>(_customColor, slotSet)(_customColor, clamped));
            }

            private static bool Ok(int st) => st is 0 or 1 or 2;
            private static void Check(int st, string op) { if (!Ok(st)) throw new InvalidOperationException($"ADLX {op}失败（{st}）"); }
            private static T Call<T>(IntPtr inst, int slot) where T : Delegate
                => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(inst), slot * IntPtr.Size));
            private static void Rel(IntPtr ptr) { if (ptr != IntPtr.Zero) try { Call<ReleaseDel>(ptr, 1)(ptr); } catch { } }

            public void Dispose()
            {
                Rel(_customColor); _customColor = IntPtr.Zero;
                Rel(_display); _display = IntPtr.Zero;
                Rel(_displayList); _displayList = IntPtr.Zero;
                Rel(_displayServices); _displayServices = IntPtr.Zero;
                _system = IntPtr.Zero;
                if (_ownsInit) { try { _terminate?.Invoke(); } catch { } _ownsInit = false; }
                if (_library != IntPtr.Zero) { try { NativeLibrary.Free(_library); } catch { } _library = IntPtr.Zero; }
            }
        }
    }

    // =========================================================================
    // 2. NVIDIA NVAPI Backend (nvapi64.dll)
    //    - Digital Vibrance (数字振动/饱和度): GetDVCInfoEx (0x0E45002D) / SetDVCLevelEx (0x4A82C2B1)
    //    - Hue (色调): GetHUEInfo (0x95B64341) / SetHUEAngle (0xF5A0F22C)
    //    - Brightness / Contrast / Gamma: Windows Gamma Ramp（与 NVIDIA 控制面板桌面颜色设置一致）
    // =========================================================================
    private sealed class NvidiaNvapiBackend : IDisplayBackend
    {
        public string Id => "nvidia-nvapi";
        public string Name => "NVIDIA NVAPI";
        public string VendorLabel => "NVIDIA GeForce";

        public bool Probe(string gdiDeviceName, out string monitorName, out string error, out ControlSpec[] controls)
        {
            monitorName = "";
            error = "";
            controls = [];
            var list = new List<ControlSpec>();
            try
            {
                using var api = new NvDisplayApi();
                if (!api.HasActiveDisplay)
                {
                    error = "当前没有直连 NVIDIA GPU 的活动显示器";
                    return false;
                }
                monitorName = "NVIDIA 显示器";
                if (api.TryReadDvc(out var dvc))
                {
                    list.Add(new ControlSpec(
                        DisplayAdjustmentKind.Saturation,
                        "数字振动",
                        "NVIDIA 控制面板数字振动（色彩饱和度）",
                        dvc.MinLevel, dvc.MaxLevel, 1,
                        dvc.DefaultLevel, dvc.CurrentLevel, "%", "NVAPI"));
                }
                if (api.TryReadHue(out var hue))
                {
                    list.Add(new ControlSpec(
                        DisplayAdjustmentKind.Hue,
                        "色调",
                        "NVIDIA 显示器色调角度偏移",
                        0, 359, 1,
                        (int)hue.DefaultHueAngle, (int)hue.CurrentHueAngle, "°", "NVAPI"));
                }
                // 补充亮度、对比度、伽马（SDR 下通过 Gamma Ramp 实现，与 NV 控制面板一致）
                list.Add(GammaState.MakeBrightnessSpec("Gamma"));
                list.Add(GammaState.MakeContrastSpec("Gamma"));
                list.Add(GammaState.MakeGammaSpec("Gamma"));
                controls = list.ToArray();
                return controls.Length > 0;
            }
            catch (DllNotFoundException) { error = "未安装 nvapi64.dll"; return false; }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        public (bool Ok, string Message) Apply(string gdiDeviceName, IReadOnlyDictionary<DisplayAdjustmentKind, int> values, DisplaySnapshot? baseline)
        {
            var nvCount = 0;
            var gammaDirty = false;
            var errors = new List<string>();
            try
            {
                using var api = new NvDisplayApi();
                if (values.TryGetValue(DisplayAdjustmentKind.Saturation, out var dvc))
                {
                    if (api.TryWriteDvc(dvc)) nvCount++;
                    else errors.Add("数字振动写入失败");
                }
                if (values.TryGetValue(DisplayAdjustmentKind.Hue, out var hue))
                {
                    if (api.TryWriteHue(hue)) nvCount++;
                    else errors.Add("色调写入失败");
                }
            }
            catch (Exception ex)
            {
                if (values.ContainsKey(DisplayAdjustmentKind.Saturation) || values.ContainsKey(DisplayAdjustmentKind.Hue))
                    errors.Add("NVAPI: " + ex.Message);
            }

            if (GammaState.UpdateFromDictionary(values))
            {
                gammaDirty = true;
                if (!GammaState.Apply(gdiDeviceName))
                    errors.Add("Gamma 写入失败（HDR 开启时系统可能会忽略 Gamma 表）");
            }

            if (errors.Count == 0)
                return (true, $"已应用 NVIDIA 画面调整（驱动 {nvCount} 项{(gammaDirty ? " + Gamma" : "")}）");
            return (nvCount > 0, string.Join("；", errors));
        }

        private sealed class NvDisplayApi : IDisposable
        {
            private const uint IdInitialize = 0x0150E828;
            private const uint IdUnload = 0xD22BDD7E;
            private const uint IdEnumDisplayHandle = 0x9ABDD40D;
            private const uint IdGetAssociatedOutputId = 0xD995937E;
            private const uint IdGetDvcInfoEx = 0x0E45002D;
            private const uint IdSetDvcLevelEx = 0x4A82C2B1;
            private const uint IdGetHueInfo = 0x95B64341;
            private const uint IdSetHueAngle = 0xF5A0F22C;

            private IntPtr _library, _displayHandle;
            private uint _outputId;
            private bool _initialized;
            private QueryDel _query = null!;
            private NoArgsDel? _unload;

            [StructLayout(LayoutKind.Sequential)]
            public struct DvcInfoEx
            {
                public uint Version;
                public int CurrentLevel;
                public int MinLevel;
                public int MaxLevel;
                public int DefaultLevel;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct HueInfo
            {
                public uint Version;
                public uint CurrentHueAngle;
                public uint DefaultHueAngle;
            }

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr QueryDel(uint id);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NoArgsDel();
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int EnumDisplayDel(int index, out IntPtr handle);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetOutputIdDel(IntPtr handle, out uint outputId);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DvcDel(IntPtr handle, uint outputId, ref DvcInfoEx info);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetHueDel(IntPtr handle, uint outputId, ref HueInfo info);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SetHueDel(IntPtr handle, uint outputId, uint angle);

            public bool HasActiveDisplay => _displayHandle != IntPtr.Zero;

            public NvDisplayApi()
            {
                try
                {
                    var path = Path.Combine(Environment.SystemDirectory, "nvapi64.dll");
                    if (!File.Exists(path)) throw new DllNotFoundException(path);
                    _library = NativeLibrary.Load(path);
                    _query = Marshal.GetDelegateForFunctionPointer<QueryDel>(NativeLibrary.GetExport(_library, "nvapi_QueryInterface"));
                    _unload = Fn<NoArgsDel>(IdUnload);
                    var init = Fn<NoArgsDel>(IdInitialize);
                    if (init() != 0) throw new InvalidOperationException("NVAPI 初始化失败");
                    _initialized = true;

                    var enumDisplay = Fn<EnumDisplayDel>(IdEnumDisplayHandle);
                    var getOutputId = Fn<GetOutputIdDel>(IdGetAssociatedOutputId);
                    if (enumDisplay(0, out var handle) == 0 && handle != IntPtr.Zero)
                    {
                        _displayHandle = handle;
                        if (getOutputId(handle, out var outId) == 0)
                            _outputId = outId;
                    }
                }
                catch { Dispose(); throw; }
            }

            public bool TryReadDvc(out DvcInfoEx info)
            {
                info = new DvcInfoEx { Version = (uint)Marshal.SizeOf<DvcInfoEx>() | (1u << 16) };
                if (_displayHandle == IntPtr.Zero) return false;
                var fn = TryFn<DvcDel>(IdGetDvcInfoEx);
                return fn is not null && fn(_displayHandle, _outputId, ref info) == 0 && info.MaxLevel > info.MinLevel;
            }

            public bool TryWriteDvc(int level)
            {
                if (!TryReadDvc(out var info)) return false;
                info.CurrentLevel = Math.Clamp(level, info.MinLevel, info.MaxLevel);
                var fn = TryFn<DvcDel>(IdSetDvcLevelEx);
                return fn is not null && fn(_displayHandle, _outputId, ref info) == 0;
            }

            public bool TryReadHue(out HueInfo info)
            {
                info = new HueInfo { Version = (uint)Marshal.SizeOf<HueInfo>() | (1u << 16) };
                if (_displayHandle == IntPtr.Zero) return false;
                var fn = TryFn<GetHueDel>(IdGetHueInfo);
                return fn is not null && fn(_displayHandle, _outputId, ref info) == 0;
            }

            public bool TryWriteHue(int angle)
            {
                if (_displayHandle == IntPtr.Zero) return false;
                var fn = TryFn<SetHueDel>(IdSetHueAngle);
                var normalized = (uint)((angle % 360 + 360) % 360);
                return fn is not null && fn(_displayHandle, _outputId, normalized) == 0;
            }

            private T Fn<T>(uint id) where T : Delegate
                => TryFn<T>(id) ?? throw new InvalidOperationException($"驱动未提供 NVAPI 接口 0x{id:X8}");

            private T? TryFn<T>(uint id) where T : Delegate
            {
                var p = _query(id);
                return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(p);
            }

            public void Dispose()
            {
                if (_initialized) { try { _unload?.Invoke(); } catch { } _initialized = false; }
                if (_library != IntPtr.Zero) { try { NativeLibrary.Free(_library); } catch { } _library = IntPtr.Zero; }
            }
        }
    }

    // =========================================================================
    // 3. Intel IGCL Backend (ControlLib.dll)
    //    Struct layouts verified directly against intel/drivers.gpu.control-library include/igcl_api.h:
    //    - ctlEnumerateDisplayOutputs
    //    - ctlPixelTransformationGetConfig / ctlPixelTransformationSetConfig (3x3 CSC matrix block)
    //    - ctlGetSharpnessCaps / ctlGetCurrentSharpness / ctlSetCurrentSharpness
    // =========================================================================
    private sealed class IntelIgclBackend : IDisplayBackend
    {
        public string Id => "intel-igcl";
        public string Name => "Intel IGCL";
        public string VendorLabel => "Intel Graphics";

        private static int _curBrightness;      // -50..50 (0 = neutral)
        private static int _curContrast = 100;  // 50..150 (100 = neutral)
        private static int _curSaturation = 100;// 0..200 (100 = neutral)
        private static int _curHue;             // -180..180 (0 = neutral)

        public bool Probe(string gdiDeviceName, out string monitorName, out string error, out ControlSpec[] controls)
        {
            monitorName = "";
            error = "";
            controls = [];
            try
            {
                using var api = new IgclDisplayApi();
                if (!api.HasDisplay)
                {
                    error = "未找到活动 Intel 显示输出";
                    return false;
                }
                monitorName = "Intel 显示器";
                var list = new List<ControlSpec>();
                if (api.SupportsCscMatrix())
                {
                    list.Add(new ControlSpec(DisplayAdjustmentKind.Brightness, "亮度", "通过 Intel 显示色彩矩阵调整画面明暗", -50, 50, 1, 0, _curBrightness, "", "IGCL"));
                    list.Add(new ControlSpec(DisplayAdjustmentKind.Contrast, "对比度", "通过 Intel 显示色彩矩阵调整反差层次", 50, 150, 1, 100, _curContrast, "%", "IGCL"));
                    list.Add(new ControlSpec(DisplayAdjustmentKind.Saturation, "饱和度", "BT.709 色彩矩阵数字振动（不侵入游戏进程）", 0, 200, 1, 100, _curSaturation, "%", "IGCL"));
                    list.Add(new ControlSpec(DisplayAdjustmentKind.Hue, "色调", "绕亮度轴旋转画面色相", -180, 180, 1, 0, _curHue, "°", "IGCL"));
                }
                if (api.TryReadSharpness(out var sharpMin, out var sharpMax, out var sharpStep, out var sharpDefault, out var sharpCurrent))
                {
                    list.Add(new ControlSpec(DisplayAdjustmentKind.Sharpness, "锐化", "Intel 驱动级图像锐化滤镜", sharpMin, sharpMax, sharpStep, sharpDefault, sharpCurrent, "", "IGCL"));
                }
                if (list.Count == 0)
                {
                    error = "当前 Intel 核显驱动未开放色彩矩阵或锐化接口";
                    return false;
                }
                controls = list.ToArray();
                return true;
            }
            catch (DllNotFoundException) { error = "未安装 ControlLib.dll"; return false; }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        public (bool Ok, string Message) Apply(string gdiDeviceName, IReadOnlyDictionary<DisplayAdjustmentKind, int> values, DisplaySnapshot? baseline)
        {
            var applied = 0;
            var errors = new List<string>();
            try
            {
                using var api = new IgclDisplayApi();
                if (!api.HasDisplay) return (false, "未找到活动 Intel 显示输出");

                var cscChanged = false;
                if (values.TryGetValue(DisplayAdjustmentKind.Brightness, out var b)) { _curBrightness = Math.Clamp(b, -50, 50); cscChanged = true; }
                if (values.TryGetValue(DisplayAdjustmentKind.Contrast, out var c)) { _curContrast = Math.Clamp(c, 50, 150); cscChanged = true; }
                if (values.TryGetValue(DisplayAdjustmentKind.Saturation, out var s)) { _curSaturation = Math.Clamp(s, 0, 200); cscChanged = true; }
                if (values.TryGetValue(DisplayAdjustmentKind.Hue, out var h)) { _curHue = Math.Clamp(h, -180, 180); cscChanged = true; }

                if (cscChanged)
                {
                    if (api.WriteCscMatrix(_curBrightness, _curContrast, _curSaturation, _curHue, out var msg))
                        applied++;
                    else
                        errors.Add(msg);
                }
                if (values.TryGetValue(DisplayAdjustmentKind.Sharpness, out var sharp))
                {
                    if (api.WriteSharpness(sharp, out var msg))
                        applied++;
                    else
                        errors.Add(msg);
                }
            }
            catch (Exception ex)
            {
                return (false, "Intel IGCL 调整失败：" + ex.Message);
            }

            if (errors.Count > 0) return (applied > 0, string.Join("；", errors));
            return (true, applied > 0 ? $"已通过 Intel IGCL 应用显示调整" : "无需更新");
        }

        internal static (bool Ok, string Message) ResetPipeline(string gdiDeviceName)
        {
            try
            {
                using var api = new IgclDisplayApi();
                if (!api.HasDisplay) return (false, "未找到活动 Intel 显示输出");
                _curBrightness = 0; _curContrast = 100; _curSaturation = 100; _curHue = 0;
                return api.RestoreDefaults();
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        private sealed class IgclDisplayApi : IDisposable
        {
            private const uint CtlResultSuccess = 0;
            private const int QueryCapability = 0;
            private const int OpRestoreDefault = 1;
            private const int OpSetCustom = 2;
            private const int BlockTypeMatrix = 3;
            private const int BlockTypeMatrixAndOffsets = 4;

            private IntPtr _module, _apiHandle, _displayHandle;
            private bool _initialized;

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
            private struct ColorPrimaries
            {
                public uint Size; public byte Version;
                public double xR, yR, xG, yG, xB, yB, xW, yW;
            }

            [StructLayout(LayoutKind.Sequential, Pack = 8)]
            private struct PixelFormat
            {
                public uint Size; public byte Version;
                public uint BitsPerColor;
                public byte IsFloat;
                public int EncodingType;
                public int ColorSpace;
                public int ColorModel;
                public ColorPrimaries ColorPrimaries;
                public double MaxBrightness;
                public double MinBrightness;
            }

            [StructLayout(LayoutKind.Sequential, Pack = 8)]
            private struct MatrixConfig
            {
                public uint Size; public byte Version;
                public double Pre0, Pre1, Pre2;
                public double Post0, Post1, Post2;
                public double M00, M01, M02;
                public double M10, M11, M12;
                public double M20, M21, M22;
            }

            [StructLayout(LayoutKind.Explicit, Size = 128)]
            private struct PixTxConfig
            {
                [FieldOffset(0)] public MatrixConfig MatrixConfig;
            }

            [StructLayout(LayoutKind.Sequential, Pack = 8)]
            private struct BlockConfig
            {
                public uint Size; public byte Version;
                public uint BlockId;
                public int BlockType;
                public PixTxConfig Config;
            }

            [StructLayout(LayoutKind.Sequential, Pack = 8)]
            private struct PipeGetConfig
            {
                public uint Size; public byte Version;
                public int QueryType;
                public PixelFormat InputPixelFormat;
                public PixelFormat OutputPixelFormat;
                public uint NumBlocks;
                public IntPtr PBlockConfigs;
            }

            [StructLayout(LayoutKind.Sequential, Pack = 8)]
            private struct PipeSetConfig
            {
                public uint Size; public byte Version;
                public int OperationType;
                public uint Flags;
                public uint NumBlocks;
                public IntPtr PBlockConfigs;
            }

            [StructLayout(LayoutKind.Sequential, Pack = 4)]
            private struct PropertyRangeInfo
            {
                public float Min;
                public float Max;
                public float Step;
                public float Default;
            }

            [StructLayout(LayoutKind.Sequential, Pack = 4)]
            private struct SharpnessFilterProps
            {
                public uint FilterType;
                public PropertyRangeInfo FilterDetails;
            }

            [StructLayout(LayoutKind.Sequential, Pack = 8)]
            private struct SharpnessCaps
            {
                public uint Size; public byte Version;
                public uint SupportedFilterFlags;
                public byte NumFilterTypes;
                public IntPtr PFilterProperty;
            }

            [StructLayout(LayoutKind.Sequential, Pack = 4)]
            private struct SharpnessSettings
            {
                public uint Size; public byte Version;
                public byte Enable;
                public uint FilterType;
                public float Intensity;
            }

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint InitDel(ref InitArgs args, out IntPtr api);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint CloseDel(IntPtr api);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint EnumDel(IntPtr parent, ref uint count, IntPtr items);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint GetPixTxDel(IntPtr display, ref PipeGetConfig args);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint SetPixTxDel(IntPtr display, ref PipeSetConfig args);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint GetSharpCapsDel(IntPtr display, ref SharpnessCaps caps);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint SharpSettingsDel(IntPtr display, ref SharpnessSettings settings);

            private GetPixTxDel? _getPixTx;
            private SetPixTxDel? _setPixTx;
            private GetSharpCapsDel? _getSharpCaps;
            private SharpSettingsDel? _getSharp;
            private SharpSettingsDel? _setSharp;

            public bool HasDisplay => _displayHandle != IntPtr.Zero;

            public IgclDisplayApi()
            {
                try
                {
                    var path = Path.Combine(Environment.SystemDirectory, "ControlLib.dll");
                    if (!File.Exists(path)) throw new DllNotFoundException(path);
                    _module = NativeLibrary.Load(path);
                    var init = Fn<InitDel>("ctlInit") ?? throw new EntryPointNotFoundException("ctlInit");
                    var enumDev = Fn<EnumDel>("ctlEnumerateDevices") ?? throw new EntryPointNotFoundException("ctlEnumerateDevices");
                    var enumDisp = Fn<EnumDel>("ctlEnumerateDisplayOutputs") ?? throw new EntryPointNotFoundException("ctlEnumerateDisplayOutputs");
                    _getPixTx = Fn<GetPixTxDel>("ctlPixelTransformationGetConfig");
                    _setPixTx = Fn<SetPixTxDel>("ctlPixelTransformationSetConfig");
                    _getSharpCaps = Fn<GetSharpCapsDel>("ctlGetSharpnessCaps");
                    _getSharp = Fn<SharpSettingsDel>("ctlGetCurrentSharpness");
                    _setSharp = Fn<SharpSettingsDel>("ctlSetCurrentSharpness");

                    var args = new InitArgs { Size = (uint)Marshal.SizeOf<InitArgs>(), Version = 0, AppVersion = 0x0001_0001, Flags = 0 };
                    if (init(ref args, out _apiHandle) != CtlResultSuccess || _apiHandle == IntPtr.Zero)
                        throw new InvalidOperationException("IGCL ctlInit 失败");
                    _initialized = true;

                    uint devCount = 0;
                    if (enumDev(_apiHandle, ref devCount, IntPtr.Zero) != CtlResultSuccess || devCount == 0)
                        return;
                    var devBuf = Marshal.AllocHGlobal(IntPtr.Size * (int)devCount);
                    try
                    {
                        if (enumDev(_apiHandle, ref devCount, devBuf) != CtlResultSuccess) return;
                        for (var i = 0; i < devCount; i++)
                        {
                            var dev = Marshal.ReadIntPtr(devBuf, i * IntPtr.Size);
                            if (dev == IntPtr.Zero) continue;
                            uint dispCount = 0;
                            if (enumDisp(dev, ref dispCount, IntPtr.Zero) != CtlResultSuccess || dispCount == 0) continue;
                            var dispBuf = Marshal.AllocHGlobal(IntPtr.Size * (int)dispCount);
                            try
                            {
                                if (enumDisp(dev, ref dispCount, dispBuf) != CtlResultSuccess) continue;
                                for (var j = 0; j < dispCount; j++)
                                {
                                    var h = Marshal.ReadIntPtr(dispBuf, j * IntPtr.Size);
                                    if (h == IntPtr.Zero) continue;
                                    // 优先挑一个能读到 PixTx 或 Sharpness 能力的活动输出
                                    _displayHandle = h;
                                    if (FindCscBlock(out _, out _) || TryReadSharpness(out _, out _, out _, out _, out _))
                                        return;
                                }
                            }
                            finally { Marshal.FreeHGlobal(dispBuf); }
                        }
                    }
                    finally { Marshal.FreeHGlobal(devBuf); }
                }
                catch { Dispose(); throw; }
            }

            public bool SupportsCscMatrix() => FindCscBlock(out _, out _);

            private bool FindCscBlock(out uint blockId, out int blockType)
            {
                blockId = 0;
                blockType = 0;
                if (_displayHandle == IntPtr.Zero || _getPixTx is null) return false;

                var req = new PipeGetConfig
                {
                    Size = (uint)Marshal.SizeOf<PipeGetConfig>(),
                    Version = 0,
                    QueryType = QueryCapability
                };
                if (_getPixTx(_displayHandle, ref req) != CtlResultSuccess || req.NumBlocks == 0) return false;

                var blockSize = Marshal.SizeOf<BlockConfig>();
                var buf = Marshal.AllocHGlobal(blockSize * (int)req.NumBlocks);
                try
                {
                    // Zero-init and set Size on every BlockConfig
                    for (var i = 0; i < req.NumBlocks * blockSize; i++) Marshal.WriteByte(buf, i, 0);
                    for (var i = 0; i < req.NumBlocks; i++)
                        Marshal.WriteInt32(buf, i * blockSize, blockSize);
                    req.PBlockConfigs = buf;
                    if (_getPixTx(_displayHandle, ref req) != CtlResultSuccess) return false;

                    for (var i = 0; i < req.NumBlocks; i++)
                    {
                        var blk = Marshal.PtrToStructure<BlockConfig>(buf + i * blockSize);
                        if (blk.BlockType is BlockTypeMatrixAndOffsets or BlockTypeMatrix)
                        {
                            blockId = blk.BlockId;
                            blockType = blk.BlockType;
                            return true;
                        }
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
                return false;
            }

            public bool WriteCscMatrix(int brightness, int contrast, int saturation, int hue, out string message)
            {
                message = "";
                if (_setPixTx is null) { message = "ControlLib.dll 缺少色彩矩阵写入接口"; return false; }
                if (!FindCscBlock(out var blockId, out var blockType)) { message = "当前显示器不支持 Intel 3×3 CSC 色彩矩阵"; return false; }

                // BT.709 亮度权重 + 饱和度 + 色相旋转 + 对比度缩放 + 亮度偏移
                double sat = saturation / 100.0;
                double con = contrast / 100.0;
                double off = brightness / 100.0 * 0.5;
                double rad = hue * Math.PI / 180.0;
                double cos = Math.Cos(rad);
                double sin = Math.Sin(rad);

                const double wr = 0.2126, wg = 0.7152, wb = 0.0722;
                double sr = (1.0 - sat) * wr;
                double sg = (1.0 - sat) * wg;
                double sb = (1.0 - sat) * wb;

                // Saturation matrix S
                double[,] sMat =
                {
                    { sr + sat, sg,       sb       },
                    { sr,       sg + sat, sb       },
                    { sr,       sg,       sb + sat }
                };

                // Hue rotation matrix around (1,1,1) axis
                double u = cos, w = sin;
                double[,] hMat =
                {
                    { 0.213 + u * 0.787 - w * 0.213, 0.715 - u * 0.715 - w * 0.715, 0.072 - u * 0.072 + w * 0.928 },
                    { 0.213 - u * 0.213 + w * 0.143, 0.715 + u * 0.285 + w * 0.140, 0.072 - u * 0.072 - w * 0.283 },
                    { 0.213 - u * 0.213 - w * 0.787, 0.715 - u * 0.715 + w * 0.715, 0.072 + u * 0.928 + w * 0.072 }
                };

                // Multiply M = con * (hMat * sMat)
                var m = new double[3, 3];
                for (var r = 0; r < 3; r++)
                    for (var c = 0; c < 3; c++)
                        m[r, c] = con * (hMat[r, 0] * sMat[0, c] + hMat[r, 1] * sMat[1, c] + hMat[r, 2] * sMat[2, c]);

                var blk = new BlockConfig
                {
                    Size = (uint)Marshal.SizeOf<BlockConfig>(),
                    Version = 0,
                    BlockId = blockId,
                    BlockType = blockType,
                    Config = new PixTxConfig
                    {
                        MatrixConfig = new MatrixConfig
                        {
                            Size = (uint)Marshal.SizeOf<MatrixConfig>(),
                            Version = 0,
                            Pre0 = 0, Pre1 = 0, Pre2 = 0,
                            Post0 = blockType == BlockTypeMatrixAndOffsets ? off : 0,
                            Post1 = blockType == BlockTypeMatrixAndOffsets ? off : 0,
                            Post2 = blockType == BlockTypeMatrixAndOffsets ? off : 0,
                            M00 = m[0, 0], M01 = m[0, 1], M02 = m[0, 2],
                            M10 = m[1, 0], M11 = m[1, 1], M12 = m[1, 2],
                            M20 = m[2, 0], M21 = m[2, 1], M22 = m[2, 2]
                        }
                    }
                };

                var blkPtr = Marshal.AllocHGlobal(Marshal.SizeOf<BlockConfig>());
                try
                {
                    Marshal.StructureToPtr(blk, blkPtr, false);
                    var setArgs = new PipeSetConfig
                    {
                        Size = (uint)Marshal.SizeOf<PipeSetConfig>(),
                        Version = 0,
                        OperationType = OpSetCustom,
                        Flags = 0,
                        NumBlocks = 1,
                        PBlockConfigs = blkPtr
                    };
                    var res = _setPixTx(_displayHandle, ref setArgs);
                    if (res != CtlResultSuccess)
                    {
                        message = $"Intel 色彩矩阵写入失败（0x{res:X8}）";
                        return false;
                    }
                    message = "Intel 色彩矩阵已应用";
                    return true;
                }
                finally { Marshal.FreeHGlobal(blkPtr); }
            }

            public (bool Ok, string Message) RestoreDefaults()
            {
                if (_setPixTx is null) return (false, "ControlLib.dll 缺少色彩矩阵接口");
                var setArgs = new PipeSetConfig
                {
                    Size = (uint)Marshal.SizeOf<PipeSetConfig>(),
                    Version = 0,
                    OperationType = OpRestoreDefault,
                    Flags = 0,
                    NumBlocks = 0,
                    PBlockConfigs = IntPtr.Zero
                };
                var res = _setPixTx(_displayHandle, ref setArgs);
                return res == CtlResultSuccess ? (true, "已恢复 Intel 默认显示色彩") : (false, $"恢复默认失败（0x{res:X8}）");
            }

            public bool TryReadSharpness(out int min, out int max, out int step, out int def, out int cur)
            {
                min = max = step = def = cur = 0;
                if (_displayHandle == IntPtr.Zero || _getSharpCaps is null || _getSharp is null) return false;
                var caps = new SharpnessCaps { Size = (uint)Marshal.SizeOf<SharpnessCaps>(), Version = 0 };
                if (_getSharpCaps(_displayHandle, ref caps) != CtlResultSuccess || caps.NumFilterTypes == 0) return false;

                var propSize = Marshal.SizeOf<SharpnessFilterProps>();
                var buf = Marshal.AllocHGlobal(propSize * caps.NumFilterTypes);
                try
                {
                    caps.PFilterProperty = buf;
                    if (_getSharpCaps(_displayHandle, ref caps) != CtlResultSuccess) return false;
                    var p = Marshal.PtrToStructure<SharpnessFilterProps>(buf);
                    if (p.FilterDetails.Max <= p.FilterDetails.Min) return false;
                    min = (int)Math.Round(p.FilterDetails.Min);
                    max = (int)Math.Round(p.FilterDetails.Max);
                    step = Math.Max(1, (int)Math.Round(p.FilterDetails.Step));
                    def = Math.Clamp((int)Math.Round(p.FilterDetails.Default), min, max);

                    var s = new SharpnessSettings { Size = (uint)Marshal.SizeOf<SharpnessSettings>(), Version = 0 };
                    if (_getSharp(_displayHandle, ref s) == CtlResultSuccess && s.Enable != 0)
                        cur = Math.Clamp((int)Math.Round(s.Intensity), min, max);
                    else
                        cur = min;
                    return true;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }

            public bool WriteSharpness(int value, out string message)
            {
                message = "";
                if (_setSharp is null || !TryReadSharpness(out var min, out var max, out _, out _, out _))
                {
                    message = "当前 Intel 显示器不支持锐化调节";
                    return false;
                }
                var clamped = Math.Clamp(value, min, max);
                var s = new SharpnessSettings
                {
                    Size = (uint)Marshal.SizeOf<SharpnessSettings>(),
                    Version = 0,
                    Enable = (byte)(clamped > min ? 1 : 0),
                    FilterType = 1, // Non-adaptive default
                    Intensity = clamped
                };
                var res = _setSharp(_displayHandle, ref s);
                if (res != CtlResultSuccess) { message = $"锐化写入失败（0x{res:X8}）"; return false; }
                return true;
            }

            private T? Fn<T>(string name) where T : Delegate
                => NativeLibrary.TryGetExport(_module, name, out var ptr)
                    ? Marshal.GetDelegateForFunctionPointer<T>(ptr)
                    : null;

            public void Dispose()
            {
                if (_initialized && _apiHandle != IntPtr.Zero)
                {
                    try { Fn<CloseDel>("ctlClose")?.Invoke(_apiHandle); } catch { }
                    _initialized = false;
                }
                if (_module != IntPtr.Zero) { try { NativeLibrary.Free(_module); } catch { } _module = IntPtr.Zero; }
            }
        }
    }

    // =========================================================================
    // 4. Universal Windows Gamma Ramp Backend (gdi32.dll)
    // =========================================================================
    private sealed class WindowsGammaBackend : IDisplayBackend
    {
        public string Id => "windows-gamma";
        public string Name => "系统 Gamma";
        public string VendorLabel => "通用显示器";

        public bool Probe(string gdiDeviceName, out string monitorName, out string error, out ControlSpec[] controls)
        {
            monitorName = "主显示器";
            error = "";
            controls =
            [
                GammaState.MakeBrightnessSpec("Gamma"),
                GammaState.MakeContrastSpec("Gamma"),
                GammaState.MakeGammaSpec("Gamma")
            ];
            return true;
        }

        public (bool Ok, string Message) Apply(string gdiDeviceName, IReadOnlyDictionary<DisplayAdjustmentKind, int> values, DisplaySnapshot? baseline)
        {
            if (!GammaState.UpdateFromDictionary(values)) return (true, "无需更新");
            return GammaState.Apply(gdiDeviceName)
                ? (true, "已应用系统 Gamma 显示调整")
                : (false, "系统拒绝写入 Gamma 曲线（HDR 开启时请使用显卡驱动项）");
        }
    }

    private sealed class GammaRampState
    {
        public int Brightness = 50; // 0..100 (50 = neutral)
        public int Contrast = 50;   // 0..100 (50 = neutral)
        public int Gamma = 100;     // 50..250 (100 = 1.00)

        public ControlSpec MakeBrightnessSpec(string badge) => new(
            DisplayAdjustmentKind.Brightness, "亮度", "通过显示 Gamma 曲线调整明暗（SDR 下即时生效）",
            0, 100, 1, 50, Brightness, "%", badge);

        public ControlSpec MakeContrastSpec(string badge) => new(
            DisplayAdjustmentKind.Contrast, "对比度", "通过显示 Gamma 曲线增强明暗反差（SDR 下即时生效）",
            0, 100, 1, 50, Contrast, "%", badge);

        public ControlSpec MakeGammaSpec(string badge) => new(
            DisplayAdjustmentKind.Gamma, "伽马", "调整暗部与中间调亮度（100 = 1.00 标准）",
            50, 250, 5, 100, Gamma, "%", badge);

        public void Reset() { Brightness = 50; Contrast = 50; Gamma = 100; }

        public bool UpdateFromDictionary(IReadOnlyDictionary<DisplayAdjustmentKind, int> values)
        {
            var changed = false;
            if (values.TryGetValue(DisplayAdjustmentKind.Brightness, out var b)) { Brightness = Math.Clamp(b, 0, 100); changed = true; }
            if (values.TryGetValue(DisplayAdjustmentKind.Contrast, out var c)) { Contrast = Math.Clamp(c, 0, 100); changed = true; }
            if (values.TryGetValue(DisplayAdjustmentKind.Gamma, out var g)) { Gamma = Math.Clamp(g, 50, 250); changed = true; }
            return changed;
        }

        public bool Apply(string gdiDeviceName)
        {
            var brightness = (Brightness - 50) / 100.0;       // -0.5 .. +0.5
            var contrast = 0.5 + Contrast / 100.0;            // 0.5 .. 1.5
            var gamma = Math.Clamp(Gamma / 100.0, 0.5, 2.5);  // 0.5 .. 2.5
            var invGamma = 1.0 / gamma;

            var ramp = new ushort[256 * 3];
            for (var i = 0; i < 256; i++)
            {
                var norm = i / 255.0;
                var val = Math.Pow(norm, invGamma);
                val = (val - 0.5) * contrast + 0.5 + brightness;
                val = Math.Clamp(val, 0.0, 1.0);
                var raw = (ushort)Math.Round(val * 65535.0);
                ramp[i] = raw;
                ramp[256 + i] = raw;
                ramp[512 + i] = raw;
            }
            return GammaRampApi.WriteRamp(gdiDeviceName, ramp);
        }
    }

    private static class GammaRampApi
    {
        public static ushort[]? ReadRamp(string gdiDeviceName)
        {
            var hdc = OpenDisplayDc(gdiDeviceName);
            if (hdc == 0) return null;
            try
            {
                var ramp = new ushort[768];
                return GetDeviceGammaRamp(hdc, ramp) ? ramp : null;
            }
            finally { DeleteDC(hdc); }
        }

        public static bool WriteRamp(string gdiDeviceName, ushort[] ramp)
        {
            var hdc = OpenDisplayDc(gdiDeviceName);
            if (hdc == 0) return false;
            try { return SetDeviceGammaRamp(hdc, ramp); }
            finally { DeleteDC(hdc); }
        }

        private static nint OpenDisplayDc(string gdiDeviceName)
        {
            if (!string.IsNullOrWhiteSpace(gdiDeviceName))
            {
                var hdc = CreateDC("DISPLAY", gdiDeviceName, null, 0);
                if (hdc != 0) return hdc;
            }
            return CreateDC("DISPLAY", null, null, 0);
        }

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        private static extern nint CreateDC(string lpszDriver, string? lpszDevice, string? lpszOutput, nint lpInitData);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteDC(nint hdc);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetDeviceGammaRamp(nint hdc, [Out] ushort[] lpRamp);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetDeviceGammaRamp(nint hdc, [In] ushort[] lpRamp);
    }
}
