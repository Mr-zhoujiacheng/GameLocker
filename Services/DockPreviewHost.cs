using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Dispatching;

namespace GameLocker.Services;

/// <summary>
/// 底栏窗口预览：一个窗口一张卡，沿用主页抽屉的扇形手牌和底边滑动动画。
///
/// 卡面与 <see cref="GameLocker.MainPage.BuildDrawerCard"/> 完全同一套观感：
/// 强调色三段渐变、12 DIP 圆角、半透明白描边、标题行（窗口图标 + 标题 + 关闭 ×）；
/// 卡片按抽屉手牌的方式叠压、中间高两侧低、微微倾斜，鼠标移到哪张哪张就转正、放大、抬到最上层，
/// 再点一下才激活对应窗口（和抽屉手牌“先选中，再确认”的手感一致）。
///
/// 弹层是 WS_EX_LAYERED + WS_EX_NOACTIVATE + WS_EX_TOOLWINDOW 的逐像素透明窗口，
/// 不抢焦点、卡片外的区域完全透明。卡片里的窗口画面用 PrintWindow(PW_RENDERFULLCONTENT)
/// 抓取一张快照（不注入目标进程）；鼠标换到另一张卡时只刷新那一张，兼顾观感与开销。
/// 卡片状态与绘图只能在 UI 线程访问。OwnsWindow 可在鼠标钩子线程调用。
/// </summary>
internal static class DockPreviewHost
{
    private const string ClassName = "GameLockerDockPreview";

    // ---- 手牌几何（DIP，实际像素按 DPI 缩放；与 MainPage 抽屉手牌同源）----
    private const double CardWidthDip = 200;
    private const double CardHeightDip = FanCardStyle.Height;
    private const double HeaderDip = 38;
    private const double StepDip = FanCardStyle.MaxSpacing;
    private const double EdgeDropDip = FanCardStyle.EdgeDrop;
    private const double TiltDeg = FanCardStyle.Tilt;
    private const double HotScale = FanCardStyle.HotScale;
    private const double PopGapDip = 10;        // 弹出后卡底与底栏上沿的间隙
    private const double TopMarginDip = 36;     // 弹出卡顶部到窗口上缘的余量
    private const double PushDip = FanCardStyle.Push;
    private const double CornerDip = FanCardStyle.CornerRadius;
    private const double CloseDip = 26;
    private const double IconDip = 18;
    private const double ShadowMarginXDip = 42;
    internal const int MaxCards = 6;

    /// <summary>手牌动画时长与预览里抽屉手牌一致：300 ms。</summary>
    private const int AnimMs = FanCardStyle.SelectionMilliseconds;
    private const int AnimFrameMs = 16;

    private sealed class Card
    {
        public IntPtr Window;
        public string Title = "";
        public Bitmap? Snapshot;
        public Bitmap? Icon;
        /// <summary>动画只合成预绘制的卡面，描边与按钮一并缓存。</summary>
        public Bitmap? Face;
        public Bitmap? HotFace;
        public bool FaceDirty;
        public long SnapshotAt;
        /// <summary>异步快照版本：换卡时旧任务回来要丢弃。</summary>
        public int SnapshotVersion;
        /// <summary>添加卡片（开始按钮手牌）：没有窗口，点击后回调 CommandId。</summary>
        public bool IsCommand;
        public int CommandId;
        public string Subtitle = "";
        public RectangleF Rect;   // 未选中、未旋转时的窗口坐标
        public double Tilt;
        public int Z;
        /// <summary>从当前藏匿位置抬到"底栏上方 10 DIP"所需的高度（像素，已含两侧下沉差）。</summary>
        public float HotLiftPx;

        // 动画中的当前值与起止值：切换/弹出时在 300 ms 内按抽屉手牌的缓动插值
        public float Scale = 1f;
        public float Angle;
        public float Lift;
        public float Push;
        public float StartScale = 1f;
        public float StartAngle;
        public float StartLift;
        public float StartPush;
        public float TargetScale = 1f;
        public float TargetAngle;
        public float TargetLift;
        public float TargetPush;
    }

    private readonly record struct CardTarget(Card Card, int Index, bool Close);
    private readonly record struct TouchPress(int ScreenX, int ScreenY, CardTarget Target);

    private static readonly List<Card> Cards = [];
    private static readonly SemaphoreSlim CaptureGate = new(1);
    private static CancellationTokenSource? _previewLoad;
    private static TouchPress? _touchPress;
    private static volatile IntPtr _hwnd;
    private static bool _classRegistered;
    private static WndProc? _wndProc;

    /// <summary>UI 线程派发器：底栏的全局鼠标钩子线程会直接调 Hide()，GDI+ 资源必须回到 UI 线程释放。</summary>
    private static DispatcherQueue? _uiQueue;

    private static double _dpi = 1;
    private static int _windowX;
    private static int _windowY;
    private static int _windowW;
    private static int _windowH;
    private static int _hot = -1;
    private static bool _selectionMode;
    /// <summary>上一张弹出的卡：动画落下的 300 ms 内仍压在邻居上面，和抽屉手牌一致。</summary>
    private static int _lastHot = -1;
    private static IntPtr _dockHwnd;
    /// <summary>弹出卡底边在窗口内的 Y（底栏上沿上方 10 DIP）。</summary>
    private static int _hotBottomLocal;
    private static Action<int>? _onCommandPick;
    private static bool _renderingHooked;
    private static DispatcherQueueTimer? _frameFallback;
    private static long _lastFrame;
    private static bool _faceRefreshQueued;
    private static long _selectionStart;
    private static bool _animating;

    private static ColorBlend _cardGradient = null!;
    private static int[] _paintOrder = [];
    private static long? _slideStart;
    private static float _slideFromPx;
    private static float _slideOffsetPx;
    private static int _slideTravelPx;
    private static int _slideExitPx;
    private static int _presentedOffsetPx;
    private static volatile bool _dismissing;

    private static IntPtr _memDc;
    private static IntPtr _dib;
    private static IntPtr _oldBitmap;
    private static Graphics? _graphics;
    private static Bitmap? _surface;
    private static int _surfaceW;
    private static int _surfaceH;
    /// <summary>本次显示是否已经摆到屏幕并压到底栏后面（动画帧只更新像素，不再重复 SetWindowPos）。</summary>
    private static bool _placed;

    private static Font? _titleFont;
    private static double _fontDpi = -1;

    public static bool IsVisible => !_dismissing && OwnsWindow(_hwnd);
    public static bool IsVisibleFor(IntPtr dockHwnd) => IsVisible && _dockHwnd == dockHwnd;
    internal static double TouchScale => _dpi;

    /// <summary>供全局鼠标钩子比对 WindowFromPoint 的结果，不访问卡片状态。</summary>
    public static bool OwnsWindow(nint hwnd) => hwnd != IntPtr.Zero && hwnd == _hwnd && IsWindowVisible(hwnd);

    /// <summary>UI 线程：只命中可见卡面，保持与鼠标悬停使用的宽松 Contains 判定独立。</summary>
    public static bool HitTouch(int screenX, int screenY) => TryHitTouch(screenX, screenY, out _);

    /// <summary>UI 线程：在 Raw HID 按下时记录实际命中的卡片和按钮。</summary>
    public static bool BeginTouch(int screenX, int screenY)
    {
        CancelTouch();
        if (!TryHitTouch(screenX, screenY, out var target)) return false;
        _touchPress = new TouchPress(screenX, screenY, target);
        return true;
    }

    /// <summary>UI 线程：放弃当前卡片手势。</summary>
    public static void CancelTouch() => _touchPress = null;

    /// <summary>UI 线程：抬起仍命中同一张卡的同一区域时才响应轻触。</summary>
    public static void TapTouch(int pressX, int pressY, int screenX, int screenY)
    {
        var press = _touchPress;
        CancelTouch();
        if (press is not { } start || start.ScreenX != pressX || start.ScreenY != pressY
            || !TryHitTouch(screenX, screenY, out var target) || target != start.Target)
            return;

        if (SelectOnClick(target.Index)) return;
        if (target.Close) CloseCard(target.Index);
        else ActivateCard(target.Index);
    }

    /// <summary>手柄/键盘选卡：左右移动高亮，第一次选中会先把卡片弹出来。</summary>
    public static void SelectRelative(int delta)
    {
        if (_uiQueue is { } queue && !queue.HasThreadAccess)
        {
            queue.TryEnqueue(() => SelectRelative(delta));
            return;
        }
        if (Cards.Count == 0) return;
        if (_hot < 0)
            SetHot(delta < 0 ? Cards.Count - 1 : 0);
        else
            SetHot((_hot + delta + Cards.Count) % Cards.Count);
    }

    /// <summary>手柄 A：没有选中卡时先选中第一张（弹出）；已选中时打开这张。</summary>
    public static bool ActivateSelected()
    {
        if (_uiQueue is { } queue && !queue.HasThreadAccess)
        {
            queue.TryEnqueue(() => ActivateSelected());
            return true;
        }
        if (Cards.Count == 0) return false;
        if (_hot < 0)
        {
            SetHot(0);
            return true;
        }
        ActivateCard(_hot);
        return true;
    }

    private static void ActivateCard(int index)
    {
        if (index < 0 || index >= Cards.Count) return;
        var card = Cards[index];
        if (card.IsCommand)
        {
            var command = card.CommandId;
            var pick = _onCommandPick;
            Hide();
            pick?.Invoke(command);
            return;
        }
        var target = card.Window;
        Hide();
        ActivateWindow(target);
    }

    /// <summary>屏幕坐标是否落在预览层上（含卡片之间与到底栏之间的缝隙）。</summary>
    public static bool Contains(int x, int y)
    {
        if (!IsVisible) return false;
        var slack = Px(6);
        return y >= _windowY - slack && y <= _windowY + _windowH + slack
            && x >= _windowX - slack && x <= _windowX + _windowW + slack;
    }

    public static void HoverAt(int screenX, int screenY)
    {
        if (_selectionMode || !IsVisible) return;
        SetHot(IndexAtFan(screenX - _windowX, screenY - _windowY - _presentedOffsetPx));
    }

    /// <summary>
    /// 显示手牌；windows 为要展示的窗口（一个窗口 = 一张卡），anchorX 是底栏图标中心，
    /// dockTop/dockBottom 是底栏上/下沿，dockHwnd 用于将预览排在底栏后面。
    /// accent 是未指定抽屉颜色时的卡面强调色。
    /// </summary>
    public static void Show(IReadOnlyList<IntPtr> windows, string iconTarget, int anchorX, int anchorY,
        int dockTop, int dockBottom, IntPtr dockHwnd,
        double scale = 1, global::Windows.UI.Color? accent = null, bool selectionMode = false,
        Action? showAll = null)
    {
        if (windows.Count == 0) { Hide(); return; }

        try
        {
            _dpi = Math.Max(1, scale);
            EnsureWindow();

            _dockHwnd = dockHwnd;
            _onCommandPick = null;

            CleanupCards();
            var hasMore = windows.Count > MaxCards && showAll is not null;
            foreach (var window in windows.Take(hasMore ? MaxCards - 1 : MaxCards))
            {
                Cards.Add(new Card
                {
                    Window = window,
                    Title = TitleOf(window)
                });
            }
            var cards = Cards.ToArray();
            if (hasMore)
            {
                _onCommandPick = _ => showAll!();
                Cards.Add(new Card { Title = "更多窗口", Subtitle = $"查看全部 {windows.Count} 个窗口", IsCommand = true });
            }

            _selectionMode = selectionMode;
            Present(anchorX, anchorY, dockTop, dockBottom, accent);
            var load = _previewLoad = new CancellationTokenSource();
            _ = LoadCardIconsAsync(cards, iconTarget, load.Token);
            _ = LoadCardSnapshotsAsync(cards, load.Token);
            DebugLog.Write($"[底栏] 预览显示 idx={_hot} windows={Cards.Count} select={selectionMode} hand={_windowW}x{_windowH}");
        }
        catch (Exception ex)
        {
            DebugLog.Write("[底栏] 预览失败：" + ex);
            Hide();
        }
    }

    /// <summary>
    /// 开始按钮的手牌：两张添加卡片（自定义 / 小组件）。点击哪张就把 CommandId 回调给底栏。
    /// </summary>
    public static void ShowAddCards(int anchorX, int anchorY, int dockTop, int dockBottom, IntPtr dockHwnd,
        double scale, global::Windows.UI.Color accent, Action<int> onPick, bool selectionMode = false)
    {
        try
        {
            _dpi = Math.Max(1, scale);
            EnsureWindow();

            _dockHwnd = dockHwnd;
            _onCommandPick = onPick;

            CleanupCards();
            Cards.Add(new Card
            {
                Title = "自定义",
                Subtitle = "程序 · 文件夹 · 网址",
                IsCommand = true,
                CommandId = 0
            });
            Cards.Add(new Card
            {
                Title = "小组件",
                Subtitle = "音乐 · 天气 · 性能…",
                IsCommand = true,
                CommandId = 1
            });

            _selectionMode = selectionMode;
            Present(anchorX, anchorY, dockTop, dockBottom, accent);
            DebugLog.Write($"[底栏] 添加卡片显示 select={selectionMode} hand={_windowW}x{_windowH}");
        }
        catch (Exception ex)
        {
            DebugLog.Write("[底栏] 添加卡片失败：" + ex);
            Hide();
        }
    }

    private static void Present(int anchorX, int anchorY, int dockTop, int dockBottom, global::Windows.UI.Color? accent)
    {
        StopFrameLoop();
        ResetSlide();
        _animating = false;
        _lastHot = -1;
        _hot = -1;
        _placed = false;
        var settings = SettingsService.Current;
        var color = TileStyle.ParseTileColor(settings.DrawerColor) ?? accent
            ?? global::Windows.UI.Color.FromArgb(0xFF, 0x4C, 0xC2, 0xFF);
        var gradient = FanCardStyle.Gradient(color, settings.DrawerTransparent);
        _cardGradient = new ColorBlend
        {
            Colors = gradient.Select(stop => Color.FromArgb(stop.Color.A, stop.Color.R, stop.Color.G, stop.Color.B)).ToArray(),
            Positions = gradient.Select(stop => stop.Offset).ToArray()
        };
        Layout(anchorX, anchorY, dockTop, dockBottom);
        foreach (var card in Cards) BuildFaces(card);
        EnsureSurface(_windowW, _windowH);
        _slideFromPx = _slideOffsetPx = _slideTravelPx;
        Render(redraw: true);
        _slideStart = Stopwatch.GetTimestamp();
        StartFrameLoop();
    }

    public static void Dismiss()
    {
        if (_uiQueue is { } queue && !queue.HasThreadAccess)
        {
            queue.TryEnqueue(Dismiss);
            return;
        }
        if (!IsVisible) return;
        if (Cards.Count == 0 || _slideOffsetPx >= _slideTravelPx)
        {
            Hide();
            return;
        }

        _dismissing = true;
        SetWindowLong(_hwnd, GWL_EXSTYLE, PreviewExStyle | WS_EX_TRANSPARENT);
        _previewLoad?.Cancel();
        CancelTouch();
        _slideFromPx = _slideOffsetPx;
        if (_hot < 0 && !_animating) _slideExitPx = _slideTravelPx;
        _animating = false; // 滑出沿用最后一帧，滚动过程中无需再合成卡面。
        _slideStart = Stopwatch.GetTimestamp();
        StartFrameLoop();
    }

    private static void ResetSlide()
    {
        if (_dismissing)
            SetWindowLong(_hwnd, GWL_EXSTYLE, PreviewExStyle);
        _dismissing = false;
        _slideStart = null;
        _slideOffsetPx = 0;
    }

    public static void Hide()
    {
        // 鼠标钩子线程、启动器/底栏切换都可能直接调到这里；GDI+ 资源只能在 UI 线程释放
        if (_uiQueue is { } queue && !queue.HasThreadAccess)
        {
            queue.TryEnqueue(Hide);
            return;
        }
        try
        {
            StopFrameLoop();
            _animating = false;
            _hot = -1;
            _lastHot = -1;
            _placed = false;
            _onCommandPick = null;
            CleanupCards();
            DestroySurface();
            if (_hwnd != IntPtr.Zero) ShowWindow(_hwnd, SW_HIDE);
            ResetSlide();
        }
        catch { }
    }

    private static void CleanupCards()
    {
        _previewLoad?.Cancel();
        _previewLoad?.Dispose();
        _previewLoad = null;
        CancelTouch();
        foreach (var card in Cards)
        {
            card.Snapshot?.Dispose();
            card.Icon?.Dispose();
            card.Face?.Dispose();
            card.HotFace?.Dispose();
        }
        Cards.Clear();
    }

    private static void Layout(int anchorX, int anchorY, int dockTop, int dockBottom)
    {
        var n = Cards.Count;
        var cardW = Px(CardWidthDip);
        var cardH = Px(CardHeightDip);
        var step = Px(StepDip);
        var mid = (n - 1) / 2.0;
        var marginX = Px(ShadowMarginXDip);
        var windowBottom = dockBottom;
        var screenBottom = dockBottom;
        var y = dockTop - Px(PopGapDip) - (int)Math.Ceiling(cardH * HotScale) - Px(TopMarginDip);
        RECT? workArea = null;

        if (MonitorFromPoint(new POINT { X = anchorX, Y = anchorY }, MONITOR_DEFAULTTONEAREST) is var monitor
            && monitor != IntPtr.Zero)
        {
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                workArea = info.rcWork;
                screenBottom = info.rcMonitor.Bottom;
                y = Math.Max(y, info.rcWork.Top);
                windowBottom = Math.Max(windowBottom, info.rcWork.Bottom);
                if (n > 1)
                {
                    var available = info.rcWork.Right - info.rcWork.Left - cardW - marginX * 2;
                    step = Math.Clamp(available / (n - 1), 0, step);
                }
            }
        }

        _windowW = cardW + step * (n - 1) + marginX * 2;
        var x = anchorX - _windowW / 2;
        if (workArea is { } bounds)
            x = Math.Clamp(x, bounds.Left, Math.Max(bounds.Left, bounds.Right - _windowW));
        _windowX = x;
        _windowY = y;
        _windowH = Math.Max(1, windowBottom - y);
        _hotBottomLocal = dockTop - y - Px(PopGapDip);
        var restTop = dockTop - y - Px(FanCardStyle.ExposedHeight);
        // 整叠从显示器物理下沿升起，画面在工作区下沿裁切，避开系统任务栏。
        _slideTravelPx = screenBottom - y - restTop + Px(CornerDip);
        _slideExitPx = screenBottom - y;

        for (var i = 0; i < n; i++)
        {
            var dist = mid > 0 ? Math.Abs(i - mid) / mid : 0;
            var drop = (int)Math.Round(Math.Pow(dist, 2) * Px(EdgeDropDip));
            var card = Cards[i];
            var restBottom = restTop + drop + cardH;
            card.Rect = new RectangleF(
                marginX + i * step,
                restBottom - cardH,
                cardW,
                cardH);
            card.Tilt = (i - mid) * TiltDeg;
            card.HotLiftPx = restBottom - _hotBottomLocal;
            // 中间最高，越靠边越低（同抽屉手牌）
            card.Z = (int)Math.Max(1, 100 - Math.Ceiling(Math.Abs(i - mid)));

            card.Scale = 1f;
            card.Angle = (float)card.Tilt;
            card.Lift = 0f;
            card.Push = 0f;
            card.StartScale = card.TargetScale = 1f;
            card.StartAngle = card.TargetAngle = (float)card.Tilt;
            card.StartLift = card.TargetLift = 0f;
            card.StartPush = card.TargetPush = 0f;
        }
        _paintOrder = Enumerable.Range(0, n).OrderBy(i => Cards[i].Z).ToArray();
    }

    /// <summary>切换选中卡（含滑出所有卡），并启动 300 ms 手牌动画。</summary>
    private static void SetHot(int target)
    {
        if (target == _hot) return;
        _lastHot = _hot;
        _hot = target;
        BeginAnimation();
    }

    /// <summary>
    /// 切换/弹出动画：和主页抽屉手牌同一套参数——300 ms，旋转/推挤走 CubicEaseOut，
    /// 缩放/抬起走 BackEaseOut（振幅 0.3，带一点回弹过冲）。
    /// </summary>
    private static void BeginAnimation()
    {
        if (Cards.Count == 0) return;

        var n = Cards.Count;
        var push = Px(PushDip);
        for (var i = 0; i < n; i++)
        {
            var card = Cards[i];
            var hot = i == _hot;
            card.StartScale = card.Scale;
            card.StartAngle = card.Angle;
            card.StartLift = card.Lift;
            card.StartPush = card.Push;

            card.TargetScale = hot ? (float)HotScale : 1f;
            card.TargetAngle = hot ? 0f : (float)card.Tilt;
            card.TargetLift = hot ? card.HotLiftPx : 0f;
            card.TargetPush = _hot < 0 || hot
                ? 0f
                : Math.Sign(i - _hot) * Math.Max(0, 3 - Math.Abs(i - _hot)) / 3f * push;
        }

        if (_graphics is null)
        {
            ApplyAnimationTargets();
            Render(redraw: true);
            return;
        }

        _selectionStart = Stopwatch.GetTimestamp();
        _animating = true;
        StartFrameLoop();
    }

    /// <summary>跟 XAML 合成帧同步，不再靠 DispatcherQueueTimer 的 16ms 抖动。</summary>
    private static void StartFrameLoop()
    {
        if (_renderingHooked) return;
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnAnimationFrame;
        _renderingHooked = true;
        _lastFrame = Stopwatch.GetTimestamp();

        // 兜底：某些桌面合成场景下 Rendering 不触发时，仍用 16ms 计时器把动画推完
        if (_frameFallback is null && _uiQueue is { } queue)
        {
            _frameFallback = queue.CreateTimer();
            _frameFallback.Interval = TimeSpan.FromMilliseconds(AnimFrameMs);
            _frameFallback.IsRepeating = true;
            _frameFallback.Tick += (_, _) =>
            {
                var now = Stopwatch.GetTimestamp();
                if (Stopwatch.GetElapsedTime(_lastFrame, now).TotalMilliseconds >= AnimFrameMs - 1)
                    AnimTick(now);
            };
        }
        _frameFallback?.Start();
    }

    private static void StopFrameLoop()
    {
        _frameFallback?.Stop();
        if (!_renderingHooked) return;
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnAnimationFrame;
        _renderingHooked = false;
    }

    private static void OnAnimationFrame(object? sender, object e) => AnimTick(Stopwatch.GetTimestamp());

    private static void AnimTick(long now)
    {
        // 合成回调与计时器可能紧挨着触发，避免同一帧刷两次。
        if (Stopwatch.GetElapsedTime(_lastFrame, now).TotalMilliseconds < 4) return;
        _lastFrame = now;
        if (_slideStart is { } slideStart)
        {
            var t = Math.Min(1, Stopwatch.GetElapsedTime(slideStart, now).TotalMilliseconds / FanCardStyle.SlideMilliseconds);
            _slideOffsetPx = _dismissing
                ? Lerp(_slideFromPx, _slideExitPx, t * t * t)
                : Lerp(_slideFromPx, 0, CubicOut(t));
            if (t >= 1)
            {
                if (_dismissing)
                {
                    Hide();
                    return;
                }
                _slideStart = null;
            }
        }

        var redraw = _animating;
        if (redraw)
        {
            var t = Math.Min(1, Stopwatch.GetElapsedTime(_selectionStart, now).TotalMilliseconds / AnimMs);
            var move = CubicOut(t);
            var lift = BackOut(t);
            foreach (var card in Cards)
            {
                card.Angle = Lerp(card.StartAngle, card.TargetAngle, move);
                card.Push = Lerp(card.StartPush, card.TargetPush, move);
                card.Scale = Lerp(card.StartScale, card.TargetScale, lift);
                card.Lift = Lerp(card.StartLift, card.TargetLift, lift);
            }
            if (t >= 1)
            {
                _animating = false;
                _lastHot = -1;
            }
        }
        Render(redraw);
        if (!_animating && !_slideStart.HasValue)
        {
            StopFrameLoop();
            ScheduleFaceRefresh();
            RefreshHotSnapshot();
        }
    }

    private static void ApplyAnimationTargets()
    {
        foreach (var card in Cards)
        {
            card.Scale = card.TargetScale;
            card.Angle = card.TargetAngle;
            card.Lift = card.TargetLift;
            card.Push = card.TargetPush;
        }
    }

    private static double CubicOut(double t) => 1 - Math.Pow(1 - t, 3);

    /// <summary>WPF BackEase(EaseOut, Amplitude=0.3) 的等价缓动，会略微过冲再回弹。</summary>
    private static double BackOut(double t)
    {
        const double c1 = 0.3 * 1.70158;
        var p = t - 1;
        return 1 + (c1 + 1) * p * p * p + c1 * p * p;
    }

    private static float Lerp(float from, float to, double t) => (float)(from + (to - from) * t);

    private static void EnsureWindow()
    {
        _uiQueue ??= DispatcherQueue.GetForCurrentThread();
        if (_hwnd != IntPtr.Zero) return;

        if (!_classRegistered)
        {
            _wndProc = WindowProc;
            var wc = new WNDCLASSEX
            {
                cbSize = Marshal.SizeOf<WNDCLASSEX>(),
                style = 0,
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = GetModuleHandle(null),
                hCursor = LoadCursor(IntPtr.Zero, IDC_ARROW),
                hbrBackground = IntPtr.Zero,
                lpszClassName = ClassName
            };
            if (RegisterClassEx(ref wc) == 0)
                DebugLog.Write("[底栏] 预览窗口类注册失败 err=" + Marshal.GetLastWin32Error());
            _classRegistered = true;
        }

        _hwnd = CreateWindowEx(
            PreviewExStyle,
            ClassName, "", WS_POPUP,
            0, 0, 100, 100,
            IntPtr.Zero, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
            DebugLog.Write("[底栏] 预览窗口创建失败 err=" + Marshal.GetLastWin32Error());
    }

    // ---------------- 渲染 ----------------

    private static void EnsureSurface(int width, int height)
    {
        if (_memDc != IntPtr.Zero && _surfaceW == width && _surfaceH == height) return;
        DestroySurface();

        _memDc = CreateCompatibleDC(IntPtr.Zero);
        if (_memDc == IntPtr.Zero) return;

        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height,       // 自上而下，GDI+ 的坐标与窗口一致
                biPlanes = 1,
                biBitCount = 32,
                biCompression = BI_RGB
            }
        };
        _dib = CreateDIBSection(_memDc, ref bmi, DIB_RGB_COLORS, out var bits, IntPtr.Zero, 0);
        if (_dib == IntPtr.Zero) { DestroySurface(); return; }

        _oldBitmap = SelectObject(_memDc, _dib);
        // 直接合成到预乘 Alpha 的 DIB，供分层窗口提交。
        _surface = new Bitmap(width, height, width * 4, PixelFormat.Format32bppPArgb, bits);
        _graphics = Graphics.FromImage(_surface);
        _graphics.InterpolationMode = InterpolationMode.Bilinear;
        _graphics.CompositingQuality = CompositingQuality.HighSpeed;
        _graphics.PixelOffsetMode = PixelOffsetMode.Half;
        _surfaceW = width;
        _surfaceH = height;
    }

    private static void DestroySurface()
    {
        try { _graphics?.Dispose(); } catch { }
        _graphics = null;
        _surface?.Dispose();
        _surface = null;
        if (_memDc != IntPtr.Zero)
        {
            if (_oldBitmap != IntPtr.Zero) SelectObject(_memDc, _oldBitmap);
            if (_dib != IntPtr.Zero) DeleteObject(_dib);
            DeleteDC(_memDc);
        }
        _memDc = IntPtr.Zero;
        _dib = IntPtr.Zero;
        _oldBitmap = IntPtr.Zero;
        _surfaceW = 0;
        _surfaceH = 0;
    }

    private static void Render(bool redraw)
    {
        if (_graphics is not { } g || _hwnd == IntPtr.Zero) return;
        if (redraw)
        {
            g.Clear(Color.Transparent);
            foreach (var i in _paintOrder)
                if (i != _hot && i != _lastHot)
                    DrawCard(g, Cards[i], hot: false);
            if (_lastHot >= 0 && _lastHot != _hot) DrawCard(g, Cards[_lastHot], hot: false);
            if (_hot >= 0) DrawCard(g, Cards[_hot], hot: true);
            g.Flush(FlushIntention.Sync);
        }

        // 整叠滑动时复用已经合成的像素，逐帧只提交工作区底边以上的部分。
        var offset = Math.Clamp((int)Math.Round(_slideOffsetPx), 0, _windowH - 1);
        if (!redraw && _placed && offset == _presentedOffsetPx) return;
        var size = new SIZE { CX = _windowW, CY = _windowH - offset };
        var dst = new POINT { X = _windowX, Y = _windowY + offset };
        var src = new POINT { X = 0, Y = 0 };
        var blend = new BLENDFUNCTION
        {
            BlendOp = AC_SRC_OVER,
            SourceConstantAlpha = 255,
            AlphaFormat = AC_SRC_ALPHA
        };
        if (!UpdateLayeredWindow(_hwnd, IntPtr.Zero, ref dst, ref size, _memDc, ref src, 0, ref blend, ULW_ALPHA))
            return;
        _presentedOffsetPx = offset;
        if (!_placed)
        {
            ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
            // 底栏在预览上方，卡片从它后面滑出来。
            if (_dockHwnd != IntPtr.Zero)
                SetWindowPos(_hwnd, _dockHwnd, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            _placed = true;
        }
    }

    private const float FaceScale = 1.2f;

    private static void BuildFaces(Card card)
    {
        var w = Math.Max(1, (int)Math.Round(card.Rect.Width * FaceScale));
        var h = Math.Max(1, (int)Math.Round(card.Rect.Height * FaceScale));
        var rect = new RectangleF(0, 0, card.Rect.Width, card.Rect.Height);
        Bitmap? face = null;
        Bitmap? hotFace = null;
        try
        {
            face = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(face))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.ScaleTransform(w / rect.Width, h / rect.Height);
                DrawFaceContent(g, card, rect);
            }
            hotFace = face.Clone(new Rectangle(0, 0, w, h), PixelFormat.Format32bppPArgb);
            DrawCardChrome(face, card, rect, hot: false);
            DrawCardChrome(hotFace, card, rect, hot: true);
        }
        catch
        {
            face?.Dispose();
            hotFace?.Dispose();
            throw;
        }
        card.Face?.Dispose();
        card.HotFace?.Dispose();
        card.Face = face;
        card.HotFace = hotFace;
        card.FaceDirty = false;
    }

    private static void DrawFaceContent(Graphics g, Card card, RectangleF r)
    {
        using var path = RoundRect(r, Px(CornerDip));
        using (var fill = new LinearGradientBrush(r, Color.Black, Color.Black, LinearGradientMode.Vertical))
        {
            fill.InterpolationColors = _cardGradient;
            g.FillPath(fill, path);
        }

        // 内容区（窗口快照）先画，再画标题行，避免标题被图盖住
        var pad = Px(13);
        var header = Px(HeaderDip);
        var content = new RectangleF(r.Left + pad, r.Top + header, r.Width - pad * 2, r.Height - header - pad);
        var clipState = g.Save();
        try
        {
            using var contentPath = RoundRect(content, Px(8));
            g.SetClip(contentPath);
            if (card.IsCommand) DrawCommandContent(g, card, content);
            else DrawSnapshot(g, card, content);
        }
        finally { g.Restore(clipState); }

        // 标题行：窗口图标 + 标题
        var iconSize = Px(IconDip);
        var iconX = r.Left + Px(12);
        var iconY = r.Top + (header - iconSize) / 2f;
        if (card.IsCommand)
        {
            DrawPlus(g, iconX, iconY, iconSize, Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF));
        }
        else if (card.Icon is { } icon)
        {
            g.DrawImage(icon, new RectangleF(iconX, iconY, iconSize, iconSize));
        }
        else
        {
            using var iconPen = new Pen(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF), Math.Max(1, Px(1.2)));
            g.DrawRectangle(iconPen, iconX + 1, iconY + 2, iconSize - 2, iconSize - 3);
        }

        // 关闭 × 由 DrawCard 动态叠加，这里始终给右上角留出位置
        var textX = iconX + iconSize + Px(8);
        var textRight = r.Right - Px(12) - (card.IsCommand ? 0 : Px(CloseDip + 4));
        using (var sf = new StringFormat(StringFormatFlags.NoWrap)
               {
                   Trimming = StringTrimming.EllipsisCharacter,
                   Alignment = StringAlignment.Near,
                   LineAlignment = StringAlignment.Center
               })
        using (var titleBrush = new SolidBrush(Color.White))
        {
            g.DrawString(card.Title, TitleFont, titleBrush,
                new RectangleF(textX, r.Top, Math.Max(1, textRight - textX), header), sf);
        }
    }

    private static void DrawCard(Graphics g, Card card, bool hot)
    {
        if ((hot ? card.HotFace : card.Face) is not { } face) return;
        var r = card.Rect;
        var (sin, cos) = MathF.SinCos(card.Angle * (MathF.PI / 180f));
        var width = r.Width * card.Scale;
        var height = r.Height * card.Scale;
        // 围绕下边中心变换，DrawImage 只需要左上、右上、左下三个角。
        var left = r.Left + r.Width / 2f + card.Push - width / 2f * cos;
        var bottom = r.Bottom - card.Lift - width / 2f * sin;
        var topLeft = new PointF(left + height * sin, bottom - height * cos);
        g.DrawImage(face, [topLeft, new PointF(topLeft.X + width * cos, topLeft.Y + width * sin), new PointF(left, bottom)],
            new RectangleF(0, 0, face.Width, face.Height), GraphicsUnit.Pixel);
    }

    private static void DrawCardChrome(Bitmap face, Card card, RectangleF r, bool hot)
    {
        using var g = Graphics.FromImage(face);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(face.Width / r.Width, face.Height / r.Height);
        using var path = RoundRect(r, Px(CornerDip));
        using (var border = new Pen(
                   Color.FromArgb(hot ? FanCardStyle.HotBorderAlpha : FanCardStyle.RestBorderAlpha, 255, 255, 255),
                   Math.Max(1f, (float)((hot ? 3 : 1.5) * _dpi))))
        {
            border.Alignment = PenAlignment.Inset;
            g.DrawPath(border, path);
        }
        if (!hot || card.IsCommand) return;
        var close = CloseRect(r);
        using var pen = new Pen(Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF), Math.Max(1, Px(1.6)))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        var inset = close.Width * 0.32f;
        g.DrawLine(pen, close.Left + inset, close.Top + inset, close.Right - inset, close.Bottom - inset);
        g.DrawLine(pen, close.Right - inset, close.Top + inset, close.Left + inset, close.Bottom - inset);
    }

    /// <summary>和抽屉卡一样，把内容说明放在标题下方，图标作为浅色水印。</summary>
    private static void DrawCommandContent(Graphics g, Card card, RectangleF content)
    {
        var watermark = Px(46);
        DrawPlus(g, content.Right - watermark - Px(4), content.Top + Px(8), watermark,
            Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
        using var font = new Font(TitleFont.FontFamily, Math.Max(1, Px(12)), FontStyle.Regular, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF));
        using var sf = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };
        g.DrawString("· " + card.Subtitle, font, brush,
            new RectangleF(content.Left, content.Top + Px(4), content.Width, Px(22)), sf);
    }

    private static void DrawPlus(Graphics g, float x, float y, float size, Color color)
    {
        using var pen = new Pen(color, Math.Max(1, Px(2.4f)))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        var cx = x + size / 2f;
        var cy = y + size / 2f;
        g.DrawLine(pen, cx, y, cx, y + size);
        g.DrawLine(pen, x, cy, x + size, cy);
    }

    private static void DrawSnapshot(Graphics g, Card card, RectangleF content)
    {
        using var dark = new SolidBrush(Color.FromArgb(0xFF, 0x0E, 0x0F, 0x13));
        g.FillRectangle(dark, content);
        if (card.Snapshot is { Width: > 0, Height: > 0 } image)
        {
            // 保留完整窗口画面和原始宽高比。
            var scale = Math.Min(content.Width / image.Width, content.Height / image.Height);
            var width = image.Width * scale;
            var height = image.Height * scale;
            g.DrawImage(image, new RectangleF(content.Left + (content.Width - width) / 2,
                content.Top + (content.Height - height) / 2, width, height));
            return;
        }

        var minimized = IsIconic(card.Window);
        var hung = !minimized && IsHungAppWindow(card.Window);
        var iconSize = Math.Min(content.Width, content.Height) * 0.38f;
        var iconTop = content.Top + (content.Height - iconSize) / 2f - (minimized || hung ? Px(10) : 0);
        if (card.Icon is { } icon)
        {
            using var attrs = new ImageAttributes();
            attrs.SetColorMatrix(new ColorMatrix { Matrix33 = 0.18f });
            g.DrawImage(icon,
                Rectangle.Round(new RectangleF(
                    content.Left + (content.Width - iconSize) / 2f,
                    iconTop,
                    iconSize, iconSize)),
                0, 0, icon.Width, icon.Height, GraphicsUnit.Pixel, attrs);
        }
        if (minimized || hung)
        {
            using var font = new Font(TitleFont.FontFamily, Math.Max(1, Px(11)), FontStyle.Regular, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF));
            using var sf = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center
            };
            g.DrawString(minimized ? "已最小化" : "未响应", font, brush,
                new RectangleF(content.Left, content.Top + content.Height * 0.62f, content.Width, content.Height * 0.2f), sf);
        }
    }

    private static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        var d = radius * 2;
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static Font TitleFont
    {
        get
        {
            if (_titleFont is not null && Math.Abs(_fontDpi - _dpi) < 0.01) return _titleFont;
            _titleFont?.Dispose();
            FontFamily family;
            try { family = new FontFamily("Segoe UI Semibold"); }
            catch { family = new FontFamily("Segoe UI"); }
            _titleFont = new Font(family, Math.Max(8, Px(15)), FontStyle.Regular, GraphicsUnit.Pixel);
            family.Dispose();
            _fontDpi = _dpi;
            return _titleFont;
        }
    }

    // ---------------- 卡片输入 ----------------

    private static int CardZ(int index) => index == _hot ? 3000 : index == _lastHot ? 2000 : Cards[index].Z;

    private static bool TryHitTouch(int screenX, int screenY, out CardTarget target)
    {
        target = default;
        var hwnd = _hwnd;
        if (hwnd == IntPtr.Zero || Cards.Count == 0 || !_placed || _dismissing) return false;

        // 先用原生窗口命中排除盖住预览的底栏和其它窗口，再检查实际画出来的卡面。
        var point = new POINT { X = screenX, Y = screenY };
        if (WindowFromPoint(point) != hwnd || !ScreenToClient(hwnd, ref point)) return false;
        return TryHitCard(point.X, point.Y, out target);
    }

    private static bool TryHitCard(int x, int y, out CardTarget target)
    {
        target = default;
        if (x < 0 || x >= _windowW || y < 0 || y >= _windowH - _presentedOffsetPx) return false;
        // 与 Render 一样，层级相同时索引较大的卡片在上面。
        var bestIndex = -1;
        var bestZ = int.MinValue;
        for (var i = Cards.Count - 1; i >= 0; i--)
        {
            var z = CardZ(i);
            if (z <= bestZ) continue;

            var card = Cards[i];
            var local = ToCardPoint(card, x, y);
            if (!InCardFace(card.Rect, local)) continue;

            bestIndex = i;
            bestZ = z;
            target = new CardTarget(card, i, i == _hot && !card.IsCommand && CloseRect(card.Rect).Contains(local));
        }
        return bestIndex >= 0;
    }

    private static PointF ToCardPoint(Card card, int x, int y)
    {
        // 逆向应用 DrawCard 的推挤、抬起、旋转、缩放，使用当前动画帧而非目标位置。
        var cx = card.Rect.Left + card.Rect.Width / 2f;
        var by = card.Rect.Bottom;
        var dx = x - card.Push - cx;
        var dy = y + card.Lift - by;
        var (sin, cos) = MathF.SinCos(card.Angle * (MathF.PI / 180f));
        return new PointF(cx + (dx * cos + dy * sin) / card.Scale,
                          by + (dy * cos - dx * sin) / card.Scale);
    }

    private static bool InCardFace(RectangleF rect, PointF point)
    {
        if (!rect.Contains(point)) return false;
        // 与 RoundRect 同半径：只在四个圆角处需要进一步判断。
        var radius = Px(CornerDip);
        var dx = point.X - Math.Clamp(point.X, rect.Left + radius, rect.Right - radius);
        var dy = point.Y - Math.Clamp(point.Y, rect.Top + radius, rect.Bottom - radius);
        return dx * dx + dy * dy <= radius * radius;
    }

    private static bool SelectOnClick(int index)
    {
        // 长按/Y 弹出的卡片是两步：第一次点只把卡片弹出来，再点同一张才打开。
        if (!_selectionMode || index == _hot) return false;
        SetHot(index);
        return true;
    }

    private static void CloseCard(int index)
    {
        CloseWindow(Cards[index].Window);
        Hide();
    }

    private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (_dismissing) return DefWindowProc(hwnd, msg, wParam, lParam);
        if (DockNativeTouch.Handle(hwnd, msg, wParam)) return IntPtr.Zero;
        switch (msg)
        {
            case WM_LBUTTONUP:
                {
                    if (DockInputHook.IsPromotedTouch(GetMessageExtraInfo())) return IntPtr.Zero;
                    var x = SignedLoWord(lParam);
                    var y = SignedHiWord(lParam);
                    DebugLog.Write($"[底栏] 预览点击 {x},{y} hot={_hot} select={_selectionMode}");
                    if (!TryHitCard(x, y, out var target))
                    {
                        Hide();
                        return IntPtr.Zero;
                    }
                    if (SelectOnClick(target.Index)) return IntPtr.Zero;
                    if (target.Close) CloseCard(target.Index);
                    else ActivateCard(target.Index);
                    return IntPtr.Zero;
                }

            case WM_MBUTTONUP:
                {
                    if (TryHitCard(SignedLoWord(lParam), SignedHiWord(lParam), out var target) && !target.Card.IsCommand)
                        CloseCard(target.Index);
                    return IntPtr.Zero;
                }
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    /// <summary>按横坐标选中手牌里离鼠标最近的一张（叠压时也稳定；和抽屉手牌一致）。</summary>
    private static int IndexAtFan(int x, int y)
    {
        if (Cards.Count == 0) return -1;
        if (y < 0 || y > _windowH) return -1;

        // 已经弹出的卡有"粘性"：鼠标在这张卡的实际显示区域内移动时不换卡。
        // 否则从卡中间移向右上角关闭 × 的途中，横坐标会先越过邻居中心，卡一换、× 也跟着跑，
        // 永远点不到关闭。这里只认弹出后的矩形本身（略微外扩），不覆盖邻居露出来的区域。
        if (_hot >= 0 && InCardFace(Cards[_hot].Rect, ToCardPoint(Cards[_hot], x, y)))
            return _hot;

        var best = -1;
        var bestDist = double.MaxValue;
        for (var i = 0; i < Cards.Count; i++)
        {
            var r = Cards[i].Rect;
            var dist = Math.Abs(x - (r.Left + r.Width / 2));
            if (dist < bestDist) { bestDist = dist; best = i; }
        }
        return bestDist <= Cards[0].Rect.Width * 0.62 ? best : -1;
    }

    private static RectangleF CloseRect(RectangleF r)
    {
        var size = Px(CloseDip);
        return new RectangleF(r.Right - size - Px(6), r.Top + (Px(HeaderDip) - size) / 2f, size, size);
    }

    private static void ScheduleFaceRefresh()
    {
        if (_faceRefreshQueued || _animating || _slideStart.HasValue
            || Cards.FirstOrDefault(card => card.FaceDirty) is null || _uiQueue is not { } queue)
            return;
        _faceRefreshQueued = queue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _faceRefreshQueued = false;
            if (_animating || _slideStart.HasValue || Cards.FirstOrDefault(card => card.FaceDirty) is not { } card)
                return;
            BuildFaces(card);
            Render(redraw: true);
            ScheduleFaceRefresh();
        });
    }

    /// <summary>
    /// 换卡时异步刷新当前卡的快照：PrintWindow 不再卡在 UI 线程上，
    /// 动画可以立刻开始，快照回来后再替换卡面（旧任务用版本号丢弃）。
    /// </summary>
    private static void RefreshHotSnapshot()
    {
        if (_hot < 0 || _hot >= Cards.Count || _previewLoad is null) return;
        var card = Cards[_hot];
        if (card.Snapshot is not null && Environment.TickCount64 - card.SnapshotAt >= 1000)
            _ = LoadCardSnapshotsAsync([card], _previewLoad.Token);
    }

    private static async Task LoadCardIconsAsync(Card[] cards, string iconTarget, CancellationToken token)
    {
        if (_uiQueue is not { } queue) return;
        try
        {
            await Task.Run(async () =>
            {
                var preferAppIcon = AppWindows.AppIdOfTarget(iconTarget).Length > 0;
                using var appIcon = await LoadAppIconAsync(iconTarget).ConfigureAwait(false);
                foreach (var card in cards)
                {
                    token.ThrowIfCancellationRequested();
                    var icon = preferAppIcon && appIcon is not null
                        ? new Bitmap(appIcon)
                        : IconOf(card.Window) ?? (appIcon is null ? null : new Bitmap(appIcon));
                    if (icon is null) continue;
                    if (token.IsCancellationRequested || !queue.TryEnqueue(DispatcherQueuePriority.Low, () =>
                    {
                        if (token.IsCancellationRequested || !Cards.Contains(card))
                        {
                            icon.Dispose();
                            return;
                        }
                        card.Icon?.Dispose();
                        card.Icon = icon;
                        card.FaceDirty = true;
                        ScheduleFaceRefresh();
                    }))
                        icon.Dispose();
                }
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { DebugLog.Write("[底栏] 预览图标加载失败：" + ex.Message); }
    }

    private static async Task<Bitmap?> LoadAppIconAsync(string target)
    {
        try
        {
            var path = await IconExtractService.GetOrExtractIconPathAsync(target).ConfigureAwait(false);
            if (path is null) return null;
            using var bitmap = new Bitmap(path);
            return new Bitmap(bitmap); // 解码后解除缓存文件的占用
        }
        catch { return null; }
    }

    private static async Task LoadCardSnapshotsAsync(Card[] cards, CancellationToken token)
    {
        var queue = _uiQueue;
        if (queue is null) return;
        // Assign versions on the UI thread before any background work starts.
        var jobs = cards.Select(card => (Card: card, Version: ++card.SnapshotVersion,
            MaxSide: (int)Math.Ceiling(Math.Max(card.Rect.Width, card.Rect.Height) * FaceScale))).ToArray();
        try
        {
            await Task.Run(async () =>
            {
                await CaptureGate.WaitAsync(token);
                try
                {
                    foreach (var (card, version, maxSide) in jobs)
                    {
                        token.ThrowIfCancellationRequested();
                        var snapshot = CaptureWindow(card.Window, maxSide);
                        if (snapshot is null) continue;
                        if (token.IsCancellationRequested || !queue.TryEnqueue(DispatcherQueuePriority.Low, () =>
                        {
                            if (token.IsCancellationRequested || version != card.SnapshotVersion || !Cards.Contains(card))
                            {
                                snapshot.Dispose();
                                return;
                            }
                            card.Snapshot?.Dispose();
                            card.Snapshot = snapshot;
                            card.SnapshotAt = Environment.TickCount64;
                            card.FaceDirty = true;
                            ScheduleFaceRefresh();
                        }))
                        {
                            snapshot.Dispose();
                        }
                    }
                }
                finally { CaptureGate.Release(); }
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { DebugLog.Write("[底栏] 预览加载失败：" + ex.Message); }
    }

    // ---------------- 快照 / 图标 ----------------

    private static Bitmap? CaptureWindow(IntPtr window, int maxSide)
    {
        Bitmap? native = null;
        Bitmap? thumb = null;
        try
        {
            if (window == IntPtr.Zero || !IsWindow(window)) return null;
            // 最小化窗口的 PrintWindow 只有一块黑底和标题栏残影，改成绘制"已最小化"占位
            if (IsIconic(window)) return null;
            // 目标卡死时 PrintWindow 会同步等它处理 WM_PRINT，直接把底栏一起拖住
            if (IsHungAppWindow(window)) return null;
            if (!GetWindowRect(window, out var rect)) return null;
            var width = rect.Right - rect.Left;
            var height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0) return null;

            native = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(native))
            {
                var dc = g.GetHdc();
                try
                {
                    if (!PrintWindow(window, dc, PW_RENDERFULLCONTENT) && !PrintWindow(window, dc, 0))
                        return null;
                }
                finally { g.ReleaseHdc(dc); }
            }

            if (width <= maxSide && height <= maxSide)
            {
                var fullSize = native;
                native = null;
                return fullSize;
            }

            var scale = Math.Min((double)maxSide / width, (double)maxSide / height);
            thumb = new Bitmap(Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale)),
                PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(thumb))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(native, 0, 0, thumb.Width, thumb.Height);
            }
            var thumbnail = thumb;
            thumb = null;
            return thumbnail;
        }
        catch (Exception ex)
        {
            DebugLog.Write("[底栏] 预览快照失败：" + ex.Message);
            return null;
        }
        finally
        {
            thumb?.Dispose();
            native?.Dispose();
        }
    }

    private static Bitmap? IconOf(IntPtr window)
    {
        try
        {
            var handle = WindowIconOf(window);
            if (handle == IntPtr.Zero) return null;
            using var icon = Icon.FromHandle(handle);
            return icon.ToBitmap();
        }
        catch { return null; }
    }

    private static IntPtr WindowIconOf(IntPtr window)
    {
        try
        {
            if (window == IntPtr.Zero || !IsWindow(window)) return IntPtr.Zero;
            var icon = QueryWindowIcon(window, ICON_SMALL2);
            if (icon == IntPtr.Zero) icon = QueryWindowIcon(window, ICON_SMALL);
            if (icon == IntPtr.Zero) icon = GetClassLongPtr(window, GCLP_HICONSM);
            if (icon == IntPtr.Zero) icon = GetClassLongPtr(window, GCLP_HICON);
            return icon;
        }
        catch { return IntPtr.Zero; }
    }

    private static string TitleOf(IntPtr window)
    {
        var buffer = new StringBuilder(256);
        return GetWindowTextW(window, buffer, buffer.Capacity) > 0 ? buffer.ToString() : "（无标题）";
    }

    private static IntPtr QueryWindowIcon(IntPtr hwnd, int size) =>
        SendMessageTimeout(hwnd, WM_GETICON, size, IntPtr.Zero, 0x0003 /* SMTO_BLOCK | SMTO_ABORTIFHUNG */,
            30, out var icon) != IntPtr.Zero ? icon : IntPtr.Zero;

    private static async void ActivateWindow(IntPtr window)
    {
        try
        {
            if (window == IntPtr.Zero || !IsWindow(window)) return;
            await DockHost.WindowActions.RunAsync(async token =>
            {
                var result = await LaunchService.ActivateWindowAsync(window, token);
                if (!token.IsCancellationRequested)
                    DebugLog.Write($"[底栏] 预览激活 hwnd=0x{window.ToInt64():X} ok={result.Success}");
            });
        }
        catch (Exception ex) { DebugLog.Write("[底栏] 预览激活失败：" + ex.Message); }
    }

    private static void CloseWindow(IntPtr window)
    {
        try
        {
            if (window == IntPtr.Zero || !IsWindow(window)) return;
            PostMessage(window, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            DebugLog.Write($"[底栏] 预览关闭 hwnd=0x{window.ToInt64():X}");
        }
        catch (Exception ex) { DebugLog.Write("[底栏] 预览关闭失败：" + ex.Message); }
    }

    // ---------------- 几何 / 颜色 ----------------

    private static int Px(double dip) => (int)Math.Round(dip * Math.Max(1, _dpi));

    private static int SignedLoWord(IntPtr value) => (short)(value.ToInt64() & 0xFFFF);
    private static int SignedHiWord(IntPtr value) => (short)((value.ToInt64() >> 16) & 0xFFFF);

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    // ---------------- Win32 ----------------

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
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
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
        public int biSize;
        public int biWidth;
        public int biHeight;
        public short biPlanes;
        public short biBitCount;
        public int biCompression;
        public int biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public int biClrUsed;
        public int biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public int cbSize;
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

    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int PreviewExStyle = WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
    private const int GWL_EXSTYLE = -20;

    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int IDC_ARROW = 32512;
    private const int WM_GETICON = 0x007F;
    [DllImport("user32.dll")]
    private static extern nint GetMessageExtraInfo();

    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_MBUTTONUP = 0x0208;
    private const uint WM_CLOSE = 0x0010;
    private const int ICON_SMALL = 0;
    private const int ICON_SMALL2 = 2;
    private const int GCLP_HICON = -14;
    private const int GCLP_HICONSM = -34;

    private const uint ULW_ALPHA = 0x00000002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const byte AC_SRC_OVER = 0x00;
    private const byte AC_SRC_ALPHA = 0x01;
    private const uint DIB_RGB_COLORS = 0;
    private const int BI_RGB = 0;
    private const uint PW_RENDERFULLCONTENT = 0x00000002;

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsHungAppWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(IntPtr hwnd, ref POINT point);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hwnd, StringBuilder text, int count);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, int msg, nint wParam, IntPtr lParam,
        uint flags, uint timeout, out IntPtr result);

    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
    private static extern IntPtr GetClassLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dstDc, ref POINT dst, ref SIZE size,
        IntPtr srcDc, ref POINT src, int colorKey, ref BLENDFUNCTION blend, uint flags);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursor(IntPtr instance, int name);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT point, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr GetModuleHandle(string? name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO info, uint usage, out IntPtr bits,
        IntPtr section, uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);
}
