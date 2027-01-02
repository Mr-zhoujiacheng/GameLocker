using System.Xml.Linq;
using GameLocker.Services;

static void Check(bool ok, string description)
{
    if (!ok) throw new Exception("FAIL: " + description);
    Console.WriteLine("PASS " + description);
}

// 1. Hotkey parsing from Lossless Scaling Settings.xml
{
    var def = LosslessScalingService.ParseScaleHotkey((XDocument?)null);
    Check(def.Key == 0x53 && def.Mods == (KeySendService.ModCtrl | KeySendService.ModAlt) && !def.FromSettings,
        "Null Settings.xml falls back to Ctrl+Alt+S");

    var docDefault = XDocument.Parse("""
        <Settings>
          <Hotkey>S</Hotkey>
          <HotkeyModifierKeys>Control Alt</HotkeyModifierKeys>
        </Settings>
        """);
    var hk1 = LosslessScalingService.ParseScaleHotkey(docDefault);
    Check(hk1.Key == 0x53 && hk1.Mods == (KeySendService.ModCtrl | KeySendService.ModAlt) && hk1.FromSettings && hk1.Label == "Ctrl+Alt+S",
        "Standard Settings.xml Hotkey=S, HotkeyModifierKeys='Control Alt' parses to Ctrl+Alt+S");

    var docCustomCombo = XDocument.Parse("""
        <Settings>
          <Hotkey>F10</Hotkey>
          <HotkeyModifierKeys>Ctrl, Shift</HotkeyModifierKeys>
        </Settings>
        """);
    var hk2 = LosslessScalingService.ParseScaleHotkey(docCustomCombo);
    Check(hk2.Key == 0x79 && hk2.Mods == (KeySendService.ModCtrl | KeySendService.ModShift) && hk2.FromSettings && hk2.Label == "Ctrl+Shift+F10",
        "Custom Settings.xml Hotkey=F10, HotkeyModifierKeys='Ctrl, Shift' parses to Ctrl+Shift+F10");

    var docSingleKey = XDocument.Parse("""
        <Settings>
          <Hotkey>F9</Hotkey>
          <HotkeyModifierKeys>None</HotkeyModifierKeys>
        </Settings>
        """);
    var hk3 = LosslessScalingService.ParseScaleHotkey(docSingleKey);
    Check(hk3.Key == 0x78 && hk3.Mods == 0 && hk3.FromSettings && hk3.Label == "F9",
        "Single-key Settings.xml Hotkey=F9, HotkeyModifierKeys=None parses to F9 with no modifiers");

    var docSingleKeyNoModsNode = XDocument.Parse("""
        <Settings>
          <Hotkey>Insert</Hotkey>
        </Settings>
        """);
    var hk4 = LosslessScalingService.ParseScaleHotkey(docSingleKeyNoModsNode);
    Check(hk4.Key == 0x2D && hk4.Mods == 0 && hk4.FromSettings,
        "Single-key Settings.xml with omitted HotkeyModifierKeys parses to Insert with no modifiers");

    var docNumPad = XDocument.Parse("""
        <Settings>
          <Hotkey>NumPad5</Hotkey>
          <HotkeyModifierKeys>Alt Windows</HotkeyModifierKeys>
        </Settings>
        """);
    var hk5 = LosslessScalingService.ParseScaleHotkey(docNumPad);
    Check(hk5.Key == 0x65 && hk5.Mods == (KeySendService.ModAlt | KeySendService.ModWin) && hk5.FromSettings,
        "NumPad5 with Alt+Windows parses correctly");

    var docDigitD = XDocument.Parse("""
        <Settings>
          <Hotkey>D7</Hotkey>
          <HotkeyModifierKeys>Menu</HotkeyModifierKeys>
        </Settings>
        """);
    var hk6 = LosslessScalingService.ParseScaleHotkey(docDigitD);
    Check(hk6.Key == '7' && hk6.Mods == KeySendService.ModAlt && hk6.FromSettings,
        "WPF D7 + Menu parses to Alt+7");

    var docInvalid = XDocument.Parse("""
        <Settings>
          <Hotkey>UnknownKeyName</Hotkey>
          <HotkeyModifierKeys>Control Alt</HotkeyModifierKeys>
        </Settings>
        """);
    var hk7 = LosslessScalingService.ParseScaleHotkey(docInvalid);
    Check(hk7.Key == 0x53 && hk7.Mods == (KeySendService.ModCtrl | KeySendService.ModAlt) && !hk7.FromSettings,
        "Unknown Hotkey name safely falls back to Ctrl+Alt+S");

    var docInvalidMod = XDocument.Parse("""
        <Settings>
          <Hotkey>S</Hotkey>
          <HotkeyModifierKeys>BogusMod</HotkeyModifierKeys>
        </Settings>
        """);
    var hk8 = LosslessScalingService.ParseScaleHotkey(docInvalidMod);
    Check(hk8.Key == 0x53 && hk8.Mods == (KeySendService.ModCtrl | KeySendService.ModAlt) && !hk8.FromSettings,
        "Unknown HotkeyModifierKeys token safely falls back to Ctrl+Alt+S");
}

// 2. StartMinimized / MinimizeToTray parsing
{
    var docMin = XDocument.Parse("<Settings><StartMinimized>true</StartMinimized></Settings>");
    Check(LosslessScalingService.ParseStartsMinimized(docMin), "StartMinimized=true detected");

    var docTray = XDocument.Parse("<Settings><MinimizeToTray>true</MinimizeToTray></Settings>");
    Check(LosslessScalingService.ParseStartsMinimized(docTray), "MinimizeToTray=true detected");

    var docFalse = XDocument.Parse("<Settings><StartMinimized>false</StartMinimized></Settings>");
    Check(!LosslessScalingService.ParseStartsMinimized(docFalse), "StartMinimized=false returns false");
}

// 3. EvaluateScalingState: overlay visibility must win even when GPU usage is 0..4.9%
{
    Check(LosslessScalingService.EvaluateScalingState(hasOverlay: true, gpuUsage: 0.0),
        "Visible LosslessScalingBlk overlay with 0% PDH GPU still evaluates as scaling ON (prevents double-toggle OFF)");
    Check(LosslessScalingService.EvaluateScalingState(hasOverlay: true, gpuUsage: 2.4),
        "Visible LosslessScalingBlk overlay with 2.4% GPU (below 5% threshold) evaluates as scaling ON");
    Check(LosslessScalingService.EvaluateScalingState(hasOverlay: true, gpuUsage: -1.0),
        "Visible LosslessScalingBlk overlay with unavailable PDH (-1) evaluates as scaling ON");
    Check(LosslessScalingService.EvaluateScalingState(hasOverlay: false, gpuUsage: 18.0),
        "High GPU usage (>=5%) evaluates as scaling ON even without overlay");
    Check(!LosslessScalingService.EvaluateScalingState(hasOverlay: false, gpuUsage: 0.0),
        "No overlay and 0% GPU evaluates as scaling OFF");
    Check(!LosslessScalingService.EvaluateScalingState(hasOverlay: false, gpuUsage: 4.9),
        "No overlay and 4.9% GPU evaluates as scaling OFF");
    Check(!LosslessScalingService.EvaluateScalingState(hasOverlay: false, gpuUsage: -1.0),
        "No overlay and unavailable PDH evaluates as scaling OFF");
}

// 4. Source contract checks for GameDisplaySession & GameLibrarySessions integration
{
    var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
    var displaySessionSrc = File.ReadAllText(Path.Combine(repoRoot, "Services", "GameDisplaySession.cs"));
    var librarySessionsSrc = File.ReadAllText(Path.Combine(repoRoot, "Services", "GameLibrarySessions.cs"));
    var launchSrc = File.ReadAllText(Path.Combine(repoRoot, "Services", "LaunchService.cs"));

    Check(displaySessionSrc.Contains("EnsureFrameGenOnAsync", StringComparison.Ordinal),
        "GameDisplaySession uses EnsureFrameGenOnAsync instead of toggle ActivateAsync");
    Check(displaySessionSrc.Contains("FindRunningLibraryGameWindow", StringComparison.Ordinal),
        "GameDisplaySession resolves running library game window directly instead of relying on paused ForegroundWatcherService");
    Check(!displaySessionSrc.Contains("if (LosslessScalingService.IsLsfgScaling)", StringComparison.Ordinal),
        "GameDisplaySession no longer short-circuits on stale cached IsLsfgScaling before checking live window");
    Check(librarySessionsSrc.Contains("NeedsAutoLosslessRetry", StringComparison.Ordinal),
        "GameLibrarySessions supports bounded AutoLossless retry when foreground stays on the game");
    Check(launchSrc.Contains("internal static nint FindRunningLibraryGameWindow(GameLibraryEntry game)", StringComparison.Ordinal),
        "LaunchService exposes FindRunningLibraryGameWindow");

    // 5. Frayxel built-in engine normalization, profile clamping, bundled runtime, and wiring checks
    Check(LosslessScalingService.NormalizeFrameGenEngine("frayxel") == LosslessScalingService.EngineFrayxel,
        "NormalizeFrameGenEngine accepts FRAYXEL case-insensitively");
    Check(LosslessScalingService.NormalizeFrameGenEngine("LSFG") == LosslessScalingService.EngineLsfg,
        "NormalizeFrameGenEngine preserves LSFG");
    Check(LosslessScalingService.NormalizeFrameGenEngine("OPTISCALER") == LosslessScalingService.EngineLsfg,
        "NormalizeFrameGenEngine migrates legacy OPTISCALER to LSFG");
    Check(LosslessScalingService.NormalizeFrameGenEngine(null) == LosslessScalingService.EngineLsfg,
        "NormalizeFrameGenEngine defaults null to LSFG");

    var fxItem = new GameLocker.Models.LaunchItem
    {
        FrameGenEngine = "FRAYXEL",
        FrayxelQuality = "STANDARD",
        FrayxelMode = "ADAPTIVE",
        FrayxelMultiplier = 99,
        FrayxelTargetFps = 10,
        FrayxelHdr = true,
        FrayxelAllowTearing = false,
        FrayxelCaptureCursor = true
    };
    Check(LosslessScalingService.UsesFrayxel(fxItem), "UsesFrayxel returns true for FRAYXEL engine");
    var prof = LosslessScalingService.BuildFrayxelProfile(fxItem);
    Check(prof.Quality == "standard" && prof.Mode == "adaptive" && prof.Multiplier == 6 && prof.TargetFps == 30 && prof.Hdr && !prof.AllowTearing && prof.CaptureCursor,
        "BuildFrayxelProfile normalizes quality/mode and clamps multiplier(2..6) and targetFps(30..240)");

    var bundledDir = Path.Combine(repoRoot, "Resources", "Frayxel");
    Check(FrayxelHostService.IsRuntimePresent(bundledDir),
        "Resources/Frayxel contains bundled FrayxelHost.exe and frayxel_gpu.dll");
    Check(File.Exists(Path.Combine(bundledDir, "LICENSE-Frayxel.txt")),
        "Resources/Frayxel includes MIT LICENSE notice");

    var monitorSrc = File.ReadAllText(Path.Combine(repoRoot, "Services", "MonitorService.cs"));
    var mainWinSrc = File.ReadAllText(Path.Combine(repoRoot, "MainWindow.xaml.cs"));
    var configSrc = File.ReadAllText(Path.Combine(repoRoot, "Services", "ConfigService.cs"));
    Check(monitorSrc.Contains("ActiveFrayxelOutputPid", StringComparison.Ordinal),
        "MonitorService tracks FrayxelHost output PID for dual FPS reporting");
    Check(mainWinSrc.Contains("StopFrayxelForExitAsync", StringComparison.Ordinal),
        "MainWindow cleans up FrayxelHost on app exit");
    Check(configSrc.Contains("NormalizeFrameGenEngine", StringComparison.Ordinal),
        "ConfigService preserves LSFG and FRAYXEL engines during migration");
    var losslessSrc = File.ReadAllText(Path.Combine(repoRoot, "Services", "LosslessScalingService.cs"));
    var frayxelSrc = File.ReadAllText(Path.Combine(repoRoot, "Services", "LosslessScalingService.Frayxel.cs"));
    Check(losslessSrc.Contains("HideToTrayAndResumeGameAsync", StringComparison.Ordinal),
        "LosslessScalingService resumes automatic pause before activating LSFG");
    Check(frayxelSrc.Contains("HideToTrayAndResumeGameAsync", StringComparison.Ordinal),
        "LosslessScalingService.Frayxel resumes automatic pause before activating Frayxel");

    // 6. FrayxelSdkUpdateService parsing, ABI gate, and SHA-256 verification
    using (var listDoc = System.Text.Json.JsonDocument.Parse("""
        [
          {"name":"Frayxel-SDK-0.8.1-D3D11-win64.zip","size":1800000,"download_url":"https://example.com/0.8.1.zip"},
          {"name":"Frayxel-SDK-0.9.2-D3D12-win64.zip","size":1900000,"download_url":"https://example.com/d3d12.zip"},
          {"name":"Frayxel-SDK-0.9.2-win64.zip","size":5200000,"download_url":"https://example.com/all.zip"},
          {"name":"Frayxel-SDK-0.9.1-D3D11-win64.zip","size":1890000,"download_url":"https://example.com/0.9.1.zip"},
          {"name":"Frayxel-SDK-0.9.2-D3D11-win64.zip","size":1950000,"download_url":"https://example.com/0.9.2.zip"}
        ]
        """))
    {
        var parsed = FrayxelSdkUpdateService.ParseLatestRelease(listDoc.RootElement);
        Check(parsed.Version == new Version(0, 9, 2) && parsed.FileName == "Frayxel-SDK-0.9.2-D3D11-win64.zip",
            "ParseLatestRelease picks highest D3D11-win64 SDK zip and ignores D3D12/all-in-one packages");
    }

    var tmpStage = Path.Combine(Path.GetTempPath(), "frayxel-upd-test-" + Guid.NewGuid().ToString("N"));
    try
    {
        var dllDir = Path.Combine(tmpStage, "bin", "x64");
        Directory.CreateDirectory(dllDir);
        var fakeDll = Path.Combine(dllDir, "frayxel_gpu.dll");
        File.WriteAllBytes(fakeDll, [1, 2, 3, 4, 5, 6, 7, 8]);
        var goodHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData([1, 2, 3, 4, 5, 6, 7, 8])).ToLowerInvariant();

        // Reject incompatible ABI V3
        File.WriteAllText(Path.Combine(tmpStage, "manifest.json"),
            "{\"version\":\"1.0.0\",\"abi\":196608,\"sha256\":{\"bin/x64/frayxel_gpu.dll\":\"" + goodHash + "\"}}");
        var abiRejected = false;
        try { FrayxelSdkUpdateService.ValidateExtractedSdk(tmpStage); } catch (InvalidOperationException) { abiRejected = true; }
        Check(abiRejected, "ValidateExtractedSdk rejects incompatible ABI (e.g. V3)");

        // Reject bad SHA-256
        File.WriteAllText(Path.Combine(tmpStage, "manifest.json"),
            """{"version":"0.9.2","abi":131072,"sha256":{"bin/x64/frayxel_gpu.dll":"0000000000000000000000000000000000000000000000000000000000000000"}}""");
        var hashRejected = false;
        try { FrayxelSdkUpdateService.ValidateExtractedSdk(tmpStage); } catch (InvalidDataException) { hashRejected = true; }
        Check(hashRejected, "ValidateExtractedSdk rejects mismatched SHA-256 hash");

        // Accept valid ABI V2 + matching SHA-256
        File.WriteAllText(Path.Combine(tmpStage, "manifest.json"),
            "{\"version\":\"0.9.2\",\"abi\":131072,\"sha256\":{\"bin/x64/frayxel_gpu.dll\":\"" + goodHash + "\"}}");
        var validated = FrayxelSdkUpdateService.ValidateExtractedSdk(tmpStage, new Version(0, 9, 2));
        Check(validated.Version == new Version(0, 9, 2) && validated.DllPath == fakeDll,
            "ValidateExtractedSdk accepts valid ABI V2 manifest and matching SHA-256");
    }
    finally
    {
        try { Directory.Delete(tmpStage, recursive: true); } catch { }
    }

    // 7. Lossless Scaling Settings.xml SyncModeEnum corruption repair & safe write
    {
        var corruptedDoc = XDocument.Parse("""
            <Settings>
              <GameProfiles>
                <Profile>
                  <Title>Default</Title>
                  <Path />
                  <FrameGeneration>LSFG31</FrameGeneration>
                  <LSFG3Mode1>FIXED</LSFG3Mode1>
                  <SyncMode>Default</SyncMode>
                </Profile>
                <Profile>
                  <Title>GameA</Title>
                  <Path>game.exe</Path>
                  <SyncMode>OFF</SyncMode>
                </Profile>
              </GameProfiles>
            </Settings>
            """);
        Check(LosslessScalingService.RepairSettingsDocument(corruptedDoc),
            "RepairSettingsDocument detects and removes invalid <SyncMode>Default</SyncMode>");
        var profs = corruptedDoc.Root!.Element("GameProfiles")!.Elements("Profile").ToList();
        Check(profs[0].Element("SyncMode") is null,
            "RepairSettingsDocument removes corrupted mixed-case Default SyncMode node");
        Check(profs[1].Element("SyncMode")?.Value == "OFF",
            "RepairSettingsDocument preserves valid <SyncMode>OFF</SyncMode>");
        Check(!LosslessScalingService.RepairSettingsDocument(corruptedDoc),
            "RepairSettingsDocument is idempotent once clean");

        // Writing default params must NEVER re-introduce <SyncMode>Default</SyncMode> and preserves LSFG31 when unchanged
        LosslessScalingService.ApplyProfileParamsToDocument(corruptedDoc, "Default",
            new LosslessScalingService.ProfileParams(FrameGeneration: "LSFG3", SyncMode: "Default"));
        Check(profs[0].Element("SyncMode") is null,
            "ApplyProfileParamsToDocument omits <SyncMode> when Default is selected");
        Check(profs[0].Element("FrameGeneration")?.Value == "LSFG31",
            "ApplyProfileParamsToDocument preserves existing LSFG31 spelling when logical value is unchanged");

        // Explicitly selecting Off writes uppercase OFF to match LSFG3Mode1=FIXED style
        LosslessScalingService.ApplyProfileParamsToDocument(corruptedDoc, "Default",
            new LosslessScalingService.ProfileParams(FrameGeneration: "LSFG3", SyncMode: "Off"));
        Check(profs[0].Element("SyncMode")?.Value == "OFF",
            "ApplyProfileParamsToDocument writes OFF matching uppercase profile style");

        // Switching back to Default removes <SyncMode> cleanly
        LosslessScalingService.ApplyProfileParamsToDocument(corruptedDoc, "Default",
            new LosslessScalingService.ProfileParams(FrameGeneration: "LSFG3", SyncMode: "Default"));
        Check(profs[0].Element("SyncMode") is null,
            "Switching SyncMode back to Default removes <SyncMode> cleanly");
    }
}

Console.WriteLine("ALL LOSSLESS AUTO TESTS PASSED.");
