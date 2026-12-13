namespace GameLocker.Services;

// HID 和鼠标钩子可能同时报告同一触摸。只对同一条边去重，另一侧不必等冷却。
internal sealed class EdgeSummonGate
{
    private readonly Dictionary<int, long> _last = [];

    internal bool Accept(int edge, long now)
    {
        lock (_last)
        {
            if (_last.TryGetValue(edge, out var last) && now - last < 220) return false;
            _last[edge] = now;
            return true;
        }
    }
}
