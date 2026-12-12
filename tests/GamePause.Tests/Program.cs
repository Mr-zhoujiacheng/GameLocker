using GameLocker.Services;
using System.Diagnostics;
using System.Runtime.InteropServices;

[DllImport("user32.dll", CharSet = CharSet.Unicode)]
static extern nint CreateWindowEx(int exStyle, string windowClass, string title, int style, int x, int y,
    int width, int height, nint parent, nint menu, nint instance, nint param);

if (!OperatingSystem.IsWindows()) return;
if (args is ["--child"])
{
    Console.WriteLine(CreateWindowEx(0, "STATIC", "", 0, 0, 0, 0, 0, -3, 0, 0, 0));
    while (Console.ReadLine() is not null) Console.WriteLine("pong");
    return;
}

static void Check(bool condition, string description)
{
    if (!condition) throw new Exception(description);
    Console.WriteLine("PASS " + description);
}

var id = Guid.NewGuid();
Check(AutomaticGamePause.TryStart(id, Environment.ProcessId, Process.GetCurrentProcess().StartTime.ToFileTime()) is null,
    "never suspend self");
using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--child")
{
    UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
})!;
try
{
    var window = nint.Parse((await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)))!);
    Check(window != 0, "message-only window ready");
    child.StandardInput.WriteLine("ping");
    Check(await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)) == "pong", "child ready");
    var created = child.StartTime.ToFileTime();
    Check(AutomaticGamePause.TryStart(id, child.Id, created + 1) is null, "reject reused PID");
    var pause = AutomaticGamePause.TryStart(id, child.Id, created);
    Check(pause is { IsAlive: true }, "pause test child");
    child.StandardInput.WriteLine("ping");
    var response = child.StandardOutput.ReadLineAsync();
    await Task.Delay(200);
    Check(!response.IsCompleted, "child does not process input while paused");
    Check(pause!.TryResume() && pause.TryResume(), "idempotent resume");
    Check(await response.WaitAsync(TimeSpan.FromSeconds(3)) == "pong", "child responsive after resume");

    var panel = new GameLocker.MainWindow();
    GameLibrarySessions.Target = new(id, window, child.Id, created);
    panel.Open();
    panel.Focus(true);
    Check(panel.Routing && ForegroundWatcherService.AutomaticPause is null, "default off keeps controller focus");
    panel.Focus(false);
    SettingsService.Current.PauseGameOnSummon = true;
    GameLibrarySessions.Target = null;
    panel.Open();
    panel.Focus(true);
    Check(panel.Routing && ForegroundWatcherService.AutomaticPause is null, "no pause for non-game windows");
    panel.Focus(false);
    GameLibrarySessions.Target = new(null, window, child.Id, created);
    panel.Open();
    panel.Focus(true);
    Check(panel.Routing && ForegroundWatcherService.AutomaticPause is { GameId: null }, "global pause includes unlisted games");
    SettingsService.Current.PauseGameOnSummon = false;
    panel.Focus(true);
    Check(panel.Routing && ForegroundWatcherService.AutomaticPause is null, "disabling resumes without losing focus");
    panel.Focus(false);
    SettingsService.Current.PauseGameOnSummon = true;
    panel.Open();
    SettingsService.Current.PauseGameOnSummon = false;
    panel.Focus(true);
    Check(panel.Routing && ForegroundWatcherService.AutomaticPause is null, "recheck global setting on delayed focus");
    panel.Focus(false);
    SettingsService.Current.PauseGameOnSummon = true;
    GameLibrarySessions.Target = new(id, window, child.Id, created);
    panel.NavigationFails = true;
    panel.Open(library: true);
    Check(!panel.WaitingForFocus && ForegroundWatcherService.AutomaticPause is null, "failed card navigation never arms pause");
    panel.NavigationFails = false;
    panel.ActivateDuringNavigation = true;
    var beforeCard = DateTime.UtcNow.ToFileTimeUtc();
    GameFrameHistory.Shared.Observe(id, child.Id, beforeCard - TimeSpan.TicksPerSecond);
    GameFrameHistory.Shared.Record(child.Id, beforeCard, 100000);
    panel.Open(library: true);
    var cardPause = ForegroundWatcherService.AutomaticPause;
    Check(cardPause is { FromDetail: false } && panel.Overlay == cardPause && cardPause.Window == window,
        "automatic card pause displays the overlay for the original window");
    Check(panel.Routing && panel.CardSource == window && cardPause?.Pid == child.Id,
        "card navigation taking focus keeps the original game for both the card and pause");
    child.StandardInput.WriteLine("ping");
    var cardResponse = child.StandardOutput.ReadLineAsync();
    await Task.Delay(200);
    Check(!cardResponse.IsCompleted, "game input is suspended while the card is open");
    var duringCard = DateTime.UtcNow.ToFileTimeUtc();
    GameFrameHistory.Shared.Record(child.Id, duringCard, 100000);
    Check(GameFrameHistory.Shared.Read(id, duringCard)?.Seconds == 0.01,
        "automatic card pause closes the active statistics interval immediately");
    panel.Open();
    panel.Open(library: true);
    Check(ReferenceEquals(cardPause, ForegroundWatcherService.AutomaticPause), "card and launcher share one pause");
    panel.Hide();
    Check(await cardResponse.WaitAsync(TimeSpan.FromSeconds(3)) == "pong", "card dismissal resumes the game");
    Check(panel.Overlay is null, "card dismissal removes the overlay");
    panel.Focus(false);
    panel.ActivateDuringNavigation = false;
    panel.Open(library: true);
    Check(!panel.Routing && panel.WaitingForFocus && ForegroundWatcherService.AutomaticPause is null, "card waits for foreground");
    panel.Focus(true);
    Check(panel.Routing && ForegroundWatcherService.AutomaticPause?.Pid == child.Id, "pause after delayed card activation");
    panel.Focus(false);
    Check(!panel.Routing && ForegroundWatcherService.AutomaticPause is null, "card focus loss restores the game");
    panel.Open();
    Check(!panel.Routing && panel.WaitingForFocus && ForegroundWatcherService.AutomaticPause is null, "wait for foreground");
    panel.Focus(true);
    Check(panel.Routing && ForegroundWatcherService.AutomaticPause?.Pid == child.Id, "pause on focus");
    panel.Gamepad.Current = GamepadButtons.B;
    panel.Hide();
    Check(!panel.Routing && ForegroundWatcherService.AutomaticPause is not null, "hold until B released");
    panel.Open();
    panel.Gamepad.Current = GamepadButtons.None;
    await Task.Delay(100);
    Check(ForegroundWatcherService.AutomaticPause is not null, "reopen cancels pending resume");
    panel.Focus(false);
    Check(!panel.Routing && !panel.WaitingForFocus && ForegroundWatcherService.AutomaticPause is null, "resume on focus loss");
    panel.Open();
    panel.Focus(true);
    panel.Gamepad.Current = GamepadButtons.B;
    panel.Hide();
    panel.Focus(false);
    panel.Gamepad.Current = GamepadButtons.None;
    await Task.Delay(150);
    Check(ForegroundWatcherService.AutomaticPause is null, "resume on release");
    panel.Open();
    panel.Focus(true);
    panel.Gamepad.Current = GamepadButtons.B;
    panel.Hide();
    await Task.Delay(1100);
    Check(ForegroundWatcherService.AutomaticPause is null, "stuck input cannot hold pause indefinitely");
    panel.Gamepad.Current = GamepadButtons.None;
    SettingsService.Current.PauseGameOnSummon = false;
    panel.Open(library: true);
    panel.Focus(true);
    var selected = new LaunchService.PauseTarget(id, window, child.Id, created);
    Check(!panel.PauseFromDetail(selected with { GameId = null }), "manual pause requires a selected game");
    panel.OverlayFails = true;
    Check(!panel.PauseFromDetail(selected) && ForegroundWatcherService.AutomaticPause is null, "overlay failure unwinds pause");
    panel.OverlayFails = false;
    Check(panel.PauseFromDetail(selected) && !panel.Routing, "manual pause hands control to the overlay with automatic pause disabled");
    var manual = panel.Overlay;
    panel.Focus(false);
    Check(manual is { FromDetail: true } && manual.GameId == id && manual == ForegroundWatcherService.AutomaticPause,
        "manual pause survives card dismissal");
    child.StandardInput.WriteLine("ping");
    var pending = child.StandardOutput.ReadLineAsync();
    SettingsService.Current.PauseGameOnSummon = true;
    panel.Open(library: true);
    panel.Focus(true);
    Check(panel.Overlay == manual && panel.Routing && !panel.PauseFromDetail(selected),
        "reopening card shares manual pause without a second suspend");
    SettingsService.Current.PauseGameOnSummon = false;
    panel.Hide();
    await Task.Delay(150);
    Check(!pending.IsCompleted && panel.Overlay == manual, "card toggle does not release a manual pause");
    panel.ResumePausedGame(cardPause!);
    Check(panel.Overlay == manual, "stale resume cannot release a later pause");
    panel.Gamepad.Current = GamepadButtons.B;
    panel.ResumePausedGame(manual!);
    Check(!pending.IsCompleted && panel.Overlay == manual, "explicit resume waits for controller release");
    panel.Gamepad.Current = GamepadButtons.None;
    await Task.Delay(100);
    Check(panel.ReturnedFocus == window, "explicit resume returns focus to the game");
    Check(panel.Overlay is null && await pending.WaitAsync(TimeSpan.FromSeconds(3)) == "pong",
        "single resume from manual pause clears overlay and restores child");
    SettingsService.Current.PauseGameOnSummon = true;
    panel.Focus(false);
    panel.Open();
    panel.Focus(true);
    Check(panel.Overlay is { FromDetail: false }, "automatic pause can follow manual resume");
    panel.ResumePausedGame(panel.Overlay!);
    Check(panel.Overlay is null && !panel.Routing && SettingsService.Current.PauseGameOnSummon,
        "resume action also dismisses the card without changing the global option");
    panel.Focus(false);
    panel.Open();
    panel.Focus(true);
    ForegroundWatcherService.ResumeFrozenOnExit();
    child.StandardInput.WriteLine("ping");
    Check(await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(3)) == "pong", "resume on exit");
}
finally
{
    child.StandardInput.Close();
    if (!child.WaitForExit(1000)) child.Kill();
}
