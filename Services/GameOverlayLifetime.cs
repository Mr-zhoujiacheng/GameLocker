using System.Diagnostics;

namespace GameLocker.Services;

// 仅由性能卡片创建。卡片可以先于游戏打开，首次识别到游戏后才开始判断退出。
internal sealed class GameOverlayLifetime(Guid gameId, GameFrameHistory.Target? initial, bool wasRunning,
    Func<bool> findRunningGame)
{
    private GameFrameHistory.Target? _owner = initial?.Game == gameId ? initial : null;
    private bool _seen = wasRunning;
    private int _misses;
    private long _nextProbe;

    // 使用原进程的创建时间区分 PID 复用。切换前台、暂停、收起卡片均不结束监控。
    internal bool ShouldStop(GameFrameHistory.Target? foreground, long now)
    {
        if (_owner is null && foreground?.Game == gameId) _owner = foreground;
        if (_owner is { } owner)
        {
            _seen = true;
            try
            {
                using var process = Process.GetProcessById(owner.Pid);
                return process.HasExited || process.StartTime.ToFileTimeUtc() != owner.Started;
            }
            catch (ArgumentException) { return true; }
            catch (InvalidOperationException) { return true; }
            catch (System.ComponentModel.Win32Exception) { /* 无法读取进程时使用库内检测 */ }
        }

        if (now < _nextProbe) return false;
        bool running;
        try { running = findRunningGame(); }
        catch (Exception ex)
        {
            // 查询失败不能当作游戏已退出，也不能打断同一计时器的性能采样。
            DebugLog.Write($"[监控] 查询游戏进程失败：{ex.Message}");
            _nextProbe = now + 5000;
            _misses = 0;
            return false;
        }
        if (running)
        {
            _seen = true;
            _misses = 0;
        }
        else if (_seen) _misses++;
        _nextProbe = now + (_seen ? 1000 : 5000);
        return _misses >= 2;
    }
}
