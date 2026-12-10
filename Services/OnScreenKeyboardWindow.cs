using System.Runtime.InteropServices;
using GameLocker.Models;
using Windows.UI;

namespace GameLocker.Services;

/// <summary>屏幕键盘的输入方式：全键拼音 / 九键拼音 / 五笔（86 版）</summary>
internal enum KeyboardMode
{
    Full,
    NineKey,
    Wubi
}

/// <summary>
/// 屏幕键盘主件：独立 Win32 窗口（置顶 / 不抢焦点 / 不激活），贴在屏幕左或右侧边缘，
/// 竖向窄条内分三列（字母 / 数字符号 / 功能），每列可滚动，适合掌机竖屏边缘点按打字。
/// 因为窗口带 WS_EX_NOACTIVATE，点按键不会夺走前台应用的焦点，
/// 字符通过 SendInput(KEYEVENTF_UNICODE) 直接落到当前前台应用里。
/// </summary>
internal sealed partial class OnScreenKeyboardWindow : IDisposable
{
    private const string ClassName = "GameLockerOnScreenKeyboard";
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int SW_SHOWNOACTIVATE = 4;
    private const int SW_HIDE = 0;
    private const int SPI_GETWORKAREA = 0x0030;
    private const int WM_PAINT = 0x000F;
    private const int WM_ERASEBKGND = 0x0014;
    private const int WM_TIMER = 0x0113;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_MOUSEMOVE = 0x0200;
    private const int WM_MOUSELEAVE = 0x02A3;
    private const int WM_MOUSEWHEEL = 0x020A;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CAPTURECHANGED = 0x0215;
    private const int WM_CANCELMODE = 0x001F;
    private const int WM_DPICHANGED = 0x02E0;
    private const int WM_DESTROY = 0x0002;
    private const int LWA_ALPHA = 0x00000002;
    private const int HWND_TOPMOST = -1;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const int DT_CENTER = 0x0001;
    private const int DT_RIGHT = 0x0002;
    private const int DT_VCENTER = 0x0004;
    private const int DT_SINGLELINE = 0x0020;
    private const int DT_NOPREFIX = 0x0800;
    private const int DT_END_ELLIPSIS = 0x8000;
    private const int TRANSPARENT = 1;
    private const int NULL_BRUSH = 5;
    private const int NULL_PEN = 8;
    private const int SYSTEM_FONT = 13;
    private const int RGN_AND = 1;
    private const uint GRADIENT_FILL_RECT_V = 0;
    private const int MONITOR_DEFAULTTONEAREST = 2;
    private const int TopmostTimerId = 1;

    /// <summary>顶置线程定时器：任务栏也是 topmost，被它抢到前面时重新压回去（键盘要盖住任务栏）</summary>
    private const int TopmostIntervalMs = 500;

    /// <summary>按键动作类型</summary>
    private enum KeyAction
    {
        Insert,     // 插入一个字符
        Backspace,
        Enter,
        Space,
        Tab,
        Escape,
        Caps,       // 大小写切换
        Chinese,    // 中/英（拼音）模式切换
        NineDigit,  // 九键数字键（中文拼拼音、英文连按循环字母）
        Vk,         // 注入虚拟键（Ins/Home/方向等功能键）
        TogglePad,  // 数字标点区切换为功能键区
        Close       // 关闭键盘
    }

    /// <summary>一个按键：文字、字符、动作、命中矩形（客户区坐标）</summary>
    private sealed class KeyDef
    {
        public string Label = "";
        public char Character;
        public char Digit;          // 九键：该键的数字
        public string Letters = ""; // 九键：该数字对应的字母（abc / def …）
        public int VirtualKey;      // 功能键：要注入的虚拟键码（Ins/Home/方向…）
        public KeyAction Action;
        public RECT Rect;
    }

    private static WndProcDelegate? _wndProc; // 防止回调被 GC
    private static bool _registered;

    private IntPtr _hwnd;
    private IntPtr _instance;
    private double _scale = 1;
    private int _width;
    private int _height;
    private bool _dockRight;

    private IntPtr _memDc;
    private IntPtr _memBitmap;
    private IntPtr _oldBitmap;
    private readonly List<KeyDef> _keys = [];
    private readonly List<(string Label, int Top)> _keyGroups = [];
    private readonly KeyDef _closeKey = new() { Action = KeyAction.Close };
    private int _scrollY;        // 整体滚动偏移（内容放不下时才生效）
    private int _contentH;       // 全部按键内容高度
    private int _viewH;          // 可用高度

    private KeyDef? _pressed;
    private KeyDef? _hovered;
    private int _pressedCandidate = -1;
    private int _hoveredCandidate = -1;
    private bool _pointerDown;
    private bool _trackingLeave;
    private bool _dragging;
    private POINT _dragStart;
    private int _dragLastY;
    private bool _caps;
    private bool _visible;
    private bool _qwerty;                        // 字母按 QWERTY 排列（false=a–z 顺序）
    private KeyboardMode _mode = KeyboardMode.Full;
    private bool _chinese;                        // 中文拼音模式
    private bool _fnPad;                          // 数字标点区切换成 Ins/Home/方向等功能键

    /// <summary>数字标点页的 15 个符号（第 16 格固定为 Fn 切换键）</summary>
    private const string SymbolPadKeys = "1234567890.,?!-";

    /// <summary>功能键页：Ins/Home/PageUp… 共 15 键（第 16 格为切回符号的键）。
    /// 方向键集中成一行、按 上下左右 排列，排在第 3 行（第 2 行是 End/PgDn/PrtSc/Win）</summary>
    private static readonly (string Label, int Vk)[] FnPadKeys =
    [
        ("Ins", 0x2D), ("Home", 0x24), ("PgUp", 0x21), ("Del", 0x2E),
        ("End", 0x23), ("PgDn", 0x22), ("PrtSc", 0x2C), ("Win", 0x5B),
        ("↑", 0x26), ("↓", 0x28), ("←", 0x25), ("→", 0x27),
        ("Menu", 0x5D), ("F11", 0x7A), ("F12", 0x7B)
    ];
    private readonly System.Text.StringBuilder _pinyin = new(); // 拼音/五笔/九键缓冲
    private KeyDef? _lastNineKey;                 // 九键英文连按循环用
    private int _nineTap;
    private long _nineTapAt;
    private List<string> _candidates = [];        // 当前候选
    private readonly List<(RECT Rect, string Text)> _candHits = []; // 候选按钮命中区
    private int _keysTop;

    private int Pad => Px(13);
    private int HeaderHeight => Px(39);
    private int CompositionHeight => Px(23);
    private int CandidateTop => Pad + HeaderHeight + CompositionHeight;
    private int CandidateHeight => Px(37);
    private int GroupTitleHeight => Px(21);
    private int Px(double value) => (int)Math.Round(value * _scale);

    public bool IsVisible => _visible;

    /// <summary>创建窗口（不显示）</summary>
    public bool Create()
    {
        try
        {
            _instance = GetModuleHandle(null);
            if (!_registered)
            {
                _wndProc = WndProc;
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                    hInstance = _instance,
                    hbrBackground = IntPtr.Zero,
                    lpszClassName = ClassName
                };
                RegisterClassExW(ref wc);
                _registered = true;
            }

            _hwnd = CreateWindowExW(
                WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_LAYERED,
                ClassName, "GameLocker Keyboard", WS_POPUP,
                0, 0, 10, 10, IntPtr.Zero, IntPtr.Zero, _instance, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero) return false;

            SetLayeredWindowAttributes(_hwnd, 0, 236, LWA_ALPHA);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>贴哪一侧（true=屏幕右侧）</summary>
    public void SetDock(bool dockRight)
    {
        if (_dockRight == dockRight) return;
        _dockRight = dockRight;
        if (_visible) Reposition();
    }

    /// <summary>字母排列：false=a–z 顺序，true=QWERTY</summary>
    public void SetQwerty(bool qwerty)
    {
        if (_qwerty == qwerty) return;
        _qwerty = qwerty;
        if (_visible)
        {
            LayoutKeys();
            Invalidate();
        }
    }

    /// <summary>输入方式：全键拼音 / 九键 / 五笔</summary>
    public void SetMode(KeyboardMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        _pinyin.Clear();
        _candidates = [];
        if (_visible)
        {
            LayoutKeys();
            Invalidate();
        }
    }

    public void EnsureEnglishFullMode()
    {
        var changed = false;
        if (_mode != KeyboardMode.Full) { _mode = KeyboardMode.Full; changed = true; }
        if (_chinese) { _chinese = false; changed = true; }
        if (_pinyin.Length > 0 || _candidates.Count > 0)
        {
            _pinyin.Clear();
            _candidates = [];
            changed = true;
        }
        if (changed && _visible)
        {
            LayoutKeys();
            Invalidate();
        }
    }

    /// <summary>显示（不激活、不抢焦点）</summary>
    public void Show()
    {
        if (_hwnd == IntPtr.Zero) return;
        ApplyTheme(SettingsService.Current);
        Reposition();
        ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        SetTimer(_hwnd, TopmostTimerId, TopmostIntervalMs, IntPtr.Zero);
        _visible = true;
        KeyboardClickSound.Open(); // 提前打开音频设备，第一次按键也不会有启动延迟
        Invalidate();
    }

    /// <summary>隐藏键盘</summary>
    public void Hide()
    {
        if (_hwnd == IntPtr.Zero) return;
        CancelPointer();
        _trackingLeave = false;
        KillTimer(_hwnd, TopmostTimerId);
        ShowWindow(_hwnd, SW_HIDE);
        _visible = false;
    }

    public void Dispose()
    {
        DestroyResources();
        DestroyBackBuffer();
        KeyboardClickSound.Close();
        if (_hwnd != IntPtr.Zero)
        {
            KillTimer(_hwnd, TopmostTimerId);
            DestroyWindow(_hwnd);
        }
        _hwnd = IntPtr.Zero;
        _visible = false;
    }

    // ---- 布局 ----

    /// <summary>按当前显示器与 DPI 重算窗口位置与列/键布局：整屏高，可盖住任务栏</summary>
    private void Reposition()
    {
        CancelPointer();
        // 键盘要盖住任务栏（含自动隐藏的任务栏），因此按显示器整屏定位，不再让出任务栏那一条；
        // 顶置顺序由 Show 里的定时器持续压回最前
        var mon = GetMonitorRect();

        var previousScale = _scale;
        _scale = Math.Max(1.0, GetDpiForWindow(_hwnd) / 96.0);
        if (previousScale != _scale) DestroyResources();
        var s = _scale;

        var monitorWidth = Math.Max(1, mon.Right - mon.Left);
        _width = Math.Min(monitorWidth, (int)Math.Round(Math.Clamp(monitorWidth * 0.23, 330 * s, 430 * s)));
        _height = Math.Max(1, mon.Bottom - mon.Top);
        var x = _dockRight ? mon.Right - _width : mon.Left;
        x = Math.Clamp(x, mon.Left, mon.Right - _width);

        _scrollY = 0;
        // 先准备好后台缓冲与按键布局，再改窗口尺寸：SetWindowPos 会同步派发 WM_PAINT，
        // 若此时后台缓冲还没建好会被跳过绘制，尺寸也可能对不上
        RecreateBackBuffer();
        LayoutKeys();
        SetWindowPos(_hwnd, HWND_TOPMOST, x, mon.Top, _width, _height, SWP_NOACTIVATE);
    }

    /// <summary>当前显示器整屏矩形（物理像素）；取不到时退回系统工作区</summary>
    private RECT GetMonitorRect()
    {
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        var mon = MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST);
        if (mon != IntPtr.Zero && GetMonitorInfoW(mon, ref mi)) return mi.rcMonitor;
        return GetWorkArea();
    }

    /// <summary>输入状态栏固定在顶部，键区按行适配可用高度，紧凑屏幕允许滚动。</summary>
    private void LayoutKeys()
    {
        var pad = Pad;
        var rowGap = Px(5);
        var blockGap = Px(8);
        var colGap = Px(6);
        _keysTop = CandidateTop + CandidateHeight + Px(9);
        _viewH = Math.Max(0, _height - _keysTop - Px(16));
        _closeKey.Rect = Box(_width - pad - Px(33), pad + Px(3), Px(33), Px(33));

        var nineKey = _mode == KeyboardMode.NineKey;
        var rows = nineKey ? 5 : 11;
        const int groupCount = 3;
        var spacing = (rows - groupCount) * rowGap + groupCount * GroupTitleHeight + (groupCount - 1) * blockGap;
        var keyH = Math.Clamp((_viewH - spacing) / rows, Px(nineKey ? 43 : 29), Px(nineKey ? 112 : 64));
        _contentH = rows * keyH + spacing;
        _scrollY = Math.Clamp(_scrollY, 0, Math.Max(0, _contentH - _viewH));
        _keys.Clear();
        _keyGroups.Clear();
        _hovered = null;
        _hoveredCandidate = -1;
        var y = _keysTop - _scrollY;

        if (nineKey) LayoutNineKey(pad, y, keyH, rowGap, blockGap, colGap);
        else LayoutFullKeys(pad, y, keyH, rowGap, blockGap, colGap);
        BuildCandidateRects(pad, colGap);
    }

    private void LayoutFullKeys(int pad, int y, int keyH, int rowGap, int blockGap, int colGap)
    {
        const int letterCols = 5;   // 字母每行 5 键
        const int letterRows = 6;
        const int digitRows = 4;    // 数字标点 4 行 × 4 列

        // ---- 字母：前 5 行 a–y（或 QWERTY 顺序的前 25 个），每行 5 键 ----
        BeginKeyGroup("字母", ref y);
        var letters = _qwerty ? "qwertyuiopasdfghjklzxcvbnm" : "abcdefghijklmnopqrstuvwxyz";
        var letterW = (_width - pad * 2 - (letterCols - 1) * colGap) / letterCols;
        for (var row = 0; row < letterRows - 1; row++)
        {
            for (var i = 0; i < letterCols; i++)
            {
                var ch = letters[row * letterCols + i];
                AddKey(new KeyDef { Label = ch.ToString(), Character = ch, Action = KeyAction.Insert },
                    pad + i * (letterW + colGap), y, letterW, keyH);
            }
            y += keyH + rowGap;
        }

        // ---- 末行：第 26 个字母、输入切换和加宽的退格键 ----
        var lastRow = new[]
        {
            new KeyDef { Label = letters[25].ToString(), Character = letters[25], Action = KeyAction.Insert },
            new KeyDef { Label = "中", Action = KeyAction.Chinese },
            new KeyDef { Label = "Aa", Action = KeyAction.Caps }
        };
        for (var i = 0; i < lastRow.Length; i++)
            AddKey(lastRow[i], pad + i * (letterW + colGap), y, letterW, keyH);
        AddKey(new KeyDef { Action = KeyAction.Backspace }, pad + 3 * (letterW + colGap), y, 2 * letterW + colGap, keyH);
        y += keyH + blockGap;

        // ---- 数字与标点：4 列 × 4 行；右下角是 Fn 切换键，可换成 Ins/Home/方向等功能键 ----
        BeginKeyGroup(_fnPad ? "扩展功能键" : "数字与符号", ref y);
        var digitW = (_width - pad * 2 - 3 * colGap) / 4;
        for (var i = 0; i < 4 * digitRows; i++)
        {
            var row = i / 4;
            var col = i % 4;
            KeyDef key;
            if (i == 4 * digitRows - 1)
            {
                // 最后一格：符号页显示 Fn（切到功能键），功能键页显示 123（切回符号）
                key = new KeyDef { Label = _fnPad ? "123" : "Fn", Action = KeyAction.TogglePad };
            }
            else if (_fnPad)
            {
                var (label, vk) = FnPadKeys[i];
                key = new KeyDef { Label = label, VirtualKey = vk, Action = KeyAction.Vk };
            }
            else
            {
                var ch = SymbolPadKeys[i];
                key = new KeyDef { Label = ch.ToString(), Character = ch, Action = KeyAction.Insert };
            }
            AddKey(key, pad + col * (digitW + colGap), y + row * (keyH + rowGap), digitW, keyH);
        }
        y += digitRows * keyH + (digitRows - 1) * rowGap + blockGap;
        LayoutEditingKeys(pad, y, keyH, colGap);
    }

    /// <summary>
    /// 九键布局：3×3 数字字母键、输入控制和编辑键。
    /// </summary>
    private void LayoutNineKey(int pad, int y, int keyH, int rowGap, int blockGap, int colGap)
    {
        BeginKeyGroup("数字键盘", ref y);
        var w = _width - pad * 2;
        var keyW = (w - 2 * colGap) / 3;

        var cells = new (string Label, char Digit, string Letters)[]
        {
            ("1", '1', ""),
            ("2 abc", '2', "abc"),
            ("3 def", '3', "def"),
            ("4 ghi", '4', "ghi"),
            ("5 jkl", '5', "jkl"),
            ("6 mno", '6', "mno"),
            ("7 pqrs", '7', "pqrs"),
            ("8 tuv", '8', "tuv"),
            ("9 wxyz", '9', "wxyz")
        };
        for (var i = 0; i < cells.Length; i++)
        {
            var (label, digit, letters) = cells[i];
            AddKey(new KeyDef
            {
                Label = label,
                Character = digit,
                Digit = digit,
                Letters = letters,
                Action = letters.Length > 0 ? KeyAction.NineDigit : KeyAction.Insert
            }, pad + i % 3 * (keyW + colGap), y + i / 3 * (keyH + rowGap), keyW, keyH);
        }
        y += 3 * keyH + 2 * rowGap + blockGap;

        BeginKeyGroup("输入控制", ref y);
        var ctrlW = (w - 3 * colGap) / 4;
        AddKey(new KeyDef { Label = "中", Action = KeyAction.Chinese }, pad, y, ctrlW, keyH);
        AddKey(new KeyDef { Label = "Aa", Action = KeyAction.Caps }, pad + ctrlW + colGap, y, ctrlW, keyH);
        AddKey(new KeyDef { Action = KeyAction.Backspace }, pad + 2 * (ctrlW + colGap), y, 2 * ctrlW + colGap, keyH);
        y += keyH + blockGap;
        LayoutEditingKeys(pad, y, keyH, colGap);
    }

    private void LayoutEditingKeys(int pad, int y, int keyH, int colGap)
    {
        BeginKeyGroup("编辑键", ref y);
        var funcs = new[]
        {
            new KeyDef { Label = "空格", Action = KeyAction.Space },
            new KeyDef { Label = "回车", Action = KeyAction.Enter },
            new KeyDef { Label = "Tab", Action = KeyAction.Tab },
            new KeyDef { Label = "Esc", Action = KeyAction.Escape }
        };
        var funcW = (_width - 2 * pad - 3 * colGap) / 4;
        for (var i = 0; i < funcs.Length; i++)
            AddKey(funcs[i], pad + i * (funcW + colGap), y, funcW, keyH);

    }

    private void BeginKeyGroup(string label, ref int y)
    {
        _keyGroups.Add((label, y));
        y += GroupTitleHeight;
    }

    private void AddKey(KeyDef key, int left, int top, int width, int height)
    {
        key.Rect = Box(left, top, width, height);
        _keys.Add(key);
    }

    /// <summary>按当前候选数把一行候选均分到窗口宽度，生成可点击命中区</summary>
    private void BuildCandidateRects(int pad, int gap)
    {
        _candHits.Clear();
        if (!_chinese || _candidates.Count == 0) return;

        // 候选行紧贴在提示行下方，尽量靠近按键
        pad += Px(4);
        var top = CandidateTop + Px(4);
        var height = CandidateHeight - Px(8);
        // 窄条时最多显示几个候选：每个候选（最多两个字）按 46 像素起算，保证点得准
        var maxFit = Math.Max(1, (_width - pad * 2 + gap) / (Px(46) + gap));
        var n = Math.Min(_candidates.Count, maxFit);
        var itemW = (_width - pad * 2 - (n - 1) * gap) / n;
        for (var i = 0; i < n; i++)
        {
            var left = pad + i * (itemW + gap);
            _candHits.Add((Box(left, top, itemW, height), _candidates[i]));
        }
    }

    // ---- 命中与交互 ----

    private void Invalidate()
    {
        if (_hwnd != IntPtr.Zero) InvalidateRect(_hwnd, IntPtr.Zero, false);
    }

    /// <summary>找出客户区坐标下的按键</summary>
    private KeyDef? HitTest(int x, int y)
    {
        if (Contains(_closeKey.Rect, x, y)) return _closeKey;
        if (y < _keysTop || y >= _keysTop + _viewH) return null;
        foreach (var k in _keys)
            if (Contains(k.Rect, x, y)) return k;
        return null;
    }

    private int HitCandidate(int x, int y) => _candHits.FindIndex(candidate => Contains(candidate.Rect, x, y));

    private static bool Contains(RECT rect, int x, int y) =>
        x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom;

    private void UpdateHover(int x, int y)
    {
        var hovered = HitTest(x, y);
        var candidate = HitCandidate(x, y);
        if (ReferenceEquals(hovered, _hovered) && candidate == _hoveredCandidate) return;
        _hovered = hovered;
        _hoveredCandidate = candidate;
        Invalidate();
    }

    private void CancelPointer(bool releaseCapture = true)
    {
        var wasDown = _pointerDown;
        _pointerDown = _dragging = false;
        _pressed = null;
        _pressedCandidate = -1;
        _hovered = null;
        _hoveredCandidate = -1;
        if (wasDown && releaseCapture) ReleaseCapture();
        if (wasDown) Invalidate();
    }

    /// <summary>整体滚动（内容高于可用高度时才有效果）</summary>
    private void ScrollContent(int delta)
    {
        var max = Math.Max(0, _contentH - _viewH);
        var next = Math.Clamp(_scrollY + delta, 0, max);
        if (next == _scrollY) return;
        _scrollY = next;
        LayoutKeys();
        Invalidate();
    }

    private void Execute(KeyDef key)
    {
        if (OnScreenKeyboard.HasKeyCapture)
        {
            switch (key.Action)
            {
                case KeyAction.Caps:
                    _caps = !_caps;
                    Invalidate();
                    return;
                case KeyAction.Chinese:
                    if (_chinese)
                    {
                        _chinese = false;
                        _pinyin.Clear();
                        _candidates = [];
                        LayoutKeys();
                        Invalidate();
                    }
                    return;
                case KeyAction.TogglePad:
                    _fnPad = !_fnPad;
                    LayoutKeys();
                    Invalidate();
                    return;
                case KeyAction.Close:
                    Hide();
                    return;
                case KeyAction.Insert:
                    if (TryMapCharToVirtualKey(key.Character, out var insertVk, out var insertMods))
                        OnScreenKeyboard.DispatchCapturedKey(insertVk, insertMods);
                    return;
                case KeyAction.NineDigit:
                    if (key.Digit is >= '0' and <= '9')
                        OnScreenKeyboard.DispatchCapturedKey(key.Digit, 0);
                    return;
                case KeyAction.Vk:
                    if (key.VirtualKey is > 0 and < 0xFF)
                        OnScreenKeyboard.DispatchCapturedKey(key.VirtualKey, 0);
                    return;
                case KeyAction.Backspace:
                    OnScreenKeyboard.DispatchCapturedKey(0x08, 0);
                    return;
                case KeyAction.Enter:
                    OnScreenKeyboard.DispatchCapturedKey(0x0D, 0);
                    return;
                case KeyAction.Space:
                    OnScreenKeyboard.DispatchCapturedKey(0x20, 0);
                    return;
                case KeyAction.Tab:
                    OnScreenKeyboard.DispatchCapturedKey(0x09, 0);
                    return;
                case KeyAction.Escape:
                    OnScreenKeyboard.DispatchCapturedKey(0x1B, 0);
                    return;
            }
        }

        switch (key.Action)
        {
            case KeyAction.Caps:
                _caps = !_caps;
                Invalidate();
                break;
            case KeyAction.Chinese:
                _chinese = !_chinese;
                _pinyin.Clear();
                _candidates = [];
                LayoutKeys();
                Invalidate();
                break;
            case KeyAction.Close:
                Hide();
                break;
            case KeyAction.Insert:
                if (_chinese && char.IsLetter(key.Character))
                {
                    // 拼音模式：字母只进缓冲，查出候选后再注入汉字
                    _pinyin.Append(char.ToLowerInvariant(key.Character));
                    RefreshCandidates();
                }
                else
                {
                    KeySendService.TypeChar(_caps && char.IsLetter(key.Character)
                        ? char.ToUpperInvariant(key.Character) : key.Character);
                }
                break;
            case KeyAction.NineDigit:
                if (_chinese)
                {
                    // 九键拼音：数字先进缓冲，再按手机键盘的可能音节出候选
                    _pinyin.Append(key.Digit);
                    RefreshCandidates();
                }
                else
                {
                    InsertNineLetter(key);
                }
                break;
            case KeyAction.Vk:
                // 功能键：直接注入前台应用（Ins/Home/方向等，扩展键标记由 KeySendService 处理）
                KeySendService.Send(key.VirtualKey, 0);
                break;
            case KeyAction.TogglePad:
                _fnPad = !_fnPad;
                LayoutKeys();
                Invalidate();
                break;
            case KeyAction.Backspace:
                if (_chinese && _pinyin.Length > 0)
                {
                    _pinyin.Length--;
                    RefreshCandidates();
                }
                else
                {
                    KeySendService.Send(0x08, 0);
                }
                break;
            case KeyAction.Enter:
                if (_chinese && _candidates.Count > 0) CommitCandidate(_candidates[0]);
                else KeySendService.Send(0x0D, 0);
                break;
            case KeyAction.Space:
                if (_chinese && _candidates.Count > 0) CommitCandidate(_candidates[0]);
                else KeySendService.TypeChar(' ');
                break;
            case KeyAction.Tab:
                KeySendService.Send(0x09, 0);
                break;
            case KeyAction.Escape:
                KeySendService.Send(0x1B, 0);
                break;
        }
    }

    /// <summary>将屏幕键盘字符转换为标准虚拟键码与修饰位，供按键映射录入直接捕获真实键位（避免 UNICODE 产生 VK 0xE7）。</summary>
    private static bool TryMapCharToVirtualKey(char ch, out int vk, out int mods)
    {
        mods = 0;
        if (ch is >= 'a' and <= 'z') { vk = ch - 'a' + 0x41; return true; }
        if (ch is >= 'A' and <= 'Z') { vk = ch; return true; }
        if (ch is >= '0' and <= '9') { vk = ch; return true; }
        switch (ch)
        {
            case ' ': vk = 0x20; return true;
            case '.': vk = 0xBE; return true;
            case ',': vk = 0xBC; return true;
            case '-': vk = 0xBD; return true;
            case '=': vk = 0xBB; return true;
            case ';': vk = 0xBA; return true;
            case '/': vk = 0xBF; return true;
            case '`': vk = 0xC0; return true;
            case '[': vk = 0xDB; return true;
            case '\\': vk = 0xDC; return true;
            case ']': vk = 0xDD; return true;
            case '\'': vk = 0xDE; return true;
            case '?': vk = 0xBF; mods = KeySendService.ModShift; return true;
            case '!': vk = 0x31; mods = KeySendService.ModShift; return true;
            default: vk = 0; return false;
        }
    }

    /// <summary>拼音/五笔/九键缓冲变化后重新查候选并重排</summary>
    private void RefreshCandidates()
    {
        var buffer = _pinyin.ToString();
        _candidates = [.. (_mode switch
        {
            KeyboardMode.Wubi when _chinese => WubiDictionary.Query(buffer),
            KeyboardMode.NineKey when _chinese => PinyinDictionary.QueryDigits(buffer),
            _ => PinyinDictionary.Query(buffer)
        })];
        LayoutKeys();
        Invalidate();
    }

    /// <summary>九键英文输入：同一键连按在 abc/def… 里循环，和手机键盘一致</summary>
    private void InsertNineLetter(KeyDef key)
    {
        var letters = key.Letters;
        if (letters.Length == 0) return;

        var now = Environment.TickCount64;
        if (ReferenceEquals(_lastNineKey, key) && now - _nineTapAt < 900)
        {
            _nineTap = (_nineTap + 1) % letters.Length;
            KeySendService.Send(0x08, 0);   // 删掉上一次循环出的字母
        }
        else
        {
            _nineTap = 0;
        }
        _lastNineKey = key;
        _nineTapAt = now;

        var ch = letters[_nineTap];
        KeySendService.TypeChar(_caps ? char.ToUpperInvariant(ch) : ch);
    }

    /// <summary>把候选字（1~2 个汉字）逐个注入前台应用，并清空拼音缓冲</summary>
    private void CommitCandidate(string text)
    {
        foreach (var ch in text) KeySendService.TypeChar(ch);
        _pinyin.Clear();
        _candidates = [];
        LayoutKeys();
        Invalidate();
    }

    // ---- 窗口过程 ----

    private static readonly string LogPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GameLocker", "keyboard.log");

    /// <summary>回调日志：窗口过程里的异常若穿到原生消息分发栈会直接崩进程，必须先兜住</summary>
    private static void LogError(uint msg, Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss} msg=0x{msg:X4} {ex}\r\n");
        }
        catch { }
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            return WndProcCore(hWnd, msg, wParam, lParam);
        }
        catch (Exception ex)
        {
            LogError(msg, ex);
            return DefWindowProcW(hWnd, msg, wParam, lParam);
        }
    }

    private IntPtr WndProcCore(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_PAINT:
            {
                var dc = BeginPaint(hWnd, out var ps);
                try
                {
                    if (_memDc != IntPtr.Zero)
                    {
                        RenderFrame();
                        BitBlt(dc, 0, 0, _width, _height, _memDc, 0, 0, 0x00CC0020);
                    }
                }
                finally { EndPaint(hWnd, ref ps); }
                return IntPtr.Zero;
            }
            case WM_ERASEBKGND:
                return (IntPtr)1;
            case WM_TIMER:
                // 任务栏同为 topmost，切到前台时会盖住键盘；每次定时器触发都把键盘重新压到最前
                if (_visible)
                    SetWindowPos(hWnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                return IntPtr.Zero;
            case WM_LBUTTONDOWN:
            {
                var x = (short)((long)lParam & 0xFFFF);
                var y = (short)(((long)lParam >> 16) & 0xFFFF);
                var key = HitTest(x, y);
                var candidate = HitCandidate(x, y);
                if (key is null && candidate < 0 && (y < _keysTop || y >= _keysTop + _viewH)) return IntPtr.Zero;
                _pressed = key;
                _pressedCandidate = candidate;
                _pointerDown = true;
                _dragging = false;
                _dragStart = new POINT { X = x, Y = y };
                _dragLastY = y;
                if (key is not null || candidate >= 0) KeyboardClickSound.Play();
                SetCapture(hWnd);
                Invalidate();
                return IntPtr.Zero;
            }
            case WM_MOUSEMOVE:
            {
                var x = (short)((long)lParam & 0xFFFF);
                var y = (short)(((long)lParam >> 16) & 0xFFFF);
                if (!_trackingLeave)
                {
                    var tracking = new TRACKMOUSEEVENT
                    {
                        Size = (uint)Marshal.SizeOf<TRACKMOUSEEVENT>(), Flags = 2, Window = hWnd
                    };
                    _trackingLeave = TrackMouseEvent(ref tracking);
                }
                if (_pointerDown && _dragStart.Y >= _keysTop)
                {
                    if (!_dragging && Math.Abs(y - _dragStart.Y) >= Px(9))
                    {
                        _dragging = true;
                        _pressed = null;
                        Invalidate();
                    }
                    if (_dragging)
                    {
                        ScrollContent(_dragLastY - y);
                        _dragLastY = y;
                        return IntPtr.Zero;
                    }
                }
                UpdateHover(x, y);
                return IntPtr.Zero;
            }
            case WM_MOUSELEAVE:
                _trackingLeave = false;
                UpdateHover(-1, -1);
                return IntPtr.Zero;
            case WM_LBUTTONUP:
            {
                if (!_pointerDown) return IntPtr.Zero;
                var x = (short)((long)lParam & 0xFFFF);
                var y = (short)(((long)lParam >> 16) & 0xFFFF);
                var key = _dragging ? null : HitTest(x, y);
                var candidate = _dragging ? -1 : HitCandidate(x, y);
                var tappedKey = ReferenceEquals(key, _pressed) ? key : null;
                var tappedCandidate = candidate >= 0 && candidate == _pressedCandidate ? _candHits[candidate].Text : null;
                CancelPointer();
                if (tappedKey is not null) Execute(tappedKey);
                else if (tappedCandidate is not null) CommitCandidate(tappedCandidate);
                if (_visible) UpdateHover(x, y);
                return IntPtr.Zero;
            }
            case WM_CAPTURECHANGED:
                CancelPointer(releaseCapture: false);
                return IntPtr.Zero;
            case WM_CANCELMODE:
                CancelPointer();
                return IntPtr.Zero;
            case WM_MOUSEWHEEL:
            {
                var delta = ((short)(((long)wParam >> 16) & 0xFFFF)) / 120;
                ScrollContent(-delta * (int)Math.Round(60 * _scale));
                return IntPtr.Zero;
            }
            case WM_RBUTTONUP:
                Hide();
                return IntPtr.Zero;
            case WM_DPICHANGED:
                if (_visible)
                {
                    Reposition();
                }
                return IntPtr.Zero;
            case WM_DESTROY:
                return IntPtr.Zero;
        }
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    // ---- Win32 ----

    private static RECT GetWorkArea()
    {
        var r = new RECT();
        SystemParametersInfoW(SPI_GETWORKAREA, 0, ref r, 0);
        return r;
    }

    private static int ToColorRef(Color color) => color.R | (color.G << 8) | (color.B << 16);

    private enum FontCharSet : uint { Ansi = 0, Unicode = 1 }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACKMOUSEEVENT { public uint Size, Flags; public IntPtr Window; public uint HoverTime; }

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

    /// <summary>GradientFill 的顶点：颜色用 16 位通道（8 位值 &lt;&lt; 8）</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct TRIVERTEX
    {
        public int X;
        public int Y;
        public ushort Red;
        public ushort Green;
        public ushort Blue;
        public ushort Alpha;
    }

    /// <summary>GradientFill 的矩形网格：指向两个顶点下标</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct GRADIENT_RECT
    {
        public uint UpperLeft;
        public uint LowerRight;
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
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(int exStyle, string className, string windowName, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int cmd);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, int insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hWnd, int colorKey, byte alpha, int flags);

    [DllImport("user32.dll")]
    private static extern IntPtr SetTimer(IntPtr hWnd, int idEvent, int elapse, IntPtr timerFunc);

    [DllImport("user32.dll")]
    private static extern bool KillTimer(IntPtr hWnd, int idEvent);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool InvalidateRect(IntPtr hWnd, IntPtr rect, bool erase);

    [DllImport("user32.dll")]
    private static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT ps);

    [DllImport("user32.dll")]
    private static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT ps);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hdc);

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hWnd, int flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO info);

    [DllImport("user32.dll")]
    private static extern bool SystemParametersInfoW(int action, int param, ref RECT rect, int winIni);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCapture(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT info);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(IntPtr hWnd, ref POINT point);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    [DllImport("user32.dll")]
    private static extern int FillRect(IntPtr hdc, ref RECT rect, IntPtr brush);

    // 必须声明 CharSet.Unicode：否则字符串按 ANSI(GBK) 封送后交给宽字符版 DrawTextW，
    // 中文与双字符标签会两两字节错位，显示成乱码
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DrawTextW(IntPtr hdc, string text, int length, ref RECT rect, int format);

    [DllImport("gdi32.dll")]
    private static extern int SetBkMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll")]
    private static extern int SetTextColor(IntPtr hdc, int color);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(int color);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreatePen(int style, int width, int color);

    [DllImport("gdi32.dll")]
    private static extern IntPtr GetStockObject(int obj);

    [DllImport("gdi32.dll")]
    private static extern bool MoveToEx(IntPtr hdc, int x, int y, IntPtr oldPoint);

    [DllImport("gdi32.dll")]
    private static extern bool LineTo(IntPtr hdc, int x, int y);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontW(int height, int width, int escapement, int orientation,
        int weight, uint italic, uint underline, uint strikeOut, uint charSet, uint outPrecision,
        uint clipPrecision, uint quality, uint pitchAndFamily, string faceName);

    [DllImport("gdi32.dll")]
    private static extern int SaveDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool RestoreDC(IntPtr hdc, int saved);

    [DllImport("gdi32.dll")]
    private static extern int IntersectClipRect(IntPtr hdc, int left, int top, int right, int bottom);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern int ExtSelectClipRgn(IntPtr hdc, IntPtr rgn, int mode);

    [DllImport("msimg32.dll")]
    private static extern bool GradientFill(IntPtr hdc, [In] TRIVERTEX[] vertex, uint vertexCount,
        [In] GRADIENT_RECT[] mesh, uint meshCount, uint mode);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height,
        IntPtr src, int srcX, int srcY, int rop);
}

/// <summary>屏幕键盘的生命周期管理：同一时刻只有一个窗口，再次触发即关闭</summary>
internal static class OnScreenKeyboard
{
    private static OnScreenKeyboardWindow? _window;
    private static Action<int, int>? _keyCaptureCallback;
    private static bool _openedForKeyCapture;

    internal static bool HasKeyCapture => _keyCaptureCallback is not null;

    internal static void DispatchCapturedKey(int vk, int mods) => _keyCaptureCallback?.Invoke(vk, mods);

    /// <summary>注册或清除按键映射录制回调；屏幕键盘在录制期间直接回传虚拟键码，不走文本输入法缓冲。</summary>
    public static void SetKeyCaptureCallback(Action<int, int>? callback)
    {
        _keyCaptureCallback = callback;
        if (callback is null && _openedForKeyCapture)
        {
            _openedForKeyCapture = false;
            _window?.Hide();
        }
    }

    /// <summary>为按键映射录制打开全键位英文屏幕键盘（自动避让当前面板停靠侧，录入完成后自动收起）。</summary>
    public static void ShowForKeyCapture(bool dockRight, Action<int, int> callback)
    {
        _keyCaptureCallback = callback;
        try
        {
            var wasVisible = _window is { IsVisible: true };
            if (_window is null)
            {
                var w = new OnScreenKeyboardWindow();
                if (!w.Create())
                {
                    LastError = "创建键盘窗口失败";
                    return;
                }
                _window = w;
            }
            _openedForKeyCapture = !wasVisible;
            _window.SetDock(dockRight);
            _window.SetQwerty(true);
            _window.EnsureEnglishFullMode();
            if (!_window.IsVisible) _window.Show();
            LastError = "";
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    /// <summary>键盘是否正在显示</summary>
    public static bool IsVisible => _window is { IsVisible: true };

    internal static void ApplyTheme(AppSettings settings) => _window?.ApplyTheme(settings);

    /// <summary>最近一次失败原因（诊断用）</summary>
    public static string LastError { get; private set; } = "";

    /// <summary>最近一次使用的键盘配置：接管系统键盘时按这套配置顶替弹出</summary>
    private static bool _lastDockRight;
    private static bool _lastQwerty;
    private static KeyboardMode _lastMode = KeyboardMode.Full;

    /// <summary>显示/隐藏键盘；dockRight=true 贴屏幕右侧，qwerty=true 字母按 QWERTY 排列</summary>
    public static bool Toggle(bool dockRight, bool qwerty, KeyboardMode mode)
    {
        try
        {
            _lastDockRight = dockRight;
            _lastQwerty = qwerty;
            _lastMode = mode;
            if (_window is null)
            {
                var w = new OnScreenKeyboardWindow();
                if (!w.Create())
                {
                    LastError = "创建键盘窗口失败";
                    return false;
                }
                _window = w;
            }
            if (_window.IsVisible)
            {
                _window.Hide();
                return true;
            }
            _window.SetDock(dockRight);
            _window.SetQwerty(qwerty);
            _window.SetMode(mode);
            _window.Show();
            LastError = "";
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    /// <summary>按上次使用的配置直接显示键盘（接管系统屏幕键盘时用来顶替系统键盘）</summary>
    public static void ShowLast()
    {
        try
        {
            if (_window is { IsVisible: true }) return;
            if (_window is null)
            {
                var w = new OnScreenKeyboardWindow();
                if (!w.Create())
                {
                    LastError = "创建键盘窗口失败";
                    return;
                }
                _window = w;
            }
            _window.SetDock(_lastDockRight);
            _window.SetQwerty(_lastQwerty);
            _window.SetMode(_lastMode);
            _window.Show();
            LastError = "";
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    /// <summary>编辑页改了贴边方向后实时生效（键盘打开时立刻换边）</summary>
    public static void ApplyDock(bool dockRight)
    {
        _lastDockRight = dockRight;
        if (_window is { IsVisible: true }) _window.SetDock(dockRight);
    }

    /// <summary>编辑页改了字母排列后实时生效（键盘打开时立刻换排列）</summary>
    public static void ApplyLayout(bool qwerty)
    {
        _lastQwerty = qwerty;
        if (_window is { IsVisible: true }) _window.SetQwerty(qwerty);
    }

    /// <summary>编辑页改了输入方式（全键/九键/五笔）后实时生效</summary>
    public static void ApplyMode(KeyboardMode mode)
    {
        _lastMode = mode;
        if (_window is { IsVisible: true }) _window.SetMode(mode);
    }
}
