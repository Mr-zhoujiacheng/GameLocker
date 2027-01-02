using GameLocker.Services;
using System.Diagnostics;
using Source = GameLocker.Services.PresentEtwListener.FrameSource;

static void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    Console.WriteLine("PASS " + message);
}

const int ms = (int)TimeSpan.TicksPerMillisecond;
var game = Guid.NewGuid();
var other = Guid.NewGuid();
var start = DateTime.UtcNow.ToFileTimeUtc();
var history = new GameFrameHistory();
history.Observe(game, 42, start);
Check(history.Read(game) is null, "no invented samples");
var at = start;
for (int i = 0; i < 100; i++)
{
    var delta = (i == 99 ? 110 : 10) * ms;
    history.Record(42, at += delta, delta);
}
var first = history.Read(game)!;
Check(first.Seconds == 1.1 && Math.Abs(first.AverageFps - 100 / 1.1) < 0.00001, "short session uses actual time");
Check(first.MeanMs == 11 && first.MaxMs == 110 && Math.Abs(first.JitterMs - Math.Sqrt(99)) < 0.0001
    && first.LowFps == 1000.0 / 110, "average, peak, jitter and lowest 1% use all frames");
Check(first.Wave.Length == 72 && first.Wave.All(double.IsFinite) && first.Wave[^1] > first.Wave[0],
    "trend covers the entire session");
history.Pause(42, at);
history.Record(42, at + 10 * ms, 10 * ms);
at += 100 * ms;
history.Observe(game, 42, at);
history.Record(42, at + 10 * ms, 110 * ms);
history.Record(42, at += 20 * ms, 10 * ms);
history.Record(42, at, 10 * ms);
Check(history.Read(game)!.Seconds == 1.11, "drop paused, cross-resume and repeated frames");
history.Observe(other, 84, at);
history.Record(42, at + 10 * ms, 10 * ms);
history.Record(84, at += 20 * ms, 20 * ms);
history.Observe(Guid.Empty, 0, at);
Check(history.Read(game)!.Seconds == 1.11 && history.Read(other)!.AverageFps == 50,
    "history survives card and game switches without mixing games");
history.Observe(Guid.Empty, 0, at + 32 * TimeSpan.TicksPerMinute);
Check(history.Read(game)!.Seconds == 1.11, "idle time neither erases nor extends a session");

var longRun = new GameFrameHistory();
longRun.Observe(game, 42, start);
for (int i = 1; i <= 31 * 60 * 100; i++)
    longRun.Record(42, start + (long)i * 10 * ms, 10 * ms);
var end = start + 31 * TimeSpan.TicksPerMinute;
Check(longRun.Read(game) is { Seconds: 1860, AverageFps: 100, LowFps: 100 }, "session spans more than 30 minutes");
longRun.Pause(42, end);
longRun.Observe(Guid.Empty, 0, end + 5 * TimeSpan.TicksPerMinute);
Check(longRun.Read(game)!.Seconds == 1860, "five minutes paused preserves the whole session");

static GameFrameHistory.Summary Rate(int count, Func<int, int> frameMs)
{
    var session = new GameFrameSession();
    for (int i = 0; i < count; i++)
    {
        session.Add(frameMs(i) * (int)TimeSpan.TicksPerMillisecond);
        if (i % 47 == 0) session.Read(1, 0);
    }
    return session.Read(1, 0)!;
}
var spike = Rate(600, i => i == 100 ? 420 : 16);
Check(spike is { Quality: "流畅", MaxMs: 420, LowFps: < 15, Stability: > 90 },
    "a single loading spike does not condemn ten seconds of smooth play, but remains in raw stats");
Check(Rate(1800, i => i < 20 ? 100 : 16).Quality == "流畅",
    "brief slow startup does not dominate a smooth session");
Check(Rate(1200, i => i < 800 ? 8 : 16).Quality == "流畅",
    "steady changes between two fast frame caps stay smooth");
Check(Rate(300, i => i % 2 == 0 ? 32 : 34).Quality == "较流畅", "stable 30 FPS pacing survives minor jitter");
Check(Rate(600, i => i % 2 == 0 ? 16 : 33) is { Quality: "流畅" or "较流畅", Stability: 100 },
    "40 FPS alternating VSync cadence does not report false stutter");
Check(Rate(900, i => i % 3 == 0 ? 26 : 7) is { Quality: "流畅", Stability: 100 },
    "DXGI batched high-FPS present intervals remain smooth");
Check(Rate(600, _ => 22).Quality == "流畅", "steady 45 FPS handheld target counts as smooth");
Check(Rate(900, i => i % 20 == 0 ? 60 : 16).Quality == "偶有卡顿",
    "intermittent spikes still affect the rating");
Check(Rate(900, i => i % 8 == 0 ? 80 : 16).Quality == "明显卡顿",
    "repeated stalls are severe even with a good average FPS");
Check(Rate(200, _ => 60).Quality == "明显卡顿", "sustained low FPS remains severe");
Check((spike with { Pacing = new GameFrameSession.Pacing(1000, 0, 0, 0, 400, Version: 0) }).Quality == "流畅",
    "old pacing versions re-evaluate smoothly from stored wave");
Check((spike with { Pacing = null }).Quality == "流畅"
    && (spike with { Pacing = null, Wave = [80, 80, 80, 80] }).Quality == "明显卡顿",
    "legacy reports use the stored time trend instead of the worst 1%");
Check((spike with { Pacing = null, Wave = [16, 60, 16, 60, 16, 60] }) is { Stability: < 50, Quality: "明显卡顿" },
    "legacy reports still reflect repeated slowdowns");

var name = @"Local\GameLocker-Test-" + Guid.NewGuid();
using var reader = MonitorShared.CreateWriter(name)!;
using var writer = MonitorShared.Open(name)!;
reader.GamePid = 42;
var linked = new GameFrameHistory();
linked.Observe(game, 42, start);
for (int i = 1; i <= 5000; i++) writer.PublishFrame(42, start + i * 10L * ms, 10 * ms);
writer.PublishFrame(84, start + 5001 * 10L * ms, 10 * ms);
linked.Pause(42, start + 5000 * 10L * ms);
writer.PublishFrame(42, start + 5002 * 10L * ms, 10 * ms);
reader.DrainFrames(linked);
reader.DrainFrames(linked);
Check(linked.Read(game)!.Seconds == 40.95,
    "helper ring wraps safely, accepts delayed frames once and excludes paused data");

var live = new GameFrameHistory();
at = start;
live.Observe(game, 42, at, started: 101);
for (int i = 0; i < 100; i++) live.Record(42, at += 10 * ms, 10 * ms);
Check(live.ReadCurrent(game, 42, at, false).Fps == 100, "current FPS follows the last second");
live.Observe(game, 42, at, started: 101);
for (int i = 0; i < 50; i++) live.Record(42, at += 20 * ms, 20 * ms);
Check(live.ReadCurrent(game, 42, at, false) == (50, at) && live.Read(game)!.AverageFps == 75,
    "current FPS responds to rate changes independently of session statistics");
Check(live.ReadCurrent(game, 42, at + 3 * TimeSpan.TicksPerSecond, false).Fps == 0,
    "expired samples do not masquerade as live frames");
Check(live.ReadCurrent(other, 42, at, false).Fps == 0 && live.ReadCurrent(game, 84, at, false).Fps == 0,
    "a different game or process cannot inherit the current reading");
live.Pause(42, at + 20 * ms);
live.Observe(game, 0, at + 30 * ms, started: 101);
live.Record(42, at += 20 * ms, 20 * ms);
live.Record(42, at + 10 * ms, 10 * ms);
at += TimeSpan.TicksPerMinute;
Check(live.ReadCurrent(game, 42, at, true).Fps == 50 && live.ReadCurrent(game, 42, at, false).Fps == 0,
    "pause preserves the final delayed batch only as a paused reading");
var frozen = live.Read(game);
Check(frozen!.Seconds == 2.02 && ReferenceEquals(frozen, live.Read(game)), "unchanged paused statistics are cached");
live.Observe(game, 42, at, started: 101);
Check(live.ReadCurrent(game, 42, at, false).Fps == 0, "resume waits for new frames");
for (int i = 0; i < 20; i++) live.Record(42, at += 5 * ms, 5 * ms);
Check(live.ReadCurrent(game, 42, at, false).Fps == 200 && live.Read(game)!.Seconds == 2.12,
    "post-resume rate excludes pre-pause frames and duration excludes paused time");
live.Observe(game, 42, at, started: 102);
live.Record(42, at - 10 * ms, 5 * ms);
Check(live.Read(game) is null && live.ReadCurrent(game, 42, at, false).Fps == 0,
    "a restarted game using the same PID does not inherit old or late frames");
live.Observe(game, 42, at += 2 * TimeSpan.TicksPerMinute, started: 102);
live.Record(42, at += 10 * ms, 10 * ms);
live.Record(42, at += 10 * ms, 10 * ms);
Check(live.ReadCurrent(game, 42, at, false).Fps == 100, "late start of capture survives periodic cleanup");

// 同一目标的提交间隔同时进入悬浮条和游戏历史。不需要在测试机启动提权 ETW 会话。
using var listener = new PresentEtwListener { TargetPid = 42 };
var combined = new GameFrameHistory();
combined.Observe(game, 42, start);
listener.FrameRecorded += combined.Record;
for (int i = 0; i <= 50; i++)
    listener.RecordFrame(42, 1, start + i * 20L * ms, Source.DxgKrnl);
Check(listener.GetStats().Fps == 50 && combined.Read(game)?.AverageFps == 50,
    "kernel presents feed both consumers without DXGI");
at = start + 1010L * ms;
for (int i = 0; i <= 100; i++)
{
    listener.RecordFrame(42, 1, at, Source.DXGI);
    listener.RecordFrame(42, 1, at + 2 * ms, Source.D3D9);
    listener.RecordFrame(42, 1, at + 4 * ms, Source.DxgKrnl);
    at += 10 * ms;
}
Check(listener.GetStats() is { Fps: 100, History.Length: 100 }
    && combined.Read(game) is { Seconds: 2, AverageFps: 75 },
    "runtime takes precedence without duplicate or cross-source intervals");
listener.TargetPid = 84;
listener.RecordFrame(42, 1, at, Source.DXGI);
Check(listener.GetStats().Fps == 0, "PID change clears the frame source and rejects late events");
for (int i = 0; i <= 10; i++)
    listener.RecordFrame(84, 2, at + i * 25L * ms, Source.D3D9);
Check(listener.GetStats().Fps == 40, "D3D9-only target is measured");
at += 2 * TimeSpan.TicksPerSecond;
listener.RecordFrame(84, 2, at, Source.DxgKrnl);
listener.RecordFrame(84, 2, at + 10 * ms, Source.DxgKrnl);
Check(listener.GetStats() is { Fps: 100, History.Length: 1 }, "fallback after runtime stalls resets the baseline");

Check(PresentEtwListener.LayoutOk(), "native ETW and provider filter structures match x64 layout");
var dxgi = new Guid("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
var kernel = new Guid("802EC45A-1E99-4B83-9920-87C98277BA9D");
Check(PresentEtwListener.Classify(dxgi, 55) == Source.DXGI
    && PresentEtwListener.Classify(dxgi, 56) == Source.None
    && PresentEtwListener.Classify(dxgi, 43) == Source.None
    && PresentEtwListener.Classify(kernel, 171) == Source.PresentHistory
    && PresentEtwListener.Classify(kernel, 172) == Source.None, "MPO and kernel history count only start events");
var recovery = new FrameRecovery();
Check(recovery.Check(42, false, 0, false, 0) == default
    && recovery.Check(42, false, 0, false, 3000) == (true, false)
    && recovery.Check(42, false, 0, false, 6000) == (true, true)
    && recovery.Check(42, false, 0, false, 19000) == (true, false), "silent live session falls back and reconnects with backoff");
Check(recovery.Check(42, true, 0, false, 70000) == default
    && recovery.Check(42, false, 0, false, 70500) == default
    && recovery.Check(42, false, 40, false, 78000) == (true, false)
    && recovery.Check(42, false, 60, true, 79000) == default
    && recovery.Check(84, false, 60, false, 99000) == default, "paused, healthy and changed targets do not trigger reconnects");
reader.PausedPid = 42;
Check(writer.PausedPid == 42 && writer.GamePid == 42, "pause signal preserves game target");
reader.PausedPid = 0;

using var csv = new LosslessOutputListener();
using var backup = new PresentEtwListener { TargetPid = 42 };
backup.FrameRecorded += writer.PublishFrame;
var recovered = new GameFrameHistory();
recovered.Observe(game, 42, DateTime.UtcNow.ToFileTimeUtc());
csv.SetTargets(42, 0);
csv.ConsumeLine("Application,ProcessID,SwapChainAddress,FrameType,DisplayedTime,PresentMode,CPUStartQPC");
var clock = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 100;
Thread.Sleep(2100);
for (var i = 0; i <= 102; i++)
{
    var qpc = clock + i * Stopwatch.Frequency / 50;
    csv.ConsumeLine($"game.exe,42,0xAA,Application,NA,Composed: Flip,{qpc}");
    csv.ConsumeLine($"game.exe,42,0xAA,Intel XeSS-FG,10,Composed: Flip,{qpc + 1}");
    csv.ConsumeLine($"other.exe,43,0xBB,Application,20,Composed: Flip,{qpc}");
}
var batch = csv.DrainStarts(42);
Check(batch.Times.Length == 103 && csv.DrainStarts(42).Times.Length == 0, "CPU starts without display times, generated frames and other PIDs excluded, drained once");
backup.AcceptStarts(42, batch.Chain, batch.Times);
reader.DrainFrames(recovered);
Check(Math.Abs(backup.GetStats().Fps - 50) < .01 && recovered.Read(game) is { Ready: true, Count: 102, AverageFps: 50 },
    "fallback reaches overlay and history through the helper ring while display tracking is off");
var last = batch.Times[^1];
backup.RecordFrame(42, 1, last - 10 * ms, Source.DXGI);
backup.RecordFrame(42, 1, last + 10 * ms, Source.DXGI);
backup.RecordFrame(42, 1, last + 20 * ms, Source.DXGI);
backup.AcceptStarts(42, batch.Chain, [last + 40 * ms, last + 60 * ms]);
reader.DrainFrames(recovered);
Check(backup.GetStats().Fps == 100 && recovered.Read(game)?.Count == 103, "native capture resumes without counting delayed or overlapping samples");
csv.ConsumeLine($"game.exe,42,0xBB,Application,20,Composed: Flip,{Stopwatch.GetTimestamp()}");
Check(csv.DrainStarts(42).Times.Length == 0, "ambiguous swap chains are not combined");
csv.SetTargets(84, 84);
csv.ConsumeLine($"game.exe,84,0xAA,Application,20,Composed: Flip,{clock}");
Check(csv.DrainStarts(84).Times.Length == 0, "a new target rejects stale CSV rows");

// Verify frame generation detection & original FPS extraction with DLSS-FG / XeSS-FG / Repeated frames
Check(LosslessOutputListener.IsGeneratedFrameType("Intel XeSS-FG")
    && LosslessOutputListener.IsGeneratedFrameType("AMD AFMF")
    && LosslessOutputListener.IsGeneratedFrameType("NVIDIA DLSS-FG")
    && LosslessOutputListener.IsGeneratedFrameType("NVIDIA DLSS-G")
    && LosslessOutputListener.IsGeneratedFrameType("AMD FSR-FG")
    && !LosslessOutputListener.IsGeneratedFrameType("Application")
    && !LosslessOutputListener.IsGeneratedFrameType("Repeated")
    && !LosslessOutputListener.IsGeneratedFrameType("Unknown"),
    "IsGeneratedFrameType recognizes XeSS-FG, AFMF, DLSS-FG/G, FSR-FG and excludes Application/Repeated/Unknown");

csv.SetTargets(99, 99);
for (var i = 0; i < 40; i++)
{
    csv.ConsumeLine("game.exe,99,0xCC,Application,10,Hardware: Independent Flip,0");
    csv.ConsumeLine("game.exe,99,0xCC,NVIDIA DLSS-FG,10,Hardware: Independent Flip,0");
}
// Mixing a Repeated frame (e.g. VSync/pacing) must not wipe out original FPS
csv.ConsumeLine("game.exe,99,0xCC,Repeated,10,Hardware: Independent Flip,0");
Check(csv.HasGeneratedFrames(99), "NVIDIA DLSS-FG triggers HasGeneratedFrames");
var fgActual = csv.GetFps(99);
var fgOrig = csv.GetApplicationFps(99);
Check(Math.Abs(fgActual - 100.0) < 0.5 && Math.Abs(fgOrig - (40.0 * 1000.0 / 810.0)) < 0.5,
    $"DLSS-FG with Repeated frame reports actual={fgActual:0.#} and original={fgOrig:0.#}");

var folder = Path.Combine(Path.GetTempPath(), "gl-frame-test-" + Guid.NewGuid().ToString("N"));
var path = Path.Combine(folder, $"{game:N}.json");
try
{
    var archive = new GameFrameHistory(folder);
    at = start;
    archive.Observe(game, 42, at - 37 * TimeSpan.TicksPerSecond, started: 100);
    for (int i = 0; i < 300; i++) archive.Record(42, at += 16 * ms, 16 * ms);
    archive.Observe(Guid.Empty, 0, at);
    archive.Flush();
    var reloaded = new GameFrameHistory(folder);
    var report = reloaded.ReadSaved(game)!;
    Check(report is { Quality: "流畅", Count: 300, Seconds: 4.8, AverageFps: 62.5 } && report.LastEnd == at
        && report.Wave.SequenceEqual(archive.Read(game)!.Wave), "report survives restart with time, rating and trend");
    Check(report.PlaySeconds == 41.8, "saved duration includes foreground loading time before first frame");
    Check(report.Pacing == archive.Read(game)!.Pacing && report.Pacing is { Total: > 0 },
        "window rating data survives saving and reloading");
    Check(reloaded.ReadSaved(other) is null && reloaded.ReadCurrent(game, 42, at, false) == default,
        "saved data cannot leak across games or become current FPS");
    reloaded.Observe(game, 43, at, started: 101);
    reloaded.Record(43, at += 33 * ms, 33 * ms);
    reloaded.Flush();
    Check(reloaded.Read(game)?.Quality == "采样中" && new GameFrameHistory(folder).ReadSaved(game)?.Count == 300,
        "short start does not replace a useful report");
    for (int i = 0; i < 99; i++) reloaded.Record(43, at += 33 * ms, 33 * ms);
    Check(reloaded.Read(game)?.Quality == "较流畅", "stable 30 fps is not stutter");
    reloaded.Observe(game, 43, at, started: 102);
    for (int i = 0; i < 500; i++)
    {
        int duration = (i % 20 == 0 ? 60 : 16) * ms;
        reloaded.Record(43, at += duration, duration);
    }
    Check(reloaded.Read(game)?.Quality == "偶有卡顿", "low frames reveal intermittent stutter despite high average");
    reloaded.Pause(43, at);
    reloaded.Observe(game, 43, at += 60 * TimeSpan.TicksPerMinute, started: 102);
    for (int i = 0; i < 500; i++) reloaded.Record(43, at += 90 * ms, 90 * ms);
    reloaded.Flush();
    var latest = new GameFrameHistory(folder).ReadSaved(game)!;
    Check(latest is { Quality: "明显卡顿", Count: 1000, Seconds: 54.1 } && latest.Wave[0] < latest.Wave[^1],
        "latest report replaces previous session and excludes long pause");
    Check(latest.PlaySeconds == 54.1, "session duration excludes the hour paused and resets after restart");
    reloaded.Observe(Guid.Empty, 0, at + 3 * TimeSpan.TicksPerSecond);
    reloaded.Flush();
    Check(new GameFrameHistory(folder).ReadSaved(game)?.PlaySeconds == 57.1,
        "exit saves time after last frame even after a checkpoint");
    File.WriteAllText(path, "{");
    Check(new GameFrameHistory(folder).ReadSaved(game) is null, "corrupt saved report is ignored");
}
finally
{
    File.Delete(path);
    if (Directory.Exists(folder)) Directory.Delete(folder);
}
