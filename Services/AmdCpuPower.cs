using static GameLocker.Services.CpuPowerService;

namespace GameLocker.Services;

internal sealed class AmdCpuPower(bool installIfMissing, CancellationToken cancellationToken) : IDisposable
{
    private const double Tolerance = 0.25;
    private const string RangeMessage = "仅允许在 1 W 至接管前读到的各项限制内调节";
    private static readonly string[] Names = ["STAPM", "slow", "fast"];
    private readonly object _gate = new();
    private PawnIoRyzenSmu? _smu;
    private double[]? _original;
    private bool _possiblyChanged;
    private bool _disposed;

    public State Read() => WithSmu(() =>
    {
        var values = ReadLimits();
        _original ??= values;
        var limits = new Limit[3];
        for (int i = 0; i < limits.Length; i++)
        {
            double maximum = Math.Floor(_original[i]);
            limits[i] = new(Names[i], values[i], 1, Math.Max(1, maximum), maximum >= 1);
        }
        return new State(limits.Any(limit => limit.Writable), true,
            $"AMD PawnIO（{_smu!.Description}） · {RangeMessage}", limits);
    }, error => new(false, true, error, []));

    public Result Apply(int index, double watts)
    {
        if (index < 0 || index >= Names.Length || !double.IsFinite(watts))
            return new(false, "功耗索引或瓦数无效");
        return WithSmu(() => ApplyLimit(index, watts), error => new(false, error));
    }

    private Result ApplyLimit(int index, double watts)
    {
        var before = ReadLimits();
        _original ??= before;
        double maximum = _original[index];
        if (watts < 1 || watts > maximum || (watts != maximum && watts > Math.Floor(maximum)))
            return new(false, $"{Names[index]} 目标超出接管前可调范围（{maximum:0.###} W）");

        uint milliwatts = ToMilliwatts(watts);
        double target = milliwatts / 1000.0;
        if (!FitsNeighbors(index, target, before))
            return new(false, $"请先调整相关限制，使 {Names[index]} 的目标满足 STAPM ≤ slow ≤ fast");
        if (Math.Abs(before[index] - target) <= Tolerance)
            return new(true, $"{Names[index]} 当前为 {before[index]:0.###} W");

        _possiblyChanged = true;
        try
        {
            int status = _smu!.SetLimit(index, milliwatts);
            var after = ReadLimits();
            bool unchanged = Enumerable.Range(0, Names.Length)
                .All(i => i == index || Math.Abs(after[i] - before[i]) <= Tolerance);
            if (status == 0 && Math.Abs(after[index] - target) <= Tolerance
                && unchanged && FitsNeighbors(index, after[index], before))
                return new(true, $"{Names[index]} 已设置并回读确认（{after[index]:0.###} W）");

            return RollBack(before, $"{Names[index]} 写入未通过校验（SMU {status}，目标 {target:0.###} W，回读 {after[index]:0.###} W）");
        }
        catch (Exception ex) { return RollBack(before, ex.Message); }
    }

    public Result Restore()
    {
        lock (_gate)
        {
            if (!_possiblyChanged) return new(true, "没有需要恢复的 AMD 功耗限制");
            return WithSmu(() =>
            {
                RestoreLimits(_original!);
                _possiblyChanged = false;
                return new Result(true, "AMD 接管前的功耗限制已回读确认");
            }, error => new(false, "恢复 AMD 功耗失败：" + error));
        }
    }

    private Result RollBack(double[] before, string reason)
    {
        try
        {
            RestoreLimits(before);
            return new(false, reason + "；已回读确认回滚值");
        }
        catch (Exception ex) { return new(false, reason + "；回滚未确认：" + ex.Message); }
    }

    private void RestoreLimits(double[] target)
    {
        var current = ReadLimits();
        // Raise the higher limits first, then lower the lower limits first.
        var indices = Enumerable.Range(0, Names.Length);
        var raises = indices.Reverse().Where(i => target[i] > current[i] + Tolerance);
        var lowers = indices.Where(i => target[i] < current[i] - Tolerance);
        var failures = new List<string>();
        foreach (int i in raises.Concat(lowers))
        {
            if (target[i] > _original![i])
            {
                failures.Add($"{Names[i]} 恢复目标超过接管前的限制");
                continue;
            }
            try
            {
                int status = _smu!.SetLimit(i, ToMilliwatts(target[i]));
                if (status != 0) failures.Add($"{Names[i]} 恢复指令被拒绝（SMU {status}）");
            }
            catch (Exception ex) { failures.Add($"{Names[i]} 恢复指令失败（{ex.Message}）"); }
        }
        var after = ReadLimits();
        foreach (int i in indices.Where(i => Math.Abs(after[i] - target[i]) > Tolerance))
            failures.Add($"{Names[i]} 回读 {after[i]:0.###} W，恢复目标 {target[i]:0.###} W");
        if (failures.Count > 0) throw new InvalidOperationException(string.Join("；", failures));
    }

    private T WithSmu<T>(Func<T> action, Func<string, T> failure)
    {
        lock (_gate)
        {
            if (_disposed) return failure("AMD 功耗后端已释放");
            try
            {
                _smu ??= PawnIoRyzenSmu.Open(installIfMissing, cancellationToken);
                _smu.EnterPciBus();
                try { return action(); }
                finally { _smu.ExitPciBus(); }
            }
            catch (Exception ex) { return failure("AMD PawnIO 功耗：" + ex.Message); }
        }
    }

    private double[] ReadLimits()
    {
        var values = _smu!.ReadLimits();
        for (int i = 0; i < values.Length; i++)
        {
            if (!double.IsFinite(values[i]) || values[i] <= 0 || values[i] >= 1000)
                throw new InvalidOperationException($"{_smu.Description} 的 {Names[i]} 固件读数无效（{values[i]:0.###} W）");
        }
        return values;
    }

    private static uint ToMilliwatts(double watts) => checked((uint)Math.Round(watts * 1000));

    // Some OEM profiles start out unordered. A write may narrow an existing inversion,
    // but it must never create or widen one.
    private static bool FitsNeighbors(int index, double target, double[] before)
    {
        for (int i = 0; i < before.Length; i++)
        {
            if (i < index && target + Tolerance < Math.Min(before[i], before[index])) return false;
            if (i > index && target - Tolerance > Math.Max(before[i], before[index])) return false;
        }
        return true;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _smu?.Dispose();
            _smu = null;
        }
    }
}
