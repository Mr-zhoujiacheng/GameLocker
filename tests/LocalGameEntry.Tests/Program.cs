using GameLocker.Models;
using GameLocker.Services;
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
    var originalKeys = GameLibraryImport.CollectSearchCandidates(game);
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
    var replacement = GameLibraryImport.FromFile(moved)!;
    GameLibraryStore.Update(game.Id, g => g.WithLaunchEntry(replacement));
    var fixedGame = GameLibraryStore.Load().Single();
    Check(fixedGame.Id == imported.Id && fixedGame.Favorite && fixedGame.LocalPlaytimeSeconds == 420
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
}
finally
{
    File.Delete(shortcut);
    File.Delete(moved);
    File.Delete(exe);
    if (Directory.Exists(work)) Directory.Delete(work);
    Directory.Delete(root);
}
