using System.Runtime.InteropServices;
using GameLocker.Models;

namespace GameLocker.Services;

/// <summary>
/// 性能面板可共用一套参数，或按供电方式分别保存，在插拔电源时后台重新应用。
/// 取值约定：-1 表示尚未保存过该项，应用时跳过，避免首次使用就覆盖系统现状。
/// </summary>
internal static class PowerProfileService
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    private static bool _lastKnownOnAc = true;
    private static volatile bool _gameOverrideActive;
    private static volatile int _activeGamePl1Override;
    private static readonly SemaphoreSlim ApplyGate = new(1, 1);

    internal static bool IsGameOverrideActive => _gameOverrideActive;
    internal static int ActiveGamePl1Override => _activeGamePl1Override;

    /// <summary>未知状态返回 null，恢复期间不把 ACLineStatus=255 误判为电池。</summary>
    public static bool? ReadOnAc()
    {
        try
        {
            if (GetSystemPowerStatus(out var status) && status.ACLineStatus <= 1)
            {
                _lastKnownOnAc = status.ACLineStatus == 1;
                return _lastKnownOnAc;
            }
        }
        catch { }
        return null;
    }

    public static bool OnAc => ReadOnAc() ?? _lastKnownOnAc;

    /// <summary>启动/登录任务写功耗前，先按实际供电选择已保存目标，避免用上次关机时的另一套值。</summary>
    public static void SynchronizeSavedCpuTarget()
    {
        var onAc = ReadOnAc();
        var settings = SettingsService.Current;
        if (onAc is null || !settings.SeparatePowerProfiles || !settings.CpuPowerTakeover) return;
        var profile = (onAc.Value ? settings.AcProfile : settings.BatteryProfile).Copy();
        if (!profile.CpuPowerEnabled || profile.CpuPowerPl1 <= 0) return;
        SettingsService.Update(s =>
        {
            if (!s.CpuPowerTakeover) return;
            s.CpuPowerPl1 = profile.CpuPowerPl1;
            s.CpuPowerPl2 = profile.CpuPowerPl2;
            s.CpuPowerFppt = profile.CpuPowerFppt;
        });
    }

    /// <summary>当前供电方式对应的那套参数</summary>
    public static PowerProfile Active => !SettingsService.Current.SeparatePowerProfiles
        ? SettingsService.Current.SharedProfile
        : OnAc ? SettingsService.Current.AcProfile : SettingsService.Current.BatteryProfile;

    public static void SetSeparateProfiles(bool enabled)
    {
        if (enabled == SettingsService.Current.SeparatePowerProfiles) return;
        var current = Active.Copy();
        SettingsService.Update(s =>
        {
            if (enabled)
            {
                s.AcProfile = current.Copy();
                s.BatteryProfile = current.Copy();
            }
            else s.SharedProfile = current;
            s.SeparatePowerProfiles = enabled;
        });
    }

    /// <summary>把面板当前显示的全部参数保存到当前供电方式的配置里</summary>
    public static void CaptureFromPanel(
        int powerMode, int frameFps, bool cpuPowerEnabled,
        int pl1, int pl2, int fppt, int boost, int frequencyMhz,
        GameCoreMode coreMode, bool coreModeCaptured, int coreSelection)
    {
        var onAc = OnAc;
        SettingsService.Update(s =>
        {
            var p = !s.SeparatePowerProfiles ? s.SharedProfile : onAc ? s.AcProfile : s.BatteryProfile;
            p.PowerMode = powerMode;
            p.FrameLimitFps = frameFps;
            p.CpuPowerEnabled = cpuPowerEnabled;
            p.CpuPowerPl1 = pl1;
            p.CpuPowerPl2 = pl2;
            p.CpuPowerFppt = fppt;
            p.Boost = boost;
            p.MaxFrequencyMhz = frequencyMhz;
            p.CoreMode = coreMode;
            p.CoreModeCaptured = coreModeCaptured;
            p.CoreSelection = coreSelection;
        });
    }

    /// <summary>插拔电源后按新的供电方式重新应用参数；返回本次实际应用的项，供日志定位</summary>
    public static async Task<string> ApplyActiveAsync()
    {
        await ApplyGate.WaitAsync();
        try { return await ApplyActiveCoreAsync(); }
        finally { ApplyGate.Release(); }
    }

    private static async Task<string> ApplyActiveCoreAsync()
    {
        if (_gameOverrideActive) return "游戏独立配置运行中，已跳过系统供电切换";
        var detected = ReadOnAc();
        if (detected is null) return "供电状态暂不可用，等待重试";
        var onAc = detected.Value;
        var settings = SettingsService.Current;
        var profile = (!settings.SeparatePowerProfiles ? settings.SharedProfile
            : onAc ? settings.AcProfile : settings.BatteryProfile).Copy();
        if (!HasAny(profile)) return "该供电方式尚未保存性能参数";
        var applied = new List<string>();

        await Task.Run(() =>
        {
            // 1) Windows 电源模式
            if (profile.PowerMode is >= 0 and <= 2)
            {
                var (ok, message) = PerformanceService.ApplyLevel((PerformanceLevel)profile.PowerMode);
                applied.Add(ok ? "电源模式" : $"电源模式失败({message})");
            }

            // 2) 全局锁帧
            if (profile.FrameLimitFps >= 0)
            {
                var state = FrameLimitService.Read();
                if (state.Supported)
                {
                    var (ok, message) = FrameLimitService.Apply(state, profile.FrameLimitFps, persistProfile: false);
                    applied.Add(ok ? $"锁帧{profile.FrameLimitFps}" : $"锁帧失败({message})");
                }
                else applied.Add($"锁帧不可用({state.Message})");
            }

            // 3) CPU 功耗：先把目标写成“已保存值”，再交给助手或登录任务静默写回硬件
            if (profile.CpuPowerEnabled && profile.CpuPowerPl1 > 0 && SettingsService.Current.CpuPowerTakeover)
            {
                SettingsService.Update(s =>
                {
                    if (!s.CpuPowerTakeover) return;
                    s.CpuPowerPl1 = profile.CpuPowerPl1;
                    s.CpuPowerPl2 = profile.CpuPowerPl2;
                    s.CpuPowerFppt = profile.CpuPowerFppt;
                });
                DebugLog.Write($"[供电] {(onAc ? "插电" : "电池")}功耗目标 PL1={profile.CpuPowerPl1} PL2={profile.CpuPowerPl2} FPPT={profile.CpuPowerFppt}");
                CpuPowerAutoApply.ReapplyIfActive();
                applied.Add($"CPU功耗请求{profile.CpuPowerPl1}/{profile.CpuPowerPl2}W");
            }

            // 4) 睿频 / 最高频率
            if (profile.Boost is 0 or 2)
            {
                var (ok, message) = PerformanceService.ApplyCpuSetting(true, profile.Boost, onAc);
                applied.Add(ok ? "睿频" : $"睿频失败({message})");
            }
            if (profile.MaxFrequencyMhz >= 0)
            {
                var (ok, message) = PerformanceService.ApplyCpuSetting(false, profile.MaxFrequencyMhz, onAc);
                applied.Add(ok ? "最高频率" : $"频率失败({message})");
            }

            if (profile.CoreSelection >= 0 || profile.CoreModeCaptured)
            {
                var count = profile.CoreSelection >= GameCpuService.Topology.CoreCount ? 0 : profile.CoreSelection;
                if (profile.CoreSelection >= 0) SettingsService.Update(s => s.GameCoreCount = count);
                if (profile.CoreModeCaptured) SettingsService.Update(s => s.GameCoreMode = profile.CoreMode);
                var result = GameCpuService.Configure(SettingsService.Current.GameCoreCount,
                    SettingsService.Current.GameCoreMode);
                applied.Add(result.Ok ? "CPU 核心" : $"CPU 核心失败({result.Message})");
            }
        });

        var detail = string.Join("、", applied);
        DebugLog.Write($"[供电] 切换为{(onAc ? "插电" : "电池")}，已应用：{detail}");
        return detail;
    }

    private static bool HasAny(PowerProfile p) =>
        p.PowerMode >= 0 || p.FrameLimitFps >= 0
        || (p.CpuPowerEnabled && p.CpuPowerPl1 > 0)
        || p.Boost >= 0 || p.MaxFrequencyMhz >= 0 || p.CoreModeCaptured || p.CoreSelection >= 0;

    internal sealed class GamePerformanceSnapshot
    {
        public PerformanceService.TemporaryOverlay? PowerOverlay { get; set; }
        public bool FrameLimitChanged { get; set; }
        public int PreviousFrameLimitFps { get; set; }
        public bool CpuPowerChanged { get; set; }
        public double[] PreviousCpuPowerWatts { get; set; } = [];
        public bool BoostChanged { get; set; }
        public int PreviousAcBoostMode { get; set; }
        public int PreviousDcBoostMode { get; set; }
        public bool FrequencyChanged { get; set; }
        public int PreviousAcMaxFrequencyMhz { get; set; }
        public int PreviousDcMaxFrequencyMhz { get; set; }
        public bool OnAcWhenApplied { get; set; } = true;
        public bool CoreChanged { get; set; }
        public int PreviousCoreCount { get; set; }
        public GameCoreMode PreviousCoreMode { get; set; }
    }

    /// <summary>
    /// 以安全顺序写入功耗上限（先抬高大索引、再降低小索引），确保任何中间状态均满足 PL1 ≤ PL2 ≤ FPPT。
    /// </summary>
    internal static (bool Ok, string Message) ApplyPowerLimitsSync(
        (int Index, double Watts)[] targets, double[] current)
    {
        if (targets.Length == 0) return (true, "");
        var raises = targets.Where(t => t.Watts > current[t.Index] + 0.05).OrderByDescending(t => t.Index).ToArray();
        var unchanged = targets.Where(t => Math.Abs(t.Watts - current[t.Index]) <= 0.05).OrderByDescending(t => t.Index).ToArray();
        var lowers = targets.Where(t => t.Watts < current[t.Index] - 0.05).OrderBy(t => t.Index).ToArray();
        foreach (var (index, watts) in raises.Concat(unchanged).Concat(lowers))
        {
            var result = CpuPowerService.Apply(index, watts);
            if (!result.Ok) return (false, result.Message);
        }
        return (true, "");
    }

    /// <summary>
    /// 应用指定游戏的独立性能方案（不污染系统全局设置），返回可用于退出恢复的快照。
    /// 若传入 existingSnapshot，则保留最初的退出恢复快照并直接增量覆盖新参数。
    /// </summary>
    internal static async Task<GamePerformanceSnapshot> ApplyGameOverrideAsync(
        PowerProfile gameProfile,
        GamePerformanceSnapshot? existingSnapshot = null)
    {
        var copy = gameProfile.Copy();
        await ApplyGate.WaitAsync();
        try
        {
            _gameOverrideActive = true;
            return await Task.Run(() => ApplyGameOverrideCore(copy, existingSnapshot));
        }
        finally { ApplyGate.Release(); }
    }

    private static GamePerformanceSnapshot ApplyGameOverrideCore(PowerProfile profile, GamePerformanceSnapshot? existing)
    {
        var snapshot = existing ?? new GamePerformanceSnapshot { OnAcWhenApplied = OnAc };
        var onAc = OnAc;
        var applied = new List<string>();

        // 1) 电源模式
        if (profile.PowerMode is >= 0 and <= 2)
        {
            if (snapshot.PowerOverlay is { } oldOverlay)
            {
                PerformanceService.RestoreTemporaryOverlay(oldOverlay);
                snapshot.PowerOverlay = null;
            }
            var overlay = PerformanceService.ApplyTemporaryOverlay((PerformanceLevel)profile.PowerMode);
            if (overlay is not null)
            {
                snapshot.PowerOverlay = overlay;
                applied.Add($"电源模式{(PerformanceLevel)profile.PowerMode}");
            }
        }

        // 2) 全局锁帧（不写全局设置）
        if (profile.FrameLimitFps >= 0)
        {
            var state = FrameLimitService.Read();
            if (state.Supported)
            {
                if (!snapshot.FrameLimitChanged)
                {
                    snapshot.PreviousFrameLimitFps = state.Fps;
                    snapshot.FrameLimitChanged = true;
                }
                if (state.Fps != profile.FrameLimitFps || (profile.FrameLimitFps > 0 && state.Backend == "RTSS"))
                {
                    var (ok, msg) = FrameLimitService.Apply(state, profile.FrameLimitFps, persistProfile: false);
                    applied.Add(ok ? $"锁帧{profile.FrameLimitFps}" : $"锁帧失败({msg})");
                }
            }
        }

        // 3) CPU 功耗（不覆盖全局 SettingsService.CpuPowerPl*，仅在当前已启用功耗接管时临时调整）
        if (profile.CpuPowerEnabled && profile.CpuPowerPl1 > 0)
        {
            var power = CpuPowerService.Read();
            if (power.Enabled && power.Limits.Length > 0)
            {
                var currentWatts = power.Limits.Select(l => l.Watts).ToArray();
                if (!snapshot.CpuPowerChanged)
                {
                    snapshot.PreviousCpuPowerWatts = currentWatts;
                    snapshot.CpuPowerChanged = true;
                }
                var desired = new double[power.Limits.Length];
                desired[0] = Math.Clamp(profile.CpuPowerPl1, power.Limits[0].Minimum, power.Limits[0].Maximum);
                if (desired.Length > 1)
                {
                    var p2 = profile.CpuPowerPl2 > 0 ? profile.CpuPowerPl2 : desired[0];
                    desired[1] = Math.Clamp(Math.Max(desired[0], p2), power.Limits[1].Minimum, power.Limits[1].Maximum);
                }
                if (desired.Length > 2)
                {
                    var fp = profile.CpuPowerFppt > 0 ? profile.CpuPowerFppt : desired[1];
                    desired[2] = Math.Clamp(Math.Max(desired[1], fp), power.Limits[2].Minimum, power.Limits[2].Maximum);
                }
                var targets = Enumerable.Range(0, power.Limits.Length)
                    .Where(i => power.Limits[i].Writable && Math.Abs(desired[i] - currentWatts[i]) > 0.05)
                    .Select(i => (Index: i, Watts: desired[i]))
                    .ToArray();
                if (targets.Length > 0)
                {
                    var (ok, msg) = ApplyPowerLimitsSync(targets, currentWatts);
                    if (ok) _activeGamePl1Override = (int)Math.Round(desired[0]);
                    applied.Add(ok ? $"功耗{desired[0]:0}W" : $"功耗失败({msg})");
                }
                else
                {
                    _activeGamePl1Override = (int)Math.Round(desired[0]);
                }
            }
        }
        else if (snapshot.CpuPowerChanged && snapshot.PreviousCpuPowerWatts.Length > 0)
        {
            // 运行中在独立配置里关闭了功耗控制：立刻恢复进入游戏前的硬件功耗
            var power = CpuPowerService.Read();
            if (power.Enabled && power.Limits.Length > 0)
            {
                var currentWatts = power.Limits.Select(l => l.Watts).ToArray();
                var count = Math.Min(power.Limits.Length, snapshot.PreviousCpuPowerWatts.Length);
                var targets = Enumerable.Range(0, count)
                    .Where(i => power.Limits[i].Writable && Math.Abs(snapshot.PreviousCpuPowerWatts[i] - currentWatts[i]) > 0.05)
                    .Select(i => (Index: i, Watts: Math.Clamp(snapshot.PreviousCpuPowerWatts[i], power.Limits[i].Minimum, power.Limits[i].Maximum)))
                    .ToArray();
                if (targets.Length > 0)
                {
                    var (ok, msg) = ApplyPowerLimitsSync(targets, currentWatts);
                    applied.Add(ok ? "功耗恢复默认" : $"功耗恢复失败({msg})");
                }
            }
            snapshot.CpuPowerChanged = false;
            snapshot.PreviousCpuPowerWatts = [];
            _activeGamePl1Override = 0;
        }

        // 4) CPU 睿频与最高频率
        if (profile.Boost is 0 or 2 || profile.MaxFrequencyMhz >= 0)
        {
            var cpu = PerformanceService.GetCpuPowerSourceSnapshot();
            var currentBoost = onAc ? cpu.AcBoostMode : cpu.DcBoostMode;
            var currentFreq = onAc ? cpu.AcMaxFrequencyMhz : cpu.DcMaxFrequencyMhz;
            if (profile.Boost is 0 or 2 && cpu.BoostSupported)
            {
                if (!snapshot.BoostChanged)
                {
                    snapshot.PreviousAcBoostMode = cpu.AcBoostMode;
                    snapshot.PreviousDcBoostMode = cpu.DcBoostMode;
                    snapshot.BoostChanged = true;
                }
                if ((profile.Boost != 0) != (currentBoost != 0)
                    || (profile.Boost == 0 && (cpu.AcBoostMode != 0 || cpu.DcBoostMode != 0)))
                {
                    var (ok, msg) = PerformanceService.ApplyCpuSetting(true, profile.Boost, onAc, applyBothPowerSources: true);
                    applied.Add(ok ? (profile.Boost == 0 ? "关闭睿频" : "开启睿频") : $"睿频失败({msg})");
                }
            }
            if (profile.MaxFrequencyMhz >= 0 && cpu.FrequencySupported)
            {
                if (!snapshot.FrequencyChanged)
                {
                    snapshot.PreviousAcMaxFrequencyMhz = cpu.AcMaxFrequencyMhz;
                    snapshot.PreviousDcMaxFrequencyMhz = cpu.DcMaxFrequencyMhz;
                    snapshot.FrequencyChanged = true;
                }
                if (currentFreq != profile.MaxFrequencyMhz
                    || cpu.AcMaxFrequencyMhz != profile.MaxFrequencyMhz
                    || cpu.DcMaxFrequencyMhz != profile.MaxFrequencyMhz)
                {
                    var (ok, msg) = PerformanceService.ApplyCpuSetting(false, profile.MaxFrequencyMhz, onAc, applyBothPowerSources: true);
                    applied.Add(ok ? $"频率{profile.MaxFrequencyMhz}" : $"频率失败({msg})");
                }
            }
        }

        // 5) CPU 核心调度与核心选择（仅调 GameCpuService，不修改全局 SettingsService）
        if (profile.CoreSelection >= 0 || profile.CoreModeCaptured)
        {
            var topology = GameCpuService.Topology;
            if (topology.Supported)
            {
                var settings = SettingsService.Current;
                if (!snapshot.CoreChanged)
                {
                    snapshot.PreviousCoreCount = settings.GameCoreCount;
                    snapshot.PreviousCoreMode = settings.GameCoreMode;
                    snapshot.CoreChanged = true;
                }
                var count = profile.CoreSelection >= 0
                    ? (profile.CoreSelection >= topology.CoreCount ? 0 : profile.CoreSelection)
                    : settings.GameCoreCount;
                var mode = profile.CoreModeCaptured && topology.Hybrid ? profile.CoreMode : settings.GameCoreMode;
                var res = GameCpuService.Configure(count, mode);
                applied.Add(res.Ok ? "CPU核心" : $"CPU核心失败({res.Message})");
            }
        }

        if (applied.Count > 0)
            DebugLog.Write($"[游戏性能] 已应用独立方案：{string.Join("、", applied)}");
        return snapshot;
    }

    /// <summary>退出或切出游戏后，将系统性能参数还原回游戏启动前状态。</summary>
    internal static async Task RestoreGameOverrideAsync(GamePerformanceSnapshot snapshot)
    {
        var needReapplySystem = false;
        await ApplyGate.WaitAsync();
        try
        {
            await Task.Run(() => RestoreGameOverrideCore(snapshot));
            _activeGamePl1Override = 0;
            _gameOverrideActive = false;
            needReapplySystem = SettingsService.Current.SeparatePowerProfiles && OnAc != snapshot.OnAcWhenApplied;
        }
        finally { ApplyGate.Release(); }

        if (needReapplySystem)
            await ApplyActiveAsync();
    }

    private static void RestoreGameOverrideCore(GamePerformanceSnapshot snapshot)
    {
        var restored = new List<string>();
        var onAc = OnAc;

        if (snapshot.PowerOverlay is { } overlay)
        {
            PerformanceService.RestoreTemporaryOverlay(overlay);
            snapshot.PowerOverlay = null;
            restored.Add("电源模式");
        }

        if (snapshot.FrameLimitChanged)
        {
            var state = FrameLimitService.Read();
            if (state.Supported)
            {
                var (ok, _) = FrameLimitService.Apply(state, snapshot.PreviousFrameLimitFps, persistProfile: false);
                if (ok) restored.Add($"锁帧{snapshot.PreviousFrameLimitFps}");
            }
        }

        if (snapshot.CpuPowerChanged && snapshot.PreviousCpuPowerWatts.Length > 0)
        {
            var power = CpuPowerService.Read();
            if (power.Enabled && power.Limits.Length > 0)
            {
                var currentWatts = power.Limits.Select(l => l.Watts).ToArray();
                var count = Math.Min(power.Limits.Length, snapshot.PreviousCpuPowerWatts.Length);
                var targets = Enumerable.Range(0, count)
                    .Where(i => power.Limits[i].Writable && Math.Abs(snapshot.PreviousCpuPowerWatts[i] - currentWatts[i]) > 0.05)
                    .Select(i => (Index: i, Watts: Math.Clamp(snapshot.PreviousCpuPowerWatts[i], power.Limits[i].Minimum, power.Limits[i].Maximum)))
                    .ToArray();
                if (targets.Length > 0)
                {
                    var (ok, _) = ApplyPowerLimitsSync(targets, currentWatts);
                    if (ok) restored.Add("CPU功耗");
                }
            }
        }

        if (snapshot.BoostChanged)
        {
            var (ok, _) = PerformanceService.ApplyCpuSettingPerSource(true, snapshot.PreviousAcBoostMode, snapshot.PreviousDcBoostMode);
            if (ok) restored.Add("睿频");
        }

        if (snapshot.FrequencyChanged)
        {
            var (ok, _) = PerformanceService.ApplyCpuSettingPerSource(false, snapshot.PreviousAcMaxFrequencyMhz, snapshot.PreviousDcMaxFrequencyMhz);
            if (ok) restored.Add("最高频率");
        }

        if (snapshot.CoreChanged)
        {
            var res = GameCpuService.Configure(snapshot.PreviousCoreCount, snapshot.PreviousCoreMode);
            if (res.Ok) restored.Add("CPU核心");
        }

        if (restored.Count > 0)
            DebugLog.Write($"[游戏性能] 已还原系统方案：{string.Join("、", restored)}");
    }
}
