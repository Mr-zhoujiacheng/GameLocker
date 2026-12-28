using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameLocker;

public sealed partial class AddItemPage
{
    private const double ColorSwatchMinWidth = 64;

    private bool _appearancePreviewReady;
    private int _appearanceColorColumns;

    private double EditorContentHeight()
    {
        var heading = CardHeading.Visibility == Visibility.Visible ? Math.Max(20, CardHeading.ActualHeight) + 14 : 0;
        return Math.Max(0, FormScroll.ActualHeight - FormScroll.Padding.Top - FormScroll.Padding.Bottom
            - CardFront.Margin.Top - CardFront.Padding.Top - CardFront.Padding.Bottom
            - CardFront.BorderThickness.Top - CardFront.BorderThickness.Bottom - heading);
    }

    private static double PreviewHeight(double width, double availableHeight) =>
        Math.Min(Math.Max(0, width), Math.Max(96, availableHeight));

    private void LayoutAppearance(double formWidth)
    {
        var width = Math.Max(0, formWidth - CardFront.Padding.Left - CardFront.Padding.Right
            - CardFront.BorderThickness.Left - CardFront.BorderThickness.Right);
        var hasSize = SizeColumn.Visibility == Visibility.Visible;
        var hasColors = ColorColumn.Visibility == Visibility.Visible;
        var hasControls = hasSize || hasColors;
        const double gap = 12;
        var controlsInsets = AppearanceControls.Padding.Left + AppearanceControls.Padding.Right
            + AppearanceControls.BorderThickness.Left + AppearanceControls.BorderThickness.Right;
        // 并排时给色板留出至少三列的空间。
        var splitMinWidth = hasColors
            ? 2 * (controlsInsets + 3 * ColorSwatchMinWidth + 2 * ColorGrid.ColumnSpacing) + gap
            : 440;
        var split = hasControls && width >= splitMinWidth;
        var cardWidth = split ? (width - gap) / 2 : width;

        var height = EditorContentHeight();
        // 项目的图标和图片还需要保留一组操作卡片。
        var previewBudget = !_isWidget && split ? height - (width >= 560 ? 128 : 246)
            : !split && hasControls ? height * 0.52
            : height;
        var previewInnerWidth = cardWidth - AppearancePreviewCard.Padding.Left - AppearancePreviewCard.Padding.Right
            - AppearancePreviewCard.BorderThickness.Left - AppearancePreviewCard.BorderThickness.Right;
        var previewHeight = Math.Min(420, PreviewHeight(previewInnerWidth, previewBudget - 52));
        AppearancePreviewStage.Width = previewHeight;
        AppearancePreviewStage.Height = previewHeight;
        AppearancePreviewStage.Padding = new Thickness(Math.Clamp(previewHeight * 0.06, 6, 20));

        AppearanceLayout.MinHeight = _isWidget ? height : 0;
        AppearanceLayout.RowDefinitions[0].Height = _isWidget && (split || !hasControls)
            ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        AppearanceLayout.RowDefinitions[1].Height = _isWidget && !split && hasControls
            ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;

        AppearanceControls.Visibility = hasControls ? Visibility.Visible : Visibility.Collapsed;
        AppearanceLayout.ColumnSpacing = split ? gap : 0;
        AppearanceLayout.RowSpacing = !split && hasControls ? gap : 0;
        Grid.SetColumnSpan(AppearanceControls, split ? 1 : 2);
        Grid.SetRow(AppearancePreviewCard, !split && hasControls ? 1 : 0);
        Grid.SetColumn(AppearancePreviewCard, split ? 1 : 0);
        Grid.SetColumnSpan(AppearancePreviewCard, split ? 1 : 2);

        if (!hasControls) return;
        var controlsWidth = cardWidth - controlsInsets;
        var controlsHeight = !_isWidget ? height * 0.52
            : split ? height
            : height - previewHeight - 52 - gap;
        var sectionCount = hasSize && hasColors ? 2 : 1;
        var optionHeight = Math.Max(0, controlsHeight - 22 - 30 * sectionCount - gap * (sectionCount - 1));
        var wrapped = controlsWidth < 236;
        var sizeRows = wrapped ? 3 : 1;
        var sizeCellWidth = wrapped ? controlsWidth : (controlsWidth - 12) / 3;
        var sizeHeightBudget = hasColors ? optionHeight * 0.36 : optionHeight;
        var sizeHeight = Math.Clamp(Math.Min(sizeHeightBudget / sizeRows, sizeCellWidth * 0.65), 48, 64);

        if (hasSize)
        {
            AppearanceSizeGrid.ColumnSpacing = wrapped ? 0 : 6;
            AppearanceSizeGrid.RowSpacing = wrapped ? 6 : 0;
            LayoutSizeButton(SmallSizeRadio, SmallSizeGlyph, 0);
            LayoutSizeButton(WideSizeRadio, WideSizeGlyph, 1);
            LayoutSizeButton(LargeSizeRadio, LargeSizeGlyph, 2);
        }
        if (hasColors)
        {
            var colorHeightBudget = optionHeight - (hasSize ? sizeRows * sizeHeight + (sizeRows - 1) * 6 : 0);
            LayoutAppearanceColors(controlsWidth, colorHeightBudget);
        }

        void LayoutSizeButton(RadioButton button, Viewbox glyph, int position)
        {
            Grid.SetRow(button, wrapped ? position : 0);
            Grid.SetColumn(button, wrapped ? 0 : position);
            Grid.SetColumnSpan(button, wrapped ? 3 : 1);
            button.Height = sizeHeight;
            glyph.Height = Math.Clamp(sizeHeight * 0.48, 21, 31);
        }
    }

    private void LayoutAppearanceColors(double width, double heightBudget)
    {
        var count = ColorGrid.Children.Count;
        var gap = ColorGrid.ColumnSpacing;
        var columns = Math.Clamp((int)((width + gap) / (ColorSwatchMinWidth + gap)), 1, 5);
        var rows = (count + columns - 1) / columns;
        var cellWidth = (width - (columns - 1) * gap) / columns;
        var rowHeightBudget = (heightBudget - (rows - 1) * ColorGrid.RowSpacing) / rows;
        var cellHeight = Math.Clamp(Math.Min(rowHeightBudget, cellWidth * 0.62), 42, 58);
        if (columns != _appearanceColorColumns)
        {
            _appearanceColorColumns = columns;
            ColorGrid.ColumnDefinitions.Clear();
            ColorGrid.RowDefinitions.Clear();
            for (var i = 0; i < columns; i++)
                ColorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var i = 0; i < rows; i++)
                ColorGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (var i = 0; i < count; i++)
        {
            var swatch = (RadioButton)ColorGrid.Children[i];
            Grid.SetColumn(swatch, i % columns);
            Grid.SetRow(swatch, i / columns);
            swatch.Height = cellHeight;
        }
    }

    private void UpdateAppearancePreview()
    {
        if (!_appearancePreviewReady || _browsing) return;
        var canvas = _pageIndex switch
        {
            3 => AppearancePreviewCanvas,
            1 when _editing is { Kind: LaunchKind.Widget, WidgetKind: WidgetKind.Photos } => PhotoSettingsPreviewCanvas,
            _ => null,
        };
        if (canvas is null) return;
        canvas.Background = TileStyle.PreviewBackdrop;

        var item = _editing?.Clone() ?? new LaunchItem();
        if (!_isWidget && !_isGroup)
        {
            item.Kind = UrlRadio.IsChecked == true ? LaunchKind.Url
                : FolderRadio.IsChecked == true ? LaunchKind.Folder : LaunchKind.App;
        }
        var name = _isWidget && item.WidgetKind == WidgetKind.GamepadMap ? WidgetTitleBox.Text : NameBox.Text;
        if (!string.IsNullOrWhiteSpace(name) || item.WidgetKind is WidgetKind.Mapping or WidgetKind.GamepadMap)
            item.Name = name.Trim();
        if (string.IsNullOrWhiteSpace(item.Name) && !_isWidget)
            item.Name = _isGroup ? "磁贴组" : "快捷项";
        item.Target = TargetBox.Text;
        item.IconFile = _pendingIcon ?? item.IconFile;
        item.CoverFile = _pendingCover ?? item.CoverFile;
        if (ColorColumn.Visibility == Visibility.Visible) item.TileColor = SelectedColor();

        item.Size = SizeColumn.Visibility == Visibility.Visible ? SelectedSize() : item.WidgetKind switch
        {
            WidgetKind.Music or WidgetKind.Wallpaper or WidgetKind.Performance => TileSize.Large,
            WidgetKind.System or WidgetKind.Drawer => TileSize.Wide,
            _ => item.Size,
        };

        var gap = TileStyle.Gap;
        var unit = TileStyle.Unit;
        var canvasSize = 2 * unit + gap;
        var (columns, rows) = Packing.CellsOf(item.Size);
        var tile = BuildAppearanceTile(item, columns * unit + (columns - 1) * gap, rows * unit + (rows - 1) * gap);
        tile.HorizontalAlignment = HorizontalAlignment.Center;
        tile.VerticalAlignment = VerticalAlignment.Center;

        // 每个尺寸共享相同的虚拟画布，缩放只发生在预览区域内部。
        canvas.Width = canvasSize;
        canvas.Height = canvasSize;
        canvas.Children.Clear();
        canvas.Children.Add(tile);
    }

    private Border BuildAppearanceTile(LaunchItem item, double width, double height)
    {
        var accent = TileStyle.AccentFor(item);
        var noColor = TileStyle.IsNoColor(item);
        if (item.Kind != LaunchKind.Widget)
            return TileStyle.BuildStandardTile(item, null, width, height, accent, noColor);

        switch (item.WidgetKind)
        {
            case WidgetKind.Music:
                return TileStyle.BuildMusicTile(item, width, height, accent, noColor, null, null, null).Tile;
            case WidgetKind.Photos:
                var folder = _pendingPhotoFolder ?? item.WidgetFolder ?? "";
                SlideshowService.Register(folder, SlideshowService.IntervalOf(item.SlideshowSpeed));
                var placeholder = string.IsNullOrEmpty(folder) ? "未选择图片文件夹"
                    : !Directory.Exists(folder) ? "图片文件夹不存在"
                    : SlideshowService.IsScanned(folder) ? "文件夹中没有图片" : "正在读取图片…";
                return TileStyle.BuildPhotoTile(item, width, height, SlideshowService.CurrentImage(folder), placeholder).Tile;
            case WidgetKind.Wallpaper:
                return TileStyle.BuildWallpaperTile(width, height, WpPreview.Source ?? WallpaperService.CurrentImage(item),
                    "壁纸预览").Tile;
            case WidgetKind.Weather:
                return WithPreviewState(TileStyle.BuildWeatherTile(item, width, height, accent, noColor), FillWeatherAppearance);
            case WidgetKind.Mapping:
                item.MappingPad = (GamepadButtons)_pendingPad;
                item.MappingKey = _pendingKey;
                item.MappingMods = _pendingMods;
                return TileStyle.BuildMappingTile(item, width, height, accent, noColor);
            case WidgetKind.Trainer:
                return TileStyle.BuildTrainerTile(item, width, height, accent, noColor);
            case WidgetKind.Backup:
                return TileStyle.BuildBackupTile(item, width, height, accent, noColor);
            case WidgetKind.GamepadMap:
                return WithPreviewState(TileStyle.BuildGamepadMapTile(item, width, height, accent, noColor),
                    refs => TileStyle.FillGamepadMapState(refs, item));
            case WidgetKind.OptiScaler:
                return TileStyle.BuildOptiScalerTile(item, width, height, accent, noColor);
            case WidgetKind.Foreground:
                return WithPreviewState(TileStyle.BuildForegroundTile(item, width, height, accent, noColor), TileStyle.FillForegroundTile);
            case WidgetKind.System:
                item.SystemOptionMask = SystemPanelService.NormalizeMask(SelectedSystemMask());
                item.SystemOption = SystemPanelService.NormalizeOption(item.SystemOptionMask, item.SystemOption);
                return WithPreviewState(TileStyle.BuildSystemTile(item, width, height, accent, noColor),
                    refs => TileStyle.FillSystemTile(refs, item));
            case WidgetKind.Performance:
                item.PerformancePowerMode = PerfOptPowerMode.IsChecked == true;
                item.PerformanceFrameLimit = PerfOptFrameLimit.IsChecked == true;
                item.PerformancePowerLimit = PerfOptPowerLimit.IsChecked == true;
                item.PerformanceCpuFrequency = PerfOptCpuFrequency.IsChecked == true;
                item.PerformanceCpuBoost = PerfOptCpuBoost.IsChecked == true;
                return WithPreviewState(TileStyle.BuildPerformanceTile(item, width, height, accent, noColor),
                    refs => TileStyle.FillPerformanceTile(refs, item));
            case WidgetKind.DownloadMode:
                return WithPreviewState(TileStyle.BuildDownloadTile(item, width, height, accent, noColor),
                    refs => TileStyle.FillDownloadState(refs, item));
            case WidgetKind.Monitor:
                return WithPreviewState(TileStyle.BuildMonitorTile(item, width, height, accent, noColor),
                    refs => TileStyle.FillMonitorState(refs, item));
            case WidgetKind.LosslessScaling:
                item.FrameGenEngine = LosslessScalingService.EngineLsfg;
                item.LosslessPath = _pendingLosslessPath;
                return WithPreviewState(TileStyle.BuildLosslessTile(item, width, height, accent, noColor),
                    refs => TileStyle.FillLosslessState(refs, item));
            case WidgetKind.Clash:
                return WithPreviewState(TileStyle.BuildProxyTile(item, width, height, accent, noColor),
                    refs => TileStyle.FillProxyTile(refs, item));
            case WidgetKind.ScreenTranslate:
                return WithPreviewState(TileStyle.BuildScreenTranslateTile(item, width, height, accent, noColor),
                    refs => TileStyle.FillScreenTranslateState(refs, item));
            case WidgetKind.SystemOptimizer:
                item.OptimizerHomeAction = SelectedSystemOptimizerAction();
                return WithPreviewState(TileStyle.BuildSystemOptimizerTile(item, width, height, accent, noColor),
                    refs => TileStyle.FillSystemOptimizerState(refs, item));
            default:
                return TileStyle.BuildStandardTile(item, null, width, height, accent, noColor);
        }
    }

    private void OnAppearancePhotoChanged() => UpdateAppearancePreview();

    private static Border WithPreviewState<T>((Border Tile, T Refs) preview, Action<T> fill)
    {
        fill(preview.Refs);
        return preview.Tile;
    }

    private static void FillWeatherAppearance(TileStyle.WeatherTileRefs refs)
    {
        if (WeatherService.Current is not null)
        {
            TileStyle.FillWeatherTile(refs);
            return;
        }
        refs.Temp.Text = "24°";
        refs.City.Text = "示例天气";
        refs.Cond.Text = "晴";
        refs.Extra.Text = "最高 27° / 最低 18°";
    }
}
