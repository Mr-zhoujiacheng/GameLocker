using System.Runtime.InteropServices;

namespace GameLocker.Services;

internal static class DesktopReturn
{
    // 控制中心本身会抢前台，最小化前后都核对原游戏窗口，不对新获得焦点的程序操作。
    internal static async Task<bool> ShowAsync(nint window, uint pid)
    {
        var minimized = MinimizeGameAsync(window, pid);
        var type = Type.GetTypeFromProgID("Shell.Application", throwOnError: true)!;
        var shell = Activator.CreateInstance(type)!;
        try { type.InvokeMember("MinimizeAll", System.Reflection.BindingFlags.InvokeMethod, null, shell, null); }
        finally { Marshal.FinalReleaseComObject(shell); }

        return await minimized;
    }

    internal static async Task<bool> MinimizeGameAsync(nint window, uint pid)
    {
        if (!IsOpen(window, pid)) return true;
        ShowWindowAsync(window, 6); // SW_MINIMIZE
        await Task.Delay(180).ConfigureAwait(false);
        if (!IsOpen(window, pid)) return true;
        // 独占全屏或进程暂停时窗口可能不处理异步消息。由另一线程最小化，不等待游戏消息泵。
        await Task.Run(() =>
        {
            if (IsOpen(window, pid)) ShowWindow(window, 11); // SW_FORCEMINIMIZE
        });
        await Task.Delay(120);
        var ok = !IsOpen(window, pid);
        DebugLog.Write($"[控制中心] 返回桌面 PID={pid} 补充最小化={ok}");
        return ok;
    }

    private static bool IsOpen(nint window, uint pid) => window != 0 && pid > 0 && pid != Environment.ProcessId
        && GetWindowThreadProcessId(window, out var actual) != 0 && actual == pid
        && IsWindowVisible(window) && !IsIconic(window);

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int cmd);
}
