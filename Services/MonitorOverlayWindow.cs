using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using GameLocker.Models;

namespace GameLocker.Services;

/// <summary>
/// 性能监控悬浮条：独立 Win32 分层窗口（置顶 / 点击穿透 / 不抢焦点 / 抗锯齿圆角 / 逐像素透明），
/// 按用户在监控磁贴编辑页选的位置（六选一）、大小、配色、常开与“显示项目”摆放，
/// 一排按勾选结果显示 FPS、帧时间、帧波动曲线、CPU（使用/频率/温度/功耗）、TDP 上限、睿频、
/// GPU（使用/频率/功耗/温度）、内存/显存、电池功耗/预计、电量与时间。
/// 用 GDI+ 抗锯齿位图 + UpdateLayeredWindow 逐像素预乘透明绘制，数据由 MonitorService 每秒推送。
/// </summary>
internal sealed class MonitorOverlayWindow : IDisposable
{
    private const string ClassName = "GameLockerMonitorOverlay";
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
    private const uint LWA_ALPHA = 0x00000002;
    private const uint ZBID_UIACCESS = 2;
    private const uint GW_HWNDPREV = 3;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);
    private const int SW_SHOWNOACTIVATE = 4;
    private const int SW_HIDE = 0;
    private const int WM_PAINT = 0x000F;
    private const int WM_ERASEBKGND = 0x0014;
    private const int WM_SETCURSOR = 0x0020;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int WM_NCHITTEST = 0x0084;
    private const int WM_TIMER = 0x0113;
    private const int WM_MOUSEMOVE = 0x0200;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_CAPTURECHANGED = 0x0215;
    private const int WM_POINTERUPDATE = 0x0245;
    private const int WM_POINTERDOWN = 0x0246;
    private const int WM_POINTERUP = 0x0247;
    private const int WM_POINTERCAPTURECHANGED = 0x024C;
    private const int WM_DISPLAYCHANGE = 0x007E;
    private const int WM_DPICHANGED = 0x02E0;
    private const uint WM_APP_TOUCH = 0x8001;
    private const uint WM_APP_REFRESH = 0x8002;
    private const uint PT_TOUCH = 2;
    private const int HTTRANSPARENT = -1;
    private const int HTCLIENT = 1;
    private const int MA_NOACTIVATE = 3;
    private const int GWL_EXSTYLE = -20;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const int VK_LBUTTON = 0x01;
    private const int VK_RBUTTON = 0x02;
    private const int VK_MBUTTON = 0x04;
    private const int SM_SWAPBUTTON = 23;
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;
    private const int IDC_SIZEALL = 32646;
    private const int InteractionTimerId = 1;
    private const uint InteractionTimerActiveMs = 16;
    private const uint InteractionTimerIdleMs = 100;
    private const long LongPressMs = 450;
    private const long TouchLongPressMs = 380;
    private const long LongPressFeedbackDelayMs = 120;
    private const int LongPressMoveSlop = 10;
    private const int TouchLongPressMoveSlop = 22;
    private const int TouchHitPad = 8;
    private const long DragIdleSaveMs = 5000;

    /// <summary>各指标模块基础宽度（96 DPI 基准）与悬浮条尺寸</summary>
    private const int ChipFps = 104;
    private const int ChipGraph = 116;
    private const int ChipCpu = 240;
    private const int ChipGpu = 212;
    private const int ChipBattery = 152;
    private const int ChipMemory = 116;
    private const int ChipClock = 84;
    private const int PadH = 6;
    private const int ModuleGap = 5;
    private const int FramePad = 4;
    private const int BarHeight = 50;
    private const int VerticalCardWidth = 248;
    private const int VerticalPadX = 11;
    private const int VerticalPadY = 9;
    private const int VerticalSectionGap = 9;

    private IntPtr _hwnd;
    private IntPtr _instance;
    private DirectCompositionOverlayPresenter? _dcompPresenter;
    private bool _useDirectComposition;
    private bool _inUiAccessBand;
    private nint _targetMonitorWindow;
    private long _lastElevatedTopmostTick;
    private IntPtr _lastElevatedTopmostFg;
    private static CreateWindowInBandDelegate? _createWindowInBand;
    private static bool _createWindowInBandResolved;
    private double _baseScale = 1;
    private double _scale = 1;
    private int _width;
    private int _height;
    private int _lastScreenW;
    private int _lastScreenH;
    private int _batteryWidth;
    private int _fpsWidth;
    private int _cpuWidth;
    private int _gpuWidth;
    private int _memoryWidth;
    private int _clockWidth;
    private RECT _work;
    private int _x, _y;

    // 用户在监控磁贴编辑页选定的设置
    private MonitorPosition _position;
    private MonitorLayout _layout;
    private double _userScale;
    private MonitorMetric _metrics;
    private MonitorColorTheme _color = MonitorColorTheme.Default;
    private volatile bool _alwaysOn;

    private readonly object _renderGate = new();
    private readonly object _refreshGate = new();
    private int _windowThreadId;
    private bool _refreshPosted;
    private bool _pendingSettingsRelayout;
    private bool? _pendingForeground;
    private MonitorSnapshot? _pendingSnapshot;
    private uint _interactionTimerInterval;

    // 复用 GDI+ 分层离屏画布与测量画布（仅尺寸变更时重建，消除每秒 Bitmap/int[]/DIB 分配与托管预乘循环）
    private IntPtr _surfaceMemDc;
    private IntPtr _surfaceDib;
    private IntPtr _surfaceOldBmp;
    private IntPtr _surfaceBits;
    private Bitmap? _surfaceBitmap;
    private Graphics? _surfaceGraphics;
    private int _surfaceW;
    private int _surfaceH;
    private Bitmap? _measureBitmap;
    private Graphics? _measureGraphics;
    private StringFormat? _measureFormat;

    private Font? _fontTag;
    private Font? _fontLabel;
    private Font? _fontValue;
    private Font? _fontValueZh;
    private Font? _fontUnit;
    private Font? _fontFps;
    private Font? _fontFpsUnit;
    private Font? _fontSub;

    private MonitorSnapshot? _snapshot;
    private volatile bool _visible;

    // 自由拖动位置与长按交互状态（同时支持鼠标与全局原始触屏输入）
    private enum TouchEventKind { Down, Move, Up, Cancel }
    private readonly record struct TouchEvent(TouchEventKind Kind, int X, int Y);
    private readonly ConcurrentQueue<TouchEvent> _touchQueue = new();
    private bool _touchHookAttached;
    private bool _touchDown;
    private POINT _touchPt;
    private long _lastTouchTick;
    private uint _nativeTouchPointerId;
    private bool _hasCustomPosition;
    private int _customX;
    private int _customY;
    private int _customAnchorW;
    private int _customAnchorH;
    private double _customRelX;
    private double _customRelY;
    private bool _hasCustomRelative;
    private readonly Action<int, int>? _onPositionSaved;
    private volatile bool _dragMode;
    private volatile bool _isDragging;
    private bool _dragFromTouch;
    private bool _holdTracking;
    private bool _holdFromTouch;
    private long _holdStartTick;
    private POINT _holdStartPt;
    private float _holdProgress;
    private int _dragOffsetX;
    private int _dragOffsetY;
    private long _lastDragActivityTick;
    private long _lastDragUiRedrawTick;
    private IntPtr _dragForegroundHwnd;
    private bool _prevPrimaryDown;
    private bool _prevSecondaryDown;
    private bool _prevMiddleDown;
    private IntPtr _sizeAllCursor;

    private static WndProcDelegate? _wndProc; // 防止回调被 GC
    private static readonly ConcurrentDictionary<IntPtr, MonitorOverlayWindow> ActiveWindows = new();
    [ThreadStatic] private static MonitorOverlayWindow? _creatingInstance;
    private static bool _registered;

    private enum MetricIcon
    {
        None,
        Cpu,
        Gpu,
        Usage,
        Frequency,
        Temperature,
        Power,
        TdpLimit,
        Boost,
        FrameTime,
        Wave,
        Memory,
        Vram,
        AcPlug,
        Hourglass,
        Clock
    }

    private readonly record struct MetricField(
        string Label,
        string Value,
        string Unit = "",
        Color? ValueColor = null,
        bool UseChineseValueFont = false,
        MetricIcon Icon = MetricIcon.None,
        string HeaderBadge = "");

    public MonitorOverlayWindow(MonitorPosition position, double userScale, MonitorMetric metrics, MonitorColorTheme color, bool alwaysOn,
        MonitorLayout layout = MonitorLayout.Horizontal, int? savedX = null, int? savedY = null, Action<int, int>? onPositionSaved = null)
    {
        _position = position;
        _layout = layout;
        _userScale = Math.Clamp(userScale, 0.6, 1.8);
        _metrics = metrics == MonitorMetric.None ? MonitorMetric.All : metrics;
        _color = color;
        _alwaysOn = alwaysOn;
        if (savedX.HasValue && savedY.HasValue)
        {
            _hasCustomPosition = true;
            _customX = savedX.Value;
            _customY = savedY.Value;
        }
        _onPositionSaved = onPositionSaved;
    }

    /// <summary>该指标（组）是否勾选显示</summary>
    private bool Has(MonitorMetric m) => (_metrics & m) != 0;

    private int HorizontalOuterHeight => Scaled(BarHeight) + Scaled(FramePad) * 2;
    private int OuterHeight => _layout == MonitorLayout.Vertical ? Math.Max(Scaled(40), _height) : HorizontalOuterHeight;

    /// <summary>创建悬浮条，交由 SetForeground 决定显隐；失败返回 false</summary>
    public bool Create()
    {
        try
        {
            _windowThreadId = Environment.CurrentManagedThreadId;
            _instance = GetModuleHandle(null);
            if (!_registered)
            {
                _wndProc = StaticWndProc;
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                    style = 0,
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                    hInstance = _instance,
                    hbrBackground = IntPtr.Zero,
                    lpszClassName = ClassName
                };
                if (RegisterClassExW(ref wc) == 0) return false;
                _registered = true;
            }

            int width, height;
            lock (_renderGate)
            {
                UpdateMetricsLocked();
                width = _width;
                height = OuterHeight;
            }

            var baseExStyle = WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_NOACTIVATE;
            _creatingInstance = this;
            try
            {
                // 优先采用 DirectComposition + WS_EX_NOREDIRECTIONBITMAP（GPU 硬件合成平面，MPO 友好）；
                // 同时在具备 UIAccess 权限时自动使用 CreateWindowInBand(ZBID_UIACCESS) 进入更高 Z-Band。
                var dcompHwnd = CreateOverlayHwnd(baseExStyle | WS_EX_NOREDIRECTIONBITMAP, width, height, out var dcompInBand);
                if (dcompHwnd != IntPtr.Zero)
                {
                    SetLayeredWindowAttributes(dcompHwnd, 0, 255, LWA_ALPHA);
                    var presenter = DirectCompositionOverlayPresenter.TryCreate(dcompHwnd, width, height);
                    if (presenter is not null)
                    {
                        _hwnd = dcompHwnd;
                        _dcompPresenter = presenter;
                        _useDirectComposition = true;
                        _inUiAccessBand = dcompInBand;
                        DebugLog.Write($"[监控浮窗] 已启用 DirectComposition 合成通道 (hw={presenter.IsHardwareAccelerated}, uiAccess={dcompInBand})");
                    }
                    else
                    {
                        DestroyWindow(dcompHwnd);
                    }
                }

                // DirectComposition 不可用时自动回退到传统 GDI UpdateLayeredWindow 通道
                if (_hwnd == IntPtr.Zero)
                {
                    _hwnd = CreateOverlayHwnd(baseExStyle, width, height, out var legacyInBand);
                    _useDirectComposition = false;
                    _inUiAccessBand = legacyInBand;
                    if (_hwnd != IntPtr.Zero)
                        DebugLog.Write($"[监控浮窗] 使用 GDI 分层通道 (uiAccess={legacyInBand})");
                }

                if (_hwnd != IntPtr.Zero)
                    ActiveWindows[_hwnd] = this;
            }
            finally
            {
                _creatingInstance = null;
            }
            if (_hwnd == IntPtr.Zero) return false;

            lock (_renderGate)
            {
                CreateFontsUnlocked();
                AdjustDynamicWidths(force: true);
                FitToWorkArea(allowGrow: false);
                if (_hasCustomPosition) CaptureCustomAnchorLocked(_customX, _customY);
                PlaceWindowLocked();
            }
            _sizeAllCursor = LoadCursorW(IntPtr.Zero, new IntPtr(IDC_SIZEALL));
            UpdateInteractionTimer();
            AttachTouchHook();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>是否常开：常开时切出本软件也一直显示</summary>
    public bool AlwaysOn => _alwaysOn;

    /// <summary>当前是否通过 DirectComposition GPU 通道呈现。</summary>
    internal bool UsesDirectComposition => _useDirectComposition;

    /// <summary>当前是否处于 ZBID_UIACCESS 高级 Z-Band。</summary>
    internal bool UsesUiAccessBand => _inUiAccessBand;

    /// <summary>记录当前前台游戏窗口句柄，用于多屏场景下自动跟随游戏所在显示器（零锁快速写入）。</summary>
    public void SetTargetMonitorWindow(IntPtr window) => Volatile.Write(ref _targetMonitorWindow, window);

    private IntPtr CreateOverlayHwnd(int exStyle, int width, int height, out bool uiAccessBand)
    {
        uiAccessBand = false;
        var inBand = TryCreateWindowInBand((uint)exStyle, width, height);
        if (inBand != IntPtr.Zero)
        {
            uiAccessBand = true;
            return inBand;
        }
        return CreateWindowExW(
            exStyle, ClassName, "GameLocker Monitor", WS_POPUP,
            0, 0, width, height, IntPtr.Zero, IntPtr.Zero, _instance, IntPtr.Zero);
    }

    private IntPtr TryCreateWindowInBand(uint exStyle, int width, int height)
    {
        try
        {
            if (!_createWindowInBandResolved)
            {
                _createWindowInBandResolved = true;
                var user32 = GetModuleHandle("user32.dll");
                if (user32 != IntPtr.Zero)
                {
                    var proc = GetProcAddress(user32, "CreateWindowInBand");
                    if (proc != IntPtr.Zero)
                        _createWindowInBand = Marshal.GetDelegateForFunctionPointer<CreateWindowInBandDelegate>(proc);
                }
            }
            if (_createWindowInBand is null) return IntPtr.Zero;
            return _createWindowInBand(
                exStyle, ClassName, "GameLocker Monitor", unchecked((uint)WS_POPUP),
                0, 0, width, height, IntPtr.Zero, IntPtr.Zero, _instance, IntPtr.Zero, ZBID_UIACCESS);
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    /// <summary>应用新的位置 / 大小 / 配色 / 常开 / 布局样式（编辑页保存后实时生效）</summary>
    public void ApplySettings(MonitorPosition position, double userScale, MonitorMetric metrics, MonitorColorTheme color, bool alwaysOn,
        MonitorLayout layout = MonitorLayout.Horizontal)
    {
        lock (_renderGate)
        {
            _position = position;
            _layout = layout;
            _userScale = Math.Clamp(userScale, 0.6, 1.8);
            _metrics = metrics == MonitorMetric.None ? MonitorMetric.All : metrics;
            _color = color;
            _alwaysOn = alwaysOn;
        }
        if (_hwnd == IntPtr.Zero) return;
        if (Environment.CurrentManagedThreadId != _windowThreadId)
        {
            lock (_refreshGate)
            {
                if (_hwnd == IntPtr.Zero) return;
                _pendingSettingsRelayout = true;
                if (!_refreshPosted)
                    _refreshPosted = PostMessageW(_hwnd, WM_APP_REFRESH, IntPtr.Zero, IntPtr.Zero);
            }
            return;
        }
        ApplySettingsRelayoutOnWindowThread();
    }

    private void ApplySettingsRelayoutOnWindowThread()
    {
        if (_hwnd == IntPtr.Zero) return;
        try
        {
            lock (_renderGate)
            {
                UpdateMetricsLocked();
                CreateFontsUnlocked();
                AdjustDynamicWidths(force: true);
                FitToWorkArea(allowGrow: false);
                PlaceWindowLocked();
            }
            UpdateInteractionTimer();
        }
        catch { }
    }

    // 采样线程不能持绘制锁同步调整窗口。界面的交互定时器也需要这把锁。
    // 界面繁忙时只保留最新数据和显隐状态，不积压逐帧重绘。
    public void Update(MonitorSnapshot snapshot) => PostRefresh(snapshot, null);

    private void PostRefresh(MonitorSnapshot? snapshot, bool? foreground)
    {
        lock (_refreshGate)
        {
            if (_hwnd == IntPtr.Zero) return;
            if (snapshot != null) _pendingSnapshot = snapshot;
            if (foreground.HasValue) _pendingForeground = foreground;
            if (!_refreshPosted)
                _refreshPosted = PostMessageW(_hwnd, WM_APP_REFRESH, IntPtr.Zero, IntPtr.Zero);
        }
    }

    private void ProcessRefresh()
    {
        MonitorSnapshot? snapshot;
        bool? foreground;
        bool relayout;
        lock (_refreshGate)
        {
            _refreshPosted = false;
            snapshot = _pendingSnapshot;
            foreground = _pendingForeground;
            relayout = _pendingSettingsRelayout;
            _pendingSnapshot = null;
            _pendingForeground = null;
            _pendingSettingsRelayout = false;
        }
        if (relayout) ApplySettingsRelayoutOnWindowThread();
        if (foreground.HasValue) ApplyVisibility(foreground.Value);
        if (snapshot == null) return;
        RenderSnapshot(snapshot);
        // 全屏切换可能使悬浮条失去置顶状态，随每秒采样在窗口线程恢复。
        ReassertTopmost();
    }

    private void RenderSnapshot(MonitorSnapshot snapshot)
    {
        try
        {
            lock (_renderGate)
            {
                _snapshot = snapshot;
                if (_hwnd == IntPtr.Zero || !_visible) return;
                var displayChanged = EnsureDisplayMetricsLocked();
                if (displayChanged)
                {
                    PlaceWindowLocked();
                    return;
                }
                if (AdjustDynamicWidths(force: false))
                {
                    FitToWorkArea(allowGrow: false);
                    PlaceWindowLocked();
                }
                else
                {
                    RenderLayeredCore();
                }
            }
        }
        catch { }
    }

    /// <summary>
    /// 主窗口切换前台/后台：后台且当前没有全屏游戏时隐藏悬浮条，
    /// 节省 GPU 更新开销；全屏游戏里即使主窗口在后台也保持显示。
    /// 勾选“常开”时无论前台后台一律显示。
    /// </summary>
    public void SetForeground(bool appForeground, bool fullscreenVisible)
    {
        var foreground = appForeground || fullscreenVisible;
        if (Environment.CurrentManagedThreadId != _windowThreadId)
        {
            PostRefresh(null, foreground);
            return;
        }
        // 初始化或手动修改设置时立即生效，覆盖尚未处理的旧显隐请求。
        lock (_refreshGate) _pendingForeground = null;
        ApplyVisibility(foreground);
    }

    private void ApplyVisibility(bool foreground)
    {
        var shouldShow = _alwaysOn || foreground || _dragMode;
        if (_hwnd == IntPtr.Zero) return;
        if (shouldShow == _visible)
        {
            // 即使已处于可见态（如勾选了“常开”或从桌面切入全屏游戏），
            // 切换前台后仍需立即同步游戏所在显示器并恢复置顶，避免被新激活的全屏窗口压住。
            if (shouldShow)
            {
                lock (_renderGate)
                {
                    if (EnsureDisplayMetricsLocked()) PlaceWindowLocked();
                }
                ReassertTopmost();
            }
            return;
        }
        _visible = shouldShow;
        try
        {
            ShowWindow(_hwnd, shouldShow ? SW_SHOWNOACTIVATE : SW_HIDE);
            if (shouldShow)
            {
                lock (_renderGate)
                {
                    if (!EnsureDisplayMetricsLocked())
                    {
                        AdjustDynamicWidths(force: true);
                        FitToWorkArea(allowGrow: true);
                    }
                    PlaceWindowLocked();
                }
                ReassertTopmost();
            }
            UpdateInteractionTimer();
        }
        catch { }
    }

    /// <summary>按状态动态调整交互定时器频率：隐藏时停用（0Hz），空闲时 100ms，长按蓄力或拖动时 16ms。</summary>
    private void UpdateInteractionTimer()
    {
        var hwnd = _hwnd;
        if (hwnd == IntPtr.Zero) return;
        uint desired = (!_visible && !_dragMode)
            ? 0u
            : (_holdTracking || _dragMode) ? InteractionTimerActiveMs : InteractionTimerIdleMs;
        if (desired == _interactionTimerInterval) return;
        try
        {
            if (desired == 0)
            {
                KillTimer(hwnd, new IntPtr(InteractionTimerId));
            }
            else
            {
                SetTimer(hwnd, new IntPtr(InteractionTimerId), desired, IntPtr.Zero);
            }
            _interactionTimerInterval = desired;
        }
        catch { }
    }

    /// <summary>判断监控条当前是否落到了前台窗口下方（从前台向上沿 GW_HWNDPREV 遍历未遇到 _hwnd）。</summary>
    private bool IsOverlayBelowForeground(out IntPtr foreground)
    {
        foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero || foreground == _hwnd) return false;
        var cursor = GetWindow(foreground, GW_HWNDPREV);
        var steps = 0;
        while (cursor != IntPtr.Zero && ++steps <= 256)
        {
            if (cursor == _hwnd) return false;
            cursor = GetWindow(cursor, GW_HWNDPREV);
        }
        return true;
    }

    /// <summary>
    /// 重新置顶并保持位置（全屏游戏切前后窗口可能被 DWM 降级或被管理员全屏游戏压住）：
    /// 1) 常规 HWND_TOPMOST 置顶；
    /// 2) 若仍落后于前台窗口，先降再升重新插入 TOPMOST 链顶部；
    /// 3) 若仍落后（常见于前台为管理员权限全屏游戏导致 UIPI 拦截），请求已运行的提权助手跨 UIPI 置顶（不抢焦）。
    /// </summary>
    private void ReassertTopmost()
    {
        if (_hwnd == IntPtr.Zero || !_visible) return;
        try
        {
            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
            if (!IsOverlayBelowForeground(out var fg)) return;

            // 部分情况下窗口仍带 WS_EX_TOPMOST 位会被 DWM 跳过重排，先退后进确保重插置顶链头
            SetWindowPos(_hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
            if (!IsOverlayBelowForeground(out fg)) return;

            var now = Environment.TickCount64;
            if (fg != _lastElevatedTopmostFg || now - _lastElevatedTopmostTick >= 500)
            {
                _lastElevatedTopmostFg = fg;
                _lastElevatedTopmostTick = now;
                ElevatedFocusAssist.TryAssistTopmost(_hwnd, timeoutMs: 25);
            }
        }
        catch { }
    }

    public void Dispose()
    {
        DetachTouchHook();
        lock (_renderGate)
        {
            _dcompPresenter?.Dispose();
            _dcompPresenter = null;
            _useDirectComposition = false;
        }
        var hwnd = _hwnd;
        if (hwnd != IntPtr.Zero)
        {
            if (_dragMode)
                ExitDragMode(save: true, redraw: false);
            try { KillTimer(hwnd, new IntPtr(InteractionTimerId)); } catch { }
            _interactionTimerInterval = 0;
            ActiveWindows.TryRemove(hwnd, out _);
            try { DestroyWindow(hwnd); } catch { }
            _hwnd = IntPtr.Zero;
        }
        lock (_refreshGate)
        {
            _refreshPosted = false;
            _pendingSettingsRelayout = false;
            _pendingForeground = null;
            _pendingSnapshot = null;
        }
        lock (_renderGate)
        {
            DisposeSurfaceLocked();
            DisposeMeasureResourcesLocked();
            DeleteFonts();
        }
    }

    // ---- 布局 / 测量 ----

    private int HorizontalGraphWidth() => Has(MonitorMetric.FrameGraph) ? Scaled(ChipGraph) : 0;

    /// <summary>全部横条模块总宽度（外框留白 + 内边距 + 各模块宽度 + 模块间留白）</summary>
    private int TotalWidth()
    {
        var graphW = HorizontalGraphWidth();
        ReadOnlySpan<int> modules = [_fpsWidth, graphW, _cpuWidth, _gpuWidth, _memoryWidth, _batteryWidth, _clockWidth];
        var sum = 0;
        var count = 0;
        foreach (var mw in modules)
        {
            if (mw <= 0) continue;
            sum += mw;
            count++;
        }
        var gaps = count > 1 ? (count - 1) * Scaled(ModuleGap) : 0;
        return Scaled(FramePad * 2 + PadH * 2) + sum + gaps;
    }

    private static StringFormat CreateMeasureFormat()
    {
        var fmt = (StringFormat)StringFormat.GenericTypographic.Clone();
        fmt.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
        return fmt;
    }

    private static SizeF MeasureTextSize(Graphics g, Font font, string text, StringFormat fmt) =>
        string.IsNullOrEmpty(text) ? SizeF.Empty : g.MeasureString(text, font, int.MaxValue, fmt);

    private static int MeasureTextWidth(Graphics g, Font font, string text, StringFormat fmt) =>
        (int)Math.Ceiling(MeasureTextSize(g, font, text, fmt).Width);

    private int MeasureFieldColumnWidth(Graphics g, StringFormat fmt, MetricField field)
    {
        var labelText = field.HeaderBadge.Length > 0 ? $"{field.Label} {field.HeaderBadge}" : field.Label;
        var labelTextW = MeasureTextWidth(g, _fontLabel!, labelText, fmt);
        var topW = field.Icon != MetricIcon.None
            ? Scaled(10) + Scaled(3) + labelTextW
            : labelTextW;
        var valFont = field.UseChineseValueFont ? _fontValueZh! : _fontValue!;
        var valW = MeasureTextWidth(g, valFont, field.Value, fmt);
        var unitW = field.Unit.Length > 0 && field.Value != "—" ? Scaled(2) + MeasureTextWidth(g, _fontUnit!, field.Unit, fmt) : 0;
        return Math.Max(Scaled(36), Math.Max(topW, valW + unitW) + Scaled(4));
    }

    private int MeasureWingModuleWidth(Graphics g, StringFormat fmt, List<MetricField> fields, int minBase)
    {
        if (fields.Count == 0) return 0;
        if (_fontTag is null || _fontLabel is null || _fontValue is null || _fontValueZh is null || _fontUnit is null)
            return Scaled(minBase);

        var wingW = Scaled(36);
        var colsW = 0;
        var colGap = Scaled(10);
        for (var i = 0; i < fields.Count; i++)
        {
            if (i > 0) colsW += colGap;
            colsW += MeasureFieldColumnWidth(g, fmt, fields[i]);
        }
        return Math.Max(wingW + Scaled(9) + colsW + Scaled(10), Scaled(minBase));
    }

    private int MeasureCardModuleWidth(Graphics g, StringFormat fmt, List<MetricField> fields, int minBase, bool includeBatteryCol = false)
    {
        if (fields.Count == 0 && !includeBatteryCol) return 0;
        if (_fontLabel is null || _fontValue is null || _fontValueZh is null || _fontUnit is null)
            return Scaled(minBase);

        var colsW = 0;
        var colGap = Scaled(10);
        var colCount = 0;
        if (includeBatteryCol)
        {
            colsW += MeasureBatterySocColumnWidth(g, fmt);
            colCount++;
        }
        for (var i = 0; i < fields.Count; i++)
        {
            if (colCount > 0) colsW += colGap;
            colsW += MeasureFieldColumnWidth(g, fmt, fields[i]);
            colCount++;
        }
        return Math.Max(Scaled(12) + colsW + Scaled(10), Scaled(minBase));
    }

    private int MeasureBatterySocColumnWidth(Graphics g, StringFormat fmt)
    {
        var snap = _snapshot ?? new MonitorSnapshot();
        var valText = double.IsNaN(snap.BatteryPercent) ? "—" : $"{snap.BatteryPercent:0}";
        var valW = MeasureTextWidth(g, _fontValue!, valText, fmt)
            + (double.IsNaN(snap.BatteryPercent) ? 0 : Scaled(2) + MeasureTextWidth(g, _fontUnit!, "%", fmt));
        var topW = Scaled(17) + Scaled(3) + MeasureTextWidth(g, _fontLabel!, "电量", fmt);
        return Math.Max(Scaled(42), Math.Max(topW, valW) + Scaled(4));
    }

    private int MeasureFpsWidth(Graphics g, StringFormat fmt)
    {
        if (!ShowFpsBlock()) return 0;
        if (_fontFps is null || _fontFpsUnit is null || _fontSub is null || _fontLabel is null || _fontValue is null)
            return Scaled(ChipFps);

        var snap = _snapshot ?? new MonitorSnapshot();
        if (!Has(MonitorMetric.Fps))
            return MeasureCardModuleWidth(g, fmt, [new MetricField("帧时间", "88.8", "ms", Icon: MetricIcon.FrameTime)], 64);

        // 固定使用宽数字样板（888 / FPS / 888 / 88.8ms）预留宽度，
        // 避免有无插帧、原生帧出现或帧率位数变化时监控条忽长忽短。
        var fpsW = Math.Max(
            MeasureTextWidth(g, _fontFps, "888", fmt),
            MeasureTextWidth(g, _fontFps, FormatFps(snap), fmt));
        var unitW = Math.Max(
            MeasureTextWidth(g, _fontFpsUnit, "FPS / 888", fmt),
            MeasureTextWidth(g, _fontFpsUnit, FormatFpsUnitLine(snap), fmt));
        var delayW = Has(MonitorMetric.FrameTime)
            ? Scaled(10) + Scaled(3) + Math.Max(
                MeasureTextWidth(g, _fontSub, "88.8ms", fmt),
                MeasureTextWidth(g, _fontSub, FormatFrameDelay(snap), fmt))
            : 0;
        var rightStackW = Math.Max(unitW, delayW);
        return Math.Max(Scaled(18) + fpsW + Scaled(7) + rightStackW + Scaled(10), Scaled(88));
    }

    private List<MetricField> BuildHorizontalCpuFields(MonitorSnapshot s)
    {
        var list = BuildCpuFields(s);
        if (Has(MonitorMetric.TdpLimit))
            list.Add(BuildTdpField());
        if (Has(MonitorMetric.CpuBoost))
        {
            var cpu = PerformanceService.CachedCpu;
            var t = Theme;
            var boostColor = !cpu.BoostSupported
                ? (Color?)null
                : cpu.BoostMode != 0
                    ? (t.IsMinimal ? (Color?)null : t.PositiveInk)
                    : t.MutedInk;
            list.Add(new("睿频", BoostText(), ValueColor: boostColor, UseChineseValueFont: true, Icon: MetricIcon.Boost));
        }
        return list;
    }

    private int MeasureCpuWidth(Graphics g, StringFormat fmt)
    {
        if (!HasVerticalCpuSection()) return 0;
        return MeasureWingModuleWidth(g, fmt, BuildHorizontalCpuFields(_snapshot ?? new MonitorSnapshot()), 92);
    }

    private int MeasureGpuWidth(Graphics g, StringFormat fmt)
    {
        if (!Has(MonitorMetric.GpuAny)) return 0;
        return MeasureWingModuleWidth(g, fmt, BuildGpuFields(_snapshot ?? new MonitorSnapshot()), 92);
    }

    private int MeasureMemoryWidth(Graphics g, StringFormat fmt)
    {
        if (!HasMemoryBlock()) return 0;
        return MeasureCardModuleWidth(g, fmt, BuildMemoryFields(_snapshot ?? new MonitorSnapshot()), 68);
    }

    private int MeasureBatteryWidth(Graphics g, StringFormat fmt)
    {
        var hasSoc = Has(MonitorMetric.BatteryPercent);
        var hasBat = Has(MonitorMetric.Battery);
        if (!hasSoc && !hasBat) return 0;
        var fields = hasBat ? BuildBatteryFields(_snapshot ?? new MonitorSnapshot()) : [];
        return MeasureCardModuleWidth(g, fmt, fields, hasSoc && !hasBat ? 68 : 88, includeBatteryCol: hasSoc);
    }

    private int MeasureClockWidth(Graphics g, StringFormat fmt)
    {
        if (!Has(MonitorMetric.Clock)) return 0;
        // 用宽数字样板测量时间宽度，避免每秒因数字字宽差异导致悬浮条微抖
        return MeasureCardModuleWidth(g, fmt, [new MetricField("时间", "88:88:88", Icon: MetricIcon.Clock)], 78);
    }

    private bool HasMemoryBlock() => Has(MonitorMetric.Memory | MonitorMetric.GpuVram);

    /// <summary>悬浮条是否需要周期性刷新 powercfg 睿频缓存</summary>
    public bool NeedsCpuSettings => _visible && Has(MonitorMetric.CpuBoost);

    /// <summary>非对称宽度滞回更新：内容变宽立刻扩容防止裁切，变窄留 10px 死区避免每秒抖动。</summary>
    private static bool UpdateWidthWithHysteresis(ref int current, int measured, bool force)
    {
        if (measured == 0)
        {
            if (current == 0) return false;
            current = 0;
            return true;
        }
        if (force || current == 0 || measured > current)
        {
            var next = measured > current && !force ? measured + 2 : measured;
            if (next == current) return false;
            current = next;
            return true;
        }
        if (current - measured >= 10)
        {
            current = measured;
            return true;
        }
        return false;
    }

    private void EnsureMeasureResourcesLocked()
    {
        if (_measureGraphics is not null && _measureFormat is not null) return;
        _measureBitmap ??= new Bitmap(1, 1, PixelFormat.Format32bppPArgb);
        _measureGraphics ??= Graphics.FromImage(_measureBitmap);
        _measureGraphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        _measureFormat ??= CreateMeasureFormat();
    }

    private void DisposeMeasureResourcesLocked()
    {
        _measureFormat?.Dispose(); _measureFormat = null;
        _measureGraphics?.Dispose(); _measureGraphics = null;
        _measureBitmap?.Dispose(); _measureBitmap = null;
    }

    /// <summary>按实际文字重新计算各指标块尺寸；变化时返回 true（调用方负责重设位置与重绘）</summary>
    private bool AdjustDynamicWidths(bool force = false)
    {
        if (_layout == MonitorLayout.Vertical)
            return AdjustVerticalSize(force);

        EnsureMeasureResourcesLocked();
        var g = _measureGraphics!;
        var fmt = _measureFormat!;

        var changed = false;
        changed |= UpdateWidthWithHysteresis(ref _fpsWidth, MeasureFpsWidth(g, fmt), force);
        changed |= UpdateWidthWithHysteresis(ref _cpuWidth, MeasureCpuWidth(g, fmt), force);
        changed |= UpdateWidthWithHysteresis(ref _gpuWidth, MeasureGpuWidth(g, fmt), force);
        changed |= UpdateWidthWithHysteresis(ref _batteryWidth, MeasureBatteryWidth(g, fmt), force);
        changed |= UpdateWidthWithHysteresis(ref _memoryWidth, MeasureMemoryWidth(g, fmt), force);
        changed |= UpdateWidthWithHysteresis(ref _clockWidth, MeasureClockWidth(g, fmt), force);
        var nextH = HorizontalOuterHeight;
        if (_height != nextH)
        {
            _height = nextH;
            changed = true;
        }
        if (!changed) return false;
        _width = TotalWidth();
        return true;
    }

    private bool HasVerticalCpuSection() => Has(MonitorMetric.CpuAny) || Has(MonitorMetric.TdpLimit) || Has(MonitorMetric.CpuBoost);
    private bool HasVerticalPowerFooter() => Has(MonitorMetric.Battery) || Has(MonitorMetric.BatteryPercent) || Has(MonitorMetric.Clock);

    private bool AdjustVerticalSize(bool force)
    {
        var snap = _snapshot ?? new MonitorSnapshot();
        var targetW = Scaled(VerticalCardWidth) + Scaled(FramePad) * 2;
        var targetH = ComputeVerticalOuterHeight(snap);
        var changed = false;
        if (force || _width != targetW)
        {
            _width = targetW;
            changed = true;
        }
        if (force || _height != targetH)
        {
            _height = targetH;
            changed = true;
        }
        return changed;
    }

    private int ComputeVerticalOuterHeight(MonitorSnapshot snap)
    {
        var sections = 0;
        float bodyH = ScaledF(VerticalPadY) * 2f;

        void AddSection(float h)
        {
            if (h <= 0) return;
            if (sections > 0) bodyH += ScaledF(VerticalSectionGap);
            bodyH += h;
            sections++;
        }

        if (ShowFpsBlock())
        {
            if (Has(MonitorMetric.Fps))
                AddSection(ScaledF(40f));
            else
                AddSection(ScaledF(22f));
        }
        if (Has(MonitorMetric.FrameGraph))
            AddSection(ScaledF(54f));
        if (HasVerticalCpuSection())
        {
            var (_, subFields) = BuildVerticalCpuLayout(snap);
            var rows = (subFields.Count + 1) / 2;
            AddSection(ScaledF(22f) + (rows > 0 ? ScaledF(5f) + rows * ScaledF(20f) : 0f));
        }
        if (Has(MonitorMetric.GpuAny))
        {
            var (_, subFields) = BuildVerticalGpuLayout(snap);
            var rows = (subFields.Count + 1) / 2;
            AddSection(ScaledF(22f) + (rows > 0 ? ScaledF(5f) + rows * ScaledF(20f) : 0f));
        }
        if (HasMemoryBlock())
        {
            var memH = 0f;
            if (Has(MonitorMetric.Memory)) memH += ScaledF(22f);
            if (Has(MonitorMetric.GpuVram)) memH += (memH > 0 ? ScaledF(4f) : 0f) + ScaledF(20f);
            AddSection(memH);
        }
        if (HasVerticalPowerFooter())
        {
            var footH = 0f;
            if (Has(MonitorMetric.BatteryPercent) || Has(MonitorMetric.Battery)) footH += ScaledF(22f);
            if (Has(MonitorMetric.Clock)) footH += (footH > 0 ? ScaledF(4f) : 0f) + ScaledF(20f);
            AddSection(footH);
        }

        if (sections == 0) bodyH = ScaledF(40f);
        return (int)Math.Ceiling(bodyH) + Scaled(FramePad) * 2;
    }

    /// <summary>
    /// 按屏幕物理比例计算基准缩放：以 1920×1080 为 1.0 基准，按 min(W/1920, H/1080) 等比归一化，
    /// 保证在 2560×1600 ↔ 1920×1200 ↔ 1280×800 / 1080p ↔ 720p ↔ 4K 等任意分辨率切换时，
    /// 悬浮条占据屏幕的视觉比例始终一致，不再忽大忽小。
    /// </summary>
    internal static double ComputeBaseScale(int screenWidth, int screenHeight, double userScale)
    {
        var clampedUser = Math.Clamp(double.IsFinite(userScale) ? userScale : 1.0, 0.6, 1.8);
        var refScale = screenWidth > 0 && screenHeight > 0
            ? Math.Min(screenWidth / 1920.0, screenHeight / 1080.0)
            : 1.0;
        return Math.Clamp(Math.Clamp(refScale, 0.45, 3.0) * clampedUser, 0.45, 3.2);
    }

    /// <summary>
    /// 按工作区尺寸兜底：文字很长、勾选项目很多或大字号时整体等比缩小一次，
    /// 保证横条与竖栏都始终完整落在屏幕内，不会被裁掉一截。
    /// 分辨率变大或内容明显变窄时会先恢复到基准比例 _baseScale，避免长期单向越缩越小。
    /// </summary>
    private void FitToWorkArea(bool allowGrow = false)
    {
        var workW = _work.Right - _work.Left;
        var workH = _work.Bottom - _work.Top;
        if (workW <= 0 || workH <= 0) return;

        var margin = Math.Max(4, Scaled(10));
        var vMargin = Math.Max(4, Scaled(6));
        var availW = workW - margin * 2;
        var availH = workH - vMargin * 2;

        // 若此前因小屏/长文字临时缩小过，当屏幕恢复或内容显著变窄时先回到基准缩放再测一次
        var shouldRestore = _scale < _baseScale - 0.005
            && (allowGrow
                || (_layout == MonitorLayout.Horizontal && availW > 0 && _width < availW * 0.82)
                || (_layout == MonitorLayout.Vertical && availW > 0 && availH > 0 && _width < availW * 0.85 && _height < availH * 0.85));
        if (shouldRestore)
        {
            _scale = _baseScale;
            CreateFontsUnlocked();
            if (_layout == MonitorLayout.Vertical)
                AdjustVerticalSize(force: true);
            else
                ResetHorizontalWidthsForScaleLocked();
            margin = Math.Max(4, Scaled(10));
            vMargin = Math.Max(4, Scaled(6));
            availW = workW - margin * 2;
            availH = workH - vMargin * 2;
        }

        if (_layout == MonitorLayout.Vertical)
        {
            var factorW = availW > 0 && _width > availW ? (double)availW / _width : 1.0;
            var factorH = availH > 0 && _height > availH ? (double)availH / _height : 1.0;
            var factor = Math.Min(factorW, factorH);
            if (factor >= 0.999) return;
            _scale = Math.Max(0.42, _scale * factor);
            CreateFontsUnlocked();
            AdjustVerticalSize(force: true);
            return;
        }

        if (availW <= 0 || _width <= availW) return;
        var hFactor = (double)availW / _width;
        if (hFactor >= 0.999) return;

        _scale = Math.Max(0.42, _scale * hFactor);
        CreateFontsUnlocked();
        ResetHorizontalWidthsForScaleLocked();
    }

    private void ResetHorizontalWidthsForScaleLocked()
    {
        _batteryWidth = Has(MonitorMetric.Battery) || Has(MonitorMetric.BatteryPercent) ? Scaled(ChipBattery) : 0;
        _fpsWidth = ShowFpsBlock() ? Scaled(ChipFps) : 0;
        _cpuWidth = HasVerticalCpuSection() ? Scaled(ChipCpu) : 0;
        _gpuWidth = Has(MonitorMetric.GpuAny) ? Scaled(ChipGpu) : 0;
        _memoryWidth = HasMemoryBlock() ? Scaled(ChipMemory) : 0;
        _clockWidth = Has(MonitorMetric.Clock) ? Scaled(ChipClock) : 0;
        _width = TotalWidth();
        _height = HorizontalOuterHeight;
        AdjustDynamicWidths(force: true);
    }

    private int Scaled(int v) => Math.Max(1, (int)Math.Round(v * _scale));
    private float ScaledF(float v) => Math.Max(0.5f, (float)(v * _scale));

    /// <summary>获取完整主屏幕边界（包含任务栏区域）；模式切换瞬态返回 0×0 时沿用上次有效值。</summary>
    private RECT GetScreenBoundsSafe()
    {
        var target = Volatile.Read(ref _targetMonitorWindow);
        if (target != 0 && IsWindow(target))
        {
            var mon = MonitorFromWindow(target, MONITOR_DEFAULTTONEAREST);
            if (mon != IntPtr.Zero)
            {
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfoW(mon, ref info)
                    && info.rcMonitor.Right > info.rcMonitor.Left
                    && info.rcMonitor.Bottom > info.rcMonitor.Top)
                {
                    return info.rcMonitor;
                }
            }
        }
        var w = GetSystemMetrics(0);
        var h = GetSystemMetrics(1);
        if (w > 0 && h > 0)
            return new RECT { Left = 0, Top = 0, Right = w, Bottom = h };
        if (_lastScreenW > 0 && _lastScreenH > 0)
            return new RECT { Left = 0, Top = 0, Right = _lastScreenW, Bottom = _lastScreenH };
        return new RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
    }

    /// <summary>获取完整虚拟屏幕边界（支持多显示器自由拖动，单屏时与主屏一致）。</summary>
    private RECT GetVirtualScreenBounds()
    {
        var w = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        var h = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        if (w <= 0 || h <= 0) return GetScreenBoundsSafe();
        var left = GetSystemMetrics(SM_XVIRTUALSCREEN);
        var top = GetSystemMetrics(SM_YVIRTUALSCREEN);
        return new RECT { Left = left, Top = top, Right = left + w, Bottom = top + h };
    }

    private (int X, int Y) ClampToBounds(int x, int y, int width, int height)
    {
        var bounds = GetVirtualScreenBounds();
        var maxX = Math.Max(bounds.Left, bounds.Right - width);
        var maxY = Math.Max(bounds.Top, bounds.Bottom - height);
        return (Math.Clamp(x, bounds.Left, maxX), Math.Clamp(y, bounds.Top, maxY));
    }

    /// <summary>记录当前自定义位置对应的屏幕基准与相对比例，切换分辨率时按比例映射而不覆盖桌面保存坐标。</summary>
    private void CaptureCustomAnchorLocked(int x, int y)
    {
        var bounds = GetVirtualScreenBounds();
        var bw = bounds.Right - bounds.Left;
        var bh = bounds.Bottom - bounds.Top;
        if (bw <= 0 || bh <= 0) return;
        _customAnchorW = bw;
        _customAnchorH = bh;
        var maxX = Math.Max(1, bw - _width);
        var maxY = Math.Max(1, bh - OuterHeight);
        _customRelX = Math.Clamp((double)(x - bounds.Left) / maxX, 0.0, 1.0);
        _customRelY = Math.Clamp((double)(y - bounds.Top) / maxY, 0.0, 1.0);
        _hasCustomRelative = true;
    }

    /// <summary>检测目标显示器/分辨率变化（涵盖游戏全屏切换不触发 WM_DISPLAYCHANGE 与多屏切换的情况），必要时重建缩放与字体。</summary>
    private bool EnsureDisplayMetricsLocked()
    {
        var bounds = GetScreenBoundsSafe();
        var w = bounds.Right - bounds.Left;
        var h = bounds.Bottom - bounds.Top;
        if (bounds.Left == _work.Left && bounds.Top == _work.Top && w == _lastScreenW && h == _lastScreenH) return false;
        UpdateMetricsLocked(bounds);
        CreateFontsUnlocked();
        AdjustDynamicWidths(force: true);
        FitToWorkArea(allowGrow: false);
        return true;
    }

    /// <summary>摆放悬浮条（调用方已持有 _renderGate）。</summary>
    private void PlaceWindowLocked()
    {
        if (_hwnd == IntPtr.Zero) return;
        EnsureDisplayMetricsLocked();
        AdjustDynamicWidths(force: false);
        FitToWorkArea(allowGrow: false);
        var h = OuterHeight;
        int x, y;
        if (_hasCustomPosition)
        {
            var vBounds = GetVirtualScreenBounds();
            var vw = vBounds.Right - vBounds.Left;
            var vh = vBounds.Bottom - vBounds.Top;
            if (_hasCustomRelative && (_customAnchorW != vw || _customAnchorH != vh))
            {
                // 分辨率临时改变时按相对位置等比映射，保留原桌面 _customX/_customY，退出游戏后精确复原
                var mappedX = vBounds.Left + (int)Math.Round(_customRelX * Math.Max(0, vw - _width));
                var mappedY = vBounds.Top + (int)Math.Round(_customRelY * Math.Max(0, vh - h));
                (x, y) = ClampToBounds(mappedX, mappedY, _width, h);
            }
            else
            {
                (x, y) = ClampToBounds(_customX, _customY, _width, h);
                _customX = x;
                _customY = y;
                CaptureCustomAnchorLocked(x, y);
            }
        }
        else
        {
            var workW = _work.Right - _work.Left;
            var margin = Math.Max(4, Scaled(8));
            var vMargin = Math.Max(1, Scaled(2));
            x = _position switch
            {
                MonitorPosition.TopLeft or MonitorPosition.BottomLeft => _work.Left + margin,
                MonitorPosition.TopRight or MonitorPosition.BottomRight => _work.Right - _width - margin,
                _ => _work.Left + (workW - _width) / 2
            };
            y = _position is MonitorPosition.BottomLeft or MonitorPosition.BottomCenter or MonitorPosition.BottomRight
                ? _work.Bottom - h - vMargin
                : _work.Top + vMargin;
        }
        _x = x;
        _y = y;
        SetWindowPos(_hwnd, new IntPtr(-1), x, y, _width, h, SWP_NOACTIVATE);
        RenderLayeredCore();
    }

    private void UpdateMetricsLocked(RECT? overrideBounds = null)
    {
        var bounds = overrideBounds ?? GetScreenBoundsSafe();
        _work = bounds;
        _lastScreenW = bounds.Right - bounds.Left;
        _lastScreenH = bounds.Bottom - bounds.Top;
        _baseScale = ComputeBaseScale(_lastScreenW, _lastScreenH, _userScale);
        _scale = _baseScale;
        if (_layout == MonitorLayout.Vertical)
        {
            _width = Scaled(VerticalCardWidth) + Scaled(FramePad) * 2;
            _height = ComputeVerticalOuterHeight(_snapshot ?? new MonitorSnapshot());
            return;
        }
        _batteryWidth = Has(MonitorMetric.Battery) || Has(MonitorMetric.BatteryPercent) ? Scaled(ChipBattery) : 0;
        _fpsWidth = ShowFpsBlock() ? Scaled(ChipFps) : 0;
        _cpuWidth = HasVerticalCpuSection() ? Scaled(ChipCpu) : 0;
        _gpuWidth = Has(MonitorMetric.GpuAny) ? Scaled(ChipGpu) : 0;
        _memoryWidth = HasMemoryBlock() ? Scaled(ChipMemory) : 0;
        _clockWidth = Has(MonitorMetric.Clock) ? Scaled(ChipClock) : 0;
        _width = TotalWidth();
        _height = HorizontalOuterHeight;
    }

    private void CreateFonts()
    {
        lock (_renderGate)
        {
            CreateFontsUnlocked();
        }
    }

    private void CreateFontsUnlocked()
    {
        DeleteFonts();
        var t = Theme;
        var valFam = t.ValueFontFamily;
        var lblFam = t.LabelFontFamily;
        var fpsStyle = t.FpsItalic ? (FontStyle.Bold | FontStyle.Italic) : FontStyle.Bold;
        _fontTag = new Font(valFam, Math.Max(6f, (float)((t.UseMonospace ? 8.4 : 8.8) * _scale)), FontStyle.Bold, GraphicsUnit.Pixel);
        _fontLabel = new Font(lblFam, Math.Max(6f, (float)(9.2 * _scale)), FontStyle.Bold, GraphicsUnit.Pixel);
        _fontValue = new Font(valFam, Math.Max(7.5f, (float)((t.UseMonospace ? 12.6 : 13.2) * _scale)), FontStyle.Bold, GraphicsUnit.Pixel);
        _fontValueZh = new Font(lblFam, Math.Max(7f, (float)(12.2 * _scale)), FontStyle.Bold, GraphicsUnit.Pixel);
        _fontUnit = new Font(valFam, Math.Max(6f, (float)((t.UseMonospace ? 9.1 : 9.6) * _scale)), FontStyle.Bold, GraphicsUnit.Pixel);
        _fontFps = new Font(valFam, Math.Max(10f, (float)((t.UseMonospace ? 19.4 : 20.5) * _scale)), fpsStyle, GraphicsUnit.Pixel);
        _fontFpsUnit = new Font(valFam, Math.Max(6f, (float)(8.8 * _scale)), fpsStyle, GraphicsUnit.Pixel);
        _fontSub = new Font(t.UseMonospace ? valFam : lblFam, Math.Max(6f, (float)(9.0 * _scale)), FontStyle.Regular, GraphicsUnit.Pixel);
    }

    private void DeleteFonts()
    {
        _fontTag?.Dispose(); _fontTag = null;
        _fontLabel?.Dispose(); _fontLabel = null;
        _fontValue?.Dispose(); _fontValue = null;
        _fontValueZh?.Dispose(); _fontValueZh = null;
        _fontUnit?.Dispose(); _fontUnit = null;
        _fontFps?.Dispose(); _fontFps = null;
        _fontFpsUnit?.Dispose(); _fontFpsUnit = null;
        _fontSub?.Dispose(); _fontSub = null;
    }

    // ---- 绘制 ----

    private void Paint()
    {
        if (_hwnd == IntPtr.Zero) return;
        var hdc = BeginPaint(_hwnd, out var ps);
        if (hdc != IntPtr.Zero) EndPaint(_hwnd, ref ps);
    }

    private bool EnsureSurfaceLocked(int w, int h, IntPtr screenDc)
    {
        if (_surfaceW == w && _surfaceH == h && _surfaceGraphics is not null && _surfaceMemDc != IntPtr.Zero)
            return true;

        DisposeSurfaceLocked();

        var mem = CreateCompatibleDC(screenDc);
        if (mem == IntPtr.Zero) return false;

        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0,
                biSizeImage = (uint)(w * h * 4)
            }
        };
        var dib = CreateDIBSection(mem, ref bmi, 0, out var bits, IntPtr.Zero, 0);
        if (dib == IntPtr.Zero || bits == IntPtr.Zero)
        {
            if (dib != IntPtr.Zero) DeleteObject(dib);
            DeleteDC(mem);
            return false;
        }

        var oldBmp = SelectObject(mem, dib);
        try
        {
            // 直接在 32bpp 预乘 DIB 内存上创建 GDI+ Bitmap，零托管 int[] 分配、零像素拷贝、零手工预乘循环
            var bmp = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, bits);
            var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.CompositingMode = CompositingMode.SourceOver;

            _surfaceMemDc = mem;
            _surfaceDib = dib;
            _surfaceOldBmp = oldBmp;
            _surfaceBits = bits;
            _surfaceBitmap = bmp;
            _surfaceGraphics = g;
            _surfaceW = w;
            _surfaceH = h;
            return true;
        }
        catch
        {
            SelectObject(mem, oldBmp);
            DeleteObject(dib);
            DeleteDC(mem);
            return false;
        }
    }

    private void DisposeSurfaceLocked()
    {
        _surfaceGraphics?.Dispose(); _surfaceGraphics = null;
        _surfaceBitmap?.Dispose(); _surfaceBitmap = null;
        if (_surfaceMemDc != IntPtr.Zero)
        {
            if (_surfaceOldBmp != IntPtr.Zero) SelectObject(_surfaceMemDc, _surfaceOldBmp);
            if (_surfaceDib != IntPtr.Zero) DeleteObject(_surfaceDib);
            DeleteDC(_surfaceMemDc);
        }
        _surfaceMemDc = IntPtr.Zero;
        _surfaceDib = IntPtr.Zero;
        _surfaceOldBmp = IntPtr.Zero;
        _surfaceBits = IntPtr.Zero;
        _surfaceW = 0;
        _surfaceH = 0;
    }

    /// <summary>
    /// 使用复用 32bpp 预乘 DIB + GDI+ 绘制抗锯齿圆角暗玻底板、渐隐分隔线、柔光帧曲线与高对比对齐指标，
    /// 再直接通过 UpdateLayeredWindow 提交（零每帧位图/数组分配与像素预乘拷贝）。
    /// </summary>
    private void RenderLayeredCore()
    {
        var w = Math.Clamp(_width, 0, 8192);
        var h = Math.Clamp(OuterHeight, 0, 8192);
        if (w <= 4 || h <= 4 || _hwnd == IntPtr.Zero) return;
        if (_fontLabel is null) CreateFontsUnlocked();

        var screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return;
        try
        {
            if (!EnsureSurfaceLocked(w, h, screen)) return;
            var g = _surfaceGraphics!;
            g.ResetClip();
            g.Clear(Color.Transparent);

            if (_layout == MonitorLayout.Vertical)
                DrawVerticalOverlay(g, w, h);
            else if (TotalWidth() > Scaled(FramePad * 2 + PadH * 2))
                DrawOverlay(g, w, h);

            g.Flush(FlushIntention.Sync);

            if (_useDirectComposition && _dcompPresenter is not null)
            {
                _dcompPresenter.Present(_surfaceBits, w, h);
                return;
            }

            var dst = new POINT { X = _x, Y = _y };
            var src = new POINT();
            var size = new SIZE { CX = w, CY = h };
            var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
            UpdateLayeredWindow(_hwnd, screen, ref dst, ref size, _surfaceMemDc, ref src, 0, ref blend, 2 /*ULW_ALPHA*/);
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    /// <summary>一组指标配色（组合色）：每种主题给各数据块分配协调的高亮主题色</summary>
    private readonly record struct MonitorPalette(
        Color Fps, Color Graph, Color Cpu, Color Gpu, Color Battery, Color Soc, Color Memory, Color Clock);

    private enum ThemeShellShape { Rounded, Chamfered, Sharp, SquareDouble }
    private enum ThemeCardStyle { GlassCard, CyberFrame, LightElevated, CarbonChassis, TerminalBox, GhostBorderless }
    private enum ThemeLoadBarStyle { SmoothGradient, SegmentedLed, Tachometer, RetroBlock, Hairline }

    private readonly record struct MonitorThemeSpec(
        MonitorPalette Palette,
        bool IsLight,
        bool IsMinimal,
        ThemeShellShape ShellShape,
        float OuterRadius,
        float InnerRadius,
        ThemeCardStyle CardStyle,
        ThemeLoadBarStyle LoadBarStyle,
        string ValueFontFamily,
        string LabelFontFamily,
        bool UseMonospace,
        bool FpsItalic,
        Color BgTop,
        Color BgMid,
        Color BgBottom,
        Color RimTop,
        Color RimBottom,
        Color CardFillTop,
        Color CardFillBottom,
        Color CardBorder,
        Color WellFill,
        Color WellBorder,
        Color GridLine,
        Color ValueInk,
        Color LabelInk,
        Color UnitInk,
        Color MutedInk,
        Color SubInk,
        Color DividerInk,
        Color TextShadow,
        Color PositiveInk,
        Color WarnInk,
        Color DangerInk,
        bool DrawTopSheen,
        bool DrawScanlines,
        bool DrawCarbonPattern,
        bool DrawRacingStripe,
        bool DrawCyberReticles,
        bool DrawFpsAmbientGlow);

    private MonitorThemeSpec Theme => _color switch
    {
        // 2. 赛博机甲：45° 切角装甲外壳 + 霓虹线框 + LED 分段负载条 + 几何机甲字体
        MonitorColorTheme.Neon => new(
            Palette: new(
                Color.FromArgb(0xFF, 0xFF, 0x2E, 0x88), Color.FromArgb(0xFF, 0xFF, 0xE6, 0x00), Color.FromArgb(0xFF, 0x00, 0xF5, 0xD4),
                Color.FromArgb(0xFF, 0xC7, 0x7D, 0xFF), Color.FromArgb(0xFF, 0xFF, 0x7B, 0x00), Color.FromArgb(0xFF, 0xFF, 0xD1, 0x66),
                Color.FromArgb(0xFF, 0x38, 0xBD, 0xF8), Color.FromArgb(0xFF, 0x72, 0xEF, 0xDD)),
            IsLight: false, IsMinimal: false,
            ShellShape: ThemeShellShape.Chamfered, OuterRadius: 10.5f, InnerRadius: 6.5f,
            CardStyle: ThemeCardStyle.CyberFrame, LoadBarStyle: ThemeLoadBarStyle.SegmentedLed,
            ValueFontFamily: "Bahnschrift", LabelFontFamily: "Microsoft YaHei UI", UseMonospace: false, FpsItalic: false,
            BgTop: Color.FromArgb(240, 20, 10, 42), BgMid: Color.FromArgb(244, 11, 6, 28), BgBottom: Color.FromArgb(248, 6, 3, 16),
            RimTop: Color.FromArgb(215, 0, 245, 212), RimBottom: Color.FromArgb(195, 255, 46, 136),
            CardFillTop: Color.FromArgb(148, 17, 10, 36), CardFillBottom: Color.FromArgb(172, 9, 5, 22),
            CardBorder: Color.FromArgb(110, 0, 245, 212),
            WellFill: Color.FromArgb(155, 6, 3, 16), WellBorder: Color.FromArgb(90, 255, 46, 136),
            GridLine: Color.FromArgb(40, 0, 245, 212),
            ValueInk: Color.FromArgb(255, 244, 252, 255), LabelInk: Color.FromArgb(212, 168, 226, 245),
            UnitInk: Color.FromArgb(200, 146, 214, 238), MutedInk: Color.FromArgb(145, 148, 136, 186),
            SubInk: Color.FromArgb(228, 206, 238, 255), DividerInk: Color.FromArgb(52, 0, 245, 212),
            TextShadow: Color.FromArgb(150, 0, 0, 0),
            PositiveInk: Color.FromArgb(255, 0, 245, 212), WarnInk: Color.FromArgb(255, 255, 230, 0), DangerInk: Color.FromArgb(255, 255, 46, 136),
            DrawTopSheen: false, DrawScanlines: true, DrawCarbonPattern: false, DrawRacingStripe: false, DrawCyberReticles: true, DrawFpsAmbientGlow: true),

        // 3. 白瓷浅雾：浅色亮面磨砂玻璃 + 纯白浮卡 + 深邃宝石色高对比字迹（真正浅色模式）
        MonitorColorTheme.Ice => new(
            Palette: new(
                Color.FromArgb(0xFF, 0x05, 0x96, 0x69), Color.FromArgb(0xFF, 0x02, 0x84, 0xC7), Color.FromArgb(0xFF, 0x25, 0x63, 0xEB),
                Color.FromArgb(0xFF, 0x7C, 0x3A, 0xED), Color.FromArgb(0xFF, 0xD9, 0x77, 0x06), Color.FromArgb(0xFF, 0xEA, 0x58, 0x0C),
                Color.FromArgb(0xFF, 0x0D, 0x94, 0x88), Color.FromArgb(0xFF, 0x33, 0x41, 0x55)),
            IsLight: true, IsMinimal: false,
            ShellShape: ThemeShellShape.Rounded, OuterRadius: 15f, InnerRadius: 10f,
            CardStyle: ThemeCardStyle.LightElevated, LoadBarStyle: ThemeLoadBarStyle.SmoothGradient,
            ValueFontFamily: "Segoe UI", LabelFontFamily: "Microsoft YaHei UI", UseMonospace: false, FpsItalic: false,
            BgTop: Color.FromArgb(242, 248, 251, 255), BgMid: Color.FromArgb(244, 238, 244, 252), BgBottom: Color.FromArgb(246, 226, 236, 248),
            RimTop: Color.FromArgb(245, 255, 255, 255), RimBottom: Color.FromArgb(175, 168, 188, 214),
            CardFillTop: Color.FromArgb(236, 255, 255, 255), CardFillBottom: Color.FromArgb(222, 245, 249, 255),
            CardBorder: Color.FromArgb(34, 15, 23, 42),
            WellFill: Color.FromArgb(215, 232, 240, 250), WellBorder: Color.FromArgb(36, 15, 23, 42),
            GridLine: Color.FromArgb(32, 15, 23, 42),
            ValueInk: Color.FromArgb(255, 15, 23, 42), LabelInk: Color.FromArgb(228, 71, 85, 105),
            UnitInk: Color.FromArgb(210, 100, 116, 139), MutedInk: Color.FromArgb(165, 148, 163, 184),
            SubInk: Color.FromArgb(225, 51, 65, 85), DividerInk: Color.FromArgb(30, 15, 23, 42),
            TextShadow: Color.FromArgb(0, 0, 0, 0),
            PositiveInk: Color.FromArgb(255, 5, 150, 105), WarnInk: Color.FromArgb(255, 217, 119, 6), DangerInk: Color.FromArgb(255, 220, 38, 38),
            DrawTopSheen: true, DrawScanlines: false, DrawCarbonPattern: false, DrawRacingStripe: false, DrawCyberReticles: false, DrawFpsAmbientGlow: true),

        // 4. 极速仪表：碳纤纹理赛车底盘 + 红金顶条 + 斜体竞速帧率 + 绿黄红转速表负载条
        MonitorColorTheme.Sunset => new(
            Palette: new(
                Color.FromArgb(0xFF, 0xFF, 0xD6, 0x0A), Color.FromArgb(0xFF, 0xFF, 0x45, 0x3A), Color.FromArgb(0xFF, 0xFF, 0x9F, 0x0A),
                Color.FromArgb(0xFF, 0xFF, 0x6B, 0x2B), Color.FromArgb(0xFF, 0xF5, 0xD0, 0x8A), Color.FromArgb(0xFF, 0xFF, 0xE0, 0x66),
                Color.FromArgb(0xFF, 0xFF, 0x8A, 0x65), Color.FromArgb(0xFF, 0xE8, 0xDF, 0xD1)),
            IsLight: false, IsMinimal: false,
            ShellShape: ThemeShellShape.Sharp, OuterRadius: 5.5f, InnerRadius: 4f,
            CardStyle: ThemeCardStyle.CarbonChassis, LoadBarStyle: ThemeLoadBarStyle.Tachometer,
            ValueFontFamily: "Segoe UI", LabelFontFamily: "Microsoft YaHei UI", UseMonospace: false, FpsItalic: true,
            BgTop: Color.FromArgb(244, 34, 30, 28), BgMid: Color.FromArgb(247, 21, 19, 18), BgBottom: Color.FromArgb(250, 13, 12, 11),
            RimTop: Color.FromArgb(205, 255, 78, 56), RimBottom: Color.FromArgb(95, 255, 175, 54),
            CardFillTop: Color.FromArgb(175, 14, 12, 11), CardFillBottom: Color.FromArgb(205, 8, 7, 7),
            CardBorder: Color.FromArgb(62, 255, 148, 66),
            WellFill: Color.FromArgb(185, 7, 6, 6), WellBorder: Color.FromArgb(64, 255, 92, 62),
            GridLine: Color.FromArgb(36, 255, 196, 112),
            ValueInk: Color.FromArgb(255, 252, 247, 240), LabelInk: Color.FromArgb(210, 214, 196, 178),
            UnitInk: Color.FromArgb(196, 224, 194, 162), MutedInk: Color.FromArgb(148, 176, 162, 148),
            SubInk: Color.FromArgb(230, 242, 222, 198), DividerInk: Color.FromArgb(46, 255, 148, 66),
            TextShadow: Color.FromArgb(155, 0, 0, 0),
            PositiveInk: Color.FromArgb(255, 52, 211, 110), WarnInk: Color.FromArgb(255, 255, 204, 48), DangerInk: Color.FromArgb(255, 255, 69, 58),
            DrawTopSheen: false, DrawScanlines: false, DrawCarbonPattern: true, DrawRacingStripe: true, DrawCyberReticles: false, DrawFpsAmbientGlow: true),

        // 5. 复古终端：绿屏 CRT 扫描线 + Consolas 等宽字体 + 双线方框 + 像素块进度条
        MonitorColorTheme.Aurora => new(
            Palette: new(
                Color.FromArgb(0xFF, 0x3C, 0xFF, 0x78), Color.FromArgb(0xFF, 0x80, 0xFF, 0x44), Color.FromArgb(0xFF, 0x38, 0xF2, 0x7A),
                Color.FromArgb(0xFF, 0x4D, 0xFF, 0xB8), Color.FromArgb(0xFF, 0xFF, 0xB8, 0x33), Color.FromArgb(0xFF, 0xFF, 0xD0, 0x66),
                Color.FromArgb(0xFF, 0x52, 0xFF, 0xA8), Color.FromArgb(0xFF, 0x99, 0xFF, 0xBE)),
            IsLight: false, IsMinimal: false,
            ShellShape: ThemeShellShape.SquareDouble, OuterRadius: 2f, InnerRadius: 1.5f,
            CardStyle: ThemeCardStyle.TerminalBox, LoadBarStyle: ThemeLoadBarStyle.RetroBlock,
            ValueFontFamily: "Consolas", LabelFontFamily: "Microsoft YaHei UI", UseMonospace: true, FpsItalic: false,
            BgTop: Color.FromArgb(244, 5, 22, 11), BgMid: Color.FromArgb(247, 3, 15, 7), BgBottom: Color.FromArgb(250, 2, 9, 4),
            RimTop: Color.FromArgb(225, 60, 255, 120), RimBottom: Color.FromArgb(165, 36, 198, 86),
            CardFillTop: Color.FromArgb(148, 2, 12, 6), CardFillBottom: Color.FromArgb(175, 1, 7, 3),
            CardBorder: Color.FromArgb(92, 60, 255, 120),
            WellFill: Color.FromArgb(175, 1, 8, 3), WellBorder: Color.FromArgb(105, 60, 255, 120),
            GridLine: Color.FromArgb(44, 60, 255, 120),
            ValueInk: Color.FromArgb(255, 206, 255, 220), LabelInk: Color.FromArgb(215, 108, 232, 146),
            UnitInk: Color.FromArgb(200, 82, 224, 128), MutedInk: Color.FromArgb(145, 76, 152, 100),
            SubInk: Color.FromArgb(225, 134, 246, 168), DividerInk: Color.FromArgb(62, 60, 255, 120),
            TextShadow: Color.FromArgb(88, 36, 255, 108),
            PositiveInk: Color.FromArgb(255, 60, 255, 120), WarnInk: Color.FromArgb(255, 255, 204, 51), DangerInk: Color.FromArgb(255, 255, 92, 92),
            DrawTopSheen: false, DrawScanlines: true, DrawCarbonPattern: false, DrawRacingStripe: false, DrawCyberReticles: false, DrawFpsAmbientGlow: false),

        // 6. 隐形极简：高透无框电竞 HUD + 极细分隔线 + 强阴影纯白数字（最低画面遮挡）
        MonitorColorTheme.Mono => new(
            Palette: new(
                Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), Color.FromArgb(0xFF, 0xE6, 0xEC, 0xF5), Color.FromArgb(0xFF, 0xF2, 0xF6, 0xFC),
                Color.FromArgb(0xFF, 0xE2, 0xE8, 0xF0), Color.FromArgb(0xFF, 0xF2, 0xF6, 0xFC), Color.FromArgb(0xFF, 0xE2, 0xE8, 0xF0),
                Color.FromArgb(0xFF, 0xF2, 0xF6, 0xFC), Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF)),
            IsLight: false, IsMinimal: true,
            ShellShape: ThemeShellShape.Rounded, OuterRadius: 11f, InnerRadius: 6f,
            CardStyle: ThemeCardStyle.GhostBorderless, LoadBarStyle: ThemeLoadBarStyle.Hairline,
            ValueFontFamily: "Segoe UI", LabelFontFamily: "Microsoft YaHei UI", UseMonospace: false, FpsItalic: false,
            BgTop: Color.FromArgb(118, 10, 13, 18), BgMid: Color.FromArgb(128, 7, 9, 13), BgBottom: Color.FromArgb(138, 5, 7, 10),
            RimTop: Color.FromArgb(46, 255, 255, 255), RimBottom: Color.FromArgb(22, 255, 255, 255),
            CardFillTop: Color.FromArgb(0, 0, 0, 0), CardFillBottom: Color.FromArgb(0, 0, 0, 0),
            CardBorder: Color.FromArgb(0, 0, 0, 0),
            WellFill: Color.FromArgb(72, 0, 0, 0), WellBorder: Color.FromArgb(36, 255, 255, 255),
            GridLine: Color.FromArgb(28, 255, 255, 255),
            ValueInk: Color.FromArgb(255, 255, 255, 255), LabelInk: Color.FromArgb(214, 214, 224, 236),
            UnitInk: Color.FromArgb(204, 210, 220, 232), MutedInk: Color.FromArgb(165, 190, 200, 214),
            SubInk: Color.FromArgb(224, 224, 232, 242), DividerInk: Color.FromArgb(48, 255, 255, 255),
            TextShadow: Color.FromArgb(205, 0, 0, 0),
            PositiveInk: Color.FromArgb(255, 255, 255, 255), WarnInk: Color.FromArgb(255, 255, 214, 128), DangerInk: Color.FromArgb(255, 255, 134, 134),
            DrawTopSheen: false, DrawScanlines: false, DrawCarbonPattern: false, DrawRacingStripe: false, DrawCyberReticles: false, DrawFpsAmbientGlow: false),

        // 1. 暗玻旗舰（默认）：深色磨砂玻璃胶囊 + 独立内嵌微玻卡片 + 多彩高亮指标
        _ => new(
            Palette: new(
                Color.FromArgb(0xFF, 0x68, 0xE6, 0x9E), Color.FromArgb(0xFF, 0x4C, 0xC9, 0xF0), Color.FromArgb(0xFF, 0x6B, 0xB8, 0xFF),
                Color.FromArgb(0xFF, 0xB0, 0x99, 0xFF), Color.FromArgb(0xFF, 0xFF, 0xC0, 0x62), Color.FromArgb(0xFF, 0xFF, 0xD8, 0x73),
                Color.FromArgb(0xFF, 0x62, 0xE2, 0xD6), Color.FromArgb(0xFF, 0xB8, 0xD8, 0xFF)),
            IsLight: false, IsMinimal: false,
            ShellShape: ThemeShellShape.Rounded, OuterRadius: 14f, InnerRadius: 9.5f,
            CardStyle: ThemeCardStyle.GlassCard, LoadBarStyle: ThemeLoadBarStyle.SmoothGradient,
            ValueFontFamily: "Segoe UI", LabelFontFamily: "Microsoft YaHei UI", UseMonospace: false, FpsItalic: false,
            BgTop: Color.FromArgb(232, 28, 35, 49), BgMid: Color.FromArgb(238, 17, 22, 31), BgBottom: Color.FromArgb(245, 11, 14, 21),
            RimTop: Color.FromArgb(88, 255, 255, 255), RimBottom: Color.FromArgb(30, 175, 198, 224),
            CardFillTop: Color.FromArgb(118, 8, 12, 20), CardFillBottom: Color.FromArgb(148, 5, 8, 14),
            CardBorder: Color.FromArgb(32, 210, 224, 245),
            WellFill: Color.FromArgb(115, 4, 7, 12), WellBorder: Color.FromArgb(28, 255, 255, 255),
            GridLine: Color.FromArgb(28, 255, 255, 255),
            ValueInk: Color.FromArgb(250, 245, 249, 254), LabelInk: Color.FromArgb(196, 188, 204, 224),
            UnitInk: Color.FromArgb(178, 198, 214, 232), MutedInk: Color.FromArgb(135, 184, 198, 214),
            SubInk: Color.FromArgb(222, 206, 220, 236), DividerInk: Color.FromArgb(26, 210, 224, 245),
            TextShadow: Color.FromArgb(115, 0, 0, 0),
            PositiveInk: Color.FromArgb(255, 104, 232, 156), WarnInk: Color.FromArgb(255, 255, 198, 98), DangerInk: Color.FromArgb(255, 255, 114, 120),
            DrawTopSheen: true, DrawScanlines: false, DrawCarbonPattern: false, DrawRacingStripe: false, DrawCyberReticles: false, DrawFpsAmbientGlow: true)
    };

    private MonitorPalette Palette => Theme.Palette;

    private static GraphicsPath CreateShapePath(RectangleF rect, ThemeShellShape shape, float radius)
    {
        if (shape == ThemeShellShape.Chamfered)
            return ChamferedRect(rect, radius);
        if (shape == ThemeShellShape.SquareDouble)
            return RoundedRect(rect, Math.Min(radius, 2f));
        return RoundedRect(rect, radius);
    }

    private static GraphicsPath ChamferedRect(RectangleF r, float cut)
    {
        var path = new GraphicsPath();
        var c = Math.Max(1.5f, Math.Min(cut, Math.Min(r.Width, r.Height) * 0.34f));
        PointF[] pts =
        [
            new(r.Left + c, r.Top),
            new(r.Right - c, r.Top),
            new(r.Right, r.Top + c),
            new(r.Right, r.Bottom - c),
            new(r.Right - c, r.Bottom),
            new(r.Left + c, r.Bottom),
            new(r.Left, r.Bottom - c),
            new(r.Left, r.Top + c)
        ];
        path.AddPolygon(pts);
        return path;
    }

    private void DrawThemedShellBackground(Graphics g, RectangleF body, float radius, MonitorThemeSpec t, bool vertical, out GraphicsPath bodyPath)
    {
        if (body.Width < 2f || body.Height < 2f)
        {
            bodyPath = new GraphicsPath();
            return;
        }
        // 1. 外投影（极简透明态轻柔投影，亮色白瓷柔和环境阴影，深色主题双层立体阴影）
        if (!t.IsMinimal)
        {
            var outerAlpha = t.IsLight ? 24 : 38;
            var innerAlpha = t.IsLight ? 42 : 70;
            var outerShadow = new RectangleF(body.X - ScaledF(1.6f), body.Y + ScaledF(1.4f), body.Width + ScaledF(3.2f), body.Height + ScaledF(2.5f));
            using (var sp1 = CreateShapePath(outerShadow, t.ShellShape, radius + ScaledF(1.8f)))
            using (var sb1 = new SolidBrush(Color.FromArgb(outerAlpha, 0, 0, 0)))
                g.FillPath(sb1, sp1);

            var innerShadow = new RectangleF(body.X - ScaledF(0.6f), body.Y + ScaledF(0.8f), body.Width + ScaledF(1.2f), body.Height + ScaledF(1.4f));
            using (var sp2 = CreateShapePath(innerShadow, t.ShellShape, radius + ScaledF(0.8f)))
            using (var sb2 = new SolidBrush(Color.FromArgb(innerAlpha, 0, 0, 0)))
                g.FillPath(sb2, sp2);
        }

        // 2. 主题外壳底板
        bodyPath = CreateShapePath(body, t.ShellShape, radius);
        using (var bgBrush = new LinearGradientBrush(
                   new PointF(0, body.Top), new PointF(0, body.Bottom), t.BgTop, t.BgBottom))
        {
            bgBrush.InterpolationColors = new ColorBlend
            {
                Colors = [t.BgTop, t.BgMid, t.BgBottom],
                Positions = [0f, vertical ? 0.36f : 0.46f, 1f]
            };
            g.FillPath(bgBrush, bodyPath);
        }
    }

    private void DrawThemedShellDecorations(Graphics g, RectangleF body, float radius, MonitorThemeSpec t, bool vertical)
    {
        var p = t.Palette;

        // FPS 主题氛围微光
        if (t.DrawFpsAmbientGlow && ShowFpsBlock())
        {
            if (vertical)
            {
                var glowH = Math.Min(body.Height, ScaledF(82f));
                var glowRect = new RectangleF(body.Left, body.Top, body.Width, glowH);
                using var glowBrush = new LinearGradientBrush(
                    new PointF(glowRect.Left, glowRect.Top), new PointF(glowRect.Left, glowRect.Bottom),
                    Color.FromArgb(t.IsLight ? 24 : 34, p.Fps), Color.FromArgb(0, p.Fps));
                g.FillRectangle(glowBrush, glowRect);
            }
            else if (_fpsWidth > 0)
            {
                var glowW = Math.Min(body.Width, _fpsWidth + ScaledF(44f));
                var glowRect = new RectangleF(body.Left, body.Top, glowW, body.Height);
                using var glowBrush = new LinearGradientBrush(
                    new PointF(glowRect.Left, glowRect.Top), new PointF(glowRect.Right, glowRect.Top),
                    Color.FromArgb(t.IsLight ? 24 : 34, p.Fps), Color.FromArgb(0, p.Fps));
                g.FillRectangle(glowBrush, glowRect);
            }
        }

        // 极速仪表：碳纤维 45° 斜纹纹理 + 顶部赛道红金冲刺条
        if (t.DrawCarbonPattern)
        {
            var step = Math.Max(4f, ScaledF(6.5f));
            using var carbonPen = new Pen(Color.FromArgb(14, 255, 255, 255), 1f);
            for (var sx = body.Left - body.Height; sx < body.Right + body.Height; sx += step)
                g.DrawLine(carbonPen, sx, body.Bottom, sx + body.Height, body.Top);
        }
        if (t.DrawRacingStripe)
        {
            var stripeH = Math.Max(2f, ScaledF(2.4f));
            var stripeRect = new RectangleF(body.Left, body.Top, body.Width, stripeH);
            using var stripeBrush = new LinearGradientBrush(
                new PointF(stripeRect.Left, stripeRect.Top), new PointF(stripeRect.Right, stripeRect.Top),
                Color.FromArgb(245, 255, 59, 48), Color.FromArgb(245, 255, 214, 10));
            stripeBrush.InterpolationColors = new ColorBlend
            {
                Colors = [Color.FromArgb(245, 255, 59, 48), Color.FromArgb(245, 255, 149, 0), Color.FromArgb(245, 255, 214, 10)],
                Positions = [0f, 0.55f, 1f]
            };
            g.FillRectangle(stripeBrush, stripeRect);
        }

        // 复古终端 / 赛博机甲：CRT 水平扫描线
        if (t.DrawScanlines)
        {
            var step = Math.Max(2.2f, ScaledF(2.8f));
            var scanColor = t.UseMonospace
                ? Color.FromArgb(30, 60, 255, 120)
                : Color.FromArgb(14, 0, 245, 212);
            using var scanPen = new Pen(scanColor, 1f);
            for (var sy = body.Top + 1f; sy < body.Bottom; sy += step)
                g.DrawLine(scanPen, body.Left, sy, body.Right, sy);
        }

        // 顶部细腻高光反射线（暗玻旗舰 / 白瓷浅雾）
        if (t.DrawTopSheen)
        {
            var sheenRect = new RectangleF(body.Left + radius * 0.55f, body.Top + 0.6f, Math.Max(4f, body.Width - radius * 1.1f), Math.Max(1f, ScaledF(1.1f)));
            var peak = t.IsLight ? 210 : 66;
            using var sheenBrush = new LinearGradientBrush(
                new PointF(sheenRect.Left, sheenRect.Top), new PointF(sheenRect.Right, sheenRect.Top),
                Color.FromArgb(0, 255, 255, 255), Color.FromArgb(0, 255, 255, 255));
            sheenBrush.InterpolationColors = new ColorBlend
            {
                Colors = [Color.FromArgb(0, 255, 255, 255), Color.FromArgb(peak, 255, 255, 255), Color.FromArgb(peak, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)],
                Positions = [0f, 0.14f, 0.86f, 1f]
            };
            g.FillRectangle(sheenBrush, sheenRect);
        }

        // 赛博机甲：外壳四角战术准星折角
        if (t.DrawCyberReticles)
        {
            var c = Math.Min(radius, Math.Min(body.Width, body.Height) * 0.34f);
            var len = Math.Max(4f, ScaledF(6.5f));
            using var cyanPen = new Pen(Color.FromArgb(220, 0, 245, 212), Math.Max(1.2f, ScaledF(1.4f)));
            using var pinkPen = new Pen(Color.FromArgb(220, 255, 46, 136), Math.Max(1.2f, ScaledF(1.4f)));
            g.DrawLine(cyanPen, body.Left + c, body.Top + 1f, body.Left + c + len, body.Top + 1f);
            g.DrawLine(cyanPen, body.Left + 1f, body.Top + c, body.Left + 1f, body.Top + c + len * 0.7f);
            g.DrawLine(pinkPen, body.Right - c - len, body.Bottom - 1f, body.Right - c, body.Bottom - 1f);
            g.DrawLine(pinkPen, body.Right - 1f, body.Bottom - c - len * 0.7f, body.Right - 1f, body.Bottom - c);
        }
    }

    private void DrawThemedLoadBar(Graphics g, RectangleF barRect, double percent, Color accent, MonitorThemeSpec t, bool pillShape)
    {
        var pct = double.IsFinite(percent) ? Math.Clamp(percent, 0, 100) : 0;
        var trackColor = t.IsLight
            ? Color.FromArgb(30, 15, 23, 42)
            : t.UseMonospace
                ? Color.FromArgb(38, 60, 255, 120)
                : Color.FromArgb(32, 255, 255, 255);

        switch (t.LoadBarStyle)
        {
            case ThemeLoadBarStyle.SegmentedLed:
            case ThemeLoadBarStyle.RetroBlock:
            {
                var segGap = Math.Max(1.2f, ScaledF(1.6f));
                var segW = Math.Max(3.2f, ScaledF(t.LoadBarStyle == ThemeLoadBarStyle.RetroBlock ? 4.8f : 5.4f));
                var count = Math.Clamp((int)Math.Floor((barRect.Width + segGap) / (segW + segGap)), 4, 24);
                var actualSegW = Math.Max(1.5f, (barRect.Width - segGap * (count - 1)) / count);
                var lit = (int)Math.Round(count * pct / 100.0);
                using var offBrush = new SolidBrush(trackColor);
                using var onBrush = new SolidBrush(accent);
                using var hiBrush = new SolidBrush(MixColor(Color.FromArgb(255, 255, 255, 255), accent, 0.45));
                for (var i = 0; i < count; i++)
                {
                    var sx = barRect.Left + i * (actualSegW + segGap);
                    var brush = i < lit ? (i == lit - 1 ? hiBrush : onBrush) : offBrush;
                    g.FillRectangle(brush, sx, barRect.Top, actualSegW, barRect.Height);
                }
                return;
            }

            case ThemeLoadBarStyle.Tachometer:
            {
                var segGap = Math.Max(1f, ScaledF(1.2f));
                var segW = Math.Max(3f, ScaledF(4.6f));
                var count = Math.Clamp((int)Math.Floor((barRect.Width + segGap) / (segW + segGap)), 5, 26);
                var actualSegW = Math.Max(1.5f, (barRect.Width - segGap * (count - 1)) / count);
                var lit = (int)Math.Round(count * pct / 100.0);
                using var offBrush = new SolidBrush(Color.FromArgb(34, 255, 220, 180));
                using var greenBrush = new SolidBrush(Color.FromArgb(255, 52, 211, 102));
                using var amberBrush = new SolidBrush(Color.FromArgb(255, 255, 204, 18));
                using var redBrush = new SolidBrush(Color.FromArgb(255, 255, 59, 48));
                for (var i = 0; i < count; i++)
                {
                    var sx = barRect.Left + i * (actualSegW + segGap);
                    if (i >= lit)
                    {
                        g.FillRectangle(offBrush, sx, barRect.Top, actualSegW, barRect.Height);
                        continue;
                    }
                    var zone = (float)(i + 1) / count;
                    var zoneBrush = zone > 0.80f ? redBrush : zone > 0.55f ? amberBrush : greenBrush;
                    g.FillRectangle(zoneBrush, sx, barRect.Top, actualSegW, barRect.Height);
                }
                return;
            }

            case ThemeLoadBarStyle.Hairline:
            {
                var lineH = Math.Max(1.2f, Math.Min(barRect.Height, ScaledF(1.5f)));
                var ly = barRect.Top + (barRect.Height - lineH) / 2f;
                using (var tb = new SolidBrush(Color.FromArgb(34, 255, 255, 255)))
                    g.FillRectangle(tb, barRect.Left, ly, barRect.Width, lineH);
                if (pct > 0.5)
                {
                    var fw = Math.Max(lineH, (float)(barRect.Width * pct / 100.0));
                    using var fb = new SolidBrush(Color.FromArgb(215, 255, 255, 255));
                    g.FillRectangle(fb, barRect.Left, ly, Math.Min(barRect.Width, fw), lineH);
                }
                return;
            }

            default:
            {
                if (pillShape)
                {
                    var r = barRect.Height / 2f;
                    using (var trackPath = RoundedRect(barRect, r))
                    using (var trackBrush = new SolidBrush(trackColor))
                        g.FillPath(trackBrush, trackPath);
                    if (pct <= 0.5) return;
                    var fillW = Math.Max(barRect.Height, (float)(barRect.Width * pct / 100.0));
                    var fillRect = new RectangleF(barRect.Left, barRect.Top, Math.Min(barRect.Width, fillW), barRect.Height);
                    var endColor = t.IsLight
                        ? MixColor(Color.FromArgb(255, 255, 255, 255), accent, 0.72)
                        : MixColor(Color.FromArgb(255, 255, 255, 255), accent, 0.55);
                    using var fillPath = RoundedRect(fillRect, r);
                    using var fillBrush = new LinearGradientBrush(
                        new PointF(fillRect.Left, fillRect.Top), new PointF(fillRect.Right, fillRect.Top), accent, endColor);
                    g.FillPath(fillBrush, fillPath);
                }
                else
                {
                    using (var trackBrush = new SolidBrush(trackColor))
                        g.FillRectangle(trackBrush, barRect);
                    if (pct <= 0.5) return;
                    var fillW = Math.Max(barRect.Height, (float)(barRect.Width * pct / 100.0));
                    var endColor = t.IsLight
                        ? MixColor(Color.FromArgb(255, 255, 255, 255), accent, 0.72)
                        : MixColor(Color.FromArgb(255, 255, 255, 255), accent, 0.5);
                    using var fillBrush = new LinearGradientBrush(
                        new PointF(barRect.Left, barRect.Top), new PointF(barRect.Left + fillW, barRect.Top), accent, endColor);
                    g.FillRectangle(fillBrush, barRect.Left, barRect.Top, Math.Min(barRect.Width, fillW), barRect.Height);
                }
                return;
            }
        }
    }

    private Color ThemeLabelTint(Color accent, MonitorThemeSpec t)
    {
        if (t.IsMinimal) return t.LabelInk;
        if (t.IsLight) return MixColor(t.LabelInk, accent, 0.38);
        return MixColor(t.LabelInk, accent, 0.48);
    }

    private Color ThemeTagInk(Color accent, MonitorThemeSpec t)
    {
        if (t.IsMinimal) return t.ValueInk;
        if (t.IsLight) return accent;
        return MixColor(Color.FromArgb(245, 248, 255), accent, 0.62);
    }

    private void DrawOverlay(Graphics g, int w, int h)
    {
        var snap = _snapshot ?? new MonitorSnapshot();
        var t = Theme;
        var p = t.Palette;
        var pad = ScaledF(FramePad);
        var radius = ScaledF(t.OuterRadius);
        var body = new RectangleF(pad, pad, w - pad * 2f, h - pad * 2f);

        DrawThemedShellBackground(g, body, radius, t, vertical: false, out var bodyPath);
        using var ownedBodyPath = bodyPath;

        var state = g.Save();
        g.SetClip(bodyPath);

        DrawThemedShellDecorations(g, body, radius, t, vertical: false);

        // 3. 模块化内容区
        EnsureMeasureResourcesLocked();
        var fmt = _measureFormat!;
        var cardTop = body.Top + ScaledF(t.DrawRacingStripe ? 5.5f : 4.5f);
        var cardH = Math.Max(16f, body.Height - ScaledF(t.DrawRacingStripe ? 9.5f : 9f));
        var gap = Scaled(ModuleGap);
        var x = (int)Math.Round(body.Left) + Scaled(PadH);
        var hasDrawn = false;

        void Advance(int mw)
        {
            if (mw <= 0) return;
            x += mw;
            hasDrawn = true;
        }

        int ModuleX()
        {
            if (!hasDrawn) return x;
            if (t.CardStyle == ThemeCardStyle.GhostBorderless)
            {
                var divX = x + gap * 0.5f;
                using var divPen = new Pen(t.DividerInk, 1f);
                g.DrawLine(divPen, divX, cardTop + ScaledF(6f), divX, cardTop + cardH - ScaledF(6f));
            }
            return x + gap;
        }

        if (ShowFpsBlock() && _fpsWidth > 0)
        {
            var mx = ModuleX();
            DrawHorizontalFpsCard(g, fmt, new RectangleF(mx, cardTop, _fpsWidth, cardH), snap, p.Fps);
            x = mx;
            Advance(_fpsWidth);
        }
        var graphW = HorizontalGraphWidth();
        if (graphW > 0)
        {
            var mx = ModuleX();
            DrawHorizontalGraphCard(g, fmt, new RectangleF(mx, cardTop, graphW, cardH), snap, p.Graph);
            x = mx;
            Advance(graphW);
        }
        if (HasVerticalCpuSection() && _cpuWidth > 0)
        {
            var mx = ModuleX();
            double? cpuLoad = Has(MonitorMetric.CpuUsage) && !double.IsNaN(snap.CpuUsage) ? snap.CpuUsage : null;
            DrawHorizontalWingCard(g, fmt, new RectangleF(mx, cardTop, _cpuWidth, cardH),
                "CPU", MetricIcon.Cpu, BuildHorizontalCpuFields(snap), p.Cpu, cpuLoad);
            x = mx;
            Advance(_cpuWidth);
        }
        if (Has(MonitorMetric.GpuAny) && _gpuWidth > 0)
        {
            var mx = ModuleX();
            double? gpuLoad = Has(MonitorMetric.GpuUsage) && !double.IsNaN(snap.GpuUsage) ? snap.GpuUsage : null;
            DrawHorizontalWingCard(g, fmt, new RectangleF(mx, cardTop, _gpuWidth, cardH),
                "GPU", MetricIcon.Gpu, BuildGpuFields(snap), p.Gpu, gpuLoad);
            x = mx;
            Advance(_gpuWidth);
        }
        if (HasMemoryBlock() && _memoryWidth > 0)
        {
            var mx = ModuleX();
            double? ramLoad = Has(MonitorMetric.Memory) && !double.IsNaN(snap.MemPercent) ? snap.MemPercent : null;
            DrawHorizontalFieldsCard(g, fmt, new RectangleF(mx, cardTop, _memoryWidth, cardH),
                BuildMemoryFields(snap), p.Memory, ramLoad);
            x = mx;
            Advance(_memoryWidth);
        }
        if ((Has(MonitorMetric.Battery) || Has(MonitorMetric.BatteryPercent)) && _batteryWidth > 0)
        {
            var mx = ModuleX();
            DrawHorizontalBatteryCard(g, fmt, new RectangleF(mx, cardTop, _batteryWidth, cardH), snap, p);
            x = mx;
            Advance(_batteryWidth);
        }
        if (Has(MonitorMetric.Clock) && _clockWidth > 0)
        {
            var mx = ModuleX();
            DrawHorizontalFieldsCard(g, fmt, new RectangleF(mx, cardTop, _clockWidth, cardH),
                [new MetricField("时间", ClockText(), Icon: MetricIcon.Clock)], p.Clock, null);
        }

        g.Restore(state);

        // 5. 外框与拖动状态高亮/倒计时指示
        DrawDragModeFrame(g, body, bodyPath, radius, p.Fps);
    }

    private void DrawDragModeFrame(Graphics g, RectangleF body, GraphicsPath bodyPath, float radius, Color accent)
    {
        var t = Theme;
        if (_dragMode)
        {
            var dragAccent = t.IsMinimal ? Color.FromArgb(255, 110, 212, 255) : accent;

            var clipState = g.Save();
            g.SetClip(bodyPath);

            // 轻微强调色内罩，清晰提示当前已解锁可自由拖动
            using (var wash = new SolidBrush(Color.FromArgb(_isDragging ? 24 : 15, dragAccent)))
                g.FillRectangle(wash, body);

            // 顶部 2.2px 自动保存倒计时细条（拖动中满条，松手后 5 秒平滑收短）
            var ratio = _isDragging
                ? 1f
                : Math.Clamp(1f - (float)(Environment.TickCount64 - _lastDragActivityTick) / DragIdleSaveMs, 0f, 1f);
            var trackInset = Math.Min(radius * 0.55f, body.Width * 0.12f);
            var trackW = Math.Max(4f, body.Width - trackInset * 2f);
            var barH = Math.Max(2f, ScaledF(2.2f));
            var fillW = trackW * ratio;
            if (fillW >= 1.5f)
            {
                var fillX = body.Left + trackInset + (trackW - fillW) / 2f;
                using var progBrush = new SolidBrush(Color.FromArgb(235, dragAccent));
                g.FillRectangle(progBrush, fillX, body.Top + 0.5f, fillW, barH);
            }

            g.Restore(clipState);

            // 柔和外光晕 + 清晰高亮描边
            using (var haloPen = new Pen(Color.FromArgb(_isDragging ? 92 : 64, dragAccent), Math.Max(2.5f, ScaledF(3.0f))))
                g.DrawPath(haloPen, bodyPath);
            using (var borderPen = new Pen(Color.FromArgb(242, dragAccent), Math.Max(1.5f, ScaledF(1.6f))))
                g.DrawPath(borderPen, bodyPath);

            // 四角小抓手，浅色主题使用强调色保证对比度
            var tick = Math.Max(4f, ScaledF(5.5f));
            var ins = Math.Max(3f, ScaledF(4.2f));
            var gripColor = t.IsLight ? Color.FromArgb(235, dragAccent) : Color.FromArgb(225, 255, 255, 255);
            using var gripPen = new Pen(gripColor, Math.Max(1.2f, ScaledF(1.3f)))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            g.DrawLine(gripPen, body.Left + ins, body.Top + ins + tick, body.Left + ins, body.Top + ins);
            g.DrawLine(gripPen, body.Left + ins, body.Top + ins, body.Left + ins + tick, body.Top + ins);
            g.DrawLine(gripPen, body.Right - ins - tick, body.Top + ins, body.Right - ins, body.Top + ins);
            g.DrawLine(gripPen, body.Right - ins, body.Top + ins, body.Right - ins, body.Top + ins + tick);
            g.DrawLine(gripPen, body.Left + ins, body.Bottom - ins - tick, body.Left + ins, body.Bottom - ins);
            g.DrawLine(gripPen, body.Left + ins, body.Bottom - ins, body.Left + ins + tick, body.Bottom - ins);
            g.DrawLine(gripPen, body.Right - ins - tick, body.Bottom - ins, body.Right - ins, body.Bottom - ins);
            g.DrawLine(gripPen, body.Right - ins, body.Bottom - ins, body.Right - ins, body.Bottom - ins - tick);
            return;
        }

        // 普通锁定态：长按蓄力 > 120ms 时顶部渐显蓄力条
        if (_holdProgress > 0.01f)
        {
            var holdAccent = t.IsMinimal ? Color.FromArgb(255, 110, 212, 255) : accent;
            var clipState = g.Save();
            g.SetClip(bodyPath);
            var trackInset = Math.Min(radius * 0.55f, body.Width * 0.12f);
            var trackW = Math.Max(4f, body.Width - trackInset * 2f);
            var fillW = trackW * Math.Clamp(_holdProgress, 0f, 1f);
            var fillX = body.Left + trackInset + (trackW - fillW) / 2f;
            var barH = Math.Max(2f, ScaledF(2.2f));
            using var holdBrush = new SolidBrush(Color.FromArgb(225, holdAccent));
            g.FillRectangle(holdBrush, fillX, body.Top + 0.5f, fillW, barH);
            g.Restore(clipState);
        }

        var rimW = t.ShellShape is ThemeShellShape.Chamfered or ThemeShellShape.SquareDouble
            ? Math.Max(1.2f, ScaledF(1.35f))
            : Math.Max(1f, ScaledF(1f));
        using (var rimBrush = new LinearGradientBrush(new PointF(0, body.Top), new PointF(0, body.Bottom), t.RimTop, t.RimBottom))
        using (var rimPen = new Pen(rimBrush, rimW))
            g.DrawPath(rimPen, bodyPath);

        // 复古终端：经典 CRT 双线内框
        if (t.ShellShape == ThemeShellShape.SquareDouble)
        {
            var inset = Math.Max(2.2f, ScaledF(2.6f));
            var innerRect = new RectangleF(body.X + inset, body.Y + inset, Math.Max(4f, body.Width - inset * 2f), Math.Max(4f, body.Height - inset * 2f));
            using var innerPath = RoundedRect(innerRect, 1f);
            using var innerPen = new Pen(Color.FromArgb(74, t.RimTop), Math.Max(0.8f, ScaledF(0.85f)));
            g.DrawPath(innerPen, innerPath);
        }
    }

    // ---- 竖向栏绘制（支持全部 6 套差异化视觉主题） ----

    private void DrawVerticalOverlay(Graphics g, int w, int h)
    {
        var snap = _snapshot ?? new MonitorSnapshot();
        var t = Theme;
        var p = t.Palette;
        var pad = ScaledF(FramePad);
        var radius = ScaledF(t.OuterRadius);
        var body = new RectangleF(pad, pad, w - pad * 2f, h - pad * 2f);

        DrawThemedShellBackground(g, body, radius, t, vertical: true, out var bodyPath);
        using var ownedBodyPath = bodyPath;

        var state = g.Save();
        g.SetClip(bodyPath);

        DrawThemedShellDecorations(g, body, radius, t, vertical: true);

        EnsureMeasureResourcesLocked();
        var fmt = _measureFormat!;
        var innerX = body.Left + ScaledF(VerticalPadX);
        var innerW = Math.Max(20f, body.Width - ScaledF(VerticalPadX) * 2f);
        var curY = body.Top + ScaledF(VerticalPadY);
        var drawnSections = 0;

        void BeginSection()
        {
            if (drawnSections > 0)
            {
                var divY = curY + ScaledF(VerticalSectionGap) * 0.5f;
                DrawVerticalDivider(g, innerX, innerX + innerW, divY);
                curY += ScaledF(VerticalSectionGap);
            }
            drawnSections++;
        }

        if (ShowFpsBlock())
        {
            BeginSection();
            curY += DrawVerticalFpsSection(g, fmt, innerX, curY, innerW, snap, p.Fps);
        }
        if (Has(MonitorMetric.FrameGraph))
        {
            BeginSection();
            curY += DrawVerticalGraphSection(g, fmt, innerX, curY, innerW, snap, p.Graph);
        }
        if (HasVerticalCpuSection())
        {
            BeginSection();
            var (usage, subFields) = BuildVerticalCpuLayout(snap);
            curY += DrawVerticalHardwareSection(g, fmt, innerX, curY, innerW, "CPU", p.Cpu, usage, subFields);
        }
        if (Has(MonitorMetric.GpuAny))
        {
            BeginSection();
            var (usage, subFields) = BuildVerticalGpuLayout(snap);
            curY += DrawVerticalHardwareSection(g, fmt, innerX, curY, innerW, "GPU", p.Gpu, usage, subFields);
        }
        if (HasMemoryBlock())
        {
            BeginSection();
            curY += DrawVerticalMemorySection(g, fmt, innerX, curY, innerW, snap, p.Memory);
        }
        if (HasVerticalPowerFooter())
        {
            BeginSection();
            curY += DrawVerticalPowerFooter(g, fmt, innerX, curY, innerW, snap, p);
        }

        g.Restore(state);

        // 5. 外框与拖动状态高亮/倒计时指示
        DrawDragModeFrame(g, body, bodyPath, radius, p.Fps);
    }

    private void DrawVerticalDivider(Graphics g, float left, float right, float y)
    {
        if (right <= left + 4f) return;
        var t = Theme;
        var mid = t.DividerInk;
        var edge = Color.FromArgb(0, mid.R, mid.G, mid.B);
        using var divBrush = new LinearGradientBrush(new PointF(left, y), new PointF(right, y), edge, edge);
        divBrush.InterpolationColors = new ColorBlend
        {
            Colors = [edge, mid, mid, edge],
            Positions = [0f, 0.18f, 0.82f, 1f]
        };
        using var pen = new Pen(divBrush, Math.Max(1f, ScaledF(0.9f)));
        if (t.UseMonospace) pen.DashStyle = DashStyle.Dash;
        g.DrawLine(pen, left, y, right, y);
    }

    private float DrawVerticalFpsSection(Graphics g, StringFormat fmt, float x, float y, float width, MonitorSnapshot snap, Color accent)
    {
        if (!Has(MonitorMetric.Fps))
        {
            var h = ScaledF(22f);
            DrawVerticalAccentSingleRow(g, fmt, x, y, width, h, BuildFrameDelayField(snap), accent);
            return h;
        }

        var t = Theme;
        var pillH = ScaledF(40f);
        var pillRect = new RectangleF(x, y, width, pillH);

        if (t.CardStyle != ThemeCardStyle.GhostBorderless)
        {
            using var pillPath = CreateShapePath(pillRect, t.ShellShape, ScaledF(Math.Min(t.InnerRadius, 8.5f)));
            if (t.IsLight)
            {
                using var pillFill = new LinearGradientBrush(
                    new PointF(pillRect.Left, pillRect.Top), new PointF(pillRect.Right, pillRect.Bottom),
                    t.CardFillTop, MixColor(t.CardFillBottom, accent, 0.08));
                using var pillBorder = new Pen(Color.FromArgb(62, accent), Math.Max(1f, ScaledF(0.95f)));
                g.FillPath(pillFill, pillPath);
                g.DrawPath(pillBorder, pillPath);
            }
            else
            {
                var pillAlpha = t.CardStyle is ThemeCardStyle.CyberFrame or ThemeCardStyle.TerminalBox ? 34 : 26;
                using var pillFill = new LinearGradientBrush(
                    new PointF(pillRect.Left, pillRect.Top), new PointF(pillRect.Right, pillRect.Bottom),
                    Color.FromArgb(pillAlpha + 12, accent), Color.FromArgb(Math.Max(10, pillAlpha - 8), accent));
                using var pillBorder = new Pen(Color.FromArgb(t.CardStyle is ThemeCardStyle.CyberFrame or ThemeCardStyle.TerminalBox ? 115 : 64, accent), Math.Max(1f, ScaledF(0.95f)));
                g.FillPath(pillFill, pillPath);
                g.DrawPath(pillBorder, pillPath);
            }
        }

        // 左侧垂直强调色条（极速仪表为倾斜冲刺条，其余为圆润或方正竖条）
        var barW = Math.Max(2.2f, ScaledF(2.8f));
        var barRect = new RectangleF(pillRect.Left + ScaledF(6f), pillRect.Top + ScaledF(6f), barW, Math.Max(6f, pillH - ScaledF(12f)));
        using (var barPath = RoundedRect(barRect, t.ShellShape is ThemeShellShape.SquareDouble or ThemeShellShape.Sharp ? 0.8f : barW / 2f))
        using (var barBrush = new SolidBrush(accent))
            g.FillPath(barBrush, barPath);

        var left = barRect.Right + ScaledF(7.5f);
        var fps = FormatFps(snap);
        var fpsTop = pillRect.Top + (pillH - ScaledF(24f)) / 2f;
        DrawShadowedText(g, fps, _fontFps!, accent, left, fpsTop, fmt);
        var fpsW = MeasureTextWidth(g, _fontFps!, fps, fmt);

        DrawFpsUnitLine(g, fmt, snap, accent, left + fpsW + ScaledF(3.5f), fpsTop + ScaledF(10f));

        // 右侧帧时间小胶囊（图标 + ms 数值）
        if (Has(MonitorMetric.FrameTime))
        {
            var ftText = FormatFrameDelay(snap);
            var ftW = MeasureTextWidth(g, _fontSub!, ftText, fmt);
            var iconS = ScaledF(10f);
            var iconGap = ScaledF(3.5f);
            var chipPadX = ScaledF(6f);
            var chipW = iconS + iconGap + ftW + chipPadX * 2f;
            var chipH = ScaledF(18f);
            var chipX = pillRect.Right - ScaledF(7f) - chipW;
            var chipY = pillRect.Top + (pillH - chipH) / 2f;
            var chipRect = new RectangleF(chipX, chipY, chipW, chipH);
            using (var chipPath = CreateShapePath(chipRect, t.ShellShape, ScaledF(Math.Min(t.InnerRadius * 0.6f, 5.5f))))
            using (var chipFill = new SolidBrush(t.WellFill))
            using (var chipBorder = new Pen(t.WellBorder, 1f))
            {
                g.FillPath(chipFill, chipPath);
                g.DrawPath(chipBorder, chipPath);
            }
            var iconColor = ThemeLabelTint(accent, t);
            DrawMetricIcon(g, MetricIcon.FrameTime, chipX + chipPadX, chipY + (chipH - iconS) / 2f, iconS, iconColor);
            using var ftBrush = new SolidBrush(t.SubInk);
            g.DrawString(ftText, _fontSub!, ftBrush, chipX + chipPadX + iconS + iconGap, chipY + ScaledF(3.2f), fmt);
        }

        return pillH;
    }

    private float DrawVerticalGraphSection(Graphics g, StringFormat fmt, float x, float y, float width, MonitorSnapshot snap, Color accent)
    {
        var t = Theme;
        var totalH = ScaledF(54f);
        var history = snap.FrameHistory;

        var waveIconS = ScaledF(11.5f);
        DrawMetricIcon(g, MetricIcon.Wave, x, y + ScaledF(1.2f), waveIconS, accent);

        var labelColor = ThemeLabelTint(accent, t);
        using (var labelBrush = new SolidBrush(labelColor))
            g.DrawString("帧波动", _fontLabel!, labelBrush, x + waveIconS + ScaledF(5f), y + ScaledF(0.5f), fmt);

        var metaText = FormatGraphMeta(snap, history);
        if (metaText.Length > 0)
        {
            var metaW = MeasureTextWidth(g, _fontSub!, metaText, fmt);
            using var metaBrush = new SolidBrush(t.SubInk);
            g.DrawString(metaText, _fontSub!, metaBrush, x + width - metaW, y + ScaledF(1f), fmt);
        }

        var plotTop = y + ScaledF(17f);
        var plotH = Math.Max(14f, totalH - ScaledF(18f));
        var plotRect = new RectangleF(x, plotTop, width, plotH);
        using var plotPath = CreateShapePath(plotRect, t.ShellShape, ScaledF(Math.Min(t.InnerRadius * 0.65f, 6f)));
        using (var wellFill = new SolidBrush(t.WellFill))
            g.FillPath(wellFill, plotPath);

        var plotState = g.Save();
        g.SetClip(plotPath);

        using (var gridPen = new Pen(t.GridLine, 1f) { DashStyle = DashStyle.Dot })
        {
            var midY = plotRect.Top + plotRect.Height * 0.5f;
            g.DrawLine(gridPen, plotRect.Left + 2f, midY, plotRect.Right - 2f, midY);
        }

        if (history.Length >= 2)
        {
            var max = 0.0;
            foreach (var v in history) if (double.IsFinite(v) && v > max) max = v;
            var scaleMax = Math.Max(max * 1.15, 20.0);
            var count = Math.Min(history.Length, 90);
            var start = history.Length - count;

            var innerLeft = plotRect.Left + ScaledF(2.5f);
            var innerRight = plotRect.Right - ScaledF(4f);
            var innerW = Math.Max(2f, innerRight - innerLeft);
            var innerTop = plotRect.Top + ScaledF(3f);
            var innerBottom = plotRect.Bottom - ScaledF(2.5f);
            var innerH = Math.Max(2f, innerBottom - innerTop);

            var pts = new PointF[count];
            for (var i = 0; i < count; i++)
            {
                var raw = history[start + i];
                var v = double.IsFinite(raw) ? Math.Clamp(raw, 0, scaleMax) : 0;
                var px = innerLeft + innerW * i / Math.Max(1, count - 1);
                var py = innerBottom - (float)(innerH * v / scaleMax);
                pts[i] = new PointF(px, py);
            }

            var area = new PointF[count + 2];
            area[0] = new PointF(pts[0].X, plotRect.Bottom);
            Array.Copy(pts, 0, area, 1, count);
            area[count + 1] = new PointF(pts[^1].X, plotRect.Bottom);
            using (var areaBrush = new LinearGradientBrush(
                       new PointF(0, plotRect.Top), new PointF(0, plotRect.Bottom),
                       Color.FromArgb(124, accent), Color.FromArgb(10, accent)))
                g.FillPolygon(areaBrush, area);

            using (var glowPen = new Pen(Color.FromArgb(62, accent), Math.Max(2f, ScaledF(3.2f)))
                   {
                       LineJoin = LineJoin.Round,
                       StartCap = LineCap.Round,
                       EndCap = LineCap.Round
                   })
                g.DrawLines(glowPen, pts);

            using (var linePen = new Pen(accent, Math.Max(1.2f, ScaledF(1.6f)))
                   {
                       LineJoin = LineJoin.Round,
                       StartCap = LineCap.Round,
                       EndCap = LineCap.Round
                   })
                g.DrawLines(linePen, pts);

            var last = pts[^1];
            var haloR = ScaledF(3.4f);
            var dotR = ScaledF(1.8f);
            var coreR = ScaledF(0.9f);
            using (var haloBrush = new SolidBrush(Color.FromArgb(86, accent)))
                g.FillEllipse(haloBrush, last.X - haloR, last.Y - haloR, haloR * 2f, haloR * 2f);
            using (var dotBrush = new SolidBrush(accent))
                g.FillEllipse(dotBrush, last.X - dotR, last.Y - dotR, dotR * 2f, dotR * 2f);
            using (var coreBrush = new SolidBrush(Color.FromArgb(240, 255, 255, 255)))
                g.FillEllipse(coreBrush, last.X - coreR, last.Y - coreR, coreR * 2f, coreR * 2f);
        }
        else
        {
            using var idlePen = new Pen(Color.FromArgb(78, accent), Math.Max(1f, ScaledF(1.2f)));
            var idleY = plotRect.Top + plotRect.Height * 0.62f;
            g.DrawLine(idlePen, plotRect.Left + ScaledF(4f), idleY, plotRect.Right - ScaledF(4f), idleY);
        }

        g.Restore(plotState);
        using (var wellBorder = new Pen(t.WellBorder, 1f))
            g.DrawPath(wellBorder, plotPath);

        return totalH;
    }

    private (double? UsagePercent, List<MetricField> SubFields) BuildVerticalCpuLayout(MonitorSnapshot s)
    {
        double? usage = Has(MonitorMetric.CpuUsage) ? (double.IsNaN(s.CpuUsage) ? -1 : s.CpuUsage) : null;
        var list = new List<MetricField>(5);
        if (Has(MonitorMetric.CpuFreq))
            list.Add(s.CpuMhz > 0 ? new("频率", $"{s.CpuMhz / 1000.0:0.00}", "GHz", Icon: MetricIcon.Frequency) : new("频率", "—", Icon: MetricIcon.Frequency));
        if (Has(MonitorMetric.CpuTemp))
            list.Add(double.IsNaN(s.CpuTemp) ? new("温度", "—", Icon: MetricIcon.Temperature) : new("温度", $"{s.CpuTemp:0}", "°C", ThermalColor(s.CpuTemp), Icon: MetricIcon.Temperature));
        if (Has(MonitorMetric.CpuPower))
            AddCpuPowerFields(list, s);
        if (Has(MonitorMetric.TdpLimit))
        {
            var tdp = BuildTdpField();
            list.Add(tdp with { Label = "上限", Icon = MetricIcon.TdpLimit });
        }
        if (Has(MonitorMetric.CpuBoost))
        {
            var cpu = PerformanceService.CachedCpu;
            var t = Theme;
            var boostColor = !cpu.BoostSupported
                ? (Color?)null
                : cpu.BoostMode != 0
                    ? (t.IsMinimal ? (Color?)null : t.PositiveInk)
                    : t.MutedInk;
            list.Add(new("睿频", BoostText(), ValueColor: boostColor, UseChineseValueFont: true, Icon: MetricIcon.Boost));
        }
        return (usage, list);
    }

    private (double? UsagePercent, List<MetricField> SubFields) BuildVerticalGpuLayout(MonitorSnapshot s)
    {
        double? usage = Has(MonitorMetric.GpuUsage) ? (double.IsNaN(s.GpuUsage) ? -1 : s.GpuUsage) : null;
        var list = new List<MetricField>(3);
        if (Has(MonitorMetric.GpuFreq))
            list.Add(double.IsNaN(s.GpuMhz) ? new("频率", "—", Icon: MetricIcon.Frequency) : new("频率", $"{s.GpuMhz:0}", "MHz", Icon: MetricIcon.Frequency));
        if (Has(MonitorMetric.GpuTemp))
            list.Add(double.IsNaN(s.GpuTemp) ? new("温度", "—", Icon: MetricIcon.Temperature) : new("温度", $"{s.GpuTemp:0}", "°C", ThermalColor(s.GpuTemp), Icon: MetricIcon.Temperature));
        if (Has(MonitorMetric.GpuPower))
            list.Add(double.IsNaN(s.GpuPower) ? new("功耗", "—", Icon: MetricIcon.Power) : new("功耗", $"{s.GpuPower:0.0}", "W", Icon: MetricIcon.Power));
        return (usage, list);
    }

    private float DrawVerticalHardwareSection(Graphics g, StringFormat fmt, float x, float y, float width,
        string tag, Color accent, double? usagePercent, List<MetricField> subFields)
    {
        var t = Theme;
        var headerH = ScaledF(22f);
        var tagW = ScaledF(46f);
        var tagH = ScaledF(18f);
        var tagIcon = tag == "GPU" ? MetricIcon.Gpu : MetricIcon.Cpu;
        DrawVerticalTagPill(g, fmt, x, y + (headerH - tagH) / 2f, tagW, tagH, tag, accent, tagIcon);

        if (usagePercent.HasValue)
        {
            var valid = usagePercent.Value >= 0;
            var valText = valid ? $"{Math.Clamp(usagePercent.Value, 0, 100):0}" : "—";
            var valW = MeasureTextWidth(g, _fontValue!, valText, fmt);
            var unitW = valid ? ScaledF(1.2f) + MeasureTextWidth(g, _fontUnit!, "%", fmt) : 0f;
            var rightW = Math.Max(ScaledF(30f), valW + unitW);

            var barX = x + tagW + ScaledF(8f);
            var barRight = x + width - rightW - ScaledF(8f);
            var barW = barRight - barX;
            if (barW >= ScaledF(18f))
                DrawMiniProgressBar(g, barX, y + (headerH - ScaledF(4.8f)) / 2f, barW, ScaledF(4.8f), valid ? usagePercent.Value : 0, accent);

            var valX = x + width - (valW + unitW);
            var valY = y + ScaledF(2.5f);
            var ink = valid ? t.ValueInk : t.MutedInk;
            DrawShadowedText(g, valText, _fontValue!, ink, valX, valY, fmt);
            if (valid)
            {
                using var hdrUnitBrush = new SolidBrush(t.UnitInk);
                g.DrawString("%", _fontUnit!, hdrUnitBrush, valX + valW + ScaledF(1.2f), valY + ScaledF(3.2f), fmt);
            }
        }

        var totalH = headerH;
        if (subFields.Count == 0) return totalH;

        var rowY = y + headerH + ScaledF(5f);
        var rowH = ScaledF(20f);
        var colGap = ScaledF(12f);
        var halfW = (width - colGap) / 2f;
        var iconTint = ThemeLabelTint(accent, t);
        var defaultInk = t.ValueInk;

        using var labelBrush = new SolidBrush(t.LabelInk);
        using var unitBrush = new SolidBrush(t.UnitInk);
        using var midPen = new Pen(t.DividerInk, 1f);

        for (var i = 0; i < subFields.Count; i += 2)
        {
            var hasPair = i + 1 < subFields.Count;
            if (hasPair)
            {
                DrawVerticalMetricCell(g, fmt, x, rowY, halfW, subFields[i], labelBrush, unitBrush, defaultInk, iconTint);
                var midX = x + halfW + colGap * 0.5f;
                g.DrawLine(midPen, midX, rowY + ScaledF(4f), midX, rowY + rowH - ScaledF(4f));
                DrawVerticalMetricCell(g, fmt, x + halfW + colGap, rowY, halfW, subFields[i + 1], labelBrush, unitBrush, defaultInk, iconTint);
            }
            else
            {
                DrawVerticalMetricCell(g, fmt, x, rowY, width, subFields[i], labelBrush, unitBrush, defaultInk, iconTint);
            }
            rowY += rowH;
        }

        var rows = (subFields.Count + 1) / 2;
        return headerH + ScaledF(5f) + rows * rowH;
    }

    private void DrawVerticalMetricCell(Graphics g, StringFormat fmt, float x, float y, float width,
        MetricField field, SolidBrush labelBrush, SolidBrush unitBrush, Color defaultInk, Color iconTint)
    {
        var rowCenterY = y + ScaledF(10f);
        var labelX = x;
        if (field.Icon != MetricIcon.None)
        {
            var iconS = ScaledF(10f);
            var iconColor = field.ValueColor ?? iconTint;
            DrawMetricIcon(g, field.Icon, x, rowCenterY - iconS / 2f, iconS, iconColor);
            labelX = x + iconS + ScaledF(3.2f);
        }
        if (field.Label.Length > 0)
        {
            var labelSize = MeasureTextSize(g, _fontLabel!, field.Label, fmt);
            g.DrawString(field.Label, _fontLabel!, labelBrush, labelX, rowCenterY - labelSize.Height / 2f, fmt);
        }

        var valFont = field.UseChineseValueFont ? _fontValueZh! : _fontValue!;
        var valSize = MeasureTextSize(g, valFont, field.Value, fmt);
        var hasUnit = field.Unit.Length > 0 && field.Value != "—";
        var unitSize = hasUnit ? MeasureTextSize(g, _fontUnit!, field.Unit, fmt) : SizeF.Empty;
        var totalValW = valSize.Width + (hasUnit ? ScaledF(1.4f) + unitSize.Width : 0f);
        var valX = x + width - totalValW;
        var valTop = rowCenterY - valSize.Height / 2f;
        var ink = field.Value == "—" ? Theme.MutedInk : (field.ValueColor ?? defaultInk);
        DrawShadowedText(g, field.Value, valFont, ink, valX, valTop, fmt);
        if (hasUnit)
            g.DrawString(field.Unit, _fontUnit!, unitBrush, valX + valSize.Width + ScaledF(1.4f), valTop + valSize.Height - unitSize.Height - ScaledF(1.0f), fmt);
    }

    private float DrawVerticalMemorySection(Graphics g, StringFormat fmt, float x, float y, float width, MonitorSnapshot snap, Color accent)
    {
        var curY = y;
        if (Has(MonitorMetric.Memory))
        {
            var rowH = ScaledF(22f);
            var tagW = ScaledF(46f);
            var tagH = ScaledF(18f);
            DrawVerticalTagPill(g, fmt, x, curY + (rowH - tagH) / 2f, tagW, tagH, "RAM", accent, MetricIcon.Memory);

            var hasPct = !double.IsNaN(snap.MemPercent);
            string valText;
            string unitText;
            if (!hasPct)
            {
                valText = "—";
                unitText = "";
            }
            else if (double.IsFinite(snap.MemUsedGb) && double.IsFinite(snap.MemTotalGb) && snap.MemTotalGb > 0)
            {
                var totalFmt = snap.MemTotalGb >= 9.95 ? $"{snap.MemTotalGb:0}" : $"{snap.MemTotalGb:0.0}";
                valText = $"{snap.MemUsedGb:0.0}/{totalFmt}";
                unitText = "G";
            }
            else
            {
                valText = $"{snap.MemPercent:0}";
                unitText = "%";
            }

            var valW = MeasureTextWidth(g, _fontValue!, valText, fmt);
            var unitW = unitText.Length > 0 ? ScaledF(1.2f) + MeasureTextWidth(g, _fontUnit!, unitText, fmt) : 0f;
            var rightW = valW + unitW;
            var barX = x + tagW + ScaledF(8f);
            var barRight = x + width - rightW - ScaledF(8f);
            if (barRight - barX >= ScaledF(16f))
                DrawMiniProgressBar(g, barX, curY + (rowH - ScaledF(4.8f)) / 2f, barRight - barX, ScaledF(4.8f), hasPct ? snap.MemPercent : 0, accent);

            var t = Theme;
            var valX = x + width - rightW;
            var valY = curY + ScaledF(2.5f);
            var ink = hasPct ? t.ValueInk : t.MutedInk;
            DrawShadowedText(g, valText, _fontValue!, ink, valX, valY, fmt);
            if (unitText.Length > 0)
            {
                using var unitBrush = new SolidBrush(t.UnitInk);
                g.DrawString(unitText, _fontUnit!, unitBrush, valX + valW + ScaledF(1.2f), valY + ScaledF(3.2f), fmt);
            }
            curY += rowH;
        }

        if (Has(MonitorMetric.GpuVram))
        {
            if (curY > y) curY += ScaledF(4f);
            var rowH = ScaledF(20f);
            var vramField = double.IsNaN(snap.GpuVram)
                ? new MetricField("显存", "—", Icon: MetricIcon.Vram)
                : new MetricField("显存", $"{snap.GpuVram:0.##}", "GiB", Icon: MetricIcon.Vram);
            DrawVerticalAccentSingleRow(g, fmt, x, curY, width, rowH, vramField, accent);
            curY += rowH;
        }

        return curY - y;
    }

    private float DrawVerticalPowerFooter(Graphics g, StringFormat fmt, float x, float y, float width, MonitorSnapshot snap, MonitorPalette p)
    {
        var t = Theme;
        var curY = y;
        if (Has(MonitorMetric.BatteryPercent) || Has(MonitorMetric.Battery))
        {
            var rowH = ScaledF(22f);
            var barW = Math.Max(2f, ScaledF(2.4f));
            var barH = ScaledF(13f);
            var barRect = new RectangleF(x, curY + (rowH - barH) / 2f, barW, barH);
            using (var barPath = RoundedRect(barRect, barW / 2f))
            using (var barBrush = new SolidBrush(t.IsMinimal
                       ? Color.FromArgb(165, 255, 255, 255)
                       : Color.FromArgb(220, p.Battery)))
                g.FillPath(barBrush, barPath);

            var contentX = barRect.Right + ScaledF(6f);

            if (Has(MonitorMetric.BatteryPercent))
            {
                var hasPct = !double.IsNaN(snap.BatteryPercent);
                var pct = hasPct ? Math.Clamp(snap.BatteryPercent, 0, 100) : 0;
                var batColor = t.IsMinimal
                    ? t.ValueInk
                    : snap.Charging
                        ? t.PositiveInk
                        : !hasPct
                            ? t.MutedInk
                            : pct <= 12
                                ? t.DangerInk
                                : pct <= 25
                                    ? t.WarnInk
                                    : p.Soc;

                DrawBatteryIcon(g, contentX, curY + (rowH - ScaledF(10f)) / 2f, ScaledF(16f), ScaledF(10f), hasPct ? pct : -1, snap.Charging, batColor, t.IsLight);

                var valText = hasPct ? $"{pct:0}" : "—";
                var textX = contentX + ScaledF(22f);
                var textY = curY + ScaledF(2.5f);
                var textInk = !hasPct
                    ? t.MutedInk
                    : !t.IsMinimal && (snap.Charging || pct <= 25)
                        ? batColor
                        : t.ValueInk;
                DrawShadowedText(g, valText, _fontValue!, textInk, textX, textY, fmt);
                if (hasPct)
                {
                    var valW = MeasureTextWidth(g, _fontValue!, valText, fmt);
                    using var unitBrush = new SolidBrush(t.UnitInk);
                    g.DrawString("%", _fontUnit!, unitBrush, textX + valW + ScaledF(1.2f), textY + ScaledF(3.2f), fmt);
                }
            }
            else
            {
                var iconS = ScaledF(10f);
                var labelColor = ThemeLabelTint(p.Battery, t);
                DrawMetricIcon(g, snap.OnAc ? MetricIcon.AcPlug : MetricIcon.Power, contentX, curY + (rowH - iconS) / 2f, iconS, labelColor);
                using var labelBrush = new SolidBrush(labelColor);
                g.DrawString("供电", _fontLabel!, labelBrush, contentX + iconS + ScaledF(3.5f), curY + ScaledF(5f), fmt);
            }

            if (Has(MonitorMetric.Battery))
            {
                var (statusText, statusColor, summaryIcon) = FormatVerticalBatterySummary(snap);
                var sw = MeasureTextWidth(g, _fontSub!, statusText, fmt);
                var iconS = ScaledF(10f);
                var iconX = x + width - sw - iconS - ScaledF(3.5f);
                DrawMetricIcon(g, summaryIcon, iconX, curY + (rowH - iconS) / 2f, iconS, statusColor);
                using var brush = new SolidBrush(statusColor);
                g.DrawString(statusText, _fontSub!, brush, x + width - sw, curY + ScaledF(5.2f), fmt);
            }
            curY += rowH;
        }

        if (Has(MonitorMetric.Clock))
        {
            if (curY > y) curY += ScaledF(4f);
            var rowH = ScaledF(20f);
            DrawVerticalAccentSingleRow(g, fmt, x, curY, width, rowH, new MetricField("时间", ClockText(), Icon: MetricIcon.Clock), p.Clock);
            curY += rowH;
        }

        return curY - y;
    }

    private (string Text, Color Ink, MetricIcon Icon) FormatVerticalBatterySummary(MonitorSnapshot s)
    {
        var t = Theme;
        if (s.Charging)
        {
            var ink = t.IsMinimal ? t.SubInk : t.PositiveInk;
            var power = double.IsNaN(s.BatteryPower) ? "充电中" : $"{s.BatteryPower:0.0}W";
            if (!double.IsNaN(s.BatteryMinutes) && s.BatteryMinutes > 0)
                return ($"{power} · {FormatMinutes(s.BatteryMinutes)}", ink, MetricIcon.Power);
            return (power, ink, MetricIcon.Power);
        }
        if (s.OnAc)
            return ("接电源", t.SubInk, MetricIcon.AcPlug);

        var pwr = double.IsNaN(s.BatteryPower) ? "—" : $"{s.BatteryPower:0.0}W";
        var eta = !double.IsNaN(s.BatteryMinutes) && s.BatteryMinutes > 0 ? FormatMinutes(s.BatteryMinutes) : "";
        var combined = eta.Length > 0 ? $"{pwr} · {eta}" : pwr;
        return (combined, t.SubInk, MetricIcon.Power);
    }

    private void DrawVerticalAccentSingleRow(Graphics g, StringFormat fmt, float x, float y, float width, float height,
        MetricField field, Color accent)
    {
        var t = Theme;
        var barW = Math.Max(2f, ScaledF(2.4f));
        var barH = ScaledF(12.5f);
        var barRect = new RectangleF(x, y + (height - barH) / 2f, barW, barH);
        using (var barPath = RoundedRect(barRect, barW / 2f))
        using (var barBrush = new SolidBrush(t.IsMinimal
                   ? Color.FromArgb(165, 255, 255, 255)
                   : Color.FromArgb(220, accent)))
            g.FillPath(barBrush, barPath);

        var labelColor = ThemeLabelTint(accent, t);
        using var labelBrush = new SolidBrush(labelColor);
        using var unitBrush = new SolidBrush(t.UnitInk);
        DrawVerticalMetricCell(g, fmt, barRect.Right + ScaledF(6f), y, Math.Max(20f, width - (barRect.Right + ScaledF(6f) - x)),
            field, labelBrush, unitBrush, t.ValueInk, labelColor);
    }

    private void DrawVerticalTagPill(Graphics g, StringFormat fmt, float x, float y, float w, float h, string tag, Color accent, MetricIcon icon = MetricIcon.None)
    {
        var t = Theme;
        var rect = new RectangleF(x, y, w, h);
        using (var path = CreateShapePath(rect, t.ShellShape, ScaledF(Math.Min(t.InnerRadius * 0.55f, 5f))))
        {
            var fillAlpha = t.IsMinimal ? 22 : t.IsLight ? 24 : 30;
            var borderAlpha = t.IsMinimal ? 52 : t.CardStyle is ThemeCardStyle.CyberFrame or ThemeCardStyle.TerminalBox ? 125 : 78;
            using var fill = new SolidBrush(Color.FromArgb(fillAlpha, accent));
            using var border = new Pen(Color.FromArgb(borderAlpha, accent), Math.Max(1f, ScaledF(0.9f)));
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }

        var stripW = Math.Max(1.8f, ScaledF(2.2f));
        var stripRect = new RectangleF(rect.Left + ScaledF(2f), rect.Top + ScaledF(3.5f), stripW, Math.Max(4f, rect.Height - ScaledF(7f)));
        using (var stripPath = RoundedRect(stripRect, stripW / 2f))
        using (var stripBrush = new SolidBrush(t.IsMinimal ? Color.FromArgb(185, 255, 255, 255) : accent))
            g.FillPath(stripBrush, stripPath);

        var ink = ThemeTagInk(accent, t);
        var textW = MeasureTextWidth(g, _fontTag!, tag, fmt);
        var textY = rect.Top + (rect.Height - ScaledF(10.5f)) / 2f;
        if (icon != MetricIcon.None)
        {
            var iconS = ScaledF(10f);
            var contentW = iconS + ScaledF(3f) + textW;
            var startX = rect.Left + ScaledF(3.2f) + Math.Max(ScaledF(1.5f), (rect.Width - ScaledF(3.2f) - contentW) / 2f);
            DrawMetricIcon(g, icon, startX, rect.Top + (rect.Height - iconS) / 2f, iconS, ink);
            using var textBrush = new SolidBrush(ink);
            g.DrawString(tag, _fontTag!, textBrush, startX + iconS + ScaledF(3f), textY, fmt);
        }
        else
        {
            var textX = rect.Left + ScaledF(3.2f) + (rect.Width - ScaledF(3.2f) - textW) / 2f;
            using var textBrush = new SolidBrush(ink);
            g.DrawString(tag, _fontTag!, textBrush, textX, textY, fmt);
        }
    }

    private void DrawMiniProgressBar(Graphics g, float x, float y, float w, float h, double percent, Color accent) =>
        DrawThemedLoadBar(g, new RectangleF(x, y, w, h), percent, accent, Theme, pillShape: true);

    // ---- 横向条模块化卡片绘制（6 套主题各自独立材质/轮廓/负载条 + 每列上下严格居中对齐） ----

    private void DrawHorizontalModuleShell(Graphics g, RectangleF card, Color accent, bool tintedHero, double? bottomLoadPercent, out GraphicsState clipState)
    {
        if (card.Width < 2f || card.Height < 2f)
        {
            clipState = g.Save();
            return;
        }
        var t = Theme;
        var r = ScaledF(t.InnerRadius);
        using var path = CreateShapePath(card, t.ShellShape, r);

        if (t.CardStyle != ThemeCardStyle.GhostBorderless)
        {
            if (tintedHero)
            {
                if (t.IsLight)
                {
                    using var fill = new LinearGradientBrush(
                        new PointF(card.Left, card.Top), new PointF(card.Right, card.Bottom),
                        t.CardFillTop, MixColor(t.CardFillBottom, accent, 0.12));
                    g.FillPath(fill, path);
                }
                else
                {
                    var alpha = t.CardStyle is ThemeCardStyle.CyberFrame or ThemeCardStyle.TerminalBox ? 38 : 30;
                    using var fill = new LinearGradientBrush(
                        new PointF(card.Left, card.Top), new PointF(card.Right, card.Bottom),
                        Color.FromArgb(alpha + 14, accent), Color.FromArgb(Math.Max(10, alpha - 8), accent));
                    g.FillPath(fill, path);
                }
            }
            else
            {
                using var fill = new LinearGradientBrush(
                    new PointF(card.Left, card.Top), new PointF(card.Left, card.Bottom),
                    t.CardFillTop, t.CardFillBottom);
                g.FillPath(fill, path);
            }
        }

        clipState = g.Save();
        g.SetClip(path);

        // 顶部柔和主题反光条（非极简、非英雄卡时）
        if (t.CardStyle is ThemeCardStyle.GlassCard or ThemeCardStyle.LightElevated or ThemeCardStyle.CarbonChassis && !tintedHero)
        {
            var topGlow = new RectangleF(card.Left, card.Top, card.Width, ScaledF(1.4f));
            var peakA = t.IsLight ? 95 : 62;
            using var topBrush = new LinearGradientBrush(
                new PointF(topGlow.Left, topGlow.Top), new PointF(topGlow.Right, topGlow.Top),
                Color.FromArgb(0, accent), Color.FromArgb(0, accent));
            topBrush.InterpolationColors = new ColorBlend
            {
                Colors = [Color.FromArgb(0, accent), Color.FromArgb(peakA, accent), Color.FromArgb(0, accent)],
                Positions = [0f, 0.35f, 1f]
            };
            g.FillRectangle(topBrush, topGlow);
        }

        // 底部实时微负载进度条（按主题呈现平滑渐变 / 赛博 LED / 竞速转速表 / CRT 像素块 / 极简细线）
        if (bottomLoadPercent.HasValue)
        {
            var barH = t.LoadBarStyle == ThemeLoadBarStyle.Hairline
                ? Math.Max(1.4f, ScaledF(1.6f))
                : Math.Max(2.0f, ScaledF(t.LoadBarStyle is ThemeLoadBarStyle.SegmentedLed or ThemeLoadBarStyle.Tachometer or ThemeLoadBarStyle.RetroBlock ? 2.8f : 2.2f));
            var barY = card.Bottom - barH;
            var barInset = t.CardStyle == ThemeCardStyle.GhostBorderless ? ScaledF(4f) : 0f;
            var barRect = new RectangleF(card.Left + barInset, barY, Math.Max(4f, card.Width - barInset * 2f), barH);
            DrawThemedLoadBar(g, barRect, bottomLoadPercent.Value, accent, t, pillShape: false);
        }
    }

    private void FinishHorizontalModuleShell(Graphics g, RectangleF card, Color accent, bool tintedHero, GraphicsState clipState)
    {
        g.Restore(clipState);
        var t = Theme;
        if (t.CardStyle == ThemeCardStyle.GhostBorderless) return;

        var r = ScaledF(t.InnerRadius);
        using var path = CreateShapePath(card, t.ShellShape, r);
        var borderColor = tintedHero
            ? Color.FromArgb(t.CardStyle is ThemeCardStyle.CyberFrame or ThemeCardStyle.TerminalBox ? 150 : 88, accent)
            : t.CardStyle switch
            {
                ThemeCardStyle.CyberFrame => Color.FromArgb(105, accent),
                ThemeCardStyle.TerminalBox => Color.FromArgb(95, accent),
                ThemeCardStyle.CarbonChassis => Color.FromArgb(62, accent),
                _ => t.CardBorder
            };
        using var border = new Pen(borderColor, Math.Max(1f, ScaledF(t.CardStyle is ThemeCardStyle.CyberFrame or ThemeCardStyle.TerminalBox ? 1.05f : 0.95f)));
        g.DrawPath(border, path);
    }

    private void DrawHorizontalFpsCard(Graphics g, StringFormat fmt, RectangleF card, MonitorSnapshot snap, Color accent)
    {
        if (!Has(MonitorMetric.Fps))
        {
            DrawHorizontalFieldsCard(g, fmt, card, [BuildFrameDelayField(snap)], accent, null);
            return;
        }

        var t = Theme;
        DrawHorizontalModuleShell(g, card, accent, tintedHero: true, bottomLoadPercent: null, out var clipState);

        // 左侧垂直强调条（极速仪表采用斜切赛道标志条，其余为圆润或方正竖条）
        var barW = Math.Max(2.2f, ScaledF(2.8f));
        var barRect = new RectangleF(card.Left + ScaledF(5.5f), card.Top + ScaledF(6.5f), barW, Math.Max(6f, card.Height - ScaledF(13f)));
        if (t.CardStyle == ThemeCardStyle.CarbonChassis)
        {
            var skew = ScaledF(3.2f);
            PointF[] slash =
            [
                new(barRect.Left + skew, barRect.Top),
                new(barRect.Right + skew, barRect.Top),
                new(barRect.Right, barRect.Bottom),
                new(barRect.Left, barRect.Bottom)
            ];
            using var slashBrush = new SolidBrush(Color.FromArgb(255, 255, 69, 58));
            g.FillPolygon(slashBrush, slash);
        }
        else
        {
            using var barPath = RoundedRect(barRect, t.ShellShape is ThemeShellShape.SquareDouble or ThemeShellShape.Sharp ? 0.8f : barW / 2f);
            using var barBrush = new SolidBrush(accent);
            g.FillPath(barBrush, barPath);
        }

        var fps = FormatFps(snap);
        var fpsSize = MeasureTextSize(g, _fontFps!, fps, fmt);
        var fpsSlotW = Math.Max(MeasureTextSize(g, _fontFps!, "888", fmt).Width, fpsSize.Width);
        var unitLine = FormatFpsUnitLine(snap);
        var unitSize = MeasureTextSize(g, _fontFpsUnit!, unitLine, fmt);
        var unitSlotW = Math.Max(MeasureTextSize(g, _fontFpsUnit!, "FPS / 888", fmt).Width, unitSize.Width);
        var hasDelay = Has(MonitorMetric.FrameTime);
        var delayText = hasDelay ? FormatFrameDelay(snap) : "";
        var delaySize = hasDelay ? MeasureTextSize(g, _fontSub!, delayText, fmt) : SizeF.Empty;
        var iconS = ScaledF(9.5f);
        var delaySlotW = hasDelay
            ? iconS + ScaledF(3f) + Math.Max(MeasureTextSize(g, _fontSub!, "88.8ms", fmt).Width, delaySize.Width)
            : 0f;
        var rightStackW = Math.Max(unitSlotW, delaySlotW);

        var innerLeft = barRect.Right + ScaledF(6.5f);
        var innerW = Math.Max(10f, card.Right - ScaledF(7f) - innerLeft);
        var blockW = fpsSlotW + ScaledF(6.5f) + rightStackW;
        var startX = innerLeft + Math.Max(0f, (innerW - blockW) / 2f);

        // 主帧率在固定槽位内右对齐并垂直居中，位数变化时右侧 FPS 与帧延迟绝不左右抖动
        var fpsTop = card.Top + (card.Height - fpsSize.Height) / 2f;
        var fpsX = startX + Math.Max(0f, fpsSlotW - fpsSize.Width);
        DrawShadowedText(g, fps, _fontFps!, accent, fpsX, fpsTop, fmt);

        // 右侧上行显示 "FPS" 或插帧时的 "FPS / 原生帧"，下行显示帧延迟（⏱ ms）
        var rightX = startX + fpsSlotW + ScaledF(6.5f);
        var unitColor = t.IsLight ? accent : MixColor(t.ValueInk, accent, 0.45);
        if (hasDelay)
        {
            var stackH = unitSize.Height + ScaledF(2f) + delaySize.Height;
            var stackTop = card.Top + (card.Height - stackH) / 2f;
            DrawFpsUnitLine(g, fmt, snap, accent, rightX, stackTop);

            var subY = stackTop + unitSize.Height + ScaledF(2f);
            var subCenterY = subY + delaySize.Height / 2f;
            DrawMetricIcon(g, MetricIcon.FrameTime, rightX, subCenterY - iconS / 2f, iconS, Color.FromArgb(212, unitColor));
            using var subBrush = new SolidBrush(t.SubInk);
            g.DrawString(delayText, _fontSub!, subBrush, rightX + iconS + ScaledF(3f), subY, fmt);
        }
        else
        {
            DrawFpsUnitLine(g, fmt, snap, accent, rightX, fpsTop + fpsSize.Height - unitSize.Height - ScaledF(2.2f));
        }

        FinishHorizontalModuleShell(g, card, accent, tintedHero: true, clipState);
    }

    private void DrawHorizontalWingCard(Graphics g, StringFormat fmt, RectangleF card,
        string tag, MetricIcon tagIcon, List<MetricField> fields, Color accent, double? loadPercent)
    {
        if (fields.Count == 0) return;
        var t = Theme;
        DrawHorizontalModuleShell(g, card, accent, tintedHero: false, bottomLoadPercent: loadPercent, out var clipState);

        // 左侧垂直双行图标+标签翼区（[图标] 上 + [CPU/GPU] 下，与右侧双行指标完美对齐）
        var wingW = ScaledF(36f);
        var wingRect = new RectangleF(card.Left, card.Top, wingW, card.Height);
        if (t.CardStyle != ThemeCardStyle.GhostBorderless)
        {
            var wingAlpha = t.IsLight ? 24 : t.CardStyle is ThemeCardStyle.CyberFrame or ThemeCardStyle.TerminalBox ? 36 : 28;
            using (var wingFill = new LinearGradientBrush(
                       new PointF(wingRect.Left, wingRect.Top), new PointF(wingRect.Right, wingRect.Bottom),
                       Color.FromArgb(wingAlpha + 10, accent), Color.FromArgb(Math.Max(8, wingAlpha - 6), accent)))
                g.FillRectangle(wingFill, wingRect);

            using var wingDiv = new Pen(Color.FromArgb(t.IsLight ? 42 : 66, accent), 1f);
            g.DrawLine(wingDiv, wingRect.Right, card.Top + ScaledF(4f), wingRect.Right, card.Bottom - ScaledF(4f));
        }

        // 翼区内容：图标居中在上，TAG 居中在下
        var tagInk = ThemeTagInk(accent, t);
        var iconS = ScaledF(11.5f);
        var tagSize = MeasureTextSize(g, _fontTag!, tag, fmt);
        var wingCenterX = wingRect.Left + wingW / 2f;
        var wingBlockH = iconS + ScaledF(2.5f) + tagSize.Height;
        var wingTop = card.Top + (card.Height - ScaledF(2f) - wingBlockH) / 2f;
        DrawMetricIcon(g, tagIcon, wingCenterX - iconS / 2f, wingTop, iconS, tagInk);
        using (var tagBrush = new SolidBrush(tagInk))
            g.DrawString(tag, _fontTag!, tagBrush, wingCenterX - tagSize.Width / 2f, wingTop + iconS + ScaledF(2.5f), fmt);

        DrawCenteredFieldColumns(g, fmt, wingRect.Right + ScaledF(9f), card.Right - ScaledF(10f), card, fields, accent, ScaledF(10f));
        FinishHorizontalModuleShell(g, card, accent, tintedHero: false, clipState);
    }

    private void DrawHorizontalFieldsCard(Graphics g, StringFormat fmt, RectangleF card,
        List<MetricField> fields, Color accent, double? loadPercent)
    {
        if (fields.Count == 0) return;
        var t = Theme;
        DrawHorizontalModuleShell(g, card, accent, tintedHero: false, bottomLoadPercent: loadPercent, out var clipState);

        // 左侧柔和主题色条
        var barW = Math.Max(2f, ScaledF(2.4f));
        var barRect = new RectangleF(card.Left + ScaledF(5f), card.Top + ScaledF(8f), barW, Math.Max(6f, card.Height - ScaledF(16f)));
        if (t.CardStyle != ThemeCardStyle.GhostBorderless)
        {
            using var barPath = RoundedRect(barRect, t.ShellShape is ThemeShellShape.SquareDouble or ThemeShellShape.Sharp ? 0.8f : barW / 2f);
            using var barBrush = new SolidBrush(Color.FromArgb(225, accent));
            g.FillPath(barBrush, barPath);
        }

        DrawCenteredFieldColumns(g, fmt, barRect.Right + ScaledF(5f), card.Right - ScaledF(10f), card, fields, accent, ScaledF(10f));
        FinishHorizontalModuleShell(g, card, accent, tintedHero: false, clipState);
    }

    private void DrawHorizontalBatteryCard(Graphics g, StringFormat fmt, RectangleF card, MonitorSnapshot snap, MonitorPalette p)
    {
        var t = Theme;
        var hasSoc = Has(MonitorMetric.BatteryPercent);
        var hasBat = Has(MonitorMetric.Battery);
        var hasPct = !double.IsNaN(snap.BatteryPercent);
        var pct = hasPct ? Math.Clamp(snap.BatteryPercent, 0, 100) : 0;
        var batColor = t.IsMinimal
            ? t.ValueInk
            : snap.Charging
                ? t.PositiveInk
                : !hasPct
                    ? p.Battery
                    : pct <= 12
                        ? t.DangerInk
                        : pct <= 25
                            ? t.WarnInk
                            : p.Soc;

        double? bottomBar = hasSoc && hasPct ? pct : null;
        DrawHorizontalModuleShell(g, card, batColor, tintedHero: false, bottomLoadPercent: bottomBar, out var clipState);

        var barW = Math.Max(2f, ScaledF(2.4f));
        var barRect = new RectangleF(card.Left + ScaledF(5f), card.Top + ScaledF(8f), barW, Math.Max(6f, card.Height - ScaledF(16f)));
        if (t.CardStyle != ThemeCardStyle.GhostBorderless)
        {
            using var barPath = RoundedRect(barRect, t.ShellShape is ThemeShellShape.SquareDouble or ThemeShellShape.Sharp ? 0.8f : barW / 2f);
            using var barBrush = new SolidBrush(Color.FromArgb(225, batColor));
            g.FillPath(barBrush, barPath);
        }

        var cursor = barRect.Right + ScaledF(5f);
        var colGap = ScaledF(10f);
        var topCenterY = card.Top + ScaledF(10.5f);
        var valCenterY = card.Top + ScaledF(26.8f);

        if (hasSoc)
        {
            var socColW = MeasureBatterySocColumnWidth(g, fmt);
            var colCenterX = cursor + socColW / 2f;

            // 顶行：[矢量电池图标] + 电量（居中对齐）
            var bw = ScaledF(14.5f);
            var bh = ScaledF(8.6f);
            var lblSize = MeasureTextSize(g, _fontLabel!, "电量", fmt);
            var topW = bw + ScaledF(3.5f) + lblSize.Width;
            var topX = colCenterX - topW / 2f;
            DrawBatteryIcon(g, topX, topCenterY - bh / 2f, bw, bh, hasPct ? pct : -1, snap.Charging, batColor, t.IsLight);
            var labelColor = ThemeLabelTint(batColor, t);
            using (var lblBrush = new SolidBrush(labelColor))
                g.DrawString("电量", _fontLabel!, lblBrush, topX + bw + ScaledF(3.5f), topCenterY - lblSize.Height / 2f, fmt);

            // 底行：百分比数值（与其它所有列精确同基线且正中对齐）
            var valText = hasPct ? $"{pct:0}" : "—";
            var valSize = MeasureTextSize(g, _fontValue!, valText, fmt);
            var unitSize = hasPct ? MeasureTextSize(g, _fontUnit!, "%", fmt) : SizeF.Empty;
            var valTotalW = valSize.Width + (hasPct ? ScaledF(1.4f) + unitSize.Width : 0f);
            var valX = colCenterX - valTotalW / 2f;
            var valTop = valCenterY - valSize.Height / 2f;
            var valInk = !hasPct
                ? t.MutedInk
                : !t.IsMinimal && (snap.Charging || pct <= 25)
                    ? batColor
                    : t.ValueInk;
            DrawShadowedText(g, valText, _fontValue!, valInk, valX, valTop, fmt);
            if (hasPct)
            {
                using var unitBrush = new SolidBrush(t.UnitInk);
                g.DrawString("%", _fontUnit!, unitBrush, valX + valSize.Width + ScaledF(1.4f), valTop + valSize.Height - unitSize.Height - ScaledF(1.2f), fmt);
            }

            cursor += socColW;
            if (hasBat)
            {
                var tickX = cursor + colGap * 0.5f;
                using var tickPen = new Pen(t.DividerInk, 1f);
                g.DrawLine(tickPen, tickX, card.Top + ScaledF(8f), tickX, card.Bottom - ScaledF(8f));
                cursor += colGap;
            }
        }

        if (hasBat)
            DrawCenteredFieldColumns(g, fmt, cursor, card.Right - ScaledF(10f), card, BuildBatteryFields(snap), p.Battery, colGap);

        FinishHorizontalModuleShell(g, card, batColor, tintedHero: false, clipState);
    }

    /// <summary>
    /// 统一双行居中列绘制：每列的顶行（[图标]+标签）与底行（数值+单位）绕同一列中心线精确居中，
    /// 且整条横栏所有卡片共享完全一致的上下两行基线，彻底消除错位感。
    /// </summary>
    private void DrawCenteredFieldColumns(Graphics g, StringFormat fmt, float startX, float endX, RectangleF card,
        List<MetricField> fields, Color accent, float colGap)
    {
        if (fields.Count == 0) return;

        var t = Theme;
        var topCenterY = card.Top + ScaledF(10.5f);
        var valCenterY = card.Top + ScaledF(26.8f);
        var iconBaseColor = ThemeLabelTint(accent, t);

        using var labelBrush = new SolidBrush(t.LabelInk);
        using var unitBrush = new SolidBrush(t.UnitInk);
        using var tickPen = new Pen(t.DividerInk, 1f);

        var colWidths = new int[fields.Count];
        var totalColsW = 0f;
        for (var i = 0; i < fields.Count; i++)
        {
            colWidths[i] = MeasureFieldColumnWidth(g, fmt, fields[i]);
            totalColsW += colWidths[i];
            if (i > 0) totalColsW += colGap;
        }
        var availW = Math.Max(0f, endX - startX);
        var cursor = startX + Math.Max(0f, (availW - totalColsW) / 2f);

        for (var i = 0; i < fields.Count; i++)
        {
            if (i > 0)
            {
                var tickX = cursor - colGap * 0.5f;
                g.DrawLine(tickPen, tickX, card.Top + ScaledF(9f), tickX, card.Bottom - ScaledF(9f));
            }

            var f = fields[i];
            var colW = colWidths[i];
            var colCenterX = cursor + colW / 2f;

            // 顶行：[图标] + 标签，严格按列中心水平居中、按顶行中线垂直居中
            var labelText = f.HeaderBadge.Length > 0 ? $"{f.Label} {f.HeaderBadge}" : f.Label;
            var labelSize = MeasureTextSize(g, _fontLabel!, labelText, fmt);
            if (f.Icon != MetricIcon.None)
            {
                var iconS = ScaledF(9.5f);
                var topTotalW = iconS + ScaledF(3f) + labelSize.Width;
                var topX = colCenterX - topTotalW / 2f;
                var iconColor = f.ValueColor ?? iconBaseColor;
                DrawMetricIcon(g, f.Icon, topX, topCenterY - iconS / 2f, iconS, iconColor);
                g.DrawString(labelText, _fontLabel!, labelBrush, topX + iconS + ScaledF(3f), topCenterY - labelSize.Height / 2f, fmt);
            }
            else
            {
                g.DrawString(labelText, _fontLabel!, labelBrush, colCenterX - labelSize.Width / 2f, topCenterY - labelSize.Height / 2f, fmt);
            }

            // 底行：数值 + 单位，绕同一 colCenterX 精确居中、单位与数值底边对齐
            var valFont = f.UseChineseValueFont ? _fontValueZh! : _fontValue!;
            var valSize = MeasureTextSize(g, valFont, f.Value, fmt);
            var hasUnit = f.Unit.Length > 0 && f.Value != "—";
            var unitSize = hasUnit ? MeasureTextSize(g, _fontUnit!, f.Unit, fmt) : SizeF.Empty;
            var valTotalW = valSize.Width + (hasUnit ? ScaledF(1.4f) + unitSize.Width : 0f);
            var valX = colCenterX - valTotalW / 2f;
            var valTop = valCenterY - valSize.Height / 2f;
            var ink = f.Value == "—" ? t.MutedInk : (f.ValueColor ?? t.ValueInk);
            DrawShadowedText(g, f.Value, valFont, ink, valX, valTop, fmt);
            if (hasUnit)
                g.DrawString(f.Unit, _fontUnit!, unitBrush, valX + valSize.Width + ScaledF(1.4f), valTop + valSize.Height - unitSize.Height - ScaledF(1.2f), fmt);

            cursor += colW + colGap;
        }
    }

    private void DrawShadowedText(Graphics g, string text, Font font, Color color, float x, float y, StringFormat fmt)
    {
        var shadowColor = Theme.TextShadow;
        if (shadowColor.A > 0)
        {
            using var shadow = new SolidBrush(shadowColor);
            g.DrawString(text, font, shadow, x, y + 1f, fmt);
        }
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, x, y, fmt);
    }

    /// <summary>帧波动实时曲线模块：统一顶行基线 + 主题化底槽 + 渐变面积填充 + 柔光折线 + 发光采样点</summary>
    private void DrawHorizontalGraphCard(Graphics g, StringFormat fmt, RectangleF card, MonitorSnapshot snap, Color accent)
    {
        var t = Theme;
        DrawHorizontalModuleShell(g, card, accent, tintedHero: false, bottomLoadPercent: null, out var clipState);

        var history = snap.FrameHistory;
        var gx = card.Left + ScaledF(8f);
        var gw = card.Width - ScaledF(16f);
        if (gw > 8f)
        {
            var topCenterY = card.Top + ScaledF(9.5f);
            var waveIconS = ScaledF(9.5f);
            DrawMetricIcon(g, MetricIcon.Wave, gx, topCenterY - waveIconS / 2f, waveIconS, accent);
            var graphLabelColor = ThemeLabelTint(accent, t);
            var lblSize = MeasureTextSize(g, _fontLabel!, "帧波动", fmt);
            using (var graphLabelBrush = new SolidBrush(graphLabelColor))
                g.DrawString("帧波动", _fontLabel!, graphLabelBrush, gx + waveIconS + ScaledF(3f), topCenterY - lblSize.Height / 2f, fmt);

            var metaText = FormatGraphMeta(snap, history);
            if (metaText.Length > 0)
            {
                var metaSize = MeasureTextSize(g, _fontSub!, metaText, fmt);
                using var metaBrush = new SolidBrush(t.SubInk);
                g.DrawString(metaText, _fontSub!, metaBrush, gx + gw - metaSize.Width, topCenterY - metaSize.Height / 2f, fmt);
            }

            var plotTop = card.Top + ScaledF(17.5f);
            var plotH = Math.Max(10f, card.Bottom - ScaledF(4.5f) - plotTop);
            var plotRect = new RectangleF(gx, plotTop, gw, plotH);
            using var plotPath = CreateShapePath(plotRect, t.ShellShape, ScaledF(Math.Min(t.InnerRadius * 0.55f, 4.5f)));
            using (var wellFill = new SolidBrush(t.WellFill))
                g.FillPath(wellFill, plotPath);

            var plotState = g.Save();
            g.SetClip(plotPath);

            using (var gridPen = new Pen(t.GridLine, 1f) { DashStyle = DashStyle.Dot })
            {
                var midY = plotRect.Top + plotRect.Height * 0.5f;
                g.DrawLine(gridPen, plotRect.Left + 2f, midY, plotRect.Right - 2f, midY);
            }

            if (history.Length >= 2)
            {
                var max = 0.0;
                foreach (var v in history) if (double.IsFinite(v) && v > max) max = v;
                var scaleMax = Math.Max(max * 1.15, 20.0);
                var count = Math.Min(history.Length, 90);
                var start = history.Length - count;

                var innerLeft = plotRect.Left + ScaledF(2f);
                var innerRight = plotRect.Right - ScaledF(3.5f);
                var innerW = Math.Max(2f, innerRight - innerLeft);
                var innerTop = plotRect.Top + ScaledF(2.5f);
                var innerBottom = plotRect.Bottom - ScaledF(2f);
                var innerH = Math.Max(2f, innerBottom - innerTop);

                var pts = new PointF[count];
                for (var i = 0; i < count; i++)
                {
                    var raw = history[start + i];
                    var v = double.IsFinite(raw) ? Math.Clamp(raw, 0, scaleMax) : 0;
                    var px = innerLeft + innerW * i / Math.Max(1, count - 1);
                    var py = innerBottom - (float)(innerH * v / scaleMax);
                    pts[i] = new PointF(px, py);
                }

                var area = new PointF[count + 2];
                area[0] = new PointF(pts[0].X, plotRect.Bottom);
                Array.Copy(pts, 0, area, 1, count);
                area[count + 1] = new PointF(pts[^1].X, plotRect.Bottom);
                using (var areaBrush = new LinearGradientBrush(
                           new PointF(0, plotRect.Top), new PointF(0, plotRect.Bottom),
                           Color.FromArgb(124, accent), Color.FromArgb(10, accent)))
                    g.FillPolygon(areaBrush, area);

                using (var glowPen = new Pen(Color.FromArgb(62, accent), Math.Max(2f, ScaledF(3.2f)))
                       {
                           LineJoin = LineJoin.Round,
                           StartCap = LineCap.Round,
                           EndCap = LineCap.Round
                       })
                    g.DrawLines(glowPen, pts);

                using (var linePen = new Pen(accent, Math.Max(1.2f, ScaledF(1.6f)))
                       {
                           LineJoin = LineJoin.Round,
                           StartCap = LineCap.Round,
                           EndCap = LineCap.Round
                       })
                    g.DrawLines(linePen, pts);

                var last = pts[^1];
                var haloR = ScaledF(3.2f);
                var dotR = ScaledF(1.7f);
                var coreR = ScaledF(0.85f);
                using (var haloBrush = new SolidBrush(Color.FromArgb(86, accent)))
                    g.FillEllipse(haloBrush, last.X - haloR, last.Y - haloR, haloR * 2f, haloR * 2f);
                using (var dotBrush = new SolidBrush(accent))
                    g.FillEllipse(dotBrush, last.X - dotR, last.Y - dotR, dotR * 2f, dotR * 2f);
                using (var coreBrush = new SolidBrush(Color.FromArgb(240, 255, 255, 255)))
                    g.FillEllipse(coreBrush, last.X - coreR, last.Y - coreR, coreR * 2f, coreR * 2f);
            }
            else
            {
                using var idlePen = new Pen(Color.FromArgb(78, accent), Math.Max(1f, ScaledF(1.2f)));
                var idleY = plotRect.Top + plotRect.Height * 0.62f;
                g.DrawLine(idlePen, plotRect.Left + ScaledF(4f), idleY, plotRect.Right - ScaledF(4f), idleY);
            }

            g.Restore(plotState);

            using (var wellBorder = new Pen(t.WellBorder, 1f))
                g.DrawPath(wellBorder, plotPath);
        }

        FinishHorizontalModuleShell(g, card, accent, tintedHero: false, clipState);
    }

    /// <summary>绘制矢量迷你电池图标（含实时电量条与充电闪电符号）。</summary>
    private static void DrawBatteryIcon(Graphics g, float x, float y, float bw, float bh, double pct, bool charging, Color color, bool isLight = false)
    {
        var strokeW = Math.Max(1f, bh * 0.115f);
        var batRect = new RectangleF(x, y, bw, bh);
        using (var batPath = RoundedRect(batRect, bh * 0.24f))
        using (var batPen = new Pen(Color.FromArgb(215, color), strokeW))
            g.DrawPath(batPen, batPath);

        var nubW = Math.Max(1.4f, bw * 0.11f);
        var nubH = bh * 0.48f;
        using (var nubBrush = new SolidBrush(Color.FromArgb(215, color)))
            g.FillRectangle(nubBrush, batRect.Right + strokeW * 0.65f, y + (bh - nubH) / 2f, nubW, nubH);

        if (pct > 0)
        {
            var inset = Math.Max(1.4f, bh * 0.18f);
            var fillMaxW = Math.Max(1f, bw - inset * 2f);
            var fillW = Math.Max(1.4f, (float)(fillMaxW * Math.Clamp(pct, 0, 100) / 100.0));
            var fillRect = new RectangleF(x + inset, y + inset, fillW, Math.Max(1f, bh - inset * 2f));
            using var fillPath = RoundedRect(fillRect, Math.Max(0.8f, bh * 0.10f));
            using var fillBrush = new SolidBrush(charging ? Color.FromArgb(isLight ? 210 : 165, color) : color);
            g.FillPath(fillBrush, fillPath);
        }

        if (charging)
        {
            // 电池内部高对比闪电标识
            var cx = x + bw * 0.5f;
            var cy = y + bh * 0.5f;
            var s = bh * 0.44f;
            PointF[] bolt =
            [
                new(cx + s * 0.15f, cy - s),
                new(cx - s * 0.55f, cy + s * 0.08f),
                new(cx + s * 0.02f, cy + s * 0.08f),
                new(cx - s * 0.15f, cy + s),
                new(cx + s * 0.55f, cy - s * 0.08f),
                new(cx - s * 0.02f, cy - s * 0.08f)
            ];
            using var boltBrush = new SolidBrush(isLight && pct < 40 ? color : Color.FromArgb(245, 255, 255, 255));
            g.FillPolygon(boltBrush, bolt);
        }
    }

    /// <summary>在 12×12 归一化坐标系内抗锯齿绘制硬件与性能监控迷你矢量图标，任意缩放比例下都清晰锐利。</summary>
    private static void DrawMetricIcon(Graphics g, MetricIcon icon, float x, float y, float size, Color color)
    {
        if (icon == MetricIcon.None || size <= 2f) return;
        float X(float nx) => x + nx * size / 12f;
        float Y(float ny) => y + ny * size / 12f;
        var stroke = Math.Max(1.0f, size * 0.115f);
        using var pen = new Pen(color, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var brush = new SolidBrush(color);

        switch (icon)
        {
            case MetricIcon.Cpu:
            {
                using var corePath = RoundedRect(new RectangleF(X(3.0f), Y(3.0f), X(9.0f) - X(3.0f), Y(9.0f) - Y(3.0f)), size * 0.10f);
                g.DrawPath(pen, corePath);
                g.FillRectangle(brush, X(4.8f), Y(4.8f), X(7.2f) - X(4.8f), Y(7.2f) - Y(4.8f));
                // 四周针脚
                g.DrawLine(pen, X(4.5f), Y(1.2f), X(4.5f), Y(2.8f));
                g.DrawLine(pen, X(7.5f), Y(1.2f), X(7.5f), Y(2.8f));
                g.DrawLine(pen, X(4.5f), Y(9.2f), X(4.5f), Y(10.8f));
                g.DrawLine(pen, X(7.5f), Y(9.2f), X(7.5f), Y(10.8f));
                g.DrawLine(pen, X(1.2f), Y(4.5f), X(2.8f), Y(4.5f));
                g.DrawLine(pen, X(1.2f), Y(7.5f), X(2.8f), Y(7.5f));
                g.DrawLine(pen, X(9.2f), Y(4.5f), X(10.8f), Y(4.5f));
                g.DrawLine(pen, X(9.2f), Y(7.5f), X(10.8f), Y(7.5f));
                break;
            }
            case MetricIcon.Gpu:
            {
                // 双风扇显卡轮廓
                using var cardPath = RoundedRect(new RectangleF(X(1.2f), Y(3.0f), X(10.8f) - X(1.2f), Y(8.6f) - Y(3.0f)), size * 0.12f);
                g.DrawPath(pen, cardPath);
                g.DrawEllipse(pen, X(2.5f), Y(4.3f), X(5.5f) - X(2.5f), Y(7.3f) - Y(4.3f));
                g.DrawEllipse(pen, X(6.5f), Y(4.3f), X(9.5f) - X(6.5f), Y(7.3f) - Y(4.3f));
                g.FillEllipse(brush, X(3.6f), Y(5.4f), X(4.4f) - X(3.6f), Y(6.2f) - Y(5.4f));
                g.FillEllipse(brush, X(7.6f), Y(5.4f), X(8.4f) - X(7.6f), Y(6.2f) - Y(5.4f));
                g.DrawLine(pen, X(3.0f), Y(10.1f), X(8.6f), Y(10.1f));
                break;
            }
            case MetricIcon.Usage:
            {
                // 仪表盘半圆弧 + 指针
                g.DrawArc(pen, X(1.4f), Y(2.2f), X(10.6f) - X(1.4f), Y(11.4f) - Y(2.2f), 185, 170);
                g.DrawLine(pen, X(6.0f), Y(8.6f), X(8.8f), Y(4.8f));
                g.FillEllipse(brush, X(4.9f), Y(7.5f), X(7.1f) - X(4.9f), Y(9.7f) - Y(7.5f));
                break;
            }
            case MetricIcon.Frequency:
            {
                // 高频脉冲折线
                PointF[] wave = [new(X(1.0f), Y(6.5f)), new(X(3.3f), Y(6.5f)), new(X(4.8f), Y(2.4f)), new(X(7.2f), Y(9.6f)), new(X(8.7f), Y(6.5f)), new(X(11.0f), Y(6.5f))];
                g.DrawLines(pen, wave);
                break;
            }
            case MetricIcon.Temperature:
            {
                // 温度计：竖管 + 底部感温球
                g.DrawLine(pen, X(6.0f), Y(1.8f), X(6.0f), Y(7.6f));
                g.DrawLine(pen, X(8.0f), Y(3.2f), X(9.2f), Y(3.2f));
                g.DrawLine(pen, X(8.0f), Y(5.2f), X(9.2f), Y(5.2f));
                g.FillEllipse(brush, X(3.8f), Y(6.8f), X(8.2f) - X(3.8f), Y(11.2f) - Y(6.8f));
                break;
            }
            case MetricIcon.Power:
            {
                // 实心闪电
                PointF[] bolt = [new(X(6.9f), Y(1.0f)), new(X(2.6f), Y(6.6f)), new(X(5.8f), Y(6.6f)), new(X(5.0f), Y(11.0f)), new(X(9.4f), Y(5.3f)), new(X(6.2f), Y(5.3f))];
                g.FillPolygon(brush, bolt);
                break;
            }
            case MetricIcon.TdpLimit:
            {
                // 顶帽限位线 + 闪电
                g.DrawLine(pen, X(2.0f), Y(1.7f), X(10.0f), Y(1.7f));
                PointF[] bolt = [new(X(6.7f), Y(3.1f)), new(X(3.2f), Y(7.4f)), new(X(5.8f), Y(7.4f)), new(X(5.2f), Y(11.0f)), new(X(8.8f), Y(6.5f)), new(X(6.2f), Y(6.5f))];
                g.FillPolygon(brush, bolt);
                break;
            }
            case MetricIcon.Boost:
            {
                // 向上双加速箭头
                PointF[] top = [new(X(2.5f), Y(5.6f)), new(X(6.0f), Y(2.0f)), new(X(9.5f), Y(5.6f))];
                PointF[] bot = [new(X(2.5f), Y(9.6f)), new(X(6.0f), Y(6.0f)), new(X(9.5f), Y(9.6f))];
                g.DrawLines(pen, top);
                g.DrawLines(pen, bot);
                break;
            }
            case MetricIcon.FrameTime:
            {
                // 秒表
                g.DrawLine(pen, X(4.6f), Y(1.4f), X(7.4f), Y(1.4f));
                g.DrawEllipse(pen, X(2.0f), Y(2.8f), X(10.0f) - X(2.0f), Y(10.8f) - Y(2.8f));
                g.DrawLine(pen, X(6.0f), Y(6.8f), X(8.2f), Y(4.9f));
                break;
            }
            case MetricIcon.Wave:
            {
                // 帧波动曲线图标
                PointF[] pts = [new(X(1.2f), Y(8.6f)), new(X(3.8f), Y(4.4f)), new(X(6.4f), Y(7.4f)), new(X(9.2f), Y(2.8f)), new(X(10.8f), Y(5.4f))];
                g.DrawLines(pen, pts);
                g.FillEllipse(brush, X(9.7f), Y(4.3f), X(11.5f) - X(9.7f), Y(6.1f) - Y(4.3f));
                break;
            }
            case MetricIcon.Memory:
            {
                // 内存条：横条 + 三颗粒 + 底部金手指
                using var ramPath = RoundedRect(new RectangleF(X(1.2f), Y(3.2f), X(10.8f) - X(1.2f), Y(7.8f) - Y(3.2f)), size * 0.10f);
                g.DrawPath(pen, ramPath);
                g.FillRectangle(brush, X(2.6f), Y(4.6f), X(4.2f) - X(2.6f), Y(6.4f) - Y(4.6f));
                g.FillRectangle(brush, X(5.2f), Y(4.6f), X(6.8f) - X(5.2f), Y(6.4f) - Y(4.6f));
                g.FillRectangle(brush, X(7.8f), Y(4.6f), X(9.4f) - X(7.8f), Y(6.4f) - Y(4.6f));
                g.DrawLine(pen, X(3.2f), Y(8.2f), X(3.2f), Y(9.8f));
                g.DrawLine(pen, X(6.0f), Y(8.2f), X(6.0f), Y(9.8f));
                g.DrawLine(pen, X(8.8f), Y(8.2f), X(8.8f), Y(9.8f));
                break;
            }
            case MetricIcon.Vram:
            {
                // 双层显存堆叠芯片
                PointF[] topDiamond = [new(X(6.0f), Y(1.8f)), new(X(10.6f), Y(4.6f)), new(X(6.0f), Y(7.4f)), new(X(1.4f), Y(4.6f))];
                g.DrawPolygon(pen, topDiamond);
                PointF[] bottomLayer = [new(X(1.8f), Y(7.4f)), new(X(6.0f), Y(10.0f)), new(X(10.2f), Y(7.4f))];
                g.DrawLines(pen, bottomLayer);
                break;
            }
            case MetricIcon.AcPlug:
            {
                // 插头
                g.DrawLine(pen, X(4.2f), Y(1.6f), X(4.2f), Y(4.2f));
                g.DrawLine(pen, X(7.8f), Y(1.6f), X(7.8f), Y(4.2f));
                using var plugBody = RoundedRect(new RectangleF(X(2.6f), Y(4.2f), X(9.4f) - X(2.6f), Y(7.8f) - Y(4.2f)), size * 0.16f);
                g.FillPath(brush, plugBody);
                g.DrawLine(pen, X(6.0f), Y(7.8f), X(6.0f), Y(10.8f));
                break;
            }
            case MetricIcon.Hourglass:
            {
                // 沙漏（预计续航）
                g.DrawLine(pen, X(2.6f), Y(1.6f), X(9.4f), Y(1.6f));
                g.DrawLine(pen, X(2.6f), Y(10.4f), X(9.4f), Y(10.4f));
                g.DrawLine(pen, X(3.4f), Y(1.8f), X(8.6f), Y(10.2f));
                g.DrawLine(pen, X(8.6f), Y(1.8f), X(3.4f), Y(10.2f));
                break;
            }
            case MetricIcon.Clock:
            {
                // 时钟
                g.DrawEllipse(pen, X(1.6f), Y(1.6f), X(10.4f) - X(1.6f), Y(10.4f) - Y(1.6f));
                g.DrawLine(pen, X(6.0f), Y(3.6f), X(6.0f), Y(6.2f));
                g.DrawLine(pen, X(6.0f), Y(6.2f), X(8.2f), Y(7.4f));
                break;
            }
        }
    }

    private static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        if (d <= 0.5f)
        {
            path.AddRectangle(rect);
            return path;
        }
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private void DrawFpsUnitLine(Graphics g, StringFormat fmt, MonitorSnapshot snap, Color accent, float x, float y)
    {
        var t = Theme;
        var unitColor = t.IsLight ? accent : MixColor(t.ValueInk, accent, 0.45);
        using var unitBrush = new SolidBrush(Color.FromArgb(232, unitColor));
        g.DrawString("FPS", _fontFpsUnit!, unitBrush, x, y, fmt);
        if (!snap.FrameGenerationDetected) return;

        var cursorX = x + MeasureTextWidth(g, _fontFpsUnit!, "FPS", fmt);
        using var slashBrush = new SolidBrush(Color.FromArgb(165, t.MutedInk));
        g.DrawString(" / ", _fontFpsUnit!, slashBrush, cursorX, y, fmt);
        cursorX += MeasureTextWidth(g, _fontFpsUnit!, " / ", fmt);

        var origText = FormatOriginalFps(snap);
        var origColor = double.IsFinite(snap.OriginalFps) && snap.OriginalFps > 0 ? t.SubInk : t.MutedInk;
        using var origBrush = new SolidBrush(origColor);
        g.DrawString(origText, _fontFpsUnit!, origBrush, cursorX, y, fmt);
    }

    // ---- 指标字段与数值格式 ----

    private bool ShowFpsBlock() => Has(MonitorMetric.Fps) || Has(MonitorMetric.FrameTime);

    private static string FormatOriginalFps(MonitorSnapshot s) =>
        double.IsFinite(s.OriginalFps) && s.OriginalFps > 0 ? s.OriginalFps.ToString("0") : "—";

    private static string FormatFpsUnitLine(MonitorSnapshot s) =>
        s.FrameGenerationDetected ? $"FPS / {FormatOriginalFps(s)}" : "FPS";

    private static string FormatFps(MonitorSnapshot s)
    {
        var fps = s.UseSubmissionFps ? s.Fps : s.OutputFps;
        return double.IsFinite(fps) && fps > 0 ? fps.ToString("0") : "—";
    }

    private static string FormatFrameDelay(MonitorSnapshot s)
    {
        if (s.FrameGenerationDetected)
            return double.IsFinite(s.OutputFps) && s.OutputFps > 0
                ? $"{1000.0 / s.OutputFps:0.0}ms" : "—";
        if (s.FrameMs > 0) return $"{s.FrameMs:0.0}ms";
        return MonitorService.FpsAvailable ? "—" : "需管理员";
    }

    private static MetricField BuildFrameDelayField(MonitorSnapshot s)
    {
        if (s.FrameGenerationDetected)
            return double.IsFinite(s.OutputFps) && s.OutputFps > 0
                ? new("帧时间", $"{1000.0 / s.OutputFps:0.0}", "ms", Icon: MetricIcon.FrameTime)
                : new("帧时间", "—", Icon: MetricIcon.FrameTime);
        if (s.FrameMs > 0)
            return new("帧时间", $"{s.FrameMs:0.0}", "ms", Icon: MetricIcon.FrameTime);
        return MonitorService.FpsAvailable
            ? new("帧时间", "—", Icon: MetricIcon.FrameTime)
            : new("帧时间", "需管理员", UseChineseValueFont: true, Icon: MetricIcon.FrameTime);
    }

    private static string FormatGraphMeta(MonitorSnapshot snap, double[] history)
    {
        if (history.Length >= 2)
        {
            var last = history[^1];
            if (double.IsFinite(last) && last > 0 && last < 1000)
                return $"{last:0.0}ms";
        }
        if (snap.FrameMs > 0 && double.IsFinite(snap.FrameMs))
            return $"{snap.FrameMs:0.0}ms";
        return "—";
    }

    private Color? ThermalColor(double temp)
    {
        if (double.IsNaN(temp)) return null;
        var t = Theme;
        if (t.IsMinimal)
            return temp >= 87 ? t.DangerInk : null;
        if (temp >= 87) return t.DangerInk;
        if (temp >= 75) return t.WarnInk;
        return null;
    }

    private static void AddCpuPowerFields(List<MetricField> fields, MonitorSnapshot sample)
    {
        static MetricField Watts(string label, double value) => double.IsFinite(value)
            ? new(label, $"{value:0.0}", "W", Icon: MetricIcon.Power)
            : new(label, "—", Icon: MetricIcon.Power);

        if (sample.Apu is { } apu)
        {
            fields.Add(Watts("功耗", apu.ApuWatts));
            fields.Add(Watts("核心", sample.CpuPower));
        }
        else fields.Add(Watts("功耗", sample.CpuPower));
    }

    private List<MetricField> BuildCpuFields(MonitorSnapshot s)
    {
        var list = new List<MetricField>(4);
        if (Has(MonitorMetric.CpuUsage))
            list.Add(double.IsNaN(s.CpuUsage) ? new("使用", "—", Icon: MetricIcon.Usage) : new("使用", $"{s.CpuUsage:0}", "%", Icon: MetricIcon.Usage));
        if (Has(MonitorMetric.CpuFreq))
            list.Add(s.CpuMhz > 0 ? new("频率", $"{s.CpuMhz / 1000.0:0.00}", "GHz", Icon: MetricIcon.Frequency) : new("频率", "—", Icon: MetricIcon.Frequency));
        if (Has(MonitorMetric.CpuTemp))
            list.Add(double.IsNaN(s.CpuTemp) ? new("温度", "—", Icon: MetricIcon.Temperature) : new("温度", $"{s.CpuTemp:0}", "°C", ThermalColor(s.CpuTemp), Icon: MetricIcon.Temperature));
        if (Has(MonitorMetric.CpuPower))
            AddCpuPowerFields(list, s);
        return list;
    }

    private List<MetricField> BuildGpuFields(MonitorSnapshot s)
    {
        var list = new List<MetricField>(4);
        if (Has(MonitorMetric.GpuUsage))
            list.Add(double.IsNaN(s.GpuUsage) ? new("使用", "—", Icon: MetricIcon.Usage) : new("使用", $"{s.GpuUsage:0}", "%", Icon: MetricIcon.Usage));
        if (Has(MonitorMetric.GpuFreq))
            list.Add(double.IsNaN(s.GpuMhz) ? new("频率", "—", Icon: MetricIcon.Frequency) : new("频率", $"{s.GpuMhz:0}", "MHz", Icon: MetricIcon.Frequency));
        if (Has(MonitorMetric.GpuPower))
            list.Add(double.IsNaN(s.GpuPower) ? new("功耗", "—", Icon: MetricIcon.Power) : new("功耗", $"{s.GpuPower:0.0}", "W", Icon: MetricIcon.Power));
        if (Has(MonitorMetric.GpuTemp))
            list.Add(double.IsNaN(s.GpuTemp) ? new("温度", "—", Icon: MetricIcon.Temperature) : new("温度", $"{s.GpuTemp:0}", "°C", ThermalColor(s.GpuTemp), Icon: MetricIcon.Temperature));
        return list;
    }

    private List<MetricField> BuildMemoryFields(MonitorSnapshot s)
    {
        var list = new List<MetricField>(2);
        if (Has(MonitorMetric.Memory))
        {
            if (double.IsNaN(s.MemPercent))
            {
                list.Add(new("内存", "—", Icon: MetricIcon.Memory));
            }
            else if (double.IsFinite(s.MemUsedGb) && double.IsFinite(s.MemTotalGb) && s.MemTotalGb > 0)
            {
                var totalFmt = s.MemTotalGb >= 9.95 ? $"{s.MemTotalGb:0}" : $"{s.MemTotalGb:0.0}";
                list.Add(new("内存", $"{s.MemUsedGb:0.0}/{totalFmt}", "G", Icon: MetricIcon.Memory, HeaderBadge: $"{s.MemPercent:0}%"));
            }
            else
            {
                list.Add(new("内存", $"{s.MemPercent:0}", "%", Icon: MetricIcon.Memory));
            }
        }
        if (Has(MonitorMetric.GpuVram))
            list.Add(double.IsNaN(s.GpuVram) ? new("显存", "—", Icon: MetricIcon.Vram) : new("显存", $"{s.GpuVram:0.##}", "GiB", Icon: MetricIcon.Vram));
        return list;
    }

    private List<MetricField> BuildBatteryFields(MonitorSnapshot s)
    {
        if (s.Charging)
        {
            var t = Theme;
            var chargeColor = t.IsMinimal ? (Color?)null : t.PositiveInk;
            var list = new List<MetricField>(2)
            {
                double.IsNaN(s.BatteryPower)
                    ? new("充电", "充电中", ValueColor: chargeColor, UseChineseValueFont: true, Icon: MetricIcon.Power)
                    : new("充电", $"{s.BatteryPower:0.0}", "W", ValueColor: chargeColor, Icon: MetricIcon.Power)
            };
            if (!double.IsNaN(s.BatteryMinutes) && s.BatteryMinutes > 0)
                list.Add(new("预计", FormatMinutes(s.BatteryMinutes), Icon: MetricIcon.Hourglass));
            return list;
        }
        if (s.OnAc)
            return [new("供电", "接电源", UseChineseValueFont: true, Icon: MetricIcon.AcPlug)];

        var powerField = double.IsNaN(s.BatteryPower) ? new MetricField("功耗", "—", Icon: MetricIcon.Power) : new MetricField("功耗", $"{s.BatteryPower:0.0}", "W", Icon: MetricIcon.Power);
        var etaField = double.IsNaN(s.BatteryMinutes) ? new MetricField("预计", "—", Icon: MetricIcon.Hourglass) : new MetricField("预计", FormatMinutes(s.BatteryMinutes), Icon: MetricIcon.Hourglass);
        return [powerField, etaField];
    }

    private static string FormatMinutes(double minutes) =>
        $"{(int)(minutes / 60)}h{(int)(minutes % 60):00}m";

    private static MetricField BuildTdpField()
    {
        var gamePl1 = PowerProfileService.ActiveGamePl1Override;
        if (gamePl1 > 0) return new("TDP", $"{gamePl1}", "W", Icon: MetricIcon.TdpLimit);
        var settings = SettingsService.Current;
        if (settings.CpuPowerTakeover && settings.CpuPowerPl1 > 0)
            return new("TDP", $"{settings.CpuPowerPl1}", "W", Icon: MetricIcon.TdpLimit);
        return new("TDP", "自动", UseChineseValueFont: true, Icon: MetricIcon.TdpLimit);
    }

    private static string BoostText()
    {
        var cpu = PerformanceService.CachedCpu;
        if (!cpu.BoostSupported) return "—";
        return cpu.BoostMode != 0 ? "开启" : "关闭";
    }

    private static string ClockText() => DateTime.Now.ToString("HH:mm:ss");

    private static Color MixColor(Color baseColor, Color tint, double amount)
    {
        var r = (int)Math.Round(baseColor.R * (1 - amount) + tint.R * amount);
        var g = (int)Math.Round(baseColor.G * (1 - amount) + tint.G * amount);
        var b = (int)Math.Round(baseColor.B * (1 - amount) + tint.B * amount);
        return Color.FromArgb(255, Math.Clamp(r, 0, 255), Math.Clamp(g, 0, 255), Math.Clamp(b, 0, 255));
    }

    // ---- 长按进入拖动 / 自动保存位置（鼠标 + 触屏双通道） ----

    private void AttachTouchHook()
    {
        if (_touchHookAttached) return;
        _touchHookAttached = true;
        TouchInputHook.Down += OnRawTouchDown;
        TouchInputHook.Move += OnRawTouchMove;
        TouchInputHook.Up += OnRawTouchUp;
        TouchInputHook.Cancelled += OnRawTouchCancelled;
        TouchInputHook.Start();
    }

    private void DetachTouchHook()
    {
        if (!_touchHookAttached) return;
        _touchHookAttached = false;
        TouchInputHook.Down -= OnRawTouchDown;
        TouchInputHook.Move -= OnRawTouchMove;
        TouchInputHook.Up -= OnRawTouchUp;
        TouchInputHook.Cancelled -= OnRawTouchCancelled;
        while (_touchQueue.TryDequeue(out _)) { }
    }

    private void OnRawTouchDown(int x, int y) => QueueTouch(TouchEventKind.Down, x, y);
    private void OnRawTouchMove(int x, int y) => QueueTouch(TouchEventKind.Move, x, y);
    private void OnRawTouchUp(int x, int y) => QueueTouch(TouchEventKind.Up, x, y);
    private void OnRawTouchCancelled() => QueueTouch(TouchEventKind.Cancel, 0, 0);

    private void QueueTouch(TouchEventKind kind, int x, int y)
    {
        var hwnd = _hwnd;
        if (hwnd == IntPtr.Zero) return;
        _touchQueue.Enqueue(new TouchEvent(kind, x, y));
        PostMessageW(hwnd, WM_APP_TOUCH, IntPtr.Zero, IntPtr.Zero);
    }

    private void DrainTouchEvents()
    {
        while (_touchQueue.TryDequeue(out var ev))
        {
            if (_hwnd == IntPtr.Zero || (!_visible && !_dragMode))
            {
                _touchDown = false;
                if (_holdFromTouch)
                {
                    _holdTracking = false;
                    _holdFromTouch = false;
                    _holdProgress = 0f;
                }
                continue;
            }

            var now = Environment.TickCount64;
            var pt = new POINT { X = ev.X, Y = ev.Y };

            switch (ev.Kind)
            {
                case TouchEventKind.Down:
                {
                    _touchDown = true;
                    _touchPt = pt;
                    _lastTouchTick = now;
                    var inside = IsPointInWindow(pt, pad: TouchHitPad);
                    if (!_dragMode)
                    {
                        if (inside)
                        {
                            _holdTracking = true;
                            _holdFromTouch = true;
                            _holdStartTick = now;
                            _holdStartPt = pt;
                            _holdProgress = 0f;
                            UpdateInteractionTimer();
                        }
                    }
                    else
                    {
                        if (inside)
                            StartActiveDrag(pt, now, captureMouse: false, fromTouch: true);
                        else
                            ExitDragMode(save: true, redraw: true);
                    }
                    break;
                }
                case TouchEventKind.Move:
                {
                    _touchPt = pt;
                    _lastTouchTick = now;
                    if (_dragMode && _isDragging && _dragFromTouch)
                    {
                        DragMoveTo(pt.X - _dragOffsetX, pt.Y - _dragOffsetY, now);
                    }
                    else if (!_dragMode && _holdTracking && _holdFromTouch)
                    {
                        if (Math.Abs(pt.X - _holdStartPt.X) > TouchLongPressMoveSlop
                            || Math.Abs(pt.Y - _holdStartPt.Y) > TouchLongPressMoveSlop
                            || !IsPointInWindow(pt, pad: TouchHitPad + 8))
                        {
                            _holdTracking = false;
                            _holdFromTouch = false;
                            UpdateInteractionTimer();
                            if (_holdProgress > 0f)
                            {
                                _holdProgress = 0f;
                                RedrawOverlay();
                            }
                        }
                    }
                    break;
                }
                case TouchEventKind.Up:
                case TouchEventKind.Cancel:
                {
                    _touchDown = false;
                    _lastTouchTick = now;
                    if (_holdTracking && _holdFromTouch)
                    {
                        _holdTracking = false;
                        _holdFromTouch = false;
                        UpdateInteractionTimer();
                        if (_holdProgress > 0f)
                        {
                            _holdProgress = 0f;
                            RedrawOverlay();
                        }
                    }
                    if (_dragMode && _isDragging && _dragFromTouch)
                        FinishActiveDrag(now);
                    break;
                }
            }
        }
    }

    private bool IsPointInWindow(POINT pt, int pad = 0)
    {
        lock (_renderGate)
        {
            var h = OuterHeight;
            return pt.X >= _x - pad && pt.X < _x + _width + pad
                && pt.Y >= _y - pad && pt.Y < _y + h + pad;
        }
    }

    private void RedrawOverlay()
    {
        if (_hwnd == IntPtr.Zero || !_visible) return;
        lock (_renderGate)
        {
            RenderLayeredCore();
        }
    }

    private void SetClickThrough(bool clickThrough)
    {
        if (_hwnd == IntPtr.Zero) return;
        try
        {
            var ex = GetWindowLongPtrW(_hwnd, GWL_EXSTYLE).ToInt64();
            ex = clickThrough ? (ex | WS_EX_TRANSPARENT) : (ex & ~WS_EX_TRANSPARENT);
            SetWindowLongPtrW(_hwnd, GWL_EXSTYLE, new IntPtr(ex));
            SetWindowPos(_hwnd, new IntPtr(-1), 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }
        catch { }
    }

    private void EnterDragMode(bool startDraggingImmediately, POINT cursorPt, bool fromTouch = false)
    {
        if (_hwnd == IntPtr.Zero) return;
        var now = Environment.TickCount64;
        _dragMode = true;
        _holdTracking = false;
        _holdFromTouch = false;
        _holdProgress = 0f;
        _lastDragActivityTick = now;
        _lastDragUiRedrawTick = now;
        _dragForegroundHwnd = GetForegroundWindow();

        lock (_renderGate)
        {
            _hasCustomPosition = true;
            _customX = _x;
            _customY = _y;
            CaptureCustomAnchorLocked(_x, _y);
        }

        UpdateInteractionTimer();
        SetClickThrough(false);
        if (!fromTouch && _sizeAllCursor != IntPtr.Zero) SetCursor(_sizeAllCursor);

        if (startDraggingImmediately)
            StartActiveDrag(cursorPt, now, captureMouse: false, fromTouch: fromTouch);

        RedrawOverlay();
    }

    private void StartActiveDrag(POINT cursorPt, long now, bool captureMouse, bool fromTouch = false)
    {
        lock (_renderGate)
        {
            _dragOffsetX = cursorPt.X - _x;
            _dragOffsetY = cursorPt.Y - _y;
            _hasCustomPosition = true;
            _customX = _x;
            _customY = _y;
        }
        _isDragging = true;
        _dragFromTouch = fromTouch;
        _lastDragActivityTick = now;
        _lastDragUiRedrawTick = now;
        if (captureMouse && !fromTouch && _hwnd != IntPtr.Zero)
            SetCapture(_hwnd);
        if (!fromTouch && _sizeAllCursor != IntPtr.Zero) SetCursor(_sizeAllCursor);
        RedrawOverlay();
    }

    private void DragMoveTo(int targetX, int targetY, long now)
    {
        int nx, ny;
        bool moved;
        lock (_renderGate)
        {
            (nx, ny) = ClampToBounds(targetX, targetY, _width, OuterHeight);
            moved = nx != _x || ny != _y;
            _x = nx;
            _y = ny;
            _hasCustomPosition = true;
            _customX = nx;
            _customY = ny;
            CaptureCustomAnchorLocked(nx, ny);
        }
        _lastDragActivityTick = now;
        if (moved && _hwnd != IntPtr.Zero)
            SetWindowPos(_hwnd, new IntPtr(-1), nx, ny, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
    }

    private void FinishActiveDrag(long now)
    {
        if (!_isDragging) return;
        _isDragging = false;
        _dragFromTouch = false;
        _nativeTouchPointerId = 0;
        if (_hwnd != IntPtr.Zero && GetCapture() == _hwnd)
            ReleaseCapture();
        _lastDragActivityTick = now;
        _lastDragUiRedrawTick = now;
        _dragForegroundHwnd = GetForegroundWindow();

        // 清除本轮按压遗留的 LSB 位，避免松手瞬间误触发“点了其他东西”
        var primaryVk = GetSystemMetrics(SM_SWAPBUTTON) != 0 ? VK_RBUTTON : VK_LBUTTON;
        var secondaryVk = primaryVk == VK_LBUTTON ? VK_RBUTTON : VK_LBUTTON;
        _prevPrimaryDown = (GetAsyncKeyState(primaryVk) & 0x8000) != 0;
        _prevSecondaryDown = (GetAsyncKeyState(secondaryVk) & 0x8000) != 0;
        _prevMiddleDown = (GetAsyncKeyState(VK_MBUTTON) & 0x8000) != 0;

        RedrawOverlay();
    }

    private void ExitDragMode(bool save, bool redraw)
    {
        if (!_dragMode) return;
        _dragMode = false;
        _isDragging = false;
        _dragFromTouch = false;
        _nativeTouchPointerId = 0;
        _holdTracking = false;
        _holdFromTouch = false;
        _holdProgress = 0f;

        if (_hwnd != IntPtr.Zero && GetCapture() == _hwnd)
            ReleaseCapture();

        SetClickThrough(true);
        UpdateInteractionTimer();

        int saveX, saveY;
        bool hasPos;
        lock (_renderGate)
        {
            hasPos = _hasCustomPosition;
            saveX = _customX;
            saveY = _customY;
            if (redraw && _hwnd != IntPtr.Zero && _visible)
                RenderLayeredCore();
        }

        if (save && hasPos)
            _onPositionSaved?.Invoke(saveX, saveY);
    }

    private void OnInteractionTimer()
    {
        if (_hwnd == IntPtr.Zero || (!_visible && !_dragMode))
        {
            _holdTracking = false;
            _holdFromTouch = false;
            _holdProgress = 0f;
            return;
        }

        var primaryVk = GetSystemMetrics(SM_SWAPBUTTON) != 0 ? VK_RBUTTON : VK_LBUTTON;
        var secondaryVk = primaryVk == VK_LBUTTON ? VK_RBUTTON : VK_LBUTTON;
        var pState = GetAsyncKeyState(primaryVk);
        var sState = GetAsyncKeyState(secondaryVk);
        var mState = GetAsyncKeyState(VK_MBUTTON);
        var pDown = (pState & 0x8000) != 0;
        var sDown = (sState & 0x8000) != 0;
        var mDown = (mState & 0x8000) != 0;
        var pPressed = (pDown && !_prevPrimaryDown) || ((pState & 0x0001) != 0 && !_prevPrimaryDown);
        var sPressed = (sDown && !_prevSecondaryDown) || ((sState & 0x0001) != 0 && !_prevSecondaryDown);
        var mPressed = (mDown && !_prevMiddleDown) || ((mState & 0x0001) != 0 && !_prevMiddleDown);
        _prevPrimaryDown = pDown;
        _prevSecondaryDown = sDown;
        _prevMiddleDown = mDown;

        var now = Environment.TickCount64;
        var touchActive = _touchDown || _nativeTouchPointerId != 0 || (now - _lastTouchTick < 300);

        if (!_dragMode)
        {
            // 触屏长按蓄力计时（通过 TouchInputHook 原始触控通道驱动，完全绕开点击穿透限制）
            if (_holdTracking && _holdFromTouch)
            {
                if (!_touchDown)
                {
                    _holdTracking = false;
                    _holdFromTouch = false;
                    UpdateInteractionTimer();
                    if (_holdProgress > 0f)
                    {
                        _holdProgress = 0f;
                        RedrawOverlay();
                    }
                    return;
                }

                var touchElapsed = now - _holdStartTick;
                if (touchElapsed >= TouchLongPressMs)
                {
                    EnterDragMode(startDraggingImmediately: true, _touchPt, fromTouch: true);
                }
                else if (touchElapsed >= LongPressFeedbackDelayMs)
                {
                    var progress = Math.Clamp((float)(touchElapsed - LongPressFeedbackDelayMs) / (TouchLongPressMs - LongPressFeedbackDelayMs), 0.05f, 1f);
                    if (Math.Abs(progress - _holdProgress) >= 0.06f)
                    {
                        _holdProgress = progress;
                        RedrawOverlay();
                    }
                }
                return;
            }

            // 触屏活动期间忽略系统合成的鼠标状态，避免重复触发
            if (touchActive) return;

            if (!GetCursorPos(out var pt)) return;
            var inside = IsPointInWindow(pt);

            if (!_holdTracking)
            {
                if (pPressed && inside)
                {
                    _holdTracking = true;
                    _holdFromTouch = false;
                    _holdStartTick = now;
                    _holdStartPt = pt;
                    _holdProgress = 0f;
                    UpdateInteractionTimer();
                }
                return;
            }

            if (!pDown || !inside
                || Math.Abs(pt.X - _holdStartPt.X) > LongPressMoveSlop
                || Math.Abs(pt.Y - _holdStartPt.Y) > LongPressMoveSlop)
            {
                _holdTracking = false;
                UpdateInteractionTimer();
                if (_holdProgress > 0f)
                {
                    _holdProgress = 0f;
                    RedrawOverlay();
                }
                return;
            }

            var elapsed = now - _holdStartTick;
            if (elapsed >= LongPressMs)
            {
                EnterDragMode(startDraggingImmediately: true, pt, fromTouch: false);
            }
            else if (elapsed >= LongPressFeedbackDelayMs)
            {
                var progress = Math.Clamp((float)(elapsed - LongPressFeedbackDelayMs) / (LongPressMs - LongPressFeedbackDelayMs), 0.05f, 1f);
                if (Math.Abs(progress - _holdProgress) >= 0.06f)
                {
                    _holdProgress = progress;
                    RedrawOverlay();
                }
            }
            return;
        }

        // ---- 拖动模式中 ----
        if (_isDragging)
        {
            if (_dragFromTouch)
            {
                // 触屏拖拽由 DrainTouchEvents / WM_POINTER 实时驱动；兜底防止驱动丢抬手包卡死
                if (!_touchDown && _nativeTouchPointerId == 0 && (now - _lastTouchTick >= 250))
                    FinishActiveDrag(now);
                return;
            }

            if (!pDown)
            {
                FinishActiveDrag(now);
            }
            else if (GetCursorPos(out var dragPt))
            {
                DragMoveTo(dragPt.X - _dragOffsetX, dragPt.Y - _dragOffsetY, now);
            }
            return;
        }

        if (!touchActive && GetCursorPos(out var mousePt))
        {
            var mouseInside = IsPointInWindow(mousePt);

            // 鼠标点了悬浮条之外的其他位置 -> 立即锁定并保存
            if ((pPressed || sPressed || mPressed) && !mouseInside)
            {
                ExitDragMode(save: true, redraw: true);
                return;
            }

            // 在拖动模式下再次用鼠标点击悬浮条内部 -> 兜底开启新一轮拖拽
            if (pPressed && mouseInside)
            {
                StartActiveDrag(mousePt, now, captureMouse: true, fromTouch: false);
                return;
            }
        }

        // 切走了前台窗口（点击任务栏 / 开始菜单 / 切换应用）-> 立即锁定并保存
        if (now - _lastTouchTick >= 180)
        {
            var fg = GetForegroundWindow();
            if (_dragForegroundHwnd != IntPtr.Zero && fg != IntPtr.Zero && fg != _dragForegroundHwnd)
            {
                ExitDragMode(save: true, redraw: true);
                return;
            }
        }

        // 5 秒无操作 -> 立即锁定并保存
        if (now - _lastDragActivityTick >= DragIdleSaveMs)
        {
            ExitDragMode(save: true, redraw: true);
            return;
        }

        // 平滑刷新顶部倒计时进度条
        if (now - _lastDragUiRedrawTick >= 100)
        {
            _lastDragUiRedrawTick = now;
            RedrawOverlay();
        }
    }

    private bool HandleNativePointerMessage(uint msg, IntPtr wParam)
    {
        if (!_dragMode) return false;
        var pointerId = (uint)(wParam.ToInt64() & 0xFFFF);
        var now = Environment.TickCount64;
        if (msg == WM_POINTERCAPTURECHANGED)
        {
            if (_nativeTouchPointerId == pointerId) _nativeTouchPointerId = 0;
            if (_isDragging && _dragFromTouch && !_touchDown) FinishActiveDrag(now);
            return true;
        }
        if (!GetPointerInfo(pointerId, out var info) || info.Type != PT_TOUCH) return false;
        _lastTouchTick = now;
        if (msg == WM_POINTERDOWN)
        {
            _nativeTouchPointerId = pointerId;
            if (!_isDragging)
                StartActiveDrag(info.Pixel, now, captureMouse: false, fromTouch: true);
            return true;
        }
        if (msg == WM_POINTERUPDATE)
        {
            if (_isDragging && _dragFromTouch && !_touchDown)
                DragMoveTo(info.Pixel.X - _dragOffsetX, info.Pixel.Y - _dragOffsetY, now);
            return true;
        }
        if (msg == WM_POINTERUP)
        {
            if (_nativeTouchPointerId == pointerId) _nativeTouchPointerId = 0;
            if (_isDragging && _dragFromTouch && !_touchDown)
                FinishActiveDrag(now);
            return true;
        }
        return false;
    }

    // ---- 窗口过程 ----

    private static IntPtr StaticWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (ActiveWindows.TryGetValue(hwnd, out var inst))
                return inst.WndProc(hwnd, msg, wParam, lParam);
            var creating = _creatingInstance;
            if (creating is not null)
                return creating.WndProc(hwnd, msg, wParam, lParam);
        }
        catch (Exception ex)
        {
            try { DebugLog.Write($"[监控浮层] WndProc 异常 msg=0x{msg:X}: {ex.Message}"); } catch { }
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_APP_REFRESH:
                ProcessRefresh();
                return IntPtr.Zero;
            case WM_APP_TOUCH:
                DrainTouchEvents();
                return IntPtr.Zero;
            case WM_PAINT:
                Paint();
                return IntPtr.Zero;
            case WM_ERASEBKGND:
                return new IntPtr(1);
            case WM_NCHITTEST:
                return new IntPtr(_dragMode ? HTCLIENT : HTTRANSPARENT); // 普通态穿透，拖动解锁态接管鼠标/触屏
            case WM_MOUSEACTIVATE:
                return new IntPtr(MA_NOACTIVATE); // 拖动时不抢占游戏或前台窗口焦点
            case WM_SETCURSOR:
                if (_dragMode && _sizeAllCursor != IntPtr.Zero)
                {
                    SetCursor(_sizeAllCursor);
                    return new IntPtr(1);
                }
                break;
            case WM_TIMER:
                if (wParam == new IntPtr(InteractionTimerId))
                {
                    OnInteractionTimer();
                    return IntPtr.Zero;
                }
                break;
            case WM_POINTERDOWN:
            case WM_POINTERUPDATE:
            case WM_POINTERUP:
            case WM_POINTERCAPTURECHANGED:
                if (HandleNativePointerMessage(msg, wParam))
                    return IntPtr.Zero;
                break;
            case WM_LBUTTONDOWN:
                if (_dragMode && !_touchDown && (Environment.TickCount64 - _lastTouchTick >= 300) && GetCursorPos(out var downPt))
                {
                    StartActiveDrag(downPt, Environment.TickCount64, captureMouse: true, fromTouch: false);
                    return IntPtr.Zero;
                }
                break;
            case WM_MOUSEMOVE:
                if (_dragMode && _isDragging && !_dragFromTouch && GetCursorPos(out var movePt))
                {
                    DragMoveTo(movePt.X - _dragOffsetX, movePt.Y - _dragOffsetY, Environment.TickCount64);
                    return IntPtr.Zero;
                }
                break;
            case WM_LBUTTONUP:
                if (_dragMode && _isDragging && !_dragFromTouch)
                {
                    FinishActiveDrag(Environment.TickCount64);
                    return IntPtr.Zero;
                }
                break;
            case WM_CAPTURECHANGED:
                if (_isDragging && !_dragFromTouch)
                    FinishActiveDrag(Environment.TickCount64);
                return IntPtr.Zero;
            case WM_DISPLAYCHANGE:
            case WM_DPICHANGED:
                lock (_renderGate)
                {
                    UpdateMetricsLocked();
                    CreateFontsUnlocked();
                    AdjustDynamicWidths(force: true);
                    FitToWorkArea(allowGrow: false);
                    PlaceWindowLocked();
                }
                return IntPtr.Zero;
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    // ---- P/Invoke ----

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate IntPtr CreateWindowInBandDelegate(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam, uint dwBand);

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int CX;
        public int CY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PAINTSTRUCT
    {
        public IntPtr hdc;
        public int fErase;
        public RECT rcPaint;
        public int fRestore;
        public int fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] rgbReserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(int exStyle, string className, string windowName, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int cmd);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dstDc, ref POINT dst, ref SIZE size,
        IntPtr srcDc, ref POINT src, uint colorKey, ref BLENDFUNCTION blend, uint flags);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointerInfo
    {
        public uint Type, Id, FrameId, Flags;
        public nint SourceDevice, TargetWindow;
        public POINT Pixel, Himetric, PixelRaw, HimetricRaw;
        public uint Time, HistoryCount;
        public int InputData;
        public uint KeyStates;
        public ulong PerformanceCount;
        public uint ButtonChangeType;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPointerInfo(uint pointerId, out PointerInfo pointerInfo);

    [DllImport("user32.dll")]
    private static extern IntPtr SetTimer(IntPtr hwnd, IntPtr id, uint elapse, IntPtr timerFunc);

    [DllImport("user32.dll")]
    private static extern bool KillTimer(IntPtr hwnd, IntPtr id);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr SetCapture(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetCapture();

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCursor(IntPtr hCursor);

    [DllImport("user32.dll")]
    private static extern IntPtr BeginPaint(IntPtr hwnd, out PAINTSTRUCT ps);

    [DllImport("user32.dll")]
    private static extern bool EndPaint(IntPtr hwnd, ref PAINTSTRUCT ps);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO bmi, uint usage,
        out IntPtr bits, IntPtr section, uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);
}
