namespace GameLocker.Services;

/// <summary>按游戏保存最近半小时的实际呈现间隔。ETW 事件和前台切换均使用 UTC FILETIME。</summary>
internal sealed class GameFrameHistory
{
    internal static readonly GameFrameHistory Shared = new();
    private const long Window = 30 * TimeSpan.TicksPerMinute;
    internal sealed record Target(Guid Game, int Pid, long Started, nint Window);
    private readonly record struct Period(Guid Game, int Pid, long Started, long Start, long End);
    private readonly record struct Frame(long End, int Duration);
    private readonly object _gate = new();
    private readonly List<Period> _periods = [];
    private sealed class Series(int pid, long started) : Queue<Frame>
    {
        internal readonly int Pid = pid;
        internal readonly long Started = started;
        internal long LastEnd;
        internal Summary? Cached;
        internal readonly Queue<Frame> Recent = new();
        internal long PeriodStart;
    }
    private readonly Dictionary<Guid, Series> _games = [];
    private long _nextCleanup;

    internal sealed record Summary(double Seconds, double AverageFps, double LowFps,
        double MeanMs, double MaxMs, double JitterMs, double[] Wave);

    internal void Observe(Guid game, int pid, long now, long started = 0)
    {
        lock (_gate)
        {
            if (now >= _nextCleanup)
            {
                _periods.RemoveAll(p => p.End <= now - Window);
                foreach (var (id, frames) in _games)
                {
                    Trim(frames, now);
                    if (frames.Count == 0 && id != game) _games.Remove(id);
                }
                _nextCleanup = now + TimeSpan.TicksPerMinute;
            }
            if (_periods.Count > 0 && _periods[^1] is { End: long.MaxValue } current)
            {
                if (current.Pid == pid && current.Game == game && current.Started == started) return;
                _periods[^1] = current with { End = now };
            }
            if (pid <= 0 || game == Guid.Empty) return;
            if (!_games.TryGetValue(game, out var series) || series.Pid != pid || series.Started != started)
                _games[game] = new(pid, started);
            _periods.Add(new(game, pid, started, now, long.MaxValue));
        }
    }

    internal void Pause(int pid, long now)
    {
        lock (_gate)
            if (_periods.Count > 0 && _periods[^1] is { End: long.MaxValue } current && current.Pid == pid)
                _periods[^1] = current with { End = now };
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
                if (frames.Count > 0 && end <= frames.LastEnd) return;
                var frame = new Frame(end, duration);
                if (frames.PeriodStart != period.Start || end - duration - frames.LastEnd > TimeSpan.TicksPerMillisecond * 100)
                {
                    frames.Recent.Clear();
                    frames.PeriodStart = period.Start;
                }
                frames.Recent.Enqueue(frame);
                while (frames.Recent.Peek().End <= end - TimeSpan.TicksPerSecond)
                    frames.Recent.Dequeue();
                frames.Enqueue(frame);
                frames.LastEnd = end;
                frames.Cached = null;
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

    private static void Trim(Series frames, long now)
    {
        while (frames.TryPeek(out var frame) && frame.End - frame.Duration < now - Window)
        {
            frames.Dequeue();
            frames.Cached = null;
        }
    }

    internal Summary? Read(Guid game, long now)
    {
        Frame[] samples;
        Series frames;
        lock (_gate)
        {
            if (!_games.TryGetValue(game, out var series)) return null;
            frames = series;
            Trim(frames, now);
            if (frames.Count == 0) return null;
            if (frames.Cached is { } cached) return cached;
            samples = frames.ToArray();
        }
        // 每个点表示等长有效游戏时间内的平均帧时间，暂停期间不补零。
        long total = 0;
        double squares = 0;
        foreach (var frame in samples)
        {
            total += frame.Duration;
            squares += (double)frame.Duration * frame.Duration;
        }
        var wave = new double[Math.Min(samples.Length, 72)];
        var durations = new int[samples.Length];
        long elapsed = 0;
        int point = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            var duration = durations[i] = samples[i].Duration;
            var end = elapsed + (long)duration * wave.Length;
            while (elapsed < end)
            {
                var boundary = total * (point + 1);
                var next = Math.Min(end, boundary);
                wave[point] += (next - elapsed) / (double)duration;
                elapsed = next;
                if (elapsed == boundary) point++;
            }
        }
        for (var i = 0; i < wave.Length; i++)
            wave[i] = total / wave[i] / TimeSpan.TicksPerMillisecond;
        Array.Sort(durations);
        var worst = (durations.Length + 99) / 100;
        long slow = 0;
        for (var i = durations.Length - worst; i < durations.Length; i++) slow += durations[i];
        var seconds = total / (double)TimeSpan.TicksPerSecond;
        var mean = (double)total / durations.Length;
        var jitter = Math.Sqrt(Math.Max(0, squares / durations.Length - mean * mean));
        var result = new Summary(seconds, durations.Length / seconds, (double)TimeSpan.TicksPerSecond * worst / slow,
            mean / TimeSpan.TicksPerMillisecond, durations[^1] / (double)TimeSpan.TicksPerMillisecond,
            jitter / TimeSpan.TicksPerMillisecond, wave);
        lock (_gate)
            if (frames.LastEnd == samples[^1].End && frames.Count == samples.Length) frames.Cached = result;
        return result;
    }
}
