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
    // 每段以自身的帧时间中位数为基准。最短有效帧 0.4ms，一秒最多 2500 帧。
    private readonly int[] _window = new int[2500];
    private int _windowCount, _windowTicks;
    private Pacing _completed;

    internal readonly record struct Pacing(long Total, long Fast, long Low, long VeryLow, long Lost)
    {
        internal double Stability => Total <= 0 ? 0 : Math.Clamp(100 - 450.0 * Lost / Total, 8, 100);

        // 持续低帧和反复掉帧分开判断。一次加载的长帧不会凭最低 1% 或标准差拉低整局。
        internal string Quality => Total <= 0 ? "采样中"
            : VeryLow >= Total * .35 || Lost >= Total * .20 ? "明显卡顿"
            : Low >= Total * .20 || Lost >= Total * .045 ? "偶有卡顿"
            : Fast >= Total * .60 ? "流畅" : "较流畅";

        internal Pacing Include(double typicalMs, int ticks, long lost) => new(
            Total + ticks,
            Fast + (typicalMs <= 1000.0 / 55 ? ticks : 0),
            Low + (typicalMs > 1000.0 / 29 ? ticks : 0),
            VeryLow + (typicalMs > 1000.0 / 24 ? ticks : 0),
            Lost + lost);

        // 旧存档只有等时长的趋势点，按各档所占时长估计，不把最慢帧当作持续掉帧。
        internal static Pacing FromWave(double[] wave)
        {
            var result = new Pacing();
            // 趋势点已是分段均值，只能识别相邻两段之间明显的减速。
            for (var i = 0; i < wave.Length; i++)
            {
                var ms = wave[i];
                var prior = i == 0 ? ms : wave[i - 1];
                var lost = ms > Math.Max(22, prior * 1.6) ? (long)(1000 * (ms - prior) / ms) : 0;
                result = result.Include(ms, 1000, lost);
            }
            return result;
        }
    }

    private Pacing WithCurrentWindow()
    {
        if (_windowCount == 0) return _completed;
        var frames = _window.AsSpan(0, _windowCount);
        frames.Sort();
        var typical = frames[(frames.Length - 1) / 2];
        var threshold = Math.Max(22 * TimeSpan.TicksPerMillisecond, typical * 1.6);
        long lost = 0;
        // 只对超出常规节奏的时间扣分，每次最多 75ms。原始均值、1% Low、波形保留完整帧。
        foreach (var frame in frames)
            if (frame > threshold) lost += Math.Min(frame - typical, 75 * TimeSpan.TicksPerMillisecond);
        return _completed.Include(typical / (double)TimeSpan.TicksPerMillisecond, _windowTicks, lost);
    }

    internal void EndWindow()
    {
        _completed = WithCurrentWindow();
        _windowCount = _windowTicks = 0;
    }

    internal void Add(int duration)
    {
        _cached = null;
        _window[_windowCount++] = duration;
        _windowTicks += duration;
        if (_windowTicks >= TimeSpan.TicksPerSecond || _windowCount == _window.Length) EndWindow();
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
            mean / ms, _peak / ms, jitter / ms, Wave(), lastEnd, _count, played, WithCurrentWindow());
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
