namespace GameLocker.Models;

internal sealed record GameLibraryEntry
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public string Target { get; init; } = "";
    public string? Arguments { get; init; }
    public string? WorkingDirectory { get; init; }
    public string? Executable { get; init; }
    /// <summary>当入口指向启动器/引导程序时，记录穿透识别或运行时学到的真实游戏主程序路径。</summary>
    public string? GameExecutable { get; init; }
    public GameShortcutOptions? ShortcutOptions { get; init; }
    public string? InstallDirectory { get; init; }
    public string? Platform { get; init; }
    public string? PlatformId { get; init; }
    public bool Favorite { get; init; }
    public DateTimeOffset? FirstLaunched { get; init; }
    public DateTimeOffset? LastLaunched { get; init; }
    public int LaunchCount { get; init; }
    public int LocalPlaytimeSeconds { get; init; }
    public int LongestSessionSeconds { get; init; }
    public int LastSessionSeconds { get; init; }
    public int? PlatformPlaytimeMinutes { get; init; }
    public Dictionary<string, int>? DailyPlaytimeSeconds { get; init; }
    public string? CustomName { get; init; }
    public string? CustomCover { get; init; }
    public string? CustomSquareCover { get; init; }
    public string? StoreSquareCover { get; init; }
    public string? SteamSquareIcon { get; init; }
    public string? CustomHero { get; init; }
    public string? CustomDescription { get; init; }
    public GameLibraryMetadata? Metadata { get; init; }
    public GameLibraryProfile Profile { get; init; } = new();

    public string DisplayName => CustomName ?? Metadata?.Name ?? Name;
    // Name 是导入时智能识别或平台提供的名称。资料原名可用于跨语言匹配，
    // 旧版的 Metadata.Name 可能由显示名回填，不能当作程序识别依据。
    internal string MatchName => !string.IsNullOrWhiteSpace(Metadata?.OriginalName)
        ? Metadata.OriginalName.Trim() : Name.Trim();
    public string? Description => CustomDescription ?? Metadata?.Description;
    public string? Cover => CustomCover ?? Metadata?.Cover;
    public string? Hero => CustomHero ?? Metadata?.Hero;
    public bool IsPlatformGame => !string.IsNullOrWhiteSpace(Platform);

    // 方形卡片单独选图，已有竖版海报仍用于游戏详情。
    internal string? StoreSquareCoverPath => ArtworkPath(StoreSquareCover);
    internal string? SteamSquareIconPath => ArtworkPath(SteamSquareIcon);
    internal string? CustomSquareCoverPath => ArtworkPath(CustomSquareCover);
    internal string? DefaultSquareCoverPath => StoreSquareCoverPath ?? SteamSquareIconPath ?? GameIconPath ?? ArtworkPath(Cover);
    internal string? SquareCoverPath => CustomSquareCoverPath ?? DefaultSquareCoverPath;

    private static string? ArtworkPath(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || Path.GetFileName(fileName) != fileName) return null;
        var path = Path.Combine(Services.GameLibraryStore.DirectoryPath, "game-library-covers", fileName);
        return File.Exists(path) ? path : null;
    }

    public string? CoverPath => ArtworkPath(Cover) ?? GameIconPath;

    private string? GameIconPath
    {
        get
        {
            var iconTarget = GameExecutable is { Length: > 0 } realExe && File.Exists(realExe)
                ? realExe : Executable ?? Target;
            return Services.IconExtractService.CachedIconPath(iconTarget);
        }
    }

    /// <summary>详情页专用宽屏长背景壁纸（绝不回退到竖版封面或程序图标）。</summary>
    public string? HeroPath => ArtworkPath(Hero);

    internal string UnavailableLabel => IsPlatformGame ? "入口失效" : "未找到程序";

    public string SourceLabel => !IsAvailable ? UnavailableLabel : Services.GameLibraryScraper.IsPending(Id)
        ? $"{Platform ?? "本地"} · 查询中" : Metadata is null ? $"{Platform ?? "本地"} · 资料待匹配" : Platform ?? "本地";

    internal bool IsLocalShortcut => !IsPlatformGame && Target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);

    // 快捷方式还在时保留 Shell 的启动行为。删除或移动快捷方式后，只回退到该游戏已记录的程序。
    internal string LaunchTarget => IsLocalShortcut && !File.Exists(Target)
        && Executable is { Length: > 0 } exe && Path.IsPathFullyQualified(exe)
        && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe : Target;

    public bool IsAvailable
    {
        get
        {
            if (IsPlatformGame && InstallDirectory is { Length: > 0 } folder && !Directory.Exists(folder)) return false;
            if (IsLocalShortcut && Executable is { Length: > 0 } exe && !File.Exists(exe)) return false;
            return LaunchKind == LaunchKind.Url || Target.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase)
                || File.Exists(LaunchTarget);
        }
    }

    public LaunchKind LaunchKind => Uri.TryCreate(Target, UriKind.Absolute, out var uri) && !uri.IsFile
        && !Target.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase)
        ? LaunchKind.Url : LaunchKind.App;

    public LaunchItem CreateLaunchItem()
    {
        var target = LaunchTarget;
        var options = target != Target ? ShortcutOptions : null;
        var directory = WorkingDirectory ?? options?.WorkingDirectory;
        if (!IsPlatformGame && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && !Directory.Exists(directory)) directory = Path.GetDirectoryName(target);
        return new()
        {
            Name = DisplayName,
            Target = target,
            Kind = LaunchKind,
            Arguments = Arguments ?? options?.Arguments,
            WorkingDirectory = directory,
            LaunchIdentity = "game-library:" + Id.ToString("N")
        };
    }

    internal LaunchItem CreateDirectGameLaunchItem(string realExePath)
    {
        var full = Path.GetFullPath(realExePath);
        var dir = Path.GetDirectoryName(full);
        return new()
        {
            Name = DisplayName,
            Target = full,
            Kind = LaunchKind.App,
            Arguments = "",
            WorkingDirectory = Directory.Exists(dir) ? dir : InstallDirectory,
            LaunchIdentity = "game-library:" + Id.ToString("N")
        };
    }

    internal GameLibraryEntry WithLaunchEntry(GameLibraryEntry replacement)
    {
        var keepOptions = !IsPlatformGame && !replacement.IsPlatformGame
            && Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && replacement.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        return this with
        {
            Target = replacement.Target, Executable = replacement.Executable, GameExecutable = replacement.GameExecutable,
            ShortcutOptions = replacement.ShortcutOptions,
            Platform = replacement.Platform, PlatformId = replacement.PlatformId, InstallDirectory = replacement.InstallDirectory,
            Arguments = keepOptions ? Arguments : replacement.Arguments,
            WorkingDirectory = keepOptions && Directory.Exists(WorkingDirectory) ? WorkingDirectory : replacement.WorkingDirectory
        };
    }

    internal GameLibraryEntry RecordLaunch(DateTimeOffset launchedAt)
    {
        var activeDailyDays = DailyPlaytimeSeconds?.Count(kv => kv.Value > 0) ?? 0;
        var baselineCount = Math.Max(LaunchCount, Math.Max(activeDailyDays, LastLaunched.HasValue ? 1 : 0));
        return this with
        {
            LastLaunched = launchedAt,
            FirstLaunched = FirstLaunched ?? LastLaunched ?? launchedAt,
            LaunchCount = baselineCount + 1
        };
    }

    public override string ToString() => DisplayName;
}

internal sealed record GameShortcutOptions(string? Arguments, string? WorkingDirectory);

internal sealed record GameLibraryMetadata(string Source, string ExternalId, string Name, string? OriginalName,
    string? Description, string? Year, string? Genre, string? Cover, string? ImageAttribution = null, string? Hero = null,
    string? Developer = null, string? ControllerSupport = null, string? TrailerUrl = null);

internal sealed record GameLibraryProfile
{
    public string? SaveDirectory { get; init; }
    public string? BackupDirectory { get; init; }
    public string? PerformanceLevel { get; init; }
    public bool UseCustomPerformance { get; init; }
    public PowerProfile? CustomPerformance { get; init; }
    public bool ShowMonitor { get; init; }
    public MonitorPosition MonitorPosition { get; init; } = MonitorPosition.TopCenter;
    public MonitorLayout MonitorLayout { get; init; } = MonitorLayout.Horizontal;
    public MonitorMetric MonitorMetrics { get; init; } = MonitorMetric.All;
    public bool AutoApplyPerformance { get; init; }
    public GamepadMapping[] Mappings { get; init; } = [];
    public bool AutoApplyMappings { get; init; }
    public string? FrameGenerationEngine { get; init; }
    public string? FrameGenerationMode { get; init; }
    public string? Upscaler { get; init; }
    public string? LosslessProfile { get; init; }
    public string? TranslationLanguage { get; init; }
    public GameDisplayProfile? DisplayProfile { get; init; }
    /// <summary>有启动器的游戏启用后，点击启动直接运行已识别的真实游戏本体（跳过启动器）。</summary>
    public bool BypassLauncher { get; init; }
}

/// <summary>单游戏画面预设：显卡驱动级显示调整与进出游戏自动 HDR。</summary>
internal sealed record GameDisplayProfile
{
    /// <summary>是否对该游戏启用画面调整（进入游戏自动应用，退出恢复原值）。</summary>
    public bool Enabled { get; init; }
    /// <summary>是否开启自动 HDR（进游戏时开启系统 HDR，关闭游戏时关闭 HDR）。</summary>
    public bool AutoHdr { get; init; }
    /// <summary>是否开启自动小黄鸭插帧（启动/进入此游戏时自动打开小黄鸭插帧）。</summary>
    public bool AutoLossless { get; init; }
    /// <summary>上次保存时使用的后端名称（用于范围提示；跨 GPU 时会自动夹取）。</summary>
    public string? Backend { get; init; }
    public int? Brightness { get; init; }
    public int? Contrast { get; init; }
    public int? Saturation { get; init; }
    public int? Hue { get; init; }
    public int? Temperature { get; init; }
    public int? Sharpness { get; init; }
    public int? Gamma { get; init; }

    internal bool HasColorOverrides =>
        Brightness.HasValue || Contrast.HasValue || Saturation.HasValue
        || Hue.HasValue || Temperature.HasValue || Sharpness.HasValue || Gamma.HasValue;

    internal bool HasAnyAutomation => AutoHdr || AutoLossless || HasColorOverrides;

    internal int? GetValue(DisplayAdjustmentKind kind) => kind switch
    {
        DisplayAdjustmentKind.Brightness => Brightness,
        DisplayAdjustmentKind.Contrast => Contrast,
        DisplayAdjustmentKind.Saturation => Saturation,
        DisplayAdjustmentKind.Hue => Hue,
        DisplayAdjustmentKind.Temperature => Temperature,
        DisplayAdjustmentKind.Sharpness => Sharpness,
        DisplayAdjustmentKind.Gamma => Gamma,
        _ => null
    };

    internal GameDisplayProfile WithValue(DisplayAdjustmentKind kind, int? value) => kind switch
    {
        DisplayAdjustmentKind.Brightness => this with { Brightness = value },
        DisplayAdjustmentKind.Contrast => this with { Contrast = value },
        DisplayAdjustmentKind.Saturation => this with { Saturation = value },
        DisplayAdjustmentKind.Hue => this with { Hue = value },
        DisplayAdjustmentKind.Temperature => this with { Temperature = value },
        DisplayAdjustmentKind.Sharpness => this with { Sharpness = value },
        DisplayAdjustmentKind.Gamma => this with { Gamma = value },
        _ => this
    };
}

internal enum DisplayAdjustmentKind
{
    Brightness,
    Contrast,
    Saturation,
    Hue,
    Temperature,
    Sharpness,
    Gamma
}
