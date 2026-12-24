using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace GameLocker.Services;

internal static class CpuPowerService
{
    public sealed record Limit(string Name, double Watts, double Minimum, double Maximum, bool Writable);
    public sealed record State(bool Supported, bool Enabled, string Message, Limit[] Limits);
    public sealed record Result(bool Ok, string Message);

    private sealed record Request(string Command, int Index = 0, double Watts = 0);
    private sealed record Response(State? State, Result Result);
    private const int TimeoutMilliseconds = 8000;
    private const int InitialReadTimeoutMilliseconds = 105000;
    private const int MaximumLineLength = 65536;
    private const string DisabledMessage = "点击设备功耗启用并授权";
    private const string LogonTaskName = "GameLocker CPU Power AutoApply";
    private static readonly object Gate = new();
    private static NamedPipeServerStream? _pipe;
    private static StreamReader? _reader;
    private static Stream? _writer;
    private static Process? _helper;
    private static State? _enableFailure;
    private static readonly object CacheGate = new();
    private static State _cached = new(false, false, DisabledMessage, []);

    /// <summary>上一次读取并缓存的 CPU 功耗状态（线程安全；磁贴绘制只读缓存，避免反复走命名管道）</summary>
    public static State Cached
    {
        get { lock (CacheGate) return _cached; }
    }

    /// <summary>当前是否已连上提权助手（连接存活时才能直接写回硬件）</summary>
    public static bool Active
    {
        get { lock (Gate) return _pipe is not null; }
    }

    /// <summary>保存过功耗目标且处于接管状态：磁贴/面板按"已启用"展示，实际写入由登录计划任务完成</summary>
    public static bool TakeoverActive =>
        SettingsService.Current.CpuPowerTakeover && SettingsService.Current.CpuPowerPl1 > 0;

    /// <summary>启动时恢复接管展示，并触发一次登录任务静默写回（任务本身是管理员权限，不弹 UAC）</summary>
    public static void ResumeSavedTakeover()
    {
        if (SavedTakeoverState() is not { } state) return;
        SetCached(state);
        TriggerLogonTask();
    }

    /// <summary>没有提权助手时，用保存的目标合成一份"已接管"状态（范围取首次接管时记录的固件上限）</summary>
    private static State? SavedTakeoverState()
    {
        var s = SettingsService.Current;
        if (s.CpuPowerPl1 <= 0 || !s.CpuPowerTakeover) return null;
        var claw = MsiClawPower.DetectCurrentModel();
        var pl1 = s.CpuPowerPl1;
        var pl2 = s.CpuPowerPl2 > 0 ? s.CpuPowerPl2 : pl1;
        var fppt = s.CpuPowerFppt > 0 ? s.CpuPowerFppt : pl2;
        Limit Make(string name, int watts, int minWatts, int firmwareMax) => new(
            name, watts, Math.Min(watts, minWatts), Math.Max(watts, firmwareMax), true);
        var pl1Min = claw is { IsAmd: false } ? claw.MinPl1 : 5;
        var pl2Min = claw is { IsAmd: false } ? claw.MinPl2 : 5;
        var pl1Max = Math.Max(Math.Max(s.CpuPowerOriginalPl1, pl1), claw is { IsAmd: false } ? claw.MaxPl1 : 0);
        var pl2Max = Math.Max(Math.Max(s.CpuPowerOriginalPl2, pl2), claw is { IsAmd: false } ? claw.MaxPl2 : 0);
        var limits = new List<Limit>
        {
            Make("PL1 / 持续", pl1, pl1Min, pl1Max),
            Make("PL2 / 短时", pl2, pl2Min, pl2Max)
        };
        if (s.CpuPowerFppt > 0)
        {
            var fpptMax = Math.Max(Math.Max(s.CpuPowerOriginalFppt, pl2Max), fppt);
            limits.Add(Make("FPPT / 峰值", fppt, 5, fpptMax));
        }
        return new State(true, true, "已按保存值自动接管（调节时会再授权一次）", limits.ToArray());
    }

    private static void SetCached(State state)
    {
        lock (CacheGate) _cached = state;
    }

    /// <summary>后台刷新缓存（内部 Task.Run，不阻塞 UI 线程）</summary>
    public static async Task<State> RefreshCacheAsync()
    {
        var state = await Task.Run(Read).ConfigureAwait(false);
        SetCached(state);
        return state;
    }

    public static State Read()
    {
        lock (Gate)
        {
            if (_pipe is null)
            {
                var state = _enableFailure ?? SavedTakeoverState() ?? new State(false, false, DisabledMessage, []);
                SetCached(state);
                return state;
            }
            try
            {
                var response = Exchange(new("read"));
                var state = response.State ?? new State(false, true, response.Result.Message, []);
                SetCached(state);
                return state;
            }
            catch (Exception ex)
            {
                CloseSession();
                var failed = new State(false, false, "读取 CPU 功耗失败：" + ErrorMessage(ex), []);
                SetCached(failed);
                return failed;
            }
        }
    }

    public static Result Enable()
    {
        lock (Gate)
        {
            if (_pipe is not null) return new(true, "CPU 功耗助手已连接");
            if (_helper is { HasExited: false }) return new(false, "此前功耗助手尚在恢复 / 退出，暂不能重新接管");
            _helper?.Dispose();
            _helper = null;
            try
            {
                string executable = Environment.ProcessPath
                    ?? throw new InvalidOperationException("无法确定当前程序路径");
                string pipeName = "GameLocker.CpuPower." + Guid.NewGuid().ToString("N");
                _pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
                _helper = Process.Start(new ProcessStartInfo(executable)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    Arguments = "--cpu-power-helper " + Environment.ProcessId.ToString(CultureInfo.InvariantCulture)
                        + " " + pipeName,
                    WorkingDirectory = AppContext.BaseDirectory
                }) ?? throw new InvalidOperationException("无法启动 CPU 功耗助手");
                using var timeout = new CancellationTokenSource(TimeoutMilliseconds);
                _pipe.WaitForConnectionAsync(timeout.Token).GetAwaiter().GetResult();
                if (!GetNamedPipeClientProcessId(_pipe.SafePipeHandle, out uint clientPid))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                if (clientPid != (uint)_helper.Id)
                    throw new IOException("CPU 功耗管道连接的不是已授权助手");
                _reader = CreateReader(_pipe);
                _writer = _pipe;
                var response = Exchange(new("read"), InitialReadTimeoutMilliseconds);
                var state = response.State;
                if (!response.Result.Ok || state is { Supported: false })
                {
                    string message = state?.Message ?? response.Result.Message;
                    CloseSession();
                    DebugLog.Write("[功耗] 启用失败：" + message);
                    _enableFailure = new State(false, false, message, []);
                    SetCached(_enableFailure);
                    return new(false, message);
                }
                if (state is null) throw new IOException("CPU 功耗助手未返回设备状态");
                _enableFailure = null;
                SetCached(state);
                // 首次成功接管后记住状态：之后每次启动自动恢复，不再要求点击启用
                if (!SettingsService.Current.CpuPowerTakeover)
                    SettingsService.Update(s => s.CpuPowerTakeover = true);
                // 每次成功连上硬件后都同步记录固件真实上限（包含 AMD FPPT），防止旧配置缺少原始上限
                if (state.Limits.Length > 0 && state.Limits[0].Watts >= 1)
                    CpuPowerAutoApply.RememberOriginals(state);
                // 只开了开关、还没拖过滑块时也要把当前限制存成目标，
                // 否则重启后 Settings 里 Pl1=0，会被当成“未接管”又提示点击启用
                if (SettingsService.Current.CpuPowerPl1 <= 0 && state.Limits.Length > 0
                    && state.Limits[0].Watts >= 1)
                {
                    var pl1 = (int)Math.Round(state.Limits[0].Watts);
                    var pl2 = state.Limits.Length > 1 ? (int)Math.Round(state.Limits[1].Watts) : 0;
                    var fppt = state.Limits.Length > 2 ? (int)Math.Round(state.Limits[2].Watts) : 0;
                    SettingsService.Update(s =>
                    {
                        s.CpuPowerPl1 = pl1;
                        s.CpuPowerPl2 = pl2;
                        s.CpuPowerFppt = fppt;
                    });
                }
                // 授权成功即注册登录任务：不依赖后续保存动作，避免会话断开后提示“未注册”
                try
                {
                    var task = Exchange(new("task")).Result;
                    DebugLog.Write("[功耗] 授权后注册登录任务：" + task.Message);
                }
                catch (Exception ex)
                {
                    DebugLog.Write("[功耗] 授权后注册登录任务失败：" + ErrorMessage(ex));
                }
                return new(true, state.Message);
            }
            catch (Exception ex)
            {
                CloseSession();
                if (ex is Win32Exception { NativeErrorCode: 1223 })
                    return new(false, "已取消管理员授权，CPU 功耗未启用");
                return new(false, "启用 CPU 功耗失败：" + ErrorMessage(ex));
            }
        }
    }

    public static Result Apply(int index, double watts)
    {
        lock (Gate)
        {
            // 已保存目标但助手没连上（例如重启后）：调节动作本身即授权意图，这里再拉起一次助手
            if (_pipe is null && TakeoverActive)
            {
                var enabled = Enable();
                if (!enabled.Ok) return enabled;
            }
            if (_pipe is null) return new(false, DisabledMessage);
            if (index < 0 || !double.IsFinite(watts)) return new(false, "功耗索引或瓦数无效");
            try { return Exchange(new("set", index, watts)).Result; }
            catch (Exception ex)
            {
                CloseSession();
                return new(false, "设置 CPU 功耗失败，结果未确认，助手将尝试恢复：" + ErrorMessage(ex));
            }
        }
    }

    /// <summary>注册/更新登录时静默写回已保存功耗的计划任务（助手此时已是管理员权限，无需再次 UAC）</summary>
    public static Result EnsureAutoApplyTask()
    {
        lock (Gate)
        {
            // 助手会话已断开但任务已存在：直接视为已注册，不再弹 UAC
            if (_pipe is null && TaskExists()) return new(true, "开机自动恢复任务已存在");
            // 有保存目标但助手没连上（例如刚重启）：先重新授权助手，再注册任务
            if (_pipe is null && TakeoverActive)
            {
                var enabled = Enable();
                if (!enabled.Ok) return enabled;
            }
            if (_pipe is null) return new(false, DisabledMessage);
            try
            {
                var result = Exchange(new("task")).Result;
                DebugLog.Write("[功耗] 注册登录任务：" + result.Message);
                return result;
            }
            catch (Exception ex)
            {
                CloseSession();
                return new(false, "注册开机自动恢复失败：" + ErrorMessage(ex));
            }
        }
    }

    /// <summary>查询登录计划任务是否已存在（助手断开时避免重复要求授权）。</summary>
    private static bool TaskExists()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("schtasks.exe", "/Query /TN \"" + LogonTaskName + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (process is null) return false;
            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            return process.WaitForExit(4000) && process.ExitCode == 0
                && !output.Contains("无法找到", StringComparison.Ordinal)
                && !output.Contains("cannot find", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            DebugLog.Write("[功耗] 查询登录任务失败：" + ErrorMessage(ex));
            return false;
        }
    }

    public static Result Disable()
    {
        lock (Gate)
        {
            var hadSavedTarget = SettingsService.Current.CpuPowerTakeover;
            // 先保存关闭门控：即使之后无法删除提权任务，也不再按旧目标写回。
            bool savedGate;
            try
            {
                SettingsService.Update(ClearSavedTakeover);
                savedGate = SettingsService.ReadSavedSettings() is not { CpuPowerTakeover: true };
            }
            catch (Exception ex)
            {
                savedGate = false;
                DebugLog.Write("[功耗] 保存关闭标记失败：" + ErrorMessage(ex));
            }
            _enableFailure = null;
            SetCached(new State(false, false, DisabledMessage, []));

            var taskRemoved = false;
            Result restore = new(true, hadSavedTarget ? "已关闭自动接管，硬件限制重启后恢复" : "CPU 功耗未启用");
            if (_pipe is not null)
            {
                try
                {
                    if (savedGate) taskRemoved = Exchange(new("delete-task")).Result.Ok;
                    restore = Exchange(new("restore")).Result;
                }
                catch (Exception ex)
                {
                    restore = new(false, "恢复 CPU 功耗未获确认：" + ErrorMessage(ex));
                }
                finally { CloseSession(); }
            }
            if (savedGate && !taskRemoved) taskRemoved = DeleteAutoApplyTask();
            var message = restore.Ok ? restore.Message : "已关闭并清除自动目标；" + restore.Message;
            if (!savedGate)
                return new(false, "关闭目标未能持久保存；未删除登录恢复任务以避免误失去原接管，" + message);
            if (!taskRemoved)
                message += "；无法确认登录恢复任务已删除，保留的任务会检查关闭标记";
            return new(restore.Ok, message);
        }
    }

    /// <summary>执行包含命名管道和计划任务进程的关闭事务；可由 UI await，不阻塞 Dispatcher。</summary>
    public static Task<Result> DisableAsync() => Task.Run(Disable);

    private static bool DeleteAutoApplyTask()
    {
        try
        {
            // 固定名称，不能用查询失败推断任务不存在（也可能是权限不足）。
            // 直接使用任务计划程序 COM 删除，按 HRESULT 区分已不存在和无权限。
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type is null) return false;
            dynamic service = Activator.CreateInstance(type)!;
            service.Connect();
            dynamic folder = service.GetFolder("\\");
            folder.DeleteTask(LogonTaskName, 0);
            return true;
        }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x8004130F)
            || ex.HResult == unchecked((int)0x80070002))
        {
            return true;
        }
        catch (Exception ex)
        {
            DebugLog.Write("[功耗] 删除登录恢复任务失败：" + ErrorMessage(ex));
            return false;
        }
    }

    private static void ClearSavedTakeover(GameLocker.Models.AppSettings settings)
    {
        settings.CpuPowerTakeover = false;
        settings.CpuPowerPl1 = 0;
        settings.CpuPowerPl2 = 0;
        settings.CpuPowerFppt = 0;
        foreach (var profile in new[] { settings.SharedProfile, settings.AcProfile, settings.BatteryProfile })
        {
            profile.CpuPowerEnabled = false;
            profile.CpuPowerPl1 = 0;
            profile.CpuPowerPl2 = 0;
            profile.CpuPowerFppt = 0;
        }
    }

    /// <summary>程序启动时触发登录计划任务，把已保存的功耗立即写回硬件（任务本身是管理员权限，不弹 UAC）。
    /// 正常情况下登录任务已经写过一次，这里只是兜底重开程序后的场景。</summary>
    public static void TriggerLogonTask()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("schtasks.exe", "/Run /TN \"" + LogonTaskName + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (process is null) return;
            process.WaitForExit(5000);
            if (!process.HasExited)
            {
                DebugLog.Write("[功耗] 触发登录任务未在 5 秒内退出");
                return;
            }
            DebugLog.Write($"[功耗] 触发登录任务退出码={process.ExitCode} "
                + (process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd()).Trim());
        }
        catch (Exception ex) { DebugLog.Write("[功耗] 触发登录写回任务失败：" + ErrorMessage(ex)); }
    }

    /// <summary>退出程序：有已保存的功耗目标时保留硬件设置（否则关掉程序就恢复默认），
    /// 没有保存目标时按原有安全语义恢复接管前的值。</summary>
    public static void Shutdown()
    {
        lock (Gate)
        {
            if (_pipe is null) return;
            try { Exchange(new(SettingsService.Current.CpuPowerTakeover && SettingsService.Current.CpuPowerPl1 > 0 ? "keep" : "restore")); }
            catch (Exception) { /* 管道已断：助手会自行恢复 */ }
            finally { CloseSession(); }
        }
    }

    /// <summary>异步等待助手完成 keep/restore 及进程退出；不得在 UI Dispatcher 同步等待。</summary>
    public static Task ShutdownAsync() => Task.Run(Shutdown);

    private static Response Exchange(Request request, int responseTimeoutMilliseconds = TimeoutMilliseconds)
    {
        using var timeout = new CancellationTokenSource(responseTimeoutMilliseconds);
        WriteLineAsync(_writer!, request, timeout.Token).GetAwaiter().GetResult();
        string line = ReadLineAsync(_reader!, timeout.Token, allowIdle: true).GetAwaiter().GetResult();
        var response = JsonSerializer.Deserialize<Response>(line)
            ?? throw new IOException("CPU 功耗助手返回了空响应");
        if (response.Result is null) throw new IOException("CPU 功耗助手响应格式无效");
        return response;
    }

    private static void CloseSession()
    {
        // Closing the pipe, rather than killing the helper, lets its finally restore the hardware.
        _pipe?.Dispose();
        _pipe = null;
        _reader?.Dispose();
        _reader = null;
        _writer?.Dispose();
        _writer = null;
        // Keep the process handle so a new session cannot race the old helper's restoration.
        if (_helper is not null && _helper.WaitForExit(2000))
        {
            _helper.Dispose();
            _helper = null;
        }
    }

    public static void RunHelper(int parentPid, string pipeName)
        => RunHelperAsync(parentPid, pipeName).GetAwaiter().GetResult();

    private static async Task RunHelperAsync(int parentPid, string pipeName)
    {
        if (parentPid <= 0 || parentPid == Environment.ProcessId
            || !pipeName.StartsWith("GameLocker.CpuPower.", StringComparison.Ordinal)
            || !Guid.TryParseExact(pipeName["GameLocker.CpuPower.".Length..], "N", out _)) return;

        using var lifetime = new CancellationTokenSource();
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous, System.Security.Principal.TokenImpersonationLevel.Identification);
        Process? parent = null;
        CpuPowerBackend? backend = null;
        var backendGate = new object();
        System.Threading.Timer? driftTimer = null;
        StreamReader? reader = null;
        Stream? writer = null;
        Task? watch = null;
        bool restoreRequested = false;
        bool keepOnExit = false;
        try
        {
            parent = Process.GetProcessById(parentPid);
            // Retain the original process handle: a subsequently reused PID must not keep us alive.
            _ = parent.Handle;
            using (var self = Process.GetCurrentProcess())
            {
                if (parent.HasExited || parent.StartTime > self.StartTime)
                    throw new IOException("CPU 功耗助手的父进程已退出或无效");
            }
            watch = WatchParentAsync(parent, lifetime);
            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token))
            {
                connect.CancelAfter(TimeoutMilliseconds);
                await pipe.ConnectAsync(connect.Token).ConfigureAwait(false);
            }
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint serverPid))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (serverPid != (uint)parentPid) throw new IOException("CPU 功耗管道不属于父进程");
            using var focusAssist = ElevatedFocusAssist.StartServer(parentPid);
            reader = CreateReader(pipe);
            writer = pipe;
            // 先加载设置以同步 DebugLog.Enabled，避免初始化阶段的 [功耗/MSI] / [功耗/IPF] 日志漏记
            _ = SettingsService.Current;
            backend = new CpuPowerBackend(installDriverIfMissing: true, cancellationToken: lifetime.Token, oneShot: false);
            // 轻量漂移巡检：若 EC / 原厂软件 / Intel DTT 在后台重置功耗墙，每 15 秒校验并维持一次。
            driftTimer = new System.Threading.Timer(_ =>
            {
                if (lifetime.IsCancellationRequested) return;
                if (!Monitor.TryEnter(backendGate)) return;
                try { backend?.ReassertIfDrifted(); }
                catch { }
                finally { Monitor.Exit(backendGate); }
            }, null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
            while (!lifetime.IsCancellationRequested)
            {
                // Idle sessions stay connected; once a line starts it must complete within eight seconds.
                string line = await ReadLineAsync(reader, lifetime.Token, allowIdle: true).ConfigureAwait(false);
                lifetime.Token.ThrowIfCancellationRequested();
                Response response;
                try
                {
                    var request = JsonSerializer.Deserialize<Request>(line)
                        ?? throw new IOException("CPU 功耗请求为空");
                    switch (request.Command)
                    {
                        case "read":
                            lock (backendGate)
                                response = new(backend.Read(), new(true, "已读取 CPU 功耗"));
                            break;
                        case "set":
                            if (request.Index < 0 || !double.IsFinite(request.Watts))
                                throw new ArgumentException("功耗索引或瓦数无效");
                            lock (backendGate)
                                response = new(null, backend.Apply(request.Index, request.Watts));
                            break;
                        case "task":
                            response = new(null, InstallLogonTask());
                            break;
                        case "delete-task":
                            var deleted = DeleteAutoApplyTask();
                            response = new(null, new(deleted, deleted ? "已删除登录恢复任务" : "无法删除登录恢复任务"));
                            break;
                        case "keep":
                            // 用户已保存功耗目标：退出时保留硬件设置，不恢复接管前的值。
                            keepOnExit = true;
                            response = new(null, new(true, "已保留功耗设置"));
                            break;
                        case "restore":
                            Result restoreResult;
                            lock (backendGate)
                                restoreResult = backend.Restore();
                            if (restoreResult.Ok)
                            {
                                restoreRequested = true;
                                return;
                            }
                            response = new(null, restoreResult);
                            break;
                        default:
                            throw new IOException("不支持的 CPU 功耗命令");
                    }
                }
                catch (Exception ex) { response = new(null, new(false, ErrorMessage(ex))); }
                await SendResponseAsync(writer, response, lifetime.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            if (writer is not null && pipe.IsConnected && !lifetime.IsCancellationRequested)
            {
                try { await SendResponseAsync(writer, new(null, new(false, ErrorMessage(ex))), lifetime.Token).ConfigureAwait(false); }
                catch (Exception) { /* A closed pipe has no remaining recipient. */ }
            }
        }
        finally
        {
            driftTimer?.Dispose();
            Result restored = new(false, "CPU 功耗后端未初始化");
            lock (backendGate)
            {
                if (backend is not null)
                {
                    if (keepOnExit)
                    {
                        restored = new(true, "已保留功耗设置");
                        try { backend.Dispose(); }
                        catch (Exception ex) { restored = new(false, "释放后端失败：" + ErrorMessage(ex)); }
                    }
                    else
                    {
                        try { restored = backend.Restore(); }
                        catch (Exception ex) { restored = new(false, "恢复 CPU 功耗失败：" + ErrorMessage(ex)); }
                        finally
                        {
                            try { backend.Dispose(); }
                            catch (Exception ex) { restored = new(false, restored.Message + "；释放后端失败：" + ErrorMessage(ex)); }
                        }
                    }
                    backend = null;
                }
            }
            if (restoreRequested && writer is not null && pipe.IsConnected)
            {
                try { await SendResponseAsync(writer, new(null, restored), lifetime.Token).ConfigureAwait(false); }
                catch (Exception) { /* Restore has completed even if its acknowledgement cannot be delivered. */ }
            }
            lifetime.Cancel();
            if (watch is not null) await watch.ConfigureAwait(false);
            reader?.Dispose();
            writer?.Dispose();
            parent?.Dispose();
        }
    }

    /// <summary>以当前管理员助手身份注册“登录时静默写回功耗”的计划任务，之后开机不再弹 UAC。</summary>
    private static Result InstallLogonTask()
    {
        try
        {
            string executable = Environment.ProcessPath
                ?? throw new InvalidOperationException("无法确定当前程序路径");
            string arguments = "/Create /F /SC ONLOGON /RL HIGHEST /DELAY 0000:15 /TN \""
                + LogonTaskName + "\" /TR \"\\\"" + executable + "\\\" --apply-cpu-power\"";
            using var process = Process.Start(new ProcessStartInfo("schtasks.exe", arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }) ?? throw new InvalidOperationException("无法启动 schtasks");
            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            // 必须小于管道 8 秒超时，否则助手响应超时会被主进程当成断线
            if (!process.WaitForExit(5000))
            {
                try { process.Kill(); } catch { }
                return new(false, "注册开机自动恢复任务超时");
            }
            DebugLog.Write($"[功耗] schtasks 注册退出码={process.ExitCode} 输出={output.Trim()}");
            return process.ExitCode == 0
                ? new(true, "已注册登录时静默恢复功耗")
                : new(false, "注册开机自动恢复任务失败：" + output.Trim());
        }
        catch (Exception ex) { return new(false, "注册开机自动恢复任务失败：" + ErrorMessage(ex)); }
    }

    private static async Task WatchParentAsync(Process parent, CancellationTokenSource lifetime)
    {
        try
        {
            await parent.WaitForExitAsync(lifetime.Token).ConfigureAwait(false);
            lifetime.Cancel();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception) { lifetime.Cancel(); }
    }

    private static StreamReader CreateReader(Stream stream)
        => new(stream, new UTF8Encoding(false, true), false, 1024, leaveOpen: true);

    private static async Task WriteLineAsync<T>(Stream writer, T value, CancellationToken token)
    {
        string json = JsonSerializer.Serialize(value);
        if (json.Length > MaximumLineLength) throw new IOException("CPU 功耗消息过长");
        byte[] bytes = Encoding.UTF8.GetBytes(json + "\n");
        await writer.WriteAsync(bytes.AsMemory(), token).ConfigureAwait(false);
        await writer.FlushAsync(token).ConfigureAwait(false);
    }

    private static async Task SendResponseAsync(Stream writer, Response response, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeoutMilliseconds);
        await WriteLineAsync(writer, response, timeout.Token).ConfigureAwait(false);
    }

    private static async Task<string> ReadLineAsync(StreamReader reader, CancellationToken token, bool allowIdle = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (!allowIdle) timeout.CancelAfter(TimeoutMilliseconds);
        var line = new StringBuilder();
        var character = new char[1];
        while (true)
        {
            if (await reader.ReadAsync(character.AsMemory(), timeout.Token).ConfigureAwait(false) == 0)
                throw new EndOfStreamException("CPU 功耗管道已断开");
            if (allowIdle && line.Length == 0) timeout.CancelAfter(TimeoutMilliseconds);
            if (character[0] == '\n') return line.ToString();
            if (line.Length >= MaximumLineLength) throw new IOException("CPU 功耗消息过长");
            line.Append(character[0]);
        }
    }

    private static string ErrorMessage(Exception ex)
        => ex is OperationCanceledException ? "CPU 功耗通信超时或会话已结束" : ex.Message;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint clientProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint serverProcessId);
}
