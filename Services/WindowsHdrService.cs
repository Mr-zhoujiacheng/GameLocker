using System.Runtime.InteropServices;

namespace GameLocker.Services;

/// <summary>
/// Windows 系统级 HDR 状态读取与切换（走 CCD DisplayConfig API）。
/// 兼容 Windows 11 24H2（Build 26100+）独立的 HDR 控制接口（type 15 / 16），
/// 并自动回退到 Windows 10/11 旧版 Advanced Color 接口（type 9 / 10）。
/// </summary>
internal static class WindowsHdrService
{
    internal sealed record HdrDisplayState(
        bool Available,
        bool Supported,
        bool Enabled,
        bool ForceDisabled,
        string ColorModeLabel,
        int BitsPerChannel,
        int SdrWhiteNits,
        string MonitorName,
        string GdiDeviceName,
        bool UsedV2Api,
        string Message);

    internal sealed record HdrResult(bool Ok, bool Enabled, string Message);

    private readonly record struct TargetId(Luid AdapterId, uint Id, string MonitorName, string GdiDeviceName);

    private static readonly object Gate = new();

    private const uint QdcOnlyActivePaths = 0x00000002;
    private const int ErrorSuccess = 0;
    private const int ErrorInsufficientBuffer = 122;

    // wingdi.h DISPLAYCONFIG_DEVICE_INFO_TYPE (已对照 10.0.26100.0 SDK 校验)
    private const int DeviceInfoGetSourceName = 1;
    private const int DeviceInfoGetTargetName = 2;
    private const int DeviceInfoGetAdvancedColorInfo = 9;
    private const int DeviceInfoSetAdvancedColorState = 10;
    private const int DeviceInfoGetSdrWhiteLevel = 11;
    private const int DeviceInfoGetAdvancedColorInfo2 = 15;
    private const int DeviceInfoSetHdrState = 16;

    private const uint MonitorDefaultToPrimary = 1;
    private const uint MonitorDefaultToNearest = 2;

    private static bool IsWin11_24H2OrLater => Environment.OSVersion.Version.Build >= 26100;

    internal static HdrDisplayState GetState(nint hwnd = 0)
    {
        lock (Gate)
        {
            var target = ResolveTarget(hwnd, out var err);
            if (target is null)
            {
                return new HdrDisplayState(
                    Available: false, Supported: false, Enabled: false, ForceDisabled: false,
                    ColorModeLabel: "未知", BitsPerChannel: 0, SdrWhiteNits: 0,
                    MonitorName: "未检测到显示器", GdiDeviceName: "", UsedV2Api: false,
                    Message: err ?? "未找到活动的显示器输出");
            }
            return ReadTargetState(target.Value);
        }
    }

    /// <summary>切换指定窗口所在显示器（或主显示器）的系统 HDR 状态。</summary>
    internal static HdrResult SetHdr(bool enable, nint hwnd = 0)
    {
        lock (Gate)
        {
            var target = ResolveTarget(hwnd, out var err);
            if (target is null)
                return new HdrResult(false, false, err ?? "未找到活动的显示器输出");

            var current = ReadTargetState(target.Value);
            if (!current.Available)
                return new HdrResult(false, false, current.Message);
            if (!current.Supported)
                return new HdrResult(false, false, $"{current.MonitorName} 不支持 HDR");
            if (current.ForceDisabled)
                return new HdrResult(false, current.Enabled, "系统策略或省电设置当前禁止开启 HDR");
            if (current.Enabled == enable)
                return new HdrResult(true, enable, enable ? "HDR 已处于开启状态" : "HDR 已处于关闭状态");

            var code = ApplyHdrState(target.Value, enable, out var usedV2);
            if (code != ErrorSuccess)
            {
                var detail = new System.ComponentModel.Win32Exception(code).Message;
                DebugLog.Write($"[画面/HDR] 切换失败 target={target.Value.GdiDeviceName} enable={enable} v2={usedV2} code={code} msg={detail}");
                return new HdrResult(false, current.Enabled, $"切换 HDR 失败（错误 {code}）：{detail}");
            }

            // 略微等待驱动应用状态后读回确认
            var after = ReadTargetState(target.Value);
            DebugLog.Write($"[画面/HDR] 切换完成 target={target.Value.GdiDeviceName} req={enable} actual={after.Enabled} v2={usedV2} mode={after.ColorModeLabel}");
            if (after.Available && after.Enabled != enable)
                return new HdrResult(false, after.Enabled, $"系统未接受 HDR {(enable ? "开启" : "关闭")}请求（当前：{after.ColorModeLabel}）");

            return new HdrResult(true, enable, enable ? $"已开启 HDR（{current.MonitorName}）" : $"已关闭 HDR（{current.MonitorName}）");
        }
    }

    private static HdrDisplayState ReadTargetState(TargetId target)
    {
        var sdrWhiteNits = ReadSdrWhiteNits(target);

        if (IsWin11_24H2OrLater)
        {
            var info2 = new GetAdvancedColorInfo2
            {
                Header = MakeHeader(DeviceInfoGetAdvancedColorInfo2, Marshal.SizeOf<GetAdvancedColorInfo2>(), target.AdapterId, target.Id)
            };
            if (DisplayConfigGetDeviceInfo(ref info2) == ErrorSuccess)
            {
                var supported = (info2.Value & (1u << 4)) != 0; // highDynamicRangeSupported
                var enabled = (info2.Value & (1u << 5)) != 0;   // highDynamicRangeUserEnabled
                var limited = (info2.Value & (1u << 3)) != 0;   // advancedColorLimitedByPolicy
                var modeLabel = info2.ActiveColorMode switch
                {
                    2 => "HDR",
                    1 => "WCG",
                    _ => "SDR"
                };
                var message = !supported
                    ? "当前显示器或输出链路不支持 HDR"
                    : limited
                        ? "受系统策略或节电模式限制"
                        : enabled ? "HDR 已开启" : "HDR 已关闭";
                return new HdrDisplayState(
                    Available: true,
                    Supported: supported,
                    Enabled: enabled,
                    ForceDisabled: limited && !enabled,
                    ColorModeLabel: modeLabel,
                    BitsPerChannel: (int)info2.BitsPerColorChannel,
                    SdrWhiteNits: sdrWhiteNits,
                    MonitorName: target.MonitorName,
                    GdiDeviceName: target.GdiDeviceName,
                    UsedV2Api: true,
                    Message: message);
            }
        }

        var info = new GetAdvancedColorInfo
        {
            Header = MakeHeader(DeviceInfoGetAdvancedColorInfo, Marshal.SizeOf<GetAdvancedColorInfo>(), target.AdapterId, target.Id)
        };
        var res = DisplayConfigGetDeviceInfo(ref info);
        if (res != ErrorSuccess)
        {
            return new HdrDisplayState(
                Available: false, Supported: false, Enabled: false, ForceDisabled: false,
                ColorModeLabel: "未知", BitsPerChannel: 0, SdrWhiteNits: sdrWhiteNits,
                MonitorName: target.MonitorName, GdiDeviceName: target.GdiDeviceName, UsedV2Api: false,
                Message: $"读取 HDR 状态失败（错误 {res}）");
        }

        var acSupported = (info.Value & 1u) != 0;
        var acEnabled = (info.Value & (1u << 1)) != 0;
        var wideEnforced = (info.Value & (1u << 2)) != 0;
        var forceDisabled = (info.Value & (1u << 3)) != 0;
        var legacyMode = acEnabled ? (wideEnforced ? "WCG" : "HDR") : "SDR";
        var msg = !acSupported
            ? "当前显示器或输出链路不支持 HDR"
            : forceDisabled
                ? "受系统策略或节电模式限制"
                : acEnabled ? "HDR 已开启" : "HDR 已关闭";

        return new HdrDisplayState(
            Available: true,
            Supported: acSupported,
            Enabled: acEnabled && !wideEnforced,
            ForceDisabled: forceDisabled,
            ColorModeLabel: legacyMode,
            BitsPerChannel: (int)info.BitsPerColorChannel,
            SdrWhiteNits: sdrWhiteNits,
            MonitorName: target.MonitorName,
            GdiDeviceName: target.GdiDeviceName,
            UsedV2Api: false,
            Message: msg);
    }

    private static int ApplyHdrState(TargetId target, bool enable, out bool usedV2)
    {
        if (IsWin11_24H2OrLater)
        {
            var set2 = new SetHdrState
            {
                Header = MakeHeader(DeviceInfoSetHdrState, Marshal.SizeOf<SetHdrState>(), target.AdapterId, target.Id),
                Value = enable ? 1u : 0u
            };
            var code2 = DisplayConfigSetDeviceInfo(ref set2);
            if (code2 == ErrorSuccess)
            {
                usedV2 = true;
                return code2;
            }
            DebugLog.Write($"[画面/HDR] SetHdrState(v2) 返回 {code2}，尝试旧版 SetAdvancedColorState");
        }

        usedV2 = false;
        var set1 = new SetAdvancedColorState
        {
            Header = MakeHeader(DeviceInfoSetAdvancedColorState, Marshal.SizeOf<SetAdvancedColorState>(), target.AdapterId, target.Id),
            Value = enable ? 1u : 0u
        };
        return DisplayConfigSetDeviceInfo(ref set1);
    }

    private static int ReadSdrWhiteNits(TargetId target)
    {
        try
        {
            var sdr = new SdrWhiteLevel
            {
                Header = MakeHeader(DeviceInfoGetSdrWhiteLevel, Marshal.SizeOf<SdrWhiteLevel>(), target.AdapterId, target.Id)
            };
            if (DisplayConfigGetDeviceInfo(ref sdr) == ErrorSuccess && sdr.WhiteLevel > 0)
                return (int)Math.Round(sdr.WhiteLevel / 1000.0 * 80.0);
        }
        catch { }
        return 0;
    }

    private static TargetId? ResolveTarget(nint hwnd, out string? error)
    {
        error = null;
        string? desiredGdi = null;
        try
        {
            var hMonitor = hwnd != 0
                ? MonitorFromWindow(hwnd, MonitorDefaultToNearest)
                : MonitorFromWindow(0, MonitorDefaultToPrimary);
            if (hMonitor != 0)
            {
                var mi = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>(), DeviceName = "" };
                if (GetMonitorInfo(hMonitor, ref mi) && !string.IsNullOrWhiteSpace(mi.DeviceName))
                    desiredGdi = mi.DeviceName;
            }
        }
        catch { }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var res = GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out var pathCount, out var modeCount);
            if (res != ErrorSuccess)
            {
                error = $"获取显示配置失败（错误 {res}）";
                return null;
            }
            if (pathCount == 0)
            {
                error = "未检测到活动显示器";
                return null;
            }

            var paths = new PathInfo[pathCount];
            var modes = new ModeInfo[modeCount];
            res = QueryDisplayConfig(QdcOnlyActivePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            if (res == ErrorInsufficientBuffer) continue;
            if (res != ErrorSuccess)
            {
                error = $"查询显示配置失败（错误 {res}）";
                return null;
            }

            TargetId? first = null;
            for (var i = 0; i < pathCount; i++)
            {
                var path = paths[i];
                var srcName = ReadSourceGdiName(path.SourceInfo.AdapterId, path.SourceInfo.Id);
                var monName = ReadTargetFriendlyName(path.TargetInfo.AdapterId, path.TargetInfo.Id);
                if (string.IsNullOrWhiteSpace(monName))
                    monName = string.IsNullOrWhiteSpace(srcName) ? "主显示器" : srcName;

                var candidate = new TargetId(path.TargetInfo.AdapterId, path.TargetInfo.Id, monName, srcName);
                first ??= candidate;
                if (desiredGdi is not null && string.Equals(srcName, desiredGdi, StringComparison.OrdinalIgnoreCase))
                    return candidate;
            }
            return first;
        }

        error = "显示配置正在变化，请稍后重试";
        return null;
    }

    private static string ReadSourceGdiName(Luid adapterId, uint sourceId)
    {
        var req = new SourceDeviceName
        {
            Header = MakeHeader(DeviceInfoGetSourceName, Marshal.SizeOf<SourceDeviceName>(), adapterId, sourceId),
            ViewGdiDeviceName = ""
        };
        return DisplayConfigGetDeviceInfo(ref req) == ErrorSuccess ? req.ViewGdiDeviceName.TrimEnd('\0') : "";
    }

    private static string ReadTargetFriendlyName(Luid adapterId, uint targetId)
    {
        var req = new TargetDeviceName
        {
            Header = MakeHeader(DeviceInfoGetTargetName, Marshal.SizeOf<TargetDeviceName>(), adapterId, targetId),
            MonitorFriendlyDeviceName = "",
            MonitorDevicePath = ""
        };
        return DisplayConfigGetDeviceInfo(ref req) == ErrorSuccess ? req.MonitorFriendlyDeviceName.TrimEnd('\0') : "";
    }

    private static DeviceInfoHeader MakeHeader(int type, int size, Luid adapterId, uint id) => new()
    {
        Type = type,
        Size = (uint)size,
        AdapterId = adapterId,
        Id = id
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rational { public uint Numerator; public uint Denominator; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathSourceInfo
    {
        public Luid AdapterId;
        public uint Id;
        public uint ModeInfoIdx;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathTargetInfo
    {
        public Luid AdapterId;
        public uint Id;
        public uint ModeInfoIdx;
        public uint OutputTechnology;
        public uint Rotation;
        public uint Scaling;
        public Rational RefreshRate;
        public uint ScanLineOrdering;
        [MarshalAs(UnmanagedType.Bool)] public bool TargetAvailable;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathInfo
    {
        public PathSourceInfo SourceInfo;
        public PathTargetInfo TargetInfo;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct ModeInfo
    {
        public uint InfoType;
        public uint Id;
        public Luid AdapterId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfoHeader
    {
        public int Type;
        public uint Size;
        public Luid AdapterId;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SourceDeviceName
    {
        public DeviceInfoHeader Header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string ViewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TargetDeviceName
    {
        public DeviceInfoHeader Header;
        public uint Flags;
        public uint OutputTechnology;
        public ushort EdidManufactureId;
        public ushort EdidProductCodeId;
        public uint ConnectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string MonitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string MonitorDevicePath;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GetAdvancedColorInfo
    {
        public DeviceInfoHeader Header;
        public uint Value;
        public int ColorEncoding;
        public uint BitsPerColorChannel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SetAdvancedColorState
    {
        public DeviceInfoHeader Header;
        public uint Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GetAdvancedColorInfo2
    {
        public DeviceInfoHeader Header;
        public uint Value;
        public int ColorEncoding;
        public uint BitsPerColorChannel;
        public int ActiveColorMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SetHdrState
    {
        public DeviceInfoHeader Header;
        public uint Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SdrWhiteLevel
    {
        public DeviceInfoHeader Header;
        public uint WhiteLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] PathInfo[] pathArray,
        ref uint numModeInfoArrayElements, [Out] ModeInfo[] modeInfoArray, IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref SourceDeviceName requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref TargetDeviceName requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref GetAdvancedColorInfo requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigSetDeviceInfo(ref SetAdvancedColorState setPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref GetAdvancedColorInfo2 requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigSetDeviceInfo(ref SetHdrState setPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref SdrWhiteLevel requestPacket);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint hMonitor, ref MonitorInfoEx lpmi);
}
