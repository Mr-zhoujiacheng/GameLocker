using Microsoft.Win32;
using System.Text;
using System.Text.RegularExpressions;

namespace GameLocker.Services;

/// <summary>存档定位结果：路径列表 + 命中方式（用于提示与 meta 记录）</summary>
public readonly record struct SaveLocation(IReadOnlyList<string> Paths, string Method);

/// <summary>
/// 存档路径定位：清单（ludusavi）优先 + Steam 直取 + 引擎启发式兜底。
/// 占位符展开支持 <c>&lt;key|alt1|alt2&gt;</c> 备选语法与 <c>*</c> 目录通配；
/// 不支持的语法整条跳过，不报错。结果过滤掉不存在 / 空目录 / 安装根目录本身。
/// </summary>
public static class SavePathResolver
{
    /// <summary>一个待探测的候选路径（原始含占位符）→ 展开后的候选</summary>
    private static readonly Regex PlaceholderRegex = new("<([^<>]+)>", RegexOptions.Compiled);

    /// <summary>
    /// 定位当前游戏的存档路径。
    /// <param name="exePath">当前游戏进程的可执行文件完整路径（可为空 → 只用启发式）</param>
    /// <param name="gameName">当前游戏显示名（窗口标题 / 进程名）</param>
    /// <param name="exeName">当前游戏进程名（不含扩展名）</param>
    /// <returns>命中方式为「清单(…)」「Steam 云存档」「启发式」；未命中时 Paths 为空</returns>
    public static SaveLocation Resolve(string? exePath, string? gameName, string? exeName) =>
        Resolve(exePath, gameName, exeName, installDirectory: null, steamAppId: null, alternateGameNames: null);

    private static readonly HashSet<string> TechnicalSubdirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "binaries", "win64", "win32", "win_x64", "win_x86", "x64", "x86", "x86_64",
        "game", "games", "client", "app", "application", "release", "shipping", "retail",
        "data", "launcher", "engine", "content"
    };

    private static readonly HashSet<string> UnityLogOnlyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Player.log", "Player-prev.log", "output_log.txt", "output_log_prev.txt",
        "Unity", "Crashes", "CrashDumps", "Analytics"
    };

    /// <summary>
    /// 结合仓库已有游戏信息（可执行文件、安装目录、Steam AppID、英文原名/自定义名）定位存档路径。
    /// </summary>
    public static SaveLocation Resolve(
        string? exePath,
        string? gameName,
        string? exeName,
        string? installDirectory,
        long? steamAppId = null,
        IEnumerable<string?>? alternateGameNames = null)
    {
        var exeDir = "";
        var installRoot = "";
        var installDirName = "";
        string? steamRoot = null;
        if (!string.IsNullOrEmpty(exePath))
        {
            exeDir = (Path.GetDirectoryName(exePath) ?? "").TrimEnd('\\', '/');
            installRoot = ResolveInstallRoot(exeDir);
            (steamRoot, installDirName) = DetectSteam(exePath);
        }
        if (!string.IsNullOrWhiteSpace(installDirectory))
        {
            var normalizedInstall = installDirectory.TrimEnd('\\', '/');
            if (installRoot.Length == 0) installRoot = normalizedInstall;
            if (steamRoot is null)
            {
                var detected = DetectSteam(normalizedInstall + "\\");
                if (detected.SteamRoot is not null)
                {
                    steamRoot = detected.SteamRoot;
                    if (installDirName.Length == 0) installDirName = detected.InstallDirName;
                }
            }
        }

        var nearbySteamId = TryParsePositiveLong(GameLibraryImport.TryFindNearbySteamAppId(exePath ?? installDirectory));
        var appId = steamAppId ?? ResolveAppId(steamRoot, installDirName) ?? nearbySteamId;

        // 候选 <base> 目录：Steam 游戏取 steamapps\common\<目录名>，本地游戏同时保留回溯后的安装根与 exe 所在目录
        var baseDirs = BuildBaseDirectories(steamRoot, installDirName, installRoot, exeDir, installDirectory);
        var installDirs = BuildInstallDirNames(installDirName, baseDirs);

        var names = new List<string>();
        void AddName(string? candidate)
        {
            var trimmed = candidate?.Trim();
            if (!string.IsNullOrWhiteSpace(trimmed) && !names.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                names.Add(trimmed);
        }
        AddName(gameName);
        if (alternateGameNames is not null)
            foreach (var alt in alternateGameNames) AddName(alt);

        // ① 清单命中 → 展开 files
        DebugLog.Write($"存档定位: 输入 进程='{exeName}' 标题='{gameName}' exe路径='{exePath ?? "(无)"}' 安装目录='{installRoot}' " +
            $"→ steam='{steamRoot ?? "(无)"}' 目录名='{installDirName}' appId={appId?.ToString() ?? "(无)"}");

        var entry = SaveManifest.TryFind(names.DefaultIfEmpty(gameName ?? ""), installDirs, appId);
        if (appId is null && entry?.SteamId is { } manifestSteamId)
            appId = manifestSteamId;

        var candidateAppIds = BuildCandidateAppIds(appId, entry);
        var hasLocalEmulator = steamRoot is null && HasLocalSteamEmulator(exeDir, installRoot);

        DebugLog.Write($"存档定位: 清单命中={(entry is not null)} 条目路径数={entry?.Files.Count ?? 0} " +
            $"candidateAppIds=[{string.Join(",", candidateAppIds)}] localEmu={hasLocalEmulator}");

        // 对于非 Steam 目录且检测到本地 Steam 模拟器的游戏，若清单仅指向 Steam userdata，则优先检查模拟器存档目录
        if (entry is not null && entry.Files.Count > 0)
        {
            var nonSteamUserdataFiles = new List<string>();
            var steamUserdataFiles = new List<string>();
            foreach (var raw in entry.Files)
            {
                if (IsSteamUserdataPattern(raw)) steamUserdataFiles.Add(raw);
                else nonSteamUserdataFiles.Add(raw);
            }

            // 1a) 先尝试清单里的非 Steam userdata 路径（AppData / LocalLow / Documents / Saved Games / <base> 等）
            if (nonSteamUserdataFiles.Count > 0)
            {
                var paths = new List<string>();
                foreach (var raw in nonSteamUserdataFiles) paths.AddRange(Expand(raw, baseDirs, steamRoot));
                var filtered = Filter(paths, baseDirs);
                if (filtered.Count > 0)
                {
                    var how = appId is not null && (entry.SteamId == appId || entry.SteamExtra.Contains(appId.Value)) ? "Steam"
                        : installDirs.Count > 0 ? "目录名" : "名称";
                    return new SaveLocation(filtered, $"清单({how})");
                }
            }

            // 1b) 若本地检测到 Steam 模拟器，优先探测本地 Steam 模拟器存档目录（CODEX / RUNE / Goldberg / OnlineFix 等）
            if (hasLocalEmulator && (candidateAppIds.Count > 0 || baseDirs.Count > 0))
            {
                var emu = FindSteamEmulatorSaves(candidateAppIds, baseDirs, exeDir);
                if (emu.Count > 0)
                    return new SaveLocation(emu, "本地 Steam 模拟存档");
            }

            // 1c) 再尝试清单里的 Steam userdata 路径
            if (steamUserdataFiles.Count > 0)
            {
                var paths = new List<string>();
                foreach (var raw in steamUserdataFiles) paths.AddRange(Expand(raw, baseDirs, steamRoot));
                var filtered = Filter(paths, baseDirs);
                if (filtered.Count > 0)
                {
                    var how = appId is not null && (entry.SteamId == appId || entry.SteamExtra.Contains(appId.Value)) ? "Steam"
                        : installDirs.Count > 0 ? "目录名" : "名称";
                    return new SaveLocation(filtered, $"清单({how})");
                }
                DebugLog.Write("存档定位: 清单条目展开后无有效目录，候选 " + string.Join(" | ", paths.Distinct().Take(20)));
            }
        }

        // ② 本地 Steam 模拟器存档 / Steam 云存档直取
        if (steamRoot is null)
        {
            var emuSaves = FindSteamEmulatorSaves(candidateAppIds, baseDirs, exeDir);
            if (emuSaves.Count > 0) return new SaveLocation(emuSaves, "本地 Steam 模拟存档");
        }
        foreach (var id in candidateAppIds)
        {
            var remote = FindSteamUserdata(steamRoot, id);
            if (remote.Count > 0) return new SaveLocation(remote, "Steam 云存档");
        }
        if (steamRoot is not null)
        {
            var emuSaves = FindSteamEmulatorSaves(candidateAppIds, baseDirs, exeDir);
            if (emuSaves.Count > 0) return new SaveLocation(emuSaves, "本地 Steam 模拟存档");
        }

        // ③ 引擎启发式 & 游戏目录内便携存档兜底
        var candidates = HeuristicCandidates(installDirs, names, exeName, baseDirs).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var heuristic = Filter(candidates, baseDirs, skipUnityLogOnly: true);
        if (heuristic.Count == 0)
            DebugLog.Write("存档定位: 清单未命中且启发式无结果，已尝试候选 " + string.Join(" | ", candidates.Take(30)));
        return heuristic.Count > 0
            ? new SaveLocation(heuristic, "启发式")
            : new SaveLocation([], "未找到");
    }

    private static long? TryParsePositiveLong(string? raw) =>
        long.TryParse(raw, out var value) && value > 0 ? value : null;

    private static bool IsSteamUserdataPattern(string raw) =>
        raw.Contains("<root>/userdata/", StringComparison.OrdinalIgnoreCase)
        || raw.Contains(@"<root>\userdata\", StringComparison.OrdinalIgnoreCase);

    private static string ResolveInstallRoot(string exeDir)
    {
        if (string.IsNullOrWhiteSpace(exeDir)) return "";
        var current = exeDir;
        for (var i = 0; i < 3; i++)
        {
            var leaf = Path.GetFileName(current);
            if (string.IsNullOrWhiteSpace(leaf) || !TechnicalSubdirs.Contains(leaf))
                break;
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrWhiteSpace(parent) || string.Equals(parent.TrimEnd('\\'), Path.GetPathRoot(parent)?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                break;
            current = parent.TrimEnd('\\', '/');
        }
        return current;
    }

    private static List<string> BuildBaseDirectories(string? steamRoot, string installDirName, string installRoot, string exeDir, string? explicitInstallDir)
    {
        var list = new List<string>();
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var full = Path.GetFullPath(path).TrimEnd('\\', '/');
                if (full.Length == 0) return;
                if (Path.GetPathRoot(full) is { } root && string.Equals(full, root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    return;
                if (Directory.Exists(full) && !list.Contains(full, StringComparer.OrdinalIgnoreCase))
                    list.Add(full);
            }
            catch { }
        }

        if (steamRoot is not null && installDirName.Length > 0)
            Add(Path.Combine(steamRoot, "steamapps", "common", installDirName));
        Add(explicitInstallDir);
        Add(installRoot);
        Add(exeDir);
        // 虚幻游戏常见 <GameRoot>\<CodeName>\Binaries\Win64\*.exe：若 exeDir 经过了 Binaries 回溯到 <CodeName>，再补一层 <GameRoot>
        if (!string.IsNullOrWhiteSpace(installRoot) && !string.Equals(installRoot, exeDir, StringComparison.OrdinalIgnoreCase))
        {
            var parent = Path.GetDirectoryName(installRoot);
            if (!string.IsNullOrWhiteSpace(parent))
            {
                var parentLeaf = Path.GetFileName(parent);
                if (!string.IsNullOrWhiteSpace(parentLeaf) && !TechnicalSubdirs.Contains(parentLeaf))
                    Add(parent);
            }
        }
        return list;
    }

    private static List<string> BuildInstallDirNames(string steamInstallDirName, IReadOnlyList<string> baseDirs)
    {
        var dirs = new List<string>();
        void Add(string? name)
        {
            var trimmed = name?.Trim();
            if (string.IsNullOrWhiteSpace(trimmed) || TechnicalSubdirs.Contains(trimmed)) return;
            if (!dirs.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                dirs.Add(trimmed);
        }
        Add(steamInstallDirName);
        foreach (var dir in baseDirs)
            Add(Path.GetFileName(dir));
        return dirs;
    }

    private static List<long> BuildCandidateAppIds(long? primary, SaveManifestEntry? entry)
    {
        var ids = new List<long>();
        void Add(long? id)
        {
            if (id is > 0 && id.Value != 480 && !ids.Contains(id.Value))
                ids.Add(id.Value);
        }
        Add(primary);
        Add(entry?.SteamId);
        if (entry is not null)
            foreach (var extra in entry.SteamExtra) Add(extra);
        return ids;
    }

    private static bool HasLocalSteamEmulator(string exeDir, string installRoot)
    {
        var probe = !string.IsNullOrWhiteSpace(exeDir) ? exeDir : installRoot;
        if (string.IsNullOrWhiteSpace(probe) || !Directory.Exists(probe)) return false;
        try
        {
            foreach (var dir in GameLibraryImport.CollectSteamMetadataDirectories(probe))
            {
                foreach (var iniName in GameLibraryImport.SteamEmulatorIniNames)
                    if (File.Exists(Path.Combine(dir, iniName))) return true;
                if (Directory.Exists(Path.Combine(dir, "steam_settings"))) return true;
                if (Directory.EnumerateFiles(dir, "*.cdx").Any()) return true;
            }
        }
        catch { }
        return false;
    }

    /// <summary>
    /// 探测本地非正版/独立 Steam 模拟器（CODEX / RUNE / Goldberg / GSE / OnlineFix / EMPRESS /
    /// SKIDROW / SmartSteamEmu / FLT / TENOKE / RLD! / CPY / ALI213 / 3DM）的存档目录。
    /// </summary>
    private static List<string> FindSteamEmulatorSaves(IReadOnlyList<long> appIds, IReadOnlyList<string> baseDirs, string exeDir)
    {
        var hits = new List<(string Path, DateTime LastWrite)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddDir(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string full;
            try { full = Path.GetFullPath(path).TrimEnd('\\', '/'); }
            catch { return; }
            if (full.Length == 0 || !seen.Add(full)) return;
            if (baseDirs.Any(b => string.Equals(b, full, StringComparison.OrdinalIgnoreCase))) return;
            try
            {
                if (!Directory.Exists(full) || !HasEntries(full)) return;
                var latest = LatestWriteTime(full);
                hits.Add((full, latest));
            }
            catch { }
        }

        void TryAddPattern(string pattern)
        {
            foreach (var expanded in ExpandWildcard(pattern))
                TryAddDir(expanded);
        }

        // 1) 检查模拟器配置文件里显式声明的 SavePath / Storage / local_save.txt
        var scanRoot = !string.IsNullOrWhiteSpace(exeDir) ? exeDir : baseDirs.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(scanRoot) && Directory.Exists(scanRoot))
        {
            foreach (var dir in GameLibraryImport.CollectSteamMetadataDirectories(scanRoot))
            {
                var localSaveTxt = Path.Combine(dir, "steam_settings", "local_save.txt");
                if (!File.Exists(localSaveTxt)) localSaveTxt = Path.Combine(dir, "local_save.txt");
                if (File.Exists(localSaveTxt))
                {
                    try
                    {
                        var rel = File.ReadAllText(localSaveTxt).Trim();
                        if (rel.Length > 0)
                        {
                            var resolved = Path.IsPathFullyQualified(rel) ? rel : Path.Combine(dir, rel);
                            foreach (var id in appIds)
                            {
                                TryAddDir(Path.Combine(resolved, id.ToString(), "remote"));
                                TryAddDir(Path.Combine(resolved, id.ToString()));
                            }
                            TryAddDir(resolved);
                        }
                    }
                    catch { }
                }

                foreach (var iniName in GameLibraryImport.SteamEmulatorIniNames)
                {
                    var iniPath = Path.Combine(dir, iniName);
                    if (!File.Exists(iniPath)) continue;
                    foreach (var savePath in ReadSavePathsFromIni(iniPath, dir, appIds))
                        TryAddDir(savePath);
                }
            }
        }

        // 2) 全局常见 Steam 模拟器存档根（按 AppID 精确定位）
        var publicDocs = Path.Combine(Environment.GetEnvironmentVariable("PUBLIC") ?? @"C:\Users\Public", "Documents");
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var userDocs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        foreach (var id in appIds)
        {
            var idStr = id.ToString();
            // Public Documents（CODEX / RUNE / EMPRESS / FLT / OnlineFix / SKIDROW 等）
            TryAddPattern(Path.Combine(publicDocs, "Steam", "*", idStr, "remote"));
            TryAddPattern(Path.Combine(publicDocs, "Steam", "*", idStr, "local"));
            TryAddDir(Path.Combine(publicDocs, "OnlineFix", idStr, "Saves"));
            TryAddDir(Path.Combine(publicDocs, "OnlineFix", idStr, "remote"));
            TryAddDir(Path.Combine(publicDocs, "EMPRESS", idStr, "remote"));
            TryAddDir(Path.Combine(publicDocs, "SKIDROW", idStr, "Storage"));
            TryAddDir(Path.Combine(publicDocs, "SKIDROW", idStr, "remote"));

            // Roaming AppData（Goldberg / GSE / SmartSteamEmu / Steam\CODEX / EMPRESS / FLT / RUNE）
            TryAddDir(Path.Combine(appData, "Goldberg SteamEmu Saves", idStr, "remote"));
            TryAddDir(Path.Combine(appData, "GSE Saves", idStr, "remote"));
            TryAddPattern(Path.Combine(appData, "Steam", "*", idStr, "remote"));
            TryAddDir(Path.Combine(appData, "SmartSteamEmu", idStr, "remote"));
            TryAddDir(Path.Combine(appData, "EMPRESS", idStr, "remote"));
            TryAddDir(Path.Combine(appData, "FLT", idStr, "remote"));
            TryAddDir(Path.Combine(appData, "RUNE", idStr, "remote"));
            TryAddDir(Path.Combine(appData, "CreamAPI", idStr, "remote"));

            // Local AppData（SKIDROW / FLT / Steam）
            TryAddDir(Path.Combine(localAppData, "SKIDROW", idStr, "Storage"));
            TryAddDir(Path.Combine(localAppData, "SKIDROW", idStr, "remote"));
            TryAddDir(Path.Combine(localAppData, "FLT", idStr, "remote"));
            TryAddPattern(Path.Combine(localAppData, "Steam", "*", idStr, "remote"));

            // ProgramData（RLD! / RELOADED / Steam）
            TryAddPattern(Path.Combine(programData, "Steam", "*", idStr, "storage"));
            TryAddPattern(Path.Combine(programData, "Steam", "*", idStr, "remote"));

            // User Documents（Steam / SKIDROW / CPY / VALVE）
            TryAddPattern(Path.Combine(userDocs, "Steam", "*", idStr, "remote"));
            TryAddDir(Path.Combine(userDocs, "SKIDROW", idStr, "Storage"));
            TryAddPattern(Path.Combine(userDocs, "CPY_SAVES", "*", idStr));
            TryAddDir(Path.Combine(userDocs, "VALVE", idStr));
        }

        // 3) 游戏目录内的便携模拟器存档（TENOKE / 3DMGAME / ALI213 / SmartSteamEmu / Goldberg local）
        foreach (var baseDir in baseDirs)
        {
            TryAddDir(Path.Combine(baseDir, "SteamData"));
            TryAddDir(Path.Combine(baseDir, "OfflineStorage"));
            TryAddDir(Path.Combine(baseDir, "steam_settings", "saves"));
            TryAddDir(Path.Combine(baseDir, "SmartSteamEmu", "Save"));
            TryAddPattern(Path.Combine(baseDir, "3DMGAME", "*", "remote"));
            TryAddPattern(Path.Combine(baseDir, "3DMGAME", "*", "storage"));
            TryAddPattern(Path.Combine(baseDir, "DMGAME", "*", "remote"));
            TryAddPattern(Path.Combine(baseDir, "Profile", "*", "Saves"));
            TryAddPattern(Path.Combine(baseDir, "ALI213", "*", "Saves"));
            TryAddPattern(Path.Combine(baseDir, "ALI213", "*"));
        }

        if (hits.Count == 0) return [];
        // 按最近修改时间优先保留活跃的模拟器存档目录；同父目录（如同时有 remote 和 local）一并保留
        var ordered = hits.OrderByDescending(h => h.LastWrite).ToList();
        var primaryParent = Path.GetDirectoryName(ordered[0].Path) ?? ordered[0].Path;
        var grouped = ordered
            .Where(h => string.Equals(Path.GetDirectoryName(h.Path) ?? h.Path, primaryParent, StringComparison.OrdinalIgnoreCase))
            .Select(h => h.Path)
            .ToList();
        return Filter(grouped, baseDirs);
    }

    private static IEnumerable<string> ReadSavePathsFromIni(string iniPath, string iniDir, IReadOnlyList<long> appIds)
    {
        var results = new List<string>();
        try
        {
            foreach (var line in File.ReadLines(iniPath).Take(200))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed[0] is '#' or ';' or '[') continue;
                var eq = trimmed.IndexOf('=');
                if (eq <= 0) continue;
                var key = trimmed[..eq].Trim();
                if (!key.Equals("SavePath", StringComparison.OrdinalIgnoreCase)
                    && !key.Equals("Storage", StringComparison.OrdinalIgnoreCase)
                    && !key.Equals("RemoteStoragePath", StringComparison.OrdinalIgnoreCase))
                    continue;
                var val = trimmed[(eq + 1)..].Trim().Trim('"', '\'');
                var commentIdx = val.IndexOfAny([';', '#']);
                if (commentIdx >= 0) val = val[..commentIdx].Trim();
                if (val.Length == 0) continue;

                val = Environment.ExpandEnvironmentVariables(val);
                var resolved = Path.IsPathFullyQualified(val) ? val : Path.Combine(iniDir, val);
                foreach (var id in appIds)
                {
                    results.Add(Path.Combine(resolved, id.ToString(), "remote"));
                    results.Add(Path.Combine(resolved, id.ToString()));
                }
                results.Add(resolved);
            }
        }
        catch { }
        return results;
    }

    private static DateTime LatestWriteTime(string dir)
    {
        var latest = DateTime.MinValue;
        try
        {
            latest = Directory.GetLastWriteTimeUtc(dir);
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Take(40))
            {
                var t = File.GetLastWriteTimeUtc(file);
                if (t > latest) latest = t;
            }
        }
        catch { }
        return latest;
    }

    // ---- Steam 探测 ----

    /// <summary>从 exe 路径识别 Steam 安装根与安装目录名（形如 &lt;steam&gt;\steamapps\common\&lt;dir&gt;\…）</summary>
    private static (string? SteamRoot, string InstallDirName) DetectSteam(string exePath)
    {
        const string marker = @"\steamapps\common\";
        var idx = exePath.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return (null, "");
        var root = exePath[..idx];
        var rest = exePath[(idx + marker.Length)..];
        var name = rest.Split('\\', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return (root, name);
    }

    /// <summary>反查 appid：优先 appmanifest_*.acf 里 installdir 与安装目录名匹配的那条</summary>
    private static long? ResolveAppId(string? steamRoot, string installDirName)
    {
        if (steamRoot is null || installDirName.Length == 0) return null;
        var apps = Path.Combine(steamRoot, "steamapps");
        try
        {
            foreach (var acf in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                var text = File.ReadAllText(acf);
                var m = Regex.Match(text, "\"installdir\"\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase);
                if (!m.Success || !string.Equals(m.Groups[1].Value, installDirName, StringComparison.OrdinalIgnoreCase))
                    continue;
                var id = Regex.Match(text, "\"appid\"\\s*\"(\\d+)\"", RegexOptions.IgnoreCase);
                if (id.Success && long.TryParse(id.Groups[1].Value, out var v)) return v;
            }
        }
        catch { /* 目录不存在 / 无权限：忽略 */ }
        return null;
    }

    /// <summary>
    /// Steam userdata 直取：&lt;根&gt;\userdata\&lt;accountId&gt;\&lt;appid&gt;\remote（多账号取最近修改的）。
    /// 注意这里的「根」有两种：客户端安装根（userdata 真正所在）与库目录（兜底），见 UserdataRoots。
    /// </summary>
    private static List<string> FindSteamUserdata(string? steamRoot, long appId)
    {
        var result = new List<string>();
        var candidates = new List<(string Path, DateTime Time)>();
        foreach (var root in UserdataRoots(steamRoot).ToList())
        {
            var userdata = Path.Combine(root, "userdata");
            try
            {
                foreach (var acct in Directory.EnumerateDirectories(userdata))
                {
                    var remote = Path.Combine(acct, appId.ToString(), "remote");
                    if (Directory.Exists(remote) && HasEntries(remote))
                    {
                        try { candidates.Add((remote, Directory.GetLastWriteTime(remote))); }
                        catch { candidates.Add((remote, DateTime.MinValue)); }
                    }
                }
            }
            catch { /* userdata 不存在：试下一个根 */ }
        }
        if (candidates.Count > 0)
            result.Add(candidates.OrderByDescending(c => c.Time).First().Path); // 多账号取最近修改
        return result;
    }

    // ---- 占位符展开 ----

    /// <summary>把含占位符的原始路径展开为若干候选绝对路径（先展开 &lt;…|…&gt; 备选，再展开 * 通配）</summary>
    private static IEnumerable<string> Expand(string raw, IReadOnlyList<string> baseDirs, string? steamRoot)
    {
        var alts = new List<string> { raw };
        for (var guard = 0; guard < 8 && alts.Any(s => PlaceholderRegex.IsMatch(s)); guard++)
        {
            var next = new List<string>();
            foreach (var s in alts)
            {
                var m = PlaceholderRegex.Match(s);
                if (!m.Success) { next.Add(s); continue; }
                foreach (var opt in m.Groups[1].Value.Split('|'))
                {
                    foreach (var val in SubstituteAll(opt.Trim(), baseDirs, steamRoot))
                        next.Add(s[..m.Index] + val + s[(m.Index + m.Length)..]);
                }
            }
            alts = next;
            if (alts.Count > 96) break;
        }

        var final = new List<string>();
        foreach (var s in alts)
        {
            if (s.Contains('<')) continue; // 残留未识别占位符：整条跳过
            final.AddRange(ExpandWildcard(s));
        }
        return final;
    }

    /// <summary>
    /// 单个占位符的全部取值；不支持的占位符返回空集合（调用方据此丢弃该分支）。
    /// 之所以返回集合：&lt;root&gt; 在清单里既有「Steam 客户端安装根」用法（userdata），也有「库目录」用法
    /// （steamapps/common），&lt;base&gt; 对嵌套 exe 可能有安装根与 exe 目录两个候选，
    /// &lt;storeUserId&gt; 兼容 Steam3、SteamID64 及任意非 Steam/Epic/Xbox/模拟器用户目录通配。
    /// </summary>
    private static IEnumerable<string> SubstituteAll(string key, IReadOnlyList<string> baseDirs, string? steamRoot)
    {
        switch (key.ToLowerInvariant())
        {
            case "base":
                return baseDirs.Count > 0 ? baseDirs : Array.Empty<string>();
            case "home":
                return [Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)];
            case "winlocalappdata":
                return [Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)];
            case "winlocalappdatalow":
                return [Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow")];
            case "winappdata":
                return [Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)];
            case "winprogramdata":
                return [Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)];
            case "windocuments":
                return [Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)];
            case "winpublic":
                return [Environment.GetEnvironmentVariable("PUBLIC") ?? @"C:\Users\Public"];
            case "windir":
                return [Environment.GetFolderPath(Environment.SpecialFolder.Windows)];
            case "osusername":
                return [Environment.UserName];
            case "root":
                return RootCandidates(steamRoot);
            case "storeuserid":
                return StoreUserIds(steamRoot);
            default:
                return Array.Empty<string>();
        }
    }

    /// <summary>&lt;root&gt; 候选：Steam 客户端安装根（userdata 所在），外加由 exe 推出的库目录兜底</summary>
    private static List<string> RootCandidates(string? steamRoot)
    {
        var list = new List<string>();
        if (SteamClientRoot() is { } client) list.Add(client);
        if (!string.IsNullOrEmpty(steamRoot) && !list.Contains(steamRoot, StringComparer.OrdinalIgnoreCase))
            list.Add(steamRoot);
        return list;
    }

    /// <summary>&lt;storeUserId&gt; 候选：Steam3 ID、SteamID64，以及通配符 *（兼容 Epic/Xbox/GOG/模拟器假 ID 及未装 Steam 的机器）</summary>
    private static List<string> StoreUserIds(string? steamRoot)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in UserdataRoots(steamRoot).ToList())
        {
            List<string> dirs;
            try { dirs = Directory.EnumerateDirectories(Path.Combine(root, "userdata")).ToList(); }
            catch { continue; }
            foreach (var d in dirs)
            {
                var name = Path.GetFileName(d);
                if (name.Length > 0 && seen.Add(name))
                {
                    list.Add(name);
                    if (ulong.TryParse(name, out var steam3) && steam3 > 0 && steam3 < 0xFFFFFFFFUL)
                    {
                        var steam64 = (steam3 + 76561197960265728UL).ToString();
                        if (seen.Add(steam64)) list.Add(steam64);
                    }
                }
            }
        }
        if (seen.Add("*")) list.Add("*");
        return list;
    }

    /// <summary>可能存放 Steam userdata 的根目录：客户端安装根优先，库目录兜底（二者同盘时相同）</summary>
    private static IEnumerable<string> UserdataRoots(string? steamRoot)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (SteamClientRoot() is { } client && seen.Add(client)) yield return client;
        if (!string.IsNullOrEmpty(steamRoot) && seen.Add(steamRoot!)) yield return steamRoot!;
    }

    private static string? _steamClientRoot;
    private static bool _steamClientProbed;

    /// <summary>
    /// Steam 客户端安装根。exe 路径只能看出「库目录」（steamapps\common 前那段），而 Steam 把 userdata 固定
    /// 放在客户端安装根 —— 这正是「只在默认安装（客户端与库同盘）才碰巧可用」的原因，故必须另从注册表取。
    /// </summary>
    private static string? SteamClientRoot()
    {
        if (_steamClientProbed) return _steamClientRoot;
        _steamClientProbed = true;
        foreach (var (key, name) in SteamRegistryKeys)
        {
            try
            {
                if (Registry.GetValue(key, name, null) is not string raw || raw.Length == 0) continue;
                var path = Path.GetFullPath(raw.Replace('/', '\\')).TrimEnd('\\');
                if (Directory.Exists(path)) { _steamClientRoot = path; break; }
            }
            catch { /* 键不存在 / 无权限：试下一个 */ }
        }
        DebugLog.Write($"存档定位: Steam 客户端根={_steamClientRoot ?? "(未探测到)"}");
        return _steamClientRoot;
    }

    private static readonly (string Key, string Name)[] SteamRegistryKeys =
    [
        (@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath"),
        (@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath"),
        (@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
    ];

    /// <summary>把含 * 的目录模式按目录枚举逐段展开（无 * 时原样返回）</summary>
    private static IEnumerable<string> ExpandWildcard(string pattern)
    {
        if (!pattern.Contains('*')) return [pattern];

        var normalized = pattern.Replace('/', '\\');
        var segments = normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return [];

        var current = new List<string> { segments[0] + "\\" }; // 盘符或 UNC 段
        foreach (var seg in segments.Skip(1))
        {
            var next = new List<string>();
            foreach (var dir in current)
            {
                if (seg.Contains('*'))
                {
                    var patternSeg = seg == "**" ? "*" : seg.Replace("**", "*");
                    List<string> dirs;
                    try { dirs = Directory.EnumerateDirectories(dir, patternSeg).ToList(); }
                    catch { dirs = []; }
                    if (dirs.Count > 0)
                    {
                        foreach (var sub in dirs) next.Add(sub + "\\");
                        continue;
                    }
                    // 该段其实是「文件名模式」（如 user_*.dat / *.sav，清单里非常常见）：匹配到的是文件而非目录，
                    // 而备份要的是它所在的目录，故整段退化为父目录本身（后面 Filter 还会再校验存在性）。
                    try
                    {
                        if (Directory.EnumerateFiles(dir, patternSeg).Any()) next.Add(dir);
                    }
                    catch { /* 无权限 / 目录不存在：该分支无结果 */ }
                }
                else
                {
                    next.Add(Path.Combine(dir, seg));
                }
            }
            current = next;
            if (current.Count == 0) break;
        }
        return current.Select(p => p.TrimEnd('\\')).Where(p => p.Length > 0);
    }

    // ---- 引擎启发式 ----

    /// <summary>按引擎惯例生成候选：Unreal / Unity / Godot / Saved Games / 常见「文档\My Games」与便携存档目录</summary>
    private static List<string> HeuristicCandidates(
        IReadOnlyList<string> installDirs, IReadOnlyList<string> gameNames, string? exeName, IReadOnlyList<string> baseDirs)
    {
        var names = new List<string>();
        void Add(string? n)
        {
            n = n?.Trim();
            if (string.IsNullOrWhiteSpace(n) || n.Length < 2 || TechnicalSubdirs.Contains(n)) return;
            if (!names.Contains(n, StringComparer.OrdinalIgnoreCase))
                names.Add(n);
            var compact = n.Replace(" ", "").Replace(":", "").Replace("-", "");
            if (compact.Length >= 3 && !compact.Equals(n, StringComparison.OrdinalIgnoreCase)
                && !names.Contains(compact, StringComparer.OrdinalIgnoreCase))
                names.Add(compact);
        }
        foreach (var dir in installDirs) Add(dir);
        Add(exeName);
        foreach (var name in gameNames) Add(name);

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var localLow = Path.Combine(profile, "AppData", "LocalLow");
        var savedGames = Path.Combine(profile, "Saved Games");

        var candidates = new List<string>();
        foreach (var n in names)
        {
            // Unreal：Saved\SaveGames；Unity：LocalLow\<公司>\<产品>（公司名未知，用通配）
            candidates.Add(Path.Combine(local, n, "Saved", "SaveGames"));
            candidates.Add(Path.Combine(local, n, "SaveGames"));
            candidates.Add(Path.Combine(local, n, "Saves"));
            candidates.Add(Path.Combine(local, n, "Saved"));
            candidates.Add(Path.Combine(savedGames, n));
            candidates.AddRange(ExpandWildcard(Path.Combine(savedGames, "*", n)));
            candidates.AddRange(ExpandWildcard(Path.Combine(localLow, "*", n)));
            candidates.Add(Path.Combine(roaming, n));
            candidates.Add(Path.Combine(docs, "My Games", n));
            candidates.Add(Path.Combine(docs, n));
        }

        // 便携/独立游戏常见目录内存档（RPG Maker / Ren'Py / DRM-Free 便携版等）
        foreach (var baseDir in baseDirs)
        {
            candidates.Add(Path.Combine(baseDir, "Saved", "SaveGames"));
            candidates.Add(Path.Combine(baseDir, "SaveGames"));
            candidates.Add(Path.Combine(baseDir, "SaveData"));
            candidates.Add(Path.Combine(baseDir, "Saves"));
            candidates.Add(Path.Combine(baseDir, "Save"));
            candidates.Add(Path.Combine(baseDir, "www", "save"));
            candidates.Add(Path.Combine(baseDir, "game", "saves"));
        }
        return candidates;
    }

    // ---- 结果过滤 ----

    /// <summary>保留存在且非空、且不等于安装根/盘符根的目录；去重并剔除被父目录覆盖的子目录</summary>
    private static List<string> Filter(IEnumerable<string> candidates, IReadOnlyList<string> baseDirs, bool skipUnityLogOnly = false)
    {
        var excludedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in baseDirs)
        {
            if (string.IsNullOrWhiteSpace(b)) continue;
            try { excludedRoots.Add(Path.GetFullPath(b).TrimEnd('\\', '/')); }
            catch { }
        }

        var localLowPrefix = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow") + "\\";

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in candidates)
        {
            string full;
            try { full = Path.GetFullPath(c).TrimEnd('\\'); }
            catch { continue; }
            if (full.Length == 0) continue;
            // 清单里不少条目直接指向单个文件（如 .../KillHouseGames/ActionSquad/userdata.bin）。
            // 备份以目录为单位，且同目录下的兄弟文件通常同属该游戏数据，故改取其父目录。
            try { if (File.Exists(full)) full = (Path.GetDirectoryName(full) ?? full).TrimEnd('\\'); }
            catch { /* 路径异常：保持原样，后面按目录校验失败即丢弃 */ }
            if (full.Length == 0 || seen.Contains(full)) continue;
            if (excludedRoots.Contains(full))
                continue; // 不能把整个安装目录打进包里
            if (Path.GetPathRoot(full) is { } root && string.Equals(full, root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                continue; // 盘符根
            try { if (!Directory.Exists(full) || !HasEntries(full)) continue; }
            catch { continue; }
            if (skipUnityLogOnly && full.StartsWith(localLowPrefix, StringComparison.OrdinalIgnoreCase) && IsUnityLogOnlyDirectory(full))
                continue;
            seen.Add(full);
            result.Add(full);
        }
        // 父子目录同时入选会重复读取、压缩、上传同一批文件：只保留父目录
        var kept = new List<string>(result.Count);
        foreach (var p in result)
        {
            var covered = false;
            foreach (var q in result)
            {
                if (q.Length >= p.Length || !p.StartsWith(q, StringComparison.OrdinalIgnoreCase)) continue;
                if (p[q.Length] is not ('\\' or '/')) continue;
                covered = true;
                break;
            }
            if (!covered) kept.Add(p);
        }
        return kept;
    }

    /// <summary>判断 Unity LocalLow 目录是否仅包含 Player.log / Unity 缓存而无任何存档文件。</summary>
    private static bool IsUnityLogOnlyDirectory(string dir)
    {
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
            {
                var name = Path.GetFileName(entry);
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (UnityLogOnlyNames.Contains(name)) continue;
                if (name.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) continue;
                return false;
            }
            return true;
        }
        catch { return false; }
    }

    /// <summary>目录内是否有条目（防空目录）</summary>
    private static bool HasEntries(string dir)
    {
        try { return Directory.EnumerateFileSystemEntries(dir).Any(); }
        catch { return false; }
    }
}
