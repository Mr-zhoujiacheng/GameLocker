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
                if (id is "228980" or "250820" || (uint.TryParse(fields["StateFlags"].FirstOrDefault(), out var flags) && (flags & 4) == 0)) continue;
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
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(common, "Epic", "EpicGamesLauncher", "Data")
        };
        foreach (var key in new[] { @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Epic Games\EpicGamesLauncher",
                     @"HKEY_LOCAL_MACHINE\SOFTWARE\Epic Games\EpicGamesLauncher" })
        {
            if (Registry.GetValue(key, "AppDataPath", null) is string path && Path.IsPathFullyQualified(path))
                roots.Add(path);
        }
        foreach (var root in roots)
        {
            var manifests = Path.Combine(root, "Manifests");
            if (!Directory.Exists(manifests)) continue;
            foreach (var manifest in Directory.EnumerateFiles(manifests, "*.item"))
            {
                token.ThrowIfCancellationRequested();
                if (ReadEpic(manifest) is { } entry) yield return entry;
            }
        }
    }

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
