using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;

namespace GameLocker.Services;

/// <summary>
/// 识别运行中的游戏是离线单机还是联网/反作弊游戏：
/// 1) 知名联网/服务型/竞技网游特征（可执行文件名、目录名、游戏名称）；
/// 2) 活跃反作弊保护（ACE / EasyAntiCheat / BattlEye / Vanguard / HoYoKProtect / GameGuard 等）；
/// 3) 游戏库元数据中的大型多人在线/网游分类；
/// 4) 进程当前持有的非 80/443 公网 ESTABLISHED TCP 游戏服连接（基于 iphlpapi，无需管理员权限）。
/// </summary>
internal static class OnlineGameDetector
{
    internal readonly record struct DetectionResult(bool IsOnline, string? Reason);

    // 知名全程联网/多人竞技/MMO/二游服务型可执行文件（去扩展名小写）
    private static readonly HashSet<string> KnownOnlineExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        // 国产热门二游 / 网游 / 竞技
        "yuanshen", "genshinimpact", "starrail", "zenlesszonezero", "bh3",
        "x6game", "x6game-win64-shipping", // 无限暖暖
        "narakabladepoint", "naraka", // 永劫无间
        "deltaforceclient-win64-shipping", "df_launcher", // 三角洲行动
        "arenabreakout", "uagame", // 暗区突围
        "qrsl", // 幻塔
        "jx3client", "jx3clientx64", // 剑网3
        "nsh", // 逆水寒
        "wuxia_client", // 天涯明月刀
        "yysls", // 燕云十六声
        "dnf", "crossfire", "league of legends", "valorant-win64-shipping", "valorant",
        "tslgame", // PUBG
        "lostark", "snowbreak",
        "gf2_exilium", // 少前2
        // 全球热门竞技 / MMO / 服务型网游
        "cs2", "csgo", "dota2", "r5apex", "r5apex_dx12",
        "fortniteclient-win64-shipping", "overwatch", "cod", "rainbowsix", "rainbowsix_vulkan",
        "rocketleague", "warframe.x64", "warframe", "destiny2",
        "wow", "wowclassic", "ffxiv_dx11", "ffxiv", "gw2-64",
        "escapefromtarkov", "deadbydaylight-win64-shipping", "helldivers2",
        "pathofexile", "pathofexile_x64", "pathofexilesteam", "pathofexile2", "pathofexile2steam",
        "diablo iv", "bf2042", "bfv", "bf1", "robloxplayerbeta",
        "fallguys_client_game", "tf_win64", "sotgame", "marvel-win64-shipping",
        "discovery", "rustclient", "aces", "worldoftanks", "worldofwarships",
        "pubg", "hearthstone", "heroesofthestorm_x64", "diablo iii64",
        "blackdesert64", "eso64", "newworld", "throneandliberty", "oncehuman"
    };

    // 仅在目录名/标题中精确命中已知全程联网游戏（解决 Client-Win64-Shipping 等通用名，如鸣潮）
    private static readonly string[] KnownOnlineTitleTokens =
    [
        "wuthering waves", "鸣潮", "genshin impact", "原神",
        "honkai: star rail", "honkai star rail", "崩坏：星穹铁道", "星穹铁道",
        "zenless zone zero", "绝区零", "honkai impact 3", "崩坏3",
        "infinity nikki", "无限暖暖", "naraka", "永劫无间",
        "valorant", "无畏契约", "league of legends", "英雄联盟",
        "counter-strike 2", "dota 2", "apex legends", "overwatch", "守望先锋",
        "world of warcraft", "魔兽世界", "final fantasy xiv", "最终幻想14",
        "delta force", "三角洲行动", "arena breakout", "暗区突围",
        "where winds meet", "燕云十六声", "once human", "七日世界",
        "marvel rivals", "漫威争锋", "helldivers 2", "绝地潜兵",
        "path of exile", "流放之路", "diablo iv", "暗黑破坏神",
        "destiny 2", "命运2", "warframe", "星际战甲", "escape from tarkov", "逃离塔科夫",
        "pubg", "绝地求生", "fortnite", "堡垒之夜", "dead by daylight", "黎明杀机",
        "sea of thieves", "盗贼之海", "lost ark", "命运方舟", "snowbreak", "尘白禁区",
        "rainbow six", "彩虹六号", "call of duty", "使命召唤", "battlefield", "战地",
        "world of tanks", "坦克世界", "world of warships", "战舰世界",
        "war thunder", "战争雷霆", "hearthstone", "炉石传说",
        "counter-strike", "穿越火线", "地下城与勇士", "逆水寒", "剑网3",
        "tower of fantasy", "幻塔", "少女前线2", "少前2", "rocket league", "火箭联盟",
        "black desert", "黑色沙漠", "the elder scrolls online", "上古卷轴online"
    ];

    // 仅强在线/内核反作弊目录标记（发现即代表反作弊联网保护）
    private static readonly string[] AlwaysOnlineAntiCheatMarkers =
    [
        "AntiCheatExpert", "ACE-BASE", "HoYoKProtect", "mhyprot2.sys", "mhyprot3.sys",
        "GameGuard", "XIGNCODE", "NeacProtect", "BlackCipher"
    ];

    // 常见多游戏共用的反作弊（需同时确认反作弊进程/服务处于运行状态，避免误伤离线单机版如离线艾尔登法环）
    private static readonly (string FolderMarker, string[] RunningProcesses)[] ActiveAntiCheatPairs =
    [
        ("EasyAntiCheat", ["EasyAntiCheat", "EasyAntiCheat_EOS"]),
        ("EasyAntiCheat_EOS", ["EasyAntiCheat", "EasyAntiCheat_EOS"]),
        ("BattlEye", ["BEService", "BEDaisy", "BEClient", "BEClient_x64"]),
        ("AntiCheatExpert", ["SGuard64", "SGuardSvc64", "ACE-Tray"])
    ];

    private static readonly string[] OnlineGenreKeywords =
    [
        "大型多人在线", "massively multiplayer", "mmorpg", "mmo", "网络游戏", "多人在线竞技", "moba"
    ];

    private readonly record struct CachedDetection(DetectionResult Result, long ExpiresAtMs);
    private static readonly ConcurrentDictionary<string, CachedDetection> DetectionCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, CachedDetection> StaticAntiCheatCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, CachedDetection> ActiveAntiCheatCache = new(StringComparer.OrdinalIgnoreCase);
    private const long PositiveCacheTtlMs = 120_000;
    private const long NegativeCacheTtlMs = 60_000;
    private const long StaticAntiCheatCacheTtlMs = 30 * 60_000;
    private static int _lastWarmupPid;
    private static long _lastWarmupAtMs;

    /// <summary>
    /// 检测到前台切入游戏时在后台线程提前预热探测结果，写入缓存，
    /// 使玩家首次呼出软件/卡包时直接 O(1) 命中缓存，零同步磁盘/进程/TCP 阻塞。
    /// </summary>
    internal static void WarmupAsync(
        int pid,
        string? exePath,
        string? gameName = null,
        string? installDirectory = null,
        string? genre = null)
    {
        if (pid <= 4 || string.IsNullOrWhiteSpace(exePath)) return;
        if (DetectByStaticHints(exePath, gameName, installDirectory, genre).IsOnline) return;
        var now = Environment.TickCount64;
        var cacheKey = $"{pid}|{exePath}";
        if (DetectionCache.TryGetValue(cacheKey, out var cached) && now < cached.ExpiresAtMs)
            return;
        if (Volatile.Read(ref _lastWarmupPid) == pid && now - Volatile.Read(ref _lastWarmupAtMs) < 10_000)
            return;
        Volatile.Write(ref _lastWarmupPid, pid);
        Volatile.Write(ref _lastWarmupAtMs, now);
        _ = Task.Run(() =>
        {
            try
            {
                Detect(pid, exePath, gameName, installDirectory, genre);
                HasCachedStaticAlwaysOnlineAntiCheat(exePath, installDirectory);
            }
            catch { }
        });
    }

    /// <summary>后台线程预热卡包联网/反作弊缓存（大屏选中游戏或启动游戏前调用）。</summary>
    internal static void WarmupForCardPack(
        int runningPid,
        string? exePath,
        string? displayName,
        string? matchName = null,
        string? installDirectory = null,
        string? genre = null)
    {
        try { DetectForCardPack(runningPid, exePath, displayName, matchName, installDirectory, genre); }
        catch { }
    }

    internal static DetectionResult Detect(
        int pid,
        string? exePath,
        string? gameName = null,
        string? installDirectory = null,
        string? genre = null)
    {
        var known = DetectByStaticHints(exePath, gameName, installDirectory, genre);
        if (known.IsOnline) return known;

        var now = Environment.TickCount64;
        var cacheKey = pid > 4 ? $"{pid}|{exePath ?? ""}" : null;
        if (cacheKey is not null
            && DetectionCache.TryGetValue(cacheKey, out var cached)
            && now < cached.ExpiresAtMs)
        {
            return cached.Result;
        }

        DetectionResult result;
        if (HasCachedActiveAntiCheat(exePath, installDirectory))
            result = new(true, "检测到活跃反作弊保护");
        else if (pid > 4 && HasActiveGameServerTcpConnection(pid))
            result = new(true, "检测到实时游戏服务器连接");
        else
            result = new(false, null);

        if (cacheKey is not null)
        {
            if (DetectionCache.Count > 64) DetectionCache.Clear();
            DetectionCache[cacheKey] = new CachedDetection(result, now + (result.IsOnline ? PositiveCacheTtlMs : NegativeCacheTtlMs));
        }

        return result;
    }

    internal static DetectionResult DetectByStaticHints(
        string? exePath,
        string? gameName = null,
        string? installDirectory = null,
        string? genre = null)
    {
        if (!string.IsNullOrWhiteSpace(exePath))
        {
            var stem = Path.GetFileNameWithoutExtension(exePath).Trim();
            if (stem.Length > 0 && KnownOnlineExecutables.Contains(stem))
                return new(true, $"已知联网游戏程序（{stem}）");
        }

        foreach (var text in new[] { gameName, installDirectory, exePath })
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            foreach (var token in KnownOnlineTitleTokens)
            {
                if (text.Contains(token, StringComparison.OrdinalIgnoreCase))
                    return new(true, $"已知联网游戏（{token}）");
            }
        }

        if (!string.IsNullOrWhiteSpace(genre))
        {
            foreach (var kw in OnlineGenreKeywords)
            {
                if (genre.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    return new(true, $"多人在线游戏分类（{kw}）");
            }
        }

        return new(false, null);
    }

    /// <summary>
    /// UI 线程呼出卡包专用零阻塞探测：仅使用内存静态特征与已命中的缓存，绝不在呼出热路径做磁盘 stat 或进程枚举；
    /// 若缓存未命中则设置 <paramref name="needsBackgroundProbe"/> 为 true，由调用方在后台补探。
    /// </summary>
    internal static DetectionResult DetectForCardPackFast(
        int runningPid,
        string? exePath,
        string? displayName,
        string? matchName,
        string? installDirectory,
        string? genre,
        out bool needsBackgroundProbe)
    {
        needsBackgroundProbe = false;
        var hit = DetectByStaticHints(exePath, displayName, installDirectory, genre);
        if (hit.IsOnline) return hit;

        if (!string.IsNullOrWhiteSpace(matchName)
            && !string.Equals(matchName, displayName, StringComparison.OrdinalIgnoreCase))
        {
            hit = DetectByStaticHints(exePath, matchName, installDirectory, genre);
            if (hit.IsOnline) return hit;
        }

        if (string.IsNullOrWhiteSpace(exePath) && string.IsNullOrWhiteSpace(installDirectory))
            return new(false, null);

        var key = $"{installDirectory ?? ""}|{exePath ?? ""}";
        var now = Environment.TickCount64;
        if (StaticAntiCheatCache.TryGetValue(key, out var staticCached) && now < staticCached.ExpiresAtMs)
        {
            if (staticCached.Result.IsOnline)
                return new(true, "检测到强在线反作弊组件");
        }
        else
        {
            needsBackgroundProbe = true;
        }

        if (runningPid > 4)
        {
            if (ActiveAntiCheatCache.TryGetValue(key, out var activeCached) && now < activeCached.ExpiresAtMs)
            {
                if (activeCached.Result.IsOnline)
                    return new(true, "检测到活跃反作弊保护");
            }
            else
            {
                needsBackgroundProbe = true;
            }
        }

        return new(false, null);
    }

    /// <summary>
    /// 供游戏卡包与自动存档判断是否属于「联网/反作弊游戏」（从而隐藏「存档」与「修改器」卡片或跳过自动存档）：
    /// 1) 静态特征命中（可执行文件名、中英文标题/原名、安装目录、MMO/网游分类）；
    /// 2) 安装目录存在强在线内核反作弊标记（带缓存，零重复磁盘阻塞）；
    /// 3) 游戏正在运行时检查其安装目录对应的反作弊进程（如 EAC / BattlEye / ACE）是否处于活跃状态。
    /// 注意：不依据进程普通 TCP 连接隐藏存档与修改器，避免单机游戏因 Steamworks / EOS / 代理 / 遥测连接被误判。
    /// </summary>
    internal static DetectionResult DetectForCardPack(
        int runningPid,
        string? exePath,
        string? displayName,
        string? matchName = null,
        string? installDirectory = null,
        string? genre = null)
    {
        var hit = DetectByStaticHints(exePath, displayName, installDirectory, genre);
        if (hit.IsOnline) return hit;

        if (!string.IsNullOrWhiteSpace(matchName)
            && !string.Equals(matchName, displayName, StringComparison.OrdinalIgnoreCase))
        {
            hit = DetectByStaticHints(exePath, matchName, installDirectory, genre);
            if (hit.IsOnline) return hit;
        }

        if (HasCachedStaticAlwaysOnlineAntiCheat(exePath, installDirectory))
            return new(true, "检测到强在线反作弊组件");

        if (runningPid > 4 && HasCachedActiveAntiCheat(exePath, installDirectory))
            return new(true, "检测到活跃反作弊保护");

        return new(false, null);
    }

    private static bool HasCachedActiveAntiCheat(string? exePath, string? installDirectory)
    {
        if (string.IsNullOrWhiteSpace(exePath) && string.IsNullOrWhiteSpace(installDirectory))
            return false;
        var key = $"{installDirectory ?? ""}|{exePath ?? ""}";
        var now = Environment.TickCount64;
        if (ActiveAntiCheatCache.TryGetValue(key, out var cached) && now < cached.ExpiresAtMs)
            return cached.Result.IsOnline;

        var found = HasActiveAntiCheat(exePath, installDirectory);
        if (ActiveAntiCheatCache.Count > 128) ActiveAntiCheatCache.Clear();
        ActiveAntiCheatCache[key] = new CachedDetection(
            new(found, null),
            now + (found ? PositiveCacheTtlMs : NegativeCacheTtlMs));
        return found;
    }

    private static bool HasCachedStaticAlwaysOnlineAntiCheat(string? exePath, string? installDirectory)
    {
        if (string.IsNullOrWhiteSpace(exePath) && string.IsNullOrWhiteSpace(installDirectory))
            return false;
        var key = $"{installDirectory ?? ""}|{exePath ?? ""}";
        var now = Environment.TickCount64;
        if (StaticAntiCheatCache.TryGetValue(key, out var cached) && now < cached.ExpiresAtMs)
            return cached.Result.IsOnline;

        var found = HasAlwaysOnlineAntiCheatMarker(exePath, installDirectory);
        if (StaticAntiCheatCache.Count > 128) StaticAntiCheatCache.Clear();
        StaticAntiCheatCache[key] = new CachedDetection(new(found, null), now + StaticAntiCheatCacheTtlMs);
        return found;
    }

    private static bool HasAlwaysOnlineAntiCheatMarker(string? exePath, string? installDirectory)
    {
        foreach (var dir in CollectProbeRoots(exePath, installDirectory))
        {
            foreach (var marker in AlwaysOnlineAntiCheatMarkers)
            {
                try
                {
                    var probe = Path.Combine(dir, marker);
                    if (Directory.Exists(probe) || File.Exists(probe))
                        return true;
                }
                catch { }
            }
        }
        return false;
    }

    private static readonly HashSet<string> SharedLibraryFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "common", "steamapps", "steam", "epic games", "games", "xboxgames",
        "program files", "program files (x86)", "users"
    };

    private static bool IsSharedContainerOrRoot(string dir)
    {
        try
        {
            var full = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var root = Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase)) return true;
            var name = Path.GetFileName(full);
            return string.IsNullOrEmpty(name) || SharedLibraryFolderNames.Contains(name);
        }
        catch { return true; }
    }

    private static List<string> CollectProbeRoots(string? exePath, string? installDirectory)
    {
        var roots = new List<string>();
        string? normalizedInstall = null;
        if (!string.IsNullOrWhiteSpace(installDirectory) && Directory.Exists(installDirectory))
        {
            try { normalizedInstall = Path.GetFullPath(installDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
            catch { normalizedInstall = installDirectory; }
            if (!IsSharedContainerOrRoot(normalizedInstall))
                roots.Add(normalizedInstall);
        }
        if (!string.IsNullOrWhiteSpace(exePath))
        {
            var dir = Path.GetDirectoryName(exePath);
            for (var i = 0; i < 4 && !string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir); i++)
            {
                if (IsSharedContainerOrRoot(dir)) break;
                string normalizedDir;
                try { normalizedDir = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
                catch { normalizedDir = dir; }
                if (!roots.Contains(normalizedDir, StringComparer.OrdinalIgnoreCase))
                    roots.Add(normalizedDir);
                if (normalizedInstall is not null
                    && string.Equals(normalizedDir, normalizedInstall, StringComparison.OrdinalIgnoreCase))
                    break;
                dir = Path.GetDirectoryName(dir);
            }
        }
        return roots;
    }

    private static bool HasActiveAntiCheat(string? exePath, string? installDirectory)
    {
        var roots = CollectProbeRoots(exePath, installDirectory);

        foreach (var dir in roots)
        {
            foreach (var marker in AlwaysOnlineAntiCheatMarkers)
            {
                try
                {
                    var probe = Path.Combine(dir, marker);
                    if (Directory.Exists(probe) || File.Exists(probe))
                        return true;
                }
                catch { }
            }
        }

        // 若存在 EAC / BattlEye / ACE 目录，同时核查反作弊进程确实在运行
        foreach (var (folder, procs) in ActiveAntiCheatPairs)
        {
            var hasFolder = false;
            foreach (var dir in roots)
            {
                try
                {
                    if (Directory.Exists(Path.Combine(dir, folder)))
                    {
                        hasFolder = true;
                        break;
                    }
                }
                catch { }
            }
            if (!hasFolder) continue;
            foreach (var procName in procs)
            {
                try
                {
                    var found = Process.GetProcessesByName(procName);
                    var running = found.Length > 0;
                    foreach (var p in found) p.Dispose();
                    if (running) return true;
                }
                catch { }
            }
        }

        return false;
    }

    /// <summary>
    /// 检测进程是否持有连接到公网 IP、且远端端口非 80/443（排除普通遥测/登录/DRM HTTPS）的 ESTABLISHED TCP 长连接。
    /// </summary>
    internal static bool HasActiveGameServerTcpConnection(int pid)
    {
        if (pid <= 4) return false;
        return HasExternalGameTcpV4(pid) || HasExternalGameTcpV6(pid);
    }

    private static bool HasExternalGameTcpV4(int pid)
    {
        try
        {
            uint size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_CONNECTIONS, 0);
            if (size == 0 || size > 4 * 1024 * 1024) return false;
            var buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (GetExtendedTcpTable(buf, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_CONNECTIONS, 0) != 0)
                    return false;
                var count = Marshal.ReadInt32(buf);
                var rowSize = Marshal.SizeOf<MibTcpRowOwnerPid>();
                var offset = 4;
                for (var i = 0; i < count && offset + rowSize <= size; i++, offset += rowSize)
                {
                    var row = Marshal.PtrToStructure<MibTcpRowOwnerPid>(buf + offset);
                    if ((int)row.OwningPid != pid || row.State != MIB_TCP_STATE_ESTAB) continue;
                    var remotePort = NetworkToHostPort(row.RemotePort);
                    if (IsGameServerPort(remotePort) && IsExternalIpv4(row.RemoteAddr))
                        return true;
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { }
        return false;
    }

    private static bool HasExternalGameTcpV6(int pid)
    {
        try
        {
            uint size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET6, TCP_TABLE_OWNER_PID_CONNECTIONS, 0);
            if (size == 0 || size > 4 * 1024 * 1024) return false;
            var buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (GetExtendedTcpTable(buf, ref size, false, AF_INET6, TCP_TABLE_OWNER_PID_CONNECTIONS, 0) != 0)
                    return false;
                var count = Marshal.ReadInt32(buf);
                var rowSize = Marshal.SizeOf<MibTcp6RowOwnerPid>();
                var offset = 4;
                for (var i = 0; i < count && offset + rowSize <= size; i++, offset += rowSize)
                {
                    var row = Marshal.PtrToStructure<MibTcp6RowOwnerPid>(buf + offset);
                    if ((int)row.OwningPid != pid || row.State != MIB_TCP_STATE_ESTAB) continue;
                    var remotePort = NetworkToHostPort(row.RemotePort);
                    if (IsGameServerPort(remotePort) && IsExternalIpv6(row.RemoteAddr))
                        return true;
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { }
        return false;
    }

    internal static bool IsGameServerPort(int port) =>
        port > 0 && port != 80 && port != 443 && port != 53;

    internal static bool IsExternalIpv4(uint addr)
    {
        if (addr == 0) return false;
        var b0 = addr & 0xFF;
        var b1 = (addr >> 8) & 0xFF;
        if (b0 == 127 || b0 == 0) return false; // loopback / unspecified
        if (b0 == 169 && b1 == 254) return false; // link-local
        if (b0 == 198 && (b1 == 18 || b1 == 19)) return false; // RFC 2544 / 代理 TUN 虚拟网段（Clash / Mihomo Fake-IP）
        // 注：保留局域网联机（10.x / 192.168.x / 172.16-31.x）也视为联机状态，仅排除本机环回、链路本地与代理虚拟网段
        return true;
    }

    private static bool IsExternalIpv6(byte[]? addr)
    {
        if (addr is null || addr.Length != 16) return false;
        var ip = new IPAddress(addr);
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.IPv6None) || ip.Equals(IPAddress.IPv6Any) || ip.IsIPv6LinkLocal)
            return false;
        if (ip.IsIPv4MappedToIPv6)
        {
            var v4 = ip.MapToIPv4().GetAddressBytes();
            var packed = (uint)(v4[0] | (v4[1] << 8) | (v4[2] << 16) | (v4[3] << 24));
            return IsExternalIpv4(packed);
        }
        return true;
    }

    private static int NetworkToHostPort(uint raw) =>
        (int)(((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF));

    private const int AF_INET = 2;
    private const int AF_INET6 = 23;
    private const int TCP_TABLE_OWNER_PID_CONNECTIONS = 4;
    private const uint MIB_TCP_STATE_ESTAB = 5;

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcpRowOwnerPid
    {
        public uint State;
        public uint LocalAddr;
        public uint LocalPort;
        public uint RemoteAddr;
        public uint RemotePort;
        public uint OwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcp6RowOwnerPid
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] LocalAddr;
        public uint LocalScopeId;
        public uint LocalPort;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] RemoteAddr;
        public uint RemoteScopeId;
        public uint RemotePort;
        public uint State;
        public uint OwningPid;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable, ref uint pdwSize, bool bOrder, int ulAf, int tableClass, uint reserved);
}
