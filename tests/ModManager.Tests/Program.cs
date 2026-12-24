using System.IO.Compression;
using System.Text.Json;
using GameLocker.Models;
using GameLocker.Services;

// 1. NXM URL parsing tests
Check(NexusModsClient.TryParseNxmUrl(
    "nxm://cyberpunk2077/mods/107/files/98765?key=abcDEF123&expires=1999999999&user_id=42",
    out var nxm) && nxm is not null, "Valid NXM URL should parse");
Check(nxm!.GameDomain == "cyberpunk2077" && nxm.ModId == 107 && nxm.FileId == 98765
    && nxm.Key == "abcDEF123" && nxm.Expires == 1999999999 && nxm.UserId == "42",
    "NXM fields should match");
Check(!NexusModsClient.TryParseNxmUrl("https://www.nexusmods.com/cyberpunk2077/mods/107", out _),
    "HTTP URL must not parse as NXM");
Check(!NexusModsClient.TryParseNxmUrl("nxm://cyberpunk2077/mods/abc/files/1", out _),
    "Non-numeric modId must fail");
Console.WriteLine("PASS: NXM URL parsing");

// 2. Description cleanup & candidate generation tests
var cleaned = NexusModsClient.CleanModDescription("[b]Hello[/b]<br />World &amp; [url=https://x]Link[/url]");
Check(cleaned == "Hello\nWorld & Link", $"Unexpected cleaned text: {cleaned}");
var candGame = new GameLibraryEntry
{
    Name = "赛博朋克 2077",
    DisplayName = "赛博朋克 2077",
    MatchName = "Cyberpunk 2077: Ultimate Edition",
    Metadata = new GameLibraryMetadata("Cyberpunk 2077: Ultimate Edition")
};
var candidates = NexusModsClient.BuildGameSearchCandidates(candGame);
Check(candidates.Count > 0 && candidates[0].StartsWith("Cyberpunk 2077", StringComparison.OrdinalIgnoreCase),
    "English original name should be prioritized");
Console.WriteLine("PASS: Description cleanup & game matching candidates");

// 3. Mod extraction, unwrap, Zip-Slip protection, backup/restore, conflict & priority tests
using var sandbox = new TempSandbox();
GameLibraryModService.DataRoot = sandbox.DataDir;

var gameDir = Path.Combine(sandbox.Root, "GameInstall");
Directory.CreateDirectory(Path.Combine(gameDir, "bin", "x64"));
var originalDll = Path.Combine(gameDir, "bin", "x64", "version.dll");
File.WriteAllText(originalDll, "ORIGINAL_GAME_BINARY");

var game = new GameLibraryEntry
{
    Id = Guid.NewGuid(),
    Name = "Cyberpunk 2077",
    DisplayName = "Cyberpunk 2077",
    InstallDirectory = gameDir
};

// Build Mod A archive with single outer wrapper + Zip-Slip entry + overwrites original version.dll
var modAZip = Path.Combine(sandbox.Root, "ModA-107-1-0-1700000000.zip");
CreateZip(modAZip, new Dictionary<string, string>
{
    ["ModA_Wrapper/bin/x64/version.dll"] = "MOD_A_DLL",
    ["ModA_Wrapper/bin/x64/mod_a_only.txt"] = "ONLY_A",
    ["../../escape_attempt.txt"] = "MALICIOUS"
});

var (okA, recA, msgA) = GameLibraryModService.InstallFromArchive(game, modAZip, new ModImportMetadata(
    Name: "Cyber Engine Tweaks", Author: "yamashi", Version: "1.0", NexusModId: 107, NexusGameId: 3333, NexusGameDomain: "cyberpunk2077"));
Check(okA && recA is not null, "Install Mod A failed: " + msgA);
Check(recA!.Enabled, "Mod A should be enabled");
Check(File.ReadAllText(originalDll) == "MOD_A_DLL", "Mod A should deploy unwrapped bin/x64/version.dll");
Check(File.Exists(Path.Combine(gameDir, "bin", "x64", "mod_a_only.txt")), "Mod A unique file should exist");
Check(!File.Exists(Path.Combine(sandbox.Root, "escape_attempt.txt")), "Zip-Slip file must not escape");
Console.WriteLine("PASS: Archive unwrap, Zip-Slip protection, and deployment");

// Build Mod B archive that preserves top-level known folder `bin` and conflicts on version.dll
var modBZip = Path.Combine(sandbox.Root, "ModB.zip");
CreateZip(modBZip, new Dictionary<string, string>
{
    ["bin/x64/version.dll"] = "MOD_B_DLL",
    ["bin/x64/mod_b_only.txt"] = "ONLY_B"
});
var (okB, recB, msgB) = GameLibraryModService.InstallFromArchive(game, modBZip, new ModImportMetadata(Name: "Mod B"));
Check(okB && recB is not null, "Install Mod B failed: " + msgB);
Check(File.ReadAllText(originalDll) == "MOD_B_DLL", "Mod B (higher priority) should overwrite version.dll");

var cfgAfterB = GameLibraryModService.LoadConfig(game.Id);
var conflicts = GameLibraryModService.DetectConflicts(game.Id, cfgAfterB);
Check(conflicts.ContainsKey(recA.Id) && conflicts.ContainsKey(recB!.Id), "Conflict between Mod A and Mod B must be detected");
Console.WriteLine("PASS: Multi-mod conflict detection & priority override");

// Move Mod A down (so Mod A becomes higher priority than Mod B)
var (okMove, moveMsg) = GameLibraryModService.MoveModOrder(game, recA.Id, +1);
Check(okMove, "MoveModOrder failed: " + moveMsg);
Check(File.ReadAllText(originalDll) == "MOD_A_DLL", "Reordering Mod A after Mod B should redeploy Mod A version.dll");
Console.WriteLine("PASS: Load-order reorder redeployment");

// Disable Mod A -> Mod B's version.dll must automatically take over!
var (okDisA, disAMsg) = GameLibraryModService.SetModEnabled(game, recA.Id, false);
Check(okDisA, "Disable Mod A failed: " + disAMsg);
Check(File.ReadAllText(originalDll) == "MOD_B_DLL", "Disabling Mod A should restore Mod B version.dll");
Check(!File.Exists(Path.Combine(gameDir, "bin", "x64", "mod_a_only.txt")), "Mod A unique file should be removed");
Console.WriteLine("PASS: Disabling higher-priority mod falls back to lower-priority mod");

// Disable Mod B -> Original game version.dll must be restored from backup!
var (okDisB, disBMsg) = GameLibraryModService.SetModEnabled(game, recB!.Id, false);
Check(okDisB, "Disable Mod B failed: " + disBMsg);
Check(File.ReadAllText(originalDll) == "ORIGINAL_GAME_BINARY", "Disabling all mods must restore original game file");
Check(!File.Exists(Path.Combine(gameDir, "bin", "x64", "mod_b_only.txt")), "Mod B unique file should be removed");
Console.WriteLine("PASS: Original game file restored after disabling all mods");

// Update TargetSubPath & re-enable
var (okSub, subMsg) = GameLibraryModService.UpdateModTargetSubPath(game, recB.Id, "custom_sub");
Check(okSub, "UpdateModTargetSubPath failed: " + subMsg);
var (okEnB, _) = GameLibraryModService.SetModEnabled(game, recB.Id, true);
Check(okEnB && File.Exists(Path.Combine(gameDir, "custom_sub", "bin", "x64", "version.dll")),
    "Mod B should deploy under custom_sub");

// Uninstall Mod B -> cleans deployed files & staging folder
var (okUnB, unBMsg) = GameLibraryModService.UninstallMod(game, recB!.Id);
Check(okUnB, "Uninstall Mod B failed: " + unBMsg);
Check(!File.Exists(Path.Combine(gameDir, "custom_sub", "bin", "x64", "version.dll")), "Uninstalled files must be removed");
Check(!Directory.Exists(Path.Combine(gameDir, "custom_sub")), "Empty directories created by mod must be cleaned");
Check(!Directory.Exists(GameLibraryModService.GetModStagingDir(game.Id, recB)), "Staging folder must be deleted on uninstall");
Console.WriteLine("PASS: SubPath deployment and clean uninstall");

// 4. Prerequisite status detection tests
var reqCfg = GameLibraryModService.LoadConfig(game.Id);
var reqMissing = new NexusModRequirement(999, "Some Unknown Lib", null, null, false);
Check(GameLibraryModService.CheckRequirementStatus(game, reqCfg, reqMissing).State == ModRequirementInstallState.Missing,
    "Uninstalled requirement should report Missing");

// recA has NexusModId=107 and is currently disabled
var reqDisabled = new NexusModRequirement(107, "Cyber Engine Tweaks", null, null, false);
Check(GameLibraryModService.CheckRequirementStatus(game, reqCfg, reqDisabled).State == ModRequirementInstallState.InstalledDisabled,
    "Disabled installed Nexus requirement should report InstalledDisabled");

// Enable recA -> should report InstalledEnabled
GameLibraryModService.SetModEnabled(game, recA.Id, true);
reqCfg = GameLibraryModService.LoadConfig(game.Id);
Check(GameLibraryModService.CheckRequirementStatus(game, reqCfg, reqDisabled).State == ModRequirementInstallState.InstalledEnabled,
    "Enabled installed Nexus requirement should report InstalledEnabled");

// External framework in game dir (BepInEx\core\BepInEx.dll) -> should report DetectedInGameDir
Directory.CreateDirectory(Path.Combine(gameDir, "BepInEx", "core"));
File.WriteAllText(Path.Combine(gameDir, "BepInEx", "core", "BepInEx.dll"), "bepinex");
var reqBep = new NexusModRequirement(null, "BepInEx", null, "https://example.com", true);
Check(GameLibraryModService.CheckRequirementStatus(game, reqCfg, reqBep).State == ModRequirementInstallState.DetectedInGameDir,
    "BepInEx present in game dir should report DetectedInGameDir");
Console.WriteLine("PASS: Prerequisite installation status detection");

// 5. Already-downloaded MOD & duplicate-download guard tests
var dlCfg = GameLibraryModService.LoadConfig(game.Id);
var matchedMods = GameLibraryModService.FindInstalledRecordsForNexusMod(dlCfg, "cyberpunk2077", 107);
Check(matchedMods.Count == 1 && matchedMods[0].Id == recA.Id, "Should match installed Nexus mod #107");
Check(GameLibraryModService.FindInstalledRecordsForNexusMod(dlCfg, "skyrimspecialedition", 107).Count == 0,
    "Different game domain must not false-match");
Check(GameLibraryModService.FindDownloadedRecordForFile(dlCfg, "cyberpunk2077", 107, 5001, "ModA-107-1-0-1700000000.zip", "1.0", 1) is not null,
    "Same filename/version main file should be detected as already downloaded");
Check(!GameLibraryModService.HasNewerNexusVersion(matchedMods, "1.0"), "Same remote version should not report update");
Check(GameLibraryModService.HasNewerNexusVersion(matchedMods, "2.0"), "Newer remote version should report update");

// Record with explicit FileId=7777
var modCZip = Path.Combine(sandbox.Root, "ModC.zip");
CreateZip(modCZip, new Dictionary<string, string> { ["bin/x64/mod_c.txt"] = "C" });
var (okC, recC, _) = GameLibraryModService.InstallFromArchive(game, modCZip, new ModImportMetadata(
    Name: "Mod C", Version: "1.5", NexusModId: 208, NexusFileId: 7777, NexusFileName: "ModC-1.5.zip", NexusGameDomain: "cyberpunk2077"));
Check(okC && recC is not null, "Install Mod C failed");
dlCfg = GameLibraryModService.LoadConfig(game.Id);
Check(GameLibraryModService.FindDownloadedRecordForFile(dlCfg, "cyberpunk2077", 208, 7777, "ModC-1.5.zip", "1.5", 1) is not null,
    "Exact FileId must be detected as already downloaded");
Check(GameLibraryModService.FindDownloadedRecordForFile(dlCfg, "cyberpunk2077", 208, 8888, "ModC-Optional.zip", "1.5", 3) is null,
    "Different optional FileId should remain downloadable");
Check(GameLibraryModService.FindDownloadedRecordForFile(dlCfg, "cyberpunk2077", 208, 9999, "ModC-2.0.zip", "2.0", 1) is null,
    "Newer version FileId should remain downloadable for update");
Console.WriteLine("PASS: Already-downloaded detection & duplicate-download guard");

// 6. Unreal Engine & BepInEx smart target subpath auto-routing tests
var ueGameDir = Path.Combine(sandbox.Root, "DragonSword");
Directory.CreateDirectory(Path.Combine(ueGameDir, "Engine", "Binaries"));
Directory.CreateDirectory(Path.Combine(ueGameDir, "DS", "Content", "Paks"));
Directory.CreateDirectory(Path.Combine(ueGameDir, "DS", "Binaries", "Win64"));
var ueGame = new GameLibraryEntry
{
    Id = Guid.NewGuid(),
    Name = "DragonSword : Awakening",
    DisplayName = "龙之剑:觉醒",
    InstallDirectory = ueGameDir
};

// 6a. Loose .pak -> DS\Content\Paks\~mods
var uePakZip = Path.Combine(sandbox.Root, "FreeFlight.zip");
CreateZip(uePakZip, new Dictionary<string, string> { ["DS_AllMountsFreeFlight_P.pak"] = "UE_PAK" });
var (okUe1, recUe1, msgUe1) = GameLibraryModService.InstallFromArchive(ueGame, uePakZip, new ModImportMetadata(Name: "Free Flight"));
Check(okUe1 && recUe1 is not null, "UE loose pak install failed: " + msgUe1);
Check(recUe1!.TargetSubPath == Path.Combine("DS", "Content", "Paks", "~mods"), $"Unexpected UE pak subpath: {recUe1.TargetSubPath}");
Check(File.Exists(Path.Combine(ueGameDir, "DS", "Content", "Paks", "~mods", "DS_AllMountsFreeFlight_P.pak")),
    "Loose UE .pak must deploy into DS\\Content\\Paks\\~mods");
Check(!File.Exists(Path.Combine(ueGameDir, "DS_AllMountsFreeFlight_P.pak")), "Must not deploy to game root");

// 6b. Archive already containing ~mods\ -> DS\Content\Paks (no ~mods\~mods nesting)
var ueTildeZip = Path.Combine(sandbox.Root, "NoBlur.zip");
CreateZip(ueTildeZip, new Dictionary<string, string> { ["~mods/NoBlur_P.pak"] = "UE_PAK_2" });
var (okUe2, recUe2, _) = GameLibraryModService.InstallFromArchive(ueGame, ueTildeZip, new ModImportMetadata(Name: "No Blur"));
Check(okUe2 && recUe2!.TargetSubPath == Path.Combine("DS", "Content", "Paks"), $"Unexpected ~mods subpath: {recUe2?.TargetSubPath}");
Check(File.Exists(Path.Combine(ueGameDir, "DS", "Content", "Paks", "~mods", "NoBlur_P.pak")),
    "~mods archive must land in DS\\Content\\Paks\\~mods without nesting");

// 6c. Archive with full DS\Content\Paks\~mods\ path
var ueFullZip = Path.Combine(sandbox.Root, "InfStamina.zip");
CreateZip(ueFullZip, new Dictionary<string, string> { ["DS/Content/Paks/~mods/InfStamina_P.pak"] = "UE_PAK_3" });
var (okUe3, recUe3, _) = GameLibraryModService.InstallFromArchive(ueGame, ueFullZip, new ModImportMetadata(Name: "Inf Stamina"));
Check(okUe3 && File.Exists(Path.Combine(ueGameDir, "DS", "Content", "Paks", "~mods", "InfStamina_P.pak")),
    "Full UE path archive must land in DS\\Content\\Paks\\~mods");

// 6d. BepInEx loose plugin .dll -> BepInEx\plugins
var bepGameDir = Path.Combine(sandbox.Root, "Valheim");
Directory.CreateDirectory(Path.Combine(bepGameDir, "BepInEx", "plugins"));
var bepGame = new GameLibraryEntry { Id = Guid.NewGuid(), Name = "Valheim", DisplayName = "Valheim", InstallDirectory = bepGameDir };
var bepPluginZip = Path.Combine(sandbox.Root, "QuickStack.zip");
CreateZip(bepPluginZip, new Dictionary<string, string> { ["QuickStack.dll"] = "DLL" });
var (okBep, recBep, _) = GameLibraryModService.InstallFromArchive(bepGame, bepPluginZip, new ModImportMetadata(Name: "QuickStack"));
Check(okBep && recBep!.TargetSubPath == Path.Combine("BepInEx", "plugins"), $"Unexpected BepInEx subpath: {recBep?.TargetSubPath}");
Check(File.Exists(Path.Combine(bepGameDir, "BepInEx", "plugins", "QuickStack.dll")),
    "Loose BepInEx plugin dll must deploy into BepInEx\\plugins");
Console.WriteLine("PASS: Unreal Engine & BepInEx smart MOD path auto-routing");

// 7. Description path extraction + local directory cross-validation + anti-nesting tests
var ueCfg = GameLibraryModService.LoadConfig(ueGame.Id);

// 7a. Real Dragon Sword BBCode/cleaned description
var realDragonSwordDesc = NexusModsClient.CleanModDescription(
    "[b]Installation instructions[/b]<br />Extract to:[code]DragonSword Awakening&#92;DS&#92;Content&#92;Paks&#92;~mods[/code]Restart the game.");
var descHint1 = GameLibraryModService.TryInferSubPathFromDescription(ueGame, ueCfg, realDragonSwordDesc);
Check(descHint1 is not null && descHint1.FromDescription
      && descHint1.RelativeSubPath == Path.Combine("DS", "Content", "Paks", "~mods"),
      $"Dragon Sword description path mismatch: {descHint1?.RelativeSubPath}");

// 7b. Full Steam path + uninstall distractor path (must prefer install path!)
var multiPathDesc = """
    Uninstall: delete files in DragonSword Awakening\DS\Binaries\Win64\old_backup
    Installation: Extract the archive into C:\Program Files (x86)\Steam\steamapps\common\DragonSword Awakening\DS\Content\Paks\~mods\
    More info: https://www.nexusmods.com/dragonswordawakening/mods/32
    """;
var descHint2 = GameLibraryModService.TryInferSubPathFromDescription(ueGame, ueCfg, multiPathDesc);
Check(descHint2 is not null && descHint2.RelativeSubPath == Path.Combine("DS", "Content", "Paks", "~mods"),
    $"Multi-path scoring failed: {descHint2?.RelativeSubPath}");

// 7c. Non-existent bogus paths & URLs must NOT false-match
var bogusDesc = "Visit https://example.com/foo/bar/baz or extract to TotallyFakeDir/SubDir/NotReal";
Check(GameLibraryModService.TryInferSubPathFromDescription(ueGame, ueCfg, bogusDesc) is null,
    "Non-existent paths and URLs must be ignored");

// 7d. Archive alignment deduplication (desc says DS\Content\Paks\~mods, archive already has ~mods\test_P.pak -> DS\Content\Paks)
var aligned = GameLibraryModService.AlignTargetSubPathWithArchiveFiles(
    Path.Combine("DS", "Content", "Paks", "~mods"),
    [Path.Combine("~mods", "test_P.pak")]);
Check(aligned == Path.Combine("DS", "Content", "Paks"), $"Deduplication alignment failed: {aligned}");

// 7e. End-to-end install using DescriptionHint on a custom non-UE game directory!
var customGameDir = Path.Combine(sandbox.Root, "CustomEngineGame");
Directory.CreateDirectory(Path.Combine(customGameDir, "GameData", "UserContent"));
var customGame = new GameLibraryEntry { Id = Guid.NewGuid(), Name = "CustomGame", DisplayName = "CustomGame", InstallDirectory = customGameDir };
var customModZip = Path.Combine(sandbox.Root, "CustomMod.zip");
CreateZip(customModZip, new Dictionary<string, string> { ["my_custom_mod.bin"] = "DATA" });
var (okCust, recCust, msgCust) = GameLibraryModService.InstallFromArchive(customGame, customModZip, new ModImportMetadata(
    Name: "Custom Mod",
    DescriptionHint: "安装说明：请解压到 CustomGame\\GameData\\UserContent\\mods 文件夹中"));
Check(okCust && recCust is not null, "Custom game desc-hint install failed: " + msgCust);
Check(recCust!.TargetSubPath == Path.Combine("GameData", "UserContent", "mods"), $"Unexpected custom subpath: {recCust.TargetSubPath}");
Check(File.Exists(Path.Combine(customGameDir, "GameData", "UserContent", "mods", "my_custom_mod.bin")),
    "Custom game mod must deploy using description-extracted path");

// 7f. Cyberpunk 2077 (REDengine) & Capcom RE Engine fallback tests
var cpDir = Path.Combine(sandbox.Root, "Cyberpunk");
Directory.CreateDirectory(Path.Combine(cpDir, "archive", "pc", "content"));
var cpGame = new GameLibraryEntry { Id = Guid.NewGuid(), Name = "Cyberpunk 2077", DisplayName = "Cyberpunk 2077", InstallDirectory = cpDir };
var cpCfg = GameLibraryModService.LoadConfig(cpGame.Id);
Check(GameLibraryModService.InferSmartTargetSubPath(cpGame, cpCfg, ["cool_car.archive"]) == Path.Combine("archive", "pc", "mod"),
    "Cyberpunk .archive must route to archive\\pc\\mod");
Check(GameLibraryModService.InferSmartTargetSubPath(cpGame, cpCfg, ["better_hud.reds"]) == Path.Combine("r6", "scripts"),
    "Cyberpunk .reds must route to r6\\scripts");

var reDir = Path.Combine(sandbox.Root, "MHWilds");
Directory.CreateDirectory(Path.Combine(reDir, "reframework"));
var reGame = new GameLibraryEntry { Id = Guid.NewGuid(), Name = "MH Wilds", DisplayName = "MH Wilds", InstallDirectory = reDir };
var reCfg = GameLibraryModService.LoadConfig(reGame.Id);
Check(GameLibraryModService.InferSmartTargetSubPath(reGame, reCfg, ["dps_meter.lua"]) == Path.Combine("reframework", "autorun"),
    "RE Engine .lua must route to reframework\\autorun");
Console.WriteLine("PASS: Description path extraction, local validation, deduplication & multi-engine fallback");

// 8. Category facet parsing tests
using (var facetDoc = JsonDocument.Parse("""
    {
      "facetsData": {
        "categoryName": {
          "Animations": 692,
          "User Interface": 1506,
          "Models and Textures": 2400,
          "EmptyCat": 0,
          "Armour &amp; Clothing": 120
        }
      }
    }
    """))
{
    var facets = NexusModsClient.ParseCategoryFacets(facetDoc.RootElement);
    Check(facets.Count == 4, $"Expected 4 non-zero category facets, got {facets.Count}");
    Check(facets[0].Name == "Models and Textures" && facets[0].Count == 2400, "Highest count category must come first");
    Check(facets[1].Name == "User Interface" && facets[1].Count == 1506, "Second category mismatch");
    Check(facets[2].Name == "Animations" && facets[2].Count == 692, "Third category mismatch");
    Check(facets[3].Name == "Armour & Clothing" && facets[3].Count == 120, "HTML entities in category name should be decoded");
}

using (var strFacetDoc = JsonDocument.Parse("""{"facetsData":"{\"categoryName\":{\"Textures\":320,\"Gameplay\":500}}"}"""))
{
    var facets = NexusModsClient.ParseCategoryFacets(strFacetDoc.RootElement);
    Check(facets.Count == 2 && facets[0].Name == "Gameplay" && facets[1].Name == "Textures",
        "String-encoded facetsData must also parse cleanly");
}
Console.WriteLine("PASS: Nexus category facet parsing");

Console.WriteLine("ALL MOD MANAGER TESTS PASSED!");

static void CreateZip(string zipPath, Dictionary<string, string> entries)
{
    using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
    foreach (var (name, content) in entries)
    {
        var entry = zip.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
    }
}

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception("ASSERT FAILED: " + message);
}

sealed class TempSandbox : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("GameLocker-ModTest-").FullName;
    public string DataDir => Path.Combine(Root, "AppData");
    public void Dispose()
    {
        GameLibraryModService.DataRoot = "";
        try { Directory.Delete(Root, recursive: true); } catch { }
    }
}
