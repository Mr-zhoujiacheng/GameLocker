using System.Management;
using System.Runtime.Intrinsics.X86;
using System.Text;
using Microsoft.Win32;
using static GameLocker.Services.CpuPowerService;

namespace GameLocker.Services;

internal sealed class CpuPowerBackend : IDisposable
{
    private const uint MsrRaplPowerUnit = 0x606;
    private const uint MsrPkgPowerLimit = 0x610;
    private const uint MsrPkgPowerInfo = 0x614;
    private const ulong LockBit = 1UL << 63;
    private const double DriftThreshold = 1.0;

    private readonly AmdCpuPower? _amd;
    private readonly MsiClawPower? _msiClaw;
    private readonly MsiClawPower.ModelSpec? _detectedClaw;
    private readonly string? _clawOpenReason;
    private readonly bool _isLunarLake;
    private IntelIpfPower? _ipf;
    private readonly bool _hasMsr;
    private readonly string? _error;
    private readonly ulong _original;
    private readonly double _unit;
    private ulong _changedMask;
    // 固件真实上限与“恢复默认时应写回的值”：重启后登录任务可能已把限制写进寄存器，
    // 若只读当前寄存器，会把已生效的限制误当成固件上限，导致再也无法调高。
    private double _minPl1 = 1;
    private double _minPl2 = 1;
    private double _maxPl1;
    private double _maxPl2;
    private ulong _restoreRaw;
    private int _desiredPl1;
    private int _desiredPl2;
    private int _driftFailures;
    private bool _elevatedPowerMode;
    private PerformanceLevel? _previousPowerMode;
    private bool _highTdpProbeExhausted;

    private static int Shift(int index) => index * 32;
    private static ulong PowerBits(int index) => 0x7FFFUL << Shift(index);
    private static ulong EnableBit(int index) => 1UL << (Shift(index) + 15);
    private static ulong ClampBit(int index) => 1UL << (Shift(index) + 16);
    private static ulong ControlMask(int index) => 0x1FFFFUL << Shift(index);
    private double Watts(ulong raw, int index) => ((raw >> Shift(index)) & 0x7FFF) * _unit;

    public CpuPowerBackend(
        bool installDriverIfMissing = false,
        CancellationToken cancellationToken = default,
        bool oneShot = false)
    {
        try
        {
            if (!X86Base.IsSupported) { _error = "仅支持 x64 Intel / AMD CPU"; return; }
            var id = X86Base.CpuId(0, 0);
            string vendor = Encoding.ASCII.GetString(BitConverter.GetBytes(id.Ebx)
                .Concat(BitConverter.GetBytes(id.Edx)).Concat(BitConverter.GetBytes(id.Ecx)).ToArray());
            if (vendor == "AuthenticAMD")
            {
                _amd = new AmdCpuPower(installDriverIfMissing, cancellationToken);
                return;
            }
            if (vendor != "GenuineIntel") { _error = "当前处理器厂商不支持 CPU 原生功耗控制"; return; }
            using var search = new ManagementObjectSearcher("SELECT NumberOfProcessors FROM Win32_ComputerSystem");
            foreach (ManagementObject system in search.Get())
            {
                using (system)
                    if (Convert.ToInt32(system["NumberOfProcessors"]) != 1)
                    { _error = "暂不支持多插槽处理器功耗设置"; return; }
            }

            // 1) 微星 Claw 掌机（如 Claw 8 AI+ 258V / A2VM、Claw A1M、Claw 8 EX）：
            //    优先接入官方 MSI_ACPI WMI 控制 EC 功耗墙与性能模式，突破默认 17W 限制。
            _detectedClaw = MsiClawPower.DetectCurrentModel();
            _isLunarLake = DetectLunarLakeCpu();
            var claw = MsiClawPower.TryOpen(out var clawReason);
            _clawOpenReason = clawReason;
            if (claw is { Model.IsAmd: false })
                _msiClaw = claw;
            else
                claw?.Dispose();

            // 2) PawnIO Intel MSR（0x606 / 0x610 / 0x614）：与 AMD 一致，提权模式下缺失时静默安装驱动。
            if (PawnIoMsr.EnsureReady(installDriverIfMissing, cancellationToken)
                && PawnIoMsr.ReadMsr(MsrRaplPowerUnit, out var units)
                && PawnIoMsr.ReadMsr(MsrPkgPowerLimit, out _original))
            {
                _unit = Math.Pow(0.5, (int)(units & 0xF));
                if (_unit > 0)
                {
                    _hasMsr = true;
                    _restoreRaw = _original;
                }
            }

            // 3) Intel IPF（ipfsvc / ipfipc.dll）：常驻助手会话时连接，同步写入 MCHBAR MMIO 镜像（0x59A0）。
            //    登录计划任务（oneShot）写完即退出，IPF 会在断连时撤销请求，因此 oneShot 不依赖 IPF。
            if (!oneShot)
                _ipf = IntelIpfPower.TryOpen(out _);

            if (_msiClaw is null && !_hasMsr && _ipf is null)
            {
                _error = PawnIoMsr.Status
                    + (clawReason is not null ? $"；{clawReason}" : "")
                    + "；请先安装随包提供的 PawnIO 驱动";
                return;
            }

            InitializeIntelBounds();
            if (_maxPl1 < 1 || _maxPl2 < 1)
                _error = "Intel 固件未提供有效 PL1 / PL2，禁止写入";
        }
        catch (Exception ex) { _error = "CPU 功耗初始化失败：" + ex.Message; }
    }

    private void InitializeIntelBounds()
    {
        var savedPl1 = SettingsService.Current.CpuPowerOriginalPl1;
        var savedPl2 = SettingsService.Current.CpuPowerOriginalPl2;

        var clawModel = _msiClaw?.Model ?? (_detectedClaw is { IsAmd: false } ? _detectedClaw : null);
        if (clawModel is not null)
        {
            _minPl1 = clawModel.MinPl1;
            _minPl2 = clawModel.MinPl2;
            _maxPl1 = clawModel.MaxPl1;
            _maxPl2 = clawModel.MaxPl2;
            if (_msiClaw is null)
            {
                DebugLog.Write($"[功耗/Intel] 检测到 {clawModel.DisplayName} 但 MSI_ACPI 未就绪（{_clawOpenReason}），保留硬件范围 {_minPl1:0}–{_maxPl1:0}W / {_minPl2:0}–{_maxPl2:0}W 并回退 MSR/IPF");
            }
            if (_hasMsr)
            {
                if (savedPl1 > Watts(_original, 0) && savedPl1 <= _maxPl1)
                    _restoreRaw = (_restoreRaw & ~PowerBits(0)) | ((ulong)Math.Floor(savedPl1 / _unit) << Shift(0));
                if (savedPl2 > Watts(_original, 1) && savedPl2 <= _maxPl2)
                    _restoreRaw = (_restoreRaw & ~PowerBits(1)) | ((ulong)Math.Floor(savedPl2 / _unit) << Shift(1));
            }
            return;
        }

        double msrPl1 = _hasMsr ? Watts(_original, 0) : 0;
        double msrPl2 = _hasMsr ? Watts(_original, 1) : 0;
        double ipfPl1 = 0, ipfPl2 = 0;
        _ipf?.TryReadLimits(out ipfPl1, out ipfPl2);

        // 读取 MSR_PKG_POWER_INFO(0x614) 标称热设计功耗（TDP），防止在节能档首次启用时把上限锁死在低瓦数
        double tdpSpec = 0;
        if (_hasMsr && PawnIoMsr.ReadMsr(MsrPkgPowerInfo, out var info))
        {
            var spec = (info & 0x7FFF) * _unit;
            if (spec is >= 5 and <= 350) tdpSpec = spec;
        }

        _maxPl2 = Math.Max(Math.Max(msrPl2, ipfPl2), savedPl2);
        _maxPl1 = Math.Max(Math.Max(msrPl1, ipfPl1), savedPl1);
        if (tdpSpec > _maxPl1 && (_maxPl2 <= 0 || tdpSpec <= _maxPl2))
            _maxPl1 = tdpSpec;
        if (_maxPl2 < _maxPl1) _maxPl2 = _maxPl1;

        if (_hasMsr && _unit > 0)
        {
            if (savedPl1 > msrPl1)
                _restoreRaw = (_restoreRaw & ~PowerBits(0)) | ((ulong)Math.Floor(savedPl1 / _unit) << Shift(0));
            if (savedPl2 > msrPl2)
                _restoreRaw = (_restoreRaw & ~PowerBits(1)) | ((ulong)Math.Floor(savedPl2 / _unit) << Shift(1));
        }
    }

    public State Read()
    {
        if (_amd != null) return _amd.Read();
        if (_error != null) return new(false, true, _error, []);

        if (_msiClaw is not null)
            return ReadMsiClaw();

        return ReadGenericIntel();
    }

    private State ReadMsiClaw()
    {
        double pl1 = 0, pl2 = 0;
        bool hasEc = _msiClaw!.TryReadLimits(out var ecPl1, out var ecPl2);
        if (hasEc)
        {
            pl1 = ecPl1;
            pl2 = ecPl2;
        }
        else if (_hasMsr && PawnIoMsr.ReadMsr(MsrPkgPowerLimit, out var raw))
        {
            pl1 = Watts(raw, 0);
            pl2 = Watts(raw, 1);
        }
        else if (_ipf is { IsActive: true } && _ipf.TryReadLimits(out var ipf1, out var ipf2))
        {
            pl1 = ipf1;
            pl2 = ipf2;
        }

        pl1 = Math.Clamp(pl1 > 0 ? pl1 : _minPl1, _minPl1, _maxPl1);
        pl2 = Math.Clamp(pl2 > 0 ? pl2 : Math.Max(_minPl2, pl1), _minPl2, _maxPl2);

        var limits = new[]
        {
            new Limit("PL1 / 持续", pl1, _minPl1, _maxPl1, true),
            new Limit("PL2 / 短时", pl2, _minPl2, _maxPl2, true)
        };
        var extra = new List<string> { _msiClaw.Model.DisplayName + " EC" };
        if (_hasMsr) extra.Add("MSR");
        if (_ipf is { IsActive: true }) extra.Add("IPF");
        return new(true, true,
            $"{string.Join(" + ", extra)} · 同步写入 EC 与处理器功耗上限（{_minPl1:0}–{_maxPl1:0}W / {_minPl2:0}–{_maxPl2:0}W）",
            limits);
    }

    private State ReadGenericIntel()
    {
        ulong raw = 0;
        bool msrRead = _hasMsr && PawnIoMsr.ReadMsr(MsrPkgPowerLimit, out raw);
        bool msrLocked = !msrRead || (raw & LockBit) != 0;
        double ipfPl1 = 0, ipfPl2 = 0;
        bool ipfRead = _ipf is { IsActive: true } && _ipf.TryReadLimits(out ipfPl1, out ipfPl2);
        if (!msrRead && !ipfRead)
            return new(false, true, "读取 Intel RAPL 失败", []);

        double curPl1 = msrRead ? Watts(raw, 0) : ipfPl1;
        double curPl2 = msrRead ? Watts(raw, 1) : ipfPl2;
        if (msrRead && ipfRead)
        {
            // 若 IPF/MMIO 存在有效数值且更低，展示日志线索；滑杆仍显示当前设定值便于调高
            if (ipfPl1 > 0 && curPl1 - ipfPl1 > 1.5)
                DebugLog.Write($"[功耗/Intel] 检测到 IPF/MMIO PL1={ipfPl1:0.#}W 低于 MSR PL1={curPl1:0.#}W");
        }

        bool writable0 = (!msrLocked && _maxPl1 >= 1) || (_ipf is { IsActive: true } && _maxPl1 >= 1);
        bool writable1 = (!msrLocked && _maxPl2 >= 1) || (_ipf is { IsActive: true } && _maxPl2 >= 1);

        var limits = new[]
        {
            new Limit("Intel PL1", curPl1, _minPl1, Math.Max(_minPl1, Math.Floor(_maxPl1)), writable0),
            new Limit("Intel PL2", curPl2, _minPl2, Math.Max(_minPl2, Math.Floor(_maxPl2)), writable1)
        };

        string desc;
        if (_detectedClaw is { IsAmd: false } missingClaw)
        {
            string fallbackPath = (!msrLocked, _ipf is { IsActive: true }) switch
            {
                (true, true) => "MSR + IPF/MMIO",
                (true, false) => "MSR",
                (false, true) => "IPF/MMIO",
                _ => "只读"
            };
            desc = $"{missingClaw.DisplayName} 缺少 MSI_ACPI WMI（可能因卸载 MSI Center M 被移除），已改用 {fallbackPath} 控制；若高功耗仍被机身 EC 压在 17W，请恢复 MSI_ACPI 驱动或开启系统最佳性能";
        }
        else if (msrLocked && _ipf is { IsActive: true })
            desc = "Intel IPF（MCHBAR MMIO） · MSR 已被 BIOS 锁定，改由 Intel 官方 IPF 通道控制";
        else if (msrLocked)
            desc = "Intel RAPL 已被 BIOS 锁定，无法修改";
        else if (_ipf is { IsActive: true })
            desc = "Intel RAPL（MSR + IPF/MMIO） · 同步写入 MSR 与 MCHBAR 镜像";
        else
            desc = "Intel RAPL（MSR） · 仅降低 / 恢复初始上限；部分机型可能受 OEM EC / MMIO 策略限制";

        return new(limits.Any(l => l.Writable), true, desc, limits);
    }

    public Result Apply(int index, double watts)
    {
        if (_amd != null) return _amd.Apply(index, watts);
        var state = Read();
        if (index < 0 || index >= state.Limits.Length || !state.Limits[index].Writable)
            return new(false, state.Message);
        var limit = state.Limits[index];
        if (!double.IsFinite(watts) || watts < limit.Minimum - 0.01 || watts > limit.Maximum + 0.01)
            return new(false, $"功耗超出允许范围（{limit.Minimum:0}–{limit.Maximum:0} W），已拒绝写入");

        if (_msiClaw is not null)
            return ApplyMsiClaw(index, watts, state);

        return ApplyGenericIntel(index, watts, state);
    }

    private Result ApplyMsiClaw(int index, double watts, State currentState)
    {
        int curPl1 = (int)Math.Round(currentState.Limits[0].Watts);
        int curPl2 = (int)Math.Round(currentState.Limits[1].Watts);
        int targetPl1 = curPl1;
        int targetPl2 = curPl2;
        string followNote = "";

        if (index == 0)
        {
            targetPl1 = Math.Clamp((int)Math.Round(watts), (int)_minPl1, (int)_maxPl1);
            // Intel Claw / 258V 固件要求 PL2 严格高于 PL1（建议至少 +2W，触顶时夹在 MaxPl2），避免 PL1 == PL2 触发降频
            var minBurst = Math.Min((int)_maxPl2, targetPl1 + 2);
            if (targetPl2 < minBurst)
            {
                targetPl2 = Math.Clamp(minBurst, (int)_minPl2, (int)_maxPl2);
                if (targetPl2 < targetPl1) targetPl2 = targetPl1;
                followNote = $"；短时功耗同步为 {targetPl2} W";
            }
        }
        else
        {
            targetPl2 = Math.Clamp((int)Math.Round(watts), (int)_minPl2, (int)_maxPl2);
            if (targetPl2 < curPl1)
                return new(false, "短时功耗不能低于当前持续功耗，请先降低持续功耗");
            if (targetPl2 == curPl1 && curPl1 < (int)_maxPl2)
            {
                targetPl2 = Math.Min((int)_maxPl2, curPl1 + 1);
                followNote = $"（258V/Claw 要求短时功耗高于持续功耗，已自动设为 {targetPl2} W）";
            }
        }

        // 0) Intel Lunar Lake (258V) / Claw 在 >17W 时必须将 Windows 电源模式置于「最佳性能」，
        //    否则卸载 MSI Center M 后系统停在平衡档会导致 Intel DTT 持续将 MCHBAR MMIO 0x59A0 压回 17W。
        var powerModeNote = EnsureHighTdpWindowsPowerMode(targetPl1);

        // 1) 写微星 Claw EC（>17W 切至 0xC4 Turbo/高功耗档 + 同步写 Set_Data 与 Set_SlaveBattery）
        var (ecOk, ecMsg) = _msiClaw!.ApplyLimits(targetPl1, targetPl2);
        if (!ecOk) return new(false, ecMsg);
        if (_msiClaw.LastApplyChangedShift)
            Thread.Sleep(200); // 给 EC -> ACPI SCI -> Intel DTT 传播新功耗上限的时间

        // 2) 同步写 MSR 0x610（避免此前低瓦数残留的 MSR 把功耗卡住，且确保低瓦数时 Enable+Clamp 生效）
        bool msrSynced = false;
        double msrActualPl1 = 0, msrActualPl2 = 0;
        if (_hasMsr && PawnIoMsr.ReadMsr(MsrPkgPowerLimit, out var before) && (before & LockBit) == 0)
        {
            msrSynced = WriteMsrBoth(before, targetPl1, targetPl2, out var msrAfter);
            msrActualPl1 = Watts(msrAfter, 0);
            msrActualPl2 = Watts(msrAfter, 1);
        }

        // 3) 若 Intel IPF 在线，一并同步目标瓦数；若请求 >18W 且 MMIO/IPF 仍被压在 17W，
        //    闭环探测其余 MSI EC ShiftMode（如 0xC0 / 0xC6 / 0xC3）直至 MMIO/IPF 真正抬升并锁定该档位。
        string ipfClampWarn = "";
        if (_ipf is { IsActive: true })
        {
            _ipf.WriteLimits(targetPl1, targetPl2);
            if (targetPl1 > 18 && _ipf.LastReadbackPl1 > 17.5)
            {
                _msiClaw.SetVerifiedHighTdpNibble(_msiClaw.ActiveShiftNibble);
                _highTdpProbeExhausted = false;
            }
            else if (!_msiClaw.Model.IsAmd && targetPl1 > 18 && _ipf.LastReadbackPl1 is >= 1 and <= 17.5 && !_highTdpProbeExhausted)
            {
                var initialNibble = _msiClaw.ActiveShiftNibble;
                var unlocked = false;
                foreach (var candidate in MsiClawPower.GetHighTdpFallbackNibbles(_msiClaw.Model, initialNibble))
                {
                    var (_, afterShift, probeNote) = _msiClaw.ForceShiftAndApplyLimits(candidate, targetPl1, targetPl2);
                    Thread.Sleep(260);
                    if (_hasMsr && PawnIoMsr.ReadMsr(MsrPkgPowerLimit, out var msrBefore) && (msrBefore & LockBit) == 0)
                    {
                        msrSynced = WriteMsrBoth(msrBefore, targetPl1, targetPl2, out var msrAfter2);
                        msrActualPl1 = Watts(msrAfter2, 0);
                        msrActualPl2 = Watts(msrAfter2, 1);
                    }
                    _ipf.WriteLimits(targetPl1, targetPl2);
                    DebugLog.Write($"[功耗/Claw] 闭环探测 Shift=0x{afterShift:X2}(目标 0x{(0xC0 | candidate):X2}) -> IPF/MMIO={_ipf.LastReadbackPl1:0.#}/{_ipf.LastReadbackPl2:0.#}W ({probeNote})");
                    if (_ipf.LastReadbackPl1 > 17.5)
                    {
                        _msiClaw.SetVerifiedHighTdpNibble(candidate);
                        unlocked = true;
                        DebugLog.Write($"[功耗/Claw] 已锁定解锁 >17W 的 ShiftMode=0x{afterShift:X2}，MMIO/IPF={_ipf.LastReadbackPl1:0.#}/{_ipf.LastReadbackPl2:0.#}W");
                        break;
                    }
                }
                if (!unlocked)
                {
                    _highTdpProbeExhausted = true;
                    // 恢复首选高功耗档位，避免停留在最后一个探测档位
                    _msiClaw.ForceShiftAndApplyLimits(_msiClaw.Model.EffectiveHighTdpNibble, targetPl1, targetPl2);
                }
            }

            if (targetPl1 > 18 && _ipf.LastReadbackPl1 is >= 1 and <= 17.5)
                ipfClampWarn = $"；注意 Intel DTT/MMIO 仍读回 {_ipf.LastReadbackPl1:0.#}W（请确认电量 >30% 且 BIOS User Scenario 未锁定平衡/节能档）";
        }

        _desiredPl1 = targetPl1;
        _desiredPl2 = targetPl2;
        _driftFailures = 0;

        DebugLog.Write($"[功耗/Claw] 应用完成：目标={targetPl1}/{targetPl2}W shift=0x{(0xC0 | _msiClaw.ActiveShiftNibble):X2} "
            + $"MSR={(msrSynced ? $"{msrActualPl1:0.#}/{msrActualPl2:0.#}W" : "N/A")} "
            + $"IPF={(_ipf is { IsActive: true } ? $"{_ipf.LastReadbackPl1:0.#}/{_ipf.LastReadbackPl2:0.#}W" : "N/A")}{powerModeNote}");

        var syncTag = msrSynced ? "（EC + MSR 已同步）" : "（EC 已生效）";
        return new(true, $"{_msiClaw.Model.DisplayName} {(index == 0 ? "PL1" : "PL2")} 已设置：{(index == 0 ? targetPl1 : targetPl2)} W {syncTag}{followNote}{powerModeNote}{ipfClampWarn}");
    }

    private Result ApplyGenericIntel(int index, double watts, State currentState)
    {
        ulong before = 0;
        bool msrAvailable = _hasMsr && PawnIoMsr.ReadMsr(MsrPkgPowerLimit, out before) && (before & LockBit) == 0;
        double curPl1 = msrAvailable ? Watts(before, 0) : currentState.Limits[0].Watts;
        double curPl2 = msrAvailable ? Watts(before, 1) : currentState.Limits[1].Watts;

        bool preferPl2AbovePl1 = _isLunarLake || _detectedClaw is { IsAmd: false };
        var burstMax = Math.Max(1, Math.Floor(_maxPl2));
        bool raiseBurst = false;
        double desiredBurst = curPl2;
        if (index == 0)
        {
            if (watts > burstMax)
                return new(false, $"持续功耗不能超过短时功耗上限（{burstMax:0} W）");
            double minBurst = preferPl2AbovePl1 ? Math.Min(burstMax, watts + 2) : watts;
            if (curPl2 < minBurst)
            {
                raiseBurst = true;
                desiredBurst = minBurst;
            }
        }
        if (index == 1 && watts < curPl1)
            return new(false, "短时功耗不能低于当前持续功耗，请先降低持续功耗");

        double targetPl1 = index == 0 ? watts : curPl1;
        double targetPl2 = index == 1
            ? (preferPl2AbovePl1 && Math.Abs(watts - curPl1) < 0.5 && curPl1 + 1 <= burstMax ? curPl1 + 1 : watts)
            : (raiseBurst ? desiredBurst : curPl2);
        string followNote = raiseBurst ? $"；短时功耗同步为 {targetPl2:0.##} W" : "";

        var powerModeNote = EnsureHighTdpWindowsPowerMode((int)Math.Round(targetPl1));

        bool msrOk = false;
        if (msrAvailable)
        {
            ulong encoded = (ulong)Math.Floor((index == 0 ? targetPl1 : targetPl2) / _unit);
            if (encoded == 0 || encoded > 0x7FFF) return new(false, "RAPL 编码超出范围");

            ulong mask = ControlMask(index);
            ulong target = (before & ~PowerBits(index)) | (encoded << Shift(index)) | EnableBit(index);
            if (index == 0) target |= ClampBit(0); // 启用 PL1 Clamp，确保低瓦数限功真正卡住频率
            if (raiseBurst)
            {
                ulong burstEncoded = (ulong)Math.Floor(targetPl2 / _unit);
                if (burstEncoded == 0 || burstEncoded > 0x7FFF) return new(false, "RAPL 短时功耗编码超出范围");
                mask |= ControlMask(1);
                target = (target & ~PowerBits(1)) | (burstEncoded << Shift(1)) | EnableBit(1);
            }

            _changedMask |= mask;
            bool wrote = PawnIoMsr.WritePackagePowerLimit(target);
            Thread.Sleep(100);
            if (wrote && PawnIoMsr.ReadMsr(MsrPkgPowerLimit, out var actual)
                && (actual & PowerBits(index)) == (target & PowerBits(index))
                && (actual & EnableBit(index)) != 0)
            {
                msrOk = true;
            }
            else
            {
                bool rollback = RestoreFields(mask, before);
                if (_ipf is not { IsActive: true })
                    return new(false, "Intel 功耗写入或读回验证失败；" + (rollback ? "已恢复此前值" : "恢复未获确认，请检查固件 / 重启"));
            }
        }

        // 同步写入 Intel IPF（驱动 MCHBAR MMIO 0x59A0）
        bool ipfOk = false;
        string ipfClampWarn = "";
        if (_ipf is { IsActive: true })
        {
            var (ok, _) = _ipf.WriteLimits((int)Math.Round(targetPl1), (int)Math.Round(targetPl2));
            ipfOk = ok;
            if (targetPl1 > 18 && _ipf.LastReadbackPl1 is >= 1 and <= 17.5)
            {
                ipfClampWarn = _detectedClaw is { IsAmd: false }
                    ? $"；但 Intel DTT/MMIO 仍被压在 {_ipf.LastReadbackPl1:0.#}W（本机缺少 MSI_ACPI WMI，EC 可能锁定在 17W）"
                    : $"；注意 Intel DTT/MMIO 仍读回 {_ipf.LastReadbackPl1:0.#}W";
            }
        }

        if (!msrOk && !ipfOk)
            return new(false, "Intel RAPL 读取失败或已被 BIOS 锁定");

        _desiredPl1 = (int)Math.Round(targetPl1);
        _desiredPl2 = (int)Math.Round(targetPl2);
        _driftFailures = 0;

        string pathTag = (msrOk, ipfOk) switch
        {
            (true, true) => "MSR + IPF/MMIO",
            (true, false) => "MSR",
            _ => "IPF/MMIO"
        };
        return new(true, $"Intel {(index == 0 ? "PL1" : "PL2")} 已写入（{pathTag}）：{(index == 0 ? targetPl1 : targetPl2):0.##} W{followNote}{powerModeNote}{ipfClampWarn}");
    }

    /// <summary>
    /// 后台轻量漂移校验：若 EC / MSI Center M / Intel DTT 在运行期间把硬件功耗墙重置回 17W 等默认值，
    /// 检测到设定值与硬件值偏差超过 1W 时自动补写一次（连续失败 3 次即停止，绝不刷写）。
    /// </summary>
    public void ReassertIfDrifted()
    {
        if (_amd != null)
        {
            _amd.ReassertIfDrifted();
            return;
        }
        if (_error != null || _desiredPl1 <= 0 || _desiredPl2 <= 0 || _driftFailures >= 3) return;

        try
        {
            bool drifted = false;
            string driftSource = "";
            if (_msiClaw is not null)
            {
                if (!_msiClaw.IsManualModeActive(out var shiftByte))
                {
                    drifted = true;
                    driftSource = $"EC ShiftMode=0x{shiftByte:X2}";
                }
                else if (_msiClaw.TryReadHardwareLimits(out var ec1, out var ec2)
                    && (Math.Abs(ec1 - _desiredPl1) > DriftThreshold || Math.Abs(ec2 - _desiredPl2) > DriftThreshold))
                {
                    drifted = true;
                    driftSource = $"EC={ec1}/{ec2}W";
                }
            }
            if (!drifted && _hasMsr && PawnIoMsr.ReadMsr(MsrPkgPowerLimit, out var raw) && (raw & LockBit) == 0)
            {
                if (Math.Abs(Watts(raw, 0) - _desiredPl1) > DriftThreshold
                    || Math.Abs(Watts(raw, 1) - _desiredPl2) > DriftThreshold)
                {
                    drifted = true;
                    driftSource = $"MSR={Watts(raw, 0):0.#}/{Watts(raw, 1):0.#}W";
                }
            }
            if (!drifted && _ipf is { IsActive: true } && _ipf.TryReadLimits(out var ipf1, out var ipf2))
            {
                if (Math.Abs(ipf1 - _desiredPl1) > DriftThreshold)
                {
                    drifted = true;
                    driftSource = $"IPF/MMIO={ipf1:0.#}/{ipf2:0.#}W";
                }
            }
            if (!drifted)
            {
                _driftFailures = 0;
                return;
            }

            EnsureHighTdpWindowsPowerMode(_desiredPl1);

            bool ok = false;
            if (_msiClaw is not null)
            {
                var (ecOk, _) = _msiClaw.ApplyLimits(_desiredPl1, _desiredPl2);
                ok = ecOk;
            }
            if (_hasMsr && PawnIoMsr.ReadMsr(MsrPkgPowerLimit, out var before) && (before & LockBit) == 0)
            {
                if (WriteMsrBoth(before, _desiredPl1, _desiredPl2, out _)) ok = true;
            }
            bool ipfStillClamped = false;
            if (_ipf is { IsActive: true })
            {
                var (ipfOk, _) = _ipf.WriteLimits(_desiredPl1, _desiredPl2);
                if (ipfOk) ok = true;
                if (driftSource.StartsWith("IPF/MMIO", StringComparison.Ordinal)
                    && _ipf.LastReadbackPl1 >= 1
                    && Math.Abs(_ipf.LastReadbackPl1 - _desiredPl1) > DriftThreshold)
                {
                    // IPF/MMIO 仍被固件/DTT 策略硬夹时按失败计次，连续 3 次后停止重复补写
                    ipfStillClamped = true;
                }
            }

            if (ok && !ipfStillClamped)
            {
                _driftFailures = 0;
                DebugLog.Write($"[功耗/Intel] 检测到固件/EC 漂移（{driftSource}），已重新维持 PL1={_desiredPl1}W PL2={_desiredPl2}W");
            }
            else
            {
                _driftFailures++;
                DebugLog.Write($"[功耗/Intel] 漂移补写未解除限制（源={driftSource}，第 {_driftFailures} 次）");
            }
        }
        catch (Exception ex)
        {
            _driftFailures++;
            DebugLog.Write("[功耗/Intel] 维持写回失败：" + ex.Message);
        }
    }

    private bool WriteMsrBoth(ulong before, int pl1Watts, int pl2Watts, out ulong actual)
    {
        actual = before;
        if (!_hasMsr || _unit <= 0 || (before & LockBit) != 0) return false;
        ulong e1 = (ulong)Math.Floor(pl1Watts / _unit);
        ulong e2 = (ulong)Math.Floor(Math.Max(pl2Watts, pl1Watts) / _unit);
        if (e1 == 0 || e1 > 0x7FFF || e2 == 0 || e2 > 0x7FFF) return false;

        ulong mask = ControlMask(0) | ControlMask(1);
        ulong target = (before & ~PowerBits(0) & ~PowerBits(1))
            | (e1 << Shift(0)) | EnableBit(0) | ClampBit(0)
            | (e2 << Shift(1)) | EnableBit(1);
        _changedMask |= mask;
        if (!PawnIoMsr.WritePackagePowerLimit(target)) return false;
        Thread.Sleep(60);
        return PawnIoMsr.ReadMsr(MsrPkgPowerLimit, out actual)
            && (actual & PowerBits(0)) == (target & PowerBits(0))
            && (actual & PowerBits(1)) == (target & PowerBits(1));
    }

    private static bool RestoreFields(ulong mask, ulong original)
    {
        if (!PawnIoMsr.ReadMsr(MsrPkgPowerLimit, out var now)) return false;
        ulong powerMask = mask & (PowerBits(0) | PowerBits(1));
        if ((now & mask) == (original & mask)) return true;
        if ((now & LockBit) != 0) return false;
        if (!PawnIoMsr.WritePackagePowerLimit((now & ~mask) | (original & mask))) return false;
        Thread.Sleep(100);
        return PawnIoMsr.ReadMsr(MsrPkgPowerLimit, out var read)
            && (powerMask == 0 ? (read & mask) == (original & mask) : (read & powerMask) == (original & powerMask));
    }

    public Result Restore()
    {
        if (_amd != null) return _amd.Restore();

        _desiredPl1 = 0;
        _desiredPl2 = 0;
        _driftFailures = 0;

        // 释放 Intel IPF 会话：IPF 断连即自动撤销本客户端的所有 RAPL 请求
        if (_ipf is not null)
        {
            _ipf.Dispose();
            _ipf = null;
        }

        var errors = new List<string>();

        if (_hasMsr)
        {
            var mask = _changedMask;
            if (_maxPl1 > Watts(_original, 0) && _msiClaw is null) mask |= PowerBits(0);
            if (_maxPl2 > Watts(_original, 1) && _msiClaw is null) mask |= PowerBits(1);
            if (mask != 0)
            {
                if (!RestoreFields(mask, _restoreRaw))
                    errors.Add("Intel MSR 初始功耗恢复未获确认");
                else
                    _changedMask = 0;
            }
        }

        if (_msiClaw is not null)
        {
            var (ok, msg) = _msiClaw.Restore();
            if (!ok) errors.Add(msg);
        }

        if (_elevatedPowerMode && _previousPowerMode is { } prevMode)
        {
            _elevatedPowerMode = false;
            _previousPowerMode = null;
            PerformanceService.ApplyLevel(prevMode);
        }

        if (errors.Count > 0)
            return new(false, string.Join("；", errors) + "，请检查固件 / 重启");
        return new(true, "Intel 初始功耗限制已恢复并验证");
    }

    internal static bool IsLunarLakeProcessorName(string processorName)
    {
        if (string.IsNullOrWhiteSpace(processorName)) return false;
        var compact = string.Concat(processorName.Where(char.IsLetterOrDigit)).ToUpperInvariant();
        if (!compact.Contains("ULTRA", StringComparison.Ordinal)) return false;
        return compact.Contains("288V", StringComparison.Ordinal)
            || compact.Contains("268V", StringComparison.Ordinal)
            || compact.Contains("266V", StringComparison.Ordinal)
            || compact.Contains("258V", StringComparison.Ordinal)
            || compact.Contains("256V", StringComparison.Ordinal)
            || compact.Contains("238V", StringComparison.Ordinal)
            || compact.Contains("236V", StringComparison.Ordinal)
            || compact.Contains("228V", StringComparison.Ordinal)
            || compact.Contains("226V", StringComparison.Ordinal);
    }

    internal static bool ShouldElevateWindowsPowerMode(bool isClawIntel, bool isLunarLake, int targetPl1Watts) =>
        (isClawIntel || isLunarLake) && targetPl1Watts > 17;

    private static bool DetectLunarLakeCpu()
    {
        try
        {
            using var cpu = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return IsLunarLakeProcessorName(cpu?.GetValue("ProcessorNameString") as string ?? "");
        }
        catch { return false; }
    }

    private string EnsureHighTdpWindowsPowerMode(int targetPl1Watts)
    {
        bool isClawIntel = _msiClaw is not null || _detectedClaw is { IsAmd: false };
        if (!ShouldElevateWindowsPowerMode(isClawIntel, _isLunarLake, targetPl1Watts))
            return "";
        try
        {
            var current = PerformanceService.GetState();
            if (current.Available && current.Level == PerformanceLevel.Performance)
                return "";
            if (!_elevatedPowerMode && current.Available)
                _previousPowerMode = current.Level;
            var (ok, msg) = PerformanceService.ApplyLevel(PerformanceLevel.Performance);
            if (ok) _elevatedPowerMode = true;
            DebugLog.Write($"[功耗/Intel] PL1={targetPl1Watts}W > 17W，自动切换 Windows 电源模式为「最佳性能」以解除 DTT 17W 限制：{ok} {msg}");
            return ok ? "；已联动系统「最佳性能」" : "";
        }
        catch (Exception ex)
        {
            DebugLog.Write("[功耗/Intel] 自动切换最佳性能电源模式失败：" + ex.Message);
            return "";
        }
    }

    public void Dispose()
    {
        _amd?.Dispose();
        _ipf?.Dispose();
        _ipf = null;
        _msiClaw?.Dispose();
        if (_hasMsr) PawnIoMsr.Close();
    }
}
