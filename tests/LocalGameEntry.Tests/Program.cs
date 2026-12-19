using GameLocker.Models;
using GameLocker.Services;
using System.Text.Json;
using System.Diagnostics;
using System.Runtime.InteropServices;

if (args is ["--verify-entry", "Player One", var expected])
{
    Environment.ExitCode = string.Equals(Environment.CurrentDirectory, expected, StringComparison.OrdinalIgnoreCase) ? 0 : 2;
    return;
}
if (args.Length > 0) throw new ArgumentException("Unexpected launch arguments");

static void Check(bool ok, string description)
{
    if (!ok) throw new Exception(description);
    Console.WriteLine("PASS " + description);
}

using (var search = JsonDocument.Parse("""
    {"Results":[{"Products":[
      {"Title":"Dead Cells: Bundle","ProductId":"000000000001","Type":"Game"},
      {"Title":"Dead Cells","ProductId":"000000000002","Type":"AddOn"},
      {"Title":"Dead Cells®","ProductId":"000000000003","Type":"Game","Width":1080,"Height":1080,
       "Icon":"//store-images.s-microsoft.com/image/cells","ImageType":"BoxArt"},
      {"Title":"Valheim","ProductId":"000000000004","Type":"Game","Width":300,"Height":300,
       "Icon":"//store-images.s-microsoft.com/image/logo","ImageType":"Logo"}]}]}
    """))
{
    var cells = SquareCoverSources.FindGame(search.RootElement, "Dead Cells");
    Check(cells?.Id == "000000000003" && cells.BoxArt?.AbsolutePath == "/image/cells",
        "matches the exact game and skips bundles and DLC");
    var valheim = SquareCoverSources.FindGame(search.RootElement, "Valheim");
    Check(valheim is { BoxArt: null, Logo: not null }, "a store logo does not suppress the box art lookup");
    Check(SquareCoverSources.FindGame(search.RootElement, "Dead") is null, "no prefix matches");
    using var details = JsonDocument.Parse("""
        {"Products":[{"ProductId":"000000000004","LocalizedProperties":[{"Images":[
          {"ImagePurpose":"BoxArt","Width":720,"Height":1080,"Uri":"//store-images.s-microsoft.com/image/poster"},
          {"ImagePurpose":"BoxArt","Width":600,"Height":600,"Uri":"https://example.org/image/fake"},
          {"ImagePurpose":"BoxArt","Width":2160,"Height":2160,"Uri":"//store-images.s-microsoft.com/image/square"}]}]}]}
        """);
    Check(SquareCoverSources.FindBoxArt(details.RootElement, valheim!.Id)?.AbsolutePath == "/image/square",
        "selects only native square box art from the expected image host");
    var hash = new string('b', 40);
    Check(SquareCoverSources.SteamIcon(["URL=steam://rungameid/12", @$"IconFile=C:\Steam\steam\games\{hash}.ico"]) == ("12", hash),
        "matches the local Steam icon by app id and hash");
    Check(SquareCoverSources.SteamIcon(["URL=steam://rungameid/12", @"IconFile=C:\other.ico"]) is null,
        "rejects non-Steam icon filenames");
}

var root = Directory.CreateTempSubdirectory("GameLocker local ").FullName;
var exe = Path.Combine(root, "测试 game.exe");
var shortcut = Path.Combine(root, "测试游戏.lnk");
var work = Directory.CreateDirectory(Path.Combine(root, "工作目录")).FullName;
var moved = Path.Combine(root, "更新后.exe");
const string arguments = "-profile \"Player One\"";
try
{
    File.Copy(Environment.ProcessPath!, exe);
    dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
    dynamic link = shell.CreateShortcut(shortcut);
    link.TargetPath = exe;
    link.Arguments = arguments;
    link.WorkingDirectory = work;
    link.Save();
    Marshal.FinalReleaseComObject(link);

    var imported = GameLibraryImport.FromFile(shortcut)! with { Favorite = true, LocalPlaytimeSeconds = 420 };
    GameLibraryStore.Import([imported]);
    var game = GameLibraryStore.Load().Single();
    Check(XboxBackgroundPreference.Load(), "existing users retain video backgrounds by default");
    Check(XboxBackgroundPreference.Save(false) && !XboxBackgroundPreference.Load(),
        "image-only mode survives reopening the library");
    Check(XboxBackgroundPreference.Save(true) && XboxBackgroundPreference.Load()
        && GameLibraryStore.Load().Single().Id == game.Id, "switching back to video preserves library data");
    var originalKeys = GameLibraryImport.CollectSearchCandidates(game);
    Check(game.CustomSquareCover is null && game.SquareCoverPath == game.CoverPath,
        "existing games fall back to their current cover");
    var squareName = Guid.NewGuid().ToString("N") + ".png";
    var storeName = Guid.NewGuid().ToString("N") + ".jpg";
    var iconName = Guid.NewGuid().ToString("N") + ".png";
    GameLibraryStore.Update(game.Id, g => g with
        { CustomSquareCover = squareName, StoreSquareCover = storeName, SteamSquareIcon = iconName });
    var square = GameLibraryStore.Load().Single();
    Check(square.CustomSquareCover == squareName && square.Cover == game.Cover && square.Hero == game.Hero,
        "square cover selection survives reload without changing the poster or wallpaper");
    Check(square.SquareCoverPath == game.CoverPath && (square with { CustomSquareCover = exe }).SquareCoverPath == game.CoverPath,
        "missing and out-of-library square images fall back to the poster");
    GameLibraryStore.Update(game.Id, g => g with { CustomSquareCover = null });
    var restored = GameLibraryStore.Load().Single();
    Check(restored.CustomSquareCover is null && restored.StoreSquareCover == storeName && restored.SteamSquareIcon == iconName,
        "resetting custom art preserves both automatic square sources");
    Check(restored.StoreSquareCoverPath is null && restored.SteamSquareIconPath is null,
        "deleted cache files can be fetched again");
    GameLibraryStore.Update(game.Id, g => g with { CustomName = "My Private Alias" });
    var renamed = GameLibraryStore.Load().Single();
    Check(renamed.DisplayName == "My Private Alias" && renamed.Name == game.Name && renamed.MatchName == game.MatchName,
        "renaming survives reload without replacing the imported match name");
    Check(GameLibraryImport.CollectSearchCandidates(renamed).SequenceEqual(originalKeys)
        && renamed.CreateLaunchItem().LaunchIdentity == game.CreateLaunchItem().LaunchIdentity,
        "custom title does not enter automatic search or change the launch identity");
    var localized = renamed with
    {
        Metadata = new("Steam", "100", "本地化标题", "  Original Game Title  ", null, null, null, null)
    };
    Check(localized.MatchName == "Original Game Title" && localized.DisplayName == renamed.CustomName
        && (localized with { CustomName = null }).DisplayName == "本地化标题",
        "metadata original title stays independent of custom and localized display names");
    var legacy = renamed with { Metadata = new("Steam", "100", renamed.DisplayName, " ", null, null, null, null) };
    Check(legacy.MatchName == game.MatchName && (legacy with { CustomName = "Another Alias" }).MatchName == game.MatchName,
        "legacy display names copied into metadata cannot replace the detected name");
    Check(game.IsAvailable && game.CreateLaunchItem().Target == shortcut && game.CreateLaunchItem().Arguments == null,
        "original link is used without duplicating arguments");
    File.Move(exe, moved);
    Check(!game.IsAvailable && GameLibraryImport.FromFile(shortcut) is null, "broken shortcut is not a playable entry");
    File.Move(moved, exe);
    File.Delete(shortcut);
    game = GameLibraryStore.Load().Single();
    var launch = game.CreateLaunchItem();
    Check(game.IsAvailable && launch.Target == exe && launch.Arguments == arguments && launch.WorkingDirectory == work,
        "missing shortcut falls back to the saved executable and options after reload");
    Check((game with { ShortcutOptions = null }).CreateLaunchItem().Target == exe, "legacy link fallback");
    Check(!(game with { Platform = "Steam" }).IsAvailable, "platform shortcut cannot bypass its launcher");
    Directory.Delete(work);
    Check(game.CreateLaunchItem().WorkingDirectory == root, "missing working directory falls back to game folder");
    File.Move(exe, moved);
    Check(!game.IsAvailable && game.UnavailableLabel == "未找到程序", "both shortcut and executable missing");
    var firstPlay = new DateTimeOffset(2026, 12, 10, 20, 0, 0, TimeSpan.FromHours(8));
    var secondPlay = firstPlay.AddDays(2);
    GameLibraryStore.Update(game.Id, g => g.RecordLaunch(firstPlay));
    var afterFirst = GameLibraryStore.Load().Single();
    Check(afterFirst.LaunchCount == 1 && afterFirst.FirstLaunched == firstPlay && afterFirst.LastLaunched == firstPlay,
        "first launch sets LaunchCount, FirstLaunched and LastLaunched");
    GameLibraryStore.Update(game.Id, g => g.RecordLaunch(secondPlay));
    var afterSecond = GameLibraryStore.Load().Single();
    Check(afterSecond.LaunchCount == 2 && afterSecond.FirstLaunched == firstPlay && afterSecond.LastLaunched == secondPlay,
        "subsequent launch increments LaunchCount while preserving FirstLaunched");
    var legacyPlayed = afterSecond with
    {
        LaunchCount = 0,
        FirstLaunched = null,
        LastLaunched = firstPlay,
        DailyPlaytimeSeconds = new Dictionary<string, int> { ["2026-12-08"] = 600, ["2026-12-09"] = 900, ["2026-12-10"] = 1200 }
    };
    var upgradedPlay = legacyPlayed.RecordLaunch(secondPlay);
    Check(upgradedPlay.LaunchCount == 4 && upgradedPlay.FirstLaunched == firstPlay && upgradedPlay.LastLaunched == secondPlay,
        "legacy played game uses prior daily activity as launch count baseline");

    var replacement = GameLibraryImport.FromFile(moved)!;
    GameLibraryStore.Update(game.Id, g => g.WithLaunchEntry(replacement));
    var fixedGame = GameLibraryStore.Load().Single();
    Check(fixedGame.Id == imported.Id && fixedGame.Favorite && fixedGame.LocalPlaytimeSeconds == 420
        && fixedGame.LaunchCount == 2 && fixedGame.FirstLaunched == firstPlay
        && fixedGame.ShortcutOptions == null && fixedGame.CreateLaunchItem().Target == moved && fixedGame.IsAvailable,
        "relink preserves history and clears old shortcut options");
    var local = fixedGame with { InstallDirectory = work, Arguments = arguments, WorkingDirectory = work };
    Check(local.IsAvailable && local.WithLaunchEntry(replacement).Arguments == arguments, "local EXE ignores stale installation metadata and keeps custom arguments");
    Check(!(local with { Platform = "Steam", Target = "steam://rungameid/123" }).IsAvailable,
        "platform installation directory is still checked");

    // 只启动本测试自身，验证 Windows 收到的实际参数和工作目录。
    dynamic selfLink = shell.CreateShortcut(shortcut);
    selfLink.TargetPath = Environment.ProcessPath!;
    selfLink.Arguments = $"--verify-entry \"Player One\" \"{root}\"";
    selfLink.WorkingDirectory = root;
    selfLink.Save();
    Marshal.FinalReleaseComObject(selfLink);
    Marshal.FinalReleaseComObject(shell);
    var self = GameLibraryImport.FromFile(shortcut)!;
    File.Delete(shortcut);
    var fallback = self.CreateLaunchItem();
    Check(fallback.Target == Environment.ProcessPath && fallback.Arguments?.StartsWith("--verify-entry ") == true,
        "capture exact local test executable");
    using var child = Process.Start(new ProcessStartInfo(fallback.Target, fallback.Arguments!)
    {
        WorkingDirectory = fallback.WorkingDirectory!,
        UseShellExecute = true,
        WindowStyle = ProcessWindowStyle.Hidden
    })!;
    Check(child.WaitForExit(10000) && child.ExitCode == 0, "fallback launches with quoted arguments and correct working directory");

    // 启动器穿透识别：目录内真实主程序（如 REDprelauncher -> bin\x64\Cyberpunk2077.exe）
    var cpDir = Directory.CreateDirectory(Path.Combine(root, "Cyberpunk 2077")).FullName;
    var cpLauncher = Path.Combine(cpDir, "REDprelauncher.exe");
    var cpBinDir = Directory.CreateDirectory(Path.Combine(cpDir, "bin", "x64")).FullName;
    var cpGame = Path.Combine(cpBinDir, "Cyberpunk2077.exe");
    File.WriteAllBytes(cpLauncher, [0x4D, 0x5A]);
    File.WriteAllBytes(cpGame, [0x4D, 0x5A]);
    var cpEntry = GameLibraryImport.FromFile(cpLauncher)!;
    Check(cpEntry.Name == "Cyberpunk 2077"
        && string.Equals(cpEntry.Target, cpLauncher, StringComparison.OrdinalIgnoreCase)
        && string.Equals(cpEntry.GameExecutable, cpGame, StringComparison.OrdinalIgnoreCase)
        && string.Equals(cpEntry.InstallDirectory, cpDir, StringComparison.OrdinalIgnoreCase),
        "launcher import resolves real game binary and install root while keeping launcher target");

    // 启动器配置跨目录识别（如米哈游/HoYoPlay config.ini 指向独立安装目录）
    var hoyoDir = Directory.CreateDirectory(Path.Combine(root, "HoYoLauncher")).FullName;
    var hoyoLauncher = Path.Combine(hoyoDir, "launcher.exe");
    var genshinDir = Directory.CreateDirectory(Path.Combine(root, "ExternalGenshin")).FullName;
    var genshinExe = Path.Combine(genshinDir, "YuanShen.exe");
    File.WriteAllBytes(hoyoLauncher, [0x4D, 0x5A]);
    File.WriteAllBytes(genshinExe, [0x4D, 0x5A]);
    File.WriteAllText(Path.Combine(hoyoDir, "config.ini"),
        $"[launcher]\r\ngame_install_path={genshinDir}\r\ngame_start_name=YuanShen.exe\r\n");
    var genshinEntry = GameLibraryImport.FromFile(hoyoLauncher)!;
    Check(genshinEntry.Name == "Genshin Impact"
        && string.Equals(genshinEntry.GameExecutable, genshinExe, StringComparison.OrdinalIgnoreCase)
        && string.Equals(genshinEntry.InstallDirectory, genshinDir, StringComparison.OrdinalIgnoreCase),
        "launcher config.ini resolves cross-folder real game executable and name");

    // 虚幻引擎启动器与根目录引导壳识别（鸣潮：同时存在 Wuthering Waves.exe 引导壳和 Client-Win64-Shipping.exe 主程序）
    var wwDir = Directory.CreateDirectory(Path.Combine(root, "Wuthering Waves")).FullName;
    var wwLauncher = Path.Combine(wwDir, "launcher.exe");
    var wwGameDir = Directory.CreateDirectory(Path.Combine(wwDir, "Wuthering Waves Game")).FullName;
    var wwBootstrap = Path.Combine(wwGameDir, "Wuthering Waves.exe");
    var wwShipDir = Directory.CreateDirectory(Path.Combine(wwGameDir, "Client", "Binaries", "Win64")).FullName;
    var wwShipExe = Path.Combine(wwShipDir, "Client-Win64-Shipping.exe");
    File.WriteAllBytes(wwLauncher, [0x4D, 0x5A]);
    File.WriteAllBytes(wwBootstrap, new byte[600 * 1024]);
    File.WriteAllBytes(wwShipExe, new byte[2 * 1024 * 1024]);
    var wwEntry = GameLibraryImport.FromFile(wwLauncher)!;
    Check(wwEntry.Name == "Wuthering Waves"
        && string.Equals(wwEntry.GameExecutable, wwShipExe, StringComparison.OrdinalIgnoreCase),
        "Unreal launcher prefers Win64-Shipping over root bootstrapper");
    var wwDirect = GameLibraryImport.FromFile(wwBootstrap)!;
    Check(wwDirect.Name == "Wuthering Waves"
        && string.Equals(wwDirect.Target, wwBootstrap, StringComparison.OrdinalIgnoreCase)
        && string.Equals(wwDirect.GameExecutable, wwShipExe, StringComparison.OrdinalIgnoreCase),
        "Unreal root bootstrapper penetrates to Win64-Shipping game binary");

    // 米哈游启动器 HoYoPlay 快捷方式识别（--game=hk4e_cn -> 原神，不与同启动器其它游戏串台）
    var hypDir = Directory.CreateDirectory(Path.Combine(root, "HoYoPlay")).FullName;
    var hypLauncher = Path.Combine(hypDir, "launcher.exe");
    var hypGenshinDir = Directory.CreateDirectory(Path.Combine(hypDir, "games", "Genshin Impact Game")).FullName;
    var hypGenshinExe = Path.Combine(hypGenshinDir, "YuanShen.exe");
    File.WriteAllBytes(hypLauncher, [0x4D, 0x5A]);
    File.WriteAllBytes(hypGenshinExe, [0x4D, 0x5A]);
    dynamic hypShell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
    var genshinLnk = Path.Combine(root, "原神.lnk");
    dynamic gLink = hypShell.CreateShortcut(genshinLnk);
    gLink.TargetPath = hypLauncher;
    gLink.Arguments = "--game=hk4e_cn";
    gLink.Save();
    Marshal.FinalReleaseComObject(gLink);
    var starRailLnk = Path.Combine(root, "崩坏星穹铁道.lnk");
    dynamic srLink = hypShell.CreateShortcut(starRailLnk);
    srLink.TargetPath = hypLauncher;
    srLink.Arguments = "--game=hkrpg_cn";
    srLink.Save();
    Marshal.FinalReleaseComObject(srLink);
    Marshal.FinalReleaseComObject(hypShell);

    var hypGenshinEntry = GameLibraryImport.FromFile(genshinLnk)!;
    var hypSearch = GameLibraryImport.CollectSearchCandidates(hypGenshinEntry);
    Check(hypGenshinEntry.Name == "原神"
        && string.Equals(hypGenshinEntry.GameExecutable, hypGenshinExe, StringComparison.OrdinalIgnoreCase)
        && hypSearch.Contains("Genshin Impact", StringComparer.OrdinalIgnoreCase),
        "HoYoPlay Genshin shortcut resolves YuanShen.exe while keeping Chinese title and English search candidate");

    var hypStarRailEntry = GameLibraryImport.FromFile(starRailLnk)!;
    Check(!string.Equals(hypStarRailEntry.GameExecutable, hypGenshinExe, StringComparison.OrdinalIgnoreCase)
        && !string.Equals(hypStarRailEntry.InstallDirectory, hypDir, StringComparison.OrdinalIgnoreCase),
        "HoYoPlay shortcut for another game does not cross-match Genshin or claim shared HoYoPlay root");

    var manifest = Path.Combine(root, "game.item");
    var data = new { DisplayName = "Epic 测试", InstallLocation = cpDir, LaunchExecutable = "bin/x64/Cyberpunk2077.exe",
        AppName = "MyGame", CatalogNamespace = "sandbox", CatalogItemId = "item", bIsIncompleteInstall = false };
    File.WriteAllText(manifest, JsonSerializer.Serialize(data), System.Text.Encoding.UTF8);
    var epic = GameLibraryPlatformScanner.ReadEpic(manifest);
    Check(epic is { Platform: "Epic", IsAvailable: true } && epic.Executable == cpGame
        && epic.Target == "com.epicgames.launcher://apps/sandbox%3Aitem%3AMyGame?action=launch&silent=true",
        "Epic UTF-8 BOM manifest keeps the launcher URI and local executable");
    var epicUrl = Path.Combine(root, "Epic.url");
    File.WriteAllText(epicUrl, $"[InternetShortcut]\r\nURL={epic!.Target}");
    var epicLink = GameLibraryImport.FromFile(epicUrl);
    Check(epicLink != null && GameLibraryStore.Import([epic, epicLink]).Count == 1
        && GameLibraryStore.Load().Single(g => g.Platform == "Epic").CreateLaunchItem().Target == epic.Target,
        "Epic scan and desktop shortcut import once and reload with a launchable URL");
    File.WriteAllText(manifest, JsonSerializer.Serialize(data with { CatalogNamespace = "", CatalogItemId = "" }));
    Check(GameLibraryPlatformScanner.ReadEpic(manifest)?.PlatformId == "MyGame", "legacy Epic app id");
    File.WriteAllText(manifest, JsonSerializer.Serialize(data with { bIsIncompleteInstall = true }));
    Check(GameLibraryPlatformScanner.ReadEpic(manifest) == null, "skip incomplete Epic installs");
    File.WriteAllText(manifest, JsonSerializer.Serialize(data with { LaunchExecutable = "missing.exe" }));
    Check(GameLibraryPlatformScanner.ReadEpic(manifest) == null, "skip missing Epic executable");
    File.WriteAllText(manifest, JsonSerializer.Serialize(data with { AppName = "Game.2", LaunchExecutable = $"\"{cpGame}\"" }));
    Check(GameLibraryPlatformScanner.ReadEpic(manifest)?.PlatformId == "sandbox:item:Game.2",
        "Epic dotted app name and quoted absolute executable path");
    File.WriteAllText(manifest, "[]");
    Check(GameLibraryPlatformScanner.ReadEpic(manifest) == null, "ignore invalid Epic manifest root");

    // Epic Games Launcher v2 (com.epicgames.eglv2): installations.jsonl + catalog/library cache
    var eglV2Root = Path.Combine(root, "com.epicgames.eglv2");
    var eglV2Prod = Path.Combine(eglV2Root, "cache", "prod");
    var eglV2Acc = Path.Combine(eglV2Prod, "account", "acct1");
    Directory.CreateDirectory(eglV2Acc);
    var sandrockDir = Path.Combine(root, "EpicGames", "MyTimeAtSandrock");
    Directory.CreateDirectory(sandrockDir);
    var sandrockExe = Path.Combine(sandrockDir, "Sandrock.exe");
    File.WriteAllText(sandrockExe, "");
    var removedDir = Path.Combine(root, "EpicGames", "RemovedGame");
    Directory.CreateDirectory(removedDir);
    File.WriteAllText(Path.Combine(removedDir, "Removed.exe"), "");
    var dlcDir = Path.Combine(root, "EpicGames", "SandrockDlc");
    Directory.CreateDirectory(dlcDir);
    File.WriteAllText(Path.Combine(dlcDir, "Dlc.exe"), "");
    var libOnlyDir = Path.Combine(root, "EpicGames", "LibOnlyGame");
    Directory.CreateDirectory(libOnlyDir);
    var libOnlyExe = Path.Combine(libOnlyDir, "Game.exe");
    File.WriteAllText(libOnlyExe, "");

    File.WriteAllLines(Path.Combine(eglV2Root, "installations.jsonl"), [
        """{"version":1,"writtenAt":"2026-12-19T04:00:34Z","entries":0}""",
        JsonSerializer.Serialize(new { installationId = "ID1", complete = false, dir = sandrockDir, @namespace = "ns1", itemId = "item1", artifactId = "art1", launchExecutable = "Sandrock.exe" }),
        JsonSerializer.Serialize(new { installationId = "ID1", complete = true, dir = sandrockDir, @namespace = "ns1", itemId = "item1", artifactId = "art1", launchExecutable = "Sandrock.exe" }),
        JsonSerializer.Serialize(new { installationId = "ID2", complete = true, dir = removedDir, @namespace = "ns2", itemId = "item2", artifactId = "art2", launchExecutable = "Removed.exe" }),
        JsonSerializer.Serialize(new { installationId = "ID2", complete = true, removed = true, dir = removedDir, @namespace = "ns2", itemId = "item2", artifactId = "art2", launchExecutable = "Removed.exe" }),
        JsonSerializer.Serialize(new { installationId = "ID3", complete = true, dir = dlcDir, @namespace = "ns1", itemId = "dlc1", artifactId = "artDlc", launchExecutable = "Dlc.exe" }),
        JsonSerializer.Serialize(new { installationId = "ID4", complete = true, dir = libOnlyDir, @namespace = "ns4", itemId = "item4", artifactId = "art4", launchExecutable = "Game.exe" }),
        JsonSerializer.Serialize(new { installationId = "ID5", complete = true, dir = sandrockDir, @namespace = "ue", itemId = "ue5", artifactId = "UE_5.5", launchExecutable = "Sandrock.exe" })
    ]);
    File.WriteAllText(Path.Combine(eglV2Prod, "catalog-cache.json"), """
    {"items":{
      "item1":{"item":{"id":"item1","namespace":"ns1","title":"My Time at Sandrock","categories":[{"path":"games"}],"mainGameItem":null}},
      "dlc1":{"item":{"id":"dlc1","namespace":"ns1","title":"Sandrock DLC","categories":[{"path":"addons"}],"mainGameItem":{"id":"item1"}}}
    }}
    """);
    File.WriteAllText(Path.Combine(eglV2Acc, "library-cache.json"), """
    {"items":[
      {"appId":{"namespaceId":"ns4","itemId":"item4","appName":"art4"},"recordType":"APPLICATION","title":"Library Cached Game"}
    ]}
    """);
    var v2Games = GameLibraryPlatformScanner.ReadEpicV2Installations(eglV2Root);
    Check(v2Games.Count == 2
        && v2Games.Any(g => g.Name == "My Time at Sandrock" && g.Platform == "Epic" && g.Executable == sandrockExe
            && g.Target == "com.epicgames.launcher://apps/ns1%3Aitem1%3Aart1?action=launch&silent=true")
        && v2Games.Any(g => g.Name == "Library Cached Game" && g.Executable == libOnlyExe),
        "Epic v2 installations.jsonl replays latest state, resolves catalog/library titles, and skips removed/DLC/UE items");

    // 非游戏工具排除：壁纸引擎 / 小黄鸭 / 系统工具等不进入游戏库，正常游戏不受影响
    Check(GameLibraryPlatformScanner.IsNonGameTool("Steam", "431960", "Wallpaper Engine")
        && GameLibraryPlatformScanner.IsNonGameTool("Steam", "993090", "Lossless Scaling")
        && GameLibraryPlatformScanner.IsNonGameTool("Steam", "228980", "Steamworks Common Redistributables")
        && GameLibraryPlatformScanner.IsNonGameTool("Steam", "250820", "SteamVR")
        && GameLibraryPlatformScanner.IsNonGameTool(null, null, "小黄鸭补帧工具")
        && GameLibraryPlatformScanner.IsNonGameTool(null, null, "Lively Wallpaper", @"C:\Apps\Lively Wallpaper")
        && GameLibraryPlatformScanner.IsNonGameTool(null, null, "自定义名称", @"D:\Tools\wallpaper_engine", @"D:\Tools\wallpaper_engine\wallpaper64.exe")
        && GameLibraryPlatformScanner.IsNonGameTool("Steam", "1905180", "OBS Studio")
        && GameLibraryPlatformScanner.IsNonGameTool("Steam", "1366800", "Crosshair X")
        && !GameLibraryPlatformScanner.IsNonGameTool("Steam", "588650", "Dead Cells")
        && !GameLibraryPlatformScanner.IsNonGameTool("Steam", "892970", "Valheim")
        && !GameLibraryPlatformScanner.IsNonGameTool("Epic", "ns:item:art", "My Time at Sandrock")
        && !GameLibraryPlatformScanner.IsNonGameTool(null, null, "黑神话：悟空", @"D:\Games\Black Myth Wukong"),
        "non-game tools like Wallpaper Engine and Lossless Scaling are excluded without affecting real games");
}
finally
{
    if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
}
