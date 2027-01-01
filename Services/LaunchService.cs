using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using GameLocker.Models;

namespace GameLocker.Services;

public enum LaunchOutcome { Launched, Activated, Failed }
public sealed record LaunchResult(LaunchOutcome Outcome, string Message = "")
{
    public bool Success => Outcome != LaunchOutcome.Failed;
}

/// <summary>进程身份、窗口恢复与托盘唤醒；不强显隐藏窗口，不重复启动已运行程序。</summary>
public static class LaunchService
{
    private static readonly string DiagFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GameLocker", "launch-diag.log");
    private static readonly object LogLock = new();
    internal static void Diag(string msg)
    {
        try
        {
            lock (LogLock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(DiagFile)!);
                if (File.Exists(DiagFile) && new FileInfo(DiagFile).Length > 2_000_000)
                    File.Move(DiagFile, DiagFile + ".old", true);
                File.AppendAllText(DiagFile, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {msg}{Environment.NewLine}");
            }
        }
        catch { }
    }

    private sealed record ProcessIdentity(int Pid, long Started, string Path);
    private sealed class LaunchRecord
    {
        public readonly Dictionary<int, ProcessIdentity> Processes = new();
        // 短命引导进程退出后仍需发现它已启动的子进程。
        public readonly Dictionary<int, long> ExitedBefore = new();
    }
    private sealed record TargetState(HashSet<int> Pids, bool Uncertain);
    private static readonly ConcurrentDictionary<string, LaunchRecord> Records = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> InFlight = new(StringComparer.OrdinalIgnoreCase);

    internal static bool HasLauncherEntry(GameLibraryEntry game)
    {
        if (!string.IsNullOrWhiteSpace(game.Executable) && GameLibraryImport.IsLauncherExecutable(game.Executable))
            return true;
        if (!string.IsNullOrWhiteSpace(game.Target)
            && game.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && GameLibraryImport.IsLauncherExecutable(game.Target))
            return true;
        return false;
    }

    /// <summary>
    /// 判断该游戏是否具备“跳过启动器直启游戏本体”的条件，并返回已验证存在的真实游戏主程序路径。
    /// 支持本地启动器游戏，以及穿透识别出与启动器不同本体的游戏。
    /// </summary>
    internal static bool CanBypassLauncher(GameLibraryEntry game, out string? realGameExe)
    {
        realGameExe = null;
        if (!HasLauncherEntry(game)) return false;
        var (resolved, _) = ResolveEffectiveGameTarget(game);
        if (string.IsNullOrWhiteSpace(resolved) || !File.Exists(resolved)) return false;
        if (GameLibraryImport.IsLauncherExecutable(resolved)) return false;
        if (!string.IsNullOrWhiteSpace(game.Executable)
            && string.Equals(resolved, game.Executable, StringComparison.OrdinalIgnoreCase))
            return false;
        realGameExe = Path.GetFullPath(resolved);
        return true;
    }

    /// <summary>本次点击启动是否会先拉起游戏自带启动器（用于决定遮罩提示、Auto-HDR 与计时策略）。</summary>
    internal static bool WillOpenLauncher(GameLibraryEntry game) =>
        HasLauncherEntry(game) && !(game.Profile.BypassLauncher && CanBypassLauncher(game, out _));

    internal static async Task<LaunchResult> LaunchLibraryGameAsync(GameLibraryEntry game, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var running = AppWindows.Enumerate().FirstOrDefault(window => MatchesLibraryGame(game, window.Handle));
        if (running.Handle != IntPtr.Zero)
            return await ActivateResultAsync(running.Handle, token, expectedPid: running.WindowPid);

        if (game.Profile.BypassLauncher && CanBypassLauncher(game, out var directExe) && directExe is not null)
        {
            DebugLog.Write($"[启动] 跳过启动器直启游戏本体：{game.DisplayName} -> {directExe}");
            return await LaunchOrActivateAsync(game.CreateDirectGameLaunchItem(directExe), token);
        }

        // 启动器窗口已打开时直接唤醒已有启动器，避免重复拉起第二个实例
        var existingLauncher = AppWindows.Enumerate().FirstOrDefault(window => MatchesLibraryGameLauncher(game, window.Handle));
        if (existingLauncher.Handle != IntPtr.Zero)
            return await ActivateResultAsync(existingLauncher.Handle, token, expectedPid: existingLauncher.WindowPid);

        return await LaunchOrActivateAsync(game.CreateLaunchItem(), token);
    }

    /// <summary>显式打开/唤醒该游戏原有的启动器（开启「跳过启动器直启」后用于更新游戏或重新登录）。</summary>
    internal static async Task<LaunchResult> LaunchLibraryLauncherAsync(GameLibraryEntry game, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var existingLauncher = AppWindows.Enumerate().FirstOrDefault(window => MatchesLibraryGameLauncher(game, window.Handle));
        if (existingLauncher.Handle != IntPtr.Zero)
            return await ActivateResultAsync(existingLauncher.Handle, token, expectedPid: existingLauncher.WindowPid);
        return await LaunchOrActivateAsync(game.CreateLaunchItem(), token);
    }

    public static async Task<LaunchResult> LaunchOrActivateAsync(LaunchItem item, CancellationToken token, bool fromDock = false)
    {
        var key = item.LaunchIdentity ?? item.Target;
        if (!InFlight.TryAdd(key, 0)) return new(LaunchOutcome.Failed, "该程序正在处理中，请稍候");
        var started = false;
        try
        {
            token.ThrowIfCancellationRequested();

            // 原生/商店应用（shell:AppsFolder\AUMID）：已经有窗口就直接切到前台，别重复开实例
            var appId = AppWindows.AppIdOfTarget(item.Target);
            if (appId.Length > 0)
            {
                var hostedWindow = AppWindows.ForAppId(appId).FirstOrDefault();
                if (hostedWindow.Handle != IntPtr.Zero)
                    return await ActivateResultAsync(hostedWindow.Handle, token, fromDock: fromDock);
            }

            var shortcut = Path.GetExtension(item.Target).Equals(".lnk", StringComparison.OrdinalIgnoreCase);
            var shellTarget = item.Kind is LaunchKind.Folder or LaunchKind.Url || IsDirectoryTarget(item.Target);
            var path = ResolveExecutable(item.Target);
            if (shellTarget || (path is null && (!IsExecutableTarget(item.Target) || shortcut)))
            {
                // URL、文档、商店快捷方式由 Shell/共享进程接管，标题不能可靠验证是否打开。
                // 每次点击都交给 Shell，避免只激活同网站旧标签而没有打开本次链接。
                token.ThrowIfCancellationRequested();
                Start(item, null);
                return new(LaunchOutcome.Launched);
            }

            var state = CollectTargetProcesses(item, path);
            token.ThrowIfCancellationRequested();
            var hwnd = FindProcessWindow(state.Pids);
            Diag($"打开 {item.Name}: pids=[{string.Join(",", state.Pids)}] uncertain={state.Uncertain} hwnd=0x{hwnd.ToInt64():X}");
            if (hwnd != 0) return await ActivateResultAsync(hwnd, token, fromDock: fromDock);
            if (state.Pids.Count > 0)
            {
                var wake = await Task.Run(() => TrayIconService.WakeInBackground(path, state.Pids, token), token);
                Diag($"后台托盘唤醒 {item.Name}: {wake}");
                if (wake == TrayIconService.BackgroundWake.Requested)
                    return await WaitForNativeWindowAsync(item.Name, () => FindProcessWindow(state.Pids), token, fromDock);

                if (wake == TrayIconService.BackgroundWake.Unavailable || TrayIconService.RequiresNativeRestore(path))
                    return new(LaunchOutcome.Failed, $"暂时无法在后台唤出 {item.Name}");

                // 普通应用仍可用原入口。例如浏览器后台进程需要入口请求创建新窗口。
                token.ThrowIfCancellationRequested();
                Start(item, path);
                return new(LaunchOutcome.Launched);
            }
            if (state.Uncertain || path is null)
                return new(LaunchOutcome.Failed, "无法读取程序路径，请检查入口或权限");

            token.ThrowIfCancellationRequested();
            Start(item, path);
            started = true;
            CollectTargetProcesses(item, path); // 尽早记录引导进程及子进程。
            // 等待启动页切换到稳定窗口，只观察已验证进程，不捕获无关前台窗口。
            IntPtr pendingWindow = 0;
            var stableSince = Stopwatch.StartNew();
            for (var i = 0; i < 65; i++)
            {
                await Task.Delay(200, token);
                state = CollectTargetProcesses(item, path);
                hwnd = FindProcessWindow(state.Pids);
                if (hwnd != pendingWindow)
                {
                    pendingWindow = hwnd;
                    stableSince.Restart();
                }
                if (hwnd == 0 || i < 9 || stableSince.ElapsedMilliseconds < 1000) continue;
                var result = await ActivateResultAsync(hwnd, token, fromDock: fromDock);
                // 启动请求已成功，窗口暂时忙或拒绝抢焦点不等于启动失败。
                if (!result.Success) Diag($"已启动 {item.Name}，窗口切换未确认: {result.Message}");
                return new(LaunchOutcome.Launched);
            }
            Diag($"已启动 {item.Name}，等待窗口结束（可能仍在加载或驻留后台）");
            return new(LaunchOutcome.Launched);
        }
        catch (OperationCanceledException)
        {
            Diag($"打开 {item.Name}: 超时/取消");
            return started ? new(LaunchOutcome.Launched)
                : new(LaunchOutcome.Failed, "操作已取消或超时");
        }
        catch (Exception ex)
        {
            Diag($"打开 {item.Name}: {ex.GetType().Name} {ex.Message}");
            return new(LaunchOutcome.Failed, $"打开失败：{ex.Message}");
        }
        finally { InFlight.TryRemove(key, out _); }
    }

    /// <summary>
    /// 点击切换：目标此刻就占着前台就收起它，否则走原来的激活/启动。
    /// 对应 MiniDock 的 clickToggle —— 同一个图标连点两下等于开关。
    /// </summary>
    public static async Task<LaunchResult> ToggleAsync(LaunchItem item, CancellationToken token)
    {
        // Folders and URLs are shell destinations, not process identities.
        if (item.Kind is LaunchKind.Folder or LaunchKind.Url || IsDirectoryTarget(item.Target))
            return await LaunchOrActivateAsync(item, token, fromDock: true);
        try
        {
            token.ThrowIfCancellationRequested();
            if (item.Kind == LaunchKind.Tray)
            {
                var entry = TrayAppService.FindEntry(item.Target);
                if (entry is null) return new(LaunchOutcome.Failed, "没有登记这个托盘应用");

                var message = await TrayAppService.ToggleAsync(entry, token);
                return message.Length == 0
                    ? new(LaunchOutcome.Activated)
                    : new(LaunchOutcome.Failed, message);
            }

            // 原生/商店应用：前台判断和收起都按包族名找到的那扇窗来做
            var appId = AppWindows.AppIdOfTarget(item.Target);
            if (appId.Length > 0)
            {
                var hosted = AppWindows.ForAppId(appId).FirstOrDefault();
                if (hosted.Handle != IntPtr.Zero)
                    return await ToggleKnownWindowAsync(hosted.Handle, hosted.WindowPid, token);
            }

            // 程序自己（或它的子进程）此刻占着前台：收起，不再重新激活
            var path = ResolveExecutable(item.Target);
            var state = CollectTargetProcesses(item, path);
            var foreground = GetForegroundWindow();
            if (foreground != IntPtr.Zero && state.Pids.Count > 0)
            {
                GetWindowThreadProcessId(foreground, out var foregroundPid);
                // 已在前台、而且真的看得见，才收起。
                // 应用收进托盘后，那扇隐藏窗口往往还是"前台窗口"（Windows 不会因为 Hide 就换前台），
                // 只看 GetForegroundWindow 会把这种状态误判成"在前台"，于是点一下只是又最小化了一次，
                // 用户看到的就是"点了没反应"。
                if (state.Pids.Contains((int)foregroundPid) && !IsIconic(foreground) && IsWindowVisible(foreground))
                {
                    token.ThrowIfCancellationRequested();
                    Minimize(item);
                    Diag($"{item.Name}: 已在前台，收起");
                    return new(LaunchOutcome.Activated);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) { Diag($"切换 {item.Name} 失败: {ex.Message}"); }

        token.ThrowIfCancellationRequested();
        return await LaunchOrActivateAsync(item, token, fromDock: true);
    }

    internal static async Task<LaunchResult> WaitForNativeWindowAsync(string name, Func<IntPtr> findWindow,
        CancellationToken token, bool fromDock = false)
    {
        var deadline = Environment.TickCount64 + 2500;
        IntPtr focusRequested = 0;
        do
        {
            token.ThrowIfCancellationRequested();
            var hwnd = findWindow();
            if (IsUsableWindow(hwnd) && !IsIconic(hwnd) && IsWindowEnabled(hwnd) && !IsHungAppWindow(hwnd))
            {
                var foreground = GetForegroundWindow();
                if (hwnd == foreground || (foreground != IntPtr.Zero && GetAncestor(hwnd, 3) == GetAncestor(foreground, 3)))
                    return new(LaunchOutcome.Activated);
                if (focusRequested != hwnd)
                {
                    token.ThrowIfCancellationRequested();
                    focusRequested = hwnd;
                    if (fromDock) AppWindows.RequestForeground(hwnd);
                    else AppWindows.BringToFront(hwnd);
                }
            }
            await Task.Delay(75, token);
        } while (Environment.TickCount64 < deadline);
        return new(LaunchOutcome.Failed, $"{name} 未能及时恢复到前台");
    }

    private static void Start(LaunchItem item, string? path)
    {
        Process? process;
        if (item.Target.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase))
        {
            // Process.Start 直接把 shell:AppsFolder 当 FileName 在部分 Windows 版本上只会
            // 返回一个 Shell 引导进程，不会真正激活 AUMID；交给 Explorer 解析才可靠。
            process = Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{item.Target}\"",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Normal
            });
        }
        else
        {
            process = Process.Start(new ProcessStartInfo
            {
                FileName = item.Target, UseShellExecute = true, WindowStyle = ProcessWindowStyle.Maximized,
                Arguments = item.Arguments ?? "",
                WorkingDirectory = item.WorkingDirectory ?? (item.LaunchIdentity is not null
                    && Path.GetExtension(item.Target).Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                        ? "" : (path is not null ? Path.GetDirectoryName(path) ?? "" : ""))
            });
        }
        var record = Records.GetOrAdd(item.LaunchIdentity ?? item.Target, _ => new LaunchRecord());
        if (process is not null && ReadIdentity(process.Id) is { } identity)
        {
            lock (record)
            {
                record.Processes[identity.Pid] = identity;
                record.ExitedBefore.Remove(identity.Pid);
            }
        }
        // CPU 调度登记失败不能把已成功的 Shell 启动反报为失败（引导进程可能已经退出）。
        if (path is not null && process is not null)
        {
            try { GameCpuService.Register(process.Id); }
            catch (Exception ex) { Diag($"调度登记跳过 {item.Name}: {ex.Message}"); }
        }
        Diag($"启动 {item.Name}: pid={process?.Id} executable={path is not null}");
        process?.Dispose();
    }

    private static TargetState CollectTargetProcesses(LaunchItem item, string? path)
    {
        var record = Records.GetOrAdd(item.LaunchIdentity ?? item.Target, _ => new LaunchRecord());
        var pids = new HashSet<int>();
        var uncertain = false;
        lock (record)
        {
            foreach (var known in record.Processes.Values.ToArray())
            {
                var current = ReadIdentity(known.Pid);
                if (current == known) pids.Add(known.Pid);
                else if (current is not null)
                {
                    // PID 已复用：不能再用这个父 PID 发现后代。
                    record.Processes.Remove(known.Pid);
                    record.ExitedBefore.Remove(known.Pid);
                }
                else if (!record.ExitedBefore.ContainsKey(known.Pid))
                    record.ExitedBefore[known.Pid] = DateTime.UtcNow.ToFileTimeUtc();
            }
            var leaf = path is null ? Path.GetFileNameWithoutExtension(item.Target) : Path.GetFileNameWithoutExtension(path);
            foreach (var process in item.LaunchIdentity is null ? Process.GetProcesses() : [])
            {
                using (process)
                {
                    try
                    {
                        if (process.Id == Environment.ProcessId || pids.Contains(process.Id)) continue;
                        if (!process.ProcessName.Equals(leaf, StringComparison.OrdinalIgnoreCase)) continue;
                        var identity = ReadIdentity(process.Id);
                        if (identity is null) { uncertain = true; continue; }
                        if (path is null) { uncertain = true; continue; }
                        if (!identity.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) continue;
                        pids.Add(identity.Pid);
                        record.Processes[identity.Pid] = identity;
                    }
                    catch { /* 无关进程可能已退出；只有同名候选身份不可读才标为不确定。 */ }
                }
            }
            // 父 PID + 父启动时间校验，避免 PID 复用认错后代进程。
            var snapshot = CreateToolhelp32Snapshot(2, 0);
            if (snapshot != new IntPtr(-1))
            {
                try
                {
                    var entries = new List<(int Pid, int Parent)>();
                    var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
                    if (Process32FirstW(snapshot, ref entry))
                        do { entries.Add(((int)entry.th32ProcessID, (int)entry.th32ParentProcessID)); }
                        while (Process32NextW(snapshot, ref entry));
                    bool added;
                    do
                    {
                        added = false;
                        foreach (var e in entries)
                        {
                            if (pids.Contains(e.Pid) || e.Pid == Environment.ProcessId
                                || !record.Processes.TryGetValue(e.Parent, out var parent)) continue;
                            var liveParent = ReadIdentity(parent.Pid);
                            if (liveParent is not null && liveParent != parent) continue;
                            var child = ReadIdentity(e.Pid);
                            if (child is null || child.Started < parent.Started) continue;
                            if (record.ExitedBefore.TryGetValue(parent.Pid, out var exitedBefore)
                                && child.Started > exitedBefore) continue;
                            pids.Add(child.Pid);
                            record.Processes[child.Pid] = child;
                            added = true;
                        }
                    } while (added);
                }
                finally { CloseHandle(snapshot); }
            }
            return new(pids, uncertain);
        }
    }

    /// <summary>
    /// 该进程是否是本启动器启动过的目标程序（含由其派生的子进程）。
    /// 用进程号 + 启动时间校验，避免 PID 复用后把无关进程当成游戏。
    /// </summary>
    public static bool IsTrackedProcess(int pid)
    {
        foreach (var record in Records.Values)
        {
            lock (record)
            {
                if (!record.Processes.TryGetValue(pid, out var known)) continue;
                if (ReadIdentity(known.Pid) == known) return true;
            }
        }
        return false;
    }

    internal static nint Foreground => GetForegroundWindow();

    internal static bool CanConfirmLibraryGameStopped(GameLibraryEntry game)
    {
        if (string.IsNullOrWhiteSpace(game.Executable) && string.IsNullOrWhiteSpace(game.InstallDirectory)) return false;
        var expectedName = Path.GetFileNameWithoutExtension(game.Executable);
        var directory = game.InstallDirectory is { Length: > 0 } path
            ? Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar : null;
        var item = game.CreateLaunchItem();
        if (CollectTargetProcesses(item, null).Pids.Count > 0) return false;
        var running = Process.GetProcesses();
        try
        {
            foreach (var process in running)
            {
                string name;
                try { name = process.ProcessName; }
                catch (InvalidOperationException) { continue; }
                var named = string.Equals(name, expectedName, StringComparison.OrdinalIgnoreCase);
                if (!named && directory is null) continue;
                var actual = ReadIdentity(process.Id);
                if ((named && (actual is null || string.Equals(actual.Path, game.Executable, StringComparison.OrdinalIgnoreCase)))
                    || (directory is not null && actual?.Path.StartsWith(directory, StringComparison.OrdinalIgnoreCase) == true)) return false;
            }
            return true;
        }
        finally { foreach (var process in running) process.Dispose(); }
    }

    internal static bool IsLibraryGameRunning(GameLibraryEntry game, bool includeLaunchers = false) =>
        FindRunningLibraryGamePids(game, includeLaunchers).Count > 0;

    // 仅供同一轮状态查询复用。结束游戏、存档等操作仍用调用时的实时进程身份。
    private sealed class LibraryScan : IDisposable
    {
        private readonly Dictionary<int, ProcessIdentity?> _identities = [];
        private Process[]? _processes;
        internal Process[] Processes => _processes ??= Process.GetProcesses();
        internal readonly List<(nint Handle, ProcessIdentity Identity)> Windows = [];

        internal LibraryScan()
        {
            foreach (var window in AppWindows.Enumerate())
                if (ReadLibraryWindowIdentity(window.Handle) is { } actual)
                    Windows.Add((window.Handle, actual));
        }

        internal ProcessIdentity? Identity(int pid)
        {
            if (!_identities.TryGetValue(pid, out var actual))
                _identities[pid] = actual = ReadIdentity(pid);
            return actual;
        }

        public void Dispose()
        {
            if (_processes != null)
                foreach (var process in _processes) process.Dispose();
        }
    }

    internal static HashSet<Guid> ScanRunningLibraryGames(IReadOnlyList<GameLibraryEntry> games, Func<bool> cancelled)
    {
        var active = new HashSet<Guid>();
        if (games.Count == 0 || cancelled()) return active;
        using var scan = new LibraryScan();
        foreach (var game in games)
        {
            if (cancelled()) break;
            try
            {
                if (FindRunningLibraryGamePids(game, scan).Count != 0) active.Add(game.Id);
            }
            catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
            {
                DebugLog.Write($"[游戏库] 跳过无法读取的游戏 {game.Id} {e.GetType().Name}");
            }
        }
        return active;
    }

    /// <summary>查找指定游戏库条目当前正在运行的可见主窗口（优先返回处于前台的匹配窗口）。</summary>
    internal static nint FindRunningLibraryGameWindow(GameLibraryEntry game)
    {
        var fg = Foreground;
        if (fg != 0 && MatchesLibraryGame(game, fg))
            return fg;
        return AppWindows.Enumerate().FirstOrDefault(window => MatchesLibraryGame(game, window.Handle)).Handle;
    }

    internal static HashSet<int> FindRunningLibraryGamePids(GameLibraryEntry game, bool includeLaunchers = false) =>
        FindRunningLibraryGamePids(game, null, includeLaunchers);

    private static HashSet<int> FindRunningLibraryGamePids(GameLibraryEntry game, LibraryScan? scan, bool includeLaunchers = false)
    {
        var pids = new HashSet<int>();
        var key = "game-library:" + game.Id.ToString("N");
        if (Records.TryGetValue(key, out var record))
        {
            ProcessIdentity[] tracked;
            lock (record) tracked = record.Processes.Values.ToArray();
            foreach (var known in tracked)
            {
                if (!includeLaunchers && (IsIgnoredAuxiliaryProcess(known.Path) || GameLibraryImport.IsLauncherExecutable(known.Path)))
                    continue;
                if (ReadIdentity(known.Pid) == known)
                    pids.Add(known.Pid);
            }
        }

        if (scan != null)
        {
            if (pids.Count != 0) return pids;
            foreach (var (handle, identity) in scan.Windows)
            {
                if (!MatchesLibraryGame(game, handle, identity, trackedOnly: false)) continue;
                pids.Add(identity.Pid);
                return pids;
            }
        }
        else
        {
            foreach (var window in AppWindows.Enumerate())
            {
                if (!MatchesLibraryGame(game, window.Handle)) continue;
                GetWindowThreadProcessId(window.Handle, out var wpid);
                if (wpid != 0 && wpid != Environment.ProcessId)
                    pids.Add((int)wpid);
            }
        }

        var (resolvedGameExe, effectiveRoot) = ResolveEffectiveGameTarget(game);
        var hasExe = !string.IsNullOrWhiteSpace(game.Executable) || !string.IsNullOrWhiteSpace(resolvedGameExe);
        var directory = effectiveRoot is { Length: > 0 } root
            ? Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar
            : null;
        if (!hasExe && directory is null) return pids;

        var running = scan?.Processes ?? Process.GetProcesses();
        try
        {
            foreach (var process in running)
            {
                var pid = process.Id;
                if (pid == 0 || pid == Environment.ProcessId || pids.Contains(pid)) continue;
                var actual = scan == null ? ReadIdentity(pid) : scan.Identity(pid);
                if (actual is null) continue;

                var exeMatch = MatchesKnownExecutable(game, actual.Path, excludeLauncher: !includeLaunchers);
                var dirMatch = directory is not null
                    && actual.Path.StartsWith(directory, StringComparison.OrdinalIgnoreCase)
                    && !IsIgnoredAuxiliaryProcess(actual.Path)
                    && (includeLaunchers || !GameLibraryImport.IsLauncherExecutable(actual.Path));
                if (!exeMatch && !dirMatch) continue;

                var ownedByOther = false;
                foreach (var (owner, other) in Records)
                {
                    if (owner == key || !owner.StartsWith("game-library:", StringComparison.Ordinal)) continue;
                    lock (other)
                    {
                        if (other.Processes.TryGetValue(pid, out var owned) && owned == actual)
                        {
                            ownedByOther = true;
                            break;
                        }
                    }
                }
                if (!ownedByOther)
                {
                    pids.Add(pid);
                    if (scan != null) break;
                }
            }
        }
        finally
        {
            if (scan == null)
                foreach (var process in running) process.Dispose();
        }
        return pids;
    }

    private static readonly ConcurrentDictionary<string, (string? GameExe, string? InstallDir)> ResolvedLauncherCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static (string? GameExe, string? InstallDir) ResolveEffectiveGameTarget(GameLibraryEntry game)
    {
        var gameExe = game.GameExecutable;
        var installDir = game.InstallDirectory;
        if (!string.IsNullOrWhiteSpace(gameExe) || string.IsNullOrWhiteSpace(game.Executable))
            return (gameExe, installDir);
        var args = game.ShortcutOptions?.Arguments ?? game.Arguments;
        var cacheKey = string.IsNullOrWhiteSpace(args) ? game.Executable : $"{game.Executable}\0{args}";
        var cached = ResolvedLauncherCache.GetOrAdd(cacheKey, _ =>
        {
            if (GameLibraryImport.IsLauncherExecutable(game.Executable))
            {
                var found = GameLibraryImport.TryFindRealGameExecutable(game.Executable, args);
                return found is not null
                    ? (found.Value.Executable, found.Value.InstallDirectory)
                    : (null, GameLibraryImport.TryResolveGameInstallRoot(game.Executable));
            }
            if (GameLibraryImport.TryFindUnrealShippingBinary(game.Executable) is { } shipping)
                return (shipping, GameLibraryImport.TryResolveGameInstallRoot(game.Executable));
            return (null, null);
        });
        return (cached.GameExe, installDir ?? cached.InstallDir);
    }

    private static bool MatchesKnownExecutable(GameLibraryEntry game, string actualPath, bool excludeLauncher)
    {
        var (realExe, _) = ResolveEffectiveGameTarget(game);
        if (!string.IsNullOrWhiteSpace(realExe)
            && string.Equals(realExe, actualPath, StringComparison.OrdinalIgnoreCase))
            return true;
        if (!string.IsNullOrWhiteSpace(game.Executable)
            && string.Equals(game.Executable, actualPath, StringComparison.OrdinalIgnoreCase))
            return !excludeLauncher || (realExe is null && !GameLibraryImport.IsLauncherExecutable(actualPath));
        return false;
    }

    internal static string? ReadWindowExecutablePath(nint window) =>
        ReadLibraryWindowIdentity(window)?.Path;

    internal static bool IsIgnoredAuxiliaryProcess(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return name.Contains("CrashHandler", StringComparison.OrdinalIgnoreCase)
            || name.Contains("CrashReport", StringComparison.OrdinalIgnoreCase)
            || name.Contains("CrashPad", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("unins", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("vcredist", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("UE4Prereq", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("UEPrereq", StringComparison.OrdinalIgnoreCase)
            || name.Contains("EasyAntiCheat", StringComparison.OrdinalIgnoreCase)
            || name.Contains("AntiCheat", StringComparison.OrdinalIgnoreCase)
            || name.Contains("BattlEye", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("ACE-", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("SGuard", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("KRSDK", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("KRInstall", StringComparison.OrdinalIgnoreCase)
            || name.Contains("HoYoKProtect", StringComparison.OrdinalIgnoreCase)
            || name.Contains("mhyprot", StringComparison.OrdinalIgnoreCase)
            || name.Contains("GameGuard", StringComparison.OrdinalIgnoreCase)
            || name.Contains("nProtect", StringComparison.OrdinalIgnoreCase)
            || name.Contains("XIGNCODE", StringComparison.OrdinalIgnoreCase)
            || name.Equals("BEService", StringComparison.OrdinalIgnoreCase)
            || name.Equals("ZFGameBrowser", StringComparison.OrdinalIgnoreCase)
            || name.Contains("UnrealCEF", StringComparison.OrdinalIgnoreCase)
            || name.Contains("QtWebEngine", StringComparison.OrdinalIgnoreCase)
            || name.Contains("WebHelper", StringComparison.OrdinalIgnoreCase)
            || name.Contains("EOSOverlay", StringComparison.OrdinalIgnoreCase)
            || name.Equals("cefprocess", StringComparison.OrdinalIgnoreCase)
            || name.Equals("DXSETUP", StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task<bool> StopLibraryGameAsync(GameLibraryEntry game, CancellationToken token = default)
    {
        var pids = FindRunningLibraryGamePids(game, includeLaunchers: false);
        var includeLaunchers = pids.Count == 0;
        if (includeLaunchers)
            pids = FindRunningLibraryGamePids(game, includeLaunchers: true);
        if (pids.Count == 0) return true;

        // 1) 先礼貌请求关闭所有归属顶层窗口（兼容无边框/DX12/多窗口 UE 游戏 MainWindowHandle 为 0 的情况）
        foreach (var window in AppWindows.Enumerate())
        {
            GetWindowThreadProcessId(window.Handle, out var wpid);
            if (wpid != 0 && pids.Contains((int)wpid))
                PostMessageW(window.Handle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }
        foreach (var pid in pids)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                process.CloseMainWindow();
            }
            catch { }
        }

        // 等待最多 3 秒看是否正常退出（一旦退出立刻返回）
        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(150, token).ConfigureAwait(false);
            pids = FindRunningLibraryGamePids(game, includeLaunchers);
            if (pids.Count == 0) break;
        }

        // 2) 仍驻留的进程尝试结束进程树（带反作弊/提权游戏可能拒绝 Kill，但 WM_CLOSE 已触发平滑退出，
        //    继续轮询最多 4.5 秒等待其彻底退出，避免像鸣潮一样游戏已关却误报关闭失败）
        if (pids.Count > 0)
        {
            foreach (var pid in pids)
            {
                try
                {
                    using var process = Process.GetProcessById(pid);
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);
                }
                catch { }
            }
            for (var i = 0; i < 30; i++)
            {
                await Task.Delay(150, token).ConfigureAwait(false);
                pids = FindRunningLibraryGamePids(game, includeLaunchers);
                if (pids.Count == 0) break;
            }
        }

        // 3) 过滤已经退出但句柄尚未完全回收的进程，并确认是否仍有可见游戏窗口或真实游戏主进程
        if (pids.Count > 0)
        {
            var alive = new HashSet<int>();
            foreach (var pid in pids)
            {
                try
                {
                    using var process = Process.GetProcessById(pid);
                    if (!process.HasExited) alive.Add(pid);
                }
                catch { }
            }
            pids = alive;
        }

        if (pids.Count > 0 && !includeLaunchers)
        {
            var (realExe, _) = ResolveEffectiveGameTarget(game);
            var hasVisibleGameWindow = AppWindows.Enumerate().Any(w =>
            {
                GetWindowThreadProcessId(w.Handle, out var wpid);
                return wpid != 0 && pids.Contains((int)wpid);
            });
            var hasPrimaryExe = !string.IsNullOrWhiteSpace(realExe) && pids.Any(pid =>
                ReadIdentity(pid) is { } id && string.Equals(id.Path, realExe, StringComparison.OrdinalIgnoreCase));
            // 游戏主程序和全部可见窗口均已退出时，残留的通常是后台 SDK/反作弊收尾进程，视为已关闭
            if (!hasVisibleGameWindow && (string.IsNullOrWhiteSpace(realExe) || !hasPrimaryExe))
                pids.Clear();
        }

        var key = "game-library:" + game.Id.ToString("N");
        Records.TryRemove(key, out _);
        return pids.Count == 0;
    }

    internal static bool MatchesLibraryGame(GameLibraryEntry game, nint window, bool trackedOnly = false)
    {
        return ReadLibraryWindowIdentity(window) is { } actual && MatchesLibraryGame(game, window, actual, trackedOnly);
    }

    /// <summary>
    /// 判断指定窗口是否属于该游戏自带的启动器（例如 鸣潮 launcher_main.exe、HoYoPlay、REDprelauncher、LariLauncher 等）。
    /// 用于封面过渡遮罩及时让位，以及启动器已开时直接激活而不重复启动。
    /// </summary>
    internal static bool MatchesLibraryGameLauncher(GameLibraryEntry game, nint window)
    {
        if (ReadLibraryWindowIdentity(window) is not { } actual) return false;
        if (IsIgnoredAuxiliaryProcess(actual.Path)) return false;

        var isLauncher = GameLibraryImport.IsLauncherExecutable(actual.Path);
        var key = "game-library:" + game.Id.ToString("N");
        if (Records.TryGetValue(key, out var record))
        {
            lock (record)
            {
                if (record.Processes.TryGetValue(actual.Pid, out var known) && known == actual && isLauncher)
                    return true;
            }
        }

        if (!isLauncher) return false;

        if (!string.IsNullOrWhiteSpace(game.Executable)
            && string.Equals(game.Executable, actual.Path, StringComparison.OrdinalIgnoreCase))
            return true;

        // 覆盖 launcher.exe -> launcher_main.exe 等同目录/子目录启动器派生进程
        var launcherDir = !string.IsNullOrWhiteSpace(game.Executable)
            ? Path.GetDirectoryName(game.Executable)
            : null;
        if (!string.IsNullOrWhiteSpace(launcherDir))
        {
            var prefix = Path.TrimEndingDirectorySeparator(launcherDir) + Path.DirectorySeparatorChar;
            if (actual.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        var (_, effectiveRoot) = ResolveEffectiveGameTarget(game);
        if (!string.IsNullOrWhiteSpace(effectiveRoot))
        {
            var rootPrefix = Path.TrimEndingDirectorySeparator(effectiveRoot) + Path.DirectorySeparatorChar;
            if (actual.Path.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    internal static bool IsPointerOverWindowOfProcess(nint window)
    {
        if (!GetCursorPos(out var point)) return false;
        GetWindowThreadProcessId(WindowFromPoint(point), out var pointerPid);
        GetWindowThreadProcessId(window, out var windowPid);
        return pointerPid != 0 && pointerPid == windowPid;
    }

    private static ProcessIdentity? ReadLibraryWindowIdentity(nint window)
    {
        if (!GameWindowDetector.IsUsableWindow(window)) return null;
        GetWindowThreadProcessId(window, out var pid);
        return pid == 0 || pid == Environment.ProcessId ? null : ReadIdentity((int)pid);
    }

    internal static GameLibraryEntry? MatchUniqueLibraryGame(IReadOnlyList<GameLibraryEntry> games, nint window)
    {
        if (ReadLibraryWindowIdentity(window) is not { } actual) return null;
        return MatchUniqueLibraryGame(games, window, actual);
    }

    internal sealed record PauseTarget(Guid? GameId, nint Window, int Pid, long Started, bool IsOnline = false, string? OnlineReason = null);

    internal static GameFrameHistory.Target? FindPerformanceTarget(IReadOnlyList<GameLibraryEntry> games, nint window)
    {
        if (ReadLibraryWindowIdentity(window) is not { } actual
            || IsIgnoredAuxiliaryProcess(actual.Path)
            || GameLibraryImport.IsLauncherExecutable(actual.Path)
            || MatchUniqueLibraryGame(games, window, actual) is not { } game) return null;
        return new(game.Id, actual.Pid, actual.Started, window);
    }

    internal static PauseTarget? FindDetailPauseTarget(IReadOnlyList<GameLibraryEntry> games, Guid gameId)
    {
        foreach (var window in AppWindows.Enumerate(allowUntitled: true))
            if (FindPauseTarget(games, window.Handle, gameId) is { } target) return target;
        return null;
    }

    internal static PauseTarget? FindPauseTarget(IReadOnlyList<GameLibraryEntry> games, nint window, Guid? selectedGame = null)
    {
        // 手动暂停时详情页在前台，必须校验游戏归属。自动暂停仍须两次校验前台窗口。
        if (window == 0 || (selectedGame is null && window != Foreground)
            || ReadLibraryWindowIdentity(window) is not { } actual
            || IsIgnoredAuxiliaryProcess(actual.Path)
            || GameLibraryImport.IsLauncherExecutable(actual.Path))
            return null;
        var exe = Path.GetFileNameWithoutExtension(actual.Path);
        var cls = GameWindowDetector.WindowClass(window);
        if (exe.Length == 0 || cls.Length == 0 || !TrainerService.IsGameLikeProcess(window, exe)
            || GameWindowDetector.IsDesktopApp(exe, cls)
            || actual.Path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows)
                + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || ForegroundWatcherService.IsProtected(new(actual.Pid, exe, actual.Path, ""))) return null;
        // 未入库的游戏也按前台窗口识别，不因普通程序全屏或启动器曾启动过它就挂起。
        var game = MatchUniqueLibraryGame(games, window, actual);
        if (selectedGame.HasValue && game?.Id != selectedGame) return null;
        if (!(game is not null && MatchesKnownExecutable(game, actual.Path, excludeLauncher: true))
            && !GameWindowDetector.IsGameForSystemBars(window, (uint)actual.Pid)
            && !(GameWindowDetector.IsGameWindowClass(cls) && GameWindowDetector.CoversOwnMonitor(window)))
            return null;
        var online = OnlineGameDetector.Detect(actual.Pid, actual.Path,
            game?.MatchName ?? game?.Name, game?.InstallDirectory, game?.Metadata?.Genre);
        return selectedGame.HasValue || window == Foreground ? new(game?.Id, window, actual.Pid, actual.Started, online.IsOnline, online.Reason) : null;
    }

    private static GameLibraryEntry? MatchUniqueLibraryGame(IReadOnlyList<GameLibraryEntry> games, nint window,
        ProcessIdentity actual)
    {
        foreach (var trackedOnly in new[] { true, false })
        {
            GameLibraryEntry? match = null;
            foreach (var game in games)
            {
                if (!MatchesLibraryGame(game, window, actual, trackedOnly)) continue;
                if (match is not null) return null;
                match = game;
            }
            if (match is not null) return match;
        }
        return MatchUniquePathToLibraryGame(games, actual);
    }

    private static GameLibraryEntry? MatchUniquePathToLibraryGame(IReadOnlyList<GameLibraryEntry> games, ProcessIdentity actual)
    {
        if (string.IsNullOrWhiteSpace(actual.Path) || IsIgnoredAuxiliaryProcess(actual.Path))
            return null;
        var exeName = Path.GetFileNameWithoutExtension(actual.Path);
        if (exeName.Length == 0 || GameWindowDetector.IsDesktopApp(exeName, ""))
            return null;

        bool IsOwnedByAnotherGame(Guid candidateId)
        {
            var key = "game-library:" + candidateId.ToString("N");
            foreach (var (owner, other) in Records)
            {
                if (owner == key || !owner.StartsWith("game-library:", StringComparison.Ordinal)) continue;
                lock (other)
                    if (other.Processes.TryGetValue(actual.Pid, out var owned) && owned == actual) return true;
            }
            return false;
        }

        // 1) 真实游戏主程序路径唯一匹配（优先穿透启动器识别到的 GameExecutable，再匹配入口 Executable）
        GameLibraryEntry? exeMatch = null;
        foreach (var game in games)
        {
            if (!MatchesKnownExecutable(game, actual.Path, excludeLauncher: true)
                || IsOwnedByAnotherGame(game.Id)) continue;
            if (exeMatch is not null) return null;
            exeMatch = game;
        }
        if (exeMatch is not null) return exeMatch;

        // 2) 安装目录前缀唯一最深匹配（覆盖无边框窗口模式、启动器拉起的子目录真实游戏）
        if (GameLibraryImport.IsLauncherExecutable(actual.Path)) return null;
        GameLibraryEntry? bestDirMatch = null;
        var bestDirLength = -1;
        var bestDirAmbiguous = false;
        foreach (var game in games)
        {
            var (_, effectiveRoot) = ResolveEffectiveGameTarget(game);
            if (effectiveRoot is not { Length: > 0 } root || IsOwnedByAnotherGame(game.Id)) continue;
            var dir = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
            if (!actual.Path.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) continue;
            if (dir.Length > bestDirLength)
            {
                bestDirMatch = game;
                bestDirLength = dir.Length;
                bestDirAmbiguous = false;
            }
            else if (dir.Length == bestDirLength)
            {
                bestDirAmbiguous = true;
            }
        }
        return bestDirAmbiguous ? null : bestDirMatch;
    }

    private static bool MatchesLibraryGame(GameLibraryEntry game, nint window, ProcessIdentity actual, bool trackedOnly)
    {
        var pid = (uint)actual.Pid;
        var key = "game-library:" + game.Id.ToString("N");
        if (Records.TryGetValue(key, out var record))
        {
            lock (record)
            {
                if (record.Processes.TryGetValue((int)pid, out var known) && known == actual
                    && (MatchesKnownExecutable(game, actual.Path, excludeLauncher: true)
                        || (!GameLibraryImport.IsLauncherExecutable(actual.Path)
                            && GameWindowDetector.IsGameForSystemBars(window, pid)))) return true;
            }
        }
        if (trackedOnly) return false;
        var (realExe, effectiveRoot) = ResolveEffectiveGameTarget(game);
        var realExeMatch = !string.IsNullOrWhiteSpace(realExe)
            && string.Equals(realExe, actual.Path, StringComparison.OrdinalIgnoreCase);
        var executableMatch = realExeMatch || (string.IsNullOrEmpty(game.Arguments) && string.IsNullOrEmpty(game.WorkingDirectory)
            && !game.Target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
            && MatchesKnownExecutable(game, actual.Path, excludeLauncher: true));
        var directoryMatch = effectiveRoot is { Length: > 0 } root
            && !GameLibraryImport.IsLauncherExecutable(actual.Path)
            && actual.Path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && GameWindowDetector.IsGameForSystemBars(window, pid);
        if (!executableMatch && !directoryMatch) return false;
        foreach (var (owner, other) in Records)
        {
            if (owner == key || !owner.StartsWith("game-library:", StringComparison.Ordinal)) continue;
            lock (other)
                if (other.Processes.TryGetValue((int)pid, out var owned) && owned == actual) return false;
        }
        return true;
    }

    internal static bool IsForegroundUnlistedGame(nint window)
    {
        if (window == 0 || !GameWindowDetector.IsUsableWindow(window)) return false;
        GetWindowThreadProcessId(window, out var pid);
        return pid != 0 && pid != (uint)Environment.ProcessId && GameWindowDetector.IsGameForSystemBars(window, pid);
    }

    /// <summary>
    /// 查找当前正在运行且已收录于游戏库的游戏：
    /// 优先匹配呼出前的前台窗口；若前台是未入库的游戏则直接返回 null（不误切到后台其它游戏）；
    /// 否则再按顶层窗口 Z 序与运行进程回退查找正在运行的库内游戏。
    /// </summary>
    internal static GameLibraryEntry? FindRunningLibraryGame(IReadOnlyList<GameLibraryEntry> games, nint preferredForegroundWindow = 0)
    {
        if (games.Count == 0) return null;

        // 1. 优先检查呼出前的前台窗口
        if (preferredForegroundWindow != 0 && GameWindowDetector.IsUsableWindow(preferredForegroundWindow))
        {
            GetWindowThreadProcessId(preferredForegroundWindow, out var fgPid);
            if (fgPid != 0 && fgPid != Environment.ProcessId)
            {
                var fgMatch = MatchWindowToLibraryGame(games, preferredForegroundWindow, (int)fgPid);
                if (fgMatch is not null) return fgMatch;

                // 前台本身就是一款正在运行的游戏，但未添加到游戏库 -> 返回 null，打开卡包主页
                if (GameWindowDetector.IsGameForSystemBars(preferredForegroundWindow, fgPid))
                    return null;
            }
        }

        // 2. 按可见窗口 Z 序从上到下查找正在运行的库内游戏
        foreach (var window in AppWindows.Enumerate())
        {
            GetWindowThreadProcessId(window.Handle, out var wpid);
            if (wpid == 0 || wpid == Environment.ProcessId) continue;
            var match = MatchWindowToLibraryGame(games, window.Handle, (int)wpid);
            if (match is not null) return match;
        }

        // 3. 兜底：检查已追踪进程与当前运行进程（支持最小化/启动过渡期）
        var ordered = games.OrderByDescending(g => g.LastLaunched ?? DateTimeOffset.MinValue).ToList();
        foreach (var game in ordered)
        {
            var key = "game-library:" + game.Id.ToString("N");
            if (!Records.TryGetValue(key, out var record)) continue;
            ProcessIdentity[] tracked;
            lock (record) tracked = record.Processes.Values.ToArray();
            foreach (var known in tracked)
            {
                if (ReadIdentity(known.Pid) == known)
                    return game;
            }
        }

        var running = Process.GetProcesses();
        try
        {
            var matched = new HashSet<Guid>();
            foreach (var process in running)
            {
                var pid = process.Id;
                if (pid == 0 || pid == Environment.ProcessId) continue;
                var actual = ReadIdentity(pid);
                if (actual is null) continue;
                var hit = MatchPathToLibraryGame(ordered, actual.Path);
                if (hit is not null) matched.Add(hit.Id);
            }
            if (matched.Count > 0)
                return ordered.FirstOrDefault(g => matched.Contains(g.Id));
        }
        finally
        {
            foreach (var process in running) process.Dispose();
        }
        return null;
    }

    private static GameLibraryEntry? MatchWindowToLibraryGame(IReadOnlyList<GameLibraryEntry> games, nint window, int pid)
    {
        foreach (var game in games)
        {
            if (MatchesLibraryGame(game, window, trackedOnly: true))
                return game;
        }
        foreach (var game in games)
        {
            if (MatchesLibraryGame(game, window, trackedOnly: false))
                return game;
        }
        var actual = ReadIdentity(pid);
        return actual is not null ? MatchPathToLibraryGame(games, actual.Path) : null;
    }

    private static GameLibraryEntry? MatchPathToLibraryGame(IReadOnlyList<GameLibraryEntry> games, string processPath)
    {
        if (string.IsNullOrWhiteSpace(processPath) || IsIgnoredAuxiliaryProcess(processPath)
            || GameLibraryImport.IsLauncherExecutable(processPath))
            return null;

        foreach (var game in games)
        {
            if (MatchesKnownExecutable(game, processPath, excludeLauncher: true))
                return game;
        }

        GameLibraryEntry? bestDirMatch = null;
        var bestDirLength = -1;
        foreach (var game in games)
        {
            var (_, effectiveRoot) = ResolveEffectiveGameTarget(game);
            if (effectiveRoot is not { Length: > 0 } root) continue;
            var dir = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
            if (dir.Length > bestDirLength && processPath.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
            {
                bestDirMatch = game;
                bestDirLength = dir.Length;
            }
        }
        return bestDirMatch;
    }

    private static ProcessIdentity? ReadIdentity(int pid)
    {
        var handle = OpenProcess(0x1000, false, pid);
        if (handle == 0) return null;
        try
        {
            var text = new System.Text.StringBuilder(32768);
            var size = text.Capacity;
            if (!QueryFullProcessImageNameW(handle, 0, text, ref size)
                || !GetProcessTimes(handle, out var created, out _, out _, out _)) return null;
            return new(pid, created, Path.GetFullPath(text.ToString()));
        }
        catch { return null; }
        finally { CloseHandle(handle); }
    }

    private static string? ResolveExecutable(string target)
    {
        try
        {
            if (Path.GetExtension(target).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
                target = DropImportService.ResolveShortcutTarget(target) ?? "";
            if (!Path.GetExtension(target).Equals(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            if (Path.IsPathFullyQualified(target))
                return File.Exists(target) ? Path.GetFullPath(target) : null;
            // 系统磁贴可能只保存 notepad.exe / calc.exe，Shell 能打开，身份解析也应支持。
            var directories = new[] { AppContext.BaseDirectory, Environment.SystemDirectory,
                Environment.GetFolderPath(Environment.SpecialFolder.Windows) }
                .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
            foreach (var directory in directories)
            {
                if (string.IsNullOrWhiteSpace(directory)) continue;
                var candidate = Path.Combine(directory.Trim().Trim('"'), target);
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
            return null;
        }
        catch { return null; }
    }
    private static bool IsExecutableTarget(string target) =>
        Path.GetExtension(target).ToLowerInvariant() is ".exe" or ".lnk";

    private static bool IsCloaked(IntPtr hwnd) =>
        DwmGetWindowAttribute(hwnd, 14, out var cloaked, sizeof(int)) == 0 && cloaked != 0;
    private static bool IsUsableWindow(IntPtr hwnd) => hwnd != 0 && IsWindow(hwnd)
        && IsWindowVisible(hwnd) && !IsCloaked(hwnd) && !IsShellWindow(hwnd);

    private static IntPtr FindProcessWindow(HashSet<int> pids)
    {
        // Z 序快照：越靠上（序号越小）越可能是用户最近用过的那扇窗。
        // 多窗口时按它选，才符合"点底栏图标把刚才那个窗口拿回来"的直觉。
        var zOrder = AppWindows.TopLevelZOrder();
        IntPtr best = 0;
        double bestScore = double.MinValue;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (!pids.Contains((int)pid) || !IsUsableWindow(hwnd)) return true;
            var style = GetWindowLongPtrW(hwnd, -20).ToInt64();
            if ((style & 0x80) != 0) return true;
            var area = WindowArea(hwnd);
            if (area <= 0 && !IsIconic(hwnd)) return true;
            // 尺寸/主窗框架只用来"同一层里"挑，优先顺序是：没最小化 > Z 序靠上 > 主窗框架
            var taskbarWindow = (style & 0x40000) != 0;
            var windowStyle = GetWindowLongPtrW(hwnd, -16).ToInt64();
            var mainFrame = (windowStyle & 0x00C00000) == 0x00C00000
                || (windowStyle & 0x00050000) != 0;
            var z = zOrder.TryGetValue(hwnd, out var index) ? index : 100_000;
            var score = (IsIconic(hwnd) ? 0 : 4_000_000_000_000d)
                + (1_000_000_000_000d - z * 1_000_000d)
                + (taskbarWindow ? 300_000d : 0)
                + (mainFrame ? 200_000d : 0)
                + (GetWindow(hwnd, 4) == 0 ? 100_000d : 0)
                + Math.Min(area, 99_000d);
            Diag($"    [候选窗] hwnd=0x{hwnd.ToInt64():X} z={z} style=0x{windowStyle:X} ex=0x{style:X} area={area} score={score}");
            if (score > bestScore) { bestScore = score; best = hwnd; }
            return true;
        }, 0);
        if (best == 0)
        {
            // 原生（UWP）应用：进程自己不开顶层窗口，窗口在 ApplicationFrameHost 下
            best = FindHostedFrameWindow(pids);
            if (best == 0) return 0;
        }
        var popup = GetLastActivePopup(best);
        // 只有主窗口被模态对话框禁用时才跟随弹窗，避免 Electron 浮窗抢走主界面。
        if (popup != best && (GetWindowLongPtrW(best, -16).ToInt64() & 0x08000000) != 0
            && IsUsableWindow(popup))
        {
            GetWindowThreadProcessId(popup, out var pid);
            if (pids.Contains((int)pid)) return popup;
        }
        return best;
    }

    /// <summary>
    /// 原生（UWP/商店）应用：应用进程自己不开顶层窗口，窗口挂在 ApplicationFrameHost 下。
    /// 按 pids 找到它的框架窗口，否则设置/计算器这类应用永远"没有窗口"可激活。
    /// </summary>
    private static IntPtr FindHostedFrameWindow(HashSet<int> pids)
    {
        IntPtr found = 0;
        EnumWindows((hwnd, _) =>
        {
            if (!IsUsableWindow(hwnd)) return true;
            var cls = new System.Text.StringBuilder(64);
            GetClassNameW(hwnd, cls, 64);
            if (!cls.ToString().Equals("ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase)) return true;

            var core = FindWindowEx(hwnd, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
            if (core == IntPtr.Zero) return true;
            GetWindowThreadProcessId(core, out var corePid);
            if (!pids.Contains((int)corePid)) return true;

            found = hwnd;
            return false;
        }, 0);
        return found;
    }

    internal static Task<LaunchResult> ActivateWindowAsync(IntPtr hwnd, CancellationToken token) =>
        ActivateResultAsync(hwnd, token, maximize: false, fromDock: true);

    internal static Task<LaunchResult> ToggleKnownWindowAsync(IntPtr hwnd, int pid, CancellationToken token) =>
        ToggleKnownWindowCoreAsync(hwnd, pid, explorer: false, token);

    internal static Task<LaunchResult> ToggleExplorerWindowAsync(IntPtr hwnd, int pid, CancellationToken token) =>
        ToggleKnownWindowCoreAsync(hwnd, pid, explorer: true, token);

    internal static Task<LaunchResult> OpenExplorerAsync(LaunchItem item, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            Start(item, null);
            return Task.FromResult(new LaunchResult(LaunchOutcome.Launched));
        }
        catch (Exception ex)
        {
            Diag($"打开文件资源管理器失败：{ex.Message}");
            return Task.FromResult(new LaunchResult(LaunchOutcome.Failed, "未能打开文件资源管理器"));
        }
    }

    private static Task<LaunchResult> ToggleKnownWindowCoreAsync(IntPtr hwnd, int pid, bool explorer, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!(explorer ? AppWindows.IsExplorerWindow(hwnd, pid) : AppWindows.IsWindowForProcess(hwnd, pid)))
            return Task.FromResult(new LaunchResult(LaunchOutcome.Failed));
        var iconic = IsIconic(hwnd);
        if (!iconic && AppWindows.IsForeground(hwnd))
        {
            token.ThrowIfCancellationRequested();
            var queued = ShowWindowAsync(hwnd, 6);
            Diag($"[DockTap] minimize target=0x{hwnd:X} queued={queued}");
            if (queued) return Task.FromResult(new LaunchResult(LaunchOutcome.Activated));
            return Task.FromResult(new LaunchResult(LaunchOutcome.Failed, "窗口未能最小化"));
        }
        Diag($"[DockTap] open target=0x{hwnd:X} priorForeground=0x{GetForegroundWindow():X} iconic={iconic}");
        return ActivateResultAsync(hwnd, token, fromDock: true, expectedPid: pid, explorer: explorer);
    }

    private static async Task<LaunchResult> ActivateResultAsync(IntPtr hwnd, CancellationToken token, bool maximize = true,
        bool fromDock = false, int expectedPid = 0, bool explorer = false)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (expectedPid != 0 && !(explorer ? AppWindows.IsExplorerWindow(hwnd, expectedPid)
                    : AppWindows.IsWindowForProcess(hwnd, expectedPid)))
                return new(LaunchOutcome.Failed);
            if (!IsWindow(hwnd)) break;
            // 最小化的窗口先还原再判断：最小化态可能被 DWM 标记为 cloaked，
            // 而 IsUsableWindow 会把 cloaked 当成"不可用"，直接 break 就是"点图标没反应"。
            var minimized = IsIconic(hwnd);
            if (minimized) ShowWindowAsync(hwnd, 9);
            if (!IsUsableWindow(hwnd) && !minimized) break;
            if (IsHungAppWindow(hwnd))
            {
                // 加载期间可能暂时被 Windows 标记为忙，短暂等待，避免第一次采样就误报。
                await Task.Delay(350, token);
                continue;
            }
            // 最大化主窗口，模态对话框仍保留焦点与原尺寸；不强显托盘隐藏窗。
            var main = GetAncestor(hwnd, 3);
            if (!IsUsableWindow(main)) main = hwnd;
            var canMaximize = maximize && (GetWindowLongPtrW(main, -16).ToInt64() & 0x10000) != 0;
            token.ThrowIfCancellationRequested();
            if (canMaximize)
            {
                if (!IsZoomed(main) || IsIconic(main)) ShowWindowAsync(main, 3);
            }
            else if (IsIconic(main)) ShowWindowAsync(main, 9);
            if (hwnd != main && IsIconic(hwnd)) ShowWindowAsync(hwnd, 9);

            token.ThrowIfCancellationRequested();
            var brought = fromDock ? AppWindows.RequestForeground(hwnd) : AppWindows.BringToFront(hwnd);
            await Task.Delay(140, token);
            var fg = GetForegroundWindow();
            var success = fg == hwnd
                          || (IsUsableWindow(fg) && GetAncestor(fg, 3) == GetAncestor(hwnd, 3))
                          // 抢不到焦点至少要让窗口露出来（否则用户就是"点了没反应"）
                          || AppWindows.IsAboveNormalWindows(hwnd);
            Diag($"激活 hwnd=0x{hwnd.ToInt64():X} attempt={attempt + 1} brought={brought} foreground=0x{fg.ToInt64():X} success={success} canMaximize={canMaximize} maximized={IsZoomed(main)}");
            if (success) return new(LaunchOutcome.Activated);
        }
        return new(LaunchOutcome.Failed, "窗口存在，但未能完成前台切换或最大化；请检查程序权限或手动点击任务栏");
    }

    public static int Minimize(LaunchItem item)
    {
        // 原生/商店应用：窗口挂在 ApplicationFrameHost 下，按包族名找到再收起
        var appId = AppWindows.AppIdOfTarget(item.Target);
        if (appId.Length > 0)
        {
            var count = 0;
            foreach (var window in AppWindows.ForAppId(appId))
                if (IsUsableWindow(window.Handle) && (IsIconic(window.Handle) || ShowWindowAsync(window.Handle, 6))) count++;
            return count;
        }

        var shell = item.Kind is LaunchKind.Url or LaunchKind.Folder || IsDirectoryTarget(item.Target);
        var windows = shell ? new[] { FindShellWindow(item) }
            : ProcessWindows(CollectTargetProcesses(item, ResolveExecutable(item.Target)).Pids);
        var minimized = 0;
        foreach (var hwnd in windows)
            if (IsUsableWindow(hwnd) && (IsIconic(hwnd) || ShowWindowAsync(hwnd, 6))) minimized++;
        return minimized;
    }
    private static IntPtr[] ProcessWindows(HashSet<int> pids)
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (pids.Contains((int)pid) && IsUsableWindow(h)) list.Add(h);
            return true;
        }, 0);

        // UWP 应用的窗口在宿主进程里，也要一起收起
        var hosted = FindHostedFrameWindow(pids);
        if (hosted != IntPtr.Zero && !list.Contains(hosted)) list.Add(hosted);
        return list.ToArray();
    }

    private static IntPtr FindShellWindow(LaunchItem item)
    {
        // 文件夹/URL 由共享进程承载，保持标题匹配路径，但不写入程序身份记录。
        string?[] keys = item.Kind == LaunchKind.Url ? [HostOf(item.Target)]
            : [NormalizeLeaf(item.Target), GetDisplayName(item.Target)];
        IntPtr best = 0;
        double area = 0;
        EnumWindows((h, _) =>
        {
            if (!IsUsableWindow(h)) return true;
            GetWindowThreadProcessId(h, out var pid);
            if (pid == Environment.ProcessId) return true;
            var identity = ReadIdentity((int)pid);
            var folder = item.Kind != LaunchKind.Url;
            if (folder && (identity is null || !Path.GetFileName(identity.Path).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase))) return true;
            var title = WindowText(h);
            if (!keys.Any(k => !string.IsNullOrWhiteSpace(k) && title.Contains(k, StringComparison.OrdinalIgnoreCase))) return true;
            var current = WindowArea(h);
            if (current > area) { best = h; area = current; }
            return true;
        }, 0);
        return best;
    }
    private static double WindowArea(IntPtr h) => GetWindowRect(h, out var r)
        ? Math.Max(0, r.Right - r.Left) * (double)Math.Max(0, r.Bottom - r.Top) : 0;
    private static bool IsShellWindow(IntPtr h)
    {
        var sb = new System.Text.StringBuilder(256);
        GetClassNameW(h, sb, sb.Capacity);
        return sb.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
    }
    private static string WindowText(IntPtr h)
    {
        if (IsHungAppWindow(h)) return "";
        var sb = new System.Text.StringBuilder(1024);
        GetWindowTextW(h, sb, sb.Capacity);
        return sb.ToString();
    }
    private static bool IsDirectoryTarget(string target) => Directory.Exists(target);
    private static string? HostOf(string url)
    {
        try { var host = new Uri(url).Host; return host.StartsWith("www.") ? host[4..] : host; }
        catch { return null; }
    }
    private static string? NormalizeLeaf(string path)
    {
        try { var full = Path.GetFullPath(path).TrimEnd('\\', '/'); return Path.GetFileName(full) is { Length: > 0 } leaf ? leaf : full; }
        catch { return null; }
    }
    private static string? GetDisplayName(string path) => NormalizeLeaf(path)?.ToLowerInvariant() switch
    {
        "downloads" => "下载", "documents" => "文档", "pictures" => "图片", "music" => "音乐",
        "videos" => "视频", "desktop" => "桌面", "favorites" => "收藏夹", "links" => "快速启动",
        "saved games" => "已保存的游戏", "searches" => "搜索", "3d objects" => "三维对象", "contacts" => "联系人", _ => null
    };

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public UIntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }
    private delegate bool EnumWindowsProc(IntPtr h, IntPtr param);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, System.Text.StringBuilder text, ref int size);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32 entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32 entry);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, uint attribute, out int value, int size);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hwnd, int command);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint { public int X, Y; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out CursorPoint point);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(CursorPoint point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetLastActivePopup(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? className, string? windowTitle);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hwnd, System.Text.StringBuilder text, int size);
    private const uint WM_CLOSE = 0x0010;
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hwnd, System.Text.StringBuilder text, int size);
}
