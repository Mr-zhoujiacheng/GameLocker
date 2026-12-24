using System.Management;
using Microsoft.Win32;

namespace GameLocker.Services;

/// <summary>
/// 微星 Claw 掌机专用 ACPI-WMI（root\WMI -> MSI_ACPI）功耗控制通道。
/// Claw 8 AI+ / 7 AI+（A2VM，258V）等机型由 EC 控制真实功耗墙与风扇策略：
/// 仅写 Intel MSR 0x610 无法抬高 EC / MMIO（MCHBAR 0x59A0）在 AI 引擎 / 平衡模式下的 17W 上限，
/// 必须通过 MSI_ACPI 切换到手动模式并写入 EC 的 PL1/PL2 寄存器，才能让 25W/30W 真正生效且风扇联动。
/// 该通道走 Windows 原生 wmiacpi.sys -> ACPI AML -> EC，不依赖 MSI Center M 后台服务运行。
/// </summary>
internal sealed class MsiClawPower : IDisposable
{
    private const string ScopePath = @"\\.\ROOT\WMI";
    private const string ClassName = "MSI_ACPI";
    private const string PackageClassName = "Package_32";
    private const int PackageSize = 32;

    // MSI_ACPI Set_Data / Get_Data 块编号（EC RAM 映射）
    private const byte DataBlockPl1 = 80;       // 0x50: Long (SPL / PL1, W)
    private const byte DataBlockPl2 = 81;       // 0x51: Short (sPPT / PL2, W)
    private const byte DataBlockFppt = 82;      // 0x52: Fast (fPPT, AMD Claw A8)
    private const byte DataBlockShiftMode = 210; // 0xD2: 性能档位 / ShiftMode

    // Get_AP / Set_AP 子功能 0 的第 3 字节为固件性能档位门控（低 4 位 = 模式）
    private const byte ApSubFunctionMode = 0x00;
    private const int ApModeByteIndex = 3;
    private const byte ShiftSupportedBit = 0x80;
    private const byte ShiftActiveBit = 0x40;
    private const byte ModeNibbleMask = 0x0F;
    private const byte ExtremeShiftNibble = 0x00;
    private const byte TurboShiftNibble = 0x04;

    // Get_SlaveBattery / Set_SlaveBattery 子功能 1：字节 1 = PL1，字节 2 = PL2（W，1:1）
    private const byte SlaveBatterySubPower = 0x01;

    private enum LimitChannel { None, SlaveBattery, Data }

    internal sealed record ModelSpec(
        string Id,
        string DisplayName,
        int MinPl1,
        int MaxPl1,
        int MinPl2,
        int MaxPl2,
        int MaxFppt,
        byte UserShiftNibble,
        bool IsAmd,
        byte HighTdpShiftNibble = 0xFF)
    {
        internal byte EffectiveHighTdpNibble => HighTdpShiftNibble == 0xFF ? UserShiftNibble : HighTdpShiftNibble;
    }

    private readonly ModelSpec _model;
    private readonly ManagementScope _scope;
    private readonly ManagementClass _msiClass;
    private readonly ManagementClass _packageClass;
    private readonly ManagementObject? _instance;
    private readonly bool _hasSetData;
    private readonly bool _hasGetData;
    private readonly bool _hasGetSlaveBattery;
    private readonly bool _hasSetSlaveBattery;
    private readonly bool _hasGetAp;
    private readonly bool _hasSetAp;
    private readonly bool _slaveBatteryReadable;
    private readonly bool _dataLimitsReadable;

    private bool _modeCaptured;
    private byte[]? _originalApPackage;
    private byte _originalShiftByte;
    private bool _modeChanged;
    private byte _activeShiftNibble;
    private byte? _verifiedHighTdpNibble;
    private readonly bool _hasGetPower;

    private bool _limitsCaptured;
    private int _originalPl1;
    private int _originalPl2;
    private bool _limitsChanged;
    private bool _wroteDataLimits;
    private bool _wroteSlaveBattery;
    private LimitChannel _preferredChannel;

    private int _lastWrittenPl1;
    private int _lastWrittenPl2;

    internal ModelSpec Model => _model;
    internal string TransportSummary { get; }
    internal byte ActiveShiftNibble => _activeShiftNibble;
    internal bool LastApplyChangedShift { get; private set; }

    private MsiClawPower(
        ModelSpec model,
        ManagementScope scope,
        ManagementClass msiClass,
        ManagementClass packageClass,
        ManagementObject? instance,
        HashSet<string> methods)
    {
        _model = model;
        _scope = scope;
        _msiClass = msiClass;
        _packageClass = packageClass;
        _instance = instance;
        _hasSetData = methods.Contains("Set_Data");
        _hasGetData = methods.Contains("Get_Data");
        _hasGetSlaveBattery = methods.Contains("Get_SlaveBattery");
        _hasSetSlaveBattery = methods.Contains("Set_SlaveBattery");
        _hasGetAp = methods.Contains("Get_AP");
        _hasSetAp = methods.Contains("Set_AP");
        _hasGetPower = methods.Contains("Get_Power");

        _activeShiftNibble = model.UserShiftNibble;

        _slaveBatteryReadable = TryReadSlaveBattery(out var sbPl1, out var sbPl2);
        _dataLimitsReadable = TryReadDataLimits(out var dPl1, out var dPl2);

        if (_slaveBatteryReadable)
        {
            _limitsCaptured = true;
            _originalPl1 = sbPl1;
            _originalPl2 = sbPl2;
            _preferredChannel = LimitChannel.SlaveBattery;
        }
        else if (_dataLimitsReadable)
        {
            _limitsCaptured = true;
            _originalPl1 = dPl1;
            _originalPl2 = dPl2;
            _preferredChannel = LimitChannel.Data;
        }

        var apReadable = TryReadApModePackage(out var ap);
        var d2Readable = TryGetDataByte(DataBlockShiftMode, out var d2Byte);
        if (apReadable)
        {
            _modeCaptured = true;
            _originalApPackage = (byte[])ap.Clone();
            _originalShiftByte = ap[ApModeByteIndex];
        }
        else if (d2Readable)
        {
            _modeCaptured = true;
            _originalShiftByte = d2Byte;
        }

        var paths = new List<string>();
        if (_hasSetData) paths.Add("Set_Data");
        if (_hasSetSlaveBattery) paths.Add("Set_SlaveBattery");
        if (_hasSetAp) paths.Add("Set_AP");
        TransportSummary = $"{model.DisplayName} MSI_ACPI（{string.Join("+", paths)}）";
        var apHex = apReadable ? FormatHexPrefix(ap, 12) : "-";
        var powerProbe = ProbePowerSnapshot();
        DebugLog.Write($"[功耗/MSI] 初始化就绪：{TransportSummary} methods=[{string.Join(",", methods.OrderBy(x => x))}] "
            + $"slaveRead={_slaveBatteryReadable}({sbPl1}/{sbPl2}W) dataRead={_dataLimitsReadable}({dPl1}/{dPl2}W) "
            + $"apRead={apReadable}(0x{(apReadable ? ap[ApModeByteIndex] : (byte)0):X2} raw={apHex}) d2Read={d2Readable}(0x{d2Byte:X2})"
            + (powerProbe.Length > 0 ? $" getPower=[{powerProbe}]" : ""));
    }

    /// <summary>识别是否为已校准功耗上限与 WMI 协议的微星 Claw 机型。</summary>
    internal static ModelSpec? MatchModel(string maker, string product, string board, string cpu)
    {
        static string Compact(string value) =>
            string.Concat(value.Where(char.IsLetterOrDigit)).ToUpperInvariant();

        var vendor = Compact(maker);
        if (!vendor.StartsWith("MICROSTAR", StringComparison.Ordinal) && vendor != "MSI")
            return null;

        var model = Compact(product);
        var mb = Compact(board);
        var proc = Compact(cpu);

        // MSI Claw 8 EX AI+ (Panther Lake, CG3EM / MS-1T91)
        if (mb == "MS1T91" || model.Contains("CG3EM", StringComparison.Ordinal)
            || model.Contains("CLAW8EX", StringComparison.Ordinal))
        {
            return new("claw-8-ex", "MSI Claw 8 EX AI+", 8, 35, 10, 45, 0, 6, IsAmd: false);
        }

        // MSI Claw 8 AI+ / Claw 7 AI+ (Lunar Lake A2VM / 258V / 256V / 228V / 226V, MS-1T52 / MS-1T42)
        // MS-1T52 (EC 1T52EMS1) 实测：0xC3/0xC1 会让 Intel DTT 将 MMIO PL1 压在 17W，>17W 需切至 Turbo 档 0xC4
        if (mb is "MS1T52" or "MS1T42"
            || (model.Contains("A2VM", StringComparison.Ordinal) && model.Contains("CLAW", StringComparison.Ordinal))
            || (model.Contains("CLAW", StringComparison.Ordinal)
                && (proc.Contains("258V", StringComparison.Ordinal)
                    || proc.Contains("256V", StringComparison.Ordinal)
                    || proc.Contains("228V", StringComparison.Ordinal)
                    || proc.Contains("226V", StringComparison.Ordinal))))
        {
            var name = mb == "MS1T42" || model.Contains("CLAW7", StringComparison.Ordinal)
                ? "MSI Claw 7 AI+"
                : "MSI Claw 8 AI+";
            return new("claw-a2vm", name, 8, 30, 10, 37, 0, 3, IsAmd: false, HighTdpShiftNibble: TurboShiftNibble);
        }

        // MSI Claw A1M (Meteor Lake 135H / 155H, MS-1T41)
        if (mb == "MS1T41"
            || (model.Contains("A1M", StringComparison.Ordinal) && model.Contains("CLAW", StringComparison.Ordinal)))
        {
            return new("claw-a1m", "MSI Claw A1M", 8, 35, 10, 45, 0, 3, IsAmd: false, HighTdpShiftNibble: TurboShiftNibble);
        }

        // MSI Claw A8 (AMD Ryzen Z2 Extreme, BZ2EM / MS-1T8K)
        if (mb == "MS1T8K"
            || (model.Contains("BZ2EM", StringComparison.Ordinal) && model.Contains("CLAW", StringComparison.Ordinal))
            || (model.Contains("CLAWA8", StringComparison.Ordinal) && proc.Contains("RYZEN", StringComparison.Ordinal)))
        {
            return new("claw-a8", "MSI Claw A8", 8, 35, 10, 45, 45, 3, IsAmd: true);
        }

        return null;
    }

    internal static ModelSpec? DetectCurrentModel()
    {
        try
        {
            using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            using var cpu = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return MatchModel(
                bios?.GetValue("SystemManufacturer") as string ?? "",
                bios?.GetValue("SystemProductName") as string ?? "",
                bios?.GetValue("BaseBoardProduct") as string ?? "",
                cpu?.GetValue("ProcessorNameString") as string ?? "");
        }
        catch
        {
            return null;
        }
    }

    /// <summary>尝试打开微星 Claw 的 MSI_ACPI WMI 功耗通道；非 Claw 或缺少 WMI 类时返回 null。</summary>
    internal static MsiClawPower? TryOpen(out string? reason)
    {
        reason = null;
        var model = DetectCurrentModel();
        if (model is null) return null;

        ManagementClass? msiClass = null;
        ManagementClass? packageClass = null;
        ManagementObject? instance = null;
        try
        {
            var scope = new ManagementScope(ScopePath);
            scope.Connect();
            msiClass = new ManagementClass(scope, new ManagementPath(ClassName), null);
            msiClass.Get();

            var methods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (MethodData method in msiClass.Methods)
                methods.Add(method.Name);

            if (!methods.Contains("Set_Data") && !methods.Contains("Set_SlaveBattery"))
            {
                reason = "MSI_ACPI 缺少 Set_Data / Set_SlaveBattery 方法";
                msiClass.Dispose();
                return null;
            }

            packageClass = new ManagementClass(scope, new ManagementPath(PackageClassName), null);
            packageClass.Get();

            try
            {
                foreach (ManagementObject obj in msiClass.GetInstances())
                {
                    if (instance is null) instance = obj;
                    else obj.Dispose();
                }
            }
            catch { instance = null; }

            return new MsiClawPower(model, scope, msiClass, packageClass, instance, methods);
        }
        catch (Exception ex)
        {
            reason = "MSI_ACPI 不可用：" + ex.Message;
            DebugLog.Write($"[功耗/MSI] {model.DisplayName} 打开 MSI_ACPI 失败：{ex.Message}");
            instance?.Dispose();
            packageClass?.Dispose();
            msiClass?.Dispose();
            return null;
        }
    }

    /// <summary>直接从 EC 硬件读取当前功耗限制（不回退到上次写入缓存，供漂移巡检使用）。</summary>
    internal bool TryReadHardwareLimits(out int pl1, out int pl2)
    {
        if (_preferredChannel == LimitChannel.Data)
        {
            if (TryReadDataLimits(out pl1, out pl2)) return true;
            if (TryReadSlaveBattery(out pl1, out pl2)) return true;
        }
        else
        {
            if (TryReadSlaveBattery(out pl1, out pl2)) return true;
            if (TryReadDataLimits(out pl1, out pl2)) return true;
        }
        pl1 = 0;
        pl2 = 0;
        return false;
    }

    /// <summary>读取当前 EC 功耗限制（优先硬件读回，最后回退上次写入值供 UI 展示）。</summary>
    internal bool TryReadLimits(out int pl1, out int pl2)
    {
        if (TryReadHardwareLimits(out pl1, out pl2)) return true;
        if (_lastWrittenPl1 > 0 && _lastWrittenPl2 > 0)
        {
            pl1 = _lastWrittenPl1;
            pl2 = _lastWrittenPl2;
            return true;
        }
        pl1 = 0;
        pl2 = 0;
        return false;
    }

    /// <summary>检查 EC 当前是否仍处于已切换的手动/高功耗 ShiftMode（若无法读取，返回 true 避免误触发漂移重写）。</summary>
    internal bool IsManualModeActive(out byte currentShift)
    {
        currentShift = 0;
        if (TryReadApModePackage(out var ap))
        {
            currentShift = ap[ApModeByteIndex];
            return IsManualShiftActive(currentShift, _activeShiftNibble);
        }
        if (TryGetDataByte(DataBlockShiftMode, out var d2))
        {
            currentShift = d2;
            return IsManualShiftActive(currentShift, _activeShiftNibble);
        }
        return true;
    }

    internal void SetVerifiedHighTdpNibble(byte nibble)
    {
        _verifiedHighTdpNibble = (byte)(nibble & ModeNibbleMask);
        _activeShiftNibble = _verifiedHighTdpNibble.Value;
    }

    /// <summary>
    /// 供闭环探测使用：强制将 EC ShiftMode 切到指定档位（同时写 Set_Data(0xD2) 与 Set_AP(0) 触发 ACPI 通知），
    /// 并同步下发 PL1/PL2。
    /// </summary>
    internal (bool Ok, byte AfterShift, string Note) ForceShiftAndApplyLimits(byte nibble, int pl1, int pl2)
    {
        pl1 = Math.Clamp(pl1, _model.MinPl1, _model.MaxPl1);
        pl2 = ResolveEffectivePl2(pl1, pl2, _model);
        var (modeOk, changed, afterShift, modeNote) = TrySwitchShiftNibble(nibble, $"Probe0x{nibble:X}", forceWrite: true);
        LastApplyChangedShift = changed;
        var (wrote, wroteData, wroteSb, writeDetail, lastError) = WriteLimitsToEc(pl1, pl2, null);
        if (wrote)
        {
            _limitsChanged = true;
            _wroteDataLimits |= wroteData;
            _wroteSlaveBattery |= wroteSb;
            _lastWrittenPl1 = pl1;
            _lastWrittenPl2 = pl2;
        }
        return (modeOk && wrote, afterShift, $"{modeNote} {writeDetail}" + (lastError is not null ? $" err={lastError}" : ""));
    }

    /// <summary>
    /// 将 EC 切到允许手动功耗的模式，并写入 PL1/PL2（W）。
    /// 返回是否成功写入以及可读诊断信息。
    /// </summary>
    internal (bool Ok, string Message) ApplyLimits(int pl1, int pl2, int? fppt = null)
    {
        pl1 = Math.Clamp(pl1, _model.MinPl1, _model.MaxPl1);
        pl2 = ResolveEffectivePl2(pl1, pl2, _model);

        var (modeOk, shiftChanged, _, modeNote) = EnsureManualMode(pl1);
        LastApplyChangedShift = shiftChanged;
        var (wrote, wroteData, wroteSb, writeDetail, lastError) = WriteLimitsToEc(pl1, pl2, fppt);

        if (!wrote)
        {
            DebugLog.Write($"[功耗/MSI] 写入 EC 全部失败：req={pl1}/{pl2}W {modeNote} {writeDetail} err={lastError}");
            return (false, lastError ?? "MSI_ACPI 写入 EC 功耗失败");
        }

        _limitsChanged = true;
        _wroteDataLimits |= wroteData;
        _wroteSlaveBattery |= wroteSb;
        _lastWrittenPl1 = pl1;
        _lastWrittenPl2 = pl2;

        // 给 EC 一小段生效时间，再回读确认（同时查 SlaveBattery 与 Set_Data 两条通道）
        Thread.Sleep(100);
        if (TryVerifyEcReadback(pl1, pl2, wroteSb, wroteData, out var rbPl1, out var rbPl2, out var matched, out var rbNote))
        {
            if (matched)
            {
                DebugLog.Write($"[功耗/MSI] 写入 EC 成功：req={pl1}/{pl2}W {rbNote} {modeNote} {writeDetail}");
                return (true, $"{_model.DisplayName} EC 已写入 PL1={rbPl1}W / PL2={rbPl2}W");
            }

            // 若读回仍被压在低功耗（如 17W）且手动档尚未确认切换成功，尝试 Extreme(0xC0) 档位再补写一次
            if (!modeOk && !_model.IsAmd && pl1 > 17 && rbPl1 < pl1 - 1)
            {
                var (extOk, extChanged, _, extNote) = TrySwitchShiftNibble(ExtremeShiftNibble, "Extreme", forceWrite: true);
                LastApplyChangedShift |= extChanged;
                if (extOk)
                {
                    var (_, wd2, wsb2, detail2, _) = WriteLimitsToEc(pl1, pl2, fppt);
                    _wroteDataLimits |= wd2;
                    _wroteSlaveBattery |= wsb2;
                    Thread.Sleep(100);
                    if (TryVerifyEcReadback(pl1, pl2, wsb2, wd2, out var rb2Pl1, out var rb2Pl2, out var matched2, out var rbNote2)
                        && matched2)
                    {
                        DebugLog.Write($"[功耗/MSI] 切换 Extreme 档后写入成功：req={pl1}/{pl2}W {rbNote2} {extNote} {detail2}");
                        return (true, $"{_model.DisplayName} EC 已写入 PL1={rb2Pl1}W / PL2={rb2Pl2}W");
                    }
                    DebugLog.Write($"[功耗/MSI] Extreme 档补写仍未一致：req={pl1}/{pl2}W {extNote} {detail2}");
                }
            }

            DebugLog.Write($"[功耗/MSI] 写入 EC 读回不一致：req={pl1}/{pl2}W {rbNote} {modeNote} {writeDetail}");
            return (false, $"{_model.DisplayName} EC 读回不一致（请求 {pl1}/{pl2}W，读回 {rbPl1}/{rbPl2}W）");
        }

        DebugLog.Write($"[功耗/MSI] 已发送 EC 写入：req={pl1}/{pl2}W（当前 BIOS 未返回有效读回字节）{modeNote} {writeDetail}");
        return (true, $"{_model.DisplayName} EC 已写入 PL1={pl1}W / PL2={pl2}W");
    }

    private (bool Wrote, bool WroteData, bool WroteSb, string Detail, string? LastError) WriteLimitsToEc(int pl1, int pl2, int? fppt)
    {
        var wroteData = false;
        var wroteSb = false;
        string? lastError = null;
        var parts = new List<string>(3);

        if (_hasSetData)
        {
            var (ok1, err1, hex1) = InvokeSetData(DataBlockPl1, (byte)pl1);
            var (ok2, err2, hex2) = InvokeSetData(DataBlockPl2, (byte)pl2);
            parts.Add($"Set_Data(80={ok1}:{hex1},81={ok2}:{hex2})");
            if (ok1 && ok2)
            {
                wroteData = true;
            }
            else
            {
                lastError = !ok1 ? $"Set_Data(PL1) 失败：{err1}" : $"Set_Data(PL2) 失败：{err2}";
            }

            if (_model.MaxFppt > 0 && fppt is > 0)
            {
                var clampedFppt = Math.Clamp(Math.Max(fppt.Value, pl2), _model.MinPl2, _model.MaxFppt);
                InvokeSetData(DataBlockFppt, (byte)clampedFppt);
            }
        }

        // 只要固件提供 Set_SlaveBattery 就无条件同步写入，不能因为 Set_Data 返回值或启动时未读出而跳过
        if (_hasSetSlaveBattery)
        {
            var payload = new byte[PackageSize];
            payload[0] = SlaveBatterySubPower;
            payload[1] = (byte)pl1;
            payload[2] = (byte)pl2;
            var (okSb, errSb, hexSb) = InvokeWrite("Set_SlaveBattery", payload);
            parts.Add($"Set_SlaveBattery({okSb}:{hexSb})");
            if (okSb)
            {
                wroteSb = true;
            }
            else if (!wroteData)
            {
                lastError = lastError is null ? "Set_SlaveBattery 失败：" + errSb : $"{lastError}；Set_SlaveBattery 失败：{errSb}";
            }
        }

        return (wroteData || wroteSb, wroteData, wroteSb, string.Join(" ", parts), lastError);
    }

    private bool TryVerifyEcReadback(
        int reqPl1, int reqPl2, bool wroteSb, bool wroteData,
        out int rbPl1, out int rbPl2, out bool matched, out string note)
    {
        var hasSb = TryReadSlaveBattery(out var sb1, out var sb2);
        var hasData = TryReadDataLimits(out var d1, out var d2);
        note = $"rbSb={(hasSb ? $"{sb1}/{sb2}W" : "N/A")} rbData={(hasData ? $"{d1}/{d2}W" : "N/A")}";

        bool sbMatch = hasSb && Math.Abs(sb1 - reqPl1) <= 1 && Math.Abs(sb2 - reqPl2) <= 1;
        bool dataMatch = hasData && Math.Abs(d1 - reqPl1) <= 1 && Math.Abs(d2 - reqPl2) <= 1;

        if (sbMatch)
        {
            _preferredChannel = LimitChannel.SlaveBattery;
            rbPl1 = sb1;
            rbPl2 = sb2;
            matched = true;
            return true;
        }
        if (dataMatch)
        {
            _preferredChannel = LimitChannel.Data;
            rbPl1 = d1;
            rbPl2 = d2;
            matched = true;
            return true;
        }

        // 优先展示实际写入成功的通道读回值
        if (hasSb && (wroteSb || !hasData))
        {
            rbPl1 = sb1;
            rbPl2 = sb2;
            matched = false;
            return true;
        }
        if (hasData)
        {
            rbPl1 = d1;
            rbPl2 = d2;
            matched = false;
            return true;
        }

        rbPl1 = 0;
        rbPl2 = 0;
        matched = false;
        return false;
    }

    /// <summary>恢复接管前的 EC 功耗与 ShiftMode。</summary>
    internal (bool Ok, string Message) Restore()
    {
        var errors = new List<string>();
        if (_limitsChanged && _limitsCaptured && _originalPl1 >= _model.MinPl1 && _originalPl2 >= _originalPl1)
        {
            var restoredAny = false;
            if (_hasSetData && _wroteDataLimits)
            {
                var (ok1, err1, _) = InvokeSetData(DataBlockPl1, (byte)_originalPl1);
                var (ok2, err2, _) = InvokeSetData(DataBlockPl2, (byte)_originalPl2);
                if (ok1 && ok2) restoredAny = true;
                else errors.Add(!ok1 ? "恢复 EC PL1 失败：" + err1 : "恢复 EC PL2 失败：" + err2);
            }
            if (_hasSetSlaveBattery && (_wroteSlaveBattery || _slaveBatteryReadable))
            {
                var payload = new byte[PackageSize];
                payload[0] = SlaveBatterySubPower;
                payload[1] = (byte)_originalPl1;
                payload[2] = (byte)_originalPl2;
                var (ok, err, _) = InvokeWrite("Set_SlaveBattery", payload);
                if (ok) restoredAny = true;
                else if (!restoredAny) errors.Add("恢复 SlaveBattery 功耗失败：" + err);
            }
            if (restoredAny) errors.Clear();
            _limitsChanged = false;
        }

        if (_modeChanged && _modeCaptured)
        {
            var restoredMode = false;
            if (_hasSetData)
            {
                var (ok, _, _) = InvokeSetData(DataBlockShiftMode, _originalShiftByte);
                restoredMode = ok;
            }
            if (!restoredMode && _hasSetAp && _originalApPackage is not null)
            {
                var payload = (byte[])_originalApPackage.Clone();
                payload[0] = ApSubFunctionMode;
                var (ok, err, _) = InvokeWrite("Set_AP", payload);
                if (!ok) errors.Add("恢复 EC 性能模式失败：" + err);
            }
            _modeChanged = false;
            _activeShiftNibble = _model.UserShiftNibble;
        }

        return errors.Count == 0
            ? (true, $"{_model.DisplayName} EC 功耗已恢复")
            : (false, string.Join("；", errors));
    }

    /// <summary>
    /// 检查 EC 的 ShiftMode（Get_AP(0) byte 3 及 Get_Data(0xD2)）：若当前处于 AI Engine / Balanced 等自动模式，
    /// EC 会忽略手动 PL1/PL2 并继续按 17W 运行，因此切到对应档位（Claw A2VM >17W 为 0xC4）并记录原值以便恢复。
    /// </summary>
    private (bool Confirmed, bool Changed, byte AfterShift, string Note) EnsureManualMode(int targetPl1)
    {
        var desiredNibble = ResolveTargetShiftNibble(targetPl1, _model, _verifiedHighTdpNibble);
        var label = desiredNibble == TurboShiftNibble ? "Turbo" : desiredNibble == ExtremeShiftNibble ? "Extreme" : "Manual";
        var result = TrySwitchShiftNibble(desiredNibble, label, forceWrite: false);
        if (result.Confirmed) return result;

        // 若固件明确拒绝目标档位且目标 >17W，依次尝试剩余标准高功耗档位
        if (!_model.IsAmd && targetPl1 > 17)
        {
            foreach (var fallback in GetHighTdpFallbackNibbles(_model, desiredNibble))
            {
                var fb = TrySwitchShiftNibble(fallback, $"Fallback0x{fallback:X}", forceWrite: true);
                if (fb.Confirmed)
                    return (true, fb.Changed, fb.AfterShift, $"{result.Note}; {fb.Note}");
            }
        }

        return result;
    }

    private (bool Confirmed, bool Changed, byte AfterShift, string Note) TrySwitchShiftNibble(
        byte nibble, string label, bool forceWrite)
    {
        var hasAp = TryReadApModePackage(out var beforeAp);
        var hasD2 = TryGetDataByte(DataBlockShiftMode, out var beforeD2);
        var hasCurrent = hasAp || hasD2;
        byte beforeShift = hasAp ? beforeAp[ApModeByteIndex] : beforeD2;

        if (!_modeCaptured && hasCurrent)
        {
            _modeCaptured = true;
            _originalApPackage = hasAp ? (byte[])beforeAp.Clone() : null;
            _originalShiftByte = beforeShift;
        }

        if (!forceWrite && hasCurrent && IsManualShiftActive(beforeShift, nibble))
        {
            _activeShiftNibble = nibble;
            if (hasD2 && !IsManualShiftActive(beforeD2, nibble) && _hasSetData)
                InvokeSetData(DataBlockShiftMode, BuildManualShiftByte(beforeD2, nibble));
            return (true, false, beforeShift, $"shift=0x{beforeShift:X2}(已{label})");
        }

        var targetShift = BuildManualShiftByte(hasCurrent ? beforeShift : (byte)0xC0, nibble);
        var notes = new List<string>(4);
        var wroteAny = false;

        // 1) 写 Set_Data(0xD2, targetShift) 更新 EC RAM ShiftMode
        if (_hasSetData)
        {
            var (okD2, _, hexD2) = InvokeSetData(DataBlockShiftMode, targetShift);
            notes.Add($"Set_Data(D2=0x{targetShift:X2}:{okD2}:{hexD2})");
            if (okD2) wroteAny = true;
        }

        // 2) 同时调用 Set_AP(0) 整包回写第 3 字节：MSI ACPI 的 Set_AP 会触发 EC->BIOS->Intel DTT 通知，
        //    避免仅写 0xD2 时 EC 字节已改但 DTT 仍停留在 17W 策略。
        if (_hasSetAp && hasAp)
        {
            var payload = (byte[])beforeAp.Clone();
            payload[0] = ApSubFunctionMode;
            payload[ApModeByteIndex] = targetShift;
            var (okAp, _, hexAp) = InvokeWrite("Set_AP", payload);
            notes.Add($"Set_AP(0x{targetShift:X2}:{okAp}:{hexAp})");

            if (!okAp)
            {
                var nibbleOnly = (byte)((beforeAp[ApModeByteIndex] & ~ModeNibbleMask) | (nibble & ModeNibbleMask));
                if (nibbleOnly != targetShift)
                {
                    payload[ApModeByteIndex] = nibbleOnly;
                    (okAp, _, hexAp) = InvokeWrite("Set_AP", payload);
                    notes.Add($"Set_AP(0x{nibbleOnly:X2}:{okAp}:{hexAp})");
                }
            }
            if (okAp) wroteAny = true;
        }

        if (wroteAny) Thread.Sleep(80);

        byte afterShift = beforeShift;
        if (TryReadApModePackage(out var afterAp))
        {
            afterShift = afterAp[ApModeByteIndex];
            if (IsManualShiftActive(afterShift, nibble))
            {
                _modeChanged = true;
                _activeShiftNibble = nibble;
                return (true, true, afterShift, $"shift 0x{beforeShift:X2}->0x{afterShift:X2}({string.Join(",", notes)})");
            }
        }
        else if (wroteAny && TryGetDataByte(DataBlockShiftMode, out var afterD2))
        {
            afterShift = afterD2;
            if (IsManualShiftActive(afterD2, nibble))
            {
                _modeChanged = true;
                _activeShiftNibble = nibble;
                return (true, true, afterShift, $"shiftD2 0x{beforeShift:X2}->0x{afterD2:X2}({string.Join(",", notes)})");
            }
        }

        return (false, wroteAny, afterShift, $"shift 0x{beforeShift:X2}->0x{afterShift:X2}(未确认 {string.Join(",", notes)})");
    }

    private string ProbePowerSnapshot()
    {
        if (!_hasGetPower) return "";
        var items = new List<string>(4);
        for (byte sub = 0; sub < 4; sub++)
        {
            var req = new byte[PackageSize];
            req[0] = sub;
            var (ok, _, data) = InvokeWithOutput("Get_Power", req);
            if (ok && data is { Length: > 0 } && data[0] != 0)
                items.Add($"[{sub}]={FormatHexPrefix(data, 8)}");
        }
        return string.Join(" ", items);
    }

    internal static byte ResolveTargetShiftNibble(int pl1, ModelSpec model, byte? verifiedHighTdpNibble = null)
    {
        if (!model.IsAmd && pl1 > 17)
            return verifiedHighTdpNibble ?? model.EffectiveHighTdpNibble;
        return model.UserShiftNibble;
    }

    internal static byte[] GetHighTdpFallbackNibbles(ModelSpec model, byte alreadyTried)
    {
        byte[] ordered = [model.EffectiveHighTdpNibble, TurboShiftNibble, ExtremeShiftNibble, 6, model.UserShiftNibble];
        var result = new List<byte>(4);
        foreach (var n in ordered)
        {
            var masked = (byte)(n & ModeNibbleMask);
            if (masked == (alreadyTried & ModeNibbleMask) || result.Contains(masked)) continue;
            result.Add(masked);
        }
        return result.ToArray();
    }

    internal static bool IsFirmwareSuccess(byte[]? output) =>
        output is { Length: > 0 } && output[0] != 0;

    internal static byte BuildManualShiftByte(byte current, byte userNibble) =>
        (byte)((current & 0xF0) | ShiftSupportedBit | ShiftActiveBit | (userNibble & ModeNibbleMask));

    internal static bool IsManualShiftActive(byte shift, byte userNibble) =>
        (shift & ShiftActiveBit) != 0 && (shift & ModeNibbleMask) == (userNibble & ModeNibbleMask);

    internal static int ResolveEffectivePl2(int pl1, int pl2, ModelSpec model)
    {
        pl1 = Math.Clamp(pl1, model.MinPl1, model.MaxPl1);
        var minBurst = !model.IsAmd && pl1 < model.MaxPl2 ? Math.Min(model.MaxPl2, pl1 + 1) : pl1;
        var resolved = Math.Clamp(Math.Max(pl2, minBurst), model.MinPl2, model.MaxPl2);
        return resolved < pl1 ? pl1 : resolved;
    }

    private bool TryReadApModePackage(out byte[] bytes)
    {
        bytes = [];
        if (!_hasGetAp) return false;
        var req = new byte[PackageSize];
        req[0] = ApSubFunctionMode;
        var (ok, _, data) = InvokeWithOutput("Get_AP", req);
        if (!ok || data is null || data.Length <= ApModeByteIndex || data[0] == 0) return false;
        bytes = data;
        return true;
    }

    private bool TryReadSlaveBattery(out int pl1, out int pl2)
    {
        pl1 = 0;
        pl2 = 0;
        if (!_hasGetSlaveBattery) return false;
        var req = new byte[PackageSize];
        req[0] = SlaveBatterySubPower;
        var (ok, _, data) = InvokeWithOutput("Get_SlaveBattery", req);
        if (!ok || data is null || data.Length < 3 || data[0] == 0) return false;
        int p1 = data[1], p2 = data[2];
        if (!IsPlausibleWatts(p1, p2)) return false;
        pl1 = p1;
        pl2 = p2;
        return true;
    }

    private bool TryReadDataLimits(out int pl1, out int pl2)
    {
        pl1 = 0;
        pl2 = 0;
        if (!_hasGetData) return false;
        if (!TryGetDataByte(DataBlockPl1, out var b1) || !TryGetDataByte(DataBlockPl2, out var b2))
            return false;
        if (!IsPlausibleWatts(b1, b2)) return false;
        pl1 = b1;
        pl2 = b2;
        return true;
    }

    private bool TryGetDataByte(byte block, out byte value)
    {
        value = 0;
        var req = new byte[PackageSize];
        req[0] = block;
        var (ok, _, data) = InvokeWithOutput("Get_Data", req);
        if (!ok || data is null || data.Length < 2 || data[0] == 0) return false;
        value = data[1];
        return true;
    }

    internal static bool IsPlausibleWatts(int pl1, int pl2) =>
        pl1 is >= 4 and <= 100 && pl2 is >= 4 and <= 120 && pl2 >= pl1;

    private (bool Ok, string Error, string Hex) InvokeSetData(byte block, byte value)
    {
        var payload = new byte[PackageSize];
        payload[0] = block;
        payload[1] = value;
        return InvokeWrite("Set_Data", payload);
    }

    private (bool Ok, string Error, string Hex) InvokeWrite(string methodName, byte[] payload)
    {
        var (ok, error, output) = InvokeWithOutput(methodName, payload);
        var hex = FormatHexPrefix(output, 6);
        if (!ok) return (false, error, hex);
        if (!IsFirmwareSuccess(output))
            return (false, $"固件返回 NG（{hex}）", hex);
        return (true, "", hex);
    }

    private static string FormatHexPrefix(byte[]? bytes, int maxLen)
    {
        if (bytes is null || bytes.Length == 0) return "-";
        var count = Math.Min(bytes.Length, maxLen);
        return string.Join("", bytes.Take(count).Select(b => b.ToString("X2")));
    }

    private (bool Ok, string Error, byte[]? Output) InvokeWithOutput(string methodName, byte[] payload)
    {
        var tryInstance = _instance is not null;
        var attempts = tryInstance ? 2 : 1;
        var lastError = "未尝试";
        for (var i = 0; i < attempts; i++)
        {
            var useInstance = tryInstance && i == 0;
            try
            {
                using var package = _packageClass.CreateInstance();
                var buffer = new byte[PackageSize];
                Array.Copy(payload, buffer, Math.Min(payload.Length, PackageSize));
                package["Bytes"] = buffer;

                using var inParams = useInstance
                    ? _instance!.GetMethodParameters(methodName)
                    : _msiClass.GetMethodParameters(methodName);
                if (inParams is null) { lastError = "无方法参数"; continue; }
                inParams["Data"] = package;

                using var outParams = useInstance
                    ? _instance!.InvokeMethod(methodName, inParams, null)
                    : _msiClass.InvokeMethod(methodName, inParams, null);
                var outData = outParams?["Data"] as ManagementBaseObject;
                var bytes = outData?["Bytes"] as byte[];
                if (bytes is null) { lastError = "输出无 Bytes"; continue; }
                return (true, "", bytes);
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
            }
        }
        return (false, lastError, null);
    }

    public void Dispose()
    {
        _instance?.Dispose();
        _packageClass.Dispose();
        _msiClass.Dispose();
    }
}
