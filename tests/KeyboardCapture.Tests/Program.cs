using GameLocker.Services;

static void Check(bool ok, string description)
{
    if (!ok) throw new Exception("FAIL: " + description);
    Console.WriteLine("PASS " + description);
}

// 1. KeySendService: Chinese IME VK_PROCESSKEY (0xE5) -> real physical VK via scan code
Check(KeySendService.TryResolveCaptureKey(0xE5, 0x1E, false, out var vkA, out var modsA) && vkA == 0x41 && modsA == 0,
    "Chinese IME VK_PROCESSKEY scan code 0x1E resolves to A (0x41)");
Check(KeySendService.TryResolveCaptureKey(0xE5, 0x39, false, out var vkSpace, out _) && vkSpace == 0x20,
    "Chinese IME VK_PROCESSKEY scan code 0x39 resolves to Space (0x20)");
Check(KeySendService.TryResolveCaptureKey(0xE5, 0x48, true, out var vkUp, out _) && vkUp == 0x26,
    "Chinese IME VK_PROCESSKEY extended scan code 0x48 resolves to Up Arrow (0x26)");

// 2. KeySendService: Touch / On-screen keyboard VK_PACKET (0xE7) -> real VK + mods
Check(KeySendService.TryResolveCaptureKey(0xE7, 'e', false, out var vkE, out var modsE) && vkE == 0x45 && modsE == 0,
    "VK_PACKET 'e' resolves to E (0x45)");
Check(KeySendService.TryResolveCaptureKey(0xE7, '?', false, out var vkQ, out var modsQ) && vkQ == 0xBF && modsQ == KeySendService.ModShift,
    "VK_PACKET '?' resolves to Shift+/");
Check(!KeySendService.TryResolveCaptureKey(0xE7, '中', false, out _, out _),
    "VK_PACKET non-ASCII Chinese character is rejected instead of recording VK 0xE7");
Check(!KeySendService.TryResolveCaptureKey(0xC3, 0, false, out _, out _),
    "WinUI XInput virtual gamepad key (0xC3) is rejected");
Check(!KeySendService.TryResolveCaptureKey(0xFF, 0x2A, false, out _, out _),
    "Raw Input fake shift (0xFF) is rejected");

// 3. KeyboardHookService: Shortcut capture (single key + modifier combo + Esc cancel + live preview)
using var hook = new KeyboardHookService();
int gotVk = 0, gotMods = 0;
bool cancelled = false;
var previews = new List<string>();
hook.BeginCapture(
    (vk, mods) => { gotVk = vk; gotMods = mods; },
    () => cancelled = true,
    p => previews.Add(p),
    allowStandaloneModifier: false,
    escapeCancels: true,
    armOemGuard: false);

Check(hook.TryHandleCaptureKey(0xA2, 0x1D, false, true, false, out _, () => 0, 1000),
    "Ctrl down handled during shortcut capture");
Check(previews.LastOrDefault() == "Ctrl + …",
    "Ctrl down emits live modifier preview");
Check(hook.TryHandleCaptureKey(0x4B, 0x25, false, true, false, out var swallowK, () => KeySendService.ModCtrl, 1010) && swallowK,
    "Ctrl+K down handled and swallowed");
Check(gotVk == 0x4B && gotMods == KeySendService.ModCtrl && !hook.IsCapturingActive,
    "Ctrl+K commits cleanly and exits capture mode");

// 4. Esc cancels shortcut capture
cancelled = false;
hook.BeginCapture((_, _) => throw new Exception("should not commit"), () => cancelled = true, armOemGuard: false);
Check(hook.TryHandleCaptureKey(0x1B, 0x01, false, true, false, out var swallowEsc, () => 0, 2000) && swallowEsc,
    "Esc down swallowed in shortcut capture");
Check(cancelled && !hook.IsCapturingActive, "Esc cancels shortcut capture");

// 5. Game mapping target capture: Esc is bindable (escapeCancels: false)
gotVk = 0; gotMods = 0;
hook.BeginCapture((vk, mods) => { gotVk = vk; gotMods = mods; }, null, null,
    allowStandaloneModifier: true, escapeCancels: false, armOemGuard: false);
hook.TryHandleCaptureKey(0x1B, 0x01, false, true, false, out _, () => 0, 2500);
Check(gotVk == 0x1B && gotMods == 0, "Esc binds as game mapping target when escapeCancels=false");

// 6. Game mapping target capture: standalone Shift commits on release
gotVk = 0; gotMods = 0;
previews.Clear();
hook.BeginCapture((vk, mods) => { gotVk = vk; gotMods = mods; }, null, p => previews.Add(p),
    allowStandaloneModifier: true, escapeCancels: false, armOemGuard: false);
hook.TryHandleCaptureKey(0xA0, 0x2A, false, true, false, out _, () => KeySendService.ModShift, 3000);
Check(gotVk == 0 && previews.Count == 1 && previews[0].Contains("Shift"),
    "Standalone Shift waits for release and shows preview");
// Raw Input echo of the same Shift down 5ms later must be deduped
hook.TryHandleCaptureKey(0x10, 0x2A, false, true, true, out _, () => KeySendService.ModShift, 3005);
Check(previews.Count == 1, "Raw Input duplicate Shift down within 80ms is deduped");
hook.TryHandleCaptureKey(0xA0, 0x2A, false, false, false, out _, () => 0, 3120);
Check(gotVk == 0x10 && gotMods == 0 && !hook.IsCapturingActive,
    "Standalone Shift commits normalized Shift (0x10) on release");

// 7. Game mapping target capture: Shift+E commits E with ModShift (not standalone Shift)
gotVk = 0; gotMods = 0;
hook.BeginCapture((vk, mods) => { gotVk = vk; gotMods = mods; }, null, null,
    allowStandaloneModifier: true, escapeCancels: false, armOemGuard: false);
hook.TryHandleCaptureKey(0xA0, 0x2A, false, true, false, out _, () => KeySendService.ModShift, 4000);
hook.TryHandleCaptureKey(0x45, 0x12, false, true, false, out _, () => KeySendService.ModShift, 4020);
Check(gotVk == 0x45 && gotMods == KeySendService.ModShift,
    "Shift+E commits E with ModShift in standalone-modifier mode");

// 8. Raw Input fallback works when WH_KEYBOARD_LL did not fire (e.g. unhooked or UIPI-blocked)
gotVk = 0; gotMods = 0;
hook.BeginCapture((vk, mods) => { gotVk = vk; gotMods = mods; }, null, null,
    allowStandaloneModifier: true, escapeCancels: false, armOemGuard: false);
hook.TryHandleCaptureKey(0x11, 0x1D, false, true, true, out _, () => KeySendService.ModCtrl, 5000);
hook.TryHandleCaptureKey(0x46, 0x21, false, true, true, out _, () => KeySendService.ModCtrl, 5040);
Check(gotVk == 0x46 && gotMods == KeySendService.ModCtrl,
    "Raw Input fallback captures Ctrl+F when WH_KEYBOARD_LL is absent");

// 9. Raw Input fallback captures standalone Alt on release
gotVk = 0; gotMods = 0;
hook.BeginCapture((vk, mods) => { gotVk = vk; gotMods = mods; }, null, null,
    allowStandaloneModifier: true, escapeCancels: false, armOemGuard: false);
hook.TryHandleCaptureKey(0x12, 0x38, false, true, true, out _, () => KeySendService.ModAlt, 6000);
hook.TryHandleCaptureKey(0x12, 0x38, false, false, true, out _, () => 0, 6100);
Check(gotVk == 0x12 && gotMods == 0,
    "Raw Input fallback captures standalone Alt on release");

// 10. Single-key shortcut tap-vs-hold preserves long press
hook.SetShortcuts(new KeyboardShortcuts(new(0x76, 0), new(0x77, 0), default, default));
var fired = new List<(ShortcutAction Action, string Source)>();
var injected = new List<int>();
ShortcutAction? startedTimer = null;
ShortcutAction? stoppedTimer = null;

// 10a) Short tap (120ms): swallows down & up, fires on up
Check(hook.TryHandleHookSingleKey(0x76, 0, true, 1000, out var swDown,
        startHoldTimer: a => startedTimer = a) && swDown && startedTimer == ShortcutAction.Launcher,
    "Single-key down is held for tap/hold classification and starts timer");
Check(hook.TryHandleHookSingleKey(0x76, 0, false, 1120, out var swUp,
        fire: (a, s) => fired.Add((a, s)), stopHoldTimer: a => stoppedTimer = a) && swUp
        && stoppedTimer == ShortcutAction.Launcher && fired.SequenceEqual([(ShortcutAction.Launcher, "WH_KEYBOARD_LL")]),
    "Single-key short tap swallows up, stops timer, and fires shortcut");

// 10b) Long press (timer expires while key still down): injects down, passes repeat & up through, never fires shortcut
fired.Clear();
injected.Clear();
Check(hook.TryHandleHookSingleKey(0x77, 0, true, 2000, out var swLongDown) && swLongDown,
    "Single-key long press initially holds key");
hook.HandleSingleKeyHoldTimeout(ShortcutAction.Library, isPhysicallyDown: vk => vk == 0x77, injectKeyDown: vk => injected.Add(vk));
Check(injected.SequenceEqual([0x77]), "Hold timeout injects deferred keyDown once");
Check(hook.TryHandleHookSingleKey(0x77, 0, true, 2380, out var swRepeat) && !swRepeat,
    "Auto-repeat after hold promotion passes through");
Check(hook.TryHandleHookSingleKey(0x77, 0, false, 2900, out var swLongUp) && !swLongUp && fired.Count == 0,
    "Single-key long press passes keyUp through and does not fire shortcut");

// 10c) Raw Input elevated fallback: short tap fires on break, long press does not fire
fired.Clear();
Check(hook.TryHandleRawSingleKey(0x76, 0, false, 4000, (a, s) => fired.Add((a, s))),
    "Raw Input single-key make recorded");
Check(hook.TryHandleRawSingleKey(0x76, 0, true, 4100, (a, s) => fired.Add((a, s)))
        && fired.SequenceEqual([(ShortcutAction.Launcher, "RawKeyboard")]),
    "Raw Input single-key short tap fires on break");
fired.Clear();
hook.TryHandleRawSingleKey(0x77, 0, false, 5000, (a, s) => fired.Add((a, s)));
hook.TryHandleRawSingleKey(0x77, 0, true, 5600, (a, s) => fired.Add((a, s)));
Check(fired.Count == 0, "Raw Input single-key long press does not fire shortcut");

// 10d) Combined LL + Raw Input on same press does not double-fire
fired.Clear();
hook.TryHandleHookSingleKey(0x76, 0, true, 7000, out _);
hook.TryHandleRawSingleKey(0x76, 0, false, 7005, (a, s) => fired.Add((a, s)));
hook.TryHandleHookSingleKey(0x76, 0, false, 7100, out _, fire: (a, s) => fired.Add((a, s)));
hook.TryHandleRawSingleKey(0x76, 0, true, 7105, (a, s) => fired.Add((a, s)));
Check(fired.Count == 1 && fired[0].Source == "WH_KEYBOARD_LL",
    "Combined LL + Raw Input single-key tap fires exactly once");

Console.WriteLine("ALL KEYBOARD CAPTURE TESTS PASSED");

namespace GameLocker.Services
{
    internal static class DebugLog
    {
        public static bool Enabled => false;
        public static void Write(string message) { }
    }

    internal static class MsiClawButton
    {
        public static bool Supported => false;
    }

    internal static class HandheldButtonService
    {
        public static string DetectedBrand => "";
        public static string Model => "";
        public static string Describe(string id) => id;
        public static bool IsMsiClawButton(string id) => false;
        public static bool IsValidId(string id) => !string.IsNullOrWhiteSpace(id);
        public static bool TryParseHidId(string? id, out ushort vid, out ushort pid, out ushort usagePage, out ushort usage)
        {
            vid = pid = usagePage = usage = 0;
            return false;
        }
        public static (string Path, ushort Firmware) FindClawController() => ("", 0);
    }

    internal sealed class SettingsService
    {
        internal static SettingsService Current { get; } = new();
        internal bool DeviceButtonActive => false;
        internal string GamepadDiagramStyle { get; set; } = "";
        internal Dictionary<string, string>? BackButtonSignals { get; set; }
        internal static void Update(Action<SettingsService> edit) => edit(Current);
    }

    internal static class GameLibrarySummonSettings
    {
        internal static bool GamepadConflict(params GamepadButtons[] combos) => false;
    }
}

namespace GameLocker
{
    internal static class App
    {
        public static MainStub? Main => null;
        internal sealed class MainStub
        {
            public void SyncKeyboardHook() { }
            public void SyncBackButtonListeners() { }
        }
    }
}
