using System.Text.Json;

namespace GameLocker.Services;

/// <summary>按游戏和进程启动时间统计每次游玩。ETW 事件和前台切换均使用 UTC FILETIME。</summary>
internal sealed class GameFrameHistory
{
    internal static readonly GameFrameHistory Shared = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GameLocker", "game-frame-history"), autoSave: true);
    private const long Window = 30 * TimeSpan.TicksPerMinute;
    internal sealed record Target(Guid Game, int Pid, long Started, nint Window);
    private readonly record struct Period(Guid Game, int Pid, long Started, long Start, long End);
    private readonly record struct Frame(long End, int Duration);
    private readonly object _gate = new();
    private readonly List<Period> _periods = [];
    private sealed class Series(int pid, long started)
    {
        internal readonly int Pid = pid;
        internal readonly long Started = started;
        internal long LastEnd;
        internal readonly GameFrameSession Session = new();
        internal readonly Queue<Frame> Recent = new();
        internal long PeriodStart;
        internal long PlayedTicks;
        internal long LastObserved;

        // 前台游玩时长包含等待首帧、加载、掉帧等时间，切回游戏时重新设定起点。
        internal void Advance(long now)
        {
            if (now <= LastObserved) return;
            PlayedTicks += now - LastObserved;
            LastObserved = now;
        }

        internal Summary? Read() => Session.Read(LastEnd, PlayedTicks);
    }
    private readonly Dictionary<Guid, Series> _games = [];
    private long _nextCleanup;

    internal sealed record Summary(double Seconds, double AverageFps, double LowFps,
        double MeanMs, double MaxMs, double JitterMs, double[] Wave, long LastEnd, int Count, double PlaySeconds = 0)
    {
        internal bool Ready => Seconds >= 2 && Count >= 30;
        internal double Stability => Math.Clamp(100 - JitterMs / Math.Max(4, MeanMs) * 165, 8, 100);

        // 同时看绝对帧率、低帧和相对波动，稳定锁 30 帧不会被当作频繁卡顿。
        internal string Quality => !Ready ? "采样中"
            : AverageFps < 24 || LowFps < Math.Min(18, AverageFps * 0.5) || Stability < 20 ? "明显卡顿"
            : AverageFps < 29 || LowFps < Math.Min(35, AverageFps * 0.70) || Stability < 56 ? "偶有卡顿"
            : AverageFps >= 55 && Stability >= 72 && LowFps >= 40 ? "流畅" : "较流畅";
    }

    internal void Observe(Guid game, int pid, long now, long started = 0)
    {
        lock (_gate)
        {
            if (now >= _nextCleanup)
            {
                _periods.RemoveAll(p => p.End <= now - Window);
                _nextCleanup = now + TimeSpan.TicksPerMinute;
            }
            if (_periods.Count > 0 && _periods[^1] is { End: long.MaxValue } current)
            {
                if (current.Pid == pid && current.Game == game && current.Started == started)
                {
                    _games[game].Advance(now);
                    return;
                }
                ClosePeriod(current, now);
            }
            if (pid <= 0 || game == Guid.Empty) return;
            if (!_games.TryGetValue(game, out var series) || series.Pid != pid || series.Started != started)
            {
                if (series is not null) Remember(game, series);
                _games[game] = new(pid, started);
            }
            _games[game].LastObserved = now;
            _periods.Add(new(game, pid, started, now, long.MaxValue));
        }
    }

    internal void Pause(int pid, long now)
    {
        lock (_gate)
            if (_periods.Count > 0 && _periods[^1] is { End: long.MaxValue } current && current.Pid == pid)
                ClosePeriod(current, now);
    }

    internal void Record(int pid, long end, int duration)
    {
        if (pid <= 0 || duration is < 4000 or >= 5_000_000 || end <= duration) return;
        lock (_gate)
        {
            // 助手批量返回的暂停前帧仍然有效。跨过暂停、切窗或重新聚焦的间隔一律丢弃。
            for (var i = _periods.Count - 1; i >= 0; i--)
            {
                var period = _periods[i];
                if (end < period.Start) continue;
                if (pid != period.Pid || end > period.End || end - duration < period.Start) return;
                if (!_games.TryGetValue(period.Game, out var frames) || frames.Pid != pid
                    || frames.Started != period.Started) return;
                if (end <= frames.LastEnd) return;
                var frame = new Frame(end, duration);
                if (frames.PeriodStart != period.Start || end - duration - frames.LastEnd > TimeSpan.TicksPerMillisecond * 100)
                {
                    frames.Recent.Clear();
                    frames.PeriodStart = period.Start;
                }
                frames.Recent.Enqueue(frame);
                while (frames.Recent.Peek().End <= end - TimeSpan.TicksPerSecond)
                    frames.Recent.Dequeue();
                if (period.End == long.MaxValue) frames.Advance(end);
                frames.Session.Add(duration);
                frames.LastEnd = end;
                if (_dirty.Add(period.Game) && _dirty.Count == 1)
                    _timer?.Change(period.End == long.MaxValue ? 30000 : 1000, Timeout.Infinite);
                return;
            }
        }
    }

    // 只取本次连续运行的最后一秒。允许 ETW 批次延迟，暂停后固定在该段结束时间。
    internal (double Fps, long End) ReadCurrent(Guid game, int pid, long now, bool paused)
    {
        lock (_gate)
        {
            if (!_games.TryGetValue(game, out var frames) || frames.Pid != pid || frames.Recent.Count < 2
                || _periods.Count == 0) return default;
            var period = _periods[^1];
            if (period.Game != game || period.Pid != pid || period.Start != frames.PeriodStart
                || (!paused && period.End != long.MaxValue)) return default;
            var reference = paused ? Math.Min(now, period.End) : now;
            if (reference - frames.LastEnd > 2500 * TimeSpan.TicksPerMillisecond || frames.LastEnd <= now - Window)
                return default;
            var first = frames.Recent.Peek();
            var elapsed = frames.LastEnd - first.End + first.Duration;
            return (frames.Recent.Count * (double)TimeSpan.TicksPerSecond / elapsed, frames.LastEnd);
        }
    }

    private readonly string? _directory;
    private readonly Timer? _timer;
    private readonly object _saveGate = new();
    private readonly HashSet<Guid> _dirty = [];
    private readonly Dictionary<Guid, Summary?> _saved = [];

    internal GameFrameHistory(string? directory = null, bool autoSave = false)
    {
        _directory = directory;
        if (autoSave) _timer = new Timer(_ => Flush());
    }

    private void ClosePeriod(Period current, long now)
    {
        _periods[^1] = current with { End = now };
        var series = _games[current.Game];
        series.Advance(now);
        if (series.LastEnd > 0)
        {
            _dirty.Add(current.Game);
            _timer?.Change(1000, Timeout.Infinite);
        }
    }

    internal Summary? Read(Guid game)
    {
        lock (_gate)
            return _games.GetValueOrDefault(game)?.Read();
    }

    private void Remember(Guid game, Series series)
    {
        if (series.Read() is { Ready: true } summary)
            _saved[game] = summary;
    }

    // 只在后台线程读写。未产生足够样本的新进程不会覆盖上次记录。
    internal Summary? ReadSaved(Guid game)
    {
        lock (_gate)
            if (_saved.TryGetValue(game, out var cached)) return cached;
        if (_directory is null) return null;
        Summary? loaded = null;
        try
        {
            var file = Path.Combine(_directory, $"{game:N}.json");
            if (File.Exists(file) && JsonSerializer.Deserialize<Summary>(File.ReadAllText(file)) is
                { Ready: true, LastEnd: > 0, Wave.Length: > 0 and <= 72,
                  MeanMs: > 0 and <= 500, AverageFps: > 0 and <= 2500, LowFps: > 0 and <= 2500,
                  JitterMs: >= 0 and <= 500, MaxMs: > 0 and <= 500 } saved
                && saved.PlaySeconds >= 0 && saved.PlaySeconds < TimeSpan.MaxValue.TotalSeconds
                && saved.LastEnd <= DateTime.UtcNow.AddDays(1).ToFileTimeUtc()
                && saved.Seconds <= saved.Count * 0.5 && saved.Wave.All(v => v is > 0 and <= 500))
                loaded = saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            System.Diagnostics.Trace.WriteLine(ex.Message);
        }
        lock (_gate)
        {
            _saved.TryAdd(game, loaded);
            return _saved[game];
        }
    }

    internal void Flush()
    {
        if (_directory is null) return;
        lock (_saveGate)
        {
            Dictionary<Guid, Summary> pending = [];
            lock (_gate)
            {
                foreach (var id in _dirty)
                {
                    if (_games.TryGetValue(id, out var series)) Remember(id, series);
                    if (_saved.GetValueOrDefault(id) is { } summary) pending[id] = summary;
                }
                _dirty.Clear();
            }
            foreach (var (game, summary) in pending)
            {
                try
                {
                    Directory.CreateDirectory(_directory);
                    var file = Path.Combine(_directory, $"{game:N}.json");
                    File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(summary));
                    File.Move(file + ".tmp", file, overwrite: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Trace.WriteLine(ex.Message);
                    lock (_gate)
                        if (_dirty.Add(game) && _dirty.Count == 1) _timer?.Change(30000, Timeout.Infinite);
                }
            }
        }
    }
}
