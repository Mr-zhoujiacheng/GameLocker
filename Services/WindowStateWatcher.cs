using System.Runtime.InteropServices;

namespace GameLocker.Services;

/// <summary>
/// 只有前台是最大化的普通应用时，顶栏才使用不透明底色。
/// </summary>
internal static class WindowStateWatcher
{
    public static nint GetForegroundMaximizedNonGameWindow()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd) || IsIconic(hwnd) || !IsZoomed(hwnd)) return IntPtr.Zero;

        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId) return IntPtr.Zero;

        var cls = ClassName(hwnd);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "Windows.UI.Core.CoreWindow") return IntPtr.Zero;

        // 采样可能早于游戏态切换；同一前台窗口已识别为游戏时直接保留渐变。
        return GameWindowDetector.IsGameForSystemBars(hwnd, pid) || GameWindowDetector.IsFullscreenGame(hwnd, pid)
            ? IntPtr.Zero : hwnd;
    }

    private static string ClassName(IntPtr hwnd)
    {
        var buf = new System.Text.StringBuilder(128);
        var n = GetClassName(hwnd, buf, buf.Capacity);
        return n > 0 ? buf.ToString(0, n) : "";
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int count);
}
