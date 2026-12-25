using System.Collections.Concurrent;
using GameLocker.Models;
using Windows.Graphics.Imaging;

namespace GameLocker.Services;

internal static partial class GameLibraryScraper
{
    private static readonly ConcurrentDictionary<Guid, byte> SquarePending = new();
    private static readonly SemaphoreSlim SquareWorker = new(1);

    // 单独补齐老游戏的方图，不受普通海报、简介的抓取状态影响。
    private static void EnqueueSquareCovers(GameLibraryEntry[] games, Action notify)
    {
        var pending = games.Where(g => g.CustomSquareCoverPath is null && g.StoreSquareCoverPath is null
            && (!GameLibraryMediaCache.IsCooldownActive(g.Id, s => s.SquareRetryAfterUtc, TimeSpan.Zero)
                || (g.SteamSquareIcon is not null && g.SteamSquareIconPath is null))
            && SquarePending.TryAdd(g.Id, 0)).ToArray();
        if (pending.Length == 0) return;
        _ = Task.Run(async () =>
        {
            await SquareWorker.WaitAsync().ConfigureAwait(false);
            try
            {
                var shortcuts = new Lazy<Dictionary<string, string>>(ReadSteamIconPaths);
                foreach (var game in pending)
                {
                    try
                    {
                        if (game.Platform == "Steam" && game.SteamSquareIconPath is null && game.PlatformId is { } id)
                        {
                            var local = await FindSteamSquareIconAsync(id, shortcuts.Value).ConfigureAwait(false);
                            if (game.SteamSquareIcon != local && GameLibraryStore.Update(game.Id,
                                g => g.PlatformId == id ? g with { SteamSquareIcon = local } : g))
                                notify();
                        }
                    }
                    catch (Exception ex) { DebugLog.Write($"[游戏库] 读取 Steam 图标失败：{ex.GetType().Name}"); }
                }

                foreach (var game in pending)
                {
                    try
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                        var cover = await FindStoreCoverAsync(game, timeout.Token).ConfigureAwait(false);
                        GameLibraryMediaCache.UpdateState(game.Id, state =>
                            state.SquareRetryAfterUtc = cover is null ? DateTimeOffset.UtcNow + PersistentRetryCooldown : null);
                        if (cover is not null && GameLibraryStore.Update(game.Id, current =>
                            current.MatchName == game.MatchName && current.Target == game.Target
                                ? current with { StoreSquareCover = cover } : current))
                            notify();
                    }
                    catch (Exception ex)
                    {
                        DebugLog.Write($"[游戏库] 获取方形封面失败：{ex.GetType().Name}");
                        // 网络异常短暂退避，避免被当成商店没有收录。
                        GameLibraryMediaCache.UpdateState(game.Id, state =>
                            state.SquareRetryAfterUtc = DateTimeOffset.UtcNow.AddMinutes(10));
                    }
                    await Task.Delay(300).ConfigureAwait(false);
                }
            }
            finally
            {
                foreach (var game in pending) SquarePending.TryRemove(game.Id, out _);
                SquareWorker.Release();
            }
        });
    }

    private static async Task<string?> FindSteamSquareIconAsync(string id, Dictionary<string, string> shortcuts)
    {
        if (shortcuts.TryGetValue(id, out var icon)
            && await IconExtractService.GetOrExtractIconPathAsync(icon).ConfigureAwait(false) is { } png)
            return await SaveManualCoverAsync(png).ConfigureAwait(false);

        // 没有创建桌面快捷方式时，Steam 仍可能保存了以哈希命名的方形社区图标。
        if (!uint.TryParse(id, out var appId) || FindSteamClientRoot() is not { } root) return null;
        var folder = Path.Combine(root, "appcache", "librarycache", appId.ToString());
        if (!Directory.Exists(folder)) return null;
        foreach (var path in Directory.EnumerateFiles(folder, "*.jpg"))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (name.Length != 40 || !name.All(char.IsAsciiHexDigit)) continue;
            using var input = File.OpenRead(path);
            if (input.Length <= MaxImageBytes && await IsSquareImageAsync(input).ConfigureAwait(false))
                return await SaveManualCoverAsync(path).ConfigureAwait(false);
        }
        return null;
    }

    private static Dictionary<string, string> ReadSteamIconPaths()
    {
        var result = new Dictionary<string, string>();
        if (FindSteamClientRoot() is not { } root) return result;
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        foreach (var folder in new[] { desktop, Path.Combine(programs, "Steam") })
        {
            if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(folder, "*.url"))
                {
                    try
                    {
                        var info = new FileInfo(file);
                        if (info.Length > 16384 || (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) continue;
                        if (SquareCoverSources.SteamIcon(File.ReadLines(file)) is not { } shortcut) continue;
                        var path = Path.Combine(root, "steam", "games", shortcut.Hash + ".ico");
                        if (File.Exists(path)) result[shortcut.Id] = path;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return result;
    }

    private static async Task<string?> FindStoreCoverAsync(GameLibraryEntry game, CancellationToken token)
    {
        const string catalog = "https://displaycatalog.mp.microsoft.com/v7.0/";
        foreach (var title in new[] { game.MatchName, game.Name }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (title.Length is < 2 or > 160 || title.Contains('\\') || title.Contains('/')) continue;
            var locale = title.Any(c => c is >= '\u4e00' and <= '\u9fff') ? "languages=zh-CN&market=HK" : "languages=en-US&market=US";
            using var search = await GetJsonAsync(catalog + "productFamilies/autosuggest?" + locale
                + "&platformFamily=Windows.Xbox&productFamilyNames=Games&query=" + Uri.EscapeDataString(title), token).ConfigureAwait(false);
            if (SquareCoverSources.FindGame(search.RootElement, title) is not { } match) continue;
            var image = match.BoxArt;
            if (image is null)
            {
                using var details = await GetJsonAsync(catalog + "products?bigIds=" + match.Id + "&" + locale, token).ConfigureAwait(false);
                image = SquareCoverSources.FindBoxArt(details.RootElement, match.Id) ?? match.Logo;
            }
            if (image is null) continue;
            using var response = await Http.GetAsync(image, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var bytes = await ReadLimitedAsync(await response.Content.ReadAsStreamAsync(token), MaxImageBytes, token).ConfigureAwait(false);
            using var stream = new MemoryStream(bytes);
            if (await IsSquareImageAsync(stream).ConfigureAwait(false))
                return await SaveImageAsync(bytes, token).ConfigureAwait(false);
        }
        return null;
    }

    private static async Task<string?> FindStorePortraitCoverAsync(GameLibraryEntry game, CancellationToken token)
    {
        const string catalog = "https://displaycatalog.mp.microsoft.com/v7.0/";
        foreach (var title in new[] { game.MatchName, game.Name }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (title.Length is < 2 or > 160 || title.Contains('\\') || title.Contains('/')) continue;
            var locale = title.Any(c => c is >= '\u4e00' and <= '\u9fff') ? "languages=zh-CN&market=HK" : "languages=en-US&market=US";
            using var search = await GetJsonAsync(catalog + "productFamilies/autosuggest?" + locale
                + "&platformFamily=Windows.Xbox&productFamilyNames=Games&query=" + Uri.EscapeDataString(title), token).ConfigureAwait(false);
            if (SquareCoverSources.FindGame(search.RootElement, title) is not { } match) continue;
            using var details = await GetJsonAsync(catalog + "products?bigIds=" + match.Id + "&" + locale, token).ConfigureAwait(false);
            var posterUri = FindMicrosoftStorePosterUri(details.RootElement);
            if (posterUri is null) continue;
            var saved = await TryDownloadImageAsync(posterUri, token, requirePortrait: true).ConfigureAwait(false);
            if (saved is not null) return saved;
        }
        return null;
    }

    private static Uri? FindMicrosoftStorePosterUri(System.Text.Json.JsonElement root)
    {
        if (!root.TryGetProperty("Products", out var products) || products.ValueKind != System.Text.Json.JsonValueKind.Array)
            return null;
        Uri? best = null;
        var bestScore = 0;
        foreach (var product in products.EnumerateArray())
        {
            if (!product.TryGetProperty("LocalizedProperties", out var props) || props.ValueKind != System.Text.Json.JsonValueKind.Array)
                continue;
            foreach (var lp in props.EnumerateArray())
            {
                if (!lp.TryGetProperty("Images", out var images) || images.ValueKind != System.Text.Json.JsonValueKind.Array)
                    continue;
                foreach (var img in images.EnumerateArray())
                {
                    var purpose = Text(img, "ImagePurpose") ?? "";
                    var w = img.TryGetProperty("Width", out var wp) && wp.TryGetInt32(out var wv) ? wv : 0;
                    var h = img.TryGetProperty("Height", out var hp) && hp.TryGetInt32(out var hv) ? hv : 0;
                    if (w <= 0 || h <= w) continue;
                    var rawUri = Text(img, "Uri");
                    if (string.IsNullOrWhiteSpace(rawUri)) continue;
                    if (rawUri.StartsWith("//", StringComparison.Ordinal)) rawUri = "https:" + rawUri;
                    if (!Uri.TryCreate(rawUri, UriKind.Absolute, out var uri)) continue;
                    var score = (purpose.Equals("Poster", StringComparison.OrdinalIgnoreCase) ? 1000 : 200) + Math.Min(h, 2000);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = uri;
                    }
                }
            }
        }
        return best;
    }

    internal static async Task<bool> IsSquareImageAsync(Stream stream)
    {
        using var input = stream.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(input);
        return decoder.PixelWidth > 0 && decoder.PixelWidth == decoder.PixelHeight;
    }
}
