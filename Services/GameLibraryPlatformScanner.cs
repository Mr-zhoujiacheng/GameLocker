using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using GameLocker.Models;
using Microsoft.Win32;

namespace GameLocker.Services;

internal static partial class GameLibraryPlatformScanner
{
    internal static readonly string[] Platforms =
        ["Steam", "Epic", "Xbox / Microsoft Store", "GOG", "Ubisoft Connect", "EA app", "Battle.net", "WeGame"];

    // 常见非游戏工具的 Steam AppID（运行库、VR 工具、壁纸引擎、小黄鸭/缩放、录屏、音频、准星、手柄映射等）。
    private static readonly HashSet<string> ExcludedSteamAppIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "228980",  // Steamworks Common Redistributables
        "250820",  // SteamVR
        "365670",  // Blender
        "382110",  // Virtual Desktop Classic
        "400040",  // ShareX
        "404790",  // Godot Engine
        "431730",  // Aseprite
        "431960",  // Wallpaper Engine
        "629520",  // Soundpad
        "908520",  // fpsVR
        "966610",  // FPS Monitor
        "993090",  // Lossless Scaling（小黄鸭）
        "1009850", // OVR Advanced Settings
        "1068820", // OVR Toolkit
        "1366800", // Crosshair X
        "1494460", // Desktop+
        "1812620", // DSX
        "1905180", // OBS Studio
        "2250040", // Crosshair V2
    };

    // 常见非游戏工具名称关键字（跨平台与手动导入通用，避免误伤正常游戏）。
    private static readonly string[] ExcludedToolNameTokens =
    [
        "wallpaper engine", "lively wallpaper", "desktophut", "壁纸引擎", "动态壁纸", "小红车",
        "lossless scaling", "小黄鸭", "optiscaler",
        "steamworks common redistributables", "steam linux runtime",
        "fps monitor", "rivatuner", "msi afterburner", "hwinfo",
        "crosshair x", "crosshair v2", "borderless gaming",
        "soundpad", "voicemeeter", "obs studio", "sharex",
        "dualsensex", "ds4windows", "rewasd", "hidhide", "joytokey", "xpadder", "antimicro",
        "rainmeter", "translucenttb", "3dmark", "cinebench", "furmark",
        "unigine heaven", "unigine superposition", "unigine valley",
        "aseprite", "blender", "steamvr"
    ];

    private static readonly HashSet<string> ExcludedToolExeStems = new(StringComparer.OrdinalIgnoreCase)
    {
        "wallpaper32", "wallpaper64", "wallpaper_engine", "lively",
        "losslessscaling", "borderlessgaming", "fpsmonitor",
        "rtss", "msiafterburner", "hwinfo", "hwinfo64",
        "soundpad", "obs64", "obs32", "sharex",
        "dsx", "dualsensex", "ds4windows", "rewasd", "joytokey", "xpadder",
        "rainmeter", "translucenttb", "aseprite", "blender",
        "3dmark", "cinebench", "furmark"
    };

    private static readonly HashSet<string> ExcludedToolExactNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "DSX", "RTSS", "Magpie", "Special K", "HWiNFO", "HWiNFO64", "Playnite"
    };

    internal static bool IsNonGameTool(
        string? platform,
        string? platformId,
        string? name,
        string? installDir = null,
        string? exePath = null)
    {
        if (string.Equals(platform, "Steam", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(platformId)
            && ExcludedSteamAppIds.Contains(platformId.Trim()))
            return true;

        var trimmedName = name?.Trim();
        if (!string.IsNullOrEmpty(trimmedName))
        {
            if (ExcludedToolExactNames.Contains(trimmedName)) return true;
            if (trimmedName.StartsWith("Proton ", StringComparison.OrdinalIgnoreCase)
                || trimmedName.Equals("Proton", StringComparison.OrdinalIgnoreCase))
                return true;
            foreach (var token in ExcludedToolNameTokens)
            {
                if (trimmedName.Contains(token, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(installDir))
        {
            var folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(installDir.Trim()));
            if (!string.IsNullOrEmpty(folder))
            {
                foreach (var token in ExcludedToolNameTokens)
                {
                    if (folder.Contains(token, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                if (folder.Equals("wallpaper_engine", StringComparison.OrdinalIgnoreCase)
                    || folder.Equals("Lossless Scaling", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(exePath))
        {
            var stem = Path.GetFileNameWithoutExtension(exePath).Trim();
            if (stem.Length > 0 && ExcludedToolExeStems.Contains(stem))
                return true;
        }

        return false;
    }

    internal static bool IsNonGameTool(GameLibraryEntry entry) =>
        IsNonGameTool(entry.Platform, entry.PlatformId, entry.DisplayName, entry.InstallDirectory, entry.GameExecutable ?? entry.Executable)
        || (!string.Equals(entry.Name, entry.DisplayName, StringComparison.OrdinalIgnoreCase)
            && IsNonGameTool(entry.Platform, entry.PlatformId, entry.Name, entry.InstallDirectory, entry.GameExecutable ?? entry.Executable));

    internal sealed record ScanResult(string Platform, List<GameLibraryEntry> Games, string? Error = null);

    internal static async Task<IReadOnlyList<ScanResult>> ScanAsync(IEnumerable<string> platforms, CancellationToken token)
    {
        var selected = Platforms.Where(platforms.Contains).ToArray();
        var tasks = selected.Select(platform => Task.Run(() => Scan(platform, token), token));
        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private static ScanResult Scan(string platform, CancellationToken token)
    {
        var entries = new List<GameLibraryEntry>();
        try
        {
            var candidates = platform switch
            {
                "Steam" => Steam(token),
                "Epic" => Epic(token),
                "Xbox / Microsoft Store" => Xbox(token),
                "GOG" => Gog(),
                "Ubisoft Connect" => Ubisoft(),
                _ => PlatformShortcuts(platform, token).Concat(RegisteredGames(platform, token))
            };
            foreach (var game in candidates)
            {
                token.ThrowIfCancellationRequested();
                if (IsNonGameTool(game))
                {
                    DebugLog.Write($"[游戏库] 跳过非游戏工具：{game.DisplayName}（{platform}）");
                    continue;
                }
                entries.Add(game);
            }
            return new(platform, entries.DistinctBy(game => game.PlatformId ?? game.Executable ?? game.Target, StringComparer.OrdinalIgnoreCase).ToList());
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            DebugLog.Write($"[游戏库] {platform} 扫描失败：{error.GetType().Name} {error.Message}");
            return new(platform, entries, "部分安装记录读取失败");
        }
    }

    private static IEnumerable<GameLibraryEntry> Steam(CancellationToken token)
    {
        var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
            ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
        if (!Directory.Exists(steam)) yield break;
        var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steam };
        var libraryFile = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(libraryFile))
        {
            foreach (var (key, value) in ReadVdf(libraryFile))
            {
                if (key != "path" && !int.TryParse(key, out _)) continue;
                if (Path.IsPathFullyQualified(value) && Directory.Exists(value)) libraries.Add(value);
            }
        }
        foreach (var library in libraries)
        {
            var steamApps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(steamApps)) continue;
            foreach (var file in Directory.EnumerateFiles(steamApps, "appmanifest_*.acf"))
            {
                token.ThrowIfCancellationRequested();
                var fields = ReadVdf(file).ToLookup(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
                var id = fields["appid"].FirstOrDefault();
                var name = fields["name"].FirstOrDefault();
                var folder = fields["installdir"].FirstOrDefault();
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(folder) || folder is "." or ".."
                    || Path.GetFileName(folder) != folder
                    || !Directory.Exists(Path.Combine(steamApps, "common", folder))) continue;
                if (IsNonGameTool("Steam", id, name, folder)
                    || (uint.TryParse(fields["StateFlags"].FirstOrDefault(), out var flags) && (flags & 4) == 0)) continue;
                if (GameLibraryImport.FromPlatformUrl(name, $"steam://rungameid/{id}") is { } entry)
                    yield return entry with { InstallDirectory = Path.GetFullPath(Path.Combine(steamApps, "common", folder)) };
            }
        }
    }

    private static IEnumerable<(string Key, string Value)> ReadVdf(string path)
    {
        foreach (var line in File.ReadLines(path))
        {
            var match = VdfEntry().Match(line);
            if (match.Success) yield return (match.Groups[1].Value, match.Groups[2].Value.Replace("\\\\", "\\").Replace("\\\"", "\""));
        }
    }

    [GeneratedRegex("^\\s*\"((?:[^\"\\\\]|\\\\.)*)\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"")]
    private static partial Regex VdfEntry();

    private static IEnumerable<GameLibraryEntry> Epic(CancellationToken token)
    {
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(common, "Epic", "EpicGamesLauncher", "Data"),
            Path.Combine(local, "com.epicgames.eglv2")
        };
        foreach (var key in new[] { @"HKEY_CURRENT_USER\SOFTWARE\Epic Games\EpicGamesLauncher",
                     @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Epic Games\EpicGamesLauncher",
                     @"HKEY_LOCAL_MACHINE\SOFTWARE\Epic Games\EpicGamesLauncher" })
        {
            if (Registry.GetValue(key, "AppDataPath", null) is string path && Path.IsPathFullyQualified(path))
                roots.Add(path);
        }
        foreach (var root in roots)
        {
            var manifests = Path.Combine(root, "Manifests");
            if (Directory.Exists(manifests))
            {
                foreach (var manifest in Directory.EnumerateFiles(manifests, "*.item"))
                {
                    token.ThrowIfCancellationRequested();
                    if (ReadEpic(manifest) is { } entry) yield return entry;
                }
            }

            // 新版 Epic Games Launcher v2（com.epicgames.eglv2）改用追加日志 installations.jsonl 记录已安装游戏。
            var v2Journal = Path.Combine(root, "installations.jsonl");
            if (File.Exists(v2Journal))
            {
                foreach (var entry in ReadEpicV2Installations(root, token))
                    yield return entry;
            }
        }
    }

    private sealed record EpicV2InstallRecord(
        string InstallationId,
        bool Complete,
        bool Removed,
        string? Dir,
        string? Namespace,
        string? ItemId,
        string? ArtifactId,
        string? LaunchExecutable,
        string? DisplayName);

    private sealed class EpicV2Metadata
    {
        public string? Title;
        public bool IsAddOn;
        public bool IsEngineOrTool;
    }

    internal static IReadOnlyList<GameLibraryEntry> ReadEpicV2Installations(string root, CancellationToken token = default)
    {
        var journal = Path.Combine(root, "installations.jsonl");
        if (!File.Exists(journal)) return [];

        var latestById = new Dictionary<string, EpicV2InstallRecord>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var rawLine in File.ReadLines(journal))
            {
                token.ThrowIfCancellationRequested();
                var line = rawLine.Trim();
                if (line.Length == 0 || line[0] != '{') continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var data = doc.RootElement;
                    if (data.ValueKind != JsonValueKind.Object) continue;
                    var installId = Text(data, "installationId");
                    if (string.IsNullOrWhiteSpace(installId)) continue;

                    var complete = Bool(data, "complete");
                    var removed = Bool(data, "removed") || Bool(data, "deleted")
                        || Bool(data, "uninstalled") || Bool(data, "tombstone")
                        || (Text(data, "action") is { } action && action is "remove" or "uninstall" or "delete");
                    latestById[installId] = new EpicV2InstallRecord(
                        installId,
                        complete,
                        removed,
                        Text(data, "dir"),
                        Text(data, "namespace"),
                        Text(data, "itemId"),
                        Text(data, "artifactId") ?? Text(data, "appName"),
                        Text(data, "launchExecutable"),
                        Text(data, "displayName") ?? Text(data, "title"));
                }
                catch (JsonException) { }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            DebugLog.Write($"[游戏库] Epic v2 安装日志读取失败：{error.Message}");
            return [];
        }

        if (latestById.Count == 0) return [];

        var valid = new List<(EpicV2InstallRecord Record, string FullDir, string ExePath)>();
        foreach (var rec in latestById.Values)
        {
            token.ThrowIfCancellationRequested();
            if (!rec.Complete || rec.Removed) continue;
            if (string.IsNullOrWhiteSpace(rec.ArtifactId) || string.IsNullOrWhiteSpace(rec.Dir)
                || !Path.IsPathFullyQualified(rec.Dir) || !Directory.Exists(rec.Dir)
                || string.IsNullOrWhiteSpace(rec.LaunchExecutable))
                continue;
            if (string.Equals(rec.Namespace, "ue", StringComparison.OrdinalIgnoreCase)
                || rec.ArtifactId.StartsWith("UE_", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                var fullDir = Path.GetFullPath(rec.Dir);
                var exe = Path.GetFullPath(rec.LaunchExecutable.Trim().Trim('"'), fullDir);
                if (!File.Exists(exe)) continue;
                valid.Add((rec, fullDir, exe));
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { }
        }

        if (valid.Count == 0) return [];

        var metadata = LoadEpicV2Metadata(root, token);
        var results = new List<GameLibraryEntry>(valid.Count);
        foreach (var (rec, fullDir, exe) in valid)
        {
            token.ThrowIfCancellationRequested();
            EpicV2Metadata? meta = null;
            if (!string.IsNullOrWhiteSpace(rec.ItemId))
                metadata.TryGetValue(rec.ItemId, out meta);
            if (meta is null && !string.IsNullOrWhiteSpace(rec.ArtifactId))
                metadata.TryGetValue(rec.ArtifactId, out meta);

            if (meta is { IsAddOn: true } or { IsEngineOrTool: true }) continue;

            var name = !string.IsNullOrWhiteSpace(rec.DisplayName) ? rec.DisplayName
                : !string.IsNullOrWhiteSpace(meta?.Title) ? meta!.Title!
                : Path.GetFileName(Path.TrimEndingDirectorySeparator(fullDir));
            if (string.IsNullOrWhiteSpace(name)) continue;

            var id = Uri.EscapeDataString(string.IsNullOrWhiteSpace(rec.Namespace) || string.IsNullOrWhiteSpace(rec.ItemId)
                ? rec.ArtifactId!
                : $"{rec.Namespace}:{rec.ItemId}:{rec.ArtifactId}");
            var entry = GameLibraryImport.FromPlatformUrl(name, $"com.epicgames.launcher://apps/{id}?action=launch&silent=true");
            if (entry is null) continue;
            var realExe = GameLibraryImport.IsLauncherExecutable(exe) ? GameLibraryImport.TryFindRealGameExecutable(exe)?.Executable : null;
            results.Add(entry with { Executable = exe, GameExecutable = realExe, InstallDirectory = fullDir });
        }

        return results;
    }

    private static Dictionary<string, EpicV2Metadata> LoadEpicV2Metadata(string root, CancellationToken token)
    {
        var map = new Dictionary<string, EpicV2Metadata>(StringComparer.OrdinalIgnoreCase);
        var cacheRoot = Path.Combine(root, "cache");
        if (!Directory.Exists(cacheRoot)) return map;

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

        foreach (var envDir in envDirs)
        {
            token.ThrowIfCancellationRequested();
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
                        foreach (var prop in items.EnumerateObject())
                        {
                            token.ThrowIfCancellationRequested();
                            var itemObj = prop.Value.ValueKind == JsonValueKind.Object
                                && prop.Value.TryGetProperty("item", out var inner)
                                && inner.ValueKind == JsonValueKind.Object
                                ? inner : prop.Value;
                            if (itemObj.ValueKind != JsonValueKind.Object) continue;

                            var meta = new EpicV2Metadata
                            {
                                Title = Text(itemObj, "title"),
                                IsAddOn = itemObj.TryGetProperty("mainGameItem", out var mainGame)
                                    && mainGame.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
                                    && (mainGame.ValueKind != JsonValueKind.String || !string.IsNullOrWhiteSpace(mainGame.GetString()))
                            };
                            if (string.Equals(Text(itemObj, "namespace"), "ue", StringComparison.OrdinalIgnoreCase))
                                meta.IsEngineOrTool = true;
                            if (itemObj.TryGetProperty("categories", out var cats) && cats.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var cat in cats.EnumerateArray())
                                {
                                    var path = Text(cat, "path");
                                    if (path is not null && (path.Equals("engines", StringComparison.OrdinalIgnoreCase)
                                        || path.StartsWith("engines/", StringComparison.OrdinalIgnoreCase)
                                        || path.Equals("plugins", StringComparison.OrdinalIgnoreCase)))
                                    {
                                        meta.IsEngineOrTool = true;
                                        break;
                                    }
                                }
                            }
                            map[prop.Name] = meta;
                            if (itemObj.TryGetProperty("releaseInfo", out var rels) && rels.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var rel in rels.EnumerateArray())
                                {
                                    var appId = Text(rel, "appId");
                                    if (!string.IsNullOrWhiteSpace(appId))
                                        map.TryAdd(appId, meta);
                                }
                            }
                        }
                    }
                }
                catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
                {
                    DebugLog.Write($"[游戏库] Epic v2 目录缓存读取失败：{error.Message}");
                }
            }

            var accountRoot = Path.Combine(envDir, "account");
            if (!Directory.Exists(accountRoot)) continue;
            try
            {
                foreach (var accountDir in Directory.EnumerateDirectories(accountRoot))
                {
                    token.ThrowIfCancellationRequested();
                    var libPath = Path.Combine(accountDir, "library-cache.json");
                    if (!File.Exists(libPath)) continue;
                    try
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(libPath));
                        if (doc.RootElement.ValueKind != JsonValueKind.Object
                            || !doc.RootElement.TryGetProperty("items", out var items)
                            || items.ValueKind != JsonValueKind.Array) continue;
                        foreach (var item in items.EnumerateArray())
                        {
                            if (item.ValueKind != JsonValueKind.Object) continue;
                            var title = Text(item, "title");
                            if (string.IsNullOrWhiteSpace(title)) continue;
                            var recordType = Text(item, "recordType");
                            var isAddOn = !string.IsNullOrWhiteSpace(recordType)
                                && !recordType.Equals("APPLICATION", StringComparison.OrdinalIgnoreCase);

                            string? itemId = null, appName = null;
                            if (item.TryGetProperty("appId", out var appIdObj) && appIdObj.ValueKind == JsonValueKind.Object)
                            {
                                itemId = Text(appIdObj, "itemId");
                                appName = Text(appIdObj, "appName");
                            }
                            void Upsert(string? key)
                            {
                                if (string.IsNullOrWhiteSpace(key)) return;
                                if (!map.TryGetValue(key, out var existing))
                                    map[key] = new EpicV2Metadata { Title = title, IsAddOn = isAddOn };
                                else if (string.IsNullOrWhiteSpace(existing.Title))
                                    existing.Title = title;
                            }
                            Upsert(itemId);
                            Upsert(appName);
                        }
                    }
                    catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException) { }
                }
            }
            catch { }
        }

        return map;
    }

    private static bool Bool(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;

    internal static GameLibraryEntry? ReadEpic(string manifest)
    {
        try
        {
            // Epic 清单可能带 BOM，直接解析原始字节会把有效清单当作非法 JSON。
            using var json = JsonDocument.Parse(File.ReadAllText(manifest));
            var data = json.RootElement;
            if (data.ValueKind != JsonValueKind.Object) return null;
            var name = Text(data, "DisplayName");
            var location = Text(data, "InstallLocation");
            var executable = Text(data, "LaunchExecutable");
            var appName = Text(data, "AppName");
            var ns = Text(data, "CatalogNamespace");
            var itemId = Text(data, "CatalogItemId");
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(appName)
                || string.IsNullOrWhiteSpace(location) || !Path.IsPathFullyQualified(location)
                || !Directory.Exists(location) || string.IsNullOrWhiteSpace(executable)) return null;
            if (data.TryGetProperty("bIsIncompleteInstall", out var incomplete) && incomplete.ValueKind == JsonValueKind.True) return null;
            if (Text(data, "MainGameAppName") is { Length: > 0 } main
                && !main.Equals(appName, StringComparison.OrdinalIgnoreCase)) return null;
            var exe = Path.GetFullPath(executable.Trim().Trim('"'), Path.GetFullPath(location));
            if (!File.Exists(exe)) return null;
            // 老版清单没有完整的目录标识，Epic 仍支持只传 AppName 的协议链接。
            var id = Uri.EscapeDataString(string.IsNullOrWhiteSpace(ns) || string.IsNullOrWhiteSpace(itemId)
                ? appName : $"{ns}:{itemId}:{appName}");
            var entry = GameLibraryImport.FromPlatformUrl(name, $"com.epicgames.launcher://apps/{id}?action=launch&silent=true");
            var realExe = GameLibraryImport.IsLauncherExecutable(exe) ? GameLibraryImport.TryFindRealGameExecutable(exe)?.Executable : null;
            return entry is null ? null : entry with { Executable = exe, GameExecutable = realExe, InstallDirectory = Path.GetFullPath(location) };
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            DebugLog.Write($"[游戏库] Epic 清单 {Path.GetFileName(manifest)} 读取失败：{error.Message}");
            return null;
        }
    }

    private static string? Text(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static IEnumerable<GameLibraryEntry> Gog()
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games")
            ?? Registry.LocalMachine.OpenSubKey(@"SOFTWARE\GOG.com\Games");
        if (root is null) yield break;
        foreach (var id in root.GetSubKeyNames())
        {
            using var game = root.OpenSubKey(id);
            var name = game?.GetValue("gameName") as string;
            var exe = (game?.GetValue("exe") as string)?.Trim('"');
            var folder = game?.GetValue("path") as string;
            if (name is null || string.IsNullOrWhiteSpace(exe)) continue;
            if (!Path.IsPathFullyQualified(exe) && folder is not null) exe = Path.Combine(folder, exe);
            if (!Path.IsPathFullyQualified(exe) || !File.Exists(exe)) continue;
            var realExe = GameLibraryImport.IsLauncherExecutable(exe) ? GameLibraryImport.TryFindRealGameExecutable(exe)?.Executable : null;
            yield return new()
            {
                Name = name, Target = exe, Executable = exe, GameExecutable = realExe, Platform = "GOG", PlatformId = id,
                InstallDirectory = GameLibraryImport.TryResolveGameInstallRoot(realExe ?? exe),
                WorkingDirectory = game?.GetValue("workingDir") as string, Arguments = game?.GetValue("launchParam") as string
            };
        }
    }

    private static IEnumerable<GameLibraryEntry> Ubisoft()
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs");
        if (root is null) yield break;
        foreach (var id in root.GetSubKeyNames())
        {
            if (!uint.TryParse(id, out _)) continue;
            using var game = root.OpenSubKey(id);
            var location = game?.GetValue("InstallDir") as string;
            if (!Directory.Exists(location)) continue;
            using var uninstall = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Uplay Install {id}");
            var name = uninstall?.GetValue("DisplayName") as string ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(location));
            if (name.Length == 0) continue;
            yield return new() { Name = name, Target = $"uplay://launch/{id}/0", Platform = "Ubisoft Connect", PlatformId = id,
                InstallDirectory = Path.GetFullPath(location) };
        }
    }

    private static IEnumerable<GameLibraryEntry> Xbox(CancellationToken token)
    {
        var apps = AppSearchService.EnumerateShellApps();
        var drives = DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed);
        foreach (var drive in drives)
        {
            var root = Path.Combine(drive.RootDirectory.FullName, "XboxGames");
            if (!Directory.Exists(root)) continue;
            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                token.ThrowIfCancellationRequested();
                var content = Path.Combine(directory, "Content");
                var config = Path.Combine(content, "MicrosoftGame.config");
                if (!File.Exists(config)) continue;
                var entry = ReadXbox(config, content, apps);
                if (entry is not null) yield return entry;
            }
        }
    }

    private static GameLibraryEntry? ReadXbox(string config, string content, IReadOnlyList<SearchEntry> apps)
    {
        try
        {
            var game = XElement.Load(config);
            var identity = game.Element("Identity")?.Attribute("Name")?.Value;
            if (string.IsNullOrWhiteSpace(identity)) return null;
            var app = apps.FirstOrDefault(candidate => candidate.Target.StartsWith($"shell:AppsFolder\\{identity}_", StringComparison.OrdinalIgnoreCase));
            if (app is null) return null;
            var exeName = game.Element("ExecutableList")?.Elements("Executable").FirstOrDefault()?.Attribute("Name")?.Value;
            var executable = string.IsNullOrWhiteSpace(exeName) ? null : Path.Combine(content, exeName);
            return new() { Name = app.Name, Target = app.Target, Platform = "Xbox / Microsoft Store", PlatformId = app.Target, Executable = executable };
        }
        catch (Exception error) when (error is System.Xml.XmlException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static IEnumerable<GameLibraryEntry> PlatformShortcuts(string platform, CancellationToken token)
    {
        var roots = new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms,
            Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory };
        var recursive = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 5, IgnoreInaccessible = true };
        foreach (var root in roots.Select(Environment.GetFolderPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root)) continue;
            foreach (var shortcut in Directory.EnumerateFiles(root, "*.lnk", recursive))
            {
                token.ThrowIfCancellationRequested();
                var game = GameLibraryImport.FromFile(shortcut);
                if (game?.Executable is not { } exe || !File.Exists(exe)) continue;
                var match = platform switch
                {
                    "EA app" => IsClientGameShortcut(exe, shortcut, "EADesktop.exe", "-launchGame")
                        || exe.Contains("\\EA Games\\", StringComparison.OrdinalIgnoreCase),
                    "Battle.net" => IsClientGameShortcut(exe, shortcut, "Battle.net.exe", "--exec=launch")
                        || ExeDescriptionIncludes(exe, "Blizzard Entertainment"),
                    "WeGame" => IsClientGameShortcut(exe, shortcut, "wegame.exe", "rungame")
                        || exe.Contains("\\WeGameApps\\", StringComparison.OrdinalIgnoreCase),
                    _ => false
                };
                if (match) yield return game with
                {
                    Platform = platform, Executable = IsClientExecutable(exe) ? null : exe, ShortcutOptions = null
                };
            }
        }
    }

    private static bool IsClientGameShortcut(string exe, string shortcut, string client, string argument) =>
        Path.GetFileName(exe).Equals(client, StringComparison.OrdinalIgnoreCase)
        && (DropImportService.ReadShortcutArguments(shortcut)?.Contains(argument, StringComparison.OrdinalIgnoreCase) ?? false);

    private static bool IsClientExecutable(string path) => Path.GetFileName(path).ToLowerInvariant() is
        "eadesktop.exe" or "battle.net.exe" or "wegame.exe";

    private static bool ExeDescriptionIncludes(string exe, string company)
    {
        if (IsClientExecutable(exe)) return false;
        try { return System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).CompanyName?.Contains(company, StringComparison.OrdinalIgnoreCase) == true; }
        catch (Exception) { return false; }
    }

    private static IEnumerable<GameLibraryEntry> RegisteredGames(string platform, CancellationToken token)
    {
        var locations = new[]
        {
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
        };
        foreach (var (hive, location) in locations)
        {
            using var root = hive.OpenSubKey(location);
            if (root is null) continue;
            foreach (var key in root.GetSubKeyNames())
            {
                token.ThrowIfCancellationRequested();
                using var item = root.OpenSubKey(key);
                var name = item?.GetValue("DisplayName") as string;
                var publisher = item?.GetValue("Publisher") as string ?? "";
                var install = (item?.GetValue("InstallLocation") as string ?? "").Trim().Trim('"');
                var uninstaller = item?.GetValue("UninstallString") as string ?? "";
                if (string.IsNullOrWhiteSpace(name) || !Path.IsPathFullyQualified(install) || !Directory.Exists(install)) continue;
                var match = platform switch
                {
                    "EA app" => install.Contains("\\EA Games\\", StringComparison.OrdinalIgnoreCase)
                        && publisher.Contains("Electronic Arts", StringComparison.OrdinalIgnoreCase),
                    "Battle.net" => uninstaller.Contains("Battle.net.exe", StringComparison.OrdinalIgnoreCase)
                        && (publisher.Contains("Blizzard", StringComparison.OrdinalIgnoreCase) || publisher.Contains("Activision", StringComparison.OrdinalIgnoreCase))
                        && !name.Contains("Battle.net", StringComparison.OrdinalIgnoreCase),
                    "WeGame" => install.Contains("\\WeGameApps\\", StringComparison.OrdinalIgnoreCase),
                    _ => false
                };
                if (!match) continue;
                var icon = item?.GetValue("DisplayIcon") as string ?? "";
                var executable = RegisteredExecutable(icon);
                if (executable is null || IsClientExecutable(executable)
                    || !Path.GetFullPath(executable).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(install)) + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase)) continue;
                var realExe = GameLibraryImport.IsLauncherExecutable(executable) ? GameLibraryImport.TryFindRealGameExecutable(executable)?.Executable : null;
                yield return new()
                {
                    Name = name, Target = executable, Executable = executable, GameExecutable = realExe,
                    InstallDirectory = Path.GetFullPath(install), Platform = platform
                };
            }
        }
    }

    private static string? RegisteredExecutable(string icon)
    {
        var end = icon.LastIndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (end < 0) return null;
        var path = icon[..(end + 4)].Trim().Trim('"');
        return Path.IsPathFullyQualified(path) && File.Exists(path) ? Path.GetFullPath(path) : null;
    }
}
