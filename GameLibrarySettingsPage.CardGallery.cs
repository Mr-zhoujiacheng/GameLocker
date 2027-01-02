using GameLocker.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace GameLocker;

public sealed partial class GameLibrarySettingsPage
{
    private const double GalleryAnimDurationMs = 240.0;

    private int _galleryIndex;
    private double _galleryPosition;
    private double _galleryTarget;
    private double _galleryDragStartPos;
    private double _galleryAnimFrom;
    private double _galleryAnimTo;
    private long _galleryAnimStartTick;
    private bool _galleryAnimating;
    private bool _swipingGallery;
    private int _galleryLastSwipeDir;
    private double _galleryGap = 14;
    private long _galleryPointerReleasedAt;
    private readonly List<Border> _galleryDots = [];

    private void InitializeCardGallery()
    {
        PoolStage.SizeChanged += (_, e) =>
        {
            PoolStage.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
            LayoutCardGallery();
        };
        PoolPointerSurface.PointerWheelChanged += OnGalleryWheel;
        PoolPointerSurface.PointerPressed += OnGalleryPointerPressed;
        PageRoot.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            if (_dragSource == DragSource.Pool) OnCardPointerMoved(e);
        }), handledEventsToo: true);
        PageRoot.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) =>
        {
            if (_dragSource == DragSource.Pool) OnCardPointerReleased(e);
        }), handledEventsToo: true);
        PoolPointerSurface.PointerCanceled += (_, e) => OnCardPointerInterrupted(PoolPointerSurface, e);
        PoolPointerSurface.PointerCaptureLost += (_, e) => OnCardPointerInterrupted(PoolPointerSurface, e);
        Unloaded += (_, _) => StopGalleryAnimation();
    }

    private double GalleryStepSpacing
    {
        get
        {
            var width = PoolStage?.ActualWidth ?? 0;
            if (width <= 0) return _poolCardWidth + _galleryGap;
            var ideal = _poolCardWidth * 1.04 + _galleryGap;
            var maxFit = Math.Max(_poolCardWidth * 0.76, (width - _poolCardWidth) / 2.25);
            return Math.Clamp(Math.Min(ideal, maxFit), _poolCardWidth * 0.74, _poolCardWidth * 1.24);
        }
    }

    private static int WrapGalleryIndex(int value, int count)
    {
        if (count <= 0) return 0;
        var mod = value % count;
        return mod < 0 ? mod + count : mod;
    }

    private static readonly Windows.UI.ViewManagement.UISettings GalleryUiSettings = new();
    private long _galleryLastWheelTick;
    private SolidColorBrush? _galleryAccentBrush;
    private SolidColorBrush? _galleryIdleDotBrush;
    private Color? _galleryChromeAccent;
    private bool _galleryChromeHasItems;

    private double ComputeCircularOffset(int cardIndex, double position, int count)
    {
        if (count <= 1) return 0;
        var raw = (cardIndex - position) % count;
        if (raw < 0) raw += count;
        if (count == 2)
            return _galleryLastSwipeDir > 0
                ? (raw > 1.0 ? raw - 2.0 : raw)
                : (raw >= 1.0 ? raw - 2.0 : raw);

        var half = count / 2.0;
        return raw >= half ? raw - count : raw;
    }

    private void OnGalleryPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_busy || IsCapturing || _poolSlots.Count == 0) return;
        var ptrPoint = e.GetCurrentPoint(PageRoot);
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !ptrPoint.Properties.IsLeftButtonPressed)
            return;

        StopGalleryAnimation();
        _galleryDragStartPos = _galleryPosition;

        var point = ptrPoint.Position;
        // 按视觉层级从前景到背景命中，确保居中主卡优先响应点击与上拖
        var card = _poolSlots
            .Where(slot => slot.Button.Opacity > 0.22)
            .OrderByDescending(slot => Canvas.GetZIndex(slot.Button))
            .FirstOrDefault(slot => GetBoundsInRoot(slot.Button).Contains(point));

        if (card is not null || _poolSlots.Count > 1)
            OnCardPointerPressed(PoolPointerSurface, card?.CardId, DragSource.Pool, e);
    }

    private void OnGalleryWheel(object sender, PointerRoutedEventArgs e)
    {
        if (_busy || IsCapturing || _poolSlots.Count < 2) return;
        var props = e.GetCurrentPoint(PoolPointerSurface).Properties;
        var delta = props.MouseWheelDelta;
        if (delta == 0) return;
        if (!props.IsHorizontalMouseWheel && ContentScroll.ScrollableHeight > 1.0) return;

        var now = Environment.TickCount64;
        if (now - _galleryLastWheelTick < 110)
        {
            e.Handled = true;
            return;
        }
        _galleryLastWheelTick = now;
        PlaySelectSound();
        BrowseGallery(props.IsHorizontalMouseWheel ? Math.Sign(delta) : (delta < 0 ? 1 : -1));
        e.Handled = true;
    }

    private void OnGalleryPrevClick(object sender, RoutedEventArgs e)
    {
        if (_busy || IsCapturing || _poolSlots.Count < 2) return;
        PlaySelectSound();
        BrowseGallery(-1);
    }

    private void OnGalleryNextClick(object sender, RoutedEventArgs e)
    {
        if (_busy || IsCapturing || _poolSlots.Count < 2) return;
        PlaySelectSound();
        BrowseGallery(1);
    }

    private void RebuildGalleryDots()
    {
        if (PoolDotsPanel is null) return;
        PoolDotsPanel.Children.Clear();
        _galleryDots.Clear();
        if (_poolSlots.Count <= 1) return;

        for (var i = 0; i < _poolSlots.Count; i++)
        {
            var dot = new Border
            {
                Width = 5,
                Height = 5,
                CornerRadius = new CornerRadius(2.5),
                Background = _galleryIdleDotBrush ??= new SolidColorBrush(Color.FromArgb(0x46, 0xFF, 0xFF, 0xFF)),
                VerticalAlignment = VerticalAlignment.Center
            };
            _galleryDots.Add(dot);
            PoolDotsPanel.Children.Add(dot);
        }
    }

    private void UpdateGalleryShowcaseChrome()
    {
        var packablePoolCount = 0;
        var lockedPoolCount = 0;
        foreach (var slot in _poolSlots)
        {
            var def = GameLibraryCardCatalog.Find(slot.CardId);
            if (GameLibraryCardCatalog.IsCardLocked(def)) lockedPoolCount++;
            else if (def is not null && !def.ComingSoon) packablePoolCount++;
        }
        var comingSoonPoolCount = _poolSlots.Count - packablePoolCount - lockedPoolCount;
        if (PoolCountBadge is not null)
        {
            var parts = new List<string>(3);
            if (packablePoolCount > 0) parts.Add($"{packablePoolCount} 张可装");
            if (lockedPoolCount > 0) parts.Add($"{lockedPoolCount} 张未解锁");
            if (comingSoonPoolCount > 0) parts.Add($"{comingSoonPoolCount} 张预告");
            PoolCountBadge.Text = parts.Count > 0 ? string.Join(" · ", parts) : "全部已装入";
        }

        var hasMultiple = _poolSlots.Count > 1;
        var hasItems = _poolSlots.Count > 0;
        var focusedCard = hasItems
            ? GameLibraryCardCatalog.Find(_poolSlots[Math.Clamp(_galleryIndex, 0, _poolSlots.Count - 1)].CardId)
            : null;
        var focusedLocked = GameLibraryCardCatalog.IsCardLocked(focusedCard);
        var focusedComingSoon = !focusedLocked && focusedCard?.ComingSoon == true;
        if (GalleryPrevButton is not null) GalleryPrevButton.Visibility = hasMultiple ? Visibility.Visible : Visibility.Collapsed;
        if (GalleryNextButton is not null) GalleryNextButton.Visibility = hasMultiple ? Visibility.Visible : Visibility.Collapsed;
        if (PoolSwipeHint is not null)
        {
            var showHint = hasItems && (_showcaseColumnWidth <= 0 || _showcaseColumnWidth >= 310);
            PoolSwipeHint.Visibility = showHint ? Visibility.Visible : Visibility.Collapsed;
            var compact = _showcaseColumnWidth is > 0 and < 450;
            PoolSwipeHint.Text = focusedLocked
                ? (hasMultiple ? $"◀ 滑选 · {LockedCardPrompt}" : LockedCardPrompt)
                : focusedComingSoon
                    ? (hasMultiple ? "◀ 滑选 · 近期上线，敬请期待" : "近期上线 · 敬请期待")
                    : (_stackCardAssembly
                        ? (hasMultiple ? (compact ? "◀ 滑选 · 上拖装入" : "◀ 左右滑选 · 上拖装入") : "点按或上拖装入")
                        : (hasMultiple ? (compact ? "◀ 滑选 · 点按装入" : "◀ 左右滑选 · 点按或拖入") : "点按或左拖装入"));
        }

        var accent = hasItems
            ? _poolSlots[Math.Clamp(_galleryIndex, 0, _poolSlots.Count - 1)].Accent
            : LauncherPageTheme.Accent.Color;

        var accentBrush = _galleryAccentBrush ??= new SolidColorBrush(accent);
        if (accentBrush.Color != accent) accentBrush.Color = accent;
        if (ShowcaseAccentBar is not null && !ReferenceEquals(ShowcaseAccentBar.Background, accentBrush))
            ShowcaseAccentBar.Background = accentBrush;

        if (_galleryChromeAccent != accent || _galleryChromeHasItems != hasItems)
        {
            _galleryChromeAccent = accent;
            _galleryChromeHasItems = hasItems;
            if (PoolSpotlightGlow is not null)
            {
                PoolSpotlightGlow.Background = new RadialGradientBrush
                {
                    Center = new Point(0.5, 0.08),
                    GradientOrigin = new Point(0.5, 0.02),
                    RadiusX = 0.56,
                    RadiusY = 0.72,
                    GradientStops =
                    {
                        new GradientStop { Color = Color.FromArgb(hasItems ? (byte)0x32 : (byte)0x16, accent.R, accent.G, accent.B), Offset = 0 },
                        new GradientStop { Color = Color.FromArgb(0x0A, accent.R, accent.G, accent.B), Offset = 0.55 },
                        new GradientStop { Color = Color.FromArgb(0x00, accent.R, accent.G, accent.B), Offset = 1 }
                    }
                };
            }

            if (PoolTrayHighlight is not null)
            {
                PoolTrayHighlight.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(1, 0),
                    GradientStops =
                    {
                        new GradientStop { Color = Color.FromArgb(0x00, accent.R, accent.G, accent.B), Offset = 0 },
                        new GradientStop { Color = Color.FromArgb(hasItems ? (byte)0xC0 : (byte)0x40, accent.R, accent.G, accent.B), Offset = 0.5 },
                        new GradientStop { Color = Color.FromArgb(0x00, accent.R, accent.G, accent.B), Offset = 1 }
                    }
                };
            }
        }

        var light = LauncherAppearance.UsesLightPages(SettingsService.Current.EffectiveTileTheme);
        var idleDotColor = light
            ? Color.FromArgb(0x40, 0x1A, 0x24, 0x36)
            : Color.FromArgb(0x46, 0xFF, 0xFF, 0xFF);
        var idleDotBrush = _galleryIdleDotBrush ??= new SolidColorBrush(idleDotColor);
        if (idleDotBrush.Color != idleDotColor) idleDotBrush.Color = idleDotColor;
        for (var i = 0; i < _galleryDots.Count; i++)
        {
            var active = i == _galleryIndex;
            _galleryDots[i].Width = active ? 16 : 5;
            _galleryDots[i].Background = active ? accentBrush : idleDotBrush;
        }
    }

    private void LayoutCardGallery()
    {
        if (PoolStage is null || _poolSlots.Count == 0) return;
        var width = PoolStage.ActualWidth;
        var height = PoolStage.ActualHeight;
        if (width <= 0 || height <= 0) return;

        var count = _poolSlots.Count;
        var centerX = width / 2.0;
        var baseLeft = centerX - _poolCardWidth / 2.0;
        var step = GalleryStepSpacing;
        var baseTop = Math.Max(12.0, (height - _poolCardHeight) / 2.0 - 5.0);
        var half = count / 2.0;
        var fadeStart = Math.Max(1.15, half - 0.36);

        for (var i = 0; i < count; i++)
        {
            var slot = _poolSlots[i];
            var rel = ComputeCircularOffset(i, _galleryPosition, count);
            var absRel = Math.Abs(rel);

            // 越靠近中心越放大、抬升并摆正；两侧自然退后形成展台陈列纵深，且保证顶部与托槽均不裁切
            var scale = Math.Clamp(1.05 - absRel * 0.16, 0.74, 1.05);
            var liftY = -4.0 + Math.Min(absRel, 2.2) * 10.5;
            var tilt = Math.Clamp(rel * 4.0, -9.0, 9.0);
            var opacity = Math.Clamp(1.0 - absRel * 0.24, 0.34, 1.0);
            if (count >= 3 && absRel > fadeStart)
            {
                var seamFade = Math.Clamp((half - absRel) / Math.Max(0.05, half - fadeStart), 0.0, 1.0);
                opacity *= seamFade;
            }

            var isDraggedSelf = _isDragging && _dragSource == DragSource.Pool &&
                string.Equals(slot.CardId, _dragCardId, StringComparison.OrdinalIgnoreCase);

            var curLeft = Canvas.GetLeft(slot.Button);
            if (double.IsNaN(curLeft) || Math.Abs(curLeft - baseLeft) > 0.5)
                Canvas.SetLeft(slot.Button, baseLeft);
            var curTop = Canvas.GetTop(slot.Button);
            if (double.IsNaN(curTop) || Math.Abs(curTop - baseTop) > 0.5)
                Canvas.SetTop(slot.Button, baseTop);
            var targetZ = 100 - (int)Math.Round(absRel * 28);
            if (Canvas.GetZIndex(slot.Button) != targetZ)
                Canvas.SetZIndex(slot.Button, targetZ);

            slot.Transform.TranslateX = rel * step;
            slot.Transform.ScaleX = scale;
            slot.Transform.ScaleY = scale;
            slot.Transform.Rotation = tilt;
            slot.Transform.TranslateY = liftY;
            slot.Button.Opacity = isDraggedSelf ? 0 : opacity;

            var focusBlend = Math.Clamp(1.0 - absRel * 1.45, 0.0, 1.0);
            slot.TopShimmer.Opacity = 0.25 + focusBlend * 0.75;
            slot.ActionPill.Opacity = focusBlend;
        }
    }

    private void UpdateGallerySelection()
    {
        for (var i = 0; i < _poolSlots.Count; i++)
        {
            var current = i == _galleryIndex;
            var slot = _poolSlots[i];
            slot.Button.BorderBrush = current ? LauncherPageTheme.AccentBorder : slot.IdleBorder;
            slot.Button.BorderThickness = new Thickness(current ? 1.5 : 1.0);
            AutomationProperties.SetItemStatus(slot.Button, current ? "已选中" : "");
        }
        UpdateGalleryShowcaseChrome();
    }

    /// <summary>按指定方向无限循环切换展示台卡片（offset &gt; 0 向左滑入下一张，offset &lt; 0 向右滑入上一张）。</summary>
    private void BrowseGallery(int offset)
    {
        if (_busy || IsCapturing || _poolSlots.Count < 2 || offset == 0) return;
        _galleryLastSwipeDir = Math.Sign(offset);
        var baseTarget = _galleryAnimating ? _galleryTarget : Math.Round(_galleryPosition);
        AnimateGalleryTo(baseTarget + offset);
    }

    /// <summary>点选侧边预览卡时，沿最短循环路径将其顺滑旋至展台中央。</summary>
    private void SelectGalleryCardByShortestPath(int targetIndex)
    {
        var count = _poolSlots.Count;
        if (targetIndex < 0 || targetIndex >= count) return;
        var rel = ComputeCircularOffset(targetIndex, Math.Round(_galleryPosition), count);
        var delta = (int)Math.Round(rel);
        if (delta == 0)
        {
            SelectControl(_poolSlots[targetIndex].Button);
            return;
        }
        PlaySelectSound();
        BrowseGallery(delta);
    }

    private void SelectGalleryCard(int index)
    {
        if (index < 0 || index >= _poolSlots.Count) return;
        var animated = false;
        if (_galleryIndex != index)
        {
            var rel = ComputeCircularOffset(index, _galleryPosition, _poolSlots.Count);
            if (Math.Abs(rel) > 0.01)
            {
                _galleryLastSwipeDir = rel >= 0 ? 1 : -1;
                AnimateGalleryTo(_galleryPosition + rel);
                animated = true;
            }
        }
        var targetBtn = _poolSlots[index].Button;
        if (!animated || _index < 0 || _index >= _items.Count || !ReferenceEquals(_items[_index].Control, targetBtn))
            SelectControl(targetBtn);
    }

    private void PanGallery(double pointerDelta)
    {
        if (_poolSlots.Count < 2) return;
        if (Math.Abs(pointerDelta) > 2)
            _galleryLastSwipeDir = pointerDelta < 0 ? 1 : -1;
        _galleryPosition = _galleryDragStartPos - pointerDelta / GalleryStepSpacing;
        var nearest = WrapGalleryIndex((int)Math.Round(_galleryPosition), _poolSlots.Count);
        if (nearest != _galleryIndex)
        {
            _galleryIndex = nearest;
            UpdateGallerySelection();
        }
        LayoutCardGallery();
    }

    private void SnapGalleryToPosition(double targetPosition)
    {
        if (_poolSlots.Count == 0) return;
        if (Math.Abs(targetPosition - _galleryPosition) > 0.01)
            _galleryLastSwipeDir = targetPosition > _galleryPosition ? 1 : -1;
        AnimateGalleryTo(targetPosition);
    }

    private void AnimateGalleryTo(double targetPosition)
    {
        var count = _poolSlots.Count;
        if (count == 0) return;

        _galleryTarget = targetPosition;
        var nextIndex = WrapGalleryIndex((int)Math.Round(targetPosition), count);
        var indexChanged = nextIndex != _galleryIndex;
        _galleryIndex = nextIndex;
        if (indexChanged) UpdateGallerySelection();

        var animationsEnabled = true;
        try { animationsEnabled = GalleryUiSettings.AnimationsEnabled; }
        catch { }

        if (!animationsEnabled || Math.Abs(_galleryPosition - targetPosition) < 0.004)
        {
            StopGalleryAnimation();
            _galleryPosition = _galleryIndex;
            _galleryTarget = _galleryIndex;
            LayoutCardGallery();
            SyncGalleryCursorIfInPool();
            return;
        }

        _galleryAnimFrom = _galleryPosition;
        _galleryAnimTo = targetPosition;
        _galleryAnimStartTick = Environment.TickCount64;
        if (!_galleryAnimating)
        {
            _galleryAnimating = true;
            CompositionTarget.Rendering += OnGalleryAnimationFrame;
        }
        SyncGalleryCursorIfInPool();
    }

    private void OnGalleryAnimationFrame(object? sender, object e)
    {
        if (!_galleryAnimating || _poolSlots.Count == 0)
        {
            StopGalleryAnimation();
            return;
        }

        var elapsed = Environment.TickCount64 - _galleryAnimStartTick;
        var t = Math.Clamp(elapsed / GalleryAnimDurationMs, 0.0, 1.0);
        if (t >= 1.0)
        {
            StopGalleryAnimation();
            // 归一化回 [0, count)，避免长时间连续左滑导致浮点漂移
            _galleryPosition = _galleryIndex;
            _galleryTarget = _galleryIndex;
            LayoutCardGallery();
            return;
        }

        // Cubic ease-out 顺滑阻尼回弹感
        var eased = 1.0 - Math.Pow(1.0 - t, 3.0);
        _galleryPosition = _galleryAnimFrom + (_galleryAnimTo - _galleryAnimFrom) * eased;
        LayoutCardGallery();
    }

    private void StopGalleryAnimation()
    {
        if (!_galleryAnimating) return;
        _galleryAnimating = false;
        CompositionTarget.Rendering -= OnGalleryAnimationFrame;
    }

    private void SyncGalleryCursorIfInPool()
    {
        if (_ready && _items.Count > 0 && _index >= 0 && _index < _items.Count
            && _items[_index].Zone == NavZone.CardPool && _galleryIndex < _poolSlots.Count)
        {
            SelectControl(_poolSlots[_galleryIndex].Button);
        }
    }
}
