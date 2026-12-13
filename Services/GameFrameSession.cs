namespace GameLocker.Services;

// 整局统计只保留帧时间分布和等时分段，不随游玩时长增加内存。
internal sealed class GameFrameSession
{
    private const int Points = 72;
    private const int Bin = 1000; // 0.1 ms
    private readonly int[] _counts = new int[5000];
    private readonly long[] _ticks = new long[5000];
    private readonly double[] _segments = new double[Points * 2];
    private long _span = TimeSpan.TicksPerMillisecond;
    private long _total;
    private int _count, _peak;
    private double _squares;
    private GameFrameHistory.Summary? _cached;

    internal void Add(int duration)
    {
        _cached = null;
        _count++;
        _peak = Math.Max(_peak, duration);
        _squares += (double)duration * duration;
        _counts[duration / Bin]++;
        _ticks[duration / Bin] += duration;
        // 每段累计实际呈现帧数。跨段的帧按时间分摊，表满时相邻两段合并。
        long end = _total + duration;
        while (_total < end)
        {
            if (_total == _segments.Length * _span)
            {
                for (int i = 0; i < Points; i++)
                    _segments[i] = _segments[2 * i] + _segments[2 * i + 1];
                Array.Clear(_segments, Points, Points);
                _span *= 2;
            }
            int index = (int)(_total / _span);
            long next = Math.Min(end, (index + 1) * _span);
            _segments[index] += (next - _total) / (double)duration;
            _total = next;
        }
    }

    internal GameFrameHistory.Summary? Read(long lastEnd, long playedTicks)
    {
        if (_count == 0) return null;
        var played = playedTicks / (double)TimeSpan.TicksPerSecond;
        if (_cached is not null)
        {
            if (_cached.PlaySeconds != played) _cached = _cached with { PlaySeconds = played };
            return _cached;
        }
        // 最慢 1% 按桶内实际均值计算，只有分界桶可能引入不足 0.1 ms 的误差。
        int worst = (_count + 99) / 100, remaining = worst;
        double slow = 0;
        for (int i = _peak / Bin; remaining > 0; i--)
        {
            if (_counts[i] == 0) continue;
            var take = Math.Min(remaining, _counts[i]);
            slow += _ticks[i] * (double)take / _counts[i];
            remaining -= take;
        }
        const double ms = TimeSpan.TicksPerMillisecond;
        var seconds = _total / (double)TimeSpan.TicksPerSecond;
        var mean = (double)_total / _count;
        var jitter = Math.Sqrt(Math.Max(0, _squares / _count - mean * mean));
        return _cached = new(seconds, _count / seconds, TimeSpan.TicksPerSecond * (double)worst / slow,
            mean / ms, _peak / ms, jitter / ms, Wave(), lastEnd, _count, played);
    }

    private double[] Wave()
    {
        var wave = new double[Math.Min(_count, Points)];
        long elapsed = 0;
        for (int i = 0; i < wave.Length; i++)
        {
            var start = elapsed;
            var end = _total * (i + 1) / wave.Length;
            double frames = 0;
            while (elapsed < end)
            {
                int index = (int)(elapsed / _span);
                long length = Math.Min(_span, _total - index * _span);
                long next = Math.Min(end, (index + 1) * _span);
                frames += _segments[index] * (next - elapsed) / length;
                elapsed = next;
            }
            wave[i] = (end - start) / frames / TimeSpan.TicksPerMillisecond;
        }
        return wave;
    }
}
