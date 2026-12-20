using System.Text.Json;
using GameLocker.Models;

namespace GameLocker.Services;

internal static partial class GameLibraryScraper
{
    private sealed record EpicLocalAsset(
        string? Title,
        string? Description,
        string? Developer,
        string? CoverLocalPath,
        Uri? CoverUrl,
        string? HeroLocalPath,
        Uri? HeroUrl,
        string? TrailerUrl);

    internal static (string? Namespace, string? ItemId, string? ArtifactId) ParseEpicPlatformId(string? platformId)
    {
        if (string.IsNullOrWhiteSpace(platformId)) return (null, null, null);
        var trimmed = platformId.Trim();
        var parts = trimmed.Split(':');
        if (parts.Length >= 3)
            return (
                string.IsNullOrWhiteSpace(parts[0]) ? null : parts[0].Trim(),
                string.IsNullOrWhiteSpace(parts[1]) ? null : parts[1].Trim(),
                string.IsNullOrWhiteSpace(parts[2]) ? null : parts[2].Trim());
        return (null, null, trimmed);
    }

    private static string? GetEpicV2Root()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local)) return null;
        var root = Path.Combine(local, "com.epicgames.eglv2");
        return Directory.Exists(root) ? root : null;
    }

    private static EpicLocalAsset? TryReadEpicLocalAsset(GameLibraryEntry entry)
    {
        if (!string.Equals(entry.Platform, "Epic", StringComparison.OrdinalIgnoreCase))
            return null;

        var root = GetEpicV2Root();
        if (root is null) return null;

        var (ns, itemId, artifactId) = ParseEpicPlatformId(entry.PlatformId);
        var imagesDir = Path.Combine(root, "images");
        var cacheRoot = Path.Combine(root, "cache");
        if (!Directory.Exists(cacheRoot)) return null;

        var envDirs = new List<string>();
        var prodDir = Path.Combine(cacheRoot, "prod");
        if (Directory.Exists(prodDir)) envDirs.Add(prodDir);
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(cacheRoot))
            {
                if (!envDirs.Contains(dir, StringComparer.OrdinalIgnoreCase))
                    envDirs.Add(dir);
            }
        }
        catch { }

        string? title = null;
        string? description = null;
        string? developer = null;
        string? coverLocalPath = null;
        Uri? coverUrl = null;
        string? heroLocalPath = null;
        Uri? heroUrl = null;
        string? trailerUrl = null;

        foreach (var envDir in envDirs)
        {
            var catalogPath = Path.Combine(envDir, "catalog-cache.json");
            if (File.Exists(catalogPath))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(catalogPath));
                    if (doc.RootElement.ValueKind == JsonValueKind.Object
                        && doc.RootElement.TryGetProperty("items", out var items)
                        && items.ValueKind == JsonValueKind.Object)
                    {
                        JsonElement? matched = null;
                        if (!string.IsNullOrWhiteSpace(itemId) && items.TryGetProperty(itemId, out var direct))
                            matched = UnwrapCatalogItem(direct);

                        if (matched is null)
                        {
                            foreach (var prop in items.EnumerateObject())
                            {
                                var itemObj = UnwrapCatalogItem(prop.Value);
                                if (itemObj is not { ValueKind: JsonValueKind.Object } obj) continue;

                                var hit = (!string.IsNullOrWhiteSpace(artifactId) && HasReleaseAppId(obj, artifactId))
                                    || (!string.IsNullOrWhiteSpace(ns)
                                        && string.Equals(Text(obj, "namespace"), ns, StringComparison.OrdinalIgnoreCase)
                                        && !IsAddOnCatalogItem(obj));
                                if (hit)
                                {
                                    matched = obj;
                                    break;
                                }
                            }
                        }

                        if (matched is { ValueKind: JsonValueKind.Object } item)
                        {
                            title ??= Text(item, "title");
                            developer ??= Text(item, "developer");
                            var rawDesc = Text(item, "longDescription") ?? Text(item, "description");
                            if (!string.IsNullOrWhiteSpace(rawDesc)
                                && !SameTitle(rawDesc, title ?? entry.Name)
                                && !SameTitle(rawDesc, entry.Name))
                            {
                                description ??= rawDesc.Trim();
                            }

                            if (item.TryGetProperty("keyImages", out var keyImages) && keyImages.ValueKind == JsonValueKind.Array)
                            {
                                ExtractEpicKeyImages(keyImages, imagesDir,
                                    ref heroLocalPath, ref heroUrl,
                                    ref coverLocalPath, ref coverUrl);
                            }
                        }
                    }
                }
                catch { }
            }

            // 读取 product-mapping-cache.json -> product-art-cache.json（含 2560x1440 壁纸、1200x1600 竖版封面、官方预告视频）
            var slug = FindEpicProductSlug(envDir, ns);
            var artPath = Path.Combine(envDir, "product-art-cache.json");
            if (File.Exists(artPath))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(artPath));
                    if (doc.RootElement.ValueKind == JsonValueKind.Object
                        && doc.RootElement.TryGetProperty("entries", out var entries)
                        && entries.ValueKind == JsonValueKind.Object)
                    {
                        JsonElement? artObj = null;
                        if (!string.IsNullOrWhiteSpace(slug))
                        {
                            artObj = FindProductArtBySlug(entries, slug);
                        }
                        if (artObj is null)
                        {
                            // 若映射表未命中，尝试用标题转 slug 匹配
                            var guess = ToSlug(title ?? entry.Name);
                            if (guess.Length >= 2)
                                artObj = FindProductArtBySlug(entries, guess);
                        }

                        if (artObj is { ValueKind: JsonValueKind.Object } art)
                        {
                            if (EpicMediaUri(Text(art, "landscapeUrl")) is { } landscape)
                                heroUrl = landscape;
                            if (EpicMediaUri(Text(art, "portraitUrl")) is { } portrait)
                                coverUrl = portrait;
                            if (NormalizeHttpsUrl(Text(art, "videoUrl")) is { } video)
                                trailerUrl ??= video;
                            if (Text(art, "developer") is { Length: > 0 } artDev)
                                developer ??= artDev;
                        }
                    }
                }
                catch { }
            }
        }

        if (title is null && description is null && developer is null
            && coverLocalPath is null && coverUrl is null
            && heroLocalPath is null && heroUrl is null && trailerUrl is null)
            return null;

        return new EpicLocalAsset(title, description, developer, coverLocalPath, coverUrl, heroLocalPath, heroUrl, trailerUrl);
    }

    private static JsonElement? UnwrapCatalogItem(JsonElement raw)
    {
        if (raw.ValueKind != JsonValueKind.Object) return null;
        if (raw.TryGetProperty("item", out var inner) && inner.ValueKind == JsonValueKind.Object)
            return inner;
        return raw;
    }

    private static bool HasReleaseAppId(JsonElement itemObj, string artifactId)
    {
        if (!itemObj.TryGetProperty("releaseInfo", out var rels) || rels.ValueKind != JsonValueKind.Array)
            return false;
        foreach (var rel in rels.EnumerateArray())
        {
            if (string.Equals(Text(rel, "appId"), artifactId, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsAddOnCatalogItem(JsonElement itemObj) =>
        itemObj.TryGetProperty("mainGameItem", out var mainGame)
        && mainGame.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
        && (mainGame.ValueKind != JsonValueKind.String || !string.IsNullOrWhiteSpace(mainGame.GetString()));

    private static void ExtractEpicKeyImages(
        JsonElement keyImages,
        string imagesDir,
        ref string? heroLocalPath,
        ref Uri? heroUrl,
        ref string? coverLocalPath,
        ref Uri? coverUrl)
    {
        var heroScore = 0;
        var coverScore = 0;

        foreach (var img in keyImages.EnumerateArray())
        {
            if (img.ValueKind != JsonValueKind.Object) continue;
            var type = Text(img, "type") ?? "";
            var url = EpicMediaUri(Text(img, "url"));
            var md5 = Text(img, "md5");
            string? localFile = null;
            if (!string.IsNullOrWhiteSpace(md5) && Directory.Exists(imagesDir))
            {
                foreach (var ext in new[] { ".jpg", ".png" })
                {
                    var candidate = Path.Combine(imagesDir, md5 + ext);
                    if (File.Exists(candidate)) { localFile = candidate; break; }
                }
            }
            if (url is null && localFile is null) continue;

            var w = img.TryGetProperty("width", out var wp) && wp.TryGetInt32(out var wv) ? wv : 0;
            var h = img.TryGetProperty("height", out var hp) && hp.TryGetInt32(out var hv) ? hv : 0;

            var hRank = type switch
            {
                "DieselGameBox" => 100,
                "OfferImageWide" => 95,
                "DieselStoreFrontWide" => 90,
                "Featured" => 80,
                _ => w > h && w >= 1200 ? 60 : 0
            };
            if (hRank > heroScore)
            {
                heroScore = hRank;
                heroLocalPath = localFile ?? heroLocalPath;
                heroUrl = url ?? heroUrl;
            }

            var cRank = type switch
            {
                "DieselGameBoxTall" => 100,
                "OfferImageTall" => 95,
                "DieselStoreFrontTall" => 90,
                "Thumbnail" => 70,
                _ => h > w && h >= 600 ? 60 : 0
            };
            if (cRank > coverScore)
            {
                coverScore = cRank;
                coverLocalPath = localFile ?? coverLocalPath;
                coverUrl = url ?? coverUrl;
            }
        }
    }

    private static string? FindEpicProductSlug(string envDir, string? ns)
    {
        if (string.IsNullOrWhiteSpace(ns)) return null;
        var mapPath = Path.Combine(envDir, "product-mapping-cache.json");
        if (!File.Exists(mapPath)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(mapPath));
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("mapping", out var mapping)
                && mapping.ValueKind == JsonValueKind.Object
                && mapping.TryGetProperty(ns, out var val)
                && val.ValueKind == JsonValueKind.String)
            {
                return val.GetString();
            }
        }
        catch { }
        return null;
    }

    private static JsonElement? FindProductArtBySlug(JsonElement entries, string slug)
    {
        foreach (var prefix in new[] { "zh-CN:", "en-US:" })
        {
            if (entries.TryGetProperty(prefix + slug, out var exact)
                && exact.ValueKind == JsonValueKind.Object
                && exact.TryGetProperty("art", out var art)
                && art.ValueKind == JsonValueKind.Object)
                return art.Clone();
        }
        var suffix = ":" + slug;
        foreach (var prop in entries.EnumerateObject())
        {
            if (prop.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                && prop.Value.ValueKind == JsonValueKind.Object
                && prop.Value.TryGetProperty("art", out var art)
                && art.ValueKind == JsonValueKind.Object)
                return art.Clone();
        }
        return null;
    }

    private static string ToSlug(string raw)
    {
        var chars = new List<char>(raw.Length);
        var lastDash = false;
        foreach (var ch in raw.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                chars.Add(ch);
                lastDash = false;
            }
            else if (!lastDash && chars.Count > 0)
            {
                chars.Add('-');
                lastDash = true;
            }
        }
        while (chars.Count > 0 && chars[^1] == '-') chars.RemoveAt(chars.Count - 1);
        return new string(chars.ToArray());
    }

    private static Uri? EpicMediaUri(string? raw) =>
        Uri.TryCreate(raw, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && (uri.Host.EndsWith(".epicgames.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".unrealengine.com", StringComparison.OrdinalIgnoreCase))
            ? uri : null;

    private static Candidate? TryBuildEpicLocalCandidate(GameLibraryEntry entry)
    {
        var asset = TryReadEpicLocalAsset(entry);
        if (asset is null) return null;
        if (asset.CoverLocalPath is null && asset.CoverUrl is null
            && asset.HeroLocalPath is null && asset.HeroUrl is null
            && string.IsNullOrWhiteSpace(asset.Description))
            return null;
        return new Candidate(
            "Epic",
            entry.PlatformId ?? entry.Name,
            asset.Title ?? entry.Name,
            OriginalName: asset.Title,
            Description: asset.Description,
            Image: asset.CoverUrl,
            HeroImage: asset.HeroUrl,
            Developer: asset.Developer);
    }

    private static async Task<string?> TryImportLocalImageFileAsync(string? path, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > MaxImageBytes) return null;
            var bytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
            return await SaveImageAsync(bytes, token).ConfigureAwait(false);
        }
        catch { return null; }
    }

    private static async Task<string?> TryDownloadEpicHeroAsync(GameLibraryEntry entry, CancellationToken token)
    {
        var asset = TryReadEpicLocalAsset(entry);
        if (asset is null) return null;
        var local = await TryImportLocalImageFileAsync(asset.HeroLocalPath, token).ConfigureAwait(false);
        if (local is not null) return local;
        if (asset.HeroUrl is not null)
            return await TryDownloadImageAsync(asset.HeroUrl, token).ConfigureAwait(false);
        return null;
    }

    private static async Task<string?> TryDownloadEpicCoverAsync(GameLibraryEntry entry, CancellationToken token)
    {
        var asset = TryReadEpicLocalAsset(entry);
        if (asset is null) return null;
        var local = await TryImportLocalImageFileAsync(asset.CoverLocalPath, token).ConfigureAwait(false);
        if (local is not null) return local;
        if (asset.CoverUrl is not null)
            return await TryDownloadImageAsync(asset.CoverUrl, token).ConfigureAwait(false);
        return null;
    }

    private static TrailerInfo? TryGetEpicLocalTrailer(GameLibraryEntry entry)
    {
        var asset = TryReadEpicLocalAsset(entry);
        return asset?.TrailerUrl is { Length: > 0 } url && IsValidVideoUrl(url)
            ? new TrailerInfo(url)
            : null;
    }
}
