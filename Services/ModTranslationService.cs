using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace GameLocker.Services;

/// <summary>
/// Nexus Mods 专用中文化服务：
/// - 常见 N 网分类零延迟词典直译
/// - 持久化本地译文缓存（%APPDATA%\GameLocker\mod-translate-cache.json），已翻内容重启后 0ms 秒出中文且大幅省额度
/// - 四级容灾批量翻译：
///   1) Google clients5 多 q 数组批量接口（抗 429、严格 1 对 1）
///   2) Google translate_a/single 批量接口（独立冷却）
///   3) MyMemory 打包多行 + 3 并发批量（2~3 秒翻完一整页，告别串行超时）
///   4) Bing 中国直连兜底
/// </summary>
internal static class ModTranslationService
{
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36";
    private const string MyMemoryEmail = "gamelocker@outlook.com";
    private const int MaxDiskCacheEntries = 2500;

    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly ConcurrentDictionary<string, string> EnToZhCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, string> ZhToEnCache = new(StringComparer.Ordinal);

    private static long _clients5CooldownUntilMs;
    private static long _gtxCooldownUntilMs;

    private static readonly object DiskCacheGate = new();
    private static bool _diskCacheLoaded;
    private static bool _diskCacheDirty;
    private static int _diskSaveScheduled;

    private static string DiskCachePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GameLocker",
        "mod-translate-cache.json");

    private sealed class SafeSystemProxy : IWebProxy
    {
        private static readonly object Gate = new();
        private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(2);
        private static DateTime _directUntil = DateTime.MinValue;

        public ICredentials? Credentials { get; set; }

        public Uri? GetProxy(Uri destination)
        {
            lock (Gate)
            {
                if (DateTime.UtcNow < _directUntil) return null;
                Uri? proxy;
                try { proxy = HttpClient.DefaultProxy.GetProxy(destination); }
                catch { return null; }
                if (proxy is null || proxy == destination || !proxy.IsLoopback) return proxy;
                if (CanConnect(proxy))
                {
                    _directUntil = DateTime.MinValue;
                    return proxy;
                }
                _directUntil = DateTime.UtcNow + RetryAfter;
                return null;
            }
        }

        public bool IsBypassed(Uri host)
        {
            try { return HttpClient.DefaultProxy.IsBypassed(host); }
            catch { return true; }
        }

        private static bool CanConnect(Uri proxy)
        {
            try
            {
                using var client = new TcpClient();
                return client.ConnectAsync(proxy.Host, proxy.Port)
                    .Wait(TimeSpan.FromMilliseconds(450)) && client.Connected;
            }
            catch { return false; }
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = true,
            Proxy = new SafeSystemProxy { Credentials = HttpClient.DefaultProxy.Credentials },
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return http;
    }

    private static readonly Dictionary<string, string> CategoryGlossary = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Modders Resources"] = "模组前置/框架",
        ["Modders Resources and Tutorials"] = "模组前置/教程",
        ["Utilities"] = "实用工具",
        ["Tools"] = "实用工具",
        ["Scripts"] = "脚本扩展",
        ["Gameplay"] = "玩法机制",
        ["Gameplay Changes"] = "玩法改动",
        ["Gameplay Effects and Changes"] = "玩法与效果",
        ["Visuals and Graphics"] = "画质与画面",
        ["Graphics"] = "画面增强",
        ["Visuals"] = "视觉表现",
        ["Models and Textures"] = "模型与材质",
        ["Textures"] = "高清材质",
        ["Models"] = "模型资源",
        ["Meshes"] = "模型网格",
        ["Reshade Presets"] = "ReShade 滤镜",
        ["ENB and ReShade Presets"] = "ENB / 滤镜预设",
        ["Presets - ENB and ReShade"] = "ENB / 滤镜预设",
        ["User Interface"] = "界面与菜单",
        ["UI"] = "界面菜单",
        ["HUD"] = "界面 HUD",
        ["Menus"] = "菜单界面",
        ["Menu"] = "菜单界面",
        ["Main Menu"] = "主菜单",
        ["Bug Fixes"] = "漏洞修复",
        ["Fixes"] = "问题修复",
        ["Patches"] = "兼容补丁",
        ["Armour"] = "服装护甲",
        ["Armor"] = "服装护甲",
        ["Armour - Shields"] = "盾牌护甲",
        ["Armour and Clothing"] = "服装与护甲",
        ["Clothing"] = "服装外观",
        ["Clothing and Accessories"] = "服装与饰品",
        ["Apparel"] = "服装外观",
        ["Weapons"] = "武器装备",
        ["Weapons and Armour"] = "武器与护甲",
        ["Characters"] = "角色外观",
        ["Character Presets"] = "捏脸预设",
        ["Appearance"] = "外观美化",
        ["Appearance Change Unlocker Preset"] = "外观预设",
        ["Appearance Menu Mod Preset"] = "外观菜单预设",
        ["Hair and Face Models"] = "发型与捏脸",
        ["NPC"] = "NPC 修改",
        ["Followers & Companions"] = "随从与同伴",
        ["Followers & Companions - Creatures"] = "生物随从",
        ["Companions"] = "同伴",
        ["Creatures"] = "生物与怪物",
        ["Creatures and Mounts"] = "生物与坐骑",
        ["Monsters"] = "怪物修改",
        ["Audio"] = "音效与音乐",
        ["Audio - Music"] = "音乐替换",
        ["Audio - SFX"] = "音效替换",
        ["Audio Replacer"] = "音频替换",
        ["AI Voices"] = "AI 语音",
        ["Sounds and Music"] = "音效与音乐",
        ["Animation"] = "动作动画",
        ["Animations"] = "动作动画",
        ["Combat"] = "战斗系统",
        ["Magic"] = "魔法系统",
        ["Magic - Gameplay"] = "魔法玩法",
        ["Magic - Spells & Enchantments"] = "魔法与附魔",
        ["Items"] = "物品道具",
        ["Items and Objects - Player"] = "玩家物品",
        ["Items and Objects - World"] = "世界物品",
        ["Collectibles"] = "收集品",
        ["Collectables, Treasure Hunts, and Puzzles"] = "收集与解谜",
        ["Crafting"] = "制作与合成",
        ["Alchemy"] = "炼金系统",
        ["Cheats and God items"] = "作弊与强力物品",
        ["Cheats"] = "作弊辅助",
        ["Save Games"] = "存档分享",
        ["Quests and Adventures"] = "任务与冒险",
        ["Locations"] = "地点与地图",
        ["Locations - New"] = "新地点/地图",
        ["Locations - Vanilla"] = "原版地点改造",
        ["Dungeons"] = "地下城",
        ["Buildings"] = "建筑设施",
        ["Cities, Towns, Villages, and Hamlets"] = "城镇与聚落",
        ["Player homes"] = "玩家住宅",
        ["Apartment"] = "公寓住宅",
        ["Add-On Apartment"] = "扩展公寓",
        ["Props and Decorations"] = "道具与装饰",
        ["Guilds/Factions"] = "公会与阵营",
        ["Immersion"] = "沉浸感增强",
        ["Overhauls"] = "大型重制/大修",
        ["Environment"] = "环境与天气",
        ["Environmental"] = "环境与天气",
        ["Weather and Lighting"] = "天气与光照",
        ["Lighting"] = "光照效果",
        ["Vehicles"] = "载具",
        ["Vehicles & Mounts"] = "载具与坐骑",
        ["Camera"] = "镜头视角",
        ["Controls"] = "操作与控制",
        ["Performance"] = "性能优化",
        ["Translations"] = "汉化翻译",
        ["Localisation"] = "本地化/汉化",
        ["Miscellaneous"] = "综合/其他",
        ["Misc"] = "综合/其他",
        ["Skills and Leveling"] = "技能与升级",
        ["Races, Classes, and Birthsigns"] = "种族与职业",
        ["Body, Face, and Hair"] = "体型与发型",
        ["Poses"] = "动作姿势",
        ["Photo Mode"] = "拍照模式",
        ["Stealth"] = "潜行机制",
        ["Shouts"] = "龙吼能力",
        ["VR"] = "VR 适配",
        ["Atelier Shop"] = "虚拟商店",
        ["Adverts"] = "广告贴图"
    };

    private static string NormalizeCategoryKey(string text)
    {
        var trimmed = text.Trim();
        if (!trimmed.Contains("  ", StringComparison.Ordinal)) return trimmed;
        var sb = new StringBuilder(trimmed.Length);
        var prevSpace = false;
        foreach (var ch in trimmed)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!prevSpace) sb.Append(' ');
                prevSpace = true;
            }
            else
            {
                sb.Append(ch);
                prevSpace = false;
            }
        }
        return sb.ToString();
    }

    private static void EnsureDiskCacheLoaded()
    {
        if (_diskCacheLoaded) return;
        lock (DiskCacheGate)
        {
            if (_diskCacheLoaded) return;
            _diskCacheLoaded = true;
            try
            {
                if (!File.Exists(DiskCachePath)) return;
                var json = File.ReadAllText(DiskCachePath);
                var map = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                if (map is null) return;
                foreach (var (k, v) in map)
                {
                    if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
                        EnToZhCache.TryAdd(k, v);
                }
            }
            catch { }
        }
    }

    private static void PutCache(string key, string zh)
    {
        EnToZhCache[key] = zh;
        _diskCacheDirty = true;
        if (Interlocked.CompareExchange(ref _diskSaveScheduled, 1, 0) == 0)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(2500).ConfigureAwait(false);
                    FlushDiskCache();
                }
                finally
                {
                    Interlocked.Exchange(ref _diskSaveScheduled, 0);
                }
            });
        }
    }

    private static void FlushDiskCache()
    {
        lock (DiskCacheGate)
        {
            if (!_diskCacheDirty) return;
            _diskCacheDirty = false;
            try
            {
                var snapshot = EnToZhCache.Take(MaxDiskCacheEntries).ToDictionary(kv => kv.Key, kv => kv.Value);
                var dir = Path.GetDirectoryName(DiskCachePath);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                var tmp = DiskCachePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot));
                File.Move(tmp, DiskCachePath, overwrite: true);
            }
            catch { }
        }
    }

    internal static bool ContainsChinese(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var ch in text)
        {
            if (ch is >= '\u4E00' and <= '\u9FFF') return true;
        }
        return false;
    }

    /// <summary>判断是否以中文为主（中英混排且英文占主导时仍需要翻译英文部分）。</summary>
    internal static bool IsPredominantlyChinese(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var zh = 0;
        var en = 0;
        foreach (var ch in text)
        {
            if (ch is >= '\u4E00' and <= '\u9FFF') zh++;
            else if (ch is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z')) en++;
        }
        if (zh == 0) return false;
        if (en < 10) return true;
        return zh * 2 >= en;
    }

    internal static string TranslateCategoryInstant(string? category)
    {
        EnsureDiskCacheLoaded();
        if (string.IsNullOrWhiteSpace(category)) return "";
        var trimmed = category.Trim();
        if (ContainsChinese(trimmed)) return trimmed;
        var norm = NormalizeCategoryKey(trimmed);
        if (CategoryGlossary.TryGetValue(norm, out var hit)) return hit;
        if (EnToZhCache.TryGetValue(trimmed, out var cached)) return cached;
        if (!string.Equals(norm, trimmed, StringComparison.Ordinal) && EnToZhCache.TryGetValue(norm, out var cachedNorm)) return cachedNorm;
        return trimmed;
    }

    internal static string? TryGetCachedZh(string? english)
    {
        EnsureDiskCacheLoaded();
        if (string.IsNullOrWhiteSpace(english)) return null;
        var key = english.Trim();
        if (IsPredominantlyChinese(key)) return key;
        if (CategoryGlossary.TryGetValue(NormalizeCategoryKey(key), out var cat)) return cat;
        return EnToZhCache.TryGetValue(key, out var hit) ? hit : null;
    }

    /// <summary>批量将英文文本列表翻译为简体中文（clients5 多 q 数组 → gtx → MyMemory 并发打包 → BingCN）。</summary>
    internal static async Task<Dictionary<string, string>> TranslateBatchToChineseAsync(
        IEnumerable<string?> rawTexts,
        CancellationToken ct = default,
        Action<Dictionary<string, string>>? onBatchReady = null)
    {
        EnsureDiskCacheLoaded();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var toTranslate = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var raw in rawTexts)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var key = raw.Trim();
            if (!seen.Add(key)) continue;

            if (IsPredominantlyChinese(key))
            {
                result[key] = key;
                continue;
            }
            if (CategoryGlossary.TryGetValue(NormalizeCategoryKey(key), out var cat))
            {
                result[key] = cat;
                continue;
            }
            if (EnToZhCache.TryGetValue(key, out var cached))
            {
                result[key] = cached;
                continue;
            }
            toTranslate.Add(key);
        }

        if (toTranslate.Count == 0) return result;

        // 每批 8 条，快速分批即时刷新卡片
        const int batchSize = 8;
        for (var offset = 0; offset < toTranslate.Count; offset += batchSize)
        {
            ct.ThrowIfCancellationRequested();
            var slice = toTranslate.GetRange(offset, Math.Min(batchSize, toTranslate.Count - offset));
            var cleanLines = slice.Select(SanitizeSingleLine).ToList();

            string?[]? translated = null;

            // 1) 首选 Google clients5 多 q 数组批量接口（独立配额，严格 1 对 1 数组返回）
            if (Environment.TickCount64 >= Volatile.Read(ref _clients5CooldownUntilMs))
            {
                translated = await TranslateBatchViaClients5Async(cleanLines, "en", "zh-CN", ct).ConfigureAwait(false);
            }

            // 2) 回退 Google gtx 批量接口
            if (translated is null || !translated.Any(HasValidZh))
            {
                if (Environment.TickCount64 >= Volatile.Read(ref _gtxCooldownUntilMs))
                    translated = await TranslateBatchViaGtxAsync(cleanLines, "en", "zh-CN", ct).ConfigureAwait(false);
            }

            // 3) 回退 MyMemory 多行打包 + 3 路并发（整批 8 条约 2~3 秒翻完，不会因串行而超时）
            if (translated is null || !translated.Any(HasValidZh))
            {
                translated = await TranslateBatchViaMyMemoryParallelAsync(cleanLines, "en", "zh-CN", ct).ConfigureAwait(false);
            }

            // 4) 末级回退 Bing 中国直连
            if (translated is null || !translated.Any(HasValidZh))
            {
                try
                {
                    using var bingCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    bingCts.CancelAfter(TimeSpan.FromSeconds(8));
                    translated = await GameLibraryNewsService.TranslateViaBingCnAsync(cleanLines, bingCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    DebugLog.Write($"[MOD翻译] BingCN 兜底失败：{ex.Message}");
                }
            }

            var batchDelta = new Dictionary<string, string>(StringComparer.Ordinal);
            if (translated is not null)
            {
                for (var i = 0; i < slice.Count && i < translated.Length; i++)
                {
                    var zh = translated[i]?.Trim();
                    if (!string.IsNullOrWhiteSpace(zh) && ContainsChinese(zh))
                    {
                        PutCache(slice[i], zh);
                        result[slice[i]] = zh;
                        batchDelta[slice[i]] = zh;
                    }
                }
            }

            if (batchDelta.Count > 0)
                onBatchReady?.Invoke(batchDelta);
        }

        return result;
    }

    /// <summary>分段翻译较长的 MOD 说明正文（保留段落换行）。</summary>
    internal static async Task<string?> TranslateLongTextToChineseAsync(string? rawText, CancellationToken ct = default)
    {
        EnsureDiskCacheLoaded();
        if (string.IsNullOrWhiteSpace(rawText)) return null;
        var trimmed = rawText.Trim();
        if (IsPredominantlyChinese(trimmed)) return trimmed;
        if (EnToZhCache.TryGetValue(trimmed, out var cached)) return cached;

        var paragraphs = trimmed
            .Replace("\r\n", "\n")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .Take(16)
            .ToList();

        if (paragraphs.Count == 0) return null;

        var map = await TranslateBatchToChineseAsync(paragraphs, ct).ConfigureAwait(false);
        if (map.Count == 0) return null;

        var output = paragraphs.Select(p => map.TryGetValue(p, out var zh) ? zh : p);
        var joined = string.Join("\n\n", output);
        if (ContainsChinese(joined))
            PutCache(trimmed, joined);
        return joined;
    }

    /// <summary>若用户输入中文搜索词，自动翻译为英文供 Nexus Mods 搜索。</summary>
    internal static async Task<string> TranslateSearchKeywordToEnglishAsync(string keyword, CancellationToken ct = default)
    {
        var trimmed = keyword?.Trim() ?? "";
        if (trimmed.Length == 0 || !ContainsChinese(trimmed)) return trimmed;
        if (ZhToEnCache.TryGetValue(trimmed, out var cached)) return cached;

        // 1) clients5 中译英
        if (Environment.TickCount64 >= Volatile.Read(ref _clients5CooldownUntilMs))
        {
            var arr = await TranslateBatchViaClients5Async([trimmed], "zh-CN", "en", ct).ConfigureAwait(false);
            var clean = arr?.FirstOrDefault()?.Trim().Trim('.', '!', '?', '"', '\'');
            if (!string.IsNullOrWhiteSpace(clean) && !ContainsChinese(clean))
            {
                ZhToEnCache[trimmed] = clean;
                return clean;
            }
        }

        // 2) gtx 中译英
        if (Environment.TickCount64 >= Volatile.Read(ref _gtxCooldownUntilMs))
        {
            var g = await TranslateSingleViaGtxAsync(trimmed, "zh-CN", "en", ct).ConfigureAwait(false);
            var clean = g?.Trim().Trim('.', '!', '?', '"', '\'');
            if (!string.IsNullOrWhiteSpace(clean) && !ContainsChinese(clean))
            {
                ZhToEnCache[trimmed] = clean;
                return clean;
            }
        }

        // 3) MyMemory 中译英
        var mm = await CallMyMemorySingleAsync(trimmed, "zh-CN", "en", ct).ConfigureAwait(false);
        var mmClean = mm?.Trim().Trim('.', '!', '?', '"', '\'');
        if (!string.IsNullOrWhiteSpace(mmClean) && !ContainsChinese(mmClean))
        {
            ZhToEnCache[trimmed] = mmClean;
            return mmClean;
        }
        return trimmed;
    }

    // ---- Engine 1: Google clients5 多 q 批量接口 ----

    private static async Task<string?[]?> TranslateBatchViaClients5Async(
        IReadOnlyList<string> lines,
        string sl,
        string tl,
        CancellationToken ct)
    {
        if (lines.Count == 0) return [];
        try
        {
            var url = $"https://clients5.google.com/translate_a/t?client=dict-chrome-ex&sl={Uri.EscapeDataString(sl)}&tl={Uri.EscapeDataString(tl)}";
            var formItems = lines.Select(line => new KeyValuePair<string, string>("q", line));
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new FormUrlEncodedContent(formItems)
            };
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));
            using var resp = await Http.SendAsync(req, timeoutCts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                DebugLog.Write($"[MOD翻译] Clients5 HTTP {(int)resp.StatusCode}");
                if ((int)resp.StatusCode is 429 or 403)
                    Volatile.Write(ref _clients5CooldownUntilMs, Environment.TickCount64 + 2 * 60 * 1000);
                return null;
            }

            var json = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;

            var output = new string?[lines.Count];
            var len = Math.Min(lines.Count, doc.RootElement.GetArrayLength());
            for (var i = 0; i < len; i++)
            {
                var el = doc.RootElement[i];
                if (el.ValueKind == JsonValueKind.String)
                    output[i] = el.GetString()?.Trim();
                else if (el.ValueKind == JsonValueKind.Array && el.GetArrayLength() > 0 && el[0].ValueKind == JsonValueKind.String)
                    output[i] = el[0].GetString()?.Trim();
            }
            return output;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            DebugLog.Write($"[MOD翻译] Clients5 异常：{ex.Message}");
            Volatile.Write(ref _clients5CooldownUntilMs, Environment.TickCount64 + 60 * 1000);
            return null;
        }
    }

    // ---- Engine 2: Google gtx 批量接口 ----

    private static async Task<string?[]?> TranslateBatchViaGtxAsync(
        IReadOnlyList<string> lines,
        string sl,
        string tl,
        CancellationToken ct)
    {
        if (lines.Count == 0) return [];
        var joined = string.Join("\n", lines);
        var translatedText = await TranslateSingleViaGtxAsync(joined, sl, tl, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(translatedText)) return null;

        var parts = translatedText.Replace("\r\n", "\n").Split('\n');
        if (parts.Length == lines.Count)
            return parts.Select(p => p.Trim()).ToArray();
        return null;
    }

    private static async Task<string?> TranslateSingleViaGtxAsync(string text, string sl, string tl, CancellationToken ct)
    {
        try
        {
            var url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl={Uri.EscapeDataString(sl)}&tl={Uri.EscapeDataString(tl)}&dt=t";
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("q", text)])
            };
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));
            using var resp = await Http.SendAsync(req, timeoutCts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                DebugLog.Write($"[MOD翻译] Google GTX HTTP {(int)resp.StatusCode}");
                if ((int)resp.StatusCode is 429 or 403)
                    Volatile.Write(ref _gtxCooldownUntilMs, Environment.TickCount64 + 3 * 60 * 1000);
                return null;
            }

            var json = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                return null;

            var segments = doc.RootElement[0];
            if (segments.ValueKind != JsonValueKind.Array) return null;

            var sb = new StringBuilder();
            foreach (var seg in segments.EnumerateArray())
            {
                if (seg.ValueKind == JsonValueKind.Array && seg.GetArrayLength() > 0 && seg[0].ValueKind == JsonValueKind.String)
                    sb.Append(seg[0].GetString());
            }
            return sb.Length > 0 ? sb.ToString() : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            DebugLog.Write($"[MOD翻译] Google GTX 异常：{ex.Message}");
            Volatile.Write(ref _gtxCooldownUntilMs, Environment.TickCount64 + 2 * 60 * 1000);
            return null;
        }
    }

    // ---- Engine 3: MyMemory 打包多行 + 3 并发 ----

    private static async Task<string?[]> TranslateBatchViaMyMemoryParallelAsync(
        IReadOnlyList<string> lines,
        string sl,
        string tl,
        CancellationToken ct)
    {
        var output = new string?[lines.Count];
        // 按 400 字节上限把多行打包成 2~4 条一组，大幅减少请求次数
        var packs = new List<List<int>>();
        var current = new List<int>();
        var currentBytes = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var len = Encoding.UTF8.GetByteCount(lines[i]);
            if (current.Count > 0 && (current.Count >= 4 || currentBytes + len + 1 > 400))
            {
                packs.Add(current);
                current = [];
                currentBytes = 0;
            }
            current.Add(i);
            currentBytes += len + 1;
        }
        if (current.Count > 0) packs.Add(current);

        using var sem = new SemaphoreSlim(3);
        var tasks = packs.Select(async pack =>
        {
            await sem.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var joined = string.Join("\n", pack.Select(idx => lines[idx]));
                var res = await CallMyMemorySingleAsync(joined, sl, tl, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(res))
                {
                    var parts = res.Replace("\r\n", "\n").Split('\n', StringSplitOptions.TrimEntries);
                    if (parts.Length == pack.Count)
                    {
                        for (var j = 0; j < pack.Count; j++)
                            output[pack[j]] = parts[j];
                        return;
                    }
                }
                // 行数不一致时对本小组逐条兜底（最多 4 条）
                foreach (var idx in pack)
                {
                    var single = await CallMyMemorySingleAsync(lines[idx], sl, tl, ct).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(single))
                        output[idx] = single;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { }
            finally { sem.Release(); }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return output;
    }

    private static async Task<string?> CallMyMemorySingleAsync(string text, string sl, string tl, CancellationToken ct)
    {
        try
        {
            var clipped = text.Length > 420 ? text[..420] : text;
            var url = $"https://api.mymemory.translated.net/get?q={Uri.EscapeDataString(clipped)}"
                + $"&langpair={Uri.EscapeDataString(sl)}|{Uri.EscapeDataString(tl)}&de={Uri.EscapeDataString(MyMemoryEmail)}";
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));
            using var resp = await Http.GetAsync(url, timeoutCts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var json = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("responseStatus", out var status) || status.GetInt32() != 200)
                return null;
            var translated = doc.RootElement.GetProperty("responseData").GetProperty("translatedText").GetString();
            if (string.IsNullOrWhiteSpace(translated)) return null;
            if (translated.Contains("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase)
                || translated.Contains("QUERY LENGTH LIMIT", StringComparison.OrdinalIgnoreCase))
                return null;
            return translated.Trim();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    private static string SanitizeSingleLine(string text)
    {
        var single = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return single.Length > 420 ? single[..420] : single;
    }

    private static bool HasValidZh(string? s) => !string.IsNullOrWhiteSpace(s) && ContainsChinese(s);
}
