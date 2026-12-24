using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using GameLocker.Models;
using Microsoft.Win32;

namespace GameLocker.Services;

internal static partial class GameLibraryImport
{
    private static readonly HashSet<string> GenericSubdirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "bin32", "bin64", "binaries", "win", "win32", "win64", "windows", "wingdk",
        "x64", "x86", "amd64", "ia32", "game", "games", "client", "engine", "launcher",
        "content", "release", "retail", "shipping", "data", "pc", "dx11", "dx12", "vulkan",
        "vk", "build", "dist", "app", "application", "program", "exe", "start", "run",
        "runtime", "redist", "launcher_data", "game_data", "windowsnoeditor", "win64-shipping"
    };

    private static readonly HashSet<string> GenericRootDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "desktop", "downloads", "documents", "users", "public", "program files", "program files (x86)",
        "programdata", "windows", "system32", "syswow64", "appdata", "local", "roaming", "temp",
        "games", "game", "game files", "pc games", "steam", "steamapps", "common", "epic games",
        "gog games", "gog galaxy", "xboxgames", "ea games", "origin games", "ubisoft game launcher",
        "wegameapps", "rail_apps", "battle.net", "riot games", "riot client", "hoyoplay",
        "mihoyo launcher", "kuro launcher", "krlauncher", "rockstar games launcher",
        "epic games launcher", "wegame", "单机游戏", "游戏", "游戏库",
        "软件", "桌面", "下载", "文档", "我的文档", "收藏"
    };

    private static readonly HashSet<string> GenericExeOrProductNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "game", "client", "launcher", "shipping", "main", "app", "application", "start", "play",
        "run", "setup", "install", "bootstrap", "bootstrappackagedgame", "unreal", "unrealengine",
        "unreal engine", "unity", "unityplayer", "unity player", "godot", "godot engine",
        "cryengine", "electron", "nwjs", "nw.js", "cef", "chromium", "python", "java",
        "microsoft", "windows", "win64", "win32", "x64", "x86", "retail", "release", "debug",
        "development", "test", "myproject", "project", "ue4", "ue5", "start_protected_game",
        "easyanticheat", "eac_launcher", "loader", "stub", "wrapper", "bin", "binary"
    };

    /// <summary>常见缩写 / 引擎代号可执行文件名到标准游戏全称的本地映射表（离线即时生效，在线再由 Steam 补齐官方中文名）。</summary>
    private static readonly Dictionary<string, string> KnownExecutableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["b1"] = "Black Myth: Wukong",
        ["wukong"] = "Black Myth: Wukong",
        ["bm_wukong"] = "Black Myth: Wukong",
        ["rdr2"] = "Red Dead Redemption 2",
        ["playrdr2"] = "Red Dead Redemption 2",
        ["gta5"] = "Grand Theft Auto V",
        ["gtav"] = "Grand Theft Auto V",
        ["playgtav"] = "Grand Theft Auto V",
        ["gta_sa"] = "Grand Theft Auto: San Andreas",
        ["mhw"] = "Monster Hunter: World",
        ["mhworld"] = "Monster Hunter: World",
        ["monsterhunterworld"] = "Monster Hunter: World",
        ["mhr"] = "Monster Hunter Rise",
        ["mhrise"] = "Monster Hunter Rise",
        ["monsterhunterrise"] = "Monster Hunter Rise",
        ["mhws"] = "Monster Hunter Wilds",
        ["mhwilds"] = "Monster Hunter Wilds",
        ["monsterhunterwilds"] = "Monster Hunter Wilds",
        ["bg3"] = "Baldur's Gate 3",
        ["p5r"] = "Persona 5 Royal",
        ["persona5r"] = "Persona 5 Royal",
        ["p3r"] = "Persona 3 Reload",
        ["p4g"] = "Persona 4 Golden",
        ["re2"] = "Resident Evil 2",
        ["re3"] = "Resident Evil 3",
        ["re4"] = "Resident Evil 4",
        ["re7"] = "Resident Evil 7 Biohazard",
        ["re8"] = "Resident Evil Village",
        ["ff7r"] = "Final Fantasy VII Remake",
        ["ff7remake"] = "Final Fantasy VII Remake",
        ["ff7rebirth"] = "Final Fantasy VII Rebirth",
        ["ff16"] = "Final Fantasy XVI",
        ["ffxvi"] = "Final Fantasy XVI",
        ["ds3"] = "Dark Souls III",
        ["darksoulsiii"] = "Dark Souls III",
        ["dmc5"] = "Devil May Cry 5",
        ["devilmaycry5"] = "Devil May Cry 5",
        ["ac6"] = "Armored Core VI Fires of Rubicon",
        ["armoredcore6"] = "Armored Core VI Fires of Rubicon",
        ["cp2077"] = "Cyberpunk 2077",
        ["cyberpunk2077"] = "Cyberpunk 2077",
        ["witcher3"] = "The Witcher 3: Wild Hunt",
        ["eldenring"] = "ELDEN RING",
        ["sekiro"] = "Sekiro: Shadows Die Twice",
        ["hollow_knight"] = "Hollow Knight",
        ["hollowknight"] = "Hollow Knight",
        ["silksong"] = "Hollow Knight: Silksong",
        ["stardewvalley"] = "Stardew Valley",
        ["palworld"] = "Palworld",
        ["helldivers2"] = "HELLDIVERS 2",
        ["gow"] = "God of War",
        ["gowr"] = "God of War Ragnarök",
        ["tlou"] = "The Last of Us Part I",
        ["tlou-i"] = "The Last of Us Part I",
        ["tlou-ii"] = "The Last of Us Part II",
        ["got"] = "Ghost of Tsushima",
        ["ghostoftsushima"] = "Ghost of Tsushima",
        ["hzd"] = "Horizon Zero Dawn",
        ["horizonzerodawn"] = "Horizon Zero Dawn",
        ["hfw"] = "Horizon Forbidden West",
        ["horizonforbiddenwest"] = "Horizon Forbidden West",
        ["cs2"] = "Counter-Strike 2",
        ["dota2"] = "Dota 2",
        ["hsr"] = "Honkai: Star Rail",
        ["starrail"] = "Honkai: Star Rail",
        ["zzz"] = "Zenless Zone Zero",
        ["zenlesszonezero"] = "Zenless Zone Zero",
        ["yuanshen"] = "Genshin Impact",
        ["genshinimpact"] = "Genshin Impact",
        ["naraka"] = "NARAKA: BLADEPOINT",
        ["narakabladepoint"] = "NARAKA: BLADEPOINT",
        ["fh4"] = "Forza Horizon 4",
        ["forzahorizon4"] = "Forza Horizon 4",
        ["fh5"] = "Forza Horizon 5",
        ["forzahorizon5"] = "Forza Horizon 5",
        ["nierautomata"] = "NieR:Automata",
        ["hades2"] = "Hades II",
        ["hadesii"] = "Hades II",
        ["kcd2"] = "Kingdom Come: Deliverance II",
        ["liesofp"] = "Lies of P",
        ["lop"] = "Lies of P",
        ["stellarblade"] = "Stellar Blade",
        ["ittakestwo"] = "It Takes Two",
        ["splitfiction"] = "Split Fiction",
        ["sandfall"] = "Clair Obscur: Expedition 33",
        ["expedition33"] = "Clair Obscur: Expedition 33",
        ["aw2"] = "Alan Wake 2",
        ["alanwake2"] = "Alan Wake 2",
        ["sh2"] = "SILENT HILL 2",
        ["mgsvtpp"] = "METAL GEAR SOLID V: THE PHANTOM PAIN",
        ["sottr"] = "Shadow of the Tomb Raider",
        ["rottr"] = "Rise of the Tomb Raider",
        ["civ6"] = "Sid Meier's Civilization VI",
        ["civilizationvi"] = "Sid Meier's Civilization VI",
        ["civ7"] = "Sid Meier's Civilization VII",
        ["skyrimse"] = "The Elder Scrolls V: Skyrim Special Edition",
        ["fallout4"] = "Fallout 4",
        ["starfield"] = "Starfield",
        ["hogwartslegacy"] = "Hogwarts Legacy",
        ["deathstranding"] = "DEATH STRANDING",
        ["detroitbecomehuman"] = "Detroit: Become Human",
        ["dyinglight2"] = "Dying Light 2 Stay Human",
        ["deadisland2"] = "Dead Island 2",
        ["metroexodus"] = "Metro Exodus",
        ["nioh2"] = "Nioh 2",
        ["wolong"] = "Wo Long: Fallen Dynasty",
        ["riseoftheronin"] = "Rise of the Ronin",
        ["khazan"] = "The First Berserker: Khazan",
        ["stalker2"] = "S.T.A.L.K.E.R. 2: Heart of Chornobyl",
        ["poe2"] = "Path of Exile 2",
        ["pathofexile2"] = "Path of Exile 2",
        ["vrising"] = "V Rising",
        ["deadcells"] = "Dead Cells",
        ["oriwotw"] = "Ori and the Will of the Wisps",
        ["oride"] = "Ori and the Blind Forest",
        ["r5apex"] = "Apex Legends",
        ["swjs"] = "STAR WARS Jedi: Survivor",
        ["jedifallenorder"] = "STAR WARS Jedi: Fallen Order",
        ["bg3_dx11"] = "Baldur's Gate 3",
        ["skyrim"] = "The Elder Scrolls V: Skyrim",
        ["falloutnv"] = "Fallout: New Vegas",
        ["x6game"] = "Infinity Nikki",
        ["gf2_exilium"] = "GIRLS' FRONTLINE 2: EXILIUM",
        ["snowbreak"] = "Snowbreak: Containment Zone",
        ["wutheringwaves"] = "Wuthering Waves",
        ["鸣潮"] = "Wuthering Waves",
        ["原神"] = "Genshin Impact",
        ["崩坏星穹铁道"] = "Honkai: Star Rail",
        ["绝区零"] = "Zenless Zone Zero",
        ["无限暖暖"] = "Infinity Nikki"
    };

    private static readonly string[] LauncherFileNameTokens =
    [
        "launcher", "prelauncher", "gamelauncher", "bootstrap", "bootstrapper",
        "start_protected_game", "eac_launcher", "dowser", "patcher", "updater",
        "playgtav", "playrdr2", "krlauncher", "kr_starter", "mihoyolauncher", "redprelauncher",
        "larilauncher", "launcherpatcher", "startgame", "run_game", "hoyoplay",
        "ealauncher", "eadesktop", "ubisoftconnect", "riotclient", "nikkilauncher", "glauncher"
    ];

    private static readonly string[] AuxiliaryFileNameTokens =
    [
        "crashhandler", "crashreport", "crashpad", "unins", "uninstall", "setup",
        "vcredist", "vc_redist", "dxsetup", "ue4prereq", "ueprereq", "redist",
        "easyanticheat", "battleye", "beclient", "beservice", "cefprocess",
        "webhelper", "zfgamebrowser", "qtwebengineprocess", "modmanager",
        "dedicatedserver", "benchmark"
    ];

    private static readonly HashSet<string> SkippedScanDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "redist", "_commonredist", "commonredist", "directx", "dotnet", "support",
        "installers", "easyanticheat", "easyanticheat_eos", "battleye", "thirdparty",
        "crashreportclient", "prereq", "prerequisites", "logs", "cache", "temp", "update", "updates"
    };

    /// <summary>判断可执行文件是否是启动器/引导程序/反作弊包装壳，而非游戏本体。</summary>
    internal static bool IsLauncherExecutable(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        var stem = Path.GetFileNameWithoutExtension(exePath).Trim();
        if (stem.Length == 0) return false;
        var lower = stem.ToLowerInvariant();
        if (lower is "launcher" or "start" or "run" or "play" or "hyp" or "loader" or "stub" or "wrapper" or "dowser")
            return true;
        foreach (var token in LauncherFileNameTokens)
            if (lower.Contains(token, StringComparison.Ordinal)) return true;

        // PE 元数据明确声明为启动器/引导程序时也视为启动器（已知游戏本体除外）
        if (TryMapKnownExecutable(stem) is not null) return false;
        try
        {
            if (File.Exists(exePath))
            {
                var info = FileVersionInfo.GetVersionInfo(exePath);
                foreach (var field in new[] { info.ProductName, info.FileDescription })
                {
                    if (string.IsNullOrWhiteSpace(field)) continue;
                    if (field.Contains("Launcher", StringComparison.OrdinalIgnoreCase)
                        || field.Contains("Prelauncher", StringComparison.OrdinalIgnoreCase)
                        || field.Contains("BootstrapPackagedGame", StringComparison.OrdinalIgnoreCase)
                        || field.Contains("HoYoPlay", StringComparison.OrdinalIgnoreCase)
                        || field.Contains("EasyAntiCheat", StringComparison.OrdinalIgnoreCase)
                        || field.Contains("启动器", StringComparison.Ordinal))
                        return true;
                }
            }
        }
        catch { }
        return false;
    }

    internal static bool IsAuxiliaryExecutable(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        var lower = Path.GetFileNameWithoutExtension(exePath).Trim().ToLowerInvariant();
        if (lower.Length == 0) return false;
        foreach (var token in AuxiliaryFileNameTokens)
            if (lower.Contains(token, StringComparison.Ordinal)) return true;
        return false;
    }

    private static readonly Dictionary<string, (string CanonicalName, string[] ExpectedExes)> HoYoPlayBizMap =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["hk4e_cn"] = ("Genshin Impact", ["YuanShen.exe"]),
            ["hk4e_bilibili"] = ("Genshin Impact", ["YuanShen.exe"]),
            ["hk4e_global"] = ("Genshin Impact", ["GenshinImpact.exe", "YuanShen.exe"]),
            ["hkrpg_cn"] = ("Honkai: Star Rail", ["StarRail.exe"]),
            ["hkrpg_global"] = ("Honkai: Star Rail", ["StarRail.exe"]),
            ["nap_cn"] = ("Zenless Zone Zero", ["ZenlessZoneZero.exe"]),
            ["nap_global"] = ("Zenless Zone Zero", ["ZenlessZoneZero.exe"]),
            ["bh3_cn"] = ("Honkai Impact 3rd", ["BH3.exe"]),
            ["bh3_global"] = ("Honkai Impact 3rd", ["BH3.exe"])
        };

    /// <summary>
    /// 穿透启动器目录寻找真实游戏主程序与安装根目录：
    /// 1) 优先解析 HoYoPlay（米哈游启动器）的 --game=&lt;biz&gt; 参数与注册表/同目录 games 映射；
    /// 2) 再读启动器同目录的 config.ini / config.json（支持米哈游/库洛鸣潮等跨目录配置）；
    /// 3) 最后在游戏根目录下按引擎特征（已知游戏名、Unity *_Data、Unreal Shipping、bin/Game 子目录、文件体积）评分挑选真实主程序。
    /// </summary>
    internal static (string Executable, string? InstallDirectory)? TryFindRealGameExecutable(
        string? launcherExePath,
        string? arguments = null)
    {
        if (string.IsNullOrWhiteSpace(launcherExePath) || !File.Exists(launcherExePath)) return null;
        var fullLauncher = Path.GetFullPath(launcherExePath);

        if (ExtractHoYoPlayBiz(arguments) is { } biz)
            return TryResolveHoYoPlayTarget(fullLauncher, biz);

        if (TryResolveLauncherConfigTarget(fullLauncher) is { } configured)
            return configured;

        var root = TryResolveGameInstallRoot(fullLauncher);
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return null;

        var best = FindBestGameExecutableInDirectory(root, excludeExe: fullLauncher);
        return best is not null ? (best, root) : null;
    }

    /// <summary>
    /// 识别虚幻引擎根目录引导壳（如 鸣潮 Wuthering Waves.exe、黑神话 b1.exe、无限暖暖 X6Game.exe），
    /// 返回其真实主进程 &lt;Sub&gt;\Binaries\Win64\*-Win64-Shipping.exe。
    /// </summary>
    internal static string? TryFindUnrealShippingBinary(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return null;
        var stem = Path.GetFileNameWithoutExtension(exePath);
        if (stem.EndsWith("-Win64-Shipping", StringComparison.OrdinalIgnoreCase)
            || stem.EndsWith("-WinGDK-Shipping", StringComparison.OrdinalIgnoreCase))
            return null;

        var dir = Path.GetDirectoryName(Path.GetFullPath(exePath));
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return null;
        if (dir.Contains("Binaries\\Win64", StringComparison.OrdinalIgnoreCase)
            || dir.Contains("Binaries\\WinGDK", StringComparison.OrdinalIgnoreCase))
            return null;

        string? best = null;
        long bestLen = -1;
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                var leaf = Path.GetFileName(sub);
                if (string.IsNullOrWhiteSpace(leaf)
                    || leaf.Equals("Engine", StringComparison.OrdinalIgnoreCase)
                    || SkippedScanDirectories.Contains(leaf))
                    continue;
                foreach (var platform in new[] { "Win64", "WinGDK" })
                {
                    var binDir = Path.Combine(sub, "Binaries", platform);
                    if (!Directory.Exists(binDir)) continue;
                    foreach (var candidate in Directory.EnumerateFiles(binDir, "*-Shipping.exe"))
                    {
                        if (IsAuxiliaryExecutable(candidate) || IsLauncherExecutable(candidate)) continue;
                        var len = 0L;
                        try { len = new FileInfo(candidate).Length; } catch { }
                        if (best is null || len > bestLen)
                        {
                            best = Path.GetFullPath(candidate);
                            bestLen = len;
                        }
                    }
                }
            }
        }
        catch { }
        return best;
    }

    private static string? ExtractHoYoPlayBiz(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments)) return null;
        var match = HoYoPlayGameArg().Match(arguments);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }

    private static string? TryMapHoYoPlayBizName(string? arguments) =>
        ExtractHoYoPlayBiz(arguments) is { } biz && HoYoPlayBizMap.TryGetValue(biz, out var info)
            ? info.CanonicalName
            : null;

    private static (string Executable, string? InstallDirectory)? TryResolveHoYoPlayTarget(string launcherExePath, string biz)
    {
        var expectedExes = HoYoPlayBizMap.TryGetValue(biz, out var info)
            ? info.ExpectedExes
            : [];

        // 1) 先查该 HoYoPlay 启动器同目录下的默认 games 子目录（如 HoYoPlay\games\Genshin Impact Game\YuanShen.exe）
        var launcherDir = Path.GetDirectoryName(launcherExePath);
        if (!string.IsNullOrWhiteSpace(launcherDir) && expectedExes.Length > 0)
        {
            var gamesDir = Path.Combine(launcherDir, "games");
            if (Directory.Exists(gamesDir))
            {
                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(gamesDir))
                    {
                        foreach (var exeName in expectedExes)
                        {
                            var candidate = Path.Combine(sub, exeName);
                            if (File.Exists(candidate))
                                return (Path.GetFullPath(candidate), Path.GetFullPath(sub));
                        }
                    }
                }
                catch { }
            }
        }

        // 2) 再从 HoYoPlay 注册表读取该 biz 的跨盘/自定义游戏安装路径（HKCU\Software\miHoYo\HYP\* 与 Cognosphere\HYP\*）
        foreach (var rootSubKey in new[] { @"Software\miHoYo\HYP", @"Software\Cognosphere\HYP" })
        {
            try
            {
                using var hypRoot = Registry.CurrentUser.OpenSubKey(rootSubKey);
                if (hypRoot is null) continue;
                foreach (var versionName in hypRoot.GetSubKeyNames())
                {
                    using var bizKey = hypRoot.OpenSubKey($"{versionName}\\{biz}");
                    if (bizKey is null) continue;
                    var installPath = ReadRegistryPathString(bizKey.GetValue("GameInstallPath"));
                    if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath)) continue;
                    var fullInstall = Path.GetFullPath(installPath);
                    if (TryLocateExpectedExe(fullInstall, expectedExes, launcherExePath) is { } exe)
                        return (exe, fullInstall);
                }
            }
            catch { }
        }
        return null;
    }

    private static string? TryLocateExpectedExe(string installDir, string[] expectedExes, string excludeExe)
    {
        foreach (var exeName in expectedExes)
        {
            var direct = Path.Combine(installDir, exeName);
            if (File.Exists(direct)) return Path.GetFullPath(direct);
        }
        return FindBestGameExecutableInDirectory(installDir, excludeExe);
    }

    private static string? ReadRegistryPathString(object? value)
    {
        string? raw = value switch
        {
            string s => s,
            byte[] bytes => System.Text.Encoding.UTF8.GetString(bytes).TrimEnd('\0'),
            _ => null
        };
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return raw.Trim().Trim('"').Replace('/', '\\');
    }

    private static (string Executable, string? InstallDirectory)? TryResolveLauncherConfigTarget(string launcherExePath)
    {
        var dir = Path.GetDirectoryName(launcherExePath);
        if (string.IsNullOrWhiteSpace(dir)) return null;

        // 1) 米哈游 / HoYoPlay / 常见国产启动器 config.ini（game_install_path + game_start_name）
        foreach (var iniPath in new[] { Path.Combine(dir, "config.ini"), Path.Combine(dir, "launcher.ini") })
        {
            if (!File.Exists(iniPath)) continue;
            try
            {
                string? installPath = null;
                string? startName = null;
                foreach (var line in File.ReadLines(iniPath).Take(120))
                {
                    var trimmed = line.Trim();
                    var eq = trimmed.IndexOf('=');
                    if (eq <= 0) continue;
                    var key = trimmed[..eq].Trim();
                    var val = trimmed[(eq + 1)..].Trim().Trim('"');
                    if (val.Length == 0) continue;
                    if (key.Equals("game_install_path", StringComparison.OrdinalIgnoreCase)
                        || key.Equals("install_path", StringComparison.OrdinalIgnoreCase))
                        installPath = val.Replace('/', '\\');
                    else if (key.Equals("game_start_name", StringComparison.OrdinalIgnoreCase)
                        || key.Equals("game_exe", StringComparison.OrdinalIgnoreCase))
                        startName = val;
                }
                if (!string.IsNullOrWhiteSpace(installPath) && Directory.Exists(installPath))
                {
                    var fullInstall = Path.GetFullPath(installPath);
                    if (!string.IsNullOrWhiteSpace(startName))
                    {
                        var direct = Path.Combine(fullInstall, startName);
                        if (File.Exists(direct) && !IsLauncherExecutable(direct))
                            return (Path.GetFullPath(direct), fullInstall);
                    }
                    var found = FindBestGameExecutableInDirectory(fullInstall, excludeExe: launcherExePath);
                    if (found is not null) return (found, fullInstall);
                }
            }
            catch { }
        }

        // 2) JSON 启动器配置（库洛鸣潮 / 战双 / 无限暖暖等）
        foreach (var jsonName in new[] { "config.json", "launcher_config.json", "kr_launcher.json", "kr_starter_game.json", "settings.json" })
        {
            var jsonPath = Path.Combine(dir, jsonName);
            if (!File.Exists(jsonPath)) continue;
            try
            {
                if (new FileInfo(jsonPath).Length > 512 * 1024) continue;
                using var doc = JsonDocument.Parse(File.ReadAllBytes(jsonPath));
                var candidateDir = FindJsonPathProperty(doc.RootElement, 0);
                if (!string.IsNullOrWhiteSpace(candidateDir) && Directory.Exists(candidateDir))
                {
                    var fullInstall = Path.GetFullPath(candidateDir);
                    var found = FindBestGameExecutableInDirectory(fullInstall, excludeExe: launcherExePath);
                    if (found is not null) return (found, fullInstall);
                }
            }
            catch { }
        }
        return null;
    }

    private static string? FindJsonPathProperty(JsonElement element, int depth)
    {
        if (depth > 4) return null;
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in element.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String
                    && (prop.Name.Equals("game_install_path", StringComparison.OrdinalIgnoreCase)
                        || prop.Name.Equals("gameInstallPath", StringComparison.OrdinalIgnoreCase)
                        || prop.Name.Equals("installPath", StringComparison.OrdinalIgnoreCase)
                        || prop.Name.Equals("gamePath", StringComparison.OrdinalIgnoreCase)
                        || prop.Name.Equals("gameRootPath", StringComparison.OrdinalIgnoreCase)))
                {
                    var val = prop.Value.GetString()?.Trim().Replace('/', '\\');
                    if (!string.IsNullOrWhiteSpace(val) && Path.IsPathFullyQualified(val) && Directory.Exists(val))
                        return val;
                }
                if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                {
                    var nested = FindJsonPathProperty(prop.Value, depth + 1);
                    if (nested is not null) return nested;
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray().Take(16))
            {
                var nested = FindJsonPathProperty(item, depth + 1);
                if (nested is not null) return nested;
            }
        }
        return null;
    }

    internal static string? TryResolveGameInstallRoot(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return null;
        try
        {
            var dir = Directory.Exists(exePath) ? Path.GetFullPath(exePath) : Path.GetDirectoryName(Path.GetFullPath(exePath));
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return null;
            var cursor = dir;
            for (var depth = 0; depth < 4 && !string.IsNullOrWhiteSpace(cursor); depth++)
            {
                var root = Path.GetPathRoot(cursor);
                if (string.Equals(cursor.TrimEnd('\\', '/'), root?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    return null;
                var leaf = Path.GetFileName(cursor.TrimEnd('\\', '/'));
                if (string.IsNullOrWhiteSpace(leaf) || GenericRootDirectories.Contains(leaf))
                    return null;
                if (!GenericSubdirectories.Contains(leaf))
                    return cursor;
                cursor = Path.GetDirectoryName(cursor);
            }
        }
        catch { }
        return null;
    }

    private static string? FindBestGameExecutableInDirectory(string rootDir, string? excludeExe)
    {
        string? bestPath = null;
        var bestScore = int.MinValue;
        var scanned = 0;

        void Scan(string dir, int depth)
        {
            if (depth > 4 || scanned >= 250) return;
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*.exe"))
                {
                    if (++scanned > 250) return;
                    var full = Path.GetFullPath(file);
                    if (excludeExe is not null && string.Equals(full, excludeExe, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (IsAuxiliaryExecutable(full) || IsLauncherExecutable(full))
                        continue;
                    var score = ScoreGameExecutableCandidate(full, rootDir, depth);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestPath = full;
                    }
                }
                if (depth == 4) return;
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    var leaf = Path.GetFileName(sub);
                    if (string.IsNullOrWhiteSpace(leaf) || leaf[0] == '.' || SkippedScanDirectories.Contains(leaf))
                        continue;
                    Scan(sub, depth + 1);
                }
            }
            catch { }
        }

        Scan(rootDir, 0);
        return bestScore >= 20 ? bestPath : null;
    }

    private static int ScoreGameExecutableCandidate(string exePath, string rootDir, int depth)
    {
        var score = 0;
        var stem = Path.GetFileNameWithoutExtension(exePath);
        var stripped = StripExecutableSuffixes(stem);
        var lower = stem.ToLowerInvariant();
        var dir = Path.GetDirectoryName(exePath) ?? "";

        if (TryMapKnownExecutable(stem) is not null || TryMapKnownExecutable(stripped) is not null)
            score += 120;

        // Unity 游戏：<Name>_Data 目录或 UnityPlayer.dll
        if (Directory.Exists(Path.Combine(dir, stem + "_Data")) || File.Exists(Path.Combine(dir, "UnityPlayer.dll")))
            score += 85;

        // Unreal Engine Shipping 主程序（实际渲染与游戏逻辑进程，优先于根目录小引导壳）
        if (lower.EndsWith("-win64-shipping", StringComparison.Ordinal)
            || lower.EndsWith("-wingdk-shipping", StringComparison.Ordinal))
            score += 150;
        else if (TryFindUnrealShippingBinary(exePath) is not null)
            score -= 120;

        // 位于常见游戏子目录结构下（如 Genshin Impact Game\、bin\x64\、Binaries\Win64\）
        var rel = Path.GetRelativePath(rootDir, dir);
        if (rel.Contains("Binaries\\Win64", StringComparison.OrdinalIgnoreCase)
            || rel.Contains("bin\\x64", StringComparison.OrdinalIgnoreCase)
            || rel.Contains("bin64", StringComparison.OrdinalIgnoreCase)
            || rel.Contains(" Game", StringComparison.OrdinalIgnoreCase)
            || rel.Equals("Game", StringComparison.OrdinalIgnoreCase))
            score += 45;

        // 同目录存在游戏引擎/平台 SDK 依赖
        if (File.Exists(Path.Combine(dir, "steam_api64.dll"))
            || File.Exists(Path.Combine(dir, "steam_api.dll"))
            || File.Exists(Path.Combine(dir, "GameAssembly.dll"))
            || File.Exists(Path.Combine(dir, "EOSSDK-Win64-Shipping.dll")))
            score += 25;

        // 真实游戏主程序体积通常大于小工具/包装壳
        try
        {
            var len = new FileInfo(exePath).Length;
            if (len >= 10 * 1024 * 1024) score += 35;
            else if (len >= 2 * 1024 * 1024) score += 18;
            else if (len < 512 * 1024) score -= 15;
        }
        catch { }

        if (lower.Contains("config", StringComparison.Ordinal)
            || lower.Contains("setting", StringComparison.Ordinal)
            || lower.Contains("server", StringComparison.Ordinal)
            || lower.Contains("editor", StringComparison.Ordinal)
            || lower.Contains("tool", StringComparison.Ordinal)
            || lower.Contains("helper", StringComparison.Ordinal)
            || lower.Contains("diagnostic", StringComparison.Ordinal))
            score -= 60;

        // 深度越浅越优先作为同分决胜
        score -= depth * 2;
        return score;
    }

    internal static GameLibraryEntry? FromFile(string file)
    {
        if (!File.Exists(file)) return null;
        var path = Path.GetFullPath(file);
        var rawStem = Path.GetFileNameWithoutExtension(path);
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".exe":
            {
                var isLauncher = IsLauncherExecutable(path);
                var resolved = isLauncher
                    ? TryFindRealGameExecutable(path)
                    : TryFindUnrealShippingBinary(path) is { } shipping
                        ? (Executable: shipping, InstallDirectory: TryResolveGameInstallRoot(path))
                        : ((string Executable, string? InstallDirectory)?)null;
                var probeExe = resolved?.Executable ?? path;
                var installDir = resolved?.InstallDirectory ?? (isLauncher ? TryResolveGameInstallRoot(path) : null);
                var exeName = ResolveSmartGameName(probeExe, probeExe, shortcutName: null);
                return new()
                {
                    Name = exeName,
                    Target = path,
                    Executable = path,
                    GameExecutable = resolved?.Executable,
                    InstallDirectory = installDir
                };
            }
            case ".lnk":
            {
                if (DropImportService.ReadGameShortcut(path) is not { } link) return null;
                var isLauncher = IsLauncherExecutable(link.Exe);
                var resolved = isLauncher
                    ? TryFindRealGameExecutable(link.Exe, link.Arguments)
                    : TryFindUnrealShippingBinary(link.Exe) is { } shipping
                        ? (Executable: shipping, InstallDirectory: TryResolveGameInstallRoot(link.Exe))
                        : ((string Executable, string? InstallDirectory)?)null;
                var probeExe = resolved?.Executable ?? link.Exe;
                var installDir = resolved?.InstallDirectory ?? (isLauncher ? TryResolveGameInstallRoot(link.Exe) : null);
                var lnkName = ResolveSmartGameName(path, probeExe, shortcutName: rawStem, arguments: link.Arguments);
                return new()
                {
                    Name = lnkName,
                    Target = path,
                    Executable = link.Exe,
                    GameExecutable = resolved?.Executable,
                    InstallDirectory = installDir,
                    ShortcutOptions = new(link.Arguments, link.Directory)
                };
            }
            case ".url":
                var url = DropImportService.FromDroppedPath(path)?.Target;
                return url is null ? null : FromPlatformUrl(rawStem, url);
            default:
                return null;
        }
    }

    internal static GameLibraryEntry? FromPlatformUrl(string name, string target)
    {
        if (!Uri.TryCreate(target, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme == "steam" && (uri.Host is "rungameid" or "run")
            && uint.TryParse(uri.AbsolutePath.Trim('/'), out var steamId) && steamId != 0
            && uri.Query.Length == 0 && uri.Fragment.Length == 0)
            return new() { Name = name, Target = $"steam://rungameid/{steamId}", Platform = "Steam", PlatformId = steamId.ToString() };
        if (uri.Scheme == "com.epicgames.launcher" && uri.Host == "apps" && uri.AbsolutePath.Length > 1)
        {
            var id = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/'));
            if (id.Length == 0 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is ':' or '-' or '_' or '.')
                || !uri.Query.TrimStart('?').Split('&').Any(value => value.Equals("action=launch", StringComparison.OrdinalIgnoreCase)))
                return null;
            return new() { Name = name, Platform = "Epic", PlatformId = id,
                Target = $"com.epicgames.launcher://apps/{Uri.EscapeDataString(id)}?action=launch&silent=true" };
        }
        if (uri.Scheme == "uplay" && uri.Host == "launch" && uri.Query.Length == 0 && uri.Fragment.Length == 0)
        {
            var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[1] == "0" && uint.TryParse(parts[0], out var id) && id != 0)
                return new() { Name = name, Platform = "Ubisoft Connect", PlatformId = id.ToString(), Target = $"uplay://launch/{id}/0" };
        }
        return null;
    }

    /// <summary>
    /// 在手动导入 .exe / .lnk 时自动识别游戏真实名称，避免显示 b1-Win64-Shipping、RDR2、Client 等缩写：
    /// 1) 优先读取游戏目录内的官方清单（GOG / MicrosoftGame / Steam manifest）；
    /// 2) 识别常见游戏可执行文件缩写映射；
    /// 3) 读取 .exe 内嵌版本信息（ProductName / FileDescription）；
    /// 4) 回溯游戏安装根目录名（跳过 Binaries/Win64/x64/Client 等子目录并清理版本/打包后缀）；
    /// 5) 兜底对驼峰/下划线文件名做可读化拆分。
    /// </summary>
    internal static string ResolveSmartGameName(string sourcePath, string? exePath, string? shortcutName, string? arguments = null)
    {
        var fallbackRaw = !string.IsNullOrWhiteSpace(shortcutName)
            ? shortcutName.Trim()
            : Path.GetFileNameWithoutExtension(sourcePath);

        // 若是快捷方式且文件名本身已是清晰的游戏名称（含中文名如 原神/鸣潮，或非缩写英文全称），清理噪声后直接保留
        if (!string.IsNullOrWhiteSpace(shortcutName))
        {
            var cleanedShortcut = CleanFolderOrTitleNoise(shortcutName);
            if (!LooksAbbreviatedOrGeneric(cleanedShortcut)
                && (ContainsCjk(cleanedShortcut) || !IsKnownAbbreviation(shortcutName)))
                return cleanedShortcut;
        }

        if (TryMapHoYoPlayBizName(arguments) is { Length: > 0 } hoyoName
            && (string.IsNullOrWhiteSpace(exePath) || IsLauncherExecutable(exePath)))
            return hoyoName;

        var probeExe = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath)
            ? exePath
            : (File.Exists(sourcePath) && Path.GetExtension(sourcePath).Equals(".exe", StringComparison.OrdinalIgnoreCase)
                ? sourcePath
                : null);

        if (probeExe is null)
        {
            var mapped = TryMapKnownExecutable(fallbackRaw);
            return mapped ?? HumanizeIdentifier(CleanFolderOrTitleNoise(fallbackRaw));
        }

        var exeRawStem = Path.GetFileNameWithoutExtension(probeExe);
        var exeStripped = StripExecutableSuffixes(exeRawStem);

        // 1) 本地官方清单（GOG / Microsoft Store / 本地 Steam appmanifest）
        if (TryReadLocalManifestName(probeExe) is { Length: > 0 } manifestName)
            return manifestName;

        // 2) 已知缩写 / 引擎代号映射（精确匹配，后续在线刮削会自动转为官方中文名）
        if (TryMapKnownExecutable(exeRawStem) is { Length: > 0 } mappedRaw)
            return mappedRaw;
        if (TryMapKnownExecutable(exeStripped) is { Length: > 0 } mappedStripped)
            return mappedStripped;

        // 3) Unity *_Data 目录名（常保留完整原始游戏名）
        var unityDataName = TryReadUnityDataName(probeExe);

        // 4) PE FileVersionInfo（ProductName / FileDescription，启动器自身元数据跳过）
        var peName = IsLauncherExecutable(probeExe) ? null : TryReadPeDisplayName(probeExe);

        // 5) 游戏根目录名（跳过 Binaries/Win64/x64/Game/Client 及虚幻代号目录）
        var folderName = TryExtractGameFolderName(probeExe, exeStripped);

        // 综合决策：优先选择清晰、非缩写的名称
        if (!string.IsNullOrWhiteSpace(peName) && !LooksAbbreviatedOrGeneric(peName))
        {
            // 若根目录名包含中文且清晰，而 PE 仅为英文且与目录名无关的短词，仍以清晰 PE 为主（便于在线匹配中文官名）；
            // 但若 PE 很短而根目录名明显更完整（含中文或更长多词），优先根目录名。
            if (!string.IsNullOrWhiteSpace(folderName) && ContainsCjk(folderName) && peName.Length <= 5)
                return folderName;
            return peName;
        }

        if (!string.IsNullOrWhiteSpace(unityDataName) && !LooksAbbreviatedOrGeneric(unityDataName))
            return unityDataName;

        if (!string.IsNullOrWhiteSpace(folderName)
            && (!LooksAbbreviatedOrGeneric(folderName) || LooksAbbreviatedOrGeneric(exeStripped)))
        {
            return folderName;
        }

        if (!string.IsNullOrWhiteSpace(peName))
            return peName;

        var humanized = HumanizeIdentifier(exeStripped);
        if (!string.IsNullOrWhiteSpace(humanized) && !GenericExeOrProductNames.Contains(humanized))
            return humanized;

        return string.IsNullOrWhiteSpace(fallbackRaw) ? exeRawStem : fallbackRaw;
    }

    /// <summary>尝试在游戏安装目录附近查找 Steam AppID（steam_appid.txt / 各类模拟器 ini / Steam 库 appmanifest）。</summary>
    internal static string? TryFindNearbySteamAppId(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return null;
        try
        {
            var probe = filePath;
            if (Path.GetExtension(probe).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
                probe = DropImportService.ResolveShortcutTarget(probe) ?? probe;

            var dir = Directory.Exists(probe) ? probe : Path.GetDirectoryName(probe);
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return null;

            var dirsToScan = CollectSteamMetadataDirectories(dir);
            foreach (var current in dirsToScan)
            {
                // 1) steam_appid.txt 与常见模拟器子目录 steam_settings/steam_appid.txt
                foreach (var appIdFile in new[]
                {
                    Path.Combine(current, "steam_appid.txt"),
                    Path.Combine(current, "steam_settings", "steam_appid.txt")
                })
                {
                    if (!File.Exists(appIdFile)) continue;
                    var text = File.ReadAllText(appIdFile).Trim();
                    var token = text.Split(['\r', '\n', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                    if (uint.TryParse(token, out var id) && id > 0 && id != 480)
                        return id.ToString();
                }

                // 2) 各类常见 Steam 模拟器 ini（steam_emu.ini / rune.ini / codex.ini / tenoke.ini / SmartSteamEmu.ini 等）
                foreach (var iniName in SteamEmulatorIniNames)
                {
                    var iniFile = Path.Combine(current, iniName);
                    if (!File.Exists(iniFile)) continue;
                    if (TryReadAppIdFromIni(iniFile) is { } iniAppId)
                        return iniAppId;
                }

                // 3) 若位于 Steam 的 steamapps\common\<GameFolder> 内，反查对应 appmanifest_*.acf
                var parent = Path.GetDirectoryName(current);
                if (!string.IsNullOrWhiteSpace(parent)
                    && Path.GetFileName(parent).Equals("common", StringComparison.OrdinalIgnoreCase))
                {
                    var steamApps = Path.GetDirectoryName(parent);
                    var folderLeaf = Path.GetFileName(current);
                    if (!string.IsNullOrWhiteSpace(steamApps) && Directory.Exists(steamApps)
                        && TryFindSteamManifestByInstallDir(steamApps, folderLeaf) is { AppId: { Length: > 0 } acfId })
                        return acfId;
                }
            }
        }
        catch { }
        return null;
    }

    internal static readonly string[] SteamEmulatorIniNames =
    [
        "steam_emu.ini",
        "rune.ini",
        "codex.ini",
        "tenoke.ini",
        "flt.ini",
        "cream_api.ini",
        "SmartSteamEmu.ini",
        "ALI213.ini",
        "3dmgame.ini",
        "valve.ini",
        "steam_api.ini",
        "steam_api64.ini",
        "OnlineFix.ini",
        "goldberg.ini"
    ];

    internal static IReadOnlyList<string> CollectSteamMetadataDirectories(string startDir)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return;
            try
            {
                if (!Directory.Exists(candidate)) return;
                var full = Path.GetFullPath(candidate).TrimEnd('\\', '/');
                if (seen.Add(full)) result.Add(full);
            }
            catch { }
        }

        var walked = WalkGameDirectories(startDir, maxLevels: 4).ToArray();
        foreach (var current in walked)
        {
            Add(current);
            // Unity：*_Data\Plugins\x86_64 与 *_Data\Plugins
            try
            {
                foreach (var dataDir in Directory.EnumerateDirectories(current, "*_Data").Take(4))
                {
                    Add(Path.Combine(dataDir, "Plugins", "x86_64"));
                    Add(Path.Combine(dataDir, "Plugins", "x86"));
                    Add(Path.Combine(dataDir, "Plugins"));
                }
            }
            catch { }

            // Unreal：Engine\Binaries\ThirdParty\Steamworks\*\Win64
            try
            {
                var steamworks = Path.Combine(current, "Engine", "Binaries", "ThirdParty", "Steamworks");
                if (Directory.Exists(steamworks))
                {
                    foreach (var ver in Directory.EnumerateDirectories(steamworks).Take(4))
                    {
                        Add(Path.Combine(ver, "Win64"));
                        Add(Path.Combine(ver, "Win32"));
                    }
                }
            }
            catch { }

            Add(Path.Combine(current, "Binaries", "Win64"));
            Add(Path.Combine(current, "x64"));
            Add(Path.Combine(current, "steam_settings"));
        }
        return result;
    }

    private static string? TryReadAppIdFromIni(string iniFile)
    {
        try
        {
            foreach (var line in File.ReadLines(iniFile).Take(200))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed[0] is '#' or ';' or '[') continue;
                var eq = trimmed.IndexOf('=');
                if (eq <= 0) continue;
                var key = trimmed[..eq].Trim();
                if (!key.Equals("AppId", StringComparison.OrdinalIgnoreCase)
                    && !key.Equals("RealAppId", StringComparison.OrdinalIgnoreCase)
                    && !key.Equals("GameId", StringComparison.OrdinalIgnoreCase))
                    continue;
                var raw = trimmed[(eq + 1)..].Trim().Trim('"', '\'');
                var commentIdx = raw.IndexOfAny([';', '#']);
                if (commentIdx >= 0) raw = raw[..commentIdx].Trim();
                if (uint.TryParse(raw, out var id) && id > 0 && id != 480)
                    return id.ToString();
            }
        }
        catch { }
        return null;
    }

    /// <summary>为后台刮削收集资料原名、智能识别名、PE 名、根目录名和缩写展开名。</summary>
    internal static IReadOnlyList<string> CollectSearchCandidates(GameLibraryEntry entry)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var cleaned = CleanFolderOrTitleNoise(value);
            if (cleaned.Length < 2 || GenericExeOrProductNames.Contains(cleaned)) return;
            var key = new string(cleaned.Where(char.IsLetterOrDigit).ToArray());
            if (key.Length < 2 || !seen.Add(key)) return;
            list.Add(cleaned);
        }

        Add(entry.MatchName);
        Add(entry.Name);
        Add(TryMapKnownExecutable(entry.Name));
        Add(TryMapHoYoPlayBizName(entry.ShortcutOptions?.Arguments ?? entry.Arguments));

        var entryArgs = entry.ShortcutOptions?.Arguments ?? entry.Arguments;
        var probeTargets = new[] { entry.GameExecutable, entry.Executable, entry.Target };
        foreach (var file in probeTargets)
        {
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) continue;
            var probeExe = Path.GetExtension(file).Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                ? DropImportService.ResolveShortcutTarget(file) ?? file
                : file;
            if (!File.Exists(probeExe) || !Path.GetExtension(probeExe).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                continue;
            if (IsLauncherExecutable(probeExe) && TryFindRealGameExecutable(probeExe, entryArgs) is { } penetrated)
                probeExe = penetrated.Executable;
            else if (TryFindUnrealShippingBinary(probeExe) is { } shipping)
                probeExe = shipping;
            var rawStem = Path.GetFileNameWithoutExtension(probeExe);
            var stripped = StripExecutableSuffixes(rawStem);
            Add(TryMapKnownExecutable(rawStem));
            Add(TryMapKnownExecutable(stripped));
            Add(TryReadLocalManifestName(probeExe));
            if (!IsLauncherExecutable(probeExe)) Add(TryReadPeDisplayName(probeExe));
            Add(TryReadUnityDataName(probeExe));
            Add(TryExtractGameFolderName(probeExe, stripped));
            Add(HumanizeIdentifier(stripped));
        }

        return list;
    }

    private static string? TryReadLocalManifestName(string exePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(exePath);
            if (string.IsNullOrWhiteSpace(dir)) return null;

            foreach (var current in WalkGameDirectories(dir, maxLevels: 4))
            {
                // 1) GOG: goggame-*.info
                foreach (var infoPath in Directory.EnumerateFiles(current, "goggame-*.info"))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllBytes(infoPath));
                        if (doc.RootElement.TryGetProperty("name", out var nameProp)
                            && nameProp.ValueKind == JsonValueKind.String
                            && nameProp.GetString() is { Length: > 1 } gogName)
                            return gogName.Trim();
                    }
                    catch { }
                }

                // 2) Xbox / MS Store: MicrosoftGame.config
                var msConfig = Path.Combine(current, "MicrosoftGame.config");
                if (File.Exists(msConfig))
                {
                    try
                    {
                        var xml = XElement.Load(msConfig);
                        var display = xml.Element("ShellVisuals")?.Attribute("DefaultDisplayName")?.Value?.Trim();
                        if (!string.IsNullOrWhiteSpace(display)
                            && !display.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                            return display;
                    }
                    catch { }
                }

                // 3) 位于 Steam 库的 steamapps\common\<GameFolder>
                var parent = Path.GetDirectoryName(current);
                if (!string.IsNullOrWhiteSpace(parent)
                    && Path.GetFileName(parent).Equals("common", StringComparison.OrdinalIgnoreCase))
                {
                    var steamApps = Path.GetDirectoryName(parent);
                    var folderLeaf = Path.GetFileName(current);
                    if (!string.IsNullOrWhiteSpace(steamApps) && Directory.Exists(steamApps)
                        && TryFindSteamManifestByInstallDir(steamApps, folderLeaf) is { Name: { Length: > 0 } steamName })
                        return steamName;
                }
            }

            // 4) steam_appid.txt -> 查询本地 Steam appmanifest_<id>.acf
            if (TryFindNearbySteamAppId(exePath) is { Length: > 0 } appId
                && TryReadSteamManifestNameById(appId) is { Length: > 0 } acfName)
                return acfName;
        }
        catch { }
        return null;
    }

    private static (string AppId, string Name)? TryFindSteamManifestByInstallDir(string steamAppsDir, string folderName)
    {
        try
        {
            foreach (var acf in Directory.EnumerateFiles(steamAppsDir, "appmanifest_*.acf"))
            {
                string? appId = null, name = null, installDir = null;
                foreach (var line in File.ReadLines(acf).Take(60))
                {
                    var m = VdfPair().Match(line);
                    if (!m.Success) continue;
                    var k = m.Groups[1].Value;
                    var v = m.Groups[2].Value.Replace("\\\\", "\\").Replace("\\\"", "\"");
                    if (k.Equals("appid", StringComparison.OrdinalIgnoreCase)) appId = v;
                    else if (k.Equals("name", StringComparison.OrdinalIgnoreCase)) name = v;
                    else if (k.Equals("installdir", StringComparison.OrdinalIgnoreCase)) installDir = v;
                }
                if (!string.IsNullOrWhiteSpace(installDir)
                    && installDir.Equals(folderName, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(appId)
                    && !string.IsNullOrWhiteSpace(name))
                    return (appId, name);
            }
        }
        catch { }
        return null;
    }

    private static string? TryReadSteamManifestNameById(string appId)
    {
        try
        {
            var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
                ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
            if (string.IsNullOrWhiteSpace(steam) || !Directory.Exists(steam)) return null;

            var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steam };
            var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
            {
                foreach (var line in File.ReadLines(vdf))
                {
                    var m = VdfPair().Match(line);
                    if (!m.Success) continue;
                    if (!m.Groups[1].Value.Equals("path", StringComparison.OrdinalIgnoreCase)
                        && !int.TryParse(m.Groups[1].Value, out _)) continue;
                    var val = m.Groups[2].Value.Replace("\\\\", "\\");
                    if (Path.IsPathFullyQualified(val) && Directory.Exists(val)) libraries.Add(val);
                }
            }

            foreach (var lib in libraries)
            {
                var acf = Path.Combine(lib, "steamapps", $"appmanifest_{appId}.acf");
                if (!File.Exists(acf)) continue;
                foreach (var line in File.ReadLines(acf).Take(50))
                {
                    var m = VdfPair().Match(line);
                    if (m.Success && m.Groups[1].Value.Equals("name", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = m.Groups[2].Value.Replace("\\\\", "\\").Replace("\\\"", "\"").Trim();
                        if (val.Length > 0) return val;
                    }
                }
            }
        }
        catch { }
        return null;
    }

    private static string? TryReadUnityDataName(string exePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(exePath);
            if (string.IsNullOrWhiteSpace(dir)) return null;
            var dataDirs = Directory.GetDirectories(dir, "*_Data");
            if (dataDirs.Length != 1) return null;
            var leaf = Path.GetFileName(dataDirs[0]);
            if (leaf.Length <= 5) return null;
            var stem = leaf[..^5].Trim();
            if (string.IsNullOrWhiteSpace(stem) || GenericExeOrProductNames.Contains(stem)) return null;
            if (TryMapKnownExecutable(stem) is { Length: > 0 } mapped) return mapped;
            return HumanizeIdentifier(CleanFolderOrTitleNoise(stem));
        }
        catch { return null; }
    }

    private static string? TryReadPeDisplayName(string exePath)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exePath);
            foreach (var raw in new[] { info.ProductName, info.FileDescription })
            {
                var candidate = CleanPeString(raw);
                if (candidate is null) continue;
                if (TryMapKnownExecutable(candidate) is { Length: > 0 } mapped) return mapped;
                return candidate;
            }
        }
        catch { }
        return null;
    }

    private static string? CleanPeString(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = raw.Trim();
        if (text.Length is < 2 or > 96) return null;
        if (text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            || text.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            return null;
        if (text.Contains("copyright", StringComparison.OrdinalIgnoreCase)
            || text.Contains("all rights reserved", StringComparison.OrdinalIgnoreCase)
            || text.Contains("http://", StringComparison.OrdinalIgnoreCase)
            || text.Contains("https://", StringComparison.OrdinalIgnoreCase)
            || text.Contains("TODO:", StringComparison.OrdinalIgnoreCase)
            || text.Contains("BootstrapPackagedGame", StringComparison.OrdinalIgnoreCase))
            return null;

        text = StripExecutableSuffixes(text);
        text = CleanFolderOrTitleNoise(text);
        if (text.Length < 2 || GenericExeOrProductNames.Contains(text)) return null;
        // 排除纯版本号/数字
        if (text.All(c => char.IsDigit(c) || c is '.' or '-' or '_' or 'v' or 'V' or ' ')) return null;
        return text;
    }

    private static string? TryExtractGameFolderName(string exePath, string exeStrippedStem)
    {
        try
        {
            var dir = Path.GetDirectoryName(exePath);
            if (string.IsNullOrWhiteSpace(dir)) return null;

            var passedEngineBinaries = false;
            var cursor = dir;
            for (var depth = 0; depth < 5 && !string.IsNullOrWhiteSpace(cursor); depth++)
            {
                var root = Path.GetPathRoot(cursor);
                if (string.Equals(cursor.TrimEnd('\\', '/'), root?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    break;

                var leaf = Path.GetFileName(cursor.TrimEnd('\\', '/'));
                if (string.IsNullOrWhiteSpace(leaf) || GenericRootDirectories.Contains(leaf))
                    break;

                if (leaf.Equals("Binaries", StringComparison.OrdinalIgnoreCase))
                    passedEngineBinaries = true;

                var skip = GenericSubdirectories.Contains(leaf);
                // 虚幻引擎常见结构：<GameRoot>\b1\Binaries\Win64\b1-Win64-Shipping.exe
                // 刚跨出 Binaries 目录时，若当前目录名就是 exe 代号（如 b1 / ProjectX）且上层并非通用根，再向上取真正游戏目录名
                if (!skip && passedEngineBinaries
                    && (leaf.Equals(exeStrippedStem, StringComparison.OrdinalIgnoreCase) || leaf.Length <= 3))
                {
                    var parentDir = Path.GetDirectoryName(cursor);
                    var parentLeaf = string.IsNullOrWhiteSpace(parentDir) ? null : Path.GetFileName(parentDir.TrimEnd('\\', '/'));
                    var parentRoot = string.IsNullOrWhiteSpace(parentDir) ? null : Path.GetPathRoot(parentDir);
                    if (!string.IsNullOrWhiteSpace(parentLeaf)
                        && !string.Equals(parentDir!.TrimEnd('\\', '/'), parentRoot?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
                        && !GenericRootDirectories.Contains(parentLeaf)
                        && !GenericSubdirectories.Contains(parentLeaf))
                    {
                        skip = true;
                    }
                }

                if (!skip)
                {
                    var cleaned = CleanFolderOrTitleNoise(leaf);
                    if (cleaned.Length >= 2 && !GenericRootDirectories.Contains(cleaned) && !GenericExeOrProductNames.Contains(cleaned))
                        return TryMapKnownExecutable(cleaned) ?? HumanizeIdentifier(cleaned);
                }

                cursor = Path.GetDirectoryName(cursor);
            }
        }
        catch { }
        return null;
    }

    private static IEnumerable<string> WalkGameDirectories(string startDir, int maxLevels)
    {
        var cursor = startDir;
        for (var i = 0; i < maxLevels && !string.IsNullOrWhiteSpace(cursor); i++)
        {
            var root = Path.GetPathRoot(cursor);
            if (string.Equals(cursor.TrimEnd('\\', '/'), root?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                yield break;
            var leaf = Path.GetFileName(cursor.TrimEnd('\\', '/'));
            if (GenericRootDirectories.Contains(leaf))
                yield break;
            yield return cursor;
            cursor = Path.GetDirectoryName(cursor);
        }
    }

    private static string? TryMapKnownExecutable(string? stem)
    {
        if (string.IsNullOrWhiteSpace(stem)) return null;
        var key = stem.Trim();
        if (KnownExecutableNames.TryGetValue(key, out var direct)) return direct;
        var stripped = StripExecutableSuffixes(key);
        if (KnownExecutableNames.TryGetValue(stripped, out var mapped)) return mapped;
        var compact = new string(stripped.Where(char.IsLetterOrDigit).ToArray());
        return compact.Length > 0 && KnownExecutableNames.TryGetValue(compact, out var compactHit) ? compactHit : null;
    }

    private static bool IsKnownAbbreviation(string raw) => TryMapKnownExecutable(raw) is not null;

    private static string StripExecutableSuffixes(string raw)
    {
        var text = raw.Trim();
        text = ExeShippingSuffix().Replace(text, "");
        text = ExeArchSuffix().Replace(text, "");
        return text.Trim(' ', '-', '_', '.');
    }

    private static string CleanFolderOrTitleNoise(string raw)
    {
        var text = raw.Trim();
        text = BracketNoise().Replace(text, " ");
        text = VersionTailNoise().Replace(text, " ");
        text = ReleaseGroupNoise().Replace(text, " ");
        text = CjkPackNoise().Replace(text, " ");
        text = TrailingLauncherWord().Replace(text, "");
        text = TrailingGameWord().Replace(text, "");
        text = MultiSpaces().Replace(text, " ").Trim(' ', '-', '_', '.', '·');
        return text.Length > 0 ? text : raw.Trim();
    }

    private static string HumanizeIdentifier(string raw)
    {
        var text = raw.Trim();
        if (text.Length == 0 || ContainsCjk(text)) return text;

        // 下划线统一转空格
        if (text.Contains('_'))
            text = text.Replace('_', ' ');

        // 仅当不含空格时做驼峰/数字拆分（如 Cyberpunk2077 -> Cyberpunk 2077, MonsterHunterWorld -> Monster Hunter World）
        if (!text.Contains(' '))
        {
            text = CamelBoundary().Replace(text, "$1 $2");
            text = LetterDigitBoundary().Replace(text, "$1 $2");
        }

        return MultiSpaces().Replace(text, " ").Trim();
    }

    private static bool LooksAbbreviatedOrGeneric(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0) return true;
        if (ContainsCjk(trimmed)) return trimmed.Length < 2;
        if (GenericExeOrProductNames.Contains(trimmed)) return true;
        if (trimmed.Contains("Win64", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("Win32", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("Shipping", StringComparison.OrdinalIgnoreCase))
            return true;

        var hasSpace = trimmed.Contains(' ');
        // 单个短词（<= 4 字符，如 b1、RDR2、BG3、GTA5、MHW、AW2、RE4、SH2）几乎都是缩写
        if (!hasSpace && trimmed.Length <= 4) return true;
        // 单个无空格全大写短词（如 GTAV、FFXVI、MGSVTPP）
        if (!hasSpace && trimmed.Length <= 8 && trimmed.All(c => !char.IsLetter(c) || char.IsUpper(c))) return true;
        // 单个全小写且无空格的紧凑程序名（如 eldenring、cyberpunk2077、witcher3、hollowknight）
        if (!hasSpace && trimmed.Length <= 14 && trimmed.All(c => !char.IsLetter(c) || char.IsLower(c))) return true;
        return false;
    }

    private static bool ContainsCjk(string text)
    {
        foreach (var ch in text)
        {
            if (ch is >= '\u4E00' and <= '\u9FFF' or >= '\u3400' and <= '\u4DBF'
                or >= '\u3040' and <= '\u30FF' or >= '\uAC00' and <= '\uD7AF')
                return true;
        }
        return false;
    }

    [GeneratedRegex(@"(?:^|\s)--?game=([a-z0-9_]+)", RegexOptions.IgnoreCase)]
    private static partial Regex HoYoPlayGameArg();

    [GeneratedRegex("^\\s*\"((?:[^\"\\\\]|\\\\.)*)\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"")]
    private static partial Regex VdfPair();

    [GeneratedRegex(@"[-_\s]*(?:Win(?:64|32|GDK)|Windows(?:NoEditor)?)[-_\s]*Shipping$", RegexOptions.IgnoreCase)]
    private static partial Regex ExeShippingSuffix();

    [GeneratedRegex(@"[-_\s]+(?:x64|x86|win64|win32|dx12|dx11|vk|vulkan|shipping|retail|release|steam|epic|gog|64bit|32bit)$", RegexOptions.IgnoreCase)]
    private static partial Regex ExeArchSuffix();

    [GeneratedRegex(@"[\[\(【（][^\]\)】）]*(?:v\d|build|repack|codex|rune|tenoke|empress|flt|plaza|skidrow|p2p|goldberg|gog|steam|crack|fix|dlc|中文|汉化|免安装|绿色|便携|学习|豪华|终极|完整|正式|整合|全dlc)[^\]\)】）]*[\]\)】）]", RegexOptions.IgnoreCase)]
    private static partial Regex BracketNoise();

    [GeneratedRegex(@"(?:^|[\s._-])(?:v\d+(?:\.\d+){1,4}|build[\s._-]?\d{3,})(?:\b|$)", RegexOptions.IgnoreCase)]
    private static partial Regex VersionTailNoise();

    [GeneratedRegex(@"-(?:CODEX|RUNE|TENOKE|EMPRESS|FLT|PLAZA|SKIDROW|P2P|GOLDBERG|FITGIRL|DODI|ELAMIGOS|INSANERAMZES|PORTABLE)$", RegexOptions.IgnoreCase)]
    private static partial Regex ReleaseGroupNoise();

    [GeneratedRegex(@"(?:免安装(?:中文|绿色|正式)?版|绿色(?:中文|免安装)?版|便携版|学习版|中文版|汉化版|PC版|全DLC(?:整合版)?)$", RegexOptions.IgnoreCase)]
    private static partial Regex CjkPackNoise();

    [GeneratedRegex(@"(?:\s*[-_·]?\s*(?:Game\s+)?(?:Pre)?Launcher|启动器|登录器|客户端)$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingLauncherWord();

    [GeneratedRegex(@"\s+Game$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingGameWord();

    [GeneratedRegex(@"([a-z])([A-Z])")]
    private static partial Regex CamelBoundary();

    [GeneratedRegex(@"([A-Za-z])(\d{2,4})$")]
    private static partial Regex LetterDigitBoundary();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultiSpaces();
}
