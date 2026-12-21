using System.ComponentModel;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Security.Principal;
using State = GameLocker.Services.MsiClawButton.State;

namespace GameLocker.Services;

// 独立于帧率采集，避免停止监控时中断恢复。共享区只接受停止和重新订阅请求。
internal sealed class MsiClawSession
{
    internal const string Argument = "--claw-session";
    internal const int Command = 0, Resume = 4, Status = 8, Suppressions = 12, ErrorCode = 16, PackageCount = 20, TakeoverMode = 24, Size = 28;
    internal const int TakeoverFull = 0, TakeoverListenOnly = 1;
    private static string Name(Guid id) => $@"Local\GameLocker.Claw.{id:N}";
    private volatile State _state;
    private volatile int _generation;
    private volatile bool _requested;
    private int _takeoverMode = TakeoverFull;
    private int _resume;
    private Task _worker = Task.CompletedTask;
    internal State Current => _state;

    internal void Reconnect() => Interlocked.Increment(ref _resume);

    // UI 线程调用。只在开关变化或用户主动重试时请求授权。
    internal void SetEnabled(bool enabled, bool retry = false, bool takeoverOem = true)
    {
        Volatile.Write(ref _takeoverMode, takeoverOem ? TakeoverFull : TakeoverListenOnly);
        if (_requested == enabled && !retry) return;
        _requested = enabled;
        var generation = ++_generation;
        if (!enabled)
        {
            if (_state != State.RestoreFailed) _state = _worker.IsCompleted ? State.Off : State.Restoring;
            return;
        }
        var previous = _worker;
        _state = State.Connecting;
        _worker = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            if (generation == _generation) WatchHelper(generation);
            else if (!_requested && _state != State.RestoreFailed) _state = State.Off;
        });
    }

    internal Task ShutdownAsync()
    {
        SetEnabled(false);
        return _worker;
    }

    private void WatchHelper(int generation)
    {
        try
        {
            _state = State.Connecting;
            var id = Guid.NewGuid();
            using var memory = MemoryMappedFile.CreateNew(Name(id), Size);
            using var view = memory.CreateViewAccessor();
            using var parent = Process.GetCurrentProcess();
            using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                Arguments = $"{Argument} {parent.Id} {parent.StartTime.ToUniversalTime().Ticks} {id:N}",
                WorkingDirectory = AppContext.BaseDirectory, UseShellExecute = true, Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            }) ?? throw new IOException("无法启动接管助手");
            var suppressed = 0;
            try
            {
                do
                {
                    var stopping = generation != _generation;
                    view.Write(Resume, Volatile.Read(ref _resume));
                    view.Write(TakeoverMode, Volatile.Read(ref _takeoverMode));
                    view.Write(Command, stopping ? -1 : 1);
                    var status = (State)view.ReadInt32(Status);
                    if (status == State.Listening && _state != State.Listening && !stopping)
                        DebugLog.Write($"[Claw 键] 已临时限制微星应用包数量={view.ReadInt32(PackageCount)}");
                    var count = view.ReadInt32(Suppressions);
                    if (count != suppressed)
                    {
                        suppressed = count;
                        DebugLog.Write($"[Claw 键] 助手已请求收起原厂面板，累计 {count} 次");
                    }
                    _state = status == State.RestoreFailed ? status : stopping ? State.Restoring
                        : status == State.Off ? State.Connecting : status;
                } while (!child.WaitForExit(150));
            }
            finally { view.Write(Command, -1); }
            var error = view.ReadInt32(ErrorCode);
            if (error != 0) DebugLog.Write($"[Claw 键] 原厂组件接管失败 HRESULT=0x{error:X8}");
            if (child.ExitCode == (int)State.RestoreFailed) { _state = State.RestoreFailed; return; }
            _state = (State)child.ExitCode is State.Denied or State.Missing ? (State)child.ExitCode : State.Failed;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { _state = State.Denied; }
        catch (Exception ex)
        {
            DebugLog.Write("[Claw 键] 接管助手失败 " + ex.Message);
            _state = State.Failed;
        }
        finally
        {
            if (generation != _generation && _state != State.RestoreFailed) _state = State.Off;
        }
    }

    internal static int RunHelper(string[] args)
    {
        if (!MsiClawButton.Supported || args.Length != 5 || !int.TryParse(args[2], out var pid)
            || !long.TryParse(args[3], out var ticks) || !Guid.TryParseExact(args[4], "N", out var id))
            return (int)State.Failed;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return (int)State.Denied;
            using var parent = Process.GetProcessById(pid);
            if (parent.HasExited || parent.StartTime.ToUniversalTime().Ticks != ticks ||
                !string.Equals(parent.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                return (int)State.Failed;
            using var memory = MemoryMappedFile.OpenExisting(Name(id));
            using var view = memory.CreateViewAccessor();
            // 同一时刻只有一个助手能保存和恢复原厂状态。
            using var mutex = new Mutex(false, @"Global\GameLocker.Claw.Takeover");
            try { if (!mutex.WaitOne(8000)) return (int)State.Failed; }
            catch (AbandonedMutexException) { }
            try { return (int)Run(parent, view); }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception ex)
        {
            DebugLog.Write("[Claw 键] " + ex.Message);
            return (int)State.Failed;
        }
    }

    internal static State Run(Process parent, MemoryMappedViewAccessor view)
    {
        // UAC 确认期间可能已关掉开关。必须先收到本轮启用指令。
        var deadline = Environment.TickCount64 + 5000;
        while (view.ReadInt32(Command) == 0 && Environment.TickCount64 < deadline && !parent.WaitForExit(50)) { }
        bool Active() => !parent.HasExited && view.ReadInt32(Command) == 1;
        if (!Active()) return State.Off;
        var resume = view.ReadInt32(Resume);
        var ready = false;
        var takeoverActive = false;
        using var focusAssist = ElevatedFocusAssist.StartServer(parent.Id);
        using var pressSignal = new AutoResetEvent(false);
        var guard = KeyboardHookService.CreateCenterGuard();
        using var button = new MsiClawButton(() =>
        {
            if (!Volatile.Read(ref ready) || !Active() || !Volatile.Read(ref takeoverActive)) return;
            pressSignal.Set();
        }, rightPressed: () =>
        {
            if (!Volatile.Read(ref ready) || !Active()) return;
            ElevatedFocusAssist.PreGrantForeground(parent.Id);
            MsiClawButton.NotifyParentRight(parent.Id);
        }, rightLongPressed: () =>
        {
            // 仅在接管并停止了原厂后台时才转发 0x2A 长按信号；仅监听右键模式下由原厂后台自行处理。
            if (!Volatile.Read(ref ready) || !Active() || !Volatile.Read(ref takeoverActive)) return;
            MsiClawButton.NotifyParentRightLong(parent.Id);
        });
        MsiCenterTakeover? takeover = null;
        bool Release()
        {
            Volatile.Write(ref ready, false);
            Volatile.Write(ref takeoverActive, false);
            guard.Cancel();
            pressSignal.Reset();
            view.Write(PackageCount, 0);
            if (takeover is null) return true;
            view.Write(Status, (int)State.Restoring);
            for (var attempt = 0; attempt < 3; attempt++)
            {
                if (takeover.Restore()) { takeover = null; return true; }
                view.Write(Status, (int)State.RestoreFailed);
                Thread.Sleep(1000);
            }
            return false;
        }

        var result = State.Off;
        try
        {
            button.SetEnabled(true);
            long nextCheck = 0;
            var pressed = false;
            while (Active())
            {
                var generation = view.ReadInt32(Resume);
                if (generation != resume)
                {
                    resume = generation;
                    pressed = false;
                    guard.Cancel();
                    pressSignal.Reset();
                    Volatile.Write(ref ready, false);
                    Volatile.Write(ref takeoverActive, false);
                    button.SetEnabled(false);
                    button.SetEnabled(true);
                }
                var wantTakeover = view.ReadInt32(TakeoverMode) != TakeoverListenOnly;
                var status = button.Status;
                if (status != State.Listening)
                {
                    if (!Release()) { result = State.Failed; break; }
                    if (status is State.Denied or State.Missing) { result = status; break; }
                }
                else if (!wantTakeover)
                {
                    // 仅绑定右侧键时保持原厂后台与服务运行，保留右侧长按与左侧原厂功能。
                    if (takeover is not null && !Release()) { result = State.RestoreFailed; break; }
                    Volatile.Write(ref takeoverActive, false);
                    view.Write(PackageCount, 0);
                    Volatile.Write(ref ready, true);
                }
                else if (pressed || !ready || !Volatile.Read(ref takeoverActive) || Environment.TickCount64 >= nextCheck)
                {
                    takeover ??= MsiCenterComponents.Open();
                    bool Listening() => Active() && button.Status == State.Listening && view.ReadInt32(TakeoverMode) != TakeoverListenOnly;
                    try { takeover.Acquire(Listening); }
                    catch (OperationCanceledException) when (!Listening()) { continue; }
                    if (!Listening()) continue;
                    view.Write(PackageCount, takeover.PackageCount);
                    Volatile.Write(ref takeoverActive, true);
                    Volatile.Write(ref ready, true);
                    nextCheck = Environment.TickCount64 + 1000;
                }
                view.Write(Status, (int)status);
                // 只有本助手实际收到的左键 WMI 事件能启动补查，不接受主进程传入的窗口句柄。
                var now = Environment.TickCount64;
                if (ready && Active() && Volatile.Read(ref takeoverActive))
                {
                    // 按键到达时先提前让渡前台权并通知父进程，再复核原厂后台，避免在管理员游戏下丢焦点。
                    if (pressed)
                    {
                        ElevatedFocusAssist.PreGrantForeground(parent.Id);
                        MsiClawButton.NotifyParent(parent.Id);
                    }
                    KeyboardHookService.CheckCenterWindows(guard, pressed, now);
                    view.Write(Suppressions, guard.SuppressionCount);
                }
                pressed = pressSignal.WaitOne(guard.Active(now) ? 60 : 200);
            }
        }
        catch (Exception ex)
        {
            view.Write(ErrorCode, ex.HResult);
            DebugLog.Write("[Claw 键] 接管失败 " + ex.Message);
            result = State.Failed;
        }
        finally
        {
            button.SetEnabled(false);
            if (!Release()) result = State.RestoreFailed;
        }
        return result;
    }
}
