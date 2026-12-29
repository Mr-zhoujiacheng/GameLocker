using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using GameLocker.Models;
using Microsoft.Win32;

namespace GameLocker.Services;

/// <summary>
/// 系统优化小组件（WidgetKind.SystemOptimizer）的领域服务：
/// 1. 提供主页按 A 触发的快捷维护动作（默认一键清理释放内存，可选清理临时文件、刷新 DNS、深度清理或打开优化面板）；
/// 2. 提供 21 项真实、可逆的 Windows 系统与游戏优化开关，以及掌机睡眠/休眠四档强接管策略（关闭 / 睡眠 / 休眠 / 睡眠后休眠），
///    参考 YeManCC（硬件加速 GPU 计划、虚拟内存 1GB–32GB、任务栏搜索精简、内存整理）及主流 Windows 调优方案；
/// 3. 实时从 Windows 注册表 / 服务读回当前状态：用户态（HKCU）开关即时无感生效，
///    系统态（HKLM / 服务 / powercfg）走独立安全 UAC 助手（--sysopt-helper）且支持单次提权批量开启推荐游戏优化。
/// </summary>
internal static class SystemOptimizerService
{
    internal const string HelperArgument = "--sysopt-helper";

    internal enum TweakCategory
    {
        All,
        Gaming,
        Sleep,
        Memory,
        Visual,
        Privacy
    }

    [Flags]
    internal enum SleepScope
    {
        None = 0,
        Sleep = 1,
        Hibernate = 2,
        Both = Sleep | Hibernate
    }

    internal sealed record TweakDef(
        string Id,
        TweakCategory Category,
        string Title,
        string Description,
        bool RequiresAdmin,
        bool NeedsReboot,
        bool RecommendedForGaming,
        SleepScope Scope = SleepScope.None);

    internal readonly record struct MemorySnapshot(
        int LoadPercent,
        ulong TotalBytes,
        ulong AvailableBytes,
        ulong UsedBytes)
    {
        public double TotalGb => TotalBytes / (1024.0 * 1024.0 * 1024.0);
        public double AvailableGb => AvailableBytes / (1024.0 * 1024.0 * 1024.0);
        public double UsedGb => UsedBytes / (1024.0 * 1024.0 * 1024.0);
    }

    internal readonly record struct ActionResult(
        bool Ok,
        string Message,
        string? TileBadge = null);

    internal readonly record struct TweakResult(
        bool Ok,
        bool ActualState,
        string Message);

    private static readonly SemaphoreSlim AdminGate = new(1, 1);

    internal static readonly TweakDef[] AllTweaks =
    [
        // ── 游戏与图形 ──
        new("game_mode", TweakCategory.Gaming, "Windows 游戏模式",
            "优先为前台游戏分配 CPU/GPU 资源并抑制后台更新干扰",
            RequiresAdmin: false, NeedsReboot: false, RecommendedForGaming: true),
        new("disable_gamedvr", TweakCategory.Gaming, "关闭 Game DVR 后台录屏",
            "关闭 Xbox Game Bar 后台持续录制缓冲，降低显存占用与帧抖动",
            RequiresAdmin: false, NeedsReboot: false, RecommendedForGaming: true),
        new("hags", TweakCategory.Gaming, "硬件加速 GPU 计划 (HAGS)",
            "由 GPU 自主调度显存队列（支持部分帧生成；如遇 AMD 395 机型游戏异常可关闭）",
            RequiresAdmin: true, NeedsReboot: true, RecommendedForGaming: false),
        new("disable_mouse_accel", TweakCategory.Gaming, "关闭鼠标加速（精准指针）",
            "关闭系统「提高指针精确度」，游戏内实现 1:1 原始鼠标位移",
            RequiresAdmin: false, NeedsReboot: false, RecommendedForGaming: true),
        new("mmcss_gaming", TweakCategory.Gaming, "高优先级游戏调度 (MMCSS)",
            "提高游戏线程 CPU/GPU 调度优先级并解除多媒体网络节流",
            RequiresAdmin: true, NeedsReboot: false, RecommendedForGaming: true),

        // ── 睡眠与休眠（统一分类：上方四档策略强接管系统设置，下方按所选档位展示对应优化开关） ──
        new("sleep_power_opt", TweakCategory.Sleep, "睡眠深度省电优化",
            "一键禁用唤醒定时器、待机期间断网、屏蔽后台程序拦截睡眠并关闭混合睡眠，解决睡眠偷跑发热与一夜掉电",
            RequiresAdmin: true, NeedsReboot: false, RecommendedForGaming: true, Scope: SleepScope.Sleep),
        new("disable_usb_suspend", TweakCategory.Sleep, "禁用 USB 暂停防断手柄",
            "关闭 USB 选择性暂停节能，解决睡眠唤醒后手柄、接收器或扩展坞失灵断连",
            RequiresAdmin: true, NeedsReboot: false, RecommendedForGaming: true, Scope: SleepScope.Sleep),
        new("disable_wake_password", TweakCategory.Sleep, "唤醒免密码直达桌面",
            "从睡眠或休眠唤醒后直接回到游戏与桌面，无需重复输入锁屏密码",
            RequiresAdmin: true, NeedsReboot: false, RecommendedForGaming: false, Scope: SleepScope.Both),
        new("compact_hiberfile", TweakCategory.Sleep, "精简休眠文件体积 (40%)",
            "保留完整 S4 深度休眠能力的同时将 hiberfil.sys 压至物理内存 40%，大幅节省 C 盘空间",
            RequiresAdmin: true, NeedsReboot: false, RecommendedForGaming: false, Scope: SleepScope.Hibernate),
        new("disable_fast_startup", TweakCategory.Sleep, "关闭快速启动（彻底关机）",
            "关闭混合关机（Hiberboot）使每次关机彻底清空内核与驱动状态，减少休眠与外设偶发异常",
            RequiresAdmin: true, NeedsReboot: false, RecommendedForGaming: false, Scope: SleepScope.Hibernate),

        // ── 内存与存储 ──
        new("virtual_memory", TweakCategory.Memory, "优化虚拟内存 (1GB–32GB)",
            "固定系统盘页面文件范围 1GB–32GB，减少大内存游戏爆显存闪退",
            RequiresAdmin: true, NeedsReboot: true, RecommendedForGaming: true),
        new("disable_sysmain", TweakCategory.Memory, "禁用 SysMain 后台预读",
            "SSD 设备关闭 Superfetch 后台预读，减少无谓磁盘读写与内存占用",
            RequiresAdmin: true, NeedsReboot: false, RecommendedForGaming: true),
        new("disable_wsearch", TweakCategory.Memory, "禁用 Windows 搜索索引",
            "停止后台全盘文件索引服务，减少待机与游戏时的磁盘/CPU 抖动",
            RequiresAdmin: true, NeedsReboot: false, RecommendedForGaming: false),

        // ── 响应与视觉 ──
        new("disable_animations", TweakCategory.Visual, "关闭窗口动画加速响应",
            "去除窗口缩放动画并将菜单弹出延迟缩短至 20ms，系统操作更跟手",
            RequiresAdmin: false, NeedsReboot: false, RecommendedForGaming: false),
        new("disable_transparency", TweakCategory.Visual, "关闭系统透明特效",
            "关闭 Windows 任务栏与系统窗口亚克力合成，降低核显与 DWM 负担",
            RequiresAdmin: false, NeedsReboot: false, RecommendedForGaming: false),
        new("disable_bg_apps", TweakCategory.Visual, "禁用后台应用静默运行",
            "阻止商店应用在后台驻留自启，减少待机耗电与后台内存占用",
            RequiresAdmin: false, NeedsReboot: false, RecommendedForGaming: true),
        new("trim_taskbar_search", TweakCategory.Visual, "精简任务栏搜索与资讯",
            "关闭任务栏 Bing 联网搜索与动态搜索亮点，降低 SearchHost 内存占用",
            RequiresAdmin: false, NeedsReboot: false, RecommendedForGaming: true),

        // ── 隐私与网络 ──
        new("disable_telemetry", TweakCategory.Privacy, "精简系统遥测与诊断服务",
            "将系统诊断策略降至最低并禁用 DiagTrack 遥测服务",
            RequiresAdmin: true, NeedsReboot: false, RecommendedForGaming: true),
        new("disable_ads", TweakCategory.Privacy, "关闭系统广告与推广建议",
            "关闭开始菜单推荐、锁屏提示及系统静默安装推广应用",
            RequiresAdmin: false, NeedsReboot: false, RecommendedForGaming: true),
        new("disable_nagle", TweakCategory.Privacy, "游戏网络低延迟（禁用 Nagle）",
            "为当前活动网卡开启 TCPNoDelay / TcpAckFrequency，降低联机与串流延迟",
            RequiresAdmin: true, NeedsReboot: false, RecommendedForGaming: true),
        new("disable_windows_update", TweakCategory.Privacy, "永久禁用 Windows 更新",
            "通过组策略、暂停更新至 2099 年并禁用更新服务与计划任务，彻底阻止系统自动更新与重启（关闭可随时恢复）",
            RequiresAdmin: true, NeedsReboot: false, RecommendedForGaming: false),
    ];

    private static readonly Dictionary<string, TweakDef> TweakMap =
        AllTweaks.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);

    internal static string ActionDisplayName(SystemOptimizerAction action) => action switch
    {
        SystemOptimizerAction.CleanMemory => "清理内存",
        SystemOptimizerAction.CleanTempFiles => "清理临时文件",
        SystemOptimizerAction.FlushDns => "刷新 DNS 缓存",
        SystemOptimizerAction.DeepClean => "深度一键清理",
        _ => "清理内存"
    };

    internal static string ActionShortLabel(SystemOptimizerAction action) => action switch
    {
        SystemOptimizerAction.CleanMemory => "一键清理",
        SystemOptimizerAction.CleanTempFiles => "清临时文件",
        SystemOptimizerAction.FlushDns => "刷新DNS",
        SystemOptimizerAction.DeepClean => "深度清理",
        _ => "一键清理"
    };

    internal static string CategoryLabel(TweakCategory category) => category switch
    {
        TweakCategory.Gaming => "游戏",
        TweakCategory.Sleep => "睡眠",
        TweakCategory.Memory => "内存",
        TweakCategory.Visual => "视觉",
        TweakCategory.Privacy => "隐私",
        _ => "游戏"
    };

    internal static string SleepModeLabel(HandheldSleepMode mode) => mode switch
    {
        HandheldSleepMode.Off => "关闭",
        HandheldSleepMode.Sleep => "睡眠",
        HandheldSleepMode.Hibernate => "休眠",
        HandheldSleepMode.SleepThenHibernate => "睡眠后休眠",
        _ => "关闭"
    };

    internal static string FormatHibernateDelay(int minutes)
    {
        var m = ClampHibernateDelay(minutes);
        if (m < 60) return $"{m} 分钟";
        var h = m / 60;
        var rem = m % 60;
        return rem == 0 ? $"{h} 小时" : $"{h} 小时 {rem} 分钟";
    }

    internal static int ClampIdleSleepMinutes(int minutes)
    {
        if (minutes <= 0) return 0;
        return Math.Clamp(((minutes + 2) / 5) * 5, 5, 60);
    }

    internal static string FormatIdleSleep(int minutes)
    {
        var m = ClampIdleSleepMinutes(minutes);
        if (m == 0) return "从不";
        return m == 60 ? "1 小时" : $"{m} 分钟";
    }

    internal static int ClampHibernateDelay(int minutes) => Math.Clamp(((minutes + 2) / 5) * 5, 5, 180);

    internal static string SleepModeSummary(HandheldSleepMode mode, int idleMinutes, int delayMinutes)
    {
        var idle = ClampIdleSleepMinutes(idleMinutes);
        var delay = ClampHibernateDelay(delayMinutes);
        return mode switch
        {
            HandheldSleepMode.Off => "未接管系统电源策略，保持 Windows 当前设置",
            HandheldSleepMode.Sleep => idle == 0
                ? "强制覆盖电源键/合盖为睡眠，关闭自动熄屏与自动转休眠"
                : $"强制覆盖电源键/合盖为睡眠，无操作 {FormatIdleSleep(idle)} 后自动熄屏睡眠（不转休眠）",
            HandheldSleepMode.Hibernate => idle == 0
                ? "强制覆盖电源键/合盖直接 S4 休眠，关闭无操作自动熄屏休眠"
                : $"强制覆盖电源键/合盖直接 S4 休眠，无操作 {FormatIdleSleep(idle)} 熄屏后自动进入 S4 休眠",
            HandheldSleepMode.SleepThenHibernate => idle == 0
                ? $"强制覆盖电源键/合盖先睡眠（不自动熄屏），睡眠 {FormatHibernateDelay(delay)} 后转 S4 休眠"
                : $"强制覆盖电源键/合盖先睡眠；无操作 {FormatIdleSleep(idle)} 自动熄屏睡眠，{FormatHibernateDelay(delay)} 后转 S4 休眠",
            _ => "未接管系统电源策略"
        };
    }

    // ==================== 实时内存快照 ====================

    internal static MemorySnapshot ReadMemory()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0)
            return default;
        var used = status.ullTotalPhys >= status.ullAvailPhys ? status.ullTotalPhys - status.ullAvailPhys : 0UL;
        return new MemorySnapshot((int)status.dwMemoryLoad, status.ullTotalPhys, status.ullAvailPhys, used);
    }

    // ==================== 主页 A 键快捷动作 ====================

    internal static Task<ActionResult> ExecuteHomeActionAsync(SystemOptimizerAction action) => action switch
    {
        SystemOptimizerAction.CleanMemory => CleanMemoryAsync(),
        SystemOptimizerAction.CleanTempFiles => CleanTempFilesAsync(),
        SystemOptimizerAction.FlushDns => FlushDnsAsync(),
        SystemOptimizerAction.DeepClean => RunDeepCleanAsync(),
        _ => CleanMemoryAsync()
    };

    /// <summary>
    /// 清理并释放系统内存：
    /// 1. 整理当前进程托管堆与所有可访问进程的工作集（EmptyWorkingSet，普通权限即生效）；
    /// 2. 尝试通过 NtSetSystemInformation 清理备用列表/修改页列表与系统文件缓存（提权环境下进一步释放内核缓存，绝不弹窗打断）。
    /// </summary>
    internal static Task<ActionResult> CleanMemoryAsync() => Task.Run(() =>
    {
        var before = ReadMemory();
        var trimmedCount = 0;

        try
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
        catch { }

        var selfPid = Environment.ProcessId;
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.Id <= 4) continue;
                var handle = OpenProcess(PROCESS_SET_QUOTA | PROCESS_QUERY_LIMITED_INFORMATION, false, proc.Id);
                if (handle == IntPtr.Zero) continue;
                try
                {
                    if (EmptyWorkingSet(handle) || SetProcessWorkingSetSizeEx(handle, new IntPtr(-1), new IntPtr(-1), 0))
                        trimmedCount++;
                }
                finally
                {
                    CloseHandle(handle);
                }
            }
            catch { }
            finally
            {
                try { proc.Dispose(); } catch { }
            }
        }

        // 同时清理自身工作集
        try
        {
            using var current = Process.GetCurrentProcess();
            EmptyWorkingSet(current.Handle);
        }
        catch { }

        // 尽力请求内核整理备用列表与文件缓存（无特权时静默跳过）
        TryPurgeSystemMemoryLists();

        Thread.Sleep(180);
        var after = ReadMemory();
        var freedBytes = after.AvailableBytes > before.AvailableBytes
            ? after.AvailableBytes - before.AvailableBytes
            : 0UL;
        var freedMb = freedBytes / (1024.0 * 1024.0);

        DebugLog.Write($"[系统优化] 内存清理完成：整理进程={trimmedCount} 前={before.LoadPercent}%({before.AvailableGb:F2}GB可用) 后={after.LoadPercent}%({after.AvailableGb:F2}GB可用) 释放={freedMb:F0}MB (self={selfPid})");

        if (freedMb >= 1024)
        {
            var gb = freedMb / 1024.0;
            return new ActionResult(true, $"已释放 {gb:F2} GB 内存（当前占用 {after.LoadPercent}%，可用 {after.AvailableGb:F1} GB）", $"已释放 {gb:F1} GB");
        }
        if (freedMb >= 8)
        {
            var mb = (int)Math.Round(freedMb);
            return new ActionResult(true, $"已释放 {mb} MB 内存（当前占用 {after.LoadPercent}%，可用 {after.AvailableGb:F1} GB）", $"已释放 {mb} MB");
        }
        return new ActionResult(true, $"已整理 {trimmedCount} 个进程内存（当前占用 {after.LoadPercent}%，可用 {after.AvailableGb:F1} GB）", $"已整理 {after.LoadPercent}%");
    });

    internal static Task<ActionResult> CleanTempFilesAsync() => Task.Run(() =>
    {
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var userTemp = Path.GetTempPath();
        if (!string.IsNullOrWhiteSpace(userTemp) && Directory.Exists(userTemp)) dirs.Add(userTemp);
        var localTemp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp");
        if (Directory.Exists(localTemp)) dirs.Add(localTemp);
        var winTemp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");
        if (Directory.Exists(winTemp)) dirs.Add(winTemp);

        long freedBytes = 0;
        var deletedFiles = 0;
        var cutoff = DateTime.UtcNow.AddMinutes(-10); // 跳过 10 分钟内刚创建的活跃临时文件，避免影响正在运行的安装器

        foreach (var root in dirs)
        {
            CleanDirectorySafe(root, cutoff, ref freedBytes, ref deletedFiles, removeSelf: false);
        }

        var mb = freedBytes / (1024.0 * 1024.0);
        DebugLog.Write($"[系统优化] 临时文件清理：删除={deletedFiles} 释放={mb:F1}MB");
        if (deletedFiles == 0)
            return new ActionResult(true, "临时目录已很干净，无可安全清理的旧文件", "临时区干净");
        if (mb >= 1024)
            return new ActionResult(true, $"已清理 {deletedFiles} 个临时文件，释放 {mb / 1024.0:F2} GB", $"清理 {mb / 1024.0:F1} GB");
        return new ActionResult(true, $"已清理 {deletedFiles} 个临时文件，释放 {Math.Max(1, (int)Math.Round(mb))} MB", $"清理 {Math.Max(1, (int)Math.Round(mb))} MB");
    });

    private static void CleanDirectorySafe(string dir, DateTime cutoff, ref long freedBytes, ref int deletedFiles, bool removeSelf)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                try
                {
                    var info = new FileInfo(file);
                    if (info.LastWriteTimeUtc > cutoff) continue;
                    var size = info.Length;
                    info.IsReadOnly = false;
                    info.Delete();
                    freedBytes += size;
                    deletedFiles++;
                }
                catch { }
            }
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                CleanDirectorySafe(sub, cutoff, ref freedBytes, ref deletedFiles, removeSelf: true);
            }
            if (removeSelf && !Directory.EnumerateFileSystemEntries(dir).Any())
            {
                try { Directory.Delete(dir, false); } catch { }
            }
        }
        catch { }
    }

    internal static Task<ActionResult> FlushDnsAsync() => Task.Run(() =>
    {
        try
        {
            var code = RunProcessQuiet("ipconfig.exe", "/flushdns", 5000);
            if (code == 0)
                return new ActionResult(true, "已刷新 Windows DNS 解析缓存", "DNS 已刷新");
            return new ActionResult(false, $"刷新 DNS 失败（退出码 {code}）", "DNS 失败");
        }
        catch (Exception ex)
        {
            DebugLog.Write("[系统优化] 刷新 DNS 失败：" + ex.Message);
            return new ActionResult(false, "刷新 DNS 失败：" + ex.Message, "DNS 失败");
        }
    });

    internal static async Task<ActionResult> RunDeepCleanAsync()
    {
        var mem = await CleanMemoryAsync();
        var tmp = await CleanTempFilesAsync();
        var dns = await FlushDnsAsync();
        var after = ReadMemory();
        var summary = $"深度清理完成 · 内存占用 {after.LoadPercent}%（可用 {after.AvailableGb:F1} GB），{(dns.Ok ? "DNS 已刷新" : "DNS 未刷新")}";
        return new ActionResult(mem.Ok || tmp.Ok || dns.Ok, summary, $"内存 {after.LoadPercent}%");
    }

    // ==================== 读取所有优化开关真实状态 ====================

    internal static Dictionary<string, bool> ReadAllStates()
    {
        var map = new Dictionary<string, bool>(AllTweaks.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var tweak in AllTweaks)
            map[tweak.Id] = ReadState(tweak.Id);
        return map;
    }

    internal static bool ReadState(string id)
    {
        try
        {
            return id switch
            {
                "game_mode" => ReadHkcuDword(@"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1) == 1,
                "disable_gamedvr" =>
                    ReadHkcuDword(@"System\GameConfigStore", "GameDVR_Enabled", 1) == 0 &&
                    ReadHkcuDword(@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 1) == 0,
                "hags" => ReadHklmDword(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 1) == 2,
                "disable_mouse_accel" =>
                    string.Equals(ReadHkcuString(@"Control Panel\Mouse", "MouseSpeed", "1"), "0", StringComparison.Ordinal),
                "mmcss_gaming" =>
                    ReadHklmDword(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "Priority", 2) >= 6 &&
                    ReadHklmDword(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "NetworkThrottlingIndex", 10) == unchecked((int)0xFFFFFFFF),
                "sleep_power_opt" => IsSleepPowerOptimized(),
                "disable_usb_suspend" => TryReadPowerIndices(SubUsbGuid, UsbSelectiveSuspendGuid, out var usbAc, out var usbDc) && usbAc == 0 && usbDc == 0,
                "disable_wake_password" => TryReadPowerIndices(SubNoneGuid, ConsoleLockGuid, out var wpAc, out var wpDc) && wpAc == 0 && wpDc == 0,
                "compact_hiberfile" => IsHiberFileCompact(),
                "disable_fast_startup" => ReadHklmDword(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", 1) == 0,
                "virtual_memory" => IsCustomVirtualMemoryConfigured(),
                "disable_sysmain" => ReadHklmDword(@"SYSTEM\CurrentControlSet\Services\SysMain", "Start", 2) == 4,
                "disable_wsearch" => ReadHklmDword(@"SYSTEM\CurrentControlSet\Services\WSearch", "Start", 2) == 4,
                "disable_animations" =>
                    string.Equals(ReadHkcuString(@"Control Panel\Desktop\WindowMetrics", "MinAnimate", "1"), "0", StringComparison.Ordinal),
                "disable_transparency" =>
                    ReadHkcuDword(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1) == 0,
                "disable_bg_apps" =>
                    ReadHkcuDword(@"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", 0) == 1,
                "trim_taskbar_search" =>
                    ReadHkcuDword(@"Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", 1) == 0 &&
                    ReadHkcuDword(@"Software\Microsoft\Windows\CurrentVersion\SearchSettings", "IsDynamicSearchBoxEnabled", 1) == 0,
                "disable_telemetry" =>
                    ReadHklmDword(@"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 1) == 0 &&
                    ReadHklmDword(@"SYSTEM\CurrentControlSet\Services\DiagTrack", "Start", 2) == 4,
                "disable_ads" =>
                    ReadHkcuDword(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SystemPaneSuggestionsEnabled", 1) == 0 &&
                    ReadHkcuDword(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338388Enabled", 1) == 0,
                "disable_nagle" => IsNagleDisabled(),
                "disable_windows_update" => IsWindowsUpdateDisabled(),
                _ => false
            };
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[系统优化] 读取 {id} 失败：{ex.Message}");
            return false;
        }
    }

    // ==================== 执行/还原优化开关 ====================

    internal static async Task<TweakResult> SetTweakAsync(string id, bool enable)
    {
        if (!TweakMap.TryGetValue(id, out var def))
            return new TweakResult(false, false, "未知优化项");

        if (!def.RequiresAdmin || IsCurrentProcessAdmin())
        {
            try
            {
                await Task.Run(() => ApplyTweakCore(id, enable));
                var actual = ReadState(id);
                var suffix = def.NeedsReboot ? "（重启后完全生效）" : "";
                return actual == enable
                    ? new TweakResult(true, actual, $"{def.Title}已{(enable ? "开启" : "关闭")}{suffix}")
                    : new TweakResult(false, actual, $"{def.Title}写入后状态未生效，请重试");
            }
            catch (Exception ex)
            {
                DebugLog.Write($"[系统优化] 执行 {id}={enable} 失败：{ex.Message}");
                return new TweakResult(false, ReadState(id), $"{def.Title}设置失败：{ex.Message}");
            }
        }

        var op = $"{id}:{(enable ? "1" : "0")}";
        var code = await RunElevatedBatchAsync(op);
        var verified = ReadState(id);
        if (code == 1223)
            return new TweakResult(false, verified, "已取消管理员授权，优化项未更改");
        if (code == 0 && verified == enable)
        {
            var suffix = def.NeedsReboot ? "（重启后完全生效）" : "";
            return new TweakResult(true, verified, $"{def.Title}已{(enable ? "开启" : "关闭")}{suffix}");
        }
        return new TweakResult(false, verified, $"{def.Title}设置未完成（错误码 {code}）");
    }

    /// <summary>一键开启所有推荐游戏优化（HKCU 直接生效，HKLM/服务合并为单次 UAC 提权执行）</summary>
    internal static async Task<ActionResult> ApplyRecommendedAsync()
    {
        var states = ReadAllStates();
        var userIds = new List<string>();
        var adminOps = new List<string>();
        foreach (var tweak in AllTweaks)
        {
            if (!tweak.RecommendedForGaming) continue;
            if (states.TryGetValue(tweak.Id, out var on) && on) continue;
            if (!tweak.RequiresAdmin || IsCurrentProcessAdmin()) userIds.Add(tweak.Id);
            else adminOps.Add($"{tweak.Id}:1");
        }

        if (userIds.Count == 0 && adminOps.Count == 0)
            return new ActionResult(true, "全部推荐游戏优化已处于开启状态");

        var applied = 0;
        await Task.Run(() =>
        {
            foreach (var id in userIds)
            {
                try
                {
                    ApplyTweakCore(id, true);
                    if (ReadState(id)) applied++;
                }
                catch (Exception ex) { DebugLog.Write($"[系统优化] 推荐项 {id} 失败：{ex.Message}"); }
            }
        });

        if (adminOps.Count > 0)
        {
            var code = await RunElevatedBatchAsync(string.Join(",", adminOps));
            if (code == 1223)
            {
                return applied > 0
                    ? new ActionResult(true, $"已应用 {applied} 项用户级优化；管理员项已取消授权")
                    : new ActionResult(false, "已取消管理员授权，系统级优化未更改");
            }
            foreach (var op in adminOps)
            {
                var id = op.Split(':')[0];
                if (ReadState(id)) applied++;
            }
        }

        return new ActionResult(applied > 0, applied > 0
            ? $"已开启 {applied} 项推荐游戏优化（部分系统项需重启生效）"
            : "推荐优化未成功写入，请确认权限后重试");
    }

    // ==================== 掌机睡眠/休眠强接管策略 ====================

    private const string PolicyOpSleep = "policy_sleep";
    private const string PolicyOpHibernate = "policy_hibernate";
    private const string PolicyOpSleepThenHibernate = "policy_sleep_hibernate";

    internal static async Task<ActionResult> ApplyHandheldSleepPolicyAsync(HandheldSleepMode mode, int idleMinutes, int delayMinutes)
    {
        var idle = ClampIdleSleepMinutes(idleMinutes);
        var delay = ClampHibernateDelay(delayMinutes);
        if (mode == HandheldSleepMode.Off)
        {
            SettingsService.Current.HandheldSleepMode = HandheldSleepMode.Off;
            SettingsService.Current.IdleSleepMinutes = idle;
            SettingsService.Current.SleepToHibernateMinutes = delay;
            SettingsService.Save(SettingsService.Current);
            DebugLog.Write("[系统优化] 掌机睡眠/休眠强接管已关闭");
            return new ActionResult(true, "已关闭掌机睡眠/休眠接管，不再强制覆盖系统设置");
        }

        var needsHiberEnable = mode is HandheldSleepMode.Hibernate or HandheldSleepMode.SleepThenHibernate
            && !IsHibernationEnabled();

        if (!needsHiberEnable || IsCurrentProcessAdmin())
        {
            var directOk = await Task.Run(() =>
            {
                try
                {
                    if (needsHiberEnable) EnableFullHibernation();
                    return TryApplyPolicyPowerSchemes(mode, idle, delay);
                }
                catch (Exception ex)
                {
                    DebugLog.Write($"[系统优化] 直接写入睡眠/休眠策略失败：{ex.Message}");
                    return false;
                }
            });

            if (directOk && VerifyHandheldSleepPolicy(mode, idle, delay))
            {
                SaveHandheldSleepPolicy(mode, idle, delay);
                return new ActionResult(true, SleepModeSummary(mode, idle, delay));
            }
        }

        var token = mode switch
        {
            HandheldSleepMode.Sleep => $"{PolicyOpSleep}:{idle}",
            HandheldSleepMode.Hibernate => $"{PolicyOpHibernate}:{idle}",
            HandheldSleepMode.SleepThenHibernate => $"{PolicyOpSleepThenHibernate}:{idle}-{delay}",
            _ => ""
        };
        if (string.IsNullOrEmpty(token))
            return new ActionResult(false, "未知睡眠/休眠策略档位");

        var code = await RunElevatedBatchAsync(token);
        if (code == 1223)
            return new ActionResult(false, "已取消管理员授权，系统睡眠/休眠设置未更改");
        if (code == 0 && VerifyHandheldSleepPolicy(mode, idle, delay))
        {
            SaveHandheldSleepPolicy(mode, idle, delay);
            return new ActionResult(true, SleepModeSummary(mode, idle, delay));
        }
        return new ActionResult(false, $"强制覆盖系统睡眠/休眠设置未完成（错误码 {code}）");
    }

    private static void SaveHandheldSleepPolicy(HandheldSleepMode mode, int idleMinutes, int delayMinutes)
    {
        SettingsService.Current.HandheldSleepMode = mode;
        SettingsService.Current.IdleSleepMinutes = idleMinutes;
        SettingsService.Current.SleepToHibernateMinutes = delayMinutes;
        SettingsService.Save(SettingsService.Current);
        DebugLog.Write($"[系统优化] 掌机睡眠/休眠策略已强制接管：mode={mode} idle={idleMinutes}m delay={delayMinutes}m");
    }

    internal static void EnforceHandheldSleepPolicyOnResume() =>
        EnforceHandheldSleepPolicyIfActive("睡眠/休眠恢复");

    internal static void EnforceHandheldSleepPolicyOnPowerChange() =>
        EnforceHandheldSleepPolicyIfActive("电源方案切换");

    /// <summary>后台静默强覆盖：仅在已开启接管且无 UAC 弹窗前提下校准电源方案设置，防止系统或厂商工具改回。</summary>
    internal static void EnforceHandheldSleepPolicyIfActive(string reason)
    {
        var mode = SettingsService.Current.HandheldSleepMode;
        if (mode == HandheldSleepMode.Off) return;
        var idle = ClampIdleSleepMinutes(SettingsService.Current.IdleSleepMinutes);
        var delay = ClampHibernateDelay(SettingsService.Current.SleepToHibernateMinutes);
        _ = Task.Run(() =>
        {
            try
            {
                if (VerifyHandheldSleepPolicy(mode, idle, delay)) return;
                if (mode is HandheldSleepMode.Hibernate or HandheldSleepMode.SleepThenHibernate
                    && !IsHibernationEnabled() && IsCurrentProcessAdmin())
                {
                    EnableFullHibernation();
                }
                var ok = TryApplyPolicyPowerSchemes(mode, idle, delay);
                DebugLog.Write($"[系统优化] 后台校准掌机睡眠/休眠策略({reason})：mode={mode} idle={idle}m delay={delay}m ok={ok}");
            }
            catch (Exception ex)
            {
                DebugLog.Write($"[系统优化] 后台校准掌机睡眠/休眠策略失败({reason})：{ex.Message}");
            }
        });
    }

    private static (uint BtnAction, uint IdleSec, uint HibernateIdleSec) ResolvePolicyValues(
        HandheldSleepMode mode, int idleMinutes, int delayMinutes)
    {
        var modernStandby = IsModernStandby();
        var btnAction = mode == HandheldSleepMode.Hibernate ? 2u : 1u;
        var idleSec = idleMinutes > 0 ? (uint)(idleMinutes * 60) : 0u;
        uint hiberIdleSec = mode switch
        {
            HandheldSleepMode.Sleep => 0u,
            HandheldSleepMode.Hibernate => idleMinutes <= 0
                ? 0u
                : modernStandby ? 60u : idleSec, // S0 现代待机下熄屏即入睡眠，1 分钟无操作后自动转 S4 休眠；S3 下到达 idleSec 直接休眠
            HandheldSleepMode.SleepThenHibernate => modernStandby
                ? (uint)(delayMinutes * 60)
                : idleMinutes > 0
                    ? (uint)((idleMinutes + delayMinutes) * 60)
                    : (uint)(delayMinutes * 60),
            _ => 0u
        };
        return (btnAction, idleSec, hiberIdleSec);
    }

    private static bool VerifyHandheldSleepPolicy(HandheldSleepMode mode, int idleMinutes, int delayMinutes)
    {
        var (expectedBtn, expectedIdle, expectedHiberIdle) = ResolvePolicyValues(mode, idleMinutes, delayMinutes);
        if (mode is HandheldSleepMode.Hibernate or HandheldSleepMode.SleepThenHibernate && !IsHibernationEnabled())
            return false;
        if (!TryReadPowerIndices(SubButtonsGuid, PowerButtonActionGuid, out var pbAc, out var pbDc)
            || pbAc != expectedBtn || pbDc != expectedBtn)
            return false;
        if (TryReadPowerIndices(SubButtonsGuid, SleepButtonActionGuid, out var sbAc, out var sbDc)
            && (sbAc != expectedBtn || sbDc != expectedBtn))
            return false;
        if (TryReadPowerIndices(SubButtonsGuid, LidActionGuid, out var lidAc, out var lidDc)
            && (lidAc != expectedBtn || lidDc != expectedBtn))
            return false;
        if (TryReadPowerIndices(SubVideoGuid, VideoIdleGuid, out var vidAc, out var vidDc)
            && (vidAc != expectedIdle || vidDc != expectedIdle))
            return false;
        if (TryReadPowerIndices(SubSleepGuid, StandbyIdleGuid, out var stAc, out var stDc)
            && (stAc != expectedIdle || stDc != expectedIdle))
            return false;
        if (TryReadPowerIndices(SubSleepGuid, HibernateIdleGuid, out var hiAc, out var hiDc)
            && (hiAc != expectedHiberIdle || hiDc != expectedHiberIdle))
            return false;
        return true;
    }

    private static bool TryApplyPolicyPowerSchemes(HandheldSleepMode mode, int idleMinutes, int delayMinutes)
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var activePtr) != 0 || activePtr == IntPtr.Zero)
            return false;
        Guid activeScheme;
        try { activeScheme = Marshal.PtrToStructure<Guid>(activePtr); }
        finally { LocalFree(activePtr); }

        var (btnValue, idleSec, hiberIdleSec) = ResolvePolicyValues(mode, idleMinutes, delayMinutes);

        var schemes = EnumeratePowerSchemes();
        schemes.Add(activeScheme);

        var activeOk = false;
        foreach (var scheme in schemes)
        {
            var s = scheme;
            var ok = WriteSchemeValue(ref s, SubButtonsGuid, PowerButtonActionGuid, btnValue, required: true);
            ok &= WriteSchemeValue(ref s, SubButtonsGuid, SleepButtonActionGuid, btnValue, required: false);
            ok &= WriteSchemeValue(ref s, SubButtonsGuid, LidActionGuid, btnValue, required: false);
            ok &= WriteSchemeValue(ref s, SubVideoGuid, VideoIdleGuid, idleSec, required: false);
            ok &= WriteSchemeValue(ref s, SubSleepGuid, StandbyIdleGuid, idleSec, required: false);
            ok &= WriteSchemeValue(ref s, SubSleepGuid, HibernateIdleGuid, hiberIdleSec, required: false);
            if (scheme == activeScheme) activeOk = ok;
        }

        if (activeOk)
            PowerSetActiveScheme(IntPtr.Zero, ref activeScheme);
        return activeOk;
    }

    private static bool WriteSchemeValue(ref Guid scheme, Guid subGroup, Guid setting, uint value, bool required)
    {
        var rAc = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, value);
        var rDc = PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, value);
        var acOk = rAc == 0 || (!required && rAc == 2);
        var dcOk = rDc == 0 || (!required && rDc == 2);
        return acOk && dcOk;
    }

    private static HashSet<Guid> EnumeratePowerSchemes()
    {
        var result = new HashSet<Guid>();
        const uint accessScheme = 16;
        var buffer = Marshal.AllocHGlobal(Marshal.SizeOf<Guid>());
        try
        {
            for (uint i = 0; i < 64; i++)
            {
                var size = (uint)Marshal.SizeOf<Guid>();
                var err = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, accessScheme, i, buffer, ref size);
                if (err != 0) break;
                result.Add(Marshal.PtrToStructure<Guid>(buffer));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return result;
    }

    // ==================== 提权助手入口（App.xaml.cs 调用）====================

    private static async Task<int> RunElevatedBatchAsync(string spec)
    {
        await AdminGate.WaitAsync();
        try
        {
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("无法确定程序路径");
            var start = new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = $"{HelperArgument} {spec} {Environment.ProcessId} {Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks}",
                WorkingDirectory = AppContext.BaseDirectory
            };
            using var helper = await Task.Run(() => Process.Start(start));
            if (helper is null) return 1;
            await helper.WaitForExitAsync();
            return helper.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return 1223;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[系统优化] 提权助手启动失败：{ex.Message}");
            return 1;
        }
        finally
        {
            AdminGate.Release();
        }
    }

    /// <summary>安全提权助手：仅接受白名单内预定义优化项 ID + 0/1 或睡眠策略指令，并校验父进程身份。</summary>
    public static int RunHelper(string spec, int parentId, long parentStartTicks)
    {
        if (string.IsNullOrWhiteSpace(spec)) return 2;
        if (!IsCurrentProcessAdmin()) return 5;
        try
        {
            using var parent = Process.GetProcessById(parentId);
            if (parent.HasExited
                || parent.StartTime.ToUniversalTime().Ticks != parentStartTicks
                || !string.Equals(parent.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                return 3;

            var ops = new List<(string Id, int Arg1, int Arg2)>();
            foreach (var token in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = token.Split(':');
                if (parts.Length != 2) return 2;
                var key = parts[0];
                if (TweakMap.ContainsKey(key) && parts[1] is ("0" or "1"))
                {
                    ops.Add((key, parts[1] == "1" ? 1 : 0, 0));
                }
                else if (key is PolicyOpSleep or PolicyOpHibernate
                    && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var idleMins)
                    && idleMins is >= 0 and <= 60)
                {
                    ops.Add((key, idleMins, 0));
                }
                else if (key == PolicyOpSleepThenHibernate)
                {
                    var range = parts[1].Split('-');
                    if (range.Length != 2
                        || !int.TryParse(range[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sIdle)
                        || !int.TryParse(range[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sDelay)
                        || sIdle is < 0 or > 60
                        || sDelay is < 5 or > 180)
                        return 2;
                    ops.Add((key, sIdle, sDelay));
                }
                else
                {
                    return 2;
                }
            }
            if (ops.Count == 0) return 2;

            using var mutex = new Mutex(false, @"Global\GameLocker.SystemOptimizer.Admin.v1");
            var acquired = false;
            try
            {
                try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(30)); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) return 1460;

                var failures = 0;
                foreach (var (id, arg1, arg2) in ops)
                {
                    try
                    {
                        if (id == PolicyOpSleep)
                        {
                            if (!TryApplyPolicyPowerSchemes(HandheldSleepMode.Sleep, arg1, 0)) failures++;
                        }
                        else if (id == PolicyOpHibernate)
                        {
                            if (!IsHibernationEnabled()) EnableFullHibernation();
                            if (!TryApplyPolicyPowerSchemes(HandheldSleepMode.Hibernate, arg1, 0)) failures++;
                        }
                        else if (id == PolicyOpSleepThenHibernate)
                        {
                            if (!IsHibernationEnabled()) EnableFullHibernation();
                            if (!TryApplyPolicyPowerSchemes(HandheldSleepMode.SleepThenHibernate, arg1, arg2)) failures++;
                        }
                        else
                        {
                            ApplyTweakCore(id, arg1 == 1);
                        }
                    }
                    catch { failures++; }
                }
                return failures == 0 ? 0 : 1;
            }
            finally
            {
                if (acquired) mutex.ReleaseMutex();
            }
        }
        catch
        {
            return 1;
        }
    }

    // ==================== 各项优化的具体实现（全部可逆）====================

    private static void ApplyTweakCore(string id, bool enable)
    {
        switch (id)
        {
            case "game_mode":
                WriteHkcuDword(@"Software\Microsoft\GameBar", "AutoGameModeEnabled", enable ? 1 : 0);
                WriteHkcuDword(@"Software\Microsoft\GameBar", "AllowAutoGameMode", enable ? 1 : 0);
                break;

            case "disable_gamedvr":
                WriteHkcuDword(@"System\GameConfigStore", "GameDVR_Enabled", enable ? 0 : 1);
                WriteHkcuDword(@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", enable ? 0 : 1);
                break;

            case "hags":
                WriteHklmDword(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", enable ? 2 : 1);
                break;

            case "disable_mouse_accel":
                WriteHkcuString(@"Control Panel\Mouse", "MouseSpeed", enable ? "0" : "1");
                WriteHkcuString(@"Control Panel\Mouse", "MouseThreshold1", enable ? "0" : "6");
                WriteHkcuString(@"Control Panel\Mouse", "MouseThreshold2", enable ? "0" : "10");
                var mouseParams = enable ? new[] { 0, 0, 0 } : new[] { 6, 10, 1 };
                SystemParametersInfoW(SPI_SETMOUSE, 0, mouseParams, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
                break;

            case "mmcss_gaming":
                WriteHklmDword(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile",
                    "NetworkThrottlingIndex", enable ? unchecked((int)0xFFFFFFFF) : 10);
                WriteHklmDword(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile",
                    "SystemResponsiveness", enable ? 10 : 20);
                WriteHklmDword(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games",
                    "GPU Priority", 8);
                WriteHklmDword(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games",
                    "Priority", enable ? 6 : 2);
                WriteHklmString(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games",
                    "Scheduling Category", enable ? "High" : "Medium");
                break;

            case "sleep_power_opt":
                ApplySleepPowerOptimization(enable);
                break;

            case "disable_usb_suspend":
                WritePowerIndices(SubUsbGuid, UsbSelectiveSuspendGuid, enable ? 0u : 1u, enable ? 0u : 1u);
                break;

            case "disable_wake_password":
                WritePowerIndices(SubNoneGuid, ConsoleLockGuid, enable ? 0u : 1u, enable ? 0u : 1u);
                break;

            case "compact_hiberfile":
                if (enable)
                {
                    RunProcessQuiet("powercfg.exe", "/h on", 10000);
                    RunProcessQuiet("powercfg.exe", "/hibernate /type full", 10000);
                    RunProcessQuiet("powercfg.exe", "/hibernate /size 40", 10000);
                }
                else
                {
                    RunProcessQuiet("powercfg.exe", "/hibernate /type full", 10000);
                    RunProcessQuiet("powercfg.exe", "/hibernate /size 100", 10000);
                }
                break;

            case "disable_fast_startup":
                WriteHklmDword(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", enable ? 0 : 1);
                break;

            case "virtual_memory":
                ApplyVirtualMemory(enable);
                break;

            case "disable_sysmain":
                SetWindowsService("SysMain", disable: enable);
                break;

            case "disable_wsearch":
                SetWindowsService("WSearch", disable: enable);
                break;

            case "disable_animations":
                WriteHkcuString(@"Control Panel\Desktop\WindowMetrics", "MinAnimate", enable ? "0" : "1");
                WriteHkcuString(@"Control Panel\Desktop", "MenuShowDelay", enable ? "20" : "400");
                var anim = new ANIMATIONINFO
                {
                    cbSize = (uint)Marshal.SizeOf<ANIMATIONINFO>(),
                    iMinAnimate = enable ? 0 : 1
                };
                SystemParametersInfoAnim(SPI_SETANIMATION, anim.cbSize, ref anim, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
                break;

            case "disable_transparency":
                WriteHkcuDword(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", enable ? 0 : 1);
                BroadcastSettingChange("ImmersiveColorSet");
                break;

            case "disable_bg_apps":
                WriteHkcuDword(@"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", enable ? 1 : 0);
                break;

            case "trim_taskbar_search":
                WriteHkcuDword(@"Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", enable ? 0 : 1);
                WriteHkcuDword(@"Software\Microsoft\Windows\CurrentVersion\Search", "CortanaConsent", enable ? 0 : 1);
                WriteHkcuDword(@"Software\Microsoft\Windows\CurrentVersion\SearchSettings", "IsDynamicSearchBoxEnabled", enable ? 0 : 1);
                BroadcastSettingChange("TraySettings");
                break;

            case "disable_telemetry":
                WriteHklmDword(@"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", enable ? 0 : 1);
                SetWindowsService("DiagTrack", disable: enable);
                break;

            case "disable_ads":
                const string cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
                var v = enable ? 0 : 1;
                WriteHkcuDword(cdm, "SystemPaneSuggestionsEnabled", v);
                WriteHkcuDword(cdm, "SubscribedContent-338388Enabled", v);
                WriteHkcuDword(cdm, "SubscribedContent-338389Enabled", v);
                WriteHkcuDword(cdm, "SubscribedContent-353694Enabled", v);
                WriteHkcuDword(cdm, "SubscribedContent-353696Enabled", v);
                WriteHkcuDword(cdm, "SilentInstalledAppsEnabled", v);
                WriteHkcuDword(cdm, "SoftLandingEnabled", v);
                break;

            case "disable_nagle":
                ApplyNagleTweak(enable);
                break;

            case "disable_windows_update":
                ApplyWindowsUpdateDisable(enable);
                break;
        }
    }

    private static string SystemDrivePrefix()
    {
        var root = Path.GetPathRoot(Environment.SystemDirectory);
        if (string.IsNullOrWhiteSpace(root)) return "C:";
        return root.TrimEnd('\\');
    }

    private static bool IsCustomVirtualMemoryConfigured()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management");
        if (key?.GetValue("PagingFiles") is not string[] lines || lines.Length == 0) return false;
        return lines.Any(line => line.Contains("1024 32768", StringComparison.OrdinalIgnoreCase));
    }

    private static void ApplyVirtualMemory(bool enable)
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.CreateSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management", writable: true)
            ?? throw new IOException("无法打开内存管理注册表键");
        var value = enable
            ? new[] { $@"{SystemDrivePrefix()}\pagefile.sys 1024 32768" }
            : new[] { @"?:\pagefile.sys" };
        key.SetValue("PagingFiles", value, RegistryValueKind.MultiString);
        key.Flush();
    }

    private static void SetWindowsService(string serviceName, bool disable)
    {
        var startType = disable ? "disabled" : "auto";
        RunProcessQuiet("sc.exe", $"config \"{serviceName}\" start= {startType}", 6000);
        RunProcessQuiet("sc.exe", disable ? $"stop \"{serviceName}\"" : $"start \"{serviceName}\"", 8000);
        // 同步注册表 Start 值兜底，确保回读准确
        WriteHklmDword($@"SYSTEM\CurrentControlSet\Services\{serviceName}", "Start", disable ? 4 : 2);
    }

    private static bool IsNagleDisabled()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var root = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces");
        if (root is null) return false;
        var activeFound = false;
        foreach (var subName in root.GetSubKeyNames())
        {
            using var nic = root.OpenSubKey(subName);
            if (nic is null || !IsActiveNic(nic)) continue;
            activeFound = true;
            var ack = nic.GetValue("TcpAckFrequency");
            var noDelay = nic.GetValue("TCPNoDelay");
            if (!Equals(ack, 1) || !Equals(noDelay, 1)) return false;
        }
        return activeFound;
    }

    private static void ApplyNagleTweak(bool disableNagle)
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var root = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces", writable: true);
        if (root is null) return;
        foreach (var subName in root.GetSubKeyNames())
        {
            using var nic = root.OpenSubKey(subName, writable: true);
            if (nic is null || !IsActiveNic(nic)) continue;
            if (disableNagle)
            {
                nic.SetValue("TcpAckFrequency", 1, RegistryValueKind.DWord);
                nic.SetValue("TCPNoDelay", 1, RegistryValueKind.DWord);
            }
            else
            {
                nic.DeleteValue("TcpAckFrequency", throwOnMissingValue: false);
                nic.DeleteValue("TCPNoDelay", throwOnMissingValue: false);
            }
            nic.Flush();
        }
    }

    private static bool IsActiveNic(RegistryKey nic)
    {
        var dhcpIp = nic.GetValue("DhcpIPAddress") as string;
        if (!string.IsNullOrWhiteSpace(dhcpIp) && dhcpIp != "0.0.0.0") return true;
        if (nic.GetValue("IPAddress") is string[] ips && ips.Any(ip => !string.IsNullOrWhiteSpace(ip) && ip != "0.0.0.0"))
            return true;
        return false;
    }

    private const string WuPolicyKey = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
    private const string WuAuPolicyKey = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU";
    private const string WuUxSettingsKey = @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings";
    private const string WuPauseUntilIso = "2099-12-31T23:59:59Z";
    private static readonly string[] WuScheduledTasks =
    [
        @"\Microsoft\Windows\WindowsUpdate\Scheduled Start",
        @"\Microsoft\Windows\UpdateOrchestrator\Schedule Scan",
        @"\Microsoft\Windows\UpdateOrchestrator\Schedule Scan Static Task",
        @"\Microsoft\Windows\UpdateOrchestrator\USO_UxBroker",
        @"\Microsoft\Windows\WaaSMedic\PerformRemediation"
    ];

    private static bool IsWindowsUpdateDisabled()
    {
        // WaaSMedicSvc（受保护修复服务）会在睡眠唤醒或计划维护后把 wuauserv 的 Start 从 4 改回 3，
        // 但组策略禁止自动更新与 2099 暂停仍持续生效；因此不再以 wuauserv Start==4 作为硬条件，避免开关误掉回关闭。
        var noAutoUpdate = ReadHklmDword(WuAuPolicyKey, "NoAutoUpdate", 0) == 1;
        var policyBlocked = ReadHklmDword(WuPolicyKey, "DisableWindowsUpdateAccess", 0) == 1;
        var pauseExpiry = ReadHklmString(WuUxSettingsKey, "PauseUpdatesExpiryTime", "");
        var pausedTo2099 = pauseExpiry.StartsWith("2099-", StringComparison.Ordinal);
        return noAutoUpdate && (policyBlocked || pausedTo2099);
    }

    private static void ApplyWindowsUpdateDisable(bool disable)
    {
        if (disable)
        {
            // 1. 组策略彻底禁止自动更新、禁止连接公网更新服务器与自动重启
            WriteHklmDword(WuPolicyKey, "DoNotConnectToWindowsUpdateInternetLocations", 1);
            WriteHklmDword(WuPolicyKey, "DisableWindowsUpdateAccess", 1);
            WriteHklmDword(WuPolicyKey, "ExcludeWUDriversInQualityUpdate", 1);
            WriteHklmDword(WuAuPolicyKey, "NoAutoUpdate", 1);
            WriteHklmDword(WuAuPolicyKey, "AUOptions", 2);
            WriteHklmDword(WuAuPolicyKey, "NoAutoRebootWithLoggedOnUsers", 1);

            // 2. 兼容 Windows 家庭版：将系统更新暂停期限延长并锁定至 2099-12-31
            var nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            WriteHklmDword(WuUxSettingsKey, "FlightSettingsMaxPauseDays", 36500);
            WriteHklmString(WuUxSettingsKey, "PauseUpdatesStartTime", nowIso);
            WriteHklmString(WuUxSettingsKey, "PauseUpdatesExpiryTime", WuPauseUntilIso);
            WriteHklmString(WuUxSettingsKey, "PauseFeatureUpdatesStartTime", nowIso);
            WriteHklmString(WuUxSettingsKey, "PauseFeatureUpdatesEndTime", WuPauseUntilIso);
            WriteHklmString(WuUxSettingsKey, "PauseQualityUpdatesStartTime", nowIso);
            WriteHklmString(WuUxSettingsKey, "PauseQualityUpdatesEndTime", WuPauseUntilIso);

            // 3. 禁用 Windows Update 主服务及更新编排/修复服务（受保护服务尽力处理不中断主流程）
            SetWindowsService("wuauserv", disable: true);
            TrySetServiceStart("UsoSvc", disable: true, restoreStartType: "auto", restoreStartDword: 2);
            TrySetServiceStart("WaaSMedicSvc", disable: true, restoreStartType: "demand", restoreStartDword: 3);

            // 4. 禁用自动扫描与唤醒计划任务
            foreach (var task in WuScheduledTasks)
            {
                try { RunProcessQuiet("schtasks.exe", $"/Change /TN \"{task}\" /DISABLE", 5000); }
                catch { }
            }
        }
        else
        {
            // 1. 清理组策略拦截项
            DeleteHklmValues(WuPolicyKey,
                "DoNotConnectToWindowsUpdateInternetLocations",
                "DisableWindowsUpdateAccess",
                "ExcludeWUDriversInQualityUpdate");
            DeleteHklmValues(WuAuPolicyKey,
                "NoAutoUpdate",
                "AUOptions",
                "NoAutoRebootWithLoggedOnUsers");

            // 2. 清理 2099 暂停键值，恢复系统设置页正常检查更新
            DeleteHklmValues(WuUxSettingsKey,
                "FlightSettingsMaxPauseDays",
                "PauseUpdatesStartTime",
                "PauseUpdatesExpiryTime",
                "PauseFeatureUpdatesStartTime",
                "PauseFeatureUpdatesEndTime",
                "PauseQualityUpdatesStartTime",
                "PauseQualityUpdatesEndTime");

            // 3. 恢复 Windows Update 及相关服务启动类型
            RunProcessQuiet("sc.exe", "config \"wuauserv\" start= demand", 6000);
            WriteHklmDword(@"SYSTEM\CurrentControlSet\Services\wuauserv", "Start", 3);
            TrySetServiceStart("UsoSvc", disable: false, restoreStartType: "auto", restoreStartDword: 2);
            TrySetServiceStart("WaaSMedicSvc", disable: false, restoreStartType: "demand", restoreStartDword: 3);

            // 4. 恢复更新计划任务
            foreach (var task in WuScheduledTasks)
            {
                try { RunProcessQuiet("schtasks.exe", $"/Change /TN \"{task}\" /ENABLE", 5000); }
                catch { }
            }
        }
    }

    private static void TrySetServiceStart(string serviceName, bool disable, string restoreStartType, int restoreStartDword)
    {
        try
        {
            var startType = disable ? "disabled" : restoreStartType;
            RunProcessQuiet("sc.exe", $"config \"{serviceName}\" start= {startType}", 6000);
            if (disable) RunProcessQuiet("sc.exe", $"stop \"{serviceName}\"", 6000);
        }
        catch { }
        try
        {
            WriteHklmDword($@"SYSTEM\CurrentControlSet\Services\{serviceName}", "Start", disable ? 4 : restoreStartDword);
        }
        catch { }
    }

    private static string ReadHklmString(string path, string name, string fallback)
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(path);
        return key?.GetValue(name)?.ToString() ?? fallback;
    }

    private static void DeleteHklmValues(string path, params string[] names)
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(path, writable: true);
        if (key is null) return;
        foreach (var name in names)
            key.DeleteValue(name, throwOnMissingValue: false);
        key.Flush();
    }

    private static bool IsCurrentProcessAdmin()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    // ==================== 注册表与进程辅助 ====================

    private static int ReadHkcuDword(string path, string name, int fallback)
    {
        using var key = Registry.CurrentUser.OpenSubKey(path);
        var v = key?.GetValue(name);
        return v is int i ? i : fallback;
    }

    private static string ReadHkcuString(string path, string name, string fallback)
    {
        using var key = Registry.CurrentUser.OpenSubKey(path);
        return key?.GetValue(name)?.ToString() ?? fallback;
    }

    private static int ReadHklmDword(string path, string name, int fallback)
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(path);
        var v = key?.GetValue(name);
        return v is int i ? i : fallback;
    }

    private static void WriteHkcuDword(string path, string name, int value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(path, writable: true)
            ?? throw new IOException($"无法写入 HKCU\\{path}");
        key.SetValue(name, value, RegistryValueKind.DWord);
        key.Flush();
    }

    private static void WriteHkcuString(string path, string name, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(path, writable: true)
            ?? throw new IOException($"无法写入 HKCU\\{path}");
        key.SetValue(name, value, RegistryValueKind.String);
        key.Flush();
    }

    private static void WriteHklmDword(string path, string name, int value)
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.CreateSubKey(path, writable: true)
            ?? throw new IOException($"无法写入 HKLM\\{path}");
        key.SetValue(name, value, RegistryValueKind.DWord);
        key.Flush();
    }

    private static void WriteHklmString(string path, string name, string value)
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.CreateSubKey(path, writable: true)
            ?? throw new IOException($"无法写入 HKLM\\{path}");
        key.SetValue(name, value, RegistryValueKind.String);
        key.Flush();
    }

    private static int RunProcessQuiet(string fileName, string arguments, int timeoutMs)
    {
        using var proc = Process.Start(new ProcessStartInfo(fileName, arguments)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        });
        if (proc is null) return -1;
        if (!proc.WaitForExit(timeoutMs))
        {
            try { proc.Kill(); } catch { }
            return -2;
        }
        return proc.ExitCode;
    }

    private static void BroadcastSettingChange(string area)
    {
        try
        {
            SendMessageTimeoutW(new IntPtr(0xFFFF), 0x001A, IntPtr.Zero, area, 0x0002, 150, out _);
        }
        catch { }
    }

    // ==================== Win32 / NT 内存释放与电源策略 P/Invoke ====================

    private static readonly Guid SubNoneGuid = new("fea3413e-7e05-4911-9a71-700331f1c294");
    private static readonly Guid ConsoleLockGuid = new("0e796bdb-100d-47d6-a2d5-f7d2daa51f51");
    private static readonly Guid StandbyConnectivityGuid = new("f15576e8-98b7-4186-b944-eafa664402d9");
    private static readonly Guid SubVideoGuid = new("7516b95f-f776-4464-8c53-06167f40cc99");
    private static readonly Guid VideoIdleGuid = new("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e");
    private static readonly Guid SubSleepGuid = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    private static readonly Guid StandbyIdleGuid = new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");
    private static readonly Guid RtcWakeGuid = new("bd3b718a-0680-4d9d-8ab2-e1d2b4ac806d");
    private static readonly Guid HybridSleepGuid = new("94ac6d29-73ce-41a6-809f-6363ba21b47e");
    private static readonly Guid HibernateIdleGuid = new("9d7815a6-7ee4-497e-8888-515a05f02364");
    private static readonly Guid SubUsbGuid = new("2a737441-1930-4402-8d77-b2bebba308a3");
    private static readonly Guid UsbSelectiveSuspendGuid = new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");
    private static readonly Guid SubButtonsGuid = new("4f971e89-eebd-4455-a8de-9e59040e7347");
    private static readonly Guid PowerButtonActionGuid = new("7648efa3-dd9c-4e3e-b566-50f929386280");
    private static readonly Guid SleepButtonActionGuid = new("96996bc0-ad50-47ec-923b-6f41874dd9eb");
    private static readonly Guid LidActionGuid = new("5ca83367-6e45-459f-a27b-476b1d01c936");

    private const string StandbyConnectivityPolicyKey = @"SOFTWARE\Policies\Microsoft\Power\PowerSettings\f15576e8-98b7-4186-b944-eafa664402d9";
    private const string PowerRequestOverrideProcessKey = @"SYSTEM\CurrentControlSet\Control\Power\PowerRequestOverride\Process";
    private const string PowerRequestOverrideServiceKey = @"SYSTEM\CurrentControlSet\Control\Power\PowerRequestOverride\Service";
    private const int SleepOverrideMask = 2 | 4 | 8; // SYSTEM | AWAYMODE | EXECUTION（不屏蔽 DISPLAY，正常看视频不误熄屏）
    private static readonly string[] SleepPreventerProcesses =
    [
        "msedge.exe",
        "chrome.exe",
        "steam.exe",
        "steamwebhelper.exe",
        "QQ.exe",
        "WeChat.exe",
        "BaiduNetdisk.exe",
        "Thunder.exe",
        "audiodg.exe",
        "SearchHost.exe",
        "OneDrive.exe",
        "XboxPcApp.exe",
        "GamingServices.exe",
        "MSICenterM.exe",
        "MSI.CentralServer.exe"
    ];

    private static bool IsHibernationEnabled()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power");
        if (key?.GetValue("HibernateEnabled") is int explicitVal)
            return explicitVal == 1;
        if (key?.GetValue("HibernateEnabledDefault") is int defaultVal)
            return defaultVal == 1;
        return false;
    }

    private static bool IsHiberFileCompact()
    {
        if (!IsHibernationEnabled()) return false;
        var pct = ReadHklmDword(@"SYSTEM\CurrentControlSet\Control\Power", "HiberFileSizePercent", 0);
        return pct == 0 || pct <= 45;
    }

    private static void EnableFullHibernation()
    {
        RunProcessQuiet("powercfg.exe", "/h on", 10000);
        RunProcessQuiet("powercfg.exe", "/hibernate /type full", 10000);
    }

    private static bool IsStandbyDisconnectedByPolicy() =>
        ReadHklmDword(StandbyConnectivityPolicyKey, "ACSettingIndex", -1) == 0 &&
        ReadHklmDword(StandbyConnectivityPolicyKey, "DCSettingIndex", -1) == 0;

    private static bool IsSleepPowerOptimized()
    {
        if (!IsSleepPreventersBlocked()) return false;
        if (!IsStandbyDisconnectedByPolicy()) return false;
        if (!TryReadPowerIndices(SubSleepGuid, RtcWakeGuid, out var wtAc, out var wtDc) || wtAc != 0 || wtDc != 0)
            return false;
        if (TryReadPowerIndices(SubNoneGuid, StandbyConnectivityGuid, out var snAc, out var snDc) && (snAc != 0 || snDc != 0))
            return false;
        if (TryReadPowerIndices(SubSleepGuid, HybridSleepGuid, out var hsAc, out var hsDc) && (hsAc != 0 || hsDc != 0))
            return false;
        return true;
    }

    private static void ApplySleepPowerOptimization(bool enable)
    {
        ApplySleepPreventersOverride(enable);
        // Win11 24H2 现代待机（S0ix）需同时写入组策略键，才能真正切换到“网络已断开连接”的深度待机
        if (enable)
        {
            WriteHklmDword(StandbyConnectivityPolicyKey, "ACSettingIndex", 0);
            WriteHklmDword(StandbyConnectivityPolicyKey, "DCSettingIndex", 0);
        }
        else
        {
            DeleteHklmValues(StandbyConnectivityPolicyKey, "ACSettingIndex", "DCSettingIndex");
        }
        WritePowerIndicesBatch(
            (SubSleepGuid, RtcWakeGuid, enable ? 0u : 1u, enable ? 0u : 1u, Required: true),
            (SubNoneGuid, StandbyConnectivityGuid, enable ? 0u : 2u, enable ? 0u : 2u, Required: false),
            (SubSleepGuid, HybridSleepGuid, enable ? 0u : 1u, enable ? 0u : 1u, Required: false));
    }

    private static void WritePowerIndicesBatch(params (Guid SubGroup, Guid Setting, uint AcValue, uint DcValue, bool Required)[] entries)
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var schemePtr) != 0 || schemePtr == IntPtr.Zero)
            throw new IOException("无法获取当前活动电源方案");
        Guid activeScheme;
        try { activeScheme = Marshal.PtrToStructure<Guid>(schemePtr); }
        finally { LocalFree(schemePtr); }

        var schemes = EnumeratePowerSchemes();
        schemes.Add(activeScheme);

        foreach (var item in schemes)
        {
            var scheme = item;
            var isActive = scheme == activeScheme;
            foreach (var entry in entries)
            {
                var subGroup = entry.SubGroup;
                var setting = entry.Setting;
                var rAc = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, entry.AcValue);
                if (isActive && rAc != 0 && (entry.Required || rAc != 2)) throw new Win32Exception((int)rAc);
                var rDc = PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, entry.DcValue);
                if (isActive && rDc != 0 && (entry.Required || rDc != 2)) throw new Win32Exception((int)rDc);
            }
        }
        PowerSetActiveScheme(IntPtr.Zero, ref activeScheme);
    }

    private static bool IsSleepPreventersBlocked()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var procKey = machine.OpenSubKey(PowerRequestOverrideProcessKey);
        if (procKey is null) return false;
        foreach (var proc in SleepPreventerProcesses)
        {
            if (procKey.GetValue(proc) is not int v || (v & SleepOverrideMask) != SleepOverrideMask) return false;
        }
        using var svcKey = machine.OpenSubKey(PowerRequestOverrideServiceKey);
        if (svcKey?.GetValue("SRVNET") is not int srv || (srv & 2) == 0) return false;
        return true;
    }

    private static void ApplySleepPreventersOverride(bool block)
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var procKey = machine.CreateSubKey(PowerRequestOverrideProcessKey, writable: true)
            ?? throw new IOException("无法打开电源请求覆盖注册表键");
        foreach (var proc in SleepPreventerProcesses)
        {
            if (block) procKey.SetValue(proc, SleepOverrideMask, RegistryValueKind.DWord);
            else procKey.DeleteValue(proc, throwOnMissingValue: false);
        }
        procKey.Flush();

        using var svcKey = machine.CreateSubKey(PowerRequestOverrideServiceKey, writable: true)
            ?? throw new IOException("无法打开服务电源请求覆盖注册表键");
        if (block) svcKey.SetValue("SRVNET", 2, RegistryValueKind.DWord);
        else svcKey.DeleteValue("SRVNET", throwOnMissingValue: false);
        svcKey.Flush();
    }

    private static bool TryReadPowerIndices(Guid subGroup, Guid setting, out uint acValue, out uint dcValue)
    {
        acValue = 0;
        dcValue = 0;
        if (PowerGetActiveScheme(IntPtr.Zero, out var schemePtr) != 0 || schemePtr == IntPtr.Zero)
            return false;
        try
        {
            var scheme = Marshal.PtrToStructure<Guid>(schemePtr);
            var rAc = PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, out acValue);
            var rDc = PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, out dcValue);
            return rAc == 0 && rDc == 0;
        }
        finally
        {
            LocalFree(schemePtr);
        }
    }

    private static void WritePowerIndices(Guid subGroup, Guid setting, uint acValue, uint dcValue)
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var schemePtr) != 0 || schemePtr == IntPtr.Zero)
            throw new IOException("无法获取当前活动电源方案");
        try
        {
            var scheme = Marshal.PtrToStructure<Guid>(schemePtr);
            var rAc = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, acValue);
            if (rAc != 0) throw new Win32Exception((int)rAc);
            var rDc = PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref subGroup, ref setting, dcValue);
            if (rDc != 0) throw new Win32Exception((int)rDc);
            PowerSetActiveScheme(IntPtr.Zero, ref scheme);
        }
        finally
        {
            LocalFree(schemePtr);
        }
    }

    private static bool IsModernStandby()
    {
        try
        {
            var size = (uint)Marshal.SizeOf<SYSTEM_POWER_CAPABILITIES>();
            if (CallNtPowerInformation(4, IntPtr.Zero, 0, out var caps, size) == 0)
                return caps.AoAc;
        }
        catch { }
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BATTERY_REPORTING_SCALE
    {
        public uint Granularity;
        public uint Capacity;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_CAPABILITIES
    {
        [MarshalAs(UnmanagedType.U1)] public bool PowerButtonPresent;
        [MarshalAs(UnmanagedType.U1)] public bool SleepButtonPresent;
        [MarshalAs(UnmanagedType.U1)] public bool LidPresent;
        [MarshalAs(UnmanagedType.U1)] public bool SystemS1;
        [MarshalAs(UnmanagedType.U1)] public bool SystemS2;
        [MarshalAs(UnmanagedType.U1)] public bool SystemS3;
        [MarshalAs(UnmanagedType.U1)] public bool SystemS4;
        [MarshalAs(UnmanagedType.U1)] public bool SystemS5;
        [MarshalAs(UnmanagedType.U1)] public bool HiberFilePresent;
        [MarshalAs(UnmanagedType.U1)] public bool FullWake;
        [MarshalAs(UnmanagedType.U1)] public bool VideoDimPresent;
        [MarshalAs(UnmanagedType.U1)] public bool ApmPresent;
        [MarshalAs(UnmanagedType.U1)] public bool UpsPresent;
        [MarshalAs(UnmanagedType.U1)] public bool ThermalControl;
        [MarshalAs(UnmanagedType.U1)] public bool ProcessorThrottle;
        public byte ProcessorMinThrottle;
        public byte ProcessorMaxThrottle;
        [MarshalAs(UnmanagedType.U1)] public bool FastSystemS4;
        [MarshalAs(UnmanagedType.U1)] public bool Hiberboot;
        [MarshalAs(UnmanagedType.U1)] public bool WakeAlarmPresent;
        [MarshalAs(UnmanagedType.U1)] public bool AoAc;
        [MarshalAs(UnmanagedType.U1)] public bool DiskSpinDown;
        public byte HiberFileType;
        [MarshalAs(UnmanagedType.U1)] public bool AoAcConnectivitySupported;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)] public byte[] Spare3;
        [MarshalAs(UnmanagedType.U1)] public bool SystemBatteriesPresent;
        [MarshalAs(UnmanagedType.U1)] public bool BatteriesAreShortTerm;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public BATTERY_REPORTING_SCALE[] BatteryScale;
        public uint AcOnLineWake;
        public uint SoftLidWake;
        public uint RtcWake;
        public uint MinDeviceWakeState;
        public uint DefaultLowLatencyWake;
    }

    [DllImport("powrprof.dll")]
    private static extern uint CallNtPowerInformation(int informationLevel, IntPtr inputBuffer, uint inputBufferLength, out SYSTEM_POWER_CAPABILITIES outputBuffer, uint outputBufferLength);

    [DllImport("powrprof.dll")]
    private static extern uint PowerEnumerate(IntPtr rootPowerKey, IntPtr schemeGuid, IntPtr subGroupOfPowerSettingsGuid, uint accessFlags, uint index, IntPtr buffer, ref uint bufferSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, out uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, out uint dcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupOfPowerSettingsGuid, ref Guid powerSettingGuid, uint dcValueIndex);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private const uint PROCESS_SET_QUOTA = 0x0100;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint SPI_SETMOUSE = 0x0004;
    private const uint SPI_SETANIMATION = 0x0049;
    private const uint SPIF_UPDATEINIFILE = 0x01;
    private const uint SPIF_SENDCHANGE = 0x02;
    private const int SystemMemoryListInformation = 80;
    private const int MemoryFlushModifiedList = 3;
    private const int MemoryPurgeStandbyList = 4;
    private const int MemoryPurgeLowPriorityStandbyList = 5;
    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ANIMATIONINFO
    {
        public uint cbSize;
        public int iMinAnimate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSizeEx(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize, uint flags);

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(int infoClass, IntPtr info, int length);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValueW(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr tokenHandle, bool disableAll, ref TOKEN_PRIVILEGES newState, uint bufferLength, IntPtr previousState, IntPtr returnLength);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, int[] pvParam, uint fWinIni);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    private static extern bool SystemParametersInfoAnim(uint uiAction, uint uiParam, ref ANIMATIONINFO pvParam, uint fWinIni);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint fuFlags, uint uTimeout, out IntPtr result);

    private static void TryEnablePrivilege(string privilegeName)
    {
        try
        {
            if (!OpenProcessToken(Process.GetCurrentProcess().Handle, TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out var token))
                return;
            try
            {
                if (!LookupPrivilegeValueW(null, privilegeName, out var luid)) return;
                var tp = new TOKEN_PRIVILEGES { PrivilegeCount = 1, Luid = luid, Attributes = SE_PRIVILEGE_ENABLED };
                AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            }
            finally
            {
                CloseHandle(token);
            }
        }
        catch { }
    }

    private static void TryPurgeSystemMemoryLists()
    {
        try
        {
            TryEnablePrivilege("SeProfileSingleProcessPrivilege");
            TryEnablePrivilege("SeIncreaseQuotaPrivilege");
            int[] commands = [MemoryFlushModifiedList, MemoryPurgeLowPriorityStandbyList, MemoryPurgeStandbyList];
            var ptr = Marshal.AllocHGlobal(sizeof(int));
            try
            {
                foreach (var cmd in commands)
                {
                    Marshal.WriteInt32(ptr, cmd);
                    NtSetSystemInformation(SystemMemoryListInformation, ptr, sizeof(int));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }
        catch { }
    }
}
