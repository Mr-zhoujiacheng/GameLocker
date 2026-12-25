using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using GameLocker.Models;
using Microsoft.Win32;

namespace GameLocker.Services;

internal static partial class GameLibraryScraper
{
    internal sealed record Candidate(string Source, string Id, string Name, string? OriginalName = null,
        string? Description = null, string? Year = null, string? Genre = null, Uri? Image = null, string? ImageFile = null,
        Uri? HeroImage = null, Uri? FallbackHero = null, string? Developer = null, string? ControllerSupport = null);

    internal sealed record TrailerInfo(string Url, string? ThumbnailUrl = null, string? Title = null);

    private const int MaxImageBytes = 8 * 1024 * 1024;
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(12)
    };
    private static readonly ConcurrentDictionary<Guid, byte> Pending = new();
    private static readonly ConcurrentDictionary<Guid, byte> PortraitPending = new();
    private static readonly ConcurrentDictionary<Guid, long> MetadataRetryAfter = new();
    private static readonly ConcurrentDictionary<Guid, byte> HeroPending = new();
    private static readonly ConcurrentDictionary<Guid, long> HeroRetryAfter = new();
    private static readonly ConcurrentDictionary<Guid, byte> DetailsPending = new();
    private static readonly ConcurrentDictionary<Guid, long> DetailsRetryAfter = new();
    private static readonly ConcurrentDictionary<Guid, (TrailerInfo? Info, long ExpiresAtMs)> TrailerCache = new();
    private static readonly SemaphoreSlim AutomaticWorker = new(1);
    private static readonly SemaphoreSlim PortraitWorker = new(1);
    private static string CoverDirectory => Path.Combine(GameLibraryStore.DirectoryPath, "game-library-covers");

    static GameLibraryScraper() => Http.DefaultRequestHeaders.UserAgent.ParseAdd(
        "GameLocker/1.0 (+https://github.com/Mr-zhoujiacheng/GameLocker)");

    internal static bool IsPending(Guid id) => Pending.ContainsKey(id);
    internal static bool IsHeroPending(Guid id) => HeroPending.ContainsKey(id);

    private static readonly TimeSpan PersistentRetryCooldown = TimeSpan.FromDays(7);

    private static bool NeedsAutomaticMetadata(GameLibraryEntry entry)
    {
        if (MetadataRetryAfter.TryGetValue(entry.Id, out var until) && Environment.TickCount64 < until)
            return false;
        if (GameLibraryMediaCache.IsCooldownActive(entry.Id, s => s.MetadataTriedUtc, PersistentRetryCooldown))
            return false;
        if (entry.Metadata is null) return true;
        // 后台 Hero / 预告片 / 开发商补刮可能先写入残缺 Metadata（缺少封面或简介），需要继续补全
        if (entry.CoverPath is null && string.IsNullOrWhiteSpace(entry.CustomCover)) return true;
        if (entry.Metadata.Source == "Steam" && string.IsNullOrWhiteSpace(entry.Metadata.Description)) return true;
        return false;
    }

    internal static void Enqueue(IEnumerable<GameLibraryEntry> entries, Action notify)
    {
        var games = entries.ToArray();
        EnqueueSquareCovers(games, notify);
        EnqueuePortraitCovers(games, notify);
        var added = games.Where(entry => NeedsAutomaticMetadata(entry) && Pending.TryAdd(entry.Id, 0)).ToArray();
        if (added.Length == 0) return;
        notify();
        _ = Task.Run(() => ProcessQueueAsync(added, notify));
    }

    /// <summary>快速读取本地 JPG/PNG 图片宽高（仅解析文件头，不完整解码位图）。</summary>
    internal static bool TryReadImageDimensions(string? path, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> head = stackalloc byte[24];
            var read = fs.Read(head);
            if (read < 24) return false;
            // PNG: 8 字节签名 + 4 字节 IHDR 长度 + "IHDR" + 4 字节宽 + 4 字节高
            if (head[0] == 137 && head[1] == 80 && head[2] == 78 && head[3] == 71)
            {
                width = (head[16] << 24) | (head[17] << 16) | (head[18] << 8) | head[19];
                height = (head[20] << 24) | (head[21] << 16) | (head[22] << 8) | head[23];
                return width > 0 && height > 0;
            }
            // JPEG: 扫描 SOF0..SOF15（排除 DHT/DAC/JPG）
            if (head[0] == 0xFF && head[1] == 0xD8)
            {
                fs.Position = 2;
                Span<byte> buf = stackalloc byte[9];
                while (fs.Position < fs.Length)
                {
                    int b = fs.ReadByte();
                    if (b < 0) break;
                    if (b != 0xFF) continue;
                    int marker;
                    do { marker = fs.ReadByte(); } while (marker == 0xFF);
                    if (marker < 0 || marker == 0xD9 || marker == 0xDA) break;
                    if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;
                    if (fs.Read(buf[..2]) < 2) break;
                    int len = (buf[0] << 8) | buf[1];
                    if (len < 2) break;
                    if ((marker >= 0xC0 && marker <= 0xC3) || (marker >= 0xC5 && marker <= 0xC7)
                        || (marker >= 0xC9 && marker <= 0xCB) || (marker >= 0xCD && marker <= 0xCF))
                    {
                        if (fs.Read(buf[..5]) < 5) break;
                        height = (buf[1] << 8) | buf[2];
                        width = (buf[3] << 8) | buf[4];
                        return width > 0 && height > 0;
                    }
                    fs.Seek(len - 2, SeekOrigin.Current);
                }
            }
        }
        catch { }
        return false;
    }

    internal static bool IsLandscapeImageFile(string? path) =>
        TryReadImageDimensions(path, out var w, out var h) && w > h * 1.12;

    private static bool IsPortraitOrSquareImageBytes(byte[] bytes)
    {
        if (bytes.Length < 24) return false;
        if (bytes[0] == 137 && bytes[1] == 80 && bytes[2] == 78 && bytes[3] == 71)
        {
            int w = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
            int h = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
            return w > 0 && h > 0 && h >= w;
        }
        if (bytes[0] == 0xFF && bytes[1] == 0xD8)
        {
            var i = 2;
            while (i + 4 < bytes.Length)
            {
                if (bytes[i++] != 0xFF) continue;
                while (i < bytes.Length && bytes[i] == 0xFF) i++;
                if (i >= bytes.Length) break;
                var marker = bytes[i++];
                if (marker == 0xD9 || marker == 0xDA) break;
                if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;
                if (i + 2 > bytes.Length) break;
                int len = (bytes[i] << 8) | bytes[i + 1];
                if (len < 2 || i + len > bytes.Length) break;
                if ((marker >= 0xC0 && marker <= 0xC3) || (marker >= 0xC5 && marker <= 0xC7)
                    || (marker >= 0xC9 && marker <= 0xCB) || (marker >= 0xCD && marker <= 0xCF))
                {
                    if (i + 7 > bytes.Length) break;
                    int h = (bytes[i + 3] << 8) | bytes[i + 4];
                    int w = (bytes[i + 5] << 8) | bytes[i + 6];
                    return w > 0 && h > 0 && h >= w;
                }
                i += len;
            }
        }
        return false;
    }

    /// <summary>后台静默把存量游戏中误存为横版 header_image 的详情封面自动升级为真正的竖版海报（600x900）。</summary>
    private static void EnqueuePortraitCovers(GameLibraryEntry[] games, Action notify)
    {
        var pending = games.Where(g =>
            string.IsNullOrWhiteSpace(g.CustomCover)
            && g.CoverPath is { Length: > 0 } coverPath
            && IsLandscapeImageFile(coverPath)
            && !GameLibraryMediaCache.IsCooldownActive(g.Id, s => s.PortraitRetryAfterUtc, TimeSpan.Zero)
            && PortraitPending.TryAdd(g.Id, 0)).ToArray();
        if (pending.Length == 0) return;

        _ = Task.Run(async () =>
        {
            await PortraitWorker.WaitAsync().ConfigureAwait(false);
            try
            {
                foreach (var game in pending)
                {
                    string? portrait = null;
                    try
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                        var token = timeout.Token;
                        var appId = await ResolveSteamAppIdAsync(game, token).ConfigureAwait(false);
                        if (appId is not null)
                            portrait = await DownloadSteamPortraitOnlyAsync(appId, token).ConfigureAwait(false);
                        if (portrait is null && string.Equals(game.Platform, "Epic", StringComparison.OrdinalIgnoreCase))
                        {
                            var epic = await TryDownloadEpicCoverAsync(game, token).ConfigureAwait(false);
                            if (epic is not null && !IsLandscapeImageFile(Path.Combine(CoverDirectory, epic)))
                                portrait = epic;
                        }
                        portrait ??= await FindStorePortraitCoverAsync(game, token).ConfigureAwait(false);

                        GameLibraryMediaCache.UpdateState(game.Id, state =>
                            state.PortraitRetryAfterUtc = portrait is null ? DateTimeOffset.UtcNow + PersistentRetryCooldown : null);

                        if (portrait is not null && GameLibraryStore.Update(game.Id, current =>
                        {
                            if (current.Target != game.Target || !string.IsNullOrWhiteSpace(current.CustomCover))
                                return current;
                            if (current.Metadata is { } meta)
                                return current with { Metadata = meta with { Cover = portrait } };
                            return current with
                            {
                                Metadata = new(appId is not null ? "Steam" : (current.Platform ?? "Store"),
                                    appId ?? current.PlatformId ?? current.Name,
                                    current.Name, null, null, null, null, portrait)
                            };
                        }))
                        {
                            notify();
                        }
                    }
                    catch (Exception ex)
                    {
                        DebugLog.Write($"[游戏库] 升级竖版封面失败({game.DisplayName})：{ex.GetType().Name}");
                        GameLibraryMediaCache.UpdateState(game.Id, state =>
                            state.PortraitRetryAfterUtc = DateTimeOffset.UtcNow.AddMinutes(15));
                    }
                    await Task.Delay(250).ConfigureAwait(false);
                }
            }
            finally
            {
                foreach (var game in pending) PortraitPending.TryRemove(game.Id, out _);
                PortraitWorker.Release();
            }
        });
    }

    /// <summary>为尚无宽屏长背景壁纸的游戏在后台自动补刮 Hero 壁纸，完成后通知刷新。</summary>
    internal static void EnqueueHero(GameLibraryEntry entry, Action notify)
    {
        if (entry.HeroPath is not null) return;
        if (HeroRetryAfter.TryGetValue(entry.Id, out var until) && Environment.TickCount64 < until) return;
        if (GameLibraryMediaCache.IsCooldownActive(entry.Id, s => s.HeroTriedUtc, PersistentRetryCooldown)) return;
        if (!HeroPending.TryAdd(entry.Id, 0)) return;
        notify();
        _ = Task.Run(async () =>
        {
            var downloaded = false;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                var token = timeout.Token;
                var appId = await ResolveSteamAppIdAsync(entry, token).ConfigureAwait(false);
                string? hero = null;
                string heroSource = "Steam";
                string? heroExternalId = appId;
                if (appId is not null)
                    hero = await DownloadSteamHeroAsync(appId, details: null, token).ConfigureAwait(false);
                if (hero is null && string.Equals(entry.Platform, "Epic", StringComparison.OrdinalIgnoreCase))
                {
                    hero = await TryDownloadEpicHeroAsync(entry, token).ConfigureAwait(false);
                    if (hero is not null)
                    {
                        heroSource = "Epic";
                        heroExternalId = entry.PlatformId ?? entry.Name;
                    }
                }
                if (hero is not null)
                {
                    downloaded = true;
                    GameLibraryStore.Update(entry.Id, current =>
                    {
                        if (current.Target != entry.Target) return current;
                        if (current.Metadata is { } meta)
                            return current with { Metadata = meta with { Hero = hero } };
                        return current with
                        {
                            Metadata = new(heroSource, heroExternalId ?? current.Name, current.Name, null, null, null, null, null, null, hero)
                        };
                    });
                }
            }
            catch (Exception error)
            {
                DebugLog.Write($"[游戏库] 自动获取背景壁纸失败：{error.GetType().Name}");
            }
            finally
            {
                if (!downloaded)
                {
                    HeroRetryAfter[entry.Id] = Environment.TickCount64 + 60_000;
                    GameLibraryMediaCache.UpdateState(entry.Id, s => s.HeroTriedUtc = DateTimeOffset.UtcNow);
                }
                else
                {
                    HeroRetryAfter.TryRemove(entry.Id, out _);
                    GameLibraryMediaCache.UpdateState(entry.Id, s => s.HeroTriedUtc = null);
                }
                HeroPending.TryRemove(entry.Id, out _);
                notify();
            }
        });
    }

    /// <summary>为存量游戏在后台自动补全开发商与手柄支持信息，完成后通知刷新。</summary>
    internal static void EnqueueDetails(GameLibraryEntry entry, Action notify)
    {
        if (entry.Metadata is { Developer.Length: > 0 } && entry.Metadata.ControllerSupport is { Length: > 0 }) return;
        if (DetailsRetryAfter.TryGetValue(entry.Id, out var until) && Environment.TickCount64 < until) return;
        if (GameLibraryMediaCache.IsCooldownActive(entry.Id, s => s.DetailsTriedUtc, PersistentRetryCooldown)) return;
        if (!DetailsPending.TryAdd(entry.Id, 0)) return;
        _ = Task.Run(async () =>
        {
            var updated = false;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var token = timeout.Token;
                var appId = await ResolveSteamAppIdAsync(entry, token).ConfigureAwait(false);
                if (appId is not null)
                {
                    var details = await TrySteamDetailsAsync(appId, token).ConfigureAwait(false);
                    if (details is not null && (details.Developer is not null || details.ControllerSupport is not null))
                    {
                        GameLibraryStore.Update(entry.Id, current =>
                        {
                            if (current.Target != entry.Target) return current;
                            updated = true;
                            if (current.Metadata is { } meta)
                            {
                                return current with
                                {
                                    Metadata = meta with
                                    {
                                        Developer = details.Developer ?? meta.Developer,
                                        ControllerSupport = details.ControllerSupport ?? meta.ControllerSupport
                                    }
                                };
                            }
                            return current with
                            {
                                Metadata = new("Steam", appId, current.Name, details.OriginalName,
                                    details.Description, details.Year, details.Genre, null, null, null,
                                    details.Developer, details.ControllerSupport)
                            };
                        });
                    }
                }
            }
            catch (Exception error)
            {
                DebugLog.Write($"[游戏库] 自动补全开发商与手柄信息失败：{error.GetType().Name}");
            }
            finally
            {
                if (!updated)
                {
                    DetailsRetryAfter[entry.Id] = Environment.TickCount64 + 300_000;
                    GameLibraryMediaCache.UpdateState(entry.Id, s => s.DetailsTriedUtc = DateTimeOffset.UtcNow);
                }
                else
                {
                    DetailsRetryAfter.TryRemove(entry.Id, out _);
                    GameLibraryMediaCache.UpdateState(entry.Id, s => s.DetailsTriedUtc = null);
                }
                DetailsPending.TryRemove(entry.Id, out _);
                if (updated) notify();
            }
        });
    }

    internal static void InvalidateTrailerCache(Guid gameId)
    {
        TrailerCache.TryRemove(gameId, out _);
        GameLibraryVideoCache.Invalidate(gameId);
        GameLibraryMediaCache.UpdateState(gameId, s => { s.NoTrailer = false; s.TrailerTriedUtc = null; });
    }

    /// <summary>
    /// 按游戏拉取官方预览/预告视频（优先本地已缓存视频与已保存的 TrailerUrl，未命中时再查 Steam Store 接口），
    /// 并持久化负缓存，避免无预告片的游戏反复请求。
    /// </summary>
    internal static async Task<TrailerInfo?> FetchTrailerAsync(GameLibraryEntry entry, CancellationToken token, bool forceRefresh = false)
    {
        var now = Environment.TickCount64;
        if (!forceRefresh)
        {
            if (TrailerCache.TryGetValue(entry.Id, out var cached) && now < cached.ExpiresAtMs)
                return cached.Info;
            if (entry.Metadata?.TrailerUrl is { Length: > 0 } savedUrl && IsValidVideoUrl(savedUrl))
            {
                var info = new TrailerInfo(savedUrl);
                TrailerCache[entry.Id] = (info, now + 24 * 3600_000L);
                return info;
            }
            if (GameLibraryMediaCache.IsKnownNoTrailer(entry.Id, PersistentRetryCooldown))
            {
                TrailerCache[entry.Id] = (null, now + 6 * 3600_000L);
                return null;
            }
        }

        try
        {
            var appId = await ResolveSteamAppIdAsync(entry, token).ConfigureAwait(false);
            TrailerInfo? found = null;
            if (appId is not null)
            {
                var locale = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? "schinese" : "english";
                using var doc = await GetJsonAsync(
                    $"https://store.steampowered.com/api/appdetails?appids={appId}&l={locale}&cc=US&filters=movies", token).ConfigureAwait(false);

                if (doc.RootElement.TryGetProperty(appId, out var app)
                    && app.TryGetProperty("data", out var data)
                    && data.TryGetProperty("movies", out var movies)
                    && movies.ValueKind == JsonValueKind.Array)
                {
                    JsonElement? bestMovie = null;
                    foreach (var m in movies.EnumerateArray())
                    {
                        if (bestMovie is null) bestMovie = m;
                        if (m.TryGetProperty("highlight", out var hl) && hl.ValueKind == JsonValueKind.True)
                        {
                            bestMovie = m;
                            break;
                        }
                    }
                    if (bestMovie is { } movie)
                    {
                        var url = ExtractSteamMovieUrl(movie);
                        if (url is not null)
                        {
                            var thumb = NormalizeHttpsUrl(Text(movie, "thumbnail"));
                            var title = Text(movie, "name");
                            found = new TrailerInfo(url, thumb, title);
                        }
                    }
                }
            }

            if (found is null && string.Equals(entry.Platform, "Epic", StringComparison.OrdinalIgnoreCase))
                found = TryGetEpicLocalTrailer(entry);

            TrailerCache[entry.Id] = (found, now + (found is not null ? 24 * 3600_000L : 6 * 3600_000L));
            if (found is not null)
            {
                GameLibraryMediaCache.UpdateState(entry.Id, s => { s.NoTrailer = false; s.TrailerTriedUtc = DateTimeOffset.UtcNow; });
                try
                {
                    var trailerSource = appId is not null ? "Steam" : "Epic";
                    var trailerExternalId = appId ?? entry.PlatformId ?? entry.Name;
                    GameLibraryStore.Update(entry.Id, current =>
                    {
                        if (current.Target != entry.Target) return current;
                        if (current.Metadata is { } meta)
                            return current with { Metadata = meta with { TrailerUrl = found.Url } };
                        return current with
                        {
                            Metadata = new(trailerSource, trailerExternalId, current.Name, null, null, null, null, null, null, null, null, null, found.Url)
                        };
                    });
                }
                catch { }
            }
            else
            {
                GameLibraryMediaCache.UpdateState(entry.Id, s => { s.NoTrailer = true; s.TrailerTriedUtc = DateTimeOffset.UtcNow; });
            }
            return found;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            DebugLog.Write($"[游戏库] 获取预览视频失败：{error.GetType().Name}");
            TrailerCache[entry.Id] = (null, now + 90_000L);
            return null;
        }
    }

    private static string? ExtractSteamMovieUrl(JsonElement movie)
    {
        // 现代 Steam 商店优先返回 hls_h264 (.m3u8)，老条目提供 mp4.480 / mp4.max
        var hls = NormalizeHttpsUrl(Text(movie, "hls_h264"));
        if (hls is not null) return hls;

        if (movie.TryGetProperty("mp4", out var mp4) && mp4.ValueKind == JsonValueKind.Object)
        {
            var mp4Low = NormalizeHttpsUrl(Text(mp4, "480"));
            if (mp4Low is not null) return mp4Low;
            var mp4Max = NormalizeHttpsUrl(Text(mp4, "max"));
            if (mp4Max is not null) return mp4Max;
        }

        var dash = NormalizeHttpsUrl(Text(movie, "dash_h264"));
        if (dash is not null) return dash;

        if (movie.TryGetProperty("webm", out var webm) && webm.ValueKind == JsonValueKind.Object)
        {
            var webmLow = NormalizeHttpsUrl(Text(webm, "480"));
            if (webmLow is not null) return webmLow;
            var webmMax = NormalizeHttpsUrl(Text(webm, "max"));
            if (webmMax is not null) return webmMax;
        }
        return null;
    }

    private static string? NormalizeHttpsUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            trimmed = "https://" + trimmed[7..];
        return IsValidVideoUrl(trimmed) ? trimmed : null;
    }

    private static bool IsValidVideoUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    internal static async Task<string?> ResolveSteamAppIdAsync(GameLibraryEntry entry, CancellationToken token)
    {
        if (entry.Metadata?.Source == "Steam" && uint.TryParse(entry.Metadata.ExternalId, out var metaId))
            return metaId.ToString(CultureInfo.InvariantCulture);
        if (entry.Platform == "Steam" && uint.TryParse(entry.PlatformId, out var platId))
            return platId.ToString(CultureInfo.InvariantCulture);
        if (GameLibraryImport.TryFindNearbySteamAppId(entry.GameExecutable ?? entry.Executable ?? entry.Target) is { } localSteamId
            || GameLibraryImport.TryFindNearbySteamAppId(entry.InstallDirectory) is { } dirSteamId && (localSteamId = dirSteamId) is not null)
            return localSteamId;

        string? fallbackId = null;
        foreach (var query in BuildAutoSearchQueries(entry))
        {
            var exact = await FindExactSteamCandidateAsync(query, token).ConfigureAwait(false);
            if (exact is not null) return exact.Id;
            if (fallbackId is null)
            {
                try
                {
                    var results = await SearchSteamAsync(query, token).ConfigureAwait(false);
                    fallbackId = results.FirstOrDefault()?.Id;
                }
                catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException && !token.IsCancellationRequested) { }
            }
        }
        return fallbackId;
    }

    private static async Task ProcessQueueAsync(GameLibraryEntry[] entries, Action notify)
    {
        await AutomaticWorker.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var entry in entries)
            {
                var saved = false;
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                    var token = timeout.Token;
                    Candidate? match = null;
                    var steamId = entry.Platform == "Steam" && uint.TryParse(entry.PlatformId, out var platId)
                        ? platId.ToString(CultureInfo.InvariantCulture)
                        : (entry.Metadata?.Source == "Steam" && uint.TryParse(entry.Metadata.ExternalId, out var metaId)
                            ? metaId.ToString(CultureInfo.InvariantCulture)
                            : GameLibraryImport.TryFindNearbySteamAppId(entry.GameExecutable ?? entry.Executable ?? entry.Target)
                                ?? GameLibraryImport.TryFindNearbySteamAppId(entry.InstallDirectory));
                    if (steamId is not null)
                    {
                        match = await SteamDetailsAsync(steamId, token).ConfigureAwait(false);
                    }
                    else
                    {
                        foreach (var query in BuildAutoSearchQueries(entry))
                        {
                            match = await FindExactSteamCandidateAsync(query, token).ConfigureAwait(false);
                            if (match is not null) break;
                            try
                            {
                                var wikidata = await SearchWikidataAsync(query, token).ConfigureAwait(false);
                                var exactWiki = wikidata.Where(candidate => SameTitle(candidate.Name, query) ||
                                    (candidate.OriginalName is { } original && SameTitle(original, query))).Take(2).ToArray();
                                if (exactWiki.Length == 1)
                                {
                                    match = exactWiki[0];
                                    break;
                                }
                            }
                            catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException && !token.IsCancellationRequested) { }
                        }
                        if (match is null && string.Equals(entry.Platform, "Epic", StringComparison.OrdinalIgnoreCase))
                            match = TryBuildEpicLocalCandidate(entry);
                    }
                    if (match is not null) saved = await SaveAsync(entry, match, token, automatic: true).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    DebugLog.Write($"[游戏库] 自动获取资料失败：{error.GetType().Name}");
                }
                finally
                {
                    if (saved)
                    {
                        MetadataRetryAfter.TryRemove(entry.Id, out _);
                        GameLibraryMediaCache.UpdateState(entry.Id, s => s.MetadataTriedUtc = null);
                    }
                    else
                    {
                        MetadataRetryAfter[entry.Id] = Environment.TickCount64 + 300_000;
                        GameLibraryMediaCache.UpdateState(entry.Id, s => s.MetadataTriedUtc = DateTimeOffset.UtcNow);
                    }
                    Pending.TryRemove(entry.Id, out _);
                    notify();
                }
                await Task.Delay(350).ConfigureAwait(false);
            }
        }
        finally { AutomaticWorker.Release(); }
    }

    private static IReadOnlyList<string> BuildAutoSearchQueries(GameLibraryEntry entry)
    {
        var queries = new List<string>(3);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? raw)
        {
            if (queries.Count >= 3 || string.IsNullOrWhiteSpace(raw)) return;
            var cleaned = raw.Trim();
            if (cleaned.Length < 2 || !seen.Add(cleaned)) return;
            queries.Add(cleaned);
        }

        foreach (var candidate in GameLibraryImport.CollectSearchCandidates(entry))
            Add(candidate);
        Add(entry.Name);
        return queries;
    }

    private static async Task<Candidate?> FindExactSteamCandidateAsync(string query, CancellationToken token)
    {
        try
        {
            var localized = await SearchSteamAsync(query, token).ConfigureAwait(false);
            var exactLocalized = localized.Where(candidate => SameTitle(candidate.Name, query)).Take(2).ToArray();
            if (exactLocalized.Length == 1) return exactLocalized[0];
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException && !token.IsCancellationRequested) { }

        // 中文系统下 Steam 搜索返回中文名，英文查询名需再以英文语言校验精确匹配，命中后 SaveAsync 会自动拉取官方中文名与资料
        if (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" && HasAsciiLetters(query))
        {
            try
            {
                var english = await SearchSteamAsync(query, token, forceEnglish: true).ConfigureAwait(false);
                var exactEnglish = english.Where(candidate => SameTitle(candidate.Name, query)).Take(2).ToArray();
                if (exactEnglish.Length == 1) return exactEnglish[0];
            }
            catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException && !token.IsCancellationRequested) { }
        }
        return null;
    }

    private static bool HasAsciiLetters(string text)
    {
        foreach (var ch in text)
            if (char.IsAsciiLetter(ch)) return true;
        return false;
    }

    internal static async Task<IReadOnlyList<Candidate>> SearchAsync(string name, CancellationToken token, bool automatic = false)
    {
        IReadOnlyList<Candidate> steam;
        try { steam = await SearchSteamAsync(name, token).ConfigureAwait(false); }
        catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException && !token.IsCancellationRequested)
        { steam = []; }
        if (steam.Any(game => SameTitle(game.Name, name)) || (!automatic && steam.Count > 0)) return steam;
        try
        {
            var wikidata = await SearchWikidataAsync(name, token).ConfigureAwait(false);
            return steam.Concat(wikidata).ToArray();
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException && !token.IsCancellationRequested)
        {
            if (steam.Count > 0) return steam;
            throw;
        }
    }

    private static async Task<IReadOnlyList<Candidate>> SearchSteamAsync(string name, CancellationToken token, bool forceEnglish = false)
    {
        if (string.IsNullOrWhiteSpace(name)) return [];
        var term = Uri.EscapeDataString(name.Length > 120 ? name[..120] : name);
        var locale = forceEnglish ? "english" : (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? "schinese" : "english");
        using var search = await GetJsonAsync($"https://store.steampowered.com/api/storesearch/?term={term}&l={locale}&cc=US", token).ConfigureAwait(false);
        if (!search.RootElement.TryGetProperty("items", out var results) || results.ValueKind != JsonValueKind.Array) return [];
        var games = new List<Candidate>();
        foreach (var result in results.EnumerateArray().Take(8))
        {
            if (!result.TryGetProperty("id", out var value) || !value.TryGetUInt32(out var id)
                || Text(result, "name") is not { Length: > 0 } title || Text(result, "type") != "app") continue;
            games.Add(new("Steam", id.ToString(CultureInfo.InvariantCulture), title, Image: SteamImage(Text(result, "tiny_image"))));
        }
        return games;
    }

    private static async Task<Candidate?> SteamDetailsAsync(string id, CancellationToken token)
    {
        var locale = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? "schinese" : "english";
        using var result = await GetJsonAsync($"https://store.steampowered.com/api/appdetails?appids={id}&l={locale}&cc=US", token).ConfigureAwait(false);
        if (!result.RootElement.TryGetProperty(id, out var app) || !app.TryGetProperty("data", out var data)
            || Text(data, "type") != "game" || Text(data, "name") is not { Length: > 0 } name) return null;
        var description = Text(data, "short_description");
        if (description is not null)
            description = WebUtility.HtmlDecode(HtmlTag().Replace(description, " ")).Trim();
        string? year = null;
        if (data.TryGetProperty("release_date", out var release) && Text(release, "date") is { } date && Year().Match(date) is { Success: true } match)
            year = match.Value;
        var genre = data.TryGetProperty("genres", out var genres) && genres.ValueKind == JsonValueKind.Array
            ? string.Join(" / ", genres.EnumerateArray().Select(value => Text(value, "description")).OfType<string>()) : null;

        string? developer = null;
        if (data.TryGetProperty("developers", out var devs) && devs.ValueKind == JsonValueKind.Array)
            developer = devs.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()?.Trim()).FirstOrDefault(s => !string.IsNullOrEmpty(s));

        string? controllerSupport = Text(data, "controller_support")?.ToLowerInvariant() switch
        {
            "full" => "完全支持手柄",
            "partial" => "部分支持手柄",
            _ => null
        };
        if (controllerSupport is null && data.TryGetProperty("categories", out var categories) && categories.ValueKind == JsonValueKind.Array)
        {
            foreach (var cat in categories.EnumerateArray())
            {
                if (!cat.TryGetProperty("id", out var cid) || !cid.TryGetInt32(out var catId)) continue;
                if (catId == 28) { controllerSupport = "完全支持手柄"; break; }
                if (catId == 18) controllerSupport = "部分支持手柄";
            }
        }

        var backgroundRaw = SteamImage(Text(data, "background_raw")) ?? SteamImage(Text(data, "background"));
        Uri? screenshot = null;
        if (data.TryGetProperty("screenshots", out var shots) && shots.ValueKind == JsonValueKind.Array)
        {
            foreach (var shot in shots.EnumerateArray())
            {
                screenshot = SteamImage(Text(shot, "path_full")) ?? SteamImage(Text(shot, "path_thumbnail"));
                if (screenshot is not null) break;
            }
        }
        return new("Steam", id, name, Description: description, Year: year, Genre: genre,
            Image: SteamImage(Text(data, "header_image")), HeroImage: backgroundRaw, FallbackHero: screenshot,
            Developer: developer, ControllerSupport: controllerSupport);
    }

    internal static async Task<bool> SaveAsync(GameLibraryEntry entry, Candidate candidate, CancellationToken token, bool automatic = false)
    {
        var result = candidate;
        if (candidate.Source == "Steam" && candidate.Description is null)
        {
            result = await SteamDetailsAsync(candidate.Id, token).ConfigureAwait(false)
                ?? throw new InvalidOperationException("所选商店条目未提供游戏资料");
            if (!SameTitle(candidate.Name, result.Name)) result = result with { OriginalName = candidate.Name };
        }
        string? cover = null;
        string? hero = null;
        string? attribution = null;
        try
        {
            if (result.Source == "Steam")
            {
                cover = await DownloadSteamCoverAsync(result.Id, result.Image, token).ConfigureAwait(false);
                hero = await DownloadSteamHeroAsync(result.Id, result, token).ConfigureAwait(false);
                if (string.Equals(entry.Platform, "Epic", StringComparison.OrdinalIgnoreCase))
                {
                    cover ??= await TryDownloadEpicCoverAsync(entry, token).ConfigureAwait(false);
                    hero ??= await TryDownloadEpicHeroAsync(entry, token).ConfigureAwait(false);
                }
            }
            else if (result.Source == "Epic")
            {
                cover = await TryDownloadEpicCoverAsync(entry, token).ConfigureAwait(false);
                hero = await TryDownloadEpicHeroAsync(entry, token).ConfigureAwait(false);
            }
            else if (result.ImageFile is { } image)
            {
                (cover, attribution) = await DownloadCommonsCoverAsync(image, token).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException) { }
        var stored = false;
        GameLibraryStore.Update(entry.Id, current =>
        {
            if (current.Target != entry.Target) return current;
            var existing = current.Metadata;
            // 若已有完整资料（封面与简介均存在），自动抓取不再覆盖用户/已有记录；残缺占位记录允许合并补全
            if (automatic && existing is not null
                && !string.IsNullOrWhiteSpace(existing.Cover)
                && !string.IsNullOrWhiteSpace(existing.Description))
                return current;
            stored = true;
            return current with { Metadata = new(
                result.Source,
                result.Id,
                result.Name,
                result.OriginalName ?? existing?.OriginalName,
                result.Description ?? existing?.Description,
                result.Year ?? existing?.Year,
                result.Genre ?? existing?.Genre,
                cover ?? existing?.Cover,
                cover is null ? existing?.ImageAttribution : attribution,
                hero ?? existing?.Hero,
                result.Developer ?? existing?.Developer,
                result.ControllerSupport ?? existing?.ControllerSupport,
                existing?.TrailerUrl) };
        });
        if (stored)
            GameLibraryNewsService.Invalidate(entry.Id);
        return stored;
    }

    private sealed record SteamBrowseAssets(Uri? Capsule2x, Uri? Capsule, Uri? Hero2x, Uri? Hero);

    /// <summary>
    /// 通过 Steam 官方 IStoreBrowseService/GetItems/v1 获取带哈希子目录的精确资源 URL（适配 2024-2026+ 新游戏竖版海报与 Hero 壁纸）。
    /// </summary>
    private static async Task<SteamBrowseAssets?> TryFetchSteamBrowseAssetsAsync(string appId, CancellationToken token)
    {
        if (!uint.TryParse(appId, out var numericId)) return null;
        try
        {
            var lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? "schinese" : "english";
            var inputJson = $"{{\"ids\":[{{\"appid\":{numericId}}}],\"context\":{{\"language\":\"{lang}\",\"country_code\":\"US\"}},\"data_request\":{{\"include_assets\":true}}}}";
            var url = "https://api.steampowered.com/IStoreBrowseService/GetItems/v1/?input_json=" + Uri.EscapeDataString(inputJson);
            using var doc = await GetJsonAsync(url, token).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("response", out var resp)
                || !resp.TryGetProperty("store_items", out var items)
                || items.ValueKind != JsonValueKind.Array)
                return null;
            foreach (var item in items.EnumerateArray())
            {
                if (!item.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Object)
                    continue;
                var format = Text(assets, "asset_url_format");
                if (string.IsNullOrWhiteSpace(format)) continue;

                Uri? Build(string field)
                {
                    var file = Text(assets, field);
                    if (string.IsNullOrWhiteSpace(file)) return null;
                    var relative = format.Replace("${FILENAME}", file, StringComparison.Ordinal);
                    if (relative.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                        || relative.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                        return SteamImage(relative);
                    var full = "https://shared.fastly.steamstatic.com/store_item_assets/" + relative.TrimStart('/');
                    return SteamImage(full);
                }

                return new SteamBrowseAssets(
                    Build("library_capsule_2x"),
                    Build("library_capsule"),
                    Build("library_hero_2x"),
                    Build("library_hero"));
            }
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException && !token.IsCancellationRequested) { }
        return null;
    }

    private static async Task<string?> DownloadSteamPortraitOnlyAsync(string appId, CancellationToken token)
    {
        var browse = await TryFetchSteamBrowseAssetsAsync(appId, token).ConfigureAwait(false);
        foreach (var uri in new[] { browse?.Capsule2x, browse?.Capsule })
        {
            if (uri is null) continue;
            var saved = await TryDownloadImageAsync(uri, token, requirePortrait: true).ConfigureAwait(false);
            if (saved is not null) return saved;
        }

        var cdnVerticals = new[]
        {
            new Uri($"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_600x900_2x.jpg"),
            new Uri($"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_600x900.jpg")
        };
        foreach (var uri in cdnVerticals)
        {
            var saved = await TryDownloadImageAsync(uri, token, requirePortrait: true).ConfigureAwait(false);
            if (saved is not null) return saved;
        }

        return await TryImportLocalSteamArtworkAsync(appId, hero: false, includeHeaderFallback: false, token).ConfigureAwait(false);
    }

    /// <summary>
    /// 按优先级获取 Steam 封面：
    /// 1) IStoreBrowseService 哈希路径竖版 library_capsule_2x / library_capsule；
    /// 2) 传统在线竖版 library_600x900_2x / library_600x900；
    /// 3) 本地 Steam appcache\librarycache（兼容新版哈希子目录与多语言 library_capsule*.jpg）；
    /// 4) 商店 appdetails 返回的带哈希 header_image；
    /// 5) 本地 librarycache 的 library_header.jpg 兜底。
    /// </summary>
    private static async Task<string?> DownloadSteamCoverAsync(string appId, Uri? fallbackHeader, CancellationToken token)
    {
        var portrait = await DownloadSteamPortraitOnlyAsync(appId, token).ConfigureAwait(false);
        if (portrait is not null) return portrait;

        if (fallbackHeader is not null)
        {
            var savedHeader = await TryDownloadImageAsync(fallbackHeader, token).ConfigureAwait(false);
            if (savedHeader is not null) return savedHeader;
        }

        return await TryImportLocalSteamArtworkAsync(appId, hero: false, includeHeaderFallback: true, token).ConfigureAwait(false);
    }

    /// <summary>按优先级下载 Steam 宽屏长背景壁纸（IStoreBrowseService library_hero_2x → 传统 library_hero → 本地缓存 → background_raw → 游戏截图 → header_image）。</summary>
    private static async Task<string?> DownloadSteamHeroAsync(string appId, Candidate? details, CancellationToken token)
    {
        var browse = await TryFetchSteamBrowseAssetsAsync(appId, token).ConfigureAwait(false);
        var candidates = new List<Uri>();
        if (browse?.Hero2x is not null) candidates.Add(browse.Hero2x);
        if (browse?.Hero is not null) candidates.Add(browse.Hero);
        candidates.Add(new($"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_hero.jpg"));
        candidates.Add(new($"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_hero_2x.jpg"));
        foreach (var uri in candidates)
        {
            var saved = await TryDownloadImageAsync(uri, token).ConfigureAwait(false);
            if (saved is not null) return saved;
        }

        var localHero = await TryImportLocalSteamArtworkAsync(appId, hero: true, includeHeaderFallback: false, token).ConfigureAwait(false);
        if (localHero is not null) return localHero;

        details ??= await TrySteamDetailsAsync(appId, token).ConfigureAwait(false);
        if (details is null) return null;

        foreach (var uri in new[] { details.HeroImage, details.FallbackHero, details.Image })
        {
            if (uri is null) continue;
            var saved = await TryDownloadImageAsync(uri, token).ConfigureAwait(false);
            if (saved is not null) return saved;
        }
        return null;
    }

    private static async Task<string?> TryImportLocalSteamArtworkAsync(string appId, bool hero, bool includeHeaderFallback, CancellationToken token)
    {
        try
        {
            var steamRoot = FindSteamClientRoot();
            if (steamRoot is null) return null;
            var cacheRoot = Path.Combine(steamRoot, "appcache", "librarycache");
            if (!Directory.Exists(cacheRoot)) return null;

            string[] preferredNames = hero
                ? ["library_hero_2x.jpg", "library_hero.jpg", $"{appId}_library_hero.jpg"]
                : includeHeaderFallback
                    ? ["library_header.jpg", "header.jpg", $"{appId}_header.jpg"]
                    : ["library_capsule_schinese_2x.jpg", "library_capsule_2x.jpg", "library_capsule_schinese.jpg", "library_capsule.jpg", "library_600x900_2x.jpg", "library_600x900.jpg", $"{appId}_library_600x900.jpg"];

            var appDir = Path.Combine(cacheRoot, appId);
            string? match = null;
            if (Directory.Exists(appDir))
            {
                var files = Directory.GetFiles(appDir, "*.jpg", SearchOption.AllDirectories)
                    .Concat(Directory.GetFiles(appDir, "*.png", SearchOption.AllDirectories))
                    .ToArray();
                foreach (var want in preferredNames)
                {
                    match = files.FirstOrDefault(f =>
                        Path.GetFileName(f).Equals(want, StringComparison.OrdinalIgnoreCase));
                    if (match is not null) break;
                }
                if (match is null && !hero && !includeHeaderFallback)
                {
                    match = files.FirstOrDefault(f =>
                    {
                        var fn = Path.GetFileName(f);
                        return (fn.StartsWith("library_capsule", StringComparison.OrdinalIgnoreCase)
                                || fn.Contains("600x900", StringComparison.OrdinalIgnoreCase))
                            && !IsLandscapeImageFile(f);
                    });
                }
            }
            if (match is null)
            {
                foreach (var want in preferredNames)
                {
                    var flat = Path.Combine(cacheRoot, want);
                    if (File.Exists(flat)) { match = flat; break; }
                }
            }
            if (match is null) return null;

            var info = new FileInfo(match);
            if (info.Length <= 0 || info.Length > MaxImageBytes) return null;
            var bytes = await File.ReadAllBytesAsync(match, token).ConfigureAwait(false);
            if (!hero && !includeHeaderFallback && !IsPortraitOrSquareImageBytes(bytes)) return null;
            return await SaveImageAsync(bytes, token).ConfigureAwait(false);
        }
        catch { return null; }
    }

    private static string? FindSteamClientRoot()
    {
        try
        {
            var path = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
                ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string
                ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath", null) as string;
            return !string.IsNullOrWhiteSpace(path) && Directory.Exists(path) ? path : null;
        }
        catch { return null; }
    }

    private static async Task<Candidate?> TrySteamDetailsAsync(string appId, CancellationToken token)
    {
        try { return await SteamDetailsAsync(appId, token).ConfigureAwait(false); }
        catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException && !token.IsCancellationRequested)
        { return null; }
    }

    private static async Task<string?> TryDownloadImageAsync(Uri uri, CancellationToken token, bool requirePortrait = false)
    {
        try { return await DownloadImageAsync(uri, token, requirePortrait).ConfigureAwait(false); }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException && !token.IsCancellationRequested)
        { return null; }
    }

    internal static async Task<string> SaveManualCoverAsync(string path)
    {
        await using var input = File.OpenRead(path);
        var bytes = await ReadLimitedAsync(input, MaxImageBytes, CancellationToken.None).ConfigureAwait(false);
        return await SaveImageAsync(bytes, CancellationToken.None).ConfigureAwait(false)
            ?? throw new InvalidDataException("无法识别图片内容");
    }

    private static async Task<string?> DownloadImageAsync(Uri uri, CancellationToken token, bool requirePortrait = false)
    {
        using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxImageBytes) return null;
        var data = await ReadLimitedAsync(await response.Content.ReadAsStreamAsync(token), MaxImageBytes, token).ConfigureAwait(false);
        if (requirePortrait && !IsPortraitOrSquareImageBytes(data)) return null;
        return await SaveImageAsync(data, token).ConfigureAwait(false);
    }

    private static async Task<string?> SaveImageAsync(byte[] bytes, CancellationToken token)
    {
        var type = bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ? ".png"
            : bytes.AsSpan().StartsWith(new byte[] { 255, 216, 255 }) ? ".jpg" : null;
        if (type is null) return null;
        var name = Convert.ToHexString(SHA256.HashData(bytes)) + type;
        Directory.CreateDirectory(CoverDirectory);
        var path = Path.Combine(CoverDirectory, name);
        if (File.Exists(path)) return name;
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, bytes, token).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
        return name;
    }

    private static async Task<JsonDocument> GetJsonAsync(string url, CancellationToken token)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var bytes = await ReadLimitedAsync(await response.Content.ReadAsStreamAsync(token), 1024 * 1024, token).ConfigureAwait(false);
        return JsonDocument.Parse(bytes);
    }

    private static async Task<byte[]> ReadLimitedAsync(Stream from, int maximum, CancellationToken token)
    {
        using var data = new MemoryStream();
        var buffer = new byte[32 * 1024];
        while (true)
        {
            var length = await from.ReadAsync(buffer, token).ConfigureAwait(false);
            if (length == 0) return data.ToArray();
            if (data.Length + length > maximum) throw new InvalidDataException("下载内容超过大小限制");
            data.Write(buffer, 0, length);
        }
    }

    private static string? Text(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty(key, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    private static Uri? SteamImage(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps && (uri.Host == "steamstatic.com" || uri.Host.EndsWith(".steamstatic.com", StringComparison.OrdinalIgnoreCase))
        ? uri : null;

    private static async Task<IReadOnlyList<Candidate>> SearchWikidataAsync(string name, CancellationToken token)
    {
        var lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? "zh" : "en";
        var term = Uri.EscapeDataString(name.Length > 120 ? name[..120] : name);
        using var search = await GetJsonAsync($"https://www.wikidata.org/w/api.php?action=wbsearchentities&format=json&language={lang}&uselang={lang}&limit=6&search={term}", token);
        if (!search.RootElement.TryGetProperty("search", out var matches) || matches.ValueKind != JsonValueKind.Array) return [];
        var ids = matches.EnumerateArray().Select(result => Text(result, "id"))
            .OfType<string>().Where(id => id.Length > 1 && id[0] == 'Q' && id[1..].All(char.IsAsciiDigit)).ToArray();
        if (ids.Length == 0) return [];
        var keys = Uri.EscapeDataString(string.Join('|', ids));
        using var data = await GetJsonAsync($"https://www.wikidata.org/w/api.php?action=wbgetentities&format=json&props=labels%7Cdescriptions%7Cclaims&languages=zh%7Cen&ids={keys}", token);
        if (!data.RootElement.TryGetProperty("entities", out var entities) || entities.ValueKind != JsonValueKind.Object) return [];
        var games = new List<Candidate>();
        foreach (var id in ids)
        {
            if (!entities.TryGetProperty(id, out var item)) continue;
            if (!ClaimValues(item, "P31").Any(value => Text(value, "id") == "Q7889")) continue;
            var english = Translation(item, "labels", "en");
            var title = Translation(item, "labels", lang) ?? english;
            if (title is null) continue;
            var desc = Translation(item, "descriptions", lang) ?? Translation(item, "descriptions", "en");
            var date = ClaimValues(item, "P577").Select(value => Text(value, "time")).OfType<string>().FirstOrDefault();
            var year = date is not null && Year().Match(date) is { Success: true } match ? match.Value : null;
            var image = ClaimValues(item, "P18").Where(value => value.ValueKind == JsonValueKind.String).Select(value => value.GetString()).FirstOrDefault();
            games.Add(new("Wikidata", id, title, english, desc, year, ImageFile: image));
        }
        return games;
    }

    private static string? Translation(JsonElement entity, string field, string lang) =>
        entity.TryGetProperty(field, out var translations) && translations.ValueKind == JsonValueKind.Object
        && translations.TryGetProperty(lang, out var translated) ? Text(translated, "value") : null;

    private static IEnumerable<JsonElement> ClaimValues(JsonElement entity, string property)
    {
        if (!entity.TryGetProperty("claims", out var claims) || !claims.TryGetProperty(property, out var entries)
            || entries.ValueKind != JsonValueKind.Array) yield break;
        foreach (var entry in entries.EnumerateArray())
            if (entry.TryGetProperty("mainsnak", out var snak) && snak.TryGetProperty("datavalue", out var data)
                && data.TryGetProperty("value", out var value)) yield return value;
    }

    private static async Task<(string? Cover, string? Attribution)> DownloadCommonsCoverAsync(string file, CancellationToken token)
    {
        var title = Uri.EscapeDataString("File:" + file);
        using var result = await GetJsonAsync($"https://commons.wikimedia.org/w/api.php?action=query&format=json&formatversion=2&prop=imageinfo&iiprop=url&iiurlwidth=480&titles={title}", token);
        if (!result.RootElement.TryGetProperty("query", out var query) || !query.TryGetProperty("pages", out var pages)
            || pages.ValueKind != JsonValueKind.Array || pages.GetArrayLength() != 1
            || !pages[0].TryGetProperty("imageinfo", out var images) || images.ValueKind != JsonValueKind.Array || images.GetArrayLength() == 0)
            return (null, null);
        var image = images[0];
        if (!Uri.TryCreate(Text(image, "thumburl"), UriKind.Absolute, out var source) || source.Scheme != Uri.UriSchemeHttps
            || source.Host != "upload.wikimedia.org") return (null, null);
        var cover = await DownloadImageAsync(source, token);
        return (cover, cover is not null ? Text(image, "descriptionurl") : null);
    }

    private static bool SameTitle(string a, string b) => string.Equals(
        new string(a.Where(char.IsLetterOrDigit).ToArray()), new string(b.Where(char.IsLetterOrDigit).ToArray()), StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"\b(?:19|20)\d{2}\b")]
    private static partial Regex Year();
}
