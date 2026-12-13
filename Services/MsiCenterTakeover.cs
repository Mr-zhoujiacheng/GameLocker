namespace GameLocker.Services;

internal interface ICenterComponent
{
    bool Running { get; }
    void Stop();
    void Start();
}

// 已安装但未运行的包也需要阻止后台激活。只释放本轮实际取得的限制。
internal interface ICenterBlock
{
    void Block();
    void Release();
}

internal sealed class MsiCenterTakeover(ICenterComponent[] components, ICenterBlock[] blocks)
{
    internal MsiCenterTakeover(params ICenterComponent[] components) : this(components, []) { }
    private bool[]? _restore;
    internal int PackageCount => blocks.Length;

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
        foreach (var block in blocks)
        {
            if (!stillListening()) throw new OperationCanceledException();
            block.Block();
        }
        if (components.Any(c => c.Running)) throw new IOException("原厂组件仍在运行");
    }

    internal bool Restore()
    {
        if (_restore is null) return true;
        var restored = true;
        for (var i = blocks.Length - 1; i >= 0; i--)
        {
            try { blocks[i].Release(); }
            catch (Exception ex)
            {
                restored = false;
                DebugLog.Write($"[Claw 键] 解除原厂后台限制失败 {ex.Message}");
            }
        }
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
