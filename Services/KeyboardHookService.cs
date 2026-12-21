using System.Runtime.InteropServices;
using System.Text;

namespace GameLocker.Services;

/// <summary>
/// 全局低级键盘钩子（WH_KEYBOARD_LL）：监听"键盘呼出键"。
/// 命中（主键按下且修饰键精确匹配）时立即触发 <see cref="Triggered"/> 并吞掉该按键——无需长按。
/// 钩子必须挂在自己的消息循环线程上，故单独开后台线程安装。
/// 捕获键位期间用 <see cref="SetSuspended"/> 暂停判定，避免把正在捕获的按键吞掉。
///
/// 另外承担"替代 Windows 开始菜单"的键鼠接管（<see cref="StartMenuMode"/> = true 时生效）：
/// 吞掉 Win 键按下，抬起时触发 <see cref="StartMenuToggle"/>；按住 Win 又按其它键时
/// 补发一段带标记的 Win 按下，保证 Win+D / Win+E 等组合键仍然可用；
/// 另装 WH_MOUSE_LL 吞掉任务栏开始按钮的点击（按下与抬起都吞，避免开始菜单闪现）。
///
/// 触屏点击不在 WH_MOUSE_LL 的可控范围内（explorer 直接消费触摸，不提升为鼠标消息），
/// 故在开始按钮矩形上叠一个不可见覆盖窗（分层窗口 alpha=1：肉眼不可见但能接收输入，
/// alpha=0 则会被命中测试穿透），TOPMOST 压在任务栏之上，左键按下/抬起即触发 <see cref="StartMenuToggle"/>。
/// 覆盖窗随任务栏位置每秒刷新一次，并在每次前台变化时重新置顶（任务栏自身也是 TOPMOST）。
/// </summary>
public sealed class KeyboardHookService : IDisposable
{
    internal MsiCenterGuard CenterGuard { get; } = CreateCenterGuard();
    internal static MsiCenterGuard CreateCenterGuard() => new(IsCenterMainWindow, MinimizeCenter);

    internal HandheldOemGuard OemGuard { get; }
    public event Action? OemWindowSuppressed;
    public event Action? MsiClawLeftDetectedDuringCapture;
    public event Action? MsiClawRightDetectedDuringCapture;
    private long _lastGameBarKillMs;

    public KeyboardHookService()
    {
        OemGuard = new HandheldOemGuard(IsOemWindow, HandheldOemGuard.SuppressWindowNative,
            () => OemWindowSuppressed?.Invoke());
    }

    internal static void CheckCenterWindows(MsiCenterGuard guard, bool pressed, long now) =>
        guard.CheckWindows(GetForegroundWindow(), pressed, now, static visit =>
            EnumWindows((hwnd, _) => { visit(hwnd); return true; }, IntPtr.Zero));

    private static bool IsOemWindow(nint hwnd, bool includeGameBar, bool includeOsk)
    {
        if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || GetAncestor(hwnd, 2) != hwnd) return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid <= 4 || pid == Environment.ProcessId) return false;
        var path = ProcessImagePath(pid);
        string? hostedExe = null;
        if (Path.GetFileName(path).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            EnumChildWindows(hwnd, (child, _) =>
            {
                if (GetClassNameString(child) != "Windows.UI.Core.CoreWindow") return true;
                GetWindowThreadProcessId(child, out var childPid);
                if (childPid == pid || childPid <= 4) return true;
                hostedExe = ProcessImageName(childPid);
                return !HandheldOemGuard.IsOemProcess(hostedExe, includeGameBar, includeOsk);
            }, IntPtr.Zero);
        }
        return HandheldOemGuard.IsOemSurface(path, WindowText(hwnd), hostedExe, includeGameBar, includeOsk);
    }

    /// <summary>在掌机专用键或模拟热键触发时开启原厂叠加层屏蔽期（约 2.8 秒），并立即清扫已弹出的原厂面板。</summary>
    internal nint ArmOemGuard(nint foreground, bool includeGameBar = false, bool includeOsk = false)
    {
        var prior = OemGuard.Begin(foreground, Environment.TickCount64, includeGameBar, includeOsk);
        var cover = _cover;
        if (cover != IntPtr.Zero) PostMessage(cover, WM_APP_ARM_OEM_GUARD, IntPtr.Zero, IntPtr.Zero);
        return prior;
    }

    private static bool IsCenterMainWindow(nint hwnd)
    {
        if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || GetAncestor(hwnd, 2) != hwnd
            || GetClassNameString(hwnd) == "#32770") return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid <= 4 || pid == Environment.ProcessId) return false;
        var path = ProcessImagePath(pid);
        string? hostedExe = null;
        if (Path.GetFileName(path).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            EnumChildWindows(hwnd, (child, _) =>
            {
                if (GetClassNameString(child) != "Windows.UI.Core.CoreWindow") return true;
                GetWindowThreadProcessId(child, out var childPid);
                if (childPid == pid || childPid <= 4) return true;
                hostedExe = ProcessImageName(childPid);
                return !MsiCenterGuard.IsCenterProcess(hostedExe);
            }, IntPtr.Zero);
        }
        return MsiCenterGuard.IsCenterSurface(path, WindowText(hwnd), GetWindow(hwnd, 4) != 0, hostedExe);
    }

    private static bool MinimizeCenter(nint hwnd, bool retry)
    {
        // 首次不激活原厂窗口，仍可见时再用 SW_FORCEMINIMIZE。保留手动打开它的能力。
        var sent = ShowWindowAsync(hwnd, retry ? 11 : 7);
        DebugLog.Write($"[Claw 键] 收起 MSI Center M hwnd={hwnd} 重试={retry} 已发送={sent}");
        return sent;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hwnd, int command);

    private volatile KeyboardShortcuts _shortcuts = new(new(0x76, 0), default, default, default);

    internal void SetShortcuts(KeyboardShortcuts shortcuts)
    {
        _shortcuts = shortcuts;
        RefreshHotkeys();
    }

    internal void RefreshHotkeys()
    {
        var cover = _cover;
        if (cover != IntPtr.Zero) PostMessage(cover, WM_APP_REFRESH_HOTKEYS, IntPtr.Zero, IntPtr.Zero);
    }

    private volatile bool _startMenuMode;
    private volatile bool _suppressWinG;

    /// <summary>当绑定了 MSI Claw 右键或 Win+G 时，在底层吞掉 Win+G 并开启 Game Bar 屏蔽，避免系统 Game Bar 弹出。</summary>
    public bool SuppressWinG { get => _suppressWinG; set => _suppressWinG = value; }

    /// <summary>是否处于"替代 Windows 开始菜单"模式：接管 Win 键与任务栏开始按钮。
    /// 赋值会唤醒钩子线程刷新开始按钮覆盖窗（跨线程，故用 PostMessage 而非直接调用）</summary>
    public bool StartMenuMode
    {
        get => _startMenuMode;
        set
        {
            if (_startMenuMode == value) return;
            _startMenuMode = value;
            var cover = _cover;
            if (cover != IntPtr.Zero) PostMessage(cover, WM_APP_REFRESH_COVER, IntPtr.Zero, IntPtr.Zero);
        }
    }

    /// <summary>主窗口呼出键命中时触发（在钩子线程上，调用方需自行 marshal 到 UI 线程）</summary>
    public event Action? Triggered;

    /// <summary>游戏卡包呼出键命中时触发（在钩子线程上，调用方需自行 marshal 到 UI 线程）</summary>
    public event Action? LibraryTriggered;
    internal event Action? DockTriggered;
    internal event Action? FullscreenTriggered;

    /// <summary>系统 WM_HOTKEY 到达并授予本进程前台激活权时触发（即使触发本身被 RawKeyboard 去抖，也可供 UI 线程立即补抢焦点）</summary>
    public event Action? HotkeyForegroundGranted;

    /// <summary>校准为键盘信号的物理背键按下/松开状态变更（参数：背键标志，是否按下）</summary>
    internal event Action<GamepadButtons, bool>? BackButtonStateChanged;

    private volatile BackButtonInputService.KeyTrigger[] _backKeyTriggers = [];
    private volatile GamepadButtons _activeBackButtons;
    private readonly Dictionary<int, (GamepadButtons Button, bool Swallowed)> _heldBackKeys = [];
    private readonly Dictionary<(nint Device, int Vk), GamepadButtons> _rawHeldBackKeys = [];
    private readonly Dictionary<nint, string> _rawKeyDevices = [];

    private bool UseDeviceBackKeys => _activeBackButtons != 0 &&
        HandheldButtonService.DetectedBrand is "MSI Claw" or "ROG" or "GPD" or "AYANEO";

    /// <summary>
    /// 匹配校准后的键盘背键：允许游戏中同时按住 Shift/Ctrl/Alt 等修饰键时单键背键照常触发，
    /// 若存在带修饰键的精确规则则优先命中修饰键更多的那一条。
    /// </summary>
    private static bool TryMatchBackKeyTrigger(
        BackButtonInputService.KeyTrigger[] triggers,
        int vk,
        int mods,
        out BackButtonInputService.KeyTrigger matched)
    {
        matched = default;
        var bestScore = -1;
        foreach (var trig in triggers)
        {
            if (trig.Vk != vk) continue;
            if ((mods & trig.Mods) != trig.Mods) continue;
            var score = System.Numerics.BitOperations.PopCount((uint)trig.Mods);
            if (score > bestScore)
            {
                bestScore = score;
                matched = trig;
            }
        }
        return bestScore >= 0;
    }

    private void ReleaseRawBackKeys(nint device = default)
    {
        foreach (var key in _rawHeldBackKeys.Keys.Where(k => device == 0 || k.Device == device).ToArray())
        {
            if (_rawHeldBackKeys.Remove(key, out var button) && !_heldBackKeys.ContainsKey(key.Vk))
                BackButtonStateChanged?.Invoke(button, false);
        }
        if (device == 0) _rawKeyDevices.Clear();
        else _rawKeyDevices.Remove(device);
    }

    internal void SetBackButtonTriggers(BackButtonInputService.KeyTrigger[] triggers, GamepadButtons activeButtons)
    {
        _backKeyTriggers = triggers ?? [];
        if (_activeBackButtons != activeButtons)
            DebugLog.Write($"[背键] 机型={HandheldButtonService.DetectedBrand} 启用={activeButtons} 键盘校准数={_backKeyTriggers.Length}");
        _activeBackButtons = activeButtons;
        RefreshHotkeys();
    }

    /// <summary>开始菜单模式：Win 键单击 / 开始按钮被点击（在钩子线程上，调用方需自行 marshal 到 UI 线程）</summary>
    public event Action? StartMenuToggle;

    /// <summary>开始菜单模式：系统开始菜单被打开（开始按钮触屏点击等钩子抓不到的路径）。
    /// 触发前已阻断系统开始/搜索界面，调用方显示并激活启动器（在钩子线程上，需自行 marshal）</summary>
    public event Action? StartMenuOpened;

    private readonly object _blockTimerLock = new();
    private Timer? _blockTimer;
    private long _blockUntil;

    private volatile bool _suspended;
    private volatile bool _running;
    private readonly object _captureLock = new();
    private Action<int, int>? _captureCallback;
    private Action? _captureCancel;
    private Action<string>? _capturePreview;
    private bool _captureAllowStandaloneModifier;
    private bool _captureEscapeCancels = true;
    private bool _captureArmOemGuard = true;
    private int _captureMods;
    private int _captureSoloModVk;
    private int _captureSoloModMods;
    private readonly HashSet<int> _captureIgnoredHeldKeys = new();
    private int _lastLlCaptureVk;
    private bool _lastLlCaptureDown;
    private long _lastLlCaptureTick;
    private readonly HashSet<int> _suppressedKeys = new();
    private readonly HashSet<int> _rawDownMods = new();
    private bool _rawKeyboardRegistered;
    private readonly HashSet<ShortcutAction> _registered = [];
    private readonly long[] _lastTriggerMs = new long[KeyboardShortcuts.Actions.Length];
    private readonly HashSet<int> _rawHeldShortcuts = [];
    internal const int SingleKeyHoldThresholdMs = 320;
    private readonly Dictionary<int, (ShortcutAction Action, long DownTickMs)> _pendingSingleKeys = [];
    private readonly HashSet<int> _passedThroughSingleKeys = [];
    private readonly Dictionary<int, (ShortcutAction Action, long DownTickMs)> _rawPendingSingleKeys = [];
    private uint _threadId;
    private IntPtr _hook;
    private IntPtr _mouseHook;
    private IntPtr _winEvent;
    private IntPtr _winEventShow;
    private IntPtr _winEventCreate;
    private HOOKPROC? _proc;
    private HOOKPROC? _mouseProc;
    private WinEventProc? _winEventProc;
    private Thread? _thread;

    /// <summary>标记自己注入的事件（写入 dwExtraInfo），钩子据此放行，避免补发的 Win / Alt 键被自己吞掉</summary>
    internal static readonly IntPtr InjectMarker = WindowFocusService.InjectMarker;

    private readonly HashSet<int> _heldWinKeys = new();
    private readonly HashSet<int> _forwardedWinKeys = new();
    private bool _winCombo;           // 本次 Win 按住期间已用于组合键，不再触发开始菜单
    private bool _suppressStartClick; // 开始按钮按下已被吞，抬起也要一并吞掉

    private RECT _startBtnRect;       // 任务栏开始按钮的屏幕矩形（缓存）
    private uint _startBtnResolvedAt; // 上次解析该矩形的 TickCount（0=未解析）

    // ---- 开始按钮覆盖窗（触屏拦截）----
    private IntPtr _cover;            // 不可见（alpha=1）TOPMOST 覆盖窗，压住任务栏开始按钮
    private readonly string _coverClassName = $"GLStartCover_{Guid.NewGuid():N}";
    private WndProc? _coverProc;      // 窗口类存在期间保持同一个委托
    private bool _coverDown;          // 覆盖窗上左键已按下（抬起时触发切换）

    /// <summary>暂停/恢复判定（捕获键位期间暂停，避免钩子把用户正在按的键吞掉）</summary>
    public void SetSuspended(bool value) => _suspended = value;

    /// <summary>
    /// 进入全局底层按键录制模式：同时经 WH_KEYBOARD_LL 与 Raw Input（RIDEV_INPUTSINK）双通道捕获物理键盘键与掌机模拟热键
    /// （如 Win+Ctrl+O、Win+G、Ctrl+Alt+F17、F13-F24、常规键盘单键/组合键、独立 Shift/Ctrl/Alt 等），
    /// 录制时拦截该键防止系统、输入法或原厂软件抢先响应。
    /// </summary>
    internal void BeginCapture(
        Action<int, int> onCaptured,
        Action? onCancel = null,
        Action<string>? onPreview = null,
        bool allowStandaloneModifier = false,
        bool escapeCancels = true,
        bool armOemGuard = true)
    {
        lock (_captureLock)
        {
            _captureCallback = onCaptured;
            _captureCancel = onCancel;
            _capturePreview = onPreview;
            _captureAllowStandaloneModifier = allowStandaloneModifier;
            _captureEscapeCancels = escapeCancels;
            _captureArmOemGuard = armOemGuard;
            _captureMods = 0;
            _captureSoloModVk = 0;
            _captureSoloModMods = 0;
            _lastLlCaptureVk = 0;
            _lastLlCaptureTick = 0;
            _captureIgnoredHeldKeys.Clear();
            // 若用户刚用键盘 Enter / 空格 触发"录制"按钮，放开前忽略它的自动重复，避免直接误录成 Enter/空格。
            if (IsDown(0x0D)) _captureIgnoredHeldKeys.Add(0x0D);
            if (IsDown(0x20)) _captureIgnoredHeldKeys.Add(0x20);
        }
        RefreshHotkeys();
    }

    internal void EndCapture()
    {
        bool hadCapture;
        lock (_captureLock)
        {
            hadCapture = _captureCallback is not null;
            _captureCallback = null;
            _captureCancel = null;
            _capturePreview = null;
            _captureAllowStandaloneModifier = false;
            _captureEscapeCancels = true;
            _captureArmOemGuard = true;
            _captureMods = 0;
            _captureSoloModVk = 0;
            _captureSoloModMods = 0;
            _captureIgnoredHeldKeys.Clear();
            _lastLlCaptureVk = 0;
            _lastLlCaptureTick = 0;
        }
        if (hadCapture) RefreshHotkeys();
    }

    internal bool IsCapturingActive
    {
        get { lock (_captureLock) return _captureCallback is not null; }
    }

    private static string FormatCaptureModifierPreview(int mods, int soloModVk, int soloModMods, bool allowStandalone)
    {
        if (allowStandalone && soloModVk != 0)
        {
            return soloModMods != 0
                ? $"{KeySendService.Describe(soloModVk, soloModMods)}（松开即绑定，或继续按其它键组合）"
                : $"{KeySendService.VkName(soloModVk)}（松开即绑定 {KeySendService.VkName(soloModVk)}，或继续按其它键组合）";
        }
        var parts = new List<string>(4);
        if ((mods & KeySendService.ModCtrl) != 0) parts.Add("Ctrl");
        if ((mods & KeySendService.ModShift) != 0) parts.Add("Shift");
        if ((mods & KeySendService.ModAlt) != 0) parts.Add("Alt");
        if ((mods & KeySendService.ModWin) != 0) parts.Add("Win");
        return parts.Count > 0 ? string.Join("+", parts) + " + …" : "";
    }

    /// <summary>
    /// 统一处理录制态键盘事件（由 WH_KEYBOARD_LL 与 Raw Input 共用，带去重保护）。
    /// 返回 true 表示当前处于录制态且已处理该事件；swallow 指示底层钩子是否应吞掉该按键。
    /// </summary>
    internal bool TryHandleCaptureKey(
        int rawVk,
        uint scanCode,
        bool isExtended,
        bool isDown,
        bool fromRawInput,
        out bool swallow,
        Func<int>? currentModsProvider = null,
        long? nowTickMs = null)
    {
        swallow = false;
        var now = nowTickMs ?? Environment.TickCount64;

        Action<int, int>? commitCallback = null;
        Action? cancelCallback = null;
        Action<string>? previewCallback = null;
        string? previewText = null;
        var commitVk = 0;
        var commitMods = 0;
        var shouldArmOem = false;
        var shouldSendWinMask = false;
        var shouldRefreshHotkeys = false;

        lock (_captureLock)
        {
            if (_captureCallback is null) return false;

            // 微星 Claw 8 AI+ 的左右专用键在 EC 层常伴随虚拟键 0xFF（未映射 OEM 键），
            // 录制时跳过无修饰的 0xFF，交由 WMI（0x29/0x58）或原厂窗口识别为精确的 msi:claw-left / msi:claw-right。
            if (!fromRawInput && rawVk == 0xFF && MsiClawButton.Supported)
            {
                var heldMods = _captureMods | (currentModsProvider?.Invoke() ?? CurrentMods());
                if (heldMods == 0)
                {
                    if (isDown) _suppressedKeys.Add(rawVk);
                    swallow = true;
                    return true;
                }
            }

            if (!KeySendService.TryResolveCaptureKey(rawVk, scanCode, isExtended, out var vk, out var extraMods))
            {
                swallow = !fromRawInput && isDown && rawVk == 0xE7;
                return true;
            }

            var dedupVk = KeySendService.IsModifier(vk) ? KeySendService.NormalizeStandaloneModifierVk(vk) : vk;
            if (fromRawInput)
            {
                // 同一次按键若已由 WH_KEYBOARD_LL 处理，则跳过紧随其后的 Raw Input，避免重复触发。
                if (_lastLlCaptureVk == dedupVk && _lastLlCaptureDown == isDown && now - _lastLlCaptureTick < 80)
                    return true;
            }
            else
            {
                _lastLlCaptureVk = dedupVk;
                _lastLlCaptureDown = isDown;
                _lastLlCaptureTick = now;
            }

            if (_captureIgnoredHeldKeys.Contains(vk))
            {
                if (!isDown) _captureIgnoredHeldKeys.Remove(vk);
                swallow = !fromRawInput;
                return true;
            }

            var modFlag = KeySendService.ModFlag(vk);
            if (modFlag != 0)
            {
                if (isDown)
                {
                    _captureMods |= modFlag;
                    if (_captureAllowStandaloneModifier)
                    {
                        var normMod = KeySendService.NormalizeStandaloneModifierVk(vk);
                        _captureSoloModVk = normMod;
                        _captureSoloModMods = _captureMods & ~KeySendService.ModFlag(normMod);
                    }
                    previewCallback = _capturePreview;
                    previewText = FormatCaptureModifierPreview(_captureMods, _captureSoloModVk, _captureSoloModMods, _captureAllowStandaloneModifier);
                }
                else
                {
                    _captureMods &= ~modFlag;
                    if (_captureAllowStandaloneModifier && _captureSoloModVk != 0 && _captureMods == 0)
                    {
                        commitCallback = _captureCallback;
                        commitVk = _captureSoloModVk;
                        commitMods = _captureSoloModMods;
                        shouldArmOem = _captureArmOemGuard;
                        _captureCallback = null;
                        _captureCancel = null;
                        _capturePreview = null;
                        _captureMods = 0;
                        _captureSoloModVk = 0;
                        _captureSoloModMods = 0;
                        _captureIgnoredHeldKeys.Clear();
                        shouldRefreshHotkeys = true;
                    }
                    else
                    {
                        previewCallback = _capturePreview;
                        previewText = FormatCaptureModifierPreview(_captureMods, _captureSoloModVk, _captureSoloModMods, _captureAllowStandaloneModifier);
                    }
                }

                if (!fromRawInput && vk is VK_LWIN or VK_RWIN)
                {
                    if (isDown) _suppressedKeys.Add(vk);
                    swallow = true;
                }
                else if (!fromRawInput && _captureAllowStandaloneModifier && vk is 0x12 or 0xA4 or 0xA5)
                {
                    // 游戏映射录制独立 Alt 时吞掉系统菜单激活，避免 Alt 抬起把焦点带走。
                    if (isDown) _suppressedKeys.Add(vk);
                    swallow = true;
                }
            }
            else if (isDown)
            {
                if (!fromRawInput) _suppressedKeys.Add(rawVk);
                swallow = !fromRawInput;

                if (vk == 0x1B && _captureEscapeCancels)
                {
                    cancelCallback = _captureCancel;
                    _captureCallback = null;
                    _captureCancel = null;
                    _capturePreview = null;
                    _captureMods = 0;
                    _captureSoloModVk = 0;
                    _captureSoloModMods = 0;
                    _captureIgnoredHeldKeys.Clear();
                    shouldRefreshHotkeys = true;
                }
                else
                {
                    var mods = _captureMods | (currentModsProvider?.Invoke() ?? CurrentMods()) | extraMods;
                    mods &= ~KeySendService.ModFlag(vk);
                    commitCallback = _captureCallback;
                    commitVk = vk;
                    commitMods = mods;
                    shouldArmOem = _captureArmOemGuard;
                    shouldSendWinMask = !fromRawInput && (mods & KeySendService.ModWin) != 0;
                    _captureCallback = null;
                    _captureCancel = null;
                    _capturePreview = null;
                    _captureMods = 0;
                    _captureSoloModVk = 0;
                    _captureSoloModMods = 0;
                    _captureIgnoredHeldKeys.Clear();
                    shouldRefreshHotkeys = true;
                }
            }
            else
            {
                swallow = !fromRawInput;
            }
        }

        if (shouldRefreshHotkeys) RefreshHotkeys();
        if (shouldSendWinMask) KeySendService.SendKeyOnly(0xFC, up: false, InjectMarker);
        if (cancelCallback is not null)
        {
            cancelCallback();
            return true;
        }
        if (commitCallback is not null)
        {
            if (shouldArmOem) ArmOemGuardForHotkey(commitVk, commitMods);
            commitCallback(commitVk, commitMods);
            return true;
        }
        if (previewCallback is not null && previewText is not null)
            previewCallback(previewText);
        return true;
    }

    public void Start()
    {
        if (_thread?.IsAlive == true) return;
        _running = true;
        _thread = new Thread(ThreadProc) { IsBackground = true, Name = "GameLocker.KeyHook" };
        _thread.Start();
    }

    public void Dispose()
    {
        _startMenuMode = false;
        _running = false;
        // 等清理完成再允许主窗口退出，避免后台线程尚未卸载就结束进程。
        if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        var thread = _thread;
        if (thread != null && thread != Thread.CurrentThread && !thread.Join(3000))
            DebugLog.Write("输入接管释放等待超时");
    }

    private void ThreadProc()
    {
        try
        {
            // 先创建消息队列，再公布线程 ID，确保退出消息不会因队列尚不存在而丢失。
            PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
            _threadId = GetCurrentThreadId();
            RunHookLoop();
        }
        catch (Exception ex)
        {
            DebugLog.Write($"输入接管线程异常: {ex}");
        }
        finally
        {
            _running = false;
            CleanupHooks();
        }
    }

    private void RunHookLoop()
    {
        _proc = HookCallback; // 保持委托存活，避免被 GC 回收导致回调跳飞
        // 开机自启时本进程可能早于资源管理器/任务栏就绪，钩子偶尔装不上。
        // 失败不要直接退出（否则开机后 Win 键、开始按钮、边缘手势的接管全部失效），改为持续重试。
        while (_running && (_hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0)) == IntPtr.Zero)
        {
            DebugLog.Write("键盘钩子安装失败，2 秒后重试");
            Thread.Sleep(2000);
        }
        if (!_running) return;
        // 鼠标钩子（开始按钮拦截）失败不影响键盘功能
        _mouseProc = MouseCallback;
        _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, GetModuleHandle(null), 0);
        // 前台变化监听 + 窗口显示监听：触屏点开始按钮不会产生鼠标钩子消息（explorer 自己处理触摸），
        // 监听系统开始/搜索窗口，创建及显示时主动阻断，避免原生菜单闪现。
        _winEventProc = WinEventCallback;
        _winEvent = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero,
            _winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        _winEventShow = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero,
            _winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        _winEventCreate = SetWinEventHook(EVENT_OBJECT_CREATE, EVENT_OBJECT_CREATE, IntPtr.Zero,
            _winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        CreateCover();
        DebugLog.Write($"输入接管已就绪：键盘钩子={_hook != IntPtr.Zero} 鼠标钩子={_mouseHook != IntPtr.Zero} " +
                       $"前台监听={_winEvent != IntPtr.Zero} 显示监听={_winEventShow != IntPtr.Zero} " +
                       $"创建监听={_winEventCreate != IntPtr.Zero} 覆盖窗={_cover != IntPtr.Zero}");
        // 版本校验用：掌机日志里能看到实际运行的构建时间，避免"装的是旧版"却查不到
        try
        {
            var exePath = Environment.ProcessPath ?? "";
            DebugLog.Write($"开始菜单接管：模式={_startMenuMode} 程序={exePath} " +
                           $"构建={File.GetLastWriteTime(exePath):yyyy-MM-dd HH:mm:ss}");
        }
        catch { /* 读不到文件时间不影响接管 */ }

        while (_running && GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
    }

    private void CleanupHooks()
    {
        Timer? blockTimer;
        lock (_blockTimerLock)
        {
            blockTimer = _blockTimer;
            _blockTimer = null;
            Interlocked.Exchange(ref _blockUntil, 0);
        }
        blockTimer?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        foreach (var winKey in _forwardedWinKeys)
            KeySendService.SendKeyOnly(winKey, up: true, InjectMarker);
        _forwardedWinKeys.Clear();
        _heldWinKeys.Clear();
        _winCombo = false;
        _suppressedKeys.Clear();
        _suppressStartClick = false;
        if (_coverDown)
        {
            _coverDown = false;
            ReleaseCapture();
        }
        if (_cover != IntPtr.Zero)
        {
            UnregisterShortcuts();
            UnregisterRawKeyboard();
            KillTimer(_cover, (uint)OemSweepTimerId);
            DestroyWindow(_cover);
            _cover = IntPtr.Zero;
        }
        UnregisterClass(_coverClassName, GetModuleHandle(null));
        if (_winEvent != IntPtr.Zero)
        {
            UnhookWinEvent(_winEvent);
            _winEvent = IntPtr.Zero;
        }
        if (_winEventShow != IntPtr.Zero)
        {
            UnhookWinEvent(_winEventShow);
            _winEventShow = IntPtr.Zero;
        }
        if (_winEventCreate != IntPtr.Zero)
        {
            UnhookWinEvent(_winEventCreate);
            _winEventCreate = IntPtr.Zero;
        }
        if (_mouseHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
        _threadId = 0;
        DebugLog.Write("输入接管已释放：覆盖窗已销毁，键鼠钩子和窗口监听已卸载");
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _running)
        {
            var msg = (int)wParam;
            var isDown = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
            var isUp = msg is WM_KEYUP or WM_SYSKEYUP;
            if (isDown || isUp)
            {
                var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                var vk = (int)data.vkCode;
                var injected = data.dwExtraInfo == InjectMarker;

                // 自己补发的 Win 事件直接放行，不能当成物理按键再次处理。
                if (injected) return CallNextHookEx(_hook, nCode, wParam, lParam);

                // 录制或暂停判定期间也要释放先前已按下的背键与单键长按状态，防止卡键。
                if (isUp && _heldBackKeys.Remove(vk, out var heldBack))
                {
                    BackButtonStateChanged?.Invoke(heldBack.Button, false);
                    if (heldBack.Swallowed) return (IntPtr)1;
                }
                if (isUp && TryHandleHookSingleKey(vk, 0, isDown: false, Environment.TickCount64, out var singleUpSwallow,
                        stopHoldTimer: StopSingleKeyHoldTimer))
                {
                    return singleUpSwallow ? (IntPtr)1 : CallNextHookEx(_hook, nCode, wParam, lParam);
                }
                if (isUp ? _suppressedKeys.Remove(vk) : _suppressedKeys.Contains(vk))
                {
                    // 录制时 Win / Alt 等抬起也会被拦截，若处于录制态仍需把修饰键松开同步给录制状态机。
                    if (isUp && KeySendService.IsModifier(vk) && IsCapturingActive)
                    {
                        var isExtSup = (data.flags & 0x01) != 0;
                        TryHandleCaptureKey(vk, data.scanCode, isExtSup, isDown: false, fromRawInput: false, out _);
                    }
                    else if (isUp && vk is VK_LWIN or VK_RWIN)
                        lock (_captureLock) _captureMods &= ~KeySendService.ModWin;
                    return (IntPtr)1;
                }

                // 全局按键录制模式：直接抓取键盘键、组合键与掌机模拟热键（含 Win+Ctrl+O / Win+G / F13-F24 / LaunchApp 等）并吞掉，避免系统/输入法抢先响应。
                if (IsCapturingActive)
                {
                    var isExtended = (data.flags & 0x01) != 0;
                    if (TryHandleCaptureKey(vk, data.scanCode, isExtended, isDown, fromRawInput: false, out var swallow))
                        return swallow ? (IntPtr)1 : CallNextHookEx(_hook, nCode, wParam, lParam);
                }

                if (_suspended) return CallNextHookEx(_hook, nCode, wParam, lParam);

                // 优先匹配快捷键，避免 Win 组合键被开始菜单或背键映射抢走。
                var currentMods = CurrentMods();
                if (isDown && TryHandleHookSingleKey(vk, currentMods, isDown: true, Environment.TickCount64, out var singleDownSwallow,
                        startHoldTimer: StartSingleKeyHoldTimer,
                        stopHoldTimer: StopSingleKeyHoldTimer))
                {
                    return singleDownSwallow ? (IntPtr)1 : CallNextHookEx(_hook, nCode, wParam, lParam);
                }
                if (isDown && currentMods != 0 && _shortcuts.Match(new(vk, currentMods)) is { } action)
                {
                    _suppressedKeys.Add(vk);
                    if (_heldWinKeys.Count > 0) _winCombo = true;
                    else if ((currentMods & KeySendService.ModWin) != 0) KeySendService.SendKeyOnly(0xFC, up: false, InjectMarker);
                    FireShortcut(action, "WH_KEYBOARD_LL");
                    return (IntPtr)1;
                }
                var backTriggers = _backKeyTriggers;
                if (isDown && backTriggers.Length > 0 && TryMatchBackKeyTrigger(backTriggers, vk, currentMods, out var trig))
                {
                    var swallow = (_activeBackButtons & trig.Button) != 0;
                    if (!_heldBackKeys.ContainsKey(vk))
                    {
                        _heldBackKeys[vk] = (trig.Button, swallow);
                        BackButtonStateChanged?.Invoke(trig.Button, true);
                    }
                    if (swallow) return (IntPtr)1;
                }
                if (isDown && UseDeviceBackKeys)
                {
                    var brand = HandheldButtonService.DetectedBrand;
                    var hookPhysical = HandheldBackReports.FromKeyboardHook(brand, HandheldButtonService.Model, vk, currentMods);
                    var hookButton = BackButtonInputService.AllowAutomatic(hookPhysical, SettingsService.Current.BackButtonSignals);
                    if ((hookButton & _activeBackButtons) != 0)
                    {
                        HandheldBackTakeoverService.NotifyNativeBackInput(brand);
                        if (!_heldBackKeys.ContainsKey(vk))
                        {
                            _heldBackKeys[vk] = (hookButton, true);
                            BackButtonStateChanged?.Invoke(hookButton, true);
                        }
                        return (IntPtr)1;
                    }
                }
                if (isDown && _suppressWinG && vk == 0x47 && currentMods == KeySendService.ModWin)
                {
                    _suppressedKeys.Add(vk);
                    if (_heldWinKeys.Count > 0) _winCombo = true;
                    else KeySendService.SendKeyOnly(0xFC, up: false, InjectMarker);
                    ArmOemGuard(GetForegroundWindow(), includeGameBar: true);
                    return (IntPtr)1;
                }

                if ((StartMenuMode || _heldWinKeys.Contains(vk)) && (vk == VK_LWIN || vk == VK_RWIN))
                {
                    if (isDown)
                    {
                        if (_heldWinKeys.Count == 0) _winCombo = false;
                        _heldWinKeys.Add(vk); // 自动重复不能重置组合键状态
                        return (IntPtr)1;
                    }
                    if (!_heldWinKeys.Remove(vk))
                        return CallNextHookEx(_hook, nCode, wParam, lParam);
                    var forwarded = _forwardedWinKeys.Remove(vk);
                    if (_heldWinKeys.Count == 0 && !_winCombo && StartMenuMode)
                        StartMenuToggle?.Invoke();
                    // 仅放行确实补发过的同侧 Win 抬起。
                    return forwarded ? CallNextHookEx(_hook, nCode, wParam, lParam) : (IntPtr)1;
                }
                if (StartMenuMode && _heldWinKeys.Count > 0 && isDown)
                {
                    _winCombo = true;
                    foreach (var winKey in _heldWinKeys)
                    {
                        if (_forwardedWinKeys.Add(winKey))
                            KeySendService.SendKeyOnly(winKey, up: false, InjectMarker);
                    }
                }
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    /// <summary>创建开始按钮覆盖窗（隐藏，由 <see cref="ApplyCover"/> 按模式显隐与定位）</summary>
    private void CreateCover()
    {
        _coverProc ??= CoverWndProc;
        var hInst = GetModuleHandle(null);
        var cls = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_coverProc),
            hInstance = hInst,
            lpszClassName = _coverClassName
        };
        if (RegisterClassEx(ref cls) == 0)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

        var h = CreateWindowEx(
            WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST,
            _coverClassName, "", WS_POPUP,
            0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);
        if (h == IntPtr.Zero) return;
        // alpha=1：肉眼不可见，但命中测试仍返回本窗口（alpha=0 会被穿透，点击直达任务栏）
        SetLayeredWindowAttributes(h, 0, 1, LWA_ALPHA);
        _cover = h;
        ApplyCover();
        ApplyHotkeysAndRawKeyboard();
    }

    private bool FireShortcut(ShortcutAction action, string source)
    {
        if (_suspended) return false;
        lock (_captureLock)
            if (_captureCallback is not null) return false;
        var shortcut = _shortcuts[action];
        if (shortcut.Key == 0) return false;
        // 三种输入通道都在钩子线程汇合，同一次按下只派发一次。
        var now = Environment.TickCount64;
        ref var last = ref _lastTriggerMs[(int)action];
        if (last != 0 && now - last < 220) return false;
        last = now;
        ArmOemGuardForHotkey(shortcut.Key, shortcut.Mods);
        DebugLog.Write($"[呼出键] {action} source={source} vk=0x{shortcut.Key:X2} mods={shortcut.Mods}");
        switch (action)
        {
            case ShortcutAction.Launcher: Triggered?.Invoke(); break;
            case ShortcutAction.Library: LibraryTriggered?.Invoke(); break;
            case ShortcutAction.Dock: DockTriggered?.Invoke(); break;
            case ShortcutAction.Fullscreen: FullscreenTriggered?.Invoke(); break;
        }
        return true;
    }

    private void ClearPendingSingleKeys()
    {
        if (_cover != IntPtr.Zero)
        {
            foreach (var action in KeyboardShortcuts.Actions)
                KillTimer(_cover, SingleKeyHoldTimerBase + (uint)action);
        }
        _pendingSingleKeys.Clear();
        _passedThroughSingleKeys.Clear();
        _rawPendingSingleKeys.Clear();
    }

    private void StartSingleKeyHoldTimer(ShortcutAction action)
    {
        if (_cover != IntPtr.Zero)
            SetTimer(_cover, SingleKeyHoldTimerBase + (uint)action, SingleKeyHoldThresholdMs, IntPtr.Zero);
    }

    private void StopSingleKeyHoldTimer(ShortcutAction action)
    {
        if (_cover != IntPtr.Zero)
            KillTimer(_cover, SingleKeyHoldTimerBase + (uint)action);
    }

    internal bool TryHandleHookSingleKey(
        int vk,
        int currentMods,
        bool isDown,
        long nowMs,
        out bool swallow,
        Action<ShortcutAction, string>? fire = null,
        Action<ShortcutAction>? startHoldTimer = null,
        Action<ShortcutAction>? stopHoldTimer = null,
        Action<int>? injectKeyDown = null)
    {
        if (!isDown)
        {
            _rawPendingSingleKeys.Remove(vk);
            if (_passedThroughSingleKeys.Remove(vk))
            {
                swallow = false;
                return true;
            }
            if (_pendingSingleKeys.Remove(vk, out var pending))
            {
                stopHoldTimer?.Invoke(pending.Action);
                swallow = true;
                if (nowMs - pending.DownTickMs < SingleKeyHoldThresholdMs)
                    (fire ?? ((a, s) => FireShortcut(a, s)))(pending.Action, "WH_KEYBOARD_LL");
                return true;
            }
            swallow = false;
            return false;
        }

        if (_passedThroughSingleKeys.Contains(vk))
        {
            swallow = false;
            return true;
        }
        if (_pendingSingleKeys.TryGetValue(vk, out var existing))
        {
            if (nowMs - existing.DownTickMs >= SingleKeyHoldThresholdMs)
            {
                _pendingSingleKeys.Remove(vk);
                stopHoldTimer?.Invoke(existing.Action);
                _passedThroughSingleKeys.Add(vk);
                (injectKeyDown ?? (k => KeySendService.SendKeyOnly(k, up: false, InjectMarker)))(vk);
                swallow = false;
                return true;
            }
            swallow = true;
            return true;
        }
        if (currentMods == 0 && _shortcuts.Match(new(vk, 0)) is { } action)
        {
            _rawPendingSingleKeys.Remove(vk);
            _pendingSingleKeys[vk] = (action, nowMs);
            startHoldTimer?.Invoke(action);
            swallow = true;
            return true;
        }
        swallow = false;
        return false;
    }

    internal void HandleSingleKeyHoldTimeout(
        ShortcutAction action,
        Func<int, bool>? isPhysicallyDown = null,
        Action<int>? injectKeyDown = null)
    {
        var vk = 0;
        foreach (var kv in _pendingSingleKeys)
        {
            if (kv.Value.Action == action)
            {
                vk = kv.Key;
                break;
            }
        }
        if (vk == 0) return;
        _pendingSingleKeys.Remove(vk);
        _rawPendingSingleKeys.Remove(vk);
        if ((isPhysicallyDown ?? IsDown)(vk))
        {
            _passedThroughSingleKeys.Add(vk);
            (injectKeyDown ?? (k => KeySendService.SendKeyOnly(k, up: false, InjectMarker)))(vk);
        }
    }

    internal bool TryHandleRawSingleKey(
        int vk,
        int mods,
        bool isUp,
        long nowMs,
        Action<ShortcutAction, string>? fire = null)
    {
        if (isUp)
        {
            if (_rawPendingSingleKeys.Remove(vk, out var pending))
            {
                if (!_pendingSingleKeys.ContainsKey(vk)
                    && !_passedThroughSingleKeys.Contains(vk)
                    && nowMs - pending.DownTickMs < SingleKeyHoldThresholdMs)
                {
                    (fire ?? ((a, s) => FireShortcut(a, s)))(pending.Action, "RawKeyboard");
                }
                return true;
            }
            return false;
        }

        if (mods == 0 && _shortcuts.Match(new(vk, 0)) is { } action)
        {
            if (!_pendingSingleKeys.ContainsKey(vk) && !_passedThroughSingleKeys.Contains(vk))
                _rawPendingSingleKeys.TryAdd(vk, (action, nowMs));
            return true;
        }
        return false;
    }

    private void UnregisterShortcuts()
    {
        ClearPendingSingleKeys();
        foreach (var action in KeyboardShortcuts.Actions)
        {
            UnregisterHotKey(_cover, HotkeyIdBase + (int)action);
            KillTimer(_cover, RawTimerBase + (uint)action);
        }
        _registered.Clear();
    }

    private void ArmOemGuardForHotkey(int vk, int mods)
    {
        var isGameBar = (vk == 0x47 && mods == KeySendService.ModWin)
            || (MsiClawButton.Supported && vk == 0xFF); // Win+G 或微星 Claw 专用键
        var isOsk = vk == 0x4F && mods == (KeySendService.ModWin | KeySendService.ModCtrl); // Win+Ctrl+O
        ArmOemGuard(GetForegroundWindow(), includeGameBar: isGameBar, includeOsk: isOsk);
    }

    private static uint ToWin32HotKeyMods(int mods)
    {
        uint flags = MOD_NOREPEAT;
        if ((mods & KeySendService.ModAlt) != 0) flags |= MOD_ALT;
        if ((mods & KeySendService.ModCtrl) != 0) flags |= MOD_CONTROL;
        if ((mods & KeySendService.ModShift) != 0) flags |= MOD_SHIFT;
        if ((mods & KeySendService.ModWin) != 0) flags |= MOD_WIN;
        return flags;
    }

    /// <summary>
    /// 在钩子线程注册系统级 RegisterHotKey + Raw Input 键盘监听（RIDEV_INPUTSINK）：
    /// 当鸣潮、原神等管理员权限/反作弊游戏处于前台时，普通权限的 WH_KEYBOARD_LL 会被 Windows UIPI 拦截，
    /// 而 RegisterHotKey 与 Raw Input 键盘由内核直接投递，可确保游戏内按呼出键依然可靠生效。
    /// </summary>
    private void ApplyHotkeysAndRawKeyboard()
    {
        if (_cover == IntPtr.Zero) return;
        UnregisterShortcuts();
        var shortcuts = _shortcuts;
        var capturing = IsCapturingActive;
        if (capturing && _running && _hook == IntPtr.Zero && _proc is not null)
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
        var needRaw = capturing || _backKeyTriggers.Length > 0 || UseDeviceBackKeys;
        foreach (var action in KeyboardShortcuts.Actions)
        {
            var shortcut = shortcuts[action];
            if (shortcuts.Match(shortcut) != action) continue;
            needRaw = true;
            // 仅对组合键注册系统热键；单键不走 RegisterHotKey，以免系统内核拦截长按行为。
            if (shortcut.Mods != 0 && RegisterHotKey(_cover, HotkeyIdBase + (int)action, ToWin32HotKeyMods(shortcut.Mods), (uint)shortcut.Key))
                _registered.Add(action);
        }
        if (!UseDeviceBackKeys && _backKeyTriggers.Length == 0) ReleaseRawBackKeys();
        if (needRaw && !_rawKeyboardRegistered)
        {
            var dev = new RAWINPUTDEVICE
            {
                usUsagePage = 0x01,
                usUsage = 0x06, // Generic Desktop: Keyboard
                dwFlags = RIDEV_INPUTSINK | 0x2000, // RIDEV_DEVNOTIFY
                hwndTarget = _cover
            };
            _rawKeyboardRegistered = RegisterRawInputDevices([dev], 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
            if (!_rawKeyboardRegistered && UseDeviceBackKeys)
                DebugLog.Write($"[背键] 注册键盘输入失败 Win32={Marshal.GetLastWin32Error()}");
        }
        else if (!needRaw && _rawKeyboardRegistered)
        {
            UnregisterRawKeyboard();
        }
    }

    private void UnregisterRawKeyboard()
    {
        if (!_rawKeyboardRegistered) return;
        _rawKeyboardRegistered = false;
        ReleaseRawBackKeys();
        ClearPendingSingleKeys();
        _rawDownMods.Clear();
        _rawHeldShortcuts.Clear();
        var dev = new RAWINPUTDEVICE
        {
            usUsagePage = 0x01,
            usUsage = 0x06,
            dwFlags = RIDEV_REMOVE,
            hwndTarget = IntPtr.Zero
        };
        RegisterRawInputDevices([dev], 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
    }

    private void HandleRawKeyboardInput(IntPtr lParam)
    {
        uint size = 0;
        var headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
        if (GetRawInputData(lParam, RID_INPUT, IntPtr.Zero, ref size, headerSize) != 0 || size < headerSize + 16 || size > 256)
            return;
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetRawInputData(lParam, RID_INPUT, buf, ref size, headerSize) != size) return;
            var header = Marshal.PtrToStructure<RAWINPUTHEADER>(buf);
            if (header.dwType != RIM_TYPEKEYBOARD) return;
            var kb = Marshal.PtrToStructure<RAWKEYBOARD>(buf + (int)headerSize);
            if (kb.ExtraInformation == (uint)InjectMarker) return;
            var vk = (int)kb.VKey;
            if (vk is <= 0 or > 0xFF) return;
            var isUp = (kb.Flags & RI_KEY_BREAK) != 0;
            var isExtended = (kb.Flags & RI_KEY_E0) != 0;

            var modFlag = KeySendService.ModFlag(vk);
            if (modFlag != 0)
            {
                if (isUp) _rawDownMods.Remove(vk);
                else _rawDownMods.Add(vk);
                if (IsCapturingActive)
                {
                    TryHandleCaptureKey(vk, kb.MakeCode, isExtended, !isUp, fromRawInput: true, out _,
                        currentModsProvider: RawAndAsyncMods);
                }
                return;
            }
            if (IsCapturingActive)
            {
                TryHandleCaptureKey(vk, kb.MakeCode, isExtended, !isUp, fromRawInput: true, out _,
                    currentModsProvider: RawAndAsyncMods);
                return;
            }
            if (isUp)
            {
                _rawHeldShortcuts.Remove(vk);
                TryHandleRawSingleKey(vk, 0, isUp: true, Environment.TickCount64);
                if (_rawHeldBackKeys.Remove((header.hDevice, vk), out var releasedBack) && !_heldBackKeys.ContainsKey(vk))
                    BackButtonStateChanged?.Invoke(releasedBack, false);
                return;
            }
            if (_suspended || _suppressedKeys.Contains(vk) || _rawHeldShortcuts.Contains(vk)) return;

            var mods = RawAndAsyncMods();

            var backTriggers = _backKeyTriggers;
            var sourceKey = (header.hDevice, vk);
            var shortcutAction = _shortcuts.Match(new(vk, mods));
            var reserved = shortcutAction.HasValue;
            if (!reserved && !_heldBackKeys.ContainsKey(vk) && !_rawHeldBackKeys.ContainsKey(sourceKey)
                && TryMatchBackKeyTrigger(backTriggers, vk, mods, out var matchedTrig))
            {
                _rawHeldBackKeys[sourceKey] = matchedTrig.Button;
                BackButtonStateChanged?.Invoke(matchedTrig.Button, true);
            }

            if (UseDeviceBackKeys && !reserved && header.hDevice != 0 &&
                !_heldBackKeys.ContainsKey(vk) && !_rawHeldBackKeys.ContainsKey(sourceKey))
            {
                if (!_rawKeyDevices.TryGetValue(header.hDevice, out var path))
                {
                    path = HandheldBackReports.DevicePath(header.hDevice);
                    _rawKeyDevices[header.hDevice] = path;
                    if (HandheldBackReports.IsClawKeyboard(path))
                        DebugLog.Write("[背键] 已收到 Claw 手柄键盘接口输入");
                }
                var brand = HandheldButtonService.DetectedBrand;
                var physical = HandheldBackReports.FromKeyboard(brand, HandheldButtonService.Model,
                    path, vk, mods, MsiBackProfile.Current, kb.MakeCode);
                var button = BackButtonInputService.AllowAutomatic(physical, SettingsService.Current.BackButtonSignals);
                if (physical != 0) HandheldBackTakeoverService.NotifyNativeBackInput(brand);
                if ((button & _activeBackButtons) != 0)
                {
                    _rawHeldBackKeys[sourceKey] = button;
                    DebugLog.Write($"[背键] {brand} 设备键盘 → {button}");
                    BackButtonStateChanged?.Invoke(button, true);
                }
                else if (HandheldBackReports.IsClawKeyboard(path) && DebugLog.Enabled)
                    DebugLog.Write($"[背键] Claw 键盘未派发，识别={physical} 校准覆盖={button != physical} 启用={_activeBackButtons}");
            }

            if (shortcutAction is { } action)
            {
                _rawHeldShortcuts.Add(vk);
                if (_shortcuts[action].Mods == 0)
                {
                    // 单键采用短按/长按分离：等抬起判定，若长按则不触发呼出。
                    TryHandleRawSingleKey(vk, mods, isUp: false, Environment.TickCount64);
                }
                else if (_registered.Contains(action) && _cover != IntPtr.Zero)
                {
                    // 优先等待可授予前台激活权的 WM_HOTKEY，25ms 后由原始输入兜底。
                    SetTimer(_cover, RawTimerBase + (uint)action, 25, IntPtr.Zero);
                }
                else
                {
                    FireShortcut(action, "RawKeyboard");
                }
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    /// <summary>按开始菜单模式与开始按钮当前矩形显隐/定位覆盖窗（仅可在钩子线程调用）。
    /// 同时装 1 秒定时器，让任务栏移动/尺寸变化后覆盖窗自动跟上</summary>
    private void ApplyCover()
    {
        if (_cover == IntPtr.Zero) return;
        if (!_running || !_startMenuMode)
        {
            // 已吞掉的物理 Win 仍由钩子在抬起时配对处理。
            _winCombo = true;
            _suppressStartClick = false;
            KillTimer(_cover, (uint)CoverTimerId);
            if (_coverDown)
            {
                _coverDown = false;
                ReleaseCapture();
            }
            ShowWindow(_cover, SW_HIDE);
            return;
        }
        // 覆盖窗需要跟随任务栏移动，故每次强制重解析（枚举任务栏子窗口开销可忽略）
        var r = ResolveStartButtonRect(force: true);
        if (r.Right <= r.Left || r.Bottom <= r.Top)
        {
            // 任务栏自动隐藏/未就绪时暂时让开。开机自启常早于任务栏创建，
            // 这里必须先挂上定时器持续重试，否则覆盖窗会永远保持隐藏（开机后开始按钮失效）。
            ShowWindow(_cover, SW_HIDE);
            SetTimer(_cover, (uint)CoverTimerId, 1000, IntPtr.Zero);
            return;
        }
        SetWindowPos(_cover, HWND_TOPMOST, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top,
            SWP_NOACTIVATE | SWP_SHOWWINDOW);
        SetTimer(_cover, (uint)CoverTimerId, 1000, IntPtr.Zero);

        // 兜底：某些触屏上滑路径不产生前台/显示事件，每秒顺带检查一次前台是不是开始/搜索 UI
        var fg = GetForegroundWindow();
        if (IsStartMenuProcessWindow(fg) && IsWindowVisible(fg))
        {
            HideStartWindow(fg);
            StartMenuOpened?.Invoke();
        }
    }

    /// <summary>把覆盖窗重新压到任务栏之上（任务栏本身也是 TOPMOST，前台变化可能重建 Z 序）</summary>
    private void ReassertCoverTop()
    {
        if (_cover == IntPtr.Zero || !_startMenuMode) return;
        SetWindowPos(_cover, HWND_TOPMOST, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOSENDCHANGING);
    }

    private IntPtr CoverWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_APP_REFRESH_COVER:
                ApplyCover();
                return IntPtr.Zero;
            case WM_APP_REFRESH_HOTKEYS:
                ApplyHotkeysAndRawKeyboard();
                return IntPtr.Zero;
            case WM_APP_ARM_OEM_GUARD:
            {
                var now = Environment.TickCount64;
                OemGuard.Sweep(now, static visit =>
                    EnumWindows((h, _) => { visit(h); return true; }, IntPtr.Zero));
                SweepGameBarProcessIfActive(now);
                SetTimer(hwnd, (uint)OemSweepTimerId, 40, IntPtr.Zero);
                return IntPtr.Zero;
            }
            case WM_HOTKEY:
                if (!_suspended)
                {
                    bool capturing;
                    lock (_captureLock) capturing = _captureCallback is not null;
                    if (!capturing)
                    {
                        // WM_HOTKEY 到达瞬间由内核授予本进程前台激活权：立刻开放给 UI 线程使用。
                        AllowSetForegroundWindow((uint)Environment.ProcessId);
                        var action = (ShortcutAction)((int)wParam - HotkeyIdBase);
                        if (_registered.Contains(action))
                        {
                            KillTimer(hwnd, RawTimerBase + (uint)action);
                            if (!FireShortcut(action, "WM_HOTKEY")) HotkeyForegroundGranted?.Invoke();
                        }
                    }
                }
                return IntPtr.Zero;
            case 0x00FE: // WM_INPUT_DEVICE_CHANGE
                if (wParam == 2) ReleaseRawBackKeys(lParam);
                return IntPtr.Zero;
            case WM_INPUT:
                HandleRawKeyboardInput(lParam);
                return IntPtr.Zero;
            case WM_TIMER:
                if (wParam == CoverTimerId) ApplyCover();
                else if (wParam >= RawTimerBase && wParam < RawTimerBase + KeyboardShortcuts.Actions.Length)
                {
                    KillTimer(hwnd, (uint)wParam);
                    FireShortcut((ShortcutAction)((int)wParam - RawTimerBase), "RawKeyboard");
                }
                else if (wParam >= SingleKeyHoldTimerBase && wParam < SingleKeyHoldTimerBase + KeyboardShortcuts.Actions.Length)
                {
                    KillTimer(hwnd, (uint)wParam);
                    HandleSingleKeyHoldTimeout((ShortcutAction)((int)wParam - SingleKeyHoldTimerBase));
                }
                else if (wParam == OemSweepTimerId)
                {
                    var now = Environment.TickCount64;
                    if (OemGuard.Active(now))
                    {
                        OemGuard.Sweep(now, static visit =>
                            EnumWindows((h, _) => { visit(h); return true; }, IntPtr.Zero));
                        SweepGameBarProcessIfActive(now);
                    }
                    else
                        KillTimer(hwnd, (uint)OemSweepTimerId);
                }
                return IntPtr.Zero;
            case WM_LBUTTONDOWN:
                if (!_startMenuMode) break;
                BeginStartUiBlockWatch();
                _coverDown = true;
                SetCapture(hwnd); // 保证抬起一定回到本窗口（即使手指滑出按钮）
                return IntPtr.Zero; // 吞掉，绝不让点击到达任务栏
            case WM_LBUTTONUP:
                if (!_startMenuMode) break;
                if (_coverDown)
                {
                    _coverDown = false;
                    ReleaseCapture();
                    StartMenuToggle?.Invoke(); // 钩子线程，调用方自行 marshal
                }
                return IntPtr.Zero;
            // 触摸屏：先到的是指针消息。消费掉可阻止系统再提升为鼠标消息，
            // 也保证触摸事件完全落在本窗口、不会路由到任务栏
            case WM_POINTERDOWN:
                if (!_startMenuMode) break;
                BeginStartUiBlockWatch();
                _coverDown = true;
                return IntPtr.Zero;
            case WM_POINTERUP:
                if (!_startMenuMode) break;
                if (_coverDown)
                {
                    _coverDown = false;
                    StartMenuToggle?.Invoke();
                }
                return IntPtr.Zero;
            case WM_POINTERCANCEL:
                _coverDown = false;
                return IntPtr.Zero;
            case WM_CAPTURECHANGED:
                _coverDown = false;
                return IntPtr.Zero;
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    /// <summary>开始/搜索界面出现时结束已知宿主，未知宿主退回 ESC + 隐藏。</summary>
    private void WinEventCallback(IntPtr hook, uint eventId, IntPtr hwnd, int idObject, int idChild,
        uint eventThread, uint eventTime)
    {
        if (!_running || _suspended) return;
        if (idObject == OBJID_WINDOW && idChild == 0 && hwnd != 0)
        {
            var now = Environment.TickCount64;
            // 普通权限下 MSI Claw 尚未接管时，录制期间按 Claw 左键会拉起 MSI Center M；
            // 一旦在录制态捕获到 MSI Center M 窗口弹出，立即收起它并回调识别为 msi:claw-left。
            bool capturing;
            lock (_captureLock) capturing = _captureCallback is not null;
            if (capturing && MsiClawButton.Supported && eventId is EVENT_SYSTEM_FOREGROUND or EVENT_OBJECT_SHOW)
            {
                if (IsCenterMainWindow(hwnd))
                {
                    MinimizeCenter(hwnd, retry: false);
                    MsiClawLeftDetectedDuringCapture?.Invoke();
                    return;
                }
                if (IsGameBarCaptureWindow(hwnd))
                {
                    HandheldOemGuard.SuppressWindowNative(hwnd, retry: false);
                    HandheldOemGuard.TerminateActiveGameBarProcesses();
                    MsiClawRightDetectedDuringCapture?.Invoke();
                    return;
                }
            }
            OemGuard.Observe(hwnd, eventId == EVENT_SYSTEM_FOREGROUND, now);
            if (eventId != EVENT_OBJECT_CREATE && MsiClawButton.Supported && SettingsService.Current.DeviceButtonActive)
                CenterGuard.Observe(hwnd, eventId == EVENT_SYSTEM_FOREGROUND, now);
        }
        if (eventId == EVENT_SYSTEM_FOREGROUND) ReassertCoverTop();
        if (!_startMenuMode) return;
        if (idObject != OBJID_WINDOW || idChild != 0 || hwnd == IntPtr.Zero) return;
        if (!IsStartUiWindow(hwnd)) return;
        // 创建事件只做拦截，不要求可见，也不呼出启动器。
        if (eventId != EVENT_OBJECT_CREATE && !IsWindowVisible(hwnd)) return;
        GetWindowThreadProcessId(hwnd, out var pid);
        var exe = ProcessImageName(pid);
        DebugLog.Write($"开始菜单: 拦截系统开始/搜索界面 event={eventId} hwnd={hwnd} pid={pid} exe={exe}");
        // 只隐藏窗口，绝不结束 StartMenuExperienceHost / SearchHost：
        // 强杀会让 Win11 桌面右键菜单等 shell 功能失效到下次重启。
        HideStartWindow(hwnd);
        if (eventId != EVENT_OBJECT_CREATE) StartMenuOpened?.Invoke();
    }

    private void SweepGameBarProcessIfActive(long now)
    {
        if (!OemGuard.GameBarActive(now) || now - _lastGameBarKillMs < 150) return;
        _lastGameBarKillMs = now;
        if (HandheldOemGuard.TerminateActiveGameBarProcesses() > 0)
            OemWindowSuppressed?.Invoke();
    }

    private static bool IsGameBarCaptureWindow(nint hwnd)
    {
        if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid <= 4 || pid == Environment.ProcessId) return false;
        var path = ProcessImagePath(pid);
        if (HandheldOemGuard.IsGameBarProcess(path)) return true;
        if (Path.GetFileName(path).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            var t = WindowText(hwnd).Trim();
            return t.Equals("Xbox Game Bar", StringComparison.OrdinalIgnoreCase)
                || t.Equals("Game Bar", StringComparison.OrdinalIgnoreCase)
                || t.Equals("游戏栏", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    private static bool IsStartUiWindow(IntPtr hwnd)
    {
        // 只隐藏真正的“开始/搜索”窗口。StartMenuExperienceHost 还托管桌面右键菜单，
        // 不能按进程一刀切，否则桌面右键菜单会被误隐藏。
        var cls = GetClassNameString(hwnd);
        if (!string.Equals(cls, "Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase))
            return false;
        return WindowText(hwnd) is "开始" or "搜索" or "Start" or "Search";
    }

    private static void HideStartWindow(IntPtr hwnd)
    {
        // 不发送 Esc：它会触发系统开始菜单的收起动画，造成先出现再闪退的视觉效果。
        // 直接隐藏已识别的开始/搜索窗口，不结束宿主进程，也不影响同宿主内其它 Shell 界面。
        ShowWindow(hwnd, SW_HIDE);
        DebugLog.Write($"开始菜单: 已立即隐藏系统开始/搜索窗口 hwnd={hwnd}");
    }

    /// <summary>呼出/切换时开启约 2.5 秒封锁期，每 50ms 阻断系统开始/搜索界面。</summary>
    public void BeginStartUiBlockWatch(int durationMs = 2500)
    {
        lock (_blockTimerLock)
        {
            if (!_running || !_startMenuMode) return;
            Interlocked.Exchange(ref _blockUntil, Environment.TickCount64 + durationMs);
            _blockTimer ??= new Timer(_ => BlockWatchTick(), null, Timeout.Infinite, Timeout.Infinite);
            _blockTimer.Change(0, 50);
        }
    }

    private void BlockWatchTick()
    {
        lock (_blockTimerLock)
        {
            if (!_running || !_startMenuMode || Environment.TickCount64 > Interlocked.Read(ref _blockUntil))
            {
                _blockTimer?.Change(Timeout.Infinite, Timeout.Infinite);
                return;
            }
            SweepStartUiWindows();
        }
    }

    private static void SweepStartUiWindows()
    {
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            var cls = GetClassNameString(h);
            if (!string.Equals(cls, "Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase))
                return true;
            if (WindowText(h) is not ("开始" or "搜索" or "Start" or "Search")) return true;
            HideStartWindow(h);
            return true;
        }, IntPtr.Zero);
    }

    /// <summary>指定窗口是否属于系统开始 / 搜索 UI。</summary>
    public static bool IsStartMenuProcessWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0) return false;
        var exe = ProcessImageName(pid);
        return exe.Equals("StartMenuExperienceHost.exe", StringComparison.OrdinalIgnoreCase)
            || exe.Equals("SearchHost.exe", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>进程可执行文件名（取不到返回空串）</summary>
    internal static string ProcessImageName(uint pid)
    {
        var full = ProcessImagePath(pid);
        var slash = full.LastIndexOf('\\');
        return slash >= 0 ? full[(slash + 1)..] : full;
    }

    /// <summary>进程可执行文件完整路径（取不到返回空串），用于识别游戏库安装目录。</summary>
    internal static string ProcessImagePath(uint pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return "";
        try
        {
            var buf = new StringBuilder(1024);
            uint n = (uint)buf.Capacity;
            if (!QueryFullProcessImageName(h, 0, buf, ref n)) return "";
            return buf.ToString(0, (int)n);
        }
        finally { CloseHandle(h); }
    }

    /// <summary>鼠标钩子：开始菜单模式下吞掉任务栏开始按钮的点击，抬起时触发呼出/收起</summary>
    private IntPtr MouseCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _running && !_suspended && StartMenuMode)
        {
            var msg = (int)wParam;
            if (msg is WM_LBUTTONDOWN or WM_LBUTTONUP)
            {
                var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                if (data.dwExtraInfo != InjectMarker)
                {
                    if (msg == WM_LBUTTONUP && _suppressStartClick)
                    {
                        _suppressStartClick = false;
                        StartMenuToggle?.Invoke();
                        return (IntPtr)1;
                    }
                    if (msg == WM_LBUTTONDOWN)
                    {
                        _suppressStartClick = IsStartButtonClick(data.pt);
                        if (_suppressStartClick)
                        {
                            BeginStartUiBlockWatch();
                            return (IntPtr)1;
                        }
                    }
                }
            }
        }
        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    /// <summary>
    /// 点击点是否落在任务栏开始按钮上。
    /// Win11 的任务栏改由 XAML 绘制：开始按钮窗口（类名 "Start"、标题"开始"）位置仍然正确，
    /// 但被设为隐藏——WindowFromPoint 只会返回覆盖整条任务栏的 XAML 宿主窗口
    /// （Windows.UI.Composition.DesktopWindowContentBridge），因此按类名判定永远不会命中。
    /// 这里改为在任务栏子窗口里找到 "Start" 窗口取它的矩形做命中测试；
    /// 同时保留类名判定，兼容能直接被 WindowFromPoint 命中的情况（Win10）。
    /// </summary>
    private bool IsStartButtonClick(POINT pt)
    {
        if (IsStartButtonClass(WindowFromPoint(pt))) return true;
        // 搜索面板切换可能让 Shell 重新布局按钮，点击时不使用定时刷新留下的旧矩形。
        var r = ResolveStartButtonRect(force: true);
        return r.Right > r.Left && pt.x >= r.Left && pt.x < r.Right
                               && pt.y >= r.Top && pt.y < r.Bottom;
    }

    /// <summary>任务栏上开始按钮窗口的屏幕矩形（5 秒内缓存，避免每次点击都枚举任务栏子窗口）</summary>
    private RECT StartButtonRect() => ResolveStartButtonRect(force: false);

    private IntPtr _resolvedTaskbar;
    private RECT _resolvedTaskbarRect;

    private RECT ResolveStartButtonRect(bool force)
    {
        var now = (uint)Environment.TickCount;
        if (!force && _startBtnResolvedAt != 0 && now - _startBtnResolvedAt < 5000) return _startBtnRect;
        _startBtnResolvedAt = now == 0 ? 1 : now;
        var tray = FindWindow("Shell_TrayWnd", null);
        // Shell 面板打开期间查找可能暂时失败，只接受仍是任务栏的已知句柄。
        if (tray == IntPtr.Zero && GetClassNameString(_resolvedTaskbar) == "Shell_TrayWnd")
            tray = _resolvedTaskbar;
        if (tray == IntPtr.Zero || !IsWindowVisible(tray) || !GetWindowRect(tray, out var trayRect))
        {
            _resolvedTaskbar = IntPtr.Zero;
            _startBtnRect = default;
            return _startBtnRect;
        }
        var sameTaskbar = tray == _resolvedTaskbar &&
            trayRect.Left == _resolvedTaskbarRect.Left && trayRect.Top == _resolvedTaskbarRect.Top &&
            trayRect.Right == _resolvedTaskbarRect.Right && trayRect.Bottom == _resolvedTaskbarRect.Bottom;
        var b = StartButtonBounds();
        if (b.w > 0 && b.h > 0)
            _startBtnRect = new RECT { Left = b.x, Top = b.y, Right = b.x + b.w, Bottom = b.y + b.h };
        else if (!sameTaskbar)
            _startBtnRect = default;
        // 搜索打开时 Start 子窗口可能暂时不可查询，任务栏未变则保留已确认的按钮区域。
        _resolvedTaskbar = tray;
        _resolvedTaskbarRect = trayRect;
        return _startBtnRect;
    }

    /// <summary>
    /// 任务栏开始按钮的屏幕矩形（取不到时宽高为 0）。
    /// 供主窗口按开始按钮位置决定面板的水平对齐（按钮居中→面板居中，按钮靠左→面板贴左）。
    /// 任务栏重建或自动隐藏时返回空矩形，避免旧坐标覆盖搜索等其他控件。
    /// </summary>
    public static (int x, int y, int w, int h) StartButtonBounds()
    {
        var tray = FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero || !IsWindowVisible(tray) || !GetWindowRect(tray, out var trayRect))
            return default;
        IntPtr found = IntPtr.Zero;
        EnumChildWindows(tray, (h, _) =>
        {
            if (found == IntPtr.Zero && GetClassNameString(h) == "Start") found = h;
            return true;
        }, IntPtr.Zero);
        if (found == IntPtr.Zero || !GetWindowRect(found, out var r)) return default;
        var w = r.Right - r.Left;
        var h = r.Bottom - r.Top;
        if (w <= 0 || h <= 0 || r.Left < trayRect.Left || r.Top < trayRect.Top
            || r.Right > trayRect.Right || r.Bottom > trayRect.Bottom) return default;
        return (r.Left, r.Top, w, h);
    }

    /// <summary>窗口本身或往上数层的父窗口是否为开始按钮（类名 "Start"）</summary>
    private static bool IsStartButtonClass(IntPtr hwnd)
    {
        for (var i = 0; i < 4 && hwnd != IntPtr.Zero; i++)
        {
            if (GetClassNameString(hwnd) == "Start") return true;
            hwnd = GetParent(hwnd);
        }
        return false;
    }

    private static string GetClassNameString(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return "";
        var buf = new StringBuilder(256);
        var n = GetClassName(hwnd, buf, buf.Capacity);
        return n > 0 ? buf.ToString(0, n) : "";
    }

    /// <summary>窗口标题（取不到返回空串）</summary>
    private static string WindowText(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return "";
        var buf = new StringBuilder(256);
        var n = GetWindowText(hwnd, buf, buf.Capacity);
        return n > 0 ? buf.ToString(0, n) : "";
    }

    private int RawAndAsyncMods()
    {
        var mods = 0;
        foreach (var mvk in _rawDownMods) mods |= KeySendService.ModFlag(mvk);
        // 同步校验普通权限下可读的修饰键状态，防止启动前已按住的修饰键未记录
        return mods | CurrentMods();
    }

    /// <summary>当前按住的修饰键（左/右任一）</summary>
    private int CurrentMods()
    {
        var m = 0;
        if (IsDown(VK_CONTROL)) m |= KeySendService.ModCtrl;
        if (IsDown(VK_SHIFT)) m |= KeySendService.ModShift;
        if (IsDown(VK_MENU)) m |= KeySendService.ModAlt;
        if (_heldWinKeys.Count > 0 || IsDown(VK_LWIN) || IsDown(VK_RWIN)) m |= KeySendService.ModWin;
        return m;
    }

    private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    // ---- Win32 P/Invoke ----

    private const int WH_KEYBOARD_LL = 13;
    private const int WH_MOUSE_LL = 14;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_LBUTTONUP = 0x0202;
    private const uint WM_QUIT = 0x0012;
    private const int VK_SHIFT = 0x10;
    private const int VK_CONTROL = 0x11;
    private const int VK_MENU = 0x12;
    private const int VK_LWIN = 0x5B;
    private const int VK_RWIN = 0x5C;
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint EVENT_OBJECT_SHOW = 0x8002;
    private const uint EVENT_OBJECT_CREATE = 0x8000;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
    private const int OBJID_WINDOW = 0;
    private const int SW_HIDE = 0;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint PROCESS_TERMINATE = 0x0001;

    // ---- 开始按钮覆盖窗与跨权限热键监听 ----
    private const uint WM_APP_REFRESH_COVER = 0x8000 + 1;
    private const uint WM_APP_REFRESH_HOTKEYS = 0x8000 + 2;
    private const uint WM_APP_ARM_OEM_GUARD = 0x8000 + 3;
    private const uint WM_HOTKEY = 0x0312;
    private const uint WM_INPUT = 0x00FF;
    private const uint WM_TIMER = 0x0113;
    private const uint WM_CAPTURECHANGED = 0x0215;
    private const uint WM_POINTERDOWN = 0x0246;
    private const uint WM_POINTERUP = 0x0247;
    private const uint WM_POINTERCANCEL = 0x0248;
    private const int CoverTimerId = 1;
    private const int OemSweepTimerId = 2;
    private const int RawTimerBase = 3;
    private const int SingleKeyHoldTimerBase = 20;
    private const int HotkeyIdBase = 0x474C;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_WIN = 0x0008;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint RIM_TYPEKEYBOARD = 1;
    private const uint RID_INPUT = 0x10000003;
    private const uint RIDEV_INPUTSINK = 0x00000100;
    private const uint RIDEV_REMOVE = 0x00000001;
    private const ushort RI_KEY_BREAK = 0x0001;
    private const ushort RI_KEY_E0 = 0x0002;
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const uint LWA_ALPHA = 0x00000002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_NOSENDCHANGING = 0x0400;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    private delegate IntPtr HOOKPROC(int nCode, IntPtr wParam, IntPtr lParam);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    private delegate void WinEventProc(IntPtr hWinEventHook, uint eventId, IntPtr hwnd,
        int idObject, int idChild, uint idEventThread, uint msTime);

    private delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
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
        public string? lpszClassName;
        public IntPtr hIconSm;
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
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HOOKPROC lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin,
        uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
        WinEventProc lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags,
        StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll")]
    private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

    // ---- 覆盖窗相关 ----
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UnregisterClass(string className, IntPtr instance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(int dwExStyle, string lpClassName, string lpWindowName,
        int dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu,
        IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y,
        int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr SetTimer(IntPtr hWnd, uint nIdEvent, uint uElapse, IntPtr lpTimerFunc);

    [DllImport("user32.dll")]
    private static extern bool KillTimer(IntPtr hWnd, uint uIdEvent);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCapture(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public IntPtr hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER
    {
        public uint dwType;
        public uint dwSize;
        public IntPtr hDevice;
        public IntPtr wParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWKEYBOARD
    {
        public ushort MakeCode;
        public ushort Flags;
        public ushort Reserved;
        public ushort VKey;
        public uint Message;
        public uint ExtraInformation;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint dwProcessId);
}
