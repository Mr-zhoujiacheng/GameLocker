using System.Text.Json;
using System.Text.Json.Serialization;
using GameLocker.Models;

namespace GameLocker.Services;

internal static class GameLibraryStore
{
    private static readonly object Gate = new();
    internal static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GameLocker");
    private static readonly string FilePath = Path.Combine(DirectoryPath, "game-library.json");
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        IgnoreReadOnlyProperties = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    private sealed record Library(int Version, List<GameLibraryEntry> Games);
    private static List<GameLibraryEntry>? _cachedGames;
    private static DateTime _cachedWriteUtc;
    private static long _cachedLength = -1;

    /// <summary>游戏库落盘变更后触发（含后台刮削补齐简介/封面/壁纸），供大屏主页与游戏库页面实时同步。</summary>
    internal static event Action? Changed;

    internal static List<GameLibraryEntry> Load()
    {
        lock (Gate)
        {
            if (_cachedGames is not null && TryGetFileStamp(out var writeUtc, out var length)
                && writeUtc == _cachedWriteUtc && length == _cachedLength)
                return new List<GameLibraryEntry>(_cachedGames);
            var loaded = Read(ConfigurationFile.Read(FilePath));
            if (TryGetFileStamp(out writeUtc, out length))
            {
                _cachedGames = new List<GameLibraryEntry>(loaded);
                _cachedWriteUtc = writeUtc;
                _cachedLength = length;
            }
            else
            {
                _cachedGames = null;
                _cachedLength = -1;
            }
            return loaded;
        }
    }

    private static bool TryGetFileStamp(out DateTime writeUtc, out long length)
    {
        try
        {
            var info = new FileInfo(FilePath);
            if (info.Exists)
            {
                writeUtc = info.LastWriteTimeUtc;
                length = info.Length;
                return true;
            }
        }
        catch { }
        writeUtc = default;
        length = -1;
        return false;
    }

    private static List<GameLibraryEntry> Read(string? json)
    {
        if (json is null) return [];
        var library = JsonSerializer.Deserialize<Library>(json, Options);
        if (library is not { Version: 1, Games: not null }
            || library.Games.Any(game => game is null || game.Id == Guid.Empty || game.Profile?.Mappings is null
                || game.Profile.Mappings.Any(mapping => mapping is null)
                || string.IsNullOrWhiteSpace(game.Name) || string.IsNullOrWhiteSpace(game.Target))
            || library.Games.Select(game => game.Id).Distinct().Count() != library.Games.Count)
            throw new InvalidDataException("仓库配置格式无效");
        // 兼容旧版只记录了程序路径的快捷方式，以及用户在原位置重新指向新目录的快捷方式。
        for (var i = 0; i < library.Games.Count; i++)
        {
            var game = library.Games[i];
            if (!game.IsLocalShortcut || (game.ShortcutOptions is not null && File.Exists(game.Executable))
                || !File.Exists(game.Target) || DropImportService.ReadGameShortcut(game.Target) is not { } link) continue;
            library.Games[i] = game with { Executable = link.Exe, ShortcutOptions = new(link.Arguments, link.Directory) };
        }
        return library.Games;
    }

    internal static IReadOnlyList<GameLibraryEntry> Import(IEnumerable<GameLibraryEntry> candidates)
    {
        return Change(games =>
        {
            var imported = new List<GameLibraryEntry>();
            foreach (var candidate in candidates)
            {
                var index = games.FindIndex(game => SameEntry(game, candidate));
                if (index < 0)
                {
                    games.Add(candidate);
                    imported.Add(candidate);
                    continue;
                }

                var existing = games[index];
                if (existing.IsLocalShortcut && candidate.IsLocalShortcut)
                    games[index] = existing.WithLaunchEntry(candidate);
                else if (candidate.PlatformId is not null && existing.PlatformId is not null)
                    games[index] = existing with { Target = candidate.Target, Executable = candidate.Executable ?? existing.Executable,
                        InstallDirectory = candidate.InstallDirectory ?? existing.InstallDirectory };
                else if (candidate.PlatformId is not null && existing.PlatformId is null)
                    games[index] = existing with { Platform = candidate.Platform, PlatformId = candidate.PlatformId,
                        Executable = candidate.Executable ?? existing.Executable, InstallDirectory = candidate.InstallDirectory };
            }
            return imported;
        });
    }

    internal static bool Update(Guid id, Func<GameLibraryEntry, GameLibraryEntry> edit) => Change(games =>
    {
        var index = games.FindIndex(game => game.Id == id);
        if (index < 0) return false;
        var updated = edit(games[index]);
        if (games.Any(game => game.Id != id && SameEntry(game, updated)))
            throw new InvalidOperationException("这个启动入口已在仓库中");
        games[index] = updated;
        return true;
    });

    internal static bool Remove(Guid id) => Change(games => games.RemoveAll(game => game.Id == id) > 0);

    private static T Change<T>(Func<List<GameLibraryEntry>, T> change)
    {
        T result;
        var written = false;
        lock (Gate)
        {
            var original = ConfigurationFile.Read(FilePath);
            var games = Read(original);
            result = change(games);
            var updated = JsonSerializer.Serialize(new Library(1, games), Options);
            if (original != updated)
            {
                ConfigurationFile.Write(FilePath, updated, original);
                written = true;
            }
            if (TryGetFileStamp(out var writeUtc, out var length))
            {
                _cachedGames = new List<GameLibraryEntry>(games);
                _cachedWriteUtc = writeUtc;
                _cachedLength = length;
            }
            else
            {
                _cachedGames = null;
                _cachedLength = -1;
            }
        }
        if (written)
        {
            try { Changed?.Invoke(); }
            catch { }
        }
        return result;
    }

    internal static bool SameEntry(GameLibraryEntry a, GameLibraryEntry b) =>
        (a.PlatformId is not null && b.PlatformId is not null
            && EqualPath(a.Platform, b.Platform) && EqualPath(a.PlatformId, b.PlatformId))
        || (EqualPath(a.Target, b.Target) && string.Equals(a.Arguments ?? "", b.Arguments ?? "", StringComparison.Ordinal)
            && EqualPath(a.WorkingDirectory ?? "", b.WorkingDirectory ?? ""));

    private static bool EqualPath(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
