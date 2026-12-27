using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace GameLocker;

/// <summary>
/// 小组件画廊页：以真实 2×2 / 2×1 主页磁贴比例展示可添加的小组件，去除了每张卡片上堆砌的说明文字；
/// 底部固定聚焦说明栏仅展示当前聚焦/选中组件的图标、规格、状态与完整说明。
/// 手柄：方向=二维空间移动焦点，A/X=添加，B/View=返回。
/// 鼠标：悬停聚焦查看说明，点击添加；触屏：首次轻点聚焦看说明，再次轻点或点「添加」按钮完成添加。
/// </summary>
public sealed partial class WidgetPage : Page
{
    private sealed record WidgetMeta(
        WidgetKind Kind,
        string Tag,
        string Title,
        string Glyph,
        string Description,
        TileSize PreviewSize,
        bool AllowMultiple = false);

    private sealed class WidgetEntry
    {
        public required WidgetMeta Meta { get; init; }
        public required Grid Frame { get; init; }
        public required Button Button { get; init; }
        public required Grid TileShell { get; init; }
        public required ContentPresenter PreviewHost { get; init; }
        public required TextBlock Caption { get; init; }
        public required Border CornerBadge { get; init; }
        public required TextBlock CornerBadgeText { get; init; }
        public bool IsAdded { get; set; }
        public int GridCol { get; set; }
        public int GridRow { get; set; }
        public int RowSpan => Meta.PreviewSize == TileSize.Large ? 2 : 1;
    }

    /// <summary>
    /// 精选排布顺序：在 2/3/4 列 Bento 网格及底栏 11 项筛选下均能紧密拼合，避免空洞。
    /// </summary>
    private static readonly WidgetMeta[] Catalog =
    [
        new(WidgetKind.Music, "music", "音乐控制器", "\uE8D6",
            "实时显示专辑封面与曲目，控制播放暂停与切歌，在主页按 A 快速播放/暂停",
            TileSize.Large),
        new(WidgetKind.Weather, "weather", "天气", "\uE706",
            "显示当地实时天气、温度与风力，点按或按 A 刷新最新天气预报",
            TileSize.Wide),
        new(WidgetKind.System, "system", "系统", "\uE770",
            "快捷调节音量亮度、Wi-Fi、蓝牙与电源计划，右摇杆左右切换项目",
            TileSize.Wide),

        new(WidgetKind.Performance, "performance", "性能控制", "\uE945",
            "按设备硬件型号实时调节 TDP 功耗、帧率上限、睿频与性能调度档位",
            TileSize.Large),
        new(WidgetKind.Monitor, "monitor", "性能监控", "\uE7F4",
            "一键开启置顶性能监控条，实时查看帧率、整机功耗、温度与内存占用",
            TileSize.Wide),
        new(WidgetKind.DownloadMode, "downloadmode", "下载模式", "\uE896",
            "定时熄屏并静音挂机下载，仅留极简进度与时钟显示，省电不打扰",
            TileSize.Wide),

        new(WidgetKind.Trainer, "trainer", "修改器", "\uE90F",
            "自动识别当前运行中的游戏，一键下载并启动对应风灵月影修改器",
            TileSize.Wide),
        new(WidgetKind.Backup, "backup", "游戏存档", "\uE74E",
            "一键备份当前游戏的本地与云端存档，按 Y 键随时快速同步与恢复",
            TileSize.Wide),
        new(WidgetKind.OptiScaler, "optiscaler", "OptiScaler", "\uE8C8",
            "自动检测正在运行的游戏适配情况，一键注入或还原超分与帧生成",
            TileSize.Wide),
        new(WidgetKind.LosslessScaling, "lossless", "小黄鸭", "\uE768",
            "一键启动小黄鸭（Lossless Scaling）并自动触发当前游戏窗口补帧",
            TileSize.Wide),

        new(WidgetKind.Photos, "photo", "图片组", "\uE91B",
            "在主页轮播本地文件夹中的照片，按 R3 选择目录并支持自定义切换速度",
            TileSize.Large),
        new(WidgetKind.Wallpaper, "wallpaper", "壁纸", "\uE91B",
            "自动轮播精选高清壁纸，在主页按 A 可直接设为桌面或锁屏壁纸",
            TileSize.Large),

        new(WidgetKind.Mapping, "mapping", "磁贴映射", "\uE765",
            "将常用组合键绑定为磁贴快捷宏，点按即刻触发，支持添加多个独立磁贴",
            TileSize.Wide, AllowMultiple: true),
        new(WidgetKind.GamepadMap, "gamepadmap", "手柄映射", "\uE7FC",
            "将手柄按键映射为键盘鼠标操作，按 A 一键启停，支持添加多套方案",
            TileSize.Wide, AllowMultiple: true),

        new(WidgetKind.Foreground, "foreground", "前台应用", "\uE7C4",
            "实时监测当前前台窗口与进程，支持一键冻结挂起或强制结束进程",
            TileSize.Wide),
        new(WidgetKind.ScreenTranslate, "screentranslate", "屏幕翻译", "\uE8C1",
            "实时识别并翻译当前游戏窗口文字，在画面上方悬浮显示译文字幕",
            TileSize.Wide),
        new(WidgetKind.Clash, "clash", "Clash", "\uE774",
            "快速开关系统代理并查看连接状态，按 Y 键一键测速选择最佳节点",
            TileSize.Wide),
        new(WidgetKind.FileTransfer, "filetransfer", "文件传输", "\uE8B7",
            "局域网跨设备扫码高速互传文件，掌机、手机与电脑传档一步到位",
            TileSize.Wide),
        new(WidgetKind.Keyboard, "keyboard", "屏幕键盘", "\uE765",
            "贴边弹出竖向触控软键盘，不切出当前窗口即可直接输入文字",
            TileSize.Wide),
        new(WidgetKind.RecycleBin, "recyclebin", "回收站", "\uE74D",
            "按 A 快速打开系统回收站查看文件，按 Y 一键清空释放磁盘空间",
            TileSize.Wide),
    ];

    /// <summary>支持放进底栏的组件；从开始图标进入添加页时，其余组件隐藏。</summary>
    private static readonly WidgetKind[] DockSupportedKinds =
    [
        WidgetKind.Trainer, WidgetKind.Backup, WidgetKind.OptiScaler, WidgetKind.RecycleBin,
        WidgetKind.Performance, WidgetKind.DownloadMode, WidgetKind.Monitor, WidgetKind.FileTransfer,
        WidgetKind.Keyboard, WidgetKind.LosslessScaling, WidgetKind.ScreenTranslate
    ];

    /// <summary>从底栏开始按钮的"小组件"卡片进入：添加后只进底栏，不占启动器主页。</summary>
    public static bool PendingDockAdd;
    private readonly bool _dockAdd;
    private readonly List<WidgetEntry> _entries = [];
    private int _formIndex;
    private int _lastInfoIndex = -1;
    private double _navAnchorRow;

    private SelectionGlow? _glow;
    private TileStyle.MusicTileRefs? _musicPreviewRefs;
    private TileStyle.WeatherTileRefs? _weatherPreviewRefs;
    private TileStyle.PerformanceTileRefs? _perfPreviewRefs;

    // 真实磁贴标准预览比例（Wide 200×88 ≈ 2.27:1，Large 200×208 ≈ 1:1，确保 2 个 Wide + 标题 + 间距 == 1 个 Large）
    private const double CanonicalW = 200;
    private const double CanonicalWideH = 88;
    private const double CaptionH = 22;
    private const double CardGap = 12;
    private const double EdgePad = 12;
    private const double CanonicalLargeH = CanonicalWideH * 2 + CaptionH + CardGap;

    // 各组件预览用稳定 LaunchItem（按真实默认尺寸渲染，与主页完全一致）
    private static readonly LaunchItem MusicPreviewItem = new()
    {
        Name = "音乐控制器", Target = "widget:music", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Music, Size = TileSize.Large
    };
    private static readonly LaunchItem PhotoPreviewItem = new()
    {
        Name = "图片组", Target = "widget:photos", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Photos, Size = TileSize.Large
    };
    private static readonly LaunchItem WeatherPreviewItem = new()
    {
        Name = "天气", Target = "widget:weather", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Weather, Size = TileSize.Wide
    };
    private static readonly LaunchItem MappingPreviewItem = new()
    {
        Name = "Win + D", Target = "widget:mapping", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Mapping, Size = TileSize.Wide
    };
    private static readonly LaunchItem TrainerPreviewItem = new()
    {
        Name = "修改器", Target = "widget:trainer", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Trainer, Size = TileSize.Wide
    };
    private static readonly LaunchItem BackupPreviewItem = new()
    {
        Name = "游戏存档", Target = "widget:backup", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Backup, Size = TileSize.Wide
    };
    private static readonly LaunchItem GamepadMapPreviewItem = new()
    {
        Name = "手柄映射", Target = "widget:gamepadmap", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.GamepadMap, Size = TileSize.Wide
    };
    private static readonly LaunchItem OptiScalerPreviewItem = new()
    {
        Name = "OptiScaler", Target = "widget:optiscaler", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.OptiScaler, Size = TileSize.Wide
    };
    private static readonly LaunchItem RecycleBinPreviewItem = new()
    {
        Name = "回收站", Target = "widget:recyclebin", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.RecycleBin, Size = TileSize.Wide
    };
    private static readonly LaunchItem ForegroundPreviewItem = new()
    {
        Name = "前台应用", Target = "widget:foreground", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Foreground, Size = TileSize.Wide
    };
    private static readonly LaunchItem SystemPreviewItem = new()
    {
        Name = "系统", Target = "widget:system", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.System, Size = TileSize.Wide
    };
    private static readonly LaunchItem PerformancePreviewItem = new()
    {
        Name = "性能控制",
        Target = "widget:performance",
        Kind = LaunchKind.Widget,
        WidgetKind = WidgetKind.Performance,
        PerformancePowerMode = true,
        PerformanceFrameLimit = true,
        PerformancePowerLimit = true,
        PerformanceCpuFrequency = true,
        PerformanceCpuBoost = true,
        Size = TileSize.Large
    };
    private static readonly LaunchItem DownloadPreviewItem = new()
    {
        Name = "下载模式", Target = "widget:downloadmode", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.DownloadMode, Size = TileSize.Wide
    };
    private static readonly LaunchItem MonitorPreviewItem = new()
    {
        Name = "性能监控", Target = "widget:monitor", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Monitor, Size = TileSize.Wide
    };
    private static readonly LaunchItem FileTransferPreviewItem = new()
    {
        Name = "文件传输", Target = "widget:filetransfer", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.FileTransfer, Size = TileSize.Wide
    };
    private static readonly LaunchItem LosslessScalPreviewItem = new()
    {
        Name = "小黄鸭", Target = "widget:lossless", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.LosslessScaling, Size = TileSize.Wide
    };
    private static readonly LaunchItem KeyboardPreviewItem = new()
    {
        Name = "屏幕键盘", Target = "widget:keyboard", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Keyboard, Size = TileSize.Wide
    };
    private static readonly LaunchItem ClashPreviewItem = new()
    {
        Name = "Clash", Target = "widget:clash", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Clash, Size = TileSize.Wide
    };
    private static readonly LaunchItem ScreenTranslatePreviewItem = new()
    {
        Name = "屏幕翻译", Target = "widget:screentranslate", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.ScreenTranslate, Size = TileSize.Wide
    };

    public WidgetPage()
    {
        InitializeComponent();
        FocusRing.Attach(this);
        if (Content is Panel root)
        {
            _glow = SelectionGlow.Attach(
                root,
                profile: SelectionGlow.GlowProfile.Full,
                themeBrush: LauncherPageTheme.Accent,
                adjustTargetBorder: false);
        }

        _dockAdd = PendingDockAdd;
        PendingDockAdd = false;

        if (_dockAdd)
        {
            WidgetTitle.Text = "底栏小组件";
            WidgetSubtitle.Text = "DOCK WIDGETS";
            HeaderHints.Hints = "DPAD:选择|A:加到底栏|B:返回";
        }

        BuildEntries();

        FormScroll.SizeChanged += (_, _) =>
        {
            LayoutCards();
            DispatcherQueue.TryEnqueue(() => _glow?.Refresh());
        };
        Loaded += (_, _) =>
        {
            ApplyThemeVisuals(SettingsService.Current.TileTheme);
            LayoutCards();
            AnimateTitle();
            if (_entries.Count > 0)
            {
                UpdateCursor(_formIndex);
                DispatcherQueue.TryEnqueue(() => _glow?.Refresh());
            }
        };
    }

    private void BuildEntries()
    {
        var style = (Style)Resources["WidgetTileButtonStyle"];
        foreach (var meta in Catalog)
        {
            if (_dockAdd && !DockSupportedKinds.Contains(meta.Kind)) continue;

            var previewHost = new ContentPresenter
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                IsHitTestVisible = false
            };
            var viewbox = new Viewbox
            {
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                IsHitTestVisible = false,
                Child = previewHost
            };

            var cornerText = new TextBlock
            {
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            var cornerBadge = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 7, 7, 0),
                Padding = new Thickness(6, 1.5, 6, 2),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                Child = cornerText
            };

            var tileShell = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            tileShell.Children.Add(viewbox);
            tileShell.Children.Add(cornerBadge);

            var caption = new TextBlock
            {
                Text = meta.Title,
                FontSize = 12,
                FontWeight = FontWeights.Normal,
                Foreground = LauncherPageTheme.MutedInk,
                Opacity = 0.84,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(4, 5, 4, 0),
                IsHitTestVisible = false
            };

            var cell = new Grid();
            cell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            cell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(CaptionH) });
            Grid.SetRow(tileShell, 0);
            Grid.SetRow(caption, 1);
            cell.Children.Add(tileShell);
            cell.Children.Add(caption);

            var button = new Button
            {
                Tag = meta.Tag,
                Style = style,
                Content = cell
            };
            var entryIndex = _entries.Count;
            button.Click += OnWidgetClick;
            button.PointerEntered += (_, e) => OnWidgetPointerEntered(entryIndex, e);

            var frame = new Grid
            {
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new CompositeTransform()
            };
            frame.Children.Add(button);
            FormPanel.Children.Add(frame);

            _entries.Add(new WidgetEntry
            {
                Meta = meta,
                Frame = frame,
                Button = button,
                TileShell = tileShell,
                PreviewHost = previewHost,
                Caption = caption,
                CornerBadge = cornerBadge,
                CornerBadgeText = cornerText
            });
        }
    }

    /// <summary>同步页面与底部聚焦栏的主题圆角与字体。</summary>
    internal void ApplyThemeVisuals(TileTheme theme)
    {
        var radius = GameThemeVisuals.PanelCornerRadius(theme, 8);
        var smallRadius = GameThemeVisuals.PanelCornerRadius(theme, 5);
        var backRadius = GameThemeVisuals.PanelCornerRadius(theme, 11);

        if (BackButton is not null)
            BackButton.CornerRadius = new CornerRadius(backRadius);
        if (InfoIconBox is not null)
            InfoIconBox.CornerRadius = new CornerRadius(Math.Min(radius + 1, 10));
        if (InfoAddButton is not null)
            InfoAddButton.CornerRadius = new CornerRadius(radius);
        if (InfoSizeBadge is not null)
            InfoSizeBadge.CornerRadius = new CornerRadius(smallRadius);
        if (InfoStatusBadge is not null)
            InfoStatusBadge.CornerRadius = new CornerRadius(smallRadius);

        foreach (var entry in _entries)
            entry.CornerBadge.CornerRadius = new CornerRadius(smallRadius);
    }

    // ---- Bento 二维紧密网格排布（2×2 大组件与 2×1 长组件严丝合缝）----

    private void LayoutCards()
    {
        if (FormPanel is null || FormScroll is null || _entries.Count == 0) return;
        var avail = FormScroll.ViewportWidth;
        if (avail <= 0) return;

        // 侧边栏（~420-520px）自然排 2 列，桌面宽屏最多排 4 列并居中
        var cols = avail < 350
            ? 1
            : Math.Clamp((int)((avail + CardGap) / (184 + CardGap)), 2, 4);

        var colW = Math.Clamp((avail - (cols - 1) * CardGap) / cols, 152, 218);
        var wideTileH = Math.Round(colW * (CanonicalWideH / CanonicalW));
        var wideItemH = wideTileH + CaptionH;
        var largeItemH = wideItemH * 2 + CardGap;

        var totalW = cols * colW + (cols - 1) * CardGap;
        var offsetX = Math.Max(0, (avail - totalW) / 2);

        // 2D 占位网格：1 行 = 1 个 Wide 高度，Large 占连续 2 行
        var occupied = new List<bool[]>();
        double bottom = 0;

        foreach (var entry in _entries)
        {
            var span = entry.RowSpan;
            var placedRow = 0;
            var placedCol = 0;
            var placed = false;

            for (var r = 0; !placed; r++)
            {
                EnsureRow(occupied, r + span - 1, cols);
                for (var c = 0; c < cols; c++)
                {
                    if (occupied[r][c]) continue;
                    if (span == 2 && occupied[r + 1][c]) continue;

                    occupied[r][c] = true;
                    if (span == 2) occupied[r + 1][c] = true;
                    placedRow = r;
                    placedCol = c;
                    placed = true;
                    break;
                }
            }

            entry.GridCol = placedCol;
            entry.GridRow = placedRow;

            var x = offsetX + placedCol * (colW + CardGap);
            var y = EdgePad + placedRow * (wideItemH + CardGap);
            var h = span == 2 ? largeItemH : wideItemH;

            entry.Frame.Width = colW;
            entry.Frame.Height = h;
            Canvas.SetLeft(entry.Frame, x);
            Canvas.SetTop(entry.Frame, y);
            bottom = Math.Max(bottom, y + h);
        }

        FormPanel.Width = avail;
        FormPanel.Height = bottom + EdgePad;
    }

    private static void EnsureRow(List<bool[]> grid, int rowIndex, int cols)
    {
        while (grid.Count <= rowIndex)
            grid.Add(new bool[cols]);
    }

    // ---- 真实小组件预览构建 ----

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ApplyThemeVisuals(SettingsService.Current.TileTheme);
        RebuildAllPreviews();
        RefreshAddedStates();

        WeatherService.StateChanged += OnWeatherChanged;
        SystemMediaService.StateChanged += OnMediaChanged;
        WeatherService.EnsureFresh();

        _formIndex = 0;
        _lastInfoIndex = -1;
        _navAnchorRow = 0;
        if (_entries.Count > 0)
            FocusForm(0, animateInfo: false);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        WeatherService.StateChanged -= OnWeatherChanged;
        SystemMediaService.StateChanged -= OnMediaChanged;
        _glow?.Hide();
    }

    private void RebuildAllPreviews()
    {
        _musicPreviewRefs = null;
        _weatherPreviewRefs = null;
        _perfPreviewRefs = null;

        foreach (var entry in _entries)
            entry.PreviewHost.Content = BuildPreviewTile(entry.Meta.Kind);
    }

    private UIElement BuildPreviewTile(WidgetKind kind)
    {
        const double w = CanonicalW;
        const double hWide = CanonicalWideH;
        const double hLarge = CanonicalLargeH;

        switch (kind)
        {
            case WidgetKind.Music:
            {
                var (tile, refs) = TileStyle.BuildMusicTile(
                    MusicPreviewItem, w, hLarge, TileStyle.AccentFor(MusicPreviewItem),
                    TileStyle.IsNoColor(MusicPreviewItem), null, null, null);
                _musicPreviewRefs = refs;
                FillMusicPreview(refs);
                return tile;
            }
            case WidgetKind.Photos:
            {
                var (tile, _) = TileStyle.BuildPhotoTile(PhotoPreviewItem, w, hLarge, null, "");
                AttachPhotoGalleryMiniature(tile);
                return tile;
            }
            case WidgetKind.Wallpaper:
            {
                var (tile, _) = TileStyle.BuildWallpaperTile(w, hLarge, null, "");
                AttachWallpaperMiniature(tile);
                return tile;
            }
            case WidgetKind.Performance:
            {
                var (tile, refs) = TileStyle.BuildPerformanceTile(
                    PerformancePreviewItem, w, hLarge, TileStyle.AccentFor(PerformancePreviewItem),
                    TileStyle.IsNoColor(PerformancePreviewItem));
                TileStyle.FillPerformanceTile(refs, PerformancePreviewItem);
                _perfPreviewRefs = refs;
                _ = PerformanceService.RefreshCacheAsync().ContinueWith(_ =>
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (_perfPreviewRefs is not null)
                            TileStyle.FillPerformanceTile(_perfPreviewRefs, PerformancePreviewItem);
                    }));
                return tile;
            }
            case WidgetKind.Weather:
            {
                var (tile, refs) = TileStyle.BuildWeatherTile(
                    WeatherPreviewItem, w, hWide, TileStyle.AccentFor(WeatherPreviewItem),
                    TileStyle.IsNoColor(WeatherPreviewItem));
                TileStyle.FillWeatherTile(refs);
                _weatherPreviewRefs = refs;
                return tile;
            }
            case WidgetKind.Mapping:
                return TileStyle.BuildMappingTile(
                    MappingPreviewItem, w, hWide, TileStyle.AccentFor(MappingPreviewItem),
                    TileStyle.IsNoColor(MappingPreviewItem));
            case WidgetKind.Trainer:
                return TileStyle.BuildTrainerTile(
                    TrainerPreviewItem, w, hWide, TileStyle.AccentFor(TrainerPreviewItem),
                    TileStyle.IsNoColor(TrainerPreviewItem));
            case WidgetKind.Backup:
                return TileStyle.BuildBackupTile(
                    BackupPreviewItem, w, hWide, TileStyle.AccentFor(BackupPreviewItem),
                    TileStyle.IsNoColor(BackupPreviewItem));
            case WidgetKind.GamepadMap:
            {
                var (tile, refs) = TileStyle.BuildGamepadMapTile(
                    GamepadMapPreviewItem, w, hWide, TileStyle.AccentFor(GamepadMapPreviewItem),
                    TileStyle.IsNoColor(GamepadMapPreviewItem));
                TileStyle.FillGamepadMapState(refs, GamepadMapPreviewItem);
                return tile;
            }
            case WidgetKind.OptiScaler:
                return TileStyle.BuildOptiScalerTile(
                    OptiScalerPreviewItem, w, hWide, TileStyle.AccentFor(OptiScalerPreviewItem),
                    TileStyle.IsNoColor(OptiScalerPreviewItem));
            case WidgetKind.Foreground:
            {
                var (tile, refs) = TileStyle.BuildForegroundTile(
                    ForegroundPreviewItem, w, hWide, TileStyle.AccentFor(ForegroundPreviewItem),
                    TileStyle.IsNoColor(ForegroundPreviewItem));
                TileStyle.FillForegroundTile(refs);
                return tile;
            }
            case WidgetKind.System:
            {
                var (tile, refs) = TileStyle.BuildSystemTile(
                    SystemPreviewItem, w, hWide, TileStyle.AccentFor(SystemPreviewItem),
                    TileStyle.IsNoColor(SystemPreviewItem));
                TileStyle.FillSystemTile(refs, SystemPreviewItem);
                return tile;
            }
            case WidgetKind.DownloadMode:
            {
                var (tile, refs) = TileStyle.BuildDownloadTile(
                    DownloadPreviewItem, w, hWide, TileStyle.AccentFor(DownloadPreviewItem),
                    TileStyle.IsNoColor(DownloadPreviewItem));
                TileStyle.FillDownloadState(refs, DownloadPreviewItem);
                return tile;
            }
            case WidgetKind.Monitor:
            {
                var (tile, refs) = TileStyle.BuildMonitorTile(
                    MonitorPreviewItem, w, hWide, TileStyle.AccentFor(MonitorPreviewItem),
                    TileStyle.IsNoColor(MonitorPreviewItem));
                TileStyle.FillMonitorState(refs, MonitorPreviewItem);
                return tile;
            }
            case WidgetKind.LosslessScaling:
            {
                var (tile, refs) = TileStyle.BuildLosslessTile(
                    LosslessScalPreviewItem, w, hWide, TileStyle.AccentFor(LosslessScalPreviewItem),
                    TileStyle.IsNoColor(LosslessScalPreviewItem));
                TileStyle.FillLosslessState(refs, LosslessScalPreviewItem);
                return tile;
            }
            case WidgetKind.Clash:
            {
                var (tile, refs) = TileStyle.BuildProxyTile(
                    ClashPreviewItem, w, hWide, TileStyle.AccentFor(ClashPreviewItem),
                    TileStyle.IsNoColor(ClashPreviewItem));
                ProxyService.Poll(ClashPreviewItem);
                TileStyle.FillProxyTile(refs, ClashPreviewItem);
                return tile;
            }
            case WidgetKind.ScreenTranslate:
            {
                var (tile, refs) = TileStyle.BuildScreenTranslateTile(
                    ScreenTranslatePreviewItem, w, hWide, TileStyle.AccentFor(ScreenTranslatePreviewItem),
                    TileStyle.IsNoColor(ScreenTranslatePreviewItem));
                TileStyle.FillScreenTranslateState(refs, ScreenTranslatePreviewItem);
                return tile;
            }
            case WidgetKind.FileTransfer:
                return BuildStandardWidePreview(FileTransferPreviewItem, w, hWide);
            case WidgetKind.Keyboard:
                return BuildStandardWidePreview(KeyboardPreviewItem, w, hWide);
            default:
                return BuildStandardWidePreview(RecycleBinPreviewItem, w, hWide);
        }
    }

    /// <summary>标准小组件（回收站/文件传输/屏幕键盘）在无颜色模式下也保持左图标+右名称的横排组件质感。</summary>
    private static Border BuildStandardWidePreview(LaunchItem item, double w, double h)
    {
        var tile = TileStyle.BuildStandardTile(
            item, null, w, h, TileStyle.AccentFor(item), TileStyle.IsNoColor(item));
        if (tile.Child is Grid g && g.Children.Count == 1 && g.Children[0] is FontIcon icon)
        {
            g.Children.Remove(icon);
            icon.FontSize = 30;
            icon.Margin = new Thickness(0);
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.HorizontalAlignment = HorizontalAlignment.Center;

            var darkInk = tile.RequestedTheme == ElementTheme.Light;
            var textBrush = darkInk
                ? LauncherPageTheme.Ink
                : new SolidColorBrush(Colors.White);

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            row.Children.Add(icon);
            row.Children.Add(new TextBlock
            {
                Text = item.Name,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Foreground = textBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = w - 84,
                IsHitTestVisible = false
            });
            g.Children.Add(row);
        }
        return tile;
    }

    /// <summary>填充音乐控制器预览：正在播放时显示真实封面与曲名，空闲时呈现精致唱片封套示意。</summary>
    private static void FillMusicPreview(TileStyle.MusicTileRefs refs)
    {
        var hasTrack = !string.IsNullOrWhiteSpace(SystemMediaService.Title);
        refs.Title.Text = hasTrack ? SystemMediaService.Title : "正在播放 · 音乐控制";
        refs.PlayGlyph.Glyph = SystemMediaService.IsPlaying ? "\uE769" : "\uE768";
        refs.CoverBox.Visibility = Visibility.Visible;

        if (hasTrack && SystemMediaService.CoverImage is { } cover)
        {
            refs.CoverBox.Child = null;
            refs.CoverBox.Background = new ImageBrush { ImageSource = cover, Stretch = Stretch.UniformToFill };
            refs.CoverBox.BorderThickness = new Thickness(0);
            return;
        }

        var light = LauncherAppearance.UsesLightPages(SettingsService.Current.TileTheme);
        var accent = LauncherPageTheme.Accent.Color;
        refs.CoverBox.Background = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            GradientStops =
            {
                new GradientStop { Offset = 0, Color = Color.FromArgb(light ? (byte)0xD8 : (byte)0x68, accent.R, accent.G, accent.B) },
                new GradientStop { Offset = 1, Color = Color.FromArgb(light ? (byte)0xA0 : (byte)0x28, accent.R, accent.G, accent.B) }
            }
        };
        refs.CoverBox.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, accent.R, accent.G, accent.B));
        refs.CoverBox.BorderThickness = new Thickness(1);
        refs.CoverBox.Child = new FontIcon
        {
            Glyph = "\uE8D6",
            FontSize = 30,
            Foreground = light ? LauncherPageTheme.OnAccent : new SolidColorBrush(Color.FromArgb(0xF2, 255, 255, 255)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
    }

    /// <summary>图片组小组件矢量风景微缩画面：避免空白灰底，直观呈现相册轮播质感。</summary>
    private static void AttachPhotoGalleryMiniature(Border tile)
    {
        if (tile.Child is not Grid host) return;

        var scene = new Grid { IsHitTestVisible = false };
        scene.Background = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0.2, 1),
            GradientStops =
            {
                new GradientStop { Offset = 0.0, Color = Color.FromArgb(0xFF, 0x26, 0x1F, 0x3D) },
                new GradientStop { Offset = 0.52, Color = Color.FromArgb(0xFF, 0x6B, 0x3A, 0x66) },
                new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xFF, 0xD4, 0x7A, 0x6A) }
            }
        };

        var canvas = new Canvas { Width = CanonicalW, Height = CanonicalLargeH, IsHitTestVisible = false };
        // 暖阳微光
        var sunHalo = new Ellipse
        {
            Width = 68, Height = 68,
            Fill = new SolidColorBrush(Color.FromArgb(0x36, 0xFF, 0xD5, 0x99))
        };
        Canvas.SetLeft(sunHalo, 114);
        Canvas.SetTop(sunHalo, 26);
        canvas.Children.Add(sunHalo);

        var sun = new Ellipse
        {
            Width = 30, Height = 30,
            Fill = new SolidColorBrush(Color.FromArgb(0xEC, 0xFF, 0xE1, 0xA8))
        };
        Canvas.SetLeft(sun, 133);
        Canvas.SetTop(sun, 45);
        canvas.Children.Add(sun);

        // 远山与近峰剪影
        canvas.Children.Add(new Polygon
        {
            Fill = new SolidColorBrush(Color.FromArgb(0xCC, 0x33, 0x22, 0x45)),
            Points = new PointCollection
            {
                new Point(0, 152), new Point(56, 98), new Point(112, 136),
                new Point(158, 108), new Point(CanonicalW, 146),
                new Point(CanonicalW, CanonicalLargeH), new Point(0, CanonicalLargeH)
            }
        });
        canvas.Children.Add(new Polygon
        {
            Fill = new SolidColorBrush(Color.FromArgb(0xF0, 0x1C, 0x15, 0x29)),
            Points = new PointCollection
            {
                new Point(0, 174), new Point(74, 126), new Point(136, 166),
                new Point(CanonicalW, 136), new Point(CanonicalW, CanonicalLargeH),
                new Point(0, CanonicalLargeH)
            }
        });

        scene.Children.Add(canvas);

        // 底部毛玻璃标签
        var pill = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12, 0, 0, 12),
            Padding = new Thickness(9, 4, 9, 4),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(0x88, 0x12, 0x10, 0x1C)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x44, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new FontIcon { Glyph = "\uE91B", FontSize = 11.5, Foreground = new SolidColorBrush(Colors.White), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "相册轮播", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Colors.White), VerticalAlignment = VerticalAlignment.Center }
                }
            }
        };
        scene.Children.Add(pill);

        host.Children.Insert(0, scene);
    }

    /// <summary>壁纸小组件极光山峦微缩画面：呈现精选壁纸与底部半透明信息条质感。</summary>
    private static void AttachWallpaperMiniature(Border tile)
    {
        if (tile.Child is not Grid host) return;

        var scene = new Grid { IsHitTestVisible = false };
        scene.Background = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            GradientStops =
            {
                new GradientStop { Offset = 0.0, Color = Color.FromArgb(0xFF, 0x0B, 0x19, 0x2E) },
                new GradientStop { Offset = 0.52, Color = Color.FromArgb(0xFF, 0x12, 0x3B, 0x4E) },
                new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xFF, 0x1F, 0x6F, 0x6C) }
            }
        };

        var canvas = new Canvas { Width = CanonicalW, Height = CanonicalLargeH, IsHitTestVisible = false };

        // 极光柔带
        var aurora = new Ellipse
        {
            Width = 170, Height = 56,
            Fill = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0, Color = Color.FromArgb(0x00, 0x3E, 0xF2, 0xBC) },
                    new GradientStop { Offset = 0.5, Color = Color.FromArgb(0x5A, 0x3E, 0xF2, 0xBC) },
                    new GradientStop { Offset = 1, Color = Color.FromArgb(0x00, 0x6B, 0xC8, 0xFF) }
                }
            },
            RenderTransform = new RotateTransform { Angle = -14 }
        };
        Canvas.SetLeft(aurora, 16);
        Canvas.SetTop(aurora, 34);
        canvas.Children.Add(aurora);

        // 星点
        foreach (var (sx, sy, sz) in new[] { (34.0, 26.0, 3.0), (88.0, 18.0, 2.5), (154.0, 30.0, 3.5), (126.0, 52.0, 2.0), (54.0, 58.0, 2.0) })
        {
            var star = new Ellipse { Width = sz, Height = sz, Fill = new SolidColorBrush(Color.FromArgb(0xCC, 0xE6, 0xFA, 0xFF)) };
            Canvas.SetLeft(star, sx);
            Canvas.SetTop(star, sy);
            canvas.Children.Add(star);
        }

        // 雪峰剪影
        canvas.Children.Add(new Polygon
        {
            Fill = new SolidColorBrush(Color.FromArgb(0xD8, 0x0E, 0x26, 0x38)),
            Points = new PointCollection
            {
                new Point(0, 148), new Point(44, 102), new Point(92, 134),
                new Point(146, 92), new Point(CanonicalW, 142),
                new Point(CanonicalW, CanonicalLargeH), new Point(0, CanonicalLargeH)
            }
        });
        canvas.Children.Add(new Polygon
        {
            Fill = new SolidColorBrush(Color.FromArgb(0xF0, 0x08, 0x16, 0x22)),
            Points = new PointCollection
            {
                new Point(0, 170), new Point(68, 128), new Point(128, 160),
                new Point(CanonicalW, 124), new Point(CanonicalW, CanonicalLargeH),
                new Point(0, CanonicalLargeH)
            }
        });

        scene.Children.Add(canvas);

        // 底部半透明信息条（呼应主页壁纸磁贴的 InfoBar）
        var bar = new Border
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Padding = new Thickness(12, 8, 12, 9),
            Background = new SolidColorBrush(Color.FromArgb(0x94, 0x08, 0x10, 0x18)),
            Child = new StackPanel
            {
                Spacing = 1,
                Children =
                {
                    new TextBlock { Text = "精选壁纸", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Colors.White) },
                    new TextBlock { Text = "桌面 / 锁屏自动轮播", FontSize = 10, Foreground = new SolidColorBrush(Color.FromArgb(0xBF, 255, 255, 255)) }
                }
            }
        };
        scene.Children.Add(bar);

        host.Children.Insert(0, scene);
    }

    private void RefreshAddedStates()
    {
        var items = ConfigService.Load();
        var light = LauncherAppearance.UsesLightPages(SettingsService.Current.TileTheme);
        var badgeBg = new SolidColorBrush(light
            ? Color.FromArgb(0xE8, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0xCC, 0x10, 0x14, 0x1C));

        foreach (var entry in _entries)
        {
            var added = !entry.Meta.AllowMultiple && ExistsWidget(items, entry.Meta.Kind);
            entry.IsAdded = added;

            if (added)
            {
                entry.CornerBadgeText.Text = "✓ 已添加";
                entry.CornerBadgeText.Foreground = LauncherPageTheme.Success;
                entry.CornerBadge.Background = badgeBg;
                entry.CornerBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x88,
                    LauncherPageTheme.Success.Color.R,
                    LauncherPageTheme.Success.Color.G,
                    LauncherPageTheme.Success.Color.B));
                entry.CornerBadge.Visibility = Visibility.Visible;
            }
            else if (entry.Meta.AllowMultiple)
            {
                entry.CornerBadgeText.Text = "可多个";
                entry.CornerBadgeText.Foreground = LauncherPageTheme.Accent;
                entry.CornerBadge.Background = badgeBg;
                entry.CornerBadge.BorderBrush = LauncherPageTheme.AccentBorder;
                entry.CornerBadge.Visibility = Visibility.Visible;
            }
            else
            {
                entry.CornerBadge.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void OnWeatherChanged() =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_weatherPreviewRefs is not null) TileStyle.FillWeatherTile(_weatherPreviewRefs);
        });

    private void OnMediaChanged() =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_musicPreviewRefs is not null) FillMusicPreview(_musicPreviewRefs);
        });

    // ---- 聚焦说明栏更新 ----

    private void UpdateInfoDock(int index, bool animate)
    {
        if (index < 0 || index >= _entries.Count) return;
        var entry = _entries[index];
        var meta = entry.Meta;
        var changed = index != _lastInfoIndex;
        _lastInfoIndex = index;

        InfoIcon.Glyph = meta.Glyph;
        InfoTitle.Text = meta.Title;
        InfoDesc.Text = meta.Description;

        if (_dockAdd)
        {
            InfoSizeText.Text = "底栏组件";
        }
        else
        {
            InfoSizeText.Text = meta.PreviewSize == TileSize.Large ? "2×2 大磁贴" : "2×1 长磁贴";
        }

        if (entry.IsAdded)
        {
            InfoStatusText.Text = "已添加";
            InfoStatusText.Foreground = LauncherPageTheme.Success;
            var sc = LauncherPageTheme.Success.Color;
            InfoStatusBadge.Background = new SolidColorBrush(Color.FromArgb(0x22, sc.R, sc.G, sc.B));
            InfoStatusBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, sc.R, sc.G, sc.B));
            InfoStatusBadge.Visibility = Visibility.Visible;

            InfoAddIcon.Glyph = "\uE73E";
            InfoAddLabel.Text = "已添加";
            InfoAddButton.Background = LauncherPageTheme.Surface;
            InfoAddButton.BorderBrush = LauncherPageTheme.Border;
            InfoAddButton.BorderThickness = new Thickness(1);
            InfoAddButton.Foreground = LauncherPageTheme.MutedInk;
        }
        else if (meta.AllowMultiple)
        {
            InfoStatusText.Text = "可多个";
            InfoStatusText.Foreground = LauncherPageTheme.Accent;
            InfoStatusBadge.Background = LauncherPageTheme.AccentTint;
            InfoStatusBadge.BorderBrush = LauncherPageTheme.AccentBorder;
            InfoStatusBadge.Visibility = Visibility.Visible;

            InfoAddIcon.Glyph = "\uE710";
            InfoAddLabel.Text = _dockAdd ? "加到底栏" : "添加";
            InfoAddButton.Background = LauncherPageTheme.Accent;
            InfoAddButton.BorderBrush = new SolidColorBrush(Colors.Transparent);
            InfoAddButton.BorderThickness = new Thickness(0);
            InfoAddButton.Foreground = LauncherPageTheme.OnAccent;
        }
        else
        {
            InfoStatusBadge.Visibility = Visibility.Collapsed;

            InfoAddIcon.Glyph = "\uE710";
            InfoAddLabel.Text = _dockAdd ? "加到底栏" : "添加";
            InfoAddButton.Background = LauncherPageTheme.Accent;
            InfoAddButton.BorderBrush = new SolidColorBrush(Colors.Transparent);
            InfoAddButton.BorderThickness = new Thickness(0);
            InfoAddButton.Foreground = LauncherPageTheme.OnAccent;
        }

        if (animate && changed)
            AnimateInfoSwap();
    }

    private void AnimateInfoSwap()
    {
        if (InfoTextPanel.RenderTransform is not CompositeTransform t) return;
        var sb = new Storyboard();
        var fade = new DoubleAnimation
        {
            From = 0.25,
            To = 1,
            Duration = new Duration(TimeSpan.FromMilliseconds(140)),
            EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(fade, InfoTextPanel);
        Storyboard.SetTargetProperty(fade, "Opacity");
        sb.Children.Add(fade);

        var rise = new DoubleAnimation
        {
            From = 4,
            To = 0,
            Duration = new Duration(TimeSpan.FromMilliseconds(140)),
            EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(rise, t);
        Storyboard.SetTargetProperty(rise, "TranslateY");
        sb.Children.Add(rise);
        sb.Begin();
    }

    // ---- 手柄二维空间导航 ----

    public void HandleGamepad(GamepadButtons b)
    {
        if (_entries.Count == 0)
        {
            if (b.HasFlag(GamepadButtons.B) || b.HasFlag(GamepadButtons.View)) ReturnBack();
            return;
        }

        if (b.HasFlag(GamepadButtons.DPadUp)) MoveRow(-1);
        else if (b.HasFlag(GamepadButtons.DPadDown)) MoveRow(1);
        else if (b.HasFlag(GamepadButtons.DPadLeft)) MoveCol(-1);
        else if (b.HasFlag(GamepadButtons.DPadRight)) MoveCol(1);

        if (b.HasFlag(GamepadButtons.A) || b.HasFlag(GamepadButtons.X)) ActivateCurrent();
        else if (b.HasFlag(GamepadButtons.B) || b.HasFlag(GamepadButtons.View)) ReturnBack();
    }

    private void MoveRow(int delta)
    {
        var cur = _entries[_formIndex];
        var bestIdx = -1;
        var bestScore = double.MaxValue;

        for (var i = 0; i < _entries.Count; i++)
        {
            if (i == _formIndex) continue;
            var cand = _entries[i];
            int rowDist;
            if (delta > 0)
            {
                var minRow = cur.GridRow + cur.RowSpan;
                if (cand.GridRow < minRow) continue;
                rowDist = cand.GridRow - minRow;
            }
            else
            {
                var candEnd = cand.GridRow + cand.RowSpan;
                if (candEnd > cur.GridRow) continue;
                rowDist = cur.GridRow - candEnd;
            }

            // 优先同列紧邻项，其次最近列
            var colDist = Math.Abs(cand.GridCol - cur.GridCol);
            var score = colDist * 100.0 + rowDist;
            if (score < bestScore)
            {
                bestScore = score;
                bestIdx = i;
            }
        }

        if (bestIdx >= 0)
        {
            _formIndex = bestIdx;
            _navAnchorRow = _entries[bestIdx].GridRow + (_entries[bestIdx].RowSpan - 1) * 0.5;
            FocusForm(bestIdx);
        }
    }

    private void MoveCol(int delta)
    {
        var cur = _entries[_formIndex];
        var targetCol = cur.GridCol + delta;
        var curStart = cur.GridRow;
        var curEnd = cur.GridRow + cur.RowSpan;

        var bestIdx = -1;
        var bestScore = double.MaxValue;

        for (var i = 0; i < _entries.Count; i++)
        {
            if (i == _formIndex) continue;
            var cand = _entries[i];
            if (cand.GridCol != targetCol) continue;

            var candStart = cand.GridRow;
            var candEnd = cand.GridRow + cand.RowSpan;
            var overlaps = candStart < curEnd && candEnd > curStart;
            var candMid = candStart + (cand.RowSpan - 1) * 0.5;
            var anchorDist = Math.Abs(candMid - _navAnchorRow);

            var score = (overlaps ? 0.0 : 100.0) + anchorDist;
            if (score < bestScore)
            {
                bestScore = score;
                bestIdx = i;
            }
        }

        if (bestIdx >= 0)
        {
            _formIndex = bestIdx;
            // 若是从单行落到大组件，保留锚点行；否则更新锚点行
            if (_entries[bestIdx].RowSpan == 1)
                _navAnchorRow = _entries[bestIdx].GridRow;
            FocusForm(bestIdx);
        }
    }

    private void FocusForm(int i, bool animateInfo = true, bool takeKeyboardFocus = true, bool scrollIntoView = true)
    {
        if (i < 0 || i >= _entries.Count) return;
        var entry = _entries[i];
        FocusRing.HideCurrent(XamlRoot);
        UpdateCursor(i);
        UpdateInfoDock(i, animate: animateInfo);
        if (takeKeyboardFocus)
            entry.Button.Focus(FocusState.Keyboard);
        if (scrollIntoView)
            EnsureVisible(entry.Frame);
    }

    /// <summary>高亮当前聚焦的真实小组件：外框光晕贴合磁贴本体、轻微上浮、标题点亮。</summary>
    private void UpdateCursor(int activeIndex)
    {
        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            var on = i == activeIndex;
            Canvas.SetZIndex(entry.Frame, on ? 2 : 0);
            AnimateLift(entry.Frame, on ? -3 : 0, refreshGlow: on);

            entry.Caption.Foreground = on ? LauncherPageTheme.Ink : LauncherPageTheme.MutedInk;
            entry.Caption.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            entry.Caption.Opacity = on ? 1.0 : 0.80;
            entry.TileShell.Opacity = !on && entry.IsAdded ? 0.72 : 1.0;
        }

        if (activeIndex >= 0 && activeIndex < _entries.Count)
            _glow?.Show(_entries[activeIndex].TileShell, TileStyle.Radius);
        else
            _glow?.Hide();
    }

    private void AnimateLift(UIElement c, double targetY, bool refreshGlow)
    {
        if (c.RenderTransform is not CompositeTransform t) return;
        var sb = new Storyboard();
        var anim = new DoubleAnimation
        {
            To = targetY,
            Duration = new Duration(TimeSpan.FromMilliseconds(140)),
            EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(anim, t);
        Storyboard.SetTargetProperty(anim, "TranslateY");
        sb.Children.Add(anim);
        if (refreshGlow)
            sb.Completed += (_, _) => _glow?.Refresh();
        sb.Begin();
    }

    private static void AnimatePress(UIElement c)
    {
        if (c.RenderTransform is not CompositeTransform t) return;
        var sb = new Storyboard();
        foreach (var prop in new[] { "ScaleX", "ScaleY" })
        {
            var anim = new DoubleAnimationUsingKeyFrames { EnableDependentAnimation = true };
            anim.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 1 });
            anim.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(70), Value = 0.97 });
            anim.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(170), Value = 1 });
            Storyboard.SetTarget(anim, t);
            Storyboard.SetTargetProperty(anim, prop);
            sb.Children.Add(anim);
        }
        sb.Begin();
    }

    private void AnimateTitle()
    {
        if (TitlePanel.RenderTransform is not CompositeTransform t) return;
        var sb = new Storyboard();
        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = new Duration(TimeSpan.FromMilliseconds(280)),
            EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(fade, TitlePanel);
        Storyboard.SetTargetProperty(fade, "Opacity");
        sb.Children.Add(fade);
        var rise = new DoubleAnimation
        {
            From = 6,
            To = 0,
            Duration = new Duration(TimeSpan.FromMilliseconds(280)),
            EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(rise, t);
        Storyboard.SetTargetProperty(rise, "TranslateY");
        sb.Children.Add(rise);
        sb.Begin();
    }

    private void EnsureVisible(FrameworkElement frame)
    {
        try
        {
            SelectionGlow.ScrollIntoView(FormScroll, frame, topMargin: 12, bottomMargin: 14);
            DispatcherQueue.TryEnqueue(() => _glow?.Refresh());
        }
        catch { }
    }

    // ---- 鼠标 / 触屏 / 顶栏返回 ----

    private void OnBackClick(object sender, RoutedEventArgs e) => ReturnBack();

    private void ReturnBack()
    {
        if (_dockAdd) App.Main?.ReturnToDock(this);
        else App.Main?.ShowMainPage();
    }

    private void OnWidgetPointerEntered(int index, PointerRoutedEventArgs e)
    {
        // 鼠标悬停即时切换聚焦并展示该组件说明；触屏走点按选中再点按添加
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
        if (index < 0 || index >= _entries.Count || index == _formIndex) return;
        _formIndex = index;
        _navAnchorRow = _entries[index].GridRow + (_entries[index].RowSpan - 1) * 0.5;
        FocusForm(index, animateInfo: true, takeKeyboardFocus: false, scrollIntoView: false);
    }

    private void OnWidgetClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b) return;
        var idx = _entries.FindIndex(entry => ReferenceEquals(entry.Button, b));
        if (idx < 0) return;

        // 触屏首次轻点只聚焦并显示该组件说明，再次轻点才执行添加
        if (idx != _formIndex)
        {
            _formIndex = idx;
            _navAnchorRow = _entries[idx].GridRow + (_entries[idx].RowSpan - 1) * 0.5;
            FocusForm(idx);
            return;
        }

        ActivateCurrent();
    }

    private void OnInfoAddClick(object sender, RoutedEventArgs e) => ActivateCurrent();

    private void ActivateCurrent()
    {
        if (_formIndex < 0 || _formIndex >= _entries.Count) return;
        var entry = _entries[_formIndex];
        AnimatePress(entry.Frame);
        AddWidget(entry.Meta.Kind);
    }

    // ---- 添加小组件逻辑（与原有主页/底栏/抽屉行为完全一致）----

    private static void ShowStatusFeedback(string message)
        => FloatingToastService.Show(message, warning: true);

    private bool CommitWidget(List<LaunchItem> items, LaunchItem it)
    {
        if (_dockAdd)
        {
            if (items.Count(x => x.Kind == LaunchKind.Widget && x.LauncherHidden && !x.DockHidden) >= 5)
            {
                ShowStatusFeedback("底栏最多 5 个组件，请先长按删除一个");
                return false;
            }
            it.LauncherHidden = true;
            it.DockHidden = false;
        }
        var req = _dockAdd ? null : App.Main?.PendingDrawerInsert;
        if (req is not null)
        {
            App.Main!.PendingDrawerInsert = null;
            if (!DrawerService.TryInsert(items, req, it, out var error))
            {
                ShowStatusFeedback(error ?? "抽屉放不下这个磁贴");
                return false;
            }
        }
        else
        {
            items.Add(it);
        }
        ConfigService.Save(items);
        if (_dockAdd)
        {
            _ = DockHost.ApplyAsync();
            FloatingToastService.Show($"组件「{it.Name}」已加到底栏");
            App.Main?.ReturnToDock(this);
        }
        else App.Main?.ShowMainPage();
        return true;
    }

    private bool ExistsWidget(List<LaunchItem> items, WidgetKind kind)
        => DrawerService.Anywhere(items, it => it.Kind == LaunchKind.Widget && it.WidgetKind == kind
            && (!_dockAdd || (it.LauncherHidden && !it.DockHidden)));

    private void AddWidget(WidgetKind kind)
    {
        var items = ConfigService.Load();
        var pageIndex = App.Main?.CurrentHomePage ?? 0;
        var dest = _dockAdd ? "底栏" : "主页";

        switch (kind)
        {
            case WidgetKind.Music:
                if (ExistsWidget(items, WidgetKind.Music)) { ShowStatusFeedback($"音乐控制器已在{dest}"); return; }
                CommitWidget(items, new LaunchItem { Name = "音乐控制器", Target = "widget:music", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Music, PageIndex = pageIndex, Size = TileSize.Large });
                break;

            case WidgetKind.Photos:
                if (ExistsWidget(items, WidgetKind.Photos)) { ShowStatusFeedback($"图片组已在{dest}"); return; }
                CommitWidget(items, new LaunchItem { Name = "图片组", Target = "widget:photos", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Photos, PageIndex = pageIndex, Size = TileSize.Large });
                break;

            case WidgetKind.Weather:
                if (ExistsWidget(items, WidgetKind.Weather)) { ShowStatusFeedback($"天气已在{dest}"); return; }
                if (CommitWidget(items, new LaunchItem { Name = "天气", Target = "widget:weather", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Weather, PageIndex = pageIndex, Size = TileSize.Wide }))
                    WeatherService.EnsureFresh();
                break;

            case WidgetKind.Mapping:
                CommitWidget(items, new LaunchItem { Name = "", Target = "widget:mapping:" + Guid.NewGuid().ToString("N"), Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Mapping, PageIndex = pageIndex, Size = TileSize.Wide });
                break;

            case WidgetKind.Trainer:
                if (ExistsWidget(items, WidgetKind.Trainer)) { ShowStatusFeedback($"修改器已在{dest}"); return; }
                CommitWidget(items, new LaunchItem { Name = "修改器", Target = "widget:trainer", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Trainer, PageIndex = pageIndex, Size = TileSize.Wide });
                break;

            case WidgetKind.Backup:
                if (ExistsWidget(items, WidgetKind.Backup)) { ShowStatusFeedback($"游戏存档已在{dest}"); return; }
                CommitWidget(items, new LaunchItem { Name = "游戏存档", Target = "widget:backup", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Backup, PageIndex = pageIndex, Size = TileSize.Wide });
                break;

            case WidgetKind.GamepadMap:
                CommitWidget(items, new LaunchItem { Name = "手柄映射", Target = "widget:gamepadmap:" + Guid.NewGuid().ToString("N"), Kind = LaunchKind.Widget, WidgetKind = WidgetKind.GamepadMap, PageIndex = pageIndex, Size = TileSize.Wide });
                break;

            case WidgetKind.OptiScaler:
                if (ExistsWidget(items, WidgetKind.OptiScaler)) { ShowStatusFeedback($"OptiScaler 已在{dest}"); return; }
                CommitWidget(items, new LaunchItem { Name = "OptiScaler", Target = "widget:optiscaler", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.OptiScaler, PageIndex = pageIndex, Size = TileSize.Wide });
                break;

            case WidgetKind.RecycleBin:
                if (ExistsWidget(items, WidgetKind.RecycleBin)) { ShowStatusFeedback($"回收站已在{dest}"); return; }
                CommitWidget(items, new LaunchItem { Name = "回收站", Target = "widget:recyclebin", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.RecycleBin, PageIndex = pageIndex, Size = TileSize.Wide });
                break;

            case WidgetKind.Foreground:
                if (ExistsWidget(items, WidgetKind.Foreground)) { ShowStatusFeedback($"前台应用已在{dest}"); return; }
                CommitWidget(items, new LaunchItem { Name = "前台应用", Target = "widget:foreground", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Foreground, PageIndex = pageIndex, Size = TileSize.Wide });
                break;

            case WidgetKind.System:
                if (ExistsWidget(items, WidgetKind.System)) { ShowStatusFeedback($"系统已在{dest}"); return; }
                CommitWidget(items, new LaunchItem { Name = "系统", Target = "widget:system", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.System, PageIndex = pageIndex, Size = TileSize.Wide });
                break;

            case WidgetKind.Performance:
                if (ExistsWidget(items, WidgetKind.Performance)) { ShowStatusFeedback($"性能控制已在{dest}"); return; }
                CommitWidget(items, new LaunchItem
                {
                    Name = "性能控制",
                    Target = "widget:performance",
                    Kind = LaunchKind.Widget,
                    WidgetKind = WidgetKind.Performance,
                    PerformancePowerMode = true,
                    PerformanceFrameLimit = true,
                    PerformancePowerLimit = true,
                    PerformanceCpuFrequency = true,
                    PerformanceCpuBoost = true,
                    PageIndex = pageIndex,
                    Size = TileSize.Large
                });
                break;

            case WidgetKind.Monitor:
                if (ExistsWidget(items, WidgetKind.Monitor)) { ShowStatusFeedback($"性能监控已在{dest}"); return; }
                CommitWidget(items, new LaunchItem { Name = "性能监控", Target = "widget:monitor", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Monitor, PageIndex = pageIndex, Size = TileSize.Wide });
                break;

            case WidgetKind.DownloadMode:
                if (ExistsWidget(items, WidgetKind.DownloadMode)) { ShowStatusFeedback($"下载模式已在{dest}"); return; }
                CommitWidget(items, new LaunchItem { Name = "下载模式", Target = "widget:downloadmode", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.DownloadMode, PageIndex = pageIndex, Size = TileSize.Wide });
                break;

            case WidgetKind.FileTransfer:
                if (ExistsWidget(items, WidgetKind.FileTransfer)) { ShowStatusFeedback($"文件传输已在{dest}"); return; }
                CommitWidget(items, new LaunchItem { Name = "文件传输", Target = "widget:filetransfer", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.FileTransfer, PageIndex = pageIndex, Size = TileSize.Wide });
                break;

            case WidgetKind.LosslessScaling:
                if (ExistsWidget(items, WidgetKind.LosslessScaling)) { ShowStatusFeedback($"小黄鸭已在{dest}"); return; }
                CommitWidget(items, new LaunchItem { Name = "小黄鸭", Target = "widget:lossless", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.LosslessScaling, PageIndex = pageIndex, Size = TileSize.Wide });
                break;

            case WidgetKind.Keyboard:
                if (ExistsWidget(items, WidgetKind.Keyboard)) { ShowStatusFeedback($"屏幕键盘已在{dest}"); return; }
                CommitWidget(items, new LaunchItem { Name = "屏幕键盘", Target = "widget:keyboard", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Keyboard, PageIndex = pageIndex, Size = TileSize.Wide });
                break;

            case WidgetKind.Clash:
                if (ExistsWidget(items, WidgetKind.Clash)) { ShowStatusFeedback($"Clash 已在{dest}"); return; }
                CommitWidget(items, new LaunchItem { Name = "Clash", Target = "widget:clash", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Clash, PageIndex = pageIndex, Size = TileSize.Wide });
                break;

            case WidgetKind.Wallpaper:
                if (ExistsWidget(items, WidgetKind.Wallpaper)) { ShowStatusFeedback($"壁纸已在{dest}"); return; }
                CommitWidget(items, new LaunchItem
                {
                    Name = "壁纸",
                    Target = "widget:wallpaper",
                    Kind = LaunchKind.Widget,
                    WidgetKind = WidgetKind.Wallpaper,
                    PageIndex = pageIndex,
                    Size = TileSize.Large,
                    SlideshowSpeed = PhotoSpeed.Slow
                });
                break;

            case WidgetKind.ScreenTranslate:
                if (ExistsWidget(items, WidgetKind.ScreenTranslate)) { ShowStatusFeedback($"屏幕翻译已在{dest}"); return; }
                CommitWidget(items, new LaunchItem { Name = "屏幕翻译", Target = "widget:screentranslate", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.ScreenTranslate, PageIndex = pageIndex, Size = TileSize.Wide });
                break;
        }
    }
}
