using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GameLocker.Services;

/// <summary>抽屉「运行中」任务切换卡中的单个窗口条目</summary>
public sealed class DrawerRunningAppEntry
{
    public required IntPtr Handle { get; init; }
    public required int Pid { get; init; }
    public required int WindowPid { get; init; }
    public required string AppName { get; init; }
    public required string WindowTitle { get; init; }
    public required string ExeName { get; init; }
    public required string ExePath { get; init; }
    public required string IconTarget { get; init; }
    public bool IsMinimized { get; init; }
    public bool IsHung { get; init; }
    public string? IconPath { get; set; }
}

/// <summary>
/// 抽屉「运行中」任务切换卡服务：
/// - 复用 <see cref="AppWindows.Enumerate"/> 与 <see cref="AppWindows.TopLevelZOrder"/>，按最近使用（Alt+Tab）Z 序枚举可切换窗口；
/// - 支持一键切到前台、发送 WM_CLOSE 温和关闭窗口、强制结束进程树（专治卡死/无响应应用）。
/// </summary>
public static class DrawerRunningAppsService
{
    private const uint WM_CLOSE = 0x0010;

    /// <summary>按 Z 序采集当前所有可切换的运行中应用窗口（不含本启动器自身与系统壳窗口）。</summary>
    public static List<DrawerRunningAppEntry> Snapshot()
    {
        var windows = AppWindows.Enumerate(allowUntitled: false);
        var zOrder = AppWindows.TopLevelZOrder();

        var ordered = windows
            .OrderBy(w => zOrder.TryGetValue(w.Handle, out var z) ? z : int.MaxValue)
            .ToList();

        var result = new List<DrawerRunningAppEntry>(ordered.Count);
        var seenHandles = new HashSet<IntPtr>();

        foreach (var w in ordered)
        {
            if (w.Handle == IntPtr.Zero || !seenHandles.Add(w.Handle)) continue;
            var title = (w.Title ?? "").Trim();
            if (title.Length == 0) continue;

            var iconTarget = ResolveIconTarget(w);
            var appName = ResolveFriendlyName(w, title);
            var cachedIcon = string.IsNullOrEmpty(iconTarget)
                ? null
                : (AppWindows.AppIdOfTarget(iconTarget).Length > 0
                    ? IconExtractService.CachedShellIconPath(iconTarget)
                    : IconExtractService.CachedIconPath(iconTarget));

            result.Add(new DrawerRunningAppEntry
            {
                Handle = w.Handle,
                Pid = w.Pid,
                WindowPid = w.WindowPid,
                AppName = appName,
                WindowTitle = title,
                ExeName = w.ExeName,
                ExePath = w.ExePath,
                IconTarget = iconTarget,
                IsMinimized = IsIconic(w.Handle),
                IsHung = IsHungAppWindow(w.Handle),
                IconPath = cachedIcon
            });
        }
        return result;
    }

    /// <summary>切换到指定窗口前台（最小化的会自动还原并绕过前台锁）。</summary>
    public static bool SwitchTo(DrawerRunningAppEntry entry)
    {
        if (entry.Handle == IntPtr.Zero || !IsWindow(entry.Handle)) return false;
        var ok = AppWindows.BringToFront(entry.Handle);
        if (!ok) AppWindows.BringToFrontSoon(entry.Handle);
        return true;
    }

    /// <summary>向窗口发送 WM_CLOSE 温和关闭（保留软件自身的保存提示，不粗暴杀进程）。</summary>
    public static bool CloseWindow(DrawerRunningAppEntry entry)
    {
        if (entry.Handle == IntPtr.Zero || !IsWindow(entry.Handle)) return false;
        return PostMessageW(entry.Handle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>强制结束目标应用进程（先发 WM_CLOSE，再 Kill 进程，适用于卡死无响应的程序）。</summary>
    public static (bool Success, string Message) ForceKill(DrawerRunningAppEntry entry)
    {
        try
        {
            if (entry.Handle != IntPtr.Zero && IsWindow(entry.Handle))
                PostMessageW(entry.Handle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

            if (entry.Pid <= 0 || entry.Pid == Environment.ProcessId)
                return (false, $"无法结束「{entry.AppName}」");

            // 保护 explorer.exe：资源管理器文件夹窗口只发 WM_CLOSE，绝不杀桌面壳进程
            if (string.Equals(entry.ExeName, "explorer", StringComparison.OrdinalIgnoreCase))
                return (true, $"已关闭资源管理器窗口「{entry.WindowTitle}」");

            using var proc = Process.GetProcessById(entry.Pid);
            if (!proc.HasExited)
                proc.Kill(entireProcessTree: true);
            return (true, $"已强制结束「{entry.AppName}」");
        }
        catch (ArgumentException)
        {
            // 进程已退出
            return (true, $"「{entry.AppName}」已关闭");
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[运行中任务卡] 强制结束失败 {entry.AppName} (PID={entry.Pid}): {ex.Message}");
            return (false, $"无法强制结束「{entry.AppName}」（可能为提权/受保护进程）");
        }
    }

    private static string ResolveIconTarget(AppWindow w)
    {
        var shellKey = IconExtractService.ShellIconKeyOf(w.AppId);
        if (shellKey.Length > 0) return shellKey;
        if (!string.IsNullOrEmpty(w.ExePath) && File.Exists(w.ExePath)) return w.ExePath;
        return "";
    }

    private static string ResolveFriendlyName(AppWindow w, string title)
    {
        if (string.Equals(w.ExeName, "explorer", StringComparison.OrdinalIgnoreCase))
            return "文件资源管理器";
        if (string.Equals(w.ExeName, "steamwebhelper", StringComparison.OrdinalIgnoreCase))
            return "Steam";

        if (!string.IsNullOrEmpty(w.ExePath) && File.Exists(w.ExePath))
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(w.ExePath);
                var desc = info.FileDescription?.Trim();
                if (!string.IsNullOrEmpty(desc) && desc.Length <= 32
                    && !desc.Equals("Application", StringComparison.OrdinalIgnoreCase))
                    return desc;
                var prod = info.ProductName?.Trim();
                if (!string.IsNullOrEmpty(prod) && prod.Length <= 32)
                    return prod;
            }
            catch { }
        }

        if (!string.IsNullOrEmpty(w.ExeName)) return w.ExeName;
        return title;
    }

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsHungAppWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
