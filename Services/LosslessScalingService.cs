using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using GameLocker.Models;
using Microsoft.Win32;

namespace GameLocker.Services;

/// <summary>
/// 小黄鸭（Lossless Scaling，Steam appid 993090）联动小组件的领域逻辑：
/// 检测安装位置（手动指定优先，其次按 Steam 库自动查找）、启动/唤醒、查询运行状态，
/// 以及"开关插帧"——启动小黄鸭并最小化后，把前台切回按 A 之前的那款游戏，
/// 再发送小黄鸭的默认补帧热键（Ctrl+Alt+S）；再按一次 A 即发送同一热键关闭插帧。
/// 在启动前可按编辑页勾选把游戏配置与优化项写进 Settings.xml；游戏需为无边框窗口化，插帧才会生效。
/// </summary>
public static partial class LosslessScalingService
{
    /// <summary>Steam 商店 appid（Lossless Scaling）</summary>
    private const string SteamAppId = "993090";

    /// <summary>小黄鸭默认补帧热键：Ctrl+Alt+S</summary>
    private const int ScaleHotkeyMods = KeySendService.ModCtrl | KeySendService.ModAlt;
    private const int ScaleHotkeyKey = 0x53;

    /// <summary>开关插帧的结果（供调用方决定提示文案）</summary>
    public enum ScaleResult
    {
        /// <summary>未检测到小黄鸭：既没手动指定，Steam 库里也没找到</summary>
        NotInstalled,
        /// <summary>启动失败（路径不可执行 / Steam 未安装）</summary>
        LaunchFailed,
        /// <summary>没找到可缩放的游戏窗口：只打开并最小化小黄鸭，不发送热键</summary>
        NoGame,
        /// <summary>游戏窗口切不回前台（被前台锁定拒绝）：不发送热键，避免缩放到错误窗口</summary>
        FocusFailed,
        /// <summary>已发送热键：插帧已开启</summary>
        FrameGenOn,
        /// <summary>已发送热键：插帧已关闭</summary>
        FrameGenOff,
        /// <summary>热键发出去了，但插帧状态没有变化（小黄鸭没响应注入的热键）</summary>
        ToggleFailed,
        HostRunning,
        BusyWithOtherEngine
    }

    private static string? _detectedExe;
    private static bool _detectedOnce;
    private static int _activating;

    // ---- 插帧引擎 ----
    public const string EngineLsfg = "LSFG";
    public const string EngineXess = "XESS";
    public const string EngineFsr3 = "FSR3";

    /// <summary>小黄鸭开始插帧后 GPU 占用会明显升高（实测约 65%），空闲时为 0；用作真实状态判据</summary>
    private const double GpuBusyThreshold = 5.0;

    /// <summary>刚切换完的这段时间内再按 A 直接忽略：GPU 计数还在沉降，此时切换会把刚生效的结果切回去</summary>
    private const int ToggleCooldownMs = 1200;

    private static long _lastToggleAt = -(1 << 30);

    private static readonly object GpuLock = new();
    private static IntPtr _gpuQuery;
    private static IntPtr _gpuCounter;
    private static int _gpuPid;
    private static int _gpuCollects;
    private static long _gpuLastCollect;
    private static double _gpuValue = -1;

    /// <summary>
    /// 上次成功切换后的插帧状态。小黄鸭的输出层窗口只在被缩放的游戏处于前台时存在，
    /// 一离开游戏（例如回到启动器按 A）就会被销毁，但小黄鸭内部的开关状态仍然保留，
    /// 重新切回游戏又会自动恢复。因此磁贴显示要结合"实测覆盖层 + 上次成功状态"。
    /// </summary>
    private static bool _frameGenState;

    /// <summary>仅小黄鸭 LSFG 的插帧状态（磁贴按引擎区分显示）</summary>
    public static bool IsLsfgScaling
    {
        get
        {
            if (!IsRunning)
            {
                _frameGenState = false;
                _scalingWindow = IntPtr.Zero;
                return false;
            }
            if (IsOverlayVisible) return true;
            if (_frameGenState && _scalingWindow != IntPtr.Zero && !IsWindow(_scalingWindow))
            {
                // 上一次被缩放的游戏窗口已关闭，小黄鸭会自动退出缩放状态，避免新开游戏时误判为仍在插帧
                _frameGenState = false;
                _scalingWindow = IntPtr.Zero;
                return false;
            }
            return _frameGenState;
        }
    }

    /// <summary>
    /// 覆盖层当前是否可见。注意：只有目标游戏处于前台时它才存在，
    /// 判定真实状态必须在把游戏切回前台之后再做（见 <see cref="ActivateAsync"/>）。
    /// </summary>
    private static bool IsOverlayVisible
    {
        get
        {
            foreach (var pid in RunningProcessIds())
                if (HasOverlay(pid)) return true;
            return false;
        }
    }

    /// <summary>是否正在执行开关插帧（防重入）</summary>
    public static bool IsActivating => Volatile.Read(ref _activating) == 1;

    /// <summary>
    /// 最近一次打开/收起小黄鸭时是否没能最小化它的窗口。
    /// 小黄鸭若以管理员身份运行（它自己的"以管理员身份启动"选项），普通权限的启动器无法操作它的窗口。
    /// </summary>
    public static bool MinimizeBlocked { get; private set; }

    /// <summary>是否已安装：Frayxel 引擎检查内置运行时，小黄鸭引擎检查手动路径或 Steam 库</summary>
    public static bool IsInstalled(LaunchItem item) =>
        UsesFrayxel(item) ? IsFrayxelInstalled : DetectExe(item) is not null;

    /// <summary>小黄鸭进程是否正在运行</summary>
    public static bool IsRunning
    {
        get
        {
            try
            {
                var ps = Process.GetProcessesByName("LosslessScaling");
                try { return ps.Length > 0; }
                finally { foreach (var p in ps) p.Dispose(); }
            }
            catch { return false; }
        }
    }

    /// <summary>
    /// 解析可执行文件路径：手动指定优先（支持直接给目录），否则按 Steam 安装信息查找并缓存。
    /// </summary>
    public static string? DetectExe(LaunchItem item)
    {
        var manual = item.LosslessPath;
        if (!string.IsNullOrWhiteSpace(manual))
        {
            var path = manual.Trim();
            try
            {
                if (Directory.Exists(path)) path = Path.Combine(path, "LosslessScaling.exe");
                if (File.Exists(path)) return path;
            }
            catch { /* 非法路径：继续走自动检测 */ }
        }

        if (_detectedOnce) return _detectedExe;
        _detectedOnce = true;
        _detectedExe = DetectFromSteam();
        DebugLog.Write($"小黄鸭: 自动检测结果={_detectedExe ?? "(未安装)"}");
        return _detectedExe;
    }

    /// <summary>清除自动检测缓存（编辑页改了手动路径后调用，让磁贴立即反映状态）</summary>
    public static void InvalidateCache()
    {
        _detectedOnce = false;
        _detectedExe = null;
    }

    // ---- 配置（Game Profiles）----

    /// <summary>小黄鸭用户配置：游戏配置名 + 绑定的可执行文件（Path 为空=全局配置）</summary>
    public sealed record ProfileInfo(string Title, string? Path);

    /// <summary>小黄鸭的 Settings.xml（保存全部 Game Profiles）</summary>
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Lossless Scaling", "Settings.xml");

    /// <summary>读取小黄鸭的配置列表（按 Settings.xml 顺序；未安装/读取失败返回空）</summary>
    public static IReadOnlyList<ProfileInfo> ReadProfiles()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return [];
            var doc = XDocument.Load(SettingsPath);
            return doc.Root?.Element("GameProfiles")?.Elements("Profile")
                .Select(p => new ProfileInfo(
                    ((string?)p.Element("Title"))?.Trim() ?? "",
                    ((string?)p.Element("Path"))?.Trim()))
                .Where(p => p.Title.Length > 0)
                .ToList() ?? [];
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Lossless] 读取配置失败: {ex.Message}");
            return [];
        }
    }

    /// <summary>
    /// 把选中的配置参数应用到当前游戏：优先写进与游戏 exe/标题匹配的配置，
    /// 没有匹配项则写进「默认 / Default」配置。Title/Path 保留目标自己的，AutoScale 系列也不复制，
    /// 避免小黄鸭在发送热键前就自动开启缩放（那样 A 键反而会把它关掉）。
    /// 写文件须在小黄鸭启动前完成，运行中的实例不会重读配置。
    /// </summary>
    public static bool ApplyProfile(string? title, ForegroundWatcherService.ForegroundApp? app, LaunchItem? item = null)
    {
        if (app is null || string.IsNullOrWhiteSpace(title)) return false;
        try
        {
            if (!File.Exists(SettingsPath)) return false;
            var doc = XDocument.Load(SettingsPath);
            var profiles = doc.Root?.Element("GameProfiles")?.Elements("Profile").ToList();
            if (profiles is null || profiles.Count == 0) return false;

            var selected = profiles.FirstOrDefault(p => string.Equals(
                ((string?)p.Element("Title"))?.Trim(), title, StringComparison.OrdinalIgnoreCase));
            if (selected is null) return false; // 配置已在小黄鸭里被删除

            var target = FindProfileForGame(profiles, app)
                ?? ResolveTargetProfile(profiles, null);
            if (target is null) return false;

            var changed = false;
            if (!ReferenceEquals(target, selected))
            {
                // 目标配置的 Title/Path/AutoScale 保持原样，其余参数整体替换为选中配置的
                var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "Title", "Path", "AutoScale", "AutoScaleDelay"
                };
                foreach (var e in target.Elements().Where(e => !keep.Contains(e.Name.LocalName)).ToList())
                    e.Remove();
                foreach (var e in selected.Elements().Where(e => !keep.Contains(e.Name.LocalName)))
                    target.Add(new XElement(e));
                changed = true;
            }

            if (RepairSettingsDocument(doc))
                changed = true;

            if (changed)
            {
                SaveSettings(doc);
                DebugLog.Write($"小黄鸭: 应用配置「{title}」→「{(string?)target.Element("Title")}」（游戏={app.ProcessName}）");
            }
            return true;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"小黄鸭: 应用配置失败「{title}」：{ex.Message}");
            return false;
        }
    }

    /// <summary>找出与前台游戏匹配的配置：Path 可是完整路径、exe 文件名或窗口标题（与小黄鸭自身规则一致）</summary>
    private static XElement? FindProfileForGame(
        List<XElement> profiles, ForegroundWatcherService.ForegroundApp app)
    {
        var exeName = app.ProcessName + ".exe";
        foreach (var p in profiles)
        {
            var path = ((string?)p.Element("Path"))?.Trim();
            if (string.IsNullOrEmpty(path)) continue;
            if (!string.IsNullOrWhiteSpace(app.ExePath)
                && string.Equals(path, app.ExePath, StringComparison.OrdinalIgnoreCase))
                return p;
            var file = FileNameOf(path);
            if (string.Equals(file, exeName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(file, app.ProcessName, StringComparison.OrdinalIgnoreCase))
                return p;
            if (string.Equals(path, app.Title, StringComparison.OrdinalIgnoreCase)) return p;
        }
        return null;
    }

    /// <summary>把 Path 里的文件名取出来（配置里可能只写 exe 名，也可能是完整路径）</summary>
    private static string FileNameOf(string path)
    {
        try { return Path.GetFileName(path.Replace('/', '\\')); }
        catch { return ""; }
    }

    /// <summary>保存 Settings.xml（缩进与编码保持小黄鸭可读；写失败向上抛给调用方记录日志）</summary>
    private static void SaveSettings(XDocument doc)
    {
        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "  ",
            Encoding = new UTF8Encoding(false)
        };
        using var stream = File.Create(SettingsPath);
        using var writer = XmlWriter.Create(stream, settings);
        doc.Save(writer);
    }

    /// <summary>启动/唤醒小黄鸭：手动指定或检测到的 exe 直接启动，否则交给 Steam 协议拉起</summary>
    public static bool Launch(LaunchItem item)
    {
        RepairSettingsXmlIfNeeded();
        var exe = DetectExe(item);
        if (exe is not null)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
                    UseShellExecute = true
                });
                return true;
            }
            catch (Exception ex) { Debug.WriteLine($"[Lossless] 启动失败: {ex.Message}"); }
        }

        // 回退：Steam 已安装本游戏时用协议启动（exe 路径找不到时仍可拉起）
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = $"steam://rungameid/{SteamAppId}",
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Lossless] Steam 协议启动失败: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 开关插帧（须在 UI 线程调用）：先记下目标游戏窗口 → 未运行时启动小黄鸭并尽快最小化 →
    /// 收起启动器、把游戏切回前台 → 等小黄鸭的输出层（插帧画面）恢复后判定当前状态 →
    /// 发送小黄鸭热键朝相反方向切换。没找到游戏窗口时只打开小黄鸭，不发热键。
    /// </summary>
    private static IntPtr _scalingWindow;

    public static Task<ScaleResult> ActivateAsync(LaunchItem item, Func<IntPtr, bool>? acceptsTarget = null) =>
        ActivateCoreAsync(item, resolveTarget: null, acceptsTarget: acceptsTarget, forceEnableOnly: false);

    /// <summary>
    /// 画面卡片「自动小黄鸭」专用入口：由调用方直接解析当前游戏的真实窗口（不依赖可能已暂停的主页前台轮询），
    /// 仅在存在有效游戏窗口时拉起小黄鸭，并且严格只保证开启插帧（已开启时直接返回，不会误关）。
    /// </summary>
    internal static Task<ScaleResult> EnsureFrameGenOnAsync(
        LaunchItem item, Func<IntPtr> resolveTarget, Func<IntPtr, bool>? acceptsTarget = null) =>
        ActivateCoreAsync(item, resolveTarget: resolveTarget, acceptsTarget: acceptsTarget, forceEnableOnly: true);

    private static async Task<ScaleResult> ActivateCoreAsync(
        LaunchItem item,
        Func<IntPtr>? resolveTarget,
        Func<IntPtr, bool>? acceptsTarget,
        bool forceEnableOnly)
    {
        if (Interlocked.Exchange(ref _activating, 1) == 1)
        {
            var busy = UsesFrayxel(item) ? IsFrayxelScaling : IsLsfgScaling;
            return busy ? ScaleResult.FrameGenOn : ScaleResult.FrameGenOff;
        }
        try
        {
            if (UsesFrayxel(item))
                return await ActivateFrayxelAsync(item, resolveTarget, acceptsTarget, forceEnableOnly);

            if (IsFrayxelRunning)
                return ScaleResult.BusyWithOtherEngine;

            if (!IsInstalled(item)) return ScaleResult.NotInstalled;

            // 刚切换完的一瞬间再按 A：GPU 计数还停留在旧值上，此时切换方向会算错，
            // 把刚生效的开关又切回去（表现为"慢一拍"）。冷却期内直接按上次结果回报。
            if (!forceEnableOnly && Environment.TickCount64 - _lastToggleAt < ToggleCooldownMs)
            {
                var current = _frameGenState;
                DebugLog.Write($"小黄鸭: 距上次切换 {Environment.TickCount64 - _lastToggleAt}ms，忽略本次按键（状态={(current ? "开" : "关")}）");
                return current ? ScaleResult.FrameGenOn : ScaleResult.FrameGenOff;
            }

            // 必须在启动小黄鸭之前确定目标游戏窗口：小黄鸭一启动就会抢占前台，
            // 前台记录随之变成小黄鸭自己，之后再取会把热键发给小黄鸭（表现为"只打开了小黄鸭"）。
            ForegroundWatcherService.ForegroundApp? app;
            IntPtr target;
            string targetName;
            if (resolveTarget is not null)
            {
                target = resolveTarget();
                app = target != IntPtr.Zero && IsWindow(target) ? DescribeWindowApp(target) : null;
                targetName = app is not null ? $"{app.ProcessName} hwnd={target}" : $"(未匹配 hwnd={target})";
                if (target == IntPtr.Zero || !IsWindow(target))
                {
                    DebugLog.Write($"小黄鸭: 自动开启前未找到有效游戏窗口（{targetName}），跳过启动");
                    return ScaleResult.NoGame;
                }
            }
            else
            {
                app = ForegroundWatcherService.Current;
                target = FindTargetGameWindow(app, out targetName);
                // 若主页前台轮询已暂停或尚未追上，回退到 WinEvent 实时记录的插帧候选窗口
                if (target == IntPtr.Zero)
                {
                    ForegroundWatcherService.RefreshFrameGenTarget();
                    var candidate = ForegroundWatcherService.FrameGenTargetWindow;
                    if (candidate != IntPtr.Zero && IsWindow(candidate))
                    {
                        var candidateApp = DescribeWindowApp(candidate);
                        if (candidateApp is not null
                            && !string.Equals(candidateApp.ProcessName, "LosslessScaling", StringComparison.OrdinalIgnoreCase)
                            && TrainerService.IsGameLikeProcess(candidate, candidateApp.ProcessName))
                        {
                            app = candidateApp;
                            target = candidate;
                            targetName = $"{candidateApp.ProcessName} hwnd={candidate}";
                        }
                    }
                }
            }

            if (acceptsTarget is not null && !acceptsTarget(target))
                return ScaleResult.NoGame;
            if (!forceEnableOnly && acceptsTarget is not null && IsLsfgScaling && _scalingWindow != target)
                return ScaleResult.NoGame;

            // 若刚同步过 Settings.xml 且小黄鸭正处于后台空闲，先温和关闭使其启动时重读最新参数
            if (_pendingXmlReload && IsRunning && !IsLsfgScaling)
            {
                TryCloseIdleProcess();
                _pendingXmlReload = false;
            }

            var running = IsRunning;
            var hasGame = target != IntPtr.Zero && IsWindow(target);

            // 选中的配置要在小黄鸭启动前写进 Settings.xml；已在运行时它不会重读，留待下次启动生效。
            if (!running && hasGame && !string.IsNullOrWhiteSpace(item.LosslessProfile))
                ApplyProfile(item.LosslessProfile, app, item);

            if (!running)
            {
                var launchedAt = Environment.TickCount64; // 从发起启动开始计时（含冷启动全过程）
                var startsMinimized = StartsMinimizedInSettings();
                if (!Launch(item)) return ScaleResult.LaunchFailed;

                // 小黄鸭启动时窗口会闪一下：先把启动器收起并解除呼出自动暂停、游戏切回前台，
                // 让它的窗口尽量被游戏盖住；随后一旦出现窗口就立刻最小化（无感）。
                if (hasGame)
                {
                    if (App.Main is { } main) await main.HideToTrayAndResumeGameAsync(animate: false);
                    if (!IsWindowOrOwnedForeground(target)) BringToForeground(target);
                }
                if (!await WaitRunningAsync(12000)) return ScaleResult.LaunchFailed;

                bool windowReady;
                if (startsMinimized)
                {
                    // 已开启"启动时最小化/最小化到托盘"时不会出现可见主窗口，避免空等 18 秒
                    await MinimizeAsapAsync(2200);
                    windowReady = false;
                    var elapsedMin = Environment.TickCount64 - launchedAt;
                    if (elapsedMin < 3200) await Task.Delay((int)(3200 - elapsedMin));
                }
                else
                {
                    await MinimizeAsapAsync(6000);
                    // 等主窗口出现后再留一点时间给小黄鸭初始化热键监听
                    windowReady = await WaitWindowReadyAsync(4000);
                    if (windowReady) await Task.Delay(1200);
                    var elapsed = Environment.TickCount64 - launchedAt;
                    if (elapsed < 3500) await Task.Delay((int)(3500 - elapsed));
                }

                // Steam 间接拉起或提权重启时可能短暂更换 PID，确认新实例已就绪
                if (!IsRunning && await WaitRunningAsync(5000))
                {
                    await MinimizeAsapAsync(2500);
                    await Task.Delay(1500);
                }
                if (!IsRunning) return ScaleResult.LaunchFailed;

                _frameGenState = false; // 刚启动的小黄鸭尚未开启插帧
                _scalingWindow = IntPtr.Zero;
                DebugLog.Write($"小黄鸭: 启动就绪 窗口={windowReady} 托盘启动={startsMinimized} 用时={Environment.TickCount64 - launchedAt}ms 最小化失败={MinimizeBlocked} 目标={targetName}");
            }

            // 冷启动耗时数秒，期间游戏可能从启动画/加载窗切换到正式渲染主窗口：重新解析一次最新窗口
            if (resolveTarget is not null)
            {
                var refreshed = resolveTarget();
                if (refreshed != IntPtr.Zero && IsWindow(refreshed))
                {
                    if (refreshed != target)
                    {
                        var refreshedApp = DescribeWindowApp(refreshed);
                        target = refreshed;
                        targetName = refreshedApp is not null
                            ? $"{refreshedApp.ProcessName} hwnd={refreshed}"
                            : $"hwnd={refreshed}";
                        DebugLog.Write($"小黄鸭: 游戏窗口已切换，更新目标={targetName}");
                    }
                    hasGame = true;
                }
                else if (!IsWindow(target))
                {
                    hasGame = false;
                }
            }

            // 没有可缩放的游戏窗口：热键发了也没用（小黄鸭只会缩放前台窗口），只打开并最小化
            if (!hasGame)
            {
                MinimizeBlocked = !MinimizeWindows();
                DebugLog.Write($"小黄鸭: 未找到游戏窗口（目标={targetName}），已打开并最小化（最小化失败={MinimizeBlocked}），不发送热键");
                return ScaleResult.NoGame;
            }

            // 收起启动器并解除自动暂停，再收起小黄鸭主窗口并把游戏切回前台（避免小黄鸭捕获到已挂起的游戏进程或暂停遮罩）
            if (App.Main is { } mainWin) await mainWin.HideToTrayAndResumeGameAsync(animate: false);
            MinimizeBlocked = !MinimizeWindows();
            await Task.Delay(180);
            if (!IsWindowOrOwnedForeground(target))
            {
                BringToForeground(target);
                await Task.Delay(400);
            }

            // 前台必须真的是游戏：否则热键会让小黄鸭去缩放别的窗口（例如它自己）
            if (!IsWindowOrOwnedForeground(target))
            {
                BringToForeground(target);
                await Task.Delay(350);
            }
            if (!IsWindowOrOwnedForeground(target))
            {
                var fg = GetForegroundWindow();
                var fgApp = fg != IntPtr.Zero ? DescribeWindowApp(fg) : null;
                DebugLog.Write($"小黄鸭: 切回游戏窗口失败（目标={targetName} 当前前台={fgApp?.ProcessName ?? "无"} hwnd={fg} 最小化失败={MinimizeBlocked}），未发送热键");
                return ScaleResult.FocusFailed;
            }

            // 覆盖层只为"被缩放的那个窗口"创建，切回游戏后实测若已在插帧（含小黄鸭自带 AutoScale 已生效）则纠偏为开。
            if (running || IsAnyOverlayVisible())
            {
                var probeMs = running ? 1600 : 800;
                if (await WaitScalingStableAsync(true, probeMs, 2, "切回游戏后确认插帧状态"))
                    _frameGenState = true;
                else if (forceEnableOnly)
                    _frameGenState = false;
            }

            if (forceEnableOnly && _frameGenState)
            {
                _scalingWindow = target;
                DebugLog.Write($"小黄鸭: 自动开启检测到目标已在插帧，保持开启（目标={targetName}）");
                return ScaleResult.FrameGenOn;
            }

            var desired = forceEnableOnly || !_frameGenState;
            var hotkey = ReadScaleHotkey();
            var pidsNow = RunningProcessIds();
            DebugLog.Write($"小黄鸭: 切换前状态={(_frameGenState ? "开" : "关")} 期望={(desired ? "开" : "关")} 热键={hotkey.Label}(xml={hotkey.FromSettings}) " +
                           $"GPU={GpuValue(pidsNow):0.#}% 覆盖层={(IsAnyOverlayVisible() ? "在" : "无")} 目标={targetName}");
            var ok = await ToggleAsync(target, desired, targetName, hotkey, resolveTarget, acceptsTarget);
            if (ok) _scalingWindow = desired ? target : IntPtr.Zero;
            return ok
                ? desired ? ScaleResult.FrameGenOn : ScaleResult.FrameGenOff
                : ScaleResult.ToggleFailed;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Lossless] 开关插帧失败: {ex.Message}");
            return ScaleResult.LaunchFailed;
        }
        finally { Volatile.Write(ref _activating, 0); }
    }

    /// <summary>
    /// 发送插帧热键并把状态切到期望值。GPU 计数器约 1s 才刷新一次、关闭后还会短暂残留高值，
    /// 所以发完必须按"连续采样"确认，不能刚发完就判失败；确认成功才记冷却，
    /// 确认状态完全没变才补发一次（避免把已经生效的切换又切回去）。
    /// </summary>
    private static async Task<bool> ToggleAsync(
        IntPtr target,
        bool desired,
        string targetName,
        ScaleHotkey hotkey,
        Func<IntPtr>? resolveTarget,
        Func<IntPtr, bool>? acceptsTarget)
    {
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            if (resolveTarget is not null && (!IsWindow(target) || !IsWindowOrOwnedForeground(target)))
            {
                var refreshed = resolveTarget();
                if (refreshed != IntPtr.Zero && IsWindow(refreshed)) target = refreshed;
            }
            if (!IsWindowOrOwnedForeground(target))
            {
                BringToForeground(target);
                await Task.Delay(450);
            }
            if (acceptsTarget is not null && (!IsWindowOrOwnedForeground(target) || !acceptsTarget(target))) return false;
            var injected = await KeySendService.SendAsync(hotkey.Key, hotkey.Mods);
            // 小黄鸭处理热键 + GPU 计数器刷新都要时间（约 1s 一次采样），先留出沉降时间，
            // 否则刚发完读到的还是切换前的旧值，会把"已生效"误判成"没生效"。
            await Task.Delay(600);
            var ok = await WaitScalingStableAsync(desired, 4000, desired ? 2 : 3,
                $"插帧热键 第{attempt}次({(desired ? "开" : "关")})");
            var pids = RunningProcessIds();
            DebugLog.Write($"小黄鸭: 插帧热键({hotkey.Label}) 第{attempt}次 injected={injected} " +
                           $"期望={(desired ? "开" : "关")} 实际={(IsScalingNow(pids) ? "开" : "关")} " +
                           $"GPU={GpuValue(pids):0.#}% 覆盖层={(IsAnyOverlayVisible() ? "在" : "无")} 目标={targetName}");
            if (ok)
            {
                _lastToggleAt = Environment.TickCount64;
                _frameGenState = desired;
                return true;
            }
            if (attempt < 2) await Task.Delay(500);
        }
        if (IsLosslessElevatedWithoutUs())
            DebugLog.Write("小黄鸭: 检测到小黄鸭以管理员权限运行而 GameLocker 为普通权限，热键注入可能被 Windows UIPI 拦截");
        return false;
    }

    /// <summary>
    /// 综合判定当前是否处于缩放/插帧状态：
    /// 只要小黄鸭输出覆盖层窗口（LosslessScalingBlk）可见，即明确已开启（避免高配显卡或静态菜单下 GPU 占用 &lt; 5% 时
    /// 被误判为未开启而二次补发热键把它关掉）；覆盖层不可见时再结合 GPU 占用判断。
    /// </summary>
    internal static bool EvaluateScalingState(bool hasOverlay, double gpuUsage, double threshold = GpuBusyThreshold) =>
        hasOverlay || gpuUsage >= threshold;

    /// <summary>
    /// 等待插帧状态"稳定"达到期望：必须连续 needed 次采样都一致才算成功。
    /// 单次读数会受 GPU 计数延迟影响而"慢一拍"（关闭后还会残留高值），
    /// 连续采样能避免把残留值当成真实状态、从而多发一次热键把插帧又打开。
    /// </summary>
    private static async Task<bool> WaitScalingStableAsync(
        bool desired, int timeoutMs, int needed, string reason)
    {
        var hits = 0;
        var waited = 0;
        var lastGpu = -1.0;
        var lastOverlay = false;
        while (waited < timeoutMs)
        {
            var pids = RunningProcessIds();
            var gpu = GpuValue(pids);
            var overlay = HasAnyOverlay(pids);
            var on = EvaluateScalingState(overlay, gpu);
            if (on == desired)
            {
                if (++hits >= needed) return true;
            }
            else hits = 0;
            lastGpu = gpu;
            lastOverlay = overlay;
            await Task.Delay(400);
            waited += 400;
        }
        var finalPids = RunningProcessIds();
        var final = IsScalingNow(finalPids);
        if (final == desired) return true;
        DebugLog.Write($"小黄鸭: {reason} 超时 期望={(desired ? "开" : "关")} 实际={(final ? "开" : "关")} " +
                       $"GPU={lastGpu:0.#}% 覆盖层={(lastOverlay || HasAnyOverlay(finalPids) ? "在" : "无")}");
        return false;
    }

    /// <summary>当前是否在插帧：可见输出覆盖层（LosslessScalingBlk）或 GPU 占用达到阈值均视为开启</summary>
    private static bool IsScalingNow(List<int> pids) =>
        EvaluateScalingState(HasAnyOverlay(pids), GpuValue(pids));

    private static bool IsAnyOverlayVisible() => HasAnyOverlay(RunningProcessIds());

    private static bool HasAnyOverlay(List<int> pids) =>
        ActiveOutputPid() != 0 || pids.Any(HasOverlay);

    /// <summary>小黄鸭进程的 GPU 占用（多进程时取最大；都读不到返回 -1）</summary>
    private static double GpuValue(List<int> pids)
    {
        var max = -1.0;
        foreach (var pid in pids)
        {
            var v = GpuUsage(pid);
            if (v > max) max = v;
        }
        return max;
    }

    /// <summary>
    /// 小黄鸭一出现主窗口就立刻最小化（每 120ms 试一次），让启动过程尽量无感。
    /// 以管理员身份运行时普通权限进程的 ShowWindow 会被 UIPI 拒绝，连续失败 3 次就放弃，
    /// 避免空等到超时。
    /// </summary>
    private static async Task MinimizeAsapAsync(int timeoutMs)
    {
        var waited = 0;
        var failed = 0;
        while (waited < timeoutMs)
        {
            var pid = RunningProcessIds().FirstOrDefault();
            if (pid != 0)
            {
                var main = FindMainWindow(pid);
                if (main != IntPtr.Zero)
                {
                    if (ShowWindow(main, SW_MINIMIZE) || IsIconic(main))
                    {
                        MinimizeBlocked = false;
                        return;
                    }
                    if (++failed >= 3) { MinimizeBlocked = true; return; }
                }
            }
            await Task.Delay(120);
            waited += 120;
        }
        MinimizeBlocked = true;
    }

    /// <summary>当前小黄鸭正在缩放的目标游戏进程 PID（无法确定时返回 0）。</summary>
    internal static int ActiveScalingGamePid()
    {
        var hwnd = _scalingWindow;
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return 0;
        GetWindowThreadProcessId(hwnd, out var pid);
        return pid > 4 ? (int)pid : 0;
    }

    /// <summary>该进程是否有可见的缩放覆盖层窗口（LosslessScalingBlk 即画面输出层）</summary>
    internal static int ActiveOutputPid()
    {
        var pid = 0;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            var cls = new StringBuilder(64);
            GetClassNameW(h, cls, cls.Capacity);
            if (!string.Equals(cls.ToString(), "LosslessScalingBlk", StringComparison.OrdinalIgnoreCase)) return true;
            GetWindowThreadProcessId(h, out var owner);
            pid = (int)owner;
            return false;
        }, IntPtr.Zero);
        return pid;
    }

    private static bool HasOverlay(int pid)
    {
        var found = false;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var winPid);
            if ((int)winPid != pid || !IsWindowVisible(h)) return true;
            var cls = new StringBuilder(64);
            if (GetClassNameW(h, cls, cls.Capacity) <= 0) return true;
            if (!string.Equals(cls.ToString(), "LosslessScalingBlk", StringComparison.OrdinalIgnoreCase))
                return true;
            found = true;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>
    /// 读取小黄鸭进程的 GPU 占用（所有引擎求和，%）；读不到返回 -1。
    /// 插帧时实测约 60%+，关闭后为 0，比"覆盖层窗口是否存在"可靠得多
    /// （覆盖层只在被缩放窗口处于前台时存在，窗口消失不代表插帧已关）。
    /// 结果缓存 200ms，避免高频性能计数器采集。
    /// </summary>
    private static double GpuUsage(int pid)
    {
        if (pid == 0) return -1;
        lock (GpuLock)
        {
            var now = Environment.TickCount64;
            if (_gpuPid != pid)
            {
                ResetGpu();
                _gpuPid = pid;
            }
            if (_gpuQuery == IntPtr.Zero && !OpenGpu()) return -1;
            if (now - _gpuLastCollect < 200) return _gpuValue;
            _gpuLastCollect = now;
            if (PdhCollectQueryData(_gpuQuery) != 0) return -1;
            // 速率计数器需要两次采样才有数值，第一次只当作预热
            if (++_gpuCollects < 2) return -1;
            try { _gpuValue = ReadGpuArray(pid); }
            catch { _gpuValue = -1; }
            return _gpuValue;
        }
    }

    private static bool OpenGpu()
    {
        if (PdhOpenQueryW(null, UIntPtr.Zero, out _gpuQuery) != 0)
        {
            _gpuQuery = IntPtr.Zero;
            return false;
        }
        if (PdhAddEnglishCounterW(_gpuQuery, @"\GPU Engine(*)\Utilization Percentage",
                UIntPtr.Zero, out _gpuCounter) != 0)
        {
            PdhCloseQuery(_gpuQuery);
            _gpuQuery = IntPtr.Zero;
            _gpuCounter = IntPtr.Zero;
            return false;
        }
        return true;
    }

    private static double ReadGpuArray(int pid)
    {
        uint size = 0, count = 0;
        var ret = PdhGetFormattedCounterArrayW(_gpuCounter, PdhFmtDouble, ref size, out count, IntPtr.Zero);
        if (ret != PdhMoreData || size == 0) return -1;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            ret = PdhGetFormattedCounterArrayW(_gpuCounter, PdhFmtDouble, ref size, out count, buffer);
            if (ret != 0) return -1;
            var itemSize = Marshal.SizeOf<PdhItem>();
            var sum = 0.0;
            for (var i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<PdhItem>(buffer + i * itemSize);
                if (item.Name == IntPtr.Zero) continue;
                var name = Marshal.PtrToStringUni(item.Name) ?? "";
                if (!name.Contains($"pid_{pid}_", StringComparison.OrdinalIgnoreCase)) continue;
                if (item.Value.Status != 0) continue;
                sum += item.Value.Value;
            }
            return sum;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void ResetGpu()
    {
        if (_gpuQuery != IntPtr.Zero)
        {
            PdhCloseQuery(_gpuQuery);
            _gpuQuery = IntPtr.Zero;
        }
        _gpuCounter = IntPtr.Zero;
        _gpuCollects = 0;
        _gpuLastCollect = 0;
        _gpuValue = -1;
    }

    /// <summary>等待小黄鸭出现任一可见窗口（轮询 200ms，最多 timeoutMs）</summary>
    private static async Task<bool> WaitWindowReadyAsync(int timeoutMs)
    {
        var waited = 0;
        while (waited < timeoutMs)
        {
            if (RunningProcessIds().Any(pid => FindMainWindow(pid) != IntPtr.Zero)) return true;
            await Task.Delay(200);
            waited += 200;
        }
        return false;
    }

    /// <summary>启动小黄鸭并最小化（已运行则直接最小化）；用于 Y 键"打开小黄鸭"</summary>
    public static async Task<bool> LaunchMinimizedAsync(LaunchItem item)
    {
        if (!IsRunning)
        {
            if (!Launch(item)) return false;
            if (!await WaitRunningAsync(10000)) return false;
            await MinimizeAsapAsync(6000);
            return true;
        }
        MinimizeBlocked = !MinimizeWindows();
        return true;
    }

    /// <summary>
    /// 打开小黄鸭主窗口（编辑页"新建配置"用）：未运行则启动并等窗口出现，再切到前台。
    /// 不最小化，方便在小黄鸭里新建/编辑配置；配置由小黄鸭自己写回 Settings.xml。
    /// </summary>
    public static async Task<bool> OpenAsync(LaunchItem item)
    {
        if (!IsInstalled(item)) return false;
        if (!IsRunning)
        {
            if (!Launch(item)) return false;
            if (!await WaitRunningAsync(15000)) return false;
            await WaitWindowReadyAsync(8000);
        }
        foreach (var pid in RunningProcessIds())
        {
            var main = FindMainWindow(pid);
            if (main != IntPtr.Zero)
            {
                BringToForeground(main);
                break;
            }
        }
        return true;
    }

    /// <summary>
    /// 只最小化小黄鸭的主体窗口，返回是否全部成功。缩放/插帧生效后它会创建类名为
    /// LosslessScaling / LosslessScalingBlk 的覆盖层窗口，那些窗口绝不能收起，否则插帧画面会立刻消失。
    /// 小黄鸭以管理员身份运行时，普通权限进程调用 ShowWindow 会被 UIPI 拒绝（失败即返回 false）。
    /// </summary>
    private static bool MinimizeWindows()
    {
        var ok = true;
        foreach (var pid in RunningProcessIds())
        {
            var main = FindMainWindow(pid);
            if (main == IntPtr.Zero || IsIconic(main)) continue;
            if (!ShowWindow(main, SW_MINIMIZE)) ok = false;
        }
        return ok;
    }

    /// <summary>运行中的小黄鸭进程号列表</summary>
    private static List<int> RunningProcessIds()
    {
        var ids = new List<int>();
        try
        {
            var ps = Process.GetProcessesByName("LosslessScaling");
            foreach (var p in ps)
            {
                ids.Add(p.Id);
                p.Dispose();
            }
        }
        catch { }
        return ids;
    }

    /// <summary>等待小黄鸭进程出现（轮询 250ms，最多 timeoutMs）</summary>
    private static async Task<bool> WaitRunningAsync(int timeoutMs)
    {
        var waited = 0;
        while (waited < timeoutMs)
        {
            if (IsRunning) return true;
            await Task.Delay(250);
            waited += 250;
        }
        return IsRunning;
    }

    /// <summary>
    /// 启动前解析目标游戏窗口：取最近记录的前台应用（排除启动器自身与小黄鸭），
    /// 再用"像游戏"的黑名单校验，避免把热搜键发给浏览器/聊天工具这类窗口。
    /// </summary>
    private static IntPtr FindTargetGameWindow(
        ForegroundWatcherService.ForegroundApp? app, out string label)
    {
        label = "(未记录)";
        if (app is null || app.ProcessId == Environment.ProcessId) return IntPtr.Zero;
        if (string.Equals(app.ProcessName, "LosslessScaling", StringComparison.OrdinalIgnoreCase)) return IntPtr.Zero;
        var hwnd = FindMainWindow(app.ProcessId);
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return IntPtr.Zero;
        if (!TrainerService.IsGameLikeProcess(hwnd, app.ProcessName)) return IntPtr.Zero;
        label = $"{app.ProcessName} hwnd={hwnd}";
        return hwnd;
    }

    /// <summary>按窗口句柄提取所属进程与标题信息，用于自动模式下的 Profile 匹配与日志记录。</summary>
    private static ForegroundWatcherService.ForegroundApp? DescribeWindowApp(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return null;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0) return null;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            string? exe = null;
            try { exe = p.MainModule?.FileName; } catch { }
            var title = WindowTitleOf(hwnd);
            return new ForegroundWatcherService.ForegroundApp((int)pid, p.ProcessName, exe, title);
        }
        catch { return null; }
    }

    private static string WindowTitleOf(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        return GetWindowTextW(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }

    /// <summary>判断目标窗口（或其所属顶层/弹窗）当前是否已处于前台。</summary>
    private static bool IsWindowOrOwnedForeground(IntPtr target)
    {
        if (target == IntPtr.Zero || !IsWindow(target)) return false;
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        if (fg == target) return true;
        if (GetAncestor(fg, GA_ROOT) == target || GetAncestor(fg, GA_ROOTOWNER) == target) return true;
        return false;
    }

    /// <summary>
    /// 检测是否存在权限不匹配：小黄鸭以管理员身份运行而 GameLocker 为普通权限。
    /// 此场景下 Windows UIPI 会同时拦截 ShowWindow 最小化与 SendInput 热键注入。
    /// </summary>
    internal static bool IsLosslessElevatedWithoutUs()
    {
        if (IsProcessElevated(Environment.ProcessId) == true) return false;
        foreach (var pid in RunningProcessIds())
        {
            var elevated = IsProcessElevated(pid);
            if (elevated == true) return true;
        }
        return false;
    }

    private static bool? IsProcessElevated(int pid)
    {
        if (pid <= 4) return null;
        var proc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (proc == IntPtr.Zero)
        {
            // 普通权限对提权进程调用 OpenProcess 可能返回 ERROR_ACCESS_DENIED (5)
            return Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED ? true : null;
        }
        try
        {
            if (!OpenProcessToken(proc, TOKEN_QUERY, out var token))
                return Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED ? true : null;
            try
            {
                uint elevation = 0;
                if (!GetTokenInformation(token, TokenElevationInfoClass, out elevation, sizeof(uint), out _))
                    return null;
                return elevation != 0;
            }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(proc); }
    }

    /// <summary>把指定窗口切回前台（不改动游戏 TOPMOST 层级，避免破坏小黄鸭覆盖层）。</summary>
    private static bool BringToForeground(IntPtr target)
    {
        if (target == IntPtr.Zero || !IsWindow(target)) return false;
        if (IsIconic(target)) ShowWindow(target, SW_RESTORE);
        if (IsWindowOrOwnedForeground(target)) return true;

        AllowSetForegroundWindow(ASFW_ANY);
        BringWindowToTop(target);
        if (SetForegroundWindow(target) && IsWindowOrOwnedForeground(target)) return true;

        // 优先非阻塞 SwitchToThisWindow（相当于 Alt+Tab 切回）
        try
        {
            SwitchToThisWindow(target, true);
            SetForegroundWindow(target);
        }
        catch { }
        if (IsWindowOrOwnedForeground(target)) return true;

        // 前台锁定：临时把本线程附加到当前前台线程（跳过无响应窗口防止卡死），再设置前台窗口
        var foreground = GetForegroundWindow();
        if (foreground != IntPtr.Zero && !IsHungAppWindow(foreground))
        {
            var foregroundThread = GetWindowThreadProcessId(foreground, out _);
            var currentThread = GetCurrentThreadId();
            var attached = foregroundThread != 0 && foregroundThread != currentThread
                && AttachThreadInput(currentThread, foregroundThread, true);
            try
            {
                BringWindowToTop(target);
                SetForegroundWindow(target);
            }
            finally
            {
                if (attached) AttachThreadInput(currentThread, foregroundThread, false);
            }
        }

        if (IsWindowOrOwnedForeground(target)) return true;
        // 兜底：若存在提权助手，借其跨 UIPI 协助恢复前台
        if (ElevatedFocusAssist.TryAssistForeground(target, timeoutMs: 80))
            SetForegroundWindow(target);
        return IsWindowOrOwnedForeground(target);
    }

    /// <summary>枚举该进程的可见顶层窗口：取标题最长的一个（通常就是游戏主窗口）</summary>
    private static IntPtr FindMainWindow(int pid)
    {
        var best = IntPtr.Zero;
        var bestLen = 0;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var winPid);
            if ((int)winPid != pid || !IsWindowVisible(h)) return true;
            var len = GetWindowTextLengthW(h);
            if (len <= 0) return true;
            if (len > bestLen) { bestLen = len; best = h; }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    // ---- Steam 安装检测 ----

    /// <summary>按 Steam 安装信息查找 LosslessScaling.exe：注册表 SteamPath → libraryfolders.vdf → 各库清单</summary>
    private static string? DetectFromSteam()
    {
        var clientRoot = SteamClientRoot();
        if (clientRoot is null) return null;

        var libraries = new List<string>();
        void AddLib(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var full = Path.GetFullPath(path.Replace('/', '\\')).TrimEnd('\\');
                if (!libraries.Contains(full, StringComparer.OrdinalIgnoreCase)) libraries.Add(full);
            }
            catch { }
        }

        AddLib(clientRoot);
        foreach (var lib in ReadLibraryFolders(clientRoot)) AddLib(lib);

        foreach (var lib in libraries)
        {
            // ① 清单给出安装目录名（最可靠，游戏可自定义安装目录）
            var manifest = Path.Combine(lib, "steamapps", $"appmanifest_{SteamAppId}.acf");
            var installDir = ReadInstalldir(manifest);
            if (installDir is not null)
            {
                var exe = Path.Combine(lib, "steamapps", "common", installDir, "LosslessScaling.exe");
                if (File.Exists(exe)) return exe;
            }
            // ② 常见默认目录名兜底
            var fallback = Path.Combine(lib, "steamapps", "common", "LosslessScaling", "LosslessScaling.exe");
            if (File.Exists(fallback)) return fallback;
        }
        return null;
    }

    /// <summary>Steam 客户端安装根（注册表；找不到返回 null）</summary>
    private static string? SteamClientRoot()
    {
        foreach (var (key, name) in SteamRegistryKeys)
        {
            try
            {
                if (Registry.GetValue(key, name, null) is not string raw || raw.Length == 0) continue;
                var path = Path.GetFullPath(raw.Replace('/', '\\')).TrimEnd('\\');
                if (Directory.Exists(path)) return path;
            }
            catch { /* 键不存在 / 无权限：试下一个 */ }
        }
        return null;
    }

    private static readonly (string Key, string Name)[] SteamRegistryKeys =
    [
        (@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath"),
        (@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath"),
        (@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
    ];

    /// <summary>libraryfolders.vdf 里的全部库路径（只保留存在的目录）</summary>
    private static List<string> ReadLibraryFolders(string clientRoot)
    {
        var list = new List<string>();
        try
        {
            var vdf = Path.Combine(clientRoot, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf)) return list;
            var text = File.ReadAllText(vdf);
            foreach (Match m in Regex.Matches(text, "\"path\"\\s+\"([^\"]+)\""))
            {
                var path = m.Groups[1].Value.Replace("\\\\", "\\");
                if (Directory.Exists(path) && !list.Contains(path, StringComparer.OrdinalIgnoreCase))
                    list.Add(path);
            }
        }
        catch (Exception ex) { Debug.WriteLine($"[Lossless] 读取 libraryfolders.vdf 失败: {ex.Message}"); }
        return list;
    }

    /// <summary>从 appmanifest_<appid>.acf 读取 installdir</summary>
    private static string? ReadInstalldir(string manifest)
    {
        try
        {
            if (!File.Exists(manifest)) return null;
            var text = File.ReadAllText(manifest);
            var m = Regex.Match(text, "\"installdir\"\\s+\"([^\"]+)\"");
            return m.Success ? m.Groups[1].Value : null;
        }
        catch { return null; }
    }

    // ---- Win32 ----

    private const int SW_RESTORE = 9;
    private const int SW_MINIMIZE = 6;
    private const uint GA_ROOT = 2;
    private const uint GA_ROOTOWNER = 3;
    private const uint ASFW_ANY = 0xFFFFFFFF;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint TOKEN_QUERY = 0x0008;
    private const int TokenElevationInfoClass = 20;
    private const int ERROR_ACCESS_DENIED = 5;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern void SwitchToThisWindow(IntPtr hWnd, bool fAltTab);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint dwProcessId);

    [DllImport("user32.dll")]
    private static extern bool IsHungAppWindow(IntPtr hWnd);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass,
        out uint tokenInformation, uint tokenInformationLength, out uint returnLength);

    // ---- GPU 占用采样（PDH：\GPU Engine(*)\Utilization Percentage）----
    private const uint PdhFmtDouble = 0x0000_0200;
    private const uint PdhMoreData = 0x8000_07D2;

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhCounterValue
    {
        public uint Status;
        public double Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhItem
    {
        public IntPtr Name;
        public PdhCounterValue Value;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? dataSource, UIntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, UIntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format,
        ref uint bufferSize, out uint itemCount, IntPtr buffer);
}
