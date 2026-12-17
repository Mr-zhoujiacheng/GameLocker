using GameLocker.Services;

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

// GPD G1638-01 的 EnergyMeter，单位 mW。
const string radeon = "AMD Radeon(TM) 8060S Graphics";
var apu = new MonitorPowerMeters();
apu.Add("Apu Power", 13600);
apu.Add("CPU Power", 4220);
apu.Add("GPU Power", 790);
apu.Add("NPU Power", 0);
apu.Add("RAPL_Package0_Core0_CORE", 1310);
apu.Add("RAPL_Package0_PKG", 13190);
apu.Add("Socket Power", 13600);
apu.Add("System Power", 63590);
Check(apu.HasApuDomains && apu.CpuWatts == 4.22 && apu.GpuWatts == 0.79, "Wrong APU power domains");
Check(apu.PackageWatts == 13.19, "Package must remain separate");
Check(apu.MatchesApuGpu(1, 0x1002, radeon), "8060S not matched");
Check(!apu.MatchesApuGpu(2, 0x1002, radeon), "Ambiguous adapter");
Check(!apu.MatchesApuGpu(1, 0x1002, "AMD Radeon RX 7800 XT"), "Discrete Radeon");
Check(!apu.MatchesApuGpu(1, 0x10de, radeon), "Wrong vendor");

apu.Add("gpu power", 0);
Check(apu.GpuWatts == 0, "Idle GPU zero lost");
apu.Add("GPU Power", -1);
Check(double.IsNaN(apu.GpuWatts), "Negative GPU power accepted");
apu.Add("CPU Power", double.PositiveInfinity);
Check(double.IsNaN(apu.CpuWatts), "Invalid CPU power accepted");

var missing = new MonitorPowerMeters();
missing.Add("APU Power", 17000);
missing.Add("CPU Power", 3000);
Check(missing.HasApuDomains && double.IsNaN(missing.GpuWatts), "Missing GPU domain became package power");

var package = new MonitorPowerMeters();
package.Add("RAPL_Package0_Core4_CORE", 220);
Check(double.IsNaN(package.PackageWatts), "A single core was used as package");
package.Add("RAPL_Package0_PKG", 31250);
package.Add("GPU Power", 910);
Check(!package.HasApuDomains && package.PackageWatts == 31.25, "Non-APU fallback changed");
Console.WriteLine("Monitor power tests passed.");
