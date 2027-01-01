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
}

Console.WriteLine("ALL LOSSLESS AUTO TESTS PASSED.");
