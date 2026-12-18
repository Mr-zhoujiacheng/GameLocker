namespace GameLocker.Services;

/// <summary>同一批 Windows EnergyMeter 计量值。分项与封装总功耗不能互相替代。</summary>
internal sealed class MonitorPowerMeters
{
    private bool _hasApu, _hasCpu, _hasGpu;
    private double _package = double.NaN, _fallbackPackage = double.NaN;
    private double _apu = double.NaN, _socket = double.NaN;
    internal double SystemWatts { get; private set; } = double.NaN;
    internal double CpuWatts { get; private set; } = double.NaN;
    internal double GpuWatts { get; private set; } = double.NaN;
    internal double PackageWatts => double.IsFinite(_package) ? _package : _fallbackPackage;
    internal bool HasApuDomains => _hasApu && (_hasCpu || _hasGpu);

    // 仅在已确认 APU 分项时选封装读数。系统功耗还包括封装外设备，不能用于反推 CPU。
    internal double ApuWatts => !HasApuDomains ? double.NaN
        : _apu > 0 ? _apu : _socket > 0 ? _socket : PackageWatts;

    internal void Add(string name, double milliwatts)
    {
        var watts = milliwatts is >= 0 and < 500_000 ? milliwatts / 1000 : double.NaN;
        switch (name.Trim().ToUpperInvariant())
        {
            case "APU POWER": _hasApu = true; _apu = watts; break;
            case "SOCKET POWER": _socket = watts; break;
            case "SYSTEM POWER": SystemWatts = watts > 0 ? watts : double.NaN; break;
            case "CPU POWER": _hasCpu = true; CpuWatts = watts; break;
            case "GPU POWER": _hasGpu = true; GpuWatts = watts; break;
            case "RAPL_PACKAGE0_PKG": if (watts > 0) _package = watts; break;
            case "PACKAGE0": if (watts > 0) _fallbackPackage = watts; break;
            default:
                // RAPL_Package0_Core*_CORE 不能作为整个封装的读数。
                if (watts > 0 && name.EndsWith("_PKG", StringComparison.OrdinalIgnoreCase))
                    _fallbackPackage = watts;
                break;
        }
    }

    // GPU Power 没有适配器 LUID。只在单卡且确认选择了 Radeon 核显时使用。
    // 8060S 可以预留数 GB 显存，不能用显存大小推断是否为核显。
    internal bool MatchesApuGpu(int hardwareCount, uint vendorId, string description) =>
        HasApuDomains && hardwareCount == 1 && vendorId == 0x1002
        && description.Contains("Radeon", StringComparison.OrdinalIgnoreCase)
        && description.EndsWith(" Graphics", StringComparison.OrdinalIgnoreCase)
        && !description.Contains(" RX ", StringComparison.OrdinalIgnoreCase)
        && !description.Contains(" PRO ", StringComparison.OrdinalIgnoreCase);
}
