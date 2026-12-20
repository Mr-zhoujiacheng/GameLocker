using System.Runtime.InteropServices;

namespace GameLocker.Services;

/// <summary>
/// XInput 按钮标志（低 16 位与 XINPUT_GAMEPAD.wButtons 一致；
/// 扳机为模拟量，超过阈值映射为自定义高位标志）。
/// 不依赖 Windows.Gaming.Input：unpackaged 应用无包标识时该 WinRT API 返回空集合。
/// </summary>
[Flags]
public enum GamepadButtons
{
    None = 0,
    DPadUp = 0x0001,
    DPadDown = 0x0002,
    DPadLeft = 0x0004,
    DPadRight = 0x0008,
    Menu = 0x0010,          // Start 键
    View = 0x0020,          // Back/Select 键
    LeftThumb = 0x0040,
    RightThumb = 0x0080,
    LeftShoulder = 0x0100,
    RightShoulder = 0x0200,
    Guide = 0x0400,         // 西瓜键
    A = 0x1000,
    B = 0x2000,
    X = 0x4000,
    Y = 0x8000,
    LeftTrigger = 0x10000,  // LT（模拟量阈值化）
    RightTrigger = 0x20000, // RT
    RightStickUp = 0x40000,   // 右摇杆向上（阈值化，供抽屉"自动隐藏"呼出用）
    RightStickDown = 0x80000, // 右摇杆向下
    RightStickLeft = 0x100000,  // 右摇杆向左（阈值化，供系统小组件切换面板项用）
    RightStickRight = 0x200000, // 右摇杆向右
    BackLeft = 0x400000,        // 左背键（ROG M2 / MSI M2 / GPD L4 / 一号本 M1 / 拯救者 Y1 / AYANEO LC / PC L4）
    BackRight = 0x800000,       // 右背键（ROG M1 / MSI M1 / GPD R4 / 一号本 M2 / 拯救者 Y3 / AYANEO RC / PC R4）
    BackLeft2 = 0x1000000,      // 左下背键（拯救者 Y2 / 精英手柄 L5）
    BackRight2 = 0x2000000,     // 右下背键（拯救者 M3 / 精英手柄 R5）
}

/// <summary>
/// 手柄轮询服务：通过 XInput 检测 4 个用户槽位，有连接时每 16ms 轮询，无连接时每 500ms 探测。
/// 除边沿按钮事件外，还检测"呼出组合键长按"（默认 LT+RT 1 秒）触发 SummonTriggered。
/// </summary>
public sealed class GamepadService : IDisposable
{
    private const int MaxUsers = 4;
    private const short StickDeadzone = 8000;
    /// <summary>摇杆方向释放阈值（迟滞）：方向保持到摇杆回落到此值以内才松开</summary>
    private const short StickReleaseDeadzone = 4000;
    /// <summary>松杆过冲保护窗口：回中/换向后的这段时间内出现的反向摇杆输入判为回弹并忽略</summary>
    private const long StickReversalGuardMs = 150;
    private const byte TriggerThreshold = 30;
    private const int ERROR_SUCCESS = 0;
    private const int ActivePollMs = 8;
    private const int ConnectedPollMs = 16;
    private const int IdlePollMs = 500;
    /// <summary>有手柄连接时，其他空槽只需每秒探测一次。</summary>
    private const long DisconnectedRescanMs = 1000;

    /// <summary>呼出组合键需持续按住的时长</summary>
    public const int SummonHoldMs = 1000;

    /// <summary>右摇杆上推呼出抽屉需持续按住的时长（短推防误触：配竖向角度与行程阈值）</summary>
    public const int DrawerSummonHoldMs = 150;
    /// <summary>右摇杆竖向呼出/收起抽屉的行程阈值（高于普通死区，避免轻碰或左右操作时斜推误触）</summary>
    private const short DrawerSummonThreshold = 22000;
    private const short DrawerCloseThreshold = 18000;

    private readonly object _timerGate = new();
    private Thread? _pollThread;
    private readonly ManualResetEventSlim _stopEvent = new(false);
    private readonly AutoResetEvent _wakeEvent = new(false);
    private bool _disposed;
    private GamepadButtons _last;
    private volatile GamepadButtons _current;
    private GamepadButtons _externalHeld;
    private GamepadButtons _polled;
    private readonly Queue<GamepadButtons> _pendingStates = new();
    private bool _dispatching;
    private readonly object _externalGate = new();
    private readonly Dictionary<GamepadButtons, long> _externalPulseVersion = [];
    private bool _hasGamepad;
    private readonly bool[] _slotConnected = new bool[MaxUsers];
    private readonly long[] _slotLastProbeMs = new long[MaxUsers];
    private long _comboStartMs;
    private bool _comboFired;
    private long _dockComboStartMs;
    private bool _dockComboFired;
    private long _libraryComboStartMs;
    private volatile GamepadButtons _librarySummonCombo;
    private long _fsStartMs;
    private bool _fsFired;
    private long _drawerHoldStartMs;
    private bool _drawerHoldFired;
    private static bool _useLegacyDll;

    /// <summary>按键是否派发给页面：窗口隐藏到托盘/被其他应用（正在玩的游戏）盖住时置 false。
    /// 此时仍继续轮询（呼出组合键、连接状态都依赖轮询），但不派发按键/方向/摇杆事件。</summary>
    private volatile bool _routingEnabled;

    // 方向键长按连发（按住先走一格，延迟后按间隔连续走）
    private const long RepeatInitialDelayMs = 280;
    private const long RepeatIntervalMs = 90;
    internal const GamepadButtons DirectionMask =
        GamepadButtons.DPadUp | GamepadButtons.DPadDown |
        GamepadButtons.DPadLeft | GamepadButtons.DPadRight;

    internal const GamepadButtons BackButtonMask =
        GamepadButtons.BackLeft | GamepadButtons.BackRight |
        GamepadButtons.BackLeft2 | GamepadButtons.BackRight2;

    internal static bool HasBackButton(GamepadButtons buttons) => (buttons & BackButtonMask) != GamepadButtons.None;

    internal static bool IsSingleBackButton(GamepadButtons button) =>
        button is GamepadButtons.BackLeft or GamepadButtons.BackRight
            or GamepadButtons.BackLeft2 or GamepadButtons.BackRight2;
    private GamepadButtons _heldDirs;
    private long _repeatNextMs;

    private readonly NavigationStickAxis[] _leftX = new NavigationStickAxis[MaxUsers];
    private readonly NavigationStickAxis[] _leftY = new NavigationStickAxis[MaxUsers];

    // 右摇杆上下迟滞状态（抽屉"自动隐藏"呼出/收起；与左摇杆同样走边沿触发，不参与方向键连发）
    private int _ryDir, _ryLastSign;
    private long _ryReleaseMs;

    // 右摇杆左右迟滞状态（系统小组件切换面板项；同样走边沿触发）
    private int _rxDir, _rxLastSign;
    private long _rxReleaseMs;

    /// <summary>按钮按下（边沿触发，含扳机/摇杆等全部键）</summary>
    public event Action<GamepadButtons>? ButtonPressed;
    /// <summary>按钮按下的边沿事件（不经 RoutingEnabled 门控：窗口隐藏到托盘、游戏在前台时手柄映射仍需生效）。
    /// 与 ButtonPressed 的区别：ButtonPressed 仅在按键派发给页面时触发，本事件始终触发（静态，供手柄映射服务订阅）。</summary>
    public static event Action<GamepadButtons>? ButtonDown;
    /// <summary>按钮松开的边沿事件（不经 RoutingEnabled 门控：参数为本次松开的按键与松开后的当前按键状态，供手柄映射释放长按输出）。</summary>
    public static event Action<GamepadButtons, GamepadButtons>? ButtonUp;
    /// <summary>手柄连接状态变化</summary>
    public event Action<bool>? ConnectionChanged;
    /// <summary>所有按键松开</summary>
    public event Action? AllReleased;
    /// <summary>呼出组合键长按达到 SummonHoldMs 触发（松开前只触发一次）</summary>
    public event Action? SummonTriggered;
    /// <summary>底栏呼出组合键长按达到 SummonHoldMs 触发（松开前只触发一次）</summary>
    public event Action? DockSummonTriggered;
    internal event Action? GameLibrarySummonTriggered;
    /// <summary>全屏组合键长按达到 SummonHoldMs 触发（松开前只触发一次）</summary>
    public event Action? FullscreenTriggered;
    /// <summary>右摇杆持续上推达到 DrawerSummonHoldMs 触发（松开前只触发一次）</summary>
    public event Action? DrawerSummonHeld;

    public bool HasGamepad => _hasGamepad;
    /// <summary>当前帧完整按键状态（供按键捕获等场景查询）</summary>
    public GamepadButtons Current => _current;

    /// <summary>手柄按键是否派发给页面（窗口可见且处于前台时为 true）。
    /// 从 false 恢复为 true 时重置方向连发计时：隐藏期间一直按住的方向不该在恢复瞬间被判成新按下而连发。</summary>
    public bool RoutingEnabled
    {
        get => _routingEnabled;
        set
        {
            if (_routingEnabled == value) return;
            _routingEnabled = value;
            if (value)
            {
                _heldDirs = _current & DirectionMask;
                _repeatNextMs = Environment.TickCount64 + RepeatInitialDelayMs;
                try { _wakeEvent.Set(); } catch { }
            }
        }
    }

    /// <summary>呼出组合键（默认 LT+RT 同时长按 1 秒，唤起启动器窗口）</summary>
    public GamepadButtons SummonCombo { get; set; } =
        GamepadButtons.LeftTrigger | GamepadButtons.RightTrigger;

    /// <summary>设置呼出组合键并复位长按计时</summary>
    public void SetSummonCombo(GamepadButtons combo)
    {
        SummonCombo = combo;
        _comboStartMs = 0;
        _comboFired = false;
    }

    /// <summary>底栏呼出组合键（默认 LS+RS 同时长按 1 秒，亮出底栏）</summary>
    public GamepadButtons DockSummonCombo { get; set; } =
        GamepadButtons.LeftThumb | GamepadButtons.RightThumb;

    /// <summary>设置底栏呼出组合键并复位长按计时</summary>
    public void SetDockSummonCombo(GamepadButtons combo)
    {
        DockSummonCombo = combo;
        _dockComboStartMs = 0;
        _dockComboFired = false;
    }

    internal void SetGameLibrarySummonCombo(GamepadButtons combo)
    {
        if (_librarySummonCombo == combo) return;
        _librarySummonCombo = combo;
        Interlocked.Exchange(ref _libraryComboStartMs, 0);
    }

    /// <summary>全屏组合键（默认 Start+Select 长按 1 秒切换全屏；实际值由设置页捕获后覆盖）</summary>
    public GamepadButtons FullscreenCombo { get; set; } =
        GamepadButtons.Menu | GamepadButtons.View;

    /// <summary>设置全屏组合键并复位长按计时</summary>
    public void SetFullscreenCombo(GamepadButtons combo)
    {
        FullscreenCombo = combo;
        _fsStartMs = 0;
        _fsFired = false;
    }

    public void Start()
    {
        lock (_timerGate)
        {
            if (_disposed || _pollThread is not null) return;
            _pollThread = new Thread(PollLoop)
            {
                IsBackground = true,
                Name = "GameLocker.GamepadPoll"
            };
            _pollThread.Start();
        }
    }

    private void PollLoop()
    {
        var handles = new WaitHandle[] { _stopEvent.WaitHandle, _wakeEvent };
        var boosted = false;
        while (!_stopEvent.IsSet)
        {
            try
            {
                var wantBoost = _routingEnabled && _hasGamepad;
                if (wantBoost != boosted)
                {
                    boosted = wantBoost;
                    try { Thread.CurrentThread.Priority = wantBoost ? ThreadPriority.AboveNormal : ThreadPriority.Normal; }
                    catch { }
                }
                Poll();
            }
            catch { }

            var waitMs = !_hasGamepad
                ? IdlePollMs
                : (_routingEnabled ? ActivePollMs : ConnectedPollMs);
            try
            {
                if (WaitHandle.WaitAny(handles, waitMs) == 0) break;
            }
            catch { break; }
        }
    }

    private void Poll()
    {
        GamepadButtons current = GamepadButtons.None;
        var any = false;
        var nowProbeMs = Environment.TickCount64;

        for (uint i = 0; i < MaxUsers; i++)
        {
            // 整体空闲时每轮探测所有槽位，有连接时只对其他空槽降频。
            if (_hasGamepad && !_slotConnected[i] && nowProbeMs - _slotLastProbeMs[i] < DisconnectedRescanMs) continue;
            _slotLastProbeMs[i] = nowProbeMs;
            if (GetState(i, out var state) != ERROR_SUCCESS)
            {
                _leftX[i] = default;
                _leftY[i] = default;
                _slotConnected[i] = false;
                continue;
            }
            _slotConnected[i] = true;
            any = true;

            var buttons = (GamepadButtons)state.Gamepad.Buttons;

            var gp = state.Gamepad;
            if (gp.LeftTrigger > TriggerThreshold) buttons |= GamepadButtons.LeftTrigger;
            if (gp.RightTrigger > TriggerThreshold) buttons |= GamepadButtons.RightTrigger;

            // 左摇杆 → 十字键方向（死区 + 迟滞 + 松杆过冲保护）
            var ly = _leftY[i].Read(gp.ThumbLY, nowProbeMs);
            if (ly > 0) buttons |= GamepadButtons.DPadUp;
            else if (ly < 0) buttons |= GamepadButtons.DPadDown;
            var lx = _leftX[i].Read(gp.ThumbLX, nowProbeMs);
            if (lx < 0) buttons |= GamepadButtons.DPadLeft;
            else if (lx > 0) buttons |= GamepadButtons.DPadRight;

            // 右摇杆上下 → 抽屉呼出/收起（要求明确竖向占优与大行程，避免左右切系统/性能项时斜推误触）
            var absRx = Math.Abs((int)gp.ThumbRX);
            var absRy = Math.Abs((int)gp.ThumbRY);
            var ry = ReadStickAxis(gp.ThumbRY, ref _ryDir, ref _ryLastSign, ref _ryReleaseMs);
            if (ry > 0 && gp.ThumbRY >= DrawerSummonThreshold && gp.ThumbRY * 2 >= absRx * 3)
                buttons |= GamepadButtons.RightStickUp;
            else if (ry < 0 && absRy >= DrawerCloseThreshold && absRy * 2 >= absRx * 3)
                buttons |= GamepadButtons.RightStickDown;

            // 右摇杆左右 → 系统小组件切换面板项（同样独立标志、边沿触发）
            var rx = ReadStickAxis(gp.ThumbRX, ref _rxDir, ref _rxLastSign, ref _rxReleaseMs);
            if (rx < 0) buttons |= GamepadButtons.RightStickLeft;
            else if (rx > 0) buttons |= GamepadButtons.RightStickRight;

            current |= buttons;
        }

        if (any != _hasGamepad)
        {
            _hasGamepad = any;
            ConnectionChanged?.Invoke(any);
        }

        // 合并来自掌机背键 HID / 物理校准键的外部按住态（支持背键单按及与 XInput 键组合）
        CommitState(current);
    }

    /// <summary>
    /// 外部输入通道（掌机背键 HID / 校准键盘键）写入某个背键的按下/抬起状态，立即触发边沿事件并同步到 Current。
    /// 即使当前未连接传统 XInput 控制器或轮询处于低频空闲态也能零延迟生效。
    /// </summary>
    internal void SetExternalButtonState(GamepadButtons button, bool down)
    {
        if (button != GamepadButtons.None) CommitState(null, button, down);
    }

    /// <summary>
    /// 脉冲型背键（如 ROG Ally 0xFF31 只上报按下包的 HID 事件）：立即触发按下并在短时后自动抬起，防止卡键。
    /// </summary>
    internal void PulseExternalButton(GamepadButtons button, int holdMs = 85)
    {
        if (button == GamepadButtons.None || _disposed) return;
        long ver;
        lock (_externalGate)
        {
            _externalPulseVersion.TryGetValue(button, out ver);
            _externalPulseVersion[button] = ++ver;
        }
        SetExternalButtonState(button, down: true);
        _ = Task.Delay(holdMs).ContinueWith(_ =>
        {
            CommitState(null, button, down: false, pulse: ver);
        });
    }

    // XInput 轮询、键盘钩子和 HID 可能同时到达。锁内合并状态，锁外按顺序派发，
    // 避免旧轮询覆盖刚按下的背键，或快速抬起时 ButtonUp 抢在 ButtonDown 前面。
    private void CommitState(GamepadButtons? polled, GamepadButtons button = 0, bool down = false, long? pulse = null)
    {
        lock (_externalGate)
        {
            if (_disposed) return;
            if (polled.HasValue) _polled = polled.Value;
            else
            {
                if (pulse.HasValue && (!_externalPulseVersion.TryGetValue(button, out var version) || version != pulse)) return;
                var next = down ? _externalHeld | button : _externalHeld & ~button;
                if (_externalHeld == next) return;
                _externalHeld = next;
            }
            _pendingStates.Enqueue(_polled | _externalHeld);
            if (_dispatching) return;
            _dispatching = true;
        }
        try
        {
            while (true)
            {
                GamepadButtons state;
                lock (_externalGate)
                {
                    if (!_pendingStates.TryDequeue(out state))
                    {
                        _dispatching = false;
                        return;
                    }
                }
                DispatchState(state);
            }
        }
        catch
        {
            lock (_externalGate) _dispatching = false;
            throw;
        }
    }

    private void DispatchState(GamepadButtons current)
    {
        GamepadButtons pressed, released;
        bool emitAllReleased;
        lock (_externalGate)
        {
            if (_disposed) return;
            var last = _last;
            _current = current;
            released = last & ~current;
            pressed = current & ~last;
            emitAllReleased = _routingEnabled && last != GamepadButtons.None && current == GamepadButtons.None;
            _last = current;
        }

        // 边沿松开先触发，确保同一帧换键时旧映射先干净抬起
        if (released != GamepadButtons.None)
            ButtonUp?.Invoke(released, current);

        // 边沿：本帧按下且上一帧未按下
        if (pressed != GamepadButtons.None)
        {
            ButtonDown?.Invoke(pressed); // 始终触发（手柄映射后台常驻）
            if (_routingEnabled) ButtonPressed?.Invoke(pressed);
        }

        // 方向键长按连发：按住持续超过起始延迟后，按固定间隔重复触发方向按下事件
        var heldDirs = current & DirectionMask;
        if (heldDirs != GamepadButtons.None)
        {
            var nowMs = Environment.TickCount64;
            if (heldDirs != _heldDirs)
            {
                // 方向变化/新按下：重置连发计时
                _heldDirs = heldDirs;
                _repeatNextMs = nowMs + RepeatInitialDelayMs;
            }
            else if (nowMs >= _repeatNextMs)
            {
                _repeatNextMs = nowMs + RepeatIntervalMs;
                if (_routingEnabled) ButtonPressed?.Invoke(heldDirs);
            }
        }
        else
        {
            _heldDirs = GamepadButtons.None;
        }

        if (emitAllReleased)
            AllReleased?.Invoke();

        var libraryCombo = _librarySummonCombo;
        if (libraryCombo != GamepadButtons.None && current == libraryCombo
            && !GameLibrarySummonSettings.GamepadConflict(libraryCombo, SummonCombo, DockSummonCombo, FullscreenCombo))
        {
            var now = Environment.TickCount64;
            var started = Interlocked.Read(ref _libraryComboStartMs);
            if (started == 0) Interlocked.CompareExchange(ref _libraryComboStartMs, now, 0);
            else if (started > 0 && now - started >= SummonHoldMs
                && Interlocked.CompareExchange(ref _libraryComboStartMs, -1, started) == started)
                GameLibrarySummonTriggered?.Invoke();
        }
        else Interlocked.Exchange(ref _libraryComboStartMs, 0);

        // 呼出组合键长按检测
        if (SummonCombo != GamepadButtons.None &&
            (current & SummonCombo) == SummonCombo)
        {
            var now = Environment.TickCount64;
            if (_comboStartMs == 0) _comboStartMs = now;
            else if (!_comboFired && now - _comboStartMs >= SummonHoldMs)
            {
                _comboFired = true;
                SummonTriggered?.Invoke();
            }
        }
        else
        {
            _comboStartMs = 0;
            _comboFired = false;
        }

        // 底栏呼出组合键长按检测（与启动器呼出键重合成同一个组合时，让启动器那边生效，避免一次长按开两样）
        if (DockSummonCombo != GamepadButtons.None && DockSummonCombo != SummonCombo &&
            (current & DockSummonCombo) == DockSummonCombo)
        {
            var now = Environment.TickCount64;
            if (_dockComboStartMs == 0) _dockComboStartMs = now;
            else if (!_dockComboFired && now - _dockComboStartMs >= SummonHoldMs)
            {
                _dockComboFired = true;
                DockSummonTriggered?.Invoke();
            }
        }
        else
        {
            _dockComboStartMs = 0;
            _dockComboFired = false;
        }

        // 全屏组合键长按检测
        if (FullscreenCombo != GamepadButtons.None &&
            (current & FullscreenCombo) == FullscreenCombo)
        {
            var now = Environment.TickCount64;
            if (_fsStartMs == 0) _fsStartMs = now;
            else if (!_fsFired && now - _fsStartMs >= SummonHoldMs)
            {
                _fsFired = true;
                FullscreenTriggered?.Invoke();
            }
        }
        else
        {
            _fsStartMs = 0;
            _fsFired = false;
        }

        // 右摇杆上推呼出抽屉：需明确竖向推满约 150ms，轻碰或左右斜推不会误触
        if (_routingEnabled && (current & GamepadButtons.RightStickUp) != 0)
        {
            var now = Environment.TickCount64;
            if (_drawerHoldStartMs == 0) _drawerHoldStartMs = now;
            else if (!_drawerHoldFired && now - _drawerHoldStartMs >= DrawerSummonHoldMs)
            {
                _drawerHoldFired = true;
                DrawerSummonHeld?.Invoke();
            }
        }
        else
        {
            _drawerHoldStartMs = 0;
            _drawerHoldFired = false;
        }
    }

    internal struct NavigationStickAxis
    {
        private const int FirmInputThreshold = 16000;
        private int _direction;
        private int _releasedDirection;
        private long _releasedAt;
        private int _pendingDirection;

        internal int Read(short value, long now)
        {
            var magnitude = Math.Abs((int)value);
            var sign = Math.Sign(value);
            if (_direction != 0)
            {
                if (sign == _direction && magnitude > StickReleaseDeadzone) return _direction;
                _releasedDirection = _direction;
                _releasedAt = now;
                _direction = 0;
            }

            if (magnitude <= StickDeadzone)
            {
                _pendingDirection = 0;
                return 0;
            }

            // 大幅反推立即生效。释放后的轻微反向输入连续采到两次才算有意移动。
            if (magnitude < FirmInputThreshold && sign == -_releasedDirection &&
                now - _releasedAt < StickReversalGuardMs && _pendingDirection != sign)
            {
                _pendingDirection = sign;
                return 0;
            }

            _pendingDirection = 0;
            return _direction = sign;
        }
    }

    /// <summary>右摇杆单轴 → 方向（+1 正侧 / -1 负侧 / 0 中位）。
    /// ① 迟滞：以 StickDeadzone 进入、StickReleaseDeadzone 退出，避免临界点抖动；
    /// ② 松杆过冲保护：刚松开（或刚换向）后 StickReversalGuardMs 内出现的反向输入判为回弹，丢弃并归零。
    /// 这是"往下摇一下光标下去又上来"的根因修复。</summary>
    private static int ReadStickAxis(short v, ref int dir, ref int lastSign, ref long releaseMs)
    {
        var now = Environment.TickCount64;
        var raw = v > StickDeadzone ? 1 : v < -StickDeadzone ? -1 : 0;

        if (raw == 0)
        {
            // 迟滞：仍在释放阈值之外则保持当前方向；回落到阈值内才算松开
            if (dir != 0 && Math.Abs((int)v) > StickReleaseDeadzone) return dir;
            if (dir != 0)
            {
                lastSign = dir;
                releaseMs = now;
            }
            dir = 0;
            return 0;
        }

        if (raw == dir) return dir;

        // 反向输入且刚松开/刚换向不久 → 松杆过冲：丢弃并让方向归零（同时停止连发）
        if (raw == -lastSign && now - releaseMs < StickReversalGuardMs)
        {
            dir = 0;
            return 0;
        }

        dir = raw;
        lastSign = raw;
        releaseMs = now;
        return dir;
    }

    public void Dispose()
    {
        GamepadButtons heldBeforeDispose;
        Thread? thread;
        lock (_timerGate)
        {
            if (_disposed) return;
            _disposed = true;
            thread = _pollThread;
            _pollThread = null;
        }
        try { _stopEvent.Set(); } catch { }
        try { _wakeEvent.Set(); } catch { }
        try { thread?.Join(200); } catch { }
        try { _stopEvent.Dispose(); } catch { }
        try { _wakeEvent.Dispose(); } catch { }
        lock (_externalGate)
        {
            _pendingStates.Clear();
            heldBeforeDispose = _current;
            _current = GamepadButtons.None;
            _last = GamepadButtons.None;
        }
        if (heldBeforeDispose != GamepadButtons.None)
            ButtonUp?.Invoke(heldBeforeDispose, GamepadButtons.None);
    }

    /// <summary>组合键的界面描述（如 "LT+RT" 或 "左背键 M1"）</summary>
    public static string Describe(GamepadButtons combo) => Describe(combo, GamepadBrandProfiles.ResolveActive());

    /// <summary>按指定掌机品牌生成按键描述（背键自动匹配各品牌命名，如 ROG M2/M1、MSI M2/M1、GPD L4/R4、拯救者 Y1/Y2/Y3/M3）</summary>
    internal static string Describe(GamepadButtons combo, GamepadDiagramBrand brand)
    {
        if (combo == GamepadButtons.None) return "未设置";
        var names = new (GamepadButtons Flag, string Name)[]
        {
            (GamepadButtons.LeftTrigger, "LT"), (GamepadButtons.RightTrigger, "RT"),
            (GamepadButtons.LeftShoulder, "LB"), (GamepadButtons.RightShoulder, "RB"),
            (GamepadButtons.BackLeft, GamepadBrandProfiles.BackButtonLongLabel(brand, GamepadButtons.BackLeft)),
            (GamepadButtons.BackRight, GamepadBrandProfiles.BackButtonLongLabel(brand, GamepadButtons.BackRight)),
            (GamepadButtons.BackLeft2, GamepadBrandProfiles.BackButtonLongLabel(brand, GamepadButtons.BackLeft2)),
            (GamepadButtons.BackRight2, GamepadBrandProfiles.BackButtonLongLabel(brand, GamepadButtons.BackRight2)),
            (GamepadButtons.A, "A"), (GamepadButtons.B, "B"),
            (GamepadButtons.X, "X"), (GamepadButtons.Y, "Y"),
            (GamepadButtons.Menu, "Start"), (GamepadButtons.View, "Select"),
            (GamepadButtons.Guide, "Guide"),
            (GamepadButtons.LeftThumb, "左摇杆"), (GamepadButtons.RightThumb, "右摇杆"),
            (GamepadButtons.RightStickUp, "右摇杆↑"), (GamepadButtons.RightStickDown, "右摇杆↓"),
            (GamepadButtons.RightStickLeft, "右摇杆←"), (GamepadButtons.RightStickRight, "右摇杆→"),
            (GamepadButtons.DPadUp, "十字键↑"), (GamepadButtons.DPadDown, "十字键↓"),
            (GamepadButtons.DPadLeft, "十字键←"), (GamepadButtons.DPadRight, "十字键→"),
        };
        var parts = new List<string>();
        foreach (var (flag, name) in names)
            if (combo.HasFlag(flag)) parts.Add(name);
        return parts.Count == 0 ? "未设置" : string.Join("+", parts);
    }

    // ---- XInput P/Invoke ----

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_GAMEPAD
    {
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short ThumbLX;
        public short ThumbLY;
        public short ThumbRX;
        public short ThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_STATE
    {
        public uint PacketNumber;
        public XINPUT_GAMEPAD Gamepad;
    }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern int XInputGetState14(uint user, out XINPUT_STATE state);

    [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
    private static extern int XInputGetState9(uint user, out XINPUT_STATE state);

    private static int GetState(uint user, out XINPUT_STATE state)
    {
        if (!_useLegacyDll)
        {
            try { return XInputGetState14(user, out state); }
            catch (DllNotFoundException) { _useLegacyDll = true; }
            catch (EntryPointNotFoundException) { _useLegacyDll = true; }
        }
        return XInputGetState9(user, out state);
    }
}
