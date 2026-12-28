using GameLocker.Services;
using System.Diagnostics;
using System.Runtime.InteropServices;

[DllImport("user32.dll", CharSet = CharSet.Unicode)]
static extern nint CreateWindowEx(int exStyle, string windowClass, string title, int style, int x, int y,
    int width, int height, nint parent, nint menu, nint instance, nint param);

static void Check(bool condition, string description)
{
    if (!condition) throw new Exception(description);
    Console.WriteLine("PASS " + description);
}

// 跨平台验证卡包零阻塞联网探测与预热缓存
{
    var tempRoot = Path.Combine(Path.GetTempPath(), "gl-online-fast-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(tempRoot);
    try
    {
        var offlineExe = Path.Combine(tempRoot, "SoloAdventure.exe");
        var cold = OnlineGameDetector.DetectForCardPackFast(0, offlineExe, "Solo Adventure", null, tempRoot, "Action", out var needsProbe);
        Check(!cold.IsOnline && needsProbe, "cold offline game fast probe requests background warmup without blocking");

        OnlineGameDetector.WarmupForCardPack(0, offlineExe, "Solo Adventure", null, tempRoot, "Action");
        var warm = OnlineGameDetector.DetectForCardPackFast(0, offlineExe, "Solo Adventure", null, tempRoot, "Action", out var warmNeedsProbe);
        Check(!warm.IsOnline && !warmNeedsProbe, "warmed offline game hits fast cache with zero background probe");

        var antiCheatRoot = Path.Combine(tempRoot, "AcGame");
        Directory.CreateDirectory(Path.Combine(antiCheatRoot, "AntiCheatExpert"));
        var acExe = Path.Combine(antiCheatRoot, "AcGame.exe");
        OnlineGameDetector.WarmupForCardPack(0, acExe, "Some Game", null, antiCheatRoot, "Action");
        var acHit = OnlineGameDetector.DetectForCardPackFast(0, acExe, "Some Game", null, antiCheatRoot, "Action", out var acNeedsProbe);
        Check(acHit.IsOnline && !acNeedsProbe, "warmed static anti-cheat marker hits fast cache immediately");

        var staticOnline = OnlineGameDetector.DetectForCardPackFast(0, Path.Combine(tempRoot, "cs2.exe"), "CS2", null, tempRoot, "FPS", out var staticNeedsProbe);
        Check(staticOnline.IsOnline && !staticNeedsProbe, "known online executable short-circuits without disk probe");
    }
    finally
    {
        try { Directory.Delete(tempRoot, recursive: true); } catch { }
    }
}

if (!OperatingSystem.IsWindows()) return;
if (args is ["--child"])
{
    Console.WriteLine(CreateWindowEx(0, "STATIC", "", 0, 0, 0, 0, 0, -3, 0, 0, 0));
    while (Console.ReadLine() is not null) Console.WriteLine("pong");
    return;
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
    var gameTarget = new GameFrameHistory.Target(id, child.Id, created, window);
    var monitor = new GameOverlayLifetime(id, gameTarget, true, () => throw new Exception("unexpected rescan"));
    var deferred = new GameOverlayLifetime(id, null, false, () => false);
    Check(!deferred.ShouldStop(null, 0) && !deferred.ShouldStop(gameTarget with { Game = Guid.NewGuid() }, 6000),
        "overlay opened before launch waits for the selected game");
    Check(!deferred.ShouldStop(gameTarget, 6100) && !deferred.ShouldStop(null, 7000),
        "overlay binds on launch and survives focus loss");
    Check(new GameOverlayLifetime(id, gameTarget with { Started = created + 1 }, true, () => true).ShouldStop(null, 0),
        "PID reuse cannot keep old overlay alive");
    var visible = true;
    var fallback = new GameOverlayLifetime(id, null, false, () => visible);
    Check(!fallback.ShouldStop(null, 0), "background game can bind by library scan");
    visible = false;
    Check(!fallback.ShouldStop(null, 1000) && fallback.ShouldStop(null, 2000), "two missed scans close a background game overlay");
    Check(AutomaticGamePause.TryStart(id, child.Id, created + 1) is null, "reject reused PID");
    var pause = AutomaticGamePause.TryStart(id, child.Id, created);
    Check(pause is { IsAlive: true }, "pause test child");
    Check(!monitor.ShouldStop(null, 0), "a paused game retains its overlay");
    child.StandardInput.WriteLine("ping");
    var response = child.StandardOutput.ReadLineAsync();
    await Task.Delay(200);
    Check(!response.IsCompleted, "child does not process input while paused");
    Check(pause!.TryResume() && pause.TryResume(), "idempotent resume");
    Check(await response.WaitAsync(TimeSpan.FromSeconds(3)) == "pong", "child responsive after resume");

    var panel = new GameLocker.MainWindow();
    GameLibrarySessions.Target = new(id, window, child.Id, created);
    var homeNoGame = new GameLocker.MainWindow.TestXboxHome(42, true, SelectedGameId: null);
    var homeWithGame = new GameLocker.MainWindow.TestXboxHome(42, true, SelectedGameId: id);
    var bigScreen = new GameLocker.MainWindow { XboxHome = homeNoGame, SimulatedForeground = homeNoGame.Hwnd };
    bigScreen.PressCardKey();
    Check(!bigScreen.CardShown && !bigScreen.WaitingForFocus, "Xbox home blocks card shortcut when All Games / no game is selected");
    bigScreen.Open(library: true);
    Check(!bigScreen.InLibrary && bigScreen.CardSource == 0, "edge summon cannot open cards on Xbox home without a selected game");
    bigScreen.Open();
    Check(bigScreen.WaitingForFocus && !bigScreen.InLibrary, "launcher stays available on Xbox home");
    bigScreen.Focus(true);
    bigScreen.XboxHome = homeNoGame with { IsWindowForeground = false };
    bigScreen.PressCardKey();
    Check(bigScreen.CardShown && bigScreen.CardSource == 1, "other launcher pages can still open cards");
    bigScreen.Hide();
    bigScreen.Focus(false);
    bigScreen.XboxHome = homeNoGame;
    Check(!bigScreen.ReopenCurrent(), "returning to Xbox home with no selected game cannot restore a hidden card panel");
    bigScreen.XboxHome = homeWithGame;
    Check(bigScreen.ReopenCurrent() && bigScreen.CardSource == homeWithGame.Hwnd, "Xbox home with a selected game can restore cards for that game");
    bigScreen.Hide();
    bigScreen.Focus(false);
    bigScreen.PressCardKey();
    Check(bigScreen.CardShown && bigScreen.CardSource == homeWithGame.Hwnd, "Xbox home with a selected game opens cards via shortcut");
    bigScreen.XboxHome = homeNoGame;
    bigScreen.PressCardKey();
    Check(!bigScreen.CardShown, "already open card panel can still be dismissed even if Xbox home has no selection");
    bigScreen.XboxHome = homeNoGame with { IsHomePage = false };
    Check(bigScreen.ReopenCurrent(), "another page in the same full-screen window can restore cards");
    var game = new GameLocker.MainWindow { XboxHome = homeNoGame with { IsWindowForeground = false }, SimulatedForeground = 43 };
    game.Open(library: true, preferredSource: homeNoGame.Hwnd);
    Check(!game.InLibrary && !game.HasPreferredSource, "OEM overlay cannot bypass the All Games block or retain its source");
    game.XboxHome = homeWithGame with { IsWindowForeground = false };
    game.Open(library: true, preferredSource: homeWithGame.Hwnd);
    Check(game.CardShown && game.CardSource == homeWithGame.Hwnd, "OEM overlay preserves Xbox home source when a game is selected");
    game.PressCardKey();
    Check(!game.CardShown, "card opened from Xbox home can be dismissed");
    game.XboxHome = homeNoGame with { IsWindowForeground = false };
    game.SimulatedForeground = window;
    game.PressCardKey();
    Check(game.CardShown && game.CardSource == window, "game can summon cards immediately with Xbox home in the background");
    game.PressCardKey();
    Check(!game.CardShown, "game can dismiss its card panel");
    game.XboxHome = homeNoGame with { IsClosed = true };
    game.Open(library: true);
    Check(game.CardShown, "closed Xbox home does not block cards");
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
    Check(GameFrameHistory.Shared.Read(id)?.Seconds == 0.01,
        "automatic card pause closes the active statistics interval immediately");
    panel.Open();
    panel.Open(library: true);
    Check(ReferenceEquals(cardPause, ForegroundWatcherService.AutomaticPause), "card and launcher share one pause");
    panel.Hide();
    await Task.Delay(150);
    Check(!cardResponse.IsCompleted && panel.Overlay == cardPause, "card dismissal leaves the process paused with the resume button");
    panel.ResumePausedGame(cardPause!);
    Check(await cardResponse.WaitAsync(TimeSpan.FromSeconds(3)) == "pong", "overlay button resumes the game");
    Check(panel.Overlay is null, "explicit resume removes the overlay");
    panel.Focus(false);
    panel.Open(library: true);
    var beforeBack = panel.Overlay;
    Check(beforeBack is { FromDetail: false } && panel.CardShown, "card automatically pauses before controller back");
    child.StandardInput.WriteLine("ping");
    var backResponse = child.StandardOutput.ReadLineAsync();
    panel.LibraryInputBlocked = true;
    Check(!panel.TryLibraryBack() && panel.Overlay == beforeBack, "a dialog consumes controller back without resuming");
    panel.LibraryInputBlocked = false;
    panel.Gamepad.Current = GamepadButtons.B;
    Check(panel.TryLibraryBack() && panel.TryLibraryBack(), "controller back and repeated back use the same resume");
    await Task.Delay(100);
    Check(!backResponse.IsCompleted && panel.Overlay == beforeBack, "held B is not passed to the game");
    panel.Gamepad.Current = GamepadButtons.None;
    Check(await backResponse.WaitAsync(TimeSpan.FromSeconds(3)) == "pong", "controller back releases the suspended game");
    await Task.Delay(100);
    Check(!panel.CardShown && !panel.Routing && panel.Overlay is null && panel.ReturnedFocus == window
        && ForegroundWatcherService.AutomaticPause is null, "back clears automatic pause and returns to the original game");
    panel.Focus(false);
    panel.Open(library: true);
    Check(panel.TryLibraryBack() && !panel.CardShown && panel.Overlay is null,
        "a deferred single B resumes immediately when already released");
    panel.Focus(false);
    panel.Open(library: true);
    child.StandardInput.WriteLine("ping");
    var swipeBackResponse = child.StandardOutput.ReadLineAsync();
    Check(panel.SwipeBackCard() && !panel.CardShown && panel.Overlay is null
        && ForegroundWatcherService.AutomaticPause is null && panel.ReturnedFocus == window,
        "swiping the card back resumes automatic pause and returns focus");
    Check(await swipeBackResponse.WaitAsync(TimeSpan.FromSeconds(3)) == "pong",
        "child is responsive after swiping card back");
    panel.Focus(false);
    panel.Open(library: true);
    Check(panel.TryLibraryBack(animate: true) && !panel.CardShown && panel.Overlay is null
        && ForegroundWatcherService.AutomaticPause is null,
        "touch or click card back resumes automatic pause");
    panel.Focus(false);
    panel.ActivateDuringNavigation = false;
    panel.Open(library: true);
    Check(!panel.Routing && panel.WaitingForFocus && ForegroundWatcherService.AutomaticPause is null, "card waits for foreground");
    panel.Focus(true);
    Check(panel.Routing && ForegroundWatcherService.AutomaticPause?.Pid == child.Id, "pause after delayed card activation");
    var beforeClick = panel.Overlay;
    child.StandardInput.WriteLine("ping");
    var afterClick = child.StandardOutput.ReadLineAsync();
    panel.Focus(false);
    panel.Focus(false);
    await Task.Delay(150);
    Check(!panel.Routing && !afterClick.IsCompleted && ForegroundWatcherService.AutomaticPause == beforeClick,
        "background click and subsequent focus polling keep the process paused");
    panel.PressCardKey();
    Check(!panel.CardShown && !panel.WaitingForFocus && panel.Overlay is null
        && await afterClick.WaitAsync(TimeSpan.FromSeconds(3)) == "pong",
        "dedicated key dismisses an unfocused card and releases the automatically paused game");
    panel.PressCardKey();
    panel.Focus(true);
    Check(panel.CardShown && panel.Overlay is { FromDetail: false } && panel.Overlay != beforeClick,
        "reopening after a dedicated key return starts a fresh pause");
    child.StandardInput.WriteLine("ping");
    var afterCombo = child.StandardOutput.ReadLineAsync();
    var resumed = panel.Overlay!;
    panel.LibraryInputBlocked = true;
    panel.PressCardKey();
    Check(panel.CardShown && panel.Overlay == resumed, "open dialog keeps the current card");
    panel.LibraryInputBlocked = false;
    panel.Gamepad.Current = GamepadButtons.B;
    panel.PressCardKey();
    panel.PressCardKey();
    Check(panel.CardShown && panel.Overlay == resumed && !afterCombo.IsCompleted,
        "recorded combo waits for release and cannot restart a pending resume");
    panel.Gamepad.Current = GamepadButtons.None;
    await Task.Delay(150);
    Check(!panel.InLibrary && panel.Overlay is null && !panel.Routing && panel.ReturnedFocus == window,
        "resume fully dismisses the library and returns focus");
    Check(await afterCombo.WaitAsync(TimeSpan.FromSeconds(3)) == "pong", "recorded combo releases the original paused process");
    panel.Focus(false);
    panel.PressCardKey();
    panel.Focus(true);
    Check(panel.CardShown && panel.Overlay is { FromDetail: false }, "fresh summon pauses only once after explicit resume");
    panel.PressCardKey();
    Check(!panel.CardShown && !panel.Routing && panel.Overlay is null && ForegroundWatcherService.AutomaticPause is null,
        "second card key returns directly to the game");
    panel.Focus(false);
    panel.Open();
    Check(!panel.Routing && panel.WaitingForFocus && ForegroundWatcherService.AutomaticPause is null, "wait for foreground");
    panel.Focus(true);
    Check(panel.Routing && ForegroundWatcherService.AutomaticPause?.Pid == child.Id, "pause on focus");
    Check(!panel.TryLibraryBack(), "launcher back is independent of card back");
    panel.Gamepad.Current = GamepadButtons.B;
    panel.Hide();
    var launcherPause = panel.Overlay;
    Check(!panel.Routing && launcherPause is not null, "launcher dismissal keeps pause");
    panel.Open();
    panel.Focus(true);
    panel.Gamepad.Current = GamepadButtons.None;
    await Task.Delay(100);
    Check(ForegroundWatcherService.AutomaticPause == launcherPause, "launcher reopens without releasing the process");
    panel.Focus(false);
    Check(!panel.Routing && !panel.WaitingForFocus && ForegroundWatcherService.AutomaticPause == launcherPause, "launcher focus loss keeps pause");
    panel.Open();
    panel.Focus(true);
    panel.Gamepad.Current = GamepadButtons.B;
    panel.Hide();
    panel.Focus(false);
    panel.Gamepad.Current = GamepadButtons.None;
    await Task.Delay(150);
    Check(ForegroundWatcherService.AutomaticPause == launcherPause, "releasing B cannot resume");
    panel.Open();
    panel.Focus(true);
    panel.Gamepad.Current = GamepadButtons.B;
    panel.Hide();
    await Task.Delay(1100);
    Check(ForegroundWatcherService.AutomaticPause == launcherPause, "controller timeout cannot resume a paused game");
    panel.Gamepad.Current = GamepadButtons.None;
    panel.ResumePausedGame(launcherPause!);
    Check(ForegroundWatcherService.AutomaticPause is null, "explicit resume after launcher dismissal");
    // 主软件明确返回/收回时自动恢复非手动暂停，并把焦点交回原游戏
    panel.Focus(false);
    panel.Open();
    panel.Focus(true);
    Check(!panel.TryLibraryBack() && ForegroundWatcherService.AutomaticPause is { FromDetail: false }, "launcher pause ready for launcher back");
    child.StandardInput.WriteLine("ping");
    var launcherBackResponse = child.StandardOutput.ReadLineAsync();
    Check(panel.TryLauncherBack(animate: true), "launcher back initiates resume");
    Check(await launcherBackResponse.WaitAsync(TimeSpan.FromSeconds(3)) == "pong", "launcher back resumes suspended child");
    await Task.Delay(100);
    Check(panel.Overlay is null && !panel.Routing && panel.ReturnedFocus == window && ForegroundWatcherService.AutomaticPause is null,
        "launcher back clears overlay, hides launcher, and restores game focus");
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
    Check(!panel.TryLibraryBack() && panel.Overlay == manual, "controller back never releases a manual pause");
    SettingsService.Current.PauseGameOnSummon = false;
    panel.PressCardKey();
    await Task.Delay(150);
    Check(!panel.CardShown && !pending.IsCompleted && panel.Overlay == manual, "card toggle does not release a manual pause");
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
    // 联网游戏自动识别：单机游戏暂停，联网游戏不挂起进程、仅聚焦到面板并在退回时还焦点
    Check(OnlineGameDetector.DetectByStaticHints(@"D:\Games\Genshin Impact\YuanShen.exe").IsOnline, "detect Genshin Impact as online game");
    Check(OnlineGameDetector.DetectByStaticHints(@"D:\Games\Wuthering Waves\Wuthering Waves Game\Client\Binaries\Win64\Client-Win64-Shipping.exe").IsOnline,
        "detect Wuthering Waves as online game");
    Check(OnlineGameDetector.DetectByStaticHints(@"C:\Steam\steamapps\common\Counter-Strike Global Offensive\game\bin\win64\cs2.exe").IsOnline,
        "detect CS2 as online game");
    Check(OnlineGameDetector.DetectByStaticHints(@"D:\Games\CustomMMO\Game.exe", "Custom MMO", null, "角色扮演, 大型多人在线").IsOnline,
        "detect MMO genre metadata as online game");
    Check(!OnlineGameDetector.DetectByStaticHints(@"D:\Games\Black Myth Wukong\b1\Binaries\Win64\b1-Win64-Shipping.exe", "黑神话：悟空", null, "动作, 角色扮演").IsOnline,
        "keep Black Myth Wukong as single-player game");
    Check(!OnlineGameDetector.DetectByStaticHints(@"D:\Games\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe", "赛博朋克 2077").IsOnline,
        "keep Cyberpunk 2077 as single-player game");
    Check(OnlineGameDetector.DetectForCardPack(0, @"D:\Games\Unknown\Client.exe", "绝区零", "Zenless Zone Zero").IsOnline,
        "card pack detects online game by Chinese display name or original match name");
    Check(!OnlineGameDetector.DetectForCardPack(0, @"C:\Games\Sandrock\Sandrock.exe", "沙石镇时光", "My Time at Sandrock", null, "冒险 / 角色扮演 / 模拟").IsOnline,
        "card pack keeps single-player games with Save and Trainer visible");
    Check(!OnlineGameDetector.DetectForCardPack(Environment.ProcessId, @"C:\Games\Sandrock\Sandrock.exe", "沙石镇时光", "My Time at Sandrock", null, "冒险 / 角色扮演 / 模拟").IsOnline,
        "card pack keeps running single-player games with Save and Trainer visible regardless of TCP sockets");
    Check(!OnlineGameDetector.DetectForCardPack(Environment.ProcessId, @"D:\Games\SomeUEGame\Game\Binaries\Win64\Game-Win64-Shipping.exe", "某单机动作游戏", null, @"D:\Games\SomeUEGame", "动作 / 冒险").IsOnline,
        "generic UE Game-Win64-Shipping single-player game is not misclassified as online");
    Check(OnlineGameDetector.IsGameServerPort(22101) && !OnlineGameDetector.IsGameServerPort(443) && !OnlineGameDetector.IsGameServerPort(80),
        "distinguish game server ports from HTTP/HTTPS");
    Check(!OnlineGameDetector.IsExternalIpv4(0x0100007Fu) && !OnlineGameDetector.IsExternalIpv4(0x010012C6u) && OnlineGameDetector.IsExternalIpv4(0x08080808u),
        "exclude loopback and TUN fake-IP IPv4 and accept external server IPv4");

    var savedTarget = GameLibrarySessions.Target;
    FloatingToastService.LastInfo = null;
    GameLibrarySessions.Target = savedTarget! with { IsOnline = true, OnlineReason = "已知联网游戏（鸣潮）" };
    panel.Focus(false);
    panel.Open(library: true);
    panel.Focus(true);
    Check(ForegroundWatcherService.AutomaticPause is null && panel.Overlay is null && panel.Routing
        && FloatingToastService.LastInfo?.Contains("联网游戏") == true,
        "online game skips process suspend and focuses panel instead");
    child.StandardInput.WriteLine("ping");
    Check(await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(3)) == "pong",
        "online game stays live and responsive while panel is focused");
    Check(panel.SwipeBackCard() && !panel.CardShown && panel.ReturnedFocus == window,
        "dismissing card pack returns focus to online game");

    // 呼出来源优先句柄与未暂停游戏焦点保护：
    // 1) 原厂覆盖层短暂抢到前台时，通过 preferredSource 锁定原游戏，不回抢游戏焦点；
    // 2) 未暂停游戏自动抢回前台（非用户鼠标点击）时触发焦点保护，且有次数上限，收起后清除。
    panel.SimulatedForeground = 0x9999;
    panel.Focus(false);
    panel.Open(library: true, preferredSource: window);
    Check(panel.CardSource == window && panel.InFocusProtection,
        "preferredSource preserves original game window without handing focus back to it");
    Check(panel.CanReclaimFocus(window, pointerDown: false),
        "post-summon focus protection reclaims focus when unpaused game steals it back");
    Check(!panel.CanReclaimFocus(window, pointerDown: true),
        "post-summon focus protection respects intentional user mouse clicks");
    Check(!panel.CanReclaimFocus(0x8888, pointerDown: false),
        "post-summon focus protection does not steal from unrelated windows");
    for (var i = 0; i < 3; i++) panel.RecordReclaimAttempt();
    Check(!panel.CanReclaimFocus(window, pointerDown: false),
        "post-summon focus reclaim is strictly bounded");
    panel.Hide();
    Check(!panel.InFocusProtection && !panel.CanReclaimFocus(window, pointerDown: false),
        "hiding panel clears post-summon focus protection");
    panel.SimulatedForeground = null;

    // 提权焦点协作通道：无助手在线时零等待返回；有助手在线时严格拒绝非父进程窗口。
    ElevatedFocusAssist.InitializeClient();
    var swNoServer = Stopwatch.StartNew();
    Check(!ElevatedFocusAssist.TryAssistForeground(window, timeoutMs: 80) && swNoServer.ElapsedMilliseconds < 40,
        "focus assist returns immediately when no elevated helper is attached");
    using (var assistServer = ElevatedFocusAssist.StartServer(Environment.ProcessId))
    {
        await Task.Delay(50);
        Check(!ElevatedFocusAssist.TryAssistForeground(window, timeoutMs: 200),
            "focus assist rejects windows not owned by parent process");
        Check(!ElevatedFocusAssist.TryAssistTopmost(window, timeoutMs: 200),
            "topmost assist rejects windows not owned by parent process");
        var ownedWindow = CreateWindowEx(0, "STATIC", "", 0x10000000 /* WS_VISIBLE */, 0, 0, 1, 1, 0, 0, 0, 0);
        Check(ownedWindow != 0 && ElevatedFocusAssist.TryAssistTopmost(ownedWindow, timeoutMs: 200),
            "topmost assist succeeds for visible parent-owned overlay windows");
    }
    ElevatedFocusAssist.ShutdownClient();

    GameLibrarySessions.Target = savedTarget;

    panel.Focus(false);
    panel.Open();
    panel.Focus(true);
    ForegroundWatcherService.ResumeFrozenOnExit();
    child.StandardInput.WriteLine("ping");
    Check(await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(3)) == "pong", "resume on exit");
    child.StandardInput.Close();
    Check(child.WaitForExit(3000) && monitor.ShouldStop(gameTarget, 8000) && deferred.ShouldStop(null, 8000),
        "process exit closes both direct and pre-launch card overlays even if the last foreground target is stale");
}
finally
{
    child.StandardInput.Close();
    if (!child.WaitForExit(1000)) child.Kill();
}
