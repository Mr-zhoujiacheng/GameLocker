using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using GameLocker.Models;

namespace GameLocker.Services;

internal sealed record GameNewsItem(
    string Title,
    string Summary,
    string Source,
    DateTimeOffset? PublishedAt,
    Uri? Url,
    bool IsOfficial = false,
    string? FullContent = null,
    Uri? ImageUri = null);

/// <summary>
/// 多源免密钥中文游戏新闻聚合服务：
/// 1. Steam 官方新闻接口（ISteamNews/GetNewsForApp/v2，优先官方公告与更新日志）；
/// 2. 国内中文媒体 RSS（游研社、机核 GCORES）按游戏名精准匹配；
/// 3. 优先采用 Steam 简体中文公告，缺少中文时批量翻译标题、摘要，打开详情后再翻译正文。
/// </summary>
internal static partial class GameLibraryNewsService
{
    private const int MaxItemsPerGame = 6;
    private static readonly TimeSpan GameCacheTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan EmptyGameCacheTtl = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MediaFeedTtl = TimeSpan.FromHours(6);
    private static readonly TimeSpan BingTokenTtl = TimeSpan.FromMinutes(9);
    private static readonly TimeSpan BingCooldown = TimeSpan.FromMinutes(15);

    private static string NewsCacheDir => Path.Combine(GameLibraryMediaCache.CacheRoot, "news");
    private static string FullContentCachePath => Path.Combine(NewsCacheDir, "full-content.json");
    private static readonly object DiskCacheLock = new();
    private static readonly JsonSerializerOptions CacheJsonOptions = new() { WriteIndented = false };
    private static bool _fullContentLoaded;

    private sealed class DiskNewsItemDto
    {
        public string Title { get; set; } = "";
        public string Summary { get; set; } = "";
        public string Source { get; set; } = "";
        public DateTimeOffset? PublishedAt { get; set; }
        public string? Url { get; set; }
        public bool IsOfficial { get; set; }
        public string? FullContent { get; set; }
        public string? ImageUrl { get; set; }
    }

    private sealed class DiskNewsEntryDto
    {
        public DateTimeOffset CachedAtUtc { get; set; }
        public DateTimeOffset LocalizationAttemptUtc { get; set; }
        public List<DiskNewsItemDto> Items { get; set; } = [];
    }

    private const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36";

    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 3
    })
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    private static readonly CookieContainer BingCookies = new();
    private static readonly HttpClient BingHttp = new(new HttpClientHandler
    {
        CookieContainer = BingCookies,
        UseCookies = true,
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 3
    })
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    private sealed record CacheEntry(IReadOnlyList<GameNewsItem> Items, DateTimeOffset CachedAtUtc,
        DateTimeOffset LocalizationAttemptUtc = default);
    private sealed record FeedCache(IReadOnlyList<GameNewsItem> Items, long CachedAtMs);
    private sealed record BingSession(string Ig, string Iid, string Key, string Token, long FetchedAtMs);

    private static readonly ConcurrentDictionary<Guid, CacheEntry> Cache = new();
    private static readonly ConcurrentDictionary<string, FeedCache> MediaFeeds = new();
    private static readonly ConcurrentDictionary<string, string> FullContentCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim MediaFeedLock = new(1);
    private static readonly SemaphoreSlim BingSessionLock = new(1);
    private static BingSession? _bingSession;
    private static int _bingCallSeq;
    private static long _bingDeadUntilMs;

    private static readonly (string Name, string Url)[] ChineseMediaFeeds =
    [
        ("游研社", "https://www.yystv.cn/rss/feed"),
        ("机核", "https://www.gcores.com/rss")
    ];

    static GameLibraryNewsService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("GameLocker/1.0 (+https://github.com/Mr-zhoujiacheng/GameLocker)");
        BingHttp.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
    }

    private static bool IsCacheFresh(CacheEntry entry)
    {
        var ttl = entry.Items.Count > 0 ? GameCacheTtl : EmptyGameCacheTtl;
        return DateTimeOffset.UtcNow - entry.CachedAtUtc < ttl;
    }

    private static CacheEntry? GetCached(Guid gameId)
    {
        if (Cache.TryGetValue(gameId, out var entry) && IsCacheFresh(entry))
            return entry;
        if (TryLoadDiskNews(gameId, out var diskEntry) && IsCacheFresh(diskEntry))
        {
            Cache[gameId] = diskEntry;
            return diskEntry;
        }
        return null;
    }

    internal static void Invalidate(Guid gameId)
    {
        Cache.TryRemove(gameId, out _);
        try
        {
            var path = Path.Combine(NewsCacheDir, $"{gameId:N}.json");
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    private static bool TryLoadDiskNews(Guid gameId, out CacheEntry entry)
    {
        entry = default!;
        try
        {
            var path = Path.Combine(NewsCacheDir, $"{gameId:N}.json");
            if (!File.Exists(path)) return false;
            var dto = JsonSerializer.Deserialize<DiskNewsEntryDto>(File.ReadAllText(path));
            if (dto is null) return false;
            var list = dto.Items.Select(i => new GameNewsItem(
                i.Title, StripEmbeddedMedia(i.Summary), i.Source, i.PublishedAt, SafeHttpUri(i.Url), i.IsOfficial,
                i.FullContent is null ? null : StripEmbeddedMedia(i.FullContent),
                SteamNewsImages.Normalize(SafeHttpUri(i.ImageUrl)))).ToList();
            entry = new CacheEntry(list, dto.CachedAtUtc, dto.LocalizationAttemptUtc);
            return true;
        }
        catch { return false; }
    }

    private static void SaveDiskNews(Guid gameId, CacheEntry entry)
    {
        try
        {
            Directory.CreateDirectory(NewsCacheDir);
            var path = Path.Combine(NewsCacheDir, $"{gameId:N}.json");
            var dto = new DiskNewsEntryDto
            {
                CachedAtUtc = entry.CachedAtUtc,
                LocalizationAttemptUtc = entry.LocalizationAttemptUtc,
                Items = entry.Items.Select(i => new DiskNewsItemDto
                {
                    Title = i.Title,
                    Summary = i.Summary,
                    Source = i.Source,
                    PublishedAt = i.PublishedAt,
                    Url = i.Url?.AbsoluteUri,
                    IsOfficial = i.IsOfficial,
                    FullContent = i.FullContent,
                    ImageUrl = i.ImageUri?.AbsoluteUri
                }).ToList()
            };
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(dto, CacheJsonOptions));
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }

    private static void EnsureFullContentLoaded()
    {
        if (_fullContentLoaded) return;
        lock (DiskCacheLock)
        {
            if (_fullContentLoaded) return;
            _fullContentLoaded = true;
            try
            {
                if (!File.Exists(FullContentCachePath)) return;
                var map = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FullContentCachePath));
                if (map is null) return;
                foreach (var (k, v) in map) FullContentCache.TryAdd(k, v);
            }
            catch { }
        }
    }

    private static void SaveFullContentDisk()
    {
        lock (DiskCacheLock)
        {
            try
            {
                Directory.CreateDirectory(NewsCacheDir);
                var snapshot = FullContentCache.Count > 200
                    ? FullContentCache.Take(200).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, string>(FullContentCache, StringComparer.OrdinalIgnoreCase);
                var tmp = FullContentCachePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot, CacheJsonOptions));
                File.Move(tmp, FullContentCachePath, overwrite: true);
            }
            catch { }
        }
    }

    internal static async Task<IReadOnlyList<GameNewsItem>> FetchAsync(GameLibraryEntry game, CancellationToken token, bool forceRefresh = false)
    {
        if (!forceRefresh && GetCached(game.Id) is { } cached)
        {
            // 旧版缓存可能是整页英文。只补译，不刷新新闻本身的 24 小时有效期。
            if (cached.Items.Count == 0 ||
                DateTimeOffset.UtcNow - cached.LocalizationAttemptUtc < TimeSpan.FromMinutes(10) ||
                (cached.LocalizationAttemptUtc != default && !cached.Items.Any(NeedsCardTranslation)))
                return cached.Items;

            var updatedItems = await LocalizeNewsAsync(game, cached.Items, token).ConfigureAwait(false);
            var updated = cached with { Items = updatedItems, LocalizationAttemptUtc = DateTimeOffset.UtcNow };
            if (Cache.TryUpdate(game.Id, updated, cached)) SaveDiskNews(game.Id, updated);
            return updatedItems;
        }

        // 限制 12 秒拉取窗口，且子源超时互不影响，避免单个慢源或偶发断连拖垮已成功拉取的新闻
        using var fetchCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        fetchCts.CancelAfter(TimeSpan.FromSeconds(12));

        var collected = new List<GameNewsItem>();
        if (game.IsPlatformGame)
        {
            // 平台游戏：仅使用对应平台官方新闻源，不混入第三方媒体
            collected.AddRange(await FetchPlatformNewsAsync(game, fetchCts.Token, token).ConfigureAwait(false));
        }
        else
        {
            // 非平台（手动添加）游戏：并行拉取 Steam 社区/媒体资讯与国内中文媒体 RSS，单源超时不影响另一源结果
            var mediaTask = SafeMatchChineseMediaAsync(game, fetchCts.Token, token);
            var thirdPartyTask = FetchThirdPartyNewsAsync(game, fetchCts.Token, token);
            await Task.WhenAll(mediaTask, thirdPartyTask).ConfigureAwait(false);
            collected.AddRange(await mediaTask.ConfigureAwait(false));
            collected.AddRange(await thirdPartyTask.ConfigureAwait(false));
        }

        token.ThrowIfCancellationRequested();

        // 去重并严格按发布时间倒序排列（最新新闻永远在第一个），同时间再优先官方与中文
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var picked = new List<GameNewsItem>();
        foreach (var item in collected
            .OrderByDescending(i => i.PublishedAt ?? DateTimeOffset.MinValue)
            .ThenByDescending(i => i.IsOfficial)
            .ThenByDescending(i => HasChinese(i.Title)))
        {
            var key = NormalizeKey(item.Title);
            if (key.Length == 0 || !seen.Add(key)) continue;
            picked.Add(item);
            if (picked.Count >= MaxItemsPerGame) break;
        }

        // 将英文新闻标题与摘要翻译为简体中文（翻译超时或失败时保留原文，绝不丢弃已拉取的新闻）
        var localized = await LocalizeNewsAsync(game, picked, token).ConfigureAwait(false);

        if (localized.Count > 0)
        {
            var entry = new CacheEntry(localized, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
            Cache[game.Id] = entry;
            SaveDiskNews(game.Id, entry);
        }
        else if (!forceRefresh)
        {
            // 空结果仅短暂内存缓存，不写入磁盘，避免网络抖动或尚未刮削完资料时长期锁死「暂无新闻」
            Cache[game.Id] = new CacheEntry(localized, DateTimeOffset.UtcNow);
        }
        return localized;
    }

    private static bool NeedsCardTranslation(GameNewsItem item) =>
        NeedsTranslation(item.Title) || NeedsTranslation(item.Summary);

    private static async Task<IReadOnlyList<GameNewsItem>> LocalizeNewsAsync(
        GameLibraryEntry game, IReadOnlyList<GameNewsItem> items, CancellationToken token)
    {
        items = await AddSteamAnnouncementsAsync(game, items, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return await TranslateNonChineseAsync(items, token).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<GameNewsItem>> AddSteamAnnouncementsAsync(
        GameLibraryEntry game, IReadOnlyList<GameNewsItem> items, CancellationToken token)
    {
        if (!items.Any(i => i.IsOfficial
            && !string.Equals(i.Source, "Epic 官方", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(i.Source, "Xbox 官方", StringComparison.OrdinalIgnoreCase)
            && (i.ImageUri is null || NeedsCardTranslation(i) || NeedsTranslation(i.FullContent))))
            return items;

        // 仅 l=schinese 仍可能返回英文。lang_list 按简中(6)、英文(0)请求，同一游戏按公告发布时间匹配。
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            var appId = await ResolveNewsAppIdAsync(game, timeout.Token).ConfigureAwait(false);
            if (appId is null) return items;
            var url = $"https://store.steampowered.com/events/ajaxgetadjacentpartnerevents/?appid={appId}&count_before=0&count_after=12&l=schinese&lang_list=6_0";
            using var response = await Http.GetAsync(url, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return items;
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false),
                cancellationToken: timeout.Token).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array)
                return items;

            return MergeSteamAnnouncements(items, events);
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            DebugLog.Write($"[游戏新闻] 加载中文公告和活动封面失败：{error.Message}");
            return items;
        }
    }

    internal static IReadOnlyList<GameNewsItem> MergeSteamAnnouncements(IReadOnlyList<GameNewsItem> items, JsonElement events)
    {
        var cards = items.ToArray();
        foreach (var ev in events.EnumerateArray())
        {
            if (ev.ValueKind != JsonValueKind.Object || !ev.TryGetProperty("announcement_body", out var body)
                || body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("posttime", out var date)
                || !long.TryParse(date.ToString(), out var time)) continue;
            var index = Array.FindIndex(cards, i => i.IsOfficial && i.PublishedAt?.ToUnixTimeSeconds() == time);
            if (index < 0) continue;
            var item = cards[index];
            var title = CleanText(JsonString(body, "headline"));
            var raw = JsonString(body, "body");
            var chinese = body.TryGetProperty("language", out var lang) && lang.ToString() == "6";
            var text = chinese ? CleanSteamFullText(raw) : "";
            cards[index] = item with
            {
                Title = chinese && HasChinese(title) ? title : item.Title,
                Summary = HasChinese(text) ? CleanSteamContents(raw) : item.Summary,
                FullContent = HasChinese(text) ? text : item.FullContent,
                ImageUri = GetSteamEventCover(ev, body) ?? item.ImageUri
            };
        }
        return cards;
    }

    private static Uri? GetSteamEventCover(JsonElement ev, JsonElement body)
    {
        if (JsonString(ev, "jsondata") is { Length: > 0 } json && body.TryGetProperty("clanid", out var clan)
            && uint.TryParse(clan.ToString(), out var clanId))
        {
            try
            {
                using var data = JsonDocument.Parse(json);
                if (data.RootElement.ValueKind == JsonValueKind.Object
                    && data.RootElement.TryGetProperty("localized_capsule_image", out var images) && images.ValueKind == JsonValueKind.Array)
                {
                    // 优先简中，其次英文，再取其他语言的可用封面。
                    var name = images.GetArrayLength() > 6 && images[6].ValueKind == JsonValueKind.String ? images[6].GetString() : null;
                    if (string.IsNullOrWhiteSpace(name))
                        name = images.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String)
                            .Select(i => i.GetString()).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
                    if (name is not null && !name.Contains('/')) return SafeHttpUri($"{SteamNewsImages.BaseUrl}{clanId}/{name}");
                }
            }
            catch (JsonException) { }
        }
        return ExtractInlineImage(JsonString(body, "body"));
    }

    private static async Task<IReadOnlyList<GameNewsItem>> FetchPlatformNewsAsync(GameLibraryEntry game, CancellationToken fetchToken, CancellationToken outerToken)
    {
        try
        {
            if (string.Equals(game.Platform, "Steam", StringComparison.OrdinalIgnoreCase))
                return await FetchSteamPlatformNewsAsync(game, fetchToken).ConfigureAwait(false);
            if (string.Equals(game.Platform, "Epic", StringComparison.OrdinalIgnoreCase))
                return await FetchCrossStorePlatformNewsAsync(
                    game,
                    ct => FetchEpicPlatformNewsAsync(game, ct),
                    fetchToken,
                    outerToken).ConfigureAwait(false);
            if (string.Equals(game.Platform, "Xbox / Microsoft Store", StringComparison.OrdinalIgnoreCase))
                return await FetchCrossStorePlatformNewsAsync(
                    game,
                    ct => FetchXboxPlatformNewsAsync(game, ct),
                    fetchToken,
                    outerToken).ConfigureAwait(false);
            return await FetchCrossStorePlatformNewsAsync(game, primaryFetch: null, fetchToken, outerToken).ConfigureAwait(false);
        }
        catch (Exception error) when (!outerToken.IsCancellationRequested)
        {
            DebugLog.Write($"[游戏新闻] {game.Platform} 平台新闻拉取失败：{error.GetType().Name}");
            return [];
        }
    }

    /// <summary>
    /// 非 Steam 平台（Epic / Xbox / GOG 等）新闻聚合：
    /// 平台全局博客通常只覆盖少量热门文章，并行补充该游戏对应的开发商官方公告（免第三方媒体混入）；
    /// 若独占游戏未收录于 Steam，再回退到国内中文媒体精准匹配。
    /// </summary>
    private static async Task<IReadOnlyList<GameNewsItem>> FetchCrossStorePlatformNewsAsync(
        GameLibraryEntry game,
        Func<CancellationToken, Task<IReadOnlyList<GameNewsItem>>>? primaryFetch,
        CancellationToken fetchToken,
        CancellationToken outerToken)
    {
        Task<IReadOnlyList<GameNewsItem>> primaryTask = primaryFetch is not null
            ? SafeRunWithSubTimeoutAsync(primaryFetch, TimeSpan.FromMilliseconds(3500), fetchToken, outerToken)
            : Task.FromResult<IReadOnlyList<GameNewsItem>>([]);
        var devOfficialTask = SafeFetchOfficialDeveloperNewsAsync(game, fetchToken, outerToken);

        await Task.WhenAll(primaryTask, devOfficialTask).ConfigureAwait(false);
        var list = new List<GameNewsItem>();
        list.AddRange(await primaryTask.ConfigureAwait(false));
        list.AddRange(await devOfficialTask.ConfigureAwait(false));

        if (list.Count == 0 && !fetchToken.IsCancellationRequested)
            list.AddRange(await SafeMatchChineseMediaAsync(game, fetchToken, outerToken).ConfigureAwait(false));

        return list;
    }

    private static async Task<IReadOnlyList<GameNewsItem>> SafeRunWithSubTimeoutAsync(
        Func<CancellationToken, Task<IReadOnlyList<GameNewsItem>>> fetch,
        TimeSpan subTimeout,
        CancellationToken fetchToken,
        CancellationToken outerToken)
    {
        using var subCts = CancellationTokenSource.CreateLinkedTokenSource(fetchToken);
        subCts.CancelAfter(subTimeout);
        try { return await fetch(subCts.Token).ConfigureAwait(false); }
        catch (Exception) when (!outerToken.IsCancellationRequested) { return []; }
    }

    private static async Task<IReadOnlyList<GameNewsItem>> SafeFetchOfficialDeveloperNewsAsync(
        GameLibraryEntry game, CancellationToken fetchToken, CancellationToken outerToken)
    {
        try
        {
            var appId = await ResolveNewsAppIdAsync(game, fetchToken).ConfigureAwait(false);
            if (appId is null) return [];
            var items = await FetchSteamOfficialWithFallbackAsync(appId, "官方公告", fetchToken, outerToken).ConfigureAwait(false);
            if (items.Count > 0) return items;
            // 部分老游戏在 Steam 仅发布了非 community_announcements 渠道新闻，兜底拉取全部 Steam 新闻
            return await SafeRunWithSubTimeoutAsync(
                ct => FetchSteamNewsAsync(appId, officialOnly: false, ct, officialSourceLabel: "官方公告"),
                TimeSpan.FromSeconds(4),
                fetchToken,
                outerToken).ConfigureAwait(false);
        }
        catch (Exception error) when (!outerToken.IsCancellationRequested)
        {
            DebugLog.Write($"[游戏新闻] {game.Platform} 开发商官方公告补充失败：{error.GetType().Name} {error.Message}");
            return [];
        }
    }

    /// <summary>
    /// 优先尝试 store.steampowered.com 合作方活动接口（单次请求即含简中正文与高清封面，且在 api.steampowered.com 偶发断连时更稳），
    /// 若无结果或失败再回退 ISteamNews/GetNewsForApp 接口。
    /// </summary>
    private static async Task<IReadOnlyList<GameNewsItem>> FetchSteamOfficialWithFallbackAsync(
        string appId, string officialSourceLabel, CancellationToken fetchToken, CancellationToken outerToken)
    {
        try
        {
            using var storeCts = CancellationTokenSource.CreateLinkedTokenSource(fetchToken);
            storeCts.CancelAfter(TimeSpan.FromSeconds(5));
            var fromStore = await FetchSteamPartnerEventsNewsAsync(appId, officialSourceLabel, storeCts.Token).ConfigureAwait(false);
            if (fromStore.Count > 0) return fromStore;
        }
        catch (Exception error) when (!outerToken.IsCancellationRequested)
        {
            DebugLog.Write($"[游戏新闻] Steam 商店活动接口拉取失败，切换 Steam API 兜底：{error.GetType().Name} {error.Message}");
        }

        if (fetchToken.IsCancellationRequested) return [];
        try
        {
            using var apiCts = CancellationTokenSource.CreateLinkedTokenSource(fetchToken);
            apiCts.CancelAfter(TimeSpan.FromSeconds(5));
            return await FetchSteamNewsAsync(appId, officialOnly: true, apiCts.Token, officialSourceLabel).ConfigureAwait(false);
        }
        catch (Exception error) when (!outerToken.IsCancellationRequested)
        {
            DebugLog.Write($"[游戏新闻] Steam API 公告兜底失败：{error.GetType().Name} {error.Message}");
            return [];
        }
    }

    private static async Task<IReadOnlyList<GameNewsItem>> FetchSteamPartnerEventsNewsAsync(
        string appId, string sourceLabel, CancellationToken token)
    {
        var url = $"https://store.steampowered.com/events/ajaxgetadjacentpartnerevents/?appid={appId}&count_before=0&count_after=8&l=schinese&lang_list=6_0";
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return [];
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
        if (!doc.RootElement.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<GameNewsItem>();
        foreach (var ev in events.EnumerateArray())
        {
            if (ev.ValueKind != JsonValueKind.Object) continue;
            var hasBody = ev.TryGetProperty("announcement_body", out var body) && body.ValueKind == JsonValueKind.Object;
            var title = CleanText((hasBody ? JsonString(body, "headline") : null) ?? JsonString(ev, "event_name"));
            if (string.IsNullOrWhiteSpace(title)) continue;

            var rawBody = hasBody ? JsonString(body, "body") : null;
            var summary = CleanSteamContents(rawBody);
            var fullContent = CleanSteamFullText(rawBody);
            if (string.IsNullOrWhiteSpace(summary)) summary = title;

            long unix = 0;
            if (hasBody && body.TryGetProperty("posttime", out var pt) && long.TryParse(pt.ToString(), out var parsedPt) && parsedPt > 0)
                unix = parsedPt;
            else if (ev.TryGetProperty("rtime32_start_time", out var st) && long.TryParse(st.ToString(), out var parsedSt) && parsedSt > 0)
                unix = parsedSt;
            DateTimeOffset? published = unix > 0 ? DateTimeOffset.FromUnixTimeSeconds(unix) : null;

            var gid = JsonString(ev, "gid");
            var link = !string.IsNullOrWhiteSpace(gid)
                ? SafeHttpUri($"https://store.steampowered.com/news/app/{appId}/view/{gid}")
                : SafeHttpUri($"https://store.steampowered.com/news/app/{appId}");

            var image = hasBody ? GetSteamEventCover(ev, body) : null;
            list.Add(new GameNewsItem(
                title,
                summary,
                sourceLabel,
                published,
                link,
                IsOfficial: true,
                FullContent: fullContent.Length > 0 ? fullContent : summary,
                ImageUri: image));
        }
        return list;
    }

    private static async Task<string?> ResolveNewsAppIdAsync(GameLibraryEntry game, CancellationToken token) =>
        uint.TryParse(game.PlatformId, out var id) && id > 0
            ? id.ToString(CultureInfo.InvariantCulture)
            : await GameLibraryScraper.ResolveSteamAppIdAsync(game, token).ConfigureAwait(false);

    private static async Task<IReadOnlyList<GameNewsItem>> FetchSteamPlatformNewsAsync(GameLibraryEntry game, CancellationToken token)
    {
        var appId = await ResolveNewsAppIdAsync(game, token).ConfigureAwait(false);
        if (appId is null) return [];
        // 仅拉取 Steam 官方社区公告（不混入 PC Gamer / Eurogamer 等第三方资讯），API 断连时自动切商店活动接口兜底
        return await FetchSteamOfficialWithFallbackAsync(appId, "Steam 官方", token, token).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<GameNewsItem>> FetchEpicPlatformNewsAsync(GameLibraryEntry game, CancellationToken token)
    {
        var keywords = BuildKeywords(game);
        if (keywords.Count == 0) return [];

        const string cacheKey = "platform:epic-blog";
        IReadOnlyList<GameNewsItem> feedItems;
        if (MediaFeeds.TryGetValue(cacheKey, out var cached)
            && Environment.TickCount64 - cached.CachedAtMs < MediaFeedTtl.TotalMilliseconds)
        {
            feedItems = cached.Items;
        }
        else
        {
            await MediaFeedLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (MediaFeeds.TryGetValue(cacheKey, out cached)
                    && Environment.TickCount64 - cached.CachedAtMs < MediaFeedTtl.TotalMilliseconds)
                {
                    feedItems = cached.Items;
                }
                else
                {
                    feedItems = await FetchEpicBlogAsync(token).ConfigureAwait(false);
                    MediaFeeds[cacheKey] = new FeedCache(feedItems, Environment.TickCount64);
                }
            }
            catch { feedItems = cached?.Items ?? []; }
            finally { MediaFeedLock.Release(); }
        }

        return feedItems
            .Where(item => MatchesKeywords(item, keywords))
            .Take(MaxItemsPerGame)
            .ToList();
    }

    private static async Task<IReadOnlyList<GameNewsItem>> FetchEpicBlogAsync(CancellationToken token)
    {
        const string url = "https://store-content-ipv4.ak.epicgames.com/api/zh-CN/content/blog";
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return [];
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];

        var list = new List<GameNewsItem>();
        foreach (var item in doc.RootElement.EnumerateArray().Take(60))
        {
            var title = CleanText(JsonString(item, "title"));
            if (string.IsNullOrWhiteSpace(title)) continue;

            var rawContent = JsonString(item, "content");
            var fullContent = CleanRichParagraphs(rawContent);
            var summary = CleanText(JsonString(item, "short"));
            if (string.IsNullOrWhiteSpace(summary)) summary = CleanText(rawContent);
            if (summary.Length > 180) summary = summary[..180].TrimEnd() + "…";

            var rawDate = JsonString(item, "date") ?? JsonString(item, "lastModified");
            DateTimeOffset? published = DateTimeOffset.TryParse(rawDate, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                ? parsed : null;

            var rawUrl = JsonString(item, "url");
            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                var pattern = JsonString(item, "urlPattern") ?? JsonString(item, "_urlPattern");
                if (!string.IsNullOrWhiteSpace(pattern))
                    rawUrl = pattern.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                        ? pattern
                        : "https://store.epicgames.com" + (pattern.StartsWith('/') ? pattern : "/" + pattern);
                else if (JsonString(item, "slug") is { Length: > 0 } slug)
                    rawUrl = $"https://store.epicgames.com/zh-CN/news/{slug}";
            }

            list.Add(new GameNewsItem(title, summary, "Epic 官方", published, SafeHttpUri(rawUrl), IsOfficial: true,
                FullContent: fullContent.Length > 0 ? fullContent : summary,
                ImageUri: SafeHttpUri(JsonString(item, "trendingImage")) ?? SafeHttpUri(JsonString(item, "image"))
                    ?? SafeHttpUri(JsonString(item, "featuredImage")) ?? ExtractInlineImage(rawContent)));
        }
        return list;
    }

    private static async Task<IReadOnlyList<GameNewsItem>> FetchXboxPlatformNewsAsync(GameLibraryEntry game, CancellationToken token)
    {
        var keywords = BuildKeywords(game);
        if (keywords.Count == 0) return [];
        var feedItems = await GetMediaFeedAsync("Xbox 官方", "https://news.xbox.com/en-us/feed/", token).ConfigureAwait(false);
        return feedItems
            .Where(item => MatchesKeywords(item, keywords))
            .Select(item => item with { IsOfficial = true })
            .Take(MaxItemsPerGame)
            .ToList();
    }

    private static async Task<IReadOnlyList<GameNewsItem>> FetchThirdPartyNewsAsync(GameLibraryEntry game, CancellationToken fetchToken, CancellationToken outerToken)
    {
        try
        {
            var appId = await GameLibraryScraper.ResolveSteamAppIdAsync(game, fetchToken).ConfigureAwait(false);
            if (appId is null) return [];
            return await FetchSteamNewsAsync(appId, officialOnly: false, fetchToken).ConfigureAwait(false);
        }
        catch (Exception error) when (!outerToken.IsCancellationRequested)
        {
            DebugLog.Write($"[游戏新闻] 第三方资讯拉取失败：{error.GetType().Name}");
            return [];
        }
    }

    private static async Task<IReadOnlyList<GameNewsItem>> SafeMatchChineseMediaAsync(GameLibraryEntry game, CancellationToken fetchToken, CancellationToken outerToken)
    {
        try { return await MatchChineseMediaAsync(game, fetchToken).ConfigureAwait(false); }
        catch (Exception error) when (!outerToken.IsCancellationRequested)
        {
            DebugLog.Write($"[游戏新闻] 中文媒体 RSS 匹配失败：{error.GetType().Name}");
            return [];
        }
    }

    private static async Task<IReadOnlyList<GameNewsItem>> TranslateNonChineseAsync(IReadOnlyList<GameNewsItem> items, CancellationToken token)
    {
        if (items.Count == 0) return items;

        var lines = new List<string>();
        var titleIndex = new int[items.Count];
        var summaryIndex = new int[items.Count];
        Array.Fill(titleIndex, -1);
        Array.Fill(summaryIndex, -1);

        for (var i = 0; i < items.Count; i++)
        {
            if (NeedsTranslation(items[i].Title))
            {
                titleIndex[i] = lines.Count;
                lines.Add(SingleLine(items[i].Title));
            }
            if (NeedsTranslation(items[i].Summary))
            {
                summaryIndex[i] = lines.Count;
                lines.Add(SingleLine(items[i].Summary));
            }
        }

        if (lines.Count == 0) return items;

        var translated = await TranslateNewsLinesAsync(lines, token).ConfigureAwait(false);

        var result = new List<GameNewsItem>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var title = titleIndex[i] >= 0 && titleIndex[i] < translated.Length && !string.IsNullOrWhiteSpace(translated[titleIndex[i]])
                ? translated[titleIndex[i]]!.Trim()
                : items[i].Title;
            var summary = summaryIndex[i] >= 0 && summaryIndex[i] < translated.Length && !string.IsNullOrWhiteSpace(translated[summaryIndex[i]])
                ? translated[summaryIndex[i]]!.Trim()
                : items[i].Summary;
            result.Add(items[i] with { Title = title, Summary = summary });
        }
        return result;
    }

    private static bool NeedsTranslation(string? text) =>
        !string.IsNullOrWhiteSpace(text) && !HasChinese(text) && text.Any(char.IsAsciiLetter)
        && !NewsLinkLine().IsMatch(text);

    // 公告末尾的 Steam、Discord 等链接保留原样，避免中文正文仍弹出翻译提示。
    [GeneratedRegex(@"^(?:[\w .-]{1,32}[:：]\s*)?https?://\S+$", RegexOptions.IgnoreCase)]
    private static partial Regex NewsLinkLine();

    // 新闻与屏幕 OCR 使用相同的免费翻译源。将短行合并到 400 字节以内，保留每一行的原始位置。
    private static async Task<string?[]> TranslateNewsLinesAsync(IReadOnlyList<string> lines, CancellationToken token)
    {
        var result = new string?[lines.Count];
        var batches = new List<List<int>>();
        var size = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            if (!NeedsTranslation(lines[i])) continue;
            var bytes = Encoding.UTF8.GetByteCount(lines[i]) + 1;
            if (batches.Count == 0 || size + bytes > 400)
            {
                batches.Add([]);
                size = 0;
            }
            batches[^1].Add(i);
            size += bytes;
        }
        if (batches.Count == 0) return result;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(7));
        try
        {
            using var primary = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            primary.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                await Parallel.ForEachAsync(batches, new ParallelOptions
                {
                    CancellationToken = primary.Token, MaxDegreeOfParallelism = 3
                }, async (batch, ct) =>
                {
                    var joined = string.Join("\n", batch.Select(i => lines[i]));
                    var value = await TranslateService.TranslateAsync(joined, "mymemory", null, null, "en", "zh", ct);
                    var parts = value?.Replace("\r", "").Split('\n', StringSplitOptions.TrimEntries);
                    if (parts?.Length != batch.Count) return;
                    for (var i = 0; i < batch.Count; i++)
                        if (HasChinese(parts[i])) result[batch[i]] = parts[i];
                }).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!timeout.IsCancellationRequested) { }

            var missing = batches.SelectMany(b => b).Where(i => result[i] is null).ToArray();
            if (missing.Length > 0)
            {
                var extra = await TranslateService.TranslateLinesAsync(missing.Select(i => lines[i]).ToArray(),
                    "free", null, null, "en", "zh", timeout.Token).ConfigureAwait(false);
                for (var i = 0; i < missing.Length && i < extra.Count; i++)
                    if (HasChinese(extra[i])) result[missing[i]] = extra[i];
            }
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            DebugLog.Write($"[游戏新闻] 保留未译部分的原文：{error.GetType().Name}");
        }
        token.ThrowIfCancellationRequested();
        return result;
    }

    internal static async Task<string?[]?> TranslateViaBingCnAsync(IReadOnlyList<string> lines, CancellationToken token)
    {
        if (Environment.TickCount64 < Volatile.Read(ref _bingDeadUntilMs))
            return null;

        var session = await GetBingSessionAsync(forceRefresh: false, token).ConfigureAwait(false);
        if (session is null)
        {
            Volatile.Write(ref _bingDeadUntilMs, Environment.TickCount64 + (long)BingCooldown.TotalMilliseconds);
            return null;
        }

        var output = new string?[lines.Count];
        // 每批最多 4 行且总长 <= 700 字符，避免超长被拒或换行错位
        var offset = 0;
        while (offset < lines.Count)
        {
            token.ThrowIfCancellationRequested();
            var batch = new List<string>();
            var chars = 0;
            while (offset + batch.Count < lines.Count && batch.Count < 4)
            {
                var next = lines[offset + batch.Count];
                if (batch.Count > 0 && chars + next.Length > 700) break;
                batch.Add(next);
                chars += next.Length + 1;
            }

            var translatedBatch = await CallBingTranslateBatchAsync(session, batch, token).ConfigureAwait(false);
            if (translatedBatch is null)
            {
                // 会话过期时仅刷新一次令牌重试；若仍失败则立刻冷却 BingCN 并交由备用翻译引擎，避免连续重试拖垮整页加载
                session = await GetBingSessionAsync(forceRefresh: true, token).ConfigureAwait(false);
                if (session is null)
                {
                    Volatile.Write(ref _bingDeadUntilMs, Environment.TickCount64 + (long)BingCooldown.TotalMilliseconds);
                    return offset > 0 ? output : null;
                }
                translatedBatch = await CallBingTranslateBatchAsync(session, batch, token).ConfigureAwait(false);
                if (translatedBatch is null)
                {
                    Volatile.Write(ref _bingDeadUntilMs, Environment.TickCount64 + (long)BingCooldown.TotalMilliseconds);
                    return offset > 0 ? output : null;
                }
            }

            if (translatedBatch.Length == batch.Count)
            {
                for (var i = 0; i < batch.Count; i++)
                    output[offset + i] = translatedBatch[i];
            }
            else
            {
                // 仅在接口返回有效译文但换行数不一致时才逐行兜底
                for (var i = 0; i < batch.Count; i++)
                {
                    var single = await CallBingTranslateBatchAsync(session, [batch[i]], token).ConfigureAwait(false);
                    if (single is { Length: >= 1 }) output[offset + i] = single[0];
                }
            }

            offset += batch.Count;
        }
        return output;
    }

    private static async Task<BingSession?> GetBingSessionAsync(bool forceRefresh, CancellationToken token)
    {
        var current = _bingSession;
        if (!forceRefresh && current is not null && Environment.TickCount64 - current.FetchedAtMs < BingTokenTtl.TotalMilliseconds)
            return current;

        await BingSessionLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            current = _bingSession;
            if (!forceRefresh && current is not null && Environment.TickCount64 - current.FetchedAtMs < BingTokenTtl.TotalMilliseconds)
                return current;

            using var resp = await BingHttp.GetAsync("https://cn.bing.com/translator", token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var html = await resp.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            var helper = BingHelperRegex().Match(html);
            var ig = BingIgRegex().Match(html);
            var iid = BingIidRegex().Match(html);
            if (!helper.Success || !ig.Success || !iid.Success) return null;

            _bingCallSeq = 0;
            _bingSession = new BingSession(ig.Groups[1].Value, iid.Groups[1].Value, helper.Groups[1].Value, helper.Groups[2].Value, Environment.TickCount64);
            return _bingSession;
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            DebugLog.Write($"[游戏新闻] BingCN 令牌获取失败：{error.GetType().Name}");
            return null;
        }
        finally { BingSessionLock.Release(); }
    }

    private static async Task<string[]?> CallBingTranslateBatchAsync(BingSession session, IReadOnlyList<string> lines, CancellationToken token)
    {
        try
        {
            var seq = Interlocked.Increment(ref _bingCallSeq);
            var url = $"https://cn.bing.com/ttranslatev3?isVertical=1&IG={Uri.EscapeDataString(session.Ig)}&IID={Uri.EscapeDataString(session.Iid)}.{seq}";
            var joined = string.Join("\n", lines);
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new FormUrlEncodedContent(
                [
                    new KeyValuePair<string, string>("fromLang", "auto-detect"),
                    new KeyValuePair<string, string>("to", "zh-Hans"),
                    new KeyValuePair<string, string>("text", joined),
                    new KeyValuePair<string, string>("token", session.Token),
                    new KeyValuePair<string, string>("key", session.Key),
                    new KeyValuePair<string, string>("tryFetchingGenderDebiasedTranslations", "true")
                ])
            };
            req.Headers.TryAddWithoutValidation("Referer", "https://cn.bing.com/translator");
            req.Headers.TryAddWithoutValidation("Origin", "https://cn.bing.com");

            using var resp = await BingHttp.SendAsync(req, token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var body = await resp.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0) return null;
            var first = doc.RootElement[0];
            if (!first.TryGetProperty("translations", out var trans) || trans.ValueKind != JsonValueKind.Array || trans.GetArrayLength() == 0)
                return null;
            var text = trans[0].TryGetProperty("text", out var t) ? t.GetString() : null;
            if (string.IsNullOrWhiteSpace(text)) return null;

            if (lines.Count == 1) return [text.Replace("\r", " ").Replace("\n", " ").Trim()];
            var split = text.Replace("\r", "").Split('\n');
            return split.Length == lines.Count ? split.Select(s => s.Trim()).ToArray() : null;
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            DebugLog.Write($"[游戏新闻] BingCN 翻译失败：{error.GetType().Name}");
            return null;
        }
    }

    private static async Task<IReadOnlyList<GameNewsItem>> FetchSteamNewsAsync(
        string appId, bool officialOnly, CancellationToken token, string officialSourceLabel = "Steam 官方")
    {
        var feedsParam = officialOnly ? "&feeds=steam_community_announcements" : "";
        // maxlength=0 获取完整正文，用于站内新闻预览弹窗（摘要单独截断展示在卡片上）
        var url = $"https://api.steampowered.com/ISteamNews/GetNewsForApp/v2/?appid={appId}&count=8&maxlength=0{feedsParam}&l=schinese&format=json";
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return [];
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
        if (!doc.RootElement.TryGetProperty("appnews", out var appnews)
            || !appnews.TryGetProperty("newsitems", out var items)
            || items.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<GameNewsItem>();
        foreach (var item in items.EnumerateArray())
        {
            var title = CleanText(JsonString(item, "title"));
            if (string.IsNullOrWhiteSpace(title)) continue;

            var feedName = JsonString(item, "feedname") ?? "";
            var isOfficial = string.Equals(feedName, "steam_community_announcements", StringComparison.OrdinalIgnoreCase);
            if (officialOnly && !isOfficial) continue;
            var source = officialOnly ? officialSourceLabel : LocalizeSource(JsonString(item, "feedlabel"), isOfficial);

            var rawContents = JsonString(item, "contents");
            var summary = CleanSteamContents(rawContents);
            var fullContent = CleanSteamFullText(rawContents);
            DateTimeOffset? published = item.TryGetProperty("date", out var d) && d.TryGetInt64(out var unix) && unix > 0
                ? DateTimeOffset.FromUnixTimeSeconds(unix)
                : null;
            var link = SafeHttpUri(JsonString(item, "url"));
            list.Add(new GameNewsItem(title, summary, source, published, link, isOfficial,
                FullContent: fullContent.Length > 0 ? fullContent : summary,
                ImageUri: ExtractInlineImage(rawContents)));
        }
        return list;
    }

    internal static async Task<string> GetLocalizedFullContentAsync(GameNewsItem item, CancellationToken token)
    {
        var raw = string.IsNullOrWhiteSpace(item.FullContent) ? item.Summary : item.FullContent!;
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var paragraphs = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .SelectMany(p => p.Length <= 1200 ? [p] : p.Chunk(1000).Select(chars => new string(chars)))
            .ToArray();
        if (!paragraphs.Any(NeedsTranslation)) return raw;

        var cacheKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
        EnsureFullContentLoaded();
        if (FullContentCache.TryGetValue(cacheKey, out var cached)) return cached;

        var translated = await TranslateNewsLinesAsync(paragraphs, token).ConfigureAwait(false);
        if (translated.All(string.IsNullOrWhiteSpace)) return raw;
        var result = string.Join("\n\n", paragraphs.Select((p, i) => translated[i] ?? p));
        if (paragraphs.Where((p, i) => translated[i] is null).Any(NeedsTranslation)) return result;
        FullContentCache[cacheKey] = result;
        SaveFullContentDisk();
        return result;
    }

    private static string LocalizeSource(string? raw, bool isOfficial)
    {
        if (isOfficial) return "官方公告";
        if (string.IsNullOrWhiteSpace(raw)) return "游戏资讯";
        return raw.Trim() switch
        {
            "Steam Community Announcements" => "官方公告",
            "SteamDB" => "SteamDB",
            "PC Gamer" => "PC Gamer",
            "Rock, Paper, Shotgun" => "RPS 资讯",
            "Eurogamer" => "Eurogamer",
            "PCGamesN" => "PCGamesN",
            "Kotaku" => "Kotaku",
            "VG247" => "VG247",
            "GamingOnLinux" => "游戏资讯",
            var other => other.Length > 12 ? other[..12] : other
        };
    }

    private static async Task<IReadOnlyList<GameNewsItem>> MatchChineseMediaAsync(GameLibraryEntry game, CancellationToken token)
    {
        var keywords = BuildKeywords(game);
        if (keywords.Count == 0) return [];

        var matches = new List<GameNewsItem>();
        foreach (var (name, feedUrl) in ChineseMediaFeeds)
        {
            var feedItems = await GetMediaFeedAsync(name, feedUrl, token).ConfigureAwait(false);
            foreach (var item in feedItems)
            {
                if (MatchesKeywords(item, keywords))
                {
                    matches.Add(item);
                    if (matches.Count >= 3) break;
                }
            }
        }
        return matches;
    }

    private static List<string> BuildKeywords(GameLibraryEntry game)
    {
        var keywords = new List<string>();
        AddKeyword(keywords, game.Metadata?.Name);
        AddKeyword(keywords, game.Metadata?.OriginalName);
        AddKeyword(keywords, game.Name);
        foreach (var candidate in GameLibraryImport.CollectSearchCandidates(game).Take(4))
            AddKeyword(keywords, candidate);
        return keywords;
    }

    private static bool MatchesKeywords(GameNewsItem item, IReadOnlyList<string> keywords) =>
        keywords.Any(k => item.Title.Contains(k, StringComparison.OrdinalIgnoreCase)
            || item.Summary.Contains(k, StringComparison.OrdinalIgnoreCase));

    private static void AddKeyword(List<string> keywords, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        var trimmed = raw.Trim();
        if (trimmed.Length < 2) return;
        if (!keywords.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            keywords.Add(trimmed);
        foreach (var part in trimmed.Split([':', '：', '-', '—'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Length >= 3 && !keywords.Contains(part, StringComparer.OrdinalIgnoreCase))
                keywords.Add(part);
        }
    }

    private static async Task<IReadOnlyList<GameNewsItem>> GetMediaFeedAsync(string sourceName, string feedUrl, CancellationToken token)
    {
        if (MediaFeeds.TryGetValue(sourceName, out var cached)
            && Environment.TickCount64 - cached.CachedAtMs < MediaFeedTtl.TotalMilliseconds)
            return cached.Items;

        await MediaFeedLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (MediaFeeds.TryGetValue(sourceName, out cached)
                && Environment.TickCount64 - cached.CachedAtMs < MediaFeedTtl.TotalMilliseconds)
                return cached.Items;

            var items = await FetchRssAsync(feedUrl, sourceName, maxCount: 40, token).ConfigureAwait(false);
            MediaFeeds[sourceName] = new FeedCache(items, Environment.TickCount64);
            return items;
        }
        catch
        {
            return cached?.Items ?? [];
        }
        finally { MediaFeedLock.Release(); }
    }

    private static async Task<IReadOnlyList<GameNewsItem>> FetchRssAsync(string url, string defaultSource, int maxCount, CancellationToken token)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return [];
        var xml = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(xml)) return [];

        var doc = XDocument.Parse(xml, LoadOptions.None);
        var list = new List<GameNewsItem>();
        foreach (var node in doc.Descendants().Where(e => e.Name.LocalName == "item").Take(maxCount))
        {
            var title = CleanText(ElementValue(node, "title"));
            if (string.IsNullOrWhiteSpace(title)) continue;
            var rawDesc = ElementValue(node, "description");
            var fullContent = CleanRichParagraphs(rawDesc);
            var summary = CleanText(rawDesc);
            if (summary.Length > 130) summary = summary[..130].TrimEnd() + "…";
            var source = CleanText(ElementValue(node, "Source")) is { Length: > 0 } s ? s : defaultSource;
            DateTimeOffset? pubDate = DateTimeOffset.TryParse(ElementValue(node, "pubDate"), CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces, out var parsed) ? parsed : null;
            var link = SafeHttpUri(ElementValue(node, "link"));
            var image = node.Descendants()
                .Where(e => e.Name.LocalName is "thumbnail" or "content" or "enclosure")
                .Where(e => e.Attribute("type") is not { } type || type.Value.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                .Select(e => SafeHttpUri(e.Attribute("url")?.Value))
                .FirstOrDefault(uri => uri is not null);
            list.Add(new GameNewsItem(title, summary, source, pubDate, link, IsOfficial: false,
                FullContent: fullContent.Length > 0 ? fullContent : summary,
                ImageUri: image ?? ExtractInlineImage(rawDesc) ?? ExtractInlineImage(ElementValue(node, "encoded"))));
        }
        return list;
    }

    internal static string FormatRelativeDate(DateTimeOffset? date)
    {
        if (date is not { } value) return "";
        var local = value.ToLocalTime();
        var span = DateTimeOffset.Now - local;
        if (span.TotalMinutes < 60 && span.TotalMinutes >= 0) return $"{Math.Max(1, (int)span.TotalMinutes)} 分钟前";
        if (span.TotalHours < 24 && span.TotalHours >= 0) return $"{(int)span.TotalHours} 小时前";
        if (span.TotalDays < 7 && span.TotalDays >= 0) return $"{(int)span.TotalDays} 天前";
        return local.Year == DateTimeOffset.Now.Year ? local.ToString("MM/dd") : local.ToString("yyyy/MM/dd");
    }

    private static bool HasChinese(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var cjk = 0;
        foreach (var ch in text)
        {
            if (ch is >= '\u4E00' and <= '\u9FFF')
                if (++cjk >= 2) return true;
        }
        return false;
    }

    private static string SingleLine(string text) => MultiWhitespace().Replace(text, " ").Trim();

    private static string? ElementValue(XElement parent, string localName) =>
        parent.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase))?.Value;

    private static string? JsonString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static Uri? SafeHttpUri(string? raw) =>
        Uri.TryCreate(raw, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? uri
            : null;

    private static Uri? ExtractInlineImage(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = WebUtility.HtmlDecode(raw).Replace("{STEAM_CLAN_IMAGE}/", SteamNewsImages.BaseUrl, StringComparison.OrdinalIgnoreCase);
        foreach (Match match in InlineImage().Matches(text))
        {
            var url = match.Groups[1].Value;
            if (url.StartsWith("//", StringComparison.Ordinal)) url = "https:" + url;
            if (SafeHttpUri(url) is { } image) return SteamNewsImages.Normalize(image);
        }
        return null;
    }

    [GeneratedRegex(@"(?:\[img\b[^\]]*\]\s*|<img\b[^>]*?\b(?:data-)?src\s*=\s*[""']?)([^\s""'<>\[\]]+)", RegexOptions.IgnoreCase)]
    private static partial Regex InlineImage();

    private static string CleanSteamContents(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var text = StripEmbeddedMedia(raw);
        text = SteamUrlOpen().Replace(text, " ");
        text = SteamBbCode().Replace(text, " ");
        text = CleanText(text);
        if (text.Length > 140) text = text[..140].TrimEnd() + "…";
        return text;
    }

    private static string CleanSteamFullText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var text = raw.Replace("\r\n", "\n").Replace("\r", "\n");
        text = StripEmbeddedMedia(text);
        text = SteamUrlOpen().Replace(text, "");
        text = text.Replace("[*]", "\n• ", StringComparison.OrdinalIgnoreCase);
        text = SteamBlockBreak().Replace(text, "\n");
        text = SteamBbCode().Replace(text, "");
        return CleanRichParagraphs(text);
    }

    private static string CleanRichParagraphs(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var text = raw.Replace("\r\n", "\n").Replace("\r", "\n");
        text = HtmlBlockBreak().Replace(text, "\n");
        text = WebUtility.HtmlDecode(HtmlTags().Replace(text, " "));
        var lines = new List<string>();
        var total = 0;
        foreach (var rawLine in text.Split('\n'))
        {
            var line = MultiWhitespace().Replace(rawLine, " ").Trim();
            if (line.Length == 0) continue;
            if (total + line.Length > 1800)
            {
                var remain = 1800 - total;
                if (remain > 40) lines.Add(line[..remain].TrimEnd() + "…");
                break;
            }
            lines.Add(line);
            total += line.Length + 2;
        }
        return string.Join("\n\n", lines);
    }

    private static string CleanText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var decoded = WebUtility.HtmlDecode(HtmlTags().Replace(raw, " "));
        return MultiWhitespace().Replace(decoded, " ").Trim();
    }

    private static string NormalizeKey(string title) =>
        new(title.Where(char.IsLetterOrDigit).ToArray());

    [GeneratedRegex(@"params_AbusePreventionHelper\s*=\s*\[(\d+),""([^""]+)""")]
    private static partial Regex BingHelperRegex();

    [GeneratedRegex(@"IG:""([^""]+)""")]
    private static partial Regex BingIgRegex();

    [GeneratedRegex(@"data-iid=""([^""]+)""")]
    private static partial Regex BingIidRegex();

    [GeneratedRegex(@"\{STEAM_CLAN_IMAGE\}/[^\s\]""']+")]
    private static partial Regex SteamClanAsset();

    private static string StripEmbeddedMedia(string text) =>
        SteamClanAsset().Replace(SteamMediaBlock().Replace(text, " "), " ").Trim();

    [GeneratedRegex(@"\[img\b[^\]]*\].*?\[/img\]|\[/?previewyoutube\b[^\]]*\]|\[img\s+[^\]]*\]", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SteamMediaBlock();

    [GeneratedRegex(@"\[url=[^\]]*\]", RegexOptions.IgnoreCase)]
    private static partial Regex SteamUrlOpen();

    [GeneratedRegex(@"\[/(?:h1|h2|h3|p|list|quote|tr)\]", RegexOptions.IgnoreCase)]
    private static partial Regex SteamBlockBreak();

    [GeneratedRegex(@"\[/?[a-z0-9\*=_-]+\]", RegexOptions.IgnoreCase)]
    private static partial Regex SteamBbCode();

    [GeneratedRegex(@"</?(?:p|br|div|li|h[1-6]|tr)[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlBlockBreak();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex HtmlTags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiWhitespace();
}
