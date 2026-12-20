using static GameLocker.Services.CpuPowerService;

namespace GameLocker.Services;

internal sealed class AmdCpuPower(bool installIfMissing, CancellationToken cancellationToken) : IDisposable
{
    private const double WriteTolerance = 0.5;
    private const double DriftThreshold = 1.0;
    private const string RangeMessage = "仅允许在 1 W 至接管前读到的各项限制内调节";
    private static readonly string[] Names = ["STAPM", "slow", "fast"];
    private readonly object _gate = new();
    private PawnIoRyzenSmu? _smu;
    private MsiClawPower? _msiClaw;
    private bool _msiClawProbed;
    private double[]? _original;
    private double[]? _desired;
    private bool _possiblyChanged;
    private bool _disposed;
    private int _driftFailures;

    public State Read() => WithSmu(() =>
    {
        var values = ReadLimits();
        EnsureOriginals(values);
        var limits = new Limit[3];
        for (int i = 0; i < limits.Length; i++)
        {
            double maximum = Math.Floor(_original![i]);
            limits[i] = new(Names[i], values[i], 1, Math.Max(1, maximum), maximum >= 1);
        }
        var oemNote = _msiClaw is not null ? $" + {_msiClaw.Model.DisplayName} EC" : "";
        return new State(limits.Any(limit => limit.Writable), true,
            $"AMD PawnIO（{_smu!.Description}{oemNote}） · {RangeMessage}", limits);
    }, error => new(false, true, error, []));

    public Result Apply(int index, double watts)
    {
        if (index < 0 || index >= Names.Length || !double.IsFinite(watts))
            return new(false, "功耗索引或瓦数无效");
        return WithSmu(() => ApplyLimit(index, watts), error => new(false, error));
    }

    /// <summary>检测 SMU 功耗限值是否被 EC / OEM 后台改写；若发生漂移则补写回已设定的目标。</summary>
    public void ReassertIfDrifted()
    {
        lock (_gate)
        {
            if (_disposed || _desired is null || _driftFailures >= 3) return;
        }
        _ = WithSmu(() =>
        {
            if (_desired is null) return true;
            var current = ReadLimits();
            EnsureOriginals(current);
            var drifted = false;
            for (int i = 0; i < Names.Length; i++)
            {
                if (_desired[i] >= 1 && Math.Abs(current[i] - _desired[i]) > DriftThreshold)
                {
                    drifted = true;
                    break;
                }
            }
            if (!drifted)
            {
                _driftFailures = 0;
                return true;
            }
            try
            {
                var ok = WriteAllOrdered(_desired, current);
                if (ok)
                {
                    _driftFailures = 0;
                    SyncMsiClawEc(_desired);
                    DebugLog.Write($"[功耗/AMD] 检测到固件重置，已重新维持 {string.Join("/", _desired.Select(v => v.ToString("0.#")))}W");
                }
                else
                {
                    _driftFailures++;
                }
                return ok;
            }
            catch (Exception ex)
            {
                _driftFailures++;
                DebugLog.Write("[功耗/AMD] 维持写回失败：" + ex.Message);
                return false;
            }
        }, _ => false);
    }

    private Result ApplyLimit(int index, double watts)
    {
        var before = ReadLimits();
        EnsureOriginals(before);
        double maximum = _original![index];
        if (watts < 1 || watts > maximum + 0.01 || (watts != maximum && watts > Math.Floor(maximum) + 0.01))
            return new(false, $"{Names[index]} 目标超出接管前可调范围（{maximum:0.###} W）");

        uint milliwatts = ToMilliwatts(watts);
        double target = milliwatts / 1000.0;

        // 向下调整高阶限值（slow/fast）时仍禁止低于低阶限值（STAPM/slow）
        for (int i = 0; i < index; i++)
        {
            if (target + WriteTolerance < Math.Min(before[i], before[index]))
                return new(false, $"请先降低 {Names[i]}，确保 STAPM ≤ slow ≤ fast");
        }

        // 向上抬高低阶限值时，若超过当前高阶限值，在固件上限内自动先抬高高阶限值（与 Intel PL1/PL2 联动保持一致）
        var raisedNotes = new List<string>();
        var planned = (double[])before.Clone();
        planned[index] = target;
        for (int i = index + 1; i < Names.Length; i++)
        {
            if (planned[i] + WriteTolerance < target)
            {
                if (target > _original[i] + 0.01)
                    return new(false, $"{Names[index]} 目标不能超过 {Names[i]} 上限（{_original[i]:0.###} W）");
                planned[i] = target;
                raisedNotes.Add($"{Names[i]}→{target:0.##}W");
            }
        }

        bool alreadyMatches = Enumerable.Range(0, Names.Length)
            .All(i => Math.Abs(before[i] - planned[i]) <= WriteTolerance);
        if (alreadyMatches)
        {
            _desired = planned;
            _driftFailures = 0;
            SyncMsiClawEc(planned);
            return new(true, $"{Names[index]} 当前为 {before[index]:0.###} W");
        }

        _possiblyChanged = true;
        try
        {
            // 先同步 MSI Claw A8 等机型的 EC 上限，防止 EC 把 SMU 压回旧档位
            SyncMsiClawEc(planned);

            // 按从高索引到低索引依次抬高高阶限值，再写目标索引
            for (int i = Names.Length - 1; i > index; i--)
            {
                if (planned[i] > before[i] + WriteTolerance)
                {
                    int upStatus = _smu!.SetLimit(i, ToMilliwatts(planned[i]));
                    if (upStatus != 0)
                        return RollBack(before, $"同步抬高 {Names[i]} 被 SMU 拒绝（SMU {upStatus}）");
                }
            }

            int status = _smu!.SetLimit(index, milliwatts);
            var after = ReadLimitsAfterWrite(index, target);
            bool targetMatched = status == 0 && Math.Abs(after[index] - target) <= WriteTolerance;
            bool withinBounds = Enumerable.Range(0, Names.Length)
                .All(i => after[i] >= 0.5 && after[i] <= _original[i] + WriteTolerance);
            bool orderValid = after[0] <= after[1] + WriteTolerance && after[1] <= after[2] + WriteTolerance;

            if (targetMatched && withinBounds && orderValid)
            {
                _desired = (double[])after.Clone();
                _driftFailures = 0;
                var followNote = raisedNotes.Count > 0 ? $"（已同步 {string.Join("、", raisedNotes)}）" : "";
                return new(true, $"{Names[index]} 已设置并回读确认（{after[index]:0.###} W）{followNote}");
            }

            return RollBack(before, $"{Names[index]} 写入未通过校验（SMU {status}，目标 {target:0.###} W，回读 {after[index]:0.###} W）");
        }
        catch (Exception ex) { return RollBack(before, ex.Message); }
    }

    public Result Restore()
    {
        lock (_gate)
        {
            _desired = null;
            _driftFailures = 0;
            return WithSmu(() =>
            {
                var current = ReadLimits();
                EnsureOriginals(current);
                bool differs = Enumerable.Range(0, Names.Length)
                    .Any(i => Math.Abs(_original![i] - current[i]) > WriteTolerance);
                if (!_possiblyChanged && !differs)
                {
                    _msiClaw?.Restore();
                    return new Result(true, "没有需要恢复的 AMD 功耗限制");
                }

                _msiClaw?.Restore();
                RestoreLimits(_original!);
                _possiblyChanged = false;
                return new Result(true, "AMD 接管前的功耗限制已回读确认");
            }, error => new(false, "恢复 AMD 功耗失败：" + error));
        }
    }

    private void EnsureOriginals(double[] current)
    {
        if (_original is not null) return;
        var s = SettingsService.Current;
        double[] saved = [s.CpuPowerOriginalPl1, s.CpuPowerOriginalPl2, s.CpuPowerOriginalFppt];
        var merged = new double[Names.Length];
        for (int i = 0; i < Names.Length; i++)
            merged[i] = Math.Max(current[i], saved[i]);
        // 若旧版仅记录了 OriginalPl1/Pl2，确保 slow/fast 上限不低于低阶项
        for (int i = 1; i < Names.Length; i++)
            if (merged[i] < merged[i - 1]) merged[i] = merged[i - 1];
        _original = merged;
    }

    private double[] ReadLimitsAfterWrite(int index, double target)
    {
        // 部分 AMD APU（如 Hawk Point / Strix Point / Z1E）SMU 写入后 PM Table 刷新需几十毫秒
        Thread.Sleep(50);
        var after = ReadLimits();
        if (Math.Abs(after[index] - target) <= WriteTolerance) return after;
        Thread.Sleep(80);
        return ReadLimits();
    }

    private bool WriteAllOrdered(double[] target, double[] current)
    {
        var indices = Enumerable.Range(0, Names.Length);
        var raises = indices.Reverse().Where(i => target[i] > current[i] + WriteTolerance);
        var lowers = indices.Where(i => target[i] < current[i] - WriteTolerance);
        foreach (int i in raises.Concat(lowers))
        {
            if (_smu!.SetLimit(i, ToMilliwatts(target[i])) != 0)
                return false;
        }
        return true;
    }

    private void SyncMsiClawEc(double[] target)
    {
        if (_msiClaw is null) return;
        try
        {
            int pl1 = (int)Math.Round(target[0]);
            int pl2 = (int)Math.Round(target[1]);
            int fppt = (int)Math.Round(target[2]);
            _msiClaw.ApplyLimits(pl1, pl2, fppt);
        }
        catch (Exception ex) { DebugLog.Write("[功耗/AMD] 同步微星 EC 失败：" + ex.Message); }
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
        var raises = indices.Reverse().Where(i => target[i] > current[i] + WriteTolerance);
        var lowers = indices.Where(i => target[i] < current[i] - WriteTolerance);
        var failures = new List<string>();
        foreach (int i in raises.Concat(lowers))
        {
            if (target[i] > _original![i] + 0.01)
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
        Thread.Sleep(50);
        var after = ReadLimits();
        foreach (int i in indices.Where(i => Math.Abs(after[i] - target[i]) > WriteTolerance))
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
                if (!_msiClawProbed)
                {
                    _msiClawProbed = true;
                    var claw = MsiClawPower.TryOpen(out _);
                    if (claw is { Model.IsAmd: true }) _msiClaw = claw;
                    else claw?.Dispose();
                }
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

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _msiClaw?.Dispose();
            _msiClaw = null;
            _smu?.Dispose();
            _smu = null;
        }
    }
}
