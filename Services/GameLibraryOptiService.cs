using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using GameLocker.Models;

namespace GameLocker.Services;

/// <summary>OptiScaler 游戏内悬浮菜单核心项（与游戏目录 OptiScaler.ini 实时双向同步）。</summary>
internal sealed class OptiMenuSettings
{
    // 超分引擎
    public string Upscaler { get; set; } = "auto";           // auto / dlss / ffx (自动映射 fsr31 或 ffx) / fsr4 / xess
    public string Fsr4Preset { get; set; } = "auto";         // auto / 0..5

    // 帧生成
    public bool FrameGenEnabled { get; set; }
    public string FgInput { get; set; } = "auto";            // auto / nofg / dlssg / nukems / nvngxfg / fsrfg / fsrfg30 / upscaler
    public string FgOutput { get; set; } = "auto";           // auto / nofg / fsrfg / xefg / nukems / nvngxfg / dlssg / dlssgwithnvngx
    public string FgMultiplier { get; set; } = "auto";       // auto / 1..5 (2X..6X)
    public bool OptiFgHudFix { get; set; } = true;

    // 锐化与缩放
    public bool OverrideSharpness { get; set; }
    public double Sharpness { get; set; } = 0.30;            // 0.00..1.00
    public bool CasEnabled { get; set; }
    public bool OutputScalingEnabled { get; set; }
    public double OutputScalingMultiplier { get; set; } = 1.00; // 0.50..2.00

    // 帧率、浮层与兼容
    public int FramerateLimit { get; set; }                  // 0=不限制，或 30/45/60/90/120...
    public bool ShowFps { get; set; }
    public string FpsOverlayPos { get; set; } = "auto";      // auto / 0..3
    public string FpsOverlayType { get; set; } = "auto";     // auto / 0..6
    public bool OverlayMenu { get; set; } = true;
    public bool DxgiSpoofing { get; set; } = true;
    public string MenuScale { get; set; } = "auto";          // auto / 0.75 / 1.0 / 1.25 / 1.5

    // INI 读取到的实时热键虚拟键码（默认 Insert / PageUp / PageDown / End）
    public ushort MenuShortcutVk { get; set; } = 0x2D;
    public ushort FpsShortcutVk { get; set; } = 0x21;
    public ushort FpsCycleShortcutVk { get; set; } = 0x22;
    public ushort FgShortcutVk { get; set; } = 0x23;

    public OptiMenuSettings Clone() => new()
    {
        Upscaler = Upscaler,
        Fsr4Preset = Fsr4Preset,
        FrameGenEnabled = FrameGenEnabled,
        FgInput = FgInput,
        FgOutput = FgOutput,
        FgMultiplier = FgMultiplier,
        OptiFgHudFix = OptiFgHudFix,
        OverrideSharpness = OverrideSharpness,
        Sharpness = Sharpness,
        CasEnabled = CasEnabled,
        OutputScalingEnabled = OutputScalingEnabled,
        OutputScalingMultiplier = OutputScalingMultiplier,
        FramerateLimit = FramerateLimit,
        ShowFps = ShowFps,
        FpsOverlayPos = FpsOverlayPos,
        FpsOverlayType = FpsOverlayType,
        OverlayMenu = OverlayMenu,
        DxgiSpoofing = DxgiSpoofing,
        MenuScale = MenuScale,
        MenuShortcutVk = MenuShortcutVk,
        FpsShortcutVk = FpsShortcutVk,
        FpsCycleShortcutVk = FpsCycleShortcutVk,
        FgShortcutVk = FgShortcutVk
    };
}

/// <summary>按游戏保存的 OptiScaler 组件设置（存于卡包卡片内嵌设置页）。</summary>
internal sealed class GameLibraryOptiConfig
{
    public string? TargetExePath { get; set; }
    public string Channel { get; set; } = "stable";          // stable / beta / zh / local
    public string VersionTag { get; set; } = "";             // "" = 最新版
    public string? LocalPackage { get; set; }
    public string DllName { get; set; } = "";                // "" = 自动
    public string Fsr4Files { get; set; } = "int8";          // int8 / fp8 / xmx
    public string Fsr4VersionTag { get; set; } = "";         // "" = 最新版
    public OptiMenuSettings Menu { get; set; } = new();

    public LaunchItem ToLaunchItem() => new()
    {
        OptiChannel = Channel,
        OptiVersionTag = VersionTag,
        OptiLocalPackage = LocalPackage,
        OptiDllName = DllName,
        OptiDx12Upscaler = Menu.Upscaler,
        OptiFsr4Preset = Menu.Fsr4Preset,
        OptiFsr4Files = Fsr4Files,
        OptiFsr4VersionTag = Fsr4VersionTag,
        OptiFrameGen = Menu.FrameGenEnabled,
        OptiFgInput = Menu.FgInput,
        OptiFgOutput = Menu.FgOutput,
        OptiFgMultiplier = Menu.FgMultiplier
    };
}

/// <summary>当前游戏的 OptiScaler 实时状态快照。</summary>
internal sealed class GameOptiState
{
    public GameLibraryOptiConfig Config { get; init; } = new();
    public string? ExePath { get; init; }
    public string GameDir { get; init; } = "";
    public string ExeName { get; init; } = "";
    public OptiScalerInspection? Inspection { get; init; }
    public bool IsInjected { get; init; }
    public bool IsGameRunning { get; init; }
    public string? BackupKey { get; init; }
    public string ActiveProxyDll { get; init; } = "";
    public string IniPath { get; init; } = "";
    public bool IniExists { get; init; }
    public string InstalledVersionShort { get; init; } = "";
    public string InstalledVersionFull { get; init; } = "";
    public string InstalledChannel { get; init; } = "";
    public string InstalledPackageLabel { get; init; } = "";
    public bool SupportsLiveUpscaler { get; init; }
    public bool HasFsr4Files { get; init; }
    public bool HasBuiltInFsr4 { get; init; }
    public string DeployedFsr4Variant { get; init; } = "";
    public OptiMenuSettings Menu { get; init; } = new();
    public OptiLiveUpscaler.Request? UpscalerRequest { get; set; }
    public OptiSwitchResult? UpscalerResult { get; set; }
    public OptiLiveUpscaler.Snapshot? CurrentUpscaler { get; set; }

    public string DisplayUpscaler
    {
        get
        {
            if (!IsGameRunning) return Menu.Upscaler;
            if (UpscalerRequest.HasValue && UpscalerResult == OptiSwitchResult.Pending)
                return Menu.Upscaler;
            if (SupportsLiveUpscaler && CurrentUpscaler is { Engine.Length: > 0 } live)
                return live.Engine;
            return Menu.Upscaler;
        }
    }

    public string DisplayPreset
    {
        get
        {
            if (IsGameRunning && UpscalerRequest.HasValue && UpscalerResult == OptiSwitchResult.Pending)
                return Menu.Fsr4Preset;
            if (IsGameRunning && SupportsLiveUpscaler && CurrentUpscaler is { Engine: "fsr4" } current)
                return current.Preset;
            return Menu.Fsr4Preset;
        }
    }

    public bool IsFsr4ReadyForConfig => GameLibraryOptiService.IsFsr4ReadyForConfig(
        Config, HasFsr4Files, HasBuiltInFsr4, DeployedFsr4Variant);

    public string? UpgradableProxy { get; init; }

    public bool HasBackup => !string.IsNullOrWhiteSpace(BackupKey);
    public bool HasExecutable => !string.IsNullOrWhiteSpace(ExePath) && File.Exists(ExePath);
}

/// <summary>游戏库 OptiScaler 卡包卡片服务：按游戏配置、自动定位主程序、一键注入/还原、OptiScaler.ini 实时双向同步与游戏热键下发。</summary>
internal static class GameLibraryOptiService
{
    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GameLocker", "game-library-opti.json");

    private static readonly object StoreLock = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static readonly string[] IgnoredExeKeywords =
    [
        "unins", "uninst", "crash", "report", "redist", "vcredist", "dxsetup", "dotnet",
        "easyanticheat", "eac_", "battleye", "beclient", "beservice", "unitycrashhandler",
        "ue4prereq", "ueprereq", "epicwebhelper", "cefprocess", "bootstrap", "updater",
        "patcher", "setup", "install", "helper", "telemetry", "steamerrorreporter",
        "activation", "cleanup", "benchmark", "configtool", "shader"
    ];

    public static readonly (string Value, string Label)[] MenuScaleOptions =
    [
        ("auto", "自动"),
        ("0.75", "75%"),
        ("1.0", "100%"),
        ("1.25", "125%"),
        ("1.5", "150%")
    ];

    public static readonly (string Value, string Label)[] FpsOverlayPosOptions =
    [
        ("auto", "默认 (左上)"),
        ("0", "左上角"),
        ("1", "右上角"),
        ("2", "左下角"),
        ("3", "右下角")
    ];

    public static readonly (string Value, string Label)[] FpsOverlayTypeOptions =
    [
        ("auto", "默认 (仅帧率)"),
        ("0", "仅帧率"),
        ("1", "简约"),
        ("2", "详细"),
        ("3", "详细 + 曲线"),
        ("4", "完整"),
        ("5", "完整 + 曲线"),
        ("6", "Reflex 延迟")
    ];

    public static readonly (string Value, string Label)[] FgInputOptions =
    [
        ("auto", "自动 (关闭)"),
        ("nofg", "关闭"),
        ("upscaler", "OptiFG (通用)"),
        ("dlssg", "DLSSG"),
        ("fsrfg", "FSRFG"),
        ("fsrfg30", "FSRFG 3.0"),
        ("nukems", "Nukem"),
        ("nvngxfg", "NvngxFG")
    ];

    public static readonly (string Value, string Label)[] FgOutputOptions =
    [
        ("auto", "自动 (关闭)"),
        ("nofg", "关闭"),
        ("fsrfg", "FSRFG (通用)"),
        ("xefg", "XeFG"),
        ("nukems", "Nukem"),
        ("nvngxfg", "NvngxFG"),
        ("dlssg", "DLSSG"),
        ("dlssgwithnvngx", "DLSSG+NvngxFG")
    ];

    public static readonly int[] FrameratePresets = [0, 30, 45, 60, 90, 120];

    // ---- 按游戏配置持久化 ----

    private static Dictionary<string, GameLibraryOptiConfig>? _cachedAll;
    private static string? _cachedStorePath;
    private static DateTime _cachedStoreWriteUtc;
    private static long _cachedStoreLength = -1;
    private static long _cachedCheckedAtMs;
    private const long StoreFastVerifyTtlMs = 5000;

    private static GameLibraryOptiConfig CloneConfig(GameLibraryOptiConfig src) => new()
    {
        TargetExePath = src.TargetExePath,
        Channel = src.Channel,
        VersionTag = src.VersionTag,
        LocalPackage = src.LocalPackage,
        DllName = src.DllName,
        Fsr4Files = src.Fsr4Files,
        Fsr4VersionTag = src.Fsr4VersionTag,
        Menu = (src.Menu ?? new OptiMenuSettings()).Clone()
    };

    internal static void WarmupStore()
    {
        lock (StoreLock)
            _ = ReadAllLocked();
    }

    public static GameLibraryOptiConfig LoadConfig(Guid gameId)
    {
        lock (StoreLock)
        {
            var map = ReadAllLocked();
            if (map.TryGetValue(gameId.ToString("N"), out var cfg) && cfg is not null)
                return CloneConfig(cfg);
            return new GameLibraryOptiConfig();
        }
    }

    public static void SaveConfig(Guid gameId, GameLibraryOptiConfig config)
    {
        lock (StoreLock)
        {
            var map = ReadAllLocked();
            map[gameId.ToString("N")] = CloneConfig(config);
            WriteAllLocked(map);
        }
    }

    private static bool TryGetStoreStamp(string path, out DateTime writeUtc, out long length)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Exists)
            {
                writeUtc = info.LastWriteTimeUtc;
                length = info.Length;
                return true;
            }
        }
        catch { }
        writeUtc = default;
        length = -1;
        return false;
    }

    private static Dictionary<string, GameLibraryOptiConfig> ReadAllLocked()
    {
        var path = StorePath;
        var now = Environment.TickCount64;
        if (_cachedAll is not null
            && string.Equals(_cachedStorePath, path, StringComparison.OrdinalIgnoreCase)
            && now - _cachedCheckedAtMs < StoreFastVerifyTtlMs)
        {
            return _cachedAll;
        }

        var hasFile = TryGetStoreStamp(path, out var writeUtc, out var length);
        if (_cachedAll is not null
            && string.Equals(_cachedStorePath, path, StringComparison.OrdinalIgnoreCase)
            && ((!hasFile && _cachedStoreLength == -1)
                || (hasFile && writeUtc == _cachedStoreWriteUtc && length == _cachedStoreLength)))
        {
            _cachedCheckedAtMs = now;
            return _cachedAll;
        }

        Dictionary<string, GameLibraryOptiConfig> loaded;
        try
        {
            if (!hasFile)
                loaded = new(StringComparer.OrdinalIgnoreCase);
            else
                loaded = JsonSerializer.Deserialize<Dictionary<string, GameLibraryOptiConfig>>(File.ReadAllText(path))
                    ?? new(StringComparer.OrdinalIgnoreCase);
        }
        catch { loaded = new(StringComparer.OrdinalIgnoreCase); }

        _cachedAll = loaded;
        _cachedStorePath = path;
        _cachedStoreWriteUtc = writeUtc;
        _cachedStoreLength = hasFile ? length : -1;
        _cachedCheckedAtMs = now;
        return loaded;
    }

    private static void WriteAllLocked(Dictionary<string, GameLibraryOptiConfig> map)
    {
        try
        {
            var path = StorePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(map, JsonOptions));
            File.Move(tmp, path, overwrite: true);
            _cachedAll = map;
            _cachedStorePath = path;
            _cachedCheckedAtMs = Environment.TickCount64;
            if (TryGetStoreStamp(path, out var writeUtc, out var length))
            {
                _cachedStoreWriteUtc = writeUtc;
                _cachedStoreLength = length;
            }
            else
            {
                _cachedStoreLength = -1;
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write($"GameLibraryOpti: 保存配置失败 {ex.Message}");
        }
    }

    // ---- 游戏主程序定位与状态加载 ----

    /// <summary>按优先级解析游戏主程序路径：手动指定 → 已注入目录 → 仓库 Executable（兼容虚幻 Shipping 子目录）→ 安装目录扫描。</summary>
    public static string? ResolveGameExePath(GameLibraryEntry game, GameLibraryOptiConfig config)
    {
        if (!string.IsNullOrWhiteSpace(config.TargetExePath) && File.Exists(config.TargetExePath))
            return config.TargetExePath;

        var installDir = !string.IsNullOrWhiteSpace(game.InstallDirectory) && Directory.Exists(game.InstallDirectory)
            ? game.InstallDirectory
            : (!string.IsNullOrWhiteSpace(game.Executable) ? Path.GetDirectoryName(game.Executable) : null);

        if (!string.IsNullOrWhiteSpace(installDir) && Directory.Exists(installDir))
        {
            var injectedIni = FindFileBounded(installDir, "OptiScaler.ini", maxDepth: 4);
            if (injectedIni is not null)
            {
                var iniDir = Path.GetDirectoryName(injectedIni);
                if (!string.IsNullOrEmpty(iniDir))
                {
                    var exeInIniDir = PickBestExeInDirectory(iniDir, game.MatchName, recursive: false);
                    if (exeInIniDir is not null) return exeInIniDir;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(game.Executable) && File.Exists(game.Executable))
        {
            if (!string.IsNullOrWhiteSpace(installDir) && Directory.Exists(installDir))
            {
                try
                {
                    var size = new FileInfo(game.Executable).Length;
                    if (size < 6 * 1024 * 1024)
                    {
                        var shipping = FindUnrealShippingExe(installDir);
                        if (shipping is not null) return shipping;
                    }
                }
                catch { }
            }
            return game.Executable;
        }

        if (!string.IsNullOrWhiteSpace(installDir) && Directory.Exists(installDir))
        {
            var shipping = FindUnrealShippingExe(installDir);
            if (shipping is not null) return shipping;
            return PickBestExeInDirectory(installDir, game.MatchName, recursive: true);
        }

        return null;
    }

    public static async Task<GameOptiState> LoadStateAsync(GameLibraryEntry game)
    {
        var config = LoadConfig(game.Id);
        var exePath = ResolveGameExePath(game, config);
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return new GameOptiState
            {
                Config = config,
                Menu = config.Menu.Clone()
            };
        }

        var gameDir = Path.GetDirectoryName(exePath) ?? "";
        var exeName = Path.GetFileNameWithoutExtension(exePath);
        OptiScalerInspection? insp = null;
        try
        {
            insp = await OptiScalerService.InspectAsync(exePath, game.MatchName).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            DebugLog.Write($"GameLibraryOpti: 检查适配性失败 {ex.Message}");
        }

        var backupEntry = OptiScalerService.GetBackupManifest(gameDir, exeName);
        var backupManifest = backupEntry?.Manifest;
        var isInjected = (insp?.AlreadyInjected ?? false)
                         || OptiScalerService.DetectInjected(gameDir, exeName)
                         || backupEntry is not null;
        var isRunning = OptiScalerService.IsProcessAlive(exeName);
        var iniPath = Path.Combine(gameDir, "OptiScaler.ini");
        var iniExists = File.Exists(iniPath);
        var menu = iniExists ? ReadMenuFromIni(iniPath, config.Menu) : config.Menu.Clone();

        var proxy = !string.IsNullOrWhiteSpace(backupManifest?.Proxy)
            ? backupManifest.Proxy
            : (!string.IsNullOrWhiteSpace(config.DllName)
                ? config.DllName
                : (insp?.SuggestedDll ?? OptiScalerService.DefaultProxy));

        var (verShort, verFull) = isInjected
            ? DetectInstalledOptiVersion(gameDir, proxy, backupManifest?.VersionTag is { Length: > 0 } mTag ? mTag : config.VersionTag)
            : ("", "");
        var (hasExtraFsr4, hasBuiltInFsr4, deployedVariant) = isInjected
            ? OptiScalerService.CheckFsr4SupportInDir(gameDir, backupManifest)
            : (false, false, "");
        var proxyPath = Path.Combine(gameDir, proxy);
        var current = isRunning && isInjected ? OptiLiveUpscaler.ReadCurrent(exePath) : null;
        var supportsLive = isInjected
            && (current is not null || await Task.Run(() => OptiLiveUpscaler.IsLiveBridge(proxyPath)).ConfigureAwait(false));
        var canUpgrade = !isRunning && backupEntry is not null
            && OptiScalerService.ProxyOptions.Any(p => p.Value.Length > 0 && p.Value.Equals(proxy, StringComparison.OrdinalIgnoreCase))
            && await Task.Run(() => OptiLiveUpscaler.IsSupportedOriginal(proxyPath)).ConfigureAwait(false);

        return new GameOptiState
        {
            Config = config,
            ExePath = exePath,
            GameDir = gameDir,
            ExeName = exeName,
            Inspection = insp,
            IsInjected = isInjected,
            IsGameRunning = isRunning,
            BackupKey = backupEntry?.Key,
            ActiveProxyDll = proxy,
            CurrentUpscaler = current,
            SupportsLiveUpscaler = supportsLive,
            UpgradableProxy = canUpgrade ? proxyPath : null,
            IniPath = iniPath,
            IniExists = iniExists,
            InstalledVersionShort = verShort,
            InstalledVersionFull = verFull,
            InstalledChannel = backupManifest?.Channel ?? "",
            InstalledPackageLabel = backupManifest?.PackageLabel ?? "",
            HasFsr4Files = hasExtraFsr4,
            HasBuiltInFsr4 = hasBuiltInFsr4,
            DeployedFsr4Variant = deployedVariant,
            Menu = menu
        };
    }

    // ---- 一键注入 / 独立部署 FSR4 / 一键还原 / 重启游戏应用 ----

    /// <summary>判断当前游戏目录是否已满足所选 FSR4 模型配置（XMX 或指定版本必须独立部署；v0.9.5 内置多模型已含默认 INT8/FP8）</summary>
    public static bool IsFsr4ReadyForConfig(
        GameLibraryOptiConfig config, bool hasExtraFsr4, bool hasBuiltInFsr4, string? deployedVariant)
    {
        var want = OptiScalerService.NormalizeFsr4Variant(config.Fsr4Files);
        var deployed = (deployedVariant ?? "").Trim().ToLowerInvariant();
        if (want == OptiScalerService.XmxVariant)
            return hasExtraFsr4 && deployed == OptiScalerService.XmxVariant;
        if (!string.IsNullOrWhiteSpace(config.Fsr4VersionTag))
            return hasExtraFsr4 && (deployed.Length == 0 || deployed == want);
        return hasBuiltInFsr4 || (hasExtraFsr4 && (deployed.Length == 0 || deployed == want));
    }

    public static async Task<(bool Ok, string Message)> InjectAsync(
        GameLibraryEntry game,
        GameOptiState state,
        Action<string, double?> onStatus,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(state.ExePath) || !File.Exists(state.ExePath))
            return (false, "未能定位游戏主程序，请在右上角「设置」中手动选择游戏 .exe");

        void ForwardStatus(OptiScalerMessage msg) => onStatus(msg.Text, msg.Progress);
        OptiScalerService.StatusChanged += ForwardStatus;
        try
        {
            ct.ThrowIfCancellationRequested();
            var item = state.Config.ToLaunchItem();
            onStatus("正在准备 OptiScaler 注入包…", null);

            var root = await OptiScalerService.EnsurePackageAsync(item).ConfigureAwait(false);
            if (root is null)
                return (false, "无法获取 OptiScaler 包（请检查网络或本地包目录）");

            ct.ThrowIfCancellationRequested();
            var wantVariant = OptiScalerService.NormalizeFsr4Variant(state.Config.Fsr4Files);
            var pkgHasBuiltInFsr4 = OptiScalerService.CheckFsr4SupportInDir(root).HasBuiltInFsr4;
            var isFsr4Selected = string.Equals(state.Config.Menu.Upscaler, "fsr4", StringComparison.OrdinalIgnoreCase);
            var needExtraFsr4 = wantVariant == OptiScalerService.XmxVariant
                                || !string.IsNullOrWhiteSpace(state.Config.Fsr4VersionTag)
                                || (isFsr4Selected && !pkgHasBuiltInFsr4);

            string? fsr4Root = null;
            if (needExtraFsr4)
            {
                fsr4Root = await OptiScalerService.EnsureFsr4Async(wantVariant, state.Config.Fsr4VersionTag).ConfigureAwait(false);
                if (fsr4Root is null)
                    return (false, $"FSR4 模型（{wantVariant.ToUpperInvariant()}）获取失败，已取消注入");
            }

            ct.ThrowIfCancellationRequested();
            var wasRunning = OptiScalerService.IsProcessAlive(state.ExeName);
            if (wasRunning)
            {
                onStatus($"检测到游戏正在运行，正在关闭 {game.DisplayName} 以释放文件…", null);
                if (!await OptiScalerService.CloseGameAsync(state.ExeName, useTrainerState: false).ConfigureAwait(false))
                    return (false, "无法关闭运行中的游戏进程，请手动退出游戏后再注入");
            }

            var proxy = !string.IsNullOrWhiteSpace(state.Config.DllName)
                ? state.Config.DllName
                : (state.Inspection?.SuggestedDll ?? OptiScalerService.DefaultProxy);

            var enableFsr4Capability = isFsr4Selected || fsr4Root is not null || pkgHasBuiltInFsr4;
            onStatus($"正在备份并注入 OptiScaler（{proxy}）…", null);
            var ok = OptiScalerService.InjectFiles(
                root, state.GameDir, proxy, item, out var error,
                fsr4Root: fsr4Root,
                backupKey: state.ExeName,
                gameName: game.MatchName,
                liveUpscaler: true,
                fsr4VariantOverride: fsr4Root is not null ? wantVariant : null,
                enableFsr4Capability: enableFsr4Capability);

            if (!ok)
                return (false, string.IsNullOrWhiteSpace(error) ? "注入失败" : error);

            var iniPath = Path.Combine(state.GameDir, "OptiScaler.ini");
            if (File.Exists(iniPath))
            {
                WriteMenuToIni(iniPath, state.Config.Menu, state.Config.Fsr4Files,
                    state.Config.Fsr4VersionTag, enableFsr4Capability);
            }

            var fsr4Hint = fsr4Root is not null ? $" · 含 FSR4 ({wantVariant.ToUpperInvariant()})" : "";
            return (true, wasRunning
                ? $"已注入 OptiScaler（{proxy}{fsr4Hint}），重新启动游戏后生效"
                : $"已注入 OptiScaler（{proxy}{fsr4Hint}），可在下方直接调节参数");
        }
        catch (OperationCanceledException)
        {
            return (false, "已取消注入");
        }
        catch (Exception ex)
        {
            DebugLog.Write($"GameLibraryOpti: 注入异常 {ex}");
            return (false, "注入失败：" + ex.Message);
        }
        finally
        {
            OptiScalerService.StatusChanged -= ForwardStatus;
        }
    }

    /// <summary>向已注入的游戏独立下载并部署所选 FSR4 模型 DLL（并同步启用 OptiScaler.ini 中的 FSR4 开关）</summary>
    public static async Task<(bool Ok, string Message)> DeployFsr4ModelAsync(
        GameLibraryEntry game,
        GameOptiState state,
        bool closeRunningGame,
        Action<string, double?> onStatus,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(state.GameDir) || !Directory.Exists(state.GameDir))
            return (false, "未找到游戏目录");

        void ForwardStatus(OptiScalerMessage msg) => onStatus(msg.Text, msg.Progress);
        OptiScalerService.StatusChanged += ForwardStatus;
        try
        {
            ct.ThrowIfCancellationRequested();
            var variant = OptiScalerService.NormalizeFsr4Variant(state.Config.Fsr4Files);
            var tag = variant == OptiScalerService.XmxVariant ? OptiScalerService.XmxTag : state.Config.Fsr4VersionTag;
            var fsr4Root = await OptiScalerService.EnsureFsr4Async(variant, tag).ConfigureAwait(false);
            if (fsr4Root is null)
                return (false, $"FSR4 模型（{variant.ToUpperInvariant()}）下载失败，请检查网络后重试");

            ct.ThrowIfCancellationRequested();
            var wasRunning = !string.IsNullOrWhiteSpace(state.ExeName) && OptiScalerService.IsProcessAlive(state.ExeName);
            if (wasRunning)
            {
                if (!closeRunningGame)
                    return (false, "游戏正在运行中，无法替换 FSR4 模型 DLL，请先退出游戏或选择关闭游戏后部署");
                onStatus($"正在关闭 {game.DisplayName} 以替换 FSR4 模型…", null);
                if (!await OptiScalerService.CloseGameAsync(state.ExeName, useTrainerState: false).ConfigureAwait(false))
                    return (false, "无法关闭运行中的游戏进程，请手动退出后再部署 FSR4 模型");
            }

            onStatus($"正在部署 FSR4 模型（{variant.ToUpperInvariant()}）…", null);
            var ok = await Task.Run(() => OptiScalerService.DeployFsr4Files(
                state.GameDir, fsr4Root, variant, tag, state.BackupKey ?? state.ExeName, out var err)
                ? (true, "") : (false, err), ct).ConfigureAwait(false);
            if (!ok.Item1)
                return (false, ok.Item2);

            if (!string.IsNullOrWhiteSpace(state.IniPath) && File.Exists(state.IniPath))
            {
                WriteMenuToIni(state.IniPath, state.Menu, variant, tag, enableFsr4Capability: true);
            }

            return (true, wasRunning
                ? $"已部署 FSR4（{variant.ToUpperInvariant()}）模型并写入配置，请重新启动游戏"
                : $"已部署 FSR4（{variant.ToUpperInvariant()}）模型并启用 FSR4 配置");
        }
        catch (OperationCanceledException)
        {
            return (false, "已取消部署");
        }
        catch (Exception ex)
        {
            DebugLog.Write($"GameLibraryOpti: 部署 FSR4 异常 {ex}");
            return (false, "部署 FSR4 模型失败：" + ex.Message);
        }
        finally
        {
            OptiScalerService.StatusChanged -= ForwardStatus;
        }
    }

    public static async Task<(bool Ok, string Message)> RestoreAsync(GameLibraryEntry game, GameOptiState state)
    {
        var backupKey = state.BackupKey ?? OptiScalerService.FindBackupForGame(state.GameDir, state.ExeName)?.Key;
        if (string.IsNullOrWhiteSpace(backupKey))
            return (false, "未找到此游戏的注入备份记录");

        if (!string.IsNullOrWhiteSpace(state.ExeName) && OptiScalerService.IsProcessAlive(state.ExeName))
        {
            if (!await OptiScalerService.CloseGameAsync(state.ExeName, useTrainerState: false).ConfigureAwait(false))
                return (false, "请先退出运行中的游戏后再执行还原");
        }

        var result = await Task.Run(() => OptiScalerService.Restore(backupKey)).ConfigureAwait(false);
        var ok = result.StartsWith("已还原", StringComparison.Ordinal);
        return (ok, result);
    }

    public static async Task<(bool Ok, string Message)> RestartGameToApplyAsync(GameLibraryEntry game, GameOptiState state)
    {
        try
        {
            if (!game.IsPlatformGame && !game.IsAvailable)
                return (false, "找不到游戏程序，请先重新选择启动入口");
            if (!string.IsNullOrWhiteSpace(state.ExeName) && OptiScalerService.IsProcessAlive(state.ExeName))
            {
                if (!await OptiScalerService.CloseGameAsync(state.ExeName, useTrainerState: false).ConfigureAwait(false))
                    return (false, "未能关闭运行中的游戏，请手动重启游戏使参数生效");
                await Task.Delay(500).ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(game.Target))
            {
                var launch = game.CreateLaunchItem();
                var psi = new ProcessStartInfo(launch.Target)
                {
                    UseShellExecute = true,
                    Arguments = launch.Arguments ?? "",
                    WorkingDirectory = launch.WorkingDirectory ?? (Directory.Exists(state.GameDir)
                        ? state.GameDir : game.InstallDirectory ?? "")
                };
                Process.Start(psi);
                return (true, "已重新启动游戏，最新 OptiScaler.ini 参数已载入");
            }

            if (!string.IsNullOrWhiteSpace(state.ExePath) && File.Exists(state.ExePath))
            {
                Process.Start(new ProcessStartInfo(state.ExePath)
                {
                    UseShellExecute = true,
                    WorkingDirectory = state.GameDir
                });
                return (true, "已重新启动游戏，最新 OptiScaler.ini 参数已载入");
            }

            return (false, "未找到可用的游戏启动方式，请手动重启游戏");
        }
        catch (Exception ex)
        {
            return (false, "重启游戏失败：" + ex.Message);
        }
    }

    // ---- 实时热键下发到运行中的游戏窗口（FPS 浮层 / 帧生成） ----

    /// <summary>向运行中的游戏主窗口下发 OptiScaler 实时快捷键，不切换焦点。</summary>
    public static async Task<bool> SendLiveHotkeyToGameAsync(string exeName, ushort vk)
    {
        if (string.IsNullOrWhiteSpace(exeName) || vk == 0) return false;
        var hwnd = FindGameMainWindow(exeName);
        if (hwnd == IntPtr.Zero) return false;

        try
        {
            var scan = (ushort)MapVirtualKeyW(vk, 0);
            var extended = vk is 0x21 or 0x22 or 0x23 or 0x24 or 0x2D or 0x2E;

            // 后台直接投递 WM_KEYDOWN / WM_KEYUP 到游戏窗口 WndProc（OptiScaler 的 WndProc 钩子直接接收），不抢走侧栏焦点
            var lParamDown = BuildKeyLParam(scan, extended, keyUp: false);
            var lParamUp = BuildKeyLParam(scan, extended, keyUp: true);
            PostMessageW(hwnd, WM_KEYDOWN, (IntPtr)vk, lParamDown);
            await Task.Delay(45).ConfigureAwait(false);
            PostMessageW(hwnd, WM_KEYUP, (IntPtr)vk, lParamUp);
            return true;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"GameLibraryOpti: 下发热键 0x{vk:X2} 失败 {ex.Message}");
            return false;
        }
    }

    private static IntPtr FindGameMainWindow(string exeName)
    {
        try
        {
            var procs = Process.GetProcessesByName(exeName);
            var pids = new HashSet<int>();
            IntPtr direct = IntPtr.Zero;
            foreach (var p in procs)
            {
                using (p)
                {
                    pids.Add(p.Id);
                    if (direct == IntPtr.Zero && p.MainWindowHandle != IntPtr.Zero)
                        direct = p.MainWindowHandle;
                }
            }
            if (direct != IntPtr.Zero) return direct;
            if (pids.Count == 0) return IntPtr.Zero;

            IntPtr found = IntPtr.Zero;
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd)) return true;
                GetWindowThreadProcessId(hwnd, out var pid);
                if (!pids.Contains((int)pid)) return true;
                found = hwnd;
                return false;
            }, IntPtr.Zero);
            return found;
        }
        catch { return IntPtr.Zero; }
    }

    // ---- OptiScaler.ini 实时读取与写回 ----

    public static OptiMenuSettings ReadMenuFromIni(string iniPath, OptiMenuSettings? fallback = null)
    {
        var result = fallback?.Clone() ?? new OptiMenuSettings();
        try
        {
            if (!File.Exists(iniPath)) return result;
            var text = File.ReadAllText(iniPath);

            var dx12 = GetIniValue(text, "Upscalers", "Dx12Upscaler")?.ToLowerInvariant();
            var fsrIdx = GetIniValue(text, "FSR", "UpscalerIndex")?.ToLowerInvariant();
            if (!string.IsNullOrEmpty(dx12))
            {
                if (dx12 is "ffx" or "fsr31" or "fsr22" or "fsr21")
                    result.Upscaler = fsrIdx == "0" ? "fsr4" : "ffx";
                else if (dx12 is "auto" or "dlss" or "xess")
                    result.Upscaler = dx12;
                else
                    result.Upscaler = "auto";
            }

            if (GetIniValue(text, "FSR", "Fsr4Preset") is { Length: > 0 } preset)
                result.Fsr4Preset = preset.ToLowerInvariant();

            if (TryParseIniBool(GetIniValue(text, "FrameGen", "Enabled"), out var fgEnabled))
                result.FrameGenEnabled = fgEnabled;
            if (GetIniValue(text, "FrameGen", "FGInput") is { Length: > 0 } fgIn)
                result.FgInput = fgIn.ToLowerInvariant();
            if (GetIniValue(text, "FrameGen", "FGOutput") is { Length: > 0 } fgOut)
                result.FgOutput = fgOut.ToLowerInvariant();

            var mult = GetIniValue(text, "DLSSG", "InterpolationCount")
                       ?? GetIniValue(text, "XeFG", "InterpolationCount");
            if (!string.IsNullOrWhiteSpace(mult))
                result.FgMultiplier = mult.ToLowerInvariant();

            if (TryParseIniBool(GetIniValue(text, "OptiFG", "HUDFix"), out var hudFix))
                result.OptiFgHudFix = hudFix;

            if (TryParseIniBool(GetIniValue(text, "Sharpness", "OverrideSharpness"), out var ovSharp))
                result.OverrideSharpness = ovSharp;
            if (TryParseIniDouble(GetIniValue(text, "Sharpness", "Sharpness"), out var sharp))
                result.Sharpness = Math.Clamp(sharp, 0.0, 1.0);

            if (TryParseIniBool(GetIniValue(text, "CAS", "Enabled"), out var cas))
                result.CasEnabled = cas;

            if (TryParseIniBool(GetIniValue(text, "OutputScaling", "Enabled"), out var osEnabled))
                result.OutputScalingEnabled = osEnabled;
            if (TryParseIniDouble(GetIniValue(text, "OutputScaling", "Multiplier"), out var osMult))
                result.OutputScalingMultiplier = Math.Clamp(osMult, 0.50, 2.00);

            if (TryParseIniDouble(GetIniValue(text, "Framerate", "FramerateLimit"), out var fpsLimit))
                result.FramerateLimit = Math.Clamp((int)Math.Round(fpsLimit), 0, 240);

            if (TryParseIniBool(GetIniValue(text, "Menu", "ShowFps"), out var showFps))
                result.ShowFps = showFps;
            if (GetIniValue(text, "Menu", "FpsOverlayPos") is { Length: > 0 } fpsPos)
                result.FpsOverlayPos = fpsPos.ToLowerInvariant();
            if (GetIniValue(text, "Menu", "FpsOverlayType") is { Length: > 0 } fpsType)
                result.FpsOverlayType = fpsType.ToLowerInvariant();
            if (TryParseIniBool(GetIniValue(text, "Menu", "OverlayMenu"), out var overlayMenu))
                result.OverlayMenu = overlayMenu;
            if (GetIniValue(text, "Menu", "Scale") is { Length: > 0 } scale)
                result.MenuScale = scale.ToLowerInvariant();

            result.MenuShortcutVk = ParseVkOrDefault(GetIniValue(text, "Menu", "ShortcutKey"), 0x2D);
            result.FpsShortcutVk = ParseVkOrDefault(GetIniValue(text, "Menu", "FpsShortcutKey"), 0x21);
            result.FpsCycleShortcutVk = ParseVkOrDefault(GetIniValue(text, "Menu", "FpsCycleShortcutKey"), 0x22);
            result.FgShortcutVk = ParseVkOrDefault(GetIniValue(text, "Menu", "FGShortcutKey"), 0x23);

            if (TryParseIniBool(GetIniValue(text, "Spoofing", "Dxgi"), out var spoof))
                result.DxgiSpoofing = spoof;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"GameLibraryOpti: 读取 OptiScaler.ini 失败 {ex.Message}");
        }
        return result;
    }

    public static bool WriteMenuToIni(
        string iniPath,
        OptiMenuSettings menu,
        string? fsr4Variant = null,
        string? fsr4VersionTag = null,
        bool enableFsr4Capability = false)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(iniPath)) return false;
            var text = File.Exists(iniPath) ? File.ReadAllText(iniPath) : "";

            text = OptiScalerService.ApplyFsr4IniSettings(
                text,
                menu.Upscaler,
                menu.Fsr4Preset,
                fsr4Variant,
                fsr4VersionTag,
                enableFsr4Capability);

            text = SetIniValue(text, "FrameGen", "Enabled", menu.FrameGenEnabled ? "true" : "false");
            text = SetIniValue(text, "FrameGen", "FGInput", Blank(menu.FgInput));
            text = SetIniValue(text, "FrameGen", "FGOutput", Blank(menu.FgOutput));

            var mult = Blank(menu.FgMultiplier);
            text = SetIniValue(text, "DLSSG", "InterpolationCount", mult);
            text = SetIniValue(text, "XeFG", "InterpolationCount",
                int.TryParse(mult, out var n) && n > 3 ? "3" : mult);
            text = SetIniValue(text, "OptiFG", "HUDFix", menu.OptiFgHudFix ? "true" : "false");

            text = SetIniValue(text, "Sharpness", "OverrideSharpness", menu.OverrideSharpness ? "true" : "false");
            text = SetIniValue(text, "Sharpness", "Sharpness",
                Math.Clamp(menu.Sharpness, 0.0, 1.0).ToString("0.00", CultureInfo.InvariantCulture));
            text = SetIniValue(text, "CAS", "Enabled", menu.CasEnabled ? "true" : "false");

            text = SetIniValue(text, "OutputScaling", "Enabled", menu.OutputScalingEnabled ? "true" : "false");
            text = SetIniValue(text, "OutputScaling", "Multiplier",
                Math.Clamp(menu.OutputScalingMultiplier, 0.50, 2.00).ToString("0.00", CultureInfo.InvariantCulture));

            text = SetIniValue(text, "Framerate", "FramerateLimit",
                menu.FramerateLimit <= 0
                    ? "0.0"
                    : menu.FramerateLimit.ToString("0.0", CultureInfo.InvariantCulture));

            // OptiScaler 要求 OverlayMenu=true 才能启用帧生成与 FPS 浮层
            var effectiveOverlay = menu.OverlayMenu || menu.FrameGenEnabled || menu.ShowFps;
            text = SetIniValue(text, "Menu", "ShowFps", menu.ShowFps ? "true" : "false");
            text = SetIniValue(text, "Menu", "FpsOverlayPos", Blank(menu.FpsOverlayPos));
            text = SetIniValue(text, "Menu", "FpsOverlayType", Blank(menu.FpsOverlayType));
            text = SetIniValue(text, "Menu", "OverlayMenu", effectiveOverlay ? "true" : "false");
            text = SetIniValue(text, "Menu", "Scale", Blank(menu.MenuScale));

            text = SetIniValue(text, "Spoofing", "Dxgi", menu.DxgiSpoofing ? "true" : "false");

            var dir = Path.GetDirectoryName(iniPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = iniPath + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tmp, iniPath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"GameLibraryOpti: 写入 OptiScaler.ini 失败 {ex.Message}");
            return false;
        }
    }

    /// <summary>直接从已注入游戏目录的代理 DLL 读取真实 OptiScaler 版本（ProductVersion / FileVersion），缺失时回退配置标签。</summary>
    public static (string ShortVersion, string FullVersion) DetectInstalledOptiVersion(string gameDir, string? activeProxyDll, string? fallbackTag = null)
    {
        if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
        {
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(activeProxyDll))
                candidates.Add(activeProxyDll);
            foreach (var (val, _) in OptiScalerService.ProxyOptions)
                if (!string.IsNullOrWhiteSpace(val)) candidates.Add(val);
            candidates.Add("OptiScaler.dll");
            candidates.Add("nvngx.dll");

            foreach (var name in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var fullPath = Path.Combine(gameDir, name);
                if (!File.Exists(fullPath)) continue;
                try
                {
                    var vi = FileVersionInfo.GetVersionInfo(fullPath);
                    var isOpti = (vi.ProductName?.Contains("OptiScaler", StringComparison.OrdinalIgnoreCase) ?? false)
                                 || (vi.FileDescription?.Contains("OptiScaler", StringComparison.OrdinalIgnoreCase) ?? false);
                    if (!isOpti) continue;

                    var rawFull = !string.IsNullOrWhiteSpace(vi.ProductVersion)
                        ? vi.ProductVersion.Trim()
                        : (vi.FileVersion ?? "").Trim();
                    if (rawFull.Length == 0) continue;

                    var normalizedFull = rawFull.StartsWith('v') || rawFull.StartsWith('V') ? rawFull : "v" + rawFull;
                    var parenIdx = normalizedFull.IndexOf('(');
                    var shortVer = (parenIdx > 0 ? normalizedFull[..parenIdx] : normalizedFull).Trim();
                    return (shortVer, normalizedFull);
                }
                catch { }
            }
        }

        if (!string.IsNullOrWhiteSpace(fallbackTag))
        {
            var tag = fallbackTag.Trim();
            var norm = tag.StartsWith('v') || tag.StartsWith('V') ? tag : "v" + tag;
            return (norm, norm);
        }
        return ("", "");
    }

    public static bool HasFsr4FilesInDir(string gameDir)
    {
        var (hasExtra, hasBuiltIn, _) = OptiScalerService.CheckFsr4SupportInDir(gameDir);
        return hasExtra || hasBuiltIn;
    }

    // ---- INI 辅助 ----

    private static string Blank(string? value) => string.IsNullOrWhiteSpace(value) ? "auto" : value.Trim();

    private static ushort ParseVkOrDefault(string? raw, ushort fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var s = raw.Trim();
        if (s.Equals("auto", StringComparison.OrdinalIgnoreCase)) return fallback;
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && ushort.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex) && hex > 0)
            return hex;
        if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var dec))
            return dec > 0 && dec <= 0xFF ? (ushort)dec : fallback;
        return fallback;
    }

    private static string? GetIniValue(string ini, string section, string key)
    {
        var lines = ini.Replace("\r\n", "\n").Split('\n');
        var inSection = false;
        var targetHeader = $"[{section}]";
        foreach (var raw in lines)
        {
            var t = raw.Trim();
            if (t.Length == 0 || t[0] is ';' or '#') continue;
            if (t.StartsWith('[') && t.EndsWith(']'))
            {
                inSection = t.Equals(targetHeader, StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inSection) continue;
            var eq = t.IndexOf('=');
            if (eq <= 0) continue;
            var k = t[..eq].Trim();
            if (!k.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            var val = t[(eq + 1)..].Trim();
            var comment = val.IndexOf(';');
            if (comment >= 0) val = val[..comment].Trim();
            return val;
        }
        return null;
    }

    private static string SetIniValue(string ini, string section, string key, string value)
    {
        var eol = ini.Contains("\r\n", StringComparison.Ordinal) || ini.Length == 0 ? "\r\n" : "\n";
        var lines = ini.Length == 0
            ? new List<string>()
            : ini.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        var header = $"[{section}]";
        var secIdx = lines.FindIndex(l => l.Trim().Equals(header, StringComparison.OrdinalIgnoreCase));
        if (secIdx < 0)
        {
            if (lines.Count > 0 && lines[^1].Length > 0) lines.Add("");
            lines.Add(header);
            lines.Add($"{key}={value}");
            return string.Join(eol, lines);
        }

        var insertAt = secIdx + 1;
        for (var i = secIdx + 1; i < lines.Count; i++)
        {
            var t = lines[i].Trim();
            if (t.StartsWith('[') && t.EndsWith(']'))
                break;
            insertAt = i + 1;
            if (t.Length == 0 || t[0] is ';' or '#') continue;
            var eq = t.IndexOf('=');
            if (eq <= 0) continue;
            if (t[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = $"{key}={value}";
                return string.Join(eol, lines);
            }
        }
        lines.Insert(insertAt, $"{key}={value}");
        return string.Join(eol, lines);
    }

    private static bool TryParseIniBool(string? raw, out bool value)
    {
        value = false;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var s = raw.Trim().ToLowerInvariant();
        if (s is "true" or "1" or "yes" or "on") { value = true; return true; }
        if (s is "false" or "0" or "no" or "off") { value = false; return true; }
        return false;
    }

    private static bool TryParseIniDouble(string? raw, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        if (raw.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase)) return false;
        return double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    // ---- 目录扫描辅助 ----

    private static string? FindFileBounded(string rootDir, string fileName, int maxDepth)
    {
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((rootDir, 0));
        while (queue.Count > 0)
        {
            var (dir, depth) = queue.Dequeue();
            var candidate = Path.Combine(dir, fileName);
            if (File.Exists(candidate)) return candidate;
            if (depth >= maxDepth) continue;
            try
            {
                foreach (var sub in Directory.GetDirectories(dir))
                    queue.Enqueue((sub, depth + 1));
            }
            catch { }
        }
        return null;
    }

    private static string? FindUnrealShippingExe(string installDir)
    {
        try
        {
            var queue = new Queue<(string Dir, int Depth)>();
            queue.Enqueue((installDir, 0));
            string? best = null;
            long bestLen = -1;
            while (queue.Count > 0)
            {
                var (dir, depth) = queue.Dequeue();
                foreach (var exe in SafeGetFiles(dir, "*Shipping*.exe"))
                {
                    if (IsIgnoredExe(exe)) continue;
                    var len = SafeFileLength(exe);
                    if (len > bestLen) { bestLen = len; best = exe; }
                }
                if (depth >= 4) continue;
                try
                {
                    foreach (var sub in Directory.GetDirectories(dir))
                        queue.Enqueue((sub, depth + 1));
                }
                catch { }
            }
            return best;
        }
        catch { return null; }
    }

    private static string? PickBestExeInDirectory(string rootDir, string gameName, bool recursive)
    {
        var candidates = new List<(string Path, long Size, int Score)>();
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((rootDir, 0));
        var normGame = NormalizeToken(gameName);

        while (queue.Count > 0)
        {
            var (dir, depth) = queue.Dequeue();
            foreach (var exe in SafeGetFiles(dir, "*.exe"))
            {
                if (IsIgnoredExe(exe)) continue;
                var size = SafeFileLength(exe);
                var name = Path.GetFileNameWithoutExtension(exe);
                var normName = NormalizeToken(name);
                var score = 0;
                if (name.Contains("Win64-Shipping", StringComparison.OrdinalIgnoreCase)) score += 60;
                else if (name.Contains("Shipping", StringComparison.OrdinalIgnoreCase)) score += 45;
                if (normGame.Length >= 3 && (normName.Contains(normGame, StringComparison.OrdinalIgnoreCase)
                    || normGame.Contains(normName, StringComparison.OrdinalIgnoreCase)))
                    score += 35;
                if (depth == 0) score += 10;
                if (size > 20 * 1024 * 1024) score += 25;
                else if (size > 5 * 1024 * 1024) score += 12;
                candidates.Add((exe, size, score));
            }
            if (!recursive || depth >= 3) continue;
            try
            {
                foreach (var sub in Directory.GetDirectories(dir))
                    queue.Enqueue((sub, depth + 1));
            }
            catch { }
        }

        return candidates
            .OrderByDescending(c => c.Score)
            .ThenByDescending(c => c.Size)
            .Select(c => c.Path)
            .FirstOrDefault();
    }

    private static bool IsIgnoredExe(string exePath)
    {
        var name = Path.GetFileNameWithoutExtension(exePath).ToLowerInvariant();
        foreach (var kw in IgnoredExeKeywords)
            if (name.Contains(kw, StringComparison.Ordinal)) return true;
        return false;
    }

    private static string[] SafeGetFiles(string dir, string pattern)
    {
        try { return Directory.GetFiles(dir, pattern, SearchOption.TopDirectoryOnly); }
        catch { return []; }
    }

    private static long SafeFileLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch { return 0; }
    }

    private static string NormalizeToken(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    // ---- Win32 窗口消息与热键下发 ----

    private const uint WM_KEYDOWN = 0x0100;
    private const uint WM_KEYUP = 0x0101;
    private static IntPtr BuildKeyLParam(ushort scan, bool extended, bool keyUp)
    {
        uint lp = 1u | ((uint)scan << 16);
        if (extended) lp |= 1u << 24;
        if (keyUp) lp |= (1u << 30) | (1u << 31);
        return unchecked((IntPtr)(nint)lp);
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
