namespace GameLocker.Services;

internal interface IMsiPackageControl
{
    bool Active { get; }
    void Enter();
    void Leave();
    void Close();
}

internal sealed class MsiPackageBlock(IMsiPackageControl package) : ICenterBlock
{
    private bool _held;

    public void Block()
    {
        if (!_held)
        {
            package.Enter();
            _held = true;
        }
        // 手动打开或其他组件重新激活时，同样须先确认原厂监听者退出。
        if (!package.Active) return;
        package.Close();
        var until = Environment.TickCount64 + 2000;
        while (package.Active)
        {
            if (Environment.TickCount64 >= until) throw new IOException("微星原厂程序仍在运行");
            Thread.Sleep(50);
        }
    }

    public void Release()
    {
        if (!_held) return;
        package.Leave();
        _held = false;
    }
}
