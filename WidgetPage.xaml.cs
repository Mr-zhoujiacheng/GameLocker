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
/// 小组件画廊页：以真实 2×2 / 2×1 主页磁贴比例展示可添加的小组件，支持顶部分类标签与 LT/RT 快速切换；
/// 已添加组件仅在磁贴右上角以「✓」符号标识（无重复文字），底部聚焦说明栏仅展示当前聚焦组件的完整说明。
/// 手柄：LT/RT=切换分类，方向=二维空间移动焦点，A/X=添加，B/View=返回。
/// 鼠标：悬停聚焦查看说明，点击添加；触屏：首次轻点聚焦看说明，再次轻点或点「添加」按钮完成添加。
/// </summary>
public sealed partial class WidgetPage : Page
{
    private enum WidgetCategory
    {
        All,
        Gaming,
        Performance,
        Media,
        Tools
    }

    private sealed record CategoryTab(WidgetCategory Category, string Label, Button Button, TextBlock LabelText, Border Indicator);

    private sealed record WidgetMeta(
        WidgetKind Kind,
        WidgetCategory Category,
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
        public required Border AddedBadge { get; init; }
        public required FontIcon AddedBadgeIcon { get; init; }
        public bool IsAdded { get; set; }
        public int GridCol { get; set; }
        public int GridRow { get; set; }
        public int RowSpan => Meta.PreviewSize == TileSize.Large ? 2 : 1;
    }

    /// <summary>
    /// 精选排布顺序与分类归属：在「全部」及各分类下均能自然拼合 2×2 / 2×1 Bento 网格。
    /// </summary>
    private static readonly WidgetMeta[] Catalog =
    [
        new(WidgetKind.Music, WidgetCategory.Media, "music", "音乐控制器", "\uE8D6",
            "实时显示专辑封面与曲目，控制播放暂停与切歌，在主页按 A 快速播放/暂停",
            TileSize.Large),
        new(WidgetKind.Weather, WidgetCategory.Media, "weather", "天气", "\uE753",
            "显示当地实时天气、温度与风力，点按或按 A 刷新最新天气预报",
            TileSize.Wide),
        new(WidgetKind.System, WidgetCategory.Performance, "system", "系统", "\uE9E9",
            "快捷调节音量亮度、Wi-Fi、蓝牙与电源计划，右摇杆左右切换项目",
            TileSize.Wide),

        new(WidgetKind.Performance, WidgetCategory.Performance, "performance", "性能控制", "\uE945",
            "按设备硬件型号实时调节 TDP 功耗、帧率上限、睿频与性能调度档位",
            TileSize.Large),
        new(WidgetKind.Monitor, WidgetCategory.Performance, "monitor", "性能监控", "\uE7F4",
            "一键开启置顶性能监控条，实时查看帧率、整机功耗、温度与内存占用",
            TileSize.Wide),
        new(WidgetKind.DownloadMode, WidgetCategory.Performance, "downloadmode", "下载模式", "\uE896",
            "定时熄屏并静音挂机下载，仅留极简进度与时钟显示，省电不打扰",
            TileSize.Wide),

        new(WidgetKind.Trainer, WidgetCategory.Gaming, "trainer", "修改器", "\uE90F",
            "自动识别当前运行中的游戏，一键下载并启动对应风灵月影修改器",
            TileSize.Wide),
        new(WidgetKind.Backup, WidgetCategory.Gaming, "backup", "游戏存档", "\uE74E",
            "一键备份当前游戏的本地与云端存档，按 Y 键随时快速同步与恢复",
            TileSize.Wide),
        new(WidgetKind.OptiScaler, WidgetCategory.Gaming, "optiscaler", "OptiScaler", "\uE8C8",
            "自动检测正在运行的游戏适配情况，一键注入或还原超分与帧生成",
            TileSize.Wide),
        new(WidgetKind.LosslessScaling, WidgetCategory.Gaming, "lossless", "小黄鸭", "\uE768",
            "一键启动小黄鸭（Lossless Scaling）并自动触发当前游戏窗口补帧",
            TileSize.Wide),

        new(WidgetKind.Photos, WidgetCategory.Media, "photo", "图片组", "\uE8B9",
            "在主页轮播本地文件夹中的照片，按 R3 选择目录并支持自定义切换速度",
            TileSize.Large),
        new(WidgetKind.Wallpaper, WidgetCategory.Media, "wallpaper", "壁纸", "\uE91B",
            "自动轮播精选高清壁纸，在主页按 A 可直接设为桌面或锁屏壁纸",
            TileSize.Large),

        new(WidgetKind.Mapping, WidgetCategory.Tools, "mapping", "磁贴映射", "\uE71B",
            "将常用组合键绑定为磁贴快捷宏，点按即刻触发，支持添加多个独立磁贴",
            TileSize.Wide, AllowMultiple: true),
        new(WidgetKind.GamepadMap, WidgetCategory.Gaming, "gamepadmap", "手柄映射", "\uE7FC",
            "将手柄按键映射为键盘鼠标操作，按 A 一键启停，支持添加多套方案",
            TileSize.Wide, AllowMultiple: true),

        new(WidgetKind.Foreground, WidgetCategory.Performance, "foreground", "前台应用", "\uE769",
            "实时监测当前前台窗口与进程，支持一键冻结挂起或强制结束进程",
            TileSize.Wide),
        new(WidgetKind.ScreenTranslate, WidgetCategory.Gaming, "screentranslate", "屏幕翻译", "\uE8C1",
            "实时识别并翻译当前游戏窗口文字，在画面上方悬浮显示译文字幕",
            TileSize.Wide),
        new(WidgetKind.Clash, WidgetCategory.Tools, "clash", "Clash", "\uE774",
            "快速开关系统代理并查看连接状态，按 Y 键一键测速选择最佳节点",
            TileSize.Wide),
        new(WidgetKind.FileTransfer, WidgetCategory.Tools, "filetransfer", "文件传输", "\uE8AB",
            "局域网跨设备扫码高速互传文件，掌机、手机与电脑传档一步到位",
            TileSize.Wide),
        new(WidgetKind.Keyboard, WidgetCategory.Tools, "keyboard", "屏幕键盘", "\uE765",
            "贴边弹出竖向触控软键盘，不切出当前窗口即可直接输入文字",
            TileSize.Wide),
        new(WidgetKind.RecycleBin, WidgetCategory.Tools, "recyclebin", "回收站", "\uE74D",
            "按 A 快速打开系统回收站查看文件，按 Y 一键清空释放磁盘空间",
            TileSize.Wide),
        new(WidgetKind.SystemOptimizer, WidgetCategory.Tools, "systemoptimizer", "系统优化", "\uE9D9",
            "内置 21 项 Windows 游戏、隐私与永久禁用更新开关，并支持掌机睡眠/休眠四档强接管策略；内存状态与清理融合在图标上，主页按 A 一键清理，按 Y 打开优化面板",
            TileSize.Wide),
    ];

    private static readonly (WidgetCategory Category, string Label)[] CategorySpecs =
    [
        (WidgetCategory.All, "全部"),
        (WidgetCategory.Gaming, "游戏"),
        (WidgetCategory.Performance, "性能"),
        (WidgetCategory.Media, "影音"),
        (WidgetCategory.Tools, "工具"),
    ];

    /// <summary>支持放进底栏的组件；从开始图标进入添加页时，其余组件隐藏。</summary>
    private static readonly WidgetKind[] DockSupportedKinds =
    [
        WidgetKind.Trainer, WidgetKind.Backup, WidgetKind.OptiScaler, WidgetKind.RecycleBin,
        WidgetKind.Performance, WidgetKind.DownloadMode, WidgetKind.Monitor, WidgetKind.FileTransfer,
        WidgetKind.Keyboard, WidgetKind.LosslessScaling, WidgetKind.ScreenTranslate, WidgetKind.SystemOptimizer
    ];

    /// <summary>从底栏开始按钮的"小组件"卡片进入：添加后只进底栏，不占启动器主页。</summary>
    public static bool PendingDockAdd;
    private readonly bool _dockAdd;
    private readonly List<WidgetEntry> _entries = [];
    private readonly List<WidgetEntry> _visibleEntries = [];
    private readonly List<CategoryTab> _categoryTabs = [];
    private int _categoryIndex;
    private int _formIndex;
    private WidgetEntry? _lastInfoEntry;
    private double _navAnchorRow;

    private SelectionGlow? _glow;
    private int _glowSyncSeq;
    private bool _initialFocused;
    private TileStyle.MusicTileRefs? _musicPreviewRefs;
    private TileStyle.WeatherTileRefs? _weatherPreviewRefs;
    private TileStyle.PerformanceTileRefs? _perfPreviewRefs;

    // 纯粹真实磁贴标准比例：Wide 200×94，Large 200×200（94*2 + 12 = 200 完美正方形）
    private const double CanonicalW = 200;
    private const double CanonicalWideH = 94;
    private const double CardGap = 12;
    private const double EdgePad = 12;
    private const double CanonicalLargeH = CanonicalWideH * 2 + CardGap;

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
        Name = "磁贴映射", Target = "widget:mapping", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.Mapping, Size = TileSize.Wide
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
    private static readonly LaunchItem SystemOptimizerPreviewItem = new()
    {
        Name = "系统优化", Target = "widget:systemoptimizer", Kind = LaunchKind.Widget, WidgetKind = WidgetKind.SystemOptimizer, Size = TileSize.Wide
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
            InfoAddLabel.Text = "加到底栏";
        }

        BuildEntries();
        BuildCategoryTabs();

        FormPanel.BringIntoViewRequested += (_, e) => e.Handled = true;
        FormScroll.SizeChanged += (_, _) =>
        {
            LayoutCards();
            if (!IsLoaded || _visibleEntries.Count == 0 || FormScroll.ViewportWidth <= 0) return;
            FormScroll.UpdateLayout();
            if (!_initialFocused)
            {
                _initialFocused = true;
                FocusForm(_formIndex, animateInfo: false, scrollIntoView: false);
            }
            else
            {
                ShowGlowFor(_formIndex);
            }
        };
        Loaded += (_, _) =>
        {
            ApplyThemeVisuals(SettingsService.Current.EffectiveTileTheme);
            LayoutCards();
            AnimateTitle();
            if (_visibleEntries.Count > 0 && FormScroll.ViewportWidth > 0)
            {
                FormScroll.UpdateLayout();
                _initialFocused = true;
                FocusForm(_formIndex, animateInfo: false, scrollIntoView: false);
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

            // 已添加符号角标：纯「✓」图标，不带任何重复文字
            var addedIcon = new FontIcon
            {
                Glyph = "\uE73E",
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var addedBadge = new Border
            {
                Width = 22,
                Height = 22,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 10, 10, 0),
                CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(1),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                Child = addedIcon
            };

            var tileShell = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            tileShell.Children.Add(viewbox);
            tileShell.Children.Add(addedBadge);

            var button = new Button
            {
                Tag = meta.Tag,
                Style = style,
                Content = tileShell
            };

            var frame = new Grid
            {
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new CompositeTransform()
            };
            frame.Children.Add(button);
            FormPanel.Children.Add(frame);

            var entry = new WidgetEntry
            {
                Meta = meta,
                Frame = frame,
                Button = button,
                TileShell = tileShell,
                PreviewHost = previewHost,
                AddedBadge = addedBadge,
                AddedBadgeIcon = addedIcon
            };
            button.Click += (_, _) => OnWidgetClick(entry);
            button.PointerEntered += (_, e) => OnWidgetPointerEntered(entry, e);

            _entries.Add(entry);
        }
    }

    private void BuildCategoryTabs()
    {
        var tabStyle = (Style)Resources["CategoryTabButtonStyle"];
        CategoryTabsHost.Children.Clear();
        _categoryTabs.Clear();

        foreach (var (category, label) in CategorySpecs)
        {
            if (category != WidgetCategory.All && !_entries.Any(e => e.Meta.Category == category))
                continue;

            var idx = _categoryTabs.Count;
            var labelText = new TextBlock
            {
                Text = label,
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var indicator = new Border
            {
                Width = 20,
                Height = 2.5,
                CornerRadius = new CornerRadius(1.25),
                Background = LauncherPageTheme.Accent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 3, 0, 0),
                Opacity = 0
            };
            var stack = new StackPanel
            {
                Spacing = 0,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(labelText);
            stack.Children.Add(indicator);

            var btn = new Button
            {
                Content = stack,
                Style = tabStyle
            };
            btn.Click += (_, _) => SelectCategory(idx, animateInfo: true, playSound: true);
            CategoryTabsHost.Children.Add(btn);
            _categoryTabs.Add(new CategoryTab(category, label, btn, labelText, indicator));
        }
    }

    private void SelectCategory(int index, bool animateInfo, bool playSound = false)
    {
        if (_categoryTabs.Count == 0) return;
        var target = (index % _categoryTabs.Count + _categoryTabs.Count) % _categoryTabs.Count;
        var changed = target != _categoryIndex || _visibleEntries.Count == 0;
        _categoryIndex = target;

        if (playSound && changed && SettingsService.Current.UiSoundEnabled)
            UiSound.Play(UiSoundKind.Move);

        var seq = ++_glowSyncSeq;
        _glow?.Hide();

        var activeCategory = _categoryTabs[_categoryIndex].Category;
        _visibleEntries.Clear();
        foreach (var entry in _entries)
        {
            var show = activeCategory == WidgetCategory.All || entry.Meta.Category == activeCategory;
            entry.Frame.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) _visibleEntries.Add(entry);
        }

        UpdateCategoryTabStyles();
        var needScrollReset = FormScroll.VerticalOffset > 0.5;
        if (needScrollReset)
            FormScroll.ChangeView(null, 0, null, disableAnimation: true);
        LayoutCards();

        _formIndex = 0;
        _navAnchorRow = 0;
        if (_visibleEntries.Count == 0) return;

        if (!IsLoaded || FormScroll.ViewportWidth <= 0)
        {
            ApplyCardStates(0);
            UpdateInfoDock(0, animate: false);
            return;
        }

        FormScroll.UpdateLayout();
        if (!needScrollReset && FormScroll.VerticalOffset <= 0.5)
        {
            _initialFocused = true;
            FocusForm(0, animateInfo: animateInfo, scrollIntoView: false);
        }
        else
        {
            // 上一个分类处于滚动状态时 ChangeView(0) 异步生效：先更新说明与键盘焦点，待滚回顶部后再一次亮出选中框
            _initialFocused = true;
            FocusRing.HideCurrent(XamlRoot);
            ApplyCardStates(0);
            UpdateInfoDock(0, animate: animateInfo);
            _visibleEntries[0].Button.Focus(FocusState.Keyboard);
            DispatcherQueue.TryEnqueue(() =>
            {
                if (seq != _glowSyncSeq || !IsLoaded) return;
                FormScroll.UpdateLayout();
                ShowGlowFor(_formIndex);
            });
        }
    }

    private void SwitchCategory(int delta, bool playSound) => SelectCategory(_categoryIndex + delta, animateInfo: true, playSound: playSound);

    private void UpdateCategoryTabStyles()
    {
        for (var i = 0; i < _categoryTabs.Count; i++)
        {
            var active = i == _categoryIndex;
            var tab = _categoryTabs[i];
            tab.LabelText.Foreground = active ? LauncherPageTheme.Ink : LauncherPageTheme.MutedInk;
            tab.LabelText.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            tab.LabelText.Opacity = active ? 1.0 : 0.72;
            tab.Indicator.Opacity = active ? 1.0 : 0.0;
        }
    }

    private void OnPrevCategoryClick(object sender, RoutedEventArgs e) => SwitchCategory(-1, playSound: true);
    private void OnNextCategoryClick(object sender, RoutedEventArgs e) => SwitchCategory(1, playSound: true);

    /// <summary>同步页面、分类条与底部聚焦栏的主题圆角。</summary>
    internal void ApplyThemeVisuals(TileTheme theme)
    {
        var radius = GameThemeVisuals.PanelCornerRadius(theme, 8);
        var smallRadius = GameThemeVisuals.PanelCornerRadius(theme, 5);
        var backRadius = GameThemeVisuals.PanelCornerRadius(theme, 11);
        var sharp = theme is TileTheme.PixelArcade or TileTheme.RetroCrt or TileTheme.Cyberpunk;
        var badgeRadius = sharp
            ? 0.0
            : theme is TileTheme.MechaWorkshop or TileTheme.NightVoyage
                ? 3.0
                : 11.0;

        if (BackButton is not null)
            BackButton.CornerRadius = new CornerRadius(backRadius);
        if (PrevCategoryButton is not null)
            PrevCategoryButton.CornerRadius = new CornerRadius(smallRadius);
        if (NextCategoryButton is not null)
            NextCategoryButton.CornerRadius = new CornerRadius(smallRadius);
        foreach (var tab in _categoryTabs)
            tab.Indicator.CornerRadius = new CornerRadius(sharp ? 0 : 1.25);

        if (InfoIconBox is not null)
            InfoIconBox.CornerRadius = new CornerRadius(Math.Min(radius + 1, 10));
        if (InfoAddButton is not null)
            InfoAddButton.CornerRadius = new CornerRadius(radius);
        if (InfoSizeBadge is not null)
            InfoSizeBadge.CornerRadius = new CornerRadius(smallRadius);
        if (InfoMultiBadge is not null)
            InfoMultiBadge.CornerRadius = new CornerRadius(smallRadius);

        foreach (var entry in _entries)
            entry.AddedBadge.CornerRadius = new CornerRadius(badgeRadius);

        UpdateCategoryTabStyles();
    }

    // ---- Bento 二维紧密网格排布（2×2 大组件与 2×1 长组件 1:1 严丝合缝）----

    private void LayoutCards()
    {
        if (FormPanel is null || FormScroll is null || _visibleEntries.Count == 0) return;
        var avail = FormScroll.ViewportWidth;
        if (avail <= 0) return;

        // 侧边栏（~420-520px）自然排 2 列，桌面宽屏最多排 4 列并居中
        var cols = avail < 350
            ? 1
            : Math.Clamp((int)((avail + CardGap) / (184 + CardGap)), 2, 4);

        var colW = Math.Clamp((avail - (cols - 1) * CardGap) / cols, 152, 218);
        var wideH = Math.Round((colW - CardGap) / 2.0);
        var largeH = wideH * 2 + CardGap;

        var totalW = cols * colW + (cols - 1) * CardGap;
        var offsetX = Math.Max(0, (avail - totalW) / 2);

        var occupied = new List<bool[]>();
        double bottom = 0;

        foreach (var entry in _visibleEntries)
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
            var y = EdgePad + placedRow * (wideH + CardGap);
            var h = span == 2 ? largeH : wideH;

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
        ApplyThemeVisuals(SettingsService.Current.EffectiveTileTheme);
        RebuildAllPreviews();
        RefreshAddedStates();

        WeatherService.StateChanged += OnWeatherChanged;
        SystemMediaService.StateChanged += OnMediaChanged;
        WeatherService.EnsureFresh();

        _lastInfoEntry = null;
        _categoryIndex = 0;
        _initialFocused = false;
        SelectCategory(0, animateInfo: false);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        WeatherService.StateChanged -= OnWeatherChanged;
        SystemMediaService.StateChanged -= OnMediaChanged;
        ++_glowSyncSeq;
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
                var (tile, refs) = TileStyle.BuildPhotoTile(PhotoPreviewItem, w, hLarge, null, "");
                AttachPhotoGalleryMiniature(refs, tile);
                return tile;
            }
            case WidgetKind.Wallpaper:
            {
                var (tile, refs) = TileStyle.BuildWallpaperTile(w, hLarge, null, "");
                AttachWallpaperMiniature(refs, tile);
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
                if (ForegroundWatcherService.Current is null)
                {
                    refs.Name.Text = "前台应用";
                    refs.State.Text = "实时监测窗口";
                }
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
            case WidgetKind.SystemOptimizer:
            {
                var (tile, refs) = TileStyle.BuildSystemOptimizerTile(
                    SystemOptimizerPreviewItem, w, hWide, TileStyle.AccentFor(SystemOptimizerPreviewItem),
                    TileStyle.IsNoColor(SystemOptimizerPreviewItem));
                TileStyle.FillSystemOptimizerState(refs, SystemOptimizerPreviewItem);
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

    /// <summary>
    /// 标准小组件（回收站/文件传输/屏幕键盘）在画廊内统一呈现左矢量图标+右名称的清晰横排组件样式；
    /// 递归定位主题装甲外壳（如 BladeTileFace/MechaTileFace）内部真正的内容 Grid。
    /// </summary>
    private static Border BuildStandardWidePreview(LaunchItem item, double w, double h)
    {
        var tile = TileStyle.BuildStandardTile(
            item, null, w, h, TileStyle.AccentFor(item), TileStyle.IsNoColor(item));
        var host = FindStandardContentGrid(tile.Child);
        if (host is not null && !ContainsTextBlock(host))
        {
            // 无名称模式（或无颜色模式）下补全左矢量图标 + 右名称横排，避免画廊中出现无文字卡片
            for (var i = host.Children.Count - 1; i >= 0; i--)
            {
                if (host.Children[i] is Grid or Viewbox or FontIcon)
                    host.Children.RemoveAt(i);
            }

            var darkInk = tile.RequestedTheme == ElementTheme.Light;
            var textBrush = darkInk
                ? LauncherPageTheme.Ink
                : new SolidColorBrush(Colors.White);
            var iconBrush = TileStyle.ThemeGlyphBrush(darkInk, TileStyle.AccentFor(item), TileStyle.IsNoColor(item));

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            row.Children.Add(WidgetIcons.Create(item.WidgetKind, 32, iconBrush));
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
            host.Children.Add(row);
        }
        return tile;
    }

    private static bool ContainsTextBlock(DependencyObject? node)
    {
        if (node is null) return false;
        if (node is TextBlock) return true;
        if (node is Border b) return ContainsTextBlock(b.Child);
        if (node is Panel p)
        {
            foreach (var child in p.Children)
                if (ContainsTextBlock(child)) return true;
        }
        return false;
    }

    private static Grid? FindStandardContentGrid(DependencyObject? node)
    {
        if (node is null) return null;
        if (node is Grid g)
        {
            foreach (var child in g.Children)
            {
                if (child is FontIcon or Viewbox) return g;
                if (child is Grid inner)
                {
                    foreach (var gc in inner.Children)
                        if (gc is FontIcon or Viewbox) return g;
                }
            }
            foreach (var child in g.Children)
            {
                var found = FindStandardContentGrid(child);
                if (found is not null) return found;
            }
        }
        if (node is Border b) return FindStandardContentGrid(b.Child);
        return null;
    }

    /// <summary>填充音乐控制器预览：正在播放时显示真实封面与曲名，空闲时呈现精致唱片封套示意。</summary>
    private static void FillMusicPreview(TileStyle.MusicTileRefs refs)
    {
        var hasTrack = !string.IsNullOrWhiteSpace(SystemMediaService.Title);
        refs.Title.Text = hasTrack ? SystemMediaService.Title : "音乐控制器";
        refs.PlayGlyph.Glyph = SystemMediaService.IsPlaying ? "\uE769" : "\uE768";
        refs.CoverBox.Visibility = Visibility.Visible;

        if (hasTrack && SystemMediaService.CoverImage is { } cover)
        {
            refs.CoverBox.Child = null;
            refs.CoverBox.Background = new ImageBrush { ImageSource = cover, Stretch = Stretch.UniformToFill };
            refs.CoverBox.BorderThickness = new Thickness(0);
            return;
        }

        var light = LauncherAppearance.UsesLightPages(SettingsService.Current.EffectiveTileTheme);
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
        var musicBrush = light ? LauncherPageTheme.OnAccent : new SolidColorBrush(Color.FromArgb(0xF2, 255, 255, 255));
        refs.CoverBox.Child = WidgetIcons.Create(WidgetKind.Music, 34, musicBrush);
    }

    private static Grid? FindHostGrid(DependencyObject? node, UIElement target)
    {
        if (node is null) return null;
        if (node is Grid g && g.Children.Contains(target)) return g;
        if (node is Border b) return FindHostGrid(b.Child, target);
        if (node is Panel p)
        {
            foreach (var child in p.Children)
            {
                var found = FindHostGrid(child, target);
                if (found is not null) return found;
            }
        }
        return null;
    }

    /// <summary>
    /// 图片组内嵌微缩卡片：通过 FindHostGrid 从顶向下定位主题装甲板内部的真正内容 Grid（不依赖 Loaded 前为空的 Parent），
    /// 并采用与音乐控制器统一的内嵌圆角画框比例，不溢出任何主题的斜切角。
    /// </summary>
    private static void AttachPhotoGalleryMiniature(TileStyle.PhotoTileRefs refs, Border tile)
    {
        var host = FindHostGrid(tile.Child, refs.Placeholder);
        if (host is null) return;
        refs.Placeholder.Visibility = Visibility.Collapsed;

        var darkInk = tile.RequestedTheme == ElementTheme.Light;
        var titleInk = darkInk ? LauncherPageTheme.Ink : new SolidColorBrush(Colors.White);
        var subInk = darkInk ? LauncherPageTheme.MutedInk : new SolidColorBrush(Color.FromArgb(0xBF, 255, 255, 255));

        var layout = new Grid { IsHitTestVisible = false };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var title = new TextBlock
        {
            Text = "图片组",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = titleInk,
            Opacity = 0.92,
            Margin = new Thickness(12, 11, 12, 0),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        Grid.SetRow(title, 0);
        layout.Children.Add(title);

        // 中部叠放相片微缩卡（后方微倾相纸 + 前景落日山峦画框）
        var cardCluster = new Grid
        {
            Width = 114,
            Height = 84,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var backCard = new Border
        {
            Width = 104,
            Height = 76,
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xD2, 0xA6)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform { Angle = 6 }
        };
        cardCluster.Children.Add(backCard);

        const double pw = 108;
        const double ph = 78;
        var photoCanvas = new Canvas { Width = pw, Height = ph };
        var sunHalo = new Ellipse { Width = 34, Height = 34, Fill = new SolidColorBrush(Color.FromArgb(0x42, 0xFF, 0xDF, 0xA0)) };
        Canvas.SetLeft(sunHalo, 64);
        Canvas.SetTop(sunHalo, 10);
        photoCanvas.Children.Add(sunHalo);

        var sun = new Ellipse { Width = 16, Height = 16, Fill = new SolidColorBrush(Color.FromArgb(0xF0, 0xFF, 0xE6, 0xB3)) };
        Canvas.SetLeft(sun, 73);
        Canvas.SetTop(sun, 19);
        photoCanvas.Children.Add(sun);

        photoCanvas.Children.Add(new Polygon
        {
            Fill = new SolidColorBrush(Color.FromArgb(0xD2, 0x3A, 0x24, 0x4E)),
            Points = new PointCollection
            {
                new Point(0, 56), new Point(30, 34), new Point(60, 50),
                new Point(86, 38), new Point(pw, 52), new Point(pw, ph), new Point(0, ph)
            }
        });
        photoCanvas.Children.Add(new Polygon
        {
            Fill = new SolidColorBrush(Color.FromArgb(0xF2, 0x1F, 0x16, 0x2E)),
            Points = new PointCollection
            {
                new Point(0, 66), new Point(42, 46), new Point(76, 62),
                new Point(pw, 50), new Point(pw, ph), new Point(0, ph)
            }
        });

        var frontCard = new Border
        {
            Width = pw,
            Height = ph,
            CornerRadius = new CornerRadius(7),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x78, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0.2, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0.0, Color = Color.FromArgb(0xFF, 0x2B, 0x22, 0x46) },
                    new GradientStop { Offset = 0.55, Color = Color.FromArgb(0xFF, 0x7A, 0x41, 0x6E) },
                    new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xFF, 0xE2, 0x85, 0x6E) }
                }
            },
            Child = photoCanvas
        };
        cardCluster.Children.Add(frontCard);
        Grid.SetRow(cardCluster, 1);
        layout.Children.Add(cardCluster);

        var sub = new TextBlock
        {
            Text = "本地相册轮播",
            FontSize = 11.5,
            Foreground = subInk,
            Margin = new Thickness(12, 0, 12, 14),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        Grid.SetRow(sub, 2);
        layout.Children.Add(sub);

        host.Children.Add(layout);
    }

    /// <summary>
    /// 壁纸内嵌微缩卡片：通过 FindHostGrid 定位内容 Grid，以精致圆角极光壁纸画框呈现，不溢出斜切角。
    /// </summary>
    private static void AttachWallpaperMiniature(TileStyle.WallpaperTileRefs refs, Border tile)
    {
        var host = FindHostGrid(tile.Child, refs.Placeholder);
        if (host is null) return;
        refs.Placeholder.Visibility = Visibility.Collapsed;

        var darkInk = tile.RequestedTheme == ElementTheme.Light;
        var titleInk = darkInk ? LauncherPageTheme.Ink : new SolidColorBrush(Colors.White);
        var subInk = darkInk ? LauncherPageTheme.MutedInk : new SolidColorBrush(Color.FromArgb(0xBF, 255, 255, 255));

        var layout = new Grid { IsHitTestVisible = false };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var title = new TextBlock
        {
            Text = "壁纸",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = titleInk,
            Opacity = 0.92,
            Margin = new Thickness(12, 11, 12, 0),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        Grid.SetRow(title, 0);
        layout.Children.Add(title);

        const double ww = 122;
        const double wh = 78;
        var canvas = new Canvas { Width = ww, Height = wh };
        var aurora = new Ellipse
        {
            Width = 104, Height = 30,
            Fill = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0, Color = Color.FromArgb(0x00, 0x3E, 0xF2, 0xBC) },
                    new GradientStop { Offset = 0.5, Color = Color.FromArgb(0x78, 0x3E, 0xF2, 0xBC) },
                    new GradientStop { Offset = 1, Color = Color.FromArgb(0x00, 0x6B, 0xC8, 0xFF) }
                }
            },
            RenderTransform = new RotateTransform { Angle = -12 }
        };
        Canvas.SetLeft(aurora, 10);
        Canvas.SetTop(aurora, 14);
        canvas.Children.Add(aurora);

        foreach (var (sx, sy, sz) in new[] { (18.0, 12.0, 2.5), (56.0, 9.0, 2.0), (96.0, 14.0, 2.8), (78.0, 26.0, 2.0) })
        {
            var star = new Ellipse { Width = sz, Height = sz, Fill = new SolidColorBrush(Color.FromArgb(0xDD, 0xE8, 0xFA, 0xFF)) };
            Canvas.SetLeft(star, sx);
            Canvas.SetTop(star, sy);
            canvas.Children.Add(star);
        }

        canvas.Children.Add(new Polygon
        {
            Fill = new SolidColorBrush(Color.FromArgb(0xDC, 0x0F, 0x2B, 0x3D)),
            Points = new PointCollection
            {
                new Point(0, 56), new Point(28, 36), new Point(58, 50),
                new Point(90, 32), new Point(ww, 52), new Point(ww, wh), new Point(0, wh)
            }
        });
        canvas.Children.Add(new Polygon
        {
            Fill = new SolidColorBrush(Color.FromArgb(0xF2, 0x08, 0x16, 0x22)),
            Points = new PointCollection
            {
                new Point(0, 66), new Point(44, 48), new Point(82, 60),
                new Point(ww, 46), new Point(ww, wh), new Point(0, wh)
            }
        });

        var frameCard = new Border
        {
            Width = ww,
            Height = wh,
            CornerRadius = new CornerRadius(7),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x6E, 0xF5, 0xD2)),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0.0, Color = Color.FromArgb(0xFF, 0x0C, 0x1B, 0x30) },
                    new GradientStop { Offset = 0.55, Color = Color.FromArgb(0xFF, 0x14, 0x41, 0x55) },
                    new GradientStop { Offset = 1.0, Color = Color.FromArgb(0xFF, 0x22, 0x7A, 0x74) }
                }
            },
            Child = canvas
        };
        Grid.SetRow(frameCard, 1);
        layout.Children.Add(frameCard);

        var sub = new TextBlock
        {
            Text = "桌面 · 锁屏轮播",
            FontSize = 11.5,
            Foreground = subInk,
            Margin = new Thickness(12, 0, 12, 14),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        Grid.SetRow(sub, 2);
        layout.Children.Add(sub);

        host.Children.Add(layout);
    }

    private void RefreshAddedStates()
    {
        var items = ConfigService.Load();
        var light = LauncherAppearance.UsesLightPages(SettingsService.Current.EffectiveTileTheme);
        var badgeBg = new SolidColorBrush(light
            ? Color.FromArgb(0xEC, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0xD6, 0x10, 0x16, 0x1C));
        var sc = LauncherPageTheme.Success.Color;
        var badgeBorder = new SolidColorBrush(Color.FromArgb(0x96, sc.R, sc.G, sc.B));

        foreach (var entry in _entries)
        {
            var added = !entry.Meta.AllowMultiple && ExistsWidget(items, entry.Meta.Kind);
            entry.IsAdded = added;

            if (added)
            {
                entry.AddedBadgeIcon.Foreground = LauncherPageTheme.Success;
                entry.AddedBadge.Background = badgeBg;
                entry.AddedBadge.BorderBrush = badgeBorder;
                entry.AddedBadge.Visibility = Visibility.Visible;
            }
            else
            {
                entry.AddedBadge.Visibility = Visibility.Collapsed;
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

    // ---- 底部聚焦说明栏（零重复：仅展示当前聚焦组件的详情）----

    private void UpdateInfoDock(int visibleIndex, bool animate)
    {
        if (visibleIndex < 0 || visibleIndex >= _visibleEntries.Count) return;
        var entry = _visibleEntries[visibleIndex];
        var meta = entry.Meta;
        var changed = !ReferenceEquals(entry, _lastInfoEntry);
        _lastInfoEntry = entry;

        InfoIconBox.Child = WidgetIcons.Create(meta.Kind, 20, LauncherPageTheme.Accent);
        InfoTitle.Text = meta.Title;
        InfoDesc.Text = meta.Description;

        if (_dockAdd)
        {
            InfoSizeBadge.Visibility = Visibility.Collapsed;
        }
        else
        {
            InfoSizeText.Text = meta.PreviewSize == TileSize.Large ? "2×2" : "2×1";
            InfoSizeBadge.Visibility = Visibility.Visible;
        }

        // 「可多个」只在底部栏展示一次；「已添加」已用磁贴右上角 ✓ 符号标识，底部不再重复显示
        InfoMultiBadge.Visibility = meta.AllowMultiple ? Visibility.Visible : Visibility.Collapsed;
        InfoAddButton.Visibility = entry.IsAdded ? Visibility.Collapsed : Visibility.Visible;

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

    // ---- 手柄：LT/RT 切换分类 + 二维空间方向导航 ----

    public void HandleGamepad(GamepadButtons b)
    {
        if (b.HasFlag(GamepadButtons.B) || b.HasFlag(GamepadButtons.View))
        {
            ReturnBack();
            return;
        }

        if (b.HasFlag(GamepadButtons.LeftTrigger))
        {
            SwitchCategory(-1, playSound: false);
            return;
        }
        if (b.HasFlag(GamepadButtons.RightTrigger))
        {
            SwitchCategory(1, playSound: false);
            return;
        }

        if (_visibleEntries.Count == 0) return;

        if (b.HasFlag(GamepadButtons.DPadUp)) MoveRow(-1);
        else if (b.HasFlag(GamepadButtons.DPadDown)) MoveRow(1);
        else if (b.HasFlag(GamepadButtons.DPadLeft)) MoveCol(-1);
        else if (b.HasFlag(GamepadButtons.DPadRight)) MoveCol(1);

        if (b.HasFlag(GamepadButtons.A) || b.HasFlag(GamepadButtons.X)) ActivateCurrent();
    }

    private void MoveRow(int delta)
    {
        var cur = _visibleEntries[_formIndex];
        var bestIdx = -1;
        var bestScore = double.MaxValue;

        for (var i = 0; i < _visibleEntries.Count; i++)
        {
            if (i == _formIndex) continue;
            var cand = _visibleEntries[i];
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
            _navAnchorRow = _visibleEntries[bestIdx].GridRow + (_visibleEntries[bestIdx].RowSpan - 1) * 0.5;
            FocusForm(bestIdx);
        }
    }

    private void MoveCol(int delta)
    {
        var cur = _visibleEntries[_formIndex];
        var targetCol = cur.GridCol + delta;
        var curStart = cur.GridRow;
        var curEnd = cur.GridRow + cur.RowSpan;

        var bestIdx = -1;
        var bestScore = double.MaxValue;

        for (var i = 0; i < _visibleEntries.Count; i++)
        {
            if (i == _formIndex) continue;
            var cand = _visibleEntries[i];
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
            if (_visibleEntries[bestIdx].RowSpan == 1)
                _navAnchorRow = _visibleEntries[bestIdx].GridRow;
            FocusForm(bestIdx);
        }
    }

    private void FocusForm(int visibleIndex, bool animateInfo = true, bool takeKeyboardFocus = true, bool scrollIntoView = true)
    {
        if (visibleIndex < 0 || visibleIndex >= _visibleEntries.Count) return;
        var seq = ++_glowSyncSeq;
        var entry = _visibleEntries[visibleIndex];
        FocusRing.HideCurrent(XamlRoot);
        ApplyCardStates(visibleIndex);
        UpdateInfoDock(visibleIndex, animate: animateInfo);
        var scrolled = scrollIntoView && EnsureVisible(entry.Frame);
        if (takeKeyboardFocus)
            entry.Button.Focus(FocusState.Keyboard);
        if (scrolled)
        {
            _glow?.Hide();
            DispatcherQueue.TryEnqueue(() =>
            {
                if (seq != _glowSyncSeq || !IsLoaded) return;
                ShowGlowFor(_formIndex);
            });
        }
        else
        {
            ShowGlowFor(visibleIndex);
        }
    }

    private void ApplyCardStates(int activeIndex)
    {
        for (var i = 0; i < _visibleEntries.Count; i++)
        {
            var entry = _visibleEntries[i];
            var on = i == activeIndex;
            Canvas.SetZIndex(entry.Frame, on ? 2 : 0);
            entry.TileShell.Opacity = !on && entry.IsAdded ? 0.76 : 1.0;
        }
    }

    private void ShowGlowFor(int activeIndex)
    {
        if (activeIndex >= 0 && activeIndex < _visibleEntries.Count)
            _glow?.Show(_visibleEntries[activeIndex].TileShell, TileStyle.Radius);
        else
            _glow?.Hide();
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

    private bool EnsureVisible(FrameworkElement frame)
    {
        try
        {
            var viewport = FormScroll.ViewportHeight;
            if (viewport <= 0) return false;
            var top = Canvas.GetTop(frame);
            var height = frame.Height > 0 ? frame.Height : frame.ActualHeight;
            if (double.IsNaN(top) || height <= 0) return false;

            const double topMargin = 12;
            const double bottomMargin = 14;
            var topInContent = top + FormScroll.Padding.Top;
            var bottomInContent = topInContent + height;
            var cur = FormScroll.VerticalOffset;
            var target = cur;
            if (topInContent < cur + topMargin || height + topMargin + bottomMargin > viewport)
                target = Math.Max(0, topInContent - topMargin);
            else if (bottomInContent > cur + viewport - bottomMargin)
                target = bottomInContent - viewport + bottomMargin;

            target = Math.Clamp(target, 0, Math.Max(0, FormScroll.ScrollableHeight));
            if (Math.Abs(target - cur) <= 0.5) return false;
            FormScroll.ChangeView(null, target, null, disableAnimation: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ---- 鼠标 / 触屏 / 顶栏返回 ----

    private void OnBackClick(object sender, RoutedEventArgs e) => ReturnBack();

    private void ReturnBack()
    {
        if (_dockAdd) App.Main?.ReturnToDock(this);
        else App.Main?.ShowMainPage();
    }

    private void OnWidgetPointerEntered(WidgetEntry entry, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
        var idx = _visibleEntries.IndexOf(entry);
        if (idx < 0 || idx == _formIndex) return;
        _formIndex = idx;
        _navAnchorRow = entry.GridRow + (entry.RowSpan - 1) * 0.5;
        FocusForm(idx, animateInfo: true, takeKeyboardFocus: false, scrollIntoView: false);
    }

    private void OnWidgetClick(WidgetEntry entry)
    {
        var idx = _visibleEntries.IndexOf(entry);
        if (idx < 0) return;

        // 触屏首次轻点聚焦并展示底部说明，再次轻点才添加
        if (idx != _formIndex)
        {
            _formIndex = idx;
            _navAnchorRow = entry.GridRow + (entry.RowSpan - 1) * 0.5;
            FocusForm(idx);
            return;
        }

        ActivateCurrent();
    }

    private void OnInfoAddClick(object sender, RoutedEventArgs e) => ActivateCurrent();

    private void ActivateCurrent()
    {
        if (_formIndex < 0 || _formIndex >= _visibleEntries.Count) return;
        var entry = _visibleEntries[_formIndex];
        AnimatePress(entry.Frame);
        AddWidget(entry.Meta.Kind);
    }

    // ---- 添加小组件逻辑 ----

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

            case WidgetKind.SystemOptimizer:
                if (ExistsWidget(items, WidgetKind.SystemOptimizer)) { ShowStatusFeedback($"系统优化已在{dest}"); return; }
                CommitWidget(items, new LaunchItem
                {
                    Name = "系统优化",
                    Target = "widget:systemoptimizer",
                    Kind = LaunchKind.Widget,
                    WidgetKind = WidgetKind.SystemOptimizer,
                    OptimizerHomeAction = SystemOptimizerAction.CleanMemory,
                    PageIndex = pageIndex,
                    Size = TileSize.Wide
                });
                break;
        }
    }
}
