using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace GameLocker;

public sealed partial class MainPage
{
    // 手动页号随配置保存。自动副页只记录它在手动页内的位置。
    private int _page;
    private int _pagePart;
    private int _visiblePageIndex;
    private List<HomePageSlice> _homePages = [];
    private HomeTileGrid? _layoutGrid;
    private bool _resizeQueued;
    private DispatcherTimer? _homePageNavigationTimer;
    private bool _homePageNavigationHovered;
    private bool _homePageNavigationPending;

    private static bool HomeViewportLocked =>
        SettingsService.Current.StartMenuMode || SettingsService.Current.SidebarSide == DockSide.Center;

    internal void ApplyHomeViewportMode()
    {
        var visibility = HomeViewportLocked ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden;
        if (TileScroll.VerticalScrollBarVisibility == visibility) return;
        TileScroll.ChangeView(null, 0, null, true);
        TileScroll.VerticalScrollMode = HomeViewportLocked ? ScrollMode.Disabled : ScrollMode.Auto;
        TileScroll.VerticalScrollBarVisibility = visibility;
        _layoutGrid = null;
        QueueResizeLayout();
    }

    private static int SavedPageCount() => Math.Max(1, SettingsService.Current.HomePageCount);

    private LaunchItem? SelectedHomeTile() =>
        _selected >= 0 && _selected < _display.Count ? _display[_selected].item : null;

    // 保底上下留白（由 HomeHeaderRow / 底栏留白让出，不扣减行数容量）：
    // 确保首行与末行磁贴在 1.028× 选中微抬叠加外层柔光时也不会被 TileScroll 顶/底视口边缘裁切。
    private const double MinTileVerticalInset = 8;
    private double _tileTopInset;

    private bool TryMeasureHomeGrid(out double width, out HomeTileGrid grid)
    {
        width = TileAvailWidth();
        var height = TileArea.ActualHeight - TileScroll.Padding.Top - TileScroll.Padding.Bottom - MinTileVerticalInset * 2;
        grid = default;
        if (width <= 0 || height <= 0) return false;
        grid = HomeTileGrid.Measure(width, height, Unit, Gap);
        return true;
    }

    private HomePageSlice BuildHomePage(HomeTileGrid grid, LaunchItem? follow)
    {
        var previousSelection = follow ?? SelectedHomeTile();
        var addSelected = _moving && _addTile is not null && _selected == _display.Count;
        var savedPageCount = SavedPageCount();
        var previousPageCount = _homePages.Count;
        var previousPageIndex = _visiblePageIndex;
        _page = Math.Clamp(_page, 0, savedPageCount - 1);
        _homePages = HomePageLayout.Build(_items, savedPageCount, grid, _expanded);

        var samePage = _homePages.FindLastIndex(page => page.SourcePage == _page && page.Part <= _pagePart);
        var selectedPage = follow is null ? -1 : _homePages.FindIndex(page =>
            page.SourcePage == _page && page.Tiles.Any(tile => ReferenceEquals(tile.Item, follow)));
        _visiblePageIndex = selectedPage >= 0 ? selectedPage : samePage;
        var current = _homePages[_visiblePageIndex];
        var partChanged = _pagePart != current.Part;
        _pagePart = current.Part;
        if (App.Main is { } main) main.CurrentHomePage = current.SourcePage;

        _display.Clear();
        foreach (var tile in current.Tiles) _display.Add((tile.Item, tile.Group));
        var index = _display.FindIndex(tile => ReferenceEquals(tile.item, previousSelection));
        if (index >= 0) _selected = index;
        else if (addSelected) _selected = _display.Count;
        else _selected = Math.Clamp(_selected, 0, Math.Max(0, _display.Count - 1));
        _marked.RemoveAll(item => !_display.Contains((item, null)));
        if (_grabbed is not null && !_display.Contains((_grabbed, null))) _grabbed = null;
        if (partChanged) TileScroll.ChangeView(null, 0, null, true);

        var hasMorePages = _homePages.Count > 1;
        HomePageNavigationZone.Visibility = hasMorePages ? Visibility.Visible : Visibility.Collapsed;
        HomePagePosition.Text = $"{_visiblePageIndex + 1} / {_homePages.Count}";
        if (!hasMorePages) HideHomePageNavigation();
        else if (_homePages.Count != previousPageCount || _visiblePageIndex != previousPageIndex)
            ShowHomePageNavigation();
        return current;
    }

    private void QueueResizeLayout()
    {
        if (_resizeQueued) return;
        _resizeQueued = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _resizeQueued = false;
            if (_imagesReleased)
            {
                _layoutPendingWhileHidden = true;
                return;
            }
            if (_pageAnimating || _groupAnimating || !TryMeasureHomeGrid(out var width, out var grid)) return;
            if (_layoutGrid != grid)
            {
                LayoutTiles(follow: _inDrawer ? null : SelectedHomeTile());
                return;
            }
            PositionPlacedHomeTiles(width, grid);
            UpdateSelectionHalo(animateScale: false);
            PositionMascot();
        });
    }

    private void PositionPlacedHomeTiles(double availableWidth, HomeTileGrid grid)
    {
        var pitch = (Unit + grid.Gap) * grid.Scale;
        var availH = TileArea.ActualHeight - TileScroll.Padding.Top - TileScroll.Padding.Bottom;
        var gridHeight = grid.Rows * pitch - grid.Gap * grid.Scale;
        _tileTopInset = Math.Clamp((availH - gridHeight) / 2, MinTileVerticalInset, 14);
        var usedWidth = 0.0;
        foreach (var (tile, column, _) in _placedTiles)
            if (!ReferenceEquals(tile, _addTile)) usedWidth = Math.Max(usedWidth, column * pitch + tile.Width);
        if (usedWidth == 0 && _addTile is not null) usedWidth = _addTile.Width;
        var offset = Math.Max(0, (availableWidth - usedWidth) / 2);
        foreach (var (tile, column, row) in _placedTiles)
        {
            Canvas.SetLeft(tile, offset + column * pitch);
            Canvas.SetTop(tile, _tileTopInset + row * pitch);
        }

        var rightInset = Math.Max(0, availableWidth - offset - usedWidth);
        // 主页贴齐磁贴右沿。副页的磁贴组偏窄时，提示保留在视口右上角。
        var alignToTiles = usedWidth > 0 && (_visiblePageIndex == 0 || rightInset < pitch / 2);
        FitHomeHintToViewport(availableWidth, offset, alignToTiles ? rightInset : 0);
        // ScrollViewer may reposition the canvas after the tiles have been measured.
        TileHost.LayoutUpdated -= OnMascotBoardArranged;
        TileHost.LayoutUpdated += OnMascotBoardArranged;
    }

    private void ShowHomePageNavigation()
    {
        if (_homePages.Count <= 1 || !IsLoaded || App.Main is not { IsShown: true } main || !main.IsCurrentPage(this))
            return;

        if (MoveHintBar.Visibility == Visibility.Visible)
        {
            _homePageNavigationPending = true;
            return;
        }

        HomePageNavigation.Visibility = Visibility.Visible;
        RestartHomePageNavigationTimer();
    }

    private void RestartHomePageNavigationTimer()
    {
        if (HomePageNavigation.Visibility != Visibility.Visible) return;
        if (_homePageNavigationTimer is null)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (!_homePageNavigationHovered) HideHomePageNavigation();
            };
            _homePageNavigationTimer = timer;
        }
        _homePageNavigationTimer.Stop();
        _homePageNavigationTimer.Start();
    }

    private void HideHomePageNavigation(bool showAfterToast = false)
    {
        _homePageNavigationTimer?.Stop();
        _homePageNavigationHovered = false;
        _homePageNavigationPending = showAfterToast;
        HomePageNavigation.Visibility = Visibility.Collapsed;
    }

    private void OnHomePageNavigationEntered(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
        _homePageNavigationHovered = true;
        ShowHomePageNavigation();
    }

    private void OnHomePageNavigationExited(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
        _homePageNavigationHovered = false;
        RestartHomePageNavigationTimer();
    }

    private void OnHomePageNavigationEdgeTapped(object sender, TappedRoutedEventArgs e) => ShowHomePageNavigation();

    private void OnPreviousHomePage(object sender, RoutedEventArgs e) => SwitchPage(-1);

    private void OnNextHomePage(object sender, RoutedEventArgs e) => SwitchPage(1);
}
