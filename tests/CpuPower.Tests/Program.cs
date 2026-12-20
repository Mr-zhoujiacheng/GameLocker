using GameLocker.Services;

static void Check(bool ok, string description)
{
    if (!ok) throw new Exception("FAIL: " + description);
    Console.WriteLine("PASS " + description);
}

const string msi = "Micro-Star International Co., Ltd.";
const string cpu258v = "Intel(R) Core(TM) Ultra 7 258V";
const string cpu155h = "Intel(R) Core(TM) Ultra 7 155H";
const string cpuZ2e = "AMD Ryzen Z2 Extreme";

// 1) MSI Claw 8 AI+ / 7 AI+ (A2VM, Lunar Lake 258V)
var claw8 = MsiClawPower.MatchModel(msi, "Claw 8 AI+ A2VM", "MS-1T52", cpu258v);
Check(claw8 is { Id: "claw-a2vm", MinPl1: 8, MaxPl1: 30, MinPl2: 10, MaxPl2: 37, UserShiftNibble: 3, IsAmd: false },
    "Claw 8 AI+ A2VM matched with 8-30W / 10-37W and UserShift=3");

var claw7 = MsiClawPower.MatchModel("MSI", "Claw 7 AI+ A2VM", "MS-1T42", cpu258v);
Check(claw7 is { Id: "claw-a2vm", DisplayName: "MSI Claw 7 AI+", MaxPl1: 30, MaxPl2: 37, IsAmd: false },
    "Claw 7 AI+ A2VM matched");

var clawBoardOnly = MsiClawPower.MatchModel(msi, "", "MS-1T52", cpu258v);
Check(clawBoardOnly is { Id: "claw-a2vm", MaxPl1: 30, MaxPl2: 37 },
    "Claw 8 AI+ board-only fallback matched");

// 2) MSI Claw A1M (Meteor Lake)
var clawA1m = MsiClawPower.MatchModel(msi, "Claw A1M", "MS-1T41", cpu155h);
Check(clawA1m is { Id: "claw-a1m", MinPl1: 8, MaxPl1: 35, MaxPl2: 45, UserShiftNibble: 3, IsAmd: false },
    "Claw A1M matched with 8-35W / 10-45W");

// 3) MSI Claw 8 EX AI+ (Panther Lake)
var clawEx = MsiClawPower.MatchModel(msi, "Claw 8 EX AI+ CG3EM", "MS-1T91", "Intel Core Ultra");
Check(clawEx is { Id: "claw-8-ex", MinPl1: 8, MaxPl1: 35, MaxPl2: 45, UserShiftNibble: 6, IsAmd: false },
    "Claw 8 EX AI+ matched with UserShift=6");

// 4) MSI Claw A8 (AMD Z2 Extreme)
var clawA8 = MsiClawPower.MatchModel(msi, "Claw A8 BZ2EM", "MS-1T8K", cpuZ2e);
Check(clawA8 is { Id: "claw-a8", MaxPl1: 35, MaxPl2: 45, MaxFppt: 45, IsAmd: true },
    "Claw A8 AMD matched with IsAmd=true and FPPT=45W");

// 5) Non-Claw machines must never match MSI Claw EC model
Check(MsiClawPower.MatchModel(msi, "Prestige 13 AI+ Evo", "MS-13Q3", cpu258v) is null,
    "MSI laptop with 258V rejected");
Check(MsiClawPower.MatchModel("ASUSTeK COMPUTER INC.", "ROG Flow Z13 GZ301VV", "GZ301VV", "i9-13900H") is null,
    "ASUS ROG machine rejected");
Check(MsiClawPower.MatchModel("LENOVO", "Legion Go", "LNVNB161216", "AMD Ryzen Z1 Extreme") is null,
    "Lenovo Legion Go rejected");

// 6) Plausible EC wattage validation
Check(MsiClawPower.IsPlausibleWatts(17, 37), "17/37W plausible");
Check(MsiClawPower.IsPlausibleWatts(30, 30), "30/30W plausible");
Check(!MsiClawPower.IsPlausibleWatts(0, 37), "0W PL1 rejected");
Check(!MsiClawPower.IsPlausibleWatts(30, 25), "PL2 < PL1 rejected");
Check(!MsiClawPower.IsPlausibleWatts(255, 255), "0xFF garbage rejected");

// 7) Intel IPF DLL discovery smoke test (never throws)
var ipfPath = IntelIpfPower.ResolveIpcDllPath();
Console.WriteLine("INFO Intel IPF DLL: " + (ipfPath ?? "(not installed)"));

Console.WriteLine("All CpuPower tests passed.");
