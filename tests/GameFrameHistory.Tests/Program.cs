using GameLocker.Services;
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
        int duration = (i % 20 == 0 ? 45 : 16) * ms;
        reloaded.Record(43, at += duration, duration);
    }
    Check(reloaded.Read(game)?.Quality == "偶有卡顿", "low frames reveal intermittent stutter despite high average");
    reloaded.Pause(43, at);
    reloaded.Observe(game, 43, at += 60 * TimeSpan.TicksPerMinute, started: 102);
    for (int i = 0; i < 500; i++) reloaded.Record(43, at += 90 * ms, 90 * ms);
    reloaded.Flush();
    var latest = new GameFrameHistory(folder).ReadSaved(game)!;
    Check(latest is { Quality: "明显卡顿", Count: 1000, Seconds: 53.725 } && latest.Wave[0] < latest.Wave[^1],
        "latest report replaces previous session and excludes long pause");
    Check(latest.PlaySeconds == 53.725, "session duration excludes the hour paused and resets after restart");
    reloaded.Observe(Guid.Empty, 0, at + 3 * TimeSpan.TicksPerSecond);
    reloaded.Flush();
    Check(new GameFrameHistory(folder).ReadSaved(game)?.PlaySeconds == 56.725,
        "exit saves time after last frame even after a checkpoint");
    File.WriteAllText(path, "{");
    Check(new GameFrameHistory(folder).ReadSaved(game) is null, "corrupt saved report is ignored");
}
finally
{
    File.Delete(path);
    if (Directory.Exists(folder)) Directory.Delete(folder);
}
