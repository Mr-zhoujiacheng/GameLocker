using System.Runtime.InteropServices;

namespace GameLocker.Services;

/// <summary>为各屏底栏共享窗口和进程树快照。窗口事件在底栏 UI 线程接收。</summary>
internal static class DockWindowSnapshot
{
    private const uint ObjectDestroy = 0x8001;
    private const uint ObjectHide = 0x8003;
    private const uint SkipOwnProcess = 0x0002;
    private const uint RootAncestor = 2;
    private const int WindowFreshMs = 100;
    private const int ProcessTreeFreshMs = 1000;
    private static readonly object Gate = new();
    private static readonly WinEventProc Callback = OnWindowEvent;
    private static Action? _changed;
    private static nint _hook;
    private static List<AppWindow> _windows = [];
    private static Dictionary<int, (int Parent, string Name)> _processTree = [];
    private static long _windowsAt = -WindowFreshMs;
    private static long _processTreeAt = -ProcessTreeFreshMs;

    public static void Subscribe(Action handler)
    {
        if (_changed is null)
            _hook = SetWinEventHook(ObjectDestroy, ObjectHide, 0, Callback, 0, 0, SkipOwnProcess);
        _changed += handler;
    }

    public static void Unsubscribe(Action handler)
    {
        _changed -= handler;
        if (_changed is not null || _hook == 0) return;
        UnhookWinEvent(_hook);
        _hook = 0;
    }

    public static Task<(List<AppWindow> Windows, Dictionary<int, (int Parent, string Name)> ProcessTree)>
        ReadAsync(bool includeProcessTree) => Task.Run(() =>
        {
            lock (Gate)
            {
                if (Environment.TickCount64 - _windowsAt >= WindowFreshMs)
                {
                    _windows = AppWindows.Enumerate(allowUntitled: true);
                    _windowsAt = Environment.TickCount64;
                }

                if (includeProcessTree && Environment.TickCount64 - _processTreeAt >= ProcessTreeFreshMs)
                {
                    _processTree = AppWindows.ProcessTree();
                    _processTreeAt = Environment.TickCount64;
                }

                return (_windows, _processTree);
            }
        });

    private static void OnWindowEvent(nint hook, uint eventType, nint window, int objectId,
        int childId, uint eventThread, uint eventTime)
    {
        if (window == 0 || objectId != 0 || childId != 0) return;
        var root = GetAncestor(window, RootAncestor);
        // 销毁事件送到时，窗口句柄可能已经失效。
        if (root == window || (root == 0 && eventType == ObjectDestroy))
            _changed?.Invoke();
    }

    private delegate void WinEventProc(nint hook, uint eventType, nint window, int objectId,
        int childId, uint eventThread, uint eventTime);

    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(uint eventMin, uint eventMax, nint module,
        WinEventProc callback, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(nint hook);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);
}
