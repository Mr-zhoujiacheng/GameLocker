using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace GameLocker.Services;

/// <summary>
/// 提权助手前台焦点协作通道：
/// 当游戏以管理员权限（高完整性级别）运行、主进程为普通权限且用户通过手柄组合键 / 边缘滑动 / 掌机按键呼出时，
/// Windows UIPI 会阻止普通进程向管理员游戏调用 AttachThreadInput / SendInput。
/// 若主进程已拉起任一管理员助手（监控助手 / 微星 Claw 助手 / 功耗助手），主进程可在常规抢焦失败后通过本通道
/// 请求助手在 <1ms 内仅针对父进程自有窗口执行 AllowSetForegroundWindow + 跨 UIPI 切前台，无需额外弹 UAC。
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ElevatedFocusAssist
{
    private const int Magic = 0x464F4331; // "FOC1"
    private const int MapSize = 64;
    private const int OffMagic = 0;       // int
    private const int OffServerCount = 4; // int: 当前在线的提权助手监听数
    private const int OffRequestSeq = 8;  // int: 主进程递增请求序号
    private const int OffAckSeq = 12;     // int: 助手完成序号
    private const int OffTargetHwnd = 16; // long: 目标窗口句柄（必须属于 parentPid）
    private const int OffResult = 24;     // int: 1=执行成功，0=未确认
    private const int OffAction = 28;     // int: 0=切前台，1=仅不激活置顶（监控条跨 UIPI 置顶）
    private const int ActionForeground = 0;
    private const int ActionTopmost = 1;

    private static string MapName(int pid) => $@"Local\GameLocker.FocusAssist.Mem.{pid}";
    private static string ReqName(int pid) => $@"Local\GameLocker.FocusAssist.Req.{pid}";
    private static string AckName(int pid) => $@"Local\GameLocker.FocusAssist.Ack.{pid}";

    private static readonly object ClientGate = new();
    private static MemoryMappedFile? _clientMmf;
    private static MemoryMappedViewAccessor? _clientView;
    private static EventWaitHandle? _clientReq;
    private static EventWaitHandle? _clientAck;
    private static int _clientSeq;
    private static bool _clientDisposed;

    /// <summary>主进程初始化协作通道（幂等，退出时调用 <see cref="ShutdownClient"/>）。</summary>
    internal static void InitializeClient()
    {
        lock (ClientGate)
        {
            if (_clientView is not null || _clientDisposed) return;
            var pid = Environment.ProcessId;
            try
            {
                _clientMmf = MemoryMappedFile.CreateOrOpen(MapName(pid), MapSize);
                _clientView = _clientMmf.CreateViewAccessor();
                _clientView.Write(OffMagic, Magic);
                _clientView.Write(OffServerCount, 0);
                _clientView.Write(OffRequestSeq, 0);
                _clientView.Write(OffAckSeq, 0);
                _clientView.Write(OffTargetHwnd, 0L);
                _clientView.Write(OffResult, 0);
                _clientView.Write(OffAction, ActionForeground);
                _clientReq = new EventWaitHandle(false, EventResetMode.AutoReset, ReqName(pid));
                _clientAck = new EventWaitHandle(false, EventResetMode.AutoReset, AckName(pid));
            }
            catch (Exception ex)
            {
                DebugLog.Write("[焦点协作] 初始化失败：" + ex.Message);
                DisposeClientLocked();
            }
        }
    }

    internal static void ShutdownClient()
    {
        lock (ClientGate)
        {
            _clientDisposed = true;
            DisposeClientLocked();
        }
    }

    private static void DisposeClientLocked()
    {
        try { _clientReq?.Dispose(); } catch { }
        try { _clientAck?.Dispose(); } catch { }
        try { _clientView?.Dispose(); } catch { }
        try { _clientMmf?.Dispose(); } catch { }
        _clientReq = null;
        _clientAck = null;
        _clientView = null;
        _clientMmf = null;
    }

    /// <summary>
    /// 主进程：若已有提权助手在线，请求其协助把 <paramref name="hwnd"/> 切到前台。
    /// 没有提权助手在线时立即返回 false（零等待）。
    /// </summary>
    internal static bool TryAssistForeground(nint hwnd, int timeoutMs = 80) =>
        TryAssist(hwnd, ActionForeground, timeoutMs);

    /// <summary>
    /// 主进程：若已有提权助手在线，请求其以高完整性级别对父进程浮窗 <paramref name="hwnd"/> 执行不抢焦置顶。
    /// 用于管理员权限运行的全屏游戏在前台时跨 UIPI 维持监控条可见。没有提权助手在线时立即返回 false。
    /// </summary>
    internal static bool TryAssistTopmost(nint hwnd, int timeoutMs = 40) =>
        TryAssist(hwnd, ActionTopmost, timeoutMs);

    private static bool TryAssist(nint hwnd, int action, int timeoutMs)
    {
        if (hwnd == 0) return false;
        MemoryMappedViewAccessor? view;
        EventWaitHandle? req;
        EventWaitHandle? ack;
        int seq;
        lock (ClientGate)
        {
            if (_clientDisposed) return false;
            if (_clientView is null) InitializeClient();
            view = _clientView;
            req = _clientReq;
            ack = _clientAck;
            if (view is null || req is null || ack is null) return false;
            try
            {
                if (view.ReadInt32(OffServerCount) <= 0) return false;
                seq = ++_clientSeq;
                ack.Reset();
                view.Write(OffResult, 0);
                view.Write(OffAction, action);
                view.Write(OffTargetHwnd, hwnd.ToInt64());
                Thread.MemoryBarrier();
                view.Write(OffRequestSeq, seq);
                req.Set();
            }
            catch
            {
                return false;
            }
        }

        try
        {
            if (!ack.WaitOne(timeoutMs)) return false;
            return view.ReadInt32(OffAckSeq) == seq && view.ReadInt32(OffResult) == 1;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 提权助手侧：在唤醒父进程之前提前把前台激活权限让渡给父进程（如 MSI Claw 硬件键到达瞬间）。
    /// </summary>
    internal static void PreGrantForeground(int parentPid)
    {
        if (parentPid <= 4) return;
        try
        {
            WindowFocusService.GrantForegroundToProcess(parentPid);
        }
        catch { }
    }

    /// <summary>
    /// 提权助手侧：启动后台监听线程响应父进程的切前台请求；仅允许操作归属 <paramref name="parentPid"/> 的窗口。
    /// </summary>
    internal static IDisposable StartServer(int parentPid)
    {
        var server = new ServerRegistration(parentPid);
        server.Start();
        return server;
    }

    private sealed class ServerRegistration(int parentPid) : IDisposable
    {
        private readonly ManualResetEventSlim _stop = new(false);
        private Thread? _thread;
        private int _disposed;

        internal void Start()
        {
            if (parentPid <= 4) return;
            _thread = new Thread(RunLoop)
            {
                IsBackground = true,
                Name = "GameLocker.ElevatedFocusAssist"
            };
            _thread.Start();
        }

        private void RunLoop()
        {
            MemoryMappedFile? mmf = null;
            MemoryMappedViewAccessor? view = null;
            EventWaitHandle? req = null;
            EventWaitHandle? ack = null;
            var registered = false;
            try
            {
                // 主进程窗口尚未初始化通道时短暂等待，不阻塞助手主流程。
                for (var attempt = 0; attempt < 20 && !_stop.IsSet; attempt++)
                {
                    try
                    {
                        mmf = MemoryMappedFile.OpenExisting(MapName(parentPid));
                        view = mmf.CreateViewAccessor();
                        if (view.ReadInt32(OffMagic) != Magic)
                        {
                            view.Dispose(); view = null;
                            mmf.Dispose(); mmf = null;
                            return;
                        }
                        req = EventWaitHandle.OpenExisting(ReqName(parentPid));
                        ack = EventWaitHandle.OpenExisting(AckName(parentPid));
                        break;
                    }
                    catch
                    {
                        view?.Dispose(); view = null;
                        mmf?.Dispose(); mmf = null;
                        req?.Dispose(); req = null;
                        ack?.Dispose(); ack = null;
                        _stop.Wait(250);
                    }
                }

                if (view is null || req is null || ack is null || _stop.IsSet) return;

                AdjustServerCount(view, parentPid, +1);
                registered = true;
                var handles = new WaitHandle[] { req, _stop.WaitHandle };
                var lastSeq = view.ReadInt32(OffRequestSeq);

                while (!_stop.IsSet)
                {
                    var index = WaitHandle.WaitAny(handles);
                    if (index != 0 || _stop.IsSet) break;
                    var seq = view.ReadInt32(OffRequestSeq);
                    if (seq == lastSeq) continue;
                    lastSeq = seq;
                    var hwnd = new nint(view.ReadInt64(OffTargetHwnd));
                    var action = view.ReadInt32(OffAction);
                    var ok = false;
                    if (hwnd != 0 && IsOwnedByParent(hwnd, parentPid))
                    {
                        ok = action == ActionTopmost
                            ? WindowFocusService.AssistTopmostFromHelper(hwnd)
                            : WindowFocusService.AssistForegroundFromHelper(hwnd, parentPid);
                    }
                    view.Write(OffResult, ok ? 1 : 0);
                    Thread.MemoryBarrier();
                    view.Write(OffAckSeq, seq);
                    ack.Set();
                }
            }
            catch { }
            finally
            {
                if (registered && view is not null)
                {
                    try { AdjustServerCount(view, parentPid, -1); } catch { }
                }
                try { req?.Dispose(); } catch { }
                try { ack?.Dispose(); } catch { }
                try { view?.Dispose(); } catch { }
                try { mmf?.Dispose(); } catch { }
            }
        }

        private static void AdjustServerCount(MemoryMappedViewAccessor view, int parentPid, int delta)
        {
            // 用命名互斥量串行更新在线计数，避免多个提权助手同时启停把计数写花。
            using var mutex = new Mutex(false, $@"Local\GameLocker.FocusAssist.Count.{parentPid}");
            var acquired = false;
            try
            {
                acquired = mutex.WaitOne(500);
            }
            catch (AbandonedMutexException) { acquired = true; }
            try
            {
                var next = Math.Max(0, view.ReadInt32(OffServerCount) + delta);
                view.Write(OffServerCount, next);
            }
            finally
            {
                if (acquired)
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _stop.Set();
            try { _thread?.Join(400); } catch { }
            _stop.Dispose();
        }
    }

    private static bool IsOwnedByParent(nint hwnd, int parentPid)
    {
        if (hwnd == 0 || !IsWindow(hwnd)) return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        return pid == (uint)parentPid;
    }

    [DllImport("user32.dll")]
    private static extern bool IsWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
}
