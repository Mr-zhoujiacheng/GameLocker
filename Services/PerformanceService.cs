using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace GameLocker.Services;

/// <summary>性能控制档位（仅 WidgetKind.Performance 使用）</summary>
public enum PerformanceLevel
{
    /// <summary>最佳能效</summary>
    Eco,
    /// <summary>平衡</summary>
    Balanced,
    /// <summary>最佳性能</summary>
    Performance
}

/// <summary>
/// 性能控制服务：通过 Windows overlay API 读写电源模式，不切换基础方案、不写入 EPP。
/// CPU 睿频与最高频率控制仍通过 powercfg.exe 修改当前方案。
/// 调用方用 Task.Run / RefreshCacheAsync 在后台执行；异常转成不可用状态或中文失败结果，不抛给 UI。
/// </summary>
public static class PerformanceService
{
    /// <summary>处理器子组 GUID（SUB_PROCESSOR）</summary>
    private const string SubProcessor = "54533251-82be-4824-96c1-47b60b740d00";
    private const string PerfBoostMode = "be337238-0d82-4146-a960-4f3749d470c7";
    private const string ProcFreqMax = "75b0ae3f-bce0-45a7-8c89-c9611c25e100";
    // 异构混合架构（如 Intel Core Ultra 258V / 155H / 12-15代、AMD 大小核）：
    // PROCFREQMAX 仅作用于效率类 0（E/LP-E 核），性能核（P 核）由 PROCFREQMAX1 / PROCFREQMAX2 控制。
    private const string ProcFreqMax1 = "75b0ae3f-bce0-45a7-8c89-c9611c25e101";
    private const string ProcFreqMax2 = "75b0ae3f-bce0-45a7-8c89-c9611c25e102";
    private static readonly string[] ProcFreqMaxSettings = [ProcFreqMax, ProcFreqMax1, ProcFreqMax2];
    private static readonly string[] CpuQuerySettings = [PerfBoostMode, ProcFreqMax, ProcFreqMax1, ProcFreqMax2];
    private static readonly object CpuGate = new();
    private const string CoreParkingMin = "0cc5b647-c1df-4637-891a-dec35c318583";
    private const string CoreParkingMax = "ea062031-0e34-4ff1-9b6d-eb1059334028";
    private const string CoreParkingMin1 = "0cc5b647-c1df-4637-891a-dec35c318584";
    private const string CoreParkingMax1 = "ea062031-0e34-4ff1-9b6d-eb1059334029";

    public record CoreSelectionState(bool Supported, int CoreCount, int SelectedCount, string Message);

    public static CoreSelectionState GetCoreSelection()
    {
        lock (CpuGate)
        {
            var topology = GameCpuService.Topology;
            if (!topology.Supported || topology.CoreCount <= 0)
                return new(false, topology.CoreCount, 0, topology.Message);
            try
            {
                var scheme = GetActiveSchemeGuid();
                if (scheme.Length == 0) return new(false, topology.CoreCount, 0, "无法确定当前电源方案");
                var current = QueryCoreParking(scheme);
                var settings = SettingsService.Current;
                int selected = settings.GlobalCoreSelection;
                bool matches = selected > 0 && selected <= topology.CoreCount
                    && current.Where(x => IsCoreParkingMax(x.Key)).All(x =>
                        x.Value.Ac == CoreParkingCap(selected, topology.CoreCount)
                        && x.Value.Dc == CoreParkingCap(selected, topology.CoreCount));
                if (selected == 0 && settings.CoreParkingOriginals != null
                    && settings.CoreParkingOriginals.TryGetValue(scheme, out var originals) && originals != null
                    && originals.Keys.All(current.ContainsKey)
                    && current.All(x => originals.TryGetValue(x.Key, out var values) && values != null
                        && values.Length == 2 && x.Value.Ac == values[0] && x.Value.Dc == values[1]))
                    return new(true, topology.CoreCount, 0, "系统自动（已恢复原核心停放设置）");
                if (matches)
                    return new(true, topology.CoreCount, selected, $"全局目标 {selected} 个物理核心（核心停放策略，非硬性绑定）");

                bool dc = false;
                try { dc = GetSystemPowerStatus(out var status) && status.AcLineStatus == 0; }
                catch { /* 无法判断供电类型时按交流供电显示。 */ }
                int cap = dc ? current[CoreParkingMax].Dc : current[CoreParkingMax].Ac;
                selected = cap == 100 ? 0 : Math.Clamp(
                    (int)Math.Round(cap * (double)topology.CoreCount / 100, MidpointRounding.AwayFromZero), 1, topology.CoreCount);
                return new(true, topology.CoreCount, selected, selected == 0
                    ? "系统自动（当前供电类型最大核心比例为 100%）"
                    : $"当前供电类型最大核心比例 {cap}%，约 {selected} 个物理核心（非硬性绑定）");
            }
            catch (Exception ex)
            {
                return new(false, topology.CoreCount, 0, "核心选择不可用：" + ex.Message);
            }
        }
    }

    public static (bool Ok, string Message) ApplyCoreSelection(int count, bool? onAc = null)
    {
        var separate = SettingsService.Current.SeparatePowerProfiles;
        var targetOnAc = onAc ?? PowerProfileService.OnAc;
        lock (CpuGate)
        {
            var topology = GameCpuService.Topology;
            if (!topology.Supported || topology.CoreCount <= 0) return (false, topology.Message);
            if (count < 0 || count > topology.CoreCount)
                return (false, $"物理核心数必须为 0 至 {topology.CoreCount}，未修改设置");

            string scheme = "";
            Dictionary<string, CpuSetting>? before = null;
            var target = new Dictionary<string, CpuSetting>();
            bool attempted = false;
            bool selectionSaveAttempted = false;
            int previousSelection = SettingsService.Current.GlobalCoreSelection;
            try
            {
                scheme = GetActiveSchemeGuid();
                if (scheme.Length == 0) return (false, "无法确定当前电源方案 GUID，未修改设置");
                var settings = SettingsService.Current;
                var saved = settings.CoreParkingOriginals;
                Dictionary<string, int[]>? originals = null;
                bool hasBackup = saved != null && saved.TryGetValue(scheme, out originals);
                if (count == 0 && !hasBackup)
                    return (true, "当前方案没有原值备份，保留系统现有核心停放设置，未修改设置");
                if (hasBackup && (originals == null || !originals.ContainsKey(CoreParkingMin)
                    || !originals.ContainsKey(CoreParkingMax)
                    || originals.Any(x => !IsCoreParkingSetting(x.Key) || x.Value == null || x.Value.Length != 2)))
                    return (false, "当前方案的核心停放备份不完整，未修改设置");

                before = QueryCoreParking(scheme);
                if (count == 0 && originals!.Keys.Any(key => !before.ContainsKey(key)))
                    return (false, "备份中的核心停放设置目前不可读取，无法完整恢复，未修改设置");
                var backup = originals == null ? new Dictionary<string, int[]>()
                    : originals.ToDictionary(x => x.Key, x => (int[])x.Value.Clone());
                if (count > 0)
                    foreach (var item in before)
                        if (!backup.ContainsKey(item.Key)) backup[item.Key] = new[] { item.Value.Ac, item.Value.Dc };

                ValidateCoreParkingPairs(before, before);
                int cap = count == 0 ? 0 : CoreParkingCap(count, topology.CoreCount);
                foreach (var item in before)
                {
                    if (!backup.TryGetValue(item.Key, out var value)) continue;
                    int ac = count == 0 ? value[0] : IsCoreParkingMax(item.Key) ? cap : Math.Min(value[0], cap);
                    int dc = count == 0 ? value[1] : IsCoreParkingMax(item.Key) ? cap : Math.Min(value[1], cap);
                    if (separate)
                    {
                        if (targetOnAc) dc = item.Value.Dc;
                        else ac = item.Value.Ac;
                    }
                    if (ac < 0 || ac > 100 || dc < 0 || dc > 100
                        || !IsCpuValueAllowed(item.Value.Details, false, ac)
                        || !IsCpuValueAllowed(item.Value.Details, false, dc))
                        return (false, "核心停放设置的可用范围不包含请求值或备份原值，未修改设置");
                    target[item.Key] = new(ac, dc, item.Value.Details);
                }
                ValidateCoreParkingPairs(target, before);

                // 先完整落盘，保存失败时撤回内存变更，绝不继续写电源方案。
                if (count > 0 && (!hasBackup || backup.Count != originals!.Count))
                {
                    var updated = saved == null ? new Dictionary<string, Dictionary<string, int[]>>()
                        : new Dictionary<string, Dictionary<string, int[]>>(saved);
                    updated[scheme] = backup;
                    try { SettingsService.Update(s => s.CoreParkingOriginals = updated); }
                    catch (Exception ex)
                    {
                        settings.CoreParkingOriginals = saved!;
                        return (false, "核心停放原值保存失败，未修改电源设置：" + ex.Message);
                    }
                }

                attempted = true;
                WriteCoreParking(scheme, before, target);
                ActivateCpuScheme(scheme);
                VerifyCoreParking(scheme, target);
                selectionSaveAttempted = true;
                SettingsService.Update(s => s.GlobalCoreSelection = count);
                var source = separate ? (targetOnAc ? "插电" : "电池") : "交流及直流";
                return (true, count == 0
                    ? $"已恢复当前方案原核心停放设置（{source}），交由系统自动调度"
                    : $"已将全局核心停放目标设为 {count} 个物理核心（最大 {cap}%，{source}；非硬性绑定）");
            }
            catch (Exception ex)
            {
                if (!attempted || before == null)
                    return (false, "应用核心选择失败，未修改电源设置：" + ex.Message);
                var failures = new List<string>();
                // 部分写入或超时后不依赖再次查询：新旧最小值中较小者对两套最大值均安全。
                try
                {
                    var bridge = before.ToDictionary(x => x.Key, x => target.TryGetValue(x.Key, out var value)
                        ? new CpuSetting(Math.Min(x.Value.Ac, value.Ac), Math.Min(x.Value.Dc, value.Dc), x.Value.Details)
                        : x.Value);
                    WriteCoreParking(scheme, bridge, before, failures);
                }
                catch (Exception restore) { failures.Add("恢复写入：" + restore.Message); }
                try { ActivateCpuScheme(scheme); }
                catch (Exception restore) { failures.Add("激活方案：" + restore.Message); }
                try { VerifyCoreParking(scheme, before); }
                catch (Exception restore) { failures.Add("恢复验证：" + restore.Message); }
                if (selectionSaveAttempted)
                {
                    SettingsService.Current.GlobalCoreSelection = previousSelection;
                    try { SettingsService.Update(s => s.GlobalCoreSelection = previousSelection); }
                    catch (Exception restore) { failures.Add("恢复选择记录：" + restore.Message); }
                }
                return (false, "应用核心选择失败：" + ex.Message + (failures.Count == 0
                    ? "；已恢复本次操作前全部交流/直流设置并重新激活方案"
                    : "；回滚失败或无法确认完整恢复：" + string.Join("；", failures)));
            }
        }
    }

    private static int CoreParkingCap(int count, int total) => (int)Math.Ceiling(count * 100.0 / total);

    private static bool IsCoreParkingMax(string setting) => setting == CoreParkingMax || setting == CoreParkingMax1;

    private static bool IsCoreParkingSetting(string setting) => IsCoreParkingMax(setting)
        || setting == CoreParkingMin || setting == CoreParkingMin1;

    private static Dictionary<string, CpuSetting> QueryCoreParking(string scheme)
    {
        var result = new Dictionary<string, CpuSetting>();
        foreach (var key in new[] { CoreParkingMin, CoreParkingMax, CoreParkingMin1, CoreParkingMax1 })
        {
            var value = QueryCpuSetting(scheme, key);
            if (value == null)
            {
                if (key == CoreParkingMin || key == CoreParkingMax)
                    throw new InvalidOperationException("无法读取基本核心停放设置的交流/直流值");
                continue;
            }
            if (value.Ac < 0 || value.Ac > 100 || value.Dc < 0 || value.Dc > 100
                || !IsCpuValueAllowed(value.Details, false, value.Ac)
                || !IsCpuValueAllowed(value.Details, false, value.Dc))
                throw new InvalidOperationException("核心停放值或可用范围无法确认");
            result[key] = value;
        }
        return result;
    }

    private static void ValidateCoreParkingPairs(Dictionary<string, CpuSetting> target, Dictionary<string, CpuSetting> current)
    {
        foreach (var pair in new[] { (CoreParkingMin, CoreParkingMax), (CoreParkingMin1, CoreParkingMax1) })
        {
            var min = target.GetValueOrDefault(pair.Item1) ?? current.GetValueOrDefault(pair.Item1);
            var max = target.GetValueOrDefault(pair.Item2) ?? current.GetValueOrDefault(pair.Item2);
            if (min != null && max != null && (min.Ac > max.Ac || min.Dc > max.Dc))
                throw new InvalidOperationException("核心停放最小值不能超过最大值");
        }
    }

    private static void WriteCoreParking(string scheme, Dictionary<string, CpuSetting> current,
        Dictionary<string, CpuSetting> target, List<string>? failures = null)
    {
        void Write(string key, bool dc, int value)
        {
            try { SetCpuValue(scheme, key, dc, value); }
            catch (Exception ex)
            {
                if (failures == null) throw;
                failures.Add($"{key} {(dc ? "直流" : "交流")}：{ex.Message}");
            }
        }
        // 先降低最小值，再修改最大值，最后恢复/提升目标最小值。
        foreach (var item in target.Where(x => !IsCoreParkingMax(x.Key)))
        {
            var old = current[item.Key];
            Write(item.Key, false, Math.Min(old.Ac, item.Value.Ac));
            Write(item.Key, true, Math.Min(old.Dc, item.Value.Dc));
        }
        foreach (var item in target.Where(x => IsCoreParkingMax(x.Key)))
        {
            Write(item.Key, false, item.Value.Ac);
            Write(item.Key, true, item.Value.Dc);
        }
        foreach (var item in target.Where(x => !IsCoreParkingMax(x.Key)))
        {
            Write(item.Key, false, item.Value.Ac);
            Write(item.Key, true, item.Value.Dc);
        }
    }

    private static void VerifyCoreParking(string scheme, Dictionary<string, CpuSetting> expected)
    {
        var failures = new List<string>();
        foreach (var item in expected)
        {
            var actual = QueryCpuSetting(scheme, item.Key);
            if (actual == null || actual.Ac != item.Value.Ac || actual.Dc != item.Value.Dc)
                failures.Add(item.Key);
        }
        if (failures.Count > 0)
            throw new InvalidOperationException("交流/直流核心停放读回验证失败：" + string.Join("、", failures));
    }

    public sealed record CpuSettingsState(bool BoostSupported, int BoostMode, bool FrequencySupported, int MaxFrequencyMhz);

    internal sealed record CpuPowerSourceSnapshot(
        bool BoostSupported, int AcBoostMode, int DcBoostMode,
        bool FrequencySupported, int AcMaxFrequencyMhz, int DcMaxFrequencyMhz);

    internal static int ResolveEffectiveMaxFrequencyMhz(IReadOnlyList<int> classValues, int activeClassCount)
    {
        if (classValues.Count == 0) return 0;
        var count = Math.Clamp(activeClassCount, 1, classValues.Count);
        var ceiling = 0;
        for (var i = 0; i < count; i++)
        {
            var value = classValues[i];
            if (value <= 0) return 0;
            if (value > ceiling) ceiling = value;
        }
        return ceiling;
    }

    private static int ActiveEfficiencyClassCount =>
        GameCpuService.Topology.Supported ? Math.Max(1, GameCpuService.Topology.EfficiencyClassCount) : 1;

    private static readonly object CpuCacheGate = new();
    private static CpuSettingsState _cachedCpu = new(false, 0, false, 0);

    /// <summary>上一次读取并缓存的 CPU 睿频/最高频率状态（磁贴绘制只读缓存，避免频繁调 powercfg）</summary>
    public static CpuSettingsState CachedCpu
    {
        get { lock (CpuCacheGate) return _cachedCpu; }
    }

    private static void SetCachedCpu(CpuSettingsState state)
    {
        lock (CpuCacheGate) _cachedCpu = state;
    }

    /// <summary>后台刷新 CPU 设置缓存（内部 Task.Run，不阻塞 UI 线程）</summary>
    public static async Task<CpuSettingsState> RefreshCpuCacheAsync()
    {
        var state = await Task.Run(GetCpuSettings).ConfigureAwait(false);
        SetCachedCpu(state);
        return state;
    }

    private sealed record CpuSetting(int Ac, int Dc, string Details);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    /// <summary>读取当前供电类型对应的 CPU 设置；最高频率 0 表示不限制。调用方应在后台线程执行。</summary>
    public static CpuSettingsState GetCpuSettings()
    {
        var snapshot = GetCpuPowerSourceSnapshot();
        var dc = false;
        try { dc = GetSystemPowerStatus(out var status) && status.AcLineStatus == 0; }
        catch { /* 无法判断供电类型时按交流供电显示。 */ }
        var state = new CpuSettingsState(
            snapshot.BoostSupported,
            snapshot.BoostSupported ? (dc ? snapshot.DcBoostMode : snapshot.AcBoostMode) : 0,
            snapshot.FrequencySupported,
            snapshot.FrequencySupported ? (dc ? snapshot.DcMaxFrequencyMhz : snapshot.AcMaxFrequencyMhz) : 0);
        SetCachedCpu(state);
        return state;
    }

    /// <summary>一次查询交流与直流两侧的睿频与最高频率设置（合并所有异构核心效率类）。</summary>
    internal static CpuPowerSourceSnapshot GetCpuPowerSourceSnapshot()
    {
        lock (CpuGate)
        {
            try
            {
                var scheme = GetActiveSchemeGuid();
                if (scheme.Length == 0)
                    return new(false, 0, 0, false, 0, 0);

                var queried = QueryCpuSettingsBatch(scheme, CpuQuerySettings);
                var boost = queried.GetValueOrDefault(PerfBoostMode);
                var freqList = ProcFreqMaxSettings
                    .Where(queried.ContainsKey)
                    .Select(k => queried[k])
                    .ToArray();
                var activeClasses = ActiveEfficiencyClassCount;
                var freqSupported = freqList.Length > 0;
                var acFreq = freqSupported
                    ? ResolveEffectiveMaxFrequencyMhz(freqList.Select(x => x.Ac).ToArray(), activeClasses)
                    : 0;
                var dcFreq = freqSupported
                    ? ResolveEffectiveMaxFrequencyMhz(freqList.Select(x => x.Dc).ToArray(), activeClasses)
                    : 0;
                return new(
                    boost != null,
                    boost?.Ac ?? 0,
                    boost?.Dc ?? 0,
                    freqSupported,
                    acFreq,
                    dcFreq);
            }
            catch
            {
                return new(false, 0, 0, false, 0, 0);
            }
        }
    }

    /// <summary>修改当前方案的睿频或最高频率；分供电保存时仅写入目标供电侧，applyBothPowerSources=true 时同时写入交直流（供游戏独立配置使用）。</summary>
    public static (bool Ok, string Message) ApplyCpuSetting(bool boost, int value, bool? onAc = null, bool applyBothPowerSources = false)
    {
        var separate = !applyBothPowerSources && SettingsService.Current.SeparatePowerProfiles;
        var targetOnAc = onAc ?? PowerProfileService.OnAc;
        if (boost ? value != 0 && value != 2 : value != 0 && (value < 1000 || value > 5000 || value % 100 != 0))
            return (false, boost ? "睿频模式只允许 0 或 2，未修改设置" : "最高频率只允许 0（不限制）或 1000–5000 MHz（步长 100），未修改设置");

        var writeAc = !separate || targetOnAc;
        var writeDc = !separate || !targetOnAc;
        var source = separate ? (targetOnAc ? "插电" : "电池") : "交流及直流";
        return ApplyCpuSettingCore(boost, writeAc ? value : null, writeDc ? value : null, source);
    }

    /// <summary>按交流/直流各自的原值恢复睿频或最高频率（允许恢复非 0/2 的 OEM 原生睿频档位，避免退出游戏后残留覆盖）。</summary>
    internal static (bool Ok, string Message) ApplyCpuSettingPerSource(bool boost, int acValue, int dcValue)
    {
        if (!boost)
        {
            if ((acValue < 0 || acValue > 10000) || (dcValue < 0 || dcValue > 10000))
                return (false, "恢复频率值超出允许范围，未修改设置");
        }
        return ApplyCpuSettingCore(boost, acValue, dcValue, "交流及直流");
    }

    private static (bool Ok, string Message) ApplyCpuSettingCore(bool boost, int? acValue, int? dcValue, string sourceLabel)
    {
        if (acValue is null && dcValue is null)
            return (true, "无需修改 CPU 设置");

        lock (CpuGate)
        {
            var scheme = "";
            var settingKeys = boost ? new[] { PerfBoostMode } : ProcFreqMaxSettings;
            var originals = new Dictionary<string, CpuSetting>(StringComparer.OrdinalIgnoreCase);
            var attempted = new List<(string Key, bool Ac, bool Dc)>();
            try
            {
                scheme = GetActiveSchemeGuid();
                if (scheme.Length == 0) return (false, "无法确定当前电源方案 GUID，未修改设置");
                var queried = QueryCpuSettingsBatch(scheme, settingKeys);
                foreach (var key in settingKeys)
                {
                    if (queried.TryGetValue(key, out var item))
                        originals[key] = item;
                }
                if (originals.Count == 0)
                    return (false, "当前设备不支持该 CPU 设置或无法读取交流/直流旧值，未修改设置");

                foreach (var item in originals.Values)
                {
                    if (acValue is { } ac && !IsCpuValueAllowed(item.Details, boost, ac))
                        return (false, "该 CPU 设置的可用范围无法确认或不包含请求值，未修改设置");
                    if (dcValue is { } dc && !IsCpuValueAllowed(item.Details, boost, dc))
                        return (false, "该 CPU 设置的可用范围无法确认或不包含请求值，未修改设置");
                }

                // 命令超时也可能已写入，因此从尝试写入起就纳入恢复范围。
                foreach (var (key, orig) in originals)
                {
                    var wroteAc = false;
                    if (acValue is { } ac && orig.Ac != ac)
                    {
                        wroteAc = true;
                        attempted.Add((key, true, false));
                        SetCpuValue(scheme, key, false, ac);
                    }
                    if (dcValue is { } dc && orig.Dc != dc)
                    {
                        if (wroteAc) attempted[^1] = (key, true, true);
                        else attempted.Add((key, false, true));
                        SetCpuValue(scheme, key, true, dc);
                    }
                }

                if (attempted.Count > 0)
                {
                    ActivateCpuScheme(scheme);
                    var verified = QueryCpuSettingsBatch(scheme, originals.Keys.ToArray());
                    foreach (var (key, wroteAc, wroteDc) in attempted)
                    {
                        if (!verified.TryGetValue(key, out var actual)
                            || (wroteAc && acValue is { } ac && actual.Ac != ac)
                            || (wroteDc && dcValue is { } dc && actual.Dc != dc))
                            throw new InvalidOperationException("目标供电设置读回验证失败");
                    }
                }

                var displayVal = acValue ?? dcValue ?? 0;
                if (boost)
                    return (true, $"已应用睿频模式 {displayVal}（{sourceLabel}）");
                var classSuffix = originals.Count > 1 ? $"，已同步 {originals.Count} 组核心效率类" : "";
                return (true, displayVal == 0
                    ? $"已取消最高频率限制（{sourceLabel}{classSuffix}）"
                    : $"已将最高频率设为 {displayVal} MHz（{sourceLabel}{classSuffix}）");
            }
            catch (Exception ex)
            {
                if (originals.Count == 0 || attempted.Count == 0)
                    return (false, "应用 CPU 设置失败，未修改设置：" + ex.Message);

                var failures = new List<string>();
                foreach (var (key, wroteAc, wroteDc) in attempted)
                {
                    var orig = originals[key];
                    if (wroteAc)
                    {
                        try { SetCpuValue(scheme, key, false, orig.Ac); }
                        catch (Exception restore) { failures.Add($"{key} 交流：" + restore.Message); }
                    }
                    if (wroteDc)
                    {
                        try { SetCpuValue(scheme, key, true, orig.Dc); }
                        catch (Exception restore) { failures.Add($"{key} 直流：" + restore.Message); }
                    }
                }
                try { ActivateCpuScheme(scheme); }
                catch (Exception restore) { failures.Add("激活方案：" + restore.Message); }
                try
                {
                    var restored = QueryCpuSettingsBatch(scheme, originals.Keys.ToArray());
                    foreach (var (key, orig) in originals)
                    {
                        if (!restored.TryGetValue(key, out var cur) || cur.Ac != orig.Ac || cur.Dc != orig.Dc)
                            failures.Add($"{key} 交流/直流旧值读回验证失败");
                    }
                }
                catch (Exception restore) { failures.Add("恢复验证：" + restore.Message); }
                return (false, "应用 CPU 设置失败：" + ex.Message + (failures.Count == 0
                    ? "；恢复成功，已恢复原交流/直流设置并重新激活方案"
                    : "；恢复失败或无法确认恢复成功：" + string.Join("；", failures)));
            }
        }
    }

    private static string GetActiveSchemeGuid() => EnergySaverService.ReadActiveScheme()?.ToString("D") ?? "";

    private static Dictionary<string, CpuSetting> QueryCpuSettingsBatch(string scheme, IReadOnlyList<string> settings)
    {
        var result = new Dictionary<string, CpuSetting>(StringComparer.OrdinalIgnoreCase);
        var (code, output, _) = Run("powercfg.exe", "/qh", scheme, SubProcessor);
        if (code == 0 && output.Length > 0)
        {
            var lines = output.Split('\n');
            foreach (var setting in settings)
            {
                if (ParseCpuSettingFromLines(lines, setting) is { } parsed)
                    result[setting] = parsed;
            }
            if (result.Count > 0) return result;
        }
        foreach (var setting in settings)
        {
            if (QueryCpuSetting(scheme, setting) is { } parsed)
                result[setting] = parsed;
        }
        return result;
    }

    private static CpuSetting? ParseCpuSettingFromLines(string[] lines, string setting)
    {
        var start = Array.FindIndex(lines, line => line.Contains(setting, StringComparison.OrdinalIgnoreCase));
        if (start < 0) return null;
        var details = string.Join("\n", lines.Skip(start + 1).TakeWhile(line => !Regex.IsMatch(line, GuidPattern)));
        if (!TryCpuIndex(details, @"当前交流(?:电源)?设置索引|Current\s+AC\s+Power\s+Setting\s+Index", out var ac)
            || !TryCpuIndex(details, @"当前直流(?:电源)?设置索引|Current\s+DC\s+Power\s+Setting\s+Index", out var dc))
            return null;
        return new(ac, dc, details);
    }

    private static CpuSetting? QueryCpuSetting(string scheme, string setting)
    {
        var (code, output, _) = Run("powercfg.exe", "/qh", scheme, SubProcessor, setting);
        if (code != 0) return null;
        return ParseCpuSettingFromLines(output.Split('\n'), setting);
    }

    private static bool TryCpuIndex(string text, string label, out int value)
    {
        var match = Regex.Match(text, @"(?:" + label + @")\s*[:：]\s*(?:0x([0-9a-f]+)|([0-9]+))",
            RegexOptions.IgnoreCase);
        value = 0;
        return match.Success && int.TryParse(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value,
            match.Groups[1].Success ? NumberStyles.HexNumber : NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
            && (value >= 0 || match.Groups[1].Value.Equals("ffffffff", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsCpuValueAllowed(string details, bool boost, int value)
    {
        if (boost)
        {
            foreach (Match match in Regex.Matches(details,
                @"(?:可能的?设置索引|Possible\s+Setting\s+Index)\s*[:：]\s*(?:0x)?([0-9a-f]+)", RegexOptions.IgnoreCase))
            {
                if (int.TryParse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var index)
                    && index == value) return true;
            }
            return false;
        }
        return TryCpuIndex(details, @"最小可能的?设置|Minimum\s+Possible\s+Setting", out var min)
            && TryCpuIndex(details, @"最大可能的?设置|Maximum\s+Possible\s+Setting", out var max)
            && TryCpuIndex(details, @"可能的?设置(?:增量|递增)|Possible\s+Settings?\s+Increment", out var increment)
            && increment > 0 && min <= value && (uint)value <= (uint)max && (value - min) % increment == 0;
    }

    private static void SetCpuValue(string scheme, string setting, bool dc, int value)
    {
        var (code, output, error) = Run("powercfg.exe", dc ? "/setdcvalueindex" : "/setacvalueindex",
            scheme, SubProcessor, setting, value.ToString(CultureInfo.InvariantCulture));
        if (code != 0) throw new InvalidOperationException(Reason(code, output, error));
    }

    private static void ActivateCpuScheme(string scheme)
    {
        var (code, output, error) = Run("powercfg.exe", "/setactive", scheme);
        if (code != 0) throw new InvalidOperationException(Reason(code, output, error));
    }

    private static readonly Guid EcoOverlayGuid = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    private static readonly Guid BalancedOverlayGuid = Guid.Empty;
    private static readonly Guid PerformanceOverlayGuid = new("ded574b5-45a0-4f42-8737-46345c09c238");

    // Windows 标准基础电源方案：部分掌机忽略 overlay 写入，只能回退到切换基础方案
    private static readonly Guid PowerSaverScheme = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    private static readonly Guid BalancedScheme = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid HighPerformanceScheme = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    private static readonly object SchemeCacheGate = new();
    private static string _activeScheme = "";
    private static long _activeSchemeTicks;

    /// <summary>读取当前基础电源方案 GUID（缓存 3 秒，避免磁贴刷新频繁启动 powercfg）</summary>
    private static string GetActiveSchemeCached()
    {
        lock (SchemeCacheGate)
        {
            var now = Environment.TickCount64;
            if (_activeScheme.Length > 0 && now - _activeSchemeTicks < 3000) return _activeScheme;
            _activeScheme = GetActiveSchemeGuid();
            _activeSchemeTicks = now;
            return _activeScheme;
        }
    }

    private static void InvalidateActiveSchemeCache()
    {
        lock (SchemeCacheGate)
        {
            _activeScheme = "";
            _activeSchemeTicks = 0;
        }
    }

    /// <summary>是否为厂商自定义（非 Windows 标准）的基础电源方案，例如掌机的「Silent」。</summary>
    private static bool IsVendorScheme(string guid) =>
        guid.Length > 0 && !IsStandardScheme(guid);

    /// <summary>按基础电源方案推断档位；无法识别（OEM 自定义方案）时返回 null。</summary>
    private static PerformanceLevel? ReadBaseSchemeLevel()
    {
        var scheme = GetActiveSchemeCached();
        if (scheme.Length == 0) return null;
        if (string.Equals(scheme, HighPerformanceScheme.ToString(), StringComparison.OrdinalIgnoreCase))
            return PerformanceLevel.Performance;
        if (string.Equals(scheme, PowerSaverScheme.ToString(), StringComparison.OrdinalIgnoreCase))
            return PerformanceLevel.Eco;
        if (string.Equals(scheme, BalancedScheme.ToString(), StringComparison.OrdinalIgnoreCase))
            return PerformanceLevel.Balanced;
        // 厂商自定义方案就是该机器的“日常/平衡”方案：overlay 不可用时按平衡展示。
        return IsVendorScheme(scheme) ? PerformanceLevel.Balanced : null;
    }


    // 获取接口直接写入调用方的 GUID 缓冲区，不返回分配的指针，无需 LocalFree。
    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerGetEffectiveOverlayScheme(out Guid effectiveOverlayGuid);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerSetActiveOverlayScheme(Guid overlaySchemeGuid);

    private const string GuidPattern = "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}";

    private static readonly object Gate = new();
    private static PerformanceState _cached = PerformanceState.Unknown;

    /// <summary>当前有效电源模式的快照（磁贴在 UI 线程只读缓存）</summary>
    public sealed record PerformanceState(PerformanceLevel Level, bool Available)
    {
        /// <summary>从未刷新过、不支持、未知模式或读取失败时的状态</summary>
        public static PerformanceState Unknown { get; } = new(PerformanceLevel.Balanced, false);

        public string Display => Available ? Level.Label() : "—";
    }

    /// <summary>上一次读取并缓存的电源状态（线程安全；UI 线程只读）</summary>
    public static PerformanceState Cached
    {
        get { lock (Gate) return _cached; }
    }

    private static void SetCached(PerformanceState state)
    {
        lock (Gate) _cached = state;
    }

    /// <summary>档位中文名</summary>
    public static string Label(this PerformanceLevel level) => level switch
    {
        PerformanceLevel.Eco => "最佳能效",
        PerformanceLevel.Balanced => "平衡",
        PerformanceLevel.Performance => "最佳性能",
        _ => "未知"
    };

    /// <summary>
    /// 后台刷新缓存（磁贴显示上次结果；首次运行/切回主页时调用）。
    /// 内部 Task.Run，不阻塞 UI 线程。
    /// </summary>
    public static async Task<PerformanceState> RefreshCacheAsync()
    {
        var state = await Task.Run(GetState).ConfigureAwait(false);
        SetCached(state);
        return state;
    }

    /// <summary>读取当前有效 overlay；overlay 为平衡或不可用时用基础电源方案兜底推断。</summary>
    public static PerformanceState GetState()
    {
        try
        {
            var ret = PowerGetEffectiveOverlayScheme(out var guid);
            if (ret == 0)
            {
                if (guid == EcoOverlayGuid) return new(PerformanceLevel.Eco, true);
                if (guid == PerformanceOverlayGuid) return new(PerformanceLevel.Performance, true);
            }
            // 平衡 overlay：部分掌机（如 MSI Claw）会忽略 overlay 写入，实际档位由基础方案决定。
            // 厂商自定义方案（如 Silent）也按平衡处理，避免读回空 GUID 时被判成未知而失败。
            var baseLevel = ReadBaseSchemeLevel();
            if (ret == 0 && guid == BalancedOverlayGuid)
                return new(baseLevel ?? PerformanceLevel.Balanced, true);
            return baseLevel is { } fallback
                ? new(fallback, true)
                : PerformanceState.Unknown;
        }
        catch
        {
            return PerformanceState.Unknown;
        }
    }

    /// <summary>读取失败的诊断信息：返回原始错误码和读到的 overlay GUID，便于定位 OEM 自定义档位</summary>
    public static string DescribeOverlay()
    {
        try
        {
            var ret = PowerGetEffectiveOverlayScheme(out var guid);
            return $"PowerGetEffectiveOverlayScheme ret={ret} guid={guid}";
        }
        catch (Exception ex)
        {
            return "PowerGetEffectiveOverlayScheme 异常：" + ex.Message;
        }
    }

    /// <summary>设置电源模式：优先写 Windows overlay，读回不一致时回退为切换基础电源方案。</summary>
    public static (bool Ok, string Message) ApplyLevel(PerformanceLevel level)
    {
        if (level != PerformanceLevel.Eco && level != PerformanceLevel.Balanced && level != PerformanceLevel.Performance)
            return (false, "未知性能档位，未修改设置");

        try
        {
            var current = GetState();
            SetCached(current);

            var guid = level switch
            {
                PerformanceLevel.Eco => EcoOverlayGuid,
                PerformanceLevel.Balanced => BalancedOverlayGuid,
                _ => PerformanceOverlayGuid
            };
            var code = PowerSetActiveOverlayScheme(guid);
            // 部分掌机的 overlay 写入由 OEM 服务异步接管，稍等再读回，避免刚写完读到旧值
            Thread.Sleep(180);
            var actual = GetState();
            SetCached(actual);
            if (code == 0 && actual.Level == level)
                return (true, $"已应用「{level.Label()}」电源模式");

            // 平衡档在厂商方案机器上以基础方案为准：OEM 服务可能把 overlay 改回其它档，
            // 只要基础方案仍是该机的日常方案（厂商方案或标准平衡），就认为平衡已生效。
            if (code == 0 && level == PerformanceLevel.Balanced && IsVendorScheme(GetActiveSchemeCached()))
            {
                var restored = new PerformanceState(PerformanceLevel.Balanced, true);
                SetCached(restored);
                DebugLog.Write($"[电源模式] 厂商方案机器按基础方案判定平衡：{DescribeOverlay()} 基础方案={GetActiveSchemeCached()}");
                return (true, "已应用「平衡」（此设备以厂商电源方案为准）");
            }

            DebugLog.Write(code == 0
                ? $"[电源模式] 读回不一致：请求={level} 实际={actual.Level} {DescribeOverlay()} 基础方案={GetActiveSchemeCached()}"
                : $"[电源模式] 写入失败 code={code} 目标={guid} 基础方案={GetActiveSchemeCached()}");

            // 回退：MSI Claw 等掌机会忽略 Windows 电源模式滑块，改为切换基础电源方案
            var fallback = ApplyBaseScheme(level);
            DebugLog.Write($"[电源模式] 回退基础方案：{fallback.Ok} {fallback.Message}");
            var after = GetState();
            SetCached(after);
            if (fallback.Ok && after.Level == level)
                return (true, $"已应用「{level.Label()}」（此设备不支持 Windows 电源模式滑块，已切换电源方案：{fallback.Message}）");

            var detail = fallback.Ok
                ? $"切换电源方案后仍读回「{after.Level.Label()}」"
                : fallback.Message;
            return (false, (code == 0
                ? $"电源模式读回验证失败：请求「{level.Label()}」，当前有效模式为「{actual.Level.Label()}」；"
                : $"应用「{level.Label()}」失败：Windows 返回错误代码 {code}；") + detail);
        }
        catch (Exception ex)
        {
            SetCached(PerformanceState.Unknown);
            return (false, "应用性能档位失败（系统可能不支持电源模式 API）：" + ex.Message);
        }
    }

    internal readonly record struct TemporaryOverlay(Guid Previous, Guid Applied);

    internal static TemporaryOverlay? ApplyTemporaryOverlay(PerformanceLevel level)
    {
        try
        {
            if (PowerGetEffectiveOverlayScheme(out var previous) != 0) return null;
            var desired = level switch
            {
                PerformanceLevel.Eco => EcoOverlayGuid,
                PerformanceLevel.Balanced => BalancedOverlayGuid,
                PerformanceLevel.Performance => PerformanceOverlayGuid,
                _ => previous
            };
            if (desired == previous) return new(previous, desired);
            if (PowerSetActiveOverlayScheme(desired) != 0) return null;
            SetCached(GetState());
            return new(previous, desired);
        }
        catch { return null; }
    }

    internal static void RestoreTemporaryOverlay(TemporaryOverlay overlay)
    {
        try
        {
            if (overlay.Previous != overlay.Applied && PowerGetEffectiveOverlayScheme(out var current) == 0 && current == overlay.Applied)
            {
                PowerSetActiveOverlayScheme(overlay.Previous);
                SetCached(GetState());
            }
        }
        catch { /* Windows or the device driver may have already reset the setting. */ }
    }

    /// <summary>把基础电源方案切到标准档位（overlay 被 OEM 忽略时的回退）。</summary>
    private static (bool Ok, string Message) ApplyBaseScheme(PerformanceLevel level)
    {
        Guid target;
        string name;
        if (level == PerformanceLevel.Balanced)
        {
            target = ResolveBalancedScheme();
            name = "平衡";
        }
        else if (level == PerformanceLevel.Eco)
        {
            target = PowerSaverScheme;
            name = "节能";
        }
        else
        {
            target = HighPerformanceScheme;
            name = "高性能";
        }
        if (target == Guid.Empty) return (false, "无法确定可用的平衡电源方案");
        DebugLog.Write($"[电源模式] 回退基础方案：{level} -> {target}（{name}）");
        var (code, output, error) = Run("powercfg.exe", "/setactive", target.ToString());
        if (code != 0) return (false, "切换电源方案失败：" + Reason(code, output, error));
        InvalidateActiveSchemeCache();
        var active = GetActiveSchemeCached();
        if (!string.Equals(active, target.ToString(), StringComparison.OrdinalIgnoreCase))
            return (false, $"切换电源方案后读回不一致：{active}");
        return (true, name);
    }

    /// <summary>启动时记录原始基础电源方案；标准方案不记录（避免把回退结果当成原始方案）。</summary>
    public static void RememberBaseScheme()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(SettingsService.Current.PowerModeBaseScheme)) return;
            var active = GetActiveSchemeGuid();
            if (active.Length == 0 || IsStandardScheme(active)) return;
            SettingsService.Update(s => s.PowerModeBaseScheme = active);
            DebugLog.Write("[电源模式] 记录原始基础方案：" + active);
        }
        catch (Exception ex)
        {
            DebugLog.Write("[电源模式] 记录原始基础方案失败：" + ex.Message);
        }
    }

    /// <summary>掌机上标准“平衡”方案可能不存在，优先用记录的/枚举到的 OEM 原始方案。</summary>
    private static Guid ResolveBalancedScheme()
    {
        var saved = SettingsService.Current.PowerModeBaseScheme;
        if (Guid.TryParse(saved, out var savedGuid) && !IsStandardScheme(saved)) return savedGuid;
        // 当前正运行厂商方案时直接切回它，避免退到标准平衡后丢失 OEM 调校。
        var active = GetActiveSchemeCached();
        if (Guid.TryParse(active, out var activeGuid) && IsVendorScheme(active))
        {
            SettingsService.Update(s => s.PowerModeBaseScheme = active);
            return activeGuid;
        }
        if (FindOemScheme() is { } oem)
        {
            SettingsService.Update(s => s.PowerModeBaseScheme = oem.ToString());
            return oem;
        }
        return BalancedScheme;
    }

    /// <summary>从 powercfg /list 里找第一个非 Windows 标准方案的 OEM 方案。</summary>
    private static Guid? FindOemScheme()
    {
        try
        {
            var (code, output, _) = Run("powercfg.exe", "/list");
            if (code != 0) return null;
            foreach (Match match in Regex.Matches(output, GuidPattern))
            {
                if (IsStandardScheme(match.Value)) continue;
                if (Guid.TryParse(match.Value, out var guid)) return guid;
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write("[电源模式] 枚举基础方案失败：" + ex.Message);
        }
        return null;
    }

    private static bool IsStandardScheme(string guid) =>
        string.Equals(guid, BalancedScheme.ToString(), StringComparison.OrdinalIgnoreCase)
        || string.Equals(guid, HighPerformanceScheme.ToString(), StringComparison.OrdinalIgnoreCase)
        || string.Equals(guid, PowerSaverScheme.ToString(), StringComparison.OrdinalIgnoreCase)
        || string.Equals(guid, EcoOverlayGuid.ToString(), StringComparison.OrdinalIgnoreCase)
        || string.Equals(guid, PerformanceOverlayGuid.ToString(), StringComparison.OrdinalIgnoreCase);

    /// <summary>把 powercfg 的原始错误压成一行中文提示（空输出时给退出码）</summary>
    private static string Reason(int code, string output, string error)
    {
        var text = string.IsNullOrWhiteSpace(error) ? output : error;
        var line = text.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.Length > 0);
        return string.IsNullOrEmpty(line) ? $"powercfg 返回错误代码 {code}" : line;
    }

    private static readonly Encoding ConsoleEncoding = CreateConsoleEncoding();

    /// <summary>powercfg 控制台输出用系统 OEM 代码页（中文 Windows 为 936），否则方案名会乱码</summary>
    private static Encoding CreateConsoleEncoding()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        catch
        {
            return Encoding.UTF8;
        }
    }

    /// <summary>同步执行 powercfg 并读取输出（后台线程调用；超时/启动失败转成错误码，不抛）</summary>
    private static (int Code, string Output, string Error) Run(string fileName, params string[] args)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = ConsoleEncoding,
            StandardErrorEncoding = ConsoleEncoding
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        try
        {
            using var process = Process.Start(psi);
            if (process == null) return (-1, "", "无法启动 powercfg.exe");
            var timer = Stopwatch.StartNew();
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            var streams = Task.WhenAll(output, error);
            if (!process.WaitForExit(15000)
                || !streams.Wait((int)Math.Max(0, 15000 - timer.ElapsedMilliseconds)))
            {
                try { process.Kill(true); } catch { }
                return (-1, output.IsCompletedSuccessfully ? output.Result : "", "powercfg 执行超时");
            }
            return (process.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
        }
        catch (Exception ex)
        {
            return (-1, "", "无法执行 powercfg：" + ex.Message);
        }
    }
}
