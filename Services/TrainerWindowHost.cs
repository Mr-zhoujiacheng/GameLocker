using System.ComponentModel;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Collections.Concurrent;
using System.Text.Json;

namespace GameLocker.Services;

/// <summary>在与修改器相同的权限下管理它的窗口和退出。只允许启动当前卡片已绑定的程序。</summary>
internal static class TrainerWindowHost
{
    internal const string Argument = "--card-trainer";
    internal const int MapSize = 65536;
    private static readonly ConcurrentDictionary<int, MemoryMappedViewAccessor> Editors = new();

    internal static TrainerValueEditor.Field[] Values(int pid, long field = 0, decimal number = 0)
    {
        if (!Editors.TryGetValue(pid, out var view))
            return field == 0 ? TrainerValueEditor.Read(pid) : TrainerValueEditor.Apply(pid, field, number);
        lock (view)
        {
            var seq = view.ReadInt32(8) + 1;
            view.Write(16, field);
            view.WriteArray(24, decimal.GetBits(number), 0, 4);
            Thread.MemoryBarrier();
            view.Write(8, seq);
            var deadline = Environment.TickCount64 + 3000;
            while (view.ReadInt32(12) != seq)
            {
                if (Environment.TickCount64 >= deadline) throw new TimeoutException("修改器数值读取超时，请重试");
                Thread.Sleep(20);
            }
            Thread.MemoryBarrier();
            var length = view.ReadInt32(40);
            if (length < 0)
            {
                var errLen = Math.Min(-length, MapSize - 44);
                if (errLen > 1)
                {
                    var errBytes = new byte[errLen];
                    view.ReadArray(44, errBytes, 0, errLen);
                    var msg = System.Text.Encoding.UTF8.GetString(errBytes).Trim();
                    if (msg.Length > 0) throw new InvalidOperationException(msg);
                }
                throw new IOException("修改器未确认数值，请重新读取");
            }
            if (length == 0 || length > MapSize - 44) throw new IOException("修改器未确认数值，请重新读取");
            var bytes = new byte[length];
            view.ReadArray(44, bytes, 0, length);
            return JsonSerializer.Deserialize<TrainerValueEditor.Field[]>(bytes) ?? [];
        }
    }

    // 助手仅处理自己创建的子进程。0 表示读取，写入时重新核对数值控件，不能指定其他进程或发送任意消息。
    internal static void ServeValues(MemoryMappedViewAccessor view, int child)
    {
        if (view.Capacity < MapSize) return;
        var seq = view.ReadInt32(8);
        if (seq == view.ReadInt32(12)) return;
        Thread.MemoryBarrier();
        try
        {
            var id = view.ReadInt64(16);
            var bits = new int[4];
            view.ReadArray(24, bits, 0, 4);
            var fields = id == 0 ? TrainerValueEditor.Read(child) : TrainerValueEditor.Apply(child, id, new decimal(bits));
            var data = JsonSerializer.SerializeToUtf8Bytes(fields);
            if (data.Length > MapSize - 44) throw new IOException("数值控件过多");
            view.WriteArray(44, data, 0, data.Length);
            view.Write(40, data.Length);
        }
        catch (Exception error)
        {
            var errBytes = System.Text.Encoding.UTF8.GetBytes(error.Message ?? "操作失败");
            var writeLen = Math.Min(errBytes.Length, MapSize - 44);
            if (writeLen > 1)
            {
                view.WriteArray(44, errBytes, 0, writeLen);
                view.Write(40, -writeLen);
            }
            else
            {
                view.Write(40, -1);
            }
            DebugLog.Write("[修改器] 数值操作失败：" + error.Message);
        }
        Thread.MemoryBarrier();
        view.Write(12, seq);
    }
    private static string MapName(Guid token) => $@"Local\GameLocker.Trainer.{token:N}";

    internal static void Run(Guid game, string path, CancellationToken stop, TaskCompletionSource<int> ready)
    {
        try
        {
            try { RunLocal(path, () => stop.IsCancellationRequested, pid => ready.TrySetResult(pid)); }
            catch (Win32Exception error) when (error.NativeErrorCode == 740 && !ready.Task.IsCompleted)
            {
                // 只有 Windows 确认该 exe 要求管理员时，才请求本次启动的 UAC 授权。
                RunElevated(game, path, stop, ready);
            }
        }
        catch (Exception error)
        {
            ready.TrySetException(error);
            DebugLog.Write($"[修改器] 后台启动或关闭失败：{error.Message}");
        }
        finally { ready.TrySetCanceled(); }
    }

    private static string Hash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    private static void RunElevated(Guid game, string path, CancellationToken stop, TaskCompletionSource<int> ready)
    {
        using var parent = Process.GetCurrentProcess();
        var token = Guid.NewGuid();
        using var map = MemoryMappedFile.CreateNew(MapName(token), MapSize);
        using var view = map.CreateViewAccessor();
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = true, Verb = "runas", WorkingDirectory = AppContext.BaseDirectory,
            WindowStyle = ProcessWindowStyle.Hidden,
            Arguments = $"{Argument} {parent.Id} {parent.StartTime.ToUniversalTime().Ticks} {token:N} {game:N} {Hash(path)}"
        };
        using var helper = Process.Start(start) ?? throw new IOException("无法启动修改器助手");
        // 父进程确认助手 PID 后才允许启动。前 8 字节用于握手，其余为数值编辑请求及结果。
        view.Write(0, helper.Id);
        var editorPid = 0;
        try
        {
            var deadline = Environment.TickCount64 + 15000;
            while (!stop.IsCancellationRequested && !helper.WaitForExit(80))
            {
                if (ready.Task.IsCompleted) continue;
                var pid = view.ReadInt32(4);
                if (pid > 0)
                {
                    editorPid = pid;
                    Editors[pid] = view;
                    ready.TrySetResult(pid);
                }
                else if (Environment.TickCount64 >= deadline) throw new TimeoutException("等待修改器启动超时");
            }
            if (!ready.Task.IsCompleted && !stop.IsCancellationRequested)
                throw new IOException($"修改器助手启动失败（{helper.ExitCode}）");
        }
        finally
        {
            if (editorPid > 0) Editors.TryRemove(editorPid, out _);
            view.Write(0, -1);
            helper.WaitForExit(2500);
        }
    }

    internal static int RunHelper(string[] args)
    {
        if (args.Length != 7 || !int.TryParse(args[2], out var pid) || !long.TryParse(args[3], out var ticks)
            || !Guid.TryParseExact(args[4], "N", out var token) || !Guid.TryParseExact(args[5], "N", out var game))
            return 1;
        try
        {
            using var parent = Process.GetProcessById(pid);
            if (parent.HasExited || parent.StartTime.ToUniversalTime().Ticks != ticks ||
                !string.Equals(parent.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                return 2;
            using var map = MemoryMappedFile.OpenExisting(MapName(token));
            using var view = map.CreateViewAccessor();
            var deadline = Environment.TickCount64 + 5000;
            while (view.ReadInt32(0) == 0 && Environment.TickCount64 < deadline && !parent.WaitForExit(25)) { }
            bool Stopped() => parent.HasExited || view.ReadInt32(0) != Environment.ProcessId;
            if (Stopped()) return 3;
            var path = GameLibraryTrainerService.RegisteredPath(game);
            if (path is null || !Path.IsPathFullyQualified(path) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                || Hash(path) != args[6] || Stopped()) return 4;
            RunLocal(path, Stopped, child => view.Write(4, child), child => ServeValues(view, child));
            return 0;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[修改器] 助手异常：{ex.Message}");
            return 5;
        }
    }

    // WinEvent 回调在安装它的线程上执行。窗口消息泵与耗时的游戏进程扫描分开。
    private static void RunLocal(string path, Func<bool> stopped, Action<int> ready, Action<int>? poll = null)
    {
        using var trainer = Process.Start(new ProcessStartInfo(path)
        {
            WorkingDirectory = Path.GetDirectoryName(path) ?? "",
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
        }) ?? throw new IOException("无法启动修改器");

        var pid = (uint)trainer.Id;
        void Hide(nint window)
        {
            if (window == 0 || GetAncestor(window, 2) != window) return;
            GetWindowThreadProcessId(window, out var owner);
            if (owner != pid || trainer.HasExited) return;
            // 窗口一创建便避免抢焦点和在任务栏出现，再收起主动 ShowWindow 的窗口。
            const long toolWindow = 0x80, noActivate = 0x08000000, appWindow = 0x40000;
            var style = GetWindowLongPtrW(window, -20).ToInt64();
            var hiddenStyle = (style | toolWindow | noActivate) & ~appWindow;
            if (style != hiddenStyle) SetWindowLongPtrW(window, -20, (nint)hiddenStyle);
            if (IsWindowVisible(window)) ShowWindowAsync(window, 0);
        }

        WinEventProc callback = (_, evt, window, obj, child, _, _) =>
        {
            if (obj == 0 && child == 0 && evt is 0x8000 or 0x8002) Hide(window);
        };
        var hook = SetWinEventHook(0x8000, 0x8002, 0, callback, pid, 0, 0);
        try
        {
            var nextScan = 0L;
            ready(trainer.Id);
            while (!trainer.HasExited && !stopped())
            {
                while (PeekMessageW(out var message, 0, 0, 0, 1)) DispatchMessageW(ref message);
                poll?.Invoke(trainer.Id);
                var now = Environment.TickCount64;
                if (now >= nextScan)
                {
                    EnumWindows((window, _) => { Hide(window); return true; }, 0);
                    nextScan = now + (hook == 0 ? 50 : 1000);
                }
                MsgWaitForMultipleObjectsEx(0, 0, 100, 0x04FF, 4);
            }
        }
        finally
        {
            if (hook != 0) UnhookWinEvent(hook);
            GC.KeepAlive(callback);
            if (!trainer.HasExited)
            {
                trainer.Kill();
                trainer.WaitForExit(1000);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message { public nint Hwnd; public uint Id; public nuint WParam; public nint LParam; public uint Time; public int X, Y; public uint Private; }
    private delegate bool EnumWindowsProc(nint window, nint param);
    private delegate void WinEventProc(nint hook, uint evt, nint window, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint first, uint last, nint module, WinEventProc callback, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] private static extern uint MsgWaitForMultipleObjectsEx(uint count, nint handles, uint wait, uint mask, uint flags);
    [DllImport("user32.dll")] private static extern bool PeekMessageW(out Message message, nint hwnd, uint first, uint last, uint remove);
    [DllImport("user32.dll")] private static extern nint DispatchMessageW(ref Message message);
    [DllImport("user32.dll")] private static extern nint GetWindowLongPtrW(nint window, int index);
    [DllImport("user32.dll")] private static extern nint SetWindowLongPtrW(nint window, int index, nint value);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, nint param);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint window, int command);
}
