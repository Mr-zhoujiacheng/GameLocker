using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace GameLocker.Services;

/// <summary>
/// 页面级"选中框柔光"：在页面根 Grid 上盖一层不参与布局、不接收点击的 Canvas，
/// 用多层圆环围着当前光标控件画出由内向外渐隐的光晕。
/// 页面只需要在光标变化时调用 <see cref="Show"/> / <see cref="Hide"/>。
/// </summary>
internal sealed class SelectionGlow
{
    // 与主页磁贴选中框保持同一组参数（厚度 / 透明度）
    private static readonly double[] FullThickness = { 2, 5, 9, 14, 20 };
    private static readonly byte[] FullAlpha = { 0x40, 0x22, 0x14, 0x0A, 0x05 };
    // 紧凑档：整行卡片 / 输入框这类大控件用 3 环，避免"双层厚边框"抢过内容
    private static readonly double[] CompactThickness = { 3, 8, 15 };
    private static readonly byte[] CompactAlpha = { 0x26, 0x12, 0x06 };

    // 紧致档：底栏这种矮条用（空间小，环更紧、透明度更高，不然几乎看不见）
    private static readonly double[] TightThickness = { 2, 5, 9 };
    private static readonly byte[] TightAlpha = { 0x70, 0x38, 0x18 };

    /// <summary>光晕档位：Full = 主页磁贴同款 5 环；Compact = 表单里的大控件用 3 环</summary>
    public enum GlowProfile
    {
        Full,
        Tight,
        Compact
    }


    /// <summary>光标描边统一粗细（和主页磁贴选中框一致）</summary>
    public const double CursorThickness = 2.5;

    /// <summary>控件原本的描边粗细：光标移走时还原，避免把普通边框也变粗</summary>
    private sealed class RestThickness
    {
        public Thickness Value;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, RestThickness>
        Rest = new();

    private static Thickness ReadThickness(FrameworkElement element) => element switch
    {
        Control c => c.BorderThickness,
        Border b => b.BorderThickness,
        _ => new Thickness(0)
    };

    private static void WriteThickness(FrameworkElement element, Thickness value)
    {
        switch (element)
        {
            case Control c: c.BorderThickness = value; break;
            case Border b: b.BorderThickness = value; break;
        }
    }

    private readonly Canvas _layer = new() { IsHitTestVisible = false, IsTabStop = false };
    private readonly Border?[] _rings;
    private Border? _crispBorder;
    private bool _adjustTargetBorder;
    private bool _hasExplicitRadius;
    private Microsoft.UI.Xaml.Shapes.Path? _mechaFrame;
    private Microsoft.UI.Xaml.Shapes.Path? _cyberFrame;
    private Microsoft.UI.Xaml.Shapes.Path? _cyberRail;
    private Microsoft.UI.Xaml.Shapes.Path? _arcadeFrame;
    private Canvas? _comicFrame;
    private Canvas? _crtFrame;
    private Canvas? _crimsonFrame;
    private Canvas? _auroraFrame;
    private Canvas? _consoleFrame;
    private Models.TileTheme _consoleTheme;
    private bool _consoleLight;
    private bool _mechaStyle;
    private bool _cyberStyle;
    private bool _arcadeStyle;
    private bool _comicStyle;
    private bool _crtStyle;
    private bool _crimsonStyle;
    private bool _auroraStyle;
    private bool _consoleStyle;
    private bool _compactStyle;
    private readonly double[] _thickness;
    private readonly byte[] _alpha;
    private FrameworkElement? _target;
    private ScrollViewer? _host;
    private FrameworkElement? _viewport;
    private Rect? _drawnBounds;
    private Rect? _clipBounds;
    private double _drawnRadius;
    private double _radius = 8;
    /// <summary>光环颜色：页面默认白色；底栏等场景可指定蓝色</summary>
    private Windows.UI.Color _color = Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);
    private SolidColorBrush? _themeBrush;
    /// <summary>是否按滚动容器裁剪：底栏这种不滚动的容器要关掉，否则裁剪矩形算错会把光环整块裁没</summary>
    private bool _clipToScrollHost = true;

    private SelectionGlow(GlowProfile profile)
    {
        _thickness = profile switch
        {
            GlowProfile.Compact => CompactThickness,
            GlowProfile.Tight => TightThickness,
            _ => FullThickness
        };
        _alpha = profile switch
        {
            GlowProfile.Compact => CompactAlpha,
            GlowProfile.Tight => TightAlpha,
            _ => FullAlpha
        };
        _rings = new Border?[_thickness.Length];
    }

    /// <summary>在页面根 Grid 上挂一层光晕；根不是 Panel 时返回 null（页面自己判断）。</summary>
    public static SelectionGlow? Attach(Panel root, GlowProfile profile = GlowProfile.Full,
        Windows.UI.Color? color = null, bool clipToScrollHost = true, FrameworkElement? viewport = null,
        SolidColorBrush? themeBrush = null, bool adjustTargetBorder = false)
    {
        var glow = new SelectionGlow(profile);
        if (color is { } c) glow._color = c;
        glow._themeBrush = themeBrush;
        glow._adjustTargetBorder = adjustTargetBorder;
        if (themeBrush is not null) glow._layer.Tag = new WeakReference<SelectionGlow>(glow);
        glow._clipToScrollHost = clipToScrollHost;
        glow._viewport = viewport;
        Grid.SetRowSpan(glow._layer, 99);
        Grid.SetColumnSpan(glow._layer, 99);
        Canvas.SetZIndex(glow._layer, 1000);
        root.Children.Add(glow._layer);
        return glow;
    }

    /// <summary>光标控件所在的滚动容器：光晕层要按它的可视区裁剪，否则控件滚出视野后光晕会露在标题上</summary>
    private static ScrollViewer? FindAncestorScrollViewer(DependencyObject node)
    {
        for (var parent = VisualTreeHelper.GetParent(node); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is ScrollViewer sv) return sv;
        return null;
    }

    private static double ReadCornerRadius(FrameworkElement target) => target switch
    {
        Control control => control.CornerRadius.TopLeft,
        Border border => border.CornerRadius.TopLeft,
        _ => 0
    };

    /// <summary>把光晕贴到使用等圆角的控件上。</summary>
    public void Show(FrameworkElement target) => ShowInternal(target, ReadCornerRadius(target), explicitRadius: false);

    /// <summary>把光晕贴到控件上，也可显式指定圆角。</summary>
    public void Show(FrameworkElement target, double cornerRadius) => ShowInternal(target, cornerRadius, explicitRadius: true);

    private void ShowInternal(FrameworkElement target, double cornerRadius, bool explicitRadius)
    {
        if (!ReferenceEquals(_target, target))
        {
            Hide();
            _target = target;
            target.Loaded += OnTargetLoaded;
            target.Unloaded += OnTargetUnloaded;
            TrackTargetLayout(target);
        }
        _hasExplicitRadius = explicitRadius;
        _radius = cornerRadius;
        // 仅在显式开启时才修改目标 BorderThickness；默认走覆盖层绘制，避免改边框厚度触发布局重排或换行导致页面跳动。
        if (_adjustTargetBorder)
        {
            if (!Rest.TryGetValue(target, out var rest))
            {
                rest = new RestThickness { Value = ReadThickness(target) };
                Rest.Add(target, rest);
            }
            WriteThickness(target, new Thickness(PageCursorThickness));
        }
        Move();
    }

    /// <summary>普通控件完整滚入视口，大控件优先显示顶部。</summary>
    internal static void ScrollIntoView(ScrollViewer scroll, FrameworkElement target,
        double topMargin = 8, double bottomMargin = 8, bool disableAnimation = true)
    {
        var viewport = scroll.ViewportHeight;
        if (viewport <= 0 || target.ActualHeight <= 0 || !target.IsLoaded || !scroll.IsLoaded) return;
        double top;
        try
        {
            top = target.TransformToVisual(scroll).TransformPoint(new Point(0, 0)).Y;
        }
        catch (Exception)
        {
            return;
        }
        var delta = target.ActualHeight + topMargin + bottomMargin > viewport || top < topMargin
            ? top - topMargin
            : Math.Max(0, top + target.ActualHeight - viewport + bottomMargin);
        var offset = Math.Clamp(scroll.VerticalOffset + delta, 0, scroll.ScrollableHeight);
        if (Math.Abs(offset - scroll.VerticalOffset) > 0.5)
            scroll.ChangeView(null, offset, null, disableAnimation);
    }

    private void TrackTargetLayout(FrameworkElement target)
    {
        target.SizeChanged -= OnTargetSizeChanged;
        target.SizeChanged += OnTargetSizeChanged;
        SetScrollHost(FindAncestorScrollViewer(target));
    }

    private void SetScrollHost(ScrollViewer? host)
    {
        if (ReferenceEquals(_host, host)) return;
        if (_host is not null) _host.ViewChanged -= OnHostViewChanged;
        _host = host;
        if (_host is not null) _host.ViewChanged += OnHostViewChanged;
    }

    private void OnTargetSizeChanged(object sender, SizeChangedEventArgs e) => Move();

    private void OnHostViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        Move();
        if (!e.IsIntermediate)
            _layer.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Move);
    }

    private void OnTargetUnloaded(object sender, RoutedEventArgs e)
    {
        if (_target is not { } target) return;
        target.SizeChanged -= OnTargetSizeChanged;
        SetScrollHost(null);
        _drawnBounds = null;
        SetRingsVisible(false);
    }

    private void OnTargetLoaded(object sender, RoutedEventArgs e)
    {
        if (_target is not { } target) return;
        TrackTargetLayout(target);
        Move();
    }

    /// <summary>滚动后由页面主动刷新一次（程序化滚动时 ViewChanged 可能早于布局，自己那次算出来还是旧位置）</summary>
    public void Refresh() => Move();

    private double PageCursorThickness => _cyberStyle || _arcadeStyle || _comicStyle || _crtStyle || _crimsonStyle || _auroraStyle || _consoleStyle
        ? 0 : _mechaStyle ? 1 : _compactStyle ? 1.5 : CursorThickness;

    internal void SetPageStyle(Models.TileTheme theme)
    {
        var mecha = theme == Models.TileTheme.MechaWorkshop;
        var cyber = theme == Models.TileTheme.Cyberpunk;
        var arcade = theme == Models.TileTheme.PixelArcade;
        var comic = theme == Models.TileTheme.PopComic;
        var crt = theme == Models.TileTheme.RetroCrt;
        var crimson = theme == Models.TileTheme.CrimsonObsidian;
        var aurora = theme == Models.TileTheme.AuroraEmerald;
        var console = Models.AppSettings.IsBigScreenTileTheme(theme);
        var consoleLight = console && LauncherAppearance.UsesLightPages(theme);
        var compact = theme is Models.TileTheme.BlackGold or Models.TileTheme.NightVoyage
            or Models.TileTheme.NeonCyber or Models.TileTheme.WarmPaper or Models.TileTheme.SilverMist;
        if (_mechaStyle == mecha && _cyberStyle == cyber && _arcadeStyle == arcade
            && _comicStyle == comic && _crtStyle == crt
            && _crimsonStyle == crimson && _auroraStyle == aurora
            && _consoleStyle == console && (!console || (_consoleTheme == theme && _consoleLight == consoleLight))
            && _compactStyle == compact) return;
        _mechaStyle = mecha;
        _cyberStyle = cyber;
        _arcadeStyle = arcade;
        _comicStyle = comic;
        _crtStyle = crt;
        _crimsonStyle = crimson;
        _auroraStyle = aurora;
        if (_consoleFrame is not null && (!console || _consoleTheme != theme || _consoleLight != consoleLight))
        {
            _layer.Children.Remove(_consoleFrame);
            _consoleFrame = null;
        }
        _consoleStyle = console;
        _consoleTheme = theme;
        _consoleLight = consoleLight;
        _compactStyle = compact;
        if (_target is not null && _adjustTargetBorder) WriteThickness(_target, new Thickness(PageCursorThickness));
        _drawnBounds = null;
        SetRingsVisible(false);
        Move();
    }

    public void Hide()
    {
        if (_target is not null)
        {
            _target.SizeChanged -= OnTargetSizeChanged;
            _target.Unloaded -= OnTargetUnloaded;
            _target.Loaded -= OnTargetLoaded;
            if (_adjustTargetBorder && Rest.TryGetValue(_target, out var rest))
                WriteThickness(_target, rest.Value);
        }
        _target = null;
        SetScrollHost(null);
        _drawnBounds = null;
        _clipBounds = null;
        _layer.Clip = null;
        SetRingsVisible(false);
    }

    private void SetRingsVisible(bool visible)
    {
        if (_crispBorder is not null) _crispBorder.Visibility = Visibility.Collapsed;
        if (_mechaFrame is not null) _mechaFrame.Visibility = Visibility.Collapsed;
        if (_cyberFrame is not null) _cyberFrame.Visibility = Visibility.Collapsed;
        if (_cyberRail is not null) _cyberRail.Visibility = Visibility.Collapsed;
        if (_arcadeFrame is not null) _arcadeFrame.Visibility = Visibility.Collapsed;
        if (_comicFrame is not null) _comicFrame.Visibility = Visibility.Collapsed;
        if (_crtFrame is not null) _crtFrame.Visibility = Visibility.Collapsed;
        if (_crimsonFrame is not null) _crimsonFrame.Visibility = Visibility.Collapsed;
        if (_auroraFrame is not null) _auroraFrame.Visibility = Visibility.Collapsed;
        if (_consoleFrame is not null) _consoleFrame.Visibility = Visibility.Collapsed;
        foreach (var ring in _rings)
            if (ring is not null) ring.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Move()
    {
        if (_target is null) return;
        if (_target.ActualWidth <= 0 || _target.ActualHeight <= 0)
        {
            _drawnBounds = null;
            SetRingsVisible(false);
            return;
        }

        Rect rect;
        Rect? clip = null;
        try
        {
            rect = _target.TransformToVisual(_layer)
                .TransformBounds(new Rect(0, 0, _target.ActualWidth, _target.ActualHeight));
            // 光晕层在页面根部、不受滚动容器裁剪：这里按滚动可视区自己裁一次，
            // 否则控件滚出视野后白圈会盖在标题/导航条上
            if (_clipToScrollHost && (_viewport ?? _host) is { } host && host.ActualWidth > 0 && host.ActualHeight > 0)
            {
                var hostRect = host.TransformToVisual(_layer)
                    .TransformBounds(new Rect(0, 0, host.ActualWidth, host.ActualHeight));
                // 横向适度外扩以防满宽控件左右选中框与光晕被裁切；纵向在滚到顶/底且目标完整可见时也留出光晕余量，避免首尾控件上下被平切。
                var padX = _thickness.Length > 0 ? _thickness[^1] + 2 : 16;
                var maxW = _layer.ActualWidth > 0 ? _layer.ActualWidth : hostRect.Right + padX;
                var maxH = _layer.ActualHeight > 0 ? _layer.ActualHeight : hostRect.Bottom + padX;
                var left = Math.Max(0, hostRect.X - padX);
                var right = Math.Min(maxW, hostRect.Right + padX);
                var top = hostRect.Y;
                var bottom = hostRect.Bottom;
                if (host is ScrollViewer sv)
                {
                    if (sv.VerticalOffset <= 0.5 && rect.Top >= hostRect.Y - 1)
                        top = Math.Max(0, hostRect.Y - 10);
                    if (sv.VerticalOffset >= sv.ScrollableHeight - 0.5 && rect.Bottom <= hostRect.Bottom + 1)
                        bottom = Math.Min(maxH, hostRect.Bottom + 10);
                }
                clip = new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
            }
        }
        catch (InvalidOperationException)
        {
            _drawnBounds = null;
            SetRingsVisible(false);
            return;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            _drawnBounds = null;
            SetRingsVisible(false);
            return;
        }

        if (!Nullable.Equals(_clipBounds, clip))
        {
            _clipBounds = clip;
            _layer.Clip = clip is { } bounds ? new RectangleGeometry { Rect = bounds } : null;
        }
        var radius = _hasExplicitRadius ? _radius : ReadCornerRadius(_target);
        if (_drawnBounds is { } previous && previous.Equals(rect) && _drawnRadius == radius) return;
        _drawnBounds = rect;
        _drawnRadius = radius;
        _radius = radius;

        if (_cyberStyle)
        {
            DrawCyberFocus(rect);
            return;
        }

        if (_arcadeStyle)
        {
            if (_arcadeFrame is null)
            {
                _arcadeFrame = PixelArcadeVisuals.CreateCursor();
                _layer.Children.Add(_arcadeFrame);
            }
            _arcadeFrame.Data = PixelArcadeVisuals.CursorGeometry(rect.Width, rect.Height);
            Canvas.SetLeft(_arcadeFrame, rect.X);
            Canvas.SetTop(_arcadeFrame, rect.Y);
            _arcadeFrame.Visibility = Visibility.Visible;
            return;
        }

        if (_mechaStyle)
        {
            if (_mechaFrame is null)
            {
                _mechaFrame = MechaConsole.CreateFocusFrame();
                _layer.Children.Add(_mechaFrame);
            }
            MechaConsole.PositionFocusFrame(_mechaFrame, rect.Width, rect.Height);
            Canvas.SetLeft(_mechaFrame, rect.X);
            Canvas.SetTop(_mechaFrame, rect.Y);
            _mechaFrame.Visibility = Visibility.Visible;
            return;
        }

        if (_comicStyle)
        {
            if (_comicFrame is null)
            {
                _comicFrame = PopComicVisuals.CreateFocusOverlay();
                _layer.Children.Add(_comicFrame);
            }
            PopComicVisuals.PositionFocusOverlay(_comicFrame, rect.Width, rect.Height);
            Canvas.SetLeft(_comicFrame, rect.X);
            Canvas.SetTop(_comicFrame, rect.Y);
            _comicFrame.Visibility = Visibility.Visible;
            return;
        }

        if (_crtStyle)
        {
            if (_crtFrame is null)
            {
                _crtFrame = RetroCrtVisuals.CreateFocusOverlay();
                _layer.Children.Add(_crtFrame);
            }
            RetroCrtVisuals.PositionFocusOverlay(_crtFrame, rect.Width, rect.Height);
            Canvas.SetLeft(_crtFrame, rect.X);
            Canvas.SetTop(_crtFrame, rect.Y);
            _crtFrame.Visibility = Visibility.Visible;
            return;
        }

        if (_crimsonStyle)
        {
            if (_crimsonFrame is null)
            {
                _crimsonFrame = CrimsonBladeVisuals.CreateFocusOverlay();
                _layer.Children.Add(_crimsonFrame);
            }
            CrimsonBladeVisuals.PositionFocusOverlay(_crimsonFrame, rect.Width, rect.Height);
            Canvas.SetLeft(_crimsonFrame, rect.X);
            Canvas.SetTop(_crimsonFrame, rect.Y);
            _crimsonFrame.Visibility = Visibility.Visible;
            return;
        }

        if (_auroraStyle)
        {
            if (_auroraFrame is null)
            {
                _auroraFrame = AuroraPrismVisuals.CreateFocusOverlay();
                _layer.Children.Add(_auroraFrame);
            }
            AuroraPrismVisuals.PositionFocusOverlay(_auroraFrame, rect.Width, rect.Height, _radius);
            Canvas.SetLeft(_auroraFrame, rect.X);
            Canvas.SetTop(_auroraFrame, rect.Y);
            _auroraFrame.Visibility = Visibility.Visible;
            return;
        }

        if (_consoleStyle)
        {
            if (_consoleFrame is null)
            {
                _consoleFrame = ConsoleThemeVisuals.CreateFocusOverlay(_consoleTheme);
                _layer.Children.Add(_consoleFrame);
            }
            ConsoleThemeVisuals.PositionFocusOverlay(_consoleFrame, _consoleTheme, rect.Width, rect.Height, _radius);
            Canvas.SetLeft(_consoleFrame, rect.X);
            Canvas.SetTop(_consoleFrame, rect.Y);
            _consoleFrame.Visibility = Visibility.Visible;
            return;
        }

        if (!_adjustTargetBorder)
        {
            _crispBorder ??= new Border
            {
                IsHitTestVisible = false,
                BorderBrush = _themeBrush ?? new SolidColorBrush(_color)
            };
            if (_crispBorder.Parent is null) _layer.Children.Add(_crispBorder);
            _crispBorder.BorderBrush = _themeBrush ?? new SolidColorBrush(_color);
            _crispBorder.BorderThickness = new Thickness(2);
            _crispBorder.Width = rect.Width;
            _crispBorder.Height = rect.Height;
            _crispBorder.CornerRadius = new CornerRadius(_radius);
            Canvas.SetLeft(_crispBorder, rect.X);
            Canvas.SetTop(_crispBorder, rect.Y);
            _crispBorder.Visibility = Visibility.Visible;
        }
        var ringCount = _compactStyle ? Math.Min(2, _thickness.Length) : _thickness.Length;
        for (var i = 0; i < ringCount; i++)
        {
            var grow = _thickness[i];
            var ring = _rings[i] ??= new Border
            {
                IsHitTestVisible = false,
                BorderBrush = _themeBrush ?? new SolidColorBrush(
                    Windows.UI.Color.FromArgb(_alpha[i], _color.R, _color.G, _color.B)),
                Opacity = _themeBrush is null ? 1 : _alpha[i] / 255.0
            };
            if (ring.Parent is null) _layer.Children.Add(ring);

            ring.Width = rect.Width + grow * 2;
            ring.Height = rect.Height + grow * 2;
            ring.CornerRadius = new CornerRadius(_radius + grow);
            ring.BorderThickness = new Thickness(grow);
            Canvas.SetLeft(ring, rect.X - grow);
            Canvas.SetTop(ring, rect.Y - grow);
            ring.Visibility = Visibility.Visible;
        }
    }

    private void DrawCyberFocus(Rect rect)
    {
        if (_cyberFrame is null || _cyberRail is null)
        {
            _cyberFrame = new Microsoft.UI.Xaml.Shapes.Path
            {
                Stroke = new SolidColorBrush(CyberInventorySlot.FocusColor),
                StrokeThickness = 1.75
            };
            _cyberRail = new Microsoft.UI.Xaml.Shapes.Path { Fill = new SolidColorBrush(CyberInventorySlot.ActiveRail) };
            _layer.Children.Add(_cyberFrame);
            _layer.Children.Add(_cyberRail);
        }
        _cyberFrame.Data = CyberInventorySlot.CreateFocusMarks(rect.Width, rect.Height);
        _cyberRail.Data = CyberInventorySlot.CreateRail(rect.Width);
        Canvas.SetLeft(_cyberFrame, rect.X);
        Canvas.SetTop(_cyberFrame, rect.Y);
        Canvas.SetLeft(_cyberRail, rect.X);
        Canvas.SetTop(_cyberRail, rect.Y);
        _cyberFrame.Visibility = Visibility.Visible;
        _cyberRail.Visibility = Visibility.Visible;
    }
}
