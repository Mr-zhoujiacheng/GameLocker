using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace GameLocker;

public sealed partial class GameLibrarySettingsPage
{
    private int _galleryIndex;
    private bool _swipingGallery;
    private double _galleryPan;
    private double _galleryGap = 8;
    private long _galleryPointerReleasedAt;
    private Storyboard? _galleryMotion;
    private readonly TranslateTransform _galleryTrack = new();

    private void InitializeCardGallery()
    {
        PoolCardsPanel.RenderTransform = _galleryTrack;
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
    }

    private void OnGalleryPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(PageRoot).Position;
        var card = _poolSlots.Where(slot => slot.Button.Opacity > 0.18)
            .FirstOrDefault(slot => GetBoundsInRoot(slot.Button).Contains(point));
        if (card is not null || _poolSlots.Count > 1)
            OnCardPointerPressed(PoolPointerSurface, card?.CardId, DragSource.Pool, e);
    }

    private void OnGalleryWheel(object sender, PointerRoutedEventArgs e)
    {
        var pointer = e.GetCurrentPoint(PoolPointerSurface).Properties;
        if (_poolSlots.Count < 2 || !pointer.IsHorizontalMouseWheel) return;
        BrowseGallery(Math.Sign(pointer.MouseWheelDelta));
        e.Handled = true;
    }

    private double GallerySpacing => _poolCardWidth + _galleryGap;

    private void LayoutCardGallery(bool animate = false)
    {
        var width = PoolStage.ActualWidth;
        if (width <= 0) return;
        var fullWidth = Math.Max(0, _poolSlots.Count * GallerySpacing - _galleryGap);
        var maxOffset = Math.Max(0, fullWidth - width);
        var rowStart = Math.Max(0, (width - fullWidth) / 2);
        var selectedOffset = Math.Min(_galleryIndex * GallerySpacing, maxOffset);
        var target = -Math.Clamp(selectedOffset - _galleryPan, 0, maxOffset);
        for (var i = 0; i < _poolSlots.Count; i++)
        {
            var slot = _poolSlots[i];
            Canvas.SetLeft(slot.Button, rowStart + i * GallerySpacing);
            Canvas.SetTop(slot.Button, 1);
            slot.Button.Opacity = _isDragging && _dragSource == DragSource.Pool && slot.CardId == _dragCardId ? 0 : 1;
        }

        var from = _galleryTrack.X;
        _galleryMotion?.Stop();
        _galleryMotion = null;
        _galleryTrack.X = target;
        if (!animate || Math.Abs(from - target) < 1 || !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) return;
        var animation = new DoubleAnimation
        {
            From = from, To = target, Duration = new Duration(TimeSpan.FromMilliseconds(205)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(animation, _galleryTrack);
        Storyboard.SetTargetProperty(animation, "X");
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        _galleryMotion = storyboard;
        storyboard.Begin();
    }

    private void UpdateGallerySelection()
    {
        for (var i = 0; i < _poolSlots.Count; i++)
        {
            var current = i == _galleryIndex;
            var slot = _poolSlots[i];
            slot.Button.BorderBrush = current ? LauncherPageTheme.AccentBorder : slot.IdleBorder;
            slot.Button.BorderThickness = new Thickness(current ? 1.5 : 1);
            AutomationProperties.SetItemStatus(slot.Button, current ? "已选中" : "");
        }
    }

    private void BrowseGallery(int offset)
    {
        if (_busy || IsCapturing || _poolSlots.Count < 2 || offset == 0) return;
        SelectGalleryCard((_galleryIndex + offset + _poolSlots.Count) % _poolSlots.Count);
    }

    private void SelectGalleryCard(int index)
    {
        if (index < 0 || index >= _poolSlots.Count) return;
        if (_galleryIndex != index)
        {
            _galleryIndex = index;
            UpdateGallerySelection();
            LayoutCardGallery(animate: true);
        }
        SelectControl(_poolSlots[index].Button);
    }

    private void PanGallery(double pointerDelta)
    {
        _galleryPan = pointerDelta;
        LayoutCardGallery();
    }
}
