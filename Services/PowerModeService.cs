using System.Runtime.InteropServices;

namespace GameLocker.Services;

/// <summary>
/// Windows 效率模式（EcoQoS）：通过 PROCESS_POWER_THROTTLING_EXECUTION_SPEED
/// 让系统在调度时降低本进程的执行优先级，从而减少后台功耗与占用。
/// 任务管理器里显示为绿色的"效率模式"。
/// </summary>
public static class PowerModeService
{
    private const int ProcessPowerThrottling = 4;   // PROCESS_INFORMATION_CLASS
    private const uint ThrottlingVersion = 1;
    private const uint ExecutionSpeed = 0x1;        // PROCESS_POWER_THROTTLING_EXECUTION_SPEED
    private const uint IdlePriorityClass = 0x00000040;      // 任务管理器效率模式把优先级降到"低"
    private const uint NormalPriorityClass = 0x00000020;
    private const uint AboveNormalPriorityClass = 0x00008000; // 呼出前景期间临时提升调度优先级，避免被满载 3D 游戏饿死 UI 线程

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessPowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr hProcess, int infoClass,
        ref ProcessPowerThrottlingState info, uint infoSize);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern bool SetPriorityClass(IntPtr hProcess, uint priorityClass);

    private static bool _enabled;
    private static bool _foregroundBoosted;

    /// <summary>
    /// 面板呼出到前景时调用：立即退出效率模式并提升至 AboveNormal 优先级，
    /// 保证在满载运行的 3D 游戏之上滑入动画与手柄操作保持高帧率响应；隐藏后恢复常态。
    /// </summary>
    public static void SetForegroundBoost(bool boost)
    {
        if (boost)
        {
            if (_enabled) SetEfficiencyMode(false);
            if (_foregroundBoosted) return;
            if (SetPriorityClass(GetCurrentProcess(), AboveNormalPriorityClass))
                _foregroundBoosted = true;
            return;
        }
        if (!_foregroundBoosted) return;
        _foregroundBoosted = false;
        if (!_enabled) SetPriorityClass(GetCurrentProcess(), NormalPriorityClass);
    }

    /// <summary>切换效率模式（低优先级 + EcoQoS，与任务管理器一致）；返回是否生效</summary>
    public static bool SetEfficiencyMode(bool on)
    {
        if (on) _foregroundBoosted = false;
        if (_enabled == on) return true;
        var state = new ProcessPowerThrottlingState
        {
            Version = ThrottlingVersion,
            ControlMask = ExecutionSpeed,
            StateMask = on ? ExecutionSpeed : 0
        };
        var size = (uint)Marshal.SizeOf<ProcessPowerThrottlingState>();
        var throttled = SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref state, size);
        // 任务管理器只在"低优先级 + EcoQoS"同时成立时才点亮绿色叶子，两项必须一起切换
        var targetPriority = on ? IdlePriorityClass : (_foregroundBoosted ? AboveNormalPriorityClass : NormalPriorityClass);
        var priority = SetPriorityClass(GetCurrentProcess(), targetPriority);
        if (!throttled || !priority) return false;
        _enabled = on;
        return true;
    }
}
