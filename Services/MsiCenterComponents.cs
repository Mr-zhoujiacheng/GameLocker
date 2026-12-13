using System.Diagnostics;
using System.Management;

namespace GameLocker.Services;

// 不改启动配置。接管前确认原厂程序、服务和安装包身份，失败时由会话统一回滚。
internal static class MsiCenterComponents
{
    internal static MsiCenterTakeover Open()
    {
        var server = new ServerTask();
        var foundation = new FoundationService();
        var packages = MsiCenterPackages.Discover();
        if (!server.Installed && !foundation.Installed && packages.Length == 0)
            throw new IOException("未找到可验证的 MSI Center M 组件");
        return new MsiCenterTakeover([server, foundation], packages);
    }

    private static bool IsCenterWorker(string name) =>
        name.Equals("MCMOSDInfo", StringComparison.OrdinalIgnoreCase)
        || name.Equals("MSI Center OSD Info", StringComparison.OrdinalIgnoreCase);

    private static void WaitUntil(Func<bool> done)
    {
        var deadline = Environment.TickCount64 + 6000;
        while (!done())
        {
            if (Environment.TickCount64 >= deadline) throw new TimeoutException("等待原厂组件超时");
            Thread.Sleep(150);
        }
    }

    private sealed class ServerTask : ICenterComponent
    {
        private const string Server = "MSI_Center_M_Server";
        private readonly dynamic? _task;
        private readonly string? _path;
        internal bool Installed => _task is not null;

        internal ServerTask()
        {
            dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
            scheduler.Connect();
            try { _task = scheduler.GetFolder(@"\").GetTask(Server); }
            catch (Exception ex) when (ex.HResult == unchecked((int)0x80070002)) { return; }
            dynamic actions = _task!.Definition.Actions;
            if (actions.Count != 1 || actions[1].Type != 0) throw new IOException("未知的 Center M 任务");
            _path = Environment.ExpandEnvironmentVariables(((string)actions[1].Path).Trim('"'));
            if (!string.Equals(Path.GetFileName(_path), Server + ".exe", StringComparison.OrdinalIgnoreCase)
                || !Path.IsPathFullyQualified(_path)) throw new IOException("无法确认 Center M 程序");
        }

        private void ForEachServer(Action<Process> action)
        {
            var processes = Process.GetProcessesByName(Server);
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        if (process.HasExited) continue;
                        if (_path is null || !string.Equals(process.MainModule?.FileName, _path, StringComparison.OrdinalIgnoreCase))
                            throw new IOException("原厂后台与计划任务路径不符");
                        action(process);
                    }
                    catch (InvalidOperationException) when (process.HasExited) { }
                }
            }
            finally { foreach (var p in processes) p.Dispose(); }
        }

        public bool Running
        {
            get
            {
                if (_task is not null && (int)_task.State == 4) return true;
                var found = false;
                ForEachServer(_ => found = true);
                return found;
            }
        }

        public void Stop()
        {
            if (_task is null || !(bool)_task.Enabled || !(bool)_task.Definition.Settings.AllowDemandStart)
                throw new IOException("原厂任务无法按需恢复");
            if ((int)_task.State == 4)
            {
                _task.Stop(0);
                WaitUntil(() => (int)_task.State != 4);
            }
            // 部分版本由服务独立启动同一后台进程。仅结束与任务路径完全一致的实例。
            ForEachServer(p => p.Kill(entireProcessTree: false));
            WaitUntil(() => !Running);
            StopRemainingWorkers();
        }

        private void StopRemainingWorkers()
        {
            // 停止计划任务后，旧版 SDK 的独立子进程可能继续订阅 MSI_Event。
            // 仅处理原启动任务目录下的专属后台，恢复时由同一任务重新创建。
            if (_path is null) return;
            var directory = Path.GetDirectoryName(_path);
            using var self = Process.GetCurrentProcess();
            var session = self.SessionId;
            var processes = Process.GetProcesses();
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        if (!IsCenterWorker(process.ProcessName) || process.HasExited || process.SessionId != session) continue;
                        var image = process.MainModule?.FileName;
                        if (image is null || !string.Equals(Path.GetDirectoryName(image), directory,
                            StringComparison.OrdinalIgnoreCase)) continue;
                        if (!IsCenterWorker(Path.GetFileNameWithoutExtension(image))) continue;
                        process.Kill(entireProcessTree: false);
                        if (!process.WaitForExit(3000)) throw new TimeoutException("微星按键后台未退出");
                    }
                    catch (InvalidOperationException) when (process.HasExited) { }
                }
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }

        public void Start()
        {
            if (_task is null || !(bool)_task.Enabled) throw new IOException("原厂任务不可用");
            _task.Run(null);
            WaitUntil(() => Running);
        }
    }

    private sealed class FoundationService : ICenterComponent
    {
        private readonly string? _servicePath;
        internal bool Installed => _servicePath is not null;
        internal FoundationService()
        {
            using var query = new ManagementObjectSearcher("SELECT * FROM Win32_Service WHERE " +
                "Name='MSI Foundation Service' OR DisplayName='MSI Foundation Service'");
            using var matches = query.Get();
            foreach (ManagementObject service in matches)
            {
                using (service)
                {
                    var path = (string?)service["PathName"] ?? "";
                    if (!path.Contains(@"\MSI\MSI Center M\", StringComparison.OrdinalIgnoreCase)) continue;
                    _servicePath = service.Path.Path;
                    break;
                }
            }
        }

        public bool Running
        {
            get
            {
                if (_servicePath is null) return false;
                using var service = new ManagementObject(_servicePath);
                return (string?)service["State"] != "Stopped";
            }
        }

        private void Change(bool start)
        {
            using var service = new ManagementObject(_servicePath!);
            if (!start && ((string?)service["StartMode"] == "Disabled" || (string?)service["State"] != "Running"))
                throw new IOException("原厂服务当前无法安全停止");
            var result = Convert.ToUInt32(service.InvokeMethod(start ? "StartService" : "StopService", null));
            if (result != 0) throw new IOException($"原厂服务返回 {result}");
            WaitUntil(() =>
            {
                service.Get();
                return (string?)service["State"] == (start ? "Running" : "Stopped");
            });
        }

        public void Stop() => Change(false);
        public void Start() => Change(true);
    }
}
