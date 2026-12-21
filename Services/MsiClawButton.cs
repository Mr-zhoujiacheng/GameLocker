using Microsoft.Win32;
using System.Management;

namespace GameLocker.Services;

/// <summary>Claw 7 / 8 AI+ 左侧 MSI Center M 键与右侧快捷按键。固件上报的是单次 WMI 事件。</summary>
internal sealed class MsiClawButton(Action pressed, Action? rightPressed = null, Action? rightLongPressed = null) : IDisposable
{
    internal enum State { Off, Connecting, Listening, Denied, Missing, Interrupted, Failed, Restoring, RestoreFailed }
    internal static readonly bool Supported = DetectDevice();
    private readonly object _gate = new();
    private CancellationTokenSource? _session;
    private volatile State _state;
    internal State Status => _state;

    internal static bool MatchesDevice(string maker, string model, string board, string cpu)
    {
        static string Compact(string value) => string.Concat(value.Where(char.IsLetterOrDigit)).ToUpperInvariant();
        var vendor = Compact(maker);
        var product = Compact(model);
        var msi = vendor.StartsWith("MICROSTAR", StringComparison.Ordinal) || vendor == "MSI";
        return msi && Compact(cpu).Contains("258V", StringComparison.Ordinal) &&
            ((product.Contains("CLAW7AI") || product.Contains("CLAW8AI")) && product.Contains("A2VM")
                || Compact(board) is "MS1T42" or "MS1T52");
    }

    private static bool DetectDevice()
    {
        try
        {
            using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            using var cpu = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return MatchesDevice(bios?.GetValue("SystemManufacturer") as string ?? "",
                bios?.GetValue("SystemProductName") as string ?? "",
                bios?.GetValue("BaseBoardProduct") as string ?? "",
                cpu?.GetValue("ProcessorNameString") as string ?? "");
        }
        catch { return false; }
    }

    internal sealed class PressFilter
    {
        private long _last = -1000;

        internal bool Accept(uint code, long now)
        {
            // MSIEvt 高位可能有其他标志。0x58 是右侧快捷设置，左键只匹配 0x29。
            if ((code & 0xff) != 0x29) return false;
            lock (this)
            {
                if (now - _last < 300) return false;
                _last = now;
                return true;
            }
        }
    }

    internal sealed class RightPressFilter
    {
        private long _last = -1000;

        internal bool Accept(uint code, long now)
        {
            if ((code & 0xff) != 0x58) return false;
            lock (this)
            {
                if (now - _last < 300) return false;
                _last = now;
                return true;
            }
        }
    }

    internal sealed class RightLongPressFilter
    {
        private long _last = -1000;

        internal bool Accept(uint code, long now)
        {
            // 0x2A 是右侧快捷设置键长按（CLAW_KEY_QUICK_LONG）。
            if ((code & 0xff) != 0x2A) return false;
            lock (this)
            {
                if (now - _last < 300) return false;
                _last = now;
                return true;
            }
        }
    }

    // WMI 的启停不阻塞消息泵。
    internal void SetEnabled(bool enabled)
    {
        lock (_gate)
        {
            if (enabled == (_session is not null)) return;
            if (!enabled)
            {
                _session?.Cancel();
                _session = null;
                _state = State.Off;
                return;
            }
            var session = new CancellationTokenSource();
            _session = session;
            _state = State.Connecting;
            _ = Task.Run(() => ListenAsync(session));
        }
    }

    private async Task ListenAsync(CancellationTokenSource session)
    {
        var token = session.Token;
        var filter = new PressFilter();
        var rightFilter = new RightPressFilter();
        var rightLongFilter = new RightLongPressFilter();
        void Report(State state)
        {
            lock (_gate)
            {
                if (session != _session) return;
                _state = state;
            }
            DebugLog.Write($"[Claw 键] {state}");
        }
        while (!token.IsCancellationRequested)
        {
            try
            {
                var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var watcher = new ManagementEventWatcher(@"\\.\root\WMI", "SELECT * FROM MSI_Event");
                watcher.Stopped += (_, _) => stopped.TrySetResult();
                watcher.EventArrived += (_, e) =>
                {
                    try
                    {
                        if (!token.IsCancellationRequested && e.NewEvent["MSIEvt"] is { } value)
                        {
                            var code = Convert.ToUInt32(value);
                            var now = Environment.TickCount64;
                            if (filter.Accept(code, now)) pressed();
                            else if (rightPressed is not null && rightFilter.Accept(code, now)) rightPressed();
                            else if (rightLongPressed is not null && rightLongFilter.Accept(code, now)) rightLongPressed();
                        }
                    }
                    catch (Exception ex) { DebugLog.Write("[Claw 键] 读取事件失败 " + ex.Message); }
                };
                watcher.Start();
                Report(State.Listening);
                await stopped.Task.WaitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) return;
                DebugLog.Write($"[Claw 键] 订阅失败 0x{ex.HResult:X8} {ex.Message}");
                if (ex is UnauthorizedAccessException or ManagementException { ErrorCode: ManagementStatus.AccessDenied }
                    || ex.HResult is unchecked((int)0x80041003) or unchecked((int)0x80070005))
                {
                    Report(State.Denied);
                    return;
                }
                if (ex is ManagementException { ErrorCode: ManagementStatus.InvalidClass or ManagementStatus.InvalidNamespace
                    or ManagementStatus.InvalidQuery })
                {
                    Report(State.Missing);
                    return;
                }
            }
            Report(State.Interrupted);
            try { await Task.Delay(5000, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private static string SignalName(int parent) => $@"Local\GameLocker.ClawKey.{parent}";
    private static string RightSignalName(int parent) => $@"Local\GameLocker.ClawRightKey.{parent}";
    private static string RightLongSignalName(int parent) => $@"Local\GameLocker.ClawRightLongKey.{parent}";

    // 接管助手传递左侧按键的按下信号。
    internal static void NotifyParent(int parent)
    {
        using var signal = EventWaitHandle.OpenExisting(SignalName(parent));
        signal.Set();
    }

    // 接管助手传递右侧按键（0x58）的按下信号；旧版或未监听右侧时静默忽略。
    internal static void NotifyParentRight(int parent)
    {
        try
        {
            using var signal = EventWaitHandle.OpenExisting(RightSignalName(parent));
            signal.Set();
        }
        catch (WaitHandleCannotBeOpenedException) { }
        catch (Exception ex) { DebugLog.Write("[Claw 键] 通知右键失败 " + ex.Message); }
    }

    // 接管助手在接管原厂后台期间转发右侧按键长按（0x2A）信号。
    internal static void NotifyParentRightLong(int parent)
    {
        try
        {
            using var signal = EventWaitHandle.OpenExisting(RightLongSignalName(parent));
            signal.Set();
        }
        catch (WaitHandleCannotBeOpenedException) { }
        catch (Exception ex) { DebugLog.Write("[Claw 键] 通知右键长按失败 " + ex.Message); }
    }

    private EventWaitHandle? _signal;
    private RegisteredWaitHandle? _wait;
    private EventWaitHandle? _rightSignal;
    private RegisteredWaitHandle? _rightWait;
    private EventWaitHandle? _rightLongSignal;
    private RegisteredWaitHandle? _rightLongWait;

    internal void ReceiveFromHelper(bool enabled)
    {
        if (enabled == (_signal is not null)) return;
        if (!enabled)
        {
            _wait?.Unregister(null);
            _wait = null;
            Interlocked.Exchange(ref _signal, null)?.Dispose();
            _rightWait?.Unregister(null);
            _rightWait = null;
            Interlocked.Exchange(ref _rightSignal, null)?.Dispose();
            _rightLongWait?.Unregister(null);
            _rightLongWait = null;
            Interlocked.Exchange(ref _rightLongSignal, null)?.Dispose();
            return;
        }
        var signal = new EventWaitHandle(false, EventResetMode.AutoReset, SignalName(Environment.ProcessId));
        EventWaitHandle? rightSignal = null;
        EventWaitHandle? rightLongSignal = null;
        try
        {
            _wait = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
            {
                if (ReferenceEquals(Volatile.Read(ref _signal), signal)) pressed();
            }, null, Timeout.Infinite, executeOnlyOnce: false);
            _signal = signal;
            if (rightPressed is not null)
            {
                rightSignal = new EventWaitHandle(false, EventResetMode.AutoReset, RightSignalName(Environment.ProcessId));
                _rightWait = ThreadPool.RegisterWaitForSingleObject(rightSignal, (_, _) =>
                {
                    if (ReferenceEquals(Volatile.Read(ref _rightSignal), rightSignal)) rightPressed();
                }, null, Timeout.Infinite, executeOnlyOnce: false);
                _rightSignal = rightSignal;
            }
            if (rightLongPressed is not null)
            {
                rightLongSignal = new EventWaitHandle(false, EventResetMode.AutoReset, RightLongSignalName(Environment.ProcessId));
                _rightLongWait = ThreadPool.RegisterWaitForSingleObject(rightLongSignal, (_, _) =>
                {
                    if (ReferenceEquals(Volatile.Read(ref _rightLongSignal), rightLongSignal)) rightLongPressed();
                }, null, Timeout.Infinite, executeOnlyOnce: false);
                _rightLongSignal = rightLongSignal;
            }
        }
        catch
        {
            _wait?.Unregister(null);
            _wait = null;
            Interlocked.Exchange(ref _signal, null);
            _rightWait?.Unregister(null);
            _rightWait = null;
            Interlocked.Exchange(ref _rightSignal, null);
            _rightLongWait?.Unregister(null);
            _rightLongWait = null;
            Interlocked.Exchange(ref _rightLongSignal, null);
            signal.Dispose();
            rightSignal?.Dispose();
            rightLongSignal?.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        ReceiveFromHelper(false);
        SetEnabled(false);
    }
}
