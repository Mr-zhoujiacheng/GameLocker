namespace GameLocker.Models;

internal sealed record GameLibraryEntry
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public string Target { get; init; } = "";
    public string? Arguments { get; init; }
    public string? WorkingDirectory { get; init; }
    public string? Executable { get; init; }
    public string? InstallDirectory { get; init; }
    public string? Platform { get; init; }
    public string? PlatformId { get; init; }
    public bool Favorite { get; init; }
    public DateTimeOffset? LastLaunched { get; init; }
    public int LocalPlaytimeSeconds { get; init; }
    public int? PlatformPlaytimeMinutes { get; init; }
    public Dictionary<string, int>? DailyPlaytimeSeconds { get; init; }
    public string? CustomName { get; init; }
    public string? CustomCover { get; init; }
    public string? CustomHero { get; init; }
    public string? CustomDescription { get; init; }
    public GameLibraryMetadata? Metadata { get; init; }
    public GameLibraryProfile Profile { get; init; } = new();

    public string DisplayName => CustomName ?? Metadata?.Name ?? Name;
    public string? Description => CustomDescription ?? Metadata?.Description;
    public string? Cover => CustomCover ?? Metadata?.Cover;
    public string? Hero => CustomHero ?? Metadata?.Hero;
    public bool IsPlatformGame => !string.IsNullOrWhiteSpace(Platform);

    public string? CoverPath
    {
        get
        {
            if (Cover is { Length: > 0 } cover && Path.GetFileName(cover) == cover)
            {
                var path = Path.Combine(Services.GameLibraryStore.DirectoryPath, "game-library-covers", cover);
                if (File.Exists(path)) return path;
            }
            return Services.IconExtractService.CachedIconPath(Executable ?? Target);
        }
    }

    /// <summary>详情页专用宽屏长背景壁纸（绝不回退到竖版封面或程序图标）。</summary>
    public string? HeroPath
    {
        get
        {
            if (Hero is { Length: > 0 } hero && Path.GetFileName(hero) == hero)
            {
                var path = Path.Combine(Services.GameLibraryStore.DirectoryPath, "game-library-covers", hero);
                if (File.Exists(path)) return path;
            }
            return null;
        }
    }

    public string SourceLabel => !IsAvailable ? "入口不可用" : Services.GameLibraryScraper.IsPending(Id)
        ? $"{Platform ?? "本地"} · 查询中" : Metadata is null ? $"{Platform ?? "本地"} · 资料待匹配" : Platform ?? "本地";

    public bool IsAvailable => InstallDirectory is { Length: > 0 } folder && !Directory.Exists(folder)
        ? false : LaunchKind == LaunchKind.Url || Target.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase)
            || File.Exists(Target);

    public LaunchKind LaunchKind => Uri.TryCreate(Target, UriKind.Absolute, out var uri) && !uri.IsFile
        && !Target.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase)
        ? LaunchKind.Url : LaunchKind.App;

    public LaunchItem CreateLaunchItem() => new()
    {
        Name = DisplayName,
        Target = Target,
        Kind = LaunchKind,
        Arguments = Arguments,
        WorkingDirectory = WorkingDirectory,
        LaunchIdentity = "game-library:" + Id.ToString("N")
    };

    public override string ToString() => DisplayName;
}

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
}
