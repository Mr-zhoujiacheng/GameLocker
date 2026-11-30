using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace GameLocker.Services;

/// <summary>
/// 页面级"选中框柔光"：在页面根 Grid 上盖一层不参与布局、不接收点击的 Canvas，
/// 用多层白色圆环围着当前光标控件画出由内向外渐隐的光晕（和主页磁贴选中框同款）。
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


    /// <summary>光标描边的统一白色（页面自己的 CursorBrush 也用它，保证一致）</summary>
    public static readonly SolidColorBrush CursorBrush =
        new(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));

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
        Windows.UI.Color? color = null, bool clipToScrollHost = true, FrameworkElement? viewport = null)
    {
        var glow = new SelectionGlow(profile);
        if (color is { } c) glow._color = c;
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

    /// <summary>把光晕贴到使用等圆角的控件上。</summary>
    public void Show(FrameworkElement target) => Show(target, target switch
    {
        Control control => control.CornerRadius.TopLeft,
        Border border => border.CornerRadius.TopLeft,
        _ => 0
    });

    /// <summary>把光晕贴到控件上，也可显式指定圆角。</summary>
    public void Show(FrameworkElement target, double cornerRadius)
    {
        if (!ReferenceEquals(_target, target))
        {
            Hide();
            _target = target;
            target.Loaded += OnTargetLoaded;
            target.Unloaded += OnTargetUnloaded;
            TrackTargetLayout(target);
        }
        _radius = cornerRadius;
        // 描边统一成 2.5px（原本多细都先记下来，移走时还原）
        if (!Rest.TryGetValue(target, out var rest))
        {
            rest = new RestThickness { Value = ReadThickness(target) };
            Rest.Add(target, rest);
        }
        WriteThickness(target, new Thickness(CursorThickness));
        Move();
    }

    /// <summary>普通控件完整滚入视口，大控件优先显示顶部。</summary>
    internal static void ScrollIntoView(ScrollViewer scroll, FrameworkElement target,
        double topMargin = 8, double bottomMargin = 8, bool disableAnimation = true)
    {
        var viewport = scroll.ViewportHeight;
        if (viewport <= 0 || target.ActualHeight <= 0) return;
        var top = target.TransformToVisual(scroll).TransformPoint(new Point(0, 0)).Y;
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

    public void Hide()
    {
        if (_target is not null)
        {
            _target.SizeChanged -= OnTargetSizeChanged;
            _target.Unloaded -= OnTargetUnloaded;
            _target.Loaded -= OnTargetLoaded;
            if (Rest.TryGetValue(_target, out var rest))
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
                clip = hostRect;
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
        if (_drawnBounds is { } previous && previous.Equals(rect) && _drawnRadius == _radius) return;
        _drawnBounds = rect;
        _drawnRadius = _radius;

        for (var i = 0; i < _thickness.Length; i++)
        {
            var grow = _thickness[i];
            var ring = _rings[i] ??= new Border
            {
                IsHitTestVisible = false,
                BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(_alpha[i], _color.R, _color.G, _color.B))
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
}
