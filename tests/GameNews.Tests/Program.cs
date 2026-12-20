using System.Text.Json;
using GameLocker.Models;
using GameLocker.Services;

static void Check(bool condition, string description)
{
    if (!condition) throw new Exception(description);
    Console.WriteLine("PASS " + description);
}

var original = new GameNewsItem("Game update", "New features", "Steam 官方",
    DateTimeOffset.FromUnixTimeSeconds(100), new Uri("https://example.org/news"), true,
    "New features and bug fixes.", new Uri("https://example.org/cover.jpg"));
using var data = JsonDocument.Parse("""
    [
      {"announcement_body":{"language":6,"posttime":100,"headline":"版本更新","body":"[p]新增功能[/p][previewyoutube=abc;full][/previewyoutube][p][img src=\"{STEAM_CLAN_IMAGE}/1/test.png\"][/img][/p][p]修复问题[/p]"}},
      {"announcement_body":{"language":0,"posttime":200,"headline":"Other news","body":"Other news"}}
    ]
    """);
var media = original with { IsOfficial = false };
var other = original with { PublishedAt = DateTimeOffset.FromUnixTimeSeconds(200) };
var merged = GameLibraryNewsService.MergeSteamAnnouncements([media, original, other], data.RootElement);
Check(merged[1].Title == "版本更新" && merged[1].Summary.Contains("新增功能"), "use the publisher's Chinese title and summary");
Check(merged[1].FullContent == "新增功能\n\n修复问题", "preserve paragraphs and strip embedded player markup");
Check(merged[1].ImageUri == original.ImageUri && merged[1].Url == original.Url, "keep the existing image and article link");
Check(merged[0] == media && merged[2] == other, "leave unrelated news and English-only announcements intact");
var longBody = string.Join("\n\n", Enumerable.Repeat("原文段落", 20)) + "\n\nSteam: https://example.org/news";
Check(await GameLibraryNewsService.GetLocalizedFullContentAsync(original with { FullContent = longBody }, default)
    == longBody, "long Chinese articles stay intact");

if (args is not ["--live"]) return;
try
{
    foreach (var id in new[] { "4570720", "588650", "892970" })
    {
        var game = new GameLibraryEntry(id);
        var items = await GameLibraryNewsService.FetchAsync(game, default);
        bool Chinese(string value) => value.Any(c => c is >= '\u4E00' and <= '\u9FFF');
        Console.WriteLine($"{id}: {items.Count(i => Chinese(i.Title))}/{items.Count} titles, {items.Count(i => Chinese(i.Summary))} summaries");
        foreach (var item in items) Console.WriteLine(item.Title);
        Check(items.Count > 0 && items.All(i => Chinese(i.Title) && Chinese(i.Summary)), "Chinese cards " + id);
        var body = await GameLibraryNewsService.GetLocalizedFullContentAsync(items[0], default);
        Check(Chinese(body) && !body.Contains("[img ") && !body.Contains("[previewyoutube"), "Chinese detail " + id);
        Check((await GameLibraryNewsService.FetchAsync(game, default)).SequenceEqual(items), "reuse localized cache");
    }

    var epicGame = new GameLibraryEntry("e65d8864e0e84d6eb7fe228b2041c15f:b3abfe047ff34a1eacc9d7a68ee93edb:674b8fb570594e5db2f986a4fddc4de9", "Epic", "1084600", "沙石镇时光", "My Time at Sandrock");
    var epicItems = await GameLibraryNewsService.FetchAsync(epicGame, default);
    bool HasZh(string value) => value.Any(c => c is >= '\u4E00' and <= '\u9FFF');
    Console.WriteLine($"Epic Sandrock: {epicItems.Count} items, images={epicItems.Count(i => i.ImageUri is not null)}");
    foreach (var item in epicItems) Console.WriteLine($"[{item.Source}] {item.Title}");
    Check(epicItems.Count > 0 && epicItems.All(i => HasZh(i.Title) && HasZh(i.Summary)), "Epic game fetches localized official news");
}
finally
{
    if (Directory.Exists(GameLibraryMediaCache.CacheRoot)) Directory.Delete(GameLibraryMediaCache.CacheRoot, true);
}

namespace GameLocker.Models
{
    internal record Metadata(string Name, string OriginalName);
    internal record GameLibraryEntry(
        string PlatformId,
        string Platform = "Steam",
        string? ResolvedSteamAppId = null,
        string? DisplayTitle = null,
        string? OriginalTitle = null)
    {
        public Guid Id { get; } = Guid.NewGuid();
        public string Name => OriginalTitle ?? DisplayTitle ?? "";
        public bool IsPlatformGame => true;
        public Metadata? Metadata => DisplayTitle is not null || OriginalTitle is not null
            ? new Metadata(DisplayTitle ?? OriginalTitle ?? "", OriginalTitle ?? DisplayTitle ?? "")
            : null;
    }
}

namespace GameLocker.Services
{
    internal static class DebugLog { public static void Write(string line) => Console.WriteLine(line); }
    internal static class GameLibraryMediaCache
    {
        public static readonly string CacheRoot = Directory.CreateTempSubdirectory("GameLocker-News-").FullName;
    }
    internal static class GameLibraryImport
    {
        public static string[] CollectSearchCandidates(GameLibraryEntry game) => [];
    }
    internal static class GameLibraryScraper
    {
        public static Task<string?> ResolveSteamAppIdAsync(GameLibraryEntry game, CancellationToken token) =>
            Task.FromResult<string?>(game.ResolvedSteamAppId ?? game.PlatformId);
    }
}
