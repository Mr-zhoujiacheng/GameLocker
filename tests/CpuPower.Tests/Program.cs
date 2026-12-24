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

// 7) MSI_ACPI firmware status validation (bytes[0] == 0 means NG/rejected)
Check(!MsiClawPower.IsFirmwareSuccess(null), "null output rejected");
Check(!MsiClawPower.IsFirmwareSuccess([]), "empty output rejected");
Check(!MsiClawPower.IsFirmwareSuccess([0x00, 0x19, 0x1B]), "NG status byte 0x00 rejected");
Check(MsiClawPower.IsFirmwareSuccess([0x01, 0x19, 0x1B]), "OK status byte 0x01 accepted");

// 8) ShiftMode manual bitmask (must always set ShiftSupportedBit | ShiftActiveBit = 0xC0)
Check(MsiClawPower.BuildManualShiftByte(0x81, 3) == 0xC3, "0x81 (bit6=0) -> 0xC3 with ShiftActiveBit set");
Check(MsiClawPower.BuildManualShiftByte(0xC1, 3) == 0xC3, "0xC1 (Balanced) -> 0xC3 (Manual)");
Check(MsiClawPower.BuildManualShiftByte(0x80, 6) == 0xC6, "Claw 8 EX 0x80 -> 0xC6");
Check(!MsiClawPower.IsManualShiftActive(0x83, 3), "0x83 without ShiftActiveBit (0x40) rejected as inactive");
Check(!MsiClawPower.IsManualShiftActive(0xC1, 3), "0xC1 Balanced rejected as manual");
Check(MsiClawPower.IsManualShiftActive(0xC3, 3), "0xC3 Manual active");

// 9) Lunar Lake 258V / Intel Claw PL2 > PL1 enforcement
Check(MsiClawPower.ResolveEffectivePl2(25, 25, claw8!) == 26, "Claw 8 AI+ 258V bumps PL2=PL1(25W) to 26W");
Check(MsiClawPower.ResolveEffectivePl2(30, 30, claw8!) == 31, "Claw 8 AI+ 258V bumps PL2=PL1(30W) to 31W");
Check(MsiClawPower.ResolveEffectivePl2(30, 37, claw8!) == 37, "Claw 8 AI+ 258V keeps PL2=37W");
Check(MsiClawPower.ResolveEffectivePl2(30, 30, clawA8!) == 30, "Claw A8 AMD allows PL2 == PL1");

// 10) Claw 8 AI+ A2VM >17W ShiftMode routing (0xC4 Turbo) and fallback probe order
Check(claw8!.EffectiveHighTdpNibble == 4, "Claw 8 AI+ A2VM HighTdpShiftNibble is 4 (0xC4)");
Check(MsiClawPower.ResolveTargetShiftNibble(17, claw8!) == 3, "Claw 8 AI+ <=17W uses UserShiftNibble=3");
Check(MsiClawPower.ResolveTargetShiftNibble(19, claw8!) == 4, "Claw 8 AI+ >17W switches to TurboShiftNibble=4 (0xC4)");
Check(MsiClawPower.ResolveTargetShiftNibble(25, claw8!, verifiedHighTdpNibble: 0) == 0, "Verified high-TDP shift nibble overrides default");
var fallbacks = MsiClawPower.GetHighTdpFallbackNibbles(claw8!, alreadyTried: 4);
Check(fallbacks.SequenceEqual(new byte[] { 0, 6, 3 }), "Claw 8 AI+ fallback shift probe order after 4 is [0, 6, 3]");

// 11) Intel IPF DLL discovery smoke test (never throws)
var ipfPath = IntelIpfPower.ResolveIpcDllPath();
Console.WriteLine("INFO Intel IPF DLL: " + (ipfPath ?? "(not installed)"));

Console.WriteLine("All CpuPower tests passed.");
