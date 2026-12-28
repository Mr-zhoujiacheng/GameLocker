using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GameLocker.Models;

namespace GameLocker.Services;

internal sealed record TrainerOptionItem(
    string Hotkey,
    string RawLabel,
    string? LocalizedLabel = null,
    string? Note = null,
    bool IsValueEdit = false)
{
    public string DisplayLabel => !string.IsNullOrWhiteSpace(LocalizedLabel) ? LocalizedLabel : RawLabel;
}

internal sealed record GameLibraryTrainerRecord(
    Guid GameId,
    string ExePath,
    string? DisplayName,
    string? VersionSummary,
    string? PageUrl,
    List<TrainerOptionItem> Options,
    DateTimeOffset UpdatedAt);

/// <summary>
/// 游戏卡包专用修改器服务：
/// 按游戏自动检索/下载风灵月影修改器，自动解析页面或运行中修改器窗口的参数与快捷键列表并中文化，
/// 支持在掌机/手柄模式下通过 Win32 SendInput 直接触发修改器对应的快捷键（无需物理小键盘）。
/// </summary>
internal static class GameLibraryTrainerService
{
    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GameLocker",
        "game-library-trainers.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly object StoreLock = new();

    private static readonly Regex TooltipScriptRegex = new(
        @"toolTips\(\s*'\.(?<cls>[a-zA-Z0-9_\-]+)'\s*,\s*'(?<msg>(?:\\.|[^'\\])*)'\s*\)",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex TooltipClassRegex = new(
        @"tooltip_post_id_custom_[a-zA-Z0-9_\-]+",
        RegexOptions.Compiled);

    private static readonly Regex SummaryHeaderRegex = new(
        @"(?<count>\d+\s+Options(?:\s*·[^<\r\n]+)?)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex OptionLineRegex = new(
        @"^(?<key>(?:(?:Ctrl|Alt|Shift)\s*\+\s*)*(?:Num\s*(?:[0-9\.\+\-\*/]|Dot|Plus|Minus|Divide|Multiply|Enter)|Numpad\s*[0-9\.\+\-\*/]|F(?:1[0-2]|[1-9])|Home|End|Insert|Ins|Delete|Del|Page\s*Up|Page\s*Down|PgUp|PgDn|Tab|Space|Caps\s*Lock|[A-Z0-9]))\s*(?:–|—|-|:|：)\s*(?<label>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ScriptBlockRegex = new(
        @"<script\b[^>]*>.*?</script>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex HtmlTagRegex = new(
        @"<[^>]+>",
        RegexOptions.Compiled);

    private static readonly Regex LineSplitRegex = new(
        @"<br\s*/?>|</p>|</li>|\r?\n",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Dictionary<string, string> InstantGlossary = new(StringComparer.OrdinalIgnoreCase)
    {
        ["God Mode"] = "无敌模式",
        ["God Mode/Ignore Hits"] = "无敌模式 / 无视伤害",
        ["Infinite Health"] = "无限生命",
        ["Infinite HP"] = "无限生命",
        ["Infinite FP"] = "无限专注值",
        ["Infinite MP"] = "无限魔法",
        ["Infinite Mana"] = "无限法力",
        ["Infinite Stamina"] = "无限耐力",
        ["Infinite Energy"] = "无限能量",
        ["Infinite Oxygen"] = "无限氧气",
        ["Infinite Shield"] = "无限护盾",
        ["Infinite Armor"] = "无限护甲",
        ["Infinite Ammo"] = "无限弹药",
        ["No Reload"] = "无需装弹",
        ["Infinite Item Usage"] = "无限物品使用",
        ["Infinite Items"] = "无限物品",
        ["Zero Weight"] = "负重清零",
        ["Max Drop Rate"] = "最高掉率",
        ["100% Drop Rate"] = "100% 掉率",
        ["Stealth Mode"] = "隐身模式",
        ["Immune To All Negative Status"] = "免疫全部异常状态",
        ["Super Damage/One Hit Kill"] = "超级伤害 / 一击必杀",
        ["One Hit Kill"] = "一击必杀",
        ["One-Hit Kills"] = "一击必杀",
        ["Super Damage"] = "超级伤害",
        ["Damage Multiplier"] = "伤害倍率",
        ["Defense Multiplier"] = "防御倍率",
        ["Set Game Speed"] = "设置游戏速度",
        ["Super Speed"] = "超级速度",
        ["Super Jump"] = "超级跳跃",
        ["Infinite Money"] = "无限金钱",
        ["Edit Money"] = "编辑金钱",
        ["Infinite Gold"] = "无限金币",
        ["Edit Gold"] = "编辑金币",
        ["Infinite Exp"] = "无限经验",
        ["Exp Multiplier"] = "经验倍率",
        ["No Skill Cooldown"] = "技能无冷却",
        ["Instant Cooldown"] = "技能无冷却",
        ["Easy Kills"] = "轻松击杀",
        ["Freeze Daytime"] = "冻结时间",
        ["Freeze Timer"] = "冻结计时器",
        ["Infinite Durability"] = "无限耐久",
        ["Ignore Crafting Requirements"] = "无视制作材料"
    };

    // 记录本次会话中用户已切换为“开启”的开关型热键（修改器关闭后自动清空）
    private static readonly Dictionary<Guid, HashSet<string>> ActiveHotkeysByGame = [];

    internal static HashSet<string> GetActiveHotkeys(Guid gameId)
    {
        lock (ActiveHotkeysByGame)
        {
            if (!ActiveHotkeysByGame.TryGetValue(gameId, out var set))
            {
                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                ActiveHotkeysByGame[gameId] = set;
            }
            return new HashSet<string>(set, StringComparer.OrdinalIgnoreCase);
        }
    }

    internal static bool ToggleActiveHotkeyState(Guid gameId, string hotkey, bool isValueEdit)
    {
        if (isValueEdit) return false;
        lock (ActiveHotkeysByGame)
        {
            if (!ActiveHotkeysByGame.TryGetValue(gameId, out var set))
            {
                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                ActiveHotkeysByGame[gameId] = set;
            }
            if (!set.Add(hotkey))
            {
                set.Remove(hotkey);
                return false;
            }
            return true;
        }
    }

    internal static void ClearActiveHotkeys(Guid gameId)
    {
        lock (ActiveHotkeysByGame) ActiveHotkeysByGame.Remove(gameId);
    }

    // ---- 本地记录读写 ----

    private static Dictionary<Guid, GameLibraryTrainerRecord>? _storeCache;

    internal static string? RegisteredPath(Guid gameId)
    {
        lock (StoreLock)
            return LoadStoreLocked().GetValueOrDefault(gameId)?.ExePath;
    }

    /// <summary>后台线程预热本地修改器索引缓存。</summary>
    internal static void WarmupStore()
    {
        lock (StoreLock)
            _ = LoadStoreLocked();
    }

    /// <summary>UI 线程零磁盘扫描快速读取已登记的修改器记录（不执行 File.Exists 与旧目录扫描，由后台激活校验补齐）。</summary>
    internal static GameLibraryTrainerRecord? TryLoadCachedForGame(Guid gameId)
    {
        lock (StoreLock)
            return LoadStoreLocked().GetValueOrDefault(gameId);
    }

    internal static GameLibraryTrainerRecord? LoadForGame(GameLibraryEntry game)
    {
        lock (StoreLock)
        {
            var map = LoadStoreLocked();
            if (map.TryGetValue(game.Id, out var rec))
            {
                if (File.Exists(rec.ExePath))
                    return rec;
                map.Remove(game.Id);
                SaveStoreLocked(map);
            }
        }

        // 兼容从软件本体修改器磁贴已下载过的修改器（按游戏可执行文件名自动接管）
        var legacy = TrainerService.FindDownloadedByExeName(game.Executable ?? game.Target);
        if (legacy is not null && File.Exists(legacy))
        {
            var adopted = new GameLibraryTrainerRecord(
                game.Id,
                legacy,
                Path.GetFileNameWithoutExtension(legacy),
                null,
                null,
                [],
                DateTimeOffset.Now);
            SaveForGame(adopted);
            return adopted;
        }
        return null;
    }

    internal static void SaveForGame(GameLibraryTrainerRecord record)
    {
        lock (StoreLock)
        {
            var map = LoadStoreLocked();
            map[record.GameId] = record;
            SaveStoreLocked(map);
        }
    }

    internal static void RemoveForGame(Guid gameId)
    {
        ClearActiveHotkeys(gameId);
        lock (StoreLock)
        {
            var map = LoadStoreLocked();
            if (map.Remove(gameId))
                SaveStoreLocked(map);
        }
    }

    private static Dictionary<Guid, GameLibraryTrainerRecord> LoadStoreLocked()
    {
        if (_storeCache is not null)
            return _storeCache;

        try
        {
            if (File.Exists(StorePath))
            {
                var list = JsonSerializer.Deserialize<List<GameLibraryTrainerRecord>>(File.ReadAllText(StorePath));
                if (list is not null)
                {
                    // 旧版缓存也沿用当前识别规则，无需重新下载修改器。
                    foreach (var record in list)
                        for (var i = 0; i < record.Options.Count; i++)
                        {
                            var item = record.Options[i];
                            var edit = item.IsValueEdit ? !TrainerValueEditor.IsFixedAdd(item.RawLabel)
                                : TrainerValueEditor.IsEditableLabel(item.RawLabel);
                            if (item.IsValueEdit != edit) record.Options[i] = item with { IsValueEdit = edit };
                        }
                    _storeCache = list.ToDictionary(item => item.GameId);
                    return _storeCache;
                }
            }
            _storeCache = [];
            return _storeCache;
        }
        catch { }
        return [];
    }

    private static void SaveStoreLocked(Dictionary<Guid, GameLibraryTrainerRecord> map)
    {
        _storeCache = map;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            File.WriteAllText(StorePath, JsonSerializer.Serialize(map.Values.ToList(), JsonOptions));
        }
        catch { }
    }

    // ---- 搜索 / 下载 / 参数解析 / 中文化 ----

    internal static List<string> BuildSearchKeys(GameLibraryEntry game)
    {
        var keys = new List<string> { game.MatchName };
        if (!string.IsNullOrWhiteSpace(game.Name)) keys.Add(game.Name.Trim());
        if (!string.IsNullOrWhiteSpace(game.InstallDirectory))
        {
            var folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(game.InstallDirectory));
            if (!string.IsNullOrWhiteSpace(folder)) keys.Add(folder);
        }
        if (!string.IsNullOrWhiteSpace(game.Executable))
        {
            var exe = Path.GetFileNameWithoutExtension(game.Executable);
            if (!string.IsNullOrWhiteSpace(exe)) keys.Add(exe);
        }
        return keys.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static async Task<(string? BestUrl, string? BestName, List<TrainerCandidate> Candidates)> SearchForGameAsync(
        GameLibraryEntry game, CancellationToken token)
    {
        var entries = await TrainerService.GetTrainerIndexAsync(token).ConfigureAwait(false);
        var keys = BuildSearchKeys(game);
        return TrainerService.MatchEntriesForKeys(entries, keys);
    }

    internal static async Task<GameLibraryTrainerRecord?> DownloadAndParseAsync(
        GameLibraryEntry game,
        string pageUrl,
        string? pageName,
        Action<string, double?>? onStatus,
        CancellationToken token)
    {
        onStatus?.Invoke("正在读取修改器页面与参数…", null);
        var html = await TrainerService.FetchPageHtmlAsync(pageUrl, token).ConfigureAwait(false);
        var link = TrainerService.ParseDownloadLinkFromHtml(html);
        if (link is null) return null;

        var (summary, rawOptions) = ParsePageMetadataAndOptions(html);

        onStatus?.Invoke("正在下载风灵月影修改器…", 0);
        var exePath = await TrainerService.DownloadTrainerForGameAsync(
            link.Value.Url,
            pageUrl,
            link.Value.Name,
            game.InstallDirectory ?? game.Executable,
            (got, total) =>
            {
                var text = total is > 0
                    ? $"正在下载修改器… {DownloadProgress.Mb(got)}/{DownloadProgress.Mb(total.Value)} MB（{got * 100 / total.Value}%）"
                    : $"正在下载修改器… 已接收 {DownloadProgress.Mb(got)} MB";
                onStatus?.Invoke(text, total is > 0 ? (double)got / total.Value : null);
            },
            token).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return null;

        TrainerService.RememberDownloadForExeName(game.Executable ?? game.Target, exePath);

        List<TrainerOptionItem> options = rawOptions;
        if (options.Count > 0)
        {
            onStatus?.Invoke($"已识别 {options.Count} 项快捷键，正在整理中文说明…", 1);
            options = await LocalizeOptionsAsync(options, token).ConfigureAwait(false);
        }

        var record = new GameLibraryTrainerRecord(
            game.Id,
            exePath,
            !string.IsNullOrWhiteSpace(pageName) ? pageName.Trim() : link.Value.Name,
            summary,
            pageUrl,
            options,
            DateTimeOffset.Now);

        SaveForGame(record);
        return record;
    }

    internal static async Task<GameLibraryTrainerRecord?> RefreshOptionsFromPageAsync(
        GameLibraryEntry game,
        GameLibraryTrainerRecord current,
        Action<string>? onStatus,
        CancellationToken token)
    {
        var pageUrl = current.PageUrl;
        var pageName = current.DisplayName;
        if (string.IsNullOrWhiteSpace(pageUrl))
        {
            onStatus?.Invoke("正在匹配对应的修改器参数页…");
            var (bestUrl, bestName, _) = await SearchForGameAsync(game, token).ConfigureAwait(false);
            pageUrl = bestUrl;
            if (!string.IsNullOrWhiteSpace(bestName)) pageName = bestName;
        }

        if (!string.IsNullOrWhiteSpace(pageUrl))
        {
            onStatus?.Invoke("正在解析修改器功能与快捷键…");
            var html = await TrainerService.FetchPageHtmlAsync(pageUrl, token).ConfigureAwait(false);
            var (summary, parsed) = ParsePageMetadataAndOptions(html);
            if (parsed.Count > 0)
            {
                onStatus?.Invoke($"已解析 {parsed.Count} 项，正在翻译中文说明…");
                var localized = await LocalizeOptionsAsync(parsed, token).ConfigureAwait(false);
                var updated = current with
                {
                    DisplayName = pageName,
                    VersionSummary = summary ?? current.VersionSummary,
                    PageUrl = pageUrl,
                    Options = localized,
                    UpdatedAt = DateTimeOffset.Now
                };
                SaveForGame(updated);
                return updated;
            }
        }

        // 兜底：若修改器正在运行，直接扫描运行中的修改器窗口控件提取热键与参数
        var liveOptions = ScanRunningTrainerOptions(current.ExePath);
        if (liveOptions.Count > 0)
        {
            onStatus?.Invoke($"从运行中的修改器读取到 {liveOptions.Count} 项参数…");
            var localized = await LocalizeOptionsAsync(liveOptions, token).ConfigureAwait(false);
            var updated = current with
            {
                Options = localized,
                UpdatedAt = DateTimeOffset.Now
            };
            SaveForGame(updated);
            return updated;
        }

        return null;
    }

    internal static GameLibraryTrainerRecord BindLocalTrainer(GameLibraryEntry game, string exePath)
    {
        var live = ScanRunningTrainerOptions(exePath);
        var record = new GameLibraryTrainerRecord(
            game.Id,
            exePath,
            Path.GetFileNameWithoutExtension(exePath),
            "本地修改器",
            null,
            live,
            DateTimeOffset.Now);
        SaveForGame(record);
        return record;
    }

    /// <summary>解析风灵月影修改器详情页中的版本摘要、Options 快捷键列表以及悬浮提示说明。</summary>
    internal static (string? Summary, List<TrainerOptionItem> Options) ParsePageMetadataAndOptions(string html)
    {
        var entryIdx = html.IndexOf("class=\"entry\"", StringComparison.OrdinalIgnoreCase);
        var scope = entryIdx >= 0 ? html[entryIdx..] : html;

        // 截断到下载区/评论区之前，避免误解析页脚或评论
        var endMarkers = new[] { "<h6>Notes", ">Notes<", "Download", "Standalone Versions", "id=\"comments\"", "class=\"related-posts\"" };
        var scopeEnd = scope.Length;
        foreach (var marker in endMarkers)
        {
            var idx = scope.IndexOf(marker, Math.Min(scope.Length, 400), StringComparison.OrdinalIgnoreCase);
            if (idx > 0 && idx < scopeEnd) scopeEnd = idx;
        }
        var section = scope[..scopeEnd];

        string? summary = null;
        var summaryMatch = SummaryHeaderRegex.Match(section);
        if (summaryMatch.Success)
            summary = NormalizeSpaces(WebUtility.HtmlDecode(summaryMatch.Groups["count"].Value));

        // 1) 提取页面内嵌的 tooltip 注释字典（位于 <script> 内）
        var tooltips = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match tm in TooltipScriptRegex.Matches(section))
        {
            var cls = tm.Groups["cls"].Value;
            var msg = tm.Groups["msg"].Value
                .Replace("\\'", "'")
                .Replace("\\\"", "\"")
                .Replace("\\.", ".")
                .Replace("\\n", " ");
            msg = NormalizeSpaces(WebUtility.HtmlDecode(HtmlTagRegex.Replace(msg, " ")));
            if (cls.Length > 0 && msg.Length > 0)
                tooltips[cls] = msg;
        }

        // 2) 定位 Options 标题之后的内容
        var optIdx = section.IndexOf("Options</", StringComparison.OrdinalIgnoreCase);
        if (optIdx < 0) optIdx = section.IndexOf(">Options<", StringComparison.OrdinalIgnoreCase);
        var optHtml = optIdx >= 0 ? section[optIdx..] : section;

        // 先去掉 <script> 块，保留带 tooltip class 的占位再分行解析
        optHtml = ScriptBlockRegex.Replace(optHtml, "");

        var options = new List<TrainerOptionItem>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawChunk in LineSplitRegex.Split(optHtml))
        {
            if (string.IsNullOrWhiteSpace(rawChunk)) continue;

            string? note = null;
            var clsMatch = TooltipClassRegex.Match(rawChunk);
            if (clsMatch.Success && tooltips.TryGetValue(clsMatch.Value, out var tip))
                note = tip;

            var plain = NormalizeSpaces(WebUtility.HtmlDecode(HtmlTagRegex.Replace(rawChunk, " ")));
            if (plain.Length < 4 || plain.Length > 180) continue;

            var m = OptionLineRegex.Match(plain);
            if (!m.Success) continue;

            var key = NormalizeHotkeyLabel(m.Groups["key"].Value);
            var label = m.Groups["label"].Value.Trim();
            if (key.Length == 0 || label.Length == 0) continue;
            if (!seenKeys.Add($"{key}|{label}")) continue;

            options.Add(new TrainerOptionItem(
                key,
                label,
                TryInstantTranslate(label),
                note,
                TrainerValueEditor.IsEditableLabel(label)));
        }

        return (summary, options);
    }

    /// <summary>从正在运行的修改器窗口子控件文本里扫描「快捷键 - 功能名」列表（用于本地导入或离线兜底）。</summary>
    internal static List<TrainerOptionItem> ScanRunningTrainerOptions(string exePath)
    {
        var results = new List<TrainerOptionItem>();
        var pids = FindRunningTrainerPids(exePath);
        if (pids.Count == 0) return results;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var texts = new List<string>();
        EnumWindows((hwnd, _) =>
        {
            // 卡片启动的修改器主窗口已隐藏，仍需扫描它的子控件。
            GetWindowThreadProcessId(hwnd, out var pid);
            if (!pids.Contains((int)pid)) return true;
            EnumChildWindows(hwnd, (child, _) =>
            {
                var txt = ReadWindowText(child);
                if (txt.Length is >= 3 and <= 160) texts.Add(txt);
                return true;
            }, IntPtr.Zero);
            return true;
        }, IntPtr.Zero);

        foreach (var raw in texts)
        {
            var clean = NormalizeSpaces(raw);
            var m = OptionLineRegex.Match(clean);
            if (!m.Success) continue;
            var key = NormalizeHotkeyLabel(m.Groups["key"].Value);
            var label = m.Groups["label"].Value.Trim();
            if (key.Length == 0 || label.Length == 0) continue;
            if (!seen.Add($"{key}|{label}")) continue;
            results.Add(new TrainerOptionItem(key, label, TryInstantTranslate(label), null, TrainerValueEditor.IsEditableLabel(label)));
        }
        return results;
    }

    private static async Task<List<TrainerOptionItem>> LocalizeOptionsAsync(List<TrainerOptionItem> options, CancellationToken token)
    {
        var needIndexes = new List<int>();
        var toTranslate = new List<string>();
        for (var i = 0; i < options.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(options[i].LocalizedLabel) || ContainsChinese(options[i].RawLabel))
                continue;
            needIndexes.Add(i);
            toTranslate.Add(options[i].RawLabel);
        }

        if (toTranslate.Count == 0) return options;

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            var translated = await GameLibraryNewsService.TranslateViaBingCnAsync(toTranslate, timeout.Token).ConfigureAwait(false);
            if (translated is not null && translated.Length == toTranslate.Count)
            {
                var copy = new List<TrainerOptionItem>(options);
                for (var i = 0; i < needIndexes.Count; i++)
                {
                    var zh = translated[i]?.Trim();
                    if (!string.IsNullOrWhiteSpace(zh))
                        copy[needIndexes[i]] = copy[needIndexes[i]] with { LocalizedLabel = zh };
                }
                return copy;
            }
        }
        catch { }

        return options;
    }

    private static string? TryInstantTranslate(string raw)
    {
        if (ContainsChinese(raw)) return raw;
        return InstantGlossary.TryGetValue(raw.Trim(), out var zh) ? zh : null;
    }

    private static bool ContainsChinese(string text)
    {
        foreach (var ch in text)
            if (ch is >= '\u4E00' and <= '\u9FFF') return true;
        return false;
    }

    private static string NormalizeSpaces(string text) =>
        Regex.Replace(text.Replace('\u00A0', ' '), @"\s+", " ").Trim();

    private static string NormalizeHotkeyLabel(string raw)
    {
        var cleaned = NormalizeSpaces(raw)
            .Replace(" + ", "+")
            .Replace("+ ", "+")
            .Replace(" +", "+");
        cleaned = Regex.Replace(cleaned, @"\bNumpad\s*", "Num ", RegexOptions.IgnoreCase);
        cleaned = Regex.Replace(cleaned, @"\bNum\s*Dot\b", "Num .", RegexOptions.IgnoreCase);
        cleaned = Regex.Replace(cleaned, @"\bNum\s*Plus\b", "Num +", RegexOptions.IgnoreCase);
        cleaned = Regex.Replace(cleaned, @"\bNum\s*Minus\b", "Num -", RegexOptions.IgnoreCase);
        cleaned = Regex.Replace(cleaned, @"\bNum\s*Multiply\b", "Num *", RegexOptions.IgnoreCase);
        cleaned = Regex.Replace(cleaned, @"\bNum\s*Divide\b", "Num /", RegexOptions.IgnoreCase);
        cleaned = Regex.Replace(cleaned, @"\bNum\s*([0-9\.\+\-\*/])", "Num $1", RegexOptions.IgnoreCase);
        return cleaned;
    }

    // ---- 修改器进程管理 ----

    internal static bool IsTrainerRunning(string? exePath) =>
        !string.IsNullOrWhiteSpace(exePath) && FindRunningTrainerPids(exePath).Count > 0;

    internal static HashSet<int> FindRunningTrainerPids(string exePath)
    {
        var result = new HashSet<int>();
        if (string.IsNullOrWhiteSpace(exePath)) return result;
        if (CardTrainerSession.RunningPid(exePath) is { } ownedPid) return [ownedPid];
        string fullTarget;
        try { fullTarget = Path.GetFullPath(exePath); }
        catch { fullTarget = exePath; }
        var targetName = Path.GetFileNameWithoutExtension(fullTarget);

        if (string.IsNullOrWhiteSpace(targetName)) return result;
        foreach (var p in Process.GetProcessesByName(targetName))
        {
            using (p)
            {
                try
                {
                    if (p.Id == Environment.ProcessId) continue;
                    if (string.Equals(AppWindows.ExePathOf(p.Id), fullTarget, StringComparison.OrdinalIgnoreCase))
                    {
                        result.Add(p.Id);
                    }
                }
                catch { }
            }
        }
        return result;
    }

    internal static async Task<string?> LaunchTrainerAsync(GameLibraryEntry game, string exePath)
    {
        if (!File.Exists(exePath)) return "修改器文件不存在，请重新下载。";
        if (IsTrainerRunning(exePath)) return null;
        return await CardTrainerSession.StartAsync(game, exePath);
    }

    internal static async Task<int> StopTrainerAsync(string exePath)
    {
        if (await CardTrainerSession.StopAsync(exePath)) return 1;
        var killed = 0;
        foreach (var pid in FindRunningTrainerPids(exePath))
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (!p.HasExited)
                {
                    p.Kill();
                    killed++;
                }
            }
            catch { }
        }
        return killed;
    }

    // ---- Win32 硬件级热键触发（无需物理小键盘，掌机手柄按 A 即可生效） ----

    internal static async Task<bool> SendHotkeyAsync(string hotkey)
    {
        if (!TryParseHotkey(hotkey, out var modifiers, out var mainVk, out var extended))
            return false;

        var pressed = new Stack<ushort>();
        try
        {
            foreach (var mod in modifiers)
            {
                if (!SendKey(mod, keyUp: false, IsExtendedKey(mod))) return false;
                pressed.Push(mod);
            }
            if (modifiers.Count > 0) await Task.Delay(35).ConfigureAwait(false);
            if (!SendKey(mainVk, keyUp: false, extended)) return false;
            await Task.Delay(75).ConfigureAwait(false);
            var sent = SendKey(mainVk, keyUp: true, extended);
            if (modifiers.Count > 0) await Task.Delay(30).ConfigureAwait(false);
            return sent;
        }
        finally
        {
            while (pressed.TryPop(out var mod))
                SendKey(mod, keyUp: true, IsExtendedKey(mod));
        }
    }

    internal static bool TryParseHotkey(string hotkey, out List<ushort> modifiers, out ushort mainVk, out bool extended)
    {
        modifiers = [];
        mainVk = 0;
        extended = false;
        if (string.IsNullOrWhiteSpace(hotkey)) return false;

        var parts = hotkey.Split('+', StringSplitOptions.TrimEntries);
        // 处理像 "Ctrl+Num +" 或 "Num +" 这样以 "+" 结尾的热键
        var tokens = new List<string>();
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.Length == 0)
            {
                if (tokens.Count > 0 && tokens[^1].Equals("Num", StringComparison.OrdinalIgnoreCase))
                    tokens[^1] = "Num +";
                else
                    tokens.Add("+");
                continue;
            }
            tokens.Add(part);
        }

        for (var i = 0; i < tokens.Count - 1; i++)
        {
            var mod = tokens[i].ToLowerInvariant();
            if (mod is "ctrl" or "control") modifiers.Add(0x11);
            else if (mod is "alt" or "menu") modifiers.Add(0x12);
            else if (mod == "shift") modifiers.Add(0x10);
        }

        var main = tokens[^1].Trim().ToUpperInvariant();
        if (main.StartsWith("NUM ", StringComparison.Ordinal))
        {
            var sub = main[4..].Trim();
            switch (sub)
            {
                case "0": mainVk = 0x60; return true;
                case "1": mainVk = 0x61; return true;
                case "2": mainVk = 0x62; return true;
                case "3": mainVk = 0x63; return true;
                case "4": mainVk = 0x64; return true;
                case "5": mainVk = 0x65; return true;
                case "6": mainVk = 0x66; return true;
                case "7": mainVk = 0x67; return true;
                case "8": mainVk = 0x68; return true;
                case "9": mainVk = 0x69; return true;
                case "*": case "MULTIPLY": mainVk = 0x6A; return true;
                case "+": case "PLUS": mainVk = 0x6B; return true;
                case "-": case "MINUS": mainVk = 0x6D; return true;
                case ".": case "DOT": case "DECIMAL": mainVk = 0x6E; return true;
                case "/": case "DIVIDE": mainVk = 0x6F; extended = true; return true;
                case "ENTER": mainVk = 0x0D; extended = true; return true;
            }
        }

        if (main.Length >= 2 && main[0] == 'F' && int.TryParse(main[1..], out var fn) && fn is >= 1 and <= 12)
        {
            mainVk = (ushort)(0x70 + fn - 1);
            return true;
        }

        switch (main)
        {
            case "HOME": mainVk = 0x24; extended = true; return true;
            case "END": mainVk = 0x23; extended = true; return true;
            case "INSERT": case "INS": mainVk = 0x2D; extended = true; return true;
            case "DELETE": case "DEL": mainVk = 0x2E; extended = true; return true;
            case "PAGE UP": case "PAGEUP": case "PGUP": mainVk = 0x21; extended = true; return true;
            case "PAGE DOWN": case "PAGEDOWN": case "PGDN": mainVk = 0x22; extended = true; return true;
            case "TAB": mainVk = 0x09; return true;
            case "SPACE": mainVk = 0x20; return true;
            case "CAPS LOCK": case "CAPSLOCK": mainVk = 0x14; return true;
            case "+": mainVk = 0xBB; return true;
            case "-": mainVk = 0xBD; return true;
            case ".": mainVk = 0xBE; return true;
            case ",": mainVk = 0xBC; return true;
            case "/": mainVk = 0xBF; return true;
            case "[": mainVk = 0xDB; return true;
            case "]": mainVk = 0xDD; return true;
        }

        if (main.Length == 1)
        {
            var ch = main[0];
            if (ch is >= '0' and <= '9' or >= 'A' and <= 'Z')
            {
                mainVk = ch;
                return true;
            }
        }

        return false;
    }

    private static bool IsExtendedKey(ushort vk) => vk is 0x21 or 0x22 or 0x23 or 0x24 or 0x2D or 0x2E or 0x6F;

    private static bool SendKey(ushort vk, bool keyUp, bool extended)
    {
        var scan = (ushort)MapVirtualKeyW(vk, 0);
        uint flags = 0;
        if (extended) flags |= KEYEVENTF_EXTENDEDKEY;
        if (keyUp) flags |= KEYEVENTF_KEYUP;

        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = scan,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };
        return SendInput(1, [input], Marshal.SizeOf<INPUT>()) == 1;
    }

    private static string ReadWindowText(IntPtr hwnd)
    {
        var len = GetWindowTextLengthW(hwnd);
        if (len <= 0) return "";
        var sb = new StringBuilder(len + 1);
        GetWindowTextW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamR;
    }
}
