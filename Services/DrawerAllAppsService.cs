using System.Diagnostics;
using GameLocker.Models;
using Microsoft.Win32;
using Windows.Management.Deployment;

namespace GameLocker.Services;

/// <summary>抽屉「全部应用」卡片的分类枚举（类似 Windows 开始菜单全部应用并带智能分组）</summary>
public enum AllAppsCategory
{
    All = 0,
    Games,
    System,
    Network,
    Media,
    Office,
    DevDesign,
    Tools
}

/// <summary>「全部应用」列表中的单个已安装应用条目</summary>
public sealed class DrawerAllAppEntry
{
    public required string Name { get; init; }
    public required string Target { get; init; }
    public string FolderHint { get; init; } = "";
    public AllAppsCategory Category { get; init; }
    public string Glyph { get; init; } = "\uE7F8";
    /// <summary>A-Z 首字母分组（数字与符号为 '#'）</summary>
    public char InitialGroup { get; init; } = '#';
    /// <summary>英文/拼音归一化排序键（确保按 A→B→C→D…→Z→# 顺序排列）</summary>
    public string SortKey { get; init; } = "";
    public string? IconPath { get; set; }
    /// <summary>是否已判定为无真实图标（或空白占位图标），此类条目在全部应用中自动隐藏</summary>
    public bool HiddenNoIcon { get; set; }
}

/// <summary>
/// 抽屉「全部应用」数据源与智能分类服务：
/// - 合并 Windows shell:AppsFolder（与开始菜单「全部应用」同源，涵盖商店应用、系统工具与已安装桌面软件）
///   以及开始菜单 Programs 快捷方式的目录名提示；
/// - 过滤卸载程序 / 帮助文档 / 自述等噪音条目并去重；
/// - 自动归类到 游戏 / 系统 / 网络 / 影音 / 办公 / 开发 / 工具，支持后台缓存与按需刷新。
/// </summary>
public static class DrawerAllAppsService
{
    private static readonly object CacheLock = new();
    private static IReadOnlyList<DrawerAllAppEntry>? _cache;
    private static Task<IReadOnlyList<DrawerAllAppEntry>>? _loadTask;

    /// <summary>分类显示名称</summary>
    public static string CategoryLabel(AllAppsCategory category) => category switch
    {
        AllAppsCategory.All => "全部",
        AllAppsCategory.Games => "游戏",
        AllAppsCategory.System => "系统",
        AllAppsCategory.Network => "网络",
        AllAppsCategory.Media => "影音",
        AllAppsCategory.Office => "办公",
        AllAppsCategory.DevDesign => "开发",
        AllAppsCategory.Tools => "工具",
        _ => "全部"
    };

    /// <summary>已缓存的应用列表（尚未加载完成时为 null，绝不阻塞 UI 线程）</summary>
    public static IReadOnlyList<DrawerAllAppEntry>? Cached => _cache;

    /// <summary>异步获取本机全部应用（首次后台扫描，后续命中缓存；forceRefresh=true 时重新扫描）</summary>
    public static Task<IReadOnlyList<DrawerAllAppEntry>> GetAllAppsAsync(bool forceRefresh = false)
    {
        if (!forceRefresh && _cache is { } cached)
            return Task.FromResult(cached);

        lock (CacheLock)
        {
            if (!forceRefresh && _cache is { } cached2)
                return Task.FromResult(cached2);
            if (!forceRefresh && _loadTask is { IsCompleted: false } running)
                return running;

            _loadTask = Task.Run<IReadOnlyList<DrawerAllAppEntry>>(() =>
            {
                var list = BuildAllApps();
                lock (CacheLock) _cache = list;
                return list;
            });
            return _loadTask;
        }
    }

    /// <summary>启动应用条目（与系统搜索共用 shell:AppsFolder / UseShellExecute 路径）</summary>
    public static bool Launch(DrawerAllAppEntry entry)
    {
        try
        {
            if (entry.Target.StartsWith("shell:AppsFolder", StringComparison.OrdinalIgnoreCase))
            {
                Process.Start("explorer.exe", $"\"{entry.Target}\"");
                return true;
            }
            using var proc = Process.Start(new ProcessStartInfo(entry.Target) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[全部应用] 启动失败 {entry.Name} ({entry.Target}): {ex.Message}");
            return false;
        }
    }

    /// <summary>把条目包装为临时 LaunchItem，用于复用 TileStyle 标准磁贴视觉</summary>
    public static LaunchItem ToPreviewTileItem(DrawerAllAppEntry entry) => new()
    {
        Name = entry.Name,
        Target = entry.Target,
        Kind = LaunchKind.App,
        Size = TileSize.Small,
        IconFile = string.IsNullOrEmpty(entry.IconPath) ? null : Path.GetFileName(entry.IconPath)
    };

    /// <summary>过滤指定分类下的应用（自动排除已判定无有效图标的条目）</summary>
    public static List<DrawerAllAppEntry> Filter(IReadOnlyList<DrawerAllAppEntry> apps, AllAppsCategory category) =>
        category == AllAppsCategory.All
            ? apps.Where(a => !a.HiddenNoIcon).ToList()
            : apps.Where(a => !a.HiddenNoIcon && a.Category == category).ToList();

    /// <summary>返回当前可见应用列表中实际有条目的分类列表（首位恒为「全部」）</summary>
    public static List<AllAppsCategory> AvailableCategories(IReadOnlyList<DrawerAllAppEntry> apps)
    {
        var result = new List<AllAppsCategory> { AllAppsCategory.All };
        var present = new HashSet<AllAppsCategory>();
        foreach (var app in apps)
            if (!app.HiddenNoIcon) present.Add(app.Category);

        AllAppsCategory[] order =
        [
            AllAppsCategory.Games,
            AllAppsCategory.System,
            AllAppsCategory.Network,
            AllAppsCategory.Media,
            AllAppsCategory.Office,
            AllAppsCategory.DevDesign,
            AllAppsCategory.Tools
        ];
        foreach (var cat in order)
            if (present.Contains(cat)) result.Add(cat);
        return result;
    }

    /// <summary>卸载结果</summary>
    public readonly record struct UninstallResult(bool Success, bool OpenedSettingsFallback, string Message);

    /// <summary>
    /// 卸载应用：
    /// 1) 商店/MSIX 应用（shell:AppsFolder\Family!App）直接调用 Windows PackageManager 卸载；
    /// 2) Steam 快捷方式调用 steam://uninstall/&lt;appid&gt;；
    /// 3) 传统桌面应用从注册表 Uninstall 键查找并启动其 UninstallString；
    /// 4) 若未找到独立卸载入口（或系统内置受保护应用），回退打开系统「已安装的应用」设置页。
    /// </summary>
    public static async Task<UninstallResult> UninstallAsync(DrawerAllAppEntry entry)
    {
        // 1. Steam 游戏快捷方式
        const string steamRun = "steam://rungameid/";
        if (entry.Target.StartsWith(steamRun, StringComparison.OrdinalIgnoreCase))
        {
            var id = entry.Target[steamRun.Length..].Trim();
            if (id.Length > 0)
            {
                try
                {
                    Process.Start(new ProcessStartInfo($"steam://uninstall/{id}") { UseShellExecute = true });
                    return new(true, false, $"已通过 Steam 发起「{entry.Name}」卸载");
                }
                catch { }
            }
        }

        // 2. MSIX / Store 应用（包含 '!' 的 AUMID）
        var appId = AppWindows.AppIdOfTarget(entry.Target);
        var familyName = AppWindows.PackageFamilyOfAppId(appId);
        if (!string.IsNullOrEmpty(familyName) && appId.Contains('!'))
        {
            try
            {
                var pm = new PackageManager();
                var packages = pm.FindPackagesForUser(string.Empty, familyName).ToList();
                if (packages.Count > 0)
                {
                    var pkg = packages[0];
                    var op = await pm.RemovePackageAsync(pkg.Id.FullName).AsTask().ConfigureAwait(false);
                    if (op.ExtendedErrorCode is null && string.IsNullOrEmpty(op.ErrorText))
                    {
                        RemoveFromCache(entry);
                        return new(true, false, $"已卸载「{entry.Name}」");
                    }
                    DebugLog.Write($"[全部应用卸载] MSIX 移除失败 {entry.Name}: {op.ErrorText}");
                    return OpenAppsSettingsFallback(entry.Name, "系统受保护应用无法直接卸载，已打开系统应用管理");
                }
            }
            catch (Exception ex)
            {
                DebugLog.Write($"[全部应用卸载] MSIX 卸载异常 {entry.Name}: {ex.Message}");
                return OpenAppsSettingsFallback(entry.Name, "系统内置应用无法直接卸载，已打开系统应用管理");
            }
        }

        // 3. 桌面应用：从 HKCU / HKLM / WOW6432Node Uninstall 注册表项查找 UninstallString
        var uninstallCmd = FindRegistryUninstallString(entry);
        if (!string.IsNullOrWhiteSpace(uninstallCmd))
        {
            if (LaunchUninstallCommand(uninstallCmd))
            {
                InvalidateCache();
                return new(true, false, $"已启动「{entry.Name}」的卸载程序");
            }
        }

        // 4. 兜底打开 Windows 设置 → 已安装的应用
        return OpenAppsSettingsFallback(entry.Name, $"未找到「{entry.Name}」独立卸载程序，已打开系统应用管理");
    }

    /// <summary>清空缓存，下次打开或刷新时重新扫描本机应用</summary>
    public static void InvalidateCache()
    {
        lock (CacheLock)
        {
            _cache = null;
            _loadTask = null;
        }
    }

    private static void RemoveFromCache(DrawerAllAppEntry entry)
    {
        lock (CacheLock)
        {
            if (_cache is null) return;
            _cache = _cache.Where(a => !ReferenceEquals(a, entry) && !string.Equals(a.Target, entry.Target, StringComparison.OrdinalIgnoreCase)).ToList();
        }
    }

    private static UninstallResult OpenAppsSettingsFallback(string appName, string message)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true });
            return new(false, true, message);
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[全部应用卸载] 打开系统应用管理失败 ({appName}): {ex.Message}");
            return new(false, false, $"无法卸载「{appName}」");
        }
    }

    private static string? FindRegistryUninstallString(DrawerAllAppEntry entry)
    {
        const string subKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
        const string wowSubKeyPath = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

        var resolvedExe = ResolveKnownFolderExePath(entry.Target);
        var exeDir = !string.IsNullOrEmpty(resolvedExe) ? Path.GetDirectoryName(resolvedExe) : null;
        var normName = entry.Name.Trim();

        string? bestCmd = null;
        var bestScore = 0;

        (RegistryKey Root, string Path)[] hives =
        [
            (Registry.CurrentUser, subKeyPath),
            (Registry.LocalMachine, subKeyPath),
            (Registry.LocalMachine, wowSubKeyPath)
        ];

        foreach (var (root, path) in hives)
        {
            try
            {
                using var key = root.OpenSubKey(path);
                if (key is null) continue;
                foreach (var subName in key.GetSubKeyNames())
                {
                    try
                    {
                        using var appKey = key.OpenSubKey(subName);
                        if (appKey is null) continue;
                        if (appKey.GetValue("SystemComponent") is int sysComp && sysComp == 1) continue;
                        if (appKey.GetValue("NoRemove") is int noRemove && noRemove == 1) continue;
                        var displayName = appKey.GetValue("DisplayName") as string;
                        var cmd = appKey.GetValue("UninstallString") as string;
                        if (string.IsNullOrWhiteSpace(displayName) || string.IsNullOrWhiteSpace(cmd)) continue;

                        var score = 0;
                        if (string.Equals(displayName.Trim(), normName, StringComparison.OrdinalIgnoreCase))
                            score = 100;
                        else if (displayName.StartsWith(normName, StringComparison.OrdinalIgnoreCase)
                            || normName.StartsWith(displayName.Trim(), StringComparison.OrdinalIgnoreCase))
                            score = 75;
                        else if (normName.Length >= 4 && displayName.Contains(normName, StringComparison.OrdinalIgnoreCase))
                            score = 55;

                        if (!string.IsNullOrEmpty(exeDir))
                        {
                            var installLoc = appKey.GetValue("InstallLocation") as string;
                            var displayIcon = appKey.GetValue("DisplayIcon") as string;
                            if (!string.IsNullOrEmpty(installLoc) && exeDir.StartsWith(installLoc.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                                score = Math.Max(score, 90);
                            else if (!string.IsNullOrEmpty(resolvedExe) && !string.IsNullOrEmpty(displayIcon)
                                && displayIcon.Contains(Path.GetFileName(resolvedExe), StringComparison.OrdinalIgnoreCase))
                                score = Math.Max(score, 85);
                        }

                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestCmd = cmd.Trim();
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }
        return bestScore >= 55 ? bestCmd : null;
    }

    private static bool LaunchUninstallCommand(string command)
    {
        try
        {
            var cmd = Environment.ExpandEnvironmentVariables(command.Trim());
            // MSI 安装包常见形式：MsiExec.exe /I{GUID}，卸载改为 /X{GUID}
            if (cmd.StartsWith("MsiExec", StringComparison.OrdinalIgnoreCase))
            {
                cmd = System.Text.RegularExpressions.Regex.Replace(
                    cmd, @"/I(\{[0-9A-Fa-f\-]+\})", "/X$1", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            }

            string fileName;
            string arguments;
            if (cmd.StartsWith('"'))
            {
                var endQuote = cmd.IndexOf('"', 1);
                if (endQuote <= 1) return false;
                fileName = cmd[1..endQuote];
                arguments = cmd[(endQuote + 1)..].Trim();
            }
            else
            {
                var exeIdx = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (exeIdx > 0)
                {
                    fileName = cmd[..(exeIdx + 4)].Trim();
                    arguments = cmd[(exeIdx + 4)..].Trim();
                }
                else
                {
                    var spaceIdx = cmd.IndexOf(' ');
                    if (spaceIdx > 0)
                    {
                        fileName = cmd[..spaceIdx];
                        arguments = cmd[(spaceIdx + 1)..].Trim();
                    }
                    else
                    {
                        fileName = cmd;
                        arguments = "";
                    }
                }
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[全部应用卸载] 执行卸载命令失败 ({command}): {ex.Message}");
            return false;
        }
    }

    private static List<DrawerAllAppEntry> BuildAllApps()
    {
        var folderHints = CollectStartMenuFolderHints();
        var merged = new Dictionary<string, DrawerAllAppEntry>(StringComparer.OrdinalIgnoreCase);

        // 1. 首选 shell:AppsFolder（与 Windows 开始菜单「全部应用」一致，涵盖商店/UWP 与桌面软件）
        foreach (var entry in AppSearchService.EnumerateShellApps())
        {
            var name = entry.Name.Trim();
            folderHints.TryGetValue(name, out var hint);
            var folder = hint.Folder ?? "";
            if (name.Length == 0 || ShouldIgnore(name, entry.Target, folder)) continue;
            if (merged.ContainsKey(name)) continue;

            var target = entry.Target;
            // 若能定位到实际 .exe 且该程序本身没有内嵌任何图标资源（如命令行工具/校验器），直接隐藏
            var resolvedExe = ResolveKnownFolderExePath(target);
            if (!string.IsNullOrEmpty(resolvedExe) && File.Exists(resolvedExe) && !IconExtractService.HasEmbeddedIcon(resolvedExe))
                continue;

            var iconPath = CachedIconFor(target) ?? (string.IsNullOrEmpty(hint.LnkPath) ? null : CachedIconFor(hint.LnkPath));
            var category = Classify(name, target, folder);
            var (group, sortKey) = PinyinDictionary.BuildAlphabeticalSortKey(name);

            merged[name] = new DrawerAllAppEntry
            {
                Name = name,
                Target = target,
                FolderHint = folder,
                Category = category,
                Glyph = GlyphForCategory(category),
                InitialGroup = group,
                SortKey = sortKey,
                IconPath = iconPath
            };
        }

        // 2. 补充开始菜单 Programs 中存在但未被 AppsFolder 收录的快捷方式
        foreach (var (name, info) in folderHints)
        {
            if (merged.ContainsKey(name) || ShouldIgnore(name, info.LnkPath, info.Folder)) continue;
            var category = Classify(name, info.LnkPath, info.Folder);
            var (group, sortKey) = PinyinDictionary.BuildAlphabeticalSortKey(name);
            merged[name] = new DrawerAllAppEntry
            {
                Name = name,
                Target = info.LnkPath,
                FolderHint = info.Folder,
                Category = category,
                Glyph = GlyphForCategory(category),
                InitialGroup = group,
                SortKey = sortKey,
                IconPath = CachedIconFor(info.LnkPath)
            };
        }

        // 严格按 A → B → C → D … → Z → # 顺序排序（中英文按拼音与字母混排，与 Windows 开始菜单一致）
        return merged.Values
            .OrderBy(a => a.InitialGroup == '#' ? 1 : 0)
            .ThenBy(a => a.InitialGroup)
            .ThenBy(a => a.SortKey, StringComparer.Ordinal)
            .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static string? CachedIconFor(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return null;
        return AppWindows.AppIdOfTarget(target).Length > 0
            ? IconExtractService.CachedShellIconPath(target)
            : IconExtractService.CachedIconPath(target);
    }

    private static Dictionary<string, (string Folder, string LnkPath)> CollectStartMenuFolderHints()
    {
        var map = new Dictionary<string, (string Folder, string LnkPath)>(StringComparer.OrdinalIgnoreCase);
        string[] roots =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs")
        ];

        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            ScanStartMenuDir(root, root, map, depth: 0);
        }
        return map;
    }

    private static void ScanStartMenuDir(string root, string dir, Dictionary<string, (string Folder, string LnkPath)> map, int depth)
    {
        if (depth > 3) return;
        try
        {
            var relFolder = Path.GetRelativePath(root, dir);
            if (relFolder == ".") relFolder = "";
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                var ext = Path.GetExtension(file);
                if (!ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase)) continue;
                var name = Path.GetFileNameWithoutExtension(file).Trim();
                if (name.Length == 0 || ShouldIgnore(name, file, relFolder)) continue;
                map.TryAdd(name, (relFolder, file));
            }
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                var folderName = Path.GetFileName(sub);
                if (folderName.Equals("Startup", StringComparison.OrdinalIgnoreCase)
                    || folderName.Equals("启动", StringComparison.OrdinalIgnoreCase)) continue;
                ScanStartMenuDir(root, sub, map, depth + 1);
            }
        }
        catch { }
    }

    /// <summary>将 shell:AppsFolder\{KnownFolderGUID}\... 还原为真实磁盘 .exe 路径，便于判断内嵌图标与卸载信息。</summary>
    private static string? ResolveKnownFolderExePath(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return null;
        if (Path.IsPathRooted(target))
            return target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? target : null;

        var appId = AppWindows.AppIdOfTarget(target);
        if (string.IsNullOrEmpty(appId) || !appId.StartsWith('{')) return null;
        var close = appId.IndexOf('}');
        if (close < 0 || close + 2 >= appId.Length || appId[close + 1] != '\\') return null;

        var guid = appId[..(close + 1)].ToUpperInvariant();
        var rest = appId[(close + 2)..];
        var baseDir = guid switch
        {
            "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}" => Environment.GetFolderPath(Environment.SpecialFolder.System),
            "{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}" => Environment.GetFolderPath(Environment.SpecialFolder.SystemX86),
            "{6D809377-6AF0-444B-8957-A3773F02200E}" => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}" => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "{F38BF404-1D43-42F2-9305-67DE0B28FC23}" => Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            _ => null
        };
        if (string.IsNullOrEmpty(baseDir)) return null;
        var full = Path.Combine(baseDir, rest);
        return full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private static bool ShouldIgnore(string name, string target, string folderHint)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(target)) return true;
        if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return true;

        // 排除非程序文件（文档/网页/管理单元/脚本/目录）
        var targetLower = target.ToLowerInvariant();
        string[] ignoredExts = [".chm", ".htm", ".html", ".txt", ".pdf", ".url", ".msc", ".cpl", ".bat", ".cmd", ".vbs", ".ps1"];
        foreach (var ext in ignoredExts)
            if (targetLower.EndsWith(ext, StringComparison.Ordinal)) return true;
        if (Path.IsPathRooted(target) && Directory.Exists(target))
            return true;

        // 排除 Windows Kits、管理工具、辅助工具等几乎不会手动打开的目录与组件
        var folderLower = (folderHint ?? "").ToLowerInvariant();
        if (targetLower.Contains(@"\windows kits\", StringComparison.Ordinal)
            || targetLower.Contains(@"\shortcuts\", StringComparison.Ordinal)
            || targetLower.EndsWith(@"\examples", StringComparison.Ordinal)
            || folderLower.Contains("administrative tools", StringComparison.Ordinal)
            || folderLower.Contains("windows 管理工具", StringComparison.Ordinal)
            || folderLower.Contains("windows kits", StringComparison.Ordinal)
            || folderLower.Contains("accessibility", StringComparison.Ordinal)
            || folderLower.Contains("轻松使用", StringComparison.Ordinal))
            return true;

        var lower = name.ToLowerInvariant();
        string[] noise =
        [
            // 卸载/文档/帮助/示例
            "uninstall", "卸载", "remove ", "readme", "自述", "release notes", "发行说明",
            "license", "许可协议", "website", "homepage", "官网", "帮助文档", "manual",
            "documentation", "changelog", "更新日志", "bug report", "crash report",
            "faq", "revision history", "example scripts", "sample ", "support center",
            // SDK / 编译器命令行 / 几乎不用的开发脚手架
            "application verifier", "debuggable package", "native tools command prompt",
            "cross tools command prompt", "developer command prompt", "developer powershell",
            "windows app cert kit", "software development kit", "tools for desktop apps",
            "tools for uwp apps", "powershell ise", "(x86)", "(wow)",
            // 几乎不会打开的系统管理/诊断/辅助杂项
            "troubleshooter", "语言首选项", "步骤记录器", "打印管理", "本地安全策略", "组件服务",
            "任务计划程序", "事件查看器", "性能监视器", "资源监视器", "碎片整理", "内存诊断",
            "字符映射表", "实时字幕", "语音访问", "反馈中心", "入门", "快速助手", "讲述人",
            "放大镜", "系统配置", "系统信息", "单击以执行", "windows 工具", "administrative tools",
            "iscsi", "odbc", "恢复驱动器", "计算机管理", "服务", "高级安全 windows", "运行"
        ];
        foreach (var word in noise)
        {
            // 避免误伤如 "服务" 出现在其它应用名里时只做精确/强匹配
            if (word is "服务" or "运行")
            {
                if (string.Equals(lower, word, StringComparison.Ordinal)) return true;
                continue;
            }
            if (lower.Contains(word, StringComparison.Ordinal)) return true;
        }

        // 按目标系统可执行名精准过滤
        string[] ignoredTargets =
        [
            "appverif.exe", "odbcad32.exe", "iscsicpl.exe", "psr.exe", "mdsched.exe",
            "charmap.exe", "dfrgui.exe", "msconfig.exe", "msinfo32.exe", "livecaptions.exe",
            "voiceaccess.exe", "narrator.exe", "magnify.exe", "microsoft.windows.administrativetools",
            "microsoft.windows.shell.rundialog", "clicktodoapp", "webexperiencehost",
            "windowsfeedbackhub", "quickassist", "pad.troubleshooter", "openai.codex_2p2nqsd0c76g0!skydive"
        ];
        foreach (var t in ignoredTargets)
            if (targetLower.Contains(t, StringComparison.Ordinal)) return true;

        return false;
    }

    internal static AllAppsCategory Classify(string name, string target, string folderHint)
    {
        var text = $"{name} {folderHint} {target}".ToLowerInvariant();

        // 1. 游戏与掌机/游戏平台/模拟器
        if (ContainsAny(text,
            "steam", "epic games", "xbox", "battle.net", "战网", "ea app", "origin", "ubisoft", "育碧",
            "wegame", "gog galaxy", "riot", "playnite", "lossless scaling", "小黄鸭", "optiscaler",
            "game bar", "gamebar", "gamelocker", "game locker", "afterburner", "rivatuner", "rtss",
            "retroarch", "dolphin", "ryujinx", "yuzu", "ppsspp", "pcsx2", "rpcs3", "cemu", "citra", "eden",
            "minecraft", "roblox", "genshin", "原神", "崩坏", "绝区零", "鸣潮", "英雄联盟", "无畏契约",
            "valorant", "counter-strike", "dota", "overwatch", "diablo", "warcraft", "forza", "halo",
            "cyberpunk", "elden ring", "黑神话", "游戏", "game ", "games", "mod manager", "vortex", "nexus"))
            return AllAppsCategory.Games;

        // 2. 开发与设计（优先于系统，避免 Terminal/VS Code 被分入系统）
        if (ContainsAny(text,
            "visual studio", "vs code", "vscode", "code.exe", "cursor", "windsurf", "antigravity",
            "jetbrains", "intellij", "rider", "pycharm", "webstorm", "clion", "goland", "android studio",
            "git bash", "git gui", "github", "gitlab", "sourcetree", "fork", "docker", "wsl", "ubuntu", "debian",
            "python", "node.js", "nodejs", "anaconda", "conda", "postman", "apifox", "insomnia", "fiddler",
            "wireshark", "navicat", "dbeaver", "datagrip", "mysql", "postgres", "redis", "mongodb",
            "photoshop", "illustrator", "after effects", "premiere", "lightroom", "indesign", "adobe",
            "figma", "sketch", "blender", "cinema 4d", "maya", "3ds max", "zbrush", "gimp", "krita",
            "inkscape", "aseprite", "unity", "unreal", "godot", "cmake", "mingw", "sdk", "jdk", "dev ",
            "开发", "编译器", "终端", "windows terminal", "powershell", "cmd.exe", "命令提示符"))
            return AllAppsCategory.DevDesign;

        // 3. 网络、浏览器、聊天与网盘/下载
        if (ContainsAny(text,
            "edge", "chrome", "firefox", "brave", "opera", "vivaldi", "arc ", "centbrowser", "浏览器", "browser",
            "wechat", "微信", "qq", "tim", "钉钉", "dingtalk", "飞书", "feishu", "lark", "企业微信", "wecom",
            "telegram", "discord", "slack", "teams", "zoom", "skype", "whatsapp", "line", "kook", "oopz", "yy语音",
            "clash", "v2ray", "nekoray", "sing-box", "mihomo", "shadowsocks", "flclash", "verge", "vpn", "proxy", "代理",
            "迅雷", "thunder", "idm", "internet download", "motrix", "qbittorrent", "utorrent", "aria2", "bitcomet",
            "百度网盘", "baidunetdisk", "夸克", "quark", "阿里云盘", "aliyun", "天翼云盘", "onedrive", "dropbox",
            "icloud", "google drive", "网盘", "邮箱", "thunderbird", "mail", "邮件", "远程", "rustdesk", "todesk",
            "向日葵", "sunlogin", "parsec", "moonlight", "sunshine", "anydesk", "teamviewer"))
            return AllAppsCategory.Network;

        // 4. 影音与娱乐
        if (ContainsAny(text,
            "music", "音乐", "网易云", "cloudmusic", "qq音乐", "酷狗", "kugou", "酷我", "kuwo", "spotify",
            "apple music", "foobar", "aimp", "audacity", "potplayer", "vlc", "mpv", "kmplayer", "mpc-hc",
            "bilibili", "哔哩哔哩", "爱奇艺", "iqiyi", "腾讯视频", "qqlive", "优酷", "youku", "芒果", "抖音", "douyin",
            "tiktok", "youtube", "netflix", "plex", "jellyfin", "kodi", "obs studio", "obs64", "剪映", "capcut",
            "davinci", "handbrake", "ffmpeg", "电影和电视", "媒体播放器", "media player", "zunevideo", "zunemusic",
            "照片", "photos", "相机", "camera", "录音", "soundrecorder", "截图", "snipping", "pixpin", "snipaste",
            "sharex", "bandicam", "播客", "直播", "视频", "播放器", "图库", "看图", "honeyview", "2345看图"))
            return AllAppsCategory.Media;

        // 5. 办公、笔记、阅读与翻译
        if (ContainsAny(text,
            "word", "excel", "powerpoint", "onenote", "outlook", "access", "publisher", "visio", "project",
            "microsoft 365", "office", "wps", "libreoffice", "openoffice", "notion", "obsidian", "typora",
            "logseq", "evernote", "印象笔记", "有道", "youdao", "语雀", "yuque", "xmind", "mindmaster", "思维导图",
            "acrobat", "pdf", "foxit", "福昕", "sumatra", "calibre", "kindle", "微信读书", "记事本", "notepad",
            "便笺", "sticky notes", "待办", "to do", "todo", "日历", "calendar", "翻译", "deepl", "bob ",
            "pot ", "沙拉查词", "欧路", "文档", "表格", "演示"))
            return AllAppsCategory.Office;

        // 6. 系统、Windows 内置与硬件控制中心
        if (ContainsAny(text,
            "windows.", "microsoft.windows", "immersivecontrolpanel", "system32", "windows accessories",
            "windows system", "windows tools", "administrative tools", "windows 管理", "windows 附件",
            "windows 系统", "windows 工具", "windows 安全", "设置", "settings", "控制面板", "control panel",
            "任务管理器", "task manager", "注册表", "regedit", "设备管理器", "磁盘", "disk", "事件查看器",
            "资源监视器", "性能监视器", "系统信息", "服务", "计算器", "calculator", "画图", "paint",
            "时钟", "alarms", "clock", "天气", "weather", "地图", "maps", "microsoft store", "应用商店",
            "文件资源管理器", "explorer", "放大镜", "讲述人", "屏幕键盘", "xbox", "copilot", "cortana",
            "armoury crate", "奥创", "msi center", "legion space", "ayaneo", "ayasp", "onexconsole",
            "handheld companion", "nvidia", "geforce", "amd software", "adrenalin", "intel graphics",
            "realtek", "dolby", "nahimic", "razer", "logitech", "g hub", "icue", "steelseries", "驱动"))
            return AllAppsCategory.System;

        // 7. 工具与其他
        return AllAppsCategory.Tools;
    }

    private static bool ContainsAny(string text, params string[] keywords)
    {
        foreach (var k in keywords)
            if (text.Contains(k, StringComparison.Ordinal)) return true;
        return false;
    }

    private static string GlyphForCategory(AllAppsCategory category) => category switch
    {
        AllAppsCategory.Games => "\uE7FC",
        AllAppsCategory.System => "\uE713",
        AllAppsCategory.Network => "\uE774",
        AllAppsCategory.Media => "\uE8D6",
        AllAppsCategory.Office => "\uE8A5",
        AllAppsCategory.DevDesign => "\uE943",
        _ => "\uE7F8"
    };
}
