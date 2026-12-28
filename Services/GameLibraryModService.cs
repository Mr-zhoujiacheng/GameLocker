using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using GameLocker.Models;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace GameLocker.Services;

internal sealed class InstalledModRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Author { get; set; } = "";
    public string Version { get; set; } = "";
    public string? LatestVersion { get; set; }
    public string Category { get; set; } = "";
    public string Summary { get; set; } = "";
    public string? NexusGameDomain { get; set; }
    public int? NexusGameId { get; set; }
    public int? NexusModId { get; set; }
    public int? NexusFileId { get; set; }
    public string? NexusFileName { get; set; }
    public string? ThumbnailUrl { get; set; }
    public string? PageUrl { get; set; }
    public string SourceArchiveName { get; set; } = "";
    public string StagingFolderName { get; set; } = "";
    /// <summary>可选：单个 MOD 相对部署根目录的子路径（例如 "mods" 或 "Data"）。</summary>
    public string? TargetSubPath { get; set; }
    public bool Enabled { get; set; }
    public int FileCount { get; set; }
    public long SizeBytes { get; set; }
    public List<string> DeployedRelativePaths { get; set; } = [];
    public DateTimeOffset InstalledAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    internal bool HasUpdate =>
        !string.IsNullOrWhiteSpace(LatestVersion)
        && !string.IsNullOrWhiteSpace(Version)
        && !string.Equals(LatestVersion.Trim(), Version.Trim(), StringComparison.OrdinalIgnoreCase);
}

internal sealed class GameModConfig
{
    public string? NexusGameDomain { get; set; }
    public int? NexusGameId { get; set; }
    public string? NexusGameName { get; set; }
    public string? CustomDeployDirectory { get; set; }
    public bool IncludeAdultMods { get; set; }
    public List<InstalledModRecord> Mods { get; set; } = [];
}

internal sealed record ModImportMetadata(
    string? Name = null,
    string? Author = null,
    string? Version = null,
    string? Category = null,
    string? Summary = null,
    string? NexusGameDomain = null,
    int? NexusGameId = null,
    int? NexusModId = null,
    int? NexusFileId = null,
    string? NexusFileName = null,
    string? ThumbnailUrl = null,
    string? PageUrl = null,
    string? TargetSubPath = null,
    string? DescriptionHint = null);

internal sealed record ModDeployPathHint(
    string RelativeSubPath,
    string SourceLabel,
    bool FromDescription);

internal sealed record ModConflictInfo(
    Guid ModId,
    List<string> ConflictingModNames,
    int ConflictFileCount);

internal sealed record DetectedDownloadArchive(
    string FullPath,
    string FileName,
    long SizeBytes,
    DateTimeOffset LastWriteTime,
    bool IsExactMatch);

internal enum ModRequirementInstallState
{
    Missing,
    InstalledDisabled,
    InstalledEnabled,
    DetectedInGameDir
}

internal sealed record ModRequirementCheckResult(
    ModRequirementInstallState State,
    InstalledModRecord? MatchedMod = null,
    string? DetectedHint = null)
{
    internal bool IsSatisfied => State is ModRequirementInstallState.InstalledEnabled or ModRequirementInstallState.DetectedInGameDir;
}

/// <summary>
/// 按游戏 MOD 管理服务：
/// - 持久化配置与 MOD 清单（%APPDATA%\GameLocker\game-library-mods.json）
/// - 智能识别游戏目录与默认部署目录
/// - 支持 .zip / .7z / .rar 压缩包与本地文件夹导入（防目录穿越 + 智能去单层外壳）
/// - 安全部署：覆盖原始游戏文件前自动备份，禁用/卸载时自动由高优先级 MOD 顶替或还原原始文件
/// - 支持加载顺序调整、文件冲突检测、下载目录智能识别与 Nexus 更新检查
/// </summary>
internal static class GameLibraryModService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly object StoreLock = new();

    private static string _dataRootOverride = "";
    private static Dictionary<string, GameModConfig>? _cachedAll;
    private static string? _cachedStorePath;
    private static DateTime _cachedStoreWriteUtc;
    private static long _cachedStoreLength = -1;

    internal static string DataRoot
    {
        get => !string.IsNullOrWhiteSpace(_dataRootOverride)
            ? _dataRootOverride
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GameLocker");
        set
        {
            lock (StoreLock)
            {
                _dataRootOverride = value ?? "";
                _cachedAll = null;
                _cachedStorePath = null;
                _cachedStoreWriteUtc = default;
                _cachedStoreLength = -1;
            }
        }
    }

    private static string StorePath => Path.Combine(DataRoot, "game-library-mods.json");
    private static string ModsRootDir => Path.Combine(DataRoot, "mods");

    private static readonly HashSet<string> PreservedGameRootFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "r6", "archive", "red4ext", "engine", "data", "mods", "bepinex",
        "content", "nativepc", "reframework", "plugins", "scripts", "textures",
        "meshes", "sound", "sounds", "interface", "skse", "sfse", "f4se", "obse",
        "nvse", "x64", "x86", "~mods", "paks", "pak", "melonloader", "ue4ss",
        "shaderfixes", "reshade-shaders", "binaries", "saved", "config", "configs",
        "localization", "dlc", "update", "common", "autorun", "natives", "movies",
        "music", "video", "videos", "strings", "seq", "grass", "lodsettings",
        "materials", "menus", "meshes", "shadersfx", "distantlod", "tools"
    };

    private static readonly string[] ArchiveExtensions = [".zip", ".7z", ".rar"];

    // ---- 目录辅助 ----

    internal static string GetGameModsBaseDir(Guid gameId) => Path.Combine(ModsRootDir, gameId.ToString("N"));
    internal static string GetStagingRootDir(Guid gameId) => Path.Combine(GetGameModsBaseDir(gameId), "staging");
    internal static string GetModStagingDir(Guid gameId, InstalledModRecord mod) =>
        Path.Combine(GetStagingRootDir(gameId), mod.StagingFolderName);
    internal static string GetBackupsDir(Guid gameId) => Path.Combine(GetGameModsBaseDir(gameId), "backups");
    internal static string GetDownloadsDir(Guid gameId) => Path.Combine(GetGameModsBaseDir(gameId), "downloads");

    // ---- 持久化 ----

    private static InstalledModRecord CloneRecord(InstalledModRecord src) => new()
    {
        Id = src.Id,
        Name = src.Name,
        Author = src.Author,
        Version = src.Version,
        LatestVersion = src.LatestVersion,
        Category = src.Category,
        Summary = src.Summary,
        NexusGameDomain = src.NexusGameDomain,
        NexusGameId = src.NexusGameId,
        NexusModId = src.NexusModId,
        NexusFileId = src.NexusFileId,
        NexusFileName = src.NexusFileName,
        ThumbnailUrl = src.ThumbnailUrl,
        PageUrl = src.PageUrl,
        SourceArchiveName = src.SourceArchiveName,
        StagingFolderName = src.StagingFolderName,
        TargetSubPath = src.TargetSubPath,
        Enabled = src.Enabled,
        FileCount = src.FileCount,
        SizeBytes = src.SizeBytes,
        DeployedRelativePaths = src.DeployedRelativePaths is { Count: > 0 } ? new List<string>(src.DeployedRelativePaths) : [],
        InstalledAt = src.InstalledAt,
        UpdatedAt = src.UpdatedAt
    };

    private static GameModConfig CloneConfig(GameModConfig src) => new()
    {
        NexusGameDomain = src.NexusGameDomain,
        NexusGameId = src.NexusGameId,
        NexusGameName = src.NexusGameName,
        CustomDeployDirectory = src.CustomDeployDirectory,
        IncludeAdultMods = src.IncludeAdultMods,
        Mods = src.Mods is { Count: > 0 } ? src.Mods.Select(CloneRecord).ToList() : []
    };

    private static bool TryGetStoreStamp(string path, out DateTime writeUtc, out long length)
    {
        try
        {
            var info = new FileInfo(path);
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

    internal static GameModConfig LoadConfig(Guid gameId)
    {
        lock (StoreLock)
        {
            var map = ReadAllLocked();
            if (map.TryGetValue(gameId.ToString("N"), out var cfg) && cfg is not null)
                return CloneConfig(cfg);
            return new GameModConfig();
        }
    }

    internal static void SaveConfig(Guid gameId, GameModConfig config)
    {
        lock (StoreLock)
        {
            var map = ReadAllLocked();
            map[gameId.ToString("N")] = CloneConfig(config);
            WriteAllLocked(map);
        }
    }

    private static Dictionary<string, GameModConfig> ReadAllLocked()
    {
        var path = StorePath;
        var hasFile = TryGetStoreStamp(path, out var writeUtc, out var length);
        if (_cachedAll is not null
            && string.Equals(_cachedStorePath, path, StringComparison.OrdinalIgnoreCase)
            && ((!hasFile && _cachedStoreLength == -1)
                || (hasFile && writeUtc == _cachedStoreWriteUtc && length == _cachedStoreLength)))
        {
            return _cachedAll;
        }

        Dictionary<string, GameModConfig> loaded;
        try
        {
            if (!hasFile)
            {
                loaded = new(StringComparer.OrdinalIgnoreCase);
            }
            else
            {
                var json = File.ReadAllText(path);
                var raw = JsonSerializer.Deserialize<Dictionary<string, GameModConfig>>(json);
                loaded = new(StringComparer.OrdinalIgnoreCase);
                if (raw is not null)
                {
                    foreach (var (k, v) in raw)
                    {
                        if (v is null) continue;
                        v.Mods ??= [];
                        foreach (var m in v.Mods) m.DeployedRelativePaths ??= [];
                        loaded[k] = v;
                    }
                }
            }
        }
        catch
        {
            loaded = new(StringComparer.OrdinalIgnoreCase);
        }

        _cachedAll = loaded;
        _cachedStorePath = path;
        _cachedStoreWriteUtc = writeUtc;
        _cachedStoreLength = length;
        return loaded;
    }

    private static void WriteAllLocked(Dictionary<string, GameModConfig> map)
    {
        var path = StorePath;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(map, JsonOptions);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, path, overwrite: true);

        _cachedAll = map;
        _cachedStorePath = path;
        if (TryGetStoreStamp(path, out var writeUtc, out var length))
        {
            _cachedStoreWriteUtc = writeUtc;
            _cachedStoreLength = length;
        }
        else
        {
            _cachedStoreWriteUtc = default;
            _cachedStoreLength = -1;
        }
    }

    // ---- 游戏目录与默认部署目录识别 ----

    internal static string? ResolveGameRootDirectory(GameLibraryEntry game)
    {
        if (!string.IsNullOrWhiteSpace(game.InstallDirectory) && Directory.Exists(game.InstallDirectory))
            return Path.GetFullPath(game.InstallDirectory);

        foreach (var candidate in new[] { game.GameExecutable, game.Executable, game.Target })
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            if (File.Exists(candidate))
            {
                var dir = Path.GetDirectoryName(candidate);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                    return Path.GetFullPath(dir);
            }
        }

        if (!string.IsNullOrWhiteSpace(game.WorkingDirectory) && Directory.Exists(game.WorkingDirectory))
            return Path.GetFullPath(game.WorkingDirectory);

        return null;
    }

    internal static string? ResolveDeployDirectory(GameLibraryEntry game, GameModConfig config)
    {
        if (!string.IsNullOrWhiteSpace(config.CustomDeployDirectory) && Directory.Exists(config.CustomDeployDirectory))
            return Path.GetFullPath(config.CustomDeployDirectory);

        var root = ResolveGameRootDirectory(game);
        if (string.IsNullOrWhiteSpace(root)) return null;

        // 常见单目录 MOD 游戏的友好自动定位（用户可随时在设置里覆盖）
        var domain = config.NexusGameDomain?.ToLowerInvariant() ?? "";
        if (domain is "skyrimspecialedition" or "skyrim" or "fallout4" or "falloutnewvegas" or "fallout3" or "oblivion" or "starfield")
        {
            var dataDir = Path.Combine(root, "Data");
            if (Directory.Exists(dataDir)) return dataDir;
        }
        else if (domain == "stardewvalley")
        {
            var modsDir = Path.Combine(root, "Mods");
            if (Directory.Exists(modsDir)) return modsDir;
        }
        else if (domain == "witcher3")
        {
            var modsDir = Path.Combine(root, "mods");
            if (Directory.Exists(modsDir)) return modsDir;
        }

        return root;
    }

    private static readonly Regex DescUrlRegex = new(
        @"https?://\S+|www\.\S+|nxm://\S+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DescPathCandidateRegex = new(
        @"(?:[A-Za-z]:)?(?:[\\/]?(?:[A-Za-z0-9_~\-\.\+ ]{1,64}|<[^>\r\n]{1,32}>))(?:[\\/](?:[A-Za-z0-9_~\-\.\+ ]{1,64}|<[^>\r\n]{1,32}>))+",
        RegexOptions.Compiled);

    private static readonly HashSet<string> KnownModLeafFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "~mods", "mods", "mod", "plugins", "plugin", "autorun", "scripts", "tweaks",
        "logicmods", "ue4ss", "paks", "pak", "data", "override", "addons", "patchers",
        "natives", "reframework", "cyber_engine_tweaks", "red4ext", "skse", "sfse", "f4se"
    };

    private static readonly HashSet<string> StripFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pak", ".ucas", ".utoc", ".sig", ".dll", ".exe", ".ini", ".cfg", ".json", ".toml",
        ".yaml", ".yml", ".txt", ".md", ".lua", ".reds", ".archive", ".esp", ".esm", ".esl",
        ".bsa", ".ba2", ".zip", ".7z", ".rar"
    };

    private static readonly string[] InstallPositiveKeywords =
    [
        "install", "extract", "unpack", "unzip", "place", "put ", "drop", "copy", "paste",
        "move ", "directory", "folder", "path", "into:", "to:",
        "安装", "解压", "放入", "放到", "复制", "拖入", "丢进", "目录", "路径"
    ];

    private static readonly string[] InstallNegativeKeywords =
    [
        "uninstall", "remove", "delete", "backup", "save file", "savegame", "screenshot",
        "crash", "卸载", "删除", "备份", "存档", "截图", "崩溃"
    ];

    /// <summary>
    /// 方案 2 核心：从 Nexus Mods 说明文本中提取安装路径，并与本地游戏目录做真实目录交叉验证。
    /// 只有前级父目录在本地硬盘真实存在（最多允许自动新建 1~2 级合理子目录，如 ~mods / Mods）才采信，杜绝误判。
    /// </summary>
    internal static ModDeployPathHint? TryInferSubPathFromDescription(
        GameLibraryEntry game,
        GameModConfig config,
        string? descriptionText)
    {
        if (string.IsNullOrWhiteSpace(descriptionText)) return null;
        var deployDir = ResolveDeployDirectory(game, config);
        if (string.IsNullOrWhiteSpace(deployDir) || !Directory.Exists(deployDir)) return null;

        // 保留原始文本结构，清理 URL 与 HTML 实体，避免把链接当路径
        var cleaned = System.Net.WebUtility.HtmlDecode(descriptionText)
            .Replace("[code]", "\n", StringComparison.OrdinalIgnoreCase)
            .Replace("[/code]", "\n", StringComparison.OrdinalIgnoreCase);
        cleaned = DescUrlRegex.Replace(cleaned, " ");

        var ueProject = DetectUnrealProjectFolder(deployDir);
        string? bestSubPath = null;
        var bestScore = int.MinValue;

        foreach (Match m in DescPathCandidateRegex.Matches(cleaned))
        {
            var raw = m.Value.Trim().Trim('"', '\'', '`', '(', ')', '[', ']', '<', '>', ',', ';', '.');
            if (raw.Length < 3) continue;

            // 排除明显像版本号/日期/比值的片段（如 1/2/2026、v1/v2）
            if (!raw.Contains('\\') && Regex.IsMatch(raw, @"^\d+/\d+(?:/\d+)?$"))
                continue;

            var normalized = raw.Replace('/', '\\');
            // 去掉盘符（C:\...）
            if (normalized.Length >= 2 && normalized[1] == ':')
                normalized = normalized[2..];

            var rawSegs = normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim().Trim('"', '\'', '`', '.', ',', ';', ':'))
                .Where(s => s.Length > 0 && s != "." && s != "..")
                .ToList();
            if (rawSegs.Count == 0) continue;

            // 如果末尾带文件名（如 xxx.pak / xxx.dll），自动截掉文件名保留目录
            if (rawSegs.Count > 1)
            {
                var lastExt = Path.GetExtension(rawSegs[^1]);
                if (!string.IsNullOrWhiteSpace(lastExt) && StripFileExtensions.Contains(lastExt))
                    rawSegs.RemoveAt(rawSegs.Count - 1);
            }
            if (rawSegs.Count == 0) continue;

            var matched = MatchSegmentsAgainstDeployDir(deployDir, ueProject, rawSegs);
            if (matched is null) continue;

            var (subPath, existingDepth, createdCount) = matched.Value;
            var score = existingDepth * 18 - createdCount * 6;

            var leaf = Path.GetFileName(subPath);
            if (!string.IsNullOrWhiteSpace(leaf) && KnownModLeafFolders.Contains(leaf))
                score += 24;

            // 上下文打分：看匹配位置前 200 字符 + 所在行
            var ctxStart = Math.Max(0, m.Index - 200);
            var ctxLen = Math.Min(cleaned.Length - ctxStart, (m.Index - ctxStart) + m.Length + 60);
            var ctx = cleaned.Substring(ctxStart, ctxLen).ToLowerInvariant();
            if (InstallPositiveKeywords.Any(k => ctx.Contains(k, StringComparison.Ordinal)))
                score += 28;
            if (InstallNegativeKeywords.Any(k => ctx.Contains(k, StringComparison.Ordinal)))
                score -= 38;

            if (score > bestScore && score > 0)
            {
                bestScore = score;
                bestSubPath = subPath;
            }
        }

        if (string.IsNullOrWhiteSpace(bestSubPath)) return null;
        var sanitized = SanitizeRelativeSubPath(bestSubPath);
        return string.IsNullOrWhiteSpace(sanitized)
            ? null
            : new ModDeployPathHint(sanitized, "来自 MOD 说明", FromDescription: true);
    }

    private static (string SubPath, int ExistingDepth, int CreatedCount)? MatchSegmentsAgainstDeployDir(
        string deployDir,
        string? ueProject,
        List<string> rawSegs)
    {
        (string SubPath, int ExistingDepth, int CreatedCount)? best = null;

        void EvaluateFromBase(string baseDir, string? prefix, int startIndex)
        {
            var currentDir = baseDir;
            var existingDepth = 0;
            var matchedFromInput = 0;
            var createdCount = 0;
            var resolvedSegs = new List<string>();
            if (!string.IsNullOrWhiteSpace(prefix))
            {
                resolvedSegs.Add(prefix);
                existingDepth = 1;
            }

            for (var i = startIndex; i < rawSegs.Count; i++)
            {
                var seg = rawSegs[i];
                // 跳过占位符（如 <GameDir>）
                if (seg.StartsWith('<') || seg.EndsWith('>') || seg.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    return;

                var existingMatch = FindExistingChildDirectoryName(currentDir, seg);
                if (existingMatch is not null)
                {
                    if (createdCount > 0) return; // 不允许“不存在的中间目录下面又跳回存在”
                    resolvedSegs.Add(existingMatch);
                    currentDir = Path.Combine(currentDir, existingMatch);
                    existingDepth++;
                    matchedFromInput++;
                }
                else
                {
                    // 尚未存在的末级目录：必须至少已从说明文本里真实命中 1 级本地父目录，且不能是自然语言长句
                    if (matchedFromInput == 0) return;
                    if (createdCount >= 2) return;
                    if (!IsValidAutoCreateLeafSegment(seg)) return;
                    resolvedSegs.Add(seg);
                    createdCount++;
                }
            }

            if (matchedFromInput == 0 || resolvedSegs.Count == 0) return;
            // 防止把纯粹一个通用词误判为路径（仅 1 级目录时必须已真实存在且属于常见 MOD 根目录）
            if (resolvedSegs.Count == 1 && (createdCount > 0 || !KnownModLeafFolders.Contains(resolvedSegs[0])))
                return;

            var sub = string.Join(Path.DirectorySeparatorChar, resolvedSegs);
            if (best is null
                || existingDepth > best.Value.ExistingDepth
                || (existingDepth == best.Value.ExistingDepth && resolvedSegs.Count > best.Value.SubPath.Split(Path.DirectorySeparatorChar).Length))
            {
                best = (sub, existingDepth, createdCount);
            }
        }

        for (var start = 0; start < rawSegs.Count; start++)
        {
            EvaluateFromBase(deployDir, null, start);
            if (!string.IsNullOrWhiteSpace(ueProject))
            {
                var ueRoot = Path.Combine(deployDir, ueProject);
                if (Directory.Exists(ueRoot))
                    EvaluateFromBase(ueRoot, ueProject, start);
            }
        }

        return best;
    }

    private static string? FindExistingChildDirectoryName(string parentDir, string expectedName)
    {
        try
        {
            var direct = Path.Combine(parentDir, expectedName);
            if (Directory.Exists(direct))
            {
                // 返回磁盘真实大小写名称
                foreach (var dir in Directory.EnumerateDirectories(parentDir))
                {
                    var name = Path.GetFileName(dir);
                    if (name.Equals(expectedName, StringComparison.OrdinalIgnoreCase))
                        return name;
                }
                return expectedName;
            }
        }
        catch { }
        return null;
    }

    private static bool IsValidAutoCreateLeafSegment(string seg)
    {
        if (string.IsNullOrWhiteSpace(seg) || seg.Length > 36) return false;
        if (KnownModLeafFolders.Contains(seg)) return true;
        // 允许简洁的无空格文件夹名（如 ~mods / LogicMods / my_mods），排除自然语言英文短语
        if (seg.Contains(' ')) return false;
        return Regex.IsMatch(seg, @"^[A-Za-z0-9_~\-\.]+$");
    }

    /// <summary>
    /// 将推断出的目标子路径与压缩包内实际目录结构对齐去重，彻底防止套娃（例如提示 DS\Content\Paks\~mods 而包里自带 ~mods\）。
    /// </summary>
    internal static string? AlignTargetSubPathWithArchiveFiles(string? targetSubPath, IReadOnlyList<string> stagedRelativeFiles)
    {
        var sanitized = SanitizeRelativeSubPath(targetSubPath);
        if (string.IsNullOrWhiteSpace(sanitized) || stagedRelativeFiles.Count == 0)
            return sanitized;

        var hintSegs = sanitized.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (hintSegs.Length == 0) return null;

        var fileSegsList = stagedRelativeFiles
            .Select(f => NormalizeRelativePath(f).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length > 1) // 至少包含一级目录
            .ToList();

        // 只有当包内全部文件都处于目录中时，才检查是否与目标路径尾段重叠
        if (fileSegsList.Count != stagedRelativeFiles.Count)
            return sanitized;

        // 尝试从最长重叠（整个 hintSegs）到最短重叠（仅末尾 1 段，如 ~mods）匹配
        for (var overlap = hintSegs.Length; overlap >= 1; overlap--)
        {
            var startIdx = hintSegs.Length - overlap;
            var allMatch = fileSegsList.All(parts =>
            {
                if (parts.Length <= overlap) return false;
                for (var k = 0; k < overlap; k++)
                {
                    if (!parts[k].Equals(hintSegs[startIdx + k], StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                return true;
            });

            if (allMatch)
            {
                var remaining = hintSegs.Take(startIdx).ToArray();
                return remaining.Length == 0 ? null : string.Join(Path.DirectorySeparatorChar, remaining);
            }
        }

        return sanitized;
    }

    /// <summary>
    /// 在 MOD 详情页下载前预览即将使用的自动部署路径（方案 2 说明解析优先 → 方案 1 引擎特征兜底）。
    /// </summary>
    internal static ModDeployPathHint? PreviewDeployPathHint(
        GameLibraryEntry game,
        GameModConfig config,
        string? descriptionText,
        IReadOnlyList<NexusModFile>? files = null)
    {
        var fromDesc = TryInferSubPathFromDescription(game, config, descriptionText);
        if (fromDesc is not null) return fromDesc;

        var deployDir = ResolveDeployDirectory(game, config);
        if (string.IsNullOrWhiteSpace(deployDir) || !Directory.Exists(deployDir)) return null;

        // 若为虚幻引擎游戏且存在 <Project>\Content\Paks，给出默认 UE 预览（实际安装时仍会按包内结构精确对齐）
        var ueProject = DetectUnrealProjectFolder(deployDir);
        if (!string.IsNullOrWhiteSpace(ueProject))
        {
            var looksLikeUe4ss = files is not null && files.Any(f =>
                f.Name.Contains("UE4SS", StringComparison.OrdinalIgnoreCase)
                || f.FileName.Contains("UE4SS", StringComparison.OrdinalIgnoreCase));
            if (looksLikeUe4ss && Directory.Exists(Path.Combine(deployDir, ueProject, "Binaries", "Win64")))
                return new ModDeployPathHint(Path.Combine(ueProject, "Binaries", "Win64"), "虚幻引擎识别", FromDescription: false);

            return new ModDeployPathHint(Path.Combine(ueProject, "Content", "Paks", "~mods"), "虚幻引擎识别", FromDescription: false);
        }

        return null;
    }

    /// <summary>
    /// 按游戏引擎目录结构与 MOD 内部文件形态自动推断最佳部署子路径（兜底层）：
    /// - 虚幻引擎（UE4/UE5）：&lt;Project&gt;\Content\Paks\~mods / Binaries\Win64
    /// - Unity + BepInEx / MelonLoader：BepInEx\plugins / Mods
    /// - REDengine（赛博朋克 2077）：archive\pc\mod / r6\scripts / r6\tweaks / CET mods
    /// - RE Engine（卡普空）：reframework\autorun / reframework\plugins
    /// - Creation Engine（老滚/辐射/星空）：Data
    /// </summary>
    internal static string? InferSmartTargetSubPath(
        GameLibraryEntry game,
        GameModConfig config,
        IReadOnlyList<string> stagedRelativeFiles)
    {
        if (stagedRelativeFiles.Count == 0) return null;
        var deployDir = ResolveDeployDirectory(game, config);
        if (string.IsNullOrWhiteSpace(deployDir) || !Directory.Exists(deployDir)) return null;

        var topFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rootFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasPakLike = false;
        var hasDll = false;
        var hasExe = false;
        var hasArchive = false;
        var hasReds = false;
        var hasYaml = false;
        var hasLua = false;
        var hasInitLua = false;
        var hasBethesdaPlugin = false;

        foreach (var rawRel in stagedRelativeFiles)
        {
            var rel = NormalizeRelativePath(rawRel);
            var sepIdx = rel.IndexOf(Path.DirectorySeparatorChar);
            if (sepIdx > 0)
                topFolders.Add(rel[..sepIdx]);
            else
                rootFileNames.Add(rel);

            var fileName = Path.GetFileName(rel);
            if (fileName.Equals("init.lua", StringComparison.OrdinalIgnoreCase))
                hasInitLua = true;

            var ext = Path.GetExtension(rel);
            if (ext.Equals(".pak", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".ucas", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".utoc", StringComparison.OrdinalIgnoreCase))
                hasPakLike = true;
            else if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase))
                hasDll = true;
            else if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase))
                hasExe = true;
            else if (ext.Equals(".archive", StringComparison.OrdinalIgnoreCase))
                hasArchive = true;
            else if (ext.Equals(".reds", StringComparison.OrdinalIgnoreCase))
                hasReds = true;
            else if (ext.Equals(".yaml", StringComparison.OrdinalIgnoreCase) || ext.Equals(".yml", StringComparison.OrdinalIgnoreCase))
                hasYaml = true;
            else if (ext.Equals(".lua", StringComparison.OrdinalIgnoreCase))
                hasLua = true;
            else if (ext.Equals(".esp", StringComparison.OrdinalIgnoreCase)
                     || ext.Equals(".esm", StringComparison.OrdinalIgnoreCase)
                     || ext.Equals(".esl", StringComparison.OrdinalIgnoreCase)
                     || ext.Equals(".bsa", StringComparison.OrdinalIgnoreCase)
                     || ext.Equals(".ba2", StringComparison.OrdinalIgnoreCase))
                hasBethesdaPlugin = true;
        }

        // 1) 若部署目录本身已经是 UE 的 Paks 或 ~mods 目录
        var deployLeaf = Path.GetFileName(deployDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (deployLeaf.Equals("~mods", StringComparison.OrdinalIgnoreCase))
            return null;
        if (deployLeaf.Equals("Paks", StringComparison.OrdinalIgnoreCase))
        {
            if (hasPakLike && !topFolders.Contains("~mods"))
                return "~mods";
            return null;
        }

        // 2) 虚幻引擎（UE4/UE5）游戏根目录检测：<deployDir>\<ProjectName>\Content\Paks
        var ueProject = DetectUnrealProjectFolder(deployDir);
        if (!string.IsNullOrWhiteSpace(ueProject))
        {
            if (topFolders.Contains(ueProject) || topFolders.Contains("Engine"))
                return null;
            if (topFolders.Contains("Content") || topFolders.Contains("Binaries"))
                return ueProject;
            if (topFolders.Contains("~mods"))
                return Path.Combine(ueProject, "Content", "Paks");
            if (topFolders.Contains("Paks"))
                return Path.Combine(ueProject, "Content");

            var hasWin64 = Directory.Exists(Path.Combine(deployDir, ueProject, "Binaries", "Win64"));
            if (hasWin64 && (topFolders.Contains("ue4ss")
                             || rootFileNames.Contains("UE4SS.dll")
                             || rootFileNames.Contains("dwmapi.dll")))
            {
                return Path.Combine(ueProject, "Binaries", "Win64");
            }

            if (hasPakLike && !rootFileNames.Contains("winhttp.dll"))
                return Path.Combine(ueProject, "Content", "Paks", "~mods");
        }

        // 3) REDengine（赛博朋克 2077）检测：archive\pc\content
        if (Directory.Exists(Path.Combine(deployDir, "archive", "pc", "content")))
        {
            if (hasArchive && !topFolders.Contains("archive") && !topFolders.Contains("r6") && !topFolders.Contains("bin") && !topFolders.Contains("red4ext"))
                return Path.Combine("archive", "pc", "mod");
            if (hasReds && !topFolders.Contains("r6") && !topFolders.Contains("archive") && !topFolders.Contains("bin"))
                return Path.Combine("r6", "scripts");
            if (hasYaml && !hasArchive && !hasReds && !topFolders.Contains("r6") && !topFolders.Contains("bin"))
                return Path.Combine("r6", "tweaks");
            if (hasInitLua && !topFolders.Contains("bin")
                && Directory.Exists(Path.Combine(deployDir, "bin", "x64", "plugins", "cyber_engine_tweaks")))
                return Path.Combine("bin", "x64", "plugins", "cyber_engine_tweaks", "mods");
        }

        // 4) RE Engine（怪猎 / 生化 / 龙之信条 2）检测：reframework
        if (Directory.Exists(Path.Combine(deployDir, "reframework")) && !topFolders.Contains("reframework") && !topFolders.Contains("natives"))
        {
            if (hasLua && !hasDll && !hasExe)
                return Path.Combine("reframework", "autorun");
            if (hasDll && !rootFileNames.Contains("dinput8.dll") && !hasExe)
                return Path.Combine("reframework", "plugins");
        }

        // 5) Unity + BepInEx 检测
        var hasBepInEx = Directory.Exists(Path.Combine(deployDir, "BepInEx", "plugins"))
                         || Directory.Exists(Path.Combine(deployDir, "BepInEx", "core"));
        if (hasBepInEx)
        {
            if (topFolders.Contains("BepInEx")
                || rootFileNames.Contains("winhttp.dll")
                || rootFileNames.Contains("doorstop_config.ini"))
                return null;

            if (topFolders.Contains("plugins") || topFolders.Contains("patchers"))
                return "BepInEx";

            if (hasDll && !hasExe && !hasPakLike && !topFolders.Contains("Data") && !topFolders.Contains("bin"))
                return Path.Combine("BepInEx", "plugins");
        }

        // 6) Unity + MelonLoader 检测
        if (Directory.Exists(Path.Combine(deployDir, "MelonLoader"))
            && !topFolders.Contains("MelonLoader")
            && !topFolders.Contains("Mods")
            && !rootFileNames.Contains("version.dll"))
        {
            if (hasDll && !hasExe && !hasPakLike)
                return "Mods";
        }

        // 7) Creation Engine（老滚 / 辐射 / 星空，若部署目录停在游戏根目录而非 Data）
        if (hasBethesdaPlugin
            && !deployLeaf.Equals("Data", StringComparison.OrdinalIgnoreCase)
            && !topFolders.Contains("Data")
            && Directory.Exists(Path.Combine(deployDir, "Data")))
        {
            return "Data";
        }

        return null;
    }

    private static string? DetectUnrealProjectFolder(string gameRootDir)
    {
        try
        {
            foreach (var subDir in Directory.EnumerateDirectories(gameRootDir))
            {
                var name = Path.GetFileName(subDir);
                if (string.IsNullOrWhiteSpace(name)
                    || name.Equals("Engine", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("Redist", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("_CommonRedist", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (Directory.Exists(Path.Combine(subDir, "Content", "Paks")))
                    return name;
            }
        }
        catch { }
        return null;
    }

    // ---- 压缩包 / 文件夹导入 ----

    internal static (bool Ok, InstalledModRecord? Record, string Message) InstallFromArchive(
        GameLibraryEntry game,
        string archivePath,
        ModImportMetadata? meta = null,
        bool enableImmediately = true,
        Guid? replaceModId = null)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
            return (false, null, "找不到指定的 MOD 压缩包。");

        var ext = Path.GetExtension(archivePath).ToLowerInvariant();
        var isArchive = ArchiveExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase);

        var config = LoadConfig(game.Id);
        InstalledModRecord? existingToReplace = replaceModId.HasValue
            ? config.Mods.FirstOrDefault(m => m.Id == replaceModId.Value)
            : null;

        var newId = existingToReplace?.Id ?? Guid.NewGuid();
        var stagingFolderName = $"{newId:N}-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
        var stagingDir = Path.Combine(GetStagingRootDir(game.Id), stagingFolderName);
        var tempExtractDir = stagingDir + "_tmp";

        try
        {
            Directory.CreateDirectory(tempExtractDir);
            if (isArchive)
            {
                if (!ExtractArchiveSafely(archivePath, tempExtractDir, out var extractError))
                {
                    TryDeleteDirectory(tempExtractDir);
                    return (false, null, extractError ?? "压缩包解压失败，请确认文件完整且未加密。");
                }
                NormalizeExtractedRoot(tempExtractDir);
            }
            else
            {
                // 单文件 MOD（如 .pak / .esp / .dll）直接收入暂存目录
                var fileName = Path.GetFileName(archivePath);
                File.Copy(archivePath, Path.Combine(tempExtractDir, fileName), overwrite: true);
            }

            var files = EnumerateRelativeFiles(tempExtractDir);
            if (files.Count == 0)
            {
                TryDeleteDirectory(tempExtractDir);
                return (false, null, "压缩包中没有可安装的 MOD 文件。");
            }

            var totalBytes = files.Sum(rel => new FileInfo(Path.Combine(tempExtractDir, rel)).Length);
            Directory.CreateDirectory(Path.GetDirectoryName(stagingDir)!);
            Directory.Move(tempExtractDir, stagingDir);

            // 若为替换更新，先卸载旧版部署与旧暂存
            var prevSubPath = existingToReplace?.TargetSubPath;
            var wasEnabled = existingToReplace?.Enabled ?? enableImmediately;
            if (existingToReplace is not null)
            {
                DisableModInternal(game, config, existingToReplace);
                TryDeleteDirectory(GetModStagingDir(game.Id, existingToReplace));
                config.Mods.Remove(existingToReplace);
            }

            var archiveName = Path.GetFileName(archivePath);
            var inferredName = InferModNameFromArchive(archiveName);
            var explicitSubPath = SanitizeRelativeSubPath(meta?.TargetSubPath ?? prevSubPath);
            string? effectiveSubPath;
            if (explicitSubPath is not null)
            {
                effectiveSubPath = explicitSubPath;
            }
            else
            {
                // 方案 2 优先：从 MOD 说明提取并经本地目录验证的安装路径（自动与压缩包目录对齐去重）
                var descHint = TryInferSubPathFromDescription(game, config, meta?.DescriptionHint);
                effectiveSubPath = descHint is not null
                    ? AlignTargetSubPathWithArchiveFiles(descHint.RelativeSubPath, files)
                    : InferSmartTargetSubPath(game, config, files);
            }
            var record = new InstalledModRecord
            {
                Id = newId,
                Name = !string.IsNullOrWhiteSpace(meta?.Name) ? meta.Name.Trim() : inferredName,
                Author = meta?.Author?.Trim() ?? "",
                Version = meta?.Version?.Trim() ?? "",
                LatestVersion = meta?.Version?.Trim(),
                Category = meta?.Category?.Trim() ?? "",
                Summary = meta?.Summary?.Trim() ?? "",
                NexusGameDomain = meta?.NexusGameDomain ?? config.NexusGameDomain,
                NexusGameId = meta?.NexusGameId ?? config.NexusGameId,
                NexusModId = meta?.NexusModId,
                NexusFileId = meta?.NexusFileId,
                NexusFileName = meta?.NexusFileName ?? archiveName,
                ThumbnailUrl = meta?.ThumbnailUrl,
                PageUrl = meta?.PageUrl ?? (meta?.NexusModId is > 0 && !string.IsNullOrWhiteSpace(meta.NexusGameDomain ?? config.NexusGameDomain)
                    ? NexusModsClient.GetModPageUrl((meta.NexusGameDomain ?? config.NexusGameDomain)!, meta.NexusModId.Value)
                    : null),
                SourceArchiveName = archiveName,
                StagingFolderName = stagingFolderName,
                TargetSubPath = effectiveSubPath,
                Enabled = false,
                FileCount = files.Count,
                SizeBytes = totalBytes,
                InstalledAt = existingToReplace?.InstalledAt ?? DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };

            config.Mods.Add(record);
            SaveConfig(game.Id, config);

            if (wasEnabled)
            {
                var deployDir = ResolveDeployDirectory(game, config);
                if (!string.IsNullOrWhiteSpace(deployDir))
                {
                    var (deployOk, deployMsg) = EnableModInternal(game, config, record);
                    SaveConfig(game.Id, config);
                    if (!deployOk)
                        return (true, record, $"已导入「{record.Name}」（{files.Count} 个文件），但自动启用失败：{deployMsg}");
                    var subHint = !string.IsNullOrWhiteSpace(record.TargetSubPath) ? $" → {record.TargetSubPath}" : "";
                    return (true, record, $"已安装并启用「{record.Name}」（{files.Count} 个文件{subHint}）");
                }
                return (true, record, $"已导入「{record.Name}」（未识别到游戏目录，请在 MOD 设置中指定部署目录后再启用）");
            }

            return (true, record, $"已导入「{record.Name}」（{files.Count} 个文件，当前未启用）");
        }
        catch (Exception ex)
        {
            TryDeleteDirectory(tempExtractDir);
            TryDeleteDirectory(stagingDir);
            DebugLog.Write("[MOD] 导入 MOD 失败：" + ex.Message);
            return (false, null, "导入失败：" + ex.Message);
        }
    }

    internal static (bool Ok, InstalledModRecord? Record, string Message) InstallFromFolder(
        GameLibraryEntry game,
        string sourceFolder,
        ModImportMetadata? meta = null,
        bool enableImmediately = true)
    {
        if (string.IsNullOrWhiteSpace(sourceFolder) || !Directory.Exists(sourceFolder))
            return (false, null, "找不到指定的 MOD 文件夹。");

        var config = LoadConfig(game.Id);
        var newId = Guid.NewGuid();
        var stagingFolderName = $"{newId:N}-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
        var stagingDir = Path.Combine(GetStagingRootDir(game.Id), stagingFolderName);

        try
        {
            CopyDirectoryRecursive(sourceFolder, stagingDir);
            var files = EnumerateRelativeFiles(stagingDir);
            if (files.Count == 0)
            {
                TryDeleteDirectory(stagingDir);
                return (false, null, "所选文件夹为空，没有可安装的 MOD 文件。");
            }

            var totalBytes = files.Sum(rel => new FileInfo(Path.Combine(stagingDir, rel)).Length);
            var folderName = Path.GetFileName(sourceFolder.TrimEnd('\\', '/'));
            var effectiveSubPath = SanitizeRelativeSubPath(meta?.TargetSubPath)
                ?? InferSmartTargetSubPath(game, config, files);
            var record = new InstalledModRecord
            {
                Id = newId,
                Name = !string.IsNullOrWhiteSpace(meta?.Name) ? meta.Name.Trim() : folderName,
                Author = meta?.Author?.Trim() ?? "",
                Version = meta?.Version?.Trim() ?? "",
                Category = meta?.Category?.Trim() ?? "本地文件夹",
                Summary = meta?.Summary?.Trim() ?? "",
                SourceArchiveName = folderName,
                StagingFolderName = stagingFolderName,
                TargetSubPath = effectiveSubPath,
                Enabled = false,
                FileCount = files.Count,
                SizeBytes = totalBytes,
                InstalledAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };

            config.Mods.Add(record);
            SaveConfig(game.Id, config);

            if (enableImmediately && !string.IsNullOrWhiteSpace(ResolveDeployDirectory(game, config)))
            {
                var (deployOk, deployMsg) = EnableModInternal(game, config, record);
                SaveConfig(game.Id, config);
                if (!deployOk)
                    return (true, record, $"已导入「{record.Name}」，但启用失败：{deployMsg}");
                var subHint = !string.IsNullOrWhiteSpace(record.TargetSubPath) ? $" → {record.TargetSubPath}" : "";
                return (true, record, $"已导入并启用「{record.Name}」（{files.Count} 个文件{subHint}）");
            }
            return (true, record, $"已导入「{record.Name}」（{files.Count} 个文件）");
        }
        catch (Exception ex)
        {
            TryDeleteDirectory(stagingDir);
            return (false, null, "导入文件夹失败：" + ex.Message);
        }
    }

    // ---- 启用 / 禁用 / 卸载 / 重排 / 改子路径 ----

    internal static (bool Ok, string Message) SetModEnabled(GameLibraryEntry game, Guid modId, bool enable)
    {
        var config = LoadConfig(game.Id);
        var mod = config.Mods.FirstOrDefault(m => m.Id == modId);
        if (mod is null) return (false, "找不到指定的 MOD 记录。");

        if (enable == mod.Enabled)
            return (true, enable ? $"「{mod.Name}」已处于启用状态" : $"「{mod.Name}」已处于禁用状态");

        var result = enable
            ? EnableModInternal(game, config, mod)
            : DisableModInternal(game, config, mod);
        SaveConfig(game.Id, config);
        return result;
    }

    internal static (bool Ok, string Message) UninstallMod(GameLibraryEntry game, Guid modId)
    {
        var config = LoadConfig(game.Id);
        var mod = config.Mods.FirstOrDefault(m => m.Id == modId);
        if (mod is null) return (false, "找不到指定的 MOD 记录。");

        if (mod.Enabled)
            DisableModInternal(game, config, mod);

        TryDeleteDirectory(GetModStagingDir(game.Id, mod));
        config.Mods.Remove(mod);
        SaveConfig(game.Id, config);
        return (true, $"已卸载「{mod.Name}」并清理相关文件");
    }

    internal static (bool Ok, string Message) MoveModOrder(GameLibraryEntry game, Guid modId, int delta)
    {
        if (delta == 0) return (true, "");
        var config = LoadConfig(game.Id);
        var idx = config.Mods.FindIndex(m => m.Id == modId);
        if (idx < 0) return (false, "找不到指定的 MOD 记录。");

        var targetIdx = Math.Clamp(idx + Math.Sign(delta), 0, config.Mods.Count - 1);
        if (targetIdx == idx) return (true, "");

        var mod = config.Mods[idx];
        config.Mods.RemoveAt(idx);
        config.Mods.Insert(targetIdx, mod);

        // 若有已启用的 MOD，按最新顺序重新部署确保优先级即时生效
        if (config.Mods.Any(m => m.Enabled))
            RedeployAllEnabledInternal(game, config);

        SaveConfig(game.Id, config);
        return (true, $"已调整「{mod.Name}」加载顺序至第 {targetIdx + 1} 位");
    }

    internal static (bool Ok, string Message) UpdateModTargetSubPath(GameLibraryEntry game, Guid modId, string? newSubPath)
    {
        var config = LoadConfig(game.Id);
        var mod = config.Mods.FirstOrDefault(m => m.Id == modId);
        if (mod is null) return (false, "找不到指定的 MOD 记录。");

        var sanitized = SanitizeRelativeSubPath(newSubPath);
        if (string.Equals(mod.TargetSubPath ?? "", sanitized ?? "", StringComparison.OrdinalIgnoreCase))
            return (true, "目标子路径未变化");

        var wasEnabled = mod.Enabled;
        if (wasEnabled) DisableModInternal(game, config, mod);
        mod.TargetSubPath = sanitized;
        if (wasEnabled)
        {
            var (ok, msg) = EnableModInternal(game, config, mod);
            SaveConfig(game.Id, config);
            return (ok, ok ? $"已更新路径并重新部署「{mod.Name}」" : msg);
        }

        SaveConfig(game.Id, config);
        return (true, $"已更新「{mod.Name}」的目标子路径");
    }

    internal static (bool Ok, string Message) SetAllModsEnabled(GameLibraryEntry game, bool enable)
    {
        var config = LoadConfig(game.Id);
        if (config.Mods.Count == 0) return (true, "当前没有已安装的 MOD");

        var deployDir = ResolveDeployDirectory(game, config);
        if (enable && string.IsNullOrWhiteSpace(deployDir))
            return (false, "未找到游戏目录，请先在 MOD 设置中指定部署目录。");

        var changed = 0;
        var failed = 0;
        if (enable)
        {
            foreach (var mod in config.Mods)
            {
                if (mod.Enabled) continue;
                var (ok, _) = EnableModInternal(game, config, mod);
                if (ok) changed++; else failed++;
            }
        }
        else
        {
            // 按逆序禁用，确保恢复顺序合理
            for (var i = config.Mods.Count - 1; i >= 0; i--)
            {
                var mod = config.Mods[i];
                if (!mod.Enabled) continue;
                var (ok, _) = DisableModInternal(game, config, mod);
                if (ok) changed++; else failed++;
            }
        }

        SaveConfig(game.Id, config);
        var actionText = enable ? "启用" : "禁用";
        return failed == 0
            ? (true, $"已{actionText} {changed} 个 MOD")
            : (false, $"已{actionText} {changed} 个 MOD，{failed} 个失败");
    }

    internal static (bool Ok, string Message) ChangeDeployDirectory(GameLibraryEntry game, string? newCustomDeployDir)
    {
        var config = LoadConfig(game.Id);
        var normalizedNew = string.IsNullOrWhiteSpace(newCustomDeployDir) ? null : Path.GetFullPath(newCustomDeployDir.Trim());
        if (normalizedNew is not null && !Directory.Exists(normalizedNew))
            return (false, "所选目录不存在。");

        var previouslyEnabled = config.Mods.Where(m => m.Enabled).Select(m => m.Id).ToHashSet();
        // 先在旧目录干净卸载所有已启用 MOD
        for (var i = config.Mods.Count - 1; i >= 0; i--)
        {
            if (config.Mods[i].Enabled)
                DisableModInternal(game, config, config.Mods[i]);
        }

        config.CustomDeployDirectory = normalizedNew;
        var deployDir = ResolveDeployDirectory(game, config);
        var redeployed = 0;
        if (!string.IsNullOrWhiteSpace(deployDir))
        {
            foreach (var mod in config.Mods)
            {
                if (!previouslyEnabled.Contains(mod.Id)) continue;
                var (ok, _) = EnableModInternal(game, config, mod);
                if (ok) redeployed++;
            }
        }

        SaveConfig(game.Id, config);
        return previouslyEnabled.Count > 0
            ? (true, $"已切换部署目录并重新部署 {redeployed}/{previouslyEnabled.Count} 个已启用 MOD")
            : (true, "已更新 MOD 部署目录");
    }

    // ---- 冲突检测 ----

    internal static Dictionary<Guid, ModConflictInfo> DetectConflicts(Guid gameId, GameModConfig config)
    {
        var fileOwners = new Dictionary<string, List<InstalledModRecord>>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in config.Mods)
        {
            if (!mod.Enabled) continue;
            var paths = mod.DeployedRelativePaths.Count > 0
                ? mod.DeployedRelativePaths
                : ComputeEffectiveRelativePaths(gameId, mod);

            foreach (var rel in paths)
            {
                if (!fileOwners.TryGetValue(rel, out var list))
                {
                    list = [];
                    fileOwners[rel] = list;
                }
                list.Add(mod);
            }
        }

        var conflicts = new Dictionary<Guid, (HashSet<string> Names, int Count)>();
        foreach (var (_, owners) in fileOwners)
        {
            if (owners.Count <= 1) continue;
            foreach (var mod in owners)
            {
                if (!conflicts.TryGetValue(mod.Id, out var entry))
                    entry = (new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0);
                foreach (var other in owners)
                {
                    if (other.Id != mod.Id) entry.Names.Add(other.Name);
                }
                entry.Count++;
                conflicts[mod.Id] = entry;
            }
        }

        return conflicts.ToDictionary(
            kv => kv.Key,
            kv => new ModConflictInfo(kv.Key, kv.Value.Names.ToList(), kv.Value.Count));
    }

    // ---- 已下载 Nexus MOD / 文件匹配（防重复下载） ----

    internal static List<InstalledModRecord> FindInstalledRecordsForNexusMod(
        GameModConfig config,
        string? gameDomain,
        int nexusModId)
    {
        if (nexusModId <= 0 || config.Mods.Count == 0) return [];
        return config.Mods
            .Where(m => m.NexusModId == nexusModId
                        && (string.IsNullOrWhiteSpace(m.NexusGameDomain)
                            || string.IsNullOrWhiteSpace(gameDomain)
                            || string.Equals(m.NexusGameDomain, gameDomain, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    internal static InstalledModRecord? FindDownloadedRecordForFile(
        GameModConfig config,
        string? gameDomain,
        int nexusModId,
        int fileId,
        string? fileName = null,
        string? version = null,
        int categoryId = 0)
    {
        var candidates = FindInstalledRecordsForNexusMod(config, gameDomain, nexusModId);
        if (candidates.Count == 0) return null;

        // 1) 精确匹配 FileId
        if (fileId > 0)
        {
            var exactFile = candidates.FirstOrDefault(m => m.NexusFileId == fileId);
            if (exactFile is not null) return exactFile;
        }

        // 2) 匹配文件名（兼容旧记录或同文件重传）
        if (!string.IsNullOrWhiteSpace(fileName))
        {
            var byName = candidates.FirstOrDefault(m =>
                string.Equals(m.NexusFileName, fileName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(m.SourceArchiveName, fileName, StringComparison.OrdinalIgnoreCase));
            if (byName is not null) return byName;
        }

        // 3) 兼容未记录 FileId 的旧记录：若为主文件且版本一致（或未记录版本）则视为已下载
        if (categoryId == 1)
        {
            var byMainVersion = candidates.FirstOrDefault(m =>
                (m.NexusFileId is null or <= 0)
                && (string.IsNullOrWhiteSpace(version)
                    || string.IsNullOrWhiteSpace(m.Version)
                    || string.Equals(m.Version.Trim(), version.Trim(), StringComparison.OrdinalIgnoreCase)));
            if (byMainVersion is not null) return byMainVersion;
        }

        return null;
    }

    internal static bool HasNewerNexusVersion(List<InstalledModRecord> installedRecords, string? remoteVersion)
    {
        if (installedRecords.Count == 0 || string.IsNullOrWhiteSpace(remoteVersion)) return false;
        var remote = remoteVersion.Trim();
        if (installedRecords.Any(m =>
                !string.IsNullOrWhiteSpace(m.Version)
                && string.Equals(m.Version.Trim(), remote, StringComparison.OrdinalIgnoreCase)))
            return false;
        return installedRecords.Any(m => !string.IsNullOrWhiteSpace(m.Version));
    }

    // ---- 前置依赖安装状态检测（管理器记录 + 游戏目录框架特征探测） ----

    private static readonly Regex ReqNormalizeRegex = new(@"[^a-z0-9]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    internal static ModRequirementCheckResult CheckRequirementStatus(
        GameLibraryEntry game,
        GameModConfig config,
        NexusModRequirement req)
    {
        // 1) 优先按 NexusModId 精确匹配管理器中已安装的 MOD
        if (req.ModId is > 0)
        {
            var exact = config.Mods.FirstOrDefault(m => m.NexusModId == req.ModId.Value);
            if (exact is not null)
            {
                return new ModRequirementCheckResult(
                    exact.Enabled ? ModRequirementInstallState.InstalledEnabled : ModRequirementInstallState.InstalledDisabled,
                    exact);
            }
        }

        // 2) 按名称模糊匹配管理器中通过本地导入/其他渠道安装的 MOD（例如本地导入的 BepInExPack）
        var reqNorm = NormalizeRequirementName(req.Name);
        if (reqNorm.Length >= 4)
        {
            var matchedByName = config.Mods.FirstOrDefault(m =>
            {
                var nameNorm = NormalizeRequirementName(m.Name);
                var archNorm = NormalizeRequirementName(m.SourceArchiveName);
                return MatchesRequirementToken(reqNorm, nameNorm) || MatchesRequirementToken(reqNorm, archNorm);
            });
            if (matchedByName is not null)
            {
                return new ModRequirementCheckResult(
                    matchedByName.Enabled ? ModRequirementInstallState.InstalledEnabled : ModRequirementInstallState.InstalledDisabled,
                    matchedByName);
            }
        }

        // 3) 探测游戏根目录 / 部署目录中是否已手动安装常见底层框架或同名插件
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var gameRoot = ResolveGameRootDirectory(game);
        if (!string.IsNullOrWhiteSpace(gameRoot) && Directory.Exists(gameRoot)) roots.Add(gameRoot);
        var deployDir = ResolveDeployDirectory(game, config);
        if (!string.IsNullOrWhiteSpace(deployDir) && Directory.Exists(deployDir)) roots.Add(deployDir);

        foreach (var root in roots)
        {
            var hint = DetectFrameworkOrPluginInDirectory(root, reqNorm);
            if (hint is not null)
                return new ModRequirementCheckResult(ModRequirementInstallState.DetectedInGameDir, null, hint);
        }

        return new ModRequirementCheckResult(ModRequirementInstallState.Missing);
    }

    private static string NormalizeRequirementName(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? "" : ReqNormalizeRegex.Replace(raw.ToLowerInvariant(), "");

    private static bool MatchesRequirementToken(string reqNorm, string candidateNorm)
    {
        if (reqNorm.Length < 4 || candidateNorm.Length < 4) return false;
        if (reqNorm == candidateNorm) return true;
        if (candidateNorm.Contains(reqNorm, StringComparison.Ordinal)) return true;
        if (reqNorm.Length >= 6 && reqNorm.Contains(candidateNorm, StringComparison.Ordinal) && candidateNorm.Length >= 6) return true;
        // 常见短名称前缀匹配（如 "bepinex" <-> "bepinexpackvalheim"、"jotunnthevalheimlibrary" <-> "jotunn"）
        if (reqNorm.StartsWith("bepinex", StringComparison.Ordinal) && candidateNorm.Contains("bepinex", StringComparison.Ordinal)) return true;
        if (reqNorm.StartsWith("jotunn", StringComparison.Ordinal) && candidateNorm.Contains("jotunn", StringComparison.Ordinal)) return true;
        return false;
    }

    private static string? DetectFrameworkOrPluginInDirectory(string rootDir, string reqNorm)
    {
        if (string.IsNullOrWhiteSpace(reqNorm)) return null;
        try
        {
            if (reqNorm.Contains("bepinex", StringComparison.Ordinal))
            {
                if (Directory.Exists(Path.Combine(rootDir, "BepInEx", "core"))
                    || File.Exists(Path.Combine(rootDir, "BepInEx", "core", "BepInEx.dll"))
                    || (File.Exists(Path.Combine(rootDir, "winhttp.dll")) && File.Exists(Path.Combine(rootDir, "doorstop_config.ini"))))
                    return "BepInEx";
            }
            if (reqNorm.Contains("melonloader", StringComparison.Ordinal)
                && Directory.Exists(Path.Combine(rootDir, "MelonLoader")))
                return "MelonLoader";

            if (reqNorm.Contains("skse", StringComparison.Ordinal)
                && (File.Exists(Path.Combine(rootDir, "skse64_loader.exe")) || File.Exists(Path.Combine(rootDir, "skse_loader.exe"))))
                return "SKSE";

            if (reqNorm.Contains("f4se", StringComparison.Ordinal)
                && File.Exists(Path.Combine(rootDir, "f4se_loader.exe")))
                return "F4SE";

            if (reqNorm.Contains("sfse", StringComparison.Ordinal)
                && File.Exists(Path.Combine(rootDir, "sfse_loader.exe")))
                return "SFSE";

            if (reqNorm.Contains("red4ext", StringComparison.Ordinal)
                && (File.Exists(Path.Combine(rootDir, "red4ext", "RED4ext.dll")) || Directory.Exists(Path.Combine(rootDir, "red4ext"))))
                return "RED4ext";

            if (reqNorm.Contains("cyberenginetweaks", StringComparison.Ordinal)
                && Directory.Exists(Path.Combine(rootDir, "bin", "x64", "plugins", "cyber_engine_tweaks")))
                return "Cyber Engine Tweaks";

            if (reqNorm.Contains("redscript", StringComparison.Ordinal)
                && File.Exists(Path.Combine(rootDir, "engine", "tools", "scc.exe")))
                return "redscript";

            if (reqNorm.Contains("reframework", StringComparison.Ordinal)
                && (Directory.Exists(Path.Combine(rootDir, "reframework")) || File.Exists(Path.Combine(rootDir, "dinput8.dll"))))
                return "REFramework";

            if (reqNorm.Contains("smapi", StringComparison.Ordinal)
                && File.Exists(Path.Combine(rootDir, "StardewModdingAPI.exe")))
                return "SMAPI";

            if (reqNorm.Contains("ue4ss", StringComparison.Ordinal)
                && (Directory.Exists(Path.Combine(rootDir, "ue4ss")) || File.Exists(Path.Combine(rootDir, "UE4SS.dll"))))
                return "UE4SS";

            // 检查 BepInEx\plugins 中是否已有对应前置插件（例如 Jotunn.dll / Jotunn 文件夹）
            var bepPlugins = Path.Combine(rootDir, "BepInEx", "plugins");
            if (Directory.Exists(bepPlugins))
            {
                var shortKey = reqNorm.StartsWith("jotunn", StringComparison.Ordinal) ? "jotunn" : reqNorm;
                if (shortKey.Length >= 5)
                {
                    foreach (var entry in Directory.EnumerateFileSystemEntries(bepPlugins))
                    {
                        var entryNorm = NormalizeRequirementName(Path.GetFileNameWithoutExtension(entry));
                        if (entryNorm.Length >= 4 && (entryNorm.Contains(shortKey, StringComparison.Ordinal) || shortKey.Contains(entryNorm, StringComparison.Ordinal)))
                            return Path.GetFileName(entry);
                    }
                }
            }
        }
        catch { }
        return null;
    }

    // ---- 浏览器下载目录扫描（免费账号网页下载自动匹配） ----

    internal static List<DetectedDownloadArchive> ScanSystemDownloads(string? expectedFileName = null, int? nexusModId = null)
    {
        var downloadsDir = NexusWebSessionService.GetSystemDownloadsDirectory();
        if (!Directory.Exists(downloadsDir)) return [];

        var modIdToken = nexusModId is > 0 ? $"-{nexusModId.Value}-" : null;
        var expectedStem = !string.IsNullOrWhiteSpace(expectedFileName)
            ? Path.GetFileNameWithoutExtension(expectedFileName)
            : null;

        var results = new List<DetectedDownloadArchive>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(downloadsDir))
            {
                var ext = Path.GetExtension(path);
                if (!ArchiveExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase)) continue;
                var info = new FileInfo(path);
                var name = info.Name;
                var exact = (!string.IsNullOrWhiteSpace(expectedFileName)
                             && name.Equals(expectedFileName, StringComparison.OrdinalIgnoreCase))
                            || (!string.IsNullOrWhiteSpace(expectedStem)
                                && name.Contains(expectedStem, StringComparison.OrdinalIgnoreCase))
                            || (modIdToken is not null && name.Contains(modIdToken, StringComparison.OrdinalIgnoreCase));

                // 只列精确匹配项或最近 72 小时内的压缩包，避免列表过杂
                if (!exact && (DateTimeOffset.UtcNow - info.LastWriteTimeUtc) > TimeSpan.FromHours(72))
                    continue;

                results.Add(new DetectedDownloadArchive(
                    path, name, info.Length, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero), exact));
            }
        }
        catch { }

        return results
            .OrderByDescending(x => x.IsExactMatch)
            .ThenByDescending(x => x.LastWriteTime)
            .Take(12)
            .ToList();
    }

    // ---- 核心部署 / 还原内部实现 ----

    private static (bool Ok, string Message) EnableModInternal(GameLibraryEntry game, GameModConfig config, InstalledModRecord mod)
    {
        var deployDir = ResolveDeployDirectory(game, config);
        if (string.IsNullOrWhiteSpace(deployDir) || !Directory.Exists(deployDir))
            return (false, "未找到有效的游戏部署目录，请在 MOD 设置中手动指定。");

        var stagingDir = GetModStagingDir(game.Id, mod);
        if (!Directory.Exists(stagingDir))
            return (false, "该 MOD 的本地暂存文件缺失，请重新安装。");

        var backupsDir = GetBackupsDir(game.Id);
        var stagedFiles = EnumerateRelativeFiles(stagingDir);
        if (stagedFiles.Count == 0)
            return (false, "该 MOD 不包含可部署的文件。");

        var ownedByOtherEnabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var other in config.Mods)
        {
            if (other.Id == mod.Id || !other.Enabled) continue;
            foreach (var p in other.DeployedRelativePaths) ownedByOtherEnabled.Add(p);
        }

        var subPath = SanitizeRelativeSubPath(mod.TargetSubPath);
        var deployFullRoot = Path.GetFullPath(deployDir);
        var deployedList = new List<string>(stagedFiles.Count);

        try
        {
            foreach (var stagedRel in stagedFiles)
            {
                var relTarget = string.IsNullOrWhiteSpace(subPath)
                    ? stagedRel
                    : Path.Combine(subPath, stagedRel);
                var normalizedRel = NormalizeRelativePath(relTarget);

                var destPath = Path.GetFullPath(Path.Combine(deployFullRoot, normalizedRel));
                if (!IsSubPathOf(destPath, deployFullRoot))
                    continue;

                // 若目标已有原始游戏文件（不属于任何其他已启用 MOD），且尚未备份，则先备份原文件
                if (File.Exists(destPath) && !ownedByOtherEnabled.Contains(normalizedRel))
                {
                    var backupPath = Path.Combine(backupsDir, normalizedRel);
                    if (!File.Exists(backupPath))
                    {
                        var backupParent = Path.GetDirectoryName(backupPath);
                        if (!string.IsNullOrWhiteSpace(backupParent)) Directory.CreateDirectory(backupParent);
                        File.Copy(destPath, backupPath, overwrite: false);
                    }
                }

                var destParent = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrWhiteSpace(destParent)) Directory.CreateDirectory(destParent);

                var srcPath = Path.Combine(stagingDir, stagedRel);
                File.Copy(srcPath, destPath, overwrite: true);
                deployedList.Add(normalizedRel);
            }

            mod.DeployedRelativePaths = deployedList;
            mod.Enabled = true;
            mod.UpdatedAt = DateTimeOffset.UtcNow;

            // 如果有更高优先级的已启用 MOD 排在当前 MOD 后面且存在冲突文件，重新盖上高优先级版本
            var modIdx = config.Mods.FindIndex(m => m.Id == mod.Id);
            if (modIdx >= 0 && modIdx < config.Mods.Count - 1)
            {
                var deployedSet = new HashSet<string>(deployedList, StringComparer.OrdinalIgnoreCase);
                for (var i = modIdx + 1; i < config.Mods.Count; i++)
                {
                    var higher = config.Mods[i];
                    if (!higher.Enabled) continue;
                    if (higher.DeployedRelativePaths.Any(p => deployedSet.Contains(p)))
                        ReapplyModFilesToDisk(game.Id, deployFullRoot, higher);
                }
            }

            return (true, $"已启用「{mod.Name}」（部署 {deployedList.Count} 个文件）");
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[MOD] 启用 {mod.Name} 失败：{ex.Message}");
            return (false, $"部署失败（请检查游戏是否正在运行或目录权限）：{ex.Message}");
        }
    }

    private static (bool Ok, string Message) DisableModInternal(GameLibraryEntry game, GameModConfig config, InstalledModRecord mod)
    {
        var deployDir = ResolveDeployDirectory(game, config);
        var backupsDir = GetBackupsDir(game.Id);
        var deployFullRoot = !string.IsNullOrWhiteSpace(deployDir) ? Path.GetFullPath(deployDir) : null;

        var pathsToUndo = mod.DeployedRelativePaths.ToList();
        mod.Enabled = false;
        mod.DeployedRelativePaths = [];

        if (deployFullRoot is null || !Directory.Exists(deployFullRoot))
            return (true, $"已禁用「{mod.Name}」");

        try
        {
            foreach (var rel in pathsToUndo)
            {
                var normalizedRel = NormalizeRelativePath(rel);
                var destPath = Path.GetFullPath(Path.Combine(deployFullRoot, normalizedRel));
                if (!IsSubPathOf(destPath, deployFullRoot)) continue;

                // 查找仍处于启用状态且优先级最高（靠后）的替代 MOD
                InstalledModRecord? fallbackWinner = null;
                for (var i = config.Mods.Count - 1; i >= 0; i--)
                {
                    var candidate = config.Mods[i];
                    if (candidate.Id == mod.Id || !candidate.Enabled) continue;
                    if (candidate.DeployedRelativePaths.Any(p => string.Equals(p, normalizedRel, StringComparison.OrdinalIgnoreCase)))
                    {
                        fallbackWinner = candidate;
                        break;
                    }
                }

                if (fallbackWinner is not null)
                {
                    var winnerSrc = ResolveStagedFileForDeployedRel(game.Id, fallbackWinner, normalizedRel);
                    if (winnerSrc is not null && File.Exists(winnerSrc))
                    {
                        var parent = Path.GetDirectoryName(destPath);
                        if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
                        File.Copy(winnerSrc, destPath, overwrite: true);
                        continue;
                    }
                }

                // 无其他 MOD 占用：若有原游戏备份则还原，否则删除文件并清理空目录
                var backupPath = Path.Combine(backupsDir, normalizedRel);
                if (File.Exists(backupPath))
                {
                    var parent = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
                    File.Copy(backupPath, destPath, overwrite: true);
                    try
                    {
                        File.Delete(backupPath);
                        CleanEmptyParentDirectories(Path.GetDirectoryName(backupPath), backupsDir);
                    }
                    catch { }
                }
                else
                {
                    if (File.Exists(destPath)) File.Delete(destPath);
                    CleanEmptyParentDirectories(Path.GetDirectoryName(destPath), deployFullRoot);
                }
            }

            return (true, $"已禁用「{mod.Name}」并还原文件");
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[MOD] 禁用 {mod.Name} 时出错：{ex.Message}");
            return (false, $"禁用时部分文件无法移除（请确认游戏未运行）：{ex.Message}");
        }
    }

    private static void RedeployAllEnabledInternal(GameLibraryEntry game, GameModConfig config)
    {
        var deployDir = ResolveDeployDirectory(game, config);
        if (string.IsNullOrWhiteSpace(deployDir) || !Directory.Exists(deployDir)) return;
        var deployFullRoot = Path.GetFullPath(deployDir);
        foreach (var mod in config.Mods)
        {
            if (mod.Enabled)
                ReapplyModFilesToDisk(game.Id, deployFullRoot, mod);
        }
    }

    private static void ReapplyModFilesToDisk(Guid gameId, string deployFullRoot, InstalledModRecord mod)
    {
        var stagingDir = GetModStagingDir(gameId, mod);
        if (!Directory.Exists(stagingDir)) return;
        var subPath = SanitizeRelativeSubPath(mod.TargetSubPath);
        foreach (var stagedRel in EnumerateRelativeFiles(stagingDir))
        {
            var relTarget = string.IsNullOrWhiteSpace(subPath) ? stagedRel : Path.Combine(subPath, stagedRel);
            var normalizedRel = NormalizeRelativePath(relTarget);
            var destPath = Path.GetFullPath(Path.Combine(deployFullRoot, normalizedRel));
            if (!IsSubPathOf(destPath, deployFullRoot)) continue;
            var parent = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
            File.Copy(Path.Combine(stagingDir, stagedRel), destPath, overwrite: true);
        }
    }

    private static string? ResolveStagedFileForDeployedRel(Guid gameId, InstalledModRecord mod, string deployedRel)
    {
        var stagingDir = GetModStagingDir(gameId, mod);
        var subPath = SanitizeRelativeSubPath(mod.TargetSubPath);
        var innerRel = deployedRel;
        if (!string.IsNullOrWhiteSpace(subPath))
        {
            var prefix = NormalizeRelativePath(subPath) + Path.DirectorySeparatorChar;
            if (!deployedRel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return null;
            innerRel = deployedRel[prefix.Length..];
        }
        return Path.Combine(stagingDir, innerRel);
    }

    private static List<string> ComputeEffectiveRelativePaths(Guid gameId, InstalledModRecord mod)
    {
        var stagingDir = GetModStagingDir(gameId, mod);
        if (!Directory.Exists(stagingDir)) return [];
        var subPath = SanitizeRelativeSubPath(mod.TargetSubPath);
        return EnumerateRelativeFiles(stagingDir)
            .Select(r => NormalizeRelativePath(string.IsNullOrWhiteSpace(subPath) ? r : Path.Combine(subPath, r)))
            .ToList();
    }

    // ---- 安全解压与结构整理 ----

    internal static bool ExtractArchiveSafely(string archivePath, string destDir, out string? error)
    {
        error = null;
        var ext = Path.GetExtension(archivePath).ToLowerInvariant();
        var root = Path.GetFullPath(destDir);
        Directory.CreateDirectory(root);

        // 1) 标准 ZIP 优先用 System.IO.Compression（速度快且稳定）
        if (ext == ".zip")
        {
            try
            {
                using var zip = ZipFile.OpenRead(archivePath);
                foreach (var entry in zip.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue; // 目录项
                    var safeName = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                    var full = Path.GetFullPath(Path.Combine(root, safeName));
                    if (!IsSubPathOf(full, root)) continue;
                    var parent = Path.GetDirectoryName(full);
                    if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
                    entry.ExtractToFile(full, overwrite: true);
                }
                return true;
            }
            catch (Exception ex)
            {
                DebugLog.Write($"[MOD] ZipFile 解压失败，回退 SharpCompress：{ex.Message}");
            }
        }

        // 2) SharpCompress（覆盖 7z / RAR4 / RAR5 / 非标 ZIP）
        try
        {
            using var archive = ArchiveFactory.Open(archivePath);
            foreach (var entry in archive.Entries)
            {
                if (entry.IsDirectory || string.IsNullOrEmpty(entry.Key)) continue;
                var safeName = entry.Key.Replace('/', Path.DirectorySeparatorChar).TrimStart('\\');
                var full = Path.GetFullPath(Path.Combine(root, safeName));
                if (!IsSubPathOf(full, root)) continue;
                var parent = Path.GetDirectoryName(full);
                if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
                entry.WriteToFile(full, new ExtractionOptions { ExtractFullPath = false, Overwrite = true });
            }
            return true;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[MOD] SharpCompress 解压失败：{ex.Message}");
            error = $"解压失败（{ex.Message}）";
        }

        // 3) 兜底使用 Windows 自带 bsdtar（支持部分特殊 7z/Solid 压缩包）
        if (TryExtractWithBsdtar(archivePath, root))
        {
            error = null;
            return true;
        }

        return false;
    }

    private static bool TryExtractWithBsdtar(string archivePath, string destDir)
    {
        try
        {
            var tar = Path.Combine(Environment.SystemDirectory, "tar.exe");
            if (!File.Exists(tar)) return false;
            var psi = new ProcessStartInfo(tar)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-xf");
            psi.ArgumentList.Add(archivePath);
            psi.ArgumentList.Add("-C");
            psi.ArgumentList.Add(destDir);
            using var p = Process.Start(psi);
            if (p is null) return false;
            p.WaitForExit(120_000);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    /// <summary>
    /// 去掉压缩包中多余的单层包装文件夹（例如 "MyMod-107-1-0/bin/x64/..." -> "bin/x64/..."），
    /// 同时保留已知的游戏顶级目录名（如 bin / Data / Mods / BepInEx / archive / r6 等）。
    /// </summary>
    internal static void NormalizeExtractedRoot(string rootDir)
    {
        // 移除 macOS 元数据目录
        var macOsx = Path.Combine(rootDir, "__MACOSX");
        TryDeleteDirectory(macOsx);

        for (var depth = 0; depth < 2; depth++)
        {
            var topFiles = Directory.GetFiles(rootDir);
            var topDirs = Directory.GetDirectories(rootDir);
            if (topFiles.Length != 0 || topDirs.Length != 1) break;

            var singleDir = topDirs[0];
            var dirName = Path.GetFileName(singleDir);
            if (PreservedGameRootFolders.Contains(dirName)) break;

            // 将子目录内容上移一层
            var tempMove = Path.Combine(rootDir, "__unwrap_" + Guid.NewGuid().ToString("N"));
            Directory.Move(singleDir, tempMove);
            try
            {
                foreach (var subDir in Directory.GetDirectories(tempMove))
                    Directory.Move(subDir, Path.Combine(rootDir, Path.GetFileName(subDir)));
                foreach (var file in Directory.GetFiles(tempMove))
                    File.Move(file, Path.Combine(rootDir, Path.GetFileName(file)));
            }
            finally
            {
                TryDeleteDirectory(tempMove);
            }
        }
    }

    internal static string InferModNameFromArchive(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        // 去掉 Nexus 标准命名尾巴：Name-12345-1-0-1700000000
        var stripped = Regex.Replace(stem, @"-\d+-[\dA-Za-z._-]+-\d{9,}$", "");
        if (string.IsNullOrWhiteSpace(stripped)) stripped = stem;
        return stripped.Replace('_', ' ').Trim();
    }

    internal static string? SanitizeRelativeSubPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var cleaned = raw.Trim().Replace('/', Path.DirectorySeparatorChar).Trim(Path.DirectorySeparatorChar);
        if (cleaned.Length == 0 || Path.IsPathRooted(cleaned)) return null;
        var parts = cleaned.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p is "." or "..")) return null;
        return string.Join(Path.DirectorySeparatorChar, parts);
    }

    internal static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):0.##} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):0.##} GB";
    }

    internal static string FormatCount(int count)
    {
        if (count >= 1_000_000) return $"{count / 1_000_000.0:0.#}M";
        if (count >= 1_000) return $"{count / 1_000.0:0.#}K";
        return count.ToString();
    }

    // ---- 文件系统辅助 ----

    private static List<string> EnumerateRelativeFiles(string rootDir)
    {
        if (!Directory.Exists(rootDir)) return [];
        var list = new List<string>();
        foreach (var file in Directory.EnumerateFiles(rootDir, "*", SearchOption.AllDirectories))
            list.Add(NormalizeRelativePath(Path.GetRelativePath(rootDir, file)));
        return list;
    }

    private static string NormalizeRelativePath(string rel) =>
        rel.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);

    private static bool IsSubPathOf(string fullPath, string fullRoot)
    {
        var rootWithSep = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase);
    }

    private static void CleanEmptyParentDirectories(string? dir, string stopAtRoot)
    {
        if (string.IsNullOrWhiteSpace(dir)) return;
        var rootFull = Path.GetFullPath(stopAtRoot).TrimEnd(Path.DirectorySeparatorChar);
        var current = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar);
        while (current.Length > rootFull.Length
               && current.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (Directory.Exists(current) && !Directory.EnumerateFileSystemEntries(current).Any())
                    Directory.Delete(current);
                else
                    break;
            }
            catch { break; }
            current = Path.GetDirectoryName(current)?.TrimEnd(Path.DirectorySeparatorChar) ?? "";
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        foreach (var sub in Directory.GetDirectories(sourceDir))
            CopyDirectoryRecursive(sub, Path.Combine(destDir, Path.GetFileName(sub)));
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch { }
    }
}
