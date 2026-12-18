using System.IO.MemoryMappedFiles;

namespace GameLocker.Services;

/// <summary>
/// 主进程 ↔ 提权监控助手的共享内存通道。
/// 帧率依赖 ETW 实时会话（必须管理员权限），主进程未提权时由助手采集，
/// 通过这里把 FPS / 帧时间 / 帧波动线写给主进程绘制悬浮条。
/// 布局：写入前把 Seq 置奇数、写完置偶数，读侧序号一致才采用（无锁双缓冲）。
/// </summary>
internal sealed class MonitorShared : IDisposable
{
    public const string MapName = @"Local\GameLockerMonitorShared6";
    public const string StopEventName = @"Local\GameLockerMonitorStop";
    public const int HistoryCapacity = 180;

    private const int FrameCapacity = 4096;
    private const int FrameStride = 24;
    private const int OffFrames = 4096;
    private const int Size = OffFrames + FrameCapacity * FrameStride;
    private const int OffSeq = 0;       // int  写入序列（奇数=正在写）
    private const int OffTargetPid = 4; // int  主进程写入要监控的前台进程
    private const int OffTick = 8;      // long 助手心跳（Environment.TickCount64）
    private const int OffFps = 16;      // double
    private const int OffFrameMs = 24;  // double
    private const int OffCount = 32;    // int  帧时间样本数
    private const int OffHistory = 40;  // double[180]，40..1479
    private const int OffSamplePid = 1480; // int 本次帧统计对应的进程
    private const int OffMagic = 1484;  // int
    private const int OffCpuTemp = 1492; // double 助手读到的 CPU 封装温度（PawnIO/MSR，NaN=不可用）
    private const int OffGpuTemp = 1500; // double 助手读到的 GPU 温度（厂商 WMI，NaN=不可用）
    private const int OffOriginalFps = 1508; // double，NaN=无明确原生帧标记
    private const int OffFrameGeneration = 1516; // int：观察到生成帧
    private const int OffOutputTargetPid = 1520;
    private const int OffOutputSamplePid = 1524;
    private const int OffOutputFps = 1528;
    private const int OffOutputOriginalFps = 1536;
    private const int OffSampling = 1544;
    private const int OffPanelDemandUntil = 1552;
    private const int OffCpuPower = 1560; // double 助手读到的 CPU 封装功耗（Intel RAPL / AMD SMU，NaN=不可用）
    private const int OffGamePid = 1568;
    private const int OffPausedPid = 1572;
    private const int OffFrameNumber = 1576;
    private const int Magic = 0x4D4F4E36; // "MON6"
    private long _lastFrameRead;
    private readonly object _frameReadGate = new();

    [Flags]
    internal enum Sampling { Frames = 1, CpuTemperature = 2, GpuTemperature = 4, Background = 8, CpuPower = 16 }

    private const long FreshMs = 4500;

    private readonly MemoryMappedFile _mmf;
    private readonly MemoryMappedViewAccessor _view;
    private volatile bool _disposed;

    private MonitorShared(MemoryMappedFile mmf, MemoryMappedViewAccessor view)
    {
        _mmf = mmf;
        _view = view;
    }

    /// <summary>主进程：创建（或复用）共享内存并写入协议标记</summary>
    public static MonitorShared? CreateWriter(string name = MapName)
    {
        try
        {
            var mmf = MemoryMappedFile.CreateOrOpen(name, Size);
            var view = mmf.CreateViewAccessor();
            var shared = new MonitorShared(mmf, view);
            view.Write(OffMagic, Magic);
            view.Write(OffSeq, 0);
            view.Write(OffTargetPid, 0);
            view.Write(OffOutputTargetPid, 0);
            view.Write(OffSampling, 0);
            view.Write(OffPanelDemandUntil, 0L);
            view.Write(OffGamePid, 0);
            view.Write(OffPausedPid, 0);
            view.Write(OffFrameNumber, 0L);
            view.Write(OffOriginalFps, double.NaN);
            view.Write(OffCpuPower, double.NaN);
            return shared;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>助手进程：打开主进程创建好的共享内存</summary>
    public static MonitorShared? Open(string name = MapName)
    {
        try
        {
            var mmf = MemoryMappedFile.OpenExisting(name);
            var view = mmf.CreateViewAccessor();
            if (view.ReadInt32(OffMagic) != Magic)
            {
                view.Dispose();
                mmf.Dispose();
                return null;
            }
            return new MonitorShared(mmf, view);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>主进程：每秒告诉助手当前要统计哪个进程（0=无目标）</summary>
    public void SetTargetPid(int pid)
    {
        if (_disposed) return;
        try { _view.Write(OffTargetPid, pid); } catch { }
    }

    internal void SetSampling(Sampling sampling)
    {
        if (_disposed) return;
        try { _view.Write(OffSampling, (int)sampling); } catch { }
    }

    internal Sampling ReadSampling()
    {
        if (_disposed) return 0;
        try { return (Sampling)_view.ReadInt32(OffSampling); } catch { return 0; }
    }

    internal void SetPanelDemandUntil(long tick)
    {
        if (_disposed) return;
        try { _view.Write(OffPanelDemandUntil, tick); }
        catch { }
    }

    internal bool HasPanelDemand
    {
        get
        {
            if (_disposed) return false;
            try { return _view.ReadInt64(OffPanelDemandUntil) > Environment.TickCount64; }
            catch { return false; }
        }
    }

    internal int GamePid
    {
        get
        {
            if (_disposed) return 0;
            try { return _view.ReadInt32(OffGamePid); } catch { return 0; }
        }
        set
        {
            if (_disposed) return;
            try { _view.Write(OffGamePid, value); } catch { }
        }
    }

    internal int PausedPid
    {
        get
        {
            if (_disposed) return 0;
            try { return _view.ReadInt32(OffPausedPid); } catch { return 0; }
        }
        set
        {
            if (_disposed) return;
            try { _view.Write(OffPausedPid, value); } catch { }
        }
    }

    // 帧事件单独传输。悬浮条每次发布的最近 180 帧会重叠，不能直接累加到历史统计。
    internal void PublishFrame(int pid, long end, int duration)
    {
        if (_disposed || GamePid != pid) return;
        try
        {
            var number = _view.ReadInt64(OffFrameNumber) + 1;
            var offset = OffFrames + number % FrameCapacity * FrameStride;
            _view.Write(offset, 0L);
            Thread.MemoryBarrier();
            _view.Write(offset + 8, end);
            _view.Write(offset + 16, duration);
            _view.Write(offset + 20, pid);
            Thread.MemoryBarrier();
            _view.Write(offset, number);
            _view.Write(OffFrameNumber, number);
        }
        catch { }
    }

    internal void DrainFrames(GameFrameHistory history)
    {
        if (_disposed) return;
        lock (_frameReadGate)
        {
            if (_disposed) return;
            try
            {
                var latest = _view.ReadInt64(OffFrameNumber);
                _lastFrameRead = Math.Max(_lastFrameRead, latest - FrameCapacity);
                while (_lastFrameRead < latest)
                {
                    var number = ++_lastFrameRead;
                    var offset = OffFrames + number % FrameCapacity * FrameStride;
                    if (_view.ReadInt64(offset) != number) continue;
                    Thread.MemoryBarrier();
                    var end = _view.ReadInt64(offset + 8);
                    var duration = _view.ReadInt32(offset + 16);
                    var pid = _view.ReadInt32(offset + 20);
                    Thread.MemoryBarrier();
                    if (_view.ReadInt64(offset) == number) history.Record(pid, end, duration);
                }
            }
            catch { }
        }
    }

    public void SetOutputTargetPid(int pid)
    {
        if (_disposed) return;
        try { _view.Write(OffOutputTargetPid, pid); } catch { }
    }

    public int ReadOutputTargetPid()
    {
        if (_disposed) return 0;
        try { return _view.ReadInt32(OffOutputTargetPid); } catch { return 0; }
    }

    public double ReadOutputFps(int pid) => ReadDisplayRate(pid, OffOutputFps);
    public double ReadOutputOriginalFps(int pid) => ReadDisplayRate(pid, OffOutputOriginalFps);
    private double ReadDisplayRate(int pid, int offset)
    {
        if (_disposed || pid <= 0) return double.NaN;
        try
        {
            for (var attempt = 0; attempt < 4; attempt++)
            {
                var seq = _view.ReadInt32(OffSeq);
                if (seq == 0) return double.NaN;
                if ((seq & 1) != 0) { Thread.SpinWait(20); continue; }
                Thread.MemoryBarrier();
                if (Environment.TickCount64 - _view.ReadInt64(OffTick) > FreshMs) return double.NaN;
                var samplePid = _view.ReadInt32(OffOutputSamplePid);
                var fps = _view.ReadDouble(offset);
                var target = _view.ReadInt32(OffOutputTargetPid);
                Thread.MemoryBarrier();
                if (_view.ReadInt32(OffSeq) != seq) { Thread.SpinWait(20); continue; }
                return samplePid == pid && target == pid ? fps : double.NaN;
            }
        }
        catch { }
        return double.NaN;
    }

    /// <summary>助手：读取目标进程号</summary>
    public int ReadTargetPid()
    {
        if (_disposed) return 0;
        try { return _view.ReadInt32(OffTargetPid); } catch { return 0; }
    }

    /// <summary>助手：发布一帧统计数据（含心跳时间，主进程据此判断助手是否存活）</summary>
    public void Publish(double fps, double frameMs, double[] history, double cpuTemp, double gpuTemp, int targetPid, double originalFps, bool frameGenerationDetected, int outputPid = 0, double outputFps = double.NaN, double outputOriginalFps = double.NaN, double cpuPower = double.NaN)
    {
        try
        {
            var seq = _view.ReadInt32(OffSeq);
            _view.Write(OffSeq, seq + 1); // 奇数：写入中
            _view.Write(OffSamplePid, targetPid);
            _view.Write(OffOutputSamplePid, outputPid);
            _view.Write(OffOutputFps, outputFps);
            _view.Write(OffOutputOriginalFps, outputOriginalFps);
            _view.Write(OffFps, fps);
            _view.Write(OffOriginalFps, originalFps);
            _view.Write(OffFrameGeneration, frameGenerationDetected ? 1 : 0);
            _view.Write(OffFrameMs, frameMs);
            _view.Write(OffCpuTemp, cpuTemp);
            _view.Write(OffGpuTemp, gpuTemp);
            _view.Write(OffCpuPower, cpuPower);
            var count = Math.Min(history.Length, HistoryCapacity);
            _view.Write(OffCount, count);
            for (var i = 0; i < count; i++)
                _view.Write(OffHistory + i * 8L, history[i]);
            _view.Write(OffTick, Environment.TickCount64);
            _view.Write(OffSeq, seq + 2); // 偶数：写完
        }
        catch { }
    }

    /// <summary>主进程：读一帧统计数据；助手未运行/无数据/持续撕裂时返回 false（写入中自动短自旋重试，避免误判离线闪烁）</summary>
    public bool TryRead(out double fps, out double frameMs, out double[] history, out double cpuTemp, out double gpuTemp, out double originalFps, out bool frameGenerationDetected, out double cpuPower)
    {
        fps = 0;
        originalFps = double.NaN;
        frameGenerationDetected = false;
        frameMs = 0;
        cpuTemp = double.NaN;
        gpuTemp = double.NaN;
        cpuPower = double.NaN;
        history = [];
        if (_disposed) return false;
        try
        {
            for (var attempt = 0; attempt < 4; attempt++)
            {
                var seq1 = _view.ReadInt32(OffSeq);
                if (seq1 == 0) return false;
                if ((seq1 & 1) != 0)
                {
                    Thread.SpinWait(20);
                    continue;
                }
                Thread.MemoryBarrier();
                if (Environment.TickCount64 - _view.ReadInt64(OffTick) > FreshMs) return false;
                var count = Math.Clamp(_view.ReadInt32(OffCount), 0, HistoryCapacity);
                var values = count > 0 ? new double[count] : [];
                for (var i = 0; i < count; i++)
                    values[i] = _view.ReadDouble(OffHistory + i * 8L);
                var samplePid = _view.ReadInt32(OffSamplePid);
                var f = _view.ReadDouble(OffFps);
                var original = _view.ReadDouble(OffOriginalFps);
                var generated = _view.ReadInt32(OffFrameGeneration) == 1;
                var ms = _view.ReadDouble(OffFrameMs);
                var temp = _view.ReadDouble(OffCpuTemp);
                var gtemp = _view.ReadDouble(OffGpuTemp);
                var cpwr = _view.ReadDouble(OffCpuPower);
                Thread.MemoryBarrier();
                if (_view.ReadInt32(OffSeq) != seq1)
                {
                    Thread.SpinWait(20);
                    continue;
                }
                var sameTarget = samplePid == ReadTargetPid();
                frameGenerationDetected = sameTarget && generated;
                fps = sameTarget ? f : 0;
                originalFps = sameTarget && double.IsFinite(original) && original > 0 ? original : double.NaN;
                frameMs = sameTarget ? ms : 0;
                cpuTemp = temp;
                gpuTemp = gtemp;
                cpuPower = cpwr;
                history = sameTarget ? values : [];
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _view.Dispose(); } catch { }
        try { _mmf.Dispose(); } catch { }
    }
}
