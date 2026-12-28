using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GameLocker.Models;

namespace GameLocker.Services;

internal enum NexusModSort
{
    Endorsements,
    Downloads,
    Updated,
    Created
}

internal sealed record NexusGameInfo(
    int Id,
    string Name,
    string DomainName,
    int ModCount);

internal sealed record NexusModSummary(
    int ModId,
    int GameId,
    string GameDomain,
    string Name,
    string Summary,
    string Author,
    string Version,
    string Category,
    int Endorsements,
    int Downloads,
    string? ThumbnailUrl,
    string? PictureUrl,
    DateTimeOffset? UpdatedAt,
    bool AdultContent);

internal sealed record NexusModRequirement(
    int? ModId,
    string Name,
    string? Notes,
    string? Url,
    bool External);

internal sealed record NexusModDetail(
    NexusModSummary Summary,
    string Description,
    List<NexusModRequirement> Requirements);

internal sealed record NexusModFile(
    int FileId,
    string Name,
    string Version,
    string Category,
    int CategoryId,
    long SizeBytes,
    string FileName,
    string Description,
    DateTimeOffset? UploadedAt,
    bool IsPrimary);

internal sealed record NexusModCategoryFacet(
    string Name,
    int Count);

internal sealed record NexusModBrowsePage(
    int TotalCount,
    List<NexusModSummary> Items,
    List<NexusModCategoryFacet>? CategoryFacets = null);

internal sealed record NexusUserInfo(
    long UserId,
    string Name,
    bool IsPremium,
    bool IsSupporter,
    string? ProfileUrl);

internal sealed record NexusDownloadLink(
    string Name,
    string ShortName,
    string Uri);

internal sealed record NxmDownloadRequest(
    string GameDomain,
    int ModId,
    int FileId,
    string? Key,
    long? Expires,
    string? UserId);

internal sealed record ModDownloadProgress(
    long BytesReceived,
    long? TotalBytes,
    double BytesPerSecond)
{
    public double? Fraction => TotalBytes is > 0
        ? Math.Clamp((double)BytesReceived / TotalBytes.Value, 0, 1)
        : null;
}

/// <summary>
/// Nexus Mods（N网）网络客户端：
/// - 公开 GraphQL v2 API（免 API Key 即可搜索游戏、浏览/搜索 MOD、查看详情与文件列表、检查更新）
/// - REST API v1（通过加密保存的个人 API Key 验证账号身份；Premium 直接获取高速下载链，免费账号配合 nxm:// 参数同样可直下）
/// </summary>
internal static class NexusModsClient
{
    internal const string ApiKeySettingsUrl = "https://next.nexusmods.com/settings/api-keys";
    private const string GraphQlUrl = "https://api.nexusmods.com/v2/graphql";
    private const string RestV1Base = "https://api.nexusmods.com/v1";
    private const string SecretProviderKey = "nexus";
    private const string AppNameHeader = "GameLocker";
    private const string AppVersionHeader = "4.0.0";

    private static readonly HttpClient ApiHttp = CreateHttpClient(TimeSpan.FromSeconds(25));
    private static readonly HttpClient DownloadHttp = CreateHttpClient(TimeSpan.FromMinutes(30));

    private static readonly Regex BbCodeTagRegex = new(
        @"\[/?[a-zA-Z0-9_\-\*]+(?:=[^\]]*)?\]",
        RegexOptions.Compiled);

    private static readonly Regex HtmlTagRegex = new(
        @"<[^>]+>",
        RegexOptions.Compiled);

    private static readonly Regex MultiBlankLinesRegex = new(
        @"(\r?\n){3,}",
        RegexOptions.Compiled);

    private static readonly Regex NonAlnumRegex = new(
        @"[^a-z0-9\u4e00-\u9fff]+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly string[] EditionNoiseWords =
    [
        "game of the year", "goty", "definitive edition", "complete edition",
        "ultimate edition", "deluxe edition", "enhanced edition", "directors cut",
        "director's cut", "gold edition", "royal edition", "standard edition",
        "anniversary edition", "steam", "pc", "windows"
    ];

    private static NexusUserInfo? _cachedUser;
    private static string? _cachedApiKeyFingerprint;
    private static readonly object UserCacheLock = new();
    private static readonly ConcurrentDictionary<string, List<NexusModCategoryFacet>> CategoryFacetCache = new(StringComparer.OrdinalIgnoreCase);

    private static string BuildCategoryCacheKey(string gameDomain, bool includeAdult) =>
        $"{gameDomain.Trim().ToLowerInvariant()}|{(includeAdult ? 1 : 0)}";

    internal static List<NexusModCategoryFacet>? GetCachedGameCategories(string? gameDomain, bool includeAdult)
    {
        if (string.IsNullOrWhiteSpace(gameDomain)) return null;
        return CategoryFacetCache.TryGetValue(BuildCategoryCacheKey(gameDomain, includeAdult), out var list)
            ? list
            : null;
    }

    private sealed class SafeSystemProxy : IWebProxy
    {
        private static readonly object Gate = new();
        private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(2);
        private static DateTime _directUntil = DateTime.MinValue;

        public ICredentials? Credentials { get; set; }

        public Uri? GetProxy(Uri destination)
        {
            lock (Gate)
            {
                if (DateTime.UtcNow < _directUntil) return null;
                Uri? proxy;
                try { proxy = HttpClient.DefaultProxy.GetProxy(destination); }
                catch { return null; }
                if (proxy is null || proxy == destination || !proxy.IsLoopback) return proxy;
                if (CanConnect(proxy))
                {
                    _directUntil = DateTime.MinValue;
                    return proxy;
                }
                _directUntil = DateTime.UtcNow + RetryAfter;
                DebugLog.Write($"[MOD] 系统代理 {proxy.Authority} 不可达，已自动回退直连 Nexus Mods");
                return null;
            }
        }

        public bool IsBypassed(Uri host)
        {
            try { return HttpClient.DefaultProxy.IsBypassed(host); }
            catch { return true; }
        }

        private static bool CanConnect(Uri proxy)
        {
            try
            {
                using var client = new TcpClient();
                return client.ConnectAsync(proxy.Host, proxy.Port)
                    .Wait(TimeSpan.FromMilliseconds(450)) && client.Connected;
            }
            catch { return false; }
        }
    }

    private static HttpClient CreateHttpClient(TimeSpan timeout)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = true,
            Proxy = new SafeSystemProxy { Credentials = HttpClient.DefaultProxy.Credentials },
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            ConnectTimeout = TimeSpan.FromSeconds(12),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        var http = new HttpClient(handler) { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"{AppNameHeader}/{AppVersionHeader} (Windows)");
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return http;
    }

    // ---- API Key 存取与身份缓存 ----

    private static bool _apiKeyLoaded;
    private static string? _cachedApiKey;

    internal static string? LoadApiKey()
    {
        lock (UserCacheLock)
        {
            if (_apiKeyLoaded) return _cachedApiKey;
        }

        var loaded = SecretProtector.Load(SecretProviderKey)?.Trim();
        var normalized = string.IsNullOrWhiteSpace(loaded) ? null : loaded;
        lock (UserCacheLock)
        {
            if (!_apiKeyLoaded)
            {
                _cachedApiKey = normalized;
                _apiKeyLoaded = true;
            }
            return _cachedApiKey;
        }
    }

    internal static bool HasApiKey => LoadApiKey() is not null;

    internal static void SaveApiKey(string apiKey, NexusUserInfo? validatedUser = null)
    {
        var trimmed = apiKey.Trim();
        var normalized = string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
        SecretProtector.Save(trimmed, SecretProviderKey);
        lock (UserCacheLock)
        {
            _cachedApiKey = normalized;
            _apiKeyLoaded = true;
            if (validatedUser is not null && normalized is not null)
            {
                _cachedUser = validatedUser;
                _cachedApiKeyFingerprint = normalized;
            }
            else
            {
                _cachedUser = null;
                _cachedApiKeyFingerprint = null;
            }
        }
    }

    internal static void ClearApiKey()
    {
        SecretProtector.Clear(SecretProviderKey);
        lock (UserCacheLock)
        {
            _cachedApiKey = null;
            _apiKeyLoaded = true;
            _cachedUser = null;
            _cachedApiKeyFingerprint = null;
        }
    }

    internal static NexusUserInfo? GetCachedUserInfo()
    {
        var key = LoadApiKey();
        if (key is null) return null;
        lock (UserCacheLock)
        {
            return string.Equals(_cachedApiKeyFingerprint, key, StringComparison.Ordinal) ? _cachedUser : null;
        }
    }

    internal static async Task<NexusUserInfo> ValidateApiKeyAsync(string apiKey, CancellationToken ct = default)
    {
        var trimmed = apiKey.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            throw new InvalidOperationException("请输入有效的 Nexus Mods Personal API Key。");

        using var req = CreateRestRequest(HttpMethod.Get, $"{RestV1Base}/users/validate.json", trimmed);
        using var resp = await ApiHttp.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (resp.StatusCode == HttpStatusCode.Unauthorized || resp.StatusCode == HttpStatusCode.Forbidden)
            throw new InvalidOperationException("API Key 无效或已失效，请前往 Nexus Mods 重新生成。");
        if (!resp.IsSuccessStatusCode)
            throw new IOException($"验证 Nexus 账号失败（HTTP {(int)resp.StatusCode}）。");

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var user = new NexusUserInfo(
            UserId: GetLong(root, "user_id"),
            Name: GetString(root, "name"),
            IsPremium: GetBool(root, "is_premium"),
            IsSupporter: GetBool(root, "is_supporter"),
            ProfileUrl: GetNullableString(root, "profile_url"));

        lock (UserCacheLock)
        {
            _cachedUser = user;
            _cachedApiKeyFingerprint = trimmed;
        }
        return user;
    }

    internal static async Task<NexusUserInfo?> EnsureCurrentUserInfoAsync(CancellationToken ct = default)
    {
        var key = LoadApiKey();
        if (key is null) return null;
        var cached = GetCachedUserInfo();
        if (cached is not null) return cached;
        try
        {
            return await ValidateApiKeyAsync(key, ct);
        }
        catch (Exception ex)
        {
            DebugLog.Write("[MOD] 刷新 Nexus 用户状态失败：" + ex.Message);
            return null;
        }
    }

    // ---- URL 构造与 NXM 协议解析 ----

    internal static string GetGamePageUrl(string gameDomain) =>
        $"https://www.nexusmods.com/{Uri.EscapeDataString(gameDomain)}";

    internal static string GetModPageUrl(string gameDomain, int modId) =>
        $"https://www.nexusmods.com/{Uri.EscapeDataString(gameDomain)}/mods/{modId}";

    internal static string GetFileDownloadPageUrl(string gameDomain, int modId, int fileId) =>
        $"https://www.nexusmods.com/{Uri.EscapeDataString(gameDomain)}/mods/{modId}?tab=files&file_id={fileId}";

    internal static bool TryParseNxmUrl(string? rawUrl, out NxmDownloadRequest? request)
    {
        request = null;
        if (string.IsNullOrWhiteSpace(rawUrl)) return false;
        var trimmed = rawUrl.Trim();
        if (!trimmed.StartsWith("nxm://", StringComparison.OrdinalIgnoreCase)) return false;
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return false;

        var domain = uri.Host?.Trim();
        if (string.IsNullOrWhiteSpace(domain)) return false;

        // 形态：nxm://{game_domain}/mods/{mod_id}/files/{file_id}?key=...&expires=...&user_id=...
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 4
            || !segments[0].Equals("mods", StringComparison.OrdinalIgnoreCase)
            || !segments[2].Equals("files", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!int.TryParse(segments[1], out var modId) || modId <= 0) return false;
        if (!int.TryParse(segments[3], out var fileId) || fileId <= 0) return false;

        string? key = null;
        long? expires = null;
        string? userId = null;

        var query = uri.Query.TrimStart('?');
        if (query.Length > 0)
        {
            foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                if (eq <= 0) continue;
                var k = Uri.UnescapeDataString(part[..eq]);
                var v = Uri.UnescapeDataString(part[(eq + 1)..]);
                if (k.Equals("key", StringComparison.OrdinalIgnoreCase)) key = v;
                else if (k.Equals("expires", StringComparison.OrdinalIgnoreCase) && long.TryParse(v, out var exp)) expires = exp;
                else if (k.Equals("user_id", StringComparison.OrdinalIgnoreCase)) userId = v;
            }
        }

        request = new NxmDownloadRequest(domain.ToLowerInvariant(), modId, fileId, key, expires, userId);
        return true;
    }

    // ---- 公开 GraphQL v2 查询 ----

    internal static async Task<List<NexusGameInfo>> SearchGamesAsync(string keyword, int count = 15, CancellationToken ct = default)
    {
        var trimmed = keyword?.Trim() ?? "";
        var query = string.IsNullOrWhiteSpace(trimmed)
            ? @"query TopGames($count: Int!) {
                  games(sort: [{ mods: { direction: DESC } }], count: $count) {
                    nodes { id name domainName modCount }
                  }
                }"
            : @"query SearchGames($name: String!, $count: Int!) {
                  games(filter: { name: [{ value: $name, op: WILDCARD }] }, sort: [{ mods: { direction: DESC } }], count: $count) {
                    nodes { id name domainName modCount }
                  }
                }";

        object variables = string.IsNullOrWhiteSpace(trimmed)
            ? new { count = Math.Clamp(count, 1, 50) }
            : new { name = trimmed, count = Math.Clamp(count, 1, 50) };

        using var doc = await PostGraphQlAsync(query, variables, ct);
        var list = new List<NexusGameInfo>();
        if (TryNavigate(doc.RootElement, out var nodes, "data", "games", "nodes") && nodes.ValueKind == JsonValueKind.Array)
        {
            foreach (var n in nodes.EnumerateArray())
            {
                var id = GetInt(n, "id");
                var name = GetString(n, "name");
                var domain = GetString(n, "domainName");
                if (id <= 0 || string.IsNullOrWhiteSpace(domain)) continue;
                list.Add(new NexusGameInfo(id, name, domain, GetInt(n, "modCount")));
            }
        }
        return list;
    }

    internal static async Task<NexusGameInfo?> GetGameByDomainAsync(string domainName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(domainName)) return null;
        const string query = @"query GameByDomain($domain: String!) {
            game(domainName: $domain) { id name domainName modCount }
        }";
        using var doc = await PostGraphQlAsync(query, new { domain = domainName.Trim() }, ct);
        if (!TryNavigate(doc.RootElement, out var g, "data", "game") || g.ValueKind != JsonValueKind.Object)
            return null;
        var id = GetInt(g, "id");
        var domain = GetString(g, "domainName");
        if (id <= 0 || string.IsNullOrWhiteSpace(domain)) return null;
        return new NexusGameInfo(id, GetString(g, "name"), domain, GetInt(g, "modCount"));
    }

    /// <summary>根据游戏库条目自动匹配最佳 Nexus Mods 游戏。</summary>
    internal static async Task<NexusGameInfo?> MatchGameAsync(GameLibraryEntry game, CancellationToken ct = default)
    {
        var candidates = BuildGameSearchCandidates(game);
        if (candidates.Count == 0) return null;

        NexusGameInfo? best = null;
        var bestScore = double.NegativeInfinity;

        foreach (var candidate in candidates)
        {
            List<NexusGameInfo> results;
            try
            {
                results = await SearchGamesAsync(candidate, 12, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                continue;
            }

            foreach (var item in results)
            {
                var score = ScoreGameMatch(candidate, item);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = item;
                }
            }

            if (best is not null && bestScore >= 90)
                break;
        }

        return best;
    }

    internal static List<string> BuildGameSearchCandidates(GameLibraryEntry game)
    {
        var rawNames = new[]
        {
            game.Metadata?.OriginalName,
            game.MatchName,
            game.Name,
            game.DisplayName,
            !string.IsNullOrWhiteSpace(game.InstallDirectory) ? Path.GetFileName(game.InstallDirectory.TrimEnd('\\', '/')) : null
        };

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var clean = text.Replace("™", "").Replace("®", "").Replace("©", "").Trim();
            if (clean.Length < 2) return;
            if (seen.Add(clean)) result.Add(clean);
        }

        foreach (var raw in rawNames)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            Add(raw);

            // 去除括号后缀（如 "(2023)"、"(PC)"）
            var strippedParen = Regex.Replace(raw, @"\s*[\(\[（【][^)\]）】]*[\)\]）】]", "").Trim();
            Add(strippedParen);

            // 去除版本后缀词
            var lowered = strippedParen;
            foreach (var noise in EditionNoiseWords)
                lowered = Regex.Replace(lowered, @"\b" + Regex.Escape(noise) + @"\b", "", RegexOptions.IgnoreCase).Trim(' ', '-', ':', '—', '–');
            Add(lowered);

            // 若有冒号副标题（如 "The Witcher 3: Wild Hunt"），也补主标题兜底
            var colonIdx = strippedParen.IndexOfAny([':', '：']);
            if (colonIdx >= 4)
                Add(strippedParen[..colonIdx].Trim());
        }

        // 优先尝试纯 ASCII / 英文名（Nexus Mods 游戏名基本为英文）
        return result
            .OrderByDescending(IsMostlyAscii)
            .Take(6)
            .ToList();
    }

    private static bool IsMostlyAscii(string text)
    {
        var ascii = 0;
        var letters = 0;
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                letters++;
                if (c < 128) ascii++;
            }
        }
        return letters > 0 && ascii * 2 >= letters;
    }

    private static double ScoreGameMatch(string query, NexusGameInfo item)
    {
        var qNorm = NormalizeTitle(query);
        var nNorm = NormalizeTitle(item.Name);
        if (qNorm.Length == 0 || nNorm.Length == 0) return -100;

        double score = 0;
        if (qNorm == nNorm) score += 100;
        else if (nNorm.StartsWith(qNorm, StringComparison.Ordinal) || qNorm.StartsWith(nNorm, StringComparison.Ordinal)) score += 75;
        else if (nNorm.Contains(qNorm, StringComparison.Ordinal) || qNorm.Contains(nNorm, StringComparison.Ordinal)) score += 55;
        else
        {
            var qTokens = qNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var nTokens = nNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
            var hits = qTokens.Count(t => nTokens.Contains(t));
            score += qTokens.Length > 0 ? 45.0 * hits / qTokens.Length : 0;
        }

        // 优先 MOD 数量更丰富的正作/主流版本
        score += Math.Log10(Math.Max(1, item.ModCount + 1)) * 6.0;
        // 惩罚长度差距过大（如衍生合集/完全无关的长名游戏）
        score -= Math.Abs(nNorm.Length - qNorm.Length) * 0.35;
        return score;
    }

    private static string NormalizeTitle(string text) =>
        NonAlnumRegex.Replace(text.ToLowerInvariant(), " ").Trim();

    internal static async Task<NexusModBrowsePage> BrowseModsAsync(
        string gameDomain,
        string? keyword,
        NexusModSort sort,
        int offset = 0,
        int count = 12,
        bool includeAdult = false,
        string? categoryName = null,
        bool includeCategoryFacets = false,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(gameDomain))
            return new NexusModBrowsePage(0, []);

        var trimmedDomain = gameDomain.Trim();
        var trimmedKeyword = keyword?.Trim();
        var hasKeyword = !string.IsNullOrWhiteSpace(trimmedKeyword);
        var trimmedCategory = categoryName?.Trim();
        var hasCategory = !string.IsNullOrWhiteSpace(trimmedCategory);

        var filterObj = new Dictionary<string, object>
        {
            ["gameDomainName"] = new[] { new { value = trimmedDomain, op = "EQUALS" } }
        };
        if (!includeAdult)
            filterObj["adultContent"] = new[] { new { value = false, op = "EQUALS" } };
        if (hasKeyword)
            filterObj["name"] = new[] { new { value = trimmedKeyword!, op = "WILDCARD" } };
        if (hasCategory)
            filterObj["categoryName"] = new[] { new { value = trimmedCategory!, op = "EQUALS" } };

        object[] sortArr = sort switch
        {
            NexusModSort.Downloads => [new { downloads = new { direction = "DESC" } }],
            NexusModSort.Updated => [new { updatedAt = new { direction = "DESC" } }],
            NexusModSort.Created => [new { createdAt = new { direction = "DESC" } }],
            _ => [new { endorsements = new { direction = "DESC" } }]
        };

        const string queryBase = @"query BrowseMods($filter: ModsFilter, $sort: [ModsSort!], $offset: Int, $count: Int) {
            mods(filter: $filter, sort: $sort, offset: $offset, count: $count) {
                totalCount
                nodes {
                    modId
                    gameId
                    name
                    summary
                    author
                    version
                    category
                    endorsements
                    downloads
                    thumbnailUrl
                    pictureUrl
                    updatedAt
                    adultContent
                }
            }
        }";

        const string queryWithFacets = @"query BrowseModsWithFacets($filter: ModsFilter, $facets: ModsFacet, $sort: [ModsSort!], $offset: Int, $count: Int) {
            mods(filter: $filter, facets: $facets, sort: $sort, offset: $offset, count: $count) {
                totalCount
                facetsData
                nodes {
                    modId
                    gameId
                    name
                    summary
                    author
                    version
                    category
                    endorsements
                    downloads
                    thumbnailUrl
                    pictureUrl
                    updatedAt
                    adultContent
                }
            }
        }";

        object variables = includeCategoryFacets
            ? new
            {
                filter = filterObj,
                facets = new { categoryName = Array.Empty<string>() },
                sort = sortArr,
                offset = Math.Max(0, offset),
                count = Math.Clamp(count, 1, 30)
            }
            : new
            {
                filter = filterObj,
                sort = sortArr,
                offset = Math.Max(0, offset),
                count = Math.Clamp(count, 1, 30)
            };

        using var doc = await PostGraphQlAsync(includeCategoryFacets ? queryWithFacets : queryBase, variables, ct);
        var items = new List<NexusModSummary>();
        List<NexusModCategoryFacet>? facets = null;
        var total = 0;
        if (TryNavigate(doc.RootElement, out var modsEl, "data", "mods") && modsEl.ValueKind == JsonValueKind.Object)
        {
            total = GetInt(modsEl, "totalCount");
            if (includeCategoryFacets)
            {
                facets = ParseCategoryFacets(modsEl);
                if (!hasKeyword && !hasCategory && facets.Count > 0)
                    CategoryFacetCache[BuildCategoryCacheKey(trimmedDomain, includeAdult)] = facets;
            }
            if (modsEl.TryGetProperty("nodes", out var nodes) && nodes.ValueKind == JsonValueKind.Array)
            {
                foreach (var n in nodes.EnumerateArray())
                {
                    var item = ParseModSummary(n, trimmedDomain);
                    if (item is not null) items.Add(item);
                }
            }
        }
        return new NexusModBrowsePage(total, items, facets);
    }

    internal static async Task<List<NexusModCategoryFacet>> GetGameCategoriesAsync(
        string gameDomain,
        bool includeAdult = false,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(gameDomain)) return [];
        var key = BuildCategoryCacheKey(gameDomain, includeAdult);
        if (CategoryFacetCache.TryGetValue(key, out var cached))
            return cached;

        var filterObj = new Dictionary<string, object>
        {
            ["gameDomainName"] = new[] { new { value = gameDomain.Trim(), op = "EQUALS" } }
        };
        if (!includeAdult)
            filterObj["adultContent"] = new[] { new { value = false, op = "EQUALS" } };

        const string query = @"query GameModCategories($filter: ModsFilter, $facets: ModsFacet) {
            mods(filter: $filter, facets: $facets, count: 1) {
                facetsData
            }
        }";

        using var doc = await PostGraphQlAsync(
            query,
            new { filter = filterObj, facets = new { categoryName = Array.Empty<string>() } },
            ct);

        if (TryNavigate(doc.RootElement, out var modsEl, "data", "mods") && modsEl.ValueKind == JsonValueKind.Object)
        {
            var list = ParseCategoryFacets(modsEl);
            if (list.Count > 0)
                CategoryFacetCache[key] = list;
            return list;
        }
        return [];
    }

    internal static async Task<NexusModDetail?> GetModDetailAsync(int gameId, int modId, string gameDomain, CancellationToken ct = default)
    {
        const string query = @"query ModDetail($modId: ID!, $gameId: ID!) {
            mod(modId: $modId, gameId: $gameId) {
                modId
                gameId
                name
                summary
                description
                author
                version
                category
                endorsements
                downloads
                thumbnailUrl
                pictureUrl
                updatedAt
                adultContent
                modRequirements {
                    nexusRequirements(count: 15) {
                        nodes {
                            modId
                            modName
                            notes
                            url
                            externalRequirement
                        }
                    }
                }
            }
        }";

        using var doc = await PostGraphQlAsync(query, new { modId = modId.ToString(), gameId = gameId.ToString() }, ct);
        if (!TryNavigate(doc.RootElement, out var m, "data", "mod") || m.ValueKind != JsonValueKind.Object)
            return null;

        var summary = ParseModSummary(m, gameDomain);
        if (summary is null) return null;

        var rawDesc = GetString(m, "description");
        var cleanDesc = CleanModDescription(rawDesc);

        var reqs = new List<NexusModRequirement>();
        if (TryNavigate(m, out var reqNodes, "modRequirements", "nexusRequirements", "nodes")
            && reqNodes.ValueKind == JsonValueKind.Array)
        {
            foreach (var r in reqNodes.EnumerateArray())
            {
                var reqName = GetString(r, "modName");
                if (string.IsNullOrWhiteSpace(reqName)) continue;
                var reqModIdStr = GetNullableString(r, "modId");
                int? reqModId = int.TryParse(reqModIdStr, out var parsedId) && parsedId > 0 ? parsedId : null;
                reqs.Add(new NexusModRequirement(
                    ModId: reqModId,
                    Name: reqName,
                    Notes: CleanModDescription(GetString(r, "notes")),
                    Url: GetNullableString(r, "url"),
                    External: GetBool(r, "externalRequirement")));
            }
        }

        return new NexusModDetail(summary, cleanDesc, reqs);
    }

    internal static async Task<List<NexusModFile>> GetModFilesAsync(int gameId, int modId, bool includeOld = false, CancellationToken ct = default)
    {
        const string query = @"query ModFiles($modId: ID!, $gameId: ID!) {
            modFiles(modId: $modId, gameId: $gameId) {
                fileId
                name
                version
                category
                categoryId
                size
                sizeInBytes
                uri
                description
                date
                primary
            }
        }";

        using var doc = await PostGraphQlAsync(query, new { modId = modId.ToString(), gameId = gameId.ToString() }, ct);
        var files = new List<NexusModFile>();
        if (!TryNavigate(doc.RootElement, out var arr, "data", "modFiles") || arr.ValueKind != JsonValueKind.Array)
            return files;

        foreach (var f in arr.EnumerateArray())
        {
            var catId = GetInt(f, "categoryId");
            var cat = GetString(f, "category");
            // 6 = REMOVED, 7 = ARCHIVED, 4 = OLD_VERSION
            if (catId is 6 or 7) continue;
            if (!includeOld && catId == 4) continue;

            var fileId = GetInt(f, "fileId");
            if (fileId <= 0) continue;

            var sizeBytes = GetLong(f, "sizeInBytes");
            if (sizeBytes <= 0)
            {
                var sizeKb = GetLong(f, "size");
                if (sizeKb > 0) sizeBytes = sizeKb * 1024L;
            }

            var unix = GetLong(f, "date");
            DateTimeOffset? uploadedAt = unix > 0 ? DateTimeOffset.FromUnixTimeSeconds(unix) : null;

            files.Add(new NexusModFile(
                FileId: fileId,
                Name: GetString(f, "name"),
                Version: GetString(f, "version"),
                Category: cat,
                CategoryId: catId,
                SizeBytes: sizeBytes,
                FileName: GetString(f, "uri"),
                Description: CleanModDescription(GetString(f, "description")),
                UploadedAt: uploadedAt,
                IsPrimary: GetInt(f, "primary") != 0));
        }

        // 排序：主文件(1) > 更新(2) > 可选(3) > 其他(5) > 旧版(4)，同类按 Primary 与上传时间倒序
        int CategoryRank(int catId) => catId switch
        {
            1 => 0,
            2 => 1,
            3 => 2,
            5 => 3,
            4 => 4,
            _ => 5
        };

        return files
            .OrderBy(f => CategoryRank(f.CategoryId))
            .ThenByDescending(f => f.IsPrimary)
            .ThenByDescending(f => f.UploadedAt ?? DateTimeOffset.MinValue)
            .ToList();
    }

    /// <summary>批量查询已安装 Nexus MOD 的最新版本号（单次 GraphQL 请求）。</summary>
    internal static async Task<Dictionary<int, string>> CheckLatestVersionsAsync(
        int gameId,
        IReadOnlyList<int> modIds,
        CancellationToken ct = default)
    {
        var result = new Dictionary<int, string>();
        var distinct = modIds.Where(id => id > 0).Distinct().Take(40).ToList();
        if (gameId <= 0 || distinct.Count == 0) return result;

        var sb = new StringBuilder();
        sb.Append("query CheckUpdates { ");
        for (var i = 0; i < distinct.Count; i++)
        {
            sb.Append($"m{i}: mod(modId: \"{distinct[i]}\", gameId: \"{gameId}\") {{ modId version }} ");
        }
        sb.Append('}');

        using var doc = await PostGraphQlAsync(sb.ToString(), null, ct);
        if (!TryNavigate(doc.RootElement, out var data, "data") || data.ValueKind != JsonValueKind.Object)
            return result;

        for (var i = 0; i < distinct.Count; i++)
        {
            if (data.TryGetProperty($"m{i}", out var node) && node.ValueKind == JsonValueKind.Object)
            {
                var id = GetInt(node, "modId");
                var ver = GetString(node, "version");
                if (id > 0 && !string.IsNullOrWhiteSpace(ver))
                    result[id] = ver;
            }
        }
        return result;
    }

    // ---- REST API v1 下载链接与文件流下载 ----

    internal static async Task<List<NexusDownloadLink>> GetDownloadLinksAsync(
        string gameDomain,
        int modId,
        int fileId,
        string apiKey,
        string? nxmKey = null,
        long? nxmExpires = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("需要配置 Nexus Mods API Key 才能请求直连下载。");

        var url = $"{RestV1Base}/games/{Uri.EscapeDataString(gameDomain)}/mods/{modId}/files/{fileId}/download_link.json";
        if (!string.IsNullOrWhiteSpace(nxmKey) && nxmExpires.HasValue)
            url += $"?key={Uri.EscapeDataString(nxmKey)}&expires={nxmExpires.Value}";

        using var req = CreateRestRequest(HttpMethod.Get, url, apiKey);
        using var resp = await ApiHttp.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);

        if (resp.StatusCode == HttpStatusCode.Unauthorized)
            throw new InvalidOperationException("Nexus API Key 无效或已过期，请在 MOD 设置中重新验证。");
        if (resp.StatusCode == HttpStatusCode.Forbidden)
            throw new InvalidOperationException("当前为 Nexus 免费账号，API 直连下载仅限 Premium 会员；请使用「N网网页下载 + 自动导入」或粘贴 nxm:// 链接下载。");
        if (resp.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException("未找到该 MOD 文件，可能已被作者移除或链接已过期。");
        if (!resp.IsSuccessStatusCode)
            throw new IOException($"获取下载链接失败（HTTP {(int)resp.StatusCode}）。");

        using var doc = JsonDocument.Parse(body);
        var list = new List<NexusDownloadLink>();
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var uri = GetString(item, "URI");
                if (string.IsNullOrWhiteSpace(uri)) continue;
                list.Add(new NexusDownloadLink(
                    Name: GetString(item, "name"),
                    ShortName: GetString(item, "short_name"),
                    Uri: uri));
            }
        }
        return list;
    }

    internal static async Task DownloadFileAsync(
        string url,
        string destinationPath,
        IProgress<ModDownloadProgress>? progress,
        CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        var tempPath = destinationPath + ".part";

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            using var resp = await DownloadHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            var totalBytes = resp.Content.Headers.ContentLength;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using (var dst = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long received = 0;
                var lastReportTick = Environment.TickCount64;
                long lastReportBytes = 0;

                int read;
                while ((read = await src.ReadAsync(buffer, ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                    received += read;

                    var now = Environment.TickCount64;
                    var elapsedMs = now - lastReportTick;
                    if (elapsedMs >= 160)
                    {
                        var speed = (received - lastReportBytes) * 1000.0 / Math.Max(1, elapsedMs);
                        progress?.Report(new ModDownloadProgress(received, totalBytes, speed));
                        lastReportTick = now;
                        lastReportBytes = received;
                    }
                }
                progress?.Report(new ModDownloadProgress(received, totalBytes ?? received, 0));
            }

            if (File.Exists(destinationPath)) File.Delete(destinationPath);
            File.Move(tempPath, destinationPath);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    // ---- 内部辅助 ----

    private static HttpRequestMessage CreateRestRequest(HttpMethod method, string url, string apiKey)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.TryAddWithoutValidation("apikey", apiKey);
        req.Headers.TryAddWithoutValidation("Application-Name", AppNameHeader);
        req.Headers.TryAddWithoutValidation("Application-Version", AppVersionHeader);
        return req;
    }

    private static async Task<JsonDocument> PostGraphQlAsync(string query, object? variables, CancellationToken ct)
    {
        var payload = variables is null
            ? JsonSerializer.Serialize(new { query })
            : JsonSerializer.Serialize(new { query, variables });

        using var req = new HttpRequestMessage(HttpMethod.Post, GraphQlUrl)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        req.Headers.TryAddWithoutValidation("Application-Name", AppNameHeader);
        req.Headers.TryAddWithoutValidation("Application-Version", AppVersionHeader);
        var key = LoadApiKey();
        if (!string.IsNullOrWhiteSpace(key))
            req.Headers.TryAddWithoutValidation("apikey", key);

        using var resp = await ApiHttp.SendAsync(req, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new IOException($"访问 Nexus Mods 接口失败（HTTP {(int)resp.StatusCode}）。");

        var doc = JsonDocument.Parse(text);
        if (doc.RootElement.TryGetProperty("errors", out var errs) && errs.ValueKind == JsonValueKind.Array && errs.GetArrayLength() > 0)
        {
            var firstMsg = GetString(errs[0], "message");
            // 若同时没有 data 则报错
            if (!doc.RootElement.TryGetProperty("data", out var d) || d.ValueKind == JsonValueKind.Null)
            {
                doc.Dispose();
                throw new IOException($"Nexus Mods 返回错误：{firstMsg}");
            }
        }
        return doc;
    }

    internal static List<NexusModCategoryFacet> ParseCategoryFacets(JsonElement modsEl)
    {
        var result = new List<NexusModCategoryFacet>();
        if (modsEl.ValueKind != JsonValueKind.Object || !modsEl.TryGetProperty("facetsData", out var facetsEl))
            return result;

        JsonDocument? parsedDoc = null;
        try
        {
            if (facetsEl.ValueKind == JsonValueKind.String)
            {
                var raw = facetsEl.GetString();
                if (string.IsNullOrWhiteSpace(raw)) return result;
                parsedDoc = JsonDocument.Parse(raw);
                facetsEl = parsedDoc.RootElement;
            }

            if (facetsEl.ValueKind != JsonValueKind.Object
                || !facetsEl.TryGetProperty("categoryName", out var catMap)
                || catMap.ValueKind != JsonValueKind.Object)
                return result;

            foreach (var prop in catMap.EnumerateObject())
            {
                var name = WebUtility.HtmlDecode(prop.Name)?.Trim();
                if (string.IsNullOrWhiteSpace(name)) continue;
                var count = 0;
                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out var n))
                    count = n;
                else if (prop.Value.ValueKind == JsonValueKind.String && int.TryParse(prop.Value.GetString(), out var s))
                    count = s;
                if (count > 0)
                    result.Add(new NexusModCategoryFacet(name, count));
            }
        }
        catch { }
        finally
        {
            parsedDoc?.Dispose();
        }

        return result
            .OrderByDescending(c => c.Count)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static NexusModSummary? ParseModSummary(JsonElement n, string fallbackDomain)
    {
        var modId = GetInt(n, "modId");
        if (modId <= 0) return null;
        var gameId = GetInt(n, "gameId");
        DateTimeOffset? updatedAt = null;
        var updatedRaw = GetNullableString(n, "updatedAt");
        if (!string.IsNullOrWhiteSpace(updatedRaw) && DateTimeOffset.TryParse(updatedRaw, out var dt))
            updatedAt = dt;

        return new NexusModSummary(
            ModId: modId,
            GameId: gameId,
            GameDomain: fallbackDomain,
            Name: WebUtility.HtmlDecode(GetString(n, "name")).Trim(),
            Summary: CleanModDescription(GetString(n, "summary")),
            Author: GetString(n, "author"),
            Version: GetString(n, "version"),
            Category: GetString(n, "category"),
            Endorsements: GetInt(n, "endorsements"),
            Downloads: GetInt(n, "downloads"),
            ThumbnailUrl: GetNullableString(n, "thumbnailUrl"),
            PictureUrl: GetNullableString(n, "pictureUrl"),
            UpdatedAt: updatedAt,
            AdultContent: GetBool(n, "adultContent"));
    }

    internal static string CleanModDescription(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var text = raw.Replace("<br />", "\n", StringComparison.OrdinalIgnoreCase)
            .Replace("<br/>", "\n", StringComparison.OrdinalIgnoreCase)
            .Replace("<br>", "\n", StringComparison.OrdinalIgnoreCase)
            .Replace("[/p]", "\n", StringComparison.OrdinalIgnoreCase)
            .Replace("[code]", "\n", StringComparison.OrdinalIgnoreCase)
            .Replace("[/code]", "\n", StringComparison.OrdinalIgnoreCase)
            .Replace("[*]", "• ", StringComparison.Ordinal);
        text = HtmlTagRegex.Replace(text, "");
        text = BbCodeTagRegex.Replace(text, "");
        text = WebUtility.HtmlDecode(text);
        text = MultiBlankLinesRegex.Replace(text, "\n\n").Trim();
        return text;
    }

    private static bool TryNavigate(JsonElement root, out JsonElement target, params string[] path)
    {
        target = root;
        foreach (var seg in path)
        {
            if (target.ValueKind != JsonValueKind.Object || !target.TryGetProperty(seg, out target))
                return false;
        }
        return true;
    }

    private static string GetString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string? GetNullableString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int GetInt(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var s)) return s;
        return 0;
    }

    private static long GetLong(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l)) return l;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out var s)) return s;
        return 0;
    }

    private static bool GetBool(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
