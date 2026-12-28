using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;

namespace GameLocker;

/// <summary>控制设置：上半区为基本操作图示，下半区为快捷映射。
/// 手柄：方向键按行上下切换（快捷映射逐行选中，基本操作整卡选中），A=捕获当前行的键位 / 恢复默认，
/// View/B=返回设置主页。键盘呼出键仅键盘有效，按下即刻呼出（无需长按），可含 Ctrl/Shift/Alt/Win 组合。</summary>
public sealed partial class KeybindPage : Page, ISettingsGamepad
{
    private bool _ready;

    /// <summary>是否处于呼出键位捕获模式（MainWindow 据此转发原始按键）</summary>
    public bool IsCapturing { get; private set; }
    private GamepadButtons _captured;
    private readonly DispatcherTimer _captureTimer = new() { Interval = TimeSpan.FromSeconds(10) };

    // 键盘呼出键捕获状态：_liveMods 累积当前按住的修饰键（XAML 兜底路径使用）
    private int _liveMods;
    private long _captureStartedAtMs;

    /// <summary>捕获目标：呼出键 / 键盘呼出键 / 全屏键</summary>
    private enum CaptureTarget { Summon, KeySummon, Fullscreen }
    private CaptureTarget _target;

    /// <summary>手柄焦点：0=呼出键 1=键盘呼出键 2=全屏键 3=恢复默认 4=基本操作卡</summary>
    private int _focus = BasicFocus;

    private Border[] _cards = default!;

    private const int BasicFocus = 4;
    private readonly ScrollingScrollOptions _scrollOptions = new(ScrollingAnimationMode.Disabled);

    private readonly Brush _lineIdle = LauncherPageTheme.Border;
    private readonly Brush _lineFocus = LauncherPageTheme.Accent;
    private SelectionGlow? _glow;

    public KeybindPage()
    {
        InitializeComponent();
        // 快捷映射卡片用手绘白框当光标：子控件（捕获按钮）拿到焦点时不再画系统焦点框
        FocusRing.Attach(this);
        if (Content is Panel root) _glow = SelectionGlow.Attach(root, viewport: PageScroller, themeBrush: LauncherPageTheme.Accent);
        _captureTimer.Tick += (_, _) => CancelCapture();
        RefreshShortcutLabels();

        ControlHelp.DrawController(ControllerDiagram);

        _cards = [CardSummon, CardKeySummon, CardFullscreen, CardReset, CardBasic];
        ApplyCardFocus();

        // 快捷映射四张卡：宽窗口两列，侧边栏窄窗口回成一列
        PageScroller.SizeChanged += (_, _) => LayoutCards();
        PageScroller.ViewChanged += (_, _) => _glow?.Refresh();
        PreviewKeyDown += OnCapturePreviewKeyDown;
        PreviewKeyUp += OnCapturePreviewKeyUp;

        // 布局完成后再复位：OnNavigatedTo 时元素尚未排列，滚动偏移不可用
        Loaded += (_, _) =>
        {
            LayoutCards();
            _focus = BasicFocus;
            ApplyCardFocus();
            PageScroller.ScrollTo(0, 0, _scrollOptions);
            Focus(FocusState.Programmatic); // 键盘方向键等价于手柄方向键（整卡切换）
        };
    }

    private const double TwoColumnMinWidth = 400;

    /// <summary>当前是否为两列布局（决定方向键的移动规则）</summary>
    private bool _twoColumn;

    /// <summary>按可用宽度重排快捷映射：正常/宽屏两列两行，极窄窗口单列四行</summary>
    private void LayoutCards()
    {
        if (MapGrid is null || PageScroller is null) return;
        var avail = PageScroller.ViewportWidth;
        if (avail <= 0) return;
        var two = avail >= TwoColumnMinWidth;
        _twoColumn = two;

        MapGrid.ColumnDefinitions[1].Width = two
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0);

        for (var i = 0; i < 4; i++)
        {
            Grid.SetRow(_cards[i], two ? i / 2 : i);
            Grid.SetColumn(_cards[i], two ? i % 2 : 0);
        }

        if (_ready)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_ready) ApplyCardFocus();
            });
        }
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _ready = true;
        _focus = BasicFocus;
        ApplyCardFocus();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _ready = false;
        _glow?.Hide();
        CancelCapture();
    }

    internal void RefreshShortcutLabels()
    {
        if (IsCapturing) return;
        var s = SettingsService.Current;
        CaptureText.Text = GamepadService.Describe(s.SummonCombo)
            + (s.KeyboardSummonKey == 0 || !string.IsNullOrWhiteSpace(s.LauncherHandheldButton)
                ? "" : " / " + KeySendService.Describe(s.KeyboardSummonKey, s.KeyboardSummonMods));
        var fs = s.FullscreenShortcut;
        FsCaptureText.Text = GamepadService.Describe(s.FullscreenCombo)
            + (fs.Key == 0 ? "" : " / " + KeySendService.Describe(fs.Key, fs.Mods));
        ClearFullscreenKey.Visibility = fs.Key == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (!string.IsNullOrWhiteSpace(s.LauncherHandheldButton))
        {
            KeyCaptureText.Text = HandheldButtonService.Describe(s.LauncherHandheldButton);
            if (MsiClawButton.Supported && HandheldButtonService.IsMsiClawButton(s.LauncherHandheldButton))
            {
                var isRight = HandheldButtonService.IsMsiClawRight(s.LauncherHandheldButton);
                var status = App.Main?.ClawButtonStatus ?? MsiClawButton.State.Off;
                KeyCaptureHint.Text = status switch
                {
                    MsiClawButton.State.Listening => isRight
                        ? "已接管 MSI Claw 右键，短按即刻呼出（保留长按功能）"
                        : "已接管 MSI Claw 左键，按下即刻呼出",
                    MsiClawButton.State.Denied => "需要管理员授权才能接管 Claw 键（重录可重新触发授权）",
                    MsiClawButton.State.Failed => isRight
                        ? "Claw 右键监听失败，请重试"
                        : "Claw 键接管失败，请检查 MSI Center M",
                    _ => "正在连接 MSI Claw 专用键…"
                };
            }
            else
            {
                KeyCaptureHint.Text = "已绑定掌机专用键，按下即刻呼出（点键帽可重录）";
            }
        }
        else
        {
            KeyCaptureText.Text = KeySendService.MappingLabel(0, s.KeyboardSummonKey, s.KeyboardSummonMods);
            KeyCaptureHint.Text = s.KeyboardSummonKey != 0 && s.KeyboardSummonMods == 0
                ? "短按即刻呼出，长按保留原功能；支持组合键与掌机专用键"
                : "按下即刻呼出，支持键盘组合键与微星 / ROG / GPD / 一号本等掌机专用键";
        }
    }

    public void HandleGamepad(GamepadButtons buttons)
    {
        if (!_ready || IsCapturing) return;

        // 两列布局下方向键按"上下走行、左右走列"移动，不能把左右合并到上下
        if (buttons.HasFlag(GamepadButtons.DPadUp)) Move(MoveDirection.Up);
        else if (buttons.HasFlag(GamepadButtons.DPadDown)) Move(MoveDirection.Down);
        else if (buttons.HasFlag(GamepadButtons.DPadLeft)) Move(MoveDirection.Left);
        else if (buttons.HasFlag(GamepadButtons.DPadRight)) Move(MoveDirection.Right);
        else if (buttons.HasFlag(GamepadButtons.A)) ActivateCapture();
    }

    /// <summary>录制态按键预览兜底（隧道阶段拦截，防止子按钮或 XYFocus 吞掉空格/回车/Tab/方向键，且兼容中文输入法 VK_PROCESSKEY）。</summary>
    private void OnCapturePreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!IsCapturing) return;
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            CancelCapture();
            e.Handled = true;
            return;
        }
        var rawVk = (int)e.Key;
        // 微星 Claw 按专用键时 EC 会伴随发一个无修饰的 vk=0xFF，交由 WMI / WinEvent 录为专用键
        if (MsiClawButton.Supported && rawVk == 0xFF && _liveMods == 0)
        {
            e.Handled = true;
            return;
        }
        if (!KeySendService.TryResolveCaptureKey(rawVk, e.KeyStatus.ScanCode, e.KeyStatus.IsExtendedKey, out var vk, out var extraMods))
            return;
        // 若用户刚用 Enter / 空格触发录制，忽略同一次长按产生的重复事件
        if (e.KeyStatus.WasKeyDown && vk is 0x0D or 0x20 && Environment.TickCount64 - _captureStartedAtMs < 400)
        {
            e.Handled = true;
            return;
        }
        e.Handled = true;
        var mod = KeySendService.ModFlag(vk);
        if (mod != 0)
        {
            _liveMods |= mod;
            UpdateCaptureModifierPreview();
            return;
        }
        FinishRawKeyboardCapture(vk, _liveMods | extraMods);
    }

    private void OnCapturePreviewKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (!IsCapturing) return;
        if (!KeySendService.TryResolveCaptureKey((int)e.Key, e.KeyStatus.ScanCode, e.KeyStatus.IsExtendedKey, out var vk, out _))
            return;
        var mod = KeySendService.ModFlag(vk);
        if (mod != 0)
        {
            _liveMods &= ~mod;
            e.Handled = true;
            UpdateCaptureModifierPreview();
        }
    }

    private void UpdateCaptureModifierPreview()
    {
        if (!IsCapturing) return;
        var parts = new List<string>(4);
        if ((_liveMods & KeySendService.ModCtrl) != 0) parts.Add("Ctrl");
        if ((_liveMods & KeySendService.ModShift) != 0) parts.Add("Shift");
        if ((_liveMods & KeySendService.ModAlt) != 0) parts.Add("Alt");
        if ((_liveMods & KeySendService.ModWin) != 0) parts.Add("Win");
        SetCaptureText(parts.Count > 0
            ? string.Join("+", parts) + " + …（Esc 取消）"
            : (_target == CaptureTarget.KeySummon ? "按键盘或掌机键（Esc 取消）" : "按手柄或键盘键（Esc 取消）"));
    }

    /// <summary>键盘等价操作：方向键=整卡切换，Enter/空格=捕获当前卡片键位。</summary>
    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        if (IsCapturing)
        {
            e.Handled = true;
            return;
        }
        if (!_ready) return;
        switch (e.Key)
        {
            case Windows.System.VirtualKey.Up:
                Move(MoveDirection.Up);
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Down:
                Move(MoveDirection.Down);
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Left:
                Move(MoveDirection.Left);
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Right:
                Move(MoveDirection.Right);
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Enter:
            case Windows.System.VirtualKey.Space:
                ActivateCapture();
                e.Handled = true;
                break;
        }
    }

    /// <summary>A 键：捕获当前卡片的键位；"恢复默认"卡则还原全部键位</summary>
    private void ActivateCapture()
    {
        switch (_focus)
        {
            case 0: StartCapture(CaptureTarget.Summon); break;
            case 1: StartCapture(CaptureTarget.KeySummon); break;
            case 2: StartCapture(CaptureTarget.Fullscreen); break;
            case 3: ResetDefaults(); break;
        }
    }

    private enum MoveDirection { Up, Down, Left, Right }

    /// <summary>方向键移动：两列布局下 ↑↓ 走同一列的上一行/下一行，←→ 走同行的左右；
    /// 单列布局下只有 ↑↓ 有效。基本操作卡是整行卡，上下移动都落在它上面。</summary>
    private void Move(MoveDirection dir)
    {
        var next = _focus;
        if (_twoColumn)
        {
            switch (dir)
            {
                case MoveDirection.Up:
                    if (_focus < 2) next = BasicFocus;
                    else if (_focus < BasicFocus) next = _focus - 2;
                    break;
                case MoveDirection.Down:
                    if (_focus == BasicFocus) next = 0;
                    else if (_focus < 2) next = _focus + 2;
                    break;
                case MoveDirection.Left:
                    if (_focus is 1 or 3) next = _focus - 1;
                    break;
                case MoveDirection.Right:
                    if (_focus is 0 or 2) next = _focus + 1;
                    break;
            }
        }
        else if (dir is MoveDirection.Up or MoveDirection.Down)
        {
            if (dir == MoveDirection.Up)
                next = _focus is 0 or BasicFocus ? BasicFocus : _focus - 1;
            else
                next = _focus == BasicFocus ? 0 : Math.Min(_focus + 1, BasicFocus - 1);
        }

        if (next != _focus) SelectCard(next);
    }

    private void SelectCard(int index)
    {
        _focus = index;
        ApplyCardFocus();

        BringSelectedCardIntoView(_cards[index]);
    }

    /// <summary>刷新选中样式：只有当前卡片有高亮描边与加亮底色</summary>
    private void ApplyCardFocus()
    {
        // 光标是卡片描边：撤掉可能残留的系统焦点框（如捕获按钮上的焦点框）
        FocusRing.HideCurrent(XamlRoot);
        for (var i = 0; i < _cards.Length; i++)
        {
            var on = i == _focus;
            _cards[i].BorderBrush = on ? _lineFocus : _lineIdle;
            _cards[i].Background = on ? LauncherPageTheme.AccentTint : LauncherPageTheme.Card;
        }
        if (_focus >= 0 && _focus < _cards.Length) _glow?.Show(_cards[_focus]);
        else _glow?.Hide();
    }

    /// <summary>小卡片滚动到完整可见，大卡片优先显示顶部。</summary>
    private void BringSelectedCardIntoView(FrameworkElement card)
    {
        // 将视口内的位置换算为绝对滚动偏移。
        PageScroller.UpdateLayout();


        const double margin = 12;
        var viewport = PageScroller.ViewportHeight;
        if (viewport <= 0) return;
        var top = PageScroller.VerticalOffset + card.TransformToVisual(PageScroller).TransformPoint(new Windows.Foundation.Point()).Y;
        var offset = PageScroller.VerticalOffset;
        if (card.ActualHeight + margin * 2 > viewport || top < offset + margin)
            offset = top - margin;
        else if (top + card.ActualHeight + margin > offset + viewport)
            offset = top + card.ActualHeight + margin - viewport;

        PageScroller.ScrollTo(0, Math.Clamp(offset, 0, PageScroller.ScrollableHeight), _scrollOptions);
        _glow?.Refresh();
    }


    private void OnCaptureClick(object sender, RoutedEventArgs e)
    {
        if (IsCapturing) return;
        SelectCard(0);
        StartCapture(CaptureTarget.Summon);
    }

    private void OnKeyCaptureClick(object sender, RoutedEventArgs e)
    {
        if (IsCapturing) return;
        SelectCard(1);
        StartCapture(CaptureTarget.KeySummon);
    }

    private void OnFsCaptureClick(object sender, RoutedEventArgs e)
    {
        if (IsCapturing) return;
        SelectCard(2);
        StartCapture(CaptureTarget.Fullscreen);
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        if (IsCapturing) return;
        SelectCard(3);
        ResetDefaults();
    }

    private void OnClearFullscreenKeyClick(object sender, RoutedEventArgs e)
    {
        if (IsCapturing) return;
        SettingsService.Update(s => s.FullscreenShortcut = default);
        App.Main?.SyncKeyboardHook();
        RefreshShortcutLabels();
    }

    /// <summary>还原全部键位到初始值（呼出=LT+RT，键盘=F7，全屏=Start+Select），保存并立即生效</summary>
    private void ResetDefaults()
    {
        if (IsCapturing) return;
        var d = new GameLocker.Models.AppSettings();   // 直接取模型里的默认值，避免硬编码
        if (SettingsService.Current.GetKeyboardShortcuts(includeDisabled: true)
            .Match(new(d.KeyboardSummonKey, d.KeyboardSummonMods), ShortcutAction.Launcher) is ShortcutAction.Dock or ShortcutAction.Library)
        {
            FloatingToastService.Show("默认键 F7 已用于卡包或底栏，请先修改对应快捷键", warning: true);
            return;
        }
        SettingsService.Update(s =>
        {
            s.SummonCombo = d.SummonCombo;
            s.FullscreenShortcut = default;
            s.FullscreenCombo = d.FullscreenCombo;
            s.KeyboardSummonKey = d.KeyboardSummonKey;
            s.KeyboardSummonMods = d.KeyboardSummonMods;
            s.LauncherHandheldButton = d.LauncherHandheldButton;
        });
        App.Main?.Gamepad.SetSummonCombo(d.SummonCombo);
        App.Main?.Gamepad.SetFullscreenCombo(d.FullscreenCombo);
        App.Main?.SyncKeyboardHook();
        RefreshShortcutLabels();
    }

    /// <summary>进入捕获模式：等待用户按下组合键、键盘键或掌机专用键。</summary>
    private void StartCapture(CaptureTarget target)
    {
        if (IsCapturing) return;
        IsCapturing = true;
        _target = target;
        _captured = GamepadButtons.None;
        _liveMods = 0;
        _captureStartedAtMs = Environment.TickCount64;
        var idleHint = target == CaptureTarget.KeySummon
            ? "按键盘或掌机键（Esc 取消）" : "按手柄或键盘键（Esc 取消）";
        SetCaptureText(idleHint);
        App.Main?.KeyboardHook.BeginCapture(
            (vk, mods) => DispatcherQueue.TryEnqueue(() => FinishRawKeyboardCapture(vk, mods)),
            () => DispatcherQueue.TryEnqueue(CancelCapture),
            preview => DispatcherQueue.TryEnqueue(() =>
            {
                if (!IsCapturing) return;
                SetCaptureText(string.IsNullOrEmpty(preview) ? idleHint : $"{preview}（Esc 取消）");
            }));
        OnScreenKeyboard.SetKeyCaptureCallback((vk, mods) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!IsCapturing) return;
                if (vk == 0x1B) CancelCapture();
                else FinishRawKeyboardCapture(vk, mods);
            }));
        if (target != CaptureTarget.Fullscreen)
            App.Main?.HandheldButtons.BeginCapture(
                id => DispatcherQueue.TryEnqueue(() => FinishHandheldCapture(id)));
        _captureTimer.Start();
        Focus(FocusState.Programmatic);
    }

    private void CancelCapture()
    {
        if (!IsCapturing) return;
        IsCapturing = false;
        _liveMods = 0;
        _captureTimer.Stop();
        OnScreenKeyboard.SetKeyCaptureCallback(null);
        App.Main?.KeyboardHook.EndCapture();
        App.Main?.HandheldButtons.EndCapture();
        RefreshShortcutLabels();
    }

    private void FinishRawKeyboardCapture(int vk, int mods)
    {
        if (!IsCapturing || vk == 0) return;
        CancelCapture();
        var action = _target == CaptureTarget.Fullscreen ? ShortcutAction.Fullscreen : ShortcutAction.Launcher;
        var key = new KeyboardShortcut(vk, mods);
        if (SettingsService.Current.GetKeyboardShortcuts(includeDisabled: true).Match(key, action) != null)
        {
            FloatingToastService.Show("该按键已用于其他快捷操作，请换一个按键", warning: true);
            return;
        }
        SettingsService.Update(cfg =>
        {
            if (action == ShortcutAction.Fullscreen)
            {
                cfg.FullscreenShortcut = key;
                return;
            }
            cfg.KeyboardSummonKey = vk;
            cfg.KeyboardSummonMods = mods;
            cfg.LauncherHandheldButton = "";
        });
        App.Main?.SyncKeyboardHook();
        RefreshShortcutLabels();
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    private void FinishHandheldCapture(string id)
    {
        if (!IsCapturing || !HandheldButtonService.IsValidId(id)) return;
        CancelCapture();
        App.Main?.KeyboardHook.ArmOemGuard(0, includeGameBar: HandheldButtonService.IsMsiClawRight(id));
        var s = SettingsService.Current;
        if ((s.GameLibraryEnabled || s.XboxBigScreenMode) && string.Equals(s.EffectiveGameLibraryHandheldButton, id, StringComparison.OrdinalIgnoreCase))
        {
            RefreshShortcutLabels();
            KeyCaptureHint.Text = "该掌机专用键已绑定为卡包呼出键，请换一个按键";
            return;
        }
        SettingsService.Update(cfg =>
        {
            cfg.LauncherHandheldButton = id;
        });
        App.Main?.SyncKeyboardHook();
        if (MsiClawButton.Supported && HandheldButtonService.IsMsiClawButton(id))
            App.Main?.SyncClawButton(retry: true);
        RefreshShortcutLabels();
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    private void SetCaptureText(string text)
    {
        switch (_target)
        {
            case CaptureTarget.Summon: CaptureText.Text = text; break;
            case CaptureTarget.KeySummon: KeyCaptureText.Text = text; break;
            default: FsCaptureText.Text = text; break;
        }
    }

    /// <summary>捕获模式下累积按下的按键（MainWindow 转发边沿）；键盘呼出键不走此路径</summary>
    public void CaptureButtons(GamepadButtons pressed)
    {
        if (!IsCapturing || _target == CaptureTarget.KeySummon) return;
        _captured |= pressed;
        var desc = GamepadService.Describe(_captured);
        SetCaptureText(desc == "未设置" ? "请按住组合键…" : desc);
    }

    /// <summary>所有键松开 → 结束捕获并保存（手柄呼出/全屏键；键盘呼出键由钩子或 OnKeyUp 收尾）</summary>
    public void NotifyAllReleased()
    {
        if (!IsCapturing || _target == CaptureTarget.KeySummon) return;
        if (_captured != GamepadButtons.None)
        {
            CancelCapture();
            if (_target == CaptureTarget.Summon)
            {
                App.Main?.Gamepad.SetSummonCombo(_captured);
                SettingsService.Update(s => s.SummonCombo = _captured);
            }
            else
            {
                App.Main?.Gamepad.SetFullscreenCombo(_captured);
                SettingsService.Update(s => s.FullscreenCombo = _captured);
            }
            RefreshShortcutLabels();
        }
        // 若一个键都没捕获到（误触），保持捕获模式等待真正按键
    }
}
