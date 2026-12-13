using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Management.Deployment;

namespace GameLocker.Services;

// 仅针对当前用户的微星签名包。使用包维护期间的系统激活限制，不注销包或更改任务启动类型。
internal static class MsiCenterPackages
{
    private const string Publisher = "kzh8wxbdkxb8p";
    private const string Center = "9426MICRO-STARINTERNATION.64797CC12EF8E";
    private const string QuickSettings = "9426MICRO-STARINTERNATION.MSIQuickSettings";

    private static readonly string[] CenterProcesses = ["MSI Center M", "MSI_Center_M", "MSICenterM"];
    private static readonly string[] WidgetProcesses = ["Gamebar_Widget"];

    internal static ICenterBlock[] Discover()
    {
        var result = new List<ICenterBlock>();
        var foundCenter = false;
        var manager = new PackageManager();
        foreach (var package in manager.FindPackagesForUser(string.Empty))
        {
            var id = package.Id;
            if (!id.PublisherId.Equals(Publisher, StringComparison.OrdinalIgnoreCase)
                || package.IsFramework || package.IsResourcePackage || package.IsBundle) continue;
            var isCenter = id.Name.Equals(Center, StringComparison.OrdinalIgnoreCase)
                || package.DisplayName.Equals("MSI Center M", StringComparison.OrdinalIgnoreCase);
            if (!isCenter && !id.Name.Equals(QuickSettings, StringComparison.OrdinalIgnoreCase)) continue;
            foundCenter |= isCenter;
            result.Add(new MsiPackageBlock(new PackageControl(id.FullName, isCenter ? CenterProcesses : WidgetProcesses)));
        }
        if (!foundCenter && CenterProcesses.Any(HasResident))
            throw new IOException("未能验证正在运行的 MSI Center M 安装包");
        return result.ToArray();
    }

    private static bool HasResident(string name)
    {
        var processes = System.Diagnostics.Process.GetProcessesByName(name);
        try { return processes.Length != 0; }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private sealed class PackageControl(string fullName, string[] executables) : IMsiPackageControl
    {
        private readonly IPackageDebugSettings _settings = (IPackageDebugSettings)Activator.CreateInstance(
            Type.GetTypeFromCLSID(new Guid("B1AEC16F-2383-4852-B0E9-8F0B1DC66B4D"), true)!)!;

        public void Enter() => _settings.StartServicing(fullName);
        public void Leave() => _settings.StopServicing(fullName);
        public void Close()
        {
            _settings.GetPackageExecutionState(fullName, out var state);
            if (state is 1 or 2 or 3) _settings.TerminateAllProcesses(fullName);
            CheckResidents(close: true);
        }

        // 桌面桥进程可能不受 UWP 生命周期管理。逐个核对当前会话和完整包标识，
        // 不会因其他厂商也有 Gamebar_Widget.exe 而关闭它们的组件。
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetPackageFullName(Microsoft.Win32.SafeHandles.SafeProcessHandle process,
            ref uint length, StringBuilder name);

        private bool CheckResidents(bool close)
        {
            using var self = Process.GetCurrentProcess();
            foreach (var name in executables)
            {
                var processes = Process.GetProcessesByName(name);
                try
                {
                    foreach (var process in processes)
                    {
                        try
                        {
                            if (process.HasExited || process.SessionId != self.SessionId) continue;
                            var identity = new StringBuilder(256);
                            uint length = (uint)identity.Capacity;
                            var error = GetPackageFullName(process.SafeHandle, ref length, identity);
                            if (error == 15700) continue; // APPMODEL_ERROR_NO_PACKAGE
                            if (error != 0) throw new System.ComponentModel.Win32Exception(error);
                            if (!string.Equals(identity.ToString(), fullName, StringComparison.OrdinalIgnoreCase)) continue;
                            if (!close) return true;
                            if (!process.WaitForExit(250)) process.Kill(entireProcessTree: false);
                        }
                        catch (InvalidOperationException) when (process.HasExited) { }
                    }
                }
                finally { foreach (var process in processes) process.Dispose(); }
            }
            return false;
        }

        public bool Active
        {
            get
            {
                _settings.GetPackageExecutionState(fullName, out var state);
                return state is 1 or 2 or 3 || CheckResidents(close: false); // Running / Suspending / Suspended
            }
        }
    }

    // ShObjIdl_core.h，保留原生方法顺序。未使用的槽位不调用。
    [ComImport, Guid("F27C3930-8029-4AD1-94E3-3DBA417810C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPackageDebugSettings
    {
        void EnableDebugging([MarshalAs(UnmanagedType.LPWStr)] string package, nint command, nint environment);
        void DisableDebugging([MarshalAs(UnmanagedType.LPWStr)] string package);
        void Suspend([MarshalAs(UnmanagedType.LPWStr)] string package);
        void Resume([MarshalAs(UnmanagedType.LPWStr)] string package);
        void TerminateAllProcesses([MarshalAs(UnmanagedType.LPWStr)] string package);
        void SetTargetSessionId(uint session);
        void EnumerateBackgroundTasks([MarshalAs(UnmanagedType.LPWStr)] string package, out uint count, out nint ids, out nint names);
        void ActivateBackgroundTask(in Guid task);
        void StartServicing([MarshalAs(UnmanagedType.LPWStr)] string package);
        void StopServicing([MarshalAs(UnmanagedType.LPWStr)] string package);
        void StartSessionRedirection([MarshalAs(UnmanagedType.LPWStr)] string package, uint session);
        void StopSessionRedirection([MarshalAs(UnmanagedType.LPWStr)] string package);
        void GetPackageExecutionState([MarshalAs(UnmanagedType.LPWStr)] string package, out int state);
    }
}
