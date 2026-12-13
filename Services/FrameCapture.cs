namespace GameLocker.Services;

// 助手和管理员模式共用。时钟用 TickCount64，避免休眠或改系统时间造成连续重启。
internal sealed class FrameRecovery
{
    private int _pid;
    private long _lastNative, _lastProgress, _lastRaw, _retryAt;

    internal (bool NeedBackup, bool Restart) Check(int pid, bool paused, long raw, bool native, long now)
    {
        if (_pid != pid || pid <= 0 || paused || native)
        {
            _pid = pid;
            _lastNative = _lastProgress = now;
            _lastRaw = raw;
            return default;
        }
        if (_lastRaw != raw)
        {
            _lastRaw = raw;
            _lastProgress = now;
        }
        // 其他进程有事件而目标没有时只走备用路径，不反复重置健康的系统会话。
        var restart = now - _lastProgress >= 6000 && now >= _retryAt;
        if (restart) _retryAt = now + 60000;
        return (now - _lastNative >= 3000, restart);
    }
}

internal sealed class FrameCapture(Action<int, long, int> publish) : IDisposable
{
    private readonly FrameRecovery _recovery = new();
    private readonly object _gate = new();
    private bool _disposed;
    private long _retryOutputAt;
    private int _restarts;
    internal PresentEtwListener Etw { get; private set; } = new();
    internal LosslessOutputListener? Output { get; private set; }
    internal bool Available => Etw.Available;
    internal string Diagnostics => $"{Etw.Diagnostics} restarts={_restarts} {Output?.Summary}";

    internal bool Start()
    {
        Etw.FrameRecorded += publish;
        return Etw.Start(compatibility: _restarts > 0);
    }

    // 从采样线程调用，不在 ETW 回调或界面线程启动/停止进程。
    internal void Update(int pid, int outputPid, bool paused)
    {
        lock (_gate)
        {
            if (_disposed) return;
            Etw.TargetPid = pid;
            var now = Environment.TickCount64;
            var (backup, restart) = _recovery.Check(pid, paused, Etw.RawEvents, Etw.HasNativeFrames, now);
            if (restart && Etw.GetStats().Fps == 0)
            {
                Etw.Dispose();
                Etw = new PresentEtwListener { TargetPid = pid };
                _restarts++;
                Start();
            }

            if (outputPid <= 0 && !backup)
            {
                Output?.Dispose();
                Output = null;
                _retryOutputAt = 0;
                return;
            }
            if (Output is not { Running: true } && now >= _retryOutputAt)
            {
                Output?.Dispose();
                Output = new LosslessOutputListener();
                _retryOutputAt = now + 30000;
                Output.Start();
            }
            Output?.SetTargets(pid, outputPid);
            if (backup && Output is not null)
            {
                var (chain, times) = Output.DrainStarts(pid);
                Etw.AcceptStarts(pid, chain, times);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            Etw.Dispose();
            Output?.Dispose();
        }
    }
}
