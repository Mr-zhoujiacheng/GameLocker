using System.Diagnostics;
using GameLocker.Models;

namespace GameLocker.Services;

/// <summary>只管理卡片启动的实例，生命周期与卡包页面、前台焦点无关。</summary>
internal sealed class CardTrainerSession(GameLibraryEntry game)
{
    private static readonly Dictionary<string, CardTrainerSession> Sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource<int> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _monitor = Task.CompletedTask;
    private int Pid => _ready.Task.IsCompletedSuccessfully ? _ready.Task.Result : 0;

    internal static int? RunningPid(string path)
    {
        lock (Sessions)
            return Sessions.TryGetValue(path, out var session) && session.Pid > 0 ? session.Pid : null;
    }

    internal static bool OwnsWindow(int pid)
    {
        lock (Sessions) return Sessions.Values.Any(session => session.Pid == pid);
    }

    internal static async Task<string?> StartAsync(GameLibraryEntry game, string path)
    {
        CardTrainerSession session;
        lock (Sessions)
        {
            if (!Sessions.TryGetValue(path, out session!)
                || session._ready.Task.IsFaulted
                || session._ready.Task.IsCanceled
                || session._stop.IsCancellationRequested)
            {
                session = new CardTrainerSession(game);
                Sessions[path] = session;
                session._monitor = Task.Run(() => session.MonitorAsync(path));
            }
        }
        try { await session._ready.Task.ConfigureAwait(false); return null; }
        catch (Exception error) { return error.Message; }
    }

    internal static async Task<bool> StopAsync(string path)
    {
        Task monitor;
        lock (Sessions)
        {
            if (!Sessions.TryGetValue(path, out var session)) return false;
            session._stop.Cancel();
            monitor = session._monitor;
        }
        await monitor.ConfigureAwait(false);
        return true;
    }

    internal static async Task ShutdownAsync()
    {
        CardTrainerSession[] sessions;
        lock (Sessions)
        {
            sessions = Sessions.Values.ToArray();
            foreach (var session in sessions) session._stop.Cancel();
        }
        await Task.WhenAll(sessions.Select(session => session._monitor)).ConfigureAwait(false);
    }

    private static bool IsPidAlive(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch { return true; }
    }

    private async Task MonitorAsync(string path)
    {
        var host = Task.Factory.StartNew(() => TrainerWindowHost.Run(game.Id, path, _stop.Token, _ready),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            var seenGame = false;
            var misses = 0;
            var trackedPids = new HashSet<int>();
            while (!host.IsCompleted && !_stop.IsCancellationRequested)
            {
                try
                {
                    if (trackedPids.Count > 0)
                    {
                        lock (Sessions)
                            foreach (var session in Sessions.Values) trackedPids.Remove(session.Pid);
                        trackedPids.RemoveWhere(pid => !IsPidAlive(pid));
                    }

                    if (trackedPids.Count > 0)
                    {
                        seenGame = true;
                        misses = 0;
                    }
                    else
                    {
                        var pids = LaunchService.FindRunningLibraryGamePids(game);
                        // 本地修改器也可能放在游戏安装目录内。
                        lock (Sessions)
                            foreach (var session in Sessions.Values) pids.Remove(session.Pid);
                        if (pids.Count > 0)
                        {
                            trackedPids = pids;
                            seenGame = true;
                            misses = 0;
                        }
                        else if (seenGame && ++misses >= 3)
                        {
                            DebugLog.Write($"[修改器] 游戏已退出，关闭卡片实例 PID={Pid}");
                            break;
                        }
                    }
                }
                catch (Exception error)
                {
                    misses = 0;
                    DebugLog.Write($"[修改器] 游戏状态读取失败：{error.Message}");
                }
                var delayMs = seenGame ? 1500 : 750;
                await Task.WhenAny(host, Task.Delay(delayMs, _stop.Token)).ConfigureAwait(false);
            }
        }
        finally
        {
            _stop.Cancel();
            await host.ConfigureAwait(false);
            lock (Sessions)
            {
                if (Sessions.TryGetValue(path, out var current) && ReferenceEquals(current, this))
                {
                    Sessions.Remove(path);
                    GameLibraryTrainerService.ClearActiveHotkeys(game.Id);
                }
            }
            _stop.Dispose();
        }
    }
}
