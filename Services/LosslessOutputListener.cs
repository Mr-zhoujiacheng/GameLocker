using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace GameLocker.Services;

/// <summary>监听目标进程的实际显示时长；Lossless Scaling 仅接受独立显示链。</summary>
internal sealed class LosslessOutputListener : IDisposable
{
    private const int MaxSamples = 2000;
    private static readonly string Executable = Path.Combine(AppContext.BaseDirectory, "PresentMon.exe");
    private readonly string _sessionName = $"GameLocker-Lossless-{Environment.ProcessId}";
    private readonly object _gate = new();
    private readonly Dictionary<(int Pid, ulong Chain), Queue<Sample>> _chains = new();
    private readonly CancellationTokenSource _stop = new();
    private Process? _process;
    private Task? _stdoutTask;
    private Task? _stderrTask;
    private bool _startAttempted;
    private bool _ownsSession;
    private bool _disposed;
    private int[]? _columns;
    private int _qpcColumn = -1;
    private readonly Queue<(ulong Chain, long Qpc)> _starts = new();
    private long _targetSince, _lastRead, _utcAnchor;
    private string? _lastError;

    private int _targetPid;
    private int _outputPid;
    private long _outputRows, _validOutputRows;
    private string _lastOutputRow = "";

    internal bool Running { get { lock (_gate) return _process is { HasExited: false }; } }

    // 导出摘要不能包含进程名、命令行或原始 CSV。
    internal string Summary
    {
        get
        {
            lock (_gate)
            {
                var state = _process is null ? "missing" : !_process.HasExited ? "running" : $"exit({_process.ExitCode})";
                return $"pm={state} csv={_columns != null} qpc={_qpcColumn >= 0} starts={_starts.Count} rows={_outputRows}/{_validOutputRows} error={_lastError != null}";
            }
        }
    }

    internal string Diagnostics
    {
        get
        {
            lock (_gate)
                return $"running={_process is not null && !_process.HasExited} header={_columns is not null} rows={_outputRows} valid={_validOutputRows} chains={_chains.Count(p => p.Key.Pid == _outputPid)} detail={string.Join(";", _chains.Where(p => p.Key.Pid == _outputPid).Select(p => $"{p.Key.Chain:X}:n={p.Value.Count},fg={p.Value.Count(s => s.Generated)},ms={p.Value.Sum(s => s.Interval):0.##}"))} last={_lastOutputRow} error={_lastError}";
        }
    }

    private readonly record struct Sample(long ReceivedAt, double Interval, bool Generated, bool Application, bool Repeated);

    internal static bool IsGeneratedFrameType(string frameType)
    {
        if (string.IsNullOrWhiteSpace(frameType)) return false;
        if (frameType.Equals("Application", StringComparison.OrdinalIgnoreCase)
            || frameType.Equals("Repeated", StringComparison.OrdinalIgnoreCase)
            || frameType.Equals("NotSet", StringComparison.OrdinalIgnoreCase)
            || frameType.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
            return false;
        return frameType.Contains("XeSS-FG", StringComparison.OrdinalIgnoreCase)
            || frameType.Contains("XeFG", StringComparison.OrdinalIgnoreCase)
            || frameType.Contains("AFMF", StringComparison.OrdinalIgnoreCase)
            || frameType.Contains("DLSS", StringComparison.OrdinalIgnoreCase)
            || frameType.Contains("FSR-FG", StringComparison.OrdinalIgnoreCase)
            || frameType.Contains("Generated", StringComparison.OrdinalIgnoreCase);
    }

    // 捕获会话只启动一次；前台切换只更新内存过滤条件，不能携带上个游戏的样本。
    internal void SetTargets(int targetPid, int outputPid)
    {
        lock (_gate)
        {
            if (_targetPid == targetPid && _outputPid == outputPid) return;
            if (_targetPid != targetPid)
            {
                _starts.Clear();
                _lastRead = _targetSince = Stopwatch.GetTimestamp();
                _utcAnchor = DateTime.UtcNow.ToFileTimeUtc();
            }
            _targetPid = targetPid;
            _outputPid = outputPid;
            _outputRows = _validOutputRows = 0;
            _lastOutputRow = "";
            _chains.Clear();
        }
    }

    internal bool HasGeneratedFrames(int pid)
    {
        lock (_gate)
        {
            if (_disposed || pid <= 0) return false;
            Prune(Stopwatch.GetTimestamp());
            return _chains.Any(pair => pair.Key.Pid == pid && pair.Value.Any(sample => sample.Generated));
        }
    }

    internal string? LastError
    {
        get { lock (_gate) return _lastError; }
    }

    // 构造不启动；即使子进程退出，重复调用也不会重新启动采集。
    internal bool Start()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            if (_startAttempted) return _process != null && !_process.HasExited;
            _startAttempted = true;
            var process = new Process
            {
                StartInfo = CreateStartInfo(
                    "--output_stdout", "--no_console_stats", "--v2_metrics", "--track_frame_type", "--qpc_time",
                    "--no_track_input", "--no_track_gpu", "--session_name", _sessionName,
                    "--stop_existing_session")
            };
            try
            {
                if (!process.Start())
                {
                    process.Dispose();
                    _lastError = "PresentMon 未能启动。";
                    return false;
                }
                _process = process;
                _ownsSession = true;
                _stdoutTask = Task.Run(() => ReadOutputAsync(process.StandardOutput));
                _stderrTask = Task.Run(() => ReadErrorsAsync(process.StandardError));
                return !process.HasExited;
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                if (_process == null) process.Dispose();
                return false;
            }
        }
    }

    private static ProcessStartInfo CreateStartInfo(params string[] arguments)
    {
        var info = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return info;
    }

    private async Task ReadOutputAsync(StreamReader reader)
    {
        try
        {
            while (await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false) is { } line)
                ConsumeLine(line);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            lock (_gate)
                if (!_disposed) _lastError = ex.Message;
        }
        finally
        {
            lock (_gate) { _chains.Clear(); _starts.Clear(); }
        }
    }

    private async Task ReadErrorsAsync(StreamReader reader)
    {
        try
        {
            while (await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                lock (_gate)
                    if (!_disposed) _lastError = line.Length > 2048 ? line[..2048] : line;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            lock (_gate)
                if (!_disposed) _lastError = ex.Message;
        }
    }

    internal void ConsumeLine(string line)
    {
        lock (_gate)
        {
            if (_disposed) return;
            var now = Stopwatch.GetTimestamp();
            Prune(now);
            var fields = SplitCsv(line);
            if (fields == null || fields.Count == 0) return;
            if (fields[0].Equals("Application", StringComparison.OrdinalIgnoreCase))
            {
                _starts.Clear();
                _qpcColumn = fields.FindIndex(value => value.Equals("CPUStartQPC", StringComparison.OrdinalIgnoreCase));
                string[] names = { "Application", "ProcessID", "SwapChainAddress", "FrameType",
                    "DisplayedTime", "PresentMode" };
                var columns = new int[names.Length];
                for (var i = 0; i < names.Length; i++)
                {
                    columns[i] = fields.FindIndex(value => value.Equals(names[i], StringComparison.OrdinalIgnoreCase));
                    if (columns[i] < 0)
                    {
                        _columns = null;
                        _chains.Clear();
                        _lastError = $"PresentMon CSV 缺少列：{names[i]}";
                        return;
                    }
                }
                _columns = columns;
                _chains.Clear();
                return;
            }
            if (_columns == null || _columns.Any(column => column >= fields.Count)) return;
            var c = _columns;
            if (!int.TryParse(fields[c[1]], NumberStyles.None, CultureInfo.InvariantCulture, out var pid)
                || pid <= 0 || (pid != _targetPid && pid != _outputPid)) return;
            if (pid == _outputPid)
            {
                _outputRows++;
                _lastOutputRow = $"app={fields[c[0]]} chain={fields[c[2]]} type={fields[c[3]]} displayed={fields[c[4]]} mode={fields[c[5]]}";
            }
            if (!TryParseChain(fields[c[2]], out var chain)) return;
            // CPUStartQPC 属于应用帧，独立于 DisplayedTime。没有显示时长也可恢复应用时间线。
            if (pid == _targetPid && _qpcColumn >= 0 && _qpcColumn < fields.Count
                && fields[c[3]] is "Application" or "Unknown" or "NotSet"
                && long.TryParse(fields[_qpcColumn], NumberStyles.None, CultureInfo.InvariantCulture, out var qpc)
                && qpc > _targetSince && qpc <= now && now - qpc <= 3 * Stopwatch.Frequency)
            {
                _starts.Enqueue((chain, qpc));
                if (_starts.Count > MaxSamples) _starts.Dequeue();
            }
            if (!double.TryParse(fields[c[4]], NumberStyles.Float, CultureInfo.InvariantCulture, out var interval)
                || !double.IsFinite(interval) || interval <= 0)
                return;
            var mode = fields[c[5]];
            // 只有 Lossless Scaling 的输出要求独立显示链；其他进程的桌面合成记录仍然有效。
            var lossless = pid == _outputPid
                && fields[c[0]].Equals("LosslessScaling.exe", StringComparison.OrdinalIgnoreCase);
            if (lossless && !mode.Contains("Independent Flip", StringComparison.OrdinalIgnoreCase)
                && !mode.Equals("Hardware: Legacy Flip", StringComparison.OrdinalIgnoreCase))
                return;

            if (pid == _outputPid) _validOutputRows++;
            var key = (pid, chain);
            if (!_chains.TryGetValue(key, out var samples))
                _chains[key] = samples = new Queue<Sample>();
            // PresentMon v2.x FrameType：识别 XeSS-FG / AFMF / DLSS-FG / FSR-FG 等生成帧；
            // Unknown / NotSet 不推测为生成帧，Repeated 单独标记以避免破坏原始帧统计。
            var frameType = fields[c[3]];
            var generated = IsGeneratedFrameType(frameType);
            var application = frameType.Equals("Application", StringComparison.OrdinalIgnoreCase);
            var repeated = frameType.Equals("Repeated", StringComparison.OrdinalIgnoreCase);
            samples.Enqueue(new Sample(now, interval, generated, application, repeated));
            while (samples.Count > MaxSamples) samples.Dequeue();
        }
    }

    internal double GetFps(int pid) => GetDisplayRates(pid).Actual;
    internal double GetApplicationFps(int pid) => GetDisplayRates(pid).Original;

    // 每批只交付一次。多个交换链无法判定归属时丢弃该批，不按到达时间或屏幕刷新率估算。
    internal (ulong Chain, long[] Times) DrainStarts(int pid)
    {
        lock (_gate)
        {
            if (_disposed || pid <= 0 || pid != _targetPid) return (0, []);
            Prune(Stopwatch.GetTimestamp());
            if (!_starts.TryPeek(out var first)) return (0, []);
            var ambiguous = _starts.Any(s => s.Chain != first.Chain);
            var times = new List<long>();
            foreach (var (_, qpc) in _starts)
            {
                if (qpc <= _lastRead) continue;
                _lastRead = qpc;
                if (!ambiguous) times.Add(_utcAnchor + Stopwatch.GetElapsedTime(_targetSince, qpc).Ticks);
            }
            return (first.Chain, times.ToArray());
        }
    }

    private (double Actual, double Original) GetDisplayRates(int pid)
    {
        lock (_gate)
        {
            if (_disposed) return (double.NaN, double.NaN);
            Prune(Stopwatch.GetTimestamp());
            var chains = _chains.Where(pair => pair.Key.Pid == pid)
                .Select(pair => pair.Value)
                .Where(samples => samples.Count >= 10 && samples.Sum(sample => sample.Interval) >= 500)
                .ToArray();
            // XeSS 标记是输出链的正向证据；计算时保留这条链的 Application 和生成帧，
            // 不能只计生成帧，也不能把辅助交换链混进来。
            var generatedChains = chains.Where(samples => samples.Any(sample => sample.Generated)).ToArray();
            var eligible = generatedChains.Length > 0 ? generatedChains : chains;
            Queue<Sample>? onlyChain = eligible.Length == 1 ? eligible[0] : null;
            if (onlyChain == null) return (double.NaN, double.NaN);
            // 两项使用同一显示时间窗口：总显示帧/时长为实际帧，Application 帧/时长为原始帧。
            // 允许链中夹杂 VSync/帧同步产生的 Repeated 帧，不再因单帧 Repeated 清空原始帧率。
            var duration = onlyChain.Sum(sample => sample.Interval);
            var actual = 1000.0 * onlyChain.Count / duration;
            var appCount = onlyChain.Count(sample => sample.Application);
            var original = onlyChain.Any(sample => sample.Generated)
                && appCount > 0
                && onlyChain.All(sample => sample.Generated || sample.Application || sample.Repeated)
                ? 1000.0 * appCount / duration : double.NaN;
            return (actual, original);
        }
    }

    private void Prune(long now)
    {
        while (_starts.TryPeek(out var start) && now - start.Qpc > 3 * Stopwatch.Frequency)
            _starts.Dequeue();
        List<(int Pid, ulong Chain)>? expired = null;
        foreach (var pair in _chains)
        {
            var samples = pair.Value;
            while (samples.Count > 0 && now - samples.Peek().ReceivedAt > Stopwatch.Frequency)
                samples.Dequeue();
            if (samples.Count == 0) (expired ??= new()).Add(pair.Key);
        }
        if (expired != null)
            foreach (var key in expired) _chains.Remove(key);
    }

    private static bool TryParseChain(string text, out ulong chain)
    {
        var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return ulong.TryParse(hex ? text[2..] : text,
            hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
            CultureInfo.InvariantCulture, out chain);
    }

    // PresentMon 每条记录占一行；支持引号字段、字段内逗号以及双引号转义。
    private static List<string>? SplitCsv(string line)
    {
        var result = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '"')
            {
                if (quoted && i + 1 < line.Length && line[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else quoted = !quoted;
            }
            else if (ch == ',' && !quoted)
            {
                result.Add(field.ToString().Trim().TrimStart('\uFEFF'));
                field.Clear();
            }
            else field.Append(ch);
        }
        if (quoted) return null;
        result.Add(field.ToString().Trim().TrimStart('\uFEFF'));
        return result;
    }

    public void Dispose()
    {
        Process? process;
        Task[] readers;
        bool ownsSession;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            process = _process;
            _process = null;
            ownsSession = _ownsSession;
            _ownsSession = false;
            readers = new[] { _stdoutTask, _stderrTask }.OfType<Task>().ToArray();
            _chains.Clear();
        }
        _stop.Cancel();
        if (process != null)
        {
            StopProcess(process);
            process.Dispose();
        }
        try { Task.WaitAll(readers, 1000); }
        catch (AggregateException) { }
        // 不等待仍可能读取 Token 的任务结束就释放 CTS 会产生竞态。
        if (readers.All(task => task.IsCompleted)) _stop.Dispose();
        else _ = Task.WhenAll(readers).ContinueWith(_ => _stop.Dispose(), TaskScheduler.Default);
        if (ownsSession) TerminateSession();
    }

    private void TerminateSession()
    {
        try
        {
            using var terminator = new Process
            {
                StartInfo = CreateStartInfo("--session_name", _sessionName, "--terminate_existing_session")
            };
            if (!terminator.Start()) return;
            // 同时排空两个管道，避免退出命令被重定向缓冲区阻塞。
            var stdout = terminator.StandardOutput.ReadToEndAsync();
            var stderr = terminator.StandardError.ReadToEndAsync();
            if (!terminator.WaitForExit(1500)) StopProcess(terminator);
            _ = Task.WhenAll(stdout, stderr).ContinueWith(task => { _ = task.Exception; },
                TaskContinuationOptions.OnlyOnFaulted);
        }
        catch (Exception ex)
        {
            lock (_gate) _lastError = ex.Message;
        }
    }

    private static void StopProcess(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            process.WaitForExit(1500);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
