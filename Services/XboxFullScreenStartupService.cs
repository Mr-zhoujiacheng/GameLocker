using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Xml.Linq;
using Microsoft.Win32;
using Windows.Management.Deployment;

namespace GameLocker.Services;

/// <summary>
/// 真正的 Windows 11 Xbox 全屏体验（Full Screen Experience / FSE）注册与切换服务：
/// 1. 生成轻量稀疏 MSIX 清单（声明 Microsoft.appCategory.gamingHome_8wekyb3d8bbwe 自定义能力与 runFullTrust，
///    并关闭文件系统/注册表虚拟化以共享真实的 %APPDATA%\GameLocker 数据），注册为系统级游戏主页应用（Game Locker）；
/// 2. 写入 HKCU\Software\Microsoft\Windows\CurrentVersion\GamingConfiguration 下的
///    GamingHomeApp、StartupToGamingHome=1、ShowOnDesktopSwitcher=1（备份原 Xbox 值，关闭时完整还原）；
/// 3. 调用 Windows 11 原生 api-ms-win-gaming-experience-l1-1-0.dll 的
///    SetGamingFullScreenExperience(true/false) 真正切入/退出系统级 Xbox 全屏体验模式；
/// 4. 订阅 RegisterGamingFullScreenExperienceChangeNotification 实时感知系统 FSE 状态变化。
/// </summary>
internal static class XboxFullScreenStartupService
{
    internal const string Argument = "--xbox-big-screen";
    internal const string PreviewArgument = "--xbox-big-screen-preview";
    internal const string HelperArgument = "--xbox-fse-policy";
    internal const string ActivateEventName = @"Local\GameLocker.ActivateXboxBigScreen";

    private const string PackageIdentityName = "GameLocker.XboxHome";
    private const string PackagePublisher = "CN=GameLocker";
    private const string ApplicationId = "GameLocker.XboxBigScreen";

    private const string GamingConfigKey = @"Software\Microsoft\Windows\CurrentVersion\GamingConfiguration";
    private const string GamingHomeAppValue = "GamingHomeApp";
    private const string StartupToGamingHomeValue = "StartupToGamingHome";
    private const string ShowOnDesktopSwitcherValue = "ShowOnDesktopSwitcher";
    private const string BackupHomeAppValue = "GameLocker.OriginalGamingHomeApp";
    private const string BackupStartupValue = "GameLocker.OriginalStartupToGamingHome";
    private const string BackupSwitcherValue = "GameLocker.OriginalShowOnDesktopSwitcher";
    private const string DirectHomeValue = "GameLocker.DirectHomeAttempt";
    private const string DefaultXboxHomeApp = "Microsoft.GamingApp_8wekyb3d8bbwe!Microsoft.Xbox.App";

    private const string AppModelUnlockKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock";
    private const string DevModeValue = "AllowDevelopmentWithoutDevLicense";
    private const string BackupDevModeValue = "GameLocker.OriginalAllowDevMode";
    private const string LogonTaskName = "GameLockerXboxBigScreen";

    private const string GamingExperienceApiDll = "api-ms-win-gaming-experience-l1-1-0.dll";

    internal readonly record struct RegistrationResult(
        bool Ok,
        bool PackageRegistered,
        bool EnteredFse,
        string? Aumid,
        string Message,
        bool OpenOnce = false);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool BoolNoArgDelegate();

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetGamingFseDelegate([MarshalAs(UnmanagedType.Bool)] bool active);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void GamingFseChangedCallback(IntPtr context);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int RegisterGamingFseDelegate(GamingFseChangedCallback callback, IntPtr context, out IntPtr registrationHandle);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void UnregisterGamingFseDelegate(IntPtr registrationHandle);

    private static readonly object ApiGate = new();
    private static readonly SemaphoreSlim OpGate = new(1, 1);
    private static bool _apiProbed;
    private static nint _apiModule;
    private static BoolNoArgDelegate? _isSupportedFn;
    private static BoolNoArgDelegate? _isActiveFn;
    private static BoolNoArgDelegate? _canSetFn;
    private static SetGamingFseDelegate? _setFseFn;
    private static RegisterGamingFseDelegate? _registerFn;
    private static UnregisterGamingFseDelegate? _unregisterFn;
    private static GamingFseChangedCallback? _activeCallback;
    private static IntPtr _registrationHandle;
    private static Action<bool>? _onStateChanged;

    // 登录任务和 HKCU Run 的执行顺序不固定，任一路径先启动都应按已保存的开关进入大屏。
    internal static bool ShouldLaunchBigScreen(bool enabled, bool fromAutoStart, bool fromXboxBigScreen, bool inSystemFse) =>
        enabled && (fromAutoStart || fromXboxBigScreen || inSystemFse);

    internal static string PackageStagingDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GameLocker",
        "XboxHomePackage");

    // ---- 1. 原生 Windows 11 FSE API 探测与调用 ----

    private static void EnsureApiLoaded()
    {
        if (_apiProbed) return;
        lock (ApiGate)
        {
            if (_apiProbed) return;
            _apiProbed = true;
            try
            {
                if (!NativeLibrary.TryLoad(GamingExperienceApiDll, out _apiModule))
                    return;

                if (NativeLibrary.TryGetExport(_apiModule, "IsGamingFullScreenExperienceSupported", out var pSupported))
                    _isSupportedFn = Marshal.GetDelegateForFunctionPointer<BoolNoArgDelegate>(pSupported);
                if (NativeLibrary.TryGetExport(_apiModule, "IsGamingFullScreenExperienceActive", out var pActive))
                    _isActiveFn = Marshal.GetDelegateForFunctionPointer<BoolNoArgDelegate>(pActive);
                if (NativeLibrary.TryGetExport(_apiModule, "CanSetGamingFullScreenExperience", out var pCanSet))
                    _canSetFn = Marshal.GetDelegateForFunctionPointer<BoolNoArgDelegate>(pCanSet);
                if (NativeLibrary.TryGetExport(_apiModule, "SetGamingFullScreenExperience", out var pSet))
                    _setFseFn = Marshal.GetDelegateForFunctionPointer<SetGamingFseDelegate>(pSet);
                if (NativeLibrary.TryGetExport(_apiModule, "RegisterGamingFullScreenExperienceChangeNotification", out var pReg))
                    _registerFn = Marshal.GetDelegateForFunctionPointer<RegisterGamingFseDelegate>(pReg);
                if (NativeLibrary.TryGetExport(_apiModule, "UnregisterGamingFullScreenExperienceChangeNotification", out var pUnreg))
                    _unregisterFn = Marshal.GetDelegateForFunctionPointer<UnregisterGamingFseDelegate>(pUnreg);
            }
            catch (Exception ex)
            {
                DebugLog.Write("[Xbox FSE] 加载原生体验接口失败：" + ex.Message);
            }
        }
    }

    internal static bool IsSystemFseSupported()
    {
        EnsureApiLoaded();
        try { return _isSupportedFn?.Invoke() ?? false; }
        catch { return false; }
    }

    internal static bool IsSystemFseActive()
    {
        EnsureApiLoaded();
        try { return _isActiveFn?.Invoke() ?? false; }
        catch { return false; }
    }

    internal static bool CanSetSystemFse()
    {
        EnsureApiLoaded();
        try { return _canSetFn?.Invoke() ?? false; }
        catch { return false; }
    }

    /// <summary>真正调用 Windows 11 原生 API 切入/退出系统级 Xbox 全屏体验模式。</summary>
    internal static (bool Ok, int HResult) TrySetSystemFse(bool active)
    {
        EnsureApiLoaded();
        if (_setFseFn is null) return (false, unchecked((int)0x80004001));
        try
        {
            var hr = _setFseFn(active);
            DebugLog.Write($"[Xbox FSE] SetGamingFullScreenExperience({active}) -> hr=0x{hr:X8}");
            return (hr >= 0, hr);
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[Xbox FSE] SetGamingFullScreenExperience({active}) 异常：{ex.Message}");
            return (false, ex.HResult);
        }
    }

    internal static void StartMonitoring(Action<bool> onChanged)
    {
        EnsureApiLoaded();
        lock (ApiGate)
        {
            _onStateChanged = onChanged;
            if (_registrationHandle != IntPtr.Zero || _registerFn is null) return;
            try
            {
                _activeCallback = _ =>
                {
                    var active = IsSystemFseActive();
                    DebugLog.Write($"[Xbox FSE] 系统全屏体验状态变更：Active={active}");
                    try { _onStateChanged?.Invoke(active); }
                    catch (Exception ex) { DebugLog.Write("[Xbox FSE] 状态回调异常：" + ex.Message); }
                };
                var hr = _registerFn(_activeCallback, IntPtr.Zero, out _registrationHandle);
                if (hr < 0)
                {
                    _registrationHandle = IntPtr.Zero;
                    _activeCallback = null;
                    DebugLog.Write($"[Xbox FSE] 注册状态变更通知失败 hr=0x{hr:X8}");
                }
            }
            catch (Exception ex)
            {
                _registrationHandle = IntPtr.Zero;
                _activeCallback = null;
                DebugLog.Write("[Xbox FSE] 订阅状态通知异常：" + ex.Message);
            }
        }
    }

    internal static void StopMonitoring()
    {
        lock (ApiGate)
        {
            _onStateChanged = null;
            if (_registrationHandle == IntPtr.Zero) return;
            try { _unregisterFn?.Invoke(_registrationHandle); }
            catch { }
            finally
            {
                _registrationHandle = IntPtr.Zero;
                _activeCallback = null;
            }
        }
    }

    // ---- 2. 检测当前进程是否带有 MSIX 稀疏包身份 ----

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, System.Text.StringBuilder? packageFullName);

    internal static bool HasPackageIdentity()
    {
        try
        {
            var len = 0;
            var rc = GetCurrentPackageFullName(ref len, null);
            return rc == 122 || rc == 0; // ERROR_INSUFFICIENT_BUFFER (122) 表示当前进程具有包身份
        }
        catch { return false; }
    }

    // ---- 3. 开发者模式检测与 UAC 提权助手 ----

    internal static bool IsDeveloperModeEnabled()
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hklm.OpenSubKey(AppModelUnlockKey, writable: false);
            return key?.GetValue(DevModeValue) is int v && v == 1;
        }
        catch { return false; }
    }

    private static async Task<(bool Ok, string Message)> EnsureDeveloperModeAsync(bool enable)
    {
        if (enable && IsDeveloperModeEnabled() && HasLogonTask())
            return (true, "本地包注册权限与登录任务已就绪");

        if (!enable)
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var key = hklm.OpenSubKey(AppModelUnlockKey, writable: false);
                if (key?.GetValue(BackupDevModeValue) is null)
                    return (true, "无需恢复开发者模式");
            }
            catch { return (true, "无需恢复开发者模式"); }
        }

        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath
                ?? throw new InvalidOperationException("无法确定程序路径"))
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = HelperArgument + (enable ? " enable " : " disable ")
                    + Environment.ProcessId + " " + Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks,
                WorkingDirectory = AppContext.BaseDirectory
            };
            using var helper = await Task.Run(() => Process.Start(start))
                ?? throw new IOException("无法启动授权助手");
            await helper.WaitForExitAsync();
            return helper.ExitCode switch
            {
                0 => (true, enable ? "已开启本地包注册权限" : "已恢复系统设置"),
                1223 => (false, "已取消管理员授权，未修改 Xbox 全屏体验配置"),
                _ => (false, $"管理员授权助手执行失败（代码 {helper.ExitCode}）")
            };
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "已取消管理员授权，未修改 Xbox 全屏体验配置");
        }
        catch (Exception ex)
        {
            DebugLog.Write("[Xbox FSE] 提权异常：" + ex.Message);
            return (false, "无法请求管理员授权：" + ex.Message);
        }
    }

    /// <summary>UAC 提权助手入口：只管理 AppModelUnlock\AllowDevelopmentWithoutDevLicense 及其备份恢复。</summary>
    public static int RunHelper(string operation, int parentId, long parentStart)
    {
        if (operation is not ("enable" or "disable")) return 2;
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return 5;
        try
        {
            using var parent = Process.GetProcessById(parentId);
            if (parent.HasExited || parent.StartTime.ToUniversalTime().Ticks != parentStart
                || !string.Equals(parent.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                return 3;

            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hklm.CreateSubKey(AppModelUnlockKey, writable: true)
                ?? throw new IOException("无法打开 AppModelUnlock");

            if (operation == "enable")
            {
                if (key.GetValue(BackupDevModeValue) is null)
                {
                    var oldVal = key.GetValue(DevModeValue);
                    key.SetValue(BackupDevModeValue, oldVal is int iv ? iv : -1, RegistryValueKind.DWord);
                }
                key.SetValue(DevModeValue, 1, RegistryValueKind.DWord);
                key.Flush();

                var exePath = parent.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(exePath))
                    TryCreateLogonTask(exePath);
                return 0;
            }
            else
            {
                TryDeleteLogonTask();
                if (key.GetValue(BackupDevModeValue) is int orig)
                {
                    if (orig < 0) key.DeleteValue(DevModeValue, false);
                    else key.SetValue(DevModeValue, orig, RegistryValueKind.DWord);
                    key.DeleteValue(BackupDevModeValue, false);
                    key.Flush();
                }
                return 0;
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write("[Xbox FSE Helper] 失败：" + ex.Message);
            return 1;
        }
    }

    private static void TryCreateLogonTask(string exePath)
    {
        try
        {
            var escapedExe = System.Security.SecurityElement.Escape(exePath) ?? exePath;
            var xml = $"""
                <?xml version="1.0" encoding="UTF-16"?>
                <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
                  <Triggers>
                    <LogonTrigger>
                      <Enabled>true</Enabled>
                    </LogonTrigger>
                  </Triggers>
                  <Settings>
                    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                    <AllowHardTerminate>true</AllowHardTerminate>
                    <StartWhenAvailable>true</StartWhenAvailable>
                    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                    <Enabled>true</Enabled>
                  </Settings>
                  <Actions Context="Author">
                    <Exec>
                      <Command>{escapedExe}</Command>
                      <Arguments>{Argument}</Arguments>
                    </Exec>
                  </Actions>
                </Task>
                """;
            var tmpXml = Path.Combine(Path.GetTempPath(), "GameLockerXboxBigScreenTask.xml");
            File.WriteAllText(tmpXml, xml, System.Text.Encoding.Unicode);
            try
            {
                var psi = new ProcessStartInfo("schtasks.exe", $"/Create /TN \"{LogonTaskName}\" /XML \"{tmpXml}\" /F")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                p?.WaitForExit(5000);
            }
            finally
            {
                try { File.Delete(tmpXml); } catch { }
            }
        }
        catch (Exception ex) { DebugLog.Write("[Xbox FSE] 创建登录计划任务失败：" + ex.Message); }
    }

    internal static void TryDeleteLogonTask()
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", $"/Delete /TN \"{LogonTaskName}\" /F")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(4000);
        }
        catch { }
    }

    internal static bool HasLogonTask()
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", $"/Query /TN \"{LogonTaskName}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p is null) return false;
            p.WaitForExit(3000);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    // ---- 4. 稀疏 MSIX 主页应用注册（出现在 Windows 设置 → 游戏 → 全屏体验 → 选择主页应用） ----

    internal static (string Aumid, string Directory)? FindReusableHome(string executablePath)
    {
        try
        {
            var pm = new PackageManager();
            foreach (var pkg in pm.FindPackagesForUser("", PackageIdentityName, PackagePublisher))
            {
                if (!pkg.Status.VerifyIsOK()) continue;
                var dir = pkg.InstalledPath;
                var external = Path.TrimEndingDirectorySeparator(dir).Equals(PackageStagingDir, StringComparison.OrdinalIgnoreCase)
                    ? pkg.EffectiveExternalPath : null;
                if (MatchesHomeManifest(executablePath, dir, external))
                    return ($"{pkg.Id.FamilyName}!{ApplicationId}", dir);
            }
        }
        catch (Exception ex) { DebugLog.Write($"[Xbox FSE] 查询主页包失败 0x{ex.HResult:X8} {ex.Message}"); }
        return null;
    }

    internal static bool MatchesHomeManifest(string executablePath, string directory, string? external)
    {
        var manifest = Path.Combine(directory, "AppxManifest.xml");
        if (!File.Exists(manifest) || !File.Exists(executablePath)) return false;
        var root = XDocument.Load(manifest).Root;
        if (root is null) return false;
        XNamespace ns = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
        XNamespace uap10 = "http://schemas.microsoft.com/appx/manifest/uap/windows10/10";
        XNamespace uap3 = "http://schemas.microsoft.com/appx/manifest/uap/windows10/3";
        var identity = root.Element(ns + "Identity");
        if ((string?)identity?.Attribute("Name") != PackageIdentityName ||
            (string?)identity?.Attribute("Publisher") != PackagePublisher) return false;
        var usesExternal = (string?)root.Element(ns + "Properties")?.Element(uap10 + "AllowExternalContent") == "true";
        if (usesExternal != !string.IsNullOrWhiteSpace(external)) return false;
        var app = root.Element(ns + "Applications")?.Elements(ns + "Application")
            .FirstOrDefault(a => (string?)a.Attribute("Id") == ApplicationId);
        if (app is null || (string?)app.Attribute(uap10 + "Parameters") != Argument ||
            !app.Descendants(uap3 + "AppExtension").Any(e => (string?)e.Attribute("Name") == "windows.gamingApp"))
            return false;
        var exe = (string?)app.Attribute("Executable");
        return string.Equals(exe, Path.GetFileName(executablePath), StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetFullPath(Path.Combine(usesExternal ? external! : directory, exe!)),
                Path.GetFullPath(executablePath), StringComparison.OrdinalIgnoreCase);
    }

    internal readonly record struct HomeRegistration(string? Aumid, string? Error = null, int HResult = 0)
    {
        // AppX 有时把 0x800701C0 包在 0x80073CF6 的错误描述中。
        internal bool ProfilePathBlocked => HResult == unchecked((int)0x800701C0) ||
            Error?.Contains("0x800701C0", StringComparison.OrdinalIgnoreCase) == true;

        internal RegistrationResult? CheckStartup(Func<bool> hasLogonTask)
        {
            if (!string.IsNullOrWhiteSpace(Aumid)) return null;
            if (!ProfilePathBlocked) return new(false, false, false, null, Error ?? "无法核实 Xbox 全屏主页的注册路径。");
            if (hasLogonTask()) return null;
            return new(false, false, false, null, "Windows 未能注册主页（0x800701C0），本次仅打开全屏游戏库。", OpenOnce: true);
        }
    }

    internal static bool IsRegisteredAsGamingHomeApp()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(GamingConfigKey, writable: false);
            var startup = key?.GetValue(StartupToGamingHomeValue) is int s && s == 1;
            var switcher = key?.GetValue(ShowOnDesktopSwitcherValue) is int sw && sw == 1;
            var home = key?.GetValue(GamingHomeAppValue) as string;
            return startup && switcher && !string.IsNullOrWhiteSpace(home);
        }
        catch { return false; }
    }

    /// <summary>启用/关闭真正的 Xbox 全屏体验主页注册，并按需立即切入或退出系统级 FSE。</summary>
    internal static async Task<RegistrationResult> SetEnabledAsync(bool enable, string? executablePath, bool switchOsPostureNow)
    {
        await OpGate.WaitAsync();
        try
        {
            if (enable)
            {
                if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
                    return new(false, false, false, null, "无法定位 GameLocker.exe 路径");

                // 1) 若尚未开启开发者模式或尚未创建开机登录计划任务，申请一次管理员授权
                if (!IsDeveloperModeEnabled() || !HasLogonTask())
                {
                    var dev = await EnsureDeveloperModeAsync(enable: true);
                    if (!dev.Ok)
                        return new(false, false, false, null, dev.Message);
                }

                // 2) 优先复用现有主页包。仅对 AppContainer 路径错误使用已有的登录任务。
                var alreadyRegistered = FindReusableHome(executablePath) is not null;
                var registration = await RegisterSparseHomePackageAsync(executablePath);
                if (registration.CheckStartup(HasLogonTask) is { } failure) return failure;

                // 3) 写入系统 GamingConfiguration：有有效稀疏包时直接将主页应用替换为 Game Locker，
                //    不再保留原版 Xbox；若系统阻止稀疏包注册（仅登录任务启动），关闭系统自动拉起 Xbox，避免开机弹出 Xbox 应用。
                if (!string.IsNullOrWhiteSpace(registration.Aumid))
                {
                    ClearDirectHomeAttempt();
                    if (!alreadyRegistered)
                        await Task.Delay(350); // 给 Windows AppModel 索引新注册的 GamingHome 扩展留出短缓冲，避免误判回退到 Xbox
                }
                ApplyGamingConfigurationRegistry(enable: true, registeredAumid: registration.Aumid);
                PreferRegisteredHome(registration.Aumid);

                // 4) 调用原生 SetGamingFullScreenExperience(true) 真正切入 Windows 11 Xbox 全屏模式
                var enteredFse = switchOsPostureNow && TryEnterGamingHome();
                CloseDefaultXboxHomeProcesses();

                if (registration.ProfilePathBlocked)
                    return new(true, false, enteredFse, null, "Windows 未能注册主页（0x800701C0），已改用登录任务启动全屏游戏库。");
                var msg = enteredFse
                    ? "已注册为 Xbox 全屏体验启动项，并已切入系统级 Xbox 全屏模式"
                    : "已注册为 Windows「Xbox 全屏体验」开机启动项";
                return new(true, true, enteredFse, registration.Aumid, msg);
            }
            else
            {
                // 关闭开关时绝不弹 UAC 阻塞，确保用户随时可一键彻底关闭并恢复桌面！
                if (switchOsPostureNow && IsSystemFseActive() && CanSetSystemFse())
                    TrySetSystemFse(false);

                ApplyGamingConfigurationRegistry(enable: false);
                await UnregisterSparseHomePackageAsync();
                TryDeleteLogonTask();

                return new(true, false, false, null, BuildStatusSummary(enabled: false));
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write("[Xbox FSE] 操作异常：" + ex);
            return new(false, false, false, null, "配置 Xbox 全屏模式失败：" + ex.Message);
        }
        finally
        {
            OpGate.Release();
        }
    }

    internal static void EnsureRegistrationSynced(bool enabled, string? executablePath, bool checkHomePackage = false)
    {
        if (!enabled || string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
            return;
        try
        {
            string? registeredAumid = null;
            // 校验或迁移已注册的 Game Locker 主页包，确保直接替换原版 Xbox。
            if (checkHomePackage && FindReusableHome(executablePath) is { } registered)
            {
                CopyPriIfPresent(Path.GetDirectoryName(executablePath)!, registered.Directory);
                registeredAumid = registered.Aumid;
            }
            ApplyGamingConfigurationRegistry(enable: true, registeredAumid: registeredAumid);
            if (registeredAumid is not null)
                PreferRegisteredHome(registeredAumid);
        }
        catch (Exception ex)
        {
            DebugLog.Write("[Xbox FSE] 启动同步校验失败：" + ex.Message);
        }
    }

    private static async Task<HomeRegistration> RegisterSparseHomePackageAsync(string executablePath)
    {
        var appDir = Path.GetDirectoryName(executablePath)
            ?? throw new InvalidOperationException("无法确定安装目录");
        var exeName = Path.GetFileName(executablePath);
        if (FindReusableHome(executablePath) is { } existing)
        {
            // 安装程序升级时会移除旧 resources.pri，即使复用注册也要补齐新资源。
            CopyPriIfPresent(appDir, existing.Directory);
            DebugLog.Write($"[Xbox FSE] 复用已注册主页包 {existing.Aumid}");
            return new(existing.Aumid);
        }

        // 优先直接在程序根目录生成 AppxManifest.xml + resources.pri（保证打包启动时 ms-appx:/// 能直接命中全部 XAML/PRI 资源）；
        // 若程序目录受只读权限保护（如 Program Files），回退到 LocalAppData 暂存目录 + ExternalLocation。
        var useAppDirDirectly = TryPrepareInAppDir(appDir, exeName, out var manifestPath);
        if (!useAppDirDirectly)
        {
            var staging = PackageStagingDir;
            var assetsDir = Path.Combine(staging, "Assets");
            Directory.CreateDirectory(assetsDir);
            Directory.CreateDirectory(Path.Combine(staging, "Public"));

            var srcIcon = Path.Combine(appDir, "Assets", "GameLocker-256.png");
            if (!File.Exists(srcIcon))
                srcIcon = Path.Combine(AppContext.BaseDirectory, "Assets", "GameLocker-256.png");

            var logoPath = Path.Combine(assetsDir, "GameLocker-256.png");
            if (File.Exists(srcIcon)) File.Copy(srcIcon, logoPath, overwrite: true);
            else WriteFallbackPng(logoPath);

            CopyPriIfPresent(appDir, staging);
            manifestPath = Path.Combine(staging, "AppxManifest.xml");
            WriteSparseAppxManifest(manifestPath, exeName, @"Assets\GameLocker-256.png", allowExternalContent: true);
            EnsureGamingHomeSccd(appDir, staging);
        }

        var pm = new PackageManager();

        // 直接交由 Windows 注册或更新，避免先卸载触发 AppContainer 配置文件删除。
        var options = new RegisterPackageOptions
        {
            ExternalLocationUri = useAppDirDirectly ? null : new Uri(appDir + Path.DirectorySeparatorChar),
            AllowUnsigned = true,
            DeveloperMode = true,
            ForceAppShutdown = false,
            ForceUpdateFromAnyVersion = true
        };

        try
        {
            var result = await pm.RegisterPackageByUriAsync(new Uri(manifestPath), options);
            if (!result.IsRegistered)
                return RegistrationFailure(executablePath, result.ExtendedErrorCode?.HResult ?? 0, result.ErrorText);
        }
        catch (Exception ex)
        {
            return RegistrationFailure(executablePath, ex.HResult, ex.Message);
        }
        var aumid = FindReusableHome(executablePath)?.Aumid;
        if (aumid == null) return new(null, "无法核实 Xbox 全屏主页的注册路径。");
        DebugLog.Write($"[Xbox FSE] 已成功注册系统级 Gaming Home 应用：{aumid}");
        return new(aumid);
    }

    private static HomeRegistration RegistrationFailure(string executablePath, int hr, string? message)
    {
        DebugLog.Write($"[Xbox FSE] 主页注册失败 0x{hr:X8} {message}");
        if (FindReusableHome(executablePath) is { } existing) return new(existing.Aumid);
        var failure = new HomeRegistration(null, $"注册 Xbox 全屏主页应用失败（0x{hr:X8}）{message}", hr);
        if (failure.ProfilePathBlocked)
            DebugLog.Write("[Xbox FSE] Windows 阻止访问 AppContainer 配置路径，改用兼容启动。");
        return failure;
    }

    private static bool TryPrepareInAppDir(string appDir, string exeName, out string manifestPath)
    {
        manifestPath = Path.Combine(appDir, "AppxManifest.xml");
        try
        {
            var assetsDir = Path.Combine(appDir, "Assets");
            Directory.CreateDirectory(assetsDir);
            Directory.CreateDirectory(Path.Combine(appDir, "Public"));
            var iconPath = Path.Combine(assetsDir, "GameLocker-256.png");
            if (!File.Exists(iconPath))
            {
                var fallbackIcon = Path.Combine(AppContext.BaseDirectory, "Assets", "GameLocker-256.png");
                if (File.Exists(fallbackIcon)) File.Copy(fallbackIcon, iconPath, overwrite: true);
                else WriteFallbackPng(iconPath);
            }

            CopyPriIfPresent(appDir, appDir);
            EnsureGamingHomeSccd(appDir, appDir);
            WriteSparseAppxManifest(manifestPath, exeName, @"Assets\GameLocker-256.png", allowExternalContent: false);
            return true;
        }
        catch (Exception ex)
        {
            DebugLog.Write("[Xbox FSE] 程序目录不可写，回退到 LocalAppData 暂存清单：" + ex.Message);
            return false;
        }
    }

    internal static bool ShouldSuppressDefaultXboxHome(bool settingEnabled, bool isInBigScreen, bool isEntering) =>
        settingEnabled || isInBigScreen || isEntering;

    /// <summary>同步程序目录中已存在的 resources.pri 与最新 GameLocker.pri，避免非安装包更新后加载过期 XBF。</summary>
    internal static void SyncResourcesPriInAppDir(string? appDir = null)
    {
        var dir = appDir ?? AppContext.BaseDirectory;
        var resourcesPri = Path.Combine(dir, "resources.pri");
        var gameLockerPri = Path.Combine(dir, "GameLocker.pri");
        if (!File.Exists(resourcesPri) || !File.Exists(gameLockerPri)) return;
        CopyPriIfPresent(dir, dir);
    }

    private static void CopyPriIfPresent(string sourceAppDir, string targetDir)
    {
        var gameLockerPri = Path.Combine(sourceAppDir, "GameLocker.pri");
        var resourcesPri = Path.Combine(targetDir, "resources.pri");
        if (!File.Exists(gameLockerPri)) return;
        try
        {
            var srcInfo = new FileInfo(gameLockerPri);
            var dstInfo = new FileInfo(resourcesPri);
            if (!dstInfo.Exists || dstInfo.Length != srcInfo.Length || dstInfo.LastWriteTimeUtc != srcInfo.LastWriteTimeUtc)
                File.Copy(gameLockerPri, resourcesPri, overwrite: true);
        }
        catch (Exception ex)
        {
            DebugLog.Write("[Xbox FSE] 同步 resources.pri 失败：" + ex.Message);
        }
    }

    private static async Task UnregisterSparseHomePackageAsync()
    {
        try
        {
            var pm = new PackageManager();
            var existing = pm.FindPackagesForUser("", PackageIdentityName, PackagePublisher)
                .Where(p => p.IsDevelopmentMode)
                .ToList();
            foreach (var pkg in existing)
            {
                await pm.RemovePackageAsync(pkg.Id.FullName, RemovalOptions.None);
                DebugLog.Write($"[Xbox FSE] 已卸载旧稀疏包：{pkg.Id.FullName}");
            }
        }
        catch (Exception ex)
        {
            DebugLog.Write("[Xbox FSE] 卸载稀疏包忽略异常：" + ex.Message);
        }
    }

    internal static void WriteSparseAppxManifest(string manifestPath, string exeName, string logoRelativePath, bool allowExternalContent)
    {
        XNamespace ns = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
        XNamespace uap = "http://schemas.microsoft.com/appx/manifest/uap/windows10";
        XNamespace uap3 = "http://schemas.microsoft.com/appx/manifest/uap/windows10/3";
        XNamespace uap4 = "http://schemas.microsoft.com/appx/manifest/uap/windows10/4";
        XNamespace uap10 = "http://schemas.microsoft.com/appx/manifest/uap/windows10/10";
        XNamespace desktop6 = "http://schemas.microsoft.com/appx/manifest/desktop/windows10/6";
        XNamespace rescap = "http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities";

        var properties = new XElement(ns + "Properties",
            new XElement(ns + "DisplayName", "Game Locker"),
            new XElement(ns + "PublisherDisplayName", "GameLocker"),
            new XElement(ns + "Logo", logoRelativePath),
            new XElement(desktop6 + "RegistryWriteVirtualization", "disabled"),
            new XElement(desktop6 + "FileSystemWriteVirtualization", "disabled"));
        if (allowExternalContent)
            properties.Add(new XElement(uap10 + "AllowExternalContent", "true"));

        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement(ns + "Package",
                new XAttribute(XNamespace.Xmlns + "uap", uap),
                new XAttribute(XNamespace.Xmlns + "uap3", uap3),
                new XAttribute(XNamespace.Xmlns + "uap4", uap4),
                new XAttribute(XNamespace.Xmlns + "uap10", uap10),
                new XAttribute(XNamespace.Xmlns + "desktop6", desktop6),
                new XAttribute(XNamespace.Xmlns + "rescap", rescap),
                new XAttribute("IgnorableNamespaces", "uap uap3 uap4 uap10 desktop6 rescap"),

                new XElement(ns + "Identity",
                    new XAttribute("Name", PackageIdentityName),
                    new XAttribute("Publisher", PackagePublisher),
                    new XAttribute("Version", typeof(XboxFullScreenStartupService).Assembly.GetName().Version!.ToString(4)),
                    new XAttribute("ProcessorArchitecture", "x64")),

                properties,

                new XElement(ns + "Dependencies",
                    new XElement(ns + "TargetDeviceFamily",
                        new XAttribute("Name", "Windows.Desktop"),
                        new XAttribute("MinVersion", "10.0.19041.0"),
                        new XAttribute("MaxVersionTested", "10.0.26300.0"))),

                new XElement(ns + "Resources",
                    new XElement(ns + "Resource", new XAttribute("Language", "zh-cn")),
                    new XElement(ns + "Resource", new XAttribute("Language", "en-us"))),

                new XElement(ns + "Applications",
                    new XElement(ns + "Application",
                        new XAttribute("Id", ApplicationId),
                        new XAttribute("Executable", exeName),
                        new XAttribute(uap10 + "TrustLevel", "mediumIL"),
                        new XAttribute(uap10 + "RuntimeBehavior", "win32App"),
                        new XAttribute(uap10 + "Parameters", Argument),
                        new XElement(uap + "VisualElements",
                            new XAttribute("DisplayName", "Game Locker"),
                            new XAttribute("Description", "Game Locker Xbox 全屏体验大屏游戏库"),
                            new XAttribute("BackgroundColor", "#060911"),
                            new XAttribute("Square150x150Logo", logoRelativePath),
                            new XAttribute("Square44x44Logo", logoRelativePath)),
                        new XElement(ns + "Extensions",
                            new XElement(uap3 + "Extension",
                                new XAttribute("Category", "windows.appExtension"),
                                new XElement(uap3 + "AppExtension",
                                    new XAttribute("Name", "windows.gamingApp"),
                                    new XAttribute("Id", "GameLocker"),
                                    new XAttribute("DisplayName", "Game Locker"),
                                    new XAttribute("Description", "Game Locker"),
                                    new XAttribute("PublicFolder", "Public")))))),

                new XElement(ns + "Capabilities",
                    new XElement(rescap + "Capability", new XAttribute("Name", "runFullTrust")),
                    new XElement(rescap + "Capability", new XAttribute("Name", "unvirtualizedResources")),
                    new XElement(uap4 + "CustomCapability", new XAttribute("Name", "Microsoft.appCategory.gamingHome_8wekyb3d8bbwe")))));

        doc.Save(manifestPath);
    }

    private const string SccdFileName = "GameLocker.gamingHome.sccd";
    private const string SccdXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <CustomCapabilityDescriptor xmlns="http://schemas.microsoft.com/appx/2018/sccd" xmlns:s="http://schemas.microsoft.com/appx/2018/sccd">
          <CustomCapabilities>
            <CustomCapability Name="Microsoft.appCategory.gamingHome_8wekyb3d8bbwe"></CustomCapability>
          </CustomCapabilities>
          <AuthorizedEntities AllowAny="true"/>
          <Catalog>0000</Catalog>
        </CustomCapabilityDescriptor>
        """;

    private static void EnsureGamingHomeSccd(string appDir, string stagingDir)
    {
        try
        {
            var inStaging = Path.Combine(stagingDir, SccdFileName);
            File.WriteAllText(inStaging, SccdXml, new System.Text.UTF8Encoding(false));
        }
        catch { }

        try
        {
            var inAppDir = Path.Combine(appDir, SccdFileName);
            if (!File.Exists(inAppDir))
                File.WriteAllText(inAppDir, SccdXml, new System.Text.UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            DebugLog.Write("[Xbox FSE] 写入程序目录 .sccd 失败（若已在安装目录内置可忽略）：" + ex.Message);
        }
    }

    private static void WriteFallbackPng(string path)
    {
        using var bmp = new System.Drawing.Bitmap(44, 44);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
            g.Clear(System.Drawing.Color.FromArgb(255, 16, 26, 48));
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    private static void ClearDirectHomeAttempt()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(GamingConfigKey, writable: true);
            key?.DeleteValue(DirectHomeValue, false);
        }
        catch { }
    }

    internal static bool ShouldPreferRegisteredHome(string? current, string? registered, string? attempted) =>
        !string.IsNullOrWhiteSpace(registered)
        && string.Equals(current, DefaultXboxHomeApp, StringComparison.OrdinalIgnoreCase)
        && !string.Equals(registered, attempted, StringComparison.OrdinalIgnoreCase);

    private static void PreferRegisteredHome(string? registered)
    {
        // 仅替换原版 Xbox。系统拒绝该包或用户重新选择 Xbox 后，不在每次登录时反复覆盖。
        if (registered is null || !IsSystemFseSupported() || !CanSetSystemFse()) return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(GamingConfigKey, writable: true);
            if (key is null || !ShouldPreferRegisteredHome(key.GetValue(GamingHomeAppValue) as string,
                registered, key.GetValue(DirectHomeValue) as string)) return;

            key.SetValue(DirectHomeValue, registered);
            key.SetValue(GamingHomeAppValue, registered);
            if (!string.Equals(key.GetValue(GamingHomeAppValue) as string, registered, StringComparison.OrdinalIgnoreCase)
                || !CanSetSystemFse())
                RestoreXboxFallback();
            else
                DebugLog.Write($"[Xbox FSE] 已选择 Game Locker 主页 {registered}");
        }
        catch (Exception ex)
        {
            DebugLog.Write("[Xbox FSE] 无法选择 Game Locker 主页：" + ex.Message);
            RestoreXboxFallback();
        }
    }

    private static bool RestoreXboxFallback()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(GamingConfigKey, writable: true);
            if (key?.GetValue(DirectHomeValue) is not string attempted) return false;
            var current = key.GetValue(GamingHomeAppValue) as string;
            if (!string.IsNullOrWhiteSpace(current) && !string.Equals(current, attempted, StringComparison.OrdinalIgnoreCase))
                return false;
            key.SetValue(GamingHomeAppValue, DefaultXboxHomeApp);
            // 若已有登录计划任务，关闭系统开机自动拉起原版 Xbox，由登录任务直接启动 Game Locker，杜绝开机出现 Xbox 应用
            if (HasLogonTask())
                key.SetValue(StartupToGamingHomeValue, 0, RegistryValueKind.DWord);
            DebugLog.Write("[Xbox FSE] Windows 未能使用 Game Locker 主页，已回退兼容切换并由登录任务接管开机直达");
            return true;
        }
        catch (Exception ex) { DebugLog.Write("[Xbox FSE] 恢复 Xbox 主页失败：" + ex.Message); }
        return false;
    }

    internal static bool TryEnterGamingHome() =>
        TryEnterGamingHome(IsSystemFseActive, IsSystemFseSupported,
            () => CanSetSystemFse() && TrySetSystemFse(true).Ok, RestoreXboxFallback);

    internal static bool TryEnterGamingHome(Func<bool> active, Func<bool> supported,
        Func<bool> enter, Func<bool> restoreFallback)
    {
        if (active()) return true;
        if (!supported()) return false;
        if (enter()) return true;
        // 有的系统会在实际切换时才拒绝自定义主页，只在本程序设置的主页上回退一次。
        return active() || (restoreFallback() && enter());
    }

    private static void ApplyGamingConfigurationRegistry(bool enable, string? registeredAumid = null)
    {
        using var key = Registry.CurrentUser.CreateSubKey(GamingConfigKey, writable: true);
        if (key is null) return;

        if (enable)
        {
            var prevHome = key.GetValue(GamingHomeAppValue) as string;
            if (key.GetValue(BackupHomeAppValue) is null)
                key.SetValue(BackupHomeAppValue, prevHome ?? DefaultXboxHomeApp, RegistryValueKind.String);
            if (key.GetValue(BackupStartupValue) is null)
            {
                var prevStartup = key.GetValue(StartupToGamingHomeValue) is int s ? s : 0;
                key.SetValue(BackupStartupValue, prevStartup, RegistryValueKind.DWord);
            }
            if (key.GetValue(BackupSwitcherValue) is null)
            {
                var prevSwitcher = key.GetValue(ShowOnDesktopSwitcherValue) is int sw ? sw : 0;
                key.SetValue(BackupSwitcherValue, prevSwitcher, RegistryValueKind.DWord);
            }

            if (!string.IsNullOrWhiteSpace(registeredAumid))
            {
                // 直接将系统游戏主页替换为 Game Locker，开机由 Windows FSE 原生直达本体，不再启动原版 Xbox 应用
                key.SetValue(DirectHomeValue, registeredAumid, RegistryValueKind.String);
                key.SetValue(GamingHomeAppValue, registeredAumid, RegistryValueKind.String);
                key.SetValue(StartupToGamingHomeValue, 1, RegistryValueKind.DWord);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(prevHome))
                    key.SetValue(GamingHomeAppValue, DefaultXboxHomeApp, RegistryValueKind.String);
                var currentHome = key.GetValue(GamingHomeAppValue) as string;
                var isDefaultXbox = string.Equals(currentHome, DefaultXboxHomeApp, StringComparison.OrdinalIgnoreCase);
                // 若当前主页仍是原版 Xbox 且本机已有登录任务，绝不开启系统级 StartupToGamingHome，防止开机拉起 Xbox 应用
                var enableSystemStartup = !isDefaultXbox || !HasLogonTask();
                key.SetValue(StartupToGamingHomeValue, enableSystemStartup ? 1 : 0, RegistryValueKind.DWord);
            }
            key.SetValue(ShowOnDesktopSwitcherValue, 1, RegistryValueKind.DWord);
        }
        else
        {
            key.DeleteValue(DirectHomeValue, false);
            if (key.GetValue(BackupHomeAppValue) is string origHome)
            {
                key.SetValue(GamingHomeAppValue, origHome, RegistryValueKind.String);
                key.DeleteValue(BackupHomeAppValue, false);
            }
            if (key.GetValue(BackupStartupValue) is int origStartup)
            {
                key.SetValue(StartupToGamingHomeValue, origStartup, RegistryValueKind.DWord);
                key.DeleteValue(BackupStartupValue, false);
            }
            if (key.GetValue(BackupSwitcherValue) is int origSwitcher)
            {
                key.SetValue(ShowOnDesktopSwitcherValue, origSwitcher, RegistryValueKind.DWord);
                key.DeleteValue(BackupSwitcherValue, false);
            }
        }
    }

    private const uint WmClose = 0x0010;
    private const int SwHide = 0;

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

    /// <summary>
    /// 立即隐藏并关闭系统 FSE 默认拉起的 Xbox 客户端界面进程（不碰 GameBar 与系统组件），
    /// 避免每次切入全屏体验时 Xbox 应用弹出抢屏或残留在任务切换器里。
    /// </summary>
    internal static int CloseDefaultXboxHomeProcesses(nint hintWindow = 0)
    {
        if (hintWindow != IntPtr.Zero)
        {
            try
            {
                ShowWindowAsync(hintWindow, SwHide);
                PostMessage(hintWindow, WmClose, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }
        }

        var closed = 0;
        foreach (var name in new[] { "XboxPcApp", "XboxPcAppFeO", "XboxPcAppCE", "XboxPcAppFT", "XboxApp" })
        {
            try
            {
                foreach (var proc in Process.GetProcessesByName(name))
                {
                    try
                    {
                        if (proc.HasExited) continue;
                        if (proc.MainWindowHandle != IntPtr.Zero)
                        {
                            ShowWindowAsync(proc.MainWindowHandle, SwHide);
                            PostMessage(proc.MainWindowHandle, WmClose, IntPtr.Zero, IntPtr.Zero);
                        }
                        proc.Kill(entireProcessTree: false);
                        closed++;
                    }
                    catch { }
                    finally { proc.Dispose(); }
                }
            }
            catch { }
        }
        return closed;
    }

    // ---- 5. 单实例唤醒事件（从 Windows FSE / 托盘快速唤醒大屏窗口） ----

    internal static EventWaitHandle? OpenActivationEvent(string name = ActivateEventName)
    {
        try
        {
            return new EventWaitHandle(false, EventResetMode.AutoReset, name);
        }
        catch (Exception ex)
        {
            DebugLog.Write("[Xbox FSE] 打开唤醒事件失败：" + ex.Message);
            return null;
        }
    }

    internal static string BuildStatusSummary(bool enabled)
    {
        if (!enabled)
        {
            return IsSystemFseSupported()
                ? "开机直达全屏游戏库（需一次管理员授权）"
                : "全屏显示游戏库";
        }

        var registered = IsRegisteredAsGamingHomeApp();
        var active = IsSystemFseActive();
        if (registered && active)
            return "已进入全屏游戏库，开机自动启动";
        if (registered)
            return "开机自动进入全屏游戏库";
        return "已开启全屏游戏库";
    }

    internal static bool OpenSystemFseSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:gaming-fullscreenexperience") { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            DebugLog.Write("[Xbox FSE] 打开系统设置失败：" + ex.Message);
            return false;
        }
    }
}
