using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;

namespace GameLocker;

/// <summary>
/// 小组件页：列出可添加的小组件（音乐控制器 / 图片组 / 天气 / 映射 / 修改器 / 游戏存档 / 手柄映射 / OptiScaler / 回收站 / 前台应用），磁贴预览完全复用主页磁贴样式。
/// 手柄：方向=移动光标，A/X=添加到主页，B/View=返回主页。
/// </summary>
public sealed partial class WidgetPage : Page
{
    private Control[] _formControls = [];
    private int _formIndex;

    /// <summary>预览用固定音乐组件项（Target 稳定哈希配色，与主页添加后的磁贴一致；固定 2×2 大磁贴）</summary>
    private static readonly LaunchItem PreviewItem = new()
    {
        Name = "音乐控制器",
        Target = "widget:music",
        Kind = LaunchKind.Widget,
        WidgetKind = WidgetKind.Music,
        Size = TileSize.Large
    };

    /// <summary>预览用固定图片组项（未定向文件夹，磁贴显示占位提示）</summary>
    private static readonly LaunchItem PhotoPreviewItem = new()
    {
        Name = "图片组",
        Target = "widget:photos",
        Kind = LaunchKind.Widget,
        WidgetKind = WidgetKind.Photos,
        Size = TileSize.Large
    };

    /// <summary>预览用固定天气项（2×2 大磁贴展示全部字段；实际添加时为默认"长"尺寸）</summary>
    private static readonly LaunchItem WeatherPreviewItem = new()
    {
        Name = "天气",
        Target = "widget:weather",
        Kind = LaunchKind.Widget,
        WidgetKind = WidgetKind.Weather,
        Size = TileSize.Large
    };

    /// <summary>预览用固定映射项（无自定义标题 → 显示映射按键名占位；实际添加时为默认"长"尺寸）</summary>
    private static readonly LaunchItem MappingPreviewItem = new()
    {
        Name = "",
        Target = "widget:mapping",
        Kind = LaunchKind.Widget,
        WidgetKind = WidgetKind.Mapping,
        Size = TileSize.Large
    };

    /// <summary>预览用固定修改器项（扳手图标 + 名称，无实时状态；实际添加时为默认"长"尺寸）</summary>
    private static readonly LaunchItem TrainerPreviewItem = new()
    {
        Name = "修改器",
        Target = "widget:trainer",
        Kind = LaunchKind.Widget,
        WidgetKind = WidgetKind.Trainer,
        Size = TileSize.Large
    };

    /// <summary>预览用固定游戏存档项（保存图标 + 名称，无实时状态；实际添加时为默认"长"尺寸）</summary>
    private static readonly LaunchItem BackupPreviewItem = new()
    {
        Name = "游戏存档",
        Target = "widget:backup",
        Kind = LaunchKind.Widget,
        WidgetKind = WidgetKind.Backup,
        Size = TileSize.Large
    };

    /// <summary>预览用固定手柄映射项（手柄图标 + 开关状态，无实时状态；实际添加时为默认"长"尺寸）</summary>
    private static readonly LaunchItem GamepadMapPreviewItem = new()
    {
        Name = "手柄映射",
        Target = "widget:gamepadmap",
        Kind = LaunchKind.Widget,
        WidgetKind = WidgetKind.GamepadMap,
        Size = TileSize.Large
    };

    /// <summary>预览用固定 OptiScaler 项（图像图标 + 名称，无实时状态；实际添加时为默认"长"尺寸）</summary>
    private static readonly LaunchItem OptiScalerPreviewItem = new()
    {
        Name = "OptiScaler",
        Target = "widget:optiscaler",
        Kind = LaunchKind.Widget,
        WidgetKind = WidgetKind.OptiScaler,
        Size = TileSize.Large
    };

    /// <summary>预览用固定回收站项（垃圾桶图标 + 名称，无实时状态；实际添加时为默认"长"尺寸）</summary>
    private static readonly LaunchItem RecycleBinPreviewItem = new()
    {
        Name = "回收站",
        Target = "widget:recyclebin",
        Kind = LaunchKind.Widget,
        WidgetKind = WidgetKind.RecycleBin,
        Size = TileSize.Large
    };

    /// <summary>预览用固定前台应用项（显示当前前台应用的图标/进程名/状态；实际添加时为默认"长"尺寸）</summary>
    private static readonly LaunchItem ForegroundPreviewItem = new()
    {
        Name = "前台应用",
        Target = "widget:foreground",
        Kind = LaunchKind.Widget,
        WidgetKind = WidgetKind.Foreground,
        Size = TileSize.Large
    };

    /// <summary>预览用固定系统项（默认显示"Win 设置"；实际添加时为默认"长"尺寸）</summary>
    private static readonly LaunchItem SystemPreviewItem = new()
    {
        Name = "系统",
        Target = "widget:system",
        Kind = LaunchKind.Widget,
        WidgetKind = WidgetKind.System,
        Size = TileSize.Wide
    };

    /// <summary>预览用固定下载模式项（待机状态；实际添加时为默认"长"尺寸）</summary>
    private static readonly LaunchItem DownloadPreviewItem = new()
    {
        Name = "下载模式",
        Target = "widget:downloadmode",
        Kind = LaunchKind.Widget,
        WidgetKind = WidgetKind.DownloadMode,
        Size = TileSize.Wide
    };

    /// <summary>预览用固定性能监控项（状态点 + 已停止；实际添加时为默认"长"尺寸）</summary>
    private static readonly LaunchItem MonitorPreviewItem = new()
    {
        Name = "性能监控",
        Target = "widget:monitor",
        Kind = LaunchKind.Widget,
        WidgetKind = WidgetKind.Monitor,
        Size = TileSize.Wide
    };

    /// <summary>预览用固定性能控制项（档位读取缓存，未知显示"—"；实际添加时为固定 2×2 大磁贴）</summary>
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

    /// <summary>预览用固定文件传输项（发送图标 + 名称；实际添加时为默认"长"尺寸）</summary>
    private static readonly LaunchItem FileTransferPreviewItem = new()
    {
        Name = "文件传输",
        Target = "widget:filetransfer",
        Kind = LaunchKind.Widget,
        WidgetKind = WidgetKind.FileTransfer,
        Size = TileSize.Wide
    };

    /// <summary>预览用固定小黄鸭项（闪电图标 + 安装/运行状态；实际添加时为默认"长"尺寸）</summary>
    private static readonly LaunchItem LosslessScalPreviewItem = new()
    {
        Name = "小黄鸭",
        Target = "widget:lossless",
        Kind = LaunchKind.Widget,
        WidgetKind = WidgetKind.LosslessScaling,
        Size = TileSize.Wide
    };

    /// <summary>预览用固定屏幕键盘项（键盘图标 + 名称；实际添加时为默认"长"尺寸）</summary>
    private static readonly LaunchItem KeyboardPreviewItem = new()
    {
        Name = "屏幕键盘",
        Target = "widget:keyboard",
        Kind = LaunchKind.Widget,
        WidgetKind = WidgetKind.Keyboard,
        Size = TileSize.Wide
    };

    /// <summary>预览用固定 Clash 项（白色猫头剪影 + 连接状态；实际添加时为默认"长"尺寸）</summary>
    private static readonly LaunchItem ClashPreviewItem = new()
    {
        Name = "Clash",
        Target = "widget:clash",
        Kind = LaunchKind.Widget,
        WidgetKind = WidgetKind.Clash,
        Size = TileSize.Wide
    };

    /// <summary>预览用固定屏幕翻译项（翻译图标 + 开关状态；实际添加时为默认"长"尺寸）</summary>
    private static readonly LaunchItem ScreenTranslatePreviewItem = new()
    {
        Name = "屏幕翻译",
        Target = "widget:screentranslate",
        Kind = LaunchKind.Widget,
        WidgetKind = WidgetKind.ScreenTranslate,
        Size = TileSize.Wide
    };

    /// <summary>预览磁贴框架（订阅天气变化时刷新文字）</summary>
    private TileStyle.WeatherTileRefs? _weatherPreviewRefs;

    /// <summary>性能控制预览引用（后台刷新电源状态后更新档位读数）</summary>
    private TileStyle.PerformanceTileRefs? _perfPreviewRefs;

    /// <summary>与 _formControls 同序的组件类型，用来在"从底栏添加"时隐藏不支持的类型。</summary>
    private static readonly WidgetKind[] CardKinds =
    [
        WidgetKind.Music, WidgetKind.Photos, WidgetKind.Weather, WidgetKind.Mapping,
        WidgetKind.Trainer, WidgetKind.Backup, WidgetKind.GamepadMap, WidgetKind.OptiScaler,
        WidgetKind.RecycleBin, WidgetKind.Foreground, WidgetKind.System, WidgetKind.Performance,
        WidgetKind.DownloadMode, WidgetKind.Monitor, WidgetKind.FileTransfer, WidgetKind.LosslessScaling,
        WidgetKind.Keyboard, WidgetKind.Clash, WidgetKind.Wallpaper, WidgetKind.ScreenTranslate
    ];

    /// <summary>支持放进底栏的组件；从开始图标进入添加页时，其余卡片直接隐藏。</summary>
    private static readonly WidgetKind[] DockSupportedKinds =
    [
        WidgetKind.Trainer, WidgetKind.Backup, WidgetKind.OptiScaler, WidgetKind.RecycleBin,
        WidgetKind.Performance, WidgetKind.DownloadMode, WidgetKind.Monitor, WidgetKind.FileTransfer,
        WidgetKind.Keyboard, WidgetKind.LosslessScaling, WidgetKind.ScreenTranslate
    ];

    /// <summary>每张小组件卡片常驻于名称下方的精简副标题（按 Tag 索引）。</summary>
    private static readonly Dictionary<string, string> ShortDescByTag =
        new(StringComparer.OrdinalIgnoreCase)
    {
        ["music"] = "播放暂停与切歌，A 键控制播放",
        ["photo"] = "轮播文件夹图片，R3 选择目录",
        ["weather"] = "显示当地实时天气、温湿度与风力",
        ["mapping"] = "按键映射为快捷宏，点按即触发",
        ["trainer"] = "自动下载并启动当前游戏修改器",
        ["backup"] = "一键备份游戏存档，Y 键快速恢复",
        ["gamepadmap"] = "将手柄按键映射为键盘鼠标操作",
        ["optiscaler"] = "检测游戏适配，一键注入或还原",
        ["recyclebin"] = "A 打开回收站，Y 一键清空",
        ["foreground"] = "监测前台应用，冻结或结束进程",
        ["system"] = "音量亮度、网络蓝牙等快捷开关",
        ["performance"] = "按硬件型号调节电源与性能调度",
        ["downloadmode"] = "定时熄屏静音下载，留进度时钟",
        ["monitor"] = "置顶显示帧率、功耗温度与内存",
        ["filetransfer"] = "局域网跨设备快速互传文件",
        ["lossless"] = "一键启动小黄鸭并触发窗口补帧",
        ["keyboard"] = "贴边竖向软键盘，直输前台应用",
        ["clash"] = "A 开关系统代理，Y 测速选节点",
        ["wallpaper"] = "轮播精选壁纸，A 设为桌面锁屏",
        ["screentranslate"] = "实时翻译当前窗口并显示字幕",
    };

    /// <summary>从底栏开始按钮的"小组件"卡片进入：添加后只进底栏，不占启动器主页。</summary>
    public static bool PendingDockAdd;
    private readonly bool _dockAdd;
    private readonly Dictionary<Control, Grid> _cardFrames = new();
    private SelectionGlow? _glow;

    public WidgetPage()
    {
        InitializeComponent();
        // 卡片用自绘圆角光标；仍可聚焦以支持键盘和手柄输入。
        FocusRing.Attach(this);
        if (Content is Panel root) _glow = SelectionGlow.Attach(root, themeBrush: LauncherPageTheme.Accent);
        _dockAdd = PendingDockAdd;
        PendingDockAdd = false;
        _formControls = [MusicWidgetCard, PhotoWidgetCard, WeatherWidgetCard, MappingWidgetCard, TrainerWidgetCard, BackupWidgetCard, GamepadMapWidgetCard, OptiScalerWidgetCard, RecycleBinWidgetCard, ForegroundWidgetCard, SystemWidgetCard, PerformanceWidgetCard, DownloadModeWidgetCard, MonitorWidgetCard, FileTransferWidgetCard, LosslessScalWidgetCard, KeyboardWidgetCard, ClashWidgetCard, WallpaperWidgetCard, ScreenTranslateWidgetCard];

        // 从开始图标进入"添加到底栏"：只留下支持底栏的组件，其它卡片隐藏且不参与手柄/鼠标选择
        if (_dockAdd)
        {
            var visible = new List<Control>();
            for (var i = 0; i < _formControls.Length && i < CardKinds.Length; i++)
            {
                if (DockSupportedKinds.Contains(CardKinds[i]))
                    visible.Add(_formControls[i]);
                else
                    _formControls[i].Visibility = Visibility.Collapsed;
            }
            _formControls = visible.ToArray();
        }

        // 每张卡片：包框、内嵌极简副标题并挂"可多个"角标
        foreach (var c in _formControls.OfType<Button>())
            WrapStack(c);

        // 磁贴式自适应：窗口宽度变化（侧边栏 ↔ 全屏/居中）时按可用宽度重排列数
        FormScroll.SizeChanged += (_, _) => LayoutCards();
        Loaded += (_, _) =>
        {
            LayoutCards();
            AnimateTitle();
        };
    }

    /// <summary>把卡片内容包进框：本体铺满格子（与其他卡片同高同宽），不再垫错位堆叠卡；
    /// 可重复添加的组件在右上角挂类型色"可多个"胶囊。光晕和按钮同层，滚动和按压动效一起移动。</summary>
    private void WrapStack(Button b)
    {
        if (b.Content is not UIElement content) return;
        var fill = b.Background;
        b.UseSystemFocusVisuals = false;
        b.Content = null;
        b.Padding = new Thickness(0);
        b.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        var frame = new Grid { RenderTransform = new CompositeTransform() };
        FormPanel.Children.Remove(b);
        b.HorizontalAlignment = HorizontalAlignment.Stretch;
        b.VerticalAlignment = VerticalAlignment.Stretch;
        frame.Children.Add(b);
        FormPanel.Children.Add(frame);
        _cardFrames.Add(b, frame);

        var grid = new Grid();

        if (content is StackPanel sp)
        {
            sp.Spacing = 7;
            if (sp.Children.FirstOrDefault() is Viewbox vb)
                vb.MaxHeight = 108;
            if (sp.Children.Count >= 2 && sp.Children[1] is StackPanel titleRow)
            {
                foreach (var tb in titleRow.Children.OfType<TextBlock>())
                {
                    tb.FontSize = 14;
                    tb.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                }
            }
            if (b.Tag is string tag && ShortDescByTag.TryGetValue(tag, out var shortDesc))
            {
                sp.Children.Add(new TextBlock
                {
                    Text = shortDesc,
                    FontSize = 10.5,
                    LineHeight = 14.5,
                    Foreground = LauncherPageTheme.MutedInk,
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 2,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MinHeight = 29,
                    Margin = new Thickness(0, -3, 0, 0)
                });
            }
        }

        if (content is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(new Border
        {
            BorderThickness = new Thickness(1),
            BorderBrush = LauncherPageTheme.Border,
            CornerRadius = b.CornerRadius,
            Background = fill,
            Padding = new Thickness(10, 10, 10, 9),
            Child = content
        });

        // 可重复添加的组件在右上角显示主题色胶囊。
        if (b.Tag as string is "mapping" or "gamepadmap")
        {
            grid.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 9, 9, 0),
                CornerRadius = new CornerRadius(8),
                Background = LauncherPageTheme.AccentTint,
                BorderThickness = new Thickness(1),
                BorderBrush = LauncherPageTheme.AccentBorder,
                Padding = new Thickness(7, 1, 7, 2),
                Child = new TextBlock
                {
                    Text = "可多个",
                    FontSize = 10,
                    Foreground = LauncherPageTheme.Accent
                }
            });
        }

        b.Content = grid;
    }

    /// <summary>标题入场：淡入 + 轻微上移，给最上方标题一点动效</summary>
    private void AnimateTitle()
    {
        if (TitlePanel.RenderTransform is not CompositeTransform t) return;
        var sb = new Storyboard();
        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = new Duration(TimeSpan.FromMilliseconds(320)),
            EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(fade, TitlePanel);
        Storyboard.SetTargetProperty(fade, "Opacity");
        sb.Children.Add(fade);
        var rise = new DoubleAnimation
        {
            From = 8,
            To = 0,
            Duration = new Duration(TimeSpan.FromMilliseconds(320)),
            EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(rise, t);
        Storyboard.SetTargetProperty(rise, "TranslateY");
        sb.Children.Add(rise);
        sb.Begin();
    }

    // ---- 卡片排布（仿主页 LayoutTiles：卡片尺寸固定，列数随可用宽度变，整块居中）----

    /// <summary>卡片宽/高与间距：宽度取侧边栏下 3 列等宽时的值（约 142），窗口变宽就多排一列，卡片本身不变大</summary>
    private const double CardW = 142;
    private const double CardH = 192;
    private const double CardGap = 12;

    /// <summary>顶部留白：第一排选中上浮（-3）时，白框不会被 ScrollViewer 上缘裁掉</summary>
    private const double CardEdgePad = 12;

    private void LayoutCards()
    {
        if (FormPanel is null || FormScroll is null) return;
        var avail = FormScroll.ViewportWidth;   // 已扣除 ScrollViewer 的 Padding
        if (avail <= 0) return;

        var pitch = CardW + CardGap;
        var cols = Math.Max(1, (int)((avail + CardGap) / pitch));
        var offsetX = Math.Max(0, (avail - (cols * pitch - CardGap)) / 2);

        double bottom = 0;
        for (var i = 0; i < _formControls.Length; i++)
        {
            var frame = _cardFrames[_formControls[i]];
            var y = CardEdgePad + (double)(i / cols) * (CardH + CardGap);
            frame.Width = CardW;
            frame.Height = CardH;
            Canvas.SetLeft(frame, offsetX + i % cols * pitch);
            Canvas.SetTop(frame, y);
            bottom = Math.Max(bottom, y + CardH);
        }
        // Canvas 需要显式尺寸，底部保留标准留白
        FormPanel.Width = avail;
        FormPanel.Height = bottom + CardEdgePad;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var previewBackdrop = TileStyle.PreviewBackdrop;
        ContentPresenter[] previews =
        [
            TilePreviewHost, PhotoPreviewHost, WeatherPreviewHost, MappingPreviewHost, TrainerPreviewHost,
            BackupPreviewHost, GamepadMapPreviewHost, OptiScalerPreviewHost, RecycleBinPreviewHost,
            ForegroundPreviewHost, SystemPreviewHost, PerformancePreviewHost, DownloadPreviewHost,
            MonitorPreviewHost, FileTransferPreviewHost, LosslessScalPreviewHost, KeyboardPreviewHost,
            ClashPreviewHost, WallpaperPreviewHost, ScreenTranslatePreviewHost
        ];
        foreach (var preview in previews) preview.Background = previewBackdrop;
        // 磁贴预览：与主页同一套样式构建（按钮传 null → 预览中禁用；图片组固定居中裁切）
        var (w, h) = (2 * TileStyle.Unit + TileStyle.Gap, 2 * TileStyle.Unit + TileStyle.Gap);
        TilePreviewHost.Content = TileStyle.BuildMusicTile(
            PreviewItem, w, h, TileStyle.AccentFor(PreviewItem), TileStyle.IsNoColor(PreviewItem),
            null, null, null).Tile;
        PhotoPreviewHost.Content = TileStyle.BuildPhotoTile(
            PhotoPreviewItem, w, h, null, "图片组\n按 R3 选择图片文件夹").Tile;
        // 天气预览：与主页同一构建 + 同一填充，数据变化时实时更新预览文字
        var (weatherTile, weatherRefs) = TileStyle.BuildWeatherTile(
            WeatherPreviewItem, w, h, TileStyle.AccentFor(WeatherPreviewItem),
            TileStyle.IsNoColor(WeatherPreviewItem));
        TileStyle.FillWeatherTile(weatherRefs);
        WeatherPreviewHost.Content = weatherTile;
        _weatherPreviewRefs = weatherRefs;
        // 映射预览：与主页同一构建（未设置按键 → 显示占位文案）
        MappingPreviewHost.Content = TileStyle.BuildMappingTile(
            MappingPreviewItem, w, h, TileStyle.AccentFor(MappingPreviewItem),
            TileStyle.IsNoColor(MappingPreviewItem));
        // 修改器预览：与主页同一构建（扳手图标 + 名称）
        TrainerPreviewHost.Content = TileStyle.BuildTrainerTile(
            TrainerPreviewItem, w, h, TileStyle.AccentFor(TrainerPreviewItem),
            TileStyle.IsNoColor(TrainerPreviewItem));
        // 游戏存档预览：与主页同一构建（保存图标 + 名称）
        BackupPreviewHost.Content = TileStyle.BuildBackupTile(
            BackupPreviewItem, w, h, TileStyle.AccentFor(BackupPreviewItem),
            TileStyle.IsNoColor(BackupPreviewItem));
        // 手柄映射预览：与主页同一构建（手柄图标 + 开关状态，预览显示"映射关"）
        var (gamepadMapTile, gamepadMapRefs) = TileStyle.BuildGamepadMapTile(
            GamepadMapPreviewItem, w, h, TileStyle.AccentFor(GamepadMapPreviewItem),
            TileStyle.IsNoColor(GamepadMapPreviewItem));
        TileStyle.FillGamepadMapState(gamepadMapRefs, GamepadMapPreviewItem);
        GamepadMapPreviewHost.Content = gamepadMapTile;
        // OptiScaler 预览：与主页同一构建（图像图标 + 名称）
        OptiScalerPreviewHost.Content = TileStyle.BuildOptiScalerTile(
            OptiScalerPreviewItem, w, h, TileStyle.AccentFor(OptiScalerPreviewItem),
            TileStyle.IsNoColor(OptiScalerPreviewItem));
        // 回收站预览：与主页同一构建（标准磁贴：垃圾桶图标 + 名称）
        RecycleBinPreviewHost.Content = TileStyle.BuildStandardTile(
            RecycleBinPreviewItem, null, w, h, TileStyle.AccentFor(RecycleBinPreviewItem),
            TileStyle.IsNoColor(RecycleBinPreviewItem));
        // 前台应用预览：与主页同一构建（应用图标 + 进程名 + 状态，实时取当前前台应用）
        var (fgTile, fgRefs) = TileStyle.BuildForegroundTile(
            ForegroundPreviewItem, w, h, TileStyle.AccentFor(ForegroundPreviewItem),
            TileStyle.IsNoColor(ForegroundPreviewItem));
        TileStyle.FillForegroundTile(fgRefs);
        ForegroundPreviewHost.Content = fgTile;
        // 系统预览：与主页同一构建（图标 + 面板项名称 + 读数）
        var (sysTile, sysRefs) = TileStyle.BuildSystemTile(
            SystemPreviewItem, w, h, TileStyle.AccentFor(SystemPreviewItem),
            TileStyle.IsNoColor(SystemPreviewItem));
        TileStyle.FillSystemTile(sysRefs, SystemPreviewItem);
        SystemPreviewHost.Content = sysTile;
        // 性能控制预览：与主页同一构建（图标 + 查看项名称 + 读数；档位先读缓存，再后台刷新）
        var (perfTile, perfRefs) = TileStyle.BuildPerformanceTile(
            PerformancePreviewItem, w, w, TileStyle.AccentFor(PerformancePreviewItem),
            TileStyle.IsNoColor(PerformancePreviewItem));
        TileStyle.FillPerformanceTile(perfRefs, PerformancePreviewItem);
        PerformancePreviewHost.Content = perfTile;
        _perfPreviewRefs = perfRefs;
        _ = PerformanceService.RefreshCacheAsync().ContinueWith(_ =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_perfPreviewRefs is not null)
                    TileStyle.FillPerformanceTile(_perfPreviewRefs, PerformancePreviewItem);
            }));
        // 下载模式预览：与主页同一构建（下载图标 + 名称 + 待机状态）
        var (dlTile, dlRefs) = TileStyle.BuildDownloadTile(
            DownloadPreviewItem, w, h, TileStyle.AccentFor(DownloadPreviewItem),
            TileStyle.IsNoColor(DownloadPreviewItem));
        TileStyle.FillDownloadState(dlRefs, DownloadPreviewItem);
        DownloadPreviewHost.Content = dlTile;
        // 性能监控预览：与主页同一构建（状态点 + 运行状态，预览显示"已停止"）
        var (monTile, monRefs) = TileStyle.BuildMonitorTile(
            MonitorPreviewItem, w, h, TileStyle.AccentFor(MonitorPreviewItem),
            TileStyle.IsNoColor(MonitorPreviewItem));
        TileStyle.FillMonitorState(monRefs, MonitorPreviewItem);
        MonitorPreviewHost.Content = monTile;
        // 文件传输预览：标准磁贴外观（发送图标 + 名称）
        FileTransferPreviewHost.Content = TileStyle.BuildStandardTile(
            FileTransferPreviewItem, null, w, h, TileStyle.AccentFor(FileTransferPreviewItem),
            TileStyle.IsNoColor(FileTransferPreviewItem));
        // 小黄鸭预览：与主页同一构建（安装/运行状态）
        var (lossTile, lossRefs) = TileStyle.BuildLosslessTile(
            LosslessScalPreviewItem, w, h, TileStyle.AccentFor(LosslessScalPreviewItem),
            TileStyle.IsNoColor(LosslessScalPreviewItem));
        TileStyle.FillLosslessState(lossRefs, LosslessScalPreviewItem);
        LosslessScalPreviewHost.Content = lossTile;
        // 屏幕键盘预览：标准磁贴外观（键盘图标 + 名称）
        KeyboardPreviewHost.Content = TileStyle.BuildStandardTile(
            KeyboardPreviewItem, null, w, h, TileStyle.AccentFor(KeyboardPreviewItem),
            TileStyle.IsNoColor(KeyboardPreviewItem));
        // 小猫咪预览：与主页同一构建（地球图标 + 连接状态 + 服务器）
        var (clashTile, clashRefs) = TileStyle.BuildProxyTile(
            ClashPreviewItem, w, h, TileStyle.AccentFor(ClashPreviewItem),
            TileStyle.IsNoColor(ClashPreviewItem));
        ProxyService.Poll(ClashPreviewItem);
        TileStyle.FillProxyTile(clashRefs, ClashPreviewItem);
        ClashPreviewHost.Content = clashTile;
        // 壁纸预览：与主页同一构建（固定大磁贴，占位提示）；实际添加后由主页轮播本地壁纸
        var (wallpaperTile, _) = TileStyle.BuildWallpaperTile(w, h, null, "壁纸\n轮番展示");
        WallpaperPreviewHost.Content = wallpaperTile;
        // 屏幕翻译预览：与主页同一构建（翻译图标 + 开关状态，预览显示"已关闭"）
        var (trTile, trRefs) = TileStyle.BuildScreenTranslateTile(
            ScreenTranslatePreviewItem, w, h, TileStyle.AccentFor(ScreenTranslatePreviewItem),
            TileStyle.IsNoColor(ScreenTranslatePreviewItem));
        TileStyle.FillScreenTranslateState(trRefs, ScreenTranslatePreviewItem);
        ScreenTranslatePreviewHost.Content = trTile;
        WeatherService.StateChanged += OnWeatherChanged;
        WeatherService.EnsureFresh();

        _formIndex = 0;
        FocusForm(0);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        WeatherService.StateChanged -= OnWeatherChanged;
        _glow?.Hide();
    }

    private void OnWeatherChanged() =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_weatherPreviewRefs is not null) TileStyle.FillWeatherTile(_weatherPreviewRefs);
        });

    // ---- 手柄 ----

    public void HandleGamepad(GamepadButtons b)
    {
        if (b.HasFlag(GamepadButtons.DPadUp)) MoveRow(-1);
        else if (b.HasFlag(GamepadButtons.DPadDown)) MoveRow(1);
        else if (b.HasFlag(GamepadButtons.DPadLeft)) MoveCol(-1);
        else if (b.HasFlag(GamepadButtons.DPadRight)) MoveCol(1);

        if (b.HasFlag(GamepadButtons.A) || b.HasFlag(GamepadButtons.X)) ActivateForm();
        else if (b.HasFlag(GamepadButtons.B) || b.HasFlag(GamepadButtons.View))
        {
            if (_dockAdd) App.Main?.ReturnToDock(this);
            else App.Main?.ShowMainPage();
        }
    }

    private void ActivateForm()
    {
        var c = _formControls[_formIndex];
        AnimatePress(_cardFrames[c]);
        if (ReferenceEquals(c, PhotoWidgetCard)) AddPhotoWidget();
        else if (ReferenceEquals(c, WeatherWidgetCard)) AddWeatherWidget();
        else if (ReferenceEquals(c, MappingWidgetCard)) AddMappingWidget();
        else if (ReferenceEquals(c, TrainerWidgetCard)) AddTrainerWidget();
        else if (ReferenceEquals(c, BackupWidgetCard)) AddBackupWidget();
        else if (ReferenceEquals(c, GamepadMapWidgetCard)) AddGamepadMapWidget();
        else if (ReferenceEquals(c, OptiScalerWidgetCard)) AddOptiScalerWidget();
        else if (ReferenceEquals(c, RecycleBinWidgetCard)) AddRecycleBinWidget();
        else if (ReferenceEquals(c, ForegroundWidgetCard)) AddForegroundWidget();
        else if (ReferenceEquals(c, SystemWidgetCard)) AddSystemWidget();
        else if (ReferenceEquals(c, PerformanceWidgetCard)) AddPerformanceWidget();
        else if (ReferenceEquals(c, DownloadModeWidgetCard)) AddDownloadModeWidget();
        else if (ReferenceEquals(c, MonitorWidgetCard)) AddMonitorWidget();
        else if (ReferenceEquals(c, FileTransferWidgetCard)) AddFileTransferWidget();
        else if (ReferenceEquals(c, LosslessScalWidgetCard)) AddLosslessWidget();
        else if (ReferenceEquals(c, KeyboardWidgetCard)) AddKeyboardWidget();
        else if (ReferenceEquals(c, ClashWidgetCard)) AddClashWidget();
        else if (ReferenceEquals(c, WallpaperWidgetCard)) AddWallpaperWidget();
        else if (ReferenceEquals(c, ScreenTranslateWidgetCard)) AddScreenTranslateWidget();
        else if (ReferenceEquals(c, MusicWidgetCard)) AddMusicWidget();
    }

    // 行感知导航（与 AddItemPage 同一套模式）
    private readonly List<List<(int idx, double x, double y)>> _rows = [];

    private void BuildRows()
    {
        _rows.Clear();
        var pts = new List<(int idx, double x, double y)>();
        for (var i = 0; i < _formControls.Length; i++)
        {
            if (_formControls[i].Visibility != Visibility.Visible) continue;
            if (!TryCenter(_formControls[i], out var x, out var y)) continue;
            pts.Add((i, x, y));
        }
        pts.Sort((a, b) => a.y.CompareTo(b.y));
        const double tol = 40;
        for (var k = 0; k < pts.Count;)
        {
            var rowY = pts[k].y;
            var row = new List<(int idx, double x, double y)>();
            while (k < pts.Count && pts[k].y - rowY <= tol) row.Add(pts[k++]);
            row.Sort((a, b) => a.x.CompareTo(b.x));
            _rows.Add(row);
        }
    }

    private (int row, int col) LocateCurrent()
    {
        for (var r = 0; r < _rows.Count; r++)
            for (var c = 0; c < _rows[r].Count; c++)
                if (_rows[r][c].idx == _formIndex) return (r, c);
        return (-1, -1);
    }

    private void MoveRow(int delta)
    {
        BuildRows();
        var (ri, ci) = LocateCurrent();
        if (ri < 0) { MoveForm(delta); return; }
        var target = ri + delta;
        if (target < 0 || target >= _rows.Count) return;
        var row = _rows[target];
        var curX = _rows[ri][ci].x;
        var best = row[0];
        var bd = Math.Abs(row[0].x - curX);
        foreach (var p in row)
        {
            var d = Math.Abs(p.x - curX);
            if (d < bd) { bd = d; best = p; }
        }
        _formIndex = best.idx;
        FocusForm(best.idx);
    }

    private void MoveCol(int delta)
    {
        BuildRows();
        var (ri, ci) = LocateCurrent();
        if (ri < 0) { MoveForm(delta); return; }
        var row = _rows[ri];
        var nc = ci + delta;
        if (nc < 0 || nc >= row.Count) return;
        _formIndex = row[nc].idx;
        FocusForm(row[nc].idx);
    }

    private void MoveForm(int delta)
    {
        var next = Math.Clamp(_formIndex + delta, 0, _formControls.Length - 1);
        if (next == _formIndex) return;
        _formIndex = next;
        FocusForm(next);
    }

    private bool TryCenter(Control c, out double x, out double y)
    {
        x = y = 0;
        if (c.ActualWidth <= 0 || c.ActualHeight <= 0) return false;
        try
        {
            var r = c.TransformToVisual(FormPanel)
                      .TransformBounds(new Windows.Foundation.Rect(0, 0, c.ActualWidth, c.ActualHeight));
            x = r.X + r.Width / 2;
            y = r.Y + r.Height / 2;
            return true;
        }
        catch { return false; }
    }

    private void FocusForm(int i)
    {
        var c = _formControls[i];
        // 先清掉上一项的系统焦点框：页面用自绘光标/选框，残留的焦点框不会跟着光标走
        FocusRing.HideCurrent(XamlRoot);
        UpdateCursor(c);
        // RadioButton：只移动光标高亮，不聚焦——WinUI 键盘聚焦会自动勾选，
        // 导致"移动即变更"；按 A 才真正切换选中（与 AddItemPage 同模式）
        if (c is not RadioButton)
            c.Focus(FocusState.Keyboard);
        EnsureVisible(c);
    }

    /// <summary>显示选中卡片的柔光，并让卡片轻微上浮。</summary>
    private void UpdateCursor(Control? cursor)
    {
        foreach (var ctl in _formControls)
        {
            var on = ReferenceEquals(ctl, cursor);
            var frame = _cardFrames[ctl];
            Canvas.SetZIndex(frame, on ? 1 : 0);
            AnimateLift(frame, on ? -3 : 0);
        }
        if (cursor is not null) _glow?.Show(cursor);
        else _glow?.Hide();
    }

    private static void ShowStatusFeedback(string message)
        => FloatingToastService.Show(message, warning: true);

    /// <summary>选中上浮：选中卡片 TranslateY 缓动到 -3，其余回落到 0</summary>
    private static void AnimateLift(UIElement c, double targetY)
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
        sb.Begin();
    }

    /// <summary>按下回弹：缩到 0.97 再弹回 1（添加后立即跳回主页时基本看不到，用于添加被拒等停留场景）</summary>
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

    private void EnsureVisible(Control c)
    {
        // 三列等宽布局：光标控件超出可视区时自动垂直滚入
        try
        {
            SelectionGlow.ScrollIntoView(FormScroll, c);
        }
        catch { }
    }

    // ---- 添加到主页 ----

    /// <summary>新建小组件磁贴落盘并回主页；若存在"放进抽屉"的一次性请求（抽屉区域内按 X 添加），
    /// 则直接放进该抽屉而不是主页顶层。返回 false 表示被拒（抽屉放不下等），此时不落盘、留在本页提示。</summary>
    private bool CommitWidget(List<LaunchItem> items, LaunchItem it)
    {
        if (_dockAdd)
        {
            // 底栏最多 5 个组件；入口处也会拦一次，这里兜底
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
            App.Main!.PendingDrawerInsert = null;   // 一次性请求，消费即清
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
            _ = DockHost.ApplyAsync();  // 添加后立刻重绘底栏图标
            FloatingToastService.Show($"组件「{it.Name}」已加到底栏");
            App.Main?.ReturnToDock(this);
        }
        else App.Main?.ShowMainPage();
        return true;
    }

    /// <summary>是否已存在该类小组件（顶层 + 抽屉内）——只允许一个的组件用它做守卫</summary>
    private bool ExistsWidget(List<LaunchItem> items, WidgetKind kind)
        => DrawerService.Anywhere(items, it => it.Kind == LaunchKind.Widget && it.WidgetKind == kind
            && (!_dockAdd || (it.LauncherHidden && !it.DockHidden)));

    private void AddMusicWidget()
    {
        var items = ConfigService.Load();
        if (ExistsWidget(items, WidgetKind.Music)) { ShowStatusFeedback("音乐控制器已在主页"); return; }
        CommitWidget(items, new LaunchItem
        {
            Name = "音乐控制器",
            Target = "widget:music",
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.Music,
            PageIndex = App.Main?.CurrentHomePage ?? 0,   // 新磁贴归到主页当前所在页
            Size = TileSize.Large
        });
    }

    private void AddPhotoWidget()
    {
        var items = ConfigService.Load();
        if (ExistsWidget(items, WidgetKind.Photos)) { ShowStatusFeedback("图片组已在主页"); return; }
        CommitWidget(items, new LaunchItem
        {
            Name = "图片组",
            Target = "widget:photos",
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.Photos,
            PageIndex = App.Main?.CurrentHomePage ?? 0,   // 新磁贴归到主页当前所在页
            Size = TileSize.Large
        });
    }

    /// <summary>天气组件：默认"长"尺寸（可后续编辑大小与颜色），只允许一个（避免多个显示同一份天气）</summary>
    private void AddWeatherWidget()
    {
        var items = ConfigService.Load();
        if (ExistsWidget(items, WidgetKind.Weather)) { ShowStatusFeedback("天气已在主页"); return; }
        if (!CommitWidget(items, new LaunchItem
        {
            Name = "天气",
            Target = "widget:weather",
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.Weather,
            PageIndex = App.Main?.CurrentHomePage ?? 0,   // 新磁贴归到主页当前所在页
            Size = TileSize.Wide
        })) return;
        WeatherService.EnsureFresh();
    }

    /// <summary>映射小组件：默认"长"尺寸（可后续编辑大小、颜色与映射按键），可添加多个（各映射不同按键）。
    /// 名称留空：未设自定义标题时磁贴显示映射的按键名。</summary>
    private void AddMappingWidget()
    {
        var items = ConfigService.Load();
        CommitWidget(items, new LaunchItem
        {
            Name = "",
            Target = "widget:mapping:" + Guid.NewGuid().ToString("N"),
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.Mapping,
            PageIndex = App.Main?.CurrentHomePage ?? 0,   // 新磁贴归到主页当前所在页
            Size = TileSize.Wide
        });
    }

    /// <summary>修改器组件：默认"长"尺寸（可后续编辑大小与颜色），只允许一个——
    /// 其行为始终是"按当前游戏进程取最新修改器"，多份没有区别。</summary>
    private void AddTrainerWidget()
    {
        var items = ConfigService.Load();
        if (ExistsWidget(items, WidgetKind.Trainer)) { ShowStatusFeedback("修改器已在主页"); return; }
        CommitWidget(items, new LaunchItem
        {
            Name = "修改器",
            Target = "widget:trainer",
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.Trainer,
            PageIndex = App.Main?.CurrentHomePage ?? 0,   // 新磁贴归到主页当前所在页
            Size = TileSize.Wide
        });
    }

    /// <summary>游戏存档组件：默认"长"尺寸（可后续编辑大小、颜色、备份目标与保留份数），只允许一个——
    /// 其行为始终是"备份当前正在玩的那款游戏的存档"（Y 键/长按=同步），多份没有区别。</summary>
    private void AddBackupWidget()
    {
        var items = ConfigService.Load();
        if (ExistsWidget(items, WidgetKind.Backup)) { ShowStatusFeedback("游戏存档已在主页"); return; }
        CommitWidget(items, new LaunchItem
        {
            Name = "游戏存档",
            Target = "widget:backup",
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.Backup,
            PageIndex = App.Main?.CurrentHomePage ?? 0,   // 新磁贴归到主页当前所在页
            Size = TileSize.Wide
        });
    }

    /// <summary>手柄映射组件：默认"长"尺寸（可后续编辑大小、颜色与映射列表），可添加多个
    /// （各承载不同的映射集合）。设置好映射后，A/点击=开关映射，长按=关闭映射。</summary>
    private void AddGamepadMapWidget()
    {
        var items = ConfigService.Load();
        CommitWidget(items, new LaunchItem
        {
            Name = "手柄映射",
            Target = "widget:gamepadmap:" + Guid.NewGuid().ToString("N"),
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.GamepadMap,
            PageIndex = App.Main?.CurrentHomePage ?? 0,   // 新磁贴归到主页当前所在页
            Size = TileSize.Wide
        });
    }

    /// <summary>OptiScaler 组件：默认"长"尺寸（可后续编辑大小、颜色、注入 DLL 与 ini 关键项），只允许一个——
    /// 其行为始终是"检测当前正在玩的游戏并注入 OptiScaler"，多份没有区别。</summary>
    private void AddOptiScalerWidget()
    {
        var items = ConfigService.Load();
        if (ExistsWidget(items, WidgetKind.OptiScaler)) { ShowStatusFeedback("OptiScaler 已在主页"); return; }
        CommitWidget(items, new LaunchItem
        {
            Name = "OptiScaler",
            Target = "widget:optiscaler",
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.OptiScaler,
            PageIndex = App.Main?.CurrentHomePage ?? 0,   // 新磁贴归到主页当前所在页
            Size = TileSize.Wide
        });
    }

    /// <summary>回收站组件：默认"长"尺寸（可后续编辑大小与颜色），只允许一个——
    /// 其行为始终是"打开系统回收站 / 一键清空回收站"，多份没有区别。</summary>
    private void AddRecycleBinWidget()
    {
        var items = ConfigService.Load();
        if (ExistsWidget(items, WidgetKind.RecycleBin)) { ShowStatusFeedback("回收站已在主页"); return; }
        CommitWidget(items, new LaunchItem
        {
            Name = "回收站",
            Target = "widget:recyclebin",
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.RecycleBin,
            PageIndex = App.Main?.CurrentHomePage ?? 0,   // 新磁贴归到主页当前所在页
            Size = TileSize.Wide
        });
    }

    /// <summary>前台应用监测组件：默认"长"尺寸（可后续编辑大小与颜色），只允许一个——
    /// 其行为始终是"监测当前前台应用并冻结/结束它"，多份没有区别。</summary>
    private void AddForegroundWidget()
    {
        var items = ConfigService.Load();
        if (ExistsWidget(items, WidgetKind.Foreground)) { ShowStatusFeedback("前台应用已在主页"); return; }
        CommitWidget(items, new LaunchItem
        {
            Name = "前台应用",
            Target = "widget:foreground",
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.Foreground,
            PageIndex = App.Main?.CurrentHomePage ?? 0,   // 新磁贴归到主页当前所在页
            Size = TileSize.Wide
        });
    }

    /// <summary>系统组件：默认"长"尺寸（可后续编辑大小与颜色），只允许一个——
    /// 一个磁贴即可收纳全部系统入口与开关，多份没有意义（右摇杆←→切换面板项）。</summary>
    private void AddSystemWidget()
    {
        var items = ConfigService.Load();
        if (ExistsWidget(items, WidgetKind.System)) { ShowStatusFeedback("系统已在主页"); return; }
        CommitWidget(items, new LaunchItem
        {
            Name = "系统",
            Target = "widget:system",
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.System,
            PageIndex = App.Main?.CurrentHomePage ?? 0,   // 新磁贴归到主页当前所在页
            Size = TileSize.Wide
        });
    }

    /// <summary>性能控制组件：固定 2×2 大磁贴（可后续编辑颜色），只允许一个——
    /// 一个磁贴即可查看全部档位/功耗/温度，多份只会重复显示。</summary>
    private void AddPerformanceWidget()
    {
        var items = ConfigService.Load();
        if (ExistsWidget(items, WidgetKind.Performance)) { ShowStatusFeedback("性能控制已在主页"); return; }
        CommitWidget(items, new LaunchItem
        {
            Name = "性能控制",
            Target = "widget:performance",
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.Performance,
            PerformancePowerMode = true,      // 新增时快捷项默认全部开启
            PerformanceFrameLimit = true,
            PerformancePowerLimit = true,
            PerformanceCpuFrequency = true,
            PerformanceCpuBoost = true,
            PageIndex = App.Main?.CurrentHomePage ?? 0,   // 新磁贴归到主页当前所在页
            Size = TileSize.Large
        });
    }

    /// <summary>性能监控组件：默认"长"尺寸（可后续编辑大小与颜色），只允许一个——
    /// 一个置顶监控条即可覆盖全部指标，多份只会重复显示。</summary>
    private void AddMonitorWidget()
    {
        var items = ConfigService.Load();
        if (ExistsWidget(items, WidgetKind.Monitor)) { ShowStatusFeedback("性能监控已在主页"); return; }
        CommitWidget(items, new LaunchItem
        {
            Name = "性能监控",
            Target = "widget:monitor",
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.Monitor,
            PageIndex = App.Main?.CurrentHomePage ?? 0,   // 新磁贴归到主页当前所在页
            Size = TileSize.Wide
        });
    }

    /// <summary>下载模式组件：默认"长"尺寸（可后续编辑大小与颜色），只允许一个</summary>
    private void AddDownloadModeWidget()
    {
        var items = ConfigService.Load();
        if (ExistsWidget(items, WidgetKind.DownloadMode)) { ShowStatusFeedback("下载模式已在主页"); return; }
        CommitWidget(items, new LaunchItem
        {
            Name = "下载模式",
            Target = "widget:downloadmode",
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.DownloadMode,
            PageIndex = App.Main?.CurrentHomePage ?? 0,   // 新磁贴归到主页当前所在页
            Size = TileSize.Wide
        });
    }

    /// <summary>文件传输组件：默认"长"尺寸（可后续编辑大小与颜色）；一个浮层即可发起/接收，只允许一个</summary>
    private void AddFileTransferWidget()
    {
        var items = ConfigService.Load();
        if (ExistsWidget(items, WidgetKind.FileTransfer)) { ShowStatusFeedback("文件传输已在主页"); return; }
        CommitWidget(items, new LaunchItem
        {
            Name = "文件传输",
            Target = "widget:filetransfer",
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.FileTransfer,
            PageIndex = App.Main?.CurrentHomePage ?? 0,   // 新磁贴归到主页当前所在页
            Size = TileSize.Wide
        });
    }

    /// <summary>小黄鸭联动组件：默认"长"尺寸（可后续编辑大小、颜色、程序路径与热键），只允许一个——
    /// 行为始终是"启动小黄鸭并发送一次补帧热键"，多份没有区别。</summary>
    private void AddLosslessWidget()
    {
        var items = ConfigService.Load();
        if (ExistsWidget(items, WidgetKind.LosslessScaling)) { ShowStatusFeedback("小黄鸭已在主页"); return; }
        CommitWidget(items, new LaunchItem
        {
            Name = "小黄鸭",
            Target = "widget:lossless",
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.LosslessScaling,
            PageIndex = App.Main?.CurrentHomePage ?? 0,   // 新磁贴归到主页当前所在页
            Size = TileSize.Wide
        });
    }

    /// <summary>屏幕键盘组件：默认"长"尺寸（可后续编辑大小、颜色与贴边方向）；一个贴边键盘即可覆盖全部输入，只允许一个</summary>
    private void AddKeyboardWidget()
    {
        var items = ConfigService.Load();
        if (ExistsWidget(items, WidgetKind.Keyboard)) { ShowStatusFeedback("屏幕键盘已在主页"); return; }
        CommitWidget(items, new LaunchItem
        {
            Name = "屏幕键盘",
            Target = "widget:keyboard",
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.Keyboard,
            PageIndex = App.Main?.CurrentHomePage ?? 0,   // 新磁贴归到主页当前所在页
            Size = TileSize.Wide
        });
    }

    /// <summary>小猫咪组件：默认"长"尺寸（可后续编辑大小、颜色与 API/端口等参数），只允许一个</summary>
    private void AddClashWidget()
    {
        var items = ConfigService.Load();
        if (ExistsWidget(items, WidgetKind.Clash)) { ShowStatusFeedback("Clash 已在主页"); return; }
        CommitWidget(items, new LaunchItem
        {
            Name = "Clash",
            Target = "widget:clash",
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.Clash,
            PageIndex = App.Main?.CurrentHomePage ?? 0,   // 新磁贴归到主页当前所在页
            Size = TileSize.Wide
        });
    }

    /// <summary>壁纸组件：固定大磁贴、名称固定「壁纸」，只允许一个；来源/喜好/速度在编辑页设置</summary>
    private void AddWallpaperWidget()
    {
        var items = ConfigService.Load();
        if (ExistsWidget(items, WidgetKind.Wallpaper)) { ShowStatusFeedback("壁纸已在主页"); return; }
        CommitWidget(items, new LaunchItem
        {
            Name = "壁纸",
            Target = "widget:wallpaper",
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.Wallpaper,
            PageIndex = App.Main?.CurrentHomePage ?? 0,   // 新磁贴归到主页当前所在页
            Size = TileSize.Large,
            SlideshowSpeed = PhotoSpeed.Slow
        });
    }

    /// <summary>屏幕翻译组件：默认"长"尺寸，只允许一个；翻译引擎/语言在编辑页设置</summary>
    private void AddScreenTranslateWidget()
    {
        var items = ConfigService.Load();
        if (ExistsWidget(items, WidgetKind.ScreenTranslate)) { ShowStatusFeedback("屏幕翻译已在主页"); return; }
        CommitWidget(items, new LaunchItem
        {
            Name = "屏幕翻译",
            Target = "widget:screentranslate",
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.ScreenTranslate,
            PageIndex = App.Main?.CurrentHomePage ?? 0,   // 新磁贴归到主页当前所在页
            Size = TileSize.Wide
        });
    }

    // ---- 鼠标 ----
    private void OnAddClick(object sender, RoutedEventArgs e)
    {
        // 触屏 / 鼠标：第一次点按只选中，再点一次才添加。
        if (sender is Button b && !ReferenceEquals(b, _formControls[_formIndex]))
        {
            var i = Array.IndexOf(_formControls, b);
            if (i >= 0)
            {
                _formIndex = i;
                FocusForm(i);
            }
            return;
        }

        if (sender is Button { Tag: "photo" }) AddPhotoWidget();
        else if (sender is Button { Tag: "weather" }) AddWeatherWidget();
        else if (sender is Button { Tag: "mapping" }) AddMappingWidget();
        else if (sender is Button { Tag: "trainer" }) AddTrainerWidget();
        else if (sender is Button { Tag: "backup" }) AddBackupWidget();
        else if (sender is Button { Tag: "gamepadmap" }) AddGamepadMapWidget();
        else if (sender is Button { Tag: "optiscaler" }) AddOptiScalerWidget();
        else if (sender is Button { Tag: "recyclebin" }) AddRecycleBinWidget();
        else if (sender is Button { Tag: "foreground" }) AddForegroundWidget();
        else if (sender is Button { Tag: "system" }) AddSystemWidget();
        else if (sender is Button { Tag: "performance" }) AddPerformanceWidget();
        else if (sender is Button { Tag: "monitor" }) AddMonitorWidget();
        else if (sender is Button { Tag: "downloadmode" }) AddDownloadModeWidget();
        else if (sender is Button { Tag: "filetransfer" }) AddFileTransferWidget();
        else if (sender is Button { Tag: "lossless" }) AddLosslessWidget();
        else if (sender is Button { Tag: "keyboard" }) AddKeyboardWidget();
        else if (sender is Button { Tag: "clash" }) AddClashWidget();
        else if (sender is Button { Tag: "wallpaper" }) AddWallpaperWidget();
        else if (sender is Button { Tag: "screentranslate" }) AddScreenTranslateWidget();
        else if (sender is Button { Tag: "music" }) AddMusicWidget();
    }
}
