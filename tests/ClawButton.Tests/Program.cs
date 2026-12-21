using GameLocker.Services;
using System.Management;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;

static void Check(bool ok, string description)
{
    if (!ok) throw new Exception(description);
    Console.WriteLine("PASS " + description);
}

static async Task Until(Func<bool> predicate)
{
    var timeout = Environment.TickCount64 + 3000;
    while (!predicate() && Environment.TickCount64 < timeout) await Task.Delay(10);
    if (!predicate()) throw new TimeoutException();
}

const string msi = "Micro-Star International Co., Ltd.";
const string cpu = "Intel(R) Core(TM) Ultra 7 258V";
Check(MsiClawButton.MatchesDevice(msi, "Claw 8 AI+ A2VM", "", cpu), "Claw 8 AI+");
Check(MsiClawButton.MatchesDevice("MSI", "Claw7AI+A2VM", "", cpu), "Claw 7 AI+");
Check(MsiClawButton.MatchesDevice(msi, "", "MS-1T52", cpu), "board identity fallback");
Check(!MsiClawButton.MatchesDevice(msi, "Claw 8 AI+ A2VM", "MS-1T52", "155H"), "other CPUs ignored");
Check(!MsiClawButton.MatchesDevice("ASUSTeK COMPUTER INC.", "ROG Flow", "", cpu), "unrelated PCs ignored");
Check(!MsiClawButton.MatchesDevice(msi, "Prestige", "", cpu), "MSI laptops ignored");
var filter = new MsiClawButton.PressFilter();
Check(!filter.Accept(0x58, 0) && !filter.Accept(0x2a, 1), "quick settings ignored");
Check(filter.Accept(0x00220029, 2) && !filter.Accept(0x29, 82) && filter.Accept(0x29, 500), "low byte and debounce");
var rightFilter = new MsiClawButton.RightPressFilter();
Check(!rightFilter.Accept(0x29, 0) && !rightFilter.Accept(0x2a, 1), "right filter ignores left and other events");
Check(rightFilter.Accept(0x00220058, 2) && !rightFilter.Accept(0x58, 82) && rightFilter.Accept(0x58, 500), "right filter low byte and debounce");
var rightLongFilter = new MsiClawButton.RightLongPressFilter();
Check(!rightLongFilter.Accept(0x29, 0) && !rightLongFilter.Accept(0x58, 1), "right long filter ignores left and short right events");
Check(rightLongFilter.Accept(0x0022002A, 2) && !rightLongFilter.Accept(0x2A, 82) && rightLongFilter.Accept(0x2A, 500), "right long filter low byte and debounce");

var presses = 0;
using var listener = new MsiClawButton(() => Interlocked.Increment(ref presses));
listener.SetEnabled(true);
listener.SetEnabled(true);
await Until(() => listener.Status == MsiClawButton.State.Listening);
var source = ManagementEventWatcher.Last!;
Check(source.Scope.EndsWith(@"root\WMI") && source.Query == "SELECT * FROM MSI_Event" && ManagementEventWatcher.Starts == 1,
    "single subscription to firmware events");
source.Emit(0x58);
source.Emit(0x00220029);
source.Emit(0x29);
Check(presses == 1, "one left button event delivered");
listener.SetEnabled(false);
source.Emit(0x29);
await Until(() => source.Disposed);
Check(presses == 1 && listener.Status == MsiClawButton.State.Off, "disable detaches and ignores late events");
ManagementEventWatcher.Failure = new ManagementException(ManagementStatus.InvalidClass);
listener.SetEnabled(true);
await Until(() => listener.Status == MsiClawButton.State.Missing);
Check(presses == 1, "missing provider handled");
listener.SetEnabled(false);
ManagementEventWatcher.Failure = new UnauthorizedAccessException();
listener.SetEnabled(true);
await Until(() => listener.Status == MsiClawButton.State.Denied);
listener.ReceiveFromHelper(true);
MsiClawButton.NotifyParent(Environment.ProcessId);
await Until(() => presses == 2);
Check(presses == 2, "helper transmits a button press through the named event");
listener.Dispose();
Check(listener.Status == MsiClawButton.State.Off, "shutdown clears helper and listener");

Check(MsiCenterGuard.IsCenterProcess("MSI Center M.exe") && MsiCenterGuard.IsMainTitle("MSI Center M") &&
    MsiCenterGuard.IsCenterProcess("MSI_Center_M.exe") && MsiCenterGuard.IsCenterProcess("MSICenterM.exe"),
    "recognize Center M main processes");
Check(!MsiCenterGuard.IsCenterProcess("MSI_Center_M_Server.exe")
    && !MsiCenterGuard.IsCenterProcess("MCMOSDInfo.exe") && !MsiCenterGuard.IsMainTitle("MSI Quick Settings")
    && !MsiCenterGuard.IsCenterProcess("other.exe"), "ignore background services, quick settings and unrelated windows");
Check(MsiCenterGuard.IsCenterSurface("ApplicationFrameHost.exe", "MSI Center M", false, "MSI Center M.exe")
    && MsiCenterGuard.IsCenterSurface("MSI Center M.exe", "MSI Center M", true)
    && MsiCenterGuard.IsCenterSurface(@"C:\Program Files\MSI\MSI Center M\MSI_Center_M_Server.exe", "MSI Center M", false),
    "hosted and owned Center M surfaces are recognized");
Check(!MsiCenterGuard.IsCenterSurface("ApplicationFrameHost.exe", "MSI Center M", false, "other.exe")
    && !MsiCenterGuard.IsCenterSurface("MSI Center M.exe", "快捷设置", false)
    && !MsiCenterGuard.IsCenterSurface("MSI Center M.exe", "Update", true)
    && !MsiCenterGuard.IsCenterSurface("unrelated.exe", "MSI Center M", false),
    "never suppress by caption alone or minimize quick settings and dialogs");
var minimized = new List<nint>();
const nint center = 100, game = 200, unrelated = 300;
var guard = new MsiCenterGuard(hwnd => hwnd == center, (hwnd, _) => { minimized.Add(hwnd); return true; });
guard.Observe(game, true, 1000);
guard.Observe(center, true, 1500);
Check(minimized.Count == 0, "no interaction without a Claw press");
Check(guard.Begin(center, 1540) == game && guard.TrySuppress(center, 1540),
    "Center M opening first returns the original game");
guard.Observe(center, false, 1545);
guard.Observe(unrelated, true, 1550);
Check(minimized.SequenceEqual([center]), "duplicate events are suppressed once and other windows stay untouched");
guard.Cancel();
guard.Observe(center, true, 1800);
Check(minimized.Count == 1, "switch off cancels the pending window guard");
guard.Begin(center, 4000);
guard.Observe(center, false, 4030);
Check(minimized.Count == 1, "an already open MSI window is preserved");
guard.Observe(game, true, 6700);
guard.Begin(game, 7000);
guard.Observe(center, false, 7210);
Check(minimized.Count == 2, "late OEM window is minimized on show");
guard.Observe(center, true, 9600);
Check(minimized.Count == 2, "later manual opens are unaffected");

var attempts = new List<bool>();
var sweep = new MsiCenterGuard(h => h == center, (_, retry) => { attempts.Add(retry); return true; });
void Scan(Action<nint> visit) { visit(unrelated); visit(center); }
sweep.CheckWindows(game, false, 2000, Scan);
sweep.CheckWindows(game, true, 2100, Scan);
sweep.CheckWindows(game, false, 2160, Scan);
sweep.CheckWindows(game, false, 2220, Scan);
Check(attempts.SequenceEqual([false, true]), "already visible non-foreground OEM window retried after asynchronous minimize");
sweep.Cancel();
sweep.CheckWindows(game, false, 2400, Scan);
sweep.CheckWindows(center, false, 2500, Scan);
sweep.CheckWindows(center, true, 3200, Scan);
Check(attempts.Count == 2, "helper preserves a manually opened foreground Center M");
sweep.CheckWindows(game, true, 6000, _ => { });
sweep.CheckWindows(game, false, 7600, Scan);
sweep.CheckWindows(game, false, 8200, Scan);
Check(attempts.Count == 3, "delayed OEM window caught without WinEvent and later opens unaffected");

var changes = new List<string>();
var server = new FakeComponent("task", changes, true);
var foundation = new FakeComponent("service", changes, false);
var control = new MsiCenterTakeover(server, foundation);
try { control.Acquire(() => false); throw new Exception("did not abort"); }
catch (OperationCanceledException) { }
Check(changes.Count == 0 && control.Restore(), "no changes before WMI listener is ready");
control.Acquire(() => true);
Check(changes.SequenceEqual(["stop task"]), "only running components stopped");
server.Running = true;
control.Acquire(() => true);
Check(changes.SequenceEqual(["stop task", "stop task"]), "OEM restart blocked while active");
Check(control.Restore() && server.Running && !foundation.Running, "preserve original inactive service");
Check(control.Restore() && changes.Count == 3, "shutdown is idempotent");
changes.Clear();
foundation.Running = true;
foundation.FailStop = true;
try { control.Acquire(() => true); throw new Exception("did not fail"); }
catch (IOException) { }
Check(control.Restore() && changes.SequenceEqual(["stop task", "stop service", "start service", "start task"]),
    "partial takeover rolls back in reverse order even after stop timeout");
changes.Clear();
foundation.FailStop = false;
server.FailStart = true;
control.Acquire(() => true);
Check(!control.Restore() && foundation.Running && !server.Running, "report partial restore failure");
server.FailStart = false;
Check(control.Restore() && server.Running && changes.Count(s => s == "start service") == 1, "retry only outstanding restores");
changes.Clear();
try { control.Acquire(() => changes.Count == 0); throw new Exception("did not cancel"); }
catch (OperationCanceledException) { }
Check(control.Restore() && changes.SequenceEqual(["stop task", "start task"]), "listener loss during takeover restores original state");

var mainPackage = new FakeMsiPackage { Active = true };
var widget = new FakeMsiPackage();
var strict = new MsiCenterTakeover([server, foundation], [new MsiPackageBlock(mainPackage), new MsiPackageBlock(widget)]);
strict.Acquire(() => true);
Check(mainPackage.Blocked && widget.Blocked && !mainPackage.Active,
    "block both running and idle packages before a button press");
mainPackage.Active = true;
strict.Acquire(() => true);
Check(!mainPackage.Active && mainPackage.Entered == 1 && mainPackage.Closed == 1 && widget.Entered == 1,
    "a reactivated listener is stopped without nesting the activation block");
widget.FailLeave = true;
Check(!strict.Restore() && !mainPackage.Blocked && widget.Blocked && server.Running && foundation.Running,
    "one package restore failure cannot prevent other restores");
widget.FailLeave = false;
Check(strict.Restore() && !widget.Blocked && mainPackage.Released == 1,
    "retry only unreleased packages");
widget.FailEnter = true;
try { strict.Acquire(() => true); throw new Exception("activation block failure ignored"); }
catch (IOException) { }
Check(strict.Restore() && !mainPackage.Blocked && server.Running && foundation.Running && widget.Released == 1,
    "partial activation blocks are paired even if the second package fails");
widget.FailEnter = false;

using var parent = Process.GetCurrentProcess();
using var shared = MemoryMappedFile.CreateNew(null, MsiClawSession.Size);
using var view = shared.CreateViewAccessor();
MsiCenterComponents.Simulation = strict;
changes.Clear();
view.Write(MsiClawSession.Command, -1);
Check(MsiClawSession.Run(parent, view) == MsiClawButton.State.Off && changes.Count == 0,
    "cancelled request during UAC never takes over");
view.Write(MsiClawSession.Command, 1);
Check(MsiClawSession.Run(parent, view) == MsiClawButton.State.Denied && changes.Count == 0,
    "WMI failure leaves all original components running");
ManagementEventWatcher.Failure = null;
widget.FailEnter = true;
Check(MsiClawSession.Run(parent, view) == MsiClawButton.State.Failed
    && !mainPackage.Blocked && !widget.Blocked && server.Running && foundation.Running
    && view.ReadInt32(MsiClawSession.Status) != (int)MsiClawButton.State.Listening,
    "a failed OEM block never reports ready and rolls back");
widget.FailEnter = false;
var activeAtDelivery = true;
var rightPresses = 0;
var rightLongPresses = 0;
using var receiver = new MsiClawButton(() =>
{
    activeAtDelivery = mainPackage.Active || server.Running;
    Interlocked.Increment(ref presses);
}, () => Interlocked.Increment(ref rightPresses),
   () => Interlocked.Increment(ref rightLongPresses));
receiver.ReceiveFromHelper(true);
var run = Task.Run(() => MsiClawSession.Run(parent, view));
bool Ready() => view.ReadInt32(MsiClawSession.Status) == (int)MsiClawButton.State.Listening;
await Until(Ready);
Check(!server.Running && !foundation.Running && mainPackage.Blocked && widget.Blocked,
    "ready only after the OEM tasks stop and activation blocks are held");
Check(view.ReadInt32(MsiClawSession.PackageCount) == 2, "helper reports the number of protected MSI packages");
var last = ManagementEventWatcher.Last!;
last.Emit(0x58);
await Until(() => rightPresses == 1);
await Task.Delay(150);
Check(view.ReadInt32(MsiClawSession.Suppressions) == 0 && rightPresses == 1, "right button forwards to parent without starting Center M sweep");
last.Emit(0x2A);
await Until(() => rightLongPresses == 1);
Check(rightLongPresses == 1, "full takeover forwards right long press (0x2A) to preserve task view");
mainPackage.Active = true;
server.Running = true;
last.Emit(0x29);
await Until(() => view.ReadInt32(MsiClawSession.Suppressions) > 0);
Check(KeyboardHookService.Suppressed, "confirmed left press wakes elevated sweep even without UI callbacks");
await Until(() => presses == 3);
Check(presses == 3, "session forwards only the Claw button");
Check(!activeAtDelivery, "a restarted listener is stopped before the card receives a left press");
view.Write(MsiClawSession.TakeoverMode, MsiClawSession.TakeoverListenOnly);
await Until(() => server.Running && foundation.Running && !mainPackage.Blocked && !widget.Blocked);
Check(Ready() && view.ReadInt32(MsiClawSession.PackageCount) == 0,
    "switching to ListenOnly restores OEM components while staying Listening");
await Task.Delay(320); // 等待上次 0x58 的 300ms 去抖窗口过期
last.Emit(0x58);
await Until(() => rightPresses == 2);
last.Emit(0x29);
last.Emit(0x2A);
await Task.Delay(150);
Check(presses == 3 && rightLongPresses == 1,
    "ListenOnly forwards right short press but leaves left (0x29) and right long (0x2A) to native OEM");
view.Write(MsiClawSession.TakeoverMode, MsiClawSession.TakeoverFull);
await Until(() => !server.Running && !foundation.Running && mainPackage.Blocked && widget.Blocked);
view.Write(MsiClawSession.Resume, 1);
await Until(() => ManagementEventWatcher.Last != last && Ready());
Check(!server.Running && !foundation.Running, "reconnect after resume");
ManagementEventWatcher.Last!.Dispose();
await Until(() => view.ReadInt32(MsiClawSession.Status) == (int)MsiClawButton.State.Interrupted);
Check(server.Running && foundation.Running && !mainPackage.Blocked && !widget.Blocked,
    "WMI interruption automatically restores OEM components and package activation");
view.Write(MsiClawSession.Command, -1);
Check(await run.WaitAsync(TimeSpan.FromSeconds(3)) == MsiClawButton.State.Off, "orderly helper shutdown");
view.Write(MsiClawSession.Command, 1);
run = Task.Run(() => MsiClawSession.Run(parent, view));
await Until(Ready);
view.Write(MsiClawSession.Command, -1);
Check(await run.WaitAsync(TimeSpan.FromSeconds(3)) == MsiClawButton.State.Off && server.Running && foundation.Running
    && !mainPackage.Blocked && !widget.Blocked, "turning off active takeover restores OEM components");

// 掌机多品牌识别与 HID 专用按键解析（微星 / ROG / GPD / 一号本 / 拯救者 / AYANEO）
Check(HandheldButtonService.DetectBrandFromStrings("ASUSTeK COMPUTER INC.", "ROG Ally RC71L", "RC71L") == "ROG", "detect ROG Ally");
Check(HandheldButtonService.DetectBrandFromStrings("Micro-Star International Co., Ltd.", "Claw A1M", "MS-1T41") == "MSI Claw", "detect MSI Claw A1M");
Check(HandheldButtonService.DetectBrandFromStrings("GPD", "G1618-04", "G1618-04") == "GPD", "detect GPD Win");
Check(HandheldButtonService.DetectBrandFromStrings("ONE-NETBOOK", "ONEXPLAYER X1", "X1") == "一号本", "detect OneXPlayer");
Check(HandheldButtonService.DetectBrandFromStrings("LENOVO", "83E1 Legion Go", "LNVNB161216") == "拯救者", "detect Legion Go");
Check(HandheldButtonService.DetectBrandFromStrings("AYANEO", "AYANEO 2S", "AYANEO") == "AYANEO", "detect AYANEO");

var rogCc = HandheldButtonService.ParseHidReport(0x0B05, 0x1ABE, 0xFF31, [0x5A, 0xA6, 0x00], null);
Check(rogCc == "hid:0B05:1ABE:FF31:00A6" && HandheldButtonService.Describe(rogCc) == "ROG 控制中心键", "parse ROG Command Center HID");
var rogAc = HandheldButtonService.ParseHidReport(0x0B05, 0x1ABE, 0xFF31, [0x5A, 0x38, 0x00], null);
Check(rogAc == "hid:0B05:1ABE:FF31:0038" && HandheldButtonService.Describe(rogAc) == "ROG 奥创键", "parse ROG Armoury Crate HID");
Check(HandheldButtonService.ParseHidReport(0x0B05, 0x1ABE, 0x000C, [0x01, 0xE9, 0x00], null) is null, "ignore volume up consumer HID");
var oxpMenu = HandheldButtonService.ParseHidReport(0x1A86, 0x1234, 0x000C, [0x01, 0x40, 0x00], null);
Check(oxpMenu == "hid:1A86:1234:000C:0040" && HandheldButtonService.Describe(oxpMenu).Contains("菜单键"), "parse OneXPlayer consumer menu button");
var gpdVendor = HandheldButtonService.ParseHidReport(0x2F24, 0x0135, 0xFFA0, [0x02, 0x00, 0x1A, 0x00], [0x02, 0x00, 0x00, 0x00]);
Check(gpdVendor is not null && HandheldButtonService.IsValidId(gpdVendor), "parse GPD/OneXPlayer vendor HID button press");
Check(HandheldButtonService.ParseHidReport(0x2F24, 0x0135, 0xFFA0, [0x02, 0x00, 0x00, 0x00], [0x02, 0x00, 0x1A, 0x00]) is null, "ignore vendor HID key release");
Check(HandheldButtonService.ParseHidReport(0x2F24, 0x0135, 0xFFA0, [0x02, 0x00, 0x1A, 0x00], null) is null, "ignore vendor HID first baseline packet without prior idle frame");
Check(HandheldButtonService.ParseHidReport(0x2F24, 0x0135, 0xFFA0, [0x02, 0x00, 0x1B, 0x00], [0x02, 0x00, 0x1A, 0x00]) is null, "ignore vendor HID continuous telemetry drift without 0->nonzero rising edge");
Check(HandheldButtonService.ParseHidReport(0x0DB0, 0x1234, 0xFFA0, [0x01, 0x05, 0x00], [0x01, 0x00, 0x00], isMsiClawHardware: true) is null
    && HandheldButtonService.ParseHidReport(0x1462, 0x5678, 0xFF01, [0x01, 0x02, 0x00], [0x01, 0x00, 0x00], isMsiClawHardware: true) is null
    && HandheldButtonService.IsMsiVendorHidId("hid:0DB0:1234:FFA0:1105")
    && !HandheldButtonService.IsMsiVendorHidId(HandheldButtonService.MsiClawLeftId),
    "block MSI vendor HID telemetry packets on MSI Claw hardware");
Check(HandheldButtonService.Describe(HandheldButtonService.MsiClawLeftId) == "MSI Claw 左键"
    && HandheldButtonService.Describe(HandheldButtonService.MsiClawRightId) == "MSI Claw 右键", "describe MSI Claw left and right buttons");

// 多品牌原厂覆盖层屏蔽器（ROG / 一号本 / 拯救者 / AYANEO / GPD / GameBar）
Check(HandheldOemGuard.IsOemSurface(@"C:\Program Files\ASUS\ArmouryCrateSE.exe", "Armoury Crate SE"), "recognize ROG Armoury Crate SE");
Check(HandheldOemGuard.IsOemSurface(@"C:\Program Files\OneXConsole\OneXConsole.exe", "OneXConsole"), "recognize OneXPlayer OneXConsole");
Check(HandheldOemGuard.IsOemSurface(@"C:\Program Files\Lenovo\LegionSpace.exe", "Legion Space"), "recognize Lenovo Legion Space");
Check(HandheldOemGuard.IsOemSurface(@"C:\Program Files\AYASpace\AYASpace2.exe", "AYASpace"), "recognize AYANEO AYASpace");
Check(HandheldOemGuard.IsOemSurface(@"C:\Program Files\GPD\MotionAssistant.exe", "MotionAssistant"), "recognize GPD MotionAssistant");
Check(!HandheldOemGuard.IsOemSurface(@"D:\Games\Wuthering Waves\Client-Win64-Shipping.exe", "Wuthering Waves"), "never treat games as OEM panels");
Check(!HandheldOemGuard.IsOemSurface(@"C:\Windows\System32\GameBar.exe", "Game Bar", includeGameBar: false)
    && HandheldOemGuard.IsOemSurface(@"C:\Windows\System32\GameBar.exe", "Game Bar", includeGameBar: true),
    "Game Bar is only suppressed when Win+G is bound");
var oemSuppressed = 0;
var oemGuard = new HandheldOemGuard(
    (hwnd, _, _) => hwnd is 501 or 502,
    (hwnd, _) => { oemSuppressed++; return true; });
oemGuard.Observe(501, foreground: true, now: 1000);
oemGuard.Begin(501, now: 2000); // 501 已打开 >500ms，不能误收起
oemGuard.Observe(501, foreground: true, now: 2050);
Check(oemSuppressed == 0, "OEM guard preserves already-open OEM panel");
oemGuard.Observe(502, foreground: true, now: 2100); // 按键后新弹出的原厂面板立即收起
Check(oemSuppressed == 1, "OEM guard suppresses newly popped OEM overlay after button press");

// MSI Claw 右键与 Xbox Game Bar 屏蔽（多窗口抑制 + 可逆 HKCU 偏好恢复）
Check(HandheldButtonService.IsMsiClawRight(HandheldButtonService.MsiClawRightId)
    && !HandheldButtonService.IsMsiClawRight(HandheldButtonService.MsiClawLeftId),
    "identify MSI Claw right button");
Check(HandheldOemGuard.IsOemSurface(@"C:\Windows\System32\ApplicationFrameHost.exe", "Xbox Game Bar", includeGameBar: true)
    && HandheldOemGuard.IsOemSurface(@"C:\Windows\System32\ApplicationFrameHost.exe", "游戏栏", includeGameBar: true)
    && HandheldOemGuard.IsOemSurface(@"C:\Program Files\WindowsApps\XboxGameBar.exe", "", includeGameBar: true)
    && HandheldOemGuard.IsOemSurface(@"C:\Program Files\MSI\MSI Center M\MSI_Center_M_Server.exe", "Quick Settings", includeGameBar: true)
    && HandheldOemGuard.IsOemSurface(@"C:\Program Files\MSI\MSI Center M\MSI_Center_M_Server.exe", "快捷设置", includeGameBar: true)
    && !HandheldOemGuard.IsOemSurface(@"C:\Program Files\MSI\MSI Center M\MSI_Center_M_Server.exe", "Quick Settings", includeGameBar: false)
    && !HandheldOemGuard.IsOemSurface(@"C:\Windows\System32\ApplicationFrameHost.exe", "Xbox Game Bar", includeGameBar: false),
    "recognize Game Bar and MSI Quick Settings surfaces only when Game Bar suppression is enabled");

var multiGbHits = new List<(nint hwnd, bool retry)>();
var gbGuard = new HandheldOemGuard(
    (hwnd, includeGb, _) => includeGb && hwnd is 701 or 702 or 703,
    (hwnd, retry) => { multiGbHits.Add((hwnd, retry)); return true; });
gbGuard.Begin(game, now: 1000, includeGameBar: true);
gbGuard.Sweep(1050, visit => { visit(701); visit(702); visit(703); });
gbGuard.Sweep(1200, visit => { visit(701); visit(702); });
Check(multiGbHits.Count == 5 && multiGbHits[0] == (701, false) && multiGbHits[3] == (701, true),
    "Game Bar multi-window sweep tracks initial hide and retries per window");

var fakeReg = new FakeGameBarRegistryStore();
fakeReg.WriteDword(GameBarSuppression.GameDvrSubKey, GameBarSuppression.AppCaptureValue, 1);
fakeReg.WriteDword(GameBarSuppression.GameBarSubKey, GameBarSuppression.UseNexusValue, 1);
fakeReg.WriteDword(GameBarSuppression.GameConfigSubKey, GameBarSuppression.GameDvrEnabledValue, 1);
GameBarSuppression.SetEnabled(true, fakeReg);
Check(fakeReg.ReadDword(GameBarSuppression.GameDvrSubKey, GameBarSuppression.AppCaptureValue) == 0
    && fakeReg.ReadDword(GameBarSuppression.GameBarSubKey, GameBarSuppression.UseNexusValue) == 1
    && fakeReg.ReadDword(GameBarSuppression.GameBarSubKey, GameBarSuppression.ShowStartupPanelValue) == 0
    && fakeReg.ReadDword(GameBarSuppression.GameConfigSubKey, GameBarSuppression.GameDvrEnabledValue) == 0,
    "GameBarSuppression disables capture/startup keys while keeping UseNexusForGameBarEnabled intact");
// 模拟旧版遗留快照（曾把 UseNexusForGameBarEnabled 写为 0）：再次启用时自动还原
fakeReg.WriteDword(GameBarSuppression.GameBarSubKey, GameBarSuppression.UseNexusValue, 0);
GameBarSuppression.SetEnabled(true, fakeReg);
Check(fakeReg.ReadDword(GameBarSuppression.GameBarSubKey, GameBarSuppression.UseNexusValue) == 1,
    "GameBarSuppression heals legacy UseNexusForGameBarEnabled=0 on upgrade");
GameBarSuppression.SetEnabled(false, fakeReg);
Check(fakeReg.ReadDword(GameBarSuppression.GameDvrSubKey, GameBarSuppression.AppCaptureValue) == 1
    && fakeReg.ReadDword(GameBarSuppression.GameBarSubKey, GameBarSuppression.UseNexusValue) == 1
    && fakeReg.ReadDword(GameBarSuppression.GameBarSubKey, GameBarSuppression.ShowStartupPanelValue) is null
    && fakeReg.ReadDword(GameBarSuppression.GameConfigSubKey, GameBarSuppression.GameDvrEnabledValue) == 1
    && fakeReg.ReadSnapshot() is null,
    "GameBarSuppression restores exact original values and deletes originally absent values on unbind/exit");

// 各掌机品牌图示与背键配置校验
Check(GamepadBrandProfiles.FromDetectedBrand("ROG") == GamepadDiagramBrand.Rog, "map ROG detected brand to Rog diagram");
Check(GamepadBrandProfiles.FromDetectedBrand("MSI Claw") == GamepadDiagramBrand.MsiClaw, "map MSI Claw detected brand to MsiClaw diagram");
Check(GamepadBrandProfiles.FromDetectedBrand("GPD") == GamepadDiagramBrand.Gpd, "map GPD detected brand to Gpd diagram");
Check(GamepadBrandProfiles.FromDetectedBrand("一号本") == GamepadDiagramBrand.OneXPlayer, "map OneXPlayer detected brand to OneXPlayer diagram");
Check(GamepadBrandProfiles.FromDetectedBrand("拯救者") == GamepadDiagramBrand.LegionGo, "map Legion Go detected brand to LegionGo diagram");
Check(GamepadBrandProfiles.FromDetectedBrand("AYANEO") == GamepadDiagramBrand.Ayaneo, "map AYANEO detected brand to Ayaneo diagram");
Check(GamepadBrandProfiles.FromDetectedBrand("") == GamepadDiagramBrand.GenericPc, "fallback to GenericPc on non-handheld PC");
Check(GamepadBrandProfiles.Resolve("rog", "MSI Claw") == GamepadDiagramBrand.Rog, "manual diagram style overrides auto detection");
Check(GamepadBrandProfiles.Resolve("", "MSI Claw") == GamepadDiagramBrand.MsiClaw, "empty diagram style uses auto detection");

foreach (var brand in Enum.GetValues<GamepadDiagramBrand>())
{
    var profile = GamepadBrandProfiles.Get(brand);
    var backZones = profile.Zones.Where(z => z.IsBackButton).ToArray();
    var expectedBackCount = brand == GamepadDiagramBrand.LegionGo ? 4 : 2;
    Check(backZones.Length == expectedBackCount, $"{brand} diagram includes {expectedBackCount} back button zones");
    Check(profile.Zones.Select(z => z.Button).Distinct().Count() == profile.Zones.Length,
        $"{brand} diagram has unique button zones");
    Check(profile.Zones.All(z => z.Width > 0 && z.Height > 0 && z.X >= 0 && z.Y >= 0
        && z.X + z.Width <= profile.CanvasWidth && z.Y + z.Height <= profile.CanvasHeight),
        $"{brand} diagram zones stay inside canvas bounds");
}
Check(GamepadBrandProfiles.BackButtonShortLabel(GamepadDiagramBrand.Rog, GamepadButtons.BackLeft) == "M2"
    && GamepadBrandProfiles.BackButtonShortLabel(GamepadDiagramBrand.Rog, GamepadButtons.BackRight) == "M1"
    && GamepadBrandProfiles.BackButtonShortLabel(GamepadDiagramBrand.MsiClaw, GamepadButtons.BackLeft) == "M2"
    && GamepadBrandProfiles.BackButtonShortLabel(GamepadDiagramBrand.MsiClaw, GamepadButtons.BackRight) == "M1"
    && GamepadBrandProfiles.BackButtonShortLabel(GamepadDiagramBrand.Gpd, GamepadButtons.BackLeft) == "L4"
    && GamepadBrandProfiles.BackButtonShortLabel(GamepadDiagramBrand.LegionGo, GamepadButtons.BackLeft2) == "Y2"
    && GamepadBrandProfiles.BackButtonShortLabel(GamepadDiagramBrand.LegionGo, GamepadButtons.BackRight2) == "M3"
    && GamepadBrandProfiles.BackButtonShortLabel(GamepadDiagramBrand.Ayaneo, GamepadButtons.BackLeft) == "LC",
    "brand-specific back button labels match each handheld");

// 背键物理硬件信号解析与优先级校验
var rogM2Hid = HandheldButtonService.FormatHidId(0x0B05, 0x1ABE, 0xFF31, 0x00A4);
var rogM1Hid = HandheldButtonService.FormatHidId(0x0B05, 0x1ABE, 0xFF31, 0x00A5);
Check(BackButtonInputService.ResolveHidButton(rogM2Hid, null, GamepadButtons.None) == GamepadButtons.None
    && BackButtonInputService.ResolveHidButton(rogM1Hid, null, GamepadButtons.None) == GamepadButtons.None,
    "ROG mode events do not automatically fire paddles");
Check(BackButtonInputService.ResolveHidButton(rogM1Hid, null, GamepadButtons.BackRight, reservedLibraryId: rogM1Hid) == GamepadButtons.None,
    "summon hotkey reservation takes priority over built-in back button mapping");
var customSignals = new Dictionary<string, string>
{
    ["BackLeft"] = "hid:2F24:0135:FF00:0101",
    ["BackRight"] = BackButtonInputService.FormatKeySignal(0x7C, 0) // F13
};
Check(BackButtonInputService.ResolveHidButton("hid:2F24:0135:FF00:0101", customSignals, GamepadButtons.None) == GamepadButtons.BackLeft,
    "calibrated HID signal resolves to configured back button");
var keyTriggers = BackButtonInputService.GetActiveKeyboardTriggers(customSignals);
Check(keyTriggers.Length == 1 && keyTriggers[0].Button == GamepadButtons.BackRight && keyTriggers[0].Vk == 0x7C && keyTriggers[0].Mods == 0,
    "calibrated keyboard back button signal parses into active keyboard trigger");
Check(BackButtonInputService.GetRequiredHidIds(customSignals).SequenceEqual(["hid:2F24:0135:FF00:0101"]),
    "required HID listener list extracts only HID back button signals");

BackReportTests.Run(Check);

internal sealed class FakeGameBarRegistryStore : GameBarSuppression.IRegistryStore
{
    private readonly Dictionary<string, int> _values = new(StringComparer.OrdinalIgnoreCase);
    private string? _snapshot;

    private static string Key(string subKey, string name) => $"{subKey}|{name}";
    public int? ReadDword(string subKey, string valueName) =>
        _values.TryGetValue(Key(subKey, valueName), out var v) ? v : null;
    public void WriteDword(string subKey, string valueName, int value) =>
        _values[Key(subKey, valueName)] = value;
    public void DeleteValue(string subKey, string valueName) =>
        _values.Remove(Key(subKey, valueName));
    public string? ReadSnapshot() => _snapshot;
    public void WriteSnapshot(string json) => _snapshot = json;
    public void DeleteSnapshot() => _snapshot = null;
}

internal sealed class FakeMsiPackage : IMsiPackageControl
{
    public bool Active { get; set; }
    public bool Blocked, FailEnter, FailLeave;
    public int Entered, Released, Closed;
    public void Enter()
    {
        if (FailEnter) throw new IOException("block failed");
        Entered++;
        Blocked = true;
        Active = false;
    }
    public void Leave()
    {
        if (FailLeave) throw new IOException("release failed");
        Released++;
        Blocked = false;
    }
    public void Close() { Closed++; Active = false; }
}

internal sealed class FakeComponent(string name, List<string> changes, bool active) : ICenterComponent
{
    public bool Running { get; set; } = active;
    internal bool FailStart, FailStop;
    public void Stop()
    {
        changes.Add("stop " + name);
        Running = false;
        if (FailStop) throw new IOException();
    }
    public void Start()
    {
        changes.Add("start " + name);
        if (FailStart) throw new IOException();
        Running = true;
    }
}

namespace GameLocker
{
    internal static class App
    {
        internal static MainStub? Main => null;
        internal sealed class MainStub { internal void SyncBackButtonListeners() { } }
    }
}

namespace GameLocker.Services
{
    internal static class GameLibrarySummonSettings
    {
        internal static bool GamepadConflict(params GamepadButtons[] combos) => false;
    }

    internal sealed class SettingsService
    {
        internal static SettingsService Current { get; } = new();
        internal string GamepadDiagramStyle { get; set; } = "";
        internal Dictionary<string, string>? BackButtonSignals { get; set; }
        internal static void Update(Action<SettingsService> edit) => edit(Current);
    }

    internal static class KeySendService
    {
        internal const int ModCtrl = 1, ModWin = 8;
        internal static int ModFlag(int vk) => 0;
        internal static string Describe(int vk, int mods) => $"VK 0x{vk:X2}";
    }

    internal static class KeyboardHookService
    {
        internal static volatile bool Suppressed;
        internal static MsiCenterGuard CreateCenterGuard() =>
            new(hwnd => hwnd == 100, (_, _) => Suppressed = true);
        internal static void CheckCenterWindows(MsiCenterGuard guard, bool pressed, long now) =>
            guard.CheckWindows(200, pressed, now, visit => visit(100));
    }

    internal static class MsiCenterComponents
    {
        internal static MsiCenterTakeover Simulation = null!;
        internal static MsiCenterTakeover Open() => Simulation;
    }
    internal static class DebugLog { public static void Write(string message) { } }
}

// 用测试事件代替微星硬件，按键识别、订阅生命周期和跨进程信号均使用正式实现。
namespace System.Management
{
    internal enum ManagementStatus { AccessDenied, InvalidClass, InvalidNamespace, InvalidQuery }
    internal sealed class ManagementException(ManagementStatus status) : Exception
    {
        public ManagementStatus ErrorCode => status;
    }
    internal sealed record Sample(Dictionary<string, object> NewEvent);
    internal sealed class ManagementEventWatcher(string scope, string query) : IDisposable
    {
        internal static ManagementEventWatcher? Last;
        internal static Exception? Failure;
        internal static int Starts;
        internal string Scope => scope;
        internal string Query => query;
        internal volatile bool Disposed;
        internal event Action<object, Sample>? EventArrived;
        internal event EventHandler? Stopped;
        internal void Start()
        {
            if (Failure is not null) throw Failure;
            Last = this;
            Interlocked.Increment(ref Starts);
        }
        internal void Emit(uint code) => EventArrived?.Invoke(this, new(new() { ["MSIEvt"] = code }));
        public void Dispose()
        {
            Stopped?.Invoke(this, EventArgs.Empty);
            Disposed = true;
        }
    }
}
