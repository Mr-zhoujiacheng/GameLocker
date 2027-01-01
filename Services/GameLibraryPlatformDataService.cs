using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using GameLocker.Models;
using Microsoft.Win32;

namespace GameLocker.Services;

internal sealed record GameAchievementItem(
    string ApiName,
    string Name,
    string Description,
    bool Unlocked,
    DateTimeOffset? UnlockedAt,
    bool Hidden,
    Uri? IconUri);

internal sealed record GameAchievementSummary(
    int UnlockedCount,
    int TotalCount,
    IReadOnlyList<GameAchievementItem> Items,
    string PlatformName,
    string? StatusMessage = null)
{
    public double ProgressPercent => TotalCount > 0 ? Math.Clamp(UnlockedCount * 100.0 / TotalCount, 0, 100) : 0;
}

internal sealed record GamePlaytimeInfo(
    int TotalSeconds,
    int RecentTwoWeeksSeconds,
    bool FromPlatform,
    string SourceLabel);

internal sealed record DailyPlayPoint(
    DateOnly Date,
    int Seconds,
    bool IsToday);

internal sealed record GameMemorySummary(
    int TotalPlaytimeSeconds,
    int RecentTwoWeeksSeconds,
    int PlayCount,
    bool PlayCountEstimated,
    int ActiveDays,
    DateTimeOffset? FirstPlayedAt,
    DateTimeOffset? LastPlayedAt,
    int LongestSessionSeconds,
    int LastSessionSeconds,
    int AverageSessionSeconds,
    int CompanionDays,
    string MilestoneTitle,
    IReadOnlyList<DailyPlayPoint> Recent7Days);

internal sealed record GameScreenshotItem(
    string FilePath,
    string ThumbnailPath,
    DateTimeOffset CapturedAt,
    bool IsVideo,
    string Source);

/// <summary>
/// 平台游玩时间、本地空间占用、截图相册与成就解析服务：
/// - Steam 游玩时间：直接解析本地 userdata/&lt;accountId&gt;/config/localconfig.vdf（含总时长与近两周时长）；
/// - Steam 磁盘占用：优先读取 steamapps/appmanifest_&lt;appid&gt;.acf 的 SizeOnDisk，非 Steam 回退后台目录统计；
/// - Steam 成就系统：解析本地 appcache/stats/UserGameStatsSchema_&lt;appid&gt;.bin 与 UserGameStats_&lt;accountId&gt;_&lt;appid&gt;.bin；
/// - 游戏截图相册：聚合 Steam 本地截图目录、游戏目录 Screenshots 及 Windows 截图/录屏目录；
/// - 非平台导入游戏：使用本地自动记录的游玩时长与近 14 天统计，不展示成就系统。
/// </summary>
internal static partial class GameLibraryPlatformDataService
{
    private const ulong SteamId64Base = 76561197960265728UL;
    private static readonly TimeSpan AchievementCacheTtl = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan SizeCacheTtl = TimeSpan.FromMinutes(10);

    private sealed record AchievementCacheEntry(GameAchievementSummary Summary, long CachedAtMs);
    private sealed record SizeCacheEntry(long? Bytes, long CachedAtMs);
    private static readonly ConcurrentDictionary<Guid, AchievementCacheEntry> AchievementCache = new();
    private static readonly ConcurrentDictionary<Guid, SizeCacheEntry> SizeCache = new();

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".webp", ".bmp" };
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mkv", ".webm", ".avi" };

    internal static void InvalidateAchievements(Guid gameId) => AchievementCache.TryRemove(gameId, out _);

    internal static bool TryGetCachedAchievements(Guid gameId, out GameAchievementSummary summary)
    {
        if (AchievementCache.TryGetValue(gameId, out var entry)
            && Environment.TickCount64 - entry.CachedAtMs < AchievementCacheTtl.TotalMilliseconds)
        {
            summary = entry.Summary;
            return true;
        }
        summary = null!;
        return false;
    }

    internal static bool TryGetCachedInstallSize(Guid gameId, out long? bytes)
    {
        if (SizeCache.TryGetValue(gameId, out var entry)
            && Environment.TickCount64 - entry.CachedAtMs < SizeCacheTtl.TotalMilliseconds)
        {
            bytes = entry.Bytes;
            return true;
        }
        bytes = null;
        return false;
    }

    private static readonly object PlaytimeCacheLock = new();
    private static readonly Dictionary<string, (DateTime WriteUtc, long Length, long CheckedAtMs, Dictionary<string, (int TotalMinutes, int TwoWeeksMinutes)> Map)> SteamVdfPlaytimeCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (DateTime WriteUtc, long Length, long CheckedAtMs, Dictionary<string, int> Map)> EpicPlaytimeCache = new(StringComparer.OrdinalIgnoreCase);
    private static string[]? _cachedSteamAccounts;
    private static string? _cachedSteamAccountsRoot;
    private static long _cachedSteamAccountsAtMs;
    private static string? _cachedSteamPath;
    private static long _cachedSteamPathAtMs;
    private static bool _hasCachedSteamPath;
    private static string[]? _cachedEpicPlaytimeFiles;
    private static long _cachedEpicPlaytimeFilesAtMs;
    private const long PlaytimeFileVerifyTtlMs = 30_000;

    /// <summary>后台线程预热 Steam/Epic 游玩时长缓存，避免在 UI 线程首次解析 localconfig.vdf 造成卡顿。</summary>
    internal static void WarmupPlaytime(GameLibraryEntry game)
    {
        try
        {
            if (game.IsPlatformGame)
                _ = TryReadPlatformPlaytime(game);
        }
        catch { }
    }

    internal static void WarmupLibraryPlaytime(IReadOnlyList<GameLibraryEntry> games)
    {
        var warmedSteam = false;
        var warmedEpic = false;
        for (var i = 0; i < games.Count; i++)
        {
            var g = games[i];
            if (!g.IsPlatformGame) continue;
            if (!warmedSteam && string.Equals(g.Platform, "Steam", StringComparison.OrdinalIgnoreCase))
            {
                warmedSteam = true;
                WarmupPlaytime(g);
            }
            else if (!warmedEpic && string.Equals(g.Platform, "Epic", StringComparison.OrdinalIgnoreCase))
            {
                warmedEpic = true;
                WarmupPlaytime(g);
            }
            if (warmedSteam && warmedEpic) break;
        }
    }

    internal static GamePlaytimeInfo GetPlaytime(GameLibraryEntry game)
    {
        var localRecent = ComputeLocalRecentTwoWeeksSeconds(game);
        if (game.IsPlatformGame)
        {
            var platformPlay = TryReadPlatformPlaytime(game);
            if (platformPlay is { } play)
            {
                // 异步回写缓存到仓库记录，绝不在 UI 线程同步写 JSON 落盘
                if (game.PlatformPlaytimeMinutes != play.TotalMinutes)
                {
                    var gameId = game.Id;
                    var totalMinutes = play.TotalMinutes;
                    _ = Task.Run(() =>
                    {
                        try { GameLibraryStore.Update(gameId, current => current.PlatformPlaytimeMinutes == totalMinutes ? current : current with { PlatformPlaytimeMinutes = totalMinutes }); }
                        catch { }
                    });
                }
                return new GamePlaytimeInfo(
                    Math.Max(0, play.TotalMinutes) * 60,
                    Math.Max(0, play.TwoWeeksMinutes) * 60,
                    FromPlatform: true,
                    game.Platform!);
            }

            if (game.PlatformPlaytimeMinutes is { } cachedMinutes && cachedMinutes > 0)
                return new GamePlaytimeInfo(cachedMinutes * 60, localRecent, FromPlatform: true, game.Platform!);

            // 其它平台暂无本地时长文件时，回退到本地游玩计时
            return new GamePlaytimeInfo(Math.Max(0, game.LocalPlaytimeSeconds), localRecent, FromPlatform: false, "本地计时");
        }

        return new GamePlaytimeInfo(Math.Max(0, game.LocalPlaytimeSeconds), localRecent, FromPlatform: false, "本地计时");
    }

    private static int ComputeLocalRecentTwoWeeksSeconds(GameLibraryEntry game)
    {
        if (game.DailyPlaytimeSeconds is not { Count: > 0 } daily) return 0;
        var cutoff = DateTime.Now.AddDays(-13).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var sum = 0;
        foreach (var (dateKey, seconds) in daily)
        {
            if (seconds > 0 && string.CompareOrdinal(dateKey, cutoff) >= 0)
                sum += seconds;
        }
        return sum;
    }

    internal static bool SupportsLocalAchievements(GameLibraryEntry game) =>
        game.IsPlatformGame && string.Equals(game.Platform, "Steam", StringComparison.OrdinalIgnoreCase);

    internal static GameMemorySummary BuildGameMemories(GameLibraryEntry game, GamePlaytimeInfo? playtimeOverride = null)
    {
        var playtime = playtimeOverride ?? GetPlaytime(game);
        var today = DateOnly.FromDateTime(DateTime.Now);
        var daily = game.DailyPlaytimeSeconds;

        var activeDailyDays = 0;
        DateOnly? earliestDailyDate = null;
        if (daily is { Count: > 0 })
        {
            foreach (var (key, secs) in daily)
            {
                if (secs <= 0) continue;
                activeDailyDays++;
                if (DateOnly.TryParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                    && (earliestDailyDate is null || d < earliestDailyDate.Value))
                {
                    earliestDailyDate = d;
                }
            }
        }

        var recent7 = new List<DailyPlayPoint>(7);
        for (var offset = -6; offset <= 0; offset++)
        {
            var day = today.AddDays(offset);
            var key = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var secs = daily is not null && daily.TryGetValue(key, out var val) && val > 0 ? val : 0;
            recent7.Add(new DailyPlayPoint(day, secs, offset == 0));
        }

        var hasAnyPlayHistory = game.LaunchCount > 0
            || game.LastLaunched.HasValue
            || playtime.TotalSeconds >= 60
            || activeDailyDays > 0;

        var playCountEstimated = game.LaunchCount <= 0 && hasAnyPlayHistory;
        var playCount = game.LaunchCount > 0
            ? Math.Max(game.LaunchCount, activeDailyDays)
            : (hasAnyPlayHistory ? Math.Max(activeDailyDays, 1) : 0);

        var activeDays = activeDailyDays > 0
            ? activeDailyDays
            : (hasAnyPlayHistory ? 1 : 0);

        DateTimeOffset? firstPlayedAt = game.FirstLaunched ?? game.LastLaunched;
        if (earliestDailyDate is { } ed)
        {
            var earliestOffset = new DateTimeOffset(ed.ToDateTime(TimeOnly.MinValue));
            if (firstPlayedAt is null || earliestOffset < firstPlayedAt.Value)
                firstPlayedAt = earliestOffset;
        }

        var companionDays = firstPlayedAt is { } first
            ? Math.Max(1, (today.DayNumber - DateOnly.FromDateTime(first.LocalDateTime).DayNumber) + 1)
            : 0;

        var longest = Math.Max(0, game.LongestSessionSeconds);
        if (longest == 0 && playCount == 1 && playtime.TotalSeconds > 0)
            longest = playtime.TotalSeconds;
        var lastSession = Math.Max(0, game.LastSessionSeconds);
        var avgSession = playCount > 0 && playtime.TotalSeconds > 0
            ? playtime.TotalSeconds / playCount
            : 0;

        var milestone = ResolveMemoryMilestone(playtime.TotalSeconds, playCount);

        return new GameMemorySummary(
            playtime.TotalSeconds,
            playtime.RecentTwoWeeksSeconds,
            playCount,
            playCountEstimated,
            activeDays,
            firstPlayedAt,
            game.LastLaunched,
            longest,
            lastSession,
            avgSession,
            companionDays,
            milestone,
            recent7);
    }

    private static string ResolveMemoryMilestone(int totalSeconds, int playCount)
    {
        if (totalSeconds < 60 && playCount <= 0) return "等待启程";
        if (totalSeconds >= 100 * 3600) return "百时传奇";
        if (totalSeconds >= 30 * 3600) return "深度沉浸";
        if (totalSeconds >= 10 * 3600) return "流连忘返";
        if (totalSeconds >= 3600 || playCount >= 5) return "渐入佳境";
        return "初次相遇";
    }

    internal static (string Number, string Unit) FormatPlaytimeParts(int totalSeconds)
    {
        if (totalSeconds <= 0) return ("0", "分钟");
        if (totalSeconds < 60) return ("<1", "分钟");
        if (totalSeconds < 3600) return ($"{totalSeconds / 60}", "分钟");
        var hours = totalSeconds / 3600.0;
        return hours >= 100
            ? ($"{Math.Round(hours):0}", "小时")
            : (hours.ToString("0.#", CultureInfo.InvariantCulture), "小时");
    }

    internal static string FormatPlaytime(int totalSeconds)
    {
        if (totalSeconds <= 0) return "尚未游玩";
        if (totalSeconds < 60) return "不足 1 分钟";
        if (totalSeconds < 3600) return $"{totalSeconds / 60} 分钟";
        var hours = totalSeconds / 3600.0;
        return hours >= 100
            ? $"{Math.Round(hours):0} 小时"
            : $"{hours.ToString("0.#", CultureInfo.InvariantCulture)} 小时";
    }

    internal static string FormatFileSize(long bytes)
    {
        if (bytes <= 0) return "";
        const double gb = 1024d * 1024d * 1024d;
        const double mb = 1024d * 1024d;
        if (bytes >= gb) return $"{(bytes / gb).ToString("0.#", CultureInfo.InvariantCulture)} GB";
        return $"{Math.Max(1, Math.Round(bytes / mb)):0} MB";
    }

    internal static Task<long?> GetInstallSizeBytesAsync(GameLibraryEntry game, CancellationToken token)
    {
        if (TryGetCachedInstallSize(game.Id, out var cached))
            return Task.FromResult(cached);

        return Task.Run<long?>(() =>
        {
            token.ThrowIfCancellationRequested();
            long? bytes = TryReadSteamManifestSize(game);
            if (bytes is null && !string.IsNullOrWhiteSpace(game.InstallDirectory) && Directory.Exists(game.InstallDirectory))
                bytes = ComputeDirectorySize(game.InstallDirectory, token);
            SizeCache[game.Id] = new SizeCacheEntry(bytes, Environment.TickCount64);
            return bytes;
        }, token);
    }

    private static long? TryReadSteamManifestSize(GameLibraryEntry game)
    {
        if (!string.Equals(game.Platform, "Steam", StringComparison.OrdinalIgnoreCase)) return null;
        var appId = ResolveSteamAppId(game);
        if (appId is null) return null;

        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(game.InstallDirectory))
        {
            var common = Directory.GetParent(Path.TrimEndingDirectorySeparator(game.InstallDirectory));
            var steamApps = common?.Parent;
            if (steamApps is not null)
                candidates.Add(Path.Combine(steamApps.FullName, $"appmanifest_{appId}.acf"));
        }
        var steamRoot = FindSteamPath();
        if (steamRoot is not null)
            candidates.Add(Path.Combine(steamRoot, "steamapps", $"appmanifest_{appId}.acf"));

        foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(path)) continue;
            try
            {
                foreach (var rawLine in File.ReadLines(path))
                {
                    var pair = QuotedPair().Match(rawLine.Trim());
                    if (pair.Success
                        && pair.Groups[1].Value.Equals("SizeOnDisk", StringComparison.OrdinalIgnoreCase)
                        && long.TryParse(pair.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var size)
                        && size > 0)
                    {
                        return size;
                    }
                }
            }
            catch { }
        }
        return null;
    }

    private static long? ComputeDirectorySize(string directory, CancellationToken token)
    {
        try
        {
            long total = 0;
            var count = 0;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            foreach (var file in Directory.EnumerateFiles(directory, "*", options))
            {
                token.ThrowIfCancellationRequested();
                try { total += new FileInfo(file).Length; }
                catch { }
                if (++count >= 30_000) break;
            }
            return total > 0 ? total : null;
        }
        catch { return null; }
    }

    internal static Task<IReadOnlyList<GameScreenshotItem>> GetScreenshotsAsync(GameLibraryEntry game, CancellationToken token)
    {
        return Task.Run<IReadOnlyList<GameScreenshotItem>>(() =>
        {
            token.ThrowIfCancellationRequested();
            var items = new List<GameScreenshotItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1) Steam 平台本地截图目录
            var appId = ResolveSteamAppId(game);
            var steamRoot = appId is not null ? FindSteamPath() : null;
            if (appId is not null && steamRoot is not null)
            {
                foreach (var accountId in EnumerateSteamAccountIds(steamRoot))
                {
                    var dir = Path.Combine(steamRoot, "userdata", accountId, "760", "remote", appId, "screenshots");
                    if (!Directory.Exists(dir)) continue;
                    var thumbDir = Path.Combine(dir, "thumbnails");
                    foreach (var file in SafeEnumerateFiles(dir))
                    {
                        token.ThrowIfCancellationRequested();
                        var ext = Path.GetExtension(file);
                        if (!ImageExtensions.Contains(ext)) continue;
                        var full = Path.GetFullPath(file);
                        if (!seen.Add(full)) continue;
                        var thumb = Path.Combine(thumbDir, Path.GetFileName(file));
                        items.Add(new GameScreenshotItem(
                            full,
                            File.Exists(thumb) ? thumb : full,
                            SafeWriteTime(full),
                            IsVideo: false,
                            "Steam 截图"));
                    }
                }
            }

            // 2) 游戏安装目录下的 Screenshots 文件夹
            if (!string.IsNullOrWhiteSpace(game.InstallDirectory))
            {
                foreach (var sub in new[] { "Screenshots", "screenshots" })
                {
                    var dir = Path.Combine(game.InstallDirectory, sub);
                    if (!Directory.Exists(dir)) continue;
                    foreach (var file in SafeEnumerateFiles(dir))
                    {
                        token.ThrowIfCancellationRequested();
                        var ext = Path.GetExtension(file);
                        var isImage = ImageExtensions.Contains(ext);
                        var isVideo = VideoExtensions.Contains(ext);
                        if (!isImage && !isVideo) continue;
                        var full = Path.GetFullPath(file);
                        if (!seen.Add(full)) continue;
                        items.Add(new GameScreenshotItem(full, full, SafeWriteTime(full), isVideo, "游戏目录"));
                    }
                    break;
                }
            }

            // 3) Windows 截图与 Xbox Game Bar 捕获目录（按游戏名精准匹配文件名）
            var keywords = BuildMediaKeywords(game);
            if (keywords.Count > 0)
            {
                var systemDirs = new (string Path, string Label)[]
                {
                    (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Captures"), "系统捕获"),
                    (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots"), "系统截图")
                };
                foreach (var (dir, label) in systemDirs)
                {
                    if (!Directory.Exists(dir)) continue;
                    foreach (var file in SafeEnumerateFiles(dir))
                    {
                        token.ThrowIfCancellationRequested();
                        var ext = Path.GetExtension(file);
                        var isImage = ImageExtensions.Contains(ext);
                        var isVideo = VideoExtensions.Contains(ext);
                        if (!isImage && !isVideo) continue;
                        var fileName = Path.GetFileNameWithoutExtension(file);
                        if (!keywords.Any(k => fileName.Contains(k, StringComparison.OrdinalIgnoreCase))) continue;
                        var full = Path.GetFullPath(file);
                        if (!seen.Add(full)) continue;
                        items.Add(new GameScreenshotItem(full, full, SafeWriteTime(full), isVideo, label));
                    }
                }
            }

            return items
                .OrderByDescending(i => i.CapturedAt)
                .Take(24)
                .ToList();
        }, token);
    }

    internal static string GetDefaultScreenshotFolder(GameLibraryEntry game)
    {
        var appId = ResolveSteamAppId(game);
        var steamRoot = appId is not null ? FindSteamPath() : null;
        if (appId is not null && steamRoot is not null)
        {
            foreach (var accountId in EnumerateSteamAccountIds(steamRoot))
            {
                var dir = Path.Combine(steamRoot, "userdata", accountId, "760", "remote", appId, "screenshots");
                if (Directory.Exists(dir)) return dir;
            }
        }
        var captures = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Captures");
        if (Directory.Exists(captures)) return captures;
        var screenshots = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
        if (Directory.Exists(screenshots)) return screenshots;
        return Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
    }

    private static IEnumerable<string> SafeEnumerateFiles(string directory)
    {
        try { return Directory.EnumerateFiles(directory); }
        catch { return []; }
    }

    private static DateTimeOffset SafeWriteTime(string path)
    {
        try { return new DateTimeOffset(File.GetLastWriteTime(path)); }
        catch { return DateTimeOffset.MinValue; }
    }

    private static List<string> BuildMediaKeywords(GameLibraryEntry game)
    {
        var list = new List<string>();
        void Add(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            var trimmed = raw.Trim();
            if (trimmed.Length >= 2 && !list.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                list.Add(trimmed);
            foreach (var part in trimmed.Split([':', '：', '-', '—'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (part.Length >= 3 && !list.Contains(part, StringComparer.OrdinalIgnoreCase))
                    list.Add(part);
            }
        }
        Add(game.Metadata?.Name);
        Add(game.Metadata?.OriginalName);
        Add(game.Name);
        if (!string.IsNullOrWhiteSpace(game.Executable))
            Add(Path.GetFileNameWithoutExtension(game.Executable));
        return list;
    }

    internal static Task<GameAchievementSummary?> GetAchievementsAsync(
        GameLibraryEntry game, CancellationToken token, bool forceRefresh = false)
    {
        // 手动添加的非平台游戏不显示成就
        if (!game.IsPlatformGame) return Task.FromResult<GameAchievementSummary?>(null);

        if (!forceRefresh && TryGetCachedAchievements(game.Id, out var cached))
            return Task.FromResult<GameAchievementSummary?>(cached);

        return Task.Run<GameAchievementSummary?>(() =>
        {
            token.ThrowIfCancellationRequested();
            var summary = LoadPlatformAchievements(game);
            if (summary is not null)
                AchievementCache[game.Id] = new AchievementCacheEntry(summary, Environment.TickCount64);
            return summary;
        }, token);
    }

    private static string[] GetCachedSteamAccountIds(string steamRoot)
    {
        var now = Environment.TickCount64;
        lock (PlaytimeCacheLock)
        {
            if (_cachedSteamAccounts is not null
                && string.Equals(_cachedSteamAccountsRoot, steamRoot, StringComparison.OrdinalIgnoreCase)
                && now - _cachedSteamAccountsAtMs < PlaytimeFileVerifyTtlMs)
            {
                return _cachedSteamAccounts;
            }
        }
        var accounts = EnumerateSteamAccountIds(steamRoot).ToArray();
        lock (PlaytimeCacheLock)
        {
            _cachedSteamAccounts = accounts;
            _cachedSteamAccountsRoot = steamRoot;
            _cachedSteamAccountsAtMs = now;
        }
        return accounts;
    }

    private static (int TotalMinutes, int TwoWeeksMinutes)? TryReadPlatformPlaytime(GameLibraryEntry game)
    {
        if (string.Equals(game.Platform, "Epic", StringComparison.OrdinalIgnoreCase))
            return TryReadEpicPlaytime(game);

        if (!string.Equals(game.Platform, "Steam", StringComparison.OrdinalIgnoreCase))
            return null;

        var appId = ResolveSteamAppId(game);
        if (appId is null) return null;

        var steamRoot = FindSteamPath();
        if (steamRoot is null) return null;

        foreach (var accountId in GetCachedSteamAccountIds(steamRoot))
        {
            var localConfig = Path.Combine(steamRoot, "userdata", accountId, "config", "localconfig.vdf");
            var map = GetOrParseSteamLocalConfigPlaytimeMap(localConfig);
            if (map is not null && map.TryGetValue(appId, out var play))
                return play;
        }
        return null;
    }

    private static string[] GetCachedEpicPlaytimeFiles()
    {
        var now = Environment.TickCount64;
        lock (PlaytimeCacheLock)
        {
            if (_cachedEpicPlaytimeFiles is not null && now - _cachedEpicPlaytimeFilesAtMs < PlaytimeFileVerifyTtlMs)
                return _cachedEpicPlaytimeFiles;
        }

        var files = new List<string>();
        try
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var cacheRoot = Path.Combine(local, "com.epicgames.eglv2", "cache");
            if (Directory.Exists(cacheRoot))
            {
                foreach (var envDir in Directory.EnumerateDirectories(cacheRoot))
                {
                    var accountRoot = Path.Combine(envDir, "account");
                    if (!Directory.Exists(accountRoot)) continue;
                    foreach (var accountDir in Directory.EnumerateDirectories(accountRoot))
                        files.Add(Path.Combine(accountDir, "playtime-cache.json"));
                }
            }
        }
        catch { }

        var result = files.ToArray();
        lock (PlaytimeCacheLock)
        {
            _cachedEpicPlaytimeFiles = result;
            _cachedEpicPlaytimeFilesAtMs = now;
        }
        return result;
    }

    private static (int TotalMinutes, int TwoWeeksMinutes)? TryReadEpicPlaytime(GameLibraryEntry game)
    {
        var (_, _, artifactId) = GameLibraryScraper.ParseEpicPlatformId(game.PlatformId);
        if (string.IsNullOrWhiteSpace(artifactId)) return null;

        try
        {
            foreach (var path in GetCachedEpicPlaytimeFiles())
            {
                var map = GetOrParseEpicPlaytimeMap(path);
                if (map is not null && map.TryGetValue(artifactId, out var minutes))
                    return (minutes, 0);
            }
        }
        catch { }
        return null;
    }

    private static Dictionary<string, int>? GetOrParseEpicPlaytimeMap(string path)
    {
        var now = Environment.TickCount64;
        lock (PlaytimeCacheLock)
        {
            if (EpicPlaytimeCache.TryGetValue(path, out var fast)
                && now - fast.CheckedAtMs < PlaytimeFileVerifyTtlMs)
                return fast.Map;
        }

        FileInfo info;
        try { info = new FileInfo(path); }
        catch { return null; }
        if (!info.Exists) return null;

        var writeUtc = info.LastWriteTimeUtc;
        var length = info.Length;
        lock (PlaytimeCacheLock)
        {
            if (EpicPlaytimeCache.TryGetValue(path, out var hit)
                && hit.WriteUtc == writeUtc && hit.Length == length)
            {
                EpicPlaytimeCache[path] = (writeUtc, length, now, hit.Map);
                return hit.Map;
            }
        }

        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && doc.RootElement.TryGetProperty("items", out var items)
                && items.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    if (item.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                    if (!item.TryGetProperty("artifactId", out var idProp)
                        || idProp.ValueKind != System.Text.Json.JsonValueKind.String
                        || idProp.GetString() is not { Length: > 0 } id)
                        continue;
                    if (item.TryGetProperty("totalTime", out var timeProp) && timeProp.TryGetInt64(out var seconds) && seconds > 0)
                        map[id] = (int)(seconds / 60);
                }
            }
        }
        catch { }

        lock (PlaytimeCacheLock)
            EpicPlaytimeCache[path] = (writeUtc, length, now, map);
        return map;
    }

    private static GameAchievementSummary? LoadPlatformAchievements(GameLibraryEntry game)
    {
        if (!game.IsPlatformGame) return null;

        if (string.Equals(game.Platform, "Steam", StringComparison.OrdinalIgnoreCase))
            return LoadSteamAchievements(game);

        var platformName = game.Platform!;
        return new GameAchievementSummary(
            0, 0, [], platformName,
            $"暂不支持直接读取 {platformName} 本地成就记录");
    }

    private static GameAchievementSummary LoadSteamAchievements(GameLibraryEntry game)
    {
        var appId = ResolveSteamAppId(game);
        if (appId is null)
            return new GameAchievementSummary(0, 0, [], "Steam", "未识别到 Steam AppID");

        var steamRoot = FindSteamPath();
        if (steamRoot is null)
            return new GameAchievementSummary(0, 0, [], "Steam", "未检测到本机 Steam 安装目录");

        var statsDir = Path.Combine(steamRoot, "appcache", "stats");
        var schemaPath = Path.Combine(statsDir, $"UserGameStatsSchema_{appId}.bin");
        if (!File.Exists(schemaPath))
            return new GameAchievementSummary(0, 0, [], "Steam", "本地尚无 Steam 成就缓存，启动一次游戏后即可同步");

        try
        {
            var schemaRoot = ParseBinaryVdf(File.ReadAllBytes(schemaPath));
            if (!TryGetMap(schemaRoot, appId, out var appSchema)
                || !TryGetMap(appSchema, "stats", out var statsMap))
                return new GameAchievementSummary(0, 0, [], "Steam", "此游戏在 Steam 上未配置成就");

            Dictionary<string, object>? userCache = null;
            foreach (var accountId in EnumerateSteamAccountIds(steamRoot))
            {
                var userPath = Path.Combine(statsDir, $"UserGameStats_{accountId}_{appId}.bin");
                if (!File.Exists(userPath)) continue;
                var userRoot = ParseBinaryVdf(File.ReadAllBytes(userPath));
                if (TryGetMap(userRoot, "cache", out var cache))
                {
                    userCache = cache;
                    break;
                }
            }

            // 回退：扫描任意账号的该游戏用户统计文件
            if (userCache is null && Directory.Exists(statsDir))
            {
                var fallbackFile = Directory.EnumerateFiles(statsDir, $"UserGameStats_*_{appId}.bin")
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
                if (fallbackFile is not null)
                {
                    var userRoot = ParseBinaryVdf(File.ReadAllBytes(fallbackFile));
                    TryGetMap(userRoot, "cache", out userCache);
                }
            }

            var items = new List<GameAchievementItem>();
            foreach (var (statId, rawStat) in statsMap)
            {
                if (rawStat is not Dictionary<string, object> statMap
                    || !TryGetMap(statMap, "bits", out var bitsMap))
                    continue;

                uint bitMask = 0;
                Dictionary<string, object>? unlockTimes = null;
                if (userCache is not null && TryGetMap(userCache, statId, out var userStat))
                {
                    if (userStat.TryGetValue("data", out var rawData) && TryReadInt(rawData, out var dataInt))
                        bitMask = unchecked((uint)dataInt);
                    TryGetMap(userStat, "AchievementTimes", out unlockTimes);
                }

                foreach (var (bitKey, rawBit) in bitsMap)
                {
                    if (rawBit is not Dictionary<string, object> bitMap) continue;
                    var apiName = ReadString(bitMap, "name") ?? $"{statId}_{bitKey}";
                    TryGetMap(bitMap, "display", out var display);

                    var unlocked = false;
                    if (int.TryParse(bitKey, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bitIndex)
                        && bitIndex is >= 0 and < 32)
                    {
                        unlocked = (bitMask & (1u << bitIndex)) != 0;
                    }

                    DateTimeOffset? unlockedAt = null;
                    if (unlockTimes is not null && unlockTimes.TryGetValue(bitKey, out var rawTs)
                        && TryReadLong(rawTs, out var unixTs) && unixTs > 0)
                    {
                        unlocked = true;
                        unlockedAt = DateTimeOffset.FromUnixTimeSeconds(unixTs);
                    }

                    var hidden = ReadFlag(display, "hidden");
                    var title = ReadLocalized(display, "name") ?? apiName;
                    var desc = ReadLocalized(display, "desc") ?? "";
                    if (hidden && !unlocked)
                    {
                        if (string.IsNullOrWhiteSpace(title)) title = "隐藏成就";
                        if (string.IsNullOrWhiteSpace(desc)) desc = "隐藏成就，解锁后显示达成条件";
                    }

                    var iconHash = unlocked
                        ? (ReadString(display, "icon") ?? ReadString(display, "icongray"))
                        : (ReadString(display, "icongray") ?? ReadString(display, "icon"));
                    Uri? iconUri = !string.IsNullOrWhiteSpace(iconHash)
                        && Uri.TryCreate($"https://shared.fastly.steamstatic.com/community_assets/images/apps/{appId}/{iconHash}", UriKind.Absolute, out var uri)
                        ? uri : null;

                    items.Add(new GameAchievementItem(apiName, title, desc, unlocked, unlockedAt, hidden, iconUri));
                }
            }

            if (items.Count == 0)
                return new GameAchievementSummary(0, 0, [], "Steam", "此游戏在 Steam 上未配置成就");

            // 排序：已解锁（按最近解锁倒序） -> 未解锁可见成就 -> 未解锁隐藏成就
            var ordered = items
                .OrderByDescending(i => i.Unlocked)
                .ThenByDescending(i => i.UnlockedAt ?? DateTimeOffset.MinValue)
                .ThenBy(i => i.Hidden)
                .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            var unlockedCount = ordered.Count(i => i.Unlocked);
            return new GameAchievementSummary(unlockedCount, ordered.Count, ordered, "Steam");
        }
        catch (Exception error)
        {
            DebugLog.Write($"[平台成就] Steam {appId} 解析失败：{error.GetType().Name} {error.Message}");
            return new GameAchievementSummary(0, 0, [], "Steam", "Steam 成就缓存解析失败");
        }
    }

    private static string? ResolveSteamAppId(GameLibraryEntry game)
    {
        if (!string.IsNullOrWhiteSpace(game.PlatformId) && uint.TryParse(game.PlatformId, out var pid) && pid > 0)
            return pid.ToString(CultureInfo.InvariantCulture);
        if (game.Metadata?.Source == "Steam" && uint.TryParse(game.Metadata.ExternalId, out var mid) && mid > 0)
            return mid.ToString(CultureInfo.InvariantCulture);
        return null;
    }

    private static string? FindSteamPath()
    {
        var now = Environment.TickCount64;
        lock (PlaytimeCacheLock)
        {
            if (_hasCachedSteamPath && now - _cachedSteamPathAtMs < PlaytimeFileVerifyTtlMs)
                return _cachedSteamPath;
        }

        string? resolved = null;
        try
        {
            var path = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
                ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                resolved = path;
        }
        catch { }

        lock (PlaytimeCacheLock)
        {
            _cachedSteamPath = resolved;
            _cachedSteamPathAtMs = now;
            _hasCachedSteamPath = true;
        }
        return resolved;
    }

    private static IReadOnlyList<string> EnumerateSteamAccountIds(string steamRoot)
    {
        var ids = new List<(string AccountId, int Priority, long Timestamp)>();
        var loginUsers = Path.Combine(steamRoot, "config", "loginusers.vdf");
        if (File.Exists(loginUsers))
        {
            try
            {
                var currentSteam64 = "";
                var priority = 0;
                long ts = 0;
                var depth = 0;
                foreach (var rawLine in File.ReadLines(loginUsers))
                {
                    var line = rawLine.Trim();
                    if (line == "{") { depth++; continue; }
                    if (line == "}")
                    {
                        if (depth == 2 && ulong.TryParse(currentSteam64, out var id64) && id64 > SteamId64Base)
                        {
                            ids.Add(((id64 - SteamId64Base).ToString(CultureInfo.InvariantCulture), priority, ts));
                            currentSteam64 = "";
                            priority = 0;
                            ts = 0;
                        }
                        depth = Math.Max(0, depth - 1);
                        continue;
                    }
                    if (depth == 1)
                    {
                        var keyMatch = QuotedSingle().Match(line);
                        if (keyMatch.Success && ulong.TryParse(keyMatch.Groups[1].Value, out _))
                            currentSteam64 = keyMatch.Groups[1].Value;
                    }
                    else if (depth == 2)
                    {
                        var pair = QuotedPair().Match(line);
                        if (!pair.Success) continue;
                        var k = pair.Groups[1].Value;
                        var v = pair.Groups[2].Value;
                        if (k.Equals("MostRecent", StringComparison.OrdinalIgnoreCase) && v == "1") priority += 10;
                        else if (k.Equals("AutoLogin", StringComparison.OrdinalIgnoreCase) && v == "1") priority += 5;
                        else if (k.Equals("timestamp", StringComparison.OrdinalIgnoreCase) && long.TryParse(v, out var parsedTs)) ts = parsedTs;
                    }
                }
            }
            catch { }
        }

        var ordered = ids
            .OrderByDescending(i => i.Priority)
            .ThenByDescending(i => i.Timestamp)
            .Select(i => i.AccountId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var userdata = Path.Combine(steamRoot, "userdata");
        if (Directory.Exists(userdata))
        {
            foreach (var dir in Directory.EnumerateDirectories(userdata)
                .OrderByDescending(d => File.Exists(Path.Combine(d, "config", "localconfig.vdf"))
                    ? File.GetLastWriteTimeUtc(Path.Combine(d, "config", "localconfig.vdf"))
                    : DateTime.MinValue))
            {
                var name = Path.GetFileName(dir);
                if (uint.TryParse(name, out var id) && id > 0 && !ordered.Contains(name, StringComparer.OrdinalIgnoreCase))
                    ordered.Add(name);
            }
        }
        return ordered;
    }

    private static bool TryExtractQuotedTokens(ReadOnlySpan<char> line, out ReadOnlySpan<char> first, out ReadOnlySpan<char> second, out bool hasSecond)
    {
        first = default;
        second = default;
        hasSecond = false;
        if (line.Length < 2 || line[0] != '"') return false;
        var end1 = line[1..].IndexOf('"');
        if (end1 < 0) return false;
        first = line.Slice(1, end1);
        var rest = line[(end1 + 2)..].TrimStart();
        if (rest.Length == 0) return true;
        if (rest[0] != '"') return false;
        var end2 = rest[1..].IndexOf('"');
        if (end2 < 0) return false;
        second = rest.Slice(1, end2);
        hasSecond = true;
        return true;
    }

    private static Dictionary<string, (int TotalMinutes, int TwoWeeksMinutes)>? GetOrParseSteamLocalConfigPlaytimeMap(string path)
    {
        var now = Environment.TickCount64;
        lock (PlaytimeCacheLock)
        {
            if (SteamVdfPlaytimeCache.TryGetValue(path, out var fast)
                && now - fast.CheckedAtMs < PlaytimeFileVerifyTtlMs)
                return fast.Map;
        }

        FileInfo info;
        try { info = new FileInfo(path); }
        catch { return null; }
        if (!info.Exists) return null;

        var writeUtc = info.LastWriteTimeUtc;
        var length = info.Length;
        lock (PlaytimeCacheLock)
        {
            if (SteamVdfPlaytimeCache.TryGetValue(path, out var hit)
                && hit.WriteUtc == writeUtc && hit.Length == length)
            {
                SteamVdfPlaytimeCache[path] = (writeUtc, length, now, hit.Map);
                return hit.Map;
            }
        }

        var map = new Dictionary<string, (int TotalMinutes, int TwoWeeksMinutes)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var stack = new List<string>(16);
            string? pendingKey = null;
            var insideApps = false;
            var appsDepth = -1;
            string? currentAppId = null;
            var currentAppDepth = -1;
            var totalMinutes = 0;
            var twoWeeksMinutes = 0;

            foreach (var rawLine in File.ReadLines(path))
            {
                var line = rawLine.AsSpan().Trim();
                if (line.Length == 0) continue;

                if (line.Length == 1 && line[0] == '{')
                {
                    var key = pendingKey ?? "";
                    pendingKey = null;
                    stack.Add(key);
                    var depth = stack.Count;

                    // 定位 Software -> Valve -> Steam -> apps -> <appId>
                    if (!insideApps
                        && depth >= 4
                        && key.Equals("apps", StringComparison.OrdinalIgnoreCase)
                        && stack[depth - 2].Equals("Steam", StringComparison.OrdinalIgnoreCase))
                    {
                        insideApps = true;
                        appsDepth = depth;
                    }
                    else if (insideApps && currentAppId is null && depth == appsDepth + 1 && key.Length > 0)
                    {
                        currentAppId = key;
                        currentAppDepth = depth;
                        totalMinutes = 0;
                        twoWeeksMinutes = 0;
                    }
                    continue;
                }

                if (line.Length == 1 && line[0] == '}')
                {
                    var depth = stack.Count;
                    if (currentAppId is not null && depth == currentAppDepth)
                    {
                        map[currentAppId] = (totalMinutes, twoWeeksMinutes);
                        currentAppId = null;
                        currentAppDepth = -1;
                    }
                    else if (insideApps && depth == appsDepth)
                    {
                        insideApps = false;
                        appsDepth = -1;
                    }
                    if (depth > 0) stack.RemoveAt(depth - 1);
                    pendingKey = null;
                    continue;
                }

                if (!TryExtractQuotedTokens(line, out var tok1, out var tok2, out var hasSecond))
                    continue;

                if (hasSecond)
                {
                    pendingKey = null;
                    if (currentAppId is not null && stack.Count == currentAppDepth
                        && int.TryParse(tok2, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes))
                    {
                        if (tok1.Equals("Playtime".AsSpan(), StringComparison.OrdinalIgnoreCase))
                            totalMinutes = Math.Max(0, minutes);
                        else if (tok1.Equals("Playtime2wks".AsSpan(), StringComparison.OrdinalIgnoreCase))
                            twoWeeksMinutes = Math.Max(0, minutes);
                    }
                }
                else
                {
                    pendingKey = tok1.ToString();
                }
            }
        }
        catch (Exception error)
        {
            DebugLog.Write($"[平台时长] 读取 localconfig.vdf 失败：{error.GetType().Name}");
        }

        lock (PlaytimeCacheLock)
            SteamVdfPlaytimeCache[path] = (writeUtc, length, now, map);
        return map;
    }

    private static Dictionary<string, object> ParseBinaryVdf(byte[] data)
    {
        var pos = 0;
        return ParseBinaryVdfMap(data, ref pos, depth: 0);
    }

    private static Dictionary<string, object> ParseBinaryVdfMap(byte[] data, ref int pos, int depth)
    {
        var map = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        if (depth > 32) return map;

        while (pos < data.Length)
        {
            var type = data[pos++];
            if (type == 8) return map; // End of map
            if (pos >= data.Length) break;

            var key = ReadNullTerminatedUtf8(data, ref pos);
            object value;
            switch (type)
            {
                case 0: // Nested map
                    value = ParseBinaryVdfMap(data, ref pos, depth + 1);
                    break;
                case 1: // UTF-8 string
                    value = ReadNullTerminatedUtf8(data, ref pos);
                    break;
                case 2: // Int32
                case 4: // Pointer (32-bit)
                case 6: // Color (32-bit)
                    if (pos + 4 > data.Length) return map;
                    value = BitConverter.ToInt32(data, pos);
                    pos += 4;
                    break;
                case 3: // Float32
                    if (pos + 4 > data.Length) return map;
                    value = BitConverter.ToSingle(data, pos);
                    pos += 4;
                    break;
                case 5: // UTF-16LE WString
                    value = ReadNullTerminatedUtf16(data, ref pos);
                    break;
                case 7: // UInt64
                case 10: // Int64
                    if (pos + 8 > data.Length) return map;
                    value = BitConverter.ToUInt64(data, pos);
                    pos += 8;
                    break;
                default:
                    return map;
            }
            map[key] = value;
        }
        return map;
    }

    private static string ReadNullTerminatedUtf8(byte[] data, ref int pos)
    {
        var start = pos;
        while (pos < data.Length && data[pos] != 0) pos++;
        var text = Encoding.UTF8.GetString(data, start, pos - start);
        if (pos < data.Length) pos++;
        return text;
    }

    private static string ReadNullTerminatedUtf16(byte[] data, ref int pos)
    {
        var start = pos;
        while (pos + 1 < data.Length && (data[pos] != 0 || data[pos + 1] != 0)) pos += 2;
        var text = Encoding.Unicode.GetString(data, start, pos - start);
        if (pos + 1 < data.Length) pos += 2;
        return text;
    }

    private static bool TryGetMap(Dictionary<string, object>? map, string key, out Dictionary<string, object> result)
    {
        if (map is not null && map.TryGetValue(key, out var raw) && raw is Dictionary<string, object> child)
        {
            result = child;
            return true;
        }
        result = null!;
        return false;
    }

    private static string? ReadString(Dictionary<string, object>? map, string key) =>
        map is not null && map.TryGetValue(key, out var raw) ? raw as string : null;

    private static bool ReadFlag(Dictionary<string, object>? map, string key)
    {
        if (map is null || !map.TryGetValue(key, out var raw)) return false;
        return raw switch
        {
            int i => i != 0,
            string s => s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    private static string? ReadLocalized(Dictionary<string, object>? display, string key)
    {
        if (display is null || !display.TryGetValue(key, out var raw)) return null;
        if (raw is string direct) return direct.Trim();
        if (raw is not Dictionary<string, object> dict) return null;

        string[] priority = ["schinese", "tchinese", "english"];
        foreach (var lang in priority)
        {
            if (dict.TryGetValue(lang, out var val) && val is string text && !string.IsNullOrWhiteSpace(text))
                return text.Trim();
        }
        foreach (var val in dict.Values)
        {
            if (val is string text && !string.IsNullOrWhiteSpace(text))
                return text.Trim();
        }
        return null;
    }

    private static bool TryReadInt(object raw, out int value)
    {
        switch (raw)
        {
            case int i: value = i; return true;
            case ulong u: value = unchecked((int)u); return true;
            case string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                value = parsed; return true;
            default: value = 0; return false;
        }
    }

    private static bool TryReadLong(object raw, out long value)
    {
        switch (raw)
        {
            case int i: value = (uint)i; return true;
            case ulong u: value = unchecked((long)u); return true;
            case string s when long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                value = parsed; return true;
            default: value = 0; return false;
        }
    }

    [GeneratedRegex("^\"((?:[^\"\\\\]|\\\\.)*)\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"$")]
    private static partial Regex QuotedPair();

    [GeneratedRegex("^\"((?:[^\"\\\\]|\\\\.)*)\"$")]
    private static partial Regex QuotedSingle();
}
