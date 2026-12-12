using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace GameLocker.Services;

/// <summary>卡包和详情页共用的暂停会话。恢复时不再按 PID 打开进程。</summary>
internal sealed class AutomaticGamePause(Guid? gameId, int pid, SafeProcessHandle process, SafeFileHandle? state)
{
    internal Guid? GameId => gameId;
    internal int Pid => pid;
    internal nint Window { get; private init; }
    internal bool FromDetail { get; private init; }
    internal bool IsAlive => !process.IsClosed && WaitForSingleObject(process, 0) == 0x102;

    internal static AutomaticGamePause? TryStart(Guid? gameId, int pid, long created, nint window = 0, bool fromDetail = false)
    {
        if (pid <= 4 || pid == Environment.ProcessId) return null;
        const uint suspendResume = 0x800, queryLimitedInformation = 0x1000, synchronize = 0x100000;
        const uint setInformation = 0x200, changeState = 1;
        var useState = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
        var target = OpenProcess(suspendResume | queryLimitedInformation | synchronize |
            (useState ? setInformation : 0), false, pid);
        SafeFileHandle? change = null;
        var paused = false;
        try
        {
            if (target.IsInvalid || !GetProcessTimes(target, out var actual, out _, out _, out _)
                || actual != created) return null;
            // Windows 11 的状态对象在启动器异常退出、句柄关闭时也会解除本次挂起。
            if (useState && NtCreateProcessStateChange(out change, changeState, 0, target, 0) != 0)
                return null;
            var pause = new AutomaticGamePause(gameId, pid, target, change) { Window = window, FromDetail = fromDetail };
            paused = change is null ? NtSuspendProcess(target) == 0 :
                NtChangeProcessState(change, target, 0, 0, 0, 0) == 0;
            return paused ? pause : null;
        }
        finally
        {
            if (!paused)
            {
                change?.Dispose();
                target.Dispose();
            }
        }
    }

    internal bool TryResume()
    {
        if (process.IsClosed) return true;
        if (state is not null) state.Dispose();
        else if (IsAlive && NtResumeProcess(process) != 0) return false;
        process.Dispose();
        return true;
    }

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exit,
        out long kernel, out long user);
    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeProcessHandle process, uint timeout);
    [DllImport("ntdll.dll")]
    private static extern int NtCreateProcessStateChange(out SafeFileHandle state, uint access,
        nint attributes, SafeProcessHandle process, uint reserved);
    [DllImport("ntdll.dll")]
    private static extern int NtChangeProcessState(SafeFileHandle state, SafeProcessHandle process,
        int type, nint info, nuint length, uint reserved);
    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(SafeProcessHandle process);
    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(SafeProcessHandle process);
}
