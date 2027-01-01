using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace GameLocker.Services;

/// <summary>
/// 游戏库媒体与刮削状态缓存：
/// 1. 封面 BitmapImage / Hero LoadedImageSurface 内存复用（避免切换游戏或刷新网格时重复解码闪烁）；
/// 2. 持久化刮削状态（scrape-state.json），记录已查询过但无结果/暂缺的条目，避免每次重启反复向网络请求。
/// </summary>
internal static class GameLibraryMediaCache
{
    private const int MaxBitmapEntries = 160;
    private const int MaxHeroSurfaceEntries = 16;

    internal sealed class ScrapeStateEntry
    {
        public DateTimeOffset? MetadataTriedUtc { get; set; }
        public DateTimeOffset? SquareRetryAfterUtc { get; set; }
        public DateTimeOffset? PortraitRetryAfterUtc { get; set; }
        public DateTimeOffset? HeroTriedUtc { get; set; }
        public DateTimeOffset? DetailsTriedUtc { get; set; }
        public DateTimeOffset? TrailerTriedUtc { get; set; }
        public bool NoTrailer { get; set; }
    }

    internal static string CacheRoot => Path.Combine(GameLibraryStore.DirectoryPath, "game-library-cache");
    private static string ScrapeStatePath => Path.Combine(CacheRoot, "scrape-state.json");

    private static readonly object BitmapLock = new();
    private static readonly Dictionary<string, (BitmapImage Image, long Ticks)> BitmapCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (BitmapImage Image, string CacheKey, long VerifiedTicks)> FastPathBitmapCache = new(StringComparer.OrdinalIgnoreCase);
    private const long FastPathVerifyTtlMs = 30_000;

    private static readonly object HeroLock = new();
    private static readonly Dictionary<string, (LoadedImageSurface Surface, long Ticks)> HeroSurfaceCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (LoadedImageSurface Surface, long VerifiedTicks)> FastPathHeroSurfaceCache = new(StringComparer.OrdinalIgnoreCase);
    private const long HeroFastPathVerifyTtlMs = 15_000;

    private static readonly object StateLock = new();
    private static Dictionary<string, ScrapeStateEntry>? _scrapeStates;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    // ---- 封面 BitmapImage 内存缓存（UI 线程调用） ----

    internal static BitmapImage? GetOrCreateBitmap(string? filePath, int decodePixelWidth = 0)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return null;
        var fastKey = $"{filePath}|{decodePixelWidth}";
        var now = Environment.TickCount64;
        lock (BitmapLock)
        {
            if (FastPathBitmapCache.TryGetValue(fastKey, out var fastHit)
                && now - fastHit.VerifiedTicks < FastPathVerifyTtlMs)
            {
                if (BitmapCache.ContainsKey(fastHit.CacheKey))
                    BitmapCache[fastHit.CacheKey] = (fastHit.Image, now);
                return fastHit.Image;
            }
        }
        if (!File.Exists(filePath)) return null;
        try
        {
            var stamp = File.GetLastWriteTimeUtc(filePath).Ticks;
            var key = $"{filePath}|{decodePixelWidth}|{stamp}";
            lock (BitmapLock)
            {
                if (BitmapCache.TryGetValue(key, out var hit))
                {
                    BitmapCache[key] = (hit.Image, now);
                    FastPathBitmapCache[fastKey] = (hit.Image, key, now);
                    return hit.Image;
                }
            }

            var bmp = new BitmapImage(new Uri(filePath));
            if (decodePixelWidth > 0) bmp.DecodePixelWidth = decodePixelWidth;

            lock (BitmapLock)
            {
                if (BitmapCache.Count >= MaxBitmapEntries)
                {
                    var oldestKey = BitmapCache.OrderBy(kv => kv.Value.Ticks).First().Key;
                    BitmapCache.Remove(oldestKey);
                    foreach (var fastEntry in FastPathBitmapCache.Where(kv => string.Equals(kv.Value.CacheKey, oldestKey, StringComparison.OrdinalIgnoreCase)).ToArray())
                        FastPathBitmapCache.Remove(fastEntry.Key);
                }
                BitmapCache[key] = (bmp, now);
                if (FastPathBitmapCache.Count >= MaxBitmapEntries * 2)
                    FastPathBitmapCache.Clear();
                FastPathBitmapCache[fastKey] = (bmp, key, now);
            }
            return bmp;
        }
        catch { return null; }
    }

    // ---- Hero 宽屏背景 LoadedImageSurface 内存缓存（UI 线程调用） ----

    internal static LoadedImageSurface? GetOrCreateHeroSurface(string? heroPath)
    {
        if (string.IsNullOrWhiteSpace(heroPath)) return null;
        var now = Environment.TickCount64;
        lock (HeroLock)
        {
            if (FastPathHeroSurfaceCache.TryGetValue(heroPath, out var fastHit)
                && now - fastHit.VerifiedTicks < HeroFastPathVerifyTtlMs)
            {
                return fastHit.Surface;
            }
        }
        if (!File.Exists(heroPath)) return null;
        try
        {
            var stamp = File.GetLastWriteTimeUtc(heroPath).Ticks;
            var key = $"{heroPath}|{stamp}";
            lock (HeroLock)
            {
                if (HeroSurfaceCache.TryGetValue(key, out var hit))
                {
                    HeroSurfaceCache[key] = (hit.Surface, now);
                    FastPathHeroSurfaceCache[heroPath] = (hit.Surface, now);
                    return hit.Surface;
                }
            }

            var surface = LoadedImageSurface.StartLoadFromUri(new Uri(heroPath));
            lock (HeroLock)
            {
                if (HeroSurfaceCache.Count >= MaxHeroSurfaceEntries)
                {
                    var oldest = HeroSurfaceCache.OrderBy(kv => kv.Value.Ticks).First();
                    HeroSurfaceCache.Remove(oldest.Key);
                    foreach (var fastEntry in FastPathHeroSurfaceCache.Where(kv => ReferenceEquals(kv.Value.Surface, oldest.Value.Surface)).ToArray())
                        FastPathHeroSurfaceCache.Remove(fastEntry.Key);
                    try { oldest.Value.Surface.Dispose(); } catch { }
                }
                HeroSurfaceCache[key] = (surface, now);
                FastPathHeroSurfaceCache[heroPath] = (surface, now);
            }
            return surface;
        }
        catch { return null; }
    }

    // ---- 刮削防重持久化状态 ----

    internal static bool IsCooldownActive(Guid gameId, Func<ScrapeStateEntry, DateTimeOffset?> selector, TimeSpan ttl)
    {
        lock (StateLock)
        {
            var map = EnsureStatesLoadedLocked();
            if (!map.TryGetValue(gameId.ToString("N"), out var entry)) return false;
            var ts = selector(entry);
            return ts.HasValue && DateTimeOffset.UtcNow - ts.Value < ttl;
        }
    }

    internal static bool IsKnownNoTrailer(Guid gameId, TimeSpan ttl)
    {
        lock (StateLock)
        {
            var map = EnsureStatesLoadedLocked();
            if (!map.TryGetValue(gameId.ToString("N"), out var entry)) return false;
            return entry.NoTrailer && entry.TrailerTriedUtc.HasValue && DateTimeOffset.UtcNow - entry.TrailerTriedUtc.Value < ttl;
        }
    }

    internal static void UpdateState(Guid gameId, Action<ScrapeStateEntry> edit)
    {
        lock (StateLock)
        {
            var map = EnsureStatesLoadedLocked();
            var key = gameId.ToString("N");
            if (!map.TryGetValue(key, out var entry))
            {
                entry = new ScrapeStateEntry();
                map[key] = entry;
            }
            edit(entry);
            SaveStatesLocked(map);
        }
    }

    internal static void ClearState(Guid gameId)
    {
        lock (StateLock)
        {
            var map = EnsureStatesLoadedLocked();
            if (map.Remove(gameId.ToString("N")))
                SaveStatesLocked(map);
        }
    }

    private static Dictionary<string, ScrapeStateEntry> EnsureStatesLoadedLocked()
    {
        if (_scrapeStates is not null) return _scrapeStates;
        try
        {
            if (File.Exists(ScrapeStatePath))
            {
                _scrapeStates = JsonSerializer.Deserialize<Dictionary<string, ScrapeStateEntry>>(File.ReadAllText(ScrapeStatePath))
                                ?? new(StringComparer.OrdinalIgnoreCase);
                return _scrapeStates;
            }
        }
        catch { }
        _scrapeStates = new(StringComparer.OrdinalIgnoreCase);
        return _scrapeStates;
    }

    private static void SaveStatesLocked(Dictionary<string, ScrapeStateEntry> map)
    {
        try
        {
            Directory.CreateDirectory(CacheRoot);
            var tmp = ScrapeStatePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(map, JsonOptions));
            File.Move(tmp, ScrapeStatePath, overwrite: true);
        }
        catch { }
    }
}
