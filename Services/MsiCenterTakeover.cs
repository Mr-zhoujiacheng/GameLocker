namespace GameLocker.Services;

internal interface ICenterComponent
{
    bool Running { get; }
    void Stop();
    void Start();
}

// 单线程管理接管与回滚。先读取全部状态，恢复顺序与停止顺序相反。
internal sealed class MsiCenterTakeover(params ICenterComponent[] components)
{
    private bool[]? _restore;

    internal void Acquire(Func<bool> stillListening)
    {
        // 停止任务可能连带停止服务，必须在第一次操作前保存所有运行状态。
        _restore ??= components.Select(c => c.Running).ToArray();
        for (var i = 0; i < components.Length; i++)
        {
            if (!stillListening()) throw new OperationCanceledException();
            if (!components[i].Running) continue;
            components[i].Stop();
        }
        if (components.Any(c => c.Running)) throw new IOException("原厂组件仍在运行");
    }

    internal bool Restore()
    {
        if (_restore is null) return true;
        var restored = true;
        for (var i = components.Length - 1; i >= 0; i--)
        {
            if (!_restore[i]) continue;
            try
            {
                if (!components[i].Running) components[i].Start();
                if (!components[i].Running) throw new IOException("启动后未运行");
                _restore[i] = false;
            }
            catch (Exception ex)
            {
                restored = false;
                DebugLog.Write($"[Claw 键] 恢复 {components[i].GetType().Name} 失败 {ex.Message}");
            }
        }
        if (restored) _restore = null;
        return restored;
    }
}
