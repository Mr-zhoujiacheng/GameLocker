using GameLocker.Services;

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
Check(history.Read(game, start) is null, "no invented samples");
var at = start;
for (int i = 0; i < 100; i++)
{
    var delta = (i == 99 ? 110 : 10) * ms;
    history.Record(42, at += delta, delta);
}
var first = history.Read(game, at)!;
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
Check(history.Read(game, at)!.Seconds == 1.11, "drop paused, cross-resume and repeated frames");
history.Observe(other, 84, at);
history.Record(42, at + 10 * ms, 10 * ms);
history.Record(84, at += 20 * ms, 20 * ms);
history.Observe(Guid.Empty, 0, at);
Check(history.Read(game, at)!.Seconds == 1.11 && history.Read(other, at)!.AverageFps == 50,
    "history survives card and game switches without mixing games");
Check(history.Read(game, at + 30 * TimeSpan.TicksPerMinute) is null, "expired frames are not used to fill paused time");

var longRun = new GameFrameHistory();
longRun.Observe(game, 42, start);
for (int i = 1; i <= 31 * 60 * 100; i++)
    longRun.Record(42, start + (long)i * 10 * ms, 10 * ms);
var end = start + 31 * TimeSpan.TicksPerMinute;
Check(longRun.Read(game, end) is { Seconds: 1800, AverageFps: 100, LowFps: 100 }, "rolling window caps at 30 minutes");
longRun.Pause(42, end);
Check(longRun.Read(game, end + 5 * TimeSpan.TicksPerMinute)!.Seconds == 1500, "five minutes paused leaves 25 minutes");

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
Check(linked.Read(game, start + TimeSpan.TicksPerMinute)!.Seconds == 40.95,
    "helper ring wraps safely, accepts delayed frames once and excludes paused data");

var live = new GameFrameHistory();
at = start;
live.Observe(game, 42, at, started: 101);
for (int i = 0; i < 100; i++) live.Record(42, at += 10 * ms, 10 * ms);
Check(live.ReadCurrent(game, 42, at, false).Fps == 100, "current FPS follows the last second");
live.Observe(game, 42, at, started: 101);
for (int i = 0; i < 50; i++) live.Record(42, at += 20 * ms, 20 * ms);
Check(live.ReadCurrent(game, 42, at, false) == (50, at) && live.Read(game, at)!.AverageFps == 75,
    "current FPS responds to rate changes independently of rolling statistics");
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
var frozen = live.Read(game, at);
Check(frozen!.Seconds == 2.02 && ReferenceEquals(frozen, live.Read(game, at)), "unchanged paused statistics are cached");
live.Observe(game, 42, at, started: 101);
Check(live.ReadCurrent(game, 42, at, false).Fps == 0, "resume waits for new frames");
for (int i = 0; i < 20; i++) live.Record(42, at += 5 * ms, 5 * ms);
Check(live.ReadCurrent(game, 42, at, false).Fps == 200 && live.Read(game, at)!.Seconds == 2.12,
    "post-resume rate excludes pre-pause frames and duration excludes paused time");
live.Observe(game, 42, at, started: 102);
live.Record(42, at - 10 * ms, 5 * ms);
Check(live.Read(game, at) is null && live.ReadCurrent(game, 42, at, false).Fps == 0,
    "a restarted game using the same PID does not inherit old or late frames");
live.Observe(game, 42, at += 2 * TimeSpan.TicksPerMinute, started: 102);
live.Record(42, at += 10 * ms, 10 * ms);
live.Record(42, at += 10 * ms, 10 * ms);
Check(live.ReadCurrent(game, 42, at, false).Fps == 100, "late start of capture survives periodic cleanup");
