using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameLocker.Services;

/// <summary>FrayxelHost.exe 启动参数快照。</summary>
public sealed record FrayxelProfile(
    string Quality,
    string Mode,
    int Multiplier,
    int TargetFps,
    bool Hdr,
    bool AllowTearing,
    bool CaptureCursor)
{
    public static string NormalizeQuality(string? q) => q?.Trim().ToLowerInvariant() switch
    {
        "standard" => "standard",
        "performance" => "performance",
        _ => "balanced"
    };

    public static string NormalizeMode(string? m) =>
        string.Equals(m?.Trim(), "adaptive", StringComparison.OrdinalIgnoreCase) ? "adaptive" : "fixed";

    public FrayxelProfile Normalized() => new(
        NormalizeQuality(Quality),
        NormalizeMode(Mode),
        Math.Clamp(Multiplier, 2, 6),
        Math.Clamp(TargetFps, 30, 240),
        Hdr,
        AllowTearing,
        CaptureCursor);
}

/// <summary>FrayxelHost.exe 写入的状态心跳快照。</summary>
public sealed record FrayxelHostStatus(
    [property: JsonPropertyName("pid")] int Pid,
    [property: JsonPropertyName("gamePid")] int GamePid,
    [property: JsonPropertyName("hwnd")] long Hwnd,
    [property: JsonPropertyName("stampMs")] long StampMs,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("active")] bool Active,
    [property: JsonPropertyName("paused")] bool Paused,
    [property: JsonPropertyName("hdrRequested")] bool HdrRequested,
    [property: JsonPropertyName("hdrActive")] bool HdrActive,
    [property: JsonPropertyName("quality")] string Quality,
    [property: JsonPropertyName("mode")] string Mode,
    [property: JsonPropertyName("multiplier")] int Multiplier,
    [property: JsonPropertyName("targetFps")] int TargetFps,
    [property: JsonPropertyName("width")] int Width,
    [property: JsonPropertyName("height")] int Height,
    [property: JsonPropertyName("sourceFps")] double SourceFps,
    [property: JsonPropertyName("outputFps")] double OutputFps,
    [property: JsonPropertyName("flowMs")] double FlowMs,
    [property: JsonPropertyName("fusionMs")] double FusionMs,
    [property: JsonPropertyName("sdkVersion")] string SdkVersion,
    [property: JsonPropertyName("error")] string Error)
{
    internal const long MaxAgeMs = 3500;

    internal bool IsFresh => Environment.TickCount64 - StampMs <= MaxAgeMs;
    internal bool IsScaling => Active && !Paused && string.Equals(State, "scaling", StringComparison.OrdinalIgnoreCase);
}

/// <summary>托管内置 FrayxelHost.exe 原生捕获与光流插帧宿主进程。</summary>
internal sealed class FrayxelHostService
{
    private const string ExeName = "FrayxelHost.exe";
    private const string SdkDllName = "frayxel_gpu.dll";
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(3);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _host;
    private EventWaitHandle? _stopEvent;
    private string? _statusPath;
    private string? _logPath;
    private long _launchedAt;
    private IntPtr _targetHwnd;
    private int _gamePid;

    internal static string? FindRuntimeDirectory()
    {
        var baseDir = AppContext.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(baseDir, "Resources", "Frayxel"),
            Path.Combine(baseDir, "Frayxel"),
            baseDir
        ];
        foreach (var dir in candidates)
        {
            if (IsRuntimePresent(dir))
                return Path.GetFullPath(dir);
        }
        return null;
    }

    internal static bool IsRuntimePresent(string? directory) =>
        !string.IsNullOrWhiteSpace(directory)
        && File.Exists(Path.Combine(directory, ExeName))
        && File.Exists(Path.Combine(directory, SdkDllName));

    internal bool IsRunning
    {
        get
        {
            var p = Volatile.Read(ref _host);
            try { return p is not null && !p.HasExited; }
            catch { return false; }
        }
    }

    internal int HostPid
    {
        get
        {
            var p = Volatile.Read(ref _host);
            try { return p is not null && !p.HasExited ? p.Id : 0; }
            catch { return 0; }
        }
    }

    internal IntPtr TargetHwnd => _targetHwnd;
    internal int GamePid => _gamePid;

    internal async Task<FrayxelHostStatus> StartAsync(IntPtr targetHwnd, FrayxelProfile profile,
        string? customSdkDllPath = null, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsRunning)
                throw new InvalidOperationException("FrayxelHost 进程已在运行。");

            var runtimeDir = FindRuntimeDirectory()
                ?? throw new FileNotFoundException("未找到内置 Frayxel 运行时文件（FrayxelHost.exe / frayxel_gpu.dll）。");

            if (targetHwnd == IntPtr.Zero || !IsWindow(targetHwnd) || !IsWindowVisible(targetHwnd) || IsIconic(targetHwnd))
                throw new ArgumentException("目标游戏窗口不可见或已最小化。", nameof(targetHwnd));

            var norm = profile.Normalized();
            var dataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GameLocker", "FrayxelHost");
            Directory.CreateDirectory(dataDir);

            var statusPath = Path.Combine(dataDir, "FrayxelHost.status.json");
            var logPath = Path.Combine(dataDir, "FrayxelHost.log");
            try { if (File.Exists(statusPath)) File.Delete(statusPath); } catch { }

            var stopName = $"Local\\GameLocker_FrayxelStop_{Environment.ProcessId}_{Guid.NewGuid():N}";
            var stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset, stopName);

            var psi = new ProcessStartInfo(Path.Combine(runtimeDir, ExeName))
            {
                WorkingDirectory = runtimeDir,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("--hwnd");
            psi.ArgumentList.Add(unchecked((ulong)targetHwnd.ToInt64()).ToString(CultureInfo.InvariantCulture));
            psi.ArgumentList.Add("--parent");
            psi.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            psi.ArgumentList.Add("--quality");
            psi.ArgumentList.Add(norm.Quality);
            psi.ArgumentList.Add("--mode");
            psi.ArgumentList.Add(norm.Mode);
            psi.ArgumentList.Add("--multiplier");
            psi.ArgumentList.Add(norm.Multiplier.ToString(CultureInfo.InvariantCulture));
            psi.ArgumentList.Add("--target-fps");
            psi.ArgumentList.Add(norm.TargetFps.ToString(CultureInfo.InvariantCulture));
            psi.ArgumentList.Add("--hdr");
            psi.ArgumentList.Add(norm.Hdr ? "1" : "0");
            psi.ArgumentList.Add("--tearing");
            psi.ArgumentList.Add(norm.AllowTearing ? "1" : "0");
            psi.ArgumentList.Add("--cursor");
            psi.ArgumentList.Add(norm.CaptureCursor ? "1" : "0");
            psi.ArgumentList.Add("--status");
            psi.ArgumentList.Add(statusPath);
            psi.ArgumentList.Add("--log");
            psi.ArgumentList.Add(logPath);
            psi.ArgumentList.Add("--stop-event");
            psi.ArgumentList.Add(stopName);
            if (!string.IsNullOrWhiteSpace(customSdkDllPath) && File.Exists(customSdkDllPath))
            {
                psi.ArgumentList.Add("--sdk-dll");
                psi.ArgumentList.Add(customSdkDllPath);
            }

            GetWindowThreadProcessId(targetHwnd, out var gamePid);
            _launchedAt = Environment.TickCount64;
            _statusPath = statusPath;
            _logPath = logPath;
            _stopEvent = stopEvent;
            _targetHwnd = targetHwnd;
            _gamePid = (int)gamePid;

            var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 FrayxelHost.exe。");
            Volatile.Write(ref _host, proc);

            try
            {
                var sw = Stopwatch.StartNew();
                while (sw.Elapsed < ReadyTimeout)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var st = ReadStatusCore(statusPath, proc.Id, _launchedAt);
                    if (st is not null)
                    {
                        if (string.Equals(st.State, "error", StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException(string.IsNullOrWhiteSpace(st.Error) ? "FrayxelHost 初始化失败。" : st.Error);
                        if (st.Active || string.Equals(st.State, "warmup", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(st.State, "scaling", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(st.State, "paused", StringComparison.OrdinalIgnoreCase))
                        {
                            return st;
                        }
                    }
                    if (proc.HasExited)
                    {
                        var err = st?.Error;
                        throw new InvalidOperationException(string.IsNullOrWhiteSpace(err)
                            ? $"FrayxelHost 启动后异常退出（退出码 {proc.ExitCode}）。"
                            : err);
                    }
                    await Task.Delay(120, cancellationToken).ConfigureAwait(false);
                }
                throw new TimeoutException("等待 FrayxelHost 初始化超时。");
            }
            catch
            {
                await StopOwnedLockedAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    internal FrayxelHostStatus? ReadStatus()
    {
        var proc = Volatile.Read(ref _host);
        var path = _statusPath;
        if (proc is null || string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            if (proc.HasExited) return null;
            return ReadStatusCore(path, proc.Id, _launchedAt);
        }
        catch { return null; }
    }

    internal async Task StopAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { await StopOwnedLockedAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private async Task StopOwnedLockedAsync()
    {
        var proc = Interlocked.Exchange(ref _host, null);
        var stopEvt = Interlocked.Exchange(ref _stopEvent, null);
        _targetHwnd = IntPtr.Zero;
        _gamePid = 0;

        try
        {
            if (stopEvt is not null)
            {
                try { stopEvt.Set(); } catch { }
            }
            if (proc is not null)
            {
                try
                {
                    if (!proc.HasExited)
                    {
                        using var cts = new CancellationTokenSource(StopTimeout);
                        try { await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
                        catch (OperationCanceledException) { }
                    }
                    if (!proc.HasExited)
                    {
                        proc.Kill(entireProcessTree: true);
                        await proc.WaitForExitAsync().ConfigureAwait(false);
                    }
                }
                catch { }
                finally { proc.Dispose(); }
            }
        }
        finally
        {
            stopEvt?.Dispose();
        }
    }

    private static FrayxelHostStatus? ReadStatusCore(string path, int expectedPid, long launchedAt)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var st = JsonSerializer.Deserialize<FrayxelHostStatus>(fs, JsonOpts);
            if (st is null) return null;
            if (st.Pid != expectedPid) return null;
            if (st.StampMs + 500 < launchedAt) return null;
            return st;
        }
        catch
        {
            return null;
        }
    }

    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
