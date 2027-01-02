using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Numerics;
using Windows.Devices.Radios;
using GameLocker.Models;
using GameLocker.Services;
using GameLocker.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;

namespace GameLocker;

/// <summary>
/// 主页：Win10 磁贴风格画布（小/长方形/大三种尺寸，自动流式排布），支持多页（副页）横向切换。
/// 手柄：方向=选择，A=启动（已运行则最大化置前台；组磁贴=展开/收起），Y=最小化窗口（编辑模式内 Y=删除，组=拆分组，成员=移出组），
/// LT/RT=切换副页，LB/RB=页内滚动；
/// L3=移动模式：A 抓取磁贴后方向=移动、再 A 放下，X=多选标记、标记≥2 按 A 组合为组，B/L3=退出。
/// 返回 true 表示按键已被本页消费，MainWindow 不再默认处理。
/// </summary>
public sealed partial class MainPage : Page
{
    private readonly ObservableCollection<LaunchItem> _items = new(ConfigService.Load());
    /// <summary>显示序列 = _items 展开组后的扁平视图（item, 所属组或 null）</summary>
    private readonly List<(LaunchItem item, LaunchItem? group)> _display = [];
    private readonly List<Border> _tiles = [];
    private readonly List<LaunchItem> _marked = [];  // 移动模式中已标记待组合的磁贴
    private LaunchItem? _grabbed;                     // 移动模式中被 A 抓取、正在移动的磁贴
    private LaunchItem? _expanded;                    // 当前展开的组（同时只展开一个）
    private bool _groupAnimating;                     // 组展开/收起动画进行中（期间忽略重复触发）
    private int _selected;
    private bool _moving;

    /// <summary>切页动画进行中（期间忽略重复触发）</summary>
    private bool _pageAnimating;

    // ---- 长按设置磁贴进入编辑模式 + 指针拖拽磁贴 ----
    private LaunchItem? _dragItem;      // 正在拖拽的顶层磁贴
    private Border? _dragTile;
    private Windows.Foundation.Point _dragStart;  // 按下点（相对 TileHost）
    private uint _dragPointerId;
    private bool _dragMoved;            // 超过阈值=进入拖拽（否则视为轻点）
    private bool _suppressTap;          // 长按/拖拽完成后吞掉随后的 Tapped
    private Microsoft.UI.Xaml.DispatcherTimer? _lpTimer;  // 长按计时器
    private Border? _lpTile;
    private LaunchItem? _lpItem;  // 长按目标，统一执行 Y 动作
    private Windows.Foundation.Point _lpStart;
    private uint _lpPointerId;

    // 设置磁贴徽章：拖拽悬停=垃圾桶；标记≥2=加号（点击组合）
    private Border? _settingsTile;      // 当前设置磁贴元素（每次 LayoutTiles 重建时更新）
    private enum SettingsBadge { None, Trash, Plus }
    private SettingsBadge _badge;
    private FontIcon? _badgeIcon;
    private string? _badgeOrigGlyph;
    private bool _dragOverTrash;        // 拖拽中指针悬停在设置磁贴上

    /// <summary>编辑模式专属"添加磁贴"（仅 _moving 时创建并追加到 _tiles 末位；不进 _display）</summary>
    private Border? _addTile;

    /// <summary>当前显示的音乐小组件磁贴引用（重排时重建；key=磁贴元素引用，value=显示序列索引）</summary>
    private readonly Dictionary<TileStyle.MusicTileRefs, int> _musicRefs = [];

    /// <summary>当前显示的图片组磁贴引用（key=磁贴元素引用，value=(显示序列索引, 定向文件夹, 设置项)）</summary>
    private readonly Dictionary<TileStyle.PhotoTileRefs, (int index, string folder, LaunchItem item)> _photoRefs = [];

    /// <summary>当前显示的天气小组件磁贴引用（重排时重建；value=显示序列索引）</summary>
    private readonly Dictionary<TileStyle.WeatherTileRefs, int> _weatherRefs = [];

    /// <summary>当前显示的手柄映射磁贴引用（重排时重建；value=(显示序列索引, 磁贴项)，开关状态变化时只改状态文字）</summary>
    private readonly Dictionary<TileStyle.GamepadMapTileRefs, (int index, LaunchItem item)> _remapRefs = [];

    /// <summary>当前显示的前台应用监测磁贴引用（重排时重建；前台应用或冻结状态变化时只改内容）</summary>
    private readonly Dictionary<TileStyle.ForegroundTileRefs, int> _fgRefs = [];

    /// <summary>当前显示的系统小组件磁贴引用（重排时重建；右摇杆切换面板项/读数变化时只改内容）</summary>
    private readonly Dictionary<TileStyle.SystemTileRefs, LaunchItem> _sysRefs = [];

    /// <summary>当前显示的性能控制磁贴引用（重排时重建；右摇杆切换查看项/读数变化时只改内容）</summary>
    private readonly Dictionary<TileStyle.PerformanceTileRefs, LaunchItem> _perfRefs = [];

    /// <summary>当前显示的性能监控磁贴引用（重排时重建；开关或读数变化时只改文字）</summary>
    private readonly Dictionary<TileStyle.MonitorTileRefs, LaunchItem> _monRefs = [];

    /// <summary>当前显示的下载模式磁贴引用（重排时重建；剩余时间每秒刷新）</summary>
    private readonly Dictionary<TileStyle.DownloadModeTileRefs, LaunchItem> _dlRefs = [];

    /// <summary>当前显示的小黄鸭磁贴引用（重排时重建；安装/运行状态变化时只改文字与圆点）</summary>
    private readonly Dictionary<TileStyle.LosslessTileRefs, LaunchItem> _lossRefs = [];

    /// <summary>当前显示的小猫咪磁贴引用（重排时重建；连接状态/服务器变化时只改文字与圆点）</summary>
    private readonly Dictionary<TileStyle.ProxyTileRefs, LaunchItem> _proxyRefs = [];

    /// <summary>当前显示的屏幕翻译磁贴引用（开关状态变化时只改文字与圆点）</summary>
    private readonly Dictionary<TileStyle.TranslateTileRefs, LaunchItem> _translateRefs = [];

    /// <summary>当前显示的壁纸小组件磁贴引用（重排时重建；value=显示序列索引）</summary>
    private readonly Dictionary<TileStyle.WallpaperTileRefs, int> _wallpaperRefs = [];

    /// <summary>磁贴间距（像素，可在外观设置调节）；磁贴基本单位固定</summary>
    private static double Gap => TileStyle.Gap;
    private const double Unit = TileStyle.Unit;
    private readonly List<(Border tile, int col, int row)> _placedTiles = new();

    public MainPage()
    {
        InitializeComponent();
        Current = this;
        AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => Mascot.ReportActivity()), true);
        AddHandler(PointerMovedEvent, new PointerEventHandler((_, _) => Mascot.ReportActivity(wake: false)), true);
        AddHandler(PointerWheelChangedEvent, new PointerEventHandler((_, _) => Mascot.ReportActivity()), true);
        AddHandler(KeyDownEvent, new KeyEventHandler((_, _) => Mascot.ReportActivity()), true);
        // 主页的"选中"是磁贴描边（手柄光标）：子控件（音乐播放键、系统小组件按钮…）
        // 即使拿到焦点也不能再画系统焦点框，否则会同时出现两个框
        FocusRing.Attach(this);
        MascotTrack.SizeChanged += (_, _) => PositionMascot();
        Mascot.WardrobeRequested += OnMascotWardrobeRequested;

        Unloaded += (_, _) =>
        {
            MascotWardrobeService.AppearanceChanged -= OnMascotAppearanceChanged;
            if (ReferenceEquals(Current, this)) Current = null;
        };
        HookStatusBubbles(); // 顶栏状态图标：单击快捷动作，长按进系统设置
        // 已读时间持久化：重启后仍能提示"上次打开通知中心之后到达"的通知；
        // 从未打开过时按"最近一天"起算，避免历史旧通知也亮绿点
        _notificationSeen = ParseSeenTime(SettingsService.Current.NotificationSeenTime)
                            ?? DateTime.Now.AddDays(-1);

        Loaded += async (_, _) =>
        {
            MascotWardrobeService.AppearanceChanged -= OnMascotAppearanceChanged;
            MascotWardrobeService.AppearanceChanged += OnMascotAppearanceChanged;
            UpdateHomeHintLayout();
            ApplyDrawerWidth(); // 全屏/居中模式下抽屉按窗口宽度比例收窄并居中（须在首次重排之前生效）
            LayoutTiles();
            ShowHomePageNavigation();
            RefreshPerformanceCacheAsync(); // 磁贴建好后立即补读性能缓存（含 CPU 频率/睿频），避免显示“不可用”
            await UpgradeIconCacheAsync();
        };

        // 顶栏时钟：每秒刷新（页面离开时停止，避免后台空转）
        _lastOnAc = PowerProfileService.OnAc;
        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) =>
        {
            UpdateClock();
            var onAc = PowerProfileService.OnAc;
            if (onAc != _lastOnAc)
            {
                _lastOnAc = onAc;
                RefreshPerformanceTiles(); // 参数应用由全局 PowerProfileWatcher 负责，不依赖页面时钟。
            }
            if (_perfOpen)
            {
                UpdatePerformanceCursor();
                _ = RefreshDeviceStatusAsync();
            }
        };

        // 系统小组件读数刷新：音量/亮度/射频被外部改动（系统音量键、设置页、硬件开关）时同步磁贴
        _sysTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _sysTimer.Tick += async (_, _) => await SampleSystemTilesAsync();

        // 抽屉拉手与模态底部面板交互初始化（见 MainPage.Drawer.cs）
        InitDrawer();

        // 磁贴视口的宽高变化都会改变每页容量。
        TileArea.SizeChanged += (_, _) =>
        {
            ApplyDrawerWidth();
            QueueResizeLayout();
        };

        // 添加方式遮罩：鼠标点击选项/面板外空白（遮罩层）
        // 自绘卡片不是标准控件：点中即标记已处理，全局点击音效据此发声（点遮罩空白仍安静）
        ChoiceCustom.Tapped += (_, e) => { e.Handled = true; CloseChoice(); App.Main?.RootNavigateAddItem(); };
        ChoiceWidget.Tapped += (_, e) => { e.Handled = true; CloseChoice(); App.Main?.RootNavigateWidget(); };
        ChoiceSubPage.Tapped += (_, e) => { e.Handled = true; CloseChoice(); AddSubPage(); };
        ChoiceMask.Tapped += (_, _) => CloseChoice();

        // 抽屉改名遮罩：点击面板外空白（遮罩层）取消
        RenameMask.Tapped += (_, _) => CancelRenameDrawerTab();

        // 电源菜单遮罩：点空白取消，点某一项直接执行对应电源操作
        PowerMask.Tapped += (_, _) => ClosePowerMenu();
        _powerCards = [(PowerSignOut, PowerAction.SignOut), (PowerSleep, PowerAction.Sleep),
            (PowerHibernate, PowerAction.Hibernate), (PowerRestart, PowerAction.Restart),
            (PowerShutdown, PowerAction.Shutdown)];
        for (var i = 0; i < _powerCards.Length; i++)
        {
            var index = i;
            _powerCards[i].Card.Tapped += (_, e) => { e.Handled = true; ChoosePower(index); };
        }

        // 触屏：弹窗底部放大的提示图标可直接点按，走与手柄按键相同的处理入口
        ChoiceHintBar.HintTapped += key => HandleChoice(GamepadHintBar.ToGamepadButtons(key));
        RenameHintBar.HintTapped += key => HandleRename(GamepadHintBar.ToGamepadButtons(key));
        UninstallHintBar.HintTapped += key => HandleUninstallConfirm(GamepadHintBar.ToGamepadButtons(key));
        UninstallMask.Tapped += (_, _) => CloseUninstallConfirm();
        PowerHintBar.HintTapped += key => HandlePower(GamepadHintBar.ToGamepadButtons(key));
        PerformanceMask.Tapped += (_, _) => ClosePerformanceMenu();
        _perfCards = [PerfEco, PerfBalanced, PerfPerformance];
        for (var i = 0; i < _perfCards.Length; i++)
        {
            var index = i;
            var card = _perfCards[i];
            // 触屏点卡片直接应用；手柄 A 走单独的立即应用入口；鼠标悬停同步刷新悬浮说明
            card.Tapped += (_, e) => { e.Handled = true; ChoosePerformanceCard(index); };
            card.PointerEntered += (_, _) => ShowPerformanceHelp(card);
            card.PointerExited += (_, _) => RestoreFocusedPerformanceHelp();
        }
        BuildPerformanceSettingsUi();
        PerformanceHintBar.HintTapped += key => HandlePerformance(GamepadHintBar.ToGamepadButtons(key));
        WallpaperHintBar.HintTapped += key => HandleWallpaper(GamepadHintBar.ToGamepadButtons(key));
        FileTransferHintBar.HintTapped += key => HandleFileTransfer(GamepadHintBar.ToGamepadButtons(key));
        // 文件传输浮层：点空白处关闭
        FileTransferMask.Tapped += (_, _) => CloseFileTransfer();
        // 系统优化浮层：初始化开关面板与主页触发选择器
        InitSystemOptimizerUi();
        // 搜索浮层：点遮罩关闭
        SearchMask.Tapped += (_, _) => CloseSearch();
    }

    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _sysTimer;
    private long _nextRadioSampleAt;
    private bool _lastOnAc;           // 上一次采样到的供电方式（插电/电池），用于检测切换
    private bool _pageWorkActive;
    private bool _sysRefreshBusy;
    private bool _perfRefreshBusy;
    private bool _perfRefreshAgain;   // 刷新进行中又被请求：本轮结束后再补一次
    private bool _imagesReleased;
    private bool _layoutPendingWhileHidden;
    private readonly List<Action> _restoreTileImages = [];
    private int _backgroundVersion;
    private bool _configurationWarningShown;
    private bool _summonWorkDeferred;
    private double _lastFocusedWidth = double.NaN;

    public async void SetBackground(bool background, bool deferWork = false)
    {
        var version = ++_backgroundVersion;
        if (!background)
        {
            if (!_moving)
            {
                var now = DateTime.Now;
                ClockText.Text = now.ToString("HH:mm");
                DateText.Text = now.ToString("M月d日 dddd");
            }
            RestoreReleasedTileImages();
            if (deferWork)
            {
                _summonWorkDeferred = true;
                return;
            }
            _summonWorkDeferred = false;
            ResumeForegroundActivities();
            return;
        }

        _summonWorkDeferred = false;
        PausePageWork();
        // 保留磁贴位图缓存 5 分钟，日常游玩/切窗再次呼出主页零重解码卡顿；长时间闲置隐藏后再释放内存。
        await Task.Delay(TimeSpan.FromMinutes(5));
        if (version != _backgroundVersion || _pageWorkActive || _summonWorkDeferred || _imagesReleased) return;
        ReleaseTileImages(TileHost);
        ReleaseTileImages(DrawerInnerCanvas);
        SlideshowService.ReleaseImageCache();
        WallpaperService.ReleaseImageCache();
        _imagesReleased = true;
    }

    private void RestoreReleasedTileImages()
    {
        if (!_imagesReleased) return;
        _imagesReleased = false;
        if (_layoutPendingWhileHidden)
            LayoutTiles();
        else
            foreach (var restore in _restoreTileImages) restore();
        _restoreTileImages.Clear();
        _layoutPendingWhileHidden = false;
    }

    internal void CompleteSummonWork()
    {
        if (!_summonWorkDeferred) return;
        _summonWorkDeferred = false;
        var version = _backgroundVersion;
        // 让出 1 帧给 GPU 入场动画收尾与亚克力恢复，再启动系统小组件/硬件/轮播刷新，杜绝落定瞬间微卡顿。
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (version != _backgroundVersion || _summonWorkDeferred) return;
            RestoreReleasedTileImages();
            ResumeForegroundActivities();
            if (_layoutGrid is null || Math.Abs(ActualWidth - _lastFocusedWidth) > 0.5)
            {
                _lastFocusedWidth = ActualWidth;
                QueueResizeLayout();
            }
        });
    }

    private void ResumeForegroundActivities()
    {
        ResumePageWork();
        ShowHomePageNavigation();
        ShowHomeGamepadHelp(firstVisit: true);
        if (!_configurationWarningShown && (SettingsService.IsRecovering || ConfigService.IsRecovering))
        {
            _configurationWarningShown = true;
            ShowToast("部分配置无法读写，原文件已保留，本次更改仅在当前会话有效", ToastKind.Warning);
        }
    }

    private void ReleaseTileImages(DependencyObject root)
    {
        if (root is Image image && image.GetBindingExpression(Image.SourceProperty) is null)
            ReleaseTileImage(image.Source, () => image.Source, source => image.Source = source);
        var background = root switch
        {
            Border border => border.Background,
            Panel panel => panel.Background,
            _ => null
        };
        if (background is ImageBrush brush)
            ReleaseTileImage(brush.ImageSource, () => brush.ImageSource, source => brush.ImageSource = source);
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            ReleaseTileImages(VisualTreeHelper.GetChild(root, i));
    }

    private void ReleaseTileImage(ImageSource? source, Func<ImageSource?> read, Action<ImageSource?> write)
    {
        // 流加载的封面没有可重新读取的 URI，交给原有小组件刷新逻辑处理。
        if (source is not BitmapImage { UriSource: { IsAbsoluteUri: true } uri } bitmap) return;
        var width = bitmap.DecodePixelWidth;
        var height = bitmap.DecodePixelHeight;
        var pixelType = bitmap.DecodePixelType;
        var options = bitmap.CreateOptions;
        var previous = new WeakReference<BitmapImage>(bitmap);
        write(null);
        _restoreTileImages.Add(() =>
        {
            if (read() is not null) return;
            if (!previous.TryGetTarget(out var restored))
            {
                restored = new BitmapImage
                {
                    DecodePixelWidth = width,
                    DecodePixelHeight = height,
                    DecodePixelType = pixelType,
                    CreateOptions = options,
                    UriSource = uri
                };
            }
            write(restored);
        });
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        // 编辑模式：整个时钟+日期模块被"编辑模式"大字替换，跳过刷新
        if (!_moving)
        {
            ClockText.Text = now.ToString("HH:mm");
            DateText.Text = now.ToString("M月d日 dddd");
        }
        UpdateBattery();
        // 网络状态无需秒级刷新，每 5 秒查询一次
        if (_tickCount % 5 == 0) UpdateNetwork();
        // 新通知到达 → 亮绿点（3 秒一次，读注册表开销很小）
        if (_tickCount % 3 == 0) UpdateNotificationDot();
        _tickCount++;
        // 音乐磁贴进度秒级刷新
        if (_musicRefs.Count > 0) RefreshMusicState();
        // 性能监控磁贴读数秒级刷新
        if (_monRefs.Count > 0) RefreshMonitorTiles();
        // 系统优化磁贴内存占用每 5 秒刷新一次（面板展开时每秒刷新）
        if (_sysOptOpen) RefreshSystemOptimizerMemoryCard();
        else if (_sysOptRefs.Count > 0 && _tickCount % 5 == 0) RefreshSystemOptimizerTiles();
        // 下载模式：磁贴剩余时间与遮罩读数秒级刷新
        if (_dlRefs.Count > 0 || _dlRunning) RefreshDownloadTiles();
        if (_dlRunning) UpdateDownloadRunningTexts();
        // 面板打开时每秒同步系统模式；关闭时磁贴每 10 秒刷新缓存。
        if (_perfOpen) _ = RefreshPerformanceStateAsync();
        else if (_perfRefs.Count > 0 && _tickCount % 10 == 0) RefreshPerformanceCacheAsync();
        // 小黄鸭磁贴安装/运行状态秒级刷新
        if (_lossRefs.Count > 0) RefreshLosslessTiles();
        // 小猫咪磁贴连接状态/节点：每 3 秒探测一次内核（异步，不阻塞 UI）
        if (_proxyRefs.Count > 0 && _tickCount % 3 == 0)
        {
            var first = _proxyRefs.Values.First();
            _ = ProxyService.RefreshAsync(first).ContinueWith(_ => QueuePageRefresh(RefreshProxyTiles));
        }
    }

    private int _tickCount;

    /// <summary>顶栏 Wi-Fi / 蓝牙图标：无线电开着=绿色，关着=白色降透明度（点了就能开关，所以按开关状态着色）；
    /// 读不到无线电（无该硬件/无权限）时退回"是否有连接"判断</summary>
    private async void UpdateNetwork()
    {
        var s = SettingsService.Current;
        var wifiOn = await RadioService.IsOnAsync(RadioKind.WiFi) ?? NetworkService.IsWifiConnected();
        var btOn = await RadioService.IsOnAsync(RadioKind.Bluetooth) ?? NetworkService.IsBluetoothConnected();
        UpdateStatusIcon(WifiBubble, WifiIcon, s.ShowWifi, wifiOn);
        UpdateStatusIcon(BluetoothBubble, BluetoothIcon, s.ShowBluetooth, btOn);
    }

    private static void UpdateStatusIcon(Border bubble, Microsoft.UI.Xaml.Controls.FontIcon icon,
                                         bool show, bool on)
    {
        bubble.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        icon.Foreground = new SolidColorBrush(on
            ? Windows.UI.Color.FromArgb(0xFF, 0x3F, 0xC0, 0x5B)   // 绿=开着
            : Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF)); // 白=关着
        icon.Opacity = on ? 1.0 : 0.35;                          // 关着时降透明度，一眼看出是"关"
    }

    /// <summary>夜间模式图标：开=琥珀色月牙，关=灰白太阳（不亮白，避免比旁边的图标更抢眼）</summary>
    private void UpdateNightIcon()
    {
        var on = SystemPanelService.NightLightOn;
        SunIcon.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        MoonIcon.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        var amber = Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xB8, 0x6B);   // 琥珀色=已开启
        var gray = Windows.UI.Color.FromArgb(0xFF, 0xB9, 0xBE, 0xC6);    // 灰白=已关闭
        SunIcon.Stroke = new SolidColorBrush(on ? amber : gray);
        MoonIcon.Fill = new SolidColorBrush(on ? amber : gray);
    }

    /// <summary>最近一次"已读"通知的时间：新通知到达时间晚于它才亮绿点</summary>
    private DateTime _notificationSeen = DateTime.Now;

    /// <summary>解析持久化的已读时间（UTC ISO 8601 → 本地时间）；空/异常返回 null</summary>
    private static DateTime? ParseSeenTime(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            return DateTime.Parse(text, null, System.Globalization.DateTimeStyles.RoundtripKind).ToLocalTime();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>标记通知已读（打开通知中心时调用），并写入设置持久化</summary>
    private void MarkNotificationsSeen()
    {
        _notificationSeen = DateTime.Now;
        NotificationDot.Visibility = Visibility.Collapsed;
        var iso = _notificationSeen.ToUniversalTime().ToString("o");
        SettingsService.Update(s => s.NotificationSeenTime = iso);
    }

    /// <summary>通知小绿点：有比上次打开通知中心更新的通知时显示（读注册表里各应用的最后通知时间）</summary>
    private void UpdateNotificationDot()
    {
        var s = SettingsService.Current;
        NotificationHost.Visibility = s.ShowNotifications ? Visibility.Visible : Visibility.Collapsed;
        if (!s.ShowNotifications)
        {
            NotificationDot.Visibility = Visibility.Collapsed;
            return;
        }

        var last = NotificationService.LastAddedTime();
        NotificationDot.Visibility = last is not null && last > _notificationSeen
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// <summary>顶栏电池图标：电池供电时每 10% 一格（Segoe MDL2 Battery0~10），颜色按电量分档；
    /// 插电时换成绿色插头图标。无电池设备/关闭开关时隐藏</summary>
    private void UpdateBattery()
    {
        var pct = BatteryService.GetPercent();
        if (!SettingsService.Current.ShowBattery || pct is null)
        {
            BatteryBubble.Visibility = Visibility.Collapsed;
            return;
        }
        BatteryBubble.Visibility = Visibility.Visible;

        var onAc = BatteryService.GetOnAc() == true;
        BatteryPlugIcon.Visibility = onAc ? Visibility.Visible : Visibility.Collapsed;
        BatteryIcon.Visibility = onAc ? Visibility.Collapsed : Visibility.Visible;
        if (onAc)
        {
            // 插头与电池用同一套电量分档颜色（绿/黄/红）
            var plugBrush = new SolidColorBrush(BatteryService.Describe(pct.Value).color);
            BatteryPlugProngs.Stroke = plugBrush;
            BatteryPlugBody.Fill = plugBrush;
            BatteryPlugHandle.Stroke = plugBrush;
            // 闪电用气泡底色挖空：跟随背景色，保持“透出”的观感
            BatteryPlugBolt.Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x1A, 0x1D, 0x23));
            return;
        }

        var (glyph, color) = BatteryService.Describe(pct.Value);
        BatteryIcon.Glyph = glyph;
        BatteryIcon.Foreground = new SolidColorBrush(color);
    }

    /// <summary>供电参数已在后台应用（可能来自唤醒/亮屏/解锁）：刷新磁贴与性能面板读数。</summary>
    private void OnPowerProfileApplied() => DispatcherQueue.TryEnqueue(() =>
    {
        if (!_pageWorkActive) return;
        _lastOnAc = PowerProfileService.OnAc;
        RefreshPerformanceTiles();
        if (_perfOpen) _ = RefreshPerfAfterPowerChangeAsync();
    });

    private async Task RefreshPerfAfterPowerChangeAsync()
    {
        try
        {
            await RefreshPerformanceStateAsync();
            await RefreshFrameLimitAsync();
            await RefreshCpuPowerAsync();
            await RefreshCpuControlsAsync();
        }
        catch (Exception ex) { DebugLog.Write("[供电] 面板刷新失败：" + ex.Message); }
    }

    public LaunchItem? SelectedItem
    {
        get
        {
            // 焦点在抽屉区域：抽屉层 R3 打开抽屉组件编辑页（命名/增删抽屉）；内层 R3 编辑当前聚焦的内层磁贴
            if (_inDrawer) return FocusedDrawerItem() ?? _drawerOwner;
            if (_selected < 0 || _selected >= _display.Count) return null;
            var (item, _) = _display[_selected];
            // 展开组内的成员同样可进编辑页（只改名称/大小/颜色或组件配置，不影响组本身）；
            // 展开的组磁贴本身仍按 R3 编辑组本体
            return item;
        }
    }

    /// <summary>顶栏手柄状态：连接=绿色，未连接=红色</summary>
    public void SetGamepadStatus(bool connected)
    {
        SetMechaGamepadStatus(connected);
        GamepadIcon.Foreground = new SolidColorBrush(connected
            ? Windows.UI.Color.FromArgb(0xFF, 0x3F, 0xC0, 0x5B)   // 绿
            : Windows.UI.Color.FromArgb(0xFF, 0xE8, 0x50, 0x4A)); // 红
    }

    /// <summary>顶栏状态图标的快捷动作 / 对应系统设置页</summary>
    private enum StatusBubbleAction { Wifi, Bluetooth, Battery, Gamepad, Notifications, NightLight, Search }

    /// <summary>给状态气泡挂指针交互：单击=快捷动作，长按 600ms=打开对应 Windows 设置</summary>
    private void HookStatusBubbles()
    {
        HookStatusBubble(WifiBubble, StatusBubbleAction.Wifi);
        HookStatusBubble(BluetoothBubble, StatusBubbleAction.Bluetooth);
        HookStatusBubble(BatteryBubble, StatusBubbleAction.Battery);
        HookStatusBubble(GamepadBubble, StatusBubbleAction.Gamepad);
        HookStatusBubble(NotificationBubble, StatusBubbleAction.Notifications);
        HookStatusBubble(NightBubble, StatusBubbleAction.NightLight);
        HookStatusBubble(SearchBubble, StatusBubbleAction.Search);
        UpdateNightIcon();
        // 状态图标全被设置关闭时，外面那枚玻璃框也一起收起来（宽度归零即视为没有图标）
        StatusIcons.SizeChanged += (_, e) =>
            StatusTray.Visibility = e.NewSize.Width > 4 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void HookStatusBubble(Border bubble, StatusBubbleAction action)
    {
        var idle = new SolidColorBrush(Windows.UI.Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
        var hover = new SolidColorBrush(Windows.UI.Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF));
        var down = new SolidColorBrush(Windows.UI.Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));

        var hold = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        var heldFired = false;   // 已按长按处理过，松开时不再触发单击

        // 触屏/鼠标悬停时的轻微提亮，让这些气泡看起来是可点的
        bubble.PointerEntered += (_, _) => bubble.Background = hover;
        bubble.PointerExited += (_, _) => bubble.Background = idle;

        bubble.PointerPressed += (_, e) =>
        {
            heldFired = false;
            bubble.CapturePointer(e.Pointer);
            bubble.Background = down;
            hold.Start();
        };

        hold.Tick += (_, _) =>
        {
            hold.Stop();
            heldFired = true;
            // 夜间模式/搜索只响应单击，长按不做动作（它们没有对应的系统设置页）
            if (action is not (StatusBubbleAction.NightLight or StatusBubbleAction.Search))
                OpenStatusSetting(action);   // 长按：直接打开对应的 Windows 设置页
        };

        bubble.PointerReleased += (_, e) =>
        {
            hold.Stop();
            bubble.ReleasePointerCapture(e.Pointer);
            bubble.Background = hover;
            if (!heldFired) _ = ActivateStatusBubbleAsync(action);
        };

        bubble.PointerCaptureLost += (_, _) =>
        {
            hold.Stop();
            bubble.Background = idle;
        };
    }

    /// <summary>单击：夜间模式=切换暖色滤镜（不收起启动器），搜索=打开自制搜索浮层，
    /// Wi-Fi/蓝牙 直接开关无线电，通知=打开通知中心，电池/手柄 打开对应系统设置页</summary>
    private async Task ActivateStatusBubbleAsync(StatusBubbleAction action)
    {
        if (action == StatusBubbleAction.NightLight)
        {
            var text = await SystemPanelService.ToggleAsync(SystemPanel.NightLight);
            UpdateNightIcon();
            ShowToast(text, sound: text.Contains("已") ? UiSoundKind.Select : UiSoundKind.Error);
            return;
        }

        if (action == StatusBubbleAction.Search)
        {
            OpenSearch();   // 系统搜索会被开始菜单接管逻辑拦截，这里用自建浮层代替
            return;
        }

        App.Main?.HideToTrayAndResumeGame();   // 先收起启动器并解除自动暂停，把系统设置/桌面让出来

        if (action == StatusBubbleAction.Notifications)
        {
            // 等启动器收起动画结束，Win+N 才不会落到启动器自己身上
            await Task.Delay(220);
            NotificationService.OpenCenter();
            MarkNotificationsSeen();   // 打开即视为已读（并持久化，重启后不再亮）
            return;
        }

        if (action is not (StatusBubbleAction.Wifi or StatusBubbleAction.Bluetooth))
        {
            OpenStatusSetting(action);
            return;
        }

        var isWifi = action == StatusBubbleAction.Wifi;
        var name = isWifi ? "Wi-Fi" : "蓝牙";
        var state = await RadioService.ToggleAsync(isWifi ? RadioKind.WiFi : RadioKind.Bluetooth);
        if (state is null)
        {
            // 系统不给关（无权限/无该无线电）：退化成打开对应设置页，不让点击落空
            OpenStatusSetting(action);
            return;
        }

        ShowToast($"{name}已{(state.Value ? "开启" : "关闭")}", sound: UiSoundKind.Select);
        await Task.Delay(400);   // 等系统更新连接状态后再刷新图标颜色
        UpdateNetwork();
        SetGamepadStatus(App.Main?.Gamepad.HasGamepad ?? false);
    }

    /// <summary>搜索浮层是否打开</summary>
    private bool _searchOpen;
    /// <summary>当前命中的结果（回车启动第一条）</summary>
    private List<SearchEntry> _searchHits = [];
    /// <summary>应用/磁贴命中（同步、立即可得）</summary>
    private List<SearchEntry> _appHits = [];
    /// <summary>系统应用命中（shell:AppsFolder：控制面板/设置/商店应用等，异步返回）</summary>
    private List<SearchEntry> _shellHits = [];
    /// <summary>文件命中（来自 Windows 搜索索引，异步返回）</summary>
    private List<SearchEntry> _fileHits = [];
    /// <summary>文件结果是否还在查询中（决定空状态显示"正在搜索"还是"没有找到"）</summary>
    private bool _searchPending;
    /// <summary>文件搜索的取消源：输入变化时取消上一次查询</summary>
    private CancellationTokenSource? _searchCts;

    /// <summary>打开自制搜索浮层（顶栏搜索图标）：启动器不收起，面板浮在主页上方</summary>
    private void OpenSearch()
    {
        if (_searchOpen)
        {
            CloseSearch();
            return;
        }
        _searchOpen = true;
        SearchOverlay.Visibility = Visibility.Visible;
        SearchBox.Text = "";
        SearchList.ItemsSource = null;
        SearchList.Visibility = Visibility.Collapsed;
        SearchHint.Text = "输入名称开始搜索";
        SearchHint.Visibility = Visibility.Visible;
        // 打开即聚焦输入框，可直接键入（触屏会带出系统触摸键盘）。
        // 用低优先级排队，等面板进入可视树后再聚焦，否则同一帧内 Focus 会落空。
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            () => SearchBox.Focus(FocusState.Programmatic));
    }

    /// <summary>搜索面板右上角的关闭图标（X）：与 Esc 等效，触屏/手柄也能关</summary>
    private void OnSearchCloseTapped(object sender, TappedRoutedEventArgs e) => CloseSearch();

    /// <summary>关闭搜索浮层（Esc / 点遮罩 / 启动结果后）；隐藏启动器时也会被调用</summary>
    public void CloseSearch()
    {
        if (!_searchOpen) return;
        _searchOpen = false;
        var pendingSearch = _searchCts;
        _searchCts = null;
        pendingSearch?.Cancel();
        _searchHits = [];
        _appHits = [];
        _shellHits = [];
        _fileHits = [];
        _searchPending = false;
        SearchOverlay.Visibility = Visibility.Collapsed;
        SearchBox.Text = "";
        SearchList.ItemsSource = null;
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        _searchCts?.Cancel();
        if (!_searchOpen) return;
        var query = SearchBox.Text;
        if (string.IsNullOrWhiteSpace(query))
        {
            _appHits = [];
            _shellHits = [];
            _fileHits = [];
            _searchHits = [];
            _searchPending = false;
            RenderSearchHits();
            return;
        }

        // 应用/磁贴先同步出结果，系统应用与文件交给后台异步补上
        _appHits = CollectSearchHits(query);
        _shellHits = [];
        _fileHits = [];
        _searchHits = _appHits;
        _searchPending = true;
        RenderSearchHits();
        _ = SearchIndexAsync(query);
    }

    /// <summary>后台检索：先查 shell:AppsFolder（控制面板等系统应用），再查 Windows 文件索引；
    /// 停手 250ms 后才查，并丢弃过期返回，避免每个字符都打一次索引</summary>
    private async Task SearchIndexAsync(string query)
    {
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        try
        {
            await Task.Delay(250, cts.Token);

            // 快捷方式索引只在后台建一次；等它的同时先查系统应用，避免首次搜索卡 UI
            var indexTask = AppSearchService.GetIndexAsync();
            var shellTask = Task.Run(() => AppSearchService.SearchShellApps(query, 9), cts.Token);

            var index = await indexTask.WaitAsync(cts.Token);
            if (cts.IsCancellationRequested || cts != _searchCts || !_searchOpen || !_pageWorkActive) return;

            // 快捷方式结果补进"启动器/磁贴"一组（索引就绪前这一组只有磁贴命中）
            var names = _appHits.Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var indexed = AppSearchService.SearchIn(index, query, Math.Max(0, 9 - _appHits.Count))
                .Where(e => !names.Contains(e.Name))
                .ToList();
            if (indexed.Count > 0)
            {
                names.UnionWith(indexed.Select(s => s.Name));
                _appHits = _appHits.Concat(indexed).ToList();
                _searchHits = _appHits;
                RenderSearchHits();
            }

            var shell = await shellTask;
            if (cts.IsCancellationRequested || cts != _searchCts || !_searchOpen || !_pageWorkActive) return;

            // 同名已经在前面出现的不重复列出（先出系统应用，文件索引慢，别一起等）
            _shellHits = shell.Where(s => !names.Contains(s.Name)).ToList();
            names.UnionWith(_shellHits.Select(s => s.Name));
            _searchHits = _appHits.Concat(_shellHits).ToList();
            RenderSearchHits();

            var files = await AppSearchService.SearchFilesAsync(query, 9, cts.Token);
            if (cts.IsCancellationRequested || cts != _searchCts || !_searchOpen || !_pageWorkActive) return;
            _fileHits = files
                .Where(f => !names.Contains(f.Name))
                .Where(f => !_appHits.Any(a =>
                    string.Equals(a.Target, f.Target, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            _searchHits = _appHits.Concat(_shellHits).Concat(_fileHits).ToList();
            _searchPending = false;
            RenderSearchHits();
            DebugLog.Write($"搜索「{query.Trim()}」: 磁贴/快捷={_appHits.Count} 系统应用={_shellHits.Count} 文件={_fileHits.Count}");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // 输入变化或页面离开导致的取消：等新的查询结果
        }
        catch (Exception ex)
        {
            DebugLog.Write($"搜索「{query.Trim()}」失败：{ex}");
            if (cts == _searchCts)
            {
                _searchPending = false;
                if (_searchOpen && _pageWorkActive) RenderSearchHits();
            }
        }
        finally
        {
            if (cts == _searchCts) _searchCts = null;
            cts.Dispose();
        }
    }

    /// <summary>把当前结果刷到列表；没有结果时按"是否还在查文件"给出不同提示</summary>
    private void RenderSearchHits()
    {
        if (_searchHits.Count == 0)
        {
            SearchList.ItemsSource = null;
            SearchList.Visibility = Visibility.Collapsed;
            SearchHint.Text = string.IsNullOrWhiteSpace(SearchBox.Text)
                ? "输入名称开始搜索"
                : _searchPending ? "正在搜索本机…" : $"没有找到与「{SearchBox.Text.Trim()}」匹配的内容";
            SearchHint.Visibility = Visibility.Visible;
            return;
        }
        SearchList.ItemsSource = _searchHits;
        SearchList.Visibility = Visibility.Visible;
        SearchHint.Visibility = Visibility.Collapsed;
    }

    /// <summary>搜索命中：先取启动器里已有的磁贴（名称与图标都是用户自己配的），再用开始菜单/桌面快捷方式补满</summary>
    private List<SearchEntry> CollectSearchHits(string query)
    {
        var q = query.Trim();
        var hits = new List<SearchEntry>();
        foreach (var item in _items)
        {
            if (hits.Count >= 9) break;
            if (item.Kind is not (LaunchKind.App or LaunchKind.Url or LaunchKind.Folder)) continue;
            if (string.IsNullOrWhiteSpace(item.Name)) continue;
            if (!item.Name.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
            hits.Add(new SearchEntry
            {
                Name = item.Name,
                Detail = item.Kind switch
                {
                    LaunchKind.Url => "启动器 · 网站",
                    LaunchKind.Folder => "启动器 · 文件夹",
                    _ => "启动器 · 磁贴"
                },
                Glyph = item.Glyph,
                Target = item.Target,
                Item = item
            });
        }
        var taken = hits.Select(h => h.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        hits.AddRange(AppSearchService.Search(query, 9 - hits.Count)
            .Where(e => !taken.Contains(e.Name)));
        return hits;
    }

    private void OnSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            e.Handled = true;
            CloseSearch();
        }
        else if (e.Key == Windows.System.VirtualKey.Enter && _searchHits.Count > 0)
        {
            e.Handled = true;
            ActivateSearchEntry(_searchHits[0]);
        }
    }

    private void OnSearchItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SearchEntry entry) ActivateSearchEntry(entry);
    }

    /// <summary>启动搜索到的结果：磁贴走原有启动流程，快捷方式交给 shell；按设置决定是否收起启动器</summary>
    private void ActivateSearchEntry(SearchEntry entry)
    {
        CloseSearch();
        if (entry.Item is { } tile)
        {
            LaunchItem(tile);
            return;
        }
        if (!AppSearchService.Launch(entry))
        {
            ShowToast($"打开失败：{entry.Name}", ToastKind.Warning);
            return;
        }
        if (AutoHideAfterLaunch) App.Main?.HideToTrayAndResumeGame();
    }

    private void OpenStatusSetting(StatusBubbleAction action)
    {
        App.Main?.HideToTrayAndResumeGame();   // 长按/点击进设置时同样收起启动器并解除自动暂停
        var uri = action switch
        {
            StatusBubbleAction.Wifi => "ms-settings:network-wifi",
            StatusBubbleAction.Bluetooth => "ms-settings:bluetooth",
            StatusBubbleAction.Battery => "ms-settings:batterysaver",  // 设置 → 系统 → 电源和电池
            StatusBubbleAction.Notifications => "ms-settings:notifications",
            _ => "ms-settings:bluetooth"                                // 手柄：蓝牙和其他设备（"设备"页）
        };
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"打开设置页失败 {uri}: {ex.Message}");
        }
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ApplyWindowTheme();
        UpdateHomeHintLayout();
        // 页号：沿用当前页，并同步到窗口供新建磁贴归属
        if (App.Main is { } main) main.CurrentHomePage = _page;
        // 抽屉开关打开但尚无宿主（首次运行/宿主被清空）：补建一个默认宿主并落盘，
        // 保证「打开则抽屉开」恒成立，同时作为往抽屉里添加磁贴的唯一入口
        if (SettingsService.Current.DrawerEnabled && DrawerService.EnsureHost(_items, _page))
            ConfigService.Save(_items.ToList());
        _imagesReleased = false;
        _layoutPendingWhileHidden = false;
        _restoreTileImages.Clear();
        Reload();
        // 页面实例可能重建：主动同步手柄连接状态，避免图标回退默认白色
        SetGamepadStatus(App.Main?.Gamepad.HasGamepad ?? false);
        ApplyTopbarVisibility();
        ResumePageWork(refreshSelection: false);
        ShowHomeGamepadHelp(firstVisit: true);
    }

    internal void ApplyWindowTheme()
    {
        ThemeWash.Fill = TileStyle.HomeWash();
        ApplyHomeHintTheme();
        ApplyDrawerTheme();
        foreach (var overlay in new[] { ChoiceOverlay, RenameOverlay, UninstallOverlay, PowerOverlay, PerformanceOverlay,
            WallpaperOverlay, FileTransferOverlay, SystemOptimizerOverlay, SearchOverlay })
            LauncherPageTheme.ApplyPopup(overlay);
        LauncherPageTheme.ApplyPopup(DownloadSetupPanel, card: false);
        GameThemeVisuals.ApplyTypography(DownloadRunningPanel, SettingsService.Current.EffectiveTileTheme);
    }

    private void ResumePageWork(bool refreshSelection = true)
    {
        if (_pageWorkActive) return;
        // 供电切换由全局 PowerProfileWatcher 应用，页面只负责在应用后同步读数
        PowerProfileWatcher.Applied += OnPowerProfileApplied;
        _pageWorkActive = true;
        if (_fileTransferOpen && !FileTransferService.IsRunning)
        {
            FileTransferService.Start(FileTransferService.SendFolder, FileTransferService.ReceiveFolder);
            RenderFileTransfer();
        }
        SystemMediaService.StateChanged += OnMusicStateChanged;
        SyncMediaConsumers();
        RefreshMusicState();
        Mascot.SyncFromSettings();
        Mascot.SetPageActive(!_moving);
        PositionMascot();
        UpdateClock();
        _clockTimer.Start();
        // 图片组小组件：定时轮播当前图片，换图时只刷新磁贴内容不重建
        SlideshowService.CurrentChanged += OnSlideshowChanged;
        SlideshowService.Start();
        RefreshPhotoTiles();
        // 壁纸小组件：定时轮播本地壁纸，换图时只刷新磁贴内容不重建
        WallpaperService.Changed += OnWallpaperChanged;
        WallpaperService.Start();
        RefreshWallpaperTiles();
        // 天气小组件：数据在后台线程取得，事件 marshal 后刷新磁贴；窗口显示时按需补一次刷新（30 分钟过期）
        WeatherService.StateChanged += OnWeatherChanged;
        if (_weatherRefs.Count > 0) WeatherService.EnsureFresh();
        RefreshWeatherTiles();
        // 修改器小组件：下载/搜索在后台线程执行，进度经提示条反馈
        TrainerService.StatusChanged += OnTrainerStatus;
        // 游戏存档小组件：定位/打包在后台线程执行，进度经提示条反馈
        SaveBackupService.StatusChanged += OnBackupStatus;
        // OptiScaler 小组件：检测/下载/注入在后台线程执行，进度经提示条反馈（适配性弹窗由 MainWindow 处理）
        OptiScalerService.StatusChanged += OnOptiScalerStatus;
        // 手柄映射小组件：开关状态变化后刷新磁贴的"映射开/关"显示
        GamepadRemapService.StateChanged += OnRemapStateChanged;
        RefreshRemapTiles();
        // 前台应用监测小组件：后台轮询当前前台窗口，换应用/冻结状态变化后刷新磁贴
        ForegroundWatcherService.StateChanged += OnForegroundChanged;
        ForegroundWatcherService.Start();
        RefreshForegroundTiles();
        RefreshAppRunningDotsAsync(force: true);
        // 系统小组件：定时刷新读数（音量/亮度/射频被外部改动时同步磁贴）
        _nextRadioSampleAt = 0;
        if (_sysRefs.Count > 0) _sysTimer.Start();
        _ = SampleSystemTilesAsync();
        RefreshSystemTiles();
        // 性能控制小组件：后台读一次当前电源方案（磁贴"档位"读数先显示缓存）
        RefreshPerformanceCacheAsync();
        // 全局锁帧：启动时后台读一次，读完刷新磁贴（磁贴可直接显示当前锁帧值）
        _ = FrameLimitService.RefreshCacheAsync().ContinueWith(_ => QueuePageRefresh(RefreshPerformanceTiles));

        // 从托盘呼出恢复：确保当前选中框状态同步（OnNavigatedTo 刚走过 Reload 时不重复全量遍历）。
        if (refreshSelection) UpdateSelection(scrollToSelection: false, animate: false);
    }

    private async Task SampleSystemTilesAsync()
    {
        if (!_pageWorkActive || _sysRefreshBusy || _sysRefs.Count == 0) return;
        var brightness = false;
        var radios = false;
        foreach (var (refs, item) in _sysRefs)
        {
            if (!IsSystemTileShown(refs.SlideRow)) continue;
            var panel = SystemPanelService.FromOption(
                SystemPanelService.NormalizeOption(item.SystemOptionMask, item.SystemOption));
            brightness |= panel == SystemPanel.Brightness;
            radios |= panel is SystemPanel.Wifi or SystemPanel.Bluetooth or SystemPanel.MobileHotspot;
        }

        _sysRefreshBusy = true;
        try
        {
            var now = Environment.TickCount64;
            if (radios && now >= _nextRadioSampleAt)
            {
                _nextRadioSampleAt = now + 3000;
                await SystemPanelService.RefreshRadiosAsync();
            }
            if (!_pageWorkActive) return;
            if (brightness) await SystemPanelService.RefreshBrightnessAsync();
            if (!_pageWorkActive) return;
            foreach (var (refs, item) in _sysRefs)
                if (IsSystemTileShown(refs.SlideRow)) TileStyle.FillSystemTile(refs, item);
        }
        finally { _sysRefreshBusy = false; }
    }

    private static bool IsSystemTileShown(FrameworkElement tile)
    {
        if (!tile.IsLoaded) return false;
        for (DependencyObject? parent = tile; parent is UIElement element; parent = VisualTreeHelper.GetParent(parent))
            if (element.Visibility != Visibility.Visible) return false;
        return true;
    }

    private void RegisterSystemTile(TileStyle.SystemTileRefs refs, LaunchItem item)
    {
        _sysRefs[refs] = item;
        if (_pageWorkActive && !_sysTimer.IsEnabled) _sysTimer.Start();
    }

    private void QueuePageRefresh(Action refresh) =>
        DispatcherQueue.TryEnqueue(() => { if (_pageWorkActive) refresh(); });

    private void OnMusicStateChanged() => QueuePageRefresh(RefreshMusicState);

    private void OnSlideshowChanged() =>
        QueuePageRefresh(RefreshPhotoTiles);

    private void OnWeatherChanged() =>
        QueuePageRefresh(RefreshWeatherTiles);

    /// <summary>修改器取回进度：事件来自后台线程，marshal 回 UI 线程后用顶部提示条反馈（失败用警告样式）</summary>
    private void OnTrainerStatus(TrainerMessage m) =>
        DispatcherQueue.TryEnqueue(() => ShowToast(m.Text, m.Error ? ToastKind.Warning : ToastKind.Success, m.Progress));

    /// <summary>游戏存档进度：事件来自后台线程，marshal 回 UI 线程后用顶部提示条反馈（失败用警告样式）</summary>
    private void OnBackupStatus(BackupMessage m) =>
        DispatcherQueue.TryEnqueue(() => ShowToast(m.Text, m.Error ? ToastKind.Warning : ToastKind.Success));

    /// <summary>OptiScaler 进度：事件来自后台线程，marshal 回 UI 线程后用顶部提示条反馈（失败用警告样式）</summary>
    private void OnOptiScalerStatus(OptiScalerMessage m) =>
        DispatcherQueue.TryEnqueue(() => ShowToast(m.Text, m.Error ? ToastKind.Warning : ToastKind.Success, m.Progress));

    /// <summary>按设置显示/隐藏顶栏时钟、网络/电池、手柄、通知、夜间模式与搜索图标</summary>
    public void ApplyTopbarVisibility()
    {
        var s = SettingsService.Current;
        ClockPanel.Visibility = s.ShowClock ? Visibility.Visible : Visibility.Collapsed;
        GamepadBubble.Visibility = s.ShowGamepadIcon ? Visibility.Visible : Visibility.Collapsed;
        NotificationHost.Visibility = s.ShowNotifications ? Visibility.Visible : Visibility.Collapsed;
        NightBubble.Visibility = s.ShowNightLight ? Visibility.Visible : Visibility.Collapsed;
        SearchBubble.Visibility = s.ShowSearch ? Visibility.Visible : Visibility.Collapsed;
        UpdateBattery();
        UpdateNetwork();
        UpdateNotificationDot();
    }

    internal void UpdateHomeHintLayout()
    {
        var settings = SettingsService.Current;
        HomeHintPlate.Margin = new Thickness(0, 0, 0,
            settings.EffectiveTileTheme == TileTheme.MechaWorkshop ? 8 : HomeHintBottom);
        UpdateMechaHomeLayout();
        RefreshHomeHints(force: true);
        UpdateMascotDuck();
    }

    private void FitHomeHintToViewport(double availableWidth, double tileOffset, double rightInset)
    {
        // 机甲主题保留猫娘的位置，磁贴稀少且空间不足时把提示放回视口右侧。
        var mascotSpace = SettingsService.Current.EffectiveTileTheme == TileTheme.MechaWorkshop
            ? tileOffset + MascotLayer.Width : 0;
        if (mascotSpace > 0 && availableWidth - rightInset - mascotSpace < Unit) rightInset = 0;
        var padding = TileScroll.Padding;
        HomeHintShell.Margin = new Thickness(padding.Left, 0, padding.Right + rightInset, 0);
        var width = Math.Floor(Math.Max(0, availableWidth - rightInset - mascotSpace));
        HomeHintPlate.MaxWidth = width;
        if (_homeHintWidth != width)
        {
            _homeHintWidth = width;
            RefreshHomeHints();
        }
        UpdateMascotDuck(); // 窗口尺寸变了：重新判断提示条有没有压到猫娘
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ++_backgroundVersion;
        PausePageWork();
    }

    internal void PrepareForExit()
    {
        ++_backgroundVersion;
        CancelPendingLaunch();
        _dlPeekBack?.Stop();
        _dlPeekBack = null;
        CloseFileTransfer();
        PausePageWork();
        _clockTimer.Stop();
    }

    private void PausePageWork()
    {
        if (_pageSlideSb is not null)
        {
            PageSlide.X = 0;
            TileScroll.Opacity = 1;
            _pageSlideSb.Stop();
            _pageSlideSb = null;
            _pageAnimating = false;
        }
        HideHomeGamepadHelp();
        HideHomePageNavigation();
        if (!_pageWorkActive) return;
        _pageWorkActive = false;
        PauseIdleFileTransfer();
        CloseSearch();
        ApplyEditHeader(animate: false);
        Mascot.SetPageActive(false);
        PowerProfileWatcher.Applied -= OnPowerProfileApplied;
        if (_perfOpen) ClosePerformanceMenu();
        if (_sysOptOpen) CloseSystemOptimizerPanel();
        CancelPendingTap();
        // 双保险：任何导航离开都取消未决长按，避免计时器在后台触发
        CancelLongPress();
        _clockTimer.Stop();
        SystemMediaService.StateChanged -= OnMusicStateChanged;
        SystemMediaService.Pause();
        RefreshMusicState();
        SlideshowService.CurrentChanged -= OnSlideshowChanged;
        SlideshowService.Stop();
        WallpaperService.Changed -= OnWallpaperChanged;
        WallpaperService.Stop();
        WeatherService.StateChanged -= OnWeatherChanged;
        TrainerService.StatusChanged -= OnTrainerStatus;
        SaveBackupService.StatusChanged -= OnBackupStatus;
        OptiScalerService.StatusChanged -= OnOptiScalerStatus;
        GamepadRemapService.StateChanged -= OnRemapStateChanged;
        ForegroundWatcherService.StateChanged -= OnForegroundChanged;
        ForegroundWatcherService.Pause();
        _sysTimer.Stop();
    }

    /// <summary>旧版图标缓存经 Shell 放大发糊：首次启动按新算法重渲染一次，完成后刷新磁贴</summary>
    private async Task UpgradeIconCacheAsync()
    {
        if (IconExtractService.CacheUpgraded) return;
        if (!await IconExtractService.UpgradeCachedIconsAsync(_items)) return;
        GameLocker.Models.LaunchItem.ClearImageCache();
        LayoutTiles();
        UpdateSelection();
    }

    public void Reload()
    {
        // 去别的页面再返回（OnNavigatedTo/添加流程）时保留抽屉焦点：记下当前层级与内层序号，
        // 面板重建（LayoutTiles → RenderDrawerPanel）后原样恢复，否则焦点会掉回磁贴区
        var keepDrawer = _inDrawer;
        var keepPos = _drawerFocusPos;
        var keepEditing = _drawerEditing;
        var keepExpanded = _drawerExpanded;

        _items.Clear();
        foreach (var it in ConfigService.Load()) _items.Add(it);
        _expanded = null;
        _marked.Clear();
        _inDrawer = false;
        _drawerExpanded = false;
        _drawerEditing = false;
        _drawerOwner = null;
        LayoutTiles();
        if (keepDrawer)
        {
            RestoreDrawerFocus(keepPos, keepEditing, keepExpanded);
            UpdateSelection(animate: false);
        }
    }

    // ---- 桌面拖入：快捷方式/程序/网站/文件夹 → 自动识别生成磁贴 ----

    private void OnDragOver(object sender, Microsoft.UI.Xaml.DragEventArgs e)
    {
        var hasFiles = e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems);
        // 文件传输浮层打开时：拖入 = 加入待发送列表，不再创建主页磁贴
        if (_fileTransferOpen)
        {
            e.AcceptedOperation = hasFiles
                ? Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy
                : Windows.ApplicationModel.DataTransfer.DataPackageOperation.None;
            HighlightFileTransferDrop(hasFiles);
            if (e.DragUIOverride != null) e.DragUIOverride.Caption = "释放以加入待发送";
            return;
        }
        // 仅接受文件拖放（从桌面/资源管理器拖入）
        e.AcceptedOperation = hasFiles
            ? Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy
            : Windows.ApplicationModel.DataTransfer.DataPackageOperation.None;
        // 落在抽屉拉手、手牌或展开面板上 → 文件进当前抽屉
        var overDrawer = PointInDrawer(e.GetPosition(TileHost));
        if (overDrawer && _inDrawer && !_drawerExpanded)
            SetDrawerFanHover(IndexAtFanPoint(e.GetPosition(DrawerFanCanvas)));
        else if (_inDrawer && !_drawerExpanded)
            SetDrawerFanHover(-1);
        HighlightDrawerDrop(overDrawer);
        if (e.DragUIOverride != null)
        {
            var name = overDrawer ? CurrentDrawerPage()?.Name : null;
            e.DragUIOverride.Caption = overDrawer && !string.IsNullOrWhiteSpace(name)
                ? $"放入「{name}」" : "添加到 Game Locker";
        }
    }

    private void OnDragLeave(object sender, Microsoft.UI.Xaml.DragEventArgs e)
    {
        if (_fileTransferOpen) { HighlightFileTransferDrop(false); return; }
        HighlightDrawerDrop(false);
        if (_inDrawer && !_drawerExpanded) SetDrawerFanHover(-1);
    }

    /// <summary>文件传输浮层拖动文件时的描边反馈</summary>
    private void HighlightFileTransferDrop(bool on)
    {
        if (on)
        {
            FileTransferPanel.BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x4C, 0xC2, 0xFF));
            FileTransferPanel.BorderThickness = new Thickness(2);
        }
        else
        {
            FileTransferPanel.BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
            FileTransferPanel.BorderThickness = new Thickness(1.2);
        }
        FileTransferDropZone.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(
            (byte)(on ? 0x30 : 0x10), 0x4C, 0xC2, 0xFF));
        FileTransferDropZone.BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(
            (byte)(on ? 0xFF : 0x66), 0x4C, 0xC2, 0xFF));
        FileTransferDropText.Text = on ? "释放以加入待发送" : (_ftDropped.Count == 0 ? "将文件拖到这里" : "继续拖入文件");
    }

    private async void OnDrop(object sender, Microsoft.UI.Xaml.DragEventArgs e)
    {
        if (!e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        if (items.Count == 0) return;

        // 文件传输浮层打开时：拖入的文件直接加入待发送列表
        if (_fileTransferOpen)
        {
            HighlightFileTransferDrop(false);
            await AddDroppedFilesAsync(items
                .Where(x => x.IsOfType(Windows.Storage.StorageItemTypes.File))
                .Select(x => x.Path));
            return;
        }

        // 落点在抽屉拉手、手牌或展开面板上：条目放进当前/悬停卡牌；否则照旧进主页当前页
        var overDrawer = PointInDrawer(e.GetPosition(TileHost));
        var dropIndex = _drawerIndex;
        if (overDrawer && _inDrawer && !_drawerExpanded)
        {
            var hovered = IndexAtFanPoint(e.GetPosition(DrawerFanCanvas));
            if (hovered >= 0) dropIndex = hovered;
            SetDrawerFanHover(-1);
        }
        HighlightDrawerDrop(false);

        var added = 0;
        var skipped = 0;
        var sourcePage = _page;
        var list = ConfigService.Load();
        var drawerPage = overDrawer && DrawerService.FindDrawer(list)?.Drawers is { Count: > 0 } ds
            ? ds[Math.Clamp(dropIndex, 0, ds.Count - 1)]
            : null;
        foreach (var storage in items)
        {
            var path = storage.Path;
            if (string.IsNullOrEmpty(path)) continue;
            var it = DropImportService.FromDroppedPath(path);
            if (it == null) { skipped++; continue; }
            // 去重：Target 已存在（顶层、组内成员或抽屉内）则跳过
            if (DrawerService.Anywhere(list, x => x.Target == it.Target) ||
                list.Any(x => x.Kind == LaunchKind.Group && x.Members.Any(m => m.Target == it.Target)))
            { skipped++; continue; }
            if (it.Kind != LaunchKind.Url)
                it.IconFile = await IconExtractService.ExtractAsync(it.Target);
            if (drawerPage is not null) drawerPage.Items.Add(it);           // 放进抽屉，不占主页位置
            else
            {
                it.PageIndex = sourcePage;
                list.Add(it);
            }
            added++;
        }
        if (added > 0) ConfigService.Save(list);

        Reload();
        if (drawerPage is not null && added > 0)
            ShowToast($"已放入「{drawerPage.Name}」{added} 个" + (skipped > 0 ? $" · 跳过 {skipped} 个" : ""));
        else ShowDropToast(added, skipped);
    }

    /// <summary>提示条语义：决定图标徽章与强调色</summary>
    private enum ToastKind { Success, Warning }

    /// <summary>临时提示条：在磁贴画布底部展示关闭反馈、删除反馈、拖入结果等消息。
    /// 成功用对勾，警告用感叹号；层级最高，可覆盖卡片。
    /// 首次出现时淡入 + 自下方归位。progress 非空表示这是一条联网下载进度：文案下方显示细进度条，
    /// 且只要还有进度上报就不自动收起。</summary>
    private Microsoft.UI.Xaml.DispatcherTimer? _dropToastTimer;
    private Storyboard? _toastIn;
    private bool _toastWarning;

    /// <summary>底栏触发的组件动作：提示改走桌面悬浮 toast，不再用启动器内部的底部提示条。</summary>
    private static long _dockActionUntilTicks;

    public static void BeginDockAction() =>
        Interlocked.Exchange(ref _dockActionUntilTicks, DateTime.UtcNow.AddSeconds(180).Ticks);

    private static bool DockActionActive =>
        Interlocked.Read(ref _dockActionUntilTicks) > DateTime.UtcNow.Ticks;

    private void ShowToast(string text, ToastKind kind = ToastKind.Success, double? progress = null, UiSoundKind? sound = null)
    {
        var warn = kind == ToastKind.Warning;
        if (DockActionActive)
        {
            // 底栏组件触发的提示直接弹在桌面，启动器隐藏时也看得见
            FloatingToastService.Show(text, warning: warn);
            return;
        }
        // 正常关闭仍可显示警告色，但使用开关成功音；真正失败才播放错误音。
        if (SettingsService.Current.UiSoundEnabled && (sound ?? (warn ? UiSoundKind.Error : null)) is { } cue)
            UiSound.Play(cue);
        _toastWarning = warn;
        MoveHintIcon.Glyph = warn ? "\uE7BA" : "\uE73E"; // 感叹号 / 对勾
        ApplyHomeToastAccent(LauncherAppearance.HomeHints(SettingsService.Current));
        MoveHintText.Text = text;
        // 窄侧边栏下不撑破窗口：提示文本宽度跟随可用宽度，最多两行
        var toastWidth = ActualWidth > 0 ? Math.Max(160, ActualWidth - 84) : 500;
        MoveHintText.MaxWidth = Math.Min(500, toastWidth);

        // 下载进度 → 细进度条（0..1 折算成 0..100）；下载结束/失败的报告不带进度，条随即收起
        if (progress is { } p)
        {
            MoveHintProgress.Value = Math.Clamp(p, 0, 1) * 100;
            MoveHintProgress.Visibility = Visibility.Visible;
        }
        else
        {
            MoveHintProgress.Visibility = Visibility.Collapsed;
        }

        if (MoveHintBar.Visibility != Visibility.Visible)
        {
            HideHomePageNavigation(showAfterToast: HomePageNavigation.Visibility == Visibility.Visible);
            MoveHintBar.Visibility = Visibility.Visible;
            PlayToastIn();
        }
        if (_dropToastTimer == null)
        {
            _dropToastTimer = new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(3200) };
            _dropToastTimer.Tick += (_, _) =>
            {
                _dropToastTimer!.Stop();
                MoveHintBar.Visibility = Visibility.Collapsed;
                if (_homePageNavigationPending)
                {
                    _homePageNavigationPending = false;
                    ShowHomePageNavigation();
                }
            };
        }
        // 下载中每条进度都会重置计时器（正常下载不会中途消失），卡住超过 6 秒才收起
        _dropToastTimer.Interval = TimeSpan.FromMilliseconds(progress is null ? 3200 : 6000);
        _dropToastTimer.Stop();
        _dropToastTimer.Start();
    }

    /// <summary>提示条入场：淡入 + 自下方 10px 上移归位</summary>
    private void PlayToastIn()
    {
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(150) };
        Storyboard.SetTarget(fade, MoveHintBar);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var slide = new DoubleAnimation
        {
            From = 10, To = 0, Duration = TimeSpan.FromMilliseconds(220),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(slide, MoveHintSlide);
        Storyboard.SetTargetProperty(slide, "Y");
        var sb = new Storyboard();
        sb.Children.Add(fade);
        sb.Children.Add(slide);
        _toastIn?.Stop();
        _toastIn = sb;
        sb.Begin();
    }

    private void ShowDropToast(int added, int skipped)
    {
        if (added == 0)
        {
            ShowToast(skipped > 0 ? "已存在或不支持，未添加" : "未识别到可添加项", ToastKind.Warning);
            return;
        }
        ShowToast(skipped > 0 ? $"已添加 {added} 个（跳过 {skipped} 个）" : $"已添加 {added} 个磁贴");
    }

    /// <summary>
    /// 处理手柄按键。返回 true = 已消费（MainWindow 跳过默认路由）。
    /// </summary>
    public bool HandleGamepad(GamepadButtons buttons)
    {
        if (buttons != 0) Mascot.ReportActivity();

        // A/B 的操作反馈音由 MainWindow 的全局音效统一播放（所有页面共用），这里不再重复播放

        // 添加方式选择遮罩 / 抽屉改名遮罩 / 卸载确认遮罩 / 电源菜单 / 文件传输浮层 打开：按键优先交给遮罩
        if (_choiceOpen) return HandleChoice(buttons);
        if (_renaming) return HandleRename(buttons);
        if (_uninstallConfirmOpen) return HandleUninstallConfirm(buttons);
        if (_powerOpen) return HandlePower(buttons);
        if (_perfOpen) return HandlePerformance(buttons);
        if (_sysOptOpen) return HandleSystemOptimizer(buttons);
        if (_dlOpen) return HandleDownloadMode(buttons);
        if (_wallpaperOpen) return HandleWallpaper(buttons);
        if (_fileTransferOpen) return HandleFileTransfer(buttons);

        // 模态抽屉面板打开时：按键独占交给抽屉处理（LT/RT 切抽屉、LB/RB 给小组件、B/RS↓ 一键关闭）
        if (_inDrawer) return HandleDrawerGamepad(buttons);

        if (!_moving && buttons.HasFlag(GamepadButtons.Y) && PerformanceItemInFocus() is not null)
        {
            OpenPerformanceMenu();
            return true;
        }

        // LT/RT：左右循环切换主页（副页），带滑动动画；本身不参与其它语义
        if (buttons.HasFlag(GamepadButtons.LeftTrigger)) { SwitchPage(-1); return true; }
        if (buttons.HasFlag(GamepadButtons.RightTrigger)) { SwitchPage(1); return true; }

        // 右摇杆↑/↓：抽屉开启时上推由 GamepadService 短推（~150ms）统一呼出，这里消费避免穿透
        if (SettingsService.Current.DrawerEnabled)
        {
            if (buttons.HasFlag(GamepadButtons.RightStickUp)) return true;
            if (buttons.HasFlag(GamepadButtons.RightStickDown)) return true;
        }

        // 右摇杆←/→：系统小组件在焦点内时循环切换面板项（设置/我的电脑/资源管理器/音量/亮度/WiFi/蓝牙）；
        // 性能控制磁贴在焦点内时在已开启的快捷项之间切换（电源模式 ⇄ 全局锁帧）；编辑模式不响应
        if (!_moving && (buttons.HasFlag(GamepadButtons.RightStickLeft) || buttons.HasFlag(GamepadButtons.RightStickRight)))
        {
            var stickDir = buttons.HasFlag(GamepadButtons.RightStickRight) ? 1 : -1;
            if (SystemItemInFocus() is { } sysItem)
            {
                CycleSystemPanel(sysItem, stickDir);
                return true;
            }
            if (TryCyclePerformanceQuick(stickDir)) return true;
        }

        if (_moving)
        {
            if (buttons.HasFlag(GamepadButtons.DPadUp)) { if (_grabbed is not null) SwapInDirection(0, -1); else MoveSelection(0, -1); return true; }
            if (buttons.HasFlag(GamepadButtons.DPadDown)) { if (_grabbed is not null) SwapInDirection(0, 1); else MoveSelection(0, 1); return true; }
            if (buttons.HasFlag(GamepadButtons.DPadLeft)) { if (_grabbed is not null) SwapInDirection(-1, 0); else MoveSelection(-1, 0); return true; }
            if (buttons.HasFlag(GamepadButtons.DPadRight)) { if (_grabbed is not null) SwapInDirection(1, 0); else MoveSelection(1, 0); return true; }
            if (buttons.HasFlag(GamepadButtons.X)) { ToggleMark(); return true; }
            if (buttons.HasFlag(GamepadButtons.Menu) && HomeViewportLocked && _addTile is null)
            {
                OpenAddFromEdit();
                return true;
            }
            if (buttons.HasFlag(GamepadButtons.Y)) { DeleteSelected(); return true; }
            if (buttons.HasFlag(GamepadButtons.A))
            {
                // 选中"添加磁贴"（追加在显示序列之外的末位）：弹出添加方式选择
                if (_addTile is not null && _selected == _display.Count) { OpenAddFromEdit(); return true; }
                // 已标记 ≥2：组合为组；否则 A = 抓取/放下当前磁贴
                if (_marked.Count >= 2) { CreateGroupFromMarked(); return true; }
                ToggleGrab();
                return true;
            }
            if (buttons.HasFlag(GamepadButtons.LeftThumb) || buttons.HasFlag(GamepadButtons.B))
            {
                EndMove();
                return true;
            }
            return false;
        }

        if (buttons.HasFlag(GamepadButtons.DPadUp)) { MoveSelection(0, -1); return true; }
        // 主页最底行按 ↓ 停留在边界，不再误入抽屉（抽屉统一由右摇杆上推短推呼出）
        if (buttons.HasFlag(GamepadButtons.DPadDown)) { MoveSelection(0, 1); return true; }
        if (buttons.HasFlag(GamepadButtons.DPadLeft)) { MoveSelection(-1, 0); return true; }
        if (buttons.HasFlag(GamepadButtons.DPadRight)) { MoveSelection(1, 0); return true; }
        if (buttons.HasFlag(GamepadButtons.A)) { ActivateSelected(); return true; }
        // 常规模式 Y：主页主设置磁贴=打开控制页；其余磁贴保留各自次要动作（注入/同步/关闭等）。
        if (buttons.HasFlag(GamepadButtons.Y))
        {
            if (_selected >= 0 && _selected < _display.Count)
            {
                var item = _display[_selected].item;
                if (item is { Kind: LaunchKind.Widget, WidgetKind: WidgetKind.Settings, SubPageSettings: false })
                    App.Main?.OpenGamepadHelp();
                else
                    HandleItemY(item);
            }
            return true;
        }
        // 普通模式不响应其他键（防误删）：仅 L3 编辑/移动模式内 Y=删除
        if (buttons.HasFlag(GamepadButtons.LeftShoulder))
        {
            // 选中性能控制（电源模式查看项）：LB=上一档；选中系统小组件：LB=调整（音量/亮度减小）；
            // 选中音乐小组件：LB=上一曲；选中图片组：LB=上一张；否则翻页
            if (TryAdjustPerformancePower(-1)) return true;
            if (TryAdjustSystem(-1)) return true;
            if (IsMusicSelected()) { SystemMediaService.Prev(); return true; }
            if (IsPhotoSelected()) { SlideshowService.Skip(SelectedFolder(), -1); return true; }
            PageScroll(false); return true;
        }
        if (buttons.HasFlag(GamepadButtons.RightShoulder))
        {
            if (TryAdjustPerformancePower(1)) return true;
            if (TryAdjustSystem(1)) return true;
            if (IsMusicSelected()) { SystemMediaService.Next(); return true; }
            if (IsPhotoSelected()) { SlideshowService.Skip(SelectedFolder(), 1); return true; }
            PageScroll(true); return true;
        }
        if (buttons.HasFlag(GamepadButtons.LeftThumb))
        {
            EnterEditMode();
            return true;
        }
        return false;
    }

    /// <summary>L3 与长按设置共用入口，重排磁贴并启用编辑操作。</summary>
    private void EnterEditMode()
    {
        if (_moving) return;
        _moving = true;
        Mascot.SetPageActive(false);
        HideHomeGamepadHelp();
        // 若抽屉处于打开态，进入主页编辑前先收起
        if (_inDrawer) CloseDrawer(animate: false);
        LayoutTiles(scrollToSelection: false);
        ApplyEditHeader(animate: true);
        // L3 / 长按设置进入编辑模式：底部弹一条提示，避免"进了编辑模式但没察觉"
        ShowToast("已进入编辑模式", ToastKind.Success, sound: UiSoundKind.Select);
    }

    private void EndMove()
    {
        _moving = false;
        _marked.Clear();
        _grabbed = null;
        _dragItem = null;
        _dragTile = null;
        _dragMoved = false;
        _dragOverTrash = false;
        _dragOverDrawer = false;
        RefreshSettingsBadge();
        // 选中项若停在"添加磁贴"（显示序列之外的末位），退出后回落到最后一个真实磁贴
        if (_selected >= _display.Count) _selected = Math.Max(0, _display.Count - 1);
        LayoutTiles(scrollToSelection: false);
        ApplyEditHeader(animate: true);
        // 退出编辑（L3/B、点设置磁贴、组合兜底）同一出口：底部弹提示
        ShowToast("已退出编辑模式", ToastKind.Success, sound: UiSoundKind.Select);
    }

    /// <summary>移动模式 A 键：抓取当前磁贴（此后方向键=移动它）/ 再按放下</summary>
    private void ToggleGrab()
    {
        if (_selected < 0 || _selected >= _display.Count) return;
        var (item, group) = _display[_selected];
        if (_grabbed is not null)
        {
            _grabbed = null;
        }
        else
        {
            if (group is not null || item.Kind == LaunchKind.Group) return; // 组成员/组本体不可抓取
            _grabbed = item;
        }
        RefreshSettingsBadge();
        UpdateSelection(scrollToSelection: false, animate: false);
    }

    /// <summary>A 键：组磁贴展开/收起，成员/顶层磁贴启动</summary>
    private void ActivateSelected() => ActivateAt(_selected);

    // ---- 布局 ----

    private static (int Cols, int Rows) CellsOf(TileSize size) => Packing.CellsOf(size);

    /// <summary>
    /// 磁贴可视宽度：按页面根宽度扣除 ScrollViewer 的左右内边距。
    /// 不用 ViewportWidth / TileHost.ActualWidth —— 窗口尺寸变化或内容超宽时它们会给出滞后/偏大的值，
    /// 导致列数多算一列，磁贴整体右移、最右列被窗口边缘裁掉。
    /// </summary>
    private double TileAvailWidth()
    {
        var root = Content as FrameworkElement;
        var total = root is { ActualWidth: > 0 } ? root.ActualWidth : TileScroll.ActualWidth;
        var pad = TileScroll.Padding.Left + TileScroll.Padding.Right;
        return Math.Max(0, total - pad);
    }

    /// <summary>按视口容量分页，然后绘制当前页中的磁贴。</summary>
    private void LayoutTiles(bool scrollToSelection = true, LaunchItem? follow = null)
    {
        ApplyHomeViewportMode();
        if (_imagesReleased)
        {
            _layoutPendingWhileHidden = true;
            return;
        }
        if (!TryMeasureHomeGrid(out var availW, out var grid)) return;
        var page = BuildHomePage(grid, follow);
        _layoutGrid = grid;

        if (_lpTile is { } pressed && _tiles.Contains(pressed)) CancelLongPress();
        if (_selectionHalo is not null && (_selectionHaloHost is null || ReferenceEquals(_selectionHaloHost, TileHost)))
        {
            _selectionHalo.DataContext = null;
            _selectionHaloHost = null;
        }
        TileHost.Children.Clear();
        _placedTiles.Clear();
        _tiles.Clear();
        _appRunDotTargets.Clear();
        _musicRefs.Clear();
        _photoRefs.Clear();
        _weatherRefs.Clear();
        _remapRefs.Clear();
        _fgRefs.Clear();
        _sysRefs.Clear();
        _sysTimer.Stop();
        _perfRefs.Clear();
        _monRefs.Clear();
        _dlRefs.Clear();
        _lossRefs.Clear();
        _proxyRefs.Clear();
        _translateRefs.Clear();
        _wallpaperRefs.Clear();
        _sysOptRefs.Clear();
        // 磁贴重建：旧的徽章引用失效
        _settingsTile = null;
        _badge = SettingsBadge.None;
        _badgeIcon = null;
        _badgeOrigGlyph = null;
        _addTile = null;
        // 抽屉区域引用由 RenderDrawerPanel 重建

        int maxRow = -1;
        int maxCol = -1;

        for (var i = 0; i < page.Tiles.Count; i++)
        {
            var (item, group, col, row, w, h) = page.Tiles[i];
            maxRow = Math.Max(maxRow, row + h - 1);
            maxCol = Math.Max(maxCol, col + w - 1);
            var tile = CreateTile(item, group, i, w, h, grid);
            tile.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            if (item.Kind == LaunchKind.App)
                _appRunDotTargets.Add((tile, item));
            if (SettingsService.Current.EffectiveTileTheme == TileTheme.Cyberpunk && !item.HasCover &&
                !(item.Kind == LaunchKind.Widget && item.WidgetKind is WidgetKind.Photos or WidgetKind.Wallpaper))
                GameThemeVisuals.StyleCyberHomeTile(tile, TileStyle.AccentFor(item), w, h);
            // 磁贴里的按钮只做点击：不参与系统焦点，避免多画出第二个焦点框
            TileStyle.DisableInteractiveFocus(tile);
            _placedTiles.Add((tile, col, row));
            TileHost.Children.Add(tile);
            _tiles.Add(tile);
        }

        // 添加格只找真实磁贴已占用的列；必要时增加一行，不能改变整组水平基准。
        // 只并入 _tiles（可手柄选中）而不进 _display——因此不参与标记/拖拽/删除，所有索引比对处均以 _display.Count 收口。
        if (_moving)
        {
            var occupied = new HashSet<(int, int)>();
            foreach (var entry in page.Tiles)
                for (var row = entry.Row; row < entry.Row + entry.Height; row++)
                    for (var col = entry.Column; col < entry.Column + entry.Width; col++)
                        occupied.Add((col, row));
            var addCols = HomeViewportLocked ? grid.Columns : Math.Max(1, maxCol + 1);
            var addRows = HomeViewportLocked ? grid.Rows : maxRow + 2;
            if (Packing.TryPlace(occupied, addCols, addRows, 1, 1, out var add))
            {
                maxRow = Math.Max(maxRow, add.Row);

                _addTile = CreateAddTile(grid.Scale);
                TileStyle.DisableInteractiveFocus(_addTile);
                _addTile.Tapped += (_, e) =>
                {
                    e.Handled = true;
                    _selected = _display.Count;
                    UpdateSelection();
                    OpenAddFromEdit();
                };
                _placedTiles.Add((_addTile, add.Column, add.Row));
                TileHost.Children.Add(_addTile);
                _tiles.Add(_addTile);
            }
        }

        if (_moving && _addTile is null && _display.Count > 0)
            _selected = Math.Min(_selected, _display.Count - 1);
        HomeAddWhenFull.Visibility = _moving && HomeViewportLocked && _addTile is null
            ? Visibility.Visible : Visibility.Collapsed;

        PositionPlacedHomeTiles(availW, grid);

        // 清掉上次切页动画可能残留的横向位移：动画被打断（切页途中呼出/隐藏启动器）时
        // PageSlide.X 会停在非零值，导致整块磁贴偏移、最右列被窗口边缘遮住。
        // 切页动画进行中时保持由 SwitchPage 接管，避免重建瞬间闪回 X=0 / Opacity=1。
        if (!_pageAnimating)
        {
            PageSlide.X = 0;
            TileScroll.Opacity = 1;
        }

        TileHost.Height = Math.Max(0, _tileTopInset * 2 + ((maxRow + 1) * (Unit + grid.Gap) - grid.Gap) * grid.Scale);
        PositionMascot();

        // 回收已移除小组件的轮播状态，避免后台继续扫描目录/补下载
        SyncWidgetServices();

        // 主页下方固定抽屉区域：按面板实际宽度重排（内容随宽度换行、高度随内容增长）
        RenderDrawerPanel();
        SyncMediaConsumers();
        if (_pageWorkActive && _weatherRefs.Count > 0) WeatherService.EnsureFresh();

        // 磁贴是每次重排新建的 Border，CreateTile 只画默认/标记/抓取描边；
        // 选中框由 UpdateSelection 叠加。呼出显示、组展开/收起、返回主页等都会触发
        // SizeChanged→LayoutTiles 重建磁贴，若不在此重绘选中框，手柄选中框就会丢失。
        UpdateSelection(scrollToSelection, animate: false);
        RefreshSettingsBadge();
        RefreshAppRunningDotsAsync(force: true);
    }

    private void SyncMediaConsumers()
    {
        if (!_pageWorkActive) return;
        if (_musicRefs.Count > 0 || MascotLayer.Visibility == Visibility.Visible)
            _ = SystemMediaService.InitAsync(includeTrackDetails: _musicRefs.Count > 0);
        else
            SystemMediaService.Pause();
    }

    private void OnMascotTileViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        PositionMascot();
        SyncMediaConsumers();
    }

    internal bool IsMascotPointerCaptured => Mascot.IsPointerCaptured;
    internal bool IsEditing => _moving;

    private void PositionMascot()
    {
        if (MascotLayer is null) return;
        // 黑板移除后猫娘不再飞到黑板旁：主页与编辑态都在原位
        PositionHomeMascot();
    }

    private void OnMascotWardrobeRequested()
    {
        App.Main?.NavigateSettings(typeof(MascotWardrobePage));
    }

    private void OnMascotAppearanceChanged()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            PositionMascot();
            UpdateHomeHintLayout();
        });
    }

    private void PositionHomeMascot()
    {
        if (_placedTiles.Count == 0 || _pageAnimating)
        {
            Mascot.CancelMovement();
            MascotLayer.Visibility = Visibility.Collapsed;
            return;
        }

        var (tile, _, _) = _placedTiles[0];
        double tileTop = Canvas.GetTop(tile) - TileScroll.VerticalOffset;
        if (!double.IsFinite(tileTop)) return;

        // Ignore small offset changes near the top while the layout/scroll position settles.
        double hideDepth = MascotLayer.Visibility == Visibility.Visible ? 4 : 1;
        if (tile == _addTile || tileTop < -hideDepth)
        {
            Mascot.CancelMovement();
            MascotLayer.Visibility = Visibility.Collapsed;
            return;
        }

        var anchor = TileHost.TransformToVisual(MascotTrack)
            .TransformPoint(new Windows.Foundation.Point(Canvas.GetLeft(tile), Canvas.GetTop(tile)));
        if (!double.IsFinite(anchor.X) || !double.IsFinite(anchor.Y)) return;

        // 顶部留白收紧时按首行磁贴上沿可用高度等比微调看板娘尺寸，避免猫耳尖在呼吸/跳跃时被顶缘裁切
        double size = Controls.PixelMascot.BaseDipSize;
        if (anchor.Y > 0)
        {
            double fitSize = Math.Floor((anchor.Y - 4) / Controls.PixelMascot.SeatLineRatio);
            size = Math.Clamp(fitSize, 72, Controls.PixelMascot.BaseDipSize);
        }
        if (Math.Abs(MascotLayer.Width - size) > 0.5)
        {
            MascotLayer.Width = size;
            MascotLayer.Height = size;
            Mascot.Width = size;
            Mascot.Height = size;
        }

        // 坐姿基线（约 74.5% 高度）紧贴第一块磁贴上沿，双腿自然垂落在磁贴前方
        double seatLine = size * Controls.PixelMascot.SeatLineRatio;
        double left = anchor.X + (Math.Min(tile.Width, 108) - size) / 2;
        double top = anchor.Y - seatLine;
        MascotLayer.Margin = new Thickness(Math.Max(0, Math.Round(left)), Math.Round(top), 0, 0);
        _firstTileEdgeY = anchor.Y;
        Mascot.SetDragBounds(MascotLayer.Margin.Left, MascotTrack.ActualWidth);
        MascotLayer.Visibility = Visibility.Visible;
        UpdateMascotDuck(); // 猫娘挪了位置，重新判断有没有被提示条压住
    }

    private void OnMascotBoardArranged(object? sender, object e)
    {
        TileHost.LayoutUpdated -= OnMascotBoardArranged;
        PositionMascot();
    }

    /// <summary>按当前所有磁贴（含未展开的组和其他页）回收轮播服务里已失效的状态，
    /// 删除小组件后不再扫描/下载/轮播；仍在配置里的不回收，避免组展开或翻页时重新扫描</summary>
    private void SyncWidgetServices()
    {
        var folders = new List<string>();
        var wallpapers = new List<LaunchItem>();
        var hasTranslate = false;
        Collect(_items);

        void Collect(IEnumerable<LaunchItem> list)
        {
            foreach (var item in list)
            {
                if (DrawerService.IsDrawer(item))
                {
                    if (item.Drawers is { } pages)
                        foreach (var page in pages) Collect(page.Items);
                    continue;
                }
                if (item.Kind == LaunchKind.Group)
                {
                    Collect(item.Members);
                    continue;
                }
                if (item.Kind != LaunchKind.Widget) continue;
                if (item.WidgetKind == WidgetKind.Photos)
                {
                    if (!string.IsNullOrWhiteSpace(item.WidgetFolder)) folders.Add(item.WidgetFolder);
                }
                else if (item.WidgetKind == WidgetKind.Wallpaper)
                {
                    wallpapers.Add(item);
                }
                else if (item.WidgetKind == WidgetKind.ScreenTranslate)
                {
                    hasTranslate = true;
                }
            }
        }

        SlideshowService.Retain(folders);
        WallpaperService.Retain(wallpapers);
        // 屏幕翻译挂件被删掉后停止实时翻译与悬浮字幕，避免后台继续截屏/OCR
        if (!hasTranslate && ScreenTranslateService.IsRunning) ScreenTranslateService.Stop();
    }

    /// <summary>按当前状态刷新设置磁贴徽章：拖拽悬停=垃圾桶；选中≥2=加号（点击组合）；否则恢复原图标</summary>
    private void RefreshSettingsBadge()
    {
        var want = SettingsBadge.None;
        if (_moving && _settingsTile is not null)
            want = _dragOverTrash ? SettingsBadge.Trash
                   : _marked.Count >= 2 ? SettingsBadge.Plus
                   : SettingsBadge.None;
        RefreshHomeHints(force: true);
        if (_badge == want) return;
        if (_badgeIcon is not null && _badgeOrigGlyph is not null) _badgeIcon.Glyph = _badgeOrigGlyph;
        _badgeIcon = null;
        _badgeOrigGlyph = null;
        _badge = want;
        if (_settingsTile is null) return;
        if (want == SettingsBadge.None)
        {
            MechaConsole.SetTileOutline(_settingsTile, TileStyle.HomeIdleBorderColor, 1);
            UpdateSelection(scrollToSelection: false); // 只恢复选中描边，不移动视口。
            return;
        }
        MechaConsole.SetTileOutline(_settingsTile, want == SettingsBadge.Trash
            ? Windows.UI.Color.FromArgb(0xFF, 0xE8, 0x50, 0x4A)
            : Windows.UI.Color.FromArgb(0xFF, 0x3F, 0xC0, 0x5B), 3);
        _badgeIcon = FindIcon(_settingsTile);
        if (_badgeIcon is not null)
        {
            _badgeOrigGlyph = _badgeIcon.Glyph;
            _badgeIcon.Glyph = want == SettingsBadge.Trash ? "\uE74D" : "\uE710"; // 删除 / 加号（E710 与设置齿轮 E713 同系列线条风格）
        }
    }

    private static bool Fits(HashSet<(int, int)> occ, int c, int r, int w, int h)
        => Packing.Fits(occ, c, r, w, h);

    /// <summary>创建单个磁贴（强调色底 + 图标 + 名称，Win10 磁贴风格；group 非空表示组展开成员）</summary>
    private Border CreateTile(LaunchItem item, LaunchItem? group, int index, int cellsW, int cellsH, HomeTileGrid grid)
    {
        double width = (cellsW * Unit + (cellsW - 1) * grid.Gap) * grid.Scale;
        double height = (cellsH * Unit + (cellsH - 1) * grid.Gap) * grid.Scale;

        // 无颜色磁贴判定与配色（与小组件页共用同一套样式）
        var noColor = TileStyle.IsNoColor(item);
        var accent = TileStyle.AccentFor(item);

        // 音乐小组件磁贴：外壳样式与普通磁贴一致，内容显示播放状态与控制按钮
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Music)
        {
            var (musicTile, refs) = TileStyle.BuildMusicTile(
                item, width, height, accent, noColor,
                SystemMediaService.Prev, SystemMediaService.TogglePlay, SystemMediaService.Next);
            musicTile.Tag = index;
            _musicRefs[refs] = index;
            musicTile.Tapped += (_, e) =>
            {
                if (!IsTileButtonSource(e.OriginalSource, musicTile))
                    OnTileTapped(index, () => ActivateAt(index));
            };
            musicTile.DoubleTapped += (_, e) =>
            {
                if (!IsTileButtonSource(e.OriginalSource, musicTile)) HandleDoubleTap(index);
            };
            AttachEditGestures(musicTile, item, group, index, false);
            return musicTile;
        }

        // 图片组小组件磁贴：铺满轮播图片；未定向/无图时显示占位提示
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Photos)
        {
            var folder = item.WidgetFolder ?? "";
            SlideshowService.Register(folder, SlideshowService.IntervalOf(item.SlideshowSpeed));
            var img = SlideshowService.CurrentImage(folder);
            var placeholder = string.IsNullOrEmpty(folder) ? "图片组\n按 R3 选择图片文件夹"
                : !Directory.Exists(folder) ? "图片文件夹不存在\n按 R3 重新选择"
                : !SlideshowService.IsScanned(folder) ? "正在扫描图片…"
                : "文件夹中没有图片";
            var (photoTile, refs) = TileStyle.BuildPhotoTile(item, width, height, img, placeholder);
            photoTile.Tag = index;
            _photoRefs[refs] = (index, folder, item);
            photoTile.Tapped += (_, _) => OnTileTapped(index, () => SlideshowService.Skip(folder, 1));
            photoTile.DoubleTapped += (_, _) => HandleDoubleTap(index);
            AttachEditGestures(photoTile, item, group, index, false);
            return photoTile;
        }

        // 壁纸小组件磁贴：铺满当前轮播壁纸；A/点击 = 弹窗询问设为桌面还是锁屏壁纸
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Wallpaper)
        {
            WallpaperService.Register(item);
            var (wallpaperTile, wallpaperRefs) = TileStyle.BuildWallpaperTile(
                width, height, WallpaperService.CurrentImage(item), WallpaperService.Placeholder(item));
            wallpaperRefs.InfoText.Text = WallpaperService.InfoOf(item);
            wallpaperTile.Tag = index;
            _wallpaperRefs[wallpaperRefs] = index;
            wallpaperTile.Tapped += (_, _) => OnTileTapped(index, () => OpenWallpaperMenu(item));
            wallpaperTile.DoubleTapped += (_, _) => HandleDoubleTap(index);
            AttachEditGestures(wallpaperTile, item, group, index, false);
            return wallpaperTile;
        }

        // 天气小组件磁贴：显示当前位置当天天气，A 键/点击 = 刷新（只改文字不重建磁贴）
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Weather)
        {
            var (weatherTile, weatherRefs) = TileStyle.BuildWeatherTile(item, width, height, accent, noColor);
            weatherTile.Tag = index;
            _weatherRefs[weatherRefs] = index;
            weatherTile.Tapped += (_, _) => OnTileTapped(index, WeatherService.Refresh);
            weatherTile.DoubleTapped += (_, _) => HandleDoubleTap(index);
            AttachEditGestures(weatherTile, item, group, index, false);
            TileStyle.FillWeatherTile(weatherRefs); // 建好即显示当前数据（无需等一次刷新）
            return weatherTile;
        }

        // 映射小组件磁贴：显示已映射的按键，A 键/点击 = 触发（键盘键对外发送 / 手柄键内部派发）
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Mapping)
        {
            var mappingTile = TileStyle.BuildMappingTile(item, width, height, accent, noColor);
            mappingTile.Tag = index;
            mappingTile.Tapped += (_, _) => OnTileTapped(index, () => ActivateAt(index));
            mappingTile.DoubleTapped += (_, _) => HandleDoubleTap(index);
            AttachEditGestures(mappingTile, item, group, index, false);
            return mappingTile;
        }

        // 修改器小组件磁贴：A 键/点击 = 按当前游戏进程自动下载并打开最新修改器
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Trainer)
        {
            var trainerTile = TileStyle.BuildTrainerTile(item, width, height, accent, noColor);
            trainerTile.Tag = index;
            trainerTile.Tapped += (_, _) => OnTileTapped(index, () => ActivateAt(index));
            trainerTile.DoubleTapped += (_, _) => HandleDoubleTap(index);
            AttachEditGestures(trainerTile, item, group, index, false);
            return trainerTile;
        }

        // 游戏存档小组件磁贴：A 键/点击 = 备份当前正在玩的游戏的存档
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Backup)
        {
            var backupTile = TileStyle.BuildBackupTile(item, width, height, accent, noColor);
            backupTile.Tag = index;
            backupTile.Tapped += (_, _) => OnTileTapped(index, () => ActivateAt(index));
            backupTile.DoubleTapped += (_, _) => HandleDoubleTap(index);
            AttachEditGestures(backupTile, item, group, index, false);
            return backupTile;
        }

        // 手柄映射小组件磁贴：显示开关状态，A 键/点击 = 开/关映射，长按 = 关闭映射
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.GamepadMap)
        {
            var (remapTile, remapRefs) = TileStyle.BuildGamepadMapTile(item, width, height, accent, noColor);
            remapTile.Tag = index;
            _remapRefs[remapRefs] = (index, item);
            remapTile.Tapped += (_, _) => OnTileTapped(index, () => ActivateAt(index));
            remapTile.DoubleTapped += (_, _) => HandleDoubleTap(index);
            AttachEditGestures(remapTile, item, group, index, false);
            TileStyle.FillGamepadMapState(remapRefs, item); // 建好即显示当前开关状态
            return remapTile;
        }

        // OptiScaler 小组件磁贴：A 键/点击 = 检测当前游戏适配性并询问是否注入
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.OptiScaler)
        {
            var optiTile = TileStyle.BuildOptiScalerTile(item, width, height, accent, noColor);
            optiTile.Tag = index;
            optiTile.Tapped += (_, _) => OnTileTapped(index, () => ActivateAt(index));
            optiTile.DoubleTapped += (_, _) => HandleDoubleTap(index);
            AttachEditGestures(optiTile, item, group, index, false);
            return optiTile;
        }

        // 前台应用监测小组件磁贴：实时显示当前前台应用，A 键/点击 = 冻结/解冻，Y 键/长按 = 结束进程
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Foreground)
        {
            var (fgTile, fgRefs) = TileStyle.BuildForegroundTile(item, width, height, accent, noColor);
            fgTile.Tag = index;
            _fgRefs[fgRefs] = index;
            fgTile.Tapped += (_, _) => OnTileTapped(index, () => ActivateAt(index));
            fgTile.DoubleTapped += (_, _) => HandleDoubleTap(index);
            AttachEditGestures(fgTile, item, group, index, false);
            TileStyle.FillForegroundTile(fgRefs); // 建好即显示当前前台应用
            return fgTile;
        }

        // 系统小组件磁贴：一个磁贴收纳系统入口与开关，右摇杆←→切换，A=打开/开关，LB/RB=调整
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.System)
        {
            var (sysTile, sysRefs) = TileStyle.BuildSystemTile(item, width, height, accent, noColor);
            sysTile.Tag = index;
            RegisterSystemTile(sysRefs, item);
            sysTile.Tapped += (_, _) => OnTileTapped(index, () => ActivateAt(index));
            sysTile.DoubleTapped += (_, _) => HandleDoubleTap(index);
            AttachEditGestures(sysTile, item, group, index, false);
            TileStyle.FillSystemTile(sysRefs, item); // 建好即显示当前面板项
            return sysTile;
        }

        // 性能控制小组件磁贴：右摇杆←→切换查看档位/CPU 功耗/CPU 温度/GPU 温度，A=打开性能调节弹窗
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Performance)
        {
            var (perfTile, perfRefs) = TileStyle.BuildPerformanceTile(item, width, height, accent, noColor);
            perfTile.Tag = index;
            _perfRefs[perfRefs] = item;
            perfTile.Tapped += (_, _) => OnTileTapped(index, () => ActivateAt(index));
            perfTile.DoubleTapped += (_, _) => HandleDoubleTap(index);
            AttachEditGestures(perfTile, item, group, index, false);
            TileStyle.FillPerformanceTile(perfRefs, item); // 建好即显示当前查看项（档位先显示缓存）
            return perfTile;
        }

        // 下载模式小组件磁贴：A/点击 = 先设时长与完成动作，再进入熄屏静音的黑色遮罩
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.DownloadMode)
        {
            var (dlTile, dlRefs) = TileStyle.BuildDownloadTile(item, width, height, accent, noColor);
            dlTile.Tag = index;
            _dlRefs[dlRefs] = item;
            dlTile.Tapped += (_, _) => OnTileTapped(index, () => ActivateAt(index));
            dlTile.DoubleTapped += (_, _) => HandleDoubleTap(index);
            AttachEditGestures(dlTile, item, group, index, false);
            TileStyle.FillDownloadState(dlRefs, item);
            return dlTile;
        }

        // 性能监控小组件磁贴：A/点击 = 开启/关闭置顶监控条，磁贴显示运行状态与读数摘要
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Monitor)
        {
            var (monTile, monRefs) = TileStyle.BuildMonitorTile(item, width, height, accent, noColor);
            monTile.Tag = index;
            _monRefs[monRefs] = item;
            monTile.Tapped += (_, _) => OnTileTapped(index, () => ActivateAt(index));
            monTile.DoubleTapped += (_, _) => HandleDoubleTap(index);
            AttachEditGestures(monTile, item, group, index, false);
            TileStyle.FillMonitorState(monRefs, item); // 建好即显示当前开关状态
            return monTile;
        }

        // 小黄鸭联动小组件磁贴：A/点击 = 启动并切回游戏后发送补帧热键，磁贴显示安装/运行状态
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.LosslessScaling)
        {
            var (lossTile, lossRefs) = TileStyle.BuildLosslessTile(item, width, height, accent, noColor);
            lossTile.Tag = index;
            _lossRefs[lossRefs] = item;
            lossTile.Tapped += (_, _) => OnTileTapped(index, () => ActivateAt(index));
            lossTile.DoubleTapped += (_, _) => HandleDoubleTap(index);
            AttachEditGestures(lossTile, item, group, index, false);
            TileStyle.FillLosslessState(lossRefs, item); // 建好即显示安装/运行状态
            return lossTile;
        }

        // 小猫咪小组件磁贴：A/点击 = 开关系统代理连接，Y = 测速并选择最快的服务器
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Clash)
        {
            var (proxyTile, proxyRefs) = TileStyle.BuildProxyTile(item, width, height, accent, noColor);
            proxyTile.Tag = index;
            _proxyRefs[proxyRefs] = item;
            proxyTile.Tapped += (_, _) => OnTileTapped(index, () => ActivateAt(index));
            proxyTile.DoubleTapped += (_, _) => HandleDoubleTap(index);
            AttachEditGestures(proxyTile, item, group, index, false);
            ProxyService.Poll(item);              // 建好即显示当前连接状态（同步，不阻塞）
            TileStyle.FillProxyTile(proxyRefs, item);
            _ = ProxyService.RefreshAsync(item).ContinueWith(_ => QueuePageRefresh(RefreshProxyTiles));
            return proxyTile;
        }

        // 屏幕翻译小组件磁贴：A/点击 = 开启/关闭实时翻译
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.ScreenTranslate)
        {
            var (trTile, trRefs) = TileStyle.BuildScreenTranslateTile(item, width, height, accent, noColor);
            trTile.Tag = index;
            _translateRefs[trRefs] = item;
            trTile.Tapped += (_, _) => OnTileTapped(index, () => ActivateAt(index));
            trTile.DoubleTapped += (_, _) => HandleDoubleTap(index);
            AttachEditGestures(trTile, item, group, index, false);
            TileStyle.FillScreenTranslateState(trRefs, item);
            return trTile;
        }

        // 系统优化小组件磁贴：A/点击 = 触发设定动作（默认清理内存），Y = 打开系统优化开关面板
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.SystemOptimizer)
        {
            var (optTile, optRefs) = TileStyle.BuildSystemOptimizerTile(item, width, height, accent, noColor);
            optTile.Tag = index;
            _sysOptRefs[optRefs] = item;
            optTile.Tapped += (_, _) => OnTileTapped(index, () => ActivateAt(index));
            optTile.DoubleTapped += (_, _) => HandleDoubleTap(index);
            AttachEditGestures(optTile, item, group, index, false);
            TileStyle.FillSystemOptimizerState(optRefs, item);
            return optTile;
        }

        // 标准磁贴（背景图片铺满 / 强调色底+图标+名称）：与小组件页预览共用同一构建
        var tile = TileStyle.BuildStandardTile(item, group, width, height, accent, noColor);
        tile.Tag = index;

        // 移动模式已标记：青色描边提示；已抓取：黄色描边提示
        if (_moving && _marked.Contains(item))
        {
            MechaConsole.SetTileOutline(tile, TileStyle.EditMarkColor(), 3);
        }
        else if (_moving && ReferenceEquals(_grabbed, item))
        {
            MechaConsole.SetTileOutline(tile, TileStyle.EditGrabColor, 3);
        }

        tile.Tapped += (_, _) => OnTileTapped(index, () => ActivateAt(index));
        tile.DoubleTapped += (_, _) => HandleDoubleTap(index);
        var isSettings = item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Settings;
        if (isSettings) _settingsTile = tile;
        AttachEditGestures(tile, item, group, index, isSettings);
        return tile;
    }

    /// <summary>编辑模式专属"添加磁贴"（1×1 小）：虚线轮廓 + 主题自适应微透底 + 强调色加号，
    /// 浅色/深色主题下皆清晰可辨。点击（或手柄选中后按 A）等同普通模式 X 键。</summary>
    private Border CreateAddTile(double scale = 1)
    {
        var size = Unit * scale;
        var radius = TileStyle.Radius;
        var light = LauncherAppearance.UsesLightPages(SettingsService.Current.EffectiveTileTheme);
        var host = new Grid();
        host.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            RadiusX = radius,
            RadiusY = radius,
            Fill = new SolidColorBrush(light
                ? Windows.UI.Color.FromArgb(0x14, 0x00, 0x00, 0x00)
                : Windows.UI.Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)),
            Stroke = new SolidColorBrush(TileStyle.EditMarkColor(0xA8)),
            StrokeThickness = 1.5,
            StrokeDashArray = new DoubleCollection { 4, 3 },
            IsHitTestVisible = false
        });
        host.Children.Add(new FontIcon
        {
            Glyph = "\uE710", // 加号
            FontSize = 26 * scale,
            Foreground = new SolidColorBrush(TileStyle.EditMarkColor()),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        });
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(radius),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
            Child = host
        };
    }

    /// <summary>"添加磁贴"点击/按 A：直接弹出添加方式选择遮罩（与普通模式 X 键一致），
    /// 不退出编辑模式——加完返回主页仍停在编辑模式，方便继续调整</summary>
    private void OpenAddFromEdit()
    {
        if (!_moving) return;
        OpenAddChoice();
    }

    private void OnHomeAddWhenFull(object sender, RoutedEventArgs e) => OpenAddFromEdit();

    // ---- 磁贴轻点/双击：单击延迟"系统双击时长"（默认 500ms）执行（启动/切图），
    // 窗口内再点同一磁贴或事件 TapCount≥2 = 双击进编辑（等同 R3）----
    private Microsoft.UI.Xaml.DispatcherTimer? _tapTimer;
    /// <summary>挂起中单击动作的目标标识（主页=磁贴序号，抽屉内层=LaunchItem 本身）</summary>
    private object? _pendingTapKey = -1;
    private Action? _pendingAction;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    private DateTime _lastDoubleAt = DateTime.MinValue;

    private static bool IsTileButtonSource(object source, Border tile)
    {
        var current = source as DependencyObject;
        while (current is not null && !ReferenceEquals(current, tile))
        {
            if (current is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase) return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private void CancelLongPress()
    {
        _lpTimer?.Stop();
        _lpTile = null;
        _lpItem = null;
    }

    private void StartLongPress(Border tile, LaunchItem item, PointerRoutedEventArgs e)
    {
        CancelLongPress();
        _lpTimer ??= new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _lpTimer.Tick -= OnLongPressTick;
        _lpTimer.Tick += OnLongPressTick;
        _lpTile = tile;
        _lpItem = item;
        _lpStart = e.GetCurrentPoint(TileHost).Position;
        _lpPointerId = e.Pointer.PointerId;
        _lpTimer.Start();
    }

    private void OnTileTapped(int index, Action? singleAction)
    {
        if (_suppressTap) { _suppressTap = false; return; }
        if (_moving) return; // 编辑模式：选择/拖拽由指针手势处理
        _selected = index;
        UpdateSelection();
        DeferTap(index, singleAction, () => HandleDoubleTap(index));
    }

    /// <summary>轻点统一入口：延迟一个系统双击时长（默认 500ms）再执行单击动作；
    /// 双击时长内再点同一目标=双击，取消挂起的单击改用 doubleAction。
    /// 主页磁贴与抽屉内层磁贴共用，保证两者"单击启动、双击进编辑"语义一致。</summary>
    private void DeferTap(object key, Action? singleAction, Action doubleAction)
    {
        // 双击的伴随事件（Tapped/DoubleTapped 先后顺序不定）：已处理则不再排程单击动作
        if ((DateTime.Now - _lastDoubleAt).TotalMilliseconds < 100) return;

        // 双击时长内再点同一目标 = 双击：HandleDoubleTap 内部会取消挂起的单击动作
        if (_tapTimer is { IsEnabled: true } && Equals(_pendingTapKey, key))
        {
            doubleAction();
            return;
        }

        _pendingTapKey = key;
        _pendingAction = singleAction;
        if (_tapTimer == null)
        {
            // 与系统"双击速度"一致（用户可在鼠标设置里调整），兜底不低于 400ms
            var ms = Math.Max(400, (int)GetDoubleClickTime());
            _tapTimer = new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            _tapTimer.Tick += (_, _) =>
            {
                _tapTimer!.Stop();
                _pendingTapKey = -1;
                var act = _pendingAction;
                _pendingAction = null;
                act?.Invoke();
            };
        }
        _tapTimer.Stop();
        _tapTimer.Start();
    }

    /// <summary>取消挂起的单击动作（双击已接管时调用）</summary>
    private void CancelPendingTap()
    {
        _tapTimer?.Stop();
        _pendingTapKey = -1;
        _pendingAction = null;
    }

    /// <summary>双击磁贴处理：取消待执行的单击动作并进编辑页；Tapped 与 DoubleTapped 双通道触发，100ms 内去重</summary>
    private void HandleDoubleTap(int index)
    {
        if (_moving) return;
        // 设置/电源常驻磁贴不可编辑：双击按普通单击处理（不取消挂起的 A/点击动作）
        if (index >= 0 && index < _display.Count)
        {
            var (fixedItem, _) = _display[index];
            if (TileStyle.IsFixedTile(fixedItem)) return;
        }
        if ((DateTime.Now - _lastDoubleAt).TotalMilliseconds < 100) return;
        _lastDoubleAt = DateTime.Now;
        CancelPendingTap();
        // 双击的第二次"按下"已启动 600ms 长按计时并 CapturePointer；切页后磁贴脱离可视树，
        // 第二次 PointerReleased 不再送达 → 计时器不会被取消，会在后台误触发关闭/进入编辑。导航前先取消。
        CancelLongPress();
        OpenEditorAt(index);
    }

    /// <summary>双击磁贴：进入编辑页（等同 R3）；展开组内的成员同样可编辑</summary>
    private void OpenEditorAt(int index)
    {
        if (index < 0 || index >= _display.Count) return;
        var (item, _) = _display[index];
        if (TileStyle.IsFixedTile(item)) return; // 设置/电源常驻磁贴不可编辑
        App.Main?.NavigateEditItem(item);
    }

    /// <summary>双击抽屉内层磁贴：进编辑页（等同 R3）——据此可改磁贴大小/名称/图标。
    /// 先取消挂起的启动动作，避免"先启动程序再打开编辑页"。</summary>
    private void HandleDoubleTapOnDrawer(LaunchItem sub)
    {
        if ((DateTime.Now - _lastDoubleAt).TotalMilliseconds < 100) return;
        _lastDoubleAt = DateTime.Now;
        CancelPendingTap();
        CancelLongPress();
        App.Main?.NavigateEditItem(sub);
    }

    /// <summary>给磁贴挂编辑手势：普通模式下长按设置磁贴=进入编辑模式；
    /// 编辑模式内按住拖动=移动磁贴（放到别的磁贴/空位=交换位置，放到设置磁贴（垃圾桶）上=删除）；
    /// 编辑模式内轻点磁贴=标记选中，轻点设置磁贴：标记≥2=组合成磁贴组（加号），否则=退出编辑模式。</summary>
    private void AttachEditGestures(Border tile, LaunchItem item, LaunchItem? group, int index, bool isSettings)
    {
        tile.PointerEntered += (_, _) =>
        {
            if (_moving || _inDrawer || _choiceOpen || ReferenceEquals(_dragTile, tile)) return;
            if (index != _selected) AnimateTileScale(tile, 1.016, 120);
        };
        tile.PointerExited += (_, _) =>
        {
            if (_moving || ReferenceEquals(_dragTile, tile)) return;
            var target = !_inDrawer && index == _selected ? 1.028 : 1.0;
            AnimateTileScale(tile, target, 120);
        };

        tile.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            _suppressTap = false;
            if (_choiceOpen) return;
            StopEditModeTransition(); // 开始拖拽前让画布回到原比例，再取指针坐标。
            var p = e.GetCurrentPoint(TileHost).Position;

            // 常规模式长按与 Y 共用动作；组成员仅限制编辑/拖拽，不限制组件动作。
            if (!_moving && !IsTileButtonSource(e.OriginalSource, tile))
            {
                AnimateTileScale(tile, 0.968, 90);
                StartLongPress(tile, item, e);
                tile.CapturePointer(e.Pointer);
                return;
            }

            if (!_moving || _dragItem is not null) return;
            StopSwapAnim();
            if (group is not null)
            {
                // 组成员不可拖拽：轻点仅选中（便于 Y 键移出组）
                _selected = index;
                UpdateSelection();
                return;
            }
            _dragItem = item;
            _dragTile = tile;
            _dragStart = p;
            _dragPointerId = e.Pointer.PointerId;
            _dragMoved = false;
            _selected = index;
            tile.CapturePointer(e.Pointer);
            e.Handled = true; // 吞掉按下事件：拖拽期间不触发 ScrollViewer 触摸滚动
            UpdateSelection();
        }), true);

        tile.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            var p = e.GetCurrentPoint(TileHost).Position;
            if (_lpTile is not null && e.Pointer.PointerId == _lpPointerId)
            {
                if (Dist(p, _lpStart) > 12)
                {
                    CancelLongPress(); // 移走了=取消长按
                    AnimateTileScale(tile, !_inDrawer && index == _selected ? 1.028 : 1.0, 110);
                }
                return;
            }
            if (_dragTile is null || !ReferenceEquals(_dragTile, tile) || e.Pointer.PointerId != _dragPointerId) return;
            if (!_dragMoved && Dist(p, _dragStart) < 10) return; // 未超过阈值仍是轻点
            CancelLongPress();
            var justStarted = !_dragMoved;
            _dragMoved = true;
            if (justStarted) ResetTileScale(tile);
            tile.RenderTransform = new CompositeTransform
            {
                TranslateX = p.X - _dragStart.X,
                TranslateY = p.Y - _dragStart.Y,
                ScaleX = 1.045,
                ScaleY = 1.045
            };
            tile.Opacity = TileStyle.Opacity * 0.90;
            Canvas.SetZIndex(tile, 10);
            MechaConsole.SetTileOutline(tile, TileStyle.EditGrabColor, 3);
            // 悬停在设置磁贴上：变垃圾桶（松手即删除）；否则按标记数显示加号/普通
            _dragOverTrash = _settingsTile is not null && !ReferenceEquals(_settingsTile, tile) &&
                             PointInTile(p, _settingsTile);
            // 悬停在抽屉拉手或展开面板上：高亮落点（松手即放入当前抽屉）
            var overDrawer = !_dragOverTrash && _drawerOwner is not null &&
                             !DrawerService.IsDrawer(item) &&
                             PointInDrawer(p);
            if (overDrawer != _dragOverDrawer) HighlightDrawerDrop(overDrawer);
            RefreshSettingsBadge();
        }), true);

        tile.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) =>
        {
            if (_lpTile is not null && ReferenceEquals(_lpTile, tile) && e.Pointer.PointerId == _lpPointerId)
            {
                CancelLongPress();
                AnimateTileScale(tile, !_inDrawer && index == _selected ? 1.028 : 1.0, 120);
                return;
            }
            if (_dragTile is null || !ReferenceEquals(_dragTile, tile) || e.Pointer.PointerId != _dragPointerId) return;
            var p = e.GetCurrentPoint(TileHost).Position;
            var dragged = _dragItem;
            var dragTile = _dragTile;
            _dragItem = null;
            _dragTile = null;
            var moved = _dragMoved;
            _dragMoved = false;
            if (moved)
            {
                _suppressTap = true;
                if (dragged is not null) DropDragged(p, dragged, dragTile);
                RevertHomeTileDrag(tile);
            }
            else if (isSettings)
            {
                _suppressTap = true;
                // 编辑模式轻点设置磁贴：已选中≥2=组合成磁贴组（加号），否则=退出编辑
                if (_marked.Count >= 2) CreateGroupFromMarked();
                else EndMove();
            }
            else if (dragged is not null)
            {
                _selected = index;
                // 编辑模式轻点组磁贴=展开/收起；轻点普通磁贴=标记/取消标记（≥2 后设置磁贴变加号）
                if (dragged.Kind == LaunchKind.Group) ToggleGroup(dragged);
                else ToggleMark();
            }
        }), true);

        tile.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) =>
        {
            if (_dragTile is not null && ReferenceEquals(_dragTile, tile))
            {
                var moved = _dragMoved;
                _dragItem = null;
                _dragTile = null;
                _dragMoved = false;
                _dragOverTrash = false;
                ResetDrawerHover();
                RefreshSettingsBadge();
                if (moved) RevertHomeTileDrag(tile);
            }
            if (_lpTile is not null && ReferenceEquals(_lpTile, tile))
            {
                CancelLongPress();
                AnimateTileScale(tile, !_inDrawer && index == _selected ? 1.028 : 1.0, 120);
            }
        }), true);
    }

    private void RevertHomeTileDrag(Border tile)
    {
        // 有效放置会重建磁贴。原磁贴仍在画布上时，复位它和选中框。
        if (!ReferenceEquals(tile.Parent, TileHost)) return;
        tile.Opacity = TileStyle.Opacity;
        tile.RenderTransform = null;
        UpdateSelection(scrollToSelection: false);
    }

    private void OnLongPressTick(object sender, object args)
    {
        ((Microsoft.UI.Xaml.DispatcherTimer)sender).Stop();
        var item = _lpItem;
        CancelLongPress();
        // 兜底守卫：若已切走（双击进编辑页等），绝不在后台执行关闭程序/进入编辑模式
        if (App.Main?.IsCurrentPage(this) != true) return;
        _suppressTap = true;
        CancelPendingTap();
        // 抽屉长按已触发 Y，后续移动/松手不能再把同一磁贴当作拖拽处理。
        _dragItem = null;
        _dragTile = null;
        _dragMoved = false;
        if (item is { Kind: LaunchKind.Widget, WidgetKind: WidgetKind.Settings })
        {
            var index = _display.IndexOf((item, null));
            if (index >= 0) _selected = index;
            EnterEditMode();
            return;
        }
        HandleItemY(item);
    }

    private static double Dist(Windows.Foundation.Point a, Windows.Foundation.Point b) =>
        Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>拖拽放下：命中设置磁贴（垃圾桶）=删除；命中抽屉区域=放入当前抽屉；命中其他磁贴或空位=交换位置移动</summary>
    private void DropDragged(Windows.Foundation.Point p, LaunchItem dragged, Border? dragTile)
    {
        // 拖拽结束后，黑板和设置徽章同时恢复为当前焦点的操作。
        var wasOverDrawer = _dragOverDrawer;
        _dragOverTrash = false;
        ResetDrawerHover();
        RefreshSettingsBadge();
        // 拖到"添加磁贴"上无意义：不换位、不删除，直接原样收回
        if (_addTile is not null && PointInTile(p, _addTile)) return;

        // 拖到磁贴抽屉面板上：放进当前抽屉（高度随内容增长，总能放下）
        if (wasOverDrawer && _drawerOwner is { } downer && !DrawerService.IsDrawer(dragged)
            && downer.Drawers is { Count: > 0 } dds)
        {
            var dtab = Math.Clamp(_drawerIndex, 0, dds.Count - 1);
            var dpage = dds[dtab];
            _items.Remove(dragged);
            dpage.Items.Add(dragged);
            PersistLayout();
            LayoutTiles();
            UpdateSelection();
            ShowToast($"已放入「{dpage.Name}」");
            return;
        }

        var draggedIsFixed = dragged.Kind == LaunchKind.Widget &&
                             (dragged.WidgetKind == WidgetKind.Power ||
                              dragged.WidgetKind == WidgetKind.Settings && !dragged.SubPageSettings);

        LaunchItem? tItem = null;
        LaunchItem? tGroup = null;
        var hit = false;
        for (var i = 0; i < _tiles.Count && i < _display.Count; i++)
        {
            var t = _tiles[i];
            if (dragTile is not null && ReferenceEquals(t, dragTile)) continue;
            if (!PointInTile(p, t)) continue;
            (tItem, tGroup) = _display[i];
            hit = true;
            break;
        }

        if (hit && tItem is not null && !ReferenceEquals(tItem, dragged))
        {
            var targetIsSettings = tItem.Kind == LaunchKind.Widget && tItem.WidgetKind == WidgetKind.Settings;
            if (targetIsSettings)
            {
                if (draggedIsFixed) return; // 设置/电源磁贴拖到设置磁贴：不动
                // 垃圾桶：组按展开状态区分（展开=仅删组本体，收起=整组删除）；普通磁贴=删除
                DeleteItem(dragged, null);
                ShowToast(string.IsNullOrWhiteSpace(dragged.Name) ? "已删除磁贴" : $"已删除 {dragged.Name}");
                return;
            }
            // 拖到普通磁贴/组成员（成员算其组本体）上：交换位置=移动
            var targetTop = tGroup ?? tItem;
            if (!ReferenceEquals(targetTop, dragged)) SwapItems(dragged, targetTop);
            return;
        }
        // 空位：与中心距落点最近的顶层磁贴交换
        SwapToNearest(dragged, p);
    }

    private static FontIcon? FindIcon(Microsoft.UI.Xaml.DependencyObject root)
    {
        var n = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < n; i++)
        {
            var c = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (c is FontIcon fi) return fi;
            var r = FindIcon(c);
            if (r is not null) return r;
        }
        return null;
    }

    private static bool PointInTile(Windows.Foundation.Point p, Border t)
    {
        var x = Canvas.GetLeft(t);
        var y = Canvas.GetTop(t);
        return p.X >= x && p.X <= x + t.Width && p.Y >= y && p.Y <= y + t.Height;
    }

    /// <summary>放到空位：与中心距落点最近的顶层磁贴交换位置</summary>
    private void SwapToNearest(LaunchItem dragged, Windows.Foundation.Point p)
    {
        var gi = _display.IndexOf((dragged, null));
        if (gi < 0) return;
        int best = -1;
        double bd = double.MaxValue;
        for (var i = 0; i < _tiles.Count && i < _display.Count; i++)
        {
            if (i == gi) continue;
            var (_, group) = _display[i];
            if (group is not null) continue; // 组成员不参与
            var (x, y) = Center(_tiles[i]);
            var d = (x - p.X) * (x - p.X) + (y - p.Y) * (y - p.Y);
            if (d < bd) { bd = d; best = i; }
        }
        if (best < 0) return;
        var (itemT, _) = _display[best];
        SwapItems(dragged, itemT);
    }

    /// <summary>两个顶层磁贴交换位置（拖拽移动），带 200ms 滑动换位动画</summary>
    private void SwapItems(LaunchItem a, LaunchItem b)
    {
        var ia = _items.IndexOf(a);
        var ib = _items.IndexOf(b);
        if (ia < 0 || ib < 0) return;

        // 交换前记录两磁贴当前画布坐标（旧位置）
        var (ta, tb) = (TileOf(a), TileOf(b));
        (double x, double y)? oldA = ta is null ? null : (Canvas.GetLeft(ta), Canvas.GetTop(ta));
        (double x, double y)? oldB = tb is null ? null : (Canvas.GetLeft(tb), Canvas.GetTop(tb));

        (_items[ia], _items[ib]) = (_items[ib], _items[ia]);
        CommitLayout(a);

        StopSwapAnim(); // 清理上一段未播完的动画
        AnimateToNewPos(TileOf(a), oldA);
        AnimateToNewPos(TileOf(b), oldB);
        if (_swapTiles.Count > 0) StartSwapAnim();
    }

    private Border? TileOf(LaunchItem item)
    {
        var di = _display.IndexOf((item, null));
        return di >= 0 && di < _tiles.Count ? _tiles[di] : null;
    }

    // 换位动画状态：磁贴先偏移到旧位置，再逐帧滑回新位置
    private readonly List<(Border tile, double dx, double dy, int zIndex)> _swapTiles = [];
    private System.Diagnostics.Stopwatch? _swapSw;
    private EventHandler<object>? _swapRender;
    private const int SwapAnimMs = 200;
    private const int SwapTileZIndex = 5;

    private void AnimateToNewPos(Border? newTile, (double x, double y)? oldPos)
    {
        if (newTile is null || oldPos is null) return;
        var dx = oldPos.Value.x - Canvas.GetLeft(newTile);
        var dy = oldPos.Value.y - Canvas.GetTop(newTile);
        if (dx == 0 && dy == 0) return;
        _swapTiles.Add((newTile, dx, dy, Canvas.GetZIndex(newTile)));
        newTile.RenderTransform = new TranslateTransform { X = dx, Y = dy };
        Canvas.SetZIndex(newTile, SwapTileZIndex);
    }

    private void StartSwapAnim()
    {
        _swapSw = System.Diagnostics.Stopwatch.StartNew();
        _swapRender = (_, _) =>
        {
            var t = Math.Clamp(_swapSw!.ElapsedMilliseconds / (double)SwapAnimMs, 0, 1);
            var k = 1 - Math.Pow(1 - t, 3); // ease-out
            foreach (var (tile, dx, dy, _) in _swapTiles)
                tile.RenderTransform = new TranslateTransform { X = dx * (1 - k), Y = dy * (1 - k) };
            if (t >= 1) StopSwapAnim();
        };
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += _swapRender;
    }

    private void StopSwapAnim()
    {
        if (_swapRender is not null)
        {
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= _swapRender;
            _swapRender = null;
        }
        foreach (var (tile, _, _, zIndex) in _swapTiles)
        {
            tile.RenderTransform = null;
            if (Canvas.GetZIndex(tile) == SwapTileZIndex) Canvas.SetZIndex(tile, zIndex);
        }
        _swapTiles.Clear();
    }

    private void CommitLayout(LaunchItem follow)
    {
        PersistLayout();
        LayoutTiles(follow: follow);
    }

    /// <summary>点击/ A 键统一动作（按显示序列索引）</summary>
    private void ActivateAt(int index)
    {
        if (index < 0 || index >= _display.Count) return;
        if (index < _tiles.Count && !_moving) PulseTilePress(_tiles[index]);
        var (item, group) = _display[index];
        if (item.Kind == LaunchKind.Widget)
        {
            ActivateWidgetItem(item);
            return;
        }
        if (group is not null || item.Kind != LaunchKind.Group)
        {
            LaunchItem(item);
            return;
        }
        if (_groupAnimating) return; // 展开/收起动画进行中，忽略重复触发
        ToggleGroup(item);
    }

    /// <summary>最近一次创建的主页实例；启动器切到设置页/隐藏时，底栏小组件仍能找到它。</summary>
    public static MainPage? Current { get; private set; }

    /// <summary>底栏小组件图标调用：复用主页磁贴的触发语义。</summary>
    public void ActivateWidgetFromDock(LaunchItem item) => ActivateWidgetItem(item);

    /// <summary>触发一个小组件磁贴（主页顶层与抽屉内层共用；抽屉内为静态外观但动作语义一致）</summary>
    private void ActivateWidgetItem(LaunchItem item)
    {
        if (item.WidgetKind == WidgetKind.Photos)
        {
            // 图片组：A = 手动切到下一张
            SlideshowService.Skip(item.WidgetFolder ?? "", 1);
        }
        else if (item.WidgetKind == WidgetKind.Settings)
        {
            // 设置磁贴：A = 进入软件设置页
            App.Main?.NavigateSettings(typeof(SettingsPage));
        }
        else if (item.WidgetKind == WidgetKind.Weather)
        {
            // 天气小组件：A = 刷新当前天气
            WeatherService.Refresh();
        }
        else if (item.WidgetKind == WidgetKind.Mapping)
        {
            // 映射小组件：A = 触发映射（键盘键对外发送 / 手柄键内部派发）
            TriggerMapping(item);
        }
        else if (item.WidgetKind == WidgetKind.Trainer)
        {
            // 修改器小组件：A = 按当前游戏进程自动下载并打开最新修改器
            TrainerService.Activate();
        }
        else if (item.WidgetKind == WidgetKind.Backup)
        {
            // 游戏存档小组件：A = 备份当前正在玩的游戏的存档
            SaveBackupService.Activate(item);
        }
        else if (item.WidgetKind == WidgetKind.OptiScaler)
        {
            // OptiScaler 小组件：A/单点 = 发 Insert 键呼出游戏内 OptiScaler 菜单（注入走 Y/长按）
            SendOptiScalerMenuKey();
        }
        else if (item.WidgetKind == WidgetKind.GamepadMap)
        {
            // 手柄映射小组件：A/点击 = 开/关映射（长按 = 关闭，见 OnLongPressTick）
            GamepadRemapService.Toggle(item);
            ShowToast(GamepadRemapService.IsEnabled(item) ? "映射已开启" : "映射已关闭",
                GamepadRemapService.IsEnabled(item) ? ToastKind.Success : ToastKind.Warning, sound: UiSoundKind.Select);
        }
        else if (item.WidgetKind == WidgetKind.RecycleBin)
        {
            // 回收站小组件：A/点击 = 打开系统回收站（与启动程序一致：按设置收起窗口，否则置顶窗口会挡住资源管理器）
            RecycleBinService.Open();
            if (AutoHideAfterLaunch) App.Main?.HideToTrayAndResumeGame();
        }
        else if (item.WidgetKind == WidgetKind.Foreground)
        {
            // 前台应用监测小组件：A/点击 = 冻结/解冻当前监测到的前台应用
            ToggleForegroundFreeze();
        }
        else if (item.WidgetKind == WidgetKind.System)
        {
            // 系统小组件：A/点击 = 打开入口（设置/我的电脑/资源管理器）或切换开关（静音/熄屏/WiFi/蓝牙）
            ActivateSystemPanel(item);
        }
        else if (item.WidgetKind == WidgetKind.Performance)
        {
            // 性能控制小组件：A/点击 = 应用所选快捷键项（睿频为直接开关并保存）；性能面板统一由 Y 打开
            ApplyPerformancePowerMode(item);
        }
        else if (item.WidgetKind == WidgetKind.Power)
        {
            // 电源磁贴：A/点击 = 弹出电源菜单（注销/睡眠/休眠/重启/关机）
            OpenPowerMenu();
        }
        else if (item.WidgetKind == WidgetKind.DownloadMode)
        {
            // 下载模式小组件：A/点击 = 打开进入前设置（下载时长 + 完成后动作）
            OpenDownloadSetup();
        }
        else if (item.WidgetKind == WidgetKind.SystemOptimizer)
        {
            // 系统优化小组件：A/点击 = 触发用户设定的主页功能（默认一键清理并释放内存）
            _ = ActivateSystemOptimizerAsync(item);
        }
        else if (item.WidgetKind == WidgetKind.Monitor)
        {
            _ = ChangeMonitoringAsync(stopOnly: false, item);
        }
        else if (item.WidgetKind == WidgetKind.FileTransfer)
        {
            // 文件传输小组件：A/点击 = 打开局域网传输浮层（搜索设备 / 勾选文件 / 发送与接收）
            OpenFileTransfer(item);
        }
        else if (item.WidgetKind == WidgetKind.LosslessScaling)
        {
            // 小黄鸭联动小组件：A/点击 = 启动并切回游戏后发送补帧热键
            _ = ActivateLosslessAsync(item);
        }
        else if (item.WidgetKind == WidgetKind.Keyboard)
        {
            // 屏幕键盘：A/点击 = 打开/关闭贴边竖向键盘（不抢焦点，字符直接打进当前前台应用）
            if (!OnScreenKeyboard.Toggle(item.KeyboardDockRight, item.KeyboardQwerty,
                    (KeyboardMode)item.KeyboardMode))
                ShowToast("打开屏幕键盘失败：" + OnScreenKeyboard.LastError, ToastKind.Warning);
            else if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
        }
        else if (item.WidgetKind == WidgetKind.Clash)
        {
            // 小猫咪：A/点击 = 打开/关闭连接（系统代理开关）
            _ = ToggleProxyAsync(item);
        }
        else if (item.WidgetKind == WidgetKind.Wallpaper)
        {
            // 壁纸小组件：A/点击 = 弹窗询问设为桌面还是锁屏壁纸
            OpenWallpaperMenu(item);
        }
        else if (item.WidgetKind == WidgetKind.ScreenTranslate)
        {
            // 屏幕翻译：A/点击 = 隐藏启动器并进入选窗翻译，再按一次停止
            var on = ScreenTranslateService.Toggle(item);
            RefreshTranslateTiles();
            ShowToast(on ? "点击要翻译的窗口" : "翻译已停止", sound: UiSoundKind.Select);
        }
        else
        {
            // 音乐小组件：A = 播放/暂停系统当前媒体
            SystemMediaService.TogglePlay();
        }
    }

    /// <summary>小黄鸭一键补帧：按结果给出提示，并刷新磁贴状态</summary>
    private async Task ActivateLosslessAsync(LaunchItem item)
    {
        if (LosslessScalingService.IsActivating) return;
        LosslessScalingService.ScaleResult result;
        try
        {
            var activation = LosslessScalingService.ActivateAsync(item);
            RefreshLosslessTiles();
            result = await activation;
            RefreshLosslessTiles();
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[小黄鸭] 一键补帧异常：{ex}");
            FloatingToastService.Show($"插帧切换失败：{ex.Message}", warning: true);
            return;
        }
        var isFrayxel = LosslessScalingService.UsesFrayxel(item);
        // 小黄鸭以管理员身份运行时，普通权限的启动器无法收起它的窗口，提示里说明一下
        var minSuffix = !isFrayxel && LosslessScalingService.MinimizeBlocked ? "（小黄鸭以管理员运行，窗口无法最小化）" : "";
        var minKind = minSuffix.Length > 0 ? ToastKind.Warning : ToastKind.Success;
        // 游戏里按 A 时启动器已收进托盘，页面内的提示根本看不见，改用独立悬浮提示。
        void Report(string text, ToastKind kind = ToastKind.Success, UiSoundKind? sound = null)
        {
            if (App.Main is { IsShown: false })
                FloatingToastService.Show(text, warning: kind == ToastKind.Warning);
            else
                ShowToast(text, kind, sound: sound);
        }
        switch (result)
        {
            case LosslessScalingService.ScaleResult.NotInstalled:
                Report(isFrayxel
                    ? (string.IsNullOrWhiteSpace(LosslessScalingService.FrayxelFailureReason)
                        ? "内置 Frayxel 运行时缺失，请检查软件完整性"
                        : LosslessScalingService.FrayxelFailureReason)
                    : "未检测到小黄鸭：请先安装，或按 R3 指定程序", ToastKind.Warning);
                break;
            case LosslessScalingService.ScaleResult.LaunchFailed:
                Report(isFrayxel
                    ? (string.IsNullOrWhiteSpace(LosslessScalingService.FrayxelFailureReason)
                        ? "Frayxel 启动失败"
                        : $"Frayxel 启动失败：{LosslessScalingService.FrayxelFailureReason}")
                    : "小黄鸭启动失败", ToastKind.Warning);
                break;
            case LosslessScalingService.ScaleResult.NoGame:
                Report(isFrayxel
                    ? "未检测到可插帧的游戏窗口：请进入游戏后再按 A 开启 Frayxel"
                    : "未检测到游戏：小黄鸭已打开并最小化，进入游戏后再按 A 开启插帧", ToastKind.Warning);
                break;
            case LosslessScalingService.ScaleResult.FocusFailed:
                Report("切不回游戏窗口：请进入游戏后再按 A", ToastKind.Warning);
                break;
            case LosslessScalingService.ScaleResult.BusyWithOtherEngine:
                Report(isFrayxel
                    ? "小黄鸭（LSFG）正在插帧中，请先关闭后再开启 Frayxel"
                    : "内置 Frayxel 正在插帧中，请先关闭后再开启小黄鸭", ToastKind.Warning);
                break;
            case LosslessScalingService.ScaleResult.FrameGenOn:
                if (isFrayxel)
                {
                    var hdrTag = LosslessScalingService.CurrentFrayxelStatus?.HdrActive == true ? " · HDR" : "";
                    Report($"已开启 Frayxel 插帧{hdrTag}", ToastKind.Success, UiSoundKind.Select);
                }
                else
                {
                    Report("已开启小黄鸭插帧" + minSuffix, minKind, UiSoundKind.Select);
                }
                break;
            case LosslessScalingService.ScaleResult.FrameGenOff:
                Report(isFrayxel ? "已关闭 Frayxel 插帧" : "已关闭小黄鸭插帧" + minSuffix, minKind, UiSoundKind.Select);
                break;
            case LosslessScalingService.ScaleResult.ToggleFailed:
                if (isFrayxel)
                    Report(string.IsNullOrWhiteSpace(LosslessScalingService.FrayxelFailureReason)
                        ? "未能切换 Frayxel 插帧"
                        : $"未能切换 Frayxel 插帧：{LosslessScalingService.FrayxelFailureReason}", ToastKind.Warning);
                else if (LosslessScalingService.IsLosslessElevatedWithoutUs())
                    Report("小黄鸭以管理员运行，普通权限无法触发热键（请关闭小黄鸭管理员启动或以管理员运行本软件）", ToastKind.Warning);
                else
                    Report($"未能切换小黄鸭插帧：请在小黄鸭里按 {LosslessScalingService.ReadScaleHotkey().Label} 确认热键", ToastKind.Warning);
                break;
        }
    }

    /// <summary>系统小组件 A 键语义：打开对应入口 / 切换开关（音量=静音、亮度=熄屏、WiFi/蓝牙=射频）；
    /// 入口类在按设置收起窗口时隐藏启动器（避免全屏窗口挡住刚打开的资源管理器/设置）</summary>
    private void ActivateSystemPanel(LaunchItem item)
    {
        var panel = SystemPanelService.FromOption(
            SystemPanelService.NormalizeOption(item.SystemOptionMask, item.SystemOption));
        _ = ActivateSystemPanelAsync(item, panel);
    }

    private async Task ActivateSystemPanelAsync(LaunchItem item, SystemPanel panel)
    {
        var message = await SystemPanelService.ToggleAsync(panel);
        // A 键后再按一次即复原（静音/熄屏/射频都是开关语义）：先刷新读数再提示，提示内容与磁贴一致
        if (panel == SystemPanel.Brightness) await SystemPanelService.RefreshBrightnessAsync();
        RefreshSystemTiles();
        ShowToast($"{SystemPanelService.Label(panel)}：{message}", sound: SystemPanelService.IsLauncher(panel)
            ? null : message.Contains("已") && !message.Contains("设置页") ? UiSoundKind.Select : UiSoundKind.Error);
        if (SystemPanelService.IsLauncher(panel) && AutoHideAfterLaunch) App.Main?.HideToTrayAndResumeGame();
    }

    /// <summary>启动/唤醒小黄鸭（小黄鸭小组件 Y 键语义）：启动后最小化，已运行则直接最小化</summary>
    private async void LaunchLossless(LaunchItem item)
    {
        if (LosslessScalingService.UsesFrayxel(item))
        {
            ShowToast("当前使用内置 Frayxel 引擎，进入游戏后按 A 即可一键开关插帧", ToastKind.Success);
            return;
        }
        if (!LosslessScalingService.IsInstalled(item))
        {
            ShowToast("未检测到小黄鸭：请先安装，或按 R3 指定", ToastKind.Warning);
            return;
        }
        var ok = await LosslessScalingService.LaunchMinimizedAsync(item);
        var hint = ok && LosslessScalingService.MinimizeBlocked ? "（管理员运行，无法最小化）" : "";
        ShowToast(ok ? "已打开小黄鸭（最小化）" + hint : "小黄鸭启动失败", ok && hint.Length == 0 ? ToastKind.Success : ToastKind.Warning);
        RefreshLosslessTiles();
    }

    /// <summary>清空回收站（回收站小组件 Y 键语义）：先查项目数（空桶时 SHEmptyRecycleBin 会返回失败），静默清空并提示结果</summary>
    private void EmptyRecycleBin()
    {
        if (RecycleBinService.ItemCount() == 0) { ShowToast("回收站无垃圾", ToastKind.Success); return; }
        var hr = RecycleBinService.Empty();
        if (hr == 0) ShowToast("回收站已清空", ToastKind.Success);
        else ShowToast($"清空失败 (0x{hr:X8})：回收站可能正被占用", ToastKind.Warning);
    }

    /// <summary>冻结/解冻前台应用（前台应用监测小组件 A 键语义）：A 再按一次即为解冻</summary>
    private void ToggleForegroundFreeze()
    {
        var app = ForegroundWatcherService.Current;
        if (app is null) { ShowToast("未检测到前台应用", ToastKind.Warning); return; }
        if (ForegroundWatcherService.IsProtected(app)) { ShowToast($"{app.ProcessName} 为系统关键进程，不可操作", ToastKind.Warning); return; }
        var (ok, frozen) = ForegroundWatcherService.ToggleFreeze();
        if (!ok) { ShowToast("冻结/解冻失败：权限不足", ToastKind.Warning); return; }
        ShowToast(frozen ? $"已冻结 {app.ProcessName}" : $"已解冻 {app.ProcessName}", ToastKind.Success, sound: UiSoundKind.Select);
    }

    /// <summary>强制结束前台应用（前台应用监测小组件 Y 键/长按语义）</summary>
    private void CloseForegroundApp()
    {
        var app = ForegroundWatcherService.Current;
        if (app is null) { ShowToast("未检测到前台应用", ToastKind.Warning); return; }
        if (ForegroundWatcherService.IsProtected(app)) { ShowToast($"{app.ProcessName} 为系统关键进程，不可操作", ToastKind.Warning); return; }
        if (ForegroundWatcherService.Kill()) ShowToast($"已结束 {app.ProcessName}", ToastKind.Success);
        else ShowToast("结束失败：权限不足或已退出", ToastKind.Warning);
    }

    /// <summary>映射触发中（防止"手柄键=A"这类映射递归触发自身）</summary>
    private bool _mappingInjecting;

    /// <summary>
    /// 触发映射小组件：
    /// 键盘键 → 收起窗口到托盘后，用 SendInput 把该键（含 Ctrl/Shift/Alt/Win 组合）发给此前的前台程序；
    /// 手柄键 → Windows 无法把 XInput 注入其它程序，改为等价于在本应用内按下该手柄键（注入当前页处理）。
    /// </summary>
    private void TriggerMapping(LaunchItem item)
    {
        if (item.MappingPad != GamepadButtons.None)
        {
            if (_mappingInjecting) return;
            _mappingInjecting = true;
            try { HandleGamepad(item.MappingPad); }
            finally { _mappingInjecting = false; }
            return;
        }
        if (item.MappingKey != 0)
        {
            var vk = item.MappingKey;
            var mods = item.MappingMods;
            App.Main?.HideToTrayAndResumeGame(animate: false);
            // 等窗口滑出/隐藏后再发送，确保按键落到此前的前台程序（而非本窗口）
            _ = DelaySendAsync(vk, mods);
        }
    }

    private static async Task DelaySendAsync(int vk, int mods)
    {
        await Task.Delay(320);
        KeySendService.Send(vk, mods);
    }

    /// <summary>
    /// 呼出 OptiScaler 游戏内菜单：收起窗口到托盘后用 SendInput 把 Insert 键发给此前的前台游戏
    /// （OptiScaler 默认用 Insert 开关它的设置菜单）。注入走 Y 键 / 触屏长按，见 HandleGamepad 与 OnLongPressTick。
    /// </summary>
    private void SendOptiScalerMenuKey()
    {
        if (!TrainerService.IsGameRunning())
        {
            ShowToast("未检测到游戏进程，请先运行游戏", ToastKind.Warning);
            return;
        }
        App.Main?.HideToTrayAndResumeGame(animate: false);
        // 等窗口滑出/隐藏后再发送，确保 Insert 落到此前的前台游戏，而不是本窗口
        _ = DelaySendAsync(KeySendService.VkInsert, 0);
    }

    /// <summary>展开/收起磁贴组（按外观设置开关决定是否播放成员交错浮现动画）</summary>
    private void ToggleGroup(LaunchItem group)
    {
        var expanding = !ReferenceEquals(_expanded, group);
        var anim = SettingsService.Current.GroupExpandAnimation;

        if (anim && !expanding)
        {
            // 收起：成员磁贴先淡出缩小，动画结束后再重排（避免瞬间消失）
            var outgoing = new List<Border>();
            for (var i = 0; i < _tiles.Count && i < _display.Count; i++)
                if (ReferenceEquals(_display[i].group, group)) outgoing.Add(_tiles[i]);
            if (outgoing.Count > 0)
            {
                _groupAnimating = true;
                AnimateTiles(outgoing, false, () =>
                {
                    _groupAnimating = false;
                    ApplyGroupToggle(group);
                });
                return;
            }
        }

        if (!anim)
        {
            ApplyGroupToggle(group);
            return;
        }

        // 展开：重排后，新出现的成员磁贴交错淡入浮现
        ApplyGroupToggle(group);
        var incoming = new List<Border>();
        for (var i = 0; i < _tiles.Count && i < _display.Count; i++)
            if (ReferenceEquals(_display[i].group, group)) incoming.Add(_tiles[i]);
        if (incoming.Count > 0)
        {
            _groupAnimating = true;
            // 立即置隐藏初态（防止下一帧前闪现完整磁贴），
            // 再延迟到下一帧启动 Storyboard——新建磁贴需先完成 measure/arrange，
            // 否则动画对未布局元素静默失效（"只有收缩没有展开"的根因）
            foreach (var t in incoming)
            {
                t.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
                t.RenderTransform = new ScaleTransform { ScaleX = 0.7, ScaleY = 0.7 };
                t.Opacity = 0;
            }
            DispatcherQueue.TryEnqueue(() => AnimateTiles(incoming, true, () =>
            {
                _groupAnimating = false;
                QueueResizeLayout();
            }));
        }
    }

    /// <summary>真正切换展开状态并重排</summary>
    private void ApplyGroupToggle(LaunchItem group)
    {
        _expanded = ReferenceEquals(_expanded, group) ? null : group;
        LayoutTiles(follow: group);
    }

    /// <summary>
    /// 对一批磁贴播放交错动画：@in=true 从 0.7 缩放淡入浮现，false 淡出缩小。
    /// WinUI Storyboard 无 per-child delay，每个磁贴独立 Storyboard + BeginTime 递增实现交错；
    /// 全部结束后执行 done。
    /// </summary>
    private static void AnimateTiles(List<Border> tiles, bool @in, Action done)
    {
        var final = Math.Clamp(SettingsService.Current.TileOpacity, 0.3, 1.0);
        var per = TimeSpan.FromMilliseconds(@in ? 200 : 130);
        var pending = tiles.Count;

        for (var k = 0; k < tiles.Count; k++)
        {
            var t = tiles[k];
            var scale = new ScaleTransform { ScaleX = @in ? 0.7 : 1.0, ScaleY = @in ? 0.7 : 1.0 };
            t.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            t.RenderTransform = scale;
            t.Opacity = @in ? 0 : final;

            var solo = BuildSoloStoryboard(t, @in, final, per);
            solo.BeginTime = TimeSpan.FromMilliseconds(k * 45);
            solo.Completed += (_, _) =>
            {
                t.RenderTransform = null;
                if (--pending == 0) done();
            };
            solo.Begin();
        }
    }

    /// <summary>单个磁贴的淡入/淡出 + 缩放 Storyboard（缩放用属性路径指向元素 RenderTransform）</summary>
    private static Storyboard BuildSoloStoryboard(Border t, bool @in, double final, TimeSpan per)
    {
        var ease = new CubicEase { EasingMode = @in ? EasingMode.EaseOut : EasingMode.EaseIn };
        var sb = new Storyboard();

        var o = new DoubleAnimation { From = @in ? 0 : final, To = @in ? final : 0, Duration = new Duration(per), EasingFunction = ease };
        Storyboard.SetTarget(o, t);
        Storyboard.SetTargetProperty(o, "Opacity");
        sb.Children.Add(o);

        var from = @in ? 0.7 : 1.0;
        var to = @in ? 1.0 : 0.7;
        var sx = new DoubleAnimation { From = from, To = to, Duration = new Duration(per), EasingFunction = ease };
        Storyboard.SetTarget(sx, t);
        Storyboard.SetTargetProperty(sx, "(UIElement.RenderTransform).(ScaleTransform.ScaleX)");
        sb.Children.Add(sx);
        var sy = new DoubleAnimation { From = from, To = to, Duration = new Duration(per), EasingFunction = ease };
        Storyboard.SetTarget(sy, t);
        Storyboard.SetTargetProperty(sy, "(UIElement.RenderTransform).(ScaleTransform.ScaleY)");
        sb.Children.Add(sy);
        return sb;
    }

    /// <summary>当前选中的是否为顶层音乐小组件磁贴（决定 LB/RB 是切歌还是翻页）</summary>
    private bool IsMusicSelected()
    {
        if (_selected < 0 || _selected >= _display.Count) return false;
        var (item, group) = _display[_selected];
        return group is null && item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Music;
    }

    /// <summary>对一个指定磁贴执行 Y 键语义（OptiScaler=注入、游戏存档=同步存档、回收站=清空、前台应用=结束进程、其余=关闭其程序）；抽屉内层复用</summary>
    private void HandleItemY(LaunchItem? item)
    {
        if (item is null) return;
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.OptiScaler) { OptiScalerService.Activate(item); return; }
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Backup) { SaveBackupService.Sync(item); return; }
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.RecycleBin) { EmptyRecycleBin(); return; }
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Foreground) { CloseForegroundApp(); return; }
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.System) { ShowToast("摇杆←→切换 · A 开关 · LB/RB 调"); return; }
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Performance) { OpenPerformanceMenu(); return; } // 性能控制：Y=打开性能面板
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.SystemOptimizer) { OpenSystemOptimizerPanel(item); return; } // 系统优化：Y=打开优化开关面板
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Clash) { _ = RefreshFastestProxyAsync(item); return; }
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Wallpaper) { LikeWallpaper(item); return; }
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.GamepadMap)
        {
            var wasEnabled = GamepadRemapService.IsEnabled(item);
            GamepadRemapService.Disable(item);
            if (wasEnabled) ShowToast("已关闭映射", ToastKind.Warning, sound: UiSoundKind.Select);
            return;
        }
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Settings) { EnterEditMode(); return; }
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Power) return;  // 电源磁贴没有"可关闭"的对象
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.FileTransfer) return; // 文件传输：Y 已用于浮层内刷新列表
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.LosslessScaling) { LaunchLossless(item); return; } // 小黄鸭：Y=启动/唤醒

        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Monitor)
        {
            _ = ChangeMonitoringAsync(stopOnly: true);
            return;
        }
        if (item.Kind is LaunchKind.App or LaunchKind.Url or LaunchKind.Folder
            || item is { Kind: LaunchKind.Widget, WidgetKind: WidgetKind.Trainer })
            CloseItem(item);
    }

    private async Task ChangeMonitoringAsync(bool stopOnly, LaunchItem? widget = null)
    {
        if (App.Main?.IsExiting == true || MonitorService.IsStopping) return;
        try
        {
            if (MonitorService.IsRunning) await MonitorService.StopAsync();
            else if (stopOnly) return;
            else MonitorService.Start(widget: widget);
            if (App.Main?.IsExiting == true) return;
            RefreshMonitorTiles();
            if (!MonitorService.IsRunning)
                ShowToast("监控已关闭", ToastKind.Warning, sound: UiSoundKind.Select);
            else if (MonitorService.LastError.Length > 0)
                ShowToast("监控已开启（" + MonitorService.LastError + "）", ToastKind.Warning, sound: UiSoundKind.Select);
            else
                ShowToast("监控已开启", ToastKind.Success, sound: UiSoundKind.Select);
        }
        catch (Exception ex)
        {
            DebugLog.Write("[监控] 切换失败：" + ex.Message);
            if (App.Main?.IsExiting != true) ShowToast("切换监控失败", ToastKind.Warning);
        }
    }

    /// <summary>当前选中的是否为顶层图片组磁贴（决定 LB/RB 是切图还是翻页）</summary>
    private bool IsPhotoSelected()
    {
        if (_selected < 0 || _selected >= _display.Count) return false;
        var (item, group) = _display[_selected];
        return group is null && item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Photos;
    }

    /// <summary>当前选中的是否为顶层天气小组件磁贴（决定 A 键是刷新天气还是启动）</summary>
    private bool IsWeatherSelected()
    {
        if (_selected < 0 || _selected >= _display.Count) return false;
        var (item, group) = _display[_selected];
        return group is null && item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Weather;
    }

    /// <summary>当前选中的是否为顶层映射小组件磁贴（决定 A 键是触发映射还是启动）</summary>
    private bool IsMappingSelected()
    {
        if (_selected < 0 || _selected >= _display.Count) return false;
        var (item, group) = _display[_selected];
        return group is null && item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Mapping;
    }

    /// <summary>当前选中的是否为顶层修改器小组件磁贴（决定 A 键是打开修改器还是启动）</summary>
    private bool IsTrainerSelected()
    {
        if (_selected < 0 || _selected >= _display.Count) return false;
        var (item, group) = _display[_selected];
        return group is null && item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Trainer;
    }

    /// <summary>当前选中的是否为顶层游戏存档小组件磁贴（决定 A 键是备份存档还是启动）</summary>
    private bool IsBackupSelected()
    {
        if (_selected < 0 || _selected >= _display.Count) return false;
        var (item, group) = _display[_selected];
        return group is null && item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Backup;
    }

    /// <summary>当前选中的是否为顶层回收站小组件磁贴（决定 A 键是打开回收站、Y 键是清空回收站）</summary>
    private bool IsRecycleBinSelected()
    {
        if (_selected < 0 || _selected >= _display.Count) return false;
        var (item, group) = _display[_selected];
        return group is null && item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.RecycleBin;
    }

    /// <summary>当前选中的是否为顶层前台应用监测小组件磁贴（决定 A 键是冻结/解冻、Y 键是结束进程）</summary>
    private bool IsForegroundSelected()
    {
        if (_selected < 0 || _selected >= _display.Count) return false;
        var (item, group) = _display[_selected];
        return group is null && item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Foreground;
    }

    /// <summary>当前选中的是否为顶层系统小组件磁贴（决定 LB/RB 是调整音量亮度还是翻页）</summary>
    private bool IsSystemSelected()
    {
        if (_selected < 0 || _selected >= _display.Count) return false;
        var (item, group) = _display[_selected];
        return group is null && item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.System;
    }

    /// <summary>当前选中的是否为顶层性能控制磁贴（决定提示条显示应用/性能设置）</summary>
    private bool IsPerformanceSelected()
    {
        if (_selected < 0 || _selected >= _display.Count) return false;
        var (item, group) = _display[_selected];
        return group is null && item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Performance;
    }

    /// <summary>光标是否停在性能控制磁贴上（A 键应用/开关，音效与主页开关一致，用 success 音）</summary>
    public bool IsPerformanceTileSelected => IsPerformanceSelected();

    /// <summary>当前选中的是否为顶层手柄映射小组件磁贴（决定 A 键是开/关映射还是启动）</summary>
    private bool IsGamepadMapSelected()
    {
        if (_selected < 0 || _selected >= _display.Count) return false;
        var (item, group) = _display[_selected];
        return group is null && item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.GamepadMap;
    }

    /// <summary>当前选中的是否为顶层 OptiScaler 小组件磁贴（决定 Y 键是注入还是关闭程序）</summary>
    private bool IsOptiSelected()
    {
        if (_selected < 0 || _selected >= _display.Count) return false;
        var (item, group) = _display[_selected];
        return group is null && item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.OptiScaler;
    }

    /// <summary>当前选中的是否为顶层小黄鸭小组件磁贴（决定 Y 键是启动/唤醒而不是关闭程序）</summary>
    private bool IsLosslessSelected()
    {
        if (_selected < 0 || _selected >= _display.Count) return false;
        var (item, group) = _display[_selected];
        return group is null && item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.LosslessScaling;
    }

    /// <summary>当前选中的是否为顶层小猫咪小组件磁贴（决定 Y 键是测速选最快服务器而不是关闭程序）</summary>
    private bool IsProxySelected()
    {
        if (_selected < 0 || _selected >= _display.Count) return false;
        var (item, group) = _display[_selected];
        return group is null && item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Clash;
    }

    /// <summary>当前选中的是否为顶层性能监控小组件磁贴（决定 A 键是开/关监控、Y 键是关闭监控）</summary>
    private bool IsMonitorSelected()
    {
        if (_selected < 0 || _selected >= _display.Count) return false;
        var (item, group) = _display[_selected];
        return group is null && item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Monitor;
    }

    /// <summary>当前选中磁贴定向的图片文件夹（未选中/无文件夹返回空串）</summary>
    private string SelectedFolder()
    {
        if (_selected < 0 || _selected >= _display.Count) return "";
        return _display[_selected].item.WidgetFolder ?? "";
    }

    // ---- 添加方式选择遮罩（X 键弹出：自定义 / 小组件 / 副页块） ----

    private bool _choiceOpen;
    private Storyboard? _choiceIn; // 遮罩入场动画
    private int _choiceIndex; // 0=自定义 1=小组件 2=副页块

    /// <summary>打开添加方式选择遮罩（MainWindow 的 X 键调用；编辑模式"添加磁贴"也复用此入口，故不再按 _moving 拦截）</summary>
    public void OpenAddChoice()
    {
        _choiceOpen = true;
        _choiceIndex = 0;
        ChoiceOverlay.Visibility = Visibility.Visible;
        UpdateChoiceCursor();
        PlayChoiceIn(); // 淡入 + 轻微放大，避免遮罩硬弹
    }

    private void CloseChoice()
    {
        _choiceOpen = false;
        _choiceIn?.Stop(); // 打断入场动画，避免下次打开残留
        ChoiceOverlay.Visibility = Visibility.Collapsed;
    }

    /// <summary>遮罩入场：遮罩层淡入 + 面板由 0.94 缓动放大到 1</summary>
    private void PlayChoiceIn()
    {
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(140) };
        Storyboard.SetTarget(fade, ChoiceMask);
        Storyboard.SetTargetProperty(fade, "Opacity");

        var scale = new DoubleAnimation
        {
            From = 0.94, To = 1, Duration = TimeSpan.FromMilliseconds(190),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var scaleY = new DoubleAnimation
        {
            From = 0.94, To = 1, Duration = TimeSpan.FromMilliseconds(190),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(scale, ChoicePanelScale);
        Storyboard.SetTargetProperty(scale, "ScaleX");
        Storyboard.SetTarget(scaleY, ChoicePanelScale);
        Storyboard.SetTargetProperty(scaleY, "ScaleY");

        var sb = new Storyboard();
        sb.Children.Add(fade);
        sb.Children.Add(scale);
        sb.Children.Add(scaleY);
        _choiceIn?.Stop();
        _choiceIn = sb;
        sb.Begin();
    }

    /// <summary>遮罩内手柄按键：方向=循环切换，A=确认，B/View/X=取消</summary>
    private bool HandleChoice(GamepadButtons b)
    {
        if (b.HasFlag(GamepadButtons.DPadUp) || b.HasFlag(GamepadButtons.DPadLeft))
        { _choiceIndex = (_choiceIndex + 2) % 3; UpdateChoiceCursor(); return true; }
        if (b.HasFlag(GamepadButtons.DPadDown) || b.HasFlag(GamepadButtons.DPadRight))
        { _choiceIndex = (_choiceIndex + 1) % 3; UpdateChoiceCursor(); return true; }
        if (b.HasFlag(GamepadButtons.A))
        {
            var target = _choiceIndex;
            CloseChoice();
            NavigateAddChoice(target);
            return true;
        }
        if (b.HasFlag(GamepadButtons.B) || b.HasFlag(GamepadButtons.View) || b.HasFlag(GamepadButtons.X))
        {
            // 取消添加：清掉可能残留的"放进抽屉"一次性请求，避免后续新建磁贴误入抽屉
            if (App.Main is { } m0) m0.PendingDrawerInsert = null;
            CloseChoice();
            return true;
        }
        return true; // 遮罩打开时吞掉其余按键，避免误触发主页操作
    }

    private void UpdateChoiceCursor()
    {
        Style(ChoiceCustom, _choiceIndex == 0);
        Style(ChoiceWidget, _choiceIndex == 1);
        Style(ChoiceSubPage, _choiceIndex == 2);

        // 选中项：强调色描边 + 底色高亮；未选中：淡描边 + 卡片底
        void Style(Border card, bool on)
        {
            LauncherPageTheme.SetPopupSelection(card, on);
        }
    }

    private void NavigateAddChoice(int index)
    {
        if (index == 1) App.Main?.RootNavigateWidget();
        else if (index == 2)
        {
            // 副页块：不是"添加磁贴"，清掉抽屉插入请求
            if (App.Main is { } m1) m1.PendingDrawerInsert = null;
            AddSubPage();
        }
        else App.Main?.RootNavigateAddItem();
    }

    // ---- 电源菜单遮罩（电源磁贴 A/点击打开：注销/睡眠/休眠/重启/关机） ----

    private bool _powerOpen;
    private bool _powerBusy;   // 已确认某项、正在执行（防止重复触发）
    private int _powerIndex;
    private Storyboard? _powerIn;
    private (Border Card, PowerAction Action)[] _powerCards = [];

    /// <summary>打开电源菜单：默认停在第一项（最温和的"注销"），A 才执行</summary>
    private void OpenPowerMenu()
    {
        if (_powerOpen) return;
        _powerOpen = true;
        _powerBusy = false;
        _powerIndex = 0;
        PowerOverlay.Visibility = Visibility.Visible;
        UpdatePowerCursor();
        PlayPowerIn();
    }

    private void ClosePowerMenu()
    {
        _powerIn?.Stop();
        PowerPanel.Opacity = 1;
        PowerOverlay.Visibility = Visibility.Collapsed;
        _powerOpen = false;
    }

    /// <summary>电源菜单入场：遮罩淡入 + 面板淡入、轻微放大并自下而上归位（手机电源菜单的弹出感）</summary>
    private void PlayPowerIn()
    {
        var maskFade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(150) };
        Storyboard.SetTarget(maskFade, PowerMask);
        Storyboard.SetTargetProperty(maskFade, "Opacity");

        var panelFade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(180) };
        Storyboard.SetTarget(panelFade, PowerPanel);
        Storyboard.SetTargetProperty(panelFade, "Opacity");

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var scaleX = new DoubleAnimation { From = 0.92, To = 1, Duration = TimeSpan.FromMilliseconds(230), EasingFunction = ease };
        Storyboard.SetTarget(scaleX, PowerPanelTransform);
        Storyboard.SetTargetProperty(scaleX, "ScaleX");
        var scaleY = new DoubleAnimation { From = 0.92, To = 1, Duration = TimeSpan.FromMilliseconds(230), EasingFunction = ease };
        Storyboard.SetTarget(scaleY, PowerPanelTransform);
        Storyboard.SetTargetProperty(scaleY, "ScaleY");
        var rise = new DoubleAnimation { From = 26, To = 0, Duration = TimeSpan.FromMilliseconds(260), EasingFunction = ease };
        Storyboard.SetTarget(rise, PowerPanelTransform);
        Storyboard.SetTargetProperty(rise, "TranslateY");

        var sb = new Storyboard();
        sb.Children.Add(maskFade);
        sb.Children.Add(panelFade);
        sb.Children.Add(scaleX);
        sb.Children.Add(scaleY);
        sb.Children.Add(rise);
        _powerIn?.Stop();
        _powerIn = sb;
        sb.Begin();
    }

    // ---- 性能控制遮罩（Windows 三档电源模式及 CPU 设置） ----

    private bool _perfOpen;
    private bool _perfBusy;      // 正在应用设置，防止重复触发
    private bool _perfTouched;   // 用户已操作面板：后台刷新不覆盖待应用选择和焦点
    private int _perfIndex;      // 0=最佳能效 1=平衡 2=最佳性能
    private bool _perfStateRefreshBusy;
    private int _perfSessionVersion;
    private PerformanceService.PerformanceState _perfSystemState = PerformanceService.PerformanceState.Unknown;
    private Storyboard? _perfIn;
    private Border[] _perfCards = [];
    private readonly List<Border> _perfSettingRows = [];
    private readonly List<Border> _perfPowerRows = [];
    private readonly List<Border> _perfCpuRows = [];
    private int _perfFocus;
    private int _perfLastColumn;       // 0=功耗列 1=CPU 列，用于从锁帧行向下进入上次停留的列
    private static string? _gpuName;   // 主显卡名称（WMI 查询一次后缓存）
    private PerformanceService.CpuSettingsState _perfCpuState = new(false, 0, false, 0);
    private bool _perfCpuSyncing;
    private bool _perfCpuLoading;
    private FrameLimitService.State _perfFrameState = new(false, "", 0, "正在检测锁帧后端…");
    private bool _perfFrameLoading, _perfFrameSyncing;
    private Slider? _perfFrameSlider;
    private TextBlock? _perfFrameRead;
    private Border? _perfFrameBrandBadge;
    private TextBlock? _perfFrameBrand;   // 全局锁帧标题旁的限帧后端标识（NVIDIA / AMD / intel / RTSS）
    private CpuPowerService.State _perfPowerState = new(false, false, "尚未启用", []);
    private bool _perfPowerLoading, _perfPowerSyncing;
    private Border? _perfPowerPill, _perfPowerDot;
    private readonly List<(Slider Slider, TextBlock Read)> _perfPowerControls = [];
    private int _perfFrequencyMhz;
    private Slider? _perfFrequencySlider;
    private TextBlock? _perfFrequencyRead;
    private Border? _perfBoostPill;
    private Border? _perfBoostDot;
    private bool? _perfBoostPending;   // null=未改动；true/false=待应用的睿频开关
    private bool _perfSaving;          // 正在写入设置，防止重复提交
    private ComboBox? _perfCoreMode;
    private bool _perfCoreSyncing;     // 打开面板时回填核心选项，避免误标“待应用”
    private Slider? _perfCoreSelectionSlider;
    private TextBlock? _perfCoreSelectionRead;
    private Canvas? _perfCoreSelectionTicks;
    private int[] _perfCoreSelectionSteps = [0];
    private PerformanceService.CoreSelectionState _perfCoreSelectionState = new(false, 0, 0, "正在读取核心停放设置…");
    private bool _perfCoreSelectionSyncing;
    private bool _perfCoreSelectionPending;
    private const string PerfCoreSelectionHint = "限制游戏最多可用的物理核心数，与核心调度重叠生效；最右端为自动。";
    private const string PerfModeHint = "自动=系统分配；性能/效率优先=优先用对应核心，繁忙时再开放另一类。";
    private readonly Dictionary<Border, Action> _perfActions = [];
    /// <summary>当前用手柄展开了下拉框的 ComboBox（展开期间方向键上下选、A/B 收起）</summary>
    private ComboBox? _perfOpenCombo;
    private readonly Dictionary<Border, Action<int>> _perfAdjusters = [];
    private readonly Dictionary<Border, (string Title, string Hint)> _perfRowHints = [];
    private Border? _perfFrameRow;
    private Border? _perfBoostRow;
    private Border? _perfFrequencyRow;
    private Border? _perfCoreSelectionRow;
    private Border? _perfHelpRow;
    private int _perfHelpFocus = -1;
    private bool _perfStatusActive;
    private string? _lastPerfStatusKey;
    private Storyboard? _perfStatusMotion;
    private Microsoft.UI.Xaml.DispatcherTimer? _perfStatusTimer;   // 面板内状态提示的自动恢复计时
    private bool _perfTelemetryLoading;
    private int _perfTelemetryVersion;
    private long _nextTelemetryAt;

    /// <summary>设备状态数值按数据类型着色：CPU 系暖色、GPU 系冷色、电池绿色、核心数中性；无数据弱化</summary>
    private static void Stamp(TextBlock target, double value, string unit, SolidColorBrush color)
    {
        var ok = double.IsFinite(value) && value >= 0;
        target.Text = ok ? $"{value:0.0} {unit}" : "—";
        target.Foreground = ok ? LauncherPageTheme.ReadableStatus(color) : TelemetryDimBrush;
    }

    private static readonly SolidColorBrush TelemetryCpuPowerBrush =
        new(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x9A, 0x4D));
    private static readonly SolidColorBrush TelemetryCpuTempBrush =
        new(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xB3, 0x66));
    private static readonly SolidColorBrush TelemetryCpuFreqBrush =
        new(Windows.UI.Color.FromArgb(0xFF, 0xF2, 0xC1, 0x4E));
    private static readonly SolidColorBrush TelemetryGpuPowerBrush =
        new(Windows.UI.Color.FromArgb(0xFF, 0x8E, 0x7B, 0xFF));
    private static readonly SolidColorBrush TelemetryGpuTempBrush =
        new(Windows.UI.Color.FromArgb(0xFF, 0xB9, 0xA2, 0xFF));
    private static readonly SolidColorBrush TelemetryGpuFreqBrush =
        new(Windows.UI.Color.FromArgb(0xFF, 0x7A, 0xB8, 0xFF));
    private static readonly SolidColorBrush TelemetryBatteryBrush =
        new(Windows.UI.Color.FromArgb(0xFF, 0x66, 0xE0, 0x8A));
    private static SolidColorBrush TelemetryDimBrush => LauncherPageTheme.MutedInk;

    /// <summary>未读取 / 读取失败：数值统一回到「—」并用弱化色，避免残留上一次颜色</summary>
    private void ClearTelemetryValues()
    {
        foreach (var block in new[]
                 {
                     PerfTelemetryPower, PerfTelemetryCpuTemp, PerfTelemetryGpuTemp,
                     PerfTelemetryCpuFreq, PerfTelemetryGpuPower, PerfTelemetryGpuFreq,
                     PerfTelemetryBatteryPower, PerfTelemetryCores
                 })
        {
            block.Text = "—";
            block.Foreground = TelemetryDimBrush;
        }
        PerfTelemetryPowerLabel.Text = "CPU 功耗";
        PerfTelemetryApuDetails.Visibility = Visibility.Collapsed;
        PerfTelemetryBatteryLabel.Text = "电池功耗";
    }

    private async Task RefreshDeviceStatusAsync()
    {
        var now = Environment.TickCount64;
        if (!_perfOpen || _perfTelemetryLoading || now < _nextTelemetryAt) return;
        _nextTelemetryAt = now + 3000;
        var version = _perfTelemetryVersion;
        _perfTelemetryLoading = true;
        try
        {
            var sample = await Task.Run(MonitorService.ReadDeviceStatus);
            if (!_perfOpen || version != _perfTelemetryVersion || sample is null) return;
            var power = sample.Apu?.ApuWatts ?? sample.CpuPower;
            PerfTelemetryPowerLabel.Text = sample.Apu == null ? "CPU 功耗" : "功耗";
            Stamp(PerfTelemetryPower, power, "W", TelemetryCpuPowerBrush);
            PerfTelemetryApuDetails.Visibility = sample.Apu == null ? Visibility.Collapsed : Visibility.Visible;
            if (sample.Apu is { } apu)
            {
                var cores = double.IsFinite(apu.CpuWatts) ? $"{apu.CpuWatts:0.0} W" : "—";
                var system = double.IsFinite(apu.SystemWatts) ? $"  ·  系统 {apu.SystemWatts:0.0} W" : "";
                PerfTelemetryApuDetails.Text = $"CPU 核心 {cores}{system}  ·  总功耗已包含核心和核显";
            }
            Stamp(PerfTelemetryCpuTemp, sample.CpuTemp, "°C", TelemetryCpuTempBrush);
            Stamp(PerfTelemetryGpuTemp, sample.GpuTemp, "°C", TelemetryGpuTempBrush);
            Stamp(PerfTelemetryCpuFreq, sample.CpuMhz / 1000, "GHz", TelemetryCpuFreqBrush);
            Stamp(PerfTelemetryGpuPower, sample.GpuPower, "W", TelemetryGpuPowerBrush);
            Stamp(PerfTelemetryGpuFreq, sample.GpuMhz, "MHz", TelemetryGpuFreqBrush);
            PerfTelemetryBatteryLabel.Text = sample.Charging ? "电池充电功率" : "电池功耗";
            Stamp(PerfTelemetryBatteryPower, sample.BatteryPower, "W", TelemetryBatteryBrush);
            UpdatePowerSourceIcons(sample.OnAc, sample.BatteryPercent);
            var topology = GameCpuService.Topology;
            if (topology.CoreCount > 0)
            {
                PerfTelemetryCores.Text = $"{topology.CoreCount} 核";
                PerfTelemetryCores.Foreground = LauncherPageTheme.MutedInk;
            }
            else
            {
                PerfTelemetryCores.Text = "—";
                PerfTelemetryCores.Foreground = TelemetryDimBrush;
            }
            var missing = 0;
            if (!double.IsFinite(power)) missing++;
            if (!double.IsFinite(sample.CpuTemp)) missing++;
            if (!double.IsFinite(sample.GpuTemp)) missing++;
            if (!double.IsFinite(sample.CpuMhz)) missing++;
            if (!double.IsFinite(sample.GpuPower)) missing++;
            if (!double.IsFinite(sample.GpuMhz)) missing++;
            if (!double.IsFinite(sample.BatteryPower)) missing++;
            PerfTelemetryHint.Text = missing == 0
                ? $"更新于 {DateTime.Now:HH:mm:ss}"
                : $"{DateTime.Now:HH:mm:ss} · {missing} 项不可用";
        }
        catch
        {
            if (_perfOpen && version == _perfTelemetryVersion)
            {
                ClearTelemetryValues();
                PerfTelemetryHint.Text = "读取失败，自动重试";
            }
        }
        finally { _perfTelemetryLoading = false; }
    }

    /// <summary>电源来源图标：只显示当前供电方式——插电显示插头图标，电池供电显示电池图标（按电量分档着色）；
    /// 随设备状态遥测每秒刷新，插拔电源时实时切换。</summary>
    private void UpdatePowerSourceIcons(bool onAc, double percent)
    {
        int? pct = double.IsFinite(percent) ? (int)Math.Round(Math.Clamp(percent, 0, 100)) : null;

        PerfAcBadge.Visibility = onAc ? Visibility.Visible : Visibility.Collapsed;
        PerfBatteryBadge.Visibility = onAc ? Visibility.Collapsed : Visibility.Visible;

        if (pct is { } value)
        {
            var (glyph, color) = BatteryService.Describe(value);
            PerfBatteryIcon.Glyph = glyph;
            PerfBatteryIcon.Foreground = LauncherPageTheme.ReadableStatus(new SolidColorBrush(color));
            PerfBatteryBadge.Background = new SolidColorBrush(
                Windows.UI.Color.FromArgb(0x33, color.R, color.G, color.B));
        }
        else
        {
            PerfBatteryIcon.Glyph = "\uE850";
            PerfBatteryIcon.Foreground = LauncherPageTheme.MutedInk;
            PerfBatteryBadge.Background = LauncherPageTheme.Surface;
        }
    }

    private void ShowPerformanceHelp(Border row)
    {
        _perfHelpRow = row;
        if (_perfStatusActive) return;
        ApplyPerformanceHelpText(row);
    }

    private void RestoreFocusedPerformanceHelp()
    {
        if (_perfStatusActive) return;
        var focused = _perfFocus >= 0 && _perfFocus < _perfSettingRows.Count ? _perfSettingRows[_perfFocus] : null;
        if (focused is not null) ShowPerformanceHelp(focused);
    }

    private const string PerfDefaultSubtitle = "电源方案与处理器性能设置";

    private void ResetPerformanceSubtitle()
    {
        _lastPerfStatusKey = null;
        PerfStatusIcon.Glyph = "\uE946";
        PerfStatusIcon.Foreground = LauncherPageTheme.MutedInk;
        PerfStatusTitleRun.Text = "";
        PerfStatusSepRun.Text = "";
        PerfStatusBodyRun.Text = PerfDefaultSubtitle;
        PerfStatusBodyRun.Foreground = LauncherPageTheme.MutedInk;
    }

    private void ApplyPerformanceHelpText(Border? row)
    {
        if (row is null)
        {
            ResetPerformanceSubtitle();
            return;
        }
        string? title = null;
        string? body = null;
        Windows.UI.Color badgeAccent = Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x9A, 0x4D);
        if (_perfRowHints.TryGetValue(row, out var entry))
        {
            title = entry.Title;
            body = entry.Hint;
            badgeAccent = _perfPowerRows.Contains(row)
                ? Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x9A, 0x4D)
                : _perfCpuRows.Contains(row)
                    ? Windows.UI.Color.FromArgb(0xFF, 0x7A, 0xB8, 0xFF)
                    : Windows.UI.Color.FromArgb(0xFF, 0x60, 0xC8, 0xFF);
        }
        else if (ReferenceEquals(row, PerfEco))
        {
            title = "最佳能效";
            body = "省电优先的 Windows 电源模式";
            badgeAccent = Windows.UI.Color.FromArgb(0xFF, 0x66, 0xE0, 0x8A);
        }
        else if (ReferenceEquals(row, PerfBalanced))
        {
            title = "平衡";
            body = "兼顾性能与功耗的 Windows 电源模式";
            badgeAccent = Windows.UI.Color.FromArgb(0xFF, 0x7A, 0xB8, 0xFF);
        }
        else if (ReferenceEquals(row, PerfPerformance))
        {
            title = "最佳性能";
            body = "性能优先的 Windows 电源模式";
            badgeAccent = Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x9A, 0x4D);
        }

        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(body))
        {
            ResetPerformanceSubtitle();
            return;
        }

        var key = $"{title}|{body}";
        var changed = !string.Equals(_lastPerfStatusKey, key, StringComparison.Ordinal);
        _lastPerfStatusKey = key;

        PerfStatusIcon.Glyph = "\uE946";
        PerfStatusIcon.Foreground = new SolidColorBrush(badgeAccent);
        PerfStatusTitleRun.Text = title;
        PerfStatusTitleRun.Foreground = LauncherPageTheme.Ink;
        PerfStatusSepRun.Text = " · ";
        PerfStatusBodyRun.Text = body;
        PerfStatusBodyRun.Foreground = LauncherPageTheme.MutedInk;
        if (changed) PlayPerfStatusMotion();
    }

    private void PlayPerfStatusMotion()
    {
        _perfStatusMotion?.Stop();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var sb = new Storyboard();
        var fade = new DoubleAnimation { From = 0.55, To = 1.0, Duration = new Duration(TimeSpan.FromMilliseconds(120)), EasingFunction = ease };
        Storyboard.SetTarget(fade, PerfSubtitleRow);
        Storyboard.SetTargetProperty(fade, "Opacity");
        sb.Children.Add(fade);
        _perfStatusMotion = sb;
        sb.Begin();
    }

    private void UpdatePerfRowHint(Border? row, string hint)
    {
        if (row is null || !_perfRowHints.TryGetValue(row, out var cur)) return;
        _perfRowHints[row] = (cur.Title, hint);
        if (!_perfStatusActive && ReferenceEquals(_perfHelpRow, row))
            ApplyPerformanceHelpText(row);
    }

    private void UpdateCoreSelectionHint(int count, bool pending = false)
    {
        if (_perfCoreSelectionRead is not null)
        {
            if (!_perfCoreSelectionState.Supported)
            {
                _perfCoreSelectionRead.Text = "—";
                _perfCoreSelectionRead.Foreground = LauncherPageTheme.MutedInk;
            }
            else
            {
                var label = count <= 0 ? "自动" : $"{count} 核";
                _perfCoreSelectionRead.Text = pending ? $"{label} · 待应用" : label;
                _perfCoreSelectionRead.Foreground = pending
                    ? LauncherPageTheme.Warning
                    : count <= 0
                        ? LauncherPageTheme.MutedInk
                        : LauncherPageTheme.ReadableStatus(TelemetryGpuFreqBrush);
            }
        }
        if (_perfCoreSelectionRow is null) return;
        var total = _perfCoreSelectionState.CoreCount;
        var text = !_perfCoreSelectionState.Supported
            ? _perfCoreSelectionState.Message
            : count <= 0
                ? PerfCoreSelectionHint
                : $"最多使用 {count} / {total} 个物理核心，与核心调度重叠生效；最右端为自动。";
        UpdatePerfRowHint(_perfCoreSelectionRow, text);
    }

    /// <summary>面板内可见的状态提示：直接显示在顶栏动态副标题行，短暂变色后自动恢复说明</summary>
    private void ShowPerformanceStatus(string text, bool warn)
    {
        _perfStatusActive = true;
        _lastPerfStatusKey = "status:" + text;
        PerfStatusIcon.Glyph = warn ? "\uE7BA" : "\uE73E";
        PerfStatusIcon.Foreground = warn ? LauncherPageTheme.Warning : LauncherPageTheme.Success;
        PerfStatusTitleRun.Text = "";
        PerfStatusSepRun.Text = "";
        PerfStatusBodyRun.Text = text;
        PerfStatusBodyRun.Foreground = warn ? LauncherPageTheme.Warning : LauncherPageTheme.Success;
        PlayPerfStatusMotion();
        if (_perfStatusTimer is null)
        {
            _perfStatusTimer = new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _perfStatusTimer.Tick += (_, _) => ClearPerformanceStatus();
        }
        _perfStatusTimer.Stop();
        _perfStatusTimer.Start();
    }

    private void ClearPerformanceStatus()
    {
        _perfStatusTimer?.Stop();
        _perfStatusMotion?.Stop();
        _perfStatusActive = false;
        if (_perfOpen && _perfHelpRow is not null)
            ApplyPerformanceHelpText(_perfHelpRow);
        else
            ResetPerformanceSubtitle();
    }

    /// <summary>读取主显卡名称：取显存最大的一块，失败时返回"—"</summary>
    private static string ReadGpuName()
    {
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(
                "SELECT Name, AdapterRAM FROM Win32_VideoController");
            var best = "";
            long bestRam = -1;
            foreach (var o in searcher.Get())
            {
                using var mo = (System.Management.ManagementObject)o;
                var name = mo["Name"]?.ToString();
                if (string.IsNullOrWhiteSpace(name)) continue;
                long ram = 0;
                try { if (mo["AdapterRAM"] is { } r) ram = Convert.ToInt64(r); } catch { }
                if (ram > bestRam) { bestRam = ram; best = name; }
            }
            return string.IsNullOrWhiteSpace(best) ? "—" : ShortGpuName(best);
        }
        catch { return "—"; }
    }

    /// <summary>显卡名称简称：去掉 NVIDIA/AMD/Intel 等冗余前缀与 (R)/(TM) 标记，保留型号核心信息</summary>
    private static string ShortGpuName(string name)
    {
        var s = name.Replace("(R)", "", StringComparison.OrdinalIgnoreCase)
                    .Replace("(TM)", "", StringComparison.OrdinalIgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
        // 前缀按长到短匹配，避免 "NVIDIA GeForce" 只剥掉 "NVIDIA"
        string[] prefixes =
        [
            "NVIDIA GeForce ", "NVIDIA ", "GeForce ",
            "AMD Radeon ", "AMD ", "Radeon ",
            "Intel Arc ", "Intel "
        ];
        foreach (var p in prefixes)
        {
            if (s.StartsWith(p, StringComparison.OrdinalIgnoreCase)) { s = s[p.Length..]; break; }
        }
        // 尾部 "Graphics" 属于冗余描述（如 Arc A770 Graphics），去掉后为空则保留
        var trimmed = s.EndsWith(" Graphics", StringComparison.OrdinalIgnoreCase)
            ? s[..^" Graphics".Length].TrimEnd() : s;
        return string.IsNullOrWhiteSpace(trimmed) ? s : trimmed;
    }

    private void BuildPerformanceSettingsUi()
    {
        _perfSettingRows.AddRange(_perfCards);

        // 小节标题：与「电源模式」统一比例（3×14 色条 + 13px 半粗弱化标题）
        void Section(StackPanel host, string title, Windows.UI.Color barColor)
        {
            host.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Margin = new Thickness(4, 2, 0, 0),
                Children =
                {
                    new Border
                    {
                        Width = 3, Height = 14, CornerRadius = new CornerRadius(1.5),
                        Background = new SolidColorBrush(barColor), VerticalAlignment = VerticalAlignment.Center
                    },
                    new TextBlock
                    {
                        Text = title, FontSize = 13, Foreground = LauncherPageTheme.MutedInk,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, CharacterSpacing = 40,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            });
        }

        // 滑块统一主题：细轨、主题进度与圆形手柄，收紧上下默认留白让卡片更精致
        void StyleSlider(Slider slider, Windows.UI.Color? accent = null)
        {
            var c = accent ?? Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x9A, 0x4D);
            var thumb = accent.HasValue
                ? Windows.UI.Color.FromArgb(0xFF, (byte)Math.Min(255, c.R + 24), (byte)Math.Min(255, c.G + 24), (byte)Math.Min(255, c.B + 24))
                : Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xB3, 0x66);
            slider.IsThumbToolTipEnabled = false;
            slider.Margin = new Thickness(0, -2, 0, -6);
            slider.Resources["SliderTrackFill"] = new SolidColorBrush(Windows.UI.Color.FromArgb(0x28, 0x80, 0x88, 0x99));
            slider.Resources["SliderTrackValueFill"] = new SolidColorBrush(c);
            slider.Resources["SliderThumbBackground"] = new SolidColorBrush(thumb);
            slider.Resources["SliderTrackFillDisabled"] = new SolidColorBrush(Windows.UI.Color.FromArgb(0x18, 0x80, 0x88, 0x99));
            slider.Resources["SliderTrackValueFillDisabled"] = new SolidColorBrush(Windows.UI.Color.FromArgb(0x59, c.R, c.G, c.B));
        }

        TextBlock Readout(string initial) => new()
        {
            Text = initial,
            FontSize = 12.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontFamily = new FontFamily("Consolas"),
            Foreground = LauncherPageTheme.MutedInk,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        Border Row(StackPanel host, string title, string hint, FrameworkElement control,
            bool inline = false, bool supported = true, FrameworkElement? headerRight = null, FrameworkElement? titleBadge = null)
        {
            var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(new TextBlock
            {
                Text = title, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
            if (titleBadge is not null)
            {
                titleBadge.VerticalAlignment = VerticalAlignment.Center;
                titleStack.Children.Add(titleBadge);
            }
            if (control is Control ctl) ctl.IsEnabled = supported;
            control.Opacity = supported ? 1 : 0.5;

            var line = new Grid { ColumnSpacing = 8 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.Children.Add(titleStack);
            var rightEl = inline ? control : headerRight;
            if (rightEl is not null)
            {
                rightEl.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(rightEl, 1);
                line.Children.Add(rightEl);
            }

            var content = new StackPanel { Spacing = inline ? 0 : 6 };
            content.Children.Add(line);
            if (!inline) content.Children.Add(control);

            var row = new Border
            {
                Padding = new Thickness(12, 9, 12, inline ? 9 : 8),
                CornerRadius = new CornerRadius(13),
                BorderThickness = new Thickness(1.5),
                Child = content
            };
            row.Tapped += (_, e) => { e.Handled = true; FocusPerformanceRow(row); };
            row.PointerEntered += (_, _) => ShowPerformanceHelp(row);
            row.PointerExited += (_, _) => RestoreFocusedPerformanceHelp();
            _perfSettingRows.Add(row);
            if (ReferenceEquals(host, PerfPowerSettings)) _perfPowerRows.Add(row);
            else if (ReferenceEquals(host, PerfCpuSettings)) _perfCpuRows.Add(row);
            host.Children.Add(row);
            _perfRowHints[row] = (title, hint);
            return row;
        }

        // 统一样式的全宽下拉框：自适应主题背景 + 细腻描边
        ComboBox Options(params string[] values)
        {
            var combo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                MinHeight = 32,
                Padding = new Thickness(10, 4, 8, 4),
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                Background = LauncherPageTheme.Card,
                BorderBrush = LauncherPageTheme.Border,
                FontSize = 12,
                IsTabStop = false, UseSystemFocusVisuals = false,
                VerticalAlignment = VerticalAlignment.Center
            };
            foreach (var value in values) combo.Items.Add(value);
            combo.SelectedIndex = 0;
            combo.DropDownOpened += (_, _) => _perfOpenCombo = combo;
            combo.DropDownClosed += OnPerformanceComboClosed;
            return combo;
        }
        // 紧凑开关：38×20 胶囊 + 14px 圆点
        FrameworkElement Toggle()
        {
            var pill = new Border
            {
                Width = 38, Height = 20, CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x22, 0x80, 0x88, 0x99)),
                BorderBrush = LauncherPageTheme.Border,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center
            };
            pill.Child = new Border
            {
                Width = 14, Height = 14, CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xEE, 0xFF, 0xFF, 0xFF)),
                Margin = new Thickness(2, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            return pill;
        }

        var warmAccent = Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x9A, 0x4D);
        var coolAccent = Windows.UI.Color.FromArgb(0xFF, 0x7A, 0xB8, 0xFF);

        _perfFrameSlider = new Slider { Minimum = 29, Maximum = 144, Value = 29, StepFrequency = 1, IsTabStop = false, UseSystemFocusVisuals = false, IsEnabled = false };
        StyleSlider(_perfFrameSlider, warmAccent);
        _perfFrameRead = Readout("检测中…");
        _perfFrameBrand = new TextBlock
        {
            FontSize = 10,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            CharacterSpacing = 25,
            VerticalAlignment = VerticalAlignment.Center
        };
        _perfFrameBrandBadge = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Background = LauncherPageTheme.Card,
            BorderBrush = LauncherPageTheme.Border,
            BorderThickness = new Thickness(1),
            Child = _perfFrameBrand,
            Visibility = Visibility.Collapsed
        };
        var frameRow = Row(PerfGlobalSettings, "全局锁帧", "驱动限帧优先，其次 RTSS", _perfFrameSlider,
            headerRight: _perfFrameRead, titleBadge: _perfFrameBrandBadge);
        _perfFrameRow = frameRow;
        _perfFrameSlider.ValueChanged += (_, _) =>
        {
            if (_perfFrameSyncing) return;
            _perfFrameRead.Text = (_perfFrameSlider.Value < _perfFrameState.Minimum ? "关闭" : $"{_perfFrameSlider.Value:0} FPS") + " · 待应用";
            _perfFrameRead.Foreground = LauncherPageTheme.Warning;
        };
        _perfAdjusters[frameRow] = dir =>
        {
            if (_perfFrameSlider.IsEnabled && !_perfBusy && !_perfFrameLoading)
                _perfFrameSlider.Value = Math.Clamp(_perfFrameSlider.Value + dir * _perfFrameState.Step, _perfFrameSlider.Minimum, _perfFrameSlider.Maximum);
        };
        ApplyOnPointerRelease(_perfFrameSlider);

        Section(PerfPowerSettings, "功耗控制", warmAccent);
        _perfPowerPill = (Border)Toggle();
        _perfPowerDot = (Border)_perfPowerPill.Child;
        var powerRow = Row(PerfPowerSettings, "设备功耗", "启用后授权管理员读取，不自动改写", _perfPowerPill, inline: true);
        _perfActions[powerRow] = ToggleCpuPower;
        _perfPowerPill.Tapped += (_, e) => { e.Handled = true; FocusPerformanceRow(powerRow); ToggleCpuPower(); };
        foreach (var title in new[] { "持续功耗 TDP / PL1", "短时功耗 SPPT / PL2", "瞬时功耗 FPPT" })
        {
            var slider = new Slider { Minimum = 1, Maximum = 100, Value = 15, StepFrequency = 1, IsEnabled = false, IsTabStop = false, UseSystemFocusVisuals = false };
            StyleSlider(slider, warmAccent);
            var read = Readout("未启用");
            var row = Row(PerfPowerSettings, title, "CPU 原生限制，不代表整机功耗", slider, headerRight: read);
            _perfPowerControls.Add((slider, read));
            slider.ValueChanged += (_, _) =>
            {
                if (_perfPowerSyncing) return;
                read.Text = $"{slider.Value:0} W · 待应用";
                read.Foreground = LauncherPageTheme.Warning;
            };
            ApplyOnPointerRelease(slider);
            _perfAdjusters[row] = dir => { if (slider.IsEnabled && !_perfBusy && !_perfPowerLoading) slider.Value = Math.Clamp(slider.Value + dir, slider.Minimum, slider.Maximum); };
        }

        Section(PerfCpuSettings, "CPU 调度", coolAccent);
        _perfBoostPill = (Border)Toggle();
        _perfBoostDot = (Border)_perfBoostPill.Child;
        var boostRow = Row(PerfCpuSettings, "CPU 睿频", "正在读取系统设置…", _perfBoostPill, inline: true);
        _perfBoostRow = boostRow;
        _perfActions[boostRow] = ToggleBoost;
        _perfBoostPill.Tapped += (_, e) =>
        {
            e.Handled = true;
            FocusPerformanceRow(boostRow);
            ToggleBoost();
        };
        _perfFrequencySlider = new Slider
        {
            Minimum = 0.9, Maximum = 5, Value = 0.9, StepFrequency = 0.1,
            IsTabStop = false, UseSystemFocusVisuals = false, IsEnabled = false
        };
        StyleSlider(_perfFrequencySlider, coolAccent);
        _perfFrequencyRead = Readout("—");
        var frequencyRow = Row(PerfCpuSettings, "CPU 最高频率", "正在读取系统设置…", _perfFrequencySlider, headerRight: _perfFrequencyRead);
        _perfFrequencyRow = frequencyRow;
        _perfFrequencySlider.ValueChanged += (_, e) =>
        {
            if (_perfCpuSyncing) return;
            _perfFrequencyMhz = e.NewValue < 0.95 ? 0 : (int)Math.Round(e.NewValue * 10) * 100;
            _perfFrequencyRead.Text = _perfFrequencyMhz == 0 ? "不限制 · 待应用" : $"{_perfFrequencyMhz / 1000.0:0.0} GHz · 待应用";
            _perfFrequencyRead.Foreground = LauncherPageTheme.Warning;
        };
        _perfAdjusters[frequencyRow] = dir =>
        {
            if (_perfFrequencySlider.IsEnabled)
                _perfFrequencySlider.Value = Math.Clamp(_perfFrequencySlider.Value + dir * 0.1, 0.9, 5);
        };
        ApplyOnPointerRelease(_perfFrequencySlider);
        var topology = GameCpuService.Topology;
        var settings = SettingsService.Current;
        var coreMode = Options("自动", "性能优先", "效率优先");
        coreMode.SelectedIndex = topology.Hybrid && Enum.IsDefined(settings.GameCoreMode) ? (int)settings.GameCoreMode : 0;
        var canChooseMode = topology.Supported && topology.Hybrid;
        var modeRow = Row(PerfCpuSettings, "核心调度",
            topology.Hybrid ? PerfModeHint : (topology.Supported ? "当前设备只有同类核心，仅支持自动" : "系统不支持核心调度"),
            coreMode, supported: canChooseMode);
        _perfCoreMode = coreMode;
        _perfAdjusters[modeRow] = dir =>
        {
            if (coreMode.IsEnabled && !_perfBusy && !_perfCpuLoading)
                coreMode.SelectedIndex = Math.Clamp(coreMode.SelectedIndex + dir, 0, 2);
        };
        // A 键打开下拉框（展开后方向键上下选、A/B 收起）
        if (canChooseMode) _perfActions[modeRow] = () => OpenPerformanceCombo(coreMode);
        else _perfActions[modeRow] = () => ShowPerformanceStatus(topology.Supported
            ? "当前设备只有同类核心，仅支持自动"
            : "系统不支持核心调度", warn: true);
        coreMode.SelectionChanged += (_, _) =>
        {
            if (_perfBusy || _perfCoreSyncing) return;
            if (_perfOpenCombo is null) QueuePerfAutoApply();
        };

        _perfCoreSelectionSlider = new Slider
        {
            Minimum = 0, Maximum = 0, Value = 0, StepFrequency = 1,
            SnapsTo = Microsoft.UI.Xaml.Controls.Primitives.SliderSnapsTo.StepValues,
            IsTabStop = false, UseSystemFocusVisuals = false, IsEnabled = false
        };
        StyleSlider(_perfCoreSelectionSlider, coolAccent);
        _perfCoreSelectionRead = Readout("—");
        var coreSelectionBody = new StackPanel { Spacing = 4 };
        coreSelectionBody.Children.Add(_perfCoreSelectionSlider);
        _perfCoreSelectionTicks = new Canvas { Height = 20, IsHitTestVisible = false, Margin = new Thickness(0, 2, 0, 0) };
        coreSelectionBody.Children.Add(_perfCoreSelectionTicks);
        _perfCoreSelectionSlider.Loaded += (_, _) => RenderCoreSelectionTicks();
        _perfCoreSelectionTicks.SizeChanged += (_, _) => RenderCoreSelectionTicks();
        var coreSelectionRow = Row(PerfCpuSettings, "核心选择", PerfCoreSelectionHint, coreSelectionBody, headerRight: _perfCoreSelectionRead);
        _perfCoreSelectionRow = coreSelectionRow;
        _perfCoreSelectionSlider.ValueChanged += (_, e) =>
        {
            if (_perfCoreSelectionSyncing) return;
            _perfCoreSelectionPending = true;
            var idx = Math.Clamp((int)Math.Round(e.NewValue), 0, Math.Max(0, _perfCoreSelectionSteps.Length - 1));
            if (idx < _perfCoreSelectionSteps.Length)
                UpdateCoreSelectionHint(_perfCoreSelectionSteps[idx], pending: true);
        };
        _perfAdjusters[coreSelectionRow] = dir =>
        {
            if (_perfCoreSelectionSlider.IsEnabled && !_perfBusy && !_perfSaving && !_perfCpuLoading)
                _perfCoreSelectionSlider.Value = Math.Clamp(_perfCoreSelectionSlider.Value + dir,
                    _perfCoreSelectionSlider.Minimum, _perfCoreSelectionSlider.Maximum);
        };
        ApplyOnPointerRelease(_perfCoreSelectionSlider);
    }

    /// <summary>按真实滑块档位绘制核心数；首末刻度以滑块手柄中心对齐。</summary>
    private void RenderCoreSelectionTicks()
    {
        if (_perfCoreSelectionTicks == null || _perfCoreSelectionSlider == null) return;
        var host = _perfCoreSelectionTicks;
        host.Children.Clear();
        var width = host.ActualWidth;
        if (width <= 0 || !_perfCoreSelectionState.Supported) return;
        var inset = 10.0; // WinUI 默认手柄宽度20；模板已加载时取实际值。
        FrameworkElement? FindThumb(DependencyObject root)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is FrameworkElement { Name: "HorizontalThumb" } thumb) return thumb;
                var found = FindThumb(child);
                if (found != null) return found;
            }
            return null;
        }
        if (FindThumb(_perfCoreSelectionSlider) is { ActualWidth: > 0 } thumb)
            inset = thumb.ActualWidth / 2;
        var count = _perfCoreSelectionSteps.Length;
        for (var i = 0; i < count; i++)
        {
            var x = count == 1 ? width / 2 : inset + (width - 2 * inset) * i / (count - 1);
            var mark = new Border
            {
                Width = 1, Height = 4,
                Background = LauncherPageTheme.Border
            };
            Canvas.SetLeft(mark, x - 0.5);
            host.Children.Add(mark);
            var cores = _perfCoreSelectionSteps[i];
            var label = new TextBlock
            {
                Text = cores == 0 ? "自动" : $"{cores}核",
                FontSize = 9.5, Foreground = LauncherPageTheme.MutedInk, TextAlignment = TextAlignment.Center
            };
            label.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(label, Math.Clamp(x - label.DesiredSize.Width / 2, 0, Math.Max(0, width - label.DesiredSize.Width)));
            Canvas.SetTop(label, 6);
            host.Children.Add(label);
        }
    }

    private DispatcherTimer? _perfAutoApplyTimer;

    private void QueuePerfAutoApply()
    {
        if (!_perfOpen) return;
        if (_perfAutoApplyTimer is null)
        {
            _perfAutoApplyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(950) };
            _perfAutoApplyTimer.Tick += (_, _) =>
            {
                _perfAutoApplyTimer?.Stop();
                if (!_perfOpen || _perfSaving || _perfBusy) return;
                _ = SavePerformanceAsync(false);
            };
        }
        ShowPerformanceStatus("待应用 · 停止调整后自动生效", warn: false);
        _perfAutoApplyTimer.Stop();
        _perfAutoApplyTimer.Start();
    }

    private void CancelPerfAutoApply() => _perfAutoApplyTimer?.Stop();

    /// <summary>触屏/鼠标松开滑杆后统一延时写入，连续调整多项时合并为一次应用；手柄仍可按 A 立即应用</summary>
    private void ApplyOnPointerRelease(Slider slider)
    {
        // 触屏拖动的指针由内部 Thumb 捕获，PointerReleased/CaptureLost 会被标记为已处理，
        // 必须用 handledEventsToo 才能收到，否则松手后一直停留在“待应用”
        slider.AddHandler(UIElement.PointerReleasedEvent,
            new PointerEventHandler((_, _) => QueuePerfAutoApply()), true);
        slider.AddHandler(UIElement.PointerCaptureLostEvent,
            new PointerEventHandler((_, _) => QueuePerfAutoApply()), true);
        // 拖动过程中取消待确认，只有真正停下才写入
        slider.AddHandler(UIElement.PointerPressedEvent,
            new PointerEventHandler((_, _) => CancelPerfAutoApply()), true);
        slider.AddHandler(UIElement.PointerMovedEvent,
            new PointerEventHandler((_, _) => CancelPerfAutoApply()), true);
    }

    private void RenderCpuPower()
    {
        _perfPowerSyncing = true;
        try
        {
            bool on = _perfPowerState.Enabled;
            _perfPowerPill!.Opacity = _perfPowerLoading ? 0.5 : 1;
            _perfPowerPill.Background = new SolidColorBrush(on
                ? Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x9A, 0x4D)
                : Windows.UI.Color.FromArgb(0x22, 0x80, 0x88, 0x99));
            _perfPowerDot!.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            _perfPowerDot.Margin = on ? new Thickness(0, 0, 2, 0) : new Thickness(2, 0, 0, 0);
            for (int i = 0; i < _perfPowerControls.Count; i++)
            {
                var c = _perfPowerControls[i];
                var limit = i < _perfPowerState.Limits.Length ? _perfPowerState.Limits[i] : null;
                c.Slider.IsEnabled = limit is { Writable: true } && !_perfBusy && !_perfPowerLoading;
                if (limit != null)
                {
                    c.Slider.Minimum = limit.Minimum;
                    c.Slider.Maximum = Math.Max(limit.Minimum, limit.Maximum);
                    c.Slider.Value = Math.Clamp(limit.Watts, c.Slider.Minimum, c.Slider.Maximum);
                    c.Read.Text = $"{limit.Watts:0.#} W";
                    c.Read.Foreground = LauncherPageTheme.ReadableStatus(TelemetryCpuPowerBrush);
                }
                else
                {
                    c.Read.Text = on ? "不支持" : "未启用";
                    c.Read.Foreground = LauncherPageTheme.MutedInk;
                }
            }
        }
        finally { _perfPowerSyncing = false; }
    }

    private async Task RefreshCpuPowerAsync()
    {
        if (_perfPowerLoading) return;
        _perfPowerLoading = true;
        try { _perfPowerState = await Task.Run(CpuPowerService.Read); }
        finally { _perfPowerLoading = false; RenderCpuPower(); }
    }

    /// <summary>保存当前生效的功耗限制，并注册登录时静默写回硬件的计划任务（重启后自动恢复）</summary>
    private async Task SaveCpuPowerSettingsAsync(PowerProfile? profile = null)
    {
        profile ??= PowerProfileService.Active;
        var state = await Task.Run(CpuPowerService.Read);
        if (!state.Enabled || state.Limits.Length == 0) return;
        // 读回值为 0 说明本机 RAPL 寄存器未暴露真实限制（走 MMIO 等），
        // 不能把 0 当成目标写进设置，否则重启后会丢失接管状态
        if (state.Limits[0].Watts < 1) return;
        CpuPowerAutoApply.RememberOriginals(state);
        var pl1 = (int)Math.Round(state.Limits[0].Watts);
        var pl2 = state.Limits.Length > 1 ? (int)Math.Round(state.Limits[1].Watts) : 0;
        var fppt = state.Limits.Length > 2 ? (int)Math.Round(state.Limits[2].Watts) : 0;
        SettingsService.Update(s =>
        {
            s.CpuPowerPl1 = pl1;
            s.CpuPowerPl2 = pl2;
            s.CpuPowerFppt = fppt;
            s.CpuPowerTakeover = true;
            profile.CpuPowerPl1 = pl1;
            profile.CpuPowerPl2 = pl2;
            profile.CpuPowerFppt = fppt;
            profile.CpuPowerEnabled = true;
        });
        var task = await Task.Run(CpuPowerService.EnsureAutoApplyTask);
        DebugLog.Write($"[功耗] 保存目标 PL1={pl1} PL2={pl2} FPPT={fppt} 助手={(CpuPowerService.Active ? "已连接" : "未连接")} "
            + $"开机自动恢复={task.Ok} {task.Message}");
        if (!task.Ok) ShowToast("已保存，但开机恢复未注册：" + task.Message, ToastKind.Warning);
    }

    private async void ToggleCpuPower()
    {
        if (!_perfOpen || _perfBusy || _perfSaving || _perfPowerLoading) return;
        _perfPowerLoading = true;
        RenderCpuPower();
        try
        {
            var disabling = _perfPowerState.Enabled;
            var result = disabling
                ? await CpuPowerService.DisableAsync()
                : await Task.Run(CpuPowerService.Enable);
            _perfPowerState = await Task.Run(CpuPowerService.Read);
            ShowToast(result.Message, result.Ok ? ToastKind.Success : ToastKind.Warning);
        }
        catch (Exception ex)
        {
            DebugLog.Write("[功耗] 切换接管失败：" + ex.Message);
            _perfPowerState = await Task.Run(CpuPowerService.Read);
            ShowToast("功耗接管切换未完成，请检查设置能否保存", ToastKind.Warning);
        }
        finally { _perfPowerLoading = false; RenderCpuPower(); }
    }

    private async void ApplyCpuPower(int index)
    {
        var profile = PowerProfileService.Active;
        if (!_perfOpen || _perfBusy || _perfPowerLoading) return;
        if (index >= _perfPowerState.Limits.Length || !_perfPowerState.Limits[index].Writable)
        { ShowToast("功耗接口不可写，请先启用或检查固件", ToastKind.Warning); return; }
        double watts = _perfPowerControls[index].Slider.Value;
        _perfBusy = true;
        RenderCpuPower();
        try
        {
            var result = await Task.Run(() => CpuPowerService.Apply(index, watts));
            _perfPowerState = await Task.Run(CpuPowerService.Read);
            bool confirmed = result.Ok && index < _perfPowerState.Limits.Length
                && (Math.Abs(_perfPowerState.Limits[index].Watts - watts) <= 0.25
                    || (index == 1 && _perfPowerState.Limits[index].Watts >= watts - 0.25
                        && _perfPowerState.Limits[index].Watts <= watts + 1.25));
            ShowToast(confirmed || !result.Ok ? result.Message : "未读到目标值，请检查固件或助手", confirmed ? ToastKind.Success : ToastKind.Warning);
            if (confirmed) await SaveCpuPowerSettingsAsync(profile);
        }
        finally { _perfBusy = false; RenderCpuPower(); }
    }

    private async Task RefreshFrameLimitAsync()
    {
        if (_perfFrameLoading) return;
        _perfFrameLoading = true;
        _perfFrameSlider!.IsEnabled = false;
        try
        {
            _perfFrameState = await Task.Run(FrameLimitService.Read);
            _perfFrameSyncing = true;
            int min = _perfFrameState.Minimum, max = _perfFrameState.Maximum, step = _perfFrameState.Step;
            _perfFrameSlider.Minimum = min - step;
            _perfFrameSlider.Maximum = max;
            _perfFrameSlider.StepFrequency = step;
            _perfFrameSlider.Value = _perfFrameState.Fps == 0 ? min - step : Math.Clamp(_perfFrameState.Fps, min, max);
            _perfFrameRead!.Text = !_perfFrameState.Supported ? "不可用"
                : _perfFrameState.Fps == 0 ? "关闭" : $"{_perfFrameState.Fps} FPS";
            _perfFrameRead.Foreground = !_perfFrameState.Supported || _perfFrameState.Fps == 0
                ? LauncherPageTheme.MutedInk
                : LauncherPageTheme.ReadableStatus(TelemetryCpuPowerBrush);
            // 标题旁同步当前限帧后端徽标（与磁贴同一品牌色）
            if (_perfFrameBrand != null && _perfFrameBrandBadge != null)
            {
                var (brandText, brandColor, _) = TileStyle.BackendBrand(_perfFrameState.Backend);
                _perfFrameBrand.Text = brandText;
                _perfFrameBrand.Foreground = new SolidColorBrush(brandColor);
                _perfFrameBrandBadge.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x22, brandColor.R, brandColor.G, brandColor.B));
                _perfFrameBrandBadge.BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x48, brandColor.R, brandColor.G, brandColor.B));
                _perfFrameBrandBadge.Visibility = _perfFrameState.Supported && brandText.Length > 0
                    ? Visibility.Visible : Visibility.Collapsed;
            }
            UpdatePerfRowHint(_perfFrameRow, string.IsNullOrWhiteSpace(_perfFrameState.Message)
                ? "驱动限帧优先，其次 RTSS" : _perfFrameState.Message);
        }
        finally
        {
            _perfFrameSyncing = _perfFrameLoading = false;
            _perfFrameSlider.IsEnabled = _perfFrameState.Supported && !_perfBusy;
        }
    }

    private async Task RefreshCpuControlsAsync()
    {
        if (_perfCpuLoading) return;
        _perfCpuLoading = true;
        if (_perfFrequencySlider != null) _perfFrequencySlider.IsEnabled = false;
        if (_perfCoreSelectionSlider != null) _perfCoreSelectionSlider.IsEnabled = false;
        try
        {
            _perfCpuState = await Task.Run(PerformanceService.GetCpuSettings);
            var topology = GameCpuService.Topology;
            _perfCoreSelectionState = new(topology.Supported, topology.CoreCount,
                SettingsService.Current.GameCoreCount, topology.Message);
            _perfCoreSelectionSyncing = true;
            try
            {
                int total = _perfCoreSelectionState.CoreCount;
                var steps = new List<int>();
                for (long cores = 1; cores < total; cores *= 2) steps.Add((int)cores);
                steps.Add(0); // 最右端只表示自动，不重复列出最大核心数。
                _perfCoreSelectionSteps = steps.ToArray();
                int selected = _perfCoreSelectionState.SelectedCount;
                if (_perfCoreSelectionSlider != null)
                {
                    _perfCoreSelectionSlider.Maximum = _perfCoreSelectionSteps.Length - 1;
                    var selectedIndex = Array.IndexOf(_perfCoreSelectionSteps, selected >= total ? 0 : selected);
                    if (selectedIndex < 0)
                        selectedIndex = Enumerable.Range(0, _perfCoreSelectionSteps.Length)
                            .OrderBy(i => Math.Abs((_perfCoreSelectionSteps[i] == 0 ? total : _perfCoreSelectionSteps[i]) - selected)).First();
                    _perfCoreSelectionSlider.Value = selectedIndex;
                }
                RenderCoreSelectionTicks();
                UpdateCoreSelectionHint(selected);
                _perfCoreSelectionPending = false;
            }
            finally { _perfCoreSelectionSyncing = false; }
            _perfFrequencyMhz = _perfCpuState.MaxFrequencyMhz;
            _perfCpuSyncing = true;
            if (_perfFrequencySlider != null)
                _perfFrequencySlider.Value = _perfFrequencyMhz == 0 ? 0.9 : Math.Clamp(_perfFrequencyMhz / 1000.0, 1, 5);
            if (_perfFrequencyRead != null)
            {
                _perfFrequencyRead.Text = !_perfCpuState.FrequencySupported ? "—" : _perfFrequencyMhz == 0 ? "不限制" : $"{_perfFrequencyMhz / 1000.0:0.0} GHz";
                _perfFrequencyRead.Foreground = !_perfCpuState.FrequencySupported || _perfFrequencyMhz == 0
                    ? LauncherPageTheme.MutedInk
                    : LauncherPageTheme.ReadableStatus(TelemetryGpuFreqBrush);
            }
            RenderBoostToggle();
            UpdatePerfRowHint(_perfBoostRow, _perfCpuState.BoostSupported ? "保存后写入当前电源方案" : "系统不支持睿频设置");
            UpdatePerfRowHint(_perfFrequencyRow, _perfCpuState.FrequencySupported ? "最左端不限制 · 1–5 GHz" : "系统不支持频率设置");
        }
        finally
        {
            _perfCpuSyncing = false;
            _perfCpuLoading = false;
            if (_perfFrequencySlider != null) _perfFrequencySlider.IsEnabled = _perfCpuState.FrequencySupported && !_perfBusy;
            if (_perfCoreSelectionSlider != null) _perfCoreSelectionSlider.IsEnabled = _perfCoreSelectionState.Supported && _perfCoreSelectionSteps.Length > 1 && !_perfBusy;
        }
    }

    /// <summary>睿频开关视觉：优先显示待应用值，未改动时显示系统当前值</summary>
    private void RenderBoostToggle()
    {
        if (_perfBoostPill is null || _perfBoostDot is null) return;
        var on = _perfBoostPending ?? (_perfCpuState.BoostSupported && _perfCpuState.BoostMode != 0);
        _perfBoostPill.Opacity = _perfCpuState.BoostSupported ? 1 : 0.5;
        _perfBoostPill.Background = new SolidColorBrush(on
            ? Windows.UI.Color.FromArgb(0xFF, 0x7A, 0xB8, 0xFF)
            : Windows.UI.Color.FromArgb(0x22, 0x80, 0x88, 0x99));
        _perfBoostDot.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        _perfBoostDot.Margin = on ? new Thickness(0, 0, 2, 0) : new Thickness(2, 0, 0, 0);
    }

    /// <summary>睿频开关：切换后立即写入（触屏点击或手柄 A 都直接生效）</summary>
    private void ToggleBoost()
    {
        if (!_perfOpen || _perfBusy || _perfSaving || _perfCpuLoading) return;
        if (!_perfCpuState.BoostSupported)
        {
            ShowToast("当前系统未提供睿频设置", ToastKind.Warning);
            return;
        }
        _perfBoostPending = !(_perfBoostPending ?? (_perfCpuState.BoostMode != 0));
        RenderBoostToggle();
        QueuePerfAutoApply();
    }

    /// <summary>把面板当前显示的所有参数保存到当前供电方式（插电 / 电池）的配置里</summary>
    private void CapturePowerProfile()
    {
        var powerMode = _perfSystemState.Available && _perfIndex is >= 0 and <= 2 ? _perfIndex : -1;
        var frameFps = _perfFrameState.Supported && _perfFrameSlider is not null
            ? (_perfFrameSlider.Value < _perfFrameState.Minimum ? 0 : (int)Math.Round(_perfFrameSlider.Value))
            : -1;

        var powerEnabled = _perfPowerState.Enabled && _perfPowerState.Limits.Length > 0;
        var pl1 = powerEnabled && _perfPowerControls.Count > 0 ? (int)Math.Round(_perfPowerControls[0].Slider.Value) : 0;
        var pl2 = powerEnabled && _perfPowerControls.Count > 1 ? (int)Math.Round(_perfPowerControls[1].Slider.Value) : 0;
        var fppt = powerEnabled && _perfPowerControls.Count > 2 ? (int)Math.Round(_perfPowerControls[2].Slider.Value) : 0;

        var boost = _perfCpuState.BoostSupported
            ? ((_perfBoostPending ?? (_perfCpuState.BoostMode != 0)) ? 2 : 0)
            : -1;
        var frequency = _perfCpuState.FrequencySupported ? _perfFrequencyMhz : -1;

        var topology = GameCpuService.Topology;
        var coreModeCaptured = topology.Supported && topology.Hybrid && _perfCoreMode is { SelectedIndex: >= 0 };
        var coreMode = coreModeCaptured ? (GameCoreMode)_perfCoreMode!.SelectedIndex : GameCoreMode.Auto;

        PowerProfileService.CaptureFromPanel(powerMode, frameFps, powerEnabled, pl1, pl2, fppt,
            boost, frequency, coreMode, coreModeCaptured,
            _perfCoreSelectionState.Supported ? _perfCoreSelectionSteps[(int)Math.Round(_perfCoreSelectionSlider?.Value ?? 0)] : -1);
    }

    /// <summary>一次写入所有待应用修改；closeOnSuccess=false 时（触屏即时生效）不关闭面板</summary>
    private async Task SavePerformanceAsync(bool closeOnSuccess = true)
    {
        var profile = PowerProfileService.Active;
        var onAc = PowerProfileService.OnAc;
        if (!_perfOpen || _perfBusy || _perfSaving || _perfCpuLoading || _perfPowerLoading || _perfFrameLoading) return;
        CancelPerfAutoApply();
        _perfSaving = true;
        PerfSettingsScroll.IsHitTestVisible = false;
        var failures = new List<string>();
        var changed = 0;
        var boostFailed = false;
        try
        {
            // 0) 按设置保存到共用配置或当前供电配置，供插拔电源时后台重放
            CapturePowerProfile();

            // 1) Windows 电源模式
            if (_perfSystemState.Available && _perfIndex is >= 0 and <= 2 && (int)_perfSystemState.Level != _perfIndex)
            {
                changed++;
                var (ok, message) = await Task.Run(() => PerformanceService.ApplyLevel((PerformanceLevel)_perfIndex));
                if (!ok) failures.Add(message);
            }

            // 2) 全局锁帧
            if (_perfFrameState.Supported && _perfFrameSlider is not null)
            {
                var fps = _perfFrameSlider.Value < _perfFrameState.Minimum ? 0 : (int)Math.Round(_perfFrameSlider.Value);
                if (fps != _perfFrameState.Fps || (fps > 0 && _perfFrameState.Backend == "RTSS"))
                {
                    changed++;
                    var (ok, message) = await Task.Run(() => FrameLimitService.Apply(_perfFrameState, fps, false));
                    if (!ok) failures.Add(message);
                }
            }

            // 3) CPU 功耗限制：持续功耗变化时，短时 / 瞬时按当前比例自动跟随，
            //    并始终保证 PL1 ≤ PL2 ≤ FPPT；写入顺序先升后降，避免中间状态被固件拒绝
            if (_perfPowerState.Enabled && _perfPowerState.Limits.Length > 0)
            {
                var limits = _perfPowerState.Limits;
                var values = new double[limits.Length];
                var touched = new bool[limits.Length];
                for (var i = 0; i < limits.Length; i++)
                {
                    var hasSlider = i < _perfPowerControls.Count;
                    values[i] = hasSlider ? _perfPowerControls[i].Slider.Value : limits[i].Watts;
                    touched[i] = hasSlider && limits[i].Writable && Math.Abs(values[i] - limits[i].Watts) > 0.05;
                }
                // 持续功耗改了而短时没手动改：短时按当前比例跟着抬高（至少不低于持续功耗）
                if (touched[0] && limits.Length > 1 && limits[1].Writable && !touched[1])
                {
                    var ratio = limits[0].Watts > 0.5 ? limits[1].Watts / limits[0].Watts : 1.25;
                    values[1] = Math.Clamp(Math.Round(values[0] * Math.Max(1, ratio)),
                        limits[1].Minimum, limits[1].Maximum);
                }
                // 瞬时同理：跟随新的短时功耗
                if (limits.Length > 2 && limits[2].Writable && !touched[2] && (touched[0] || touched[1]))
                {
                    var ratio = limits[1].Watts > 0.5 ? limits[2].Watts / limits[1].Watts : 1.5;
                    values[2] = Math.Clamp(Math.Round(values[1] * Math.Max(1, ratio)),
                        limits[2].Minimum, limits[2].Maximum);
                }
                // 兜底排序：保持 PL1 ≤ PL2 ≤ FPPT
                for (var i = 1; i < limits.Length; i++) values[i] = Math.Max(values[i], values[i - 1]);

                var targets = Enumerable.Range(0, limits.Length)
                    .Where(i => limits[i].Writable && Math.Abs(values[i] - limits[i].Watts) > 0.05)
                    .Select(i => (Index: i, Watts: values[i]))
                    .ToArray();
                changed += targets.Length;
                var (powerOk, powerMessage) = await ApplyPowerLimitsAsync(
                    targets, limits.Select(l => l.Watts).ToArray());
                if (!powerOk) failures.Add(powerMessage);
                else if (targets.Length > 0) await SaveCpuPowerSettingsAsync(profile); // 记住目标值，重启后自动写回
            }

            // 4) CPU 睿频 / 最高频率
            if (_perfBoostPending is bool boostWanted && boostWanted != (_perfCpuState.BoostMode != 0))
            {
                changed++;
                var (ok, message) = await Task.Run(() => PerformanceService.ApplyCpuSetting(true, boostWanted ? 2 : 0, onAc));
                boostFailed = !ok;
                if (!ok) failures.Add(message);
            }
            if (_perfCpuState.FrequencySupported && _perfFrequencyMhz != _perfCpuState.MaxFrequencyMhz)
            {
                changed++;
                var (ok, message) = await Task.Run(() => PerformanceService.ApplyCpuSetting(false, _perfFrequencyMhz, onAc));
                if (!ok) failures.Add(message);
            }

            // 5) 核心调度与核心选择共用 CPU Sets：核心选择是物理核心数上限，核心调度决定先用哪类核心。
            var topology = GameCpuService.Topology;
            if (topology.Supported)
            {
                var settings = SettingsService.Current;
                var mode = topology.Hybrid && _perfCoreMode is { SelectedIndex: >= 0 } modeCombo
                    ? (GameCoreMode)modeCombo.SelectedIndex : settings.GameCoreMode;
                var coreCount = _perfCoreSelectionPending && _perfCoreSelectionSlider != null
                    ? _perfCoreSelectionSteps[(int)Math.Round(_perfCoreSelectionSlider.Value)] : settings.GameCoreCount;
                if (coreCount >= _perfCoreSelectionState.CoreCount) coreCount = 0;
                if (mode != settings.GameCoreMode || coreCount != settings.GameCoreCount || _perfCoreSelectionPending)
                {
                    changed++;
                    SettingsService.Update(s => { s.GameCoreMode = mode; s.GameCoreCount = coreCount; });
                    var result = await Task.Run(() => GameCpuService.Configure(coreCount, mode));
                    if (!result.Ok) failures.Add(result.Message);
                }
            }
        }
        catch (Exception ex) { failures.Add(ex.Message); }
        finally
        {
            _perfSaving = false;
            if (!boostFailed) _perfBoostPending = null;
            PerfSettingsScroll.IsHitTestVisible = true;
        }

        // 读回真实值；失败项保持失败提示，不伪造成功状态
        if (_perfOpen)
        {
            await RefreshPerformanceStateAsync();
            await RefreshFrameLimitAsync();
            await RefreshCpuPowerAsync();
            await RefreshCpuControlsAsync();
        }

        if (changed == 0)
        {
            // 没有改动：触屏随手触发时静默返回；手柄按 A 时按保存成功处理并关闭面板
            if (!closeOnSuccess) return;
            ShowToast("已保存并生效", ToastKind.Success);
            ClosePerformanceMenu();
            return;
        }
        if (failures.Count > 0)
        {
            ShowToast("部分设置未生效：" + string.Join("；", failures), ToastKind.Warning);
            ShowPerformanceStatus("部分设置未生效：" + string.Join("；", failures), true);
            return;
        }
        RefreshPerformanceTiles();
        if (closeOnSuccess)
        {
            ShowToast("已保存并生效", ToastKind.Success);
            ClosePerformanceMenu();
        }
        else
        {
            ShowPerformanceStatus("已生效", false);
        }
    }

    /// <summary>
    /// 写入多个功耗限制（持续/短时/瞬时）。先抬高的项按索引从大到小写、再降低的项按索引从小到大写，
    /// 保证任何中间状态都满足 PL1 ≤ PL2 ≤ FPPT，不会被固件/后端以“顺序颠倒”为由拒绝。
    /// </summary>
    private static async Task<(bool Ok, string Message)> ApplyPowerLimitsAsync(
        (int Index, double Watts)[] targets, double[] current)
    {
        if (targets.Length == 0) return (true, "");
        var raises = targets.Where(t => t.Watts > current[t.Index] + 0.05).OrderByDescending(t => t.Index).ToArray();
        var unchanged = targets.Where(t => Math.Abs(t.Watts - current[t.Index]) <= 0.05).OrderByDescending(t => t.Index).ToArray();
        var lowers = targets.Where(t => t.Watts < current[t.Index] - 0.05).OrderBy(t => t.Index).ToArray();
        foreach (var (index, watts) in raises.Concat(unchanged).Concat(lowers))
        {
            var result = await Task.Run(() => CpuPowerService.Apply(index, watts));
            if (!result.Ok) return (false, result.Message);
        }
        return (true, "");
    }

    /// <summary>把焦点移到指定行：同步档位索引、高亮并滚动到可见区域</summary>
    private void FocusPerformanceRow(Border row)
    {
        _perfFocus = _perfSettingRows.IndexOf(row);
        _perfLastColumn = _perfPowerRows.Contains(row) ? 0 : _perfCpuRows.Contains(row) ? 1 : _perfLastColumn;
        if (_perfFocus is >= 0 and < 3) _perfIndex = _perfFocus;
        _perfTouched = true;
        UpdatePerformanceCursor();
        row.StartBringIntoView();
        // 回到模式卡片时滚到最上，确保上方的设备状态完整显示
        if (_perfFocus is >= 0 and < 3) PerfSettingsScroll.ChangeView(null, 0, null, true);
    }

    /// <summary>按视觉行上下移动：卡片 → 锁帧 → 两列内逐行升降，不再跨列跳到另一列底部</summary>
    private void MovePerformanceFocus(int delta)
    {
        if (_perfFocus < 3)
        {
            if (delta > 0) FocusPerformanceRow(_perfSettingRows[3]);
            else PerfSettingsScroll.ChangeView(null, 0, null, true);   // 已在顶部：滚到最上，露出设备状态
            return;
        }
        var current = _perfSettingRows[_perfFocus];
        var inPower = _perfPowerRows.Contains(current);
        var inCpu = _perfCpuRows.Contains(current);
        if (!inPower && !inCpu)
        {
            // 全局锁帧行
            if (delta > 0) FocusPerformanceRow((_perfLastColumn == 0 ? _perfPowerRows : _perfCpuRows)[0]);
            else FocusPerformanceRow(_perfCards[_perfIndex]);
            return;
        }
        var list = inPower ? _perfPowerRows : _perfCpuRows;
        var index = list.IndexOf(current) + delta;
        if (index < 0) FocusPerformanceRow(_perfSettingRows[3]);   // 列顶再上：回到锁帧行
        else if (index < list.Count) FocusPerformanceRow(list[index]);
        // 列底再下：保持不动，避免跳到另一列造成“上下乱跳”
    }

    /// <summary>右列两列之间左右切换（功耗列 ⇄ CPU/GPU 列）；焦点不在右列时返回 false</summary>
    private bool MovePerformanceColumn(int dir)
    {
        if (_perfFocus < 3) return false;
        var current = _perfSettingRows[_perfFocus];
        var inPower = _perfPowerRows.Contains(current);
        var inCpu = _perfCpuRows.Contains(current);
        if (!inPower && !inCpu) return false;   // 不在两列内（如全局锁帧）：返回 false，交给调值
        if (dir > 0 && inPower)
            FocusPerformanceRow(_perfCpuRows[Math.Min(_perfPowerRows.IndexOf(current), _perfCpuRows.Count - 1)]);
        else if (dir < 0 && inCpu)
            FocusPerformanceRow(_perfPowerRows[Math.Min(_perfCpuRows.IndexOf(current), _perfPowerRows.Count - 1)]);
        return true;   // 已在最左/最右列：不跨列，也不调值
    }

    /// <summary>打开性能调节：默认停在当前 Windows 电源模式对应的档位</summary>
    private void OpenPerformanceMenu()
    {
        if (_perfOpen || _perfBusy) return;
        _perfOpen = true;
        ++_perfSessionVersion;
        ++_perfTelemetryVersion;
        _nextTelemetryAt = 0;
        ClearTelemetryValues();
        PerfTelemetryHint.Text = "正在读取设备传感器…";
        _ = RefreshDeviceStatusAsync();
        _perfTouched = false;
        _perfBoostPending = null;   // 关闭时未保存的改动全部丢弃
        ClearPerformanceStatus();
        var state = PerformanceService.Cached;
        _perfSystemState = state;
        _perfIndex = Math.Clamp((int)state.Level, 0, 2);
        _perfFocus = _perfIndex;
        _perfHelpFocus = -1;
        _perfHelpRow = null;
        // 核心选项回到已保存值，避免上次未保存的选择残留
        var saved = SettingsService.Current;
        _perfCoreSyncing = true;
        try
        {
            if (_perfCoreMode is not null && _perfCoreMode.Items.Count > 0)
                _perfCoreMode.SelectedIndex = GameCpuService.Topology.Hybrid && Enum.IsDefined(saved.GameCoreMode)
                    ? Math.Clamp((int)saved.GameCoreMode, 0, _perfCoreMode.Items.Count - 1) : 0;
        }
        finally { _perfCoreSyncing = false; }
        PerfSettingsScroll.MaxHeight = Math.Max(200, Math.Min(820, ActualHeight - 205));
        PerformancePanel.Width = Math.Min(640, Math.Max(320, ActualWidth - 48));
        PerfSettingsScroll.ChangeView(null, 0, null, true);
        PerformanceOverlay.Visibility = Visibility.Visible;
        UpdatePerformanceCursor();
        PlayPerformanceIn();
        if (_gpuName is null) _ = LoadGpuNameAsync();
        _ = RefreshPerformanceStateAsync(); // 弹窗打开时后台刷新一次真实状态
        _ = RefreshCpuControlsAsync();
        _ = RefreshFrameLimitAsync();
        _ = RefreshCpuPowerAsync();
    }

    /// <summary>显卡名称 WMI 查询较慢，放到后台，查完再回填“当前设备”</summary>
    private async Task LoadGpuNameAsync()
    {
        var name = await Task.Run(ReadGpuName);
        _gpuName = name;
        PerfDeviceText.Text = name;
    }

        /// <summary>底栏性能组件：呼出启动器并打开主页按 Y 的完整性能面板。</summary>
    public void OpenPerformanceFromDock() => OpenPerformanceMenu();

    private void ClosePerformanceMenu()
    {
        CancelPerfAutoApply();
        _perfOpen = false;
        _perfHelpRow = null;
        ClosePerformanceCombo();
        ClearPerformanceStatus();
        _perfIn?.Stop();
        PerformancePanel.Opacity = 1;
        PerformanceOverlay.Visibility = Visibility.Collapsed;
        ++_perfSessionVersion;
        ++_perfTelemetryVersion;
    }

    /// <summary>入场：遮罩淡入 + 面板淡入、轻微放大并自下而上归位（与电源菜单一致）</summary>
    private void PlayPerformanceIn()
    {
        var maskFade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(150) };
        Storyboard.SetTarget(maskFade, PerformanceMask);
        Storyboard.SetTargetProperty(maskFade, "Opacity");

        var panelFade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(180) };
        Storyboard.SetTarget(panelFade, PerformancePanel);
        Storyboard.SetTargetProperty(panelFade, "Opacity");

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var scaleX = new DoubleAnimation { From = 0.92, To = 1, Duration = TimeSpan.FromMilliseconds(230), EasingFunction = ease };
        Storyboard.SetTarget(scaleX, PerformancePanelTransform);
        Storyboard.SetTargetProperty(scaleX, "ScaleX");
        var scaleY = new DoubleAnimation { From = 0.92, To = 1, Duration = TimeSpan.FromMilliseconds(230), EasingFunction = ease };
        Storyboard.SetTarget(scaleY, PerformancePanelTransform);
        Storyboard.SetTargetProperty(scaleY, "ScaleY");
        var rise = new DoubleAnimation { From = 26, To = 0, Duration = TimeSpan.FromMilliseconds(260), EasingFunction = ease };
        Storyboard.SetTarget(rise, PerformancePanelTransform);
        Storyboard.SetTargetProperty(rise, "TranslateY");

        var sb = new Storyboard();
        sb.Children.Add(maskFade);
        sb.Children.Add(panelFade);
        sb.Children.Add(scaleX);
        sb.Children.Add(scaleY);
        sb.Children.Add(rise);
        _perfIn?.Stop();
        _perfIn = sb;
        sb.Begin();
    }

    /// <summary>手柄 A 展开下拉框：展开后方向键上下切选项、A/B 收起</summary>
    private void OpenPerformanceCombo(ComboBox combo)
    {
        if (!combo.IsEnabled) return;
        _perfOpenCombo = combo;
        combo.DropDownClosed -= OnPerformanceComboClosed;
        combo.DropDownClosed += OnPerformanceComboClosed;
        combo.IsDropDownOpen = true;
    }

    private void OnPerformanceComboClosed(object? sender, object e)
    {
        if (ReferenceEquals(_perfOpenCombo, sender)) _perfOpenCombo = null;
    }

    private void ClosePerformanceCombo()
    {
        var combo = _perfOpenCombo;
        _perfOpenCombo = null;
        if (combo is not null) combo.IsDropDownOpen = false;
    }

    /// <summary>性能弹窗内手柄按键：三档选模式、设置行调值并标记待应用，A 应用，B/View/Y 关闭</summary>
    private bool HandlePerformance(GamepadButtons b)
    {
        if (_perfBusy || _perfSaving) return true;
        // 下拉框已展开：上下选择，A 收起并应用、B 收起放弃（其余按键吞掉，避免误改其它行）
        if (_perfOpenCombo is not null)
        {
            if (b.HasFlag(GamepadButtons.DPadUp) || b.HasFlag(GamepadButtons.DPadDown))
            {
                var step = b.HasFlag(GamepadButtons.DPadDown) ? 1 : -1;
                var combo = _perfOpenCombo;
                combo.SelectedIndex = Math.Clamp(combo.SelectedIndex + step, 0, combo.Items.Count - 1);
                return true;
            }
            if (b.HasFlag(GamepadButtons.A) || b.HasFlag(GamepadButtons.B))
            {
                var apply = b.HasFlag(GamepadButtons.A);
                ClosePerformanceCombo();
                if (apply) _ = SavePerformanceAsync(false);
                return true;
            }
            return true;
        }
        // 右摇杆左右 = 调值（滑杆 / 下拉框 / 档位），不参与列切换
        if (b.HasFlag(GamepadButtons.RightStickLeft) || b.HasFlag(GamepadButtons.RightStickRight))
        {
            var dir = b.HasFlag(GamepadButtons.RightStickRight) ? 1 : -1;
            if (_perfFocus < 3) FocusPerformanceRow(_perfCards[(_perfFocus + (dir > 0 ? 1 : 2)) % 3]);
            else if (_perfAdjusters.TryGetValue(_perfSettingRows[_perfFocus], out var adjust)) adjust(dir);
            return true;
        }
        if (b.HasFlag(GamepadButtons.DPadUp) || b.HasFlag(GamepadButtons.DPadDown))
        {
            MovePerformanceFocus(b.HasFlag(GamepadButtons.DPadDown) ? 1 : -1);
            return true;
        }
        // 模式卡片左右循环选档；设置行左右在“功耗 ⇄ CPU”两列间切换
        if (b.HasFlag(GamepadButtons.DPadLeft) || b.HasFlag(GamepadButtons.DPadRight))
        {
            var dir = b.HasFlag(GamepadButtons.DPadRight) ? 1 : -1;
            if (_perfFocus < 3) FocusPerformanceRow(_perfCards[(_perfFocus + (dir > 0 ? 1 : 2)) % 3]);
            else if (!MovePerformanceColumn(dir) && _perfAdjusters.TryGetValue(_perfSettingRows[_perfFocus], out var adjust))
                adjust(dir);   // 仅两列之外的行（如全局锁帧）用左右调值
            return true;
        }
        if (b.HasFlag(GamepadButtons.A))
        {
            // 模式卡片：A = 立即切换并应用该档电源模式
            if (_perfFocus is >= 0 and < 3)
            {
                _ = ApplyPerformanceLevelAtAsync(_perfFocus);
                return true;
            }
            var row = _perfSettingRows[_perfFocus];
            // 开关/下拉框行：开关自身立即写入，下拉框先展开、选完后按 A 收起并应用
            if (_perfActions.TryGetValue(row, out var action)) action();
            else _ = SavePerformanceAsync();   // 滑杆等行：A 应用全部待生效修改
            return true;
        }
        if (b.HasFlag(GamepadButtons.B) || b.HasFlag(GamepadButtons.View) || b.HasFlag(GamepadButtons.Y))
        { ClosePerformanceMenu(); return true; }
        return true; // 弹窗打开时吞掉其余按键，避免误触发主页操作
    }

    private void UpdatePerformanceCursor()
    {
        for (var i = 0; i < _perfSettingRows.Count; i++)
            LauncherPageTheme.SetPopupSelection(_perfSettingRows[i], i == _perfFocus);
        var state = _perfSystemState;
        var available = state.Available;
        PerfSystemMode.Text = available
            ? $"系统当前：{state.Display}"
            : "系统模式不可用";

        // 圆点=系统当前生效；待应用=已选中但尚未应用；不可用时三张卡禁用
        var active = available ? (int)state.Level : -1;
        PerfEcoActive.Visibility = active == 0 ? Visibility.Visible : Visibility.Collapsed;
        PerfBalancedActive.Visibility = active == 1 ? Visibility.Visible : Visibility.Collapsed;
        PerfPerformanceActive.Visibility = active == 2 ? Visibility.Visible : Visibility.Collapsed;
        PerfEcoPending.Visibility = available && _perfIndex == 0 && active != 0 ? Visibility.Visible : Visibility.Collapsed;
        PerfBalancedPending.Visibility = available && _perfIndex == 1 && active != 1 ? Visibility.Visible : Visibility.Collapsed;
        PerfPerformancePending.Visibility = available && _perfIndex == 2 && active != 2 ? Visibility.Visible : Visibility.Collapsed;
        for (var i = 0; i < _perfCards.Length; i++)
        {
            _perfCards[i].IsHitTestVisible = available;
            _perfCards[i].Opacity = available ? 1 : 0.5;
        }
        PerfDeviceText.Text = _gpuName ?? "…";
        if (_perfHelpFocus != _perfFocus && _perfFocus >= 0 && _perfFocus < _perfSettingRows.Count)
        {
            _perfHelpFocus = _perfFocus;
            ShowPerformanceHelp(_perfSettingRows[_perfFocus]);
        }
    }

    /// <summary>鼠标/触屏点卡片：选中并立即应用该档 Windows 电源模式</summary>
    private async void ChoosePerformanceCard(int index)
    {
        if (!_perfOpen || _perfBusy || _perfSaving) return;
        if (!_perfSystemState.Available)
        {
            ShowToast("系统不支持电源模式，未修改", ToastKind.Warning);
            return;
        }
        FocusPerformanceRow(_perfCards[index]);
        if ((int)_perfSystemState.Level != index) await ApplyPerformanceLevelAtAsync(index);
    }

    /// <summary>A 键在模式卡片上直接切换并应用该档 Windows 电源模式（立即生效）</summary>
    private async Task ApplyPerformanceLevelAtAsync(int index)
    {
        var profile = PowerProfileService.Active;
        if (_perfBusy || _perfSaving) return;
        if (_perfSystemState.Available && (int)_perfSystemState.Level == index)
        {
            ShowToast("已是当前电源模式");
            return;
        }
        _perfTouched = true; // 期间不被后台同步改写选择
        var (ok, message) = await Task.Run(() => PerformanceService.ApplyLevel((PerformanceLevel)index));
        ShowToast(message, ok ? ToastKind.Success : ToastKind.Warning);
        if (!ok) return;
        SettingsService.Update(s => profile.PowerMode = index);
        await PerformanceService.RefreshCacheAsync();
        _perfTouched = false;
        await RefreshPerformanceStateAsync();
    }

    /// <summary>后台同步系统模式；保留待应用选择，忽略关闭或重开之前的读取结果</summary>
    private async Task RefreshPerformanceStateAsync()
    {
        if (!_perfOpen || _perfBusy || _perfStateRefreshBusy) return;
        var version = _perfSessionVersion;
        _perfStateRefreshBusy = true;
        try
        {
            var state = await PerformanceService.RefreshCacheAsync();
            if (!_perfOpen || version != _perfSessionVersion || _perfBusy) return;
            _perfSystemState = state;
            if (!_perfTouched && state.Available)
            {
                _perfIndex = Math.Clamp((int)state.Level, 0, 2);
                _perfFocus = _perfIndex;
            }
            UpdatePerformanceCursor();
            RefreshPerformanceTiles();
        }
        finally { _perfStateRefreshBusy = false; }
    }

    // ---- 壁纸浮层（壁纸磁贴 A/点击打开：设为桌面壁纸 / 设为锁屏壁纸） ----

    private bool _wallpaperOpen;
    private bool _wallpaperBusy;   // 已确认某项、正在设置（防止重复触发）
    private bool _wallpaperWired;  // 点按事件只挂一次
    private int _wallpaperIndex;
    private Storyboard? _wallpaperIn;
    private Border[] _wallpaperCards = [];
    private LaunchItem? _wallpaperItem;

    /// <summary>打开壁纸浮层：默认停在"桌面壁纸"，A 才执行</summary>
    private void OpenWallpaperMenu(LaunchItem item)
    {
        if (_wallpaperOpen) return;
        _wallpaperOpen = true;
        _wallpaperBusy = false;
        _wallpaperIndex = 0;
        _wallpaperItem = item;
        _wallpaperCards = [WallpaperDesktop, WallpaperLock];
        if (!_wallpaperWired)
        {
            _wallpaperWired = true;
            WallpaperMask.Tapped += (_, _) => CloseWallpaperMenu();
            WallpaperDesktop.Tapped += (_, e) => { e.Handled = true; ChooseWallpaper(0); };
            WallpaperLock.Tapped += (_, e) => { e.Handled = true; ChooseWallpaper(1); };
        }
        WallpaperOverlay.Visibility = Visibility.Visible;
        UpdateWallpaperCursor();
        PlayWallpaperIn();
    }

    private void CloseWallpaperMenu()
    {
        _wallpaperIn?.Stop();
        WallpaperPanel.Opacity = 1;
        WallpaperOverlay.Visibility = Visibility.Collapsed;
        _wallpaperOpen = false;
        _wallpaperItem = null;
    }

    /// <summary>入场：遮罩淡入 + 面板淡入、轻微放大并自下而上归位（与电源菜单一致的手感）</summary>
    private void PlayWallpaperIn()
    {
        var maskFade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(150) };
        Storyboard.SetTarget(maskFade, WallpaperMask);
        Storyboard.SetTargetProperty(maskFade, "Opacity");

        var panelFade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(180) };
        Storyboard.SetTarget(panelFade, WallpaperPanel);
        Storyboard.SetTargetProperty(panelFade, "Opacity");

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var scaleX = new DoubleAnimation { From = 0.92, To = 1, Duration = TimeSpan.FromMilliseconds(230), EasingFunction = ease };
        Storyboard.SetTarget(scaleX, WallpaperPanelTransform);
        Storyboard.SetTargetProperty(scaleX, "ScaleX");
        var scaleY = new DoubleAnimation { From = 0.92, To = 1, Duration = TimeSpan.FromMilliseconds(230), EasingFunction = ease };
        Storyboard.SetTarget(scaleY, WallpaperPanelTransform);
        Storyboard.SetTargetProperty(scaleY, "ScaleY");
        var rise = new DoubleAnimation { From = 26, To = 0, Duration = TimeSpan.FromMilliseconds(260), EasingFunction = ease };
        Storyboard.SetTarget(rise, WallpaperPanelTransform);
        Storyboard.SetTargetProperty(rise, "TranslateY");

        var sb = new Storyboard();
        sb.Children.Add(maskFade);
        sb.Children.Add(panelFade);
        sb.Children.Add(scaleX);
        sb.Children.Add(scaleY);
        sb.Children.Add(rise);
        _wallpaperIn?.Stop();
        _wallpaperIn = sb;
        sb.Begin();
    }

    private bool HandleWallpaper(GamepadButtons b)
    {
        if (b.HasFlag(GamepadButtons.DPadUp) || b.HasFlag(GamepadButtons.DPadLeft))
        { _wallpaperIndex = (_wallpaperIndex + _wallpaperCards.Length - 1) % _wallpaperCards.Length; UpdateWallpaperCursor(); return true; }
        if (b.HasFlag(GamepadButtons.DPadDown) || b.HasFlag(GamepadButtons.DPadRight))
        { _wallpaperIndex = (_wallpaperIndex + 1) % _wallpaperCards.Length; UpdateWallpaperCursor(); return true; }
        if (b.HasFlag(GamepadButtons.A)) { ChooseWallpaper(_wallpaperIndex); return true; }
        if (b.HasFlag(GamepadButtons.B) || b.HasFlag(GamepadButtons.View) || b.HasFlag(GamepadButtons.X))
        { CloseWallpaperMenu(); return true; }
        return true; // 遮罩打开时吞掉其余按键，避免误触发主页操作
    }

    private void UpdateWallpaperCursor()
    {
        for (var i = 0; i < _wallpaperCards.Length; i++)
        {
            var on = i == _wallpaperIndex;
            LauncherPageTheme.SetPopupSelection(_wallpaperCards[i], on);
        }
    }

    /// <summary>选中某项：先关遮罩，再把当前壁纸设为桌面（index=0）或锁屏（index=1）</summary>
    private void ChooseWallpaper(int index)
    {
        if (!_wallpaperOpen || _wallpaperBusy) return;
        _wallpaperBusy = true;
        var item = _wallpaperItem;
        CloseWallpaperMenu();
        var file = item is null ? null : WallpaperService.CurrentFile(item);
        if (file is null)
        {
            ShowToast("壁纸还没下载好，请稍后再试", ToastKind.Warning);
            return;
        }
        var (ok, message) = WallpaperService.Apply(file, index == 1);
        ShowToast(message, ok ? ToastKind.Success : ToastKind.Warning);
    }

    // ==================== 文件传输浮层（WidgetKind.FileTransfer）====================

    private bool _fileTransferOpen;
    private int _ftIndex;
    /// <summary>拖入浮层的待发送文件（绝对路径，按拖入顺序）</summary>
    private readonly List<string> _ftDropped = [];
    private int _ftDropVersion;
    private IReadOnlyList<FileTransferService.Peer>? _ftRenderedPeers;
    private int _ftRenderedIndex;
    private int _ftRefreshQueued;

    private void ClearDroppedFiles()
    {
        _ftDropVersion++;
        _ftDropped.Clear();
        FileTransferFileList.Children.Clear();
    }

    /// <summary>打开文件传输浮层：启动 UDP 发现 + TCP 监听，并订阅状态变化</summary>
    private void OpenFileTransfer(LaunchItem item)
    {
        if (_fileTransferOpen) return;
        _fileTransferOpen = true;
        _ftIndex = 0;
        ClearDroppedFiles();
        _ftRenderedPeers = null;
        HighlightFileTransferDrop(false);
        FileTransferOverlay.Visibility = Visibility.Visible;
        FileTransferOverlay.SizeChanged -= OnFileTransferOverlaySizeChanged;
        FileTransferOverlay.SizeChanged += OnFileTransferOverlaySizeChanged;
        FitFileTransferPanel();
        PlayFileTransferIn();
        FileTransferService.StateChanged += OnFileTransferChanged;
        FileTransferService.Start(item.FileTransferSendFolder, item.FileTransferRecvFolder);
        RenderFileTransfer();
    }

    private void CloseFileTransfer()
    {
        if (!_fileTransferOpen) return;
        _fileTransferOpen = false;
        FileTransferOverlay.SizeChanged -= OnFileTransferOverlaySizeChanged;
        FileTransferService.StateChanged -= OnFileTransferChanged;
        FileTransferService.Stop();
        ClearDroppedFiles();
        FileTransferOverlay.Visibility = Visibility.Collapsed;
    }

    private void PauseIdleFileTransfer()
    {
        if (_fileTransferOpen) FileTransferService.StopIfIdle();
    }

    private void OnFileTransferChanged()
    {
        if (Interlocked.Exchange(ref _ftRefreshQueued, 1) != 0) return;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            Volatile.Write(ref _ftRefreshQueued, 0);
            if (!_fileTransferOpen) return;
            if (_pageWorkActive) RenderFileTransfer();
            else PauseIdleFileTransfer();
        })) Volatile.Write(ref _ftRefreshQueued, 0);
    }

    private void OnFileTransferOverlaySizeChanged(object sender, SizeChangedEventArgs e) =>
        FitFileTransferPanel();

    /// <summary>面板随窗口自适应：宽度由 XAML 的 Stretch + Margin 决定，这里只限制高度以免超出窗口。</summary>
    private void FitFileTransferPanel()
    {
        if (!_fileTransferOpen) return;
        var height = FileTransferOverlay.ActualHeight;
        if (height <= 0) height = ActualHeight;
        // 上下各留 10 边距；内容超长时由内部 ScrollViewer 滚动。
        if (height > 0) FileTransferPanel.MaxHeight = Math.Max(200, height - 20);
    }

    /// <summary>入场：遮罩淡入 + 面板轻微放大并自下而上归位（与电源菜单一致的手感）</summary>
    private Storyboard? _ftIn;

    private void PlayFileTransferIn()
    {
        var maskFade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(150) };
        Storyboard.SetTarget(maskFade, FileTransferMask);
        Storyboard.SetTargetProperty(maskFade, "Opacity");

        var panelFade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(180) };
        Storyboard.SetTarget(panelFade, FileTransferPanel);
        Storyboard.SetTargetProperty(panelFade, "Opacity");

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var scaleX = new DoubleAnimation { From = 0.94, To = 1, Duration = TimeSpan.FromMilliseconds(220), EasingFunction = ease };
        Storyboard.SetTarget(scaleX, FileTransferPanelTransform);
        Storyboard.SetTargetProperty(scaleX, "ScaleX");
        var scaleY = new DoubleAnimation { From = 0.94, To = 1, Duration = TimeSpan.FromMilliseconds(220), EasingFunction = ease };
        Storyboard.SetTarget(scaleY, FileTransferPanelTransform);
        Storyboard.SetTargetProperty(scaleY, "ScaleY");
        var rise = new DoubleAnimation { From = 24, To = 0, Duration = TimeSpan.FromMilliseconds(250), EasingFunction = ease };
        Storyboard.SetTarget(rise, FileTransferPanelTransform);
        Storyboard.SetTargetProperty(rise, "TranslateY");

        var sb = new Storyboard();
        sb.Children.Add(maskFade);
        sb.Children.Add(panelFade);
        sb.Children.Add(scaleX);
        sb.Children.Add(scaleY);
        sb.Children.Add(rise);
        _ftIn?.Stop();
        _ftIn = sb;
        sb.Begin();
    }

    /// <summary>重建设备/文件列表并刷新状态、进度（状态变化时调用，频率已被服务端节流）</summary>
    private void RenderFileTransfer()
    {
        if (!_fileTransferOpen) return;

        var peers = FileTransferService.DiscoveredPeers;
        var offer = FileTransferService.PendingOffer;
        if (_ftIndex >= peers.Count) _ftIndex = 0;

        var status = FileTransferService.Status;
        if (string.IsNullOrWhiteSpace(status))
            status = peers.Count > 0 ? $"发现 {peers.Count} 台设备" : "正在搜索局域网设备…";
        FileTransferStatusText.Text = status;

        FileTransferOfferBar.Visibility = offer is null ? Visibility.Collapsed : Visibility.Visible;
        // 有接收请求时提示条只保留"接受/拒绝"，触屏点放大的图标即可响应
        var hintSpec = offer is null
            ? "DPAD:选择|A:连接|X:发送|Y:清空|B:关闭"
            : "A:接受|B:拒绝";
        if (FileTransferHintBar.Hints != hintSpec) FileTransferHintBar.Hints = hintSpec;
        if (offer is not null)
            FileTransferOfferText.Text = $"{offer.PeerName} 想发送 {offer.Count} 个文件"
                + $"（{FileTransferService.SizeText(offer.TotalBytes)}）· A 接受 · B 拒绝";

        if (_ftRenderedIndex != _ftIndex || _ftRenderedPeers is null || !_ftRenderedPeers.SequenceEqual(peers))
            RenderTransferPeers(peers);

        FileTransferFilesHeader.Text = _ftDropped.Count > 0
            ? $"待发送文件（{_ftDropped.Count} 个 · X 发送）"
            : "待发送文件（把文件拖进窗口）";
        FileTransferDropText.Text = _ftDropped.Count == 0 ? "将文件拖到这里" : "继续拖入文件";

        var busy = FileTransferService.Busy;
        FileTransferProgressBox.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (busy)
        {
            var p = FileTransferService.Progress;
            FileTransferProgressBar.Value = Math.Clamp(p, 0, 1);
            FileTransferProgressText.Text = p > 0 ? $"传输中 {p * 100:0}%" : status;
        }
    }

    private void RenderTransferPeers(IReadOnlyList<FileTransferService.Peer> peers)
    {
        _ftRenderedPeers = peers;
        _ftRenderedIndex = _ftIndex;
        FileTransferPeerList.Children.Clear();
        if (peers.Count == 0)
        {
            FileTransferPeerList.Children.Add(new TextBlock
            {
                Text = "未发现设备 · 请确认对方也打开了「文件传输」且在同一局域网",
                FontSize = 12, Opacity = 0.45, Margin = new Thickness(4, 2, 0, 2)
            });
        }
        else
        {
            for (var i = 0; i < peers.Count; i++)
            {
                var index = i;
                var row = MakeFileTransferRow($"📶 {peers[i].Name}", peers[i].Address,
                    selected: false, highlight: index == _ftIndex);
                row.Tapped += (_, _) =>
                {
                    _ftIndex = index;
                    _ = FileTransferService.ConnectAsync(peers[index]);
                    RenderFileTransfer();
                };
                FileTransferPeerList.Children.Add(row);
            }
        }
    }

    private static Border MakeFileTransferRow(string title, string subtitle, bool selected, bool highlight)
    {
        var accent = Windows.UI.Color.FromArgb(0xFF, 0x4C, 0xC2, 0xFF);
        var border = new Border
        {
            Height = 46,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 0, 10, 0),
            Background = new SolidColorBrush(highlight
                ? Windows.UI.Color.FromArgb(0x26, 0x4C, 0xC2, 0xFF)
                : Windows.UI.Color.FromArgb((byte)(selected ? 0x20 : 0x10), 0xFF, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(highlight ? accent : Windows.UI.Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(highlight ? 2 : 1)
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontSize = 14, MaxWidth = 380, TextTrimming = TextTrimming.CharacterEllipsis });
        var sub = new TextBlock { Text = subtitle, FontSize = 12, Opacity = 0.5, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(sub, 1);
        grid.Children.Add(text);
        grid.Children.Add(sub);
        border.Child = grid;
        return border;
    }

    /// <summary>把拖入的文件加入待发送列表（去重；文件夹与不存在的路径忽略）</summary>
    private async Task AddDroppedFilesAsync(IEnumerable<string> paths)
    {
        var version = _ftDropVersion;
        var candidates = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var files = await Task.Run(() =>
        {
            var list = new List<FileTransferService.LocalFile>();
            foreach (var path in candidates)
            {
                if (Volatile.Read(ref _ftDropVersion) != version) break;
                try
                {
                    var info = new FileInfo(path);
                    if (info.Exists) list.Add(new(path, info.Name, info.Length));
                }
                catch (Exception) { /* 拖入后已不可访问 */ }
            }
            return list;
        });
        if (!_fileTransferOpen || version != _ftDropVersion) return;
        var known = _ftDropped.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = 0;
        foreach (var file in files)
        {
            if (!known.Add(file.Path)) continue;
            _ftDropped.Add(file.Path);
            FileTransferFileList.Children.Add(MakeFileTransferRow(file.Name, FileTransferService.SizeText(file.Size),
                selected: false, highlight: false));
            added++;
        }
        if (added > 0)
        {
            ShowToast($"已加入 {added} 个文件，按 X 发送", ToastKind.Success);
            RenderFileTransfer();
        }
    }

    /// <summary>浮层内手柄按键：DPad 选设备，A 连接，X 发送拖入的文件，Y 清空，B 关闭（有接收请求时 A 接受、B 拒绝）</summary>
    private bool HandleFileTransfer(GamepadButtons b)
    {
        if (FileTransferService.PendingOffer is not null)
        {
            if (b.HasFlag(GamepadButtons.A)) FileTransferService.AcceptOffer();
            else if (b.HasFlag(GamepadButtons.B) || b.HasFlag(GamepadButtons.View)) FileTransferService.RejectOffer();
            return true; // 等待确认期间吞掉其它按键，避免误发
        }

        var peers = FileTransferService.DiscoveredPeers;

        if (b.HasFlag(GamepadButtons.DPadUp) || b.HasFlag(GamepadButtons.DPadLeft))
        {
            if (peers.Count > 0) _ftIndex = (_ftIndex + peers.Count - 1) % Math.Max(peers.Count, 1);
            RenderFileTransfer();
            return true;
        }
        if (b.HasFlag(GamepadButtons.DPadDown) || b.HasFlag(GamepadButtons.DPadRight))
        {
            if (peers.Count > 0) _ftIndex = (_ftIndex + 1) % peers.Count;
            RenderFileTransfer();
            return true;
        }
        if (b.HasFlag(GamepadButtons.A))
        {
            if (_ftIndex < peers.Count) _ = FileTransferService.ConnectAsync(peers[_ftIndex]);
            RenderFileTransfer();
            return true;
        }
        if (b.HasFlag(GamepadButtons.X))
        {
            if (_ftDropped.Count == 0) ShowToast("先把文件拖进这个窗口", ToastKind.Warning);
            else _ = FileTransferService.SendAsync(_ftDropped.ToList());
            return true;
        }
        if (b.HasFlag(GamepadButtons.Y))
        {
            if (_ftDropped.Count > 0) { ClearDroppedFiles(); RenderFileTransfer(); }
            return true;
        }
        if (b.HasFlag(GamepadButtons.B) || b.HasFlag(GamepadButtons.View)) { CloseFileTransfer(); return true; }
        return true; // 吞掉其余按键，避免误触发主页操作
    }

    /// <summary>电源菜单内手柄按键：↑/← 上一项，↓/→ 下一项，A 执行，B/View/X 取消</summary>
    private bool HandlePower(GamepadButtons b)
    {
        if (b.HasFlag(GamepadButtons.DPadUp) || b.HasFlag(GamepadButtons.DPadLeft))
        { _powerIndex = (_powerIndex + _powerCards.Length - 1) % _powerCards.Length; UpdatePowerCursor(); return true; }
        if (b.HasFlag(GamepadButtons.DPadDown) || b.HasFlag(GamepadButtons.DPadRight))
        { _powerIndex = (_powerIndex + 1) % _powerCards.Length; UpdatePowerCursor(); return true; }
        if (b.HasFlag(GamepadButtons.A)) { ChoosePower(_powerIndex); return true; }
        if (b.HasFlag(GamepadButtons.B) || b.HasFlag(GamepadButtons.View) || b.HasFlag(GamepadButtons.X))
        { ClosePowerMenu(); return true; }
        return true; // 遮罩打开时吞掉其余按键，避免误触发主页操作
    }

    private void UpdatePowerCursor()
    {
        for (var i = 0; i < _powerCards.Length; i++)
        {
            var on = i == _powerIndex;
            LauncherPageTheme.SetPopupSelection(_powerCards[i].Card, on);
        }
    }

    /// <summary>选中某项：先关遮罩（让画面刷新），再执行电源操作；失败时用提示条说明原因</summary>
    private void ChoosePower(int index)
    {
        if (!_powerOpen || _powerBusy) return;
        if (index < 0 || index >= _powerCards.Length) return;
        _powerBusy = true;
        ClosePowerMenu();
        _ = RunPowerActionAsync(_powerCards[index].Action);
    }

    private async Task RunPowerActionAsync(PowerAction action)
    {
        // 关机/重启后窗口不会再有刷新机会，先等遮罩收起这一帧
        await Task.Delay(280);
        var (ok, message) = await Task.Run(() => PowerService.Execute(action));
        _powerBusy = false;
        if (!ok) ShowToast(message, ToastKind.Warning);
    }

    /// <summary>副页块：主页多一页（可添加多个）。新增后直接在主页切到新页并提示（本页即主页，无需导航）。</summary>
    private void AddSubPage()
    {
        SettingsService.Update(s => s.HomePageCount++);
        _page = SavedPageCount() - 1;
        _pagePart = 0;
        // 每个副页默认放一个设置磁贴：功能与主页设置磁贴一致，可删除；
        // 删除后页面没有任何磁贴/组件时，副页块会自动回收
        var list = ConfigService.Load();
        list.Add(new LaunchItem
        {
            Name = "设置",
            Target = "widget:settings",
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.Settings,
            Size = TileSize.Small,
            PageIndex = _page,
            SubPageSettings = true
        });
        ConfigService.Save(list);
        _expanded = null;
        _grabbed = null;
        _marked.Clear();
        _inDrawer = false;
        _drawerOwner = null;
        _selected = 0;
        Reload();
        ShowToast($"已添加副页块（共 {_homePages.Count} 页）");
    }

    /// <summary>删除磁贴后回收空手动页。自动副页由下一次排版重新计算。</summary>
    private void PruneEmptySubPages()
    {
        for (var p = SavedPageCount() - 1; p >= 1; p--)
        {
            if (_items.Any(it => !DrawerService.IsDrawer(it) && HomePageLayout.SourcePageOf(it) == p)) continue;
            foreach (var it in _items)
                if (it.PageIndex > p) it.PageIndex--;
            SettingsService.Update(s => s.HomePageCount = Math.Max(1, s.HomePageCount - 1));
            if (_page > p) _page--;
            else if (_page == p) _pagePart = 0;
        }
        _page = Math.Clamp(_page, 0, SavedPageCount() - 1);
        if (_expanded is not null && HomePageLayout.SourcePageOf(_expanded) != _page) _expanded = null;
    }

    /// <summary>同步猫娘动画和音乐磁贴的系统媒体状态。</summary>
    private void RefreshMusicState()
    {
        var playing = SystemMediaService.IsPlaying;
        Mascot.SetMusicPlaying(playing);
        if (_musicRefs.Count == 0) return;
        var has = SystemMediaService.HasSession;
        var title = has ? SystemMediaService.Title : "";
        if (has && title.Length == 0) title = "未知曲目";
        var glyph = playing ? "\uE769" : "\uE768"; // pause / play

        // 封面：服务层已在曲目变化时拉取入缓存，UI 直接读取应用（无并发竞态）
        var cover = has ? SystemMediaService.CoverImage : null;

        foreach (var (refs, index) in _musicRefs)
        {
            if (index < 0 || index >= _display.Count) continue;
            refs.Title.Text = has ? title : "未在播放";
            refs.PlayGlyph.Glyph = glyph;
            if (cover != null)
            {
                if (refs.CoverBox.Background is not ImageBrush brush || !ReferenceEquals(brush.ImageSource, cover))
                {
                    refs.CoverBox.Background = new ImageBrush
                    {
                        ImageSource = cover,
                        Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill
                    };
                }
                refs.CoverBox.Visibility = Visibility.Visible;
            }
            else
            {
                refs.CoverBox.Background = null;
                refs.CoverBox.Visibility = Visibility.Collapsed;
            }
        }
    }

    /// <summary>刷新所有图片组磁贴的当前轮播图片（换图时只换 Source，不重建磁贴）</summary>
    private void RefreshPhotoTiles()
    {
        foreach (var (refs, (index, folder, item)) in _photoRefs)
        {
            if (index < 0 || index >= _display.Count) continue;
            var img = SlideshowService.CurrentImage(folder);
            if (img != null && !ReferenceEquals(refs.Img.Source, img))
            {
                refs.Img.Source = img;
                refs.Img.Visibility = Visibility.Visible;
                refs.Placeholder.Visibility = Visibility.Collapsed;
                FadeIn(refs.Img); // 图片组轮播统一使用淡入动画
            }
            else if (img == null)
            {
                refs.Img.Visibility = Visibility.Collapsed;
                refs.Placeholder.Visibility = Visibility.Visible;
            }
        }
    }

    /// <summary>壁纸轮播/下载状态变化（在 UI 线程触发）：刷新壁纸磁贴</summary>
    private void OnWallpaperChanged() => QueuePageRefresh(RefreshWallpaperTiles);

    /// <summary>刷新所有壁纸小组件磁贴的当前壁纸（换图时只换 Source，不重建磁贴）</summary>
    private void RefreshWallpaperTiles()
    {
        foreach (var (refs, index) in _wallpaperRefs)
        {
            if (index < 0 || index >= _display.Count) continue;
            var item = _display[index].item;
            var img = WallpaperService.CurrentImage(item);
            refs.InfoText.Text = WallpaperService.InfoOf(item);
            if (img != null && !ReferenceEquals(refs.Img.Source, img))
            {
                refs.Img.Source = img;
                refs.Img.Visibility = Visibility.Visible;
                refs.Placeholder.Visibility = Visibility.Collapsed;
                FadeIn(refs.Img); // 轮播动画：淡入
            }
            else if (img == null)
            {
                refs.Img.Visibility = Visibility.Collapsed;
                refs.Placeholder.Visibility = Visibility.Visible;
                refs.Placeholder.Text = WallpaperService.Placeholder(item);
            }
        }
    }

    /// <summary>刷新所有天气小组件磁贴的显示（数据变化时只改文字不重建磁贴）</summary>
    private void RefreshWeatherTiles()
    {
        foreach (var (refs, _) in _weatherRefs) TileStyle.FillWeatherTile(refs);
    }

    /// <summary>手柄映射开关状态变化（在 UI 线程触发）：刷新各映射磁贴的"映射开/关"显示</summary>
    private void OnRemapStateChanged() => RefreshRemapTiles();

    /// <summary>刷新所有手柄映射磁贴的开关状态显示（只改状态文字不重建磁贴）</summary>
    private void RefreshRemapTiles()
    {
        foreach (var (refs, (_, item)) in _remapRefs) TileStyle.FillGamepadMapState(refs, item);
    }

    /// <summary>前台应用/冻结状态变化（可能来自后台轮询线程）：marshal 回 UI 线程后刷新磁贴内容</summary>
    private void OnForegroundChanged() => QueuePageRefresh(() =>
    {
        RefreshForegroundTiles();
        RefreshAppRunningDotsAsync();
    });

    private readonly List<(Border Tile, LaunchItem Item)> _appRunDotTargets = [];
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> ResolvedExeNames =
        new(StringComparer.OrdinalIgnoreCase);
    private int _appRunScanBusy;
    private long _lastAppRunScanMs;

    /// <summary>后台轻量扫描正在运行的进程，为对应应用磁贴点亮右上角极简呼吸状态点（不阻塞 UI 线程）。</summary>
    private void RefreshAppRunningDotsAsync(bool force = false)
    {
        if (!_pageWorkActive || _appRunDotTargets.Count == 0) return;
        var now = Environment.TickCount64;
        if (!force && now - _lastAppRunScanMs < 2500) return;
        if (Interlocked.CompareExchange(ref _appRunScanBusy, 1, 0) != 0) return;
        _lastAppRunScanMs = now;

        var snapshot = _appRunDotTargets.ToArray();
        _ = Task.Run(() =>
        {
            var enqueued = false;
            try
            {
                var runningNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (var proc in System.Diagnostics.Process.GetProcesses())
                    {
                        try { runningNames.Add(proc.ProcessName); }
                        catch { }
                        finally { proc.Dispose(); }
                    }
                }
                catch { }

                var states = new bool[snapshot.Length];
                for (var i = 0; i < snapshot.Length; i++)
                {
                    var target = snapshot[i].Item.Target;
                    if (string.IsNullOrWhiteSpace(target)) continue;
                    var procName = ResolveAppProcessName(target);
                    if (!string.IsNullOrEmpty(procName) && runningNames.Contains(procName))
                        states[i] = true;
                }

                enqueued = DispatcherQueue.TryEnqueue(() =>
                {
                    try
                    {
                        if (!_pageWorkActive) return;
                        for (var i = 0; i < snapshot.Length; i++)
                        {
                            if (ReferenceEquals(snapshot[i].Tile.Parent, TileHost))
                                TileStyle.SetAppRunningIndicator(snapshot[i].Tile, states[i]);
                        }
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _appRunScanBusy, 0);
                    }
                });
            }
            finally
            {
                if (!enqueued) Interlocked.Exchange(ref _appRunScanBusy, 0);
            }
        });
    }

    private static string ResolveAppProcessName(string target)
    {
        if (ResolvedExeNames.TryGetValue(target, out var cached)) return cached;
        var resolved = target;
        if (target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            try { resolved = DropImportService.ResolveShortcutTarget(target) ?? target; }
            catch { }
        }
        var name = "";
        try
        {
            if (resolved.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                name = Path.GetFileNameWithoutExtension(resolved);
        }
        catch { }
        ResolvedExeNames[target] = name;
        return name;
    }

    /// <summary>刷新所有系统小组件磁贴的读数（右摇杆切换面板项、音量/亮度/射频变化后调用）</summary>
    private void RefreshSystemTiles()
    {
        foreach (var (refs, item) in _sysRefs) TileStyle.FillSystemTile(refs, item);
    }

    /// <summary>刷新所有性能控制磁贴的查看项与读数（切换查看项、功耗/温度采样、电源状态刷新后调用）</summary>
    private void RefreshPerformanceTiles()
    {
        foreach (var (refs, item) in _perfRefs)
        {
            refs.PendingPower = PerfPowerPending(item);
            refs.PendingFrame = PerfFramePending(item);
            refs.PendingPowerLimit = PerfPowerLimitPending(item);
            refs.PendingCpuMhz = PerfCpuMhzPending(item);
            refs.PendingBoost = PerfBoostTilePending(item);
            TileStyle.FillPerformanceTile(refs, item);
        }
    }

    /// <summary>后台读一次当前电源方案/锁帧状态并写进缓存，完成后回 UI 线程刷新磁贴</summary>
    private void RefreshPerformanceCacheAsync()
    {
        if (_perfRefreshBusy) { _perfRefreshAgain = true; return; } // 本轮结束后自动补一次（首次布局刚建好磁贴时会遇到）
        _perfRefreshBusy = true;
        var needFrame = _perfRefs.Values.Any(i => i.PerformanceFrameLimit);
        var needPowerLimit = _perfRefs.Values.Any(i => i.PerformancePowerLimit);
        var needCpu = _perfRefs.Values.Any(i => i.PerformanceCpuFrequency || i.PerformanceCpuBoost);
        _ = Task.Run(async () =>
        {
            // 每项独立兜底：某一项刷新失败不能阻断后面的缓存（尤其是 CPU 睿频/频率）
            try { await PerformanceService.RefreshCacheAsync(); } catch { }
            if (needFrame) { try { await FrameLimitService.RefreshCacheAsync(); } catch { } }
            if (needPowerLimit) { try { await CpuPowerService.RefreshCacheAsync(); } catch { } }
            if (needCpu) { try { await PerformanceService.RefreshCpuCacheAsync(); } catch { } }
        }).ContinueWith(_ =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _perfRefreshBusy = false;
                if (_pageWorkActive) RefreshPerformanceTiles();
                if (_perfRefreshAgain)
                {
                    _perfRefreshAgain = false;
                    RefreshPerformanceCacheAsync();
                }
            });
        });
    }

    /// <summary>刷新所有性能监控磁贴的开关状态与读数摘要</summary>
    private void RefreshMonitorTiles()
    {
        foreach (var (refs, item) in _monRefs) TileStyle.FillMonitorState(refs, item);
    }

    // ---- 下载模式 ----

    private bool _dlOpen;              // 遮罩已打开（设置页或运行页）
    private bool _dlRunning;           // 遮罩当前显示"运行中"
    private bool _dlBusy;              // 正在进入/退出（熄屏、静音在后台线程）
    private int _dlFocus;              // 当前焦点行
    private int _dlMinutes = 60;       // 设置页的下载时长（分钟）
    private PowerAction _dlAfter = PowerAction.Sleep; // 完成后动作
    private double _dlSpeed;           // 最近一次采样到的网速（字节/秒）
    private DispatcherTimer? _dlPeekBack; // "查看下载进度"3 秒后自动回到遮罩

    private static readonly SolidColorBrush DownloadAccentBrush =
        new(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xB3, 0x66));
    private static readonly SolidColorBrush DownloadIdleBrush =
        new(Windows.UI.Color.FromArgb(0, 0, 0, 0));

    /// <summary>下载模式磁贴 A/点击：打开进入前设置（此时不熄屏）</summary>
    private void OpenDownloadSetup()
    {
        if (_dlOpen || DownloadModeService.IsActive) return;
        _dlOpen = true;
        _dlRunning = false;
        _dlBusy = false;
        _dlFocus = 0;
        DownloadOverlay.Visibility = Visibility.Visible;
        DownloadSetupPanel.Visibility = Visibility.Visible;
        DownloadRunningPanel.Visibility = Visibility.Collapsed;
        UpdateDownloadSetupVisuals();
    }

    /// <summary>关闭设置页（未进入下载模式，屏幕保持正常）</summary>
    private void CloseDownloadSetup()
    {
        if (!_dlOpen || _dlRunning) return;
        _dlOpen = false;
        DownloadOverlay.Visibility = Visibility.Collapsed;
        DownloadSetupPanel.Visibility = Visibility.Collapsed;
    }

    /// <summary>设置页的行高亮与数值文字</summary>
    private void UpdateDownloadSetupVisuals()
    {
        Border[] rows = [DlDurationRow, DlActionRow, DlStartRow, DlCancelRow];
        for (var i = 0; i < rows.Length; i++)
            LauncherPageTheme.SetPopupSelection(rows[i], i == _dlFocus);
        DlDurationText.Text = _dlMinutes + " 分钟";
        DlActionText.Text = DownloadActionLabel(_dlAfter);
    }

    private void UpdateDownloadRunningVisuals()
    {
        DlPeekRow.BorderBrush = _dlFocus == 0 ? DownloadAccentBrush : DownloadIdleBrush;
        DlCloseRow.BorderBrush = _dlFocus == 1 ? DownloadAccentBrush : DownloadIdleBrush;
    }

    private static string DownloadActionLabel(PowerAction action) => action switch
    {
        PowerAction.Sleep => "睡眠",
        PowerAction.Hibernate => "休眠",
        PowerAction.Shutdown => "关机",
        _ => "不操作"
    };

    /// <summary>开始：记录亮度/音量并熄屏静音，窗口全屏置顶，切到运行页</summary>
    private async Task StartDownloadModeAsync()
    {
        if (_dlBusy) return;
        _dlBusy = true;
        try
        {
            App.Main?.BeginDownloadOverlay();
            var minutes = _dlMinutes;
            var after = _dlAfter;
            await Task.Run(() => DownloadModeService.Enter(minutes, after));
            if (App.Main?.IsExiting == true) return;

            _dlRunning = true;
            _dlFocus = 0;
            DownloadSetupPanel.Visibility = Visibility.Collapsed;
            DownloadRunningPanel.Visibility = Visibility.Visible;
            UpdateDownloadRunningVisuals();
            _dlSpeed = 0;
            UpdateDownloadRunningTexts();
            RefreshDownloadTiles();
        }
        finally
        {
            _dlBusy = false;
        }
    }

    /// <summary>运行页读数：当前时间、剩余时间、网速、完成后动作</summary>
    private void UpdateDownloadRunningTexts()
    {
        if (!_dlRunning) return;
        if (!DownloadModeService.IsActive)
        {
            // 已在别处退出（例如到点执行了电源操作）
            _dlRunning = false;
            return;
        }

        var now = DateTime.Now;
        DlClockText.Text = now.ToString("HH:mm");
        DlClockDate.Text = now.ToString("M月d日 dddd");

        var remain = DownloadModeService.Remaining;
        if (remain <= TimeSpan.Zero)
        {
            _ = FinishDownloadModeAsync();
            return;
        }
        DlRemainText.Text = remain.TotalHours >= 1
            ? $"{(int)remain.TotalHours:00}:{remain.Minutes:00}:{remain.Seconds:00}"
            : $"{remain.Minutes:00}:{remain.Seconds:00}";

        _dlSpeed = DownloadModeService.SampleBytesPerSecond();
        DlSpeedText.Text = DownloadModeService.FormatSpeed(_dlSpeed);
        DlAfterText.Text = DownloadActionLabel(DownloadModeService.AfterAction);
    }

    /// <summary>倒计时结束：恢复屏幕与声音、关掉遮罩，再执行用户选择的睡眠/休眠/关机</summary>
    private async Task FinishDownloadModeAsync()
    {
        if (_dlBusy) return;
        var after = DownloadModeService.AfterAction;
        await ExitDownloadModeAsync(showToast: false);
        if (App.Main?.IsExiting != true && after is PowerAction.Sleep or PowerAction.Hibernate or PowerAction.Shutdown)
            _ = Task.Run(() => PowerService.Execute(after));
    }

    /// <summary>退出下载模式：恢复亮度与声音、还原窗口状态、关闭遮罩</summary>
    private async Task ExitDownloadModeAsync(bool showToast = true)
    {
        if (_dlBusy) return;
        _dlBusy = true;
        try
        {
            _dlPeekBack?.Stop();
            _dlPeekBack = null;
            await Task.Run(DownloadModeService.Exit);
            App.Main?.ShowWindowAfterPeek();  // 若正处在"查看进度"的最小化状态，先还原窗口
            App.Main?.EndDownloadOverlay();
            _dlOpen = false;
            _dlRunning = false;
            DownloadOverlay.Visibility = Visibility.Collapsed;
            DownloadSetupPanel.Visibility = Visibility.Collapsed;
            DownloadRunningPanel.Visibility = Visibility.Collapsed;
            RefreshDownloadTiles();
            if (showToast) ShowToast("已关闭下载模式", ToastKind.Success);
        }
        finally
        {
            _dlBusy = false;
        }
    }

    /// <summary>查看下载进度：先还原屏幕、最小化本窗口并切回下载页，5 秒后自动回来重新熄屏</summary>
    private void PeekDownloadPage()
    {
        if (!DownloadModeService.IsActive || _dlPeekBack is not null) return;
        App.Main?.HideWindowForPeek();
        _ = Task.Run(DownloadModeService.PeekBegin);

        _dlPeekBack = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _dlPeekBack.Tick += (_, _) =>
        {
            _dlPeekBack?.Stop();
            _dlPeekBack = null;
            _ = Task.Run(() =>
            {
                DownloadModeService.PeekEnd();
                DispatcherQueue.TryEnqueue(() => App.Main?.ShowWindowAfterPeek());
            });
        };
        _dlPeekBack.Start();
    }

    /// <summary>下载模式遮罩的手柄输入：设置页 UD 选行 / LB·RB 调值 / A 确认；运行页 LR 选按钮 / A 执行</summary>
    private bool HandleDownloadMode(GamepadButtons b)
    {
        if (!_dlOpen || _dlBusy) return true;

        if (!_dlRunning)
        {
            if (b.HasFlag(GamepadButtons.DPadUp))
            {
                _dlFocus = (_dlFocus + 3) % 4;
                UpdateDownloadSetupVisuals();
                PlayDownloadCue(UiSoundKind.Move);
            }
            else if (b.HasFlag(GamepadButtons.DPadDown))
            {
                _dlFocus = (_dlFocus + 1) % 4;
                UpdateDownloadSetupVisuals();
                PlayDownloadCue(UiSoundKind.Move);
            }
            else if (b.HasFlag(GamepadButtons.LeftShoulder) || b.HasFlag(GamepadButtons.RightShoulder))
            {
                var delta = b.HasFlag(GamepadButtons.RightShoulder) ? 1 : -1;
                if (_dlFocus == 0)
                {
                    _dlMinutes = Math.Clamp(_dlMinutes + delta * 5, 5, 24 * 60);
                    UpdateDownloadSetupVisuals();
                    PlayDownloadCue(UiSoundKind.Select);
                }
                else if (_dlFocus == 1)
                {
                    var actions = new[] { PowerAction.Sleep, PowerAction.Hibernate, PowerAction.Shutdown };
                    var at = Array.IndexOf(actions, _dlAfter);
                    _dlAfter = actions[(at + delta + actions.Length) % actions.Length];
                    UpdateDownloadSetupVisuals();
                    PlayDownloadCue(UiSoundKind.Select);
                }
            }
            else if (b.HasFlag(GamepadButtons.A))
            {
                if (_dlFocus == 2)
                {
                    PlayDownloadCue(UiSoundKind.Confirm);
                    _ = StartDownloadModeAsync();
                }
                else if (_dlFocus == 3)
                {
                    PlayDownloadCue(UiSoundKind.Back);
                    CloseDownloadSetup();
                }
            }
            else if (b.HasFlag(GamepadButtons.B))
            {
                PlayDownloadCue(UiSoundKind.Back);
                CloseDownloadSetup();
            }
            return true;
        }

        // 运行页：只看两个按钮
        if (b.HasFlag(GamepadButtons.DPadLeft) || b.HasFlag(GamepadButtons.DPadRight))
        {
            _dlFocus = 1 - _dlFocus;
            UpdateDownloadRunningVisuals();
            PlayDownloadCue(UiSoundKind.Move);
        }
        else if (b.HasFlag(GamepadButtons.A))
        {
            if (_dlFocus == 0)
            {
                PlayDownloadCue(UiSoundKind.Confirm);
                PeekDownloadPage();
            }
            else
            {
                PlayDownloadCue(UiSoundKind.Back);
                _ = ExitDownloadModeAsync();
            }
        }
        else if (b.HasFlag(GamepadButtons.B))
        {
            PlayDownloadCue(UiSoundKind.Back);
            _ = ExitDownloadModeAsync();
        }
        return true;
    }

    /// <summary>下载模式沿用主页音效：移动/切换/确认/返回各有不同音色，受"界面音效"开关控制</summary>
    private static void PlayDownloadCue(UiSoundKind kind)
    {
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(kind);
    }

    /// <summary>刷新下载模式磁贴（剩余时间秒级变化）</summary>
    private void RefreshDownloadTiles()
    {
        foreach (var (refs, item) in _dlRefs) TileStyle.FillDownloadState(refs, item);
    }

    // 下载模式遮罩的鼠标/触摸入口（手柄走 HandleDownloadMode）
    private void OnDownloadDurationMinusTapped(object sender, TappedRoutedEventArgs e)
        => AdjustDownloadMinutes(-1);

    private void OnDownloadDurationPlusTapped(object sender, TappedRoutedEventArgs e)
        => AdjustDownloadMinutes(1);

    /// <summary>触屏调整下载时长（每次 5 分钟，范围 5 分钟–24 小时），并高亮时长行</summary>
    private void AdjustDownloadMinutes(int dir)
    {
        if (!_dlOpen || _dlRunning || _dlBusy) return;
        _dlFocus = 0;
        _dlMinutes = Math.Clamp(_dlMinutes + dir * 5, 5, 24 * 60);
        UpdateDownloadSetupVisuals();
        PlayDownloadCue(UiSoundKind.Select);
    }

    /// <summary>触屏切换完成后动作（睡眠 → 休眠 → 关机 → 不操作），并高亮动作行</summary>
    private void OnDownloadActionSwitchTapped(object sender, TappedRoutedEventArgs e)
    {
        if (!_dlOpen || _dlRunning || _dlBusy) return;
        _dlFocus = 1;
        var actions = new[] { PowerAction.Sleep, PowerAction.Hibernate, PowerAction.Shutdown };
        var at = Array.IndexOf(actions, _dlAfter);
        _dlAfter = actions[(at + 1 + actions.Length) % actions.Length];
        UpdateDownloadSetupVisuals();
        PlayDownloadCue(UiSoundKind.Select);
    }

    private void OnDownloadStartTapped(object sender, TappedRoutedEventArgs e)
    {
        PlayDownloadCue(UiSoundKind.Confirm);
        _ = StartDownloadModeAsync();
    }

    private void OnDownloadCancelTapped(object sender, TappedRoutedEventArgs e)
    {
        PlayDownloadCue(UiSoundKind.Back);
        CloseDownloadSetup();
    }

    private void OnDownloadPeekTapped(object sender, TappedRoutedEventArgs e)
    {
        PlayDownloadCue(UiSoundKind.Confirm);
        PeekDownloadPage();
    }

    private void OnDownloadCloseTapped(object sender, TappedRoutedEventArgs e)
    {
        PlayDownloadCue(UiSoundKind.Back);
        _ = ExitDownloadModeAsync();
    }

    /// <summary>刷新小黄鸭磁贴的安装/运行状态（每秒轮询或操作后调用）</summary>
    private void RefreshLosslessTiles()
    {
        foreach (var (refs, item) in _lossRefs) TileStyle.FillLosslessState(refs, item);
    }

    /// <summary>刷新小猫咪磁贴的连接状态与当前服务器</summary>
    private void RefreshProxyTiles()
    {
        foreach (var (refs, item) in _proxyRefs) TileStyle.FillProxyTile(refs, item);
    }

    /// <summary>刷新屏幕翻译磁贴的开关状态</summary>
    private void RefreshTranslateTiles()
    {
        foreach (var (refs, item) in _translateRefs) TileStyle.FillScreenTranslateState(refs, item);
    }

    /// <summary>小猫咪 A 键：开关连接，并按结果显示提示</summary>
    private async Task ToggleProxyAsync(LaunchItem item)
    {
        var hint = ProxyService.FirstRunHint();
        if (hint is not null) ShowToast(hint, ToastKind.Success);
        var result = await ProxyService.ToggleAsync(item);
        RefreshProxyTiles();
        if (result.Ok) PersistLayout(); // 记住实际连接的节点
        ShowToast(result.Message, result.Ok
            ? (result.On ? ToastKind.Success : ToastKind.Warning)
            : ToastKind.Warning, sound: result.Ok ? UiSoundKind.Select : UiSoundKind.Error);
    }

    /// <summary>小猫咪 Y 键：更新订阅并选最快节点，按结果显示提示</summary>
    private async Task RefreshFastestProxyAsync(LaunchItem item)
    {
        var hint = ProxyService.FirstRunHint();
        ShowToast(hint ?? "正在更新订阅并测速…", ToastKind.Success);
        var result = await ProxyService.RefreshFastestAsync(item);
        RefreshProxyTiles();
        if (result.Ok) PersistLayout(); // 记住最快的节点，下次启动继续用它
        ShowToast(result.Message, result.Ok ? ToastKind.Success : ToastKind.Warning);
    }

    /// <summary>当前焦点所在的系统小组件磁贴项（磁贴区选中 或 抽屉内层焦点）；不是系统小组件返回 null</summary>
    private LaunchItem? SystemItemInFocus()
    {
        if (_display.Count == 0) return null;
        if (_inDrawer)
        {
            if (FocusedDrawerItem() is not { Kind: LaunchKind.Widget, WidgetKind: WidgetKind.System } inner) return null;
            return inner;
        }
        if (_selected < 0 || _selected >= _display.Count) return null;
        var (item, group) = _display[_selected];
        return group is null && item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.System ? item : null;
    }

    /// <summary>右摇杆 ←/→：在启用的项里循环切换（回绕），播左右滑动动画并持久化（不弹提示条）</summary>
    private void CycleSystemPanel(LaunchItem item, int delta)
    {
        var option = SystemPanelService.CycleOption(item.SystemOptionMask, item.SystemOption, delta);
        if (option == item.SystemOption) return; // 只启用了一项：无需切换
        item.SystemOption = option;
        ConfigService.Save(_items.ToList());
        AnimateSystemSwitch(delta);
    }

    /// <summary>系统小组件切换面板项动画：旧内容向切换方向反向滑出淡出，新内容从另一侧滑入淡入</summary>
    private void AnimateSystemSwitch(int delta) =>
        AnimateTileSwitch(_sysRefs.Select(kv =>
            (kv.Key.SlideRow, (Action)(() => TileStyle.FillSystemTile(kv.Key, kv.Value)))), delta);

    /// <summary>磁贴切换动画：旧内容向切换方向反向滑出淡出，换内容后从另一侧滑入淡入</summary>
    private static void AnimateTileSwitch(IEnumerable<(Grid Slide, Action Refresh)> tiles, int delta)
    {
        var dir = delta >= 0 ? 1 : -1;
        foreach (var (slide, refresh) in tiles)
        {
            if (slide.RenderTransform is not TranslateTransform t)
            {
                t = new TranslateTransform();
                slide.RenderTransform = t;
            }
            var outAnim = new DoubleAnimation
            {
                To = -dir * 26,
                Duration = TimeSpan.FromMilliseconds(80),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            Storyboard.SetTarget(outAnim, t);
            Storyboard.SetTargetProperty(outAnim, "X");
            var opacityOut = new DoubleAnimation
            {
                To = 0,
                Duration = TimeSpan.FromMilliseconds(80),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            Storyboard.SetTarget(opacityOut, slide);
            Storyboard.SetTargetProperty(opacityOut, "Opacity");
            var sbOut = new Storyboard();
            sbOut.Children.Add(outAnim);
            sbOut.Children.Add(opacityOut);
            sbOut.Completed += (_, _) =>
            {
                refresh(); // 换成新选项的内容
                t.X = dir * 26;
                var inAnim = new DoubleAnimation
                {
                    To = 0,
                    Duration = TimeSpan.FromMilliseconds(150),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                Storyboard.SetTarget(inAnim, t);
                Storyboard.SetTargetProperty(inAnim, "X");
                var opacityIn = new DoubleAnimation
                {
                    To = 1,
                    Duration = TimeSpan.FromMilliseconds(150),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                Storyboard.SetTarget(opacityIn, slide);
                Storyboard.SetTargetProperty(opacityIn, "Opacity");
                var sbIn = new Storyboard();
                sbIn.Children.Add(inAnim);
                sbIn.Children.Add(opacityIn);
                sbIn.Begin();
            };
            sbOut.Begin();
        }
    }

    /// <summary>当前焦点所在的性能控制磁贴项（磁贴区选中 或 抽屉内层焦点）；不是性能控制返回 null</summary>
    private LaunchItem? PerformanceItemInFocus()
    {
        if (_display.Count == 0) return null;
        if (_inDrawer)
        {
            if (FocusedDrawerItem() is not { Kind: LaunchKind.Widget, WidgetKind: WidgetKind.Performance } inner) return null;
            return inner;
        }
        if (_selected < 0 || _selected >= _display.Count) return null;
        var (item, group) = _display[_selected];
        return group is null && item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Performance ? item : null;
    }

    /// <summary>电源模式待应用档位（按磁贴项记录；-1=未选择，LB/RB 选择后写入）</summary>
    private readonly Dictionary<LaunchItem, int> _perfPowerPending = new();

    /// <summary>该磁贴的待应用电源档位；未选择时取当前生效档位（不可用返回 -1）</summary>
    private int PerfPowerPending(LaunchItem item)
    {
        if (_perfPowerPending.TryGetValue(item, out var pending) && pending >= 0) return pending;
        var state = PerformanceService.Cached;
        return state.Available ? (int)state.Level : -1;
    }

    /// <summary>全局锁帧待应用值（按磁贴项记录，FPS；-1=未选择，LB/RB 调整后写入）</summary>
    private readonly Dictionary<LaunchItem, int> _perfFramePending = new();

    /// <summary>持续功耗待应用值（按磁贴项记录，W；-1=未选择，LB/RB 按 1W 调整后写入）</summary>
    private readonly Dictionary<LaunchItem, int> _perfPowerLimitPending = new();

    /// <summary>该磁贴的待应用持续功耗；未选择返回 -1（磁贴显示当前生效值）</summary>
    private int PerfPowerLimitPending(LaunchItem item)
        => _perfPowerLimitPending.TryGetValue(item, out var pending) && pending >= 0 ? pending : -1;

    /// <summary>CPU 最高频率待应用值（MHz；-1=未选择，0=不限制）</summary>
    private readonly Dictionary<LaunchItem, int> _perfCpuMhzPending = new();

    /// <summary>该磁贴的待应用 CPU 频率；未选择返回 -1（磁贴显示当前生效值）</summary>
    private int PerfCpuMhzPending(LaunchItem item)
        => _perfCpuMhzPending.TryGetValue(item, out var pending) && pending >= 0 ? pending : -1;

    /// <summary>CPU 睿频待应用状态（-1=未选择，0=关闭，2=开启）</summary>
    private readonly Dictionary<LaunchItem, int> _perfBoostTilePending = new();

    /// <summary>该磁贴的待应用睿频状态；未选择返回 -1（磁贴显示当前生效值）</summary>
    private int PerfBoostTilePending(LaunchItem item)
        => _perfBoostTilePending.TryGetValue(item, out var pending) && pending >= 0 ? pending : -1;

    /// <summary>该磁贴的待应用锁帧值；未选择返回 -1（磁贴显示当前生效值）</summary>
    private int PerfFramePending(LaunchItem item)
        => _perfFramePending.TryGetValue(item, out var pending) && pending >= 0 ? pending : -1;

    /// <summary>LB/RB：按磁贴当前显示的快捷项调节（电源模式循环选档 / 全局锁帧按 5 帧步进）。返回是否消费按键。</summary>
    private bool TryAdjustPerformancePower(int dir)
    {
        if (PerformanceItemInFocus() is not { } item) return false;
        var enabled = TileStyle.EnabledQuickItems(item);
        if (enabled.Length == 0) return false;
        var quick = TileStyle.CurrentQuickItem(item);
        if (quick == TileStyle.PerformanceQuickItem.FrameLimit)
            return AdjustPerformanceFrame(item, dir);
        if (quick == TileStyle.PerformanceQuickItem.PowerLimit)
            return AdjustPerformancePowerLimit(item, dir);
        if (quick == TileStyle.PerformanceQuickItem.CpuFrequency)
            return AdjustPerformanceCpuFrequency(item, dir);
        if (quick == TileStyle.PerformanceQuickItem.CpuBoost)
            return true; // 睿频是开关型：不走 LB/RB 调整，直接按 A 开关并保存
        if (!item.PerformancePowerMode) return false;

        var state = PerformanceService.GetState();
        if (!state.Available) { ShowToast("当前系统不支持电源模式", ToastKind.Warning); return true; }
        var start = PerfPowerPending(item);
        if (start < 0) start = (int)state.Level;
        _perfPowerPending[item] = ((start + dir) % 3 + 3) % 3;
        AnimatePerformanceSwitch(dir);
        return true;
    }

    /// <summary>全局锁帧按 5 帧步进调整（限制在后端支持范围内）；低于下限再往前一档即“关闭”。
    /// 结果只记为待应用，A 才写入</summary>
    private bool AdjustPerformanceFrame(LaunchItem item, int dir)
    {
        const int step = 5;
        var state = FrameLimitService.Cached;
        if (!state.Supported) { ShowToast("没有可用的限帧后端", ToastKind.Warning); return true; }

        var max = state.Maximum - (state.Maximum - state.Minimum) % step;
        var slots = Math.Max(0, (max - state.Minimum) / step);
        var start = _perfFramePending.TryGetValue(item, out var pending) ? pending : state.Fps;
        // 槽位 -1 = 关闭：在最小帧率处继续往前调就落到关闭，再往回调回到最小帧率
        var slot = start <= 0 ? -1 : (int)Math.Round((start - state.Minimum) / (double)step);
        slot = Math.Clamp(slot + dir, -1, slots);
        _perfFramePending[item] = slot < 0 ? 0 : state.Minimum + slot * step;
        RefreshPerformanceTile(item); // 只改数值，不做滑动动画
        return true;
    }

    /// <summary>功耗控制按 1W 调整持续功耗；短时/瞬时功耗在应用时按比例自动跟随</summary>
    private bool AdjustPerformancePowerLimit(LaunchItem item, int dir)
    {
        var state = CpuPowerService.Cached;
        if (!state.Enabled) { ShowToast("按 A 启用功耗控制（需授权）", ToastKind.Warning); return true; }
        if (!state.Supported || state.Limits.Length == 0 || !state.Limits[0].Writable)
        { ShowToast("当前 CPU 功耗接口不可写", ToastKind.Warning); return true; }

        var limit = state.Limits[0];
        var start = _perfPowerLimitPending.TryGetValue(item, out var pending) && pending >= 0
            ? pending : (int)Math.Round(limit.Watts);
        var min = (int)Math.Round(limit.Minimum);
        var max = (int)Math.Round(limit.Maximum);
        _perfPowerLimitPending[item] = Math.Clamp(start + dir, min, max);
        RefreshPerformanceTile(item); // 只改数值，不做滑动动画
        return true;
    }

    /// <summary>CPU 频率按 100MHz 调整最高频率（0=不限制）；右/上为加，左/下为减</summary>
    private bool AdjustPerformanceCpuFrequency(LaunchItem item, int dir)
    {
        var cpu = PerformanceService.CachedCpu;
        // 缓存尚未读到（首次进入/读取失败）时也允许先调整，同时后台补读真实值
        if (!cpu.FrequencySupported) _ = Task.Run(PerformanceService.RefreshCpuCacheAsync);
        var start = _perfCpuMhzPending.TryGetValue(item, out var pending) && pending >= 0
            ? pending : cpu.MaxFrequencyMhz;
        var next = dir > 0
            ? (start < 1000 ? 1000 : Math.Min(start + 100, 5000))
            : (start <= 0 ? 5000 : start <= 1000 ? 0 : start - 100);
        _perfCpuMhzPending[item] = next;
        RefreshPerformanceTile(item); // 只改数值，不做滑动动画
        return true;
    }

    /// <summary>只刷新指定性能磁贴的内容（不重建、不做切换动画）</summary>
    private void RefreshPerformanceTile(LaunchItem item)
    {
        foreach (var (refs, it) in _perfRefs)
        {
            if (!ReferenceEquals(it, item)) continue;
            refs.PendingPower = PerfPowerPending(it);
            refs.PendingFrame = PerfFramePending(it);
            refs.PendingPowerLimit = PerfPowerLimitPending(it);
            refs.PendingCpuMhz = PerfCpuMhzPending(it);
            refs.PendingBoost = PerfBoostTilePending(it);
            TileStyle.FillPerformanceTile(refs, it);
        }
    }

    /// <summary>右摇杆←/→：在已开启的快捷项之间切换（电源模式 → 全局锁帧 → 功耗控制 → CPU 频率 → CPU 睿频）。返回是否消费按键。</summary>
    private bool TryCyclePerformanceQuick(int dir)
    {
        if (PerformanceItemInFocus() is not { } item) return false;
        var enabled = TileStyle.EnabledQuickItems(item);
        if (enabled.Length < 2) return false;

        var index = Array.IndexOf(enabled, TileStyle.CurrentQuickItem(item));
        item.PerformanceOption = (int)enabled[((index + dir) % enabled.Length + enabled.Length) % enabled.Length];
        ConfigService.Save(_items.ToList());
        AnimatePerformanceSwitch(dir);
        return true;
    }

    /// <summary>上一次光标所在的性能控制磁贴（光标移开时用来还原待应用档位）</summary>
    private LaunchItem? _perfFocusPrev;

    /// <summary>光标移开性能控制磁贴后，丢弃待应用档位并恢复为当前已生效的图标和选项</summary>
    private void SyncPerformanceFocus()
    {
        var current = PerformanceItemInFocus();
        var prev = _perfFocusPrev;
        _perfFocusPrev = current;
        if (prev is null || ReferenceEquals(prev, current)) return;
        var hadPower = _perfPowerPending.Remove(prev);
        var hadFrame = _perfFramePending.Remove(prev);
        var hadLimit = _perfPowerLimitPending.Remove(prev);
        var hadCpuMhz = _perfCpuMhzPending.Remove(prev);
        var hadBoost = _perfBoostTilePending.Remove(prev);
        if (!hadPower && !hadFrame && !hadLimit && !hadCpuMhz && !hadBoost) return;
        // 回到当前实际生效值（待应用置空后由 FillPerformanceTile 读服务缓存）
        foreach (var (refs, item) in _perfRefs)
        {
            if (!ReferenceEquals(item, prev)) continue;
            refs.PendingPower = -1;
            refs.PendingFrame = -1;
            refs.PendingPowerLimit = -1;
            refs.PendingCpuMhz = -1;
            refs.PendingBoost = -1;
            TileStyle.FillPerformanceTile(refs, item);
        }
    }

    /// <summary>应用 CPU 最高频率（0=不限制）；写入当前电源方案的交流/直流值</summary>
    private async Task ApplyPerformanceCpuFrequencyAsync(LaunchItem item)
    {
        var profile = PowerProfileService.Active;
        var onAc = PowerProfileService.OnAc;
        var cpu = PerformanceService.CachedCpu;
        // 缓存未就绪时先补读一次，避免误判“不可用”
        if (!cpu.FrequencySupported) cpu = await PerformanceService.RefreshCpuCacheAsync();
        if (!cpu.FrequencySupported) { ShowToast("当前系统未提供 CPU 频率设置", ToastKind.Warning); return; }
        var mhz = _perfCpuMhzPending.TryGetValue(item, out var pending) && pending >= 0
            ? pending : cpu.MaxFrequencyMhz;
        var (ok, message) = await Task.Run(() => PerformanceService.ApplyCpuSetting(false, mhz, onAc));
        ShowToast(message, ok ? ToastKind.Success : ToastKind.Warning);
        if (ok)
        {
            SettingsService.Update(s => profile.MaxFrequencyMhz = mhz);
            await PerformanceService.RefreshCpuCacheAsync();
            RefreshPerformanceTiles();
        }
    }

    /// <summary>应用 CPU 睿频：A 键直接取反并保存（当前开启→关闭，当前关闭→开启）</summary>
    private async Task ApplyPerformanceCpuBoostAsync(LaunchItem item)
    {
        var profile = PowerProfileService.Active;
        var onAc = PowerProfileService.OnAc;
        var cpu = PerformanceService.CachedCpu;
        if (!cpu.BoostSupported) cpu = await PerformanceService.RefreshCpuCacheAsync();
        if (!cpu.BoostSupported) { ShowToast("当前系统未提供睿频设置", ToastKind.Warning); return; }
        var mode = cpu.BoostMode == 0 ? 2 : 0; // 取反：0=关闭，2=开启
        _perfBoostTilePending[item] = mode;
        RefreshPerformanceTile(item);          // 先给出即时反馈，再写入系统
        var (ok, message) = await Task.Run(() => PerformanceService.ApplyCpuSetting(true, mode, onAc));
        ShowToast(message, ok ? ToastKind.Success : ToastKind.Warning);
        if (ok)
        {
            SettingsService.Update(s => profile.Boost = mode);
            await PerformanceService.RefreshCpuCacheAsync();
            RefreshPerformanceTiles();
        }
        else
        {
            _perfBoostTilePending.Remove(item);
            RefreshPerformanceTile(item);
        }
    }

    /// <summary>应用持续功耗；短时（SPPT/PL2）与瞬时（FPPT）按 1.25 / 1.5 倍自动跟随，
    /// 并各自限制在硬件可写范围内（与面板里只调持续功耗的语义一致）</summary>
    private async Task ApplyPerformancePowerLimitAsync(LaunchItem item)
    {
        var profile = PowerProfileService.Active;
        var state = CpuPowerService.Cached;
        if (!state.Enabled)
        {
            // 首次使用：拉起管理员助手授权（写入 MSR 需要）
            DebugLog.Write($"[性能] 磁贴A 功耗：未启用（supported={state.Supported} takeover={CpuPowerService.TakeoverActive}），请求授权");
            var enable = await Task.Run(CpuPowerService.Enable);
            DebugLog.Write("[性能] 启用功耗助手：" + enable.Message);
            ShowToast(enable.Message, enable.Ok ? ToastKind.Success : ToastKind.Warning);
            if (!enable.Ok) return;
            await CpuPowerService.RefreshCacheAsync();
            RefreshPerformanceTiles();
            return;
        }
        if (!state.Supported || state.Limits.Length == 0)
        {
            DebugLog.Write("[性能] 磁贴A 功耗接口不可用：" + state.Message);
            ShowToast("当前 CPU 功耗接口不可用", ToastKind.Warning);
            return;
        }

        var burst = state.Limits.Length > 1 ? state.Limits[1] : null;
        var peak = state.Limits.Length > 2 ? state.Limits[2] : null;
        var pl1 = _perfPowerLimitPending.TryGetValue(item, out var pending) && pending >= 0
            ? pending : (int)Math.Round(state.Limits[0].Watts);
        int Follow(CpuPowerService.Limit? limit, double ratio)
            => limit is null ? 0 : (int)Math.Clamp(Math.Round(pl1 * ratio), limit.Minimum, limit.Maximum);

        var pl2 = Follow(burst, 1.25);
        var fppt = Follow(peak, 1.5);

        var targets = new List<(int Index, double Watts)> { (0, pl1) };
        if (burst is not null) targets.Add((1, Math.Max(pl2, pl1)));
        if (peak is not null) targets.Add((2, Math.Max(fppt, burst is null ? pl1 : Math.Max(pl2, pl1))));
        var current = state.Limits.Select(l => l.Watts).ToArray();
        DebugLog.Write($"[性能] 磁贴A 功耗：目标 PL1={pl1} 当前={string.Join("/", current.Select(w => w.ToString("0.#")))}");
        var (ok, message) = await ApplyPowerLimitsAsync(targets.ToArray(), current);
        DebugLog.Write($"[性能] 磁贴A 功耗结果：{ok} {message}");
        if (ok)
        {
            await CpuPowerService.RefreshCacheAsync();
            RefreshPerformanceTiles();
            var summary = peak is not null
                ? $"持续功耗 {pl1} W（短时 {pl2} W / 瞬时 {fppt} W）"
                : burst is not null
                    ? $"持续功耗 {pl1} W（短时 {pl2} W）"
                    : $"持续功耗 {pl1} W";
            ShowToast(summary, ToastKind.Success);
            await SaveCpuPowerSettingsAsync(profile); // 记住目标值，重启后自动写回
        }
        else
        {
            ShowToast(message, ToastKind.Warning);
        }
    }

    /// <summary>A：应用磁贴上选好的快捷项（电源模式写入 Windows / 全局锁帧写入限帧后端 / 功耗控制写入持续功耗 / CPU 频率与睿频写入当前方案）</summary>
    private async void ApplyPerformancePowerMode(LaunchItem item)
    {
        var profile = PowerProfileService.Active;
        if (TileStyle.CurrentQuickItem(item) == TileStyle.PerformanceQuickItem.CpuBoost && item.PerformanceCpuBoost)
        {
            await ApplyPerformanceCpuBoostAsync(item);
            return;
        }
        if (TileStyle.CurrentQuickItem(item) == TileStyle.PerformanceQuickItem.CpuFrequency && item.PerformanceCpuFrequency)
        {
            await ApplyPerformanceCpuFrequencyAsync(item);
            return;
        }
        if (TileStyle.CurrentQuickItem(item) == TileStyle.PerformanceQuickItem.PowerLimit && item.PerformancePowerLimit)
        {
            await ApplyPerformancePowerLimitAsync(item);
            return;
        }
        if (TileStyle.CurrentQuickItem(item) == TileStyle.PerformanceQuickItem.FrameLimit && item.PerformanceFrameLimit)
        {
            var frameState = FrameLimitService.Cached;
            if (!frameState.Supported) { ShowToast("没有可用的限帧后端", ToastKind.Warning); return; }
            var fps = _perfFramePending.TryGetValue(item, out var pendingFrame) && pendingFrame >= 0
                ? pendingFrame : frameState.Fps;
            var (frameOk, frameMessage) = await Task.Run(() => FrameLimitService.Apply(frameState, fps, false));
            ShowToast(frameMessage, frameOk ? ToastKind.Success : ToastKind.Warning);
            if (frameOk)
            {
                SettingsService.Update(s => profile.FrameLimitFps = fps);
                await FrameLimitService.RefreshCacheAsync();
            }
            RefreshPerformanceTiles();
            return;
        }

        var state = PerformanceService.GetState();
        if (!state.Available)
        {
            DebugLog.Write("[性能] 磁贴A 电源模式不可用：" + PerformanceService.DescribeOverlay());
            ShowToast("当前系统不支持电源模式", ToastKind.Warning);
            return;
        }
        var pending = PerfPowerPending(item);
        // 重启后运行时选择会清空：直接按当前档位应用，避免卡在“先用 LB/RB 选择”
        if (pending < 0) pending = (int)state.Level;

        DebugLog.Write($"[性能] 磁贴A 电源模式：请求={pending} 当前={state.Level}");
        var (ok, message) = await Task.Run(() => PerformanceService.ApplyLevel((PerformanceLevel)pending));
        DebugLog.Write($"[性能] 磁贴A 电源模式结果：{ok} {message}");
        ShowToast(message, ok ? ToastKind.Success : ToastKind.Warning);
        if (ok) SettingsService.Update(s => profile.PowerMode = pending);
        RefreshPerformanceTiles();
    }

    /// <summary>电源模式切换动画：旧档位反向滑出淡出，换内容后从另一侧滑入淡入（与系统小组件同手感）</summary>
    private void AnimatePerformanceSwitch(int delta)
    {
        var dir = delta >= 0 ? 1 : -1;
        foreach (var (refs, item) in _perfRefs.ToList())
        {
            var slide = refs.SlideRow;
            if (slide.RenderTransform is not TranslateTransform t)
            {
                t = new TranslateTransform();
                slide.RenderTransform = t;
            }
            var outAnim = new DoubleAnimation
            {
                To = -dir * 26,
                Duration = TimeSpan.FromMilliseconds(80),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            Storyboard.SetTarget(outAnim, t);
            Storyboard.SetTargetProperty(outAnim, "X");
            var opacityOut = new DoubleAnimation
            {
                To = 0,
                Duration = TimeSpan.FromMilliseconds(80),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            Storyboard.SetTarget(opacityOut, slide);
            Storyboard.SetTargetProperty(opacityOut, "Opacity");
            var sbOut = new Storyboard();
            sbOut.Children.Add(outAnim);
            sbOut.Children.Add(opacityOut);
            sbOut.Completed += (_, _) =>
            {
                refs.PendingPower = PerfPowerPending(item);
                refs.PendingFrame = PerfFramePending(item);
                refs.PendingPowerLimit = PerfPowerLimitPending(item);
                refs.PendingCpuMhz = PerfCpuMhzPending(item);
                refs.PendingBoost = PerfBoostTilePending(item);
                TileStyle.FillPerformanceTile(refs, item);
                t.X = dir * 26;
                var inAnim = new DoubleAnimation
                {
                    To = 0,
                    Duration = TimeSpan.FromMilliseconds(150),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                Storyboard.SetTarget(inAnim, t);
                Storyboard.SetTargetProperty(inAnim, "X");
                var opacityIn = new DoubleAnimation
                {
                    To = 1,
                    Duration = TimeSpan.FromMilliseconds(150),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                Storyboard.SetTarget(opacityIn, slide);
                Storyboard.SetTargetProperty(opacityIn, "Opacity");
                var sbIn = new Storyboard();
                sbIn.Children.Add(inAnim);
                sbIn.Children.Add(opacityIn);
                sbIn.Begin();
            };
            sbOut.Begin();
        }
    }

    /// <summary>LB/RB：调整当前系统小组件（音量/亮度 ±）；不是系统小组件或当前项不支持调整时返回 false（交回原语义）</summary>
    private bool TryAdjustSystem(int delta)
    {
        if (SystemItemInFocus() is not { } item) return false;
        var panel = SystemPanelService.FromOption(
            SystemPanelService.NormalizeOption(item.SystemOptionMask, item.SystemOption));
        if (!SystemPanelService.SupportsAdjust(panel)) return false;
        if (panel == SystemPanel.Brightness)
        {
            // 亮度走 WMI，必须离开 UI 线程执行（否则会阻塞界面，且在部分设备上会和 XAML 争用 COM 导致闪退）
            _ = AdjustBrightnessAsync(delta);
            return true;
        }
        if (!SystemPanelService.Adjust(panel, delta))
        {
            ShowToast("音量控制不可用", ToastKind.Warning);
            return true;
        }
        RefreshSystemTiles();
        return true;
    }

    /// <summary>后台调整亮度，完成后再回 UI 线程刷新读数</summary>
    private async Task AdjustBrightnessAsync(int delta)
    {
        var ok = await Task.Run(() => SystemPanelService.AdjustBrightness(delta));
        if (!ok)
        {
            ShowToast("当前设备不支持亮度调节", ToastKind.Warning);
            return;
        }
        await SystemPanelService.RefreshBrightnessAsync();
        RefreshSystemTiles();
    }

    /// <summary>刷新所有前台应用监测磁贴的内容（只改图标与文字不重建磁贴）</summary>
    private void RefreshForegroundTiles()
    {
        foreach (var (refs, _) in _fgRefs) TileStyle.FillForegroundTile(refs);
    }

    /// <summary>磁贴换图淡入动画（1 秒）</summary>
    private static void FadeIn(UIElement el)
    {
        var anim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = new Duration(TimeSpan.FromSeconds(1))
        };
        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        sb.Children.Add(anim);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(anim, el);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(anim, "Opacity");
        sb.Begin();
    }

    // ---- 选择 / 导航 ----

    private sealed class TileScaleState
    {
        public float From = 1f;
        public float To = 1f;
        public long StartTick;
        public int DurationMs;

        public float Current()
        {
            if (DurationMs <= 0) return To;
            var elapsed = Environment.TickCount64 - StartTick;
            if (elapsed >= DurationMs) return To;
            if (elapsed <= 0) return From;
            var t = (float)elapsed / DurationMs;
            var k = 1f - (1f - t) * (1f - t) * (1f - t);
            return From + (To - From) * k;
        }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Border, TileScaleState> TileScaleStates = new();
    private Storyboard? _pageSlideSb;
    private float _haloVisualScaleTarget = 1f;

    private static void ApplyVisualScale(UIElement element, double width, double height, float? fromScale, float toScale, int durationMs, bool animate)
    {
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            if (width > 0 && height > 0)
                visual.CenterPoint = new Vector3((float)(width / 2.0), (float)(height / 2.0), 0f);
            if (!animate || durationMs <= 0)
            {
                visual.StopAnimation("Scale");
                visual.Scale = new Vector3(toScale, toScale, 1f);
                return;
            }
            var compositor = visual.Compositor;
            var anim = compositor.CreateVector3KeyFrameAnimation();
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1.0f), new Vector2(0.36f, 1.0f));
            anim.Duration = TimeSpan.FromMilliseconds(durationMs);
            if (fromScale is { } start)
                anim.InsertKeyFrame(0.0f, new Vector3(start, start, 1f));
            anim.InsertKeyFrame(1.0f, new Vector3(toScale, toScale, 1f), ease);
            visual.StartAnimation("Scale", anim);
        }
        catch { }
    }

    private void ResetTileScale(Border tile)
    {
        var state = TileScaleStates.GetOrCreateValue(tile);
        var w = tile.Width > 0 ? tile.Width : tile.ActualWidth;
        var h = tile.Height > 0 ? tile.Height : tile.ActualHeight;
        if (MathF.Abs(state.To - 1f) > 0.0005f || state.DurationMs > 0)
        {
            state.From = 1f;
            state.To = 1f;
            state.DurationMs = 0;
            ApplyVisualScale(tile, w, h, null, 1f, 0, animate: false);
        }
        if (!_inDrawer && _selectionHalo is { } halo && ReferenceEquals(halo.DataContext, tile))
        {
            _haloVisualScaleTarget = 1f;
            ApplyVisualScale(halo, w, h, null, 1f, 0, animate: false);
        }
    }

    private void AnimateTileScale(Border tile, double toScale, int durationMs = 140, bool animate = true, bool syncHalo = true)
    {
        if (ReferenceEquals(_dragTile, tile) && _dragMoved) return;
        if (_groupAnimating) return;

        var target = (float)toScale;
        var state = TileScaleStates.GetOrCreateValue(tile);
        var w = tile.Width > 0 ? tile.Width : tile.ActualWidth;
        var h = tile.Height > 0 ? tile.Height : tile.ActualHeight;
        if (animate && MathF.Abs(state.To - target) < 0.0005f) return;

        var cur = state.Current();
        if (!animate || durationMs <= 0 || MathF.Abs(cur - target) < 0.0005f)
        {
            state.From = target;
            state.To = target;
            state.DurationMs = 0;
            ApplyVisualScale(tile, w, h, null, target, 0, animate: false);
            if (syncHalo && !_inDrawer && _selectionHalo is { } haloStatic && ReferenceEquals(haloStatic.DataContext, tile))
            {
                _haloVisualScaleTarget = target;
                ApplyVisualScale(haloStatic, w, h, null, target, 0, animate: false);
            }
            return;
        }

        state.From = cur;
        state.To = target;
        state.StartTick = Environment.TickCount64;
        state.DurationMs = durationMs;
        ApplyVisualScale(tile, w, h, null, target, durationMs, animate: true);
        if (syncHalo && !_inDrawer && _selectionHalo is { } haloAnim && ReferenceEquals(haloAnim.DataContext, tile))
        {
            _haloVisualScaleTarget = target;
            ApplyVisualScale(haloAnim, w, h, null, target, durationMs, animate: true);
        }
    }

    private void SyncHaloScale(Border tile, bool tileChanged, bool sizeChanged, bool animate)
    {
        if (_selectionHalo is not { } halo) return;
        var w = tile.Width > 0 ? tile.Width : tile.ActualWidth;
        var h = tile.Height > 0 ? tile.Height : tile.ActualHeight;
        var dragging = _moving && ReferenceEquals(_dragTile, tile) && _dragMoved;
        if (_inDrawer || dragging)
        {
            _haloVisualScaleTarget = 1f;
            ApplyVisualScale(halo, w, h, null, 1f, 0, animate: false);
            return;
        }

        var state = TileScaleStates.GetOrCreateValue(tile);
        if (!animate || state.DurationMs <= 0)
        {
            _haloVisualScaleTarget = state.To;
            ApplyVisualScale(halo, w, h, null, state.To, 0, animate: false);
            return;
        }
        var remaining = (int)(state.DurationMs - (Environment.TickCount64 - state.StartTick));
        if (remaining <= 8)
        {
            _haloVisualScaleTarget = state.To;
            ApplyVisualScale(halo, w, h, null, state.To, 0, animate: false);
            return;
        }
        if (!tileChanged && !sizeChanged && MathF.Abs(_haloVisualScaleTarget - state.To) < 0.0005f) return;
        _haloVisualScaleTarget = state.To;
        ApplyVisualScale(halo, w, h, tileChanged ? state.Current() : null, state.To, remaining, animate: true);
    }

    private void PulseTilePress(Border tile)
    {
        if (ReferenceEquals(_dragTile, tile) && _dragMoved) return;
        AnimateTileScale(tile, 0.962, 75);
        _ = RestoreTileScaleAfterPressAsync(tile);
    }

    private async Task RestoreTileScaleAfterPressAsync(Border tile)
    {
        try
        {
            await Task.Delay(80);
            if (!ReferenceEquals(tile.Parent, TileHost)) return;
            var isSel = !_inDrawer && _selected >= 0 && _selected < _tiles.Count && ReferenceEquals(_tiles[_selected], tile);
            AnimateTileScale(tile, isSel ? 1.028 : 1.0, 130);
        }
        catch { }
    }

    private void UpdateSelection(bool scrollToSelection = true, int? previousSelection = null, bool animate = true)
    {
        // 手柄光标是磁贴描边：先撤掉可能残留的系统焦点框（呼出/重建磁贴后音乐播放键等
        // 控件若曾拿到焦点，会多出一圈框，且随页面滚动和选中框一起移动）
        FocusRing.HideCurrent(XamlRoot);
        for (var i = 0; i < _tiles.Count; i++)
        {
            if (previousSelection.HasValue && i != previousSelection.Value && i != _selected) continue;
            var t = _tiles[i];
            var selected = !_inDrawer && i == _selected;
            // 封面磁贴聚焦时底部平滑浮现名称，离开后恢复纯享封面
            TileStyle.SetCoverTitleVisible(t, selected);
            // 焦点在抽屉区域时不点亮磁贴区选中框（避免与内层焦点/面板强调色混淆）
            if (selected)
            {
                // 保持磁贴内边距，清晰的描边由光晕层盖在磁贴外侧。
                if (SettingsService.Current.EffectiveTileTheme == TileTheme.PixelArcade)
                    MechaConsole.SetTileOutline(t, TileStyle.HomeIdleBorderColor, 1);
                else
                    MechaConsole.SetTileOutline(t, TileStyle.HomeFocusColor, 2);
                Microsoft.UI.Xaml.Controls.Canvas.SetZIndex(t, 2);
                if (!(_moving && ReferenceEquals(_dragTile, t) && _dragMoved))
                    AnimateTileScale(t, 1.028, 140, animate: animate, syncHalo: false);
            }
            else
            {
                // 移动模式标记/抓取描边优先于默认描边（否则标记看起来"没效果"）
                var (item, _) = i < _display.Count ? _display[i] : default;
                if (_moving && item is not null && _marked.Contains(item))
                {
                    MechaConsole.SetTileOutline(t, TileStyle.EditMarkColor(), 3);
                }
                else if (_moving && item is not null && ReferenceEquals(_grabbed, item))
                {
                    MechaConsole.SetTileOutline(t, TileStyle.EditGrabColor, 3);
                }
                else
                {
                    MechaConsole.SetTileOutline(t, TileStyle.HomeIdleBorderColor, 1);
                }
                Microsoft.UI.Xaml.Controls.Canvas.SetZIndex(t, 0);
                if (!(_moving && ReferenceEquals(_dragTile, t) && _dragMoved))
                    AnimateTileScale(t, 1.0, 140, animate: animate, syncHalo: false);
            }
        }
        if (scrollToSelection && !HomeViewportLocked && !_inDrawer && _selected >= 0 && _selected < _tiles.Count)
        {
            var selectedTile = _tiles[_selected];
            var tileTop = Canvas.GetTop(selectedTile);
            var tileHeight = selectedTile.Height > 0 ? selectedTile.Height : selectedTile.ActualHeight;
            var tileBottom = tileTop + tileHeight;
            var viewport = TileScroll.ViewportHeight;
            var curOffset = TileScroll.VerticalOffset;
            const double margin = 24;

            var targetOffset = curOffset;
            if (viewport <= 0 || tileTop < curOffset + margin || tileHeight + margin * 2 > viewport)
                targetOffset = Math.Max(0, tileTop - margin);
            else if (tileBottom > curOffset + viewport - margin)
                targetOffset = tileBottom - viewport + margin;

            targetOffset = Math.Clamp(targetOffset, 0, Math.Max(0, TileScroll.ScrollableHeight));
            if (Math.Abs(targetOffset - curOffset) > 0.5)
                TileScroll.ChangeView(null, targetOffset, null, disableAnimation: previousSelection.HasValue);
        }
        UpdateDrawerSelection(animateHalo: animate); // 区域内部焦点描边 / 面板"在区域内"强调色
        UpdateWallpaperInfo();   // 壁纸磁贴：选中时显示标题与壁纸信息，光标移开即隐藏
        SyncPerformanceFocus();  // 性能磁贴：光标移开后恢复当前已生效的电源模式
        RefreshHomeHints();      // 顶部提示条动态区：随选中磁贴换文案（固定区不动）
    }

    // 由外向内绘制柔光、深色分隔线和主题亮边。两道实线都进入卡面，贴着滚动视口边缘也看得清。
    private static readonly (double Outset, double Stroke, byte Alpha, bool Keyline)[] SelectionRings =
    [
        (14, 14, 0x0A, false),
        (9, 9, 0x15, false),
        (5, 5, 0x28, false),
        (2.5, 2.5, 0x52, false),
        (0, 4.5, 0xFF, true),
        (0, 2.75, 0xFF, false)
    ];
    private Canvas? _selectionHalo;
    private Canvas? _selectionHaloHost;
    private Microsoft.UI.Xaml.Shapes.Path? _mechaFocusFrame;
    private Microsoft.UI.Xaml.Shapes.Path? _cyberSlotFrame;
    private Microsoft.UI.Xaml.Shapes.Path? _arcadeTileFrame;
    private Canvas? _crimsonTileFrame;
    private Canvas? _auroraTileFrame;
    private Canvas? _consoleTileFrame;
    private TileTheme _consoleTileTheme;
    private bool _consoleTileLight;

    private void UpdateSelectionHalo(bool animateScale = true)
    {
        var tiles = _inDrawer ? _drawerInnerTiles : _tiles;
        var index = _inDrawer ? _drawerFocusPos : _selected;
        var tile = index >= 0 && index < tiles.Count ? tiles[index] : null;
        var host = tile is null ? null : _inDrawer ? _drawerInnerCanvas : TileHost;

        if (_selectionHalo is { } existing && _selectionHaloHost is { } previousHost && !ReferenceEquals(previousHost, host))
        {
            previousHost.Children.Remove(existing);
            _selectionHaloHost = null;
        }
        if (tile is null || host is null)
        {
            if (_selectionHalo is not null) _selectionHalo.DataContext = null;
            return;
        }

        var halo = _selectionHalo ??= CreateSelectionHalo();
        var hostChanged = !ReferenceEquals(_selectionHaloHost, host) || !host.Children.Contains(halo);
        var tileChanged = hostChanged || !ReferenceEquals(halo.DataContext, tile);
        var sizeChanged = double.IsNaN(halo.Width) || double.IsNaN(halo.Height)
            || Math.Abs(halo.Width - tile.Width) > 0.1 || Math.Abs(halo.Height - tile.Height) > 0.1;

        var targetLeft = Canvas.GetLeft(tile);
        var targetTop = Canvas.GetTop(tile);
        halo.Width = tile.Width;
        halo.Height = tile.Height;
        Canvas.SetLeft(halo, targetLeft);
        Canvas.SetTop(halo, targetTop);
        halo.DataContext = tile;

        var radius = tile.CornerRadius.TopLeft;
        var focus = TileStyle.HomeFocusColor;
        var mecha = SettingsService.Current.EffectiveTileTheme == TileTheme.MechaWorkshop;
        var armored = mecha && MechaConsole.HasFace(tile);
        var cyber = SettingsService.Current.EffectiveTileTheme == TileTheme.Cyberpunk;
        var arcade = SettingsService.Current.EffectiveTileTheme == TileTheme.PixelArcade;
        var crimson = SettingsService.Current.EffectiveTileTheme == TileTheme.CrimsonObsidian && CrimsonBladeVisuals.HasFace(tile);
        var aurora = SettingsService.Current.EffectiveTileTheme == TileTheme.AuroraEmerald && AuroraPrismVisuals.HasFace(tile);
        var effTheme = SettingsService.Current.EffectiveTileTheme;
        var console = AppSettings.IsBigScreenTileTheme(effTheme) && ConsoleThemeVisuals.HasFace(tile);
        var consoleLight = console && LauncherAppearance.UsesLightPages(effTheme);
        var quiet = cyber || effTheme is TileTheme.BlackGold or TileTheme.NightVoyage;
        var slot = cyber ? GameThemeVisuals.HomeSlot(tile) : null;
        for (var i = 0; i < SelectionRings.Length; i++)
        {
            var (outset, stroke, alpha, keyline) = SelectionRings[i];
            var ring = (Border)halo.Children[i];
            var visible = mecha ? !armored && outset == 0 : !quiet || outset == 0;
            ring.Visibility = visible && slot is null && !arcade && !crimson && !aurora && !console ? Visibility.Visible : Visibility.Collapsed;
            ring.BorderThickness = new Thickness(quiet ? (keyline ? 2 : 1.5) : mecha && keyline ? 2.25 : stroke);
            ring.Width = tile.Width + outset * 2;
            ring.Height = tile.Height + outset * 2;
            ring.CornerRadius = new CornerRadius(radius + outset);
            var color = keyline ? TileStyle.HomeFocusKeyline : focus;
            ((SolidColorBrush)ring.BorderBrush).Color = Windows.UI.Color.FromArgb(alpha, color.R, color.G, color.B);
        }
        if (slot is not null && _cyberSlotFrame is null)
        {
            _cyberSlotFrame = new Microsoft.UI.Xaml.Shapes.Path
            {
                IsHitTestVisible = false, StrokeThickness = 1.75, Stroke = new SolidColorBrush(CyberInventorySlot.FocusColor)
            };
            halo.Children.Add(_cyberSlotFrame);
        }
        if (_cyberSlotFrame is { } slotFrame)
        {
            slotFrame.Visibility = slot is null ? Visibility.Collapsed : Visibility.Visible;
            if (!ReferenceEquals(slotFrame.Tag, slot))
            {
                slotFrame.Tag = slot;
                slotFrame.Data = slot is null ? null : CyberInventorySlot.CreateFocusMarks(slot.Width, slot.Height);
            }
        }
        if (arcade && _arcadeTileFrame is null)
        {
            _arcadeTileFrame = PixelArcadeVisuals.CreateCursor();
            halo.Children.Add(_arcadeTileFrame);
        }
        if (_arcadeTileFrame is { } arcadeFrame)
        {
            arcadeFrame.Visibility = arcade ? Visibility.Visible : Visibility.Collapsed;
            if (arcade && !(arcadeFrame.Tag is ValueTuple<double, double> cur && Math.Abs(cur.Item1 - tile.Width) <= 0.1 && Math.Abs(cur.Item2 - tile.Height) <= 0.1))
            {
                arcadeFrame.Tag = (tile.Width, tile.Height);
                arcadeFrame.Data = PixelArcadeVisuals.CursorGeometry(tile.Width, tile.Height);
            }
        }
        if (armored && _mechaFocusFrame is null)
        {
            _mechaFocusFrame = MechaConsole.CreateFocusFrame();
            halo.Children.Add(_mechaFocusFrame);
        }
        if (_mechaFocusFrame is { } frame)
        {
            frame.Visibility = armored ? Visibility.Visible : Visibility.Collapsed;
            if (armored && !(frame.Tag is ValueTuple<double, double> cur && Math.Abs(cur.Item1 - tile.Width) <= 0.1 && Math.Abs(cur.Item2 - tile.Height) <= 0.1))
            {
                frame.Tag = (tile.Width, tile.Height);
                MechaConsole.PositionFocusFrame(frame, tile.Width, tile.Height);
            }
        }
        if (crimson && _crimsonTileFrame is null)
        {
            _crimsonTileFrame = CrimsonBladeVisuals.CreateFocusOverlay();
            halo.Children.Add(_crimsonTileFrame);
        }
        if (_crimsonTileFrame is { } crimsonFrame)
        {
            crimsonFrame.Visibility = crimson ? Visibility.Visible : Visibility.Collapsed;
            if (crimson && !(crimsonFrame.Tag is ValueTuple<double, double> cur && Math.Abs(cur.Item1 - tile.Width) <= 0.1 && Math.Abs(cur.Item2 - tile.Height) <= 0.1))
            {
                crimsonFrame.Tag = (tile.Width, tile.Height);
                CrimsonBladeVisuals.PositionFocusOverlay(crimsonFrame, tile.Width, tile.Height);
            }
        }
        if (aurora && _auroraTileFrame is null)
        {
            _auroraTileFrame = AuroraPrismVisuals.CreateFocusOverlay();
            halo.Children.Add(_auroraTileFrame);
        }
        if (_auroraTileFrame is { } auroraFrame)
        {
            auroraFrame.Visibility = aurora ? Visibility.Visible : Visibility.Collapsed;
            var auroraRadius = radius > 0 ? radius : 9;
            if (aurora && !(auroraFrame.Tag is ValueTuple<double, double, double> cur && Math.Abs(cur.Item1 - tile.Width) <= 0.1 && Math.Abs(cur.Item2 - tile.Height) <= 0.1 && Math.Abs(cur.Item3 - auroraRadius) <= 0.1))
            {
                auroraFrame.Tag = (tile.Width, tile.Height, auroraRadius);
                AuroraPrismVisuals.PositionFocusOverlay(auroraFrame, tile.Width, tile.Height, auroraRadius);
            }
        }
        if (_consoleTileFrame is not null && (!console || _consoleTileTheme != effTheme || _consoleTileLight != consoleLight))
        {
            halo.Children.Remove(_consoleTileFrame);
            _consoleTileFrame = null;
        }
        if (console && _consoleTileFrame is null)
        {
            _consoleTileTheme = effTheme;
            _consoleTileLight = consoleLight;
            _consoleTileFrame = ConsoleThemeVisuals.CreateFocusOverlay(effTheme);
            halo.Children.Add(_consoleTileFrame);
        }
        if (_consoleTileFrame is { } consoleFrame)
        {
            consoleFrame.Visibility = console ? Visibility.Visible : Visibility.Collapsed;
            var consoleRadius = radius > 0 ? radius : TileStyle.Radius;
            if (console && !(consoleFrame.Tag is ValueTuple<double, double, double> cur && Math.Abs(cur.Item1 - tile.Width) <= 0.1 && Math.Abs(cur.Item2 - tile.Height) <= 0.1 && Math.Abs(cur.Item3 - consoleRadius) <= 0.1))
            {
                consoleFrame.Tag = (tile.Width, tile.Height, consoleRadius);
                ConsoleThemeVisuals.PositionFocusOverlay(consoleFrame, effTheme, tile.Width, tile.Height, consoleRadius);
            }
        }
        if (!host.Children.Contains(halo)) host.Children.Add(halo);
        _selectionHaloHost = host;
        SyncHaloScale(tile, tileChanged, sizeChanged, animateScale);
    }

    private static Canvas CreateSelectionHalo()
    {
        // 和磁贴同画布并跟随其位移；独立绘制，磁贴透明度不会把选中框一起变淡。
        var halo = new Canvas { IsHitTestVisible = false };
        Canvas.SetZIndex(halo, 3);
        halo.SetBinding(RenderTransformProperty, new Binding { Path = new PropertyPath(nameof(RenderTransform)) });
        halo.SetBinding(RenderTransformOriginProperty, new Binding { Path = new PropertyPath(nameof(RenderTransformOrigin)) });
        foreach (var (outset, stroke, _, _) in SelectionRings)
        {
            var ring = new Border
            {
                BorderThickness = new Thickness(stroke),
                BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
            };
            Canvas.SetLeft(ring, -outset);
            Canvas.SetTop(ring, -outset);
            halo.Children.Add(ring);
        }
        return halo;
    }

    /// <summary>壁纸磁贴信息条：只有当前选中的壁纸磁贴显示，其它一律隐藏</summary>
    private void UpdateWallpaperInfo()
    {
        foreach (var (refs, index) in _wallpaperRefs)
        {
            var show = !_inDrawer && index == _selected && index >= 0 && index < _display.Count;
            refs.InfoBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) continue;
            var item = _display[index].item;
            refs.InfoTitle.Text = "壁纸";
            refs.InfoText.Text = WallpaperService.InfoOf(item);
        }
    }

    /// <summary>当前选中的是不是壁纸小组件磁贴</summary>
    private bool IsWallpaperSelected() =>
        _selected >= 0 && _selected < _display.Count
        && _display[_selected].item is { Kind: LaunchKind.Widget, WidgetKind: WidgetKind.Wallpaper };

    /// <summary>Y：收藏当前壁纸（收藏的壁纸在轮播中出现得更频繁，并持久化到配置）</summary>
    private void LikeSelectedWallpaper()
    {
        if (!IsWallpaperSelected()) return;
        LikeWallpaper(_display[_selected].item);
    }

    private void LikeWallpaper(LaunchItem item)
    {
        var file = WallpaperService.CurrentFile(item);
        if (file is null)
        {
            ShowToast("壁纸还没下载好，请稍后再试", ToastKind.Warning);
            return;
        }
        var name = Path.GetFileName(file);
        if (item.WallpaperLiked.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
        {
            ShowToast("这张壁纸已经收藏过了", ToastKind.Warning);
            return;
        }
        item.WallpaperBlocked.RemoveAll(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        item.WallpaperLiked.Add(name);
        ConfigService.Save(_items.ToList());
        WallpaperService.Register(item);
        UpdateWallpaperInfo();
        ShowToast("已收藏当前壁纸", ToastKind.Success);
    }

    /// <summary>选中磁贴是否可 Y 关闭（程序/网站/文件夹=可；组/小组件=不可）</summary>
    private bool IsClosableSelected()
    {
        if (_selected < 0 || _selected >= _display.Count) return false;
        var (item, group) = _display[_selected];
        return group is null && item.Kind is LaunchKind.App or LaunchKind.Url or LaunchKind.Folder;
    }

    /// <summary>方向选择：按磁贴矩形找指定方向最近邻。返回 true=发生了移动（供"最底行 ↓ 进入抽屉"判断）</summary>
    private bool MoveSelection(int dx, int dy)
    {
        if (_tiles.Count == 0) return false;
        var cur = Math.Clamp(_selected, 0, _tiles.Count - 1);
        var best = FindNearestTile(cur, dx, dy);
        if (best < 0) return false;
        var previous = _selected;
        _selected = best;
        UpdateSelection(previousSelection: previous);
        return true;
    }

    private static Windows.Foundation.Rect TileRect(Border b) =>
        new(Canvas.GetLeft(b), Canvas.GetTop(b), b.Width, b.Height);

    /// <summary>
    /// 方向最近邻（磁贴尺寸不一也只会走到紧邻的磁贴）：
    /// 用矩形边缘的推进距离 + 侧向重叠量评分，而不是中心点距离——
    /// 大磁贴中心偏得远，中心距离会跳过紧挨着的小磁贴。返回 -1 表示该方向没有候选。
    /// </summary>
    private int FindNearestTile(int from, int dx, int dy, Func<int, bool>? exclude = null)
    {
        if (from < 0 || from >= _tiles.Count) return -1;
        var cr = TileRect(_tiles[from]);
        var curX = cr.X + cr.Width / 2;
        var curY = cr.Y + cr.Height / 2;
        var horizontal = dx != 0;
        var sign = horizontal ? dx : dy;

        var best = -1;
        var bestScore = double.MaxValue;
        var bestPrimary = double.MaxValue;
        for (var i = 0; i < _tiles.Count; i++)
        {
            if (i == from) continue;
            if (exclude is not null && exclude(i)) continue;
            var r = TileRect(_tiles[i]);
            var cx = r.X + r.Width / 2;
            var cy = r.Y + r.Height / 2;

            // 中心必须在移动方向前方
            var centerDelta = horizontal ? (cx - curX) * sign : (cy - curY) * sign;
            if (centerDelta < 1) continue;

            // 边缘推进距离（<=0 = 紧贴或轻微重叠）
            var edge = horizontal
                ? (sign > 0 ? r.X - (cr.X + cr.Width) : cr.X - (r.X + r.Width))
                : (sign > 0 ? r.Y - (cr.Y + cr.Height) : cr.Y - (r.Y + r.Height));

            // 侧向重叠：>0 正对；<=0 错开，按间隙惩罚
            var crossOverlap = horizontal
                ? Math.Min(cr.Y + cr.Height, r.Y + r.Height) - Math.Max(cr.Y, r.Y)
                : Math.Min(cr.X + cr.Width, r.X + r.Width) - Math.Max(cr.X, r.X);
            var crossGap = crossOverlap > 0 ? 0 : -crossOverlap;

            var score = Math.Max(0, edge) + crossGap * 3;
            if (score < bestScore - 0.001 ||
                (Math.Abs(score - bestScore) <= 0.001 && centerDelta < bestPrimary))
            {
                bestScore = score;
                bestPrimary = centerDelta;
                best = i;
            }
        }
        return best;
    }

    private static (double X, double Y) Center(Border b) =>
        (Canvas.GetLeft(b) + b.Width / 2, Canvas.GetTop(b) + b.Height / 2);

    /// <summary>移动模式（已抓取）：把抓取中的磁贴与指定方向最近邻磁贴交换位置</summary>
    private void SwapInDirection(int dx, int dy)
    {
        if (_grabbed is null || _tiles.Count == 0) return;
        var gi = _display.IndexOf((_grabbed, null));
        if (gi < 0) return;

        // 组成员不参与交换
        var best = FindNearestTile(gi, dx, dy,
            i => i >= _display.Count || _display[i].group is not null);
        if (best < 0) return;

        // 交换 _items 中两个顶层磁贴的位置，选中跟随抓取项
        var itemA = _grabbed;
        var (itemT, _) = _display[best];
        var ia = _items.IndexOf(itemA);
        var ib = _items.IndexOf(itemT);
        if (ia < 0 || ib < 0) return;
        (_items[ia], _items[ib]) = (_items[ib], _items[ia]);
        CommitLayout(itemA);
    }

    /// <summary>移动模式 X 键：标记/取消标记当前顶层磁贴（已标记青色描边）</summary>
    private void ToggleMark()
    {
        if (_selected < 0 || _selected >= _display.Count) return;
        var (item, group) = _display[_selected];
        if (group is not null || item.Kind == LaunchKind.Group) return; // 组成员/组本体不参与
        if (item.Kind == LaunchKind.Widget && item.WidgetKind is WidgetKind.Settings or WidgetKind.Power) return; // 设置/电源磁贴不参与组合
        if (DrawerService.IsDrawer(item)) return; // 抽屉组件不参与标记/组合（避免自指容器）
        if (_marked.Contains(item)) _marked.Remove(item);
        else _marked.Add(item);
        RefreshSettingsBadge();
        UpdateSelection(scrollToSelection: false, animate: false);
    }

    /// <summary>移动模式 A 键：把已标记（≥2）的磁贴组合为一个组磁贴（放在第一个标记项的位置）</summary>
    private void CreateGroupFromMarked()
    {
        var positions = _marked.Select(it => _items.IndexOf(it)).Where(i => i >= 0).OrderBy(i => i).ToList();
        if (positions.Count < 2) { EndMove(); return; }

        var group = new LaunchItem
        {
            Name = "磁贴组",
            Target = "",
            Kind = LaunchKind.Group,
            Size = TileSize.Wide,
            PageIndex = _page
        };
        group.Members.AddRange(_marked);

        var first = positions[0];
        for (var i = positions.Count - 1; i >= 0; i--) _items.RemoveAt(positions[i]);
        _items.Insert(Math.Min(first, _items.Count), group);

        _marked.Clear();
        CommitLayout(group);
    }

    /// <summary>删除当前选中磁贴：展开中的组=仅删组本体（成员回到顶层原位）；未展开的组=整组删除（含成员）；成员=移出组；普通=删除</summary>
    public void DeleteSelected()
    {
        if (_selected < 0 || _selected >= _display.Count) return;
        var (item, group) = _display[_selected];
        DeleteItem(item, group);
    }

    /// <summary>删除指定磁贴（Y 键/拖到设置磁贴上共用）：组=拆分组；成员=移出组；普通=删除</summary>
    private void DeleteItem(LaunchItem item, LaunchItem? group)
    {
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Power) return; // 电源磁贴不可删除
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Settings && !item.SubPageSettings)
            return; // 主主页设置磁贴不可删除；副页设置磁贴可删
        if (group is not null)
        {
            group.Members.Remove(item);
            if (group.Members.Count < 2)
            {
                // 组只剩 1 个成员：解散，剩余成员回到组的位置
                var gi = _items.IndexOf(group);
                _items.Remove(group);
                if (ReferenceEquals(_expanded, group)) _expanded = null;
                foreach (var m in group.Members)
                {
                    m.PageIndex = group.PageIndex;
                    _items.Insert(Math.Min(gi, _items.Count), m);
                }
                group.Members.Clear();
            }
        }
        else if (item.Kind == LaunchKind.Group)
        {
            // 展开中的组：仅删除组本体，成员回到顶层原位；未展开的组：整组删除（含全部成员）
            var gi = _items.IndexOf(item);
            _items.Remove(item);
            if (ReferenceEquals(_expanded, item))
            {
                _expanded = null;
                for (var k = 0; k < item.Members.Count; k++)
                {
                    var member = item.Members[k];
                    member.PageIndex = item.PageIndex;
                    _items.Insert(Math.Min(gi + k, _items.Count), member);
                }
            }
            item.Members.Clear();
        }
        else
        {
            _marked.Remove(item);
            if (ReferenceEquals(_grabbed, item)) _grabbed = null; // 移动模式抓取中被删：复位抓取状态
            _items.Remove(item);
        }

        PruneEmptySubPages();
        ConfigService.Save(_items.ToList());
        LayoutTiles();
    }

    /// <summary>启动其他程序后是否自动收起：开始菜单模式下保持常驻，只能手动隐藏</summary>
    private static bool AutoHideAfterLaunch =>
        SettingsService.Current.HideAfterLaunch && !SettingsService.Current.StartMenuMode;

    private bool _launchInProgress;
    private CancellationTokenSource? _pendingLaunch;
    public void CancelPendingLaunch() => _pendingLaunch?.Cancel();

    private async void LaunchItem(LaunchItem item)
    {
        // 同一时间只允许一次前台交接，防止连按或不同磁贴争抢焦点。
        if (_launchInProgress) return;
        _launchInProgress = true;
        if (App.Main?.IsFullscreen == true && item.Kind == LaunchKind.App && SettingsService.Current.UiSoundEnabled)
            UiSound.Play(UiSoundKind.LaunchGame);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        _pendingLaunch = timeout;
        var token = timeout.Token;
        var hiddenForLaunch = AutoHideAfterLaunch && App.Main is not null;
        try
        {
            if (hiddenForLaunch && App.Main is { } main) await main.HideForLaunchAsync(timeout.Token);
            else App.Main?.PrepareForExternalLaunch();
            // 等服务完成取消清理，避免界面先报超时，而后台仍在打开程序或占着同一目标。
            var result = await Task.Run(() => LaunchService.LaunchOrActivateAsync(item, token));
            if (!result.Success)
            {
                if (hiddenForLaunch) App.Main?.ShowFromTray();
                else App.Main?.RestoreAfterExternalLaunchFailure();
                ShowToast($"{item.Name}：{result.Message}", ToastKind.Warning);
            }
        }
        catch (OperationCanceledException)
        {
            timeout.Cancel();
            if (hiddenForLaunch) App.Main?.ShowFromTray();
            else App.Main?.RestoreAfterExternalLaunchFailure();
            ShowToast("已取消或超时，不会重复启动", ToastKind.Warning);
        }
        catch (Exception ex)
        {
            timeout.Cancel();
            App.Main?.RestoreAfterExternalLaunchFailure();
            LaunchService.Diag($"界面启动失败: {ex.GetType().Name} {ex.Message}");
            if (hiddenForLaunch) App.Main?.ShowFromTray();
            ShowToast($"打开失败：{ex.Message}", ToastKind.Warning);
        }
        finally { _pendingLaunch = null; _launchInProgress = false; }
    }

    /// <summary>Y=收起：把选中磁贴对应的窗口最小化（不结束进程）；未运行则提示（小组件/组磁贴不响应；修改器小组件=关闭修改器）</summary>
    private void CloseSelected()
    {
        if (_selected < 0 || _selected >= _display.Count) return;
        var (item, group) = _display[_selected];
        if (group is not null || item.Kind is LaunchKind.Widget or LaunchKind.Group)
        {
            // 修改器小组件例外：Y 键关闭正在运行的修改器
            if (group is null && item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Trainer)
                CloseItem(item);
            return;
        }
        CloseItem(item);
    }

    /// <summary>收起磁贴对应的窗口（Y 键与长按共用）：程序/网站/文件夹一律最小化；修改器小组件=关闭修改器</summary>
    private void CloseItem(LaunchItem item)
    {
        // 系统小组件：一个磁贴里没有"可关闭的程序"，Y 交给上层做提示（避免提示"未找到运行中的程序"）
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.System)
        {
            ShowToast("摇杆←→切换项 · A 开关 · LB/RB 调整");
            return;
        }
        if (item.Kind == LaunchKind.Widget && item.WidgetKind == WidgetKind.Trainer)
        {
            var closed = TrainerService.CloseTrainer();
            ShowToast(closed > 0 ? "已关闭修改器" : "修改器未在运行",
                closed > 0 ? ToastKind.Success : ToastKind.Warning);
            if (closed > 0) App.Main?.KeepForeground(); // 目标关闭后启动器保持前台不最小化
            return;
        }

        var minimized = LaunchService.Minimize(item);
        ShowToast(minimized > 0 ? $"已最小化 {item.Name}" : $"{item.Name} 未在运行",
            minimized > 0 ? ToastKind.Success : ToastKind.Warning);
        if (minimized > 0) App.Main?.KeepForeground(); // 目标最小化后启动器保持前台不最小化
    }

    private void PersistLayout()
    {
        ConfigService.Save(_items.ToList());
    }

    /// <summary>LB/RB 翻页（页内竖直滚动）</summary>
    public void PageScroll(bool forward)
    {
        if (HomeViewportLocked) return;
        TileScroll.ChangeView(null,
            TileScroll.VerticalOffset + (forward ? 1 : -1) * (TileScroll.ViewportHeight - 40), null);
    }

    /// <summary>触摸横滑切换副页（主页中间左右快滑）：方向与 LT/RT 一致，-1=上一页，1=下一页</summary>
    public void SwitchPageBySwipe(int dir) => SwitchPage(dir);

    /// <summary>
    /// LT/RT 切页：当前页整体沿切换方向滑出并淡出，换页后从反方向滑入（左右滑动动画）。
    /// 页号循环（到头绕回）。切页动画或组展开动画进行中时忽略，避免重入。
    /// </summary>
    private void SwitchPage(int dir)
    {
        if (_pageAnimating || _groupAnimating) return;
        var n = _homePages.Count;
        if (n <= 1) return;
        var next = _homePages[(_visiblePageIndex + dir + n) % n];

        _pageSlideSb?.Stop();
        _pageSlideSb = null;
        _pageAnimating = true;
        PositionMascot();
        var width = TileScroll.ViewportWidth > 0 ? TileScroll.ViewportWidth : TileHost.ActualWidth;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        // 第 1 段：滑出 + 淡出
        var outSb = new Storyboard();
        var outTx = new DoubleAnimation { From = 0, To = -dir * width, Duration = new Duration(TimeSpan.FromMilliseconds(160)), EasingFunction = ease };
        Storyboard.SetTarget(outTx, PageSlide);
        Storyboard.SetTargetProperty(outTx, "X");
        outSb.Children.Add(outTx);
        var outOp = new DoubleAnimation { From = 1, To = 0, Duration = new Duration(TimeSpan.FromMilliseconds(160)), EasingFunction = ease };
        Storyboard.SetTarget(outOp, TileScroll);
        Storyboard.SetTargetProperty(outOp, "Opacity");
        outSb.Children.Add(outOp);

        outSb.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_pageSlideSb, outSb)) return;
            // 先落盘隐藏态再停止滑出时钟，避免新页在 X=0/Opacity=1 处闪现 1 帧
            PageSlide.X = dir * width;
            TileScroll.Opacity = 0;
            outSb.Stop();
            _pageSlideSb = null;

            // 换页：更新页号并重建本页磁贴（回到顶部）
            if (next.SourcePage != _page) _expanded = null;
            _page = next.SourcePage;
            _pagePart = next.Part;
            _marked.Clear();
            _grabbed = null;
            _inDrawer = false;
            _drawerOwner = null;
            _selected = 0;
            _display.Clear();
            _addTile = null;
            LayoutTiles(scrollToSelection: false);
            TileScroll.ChangeView(null, 0, null, true);

            // 第 2 段：从反方向滑入 + 淡入
            PageSlide.X = dir * width;
            TileScroll.Opacity = 0;
            var inEase = new CubicEase { EasingMode = EasingMode.EaseOut };
            var inSb = new Storyboard();
            var inTx = new DoubleAnimation { From = dir * width, To = 0, Duration = new Duration(TimeSpan.FromMilliseconds(200)), EasingFunction = inEase };
            Storyboard.SetTarget(inTx, PageSlide);
            Storyboard.SetTargetProperty(inTx, "X");
            inSb.Children.Add(inTx);
            var inOp = new DoubleAnimation { From = 0, To = 1, Duration = new Duration(TimeSpan.FromMilliseconds(200)), EasingFunction = inEase };
            Storyboard.SetTarget(inOp, TileScroll);
            Storyboard.SetTargetProperty(inOp, "Opacity");
            inSb.Children.Add(inOp);
            inSb.Completed += (_, _) =>
            {
                if (!ReferenceEquals(_pageSlideSb, inSb)) return;
                PageSlide.X = 0;
                TileScroll.Opacity = 1;
                inSb.Stop();
                _pageSlideSb = null;
                _pageAnimating = false;
                PositionMascot();
                QueueResizeLayout();
            };
            _pageSlideSb = inSb;
            inSb.Begin();
        };
        _pageSlideSb = outSb;
        outSb.Begin();
    }

    private static bool IsToggleItem(LaunchItem? item)
    {
        if (item is not { Kind: LaunchKind.Widget }) return false;
        if (item.WidgetKind == WidgetKind.System)
            return !SystemPanelService.IsLauncher(SystemPanelService.FromOption(
                SystemPanelService.NormalizeOption(item.SystemOptionMask, item.SystemOption)));
        return item.WidgetKind is WidgetKind.GamepadMap or WidgetKind.Foreground or WidgetKind.Monitor
            or WidgetKind.LosslessScaling or WidgetKind.Keyboard or WidgetKind.Clash or WidgetKind.ScreenTranslate
            or WidgetKind.SystemOptimizer;
    }

    public bool IsToggleSelected => !_moving && !_choiceOpen && !_renaming && !_uninstallConfirmOpen && !_powerOpen && !_perfOpen && !_sysOptOpen && !_dlOpen &&
        !_wallpaperOpen && !_fileTransferOpen && !_searchOpen &&
        IsToggleItem(_inDrawer ? FocusedDrawerItem() :
            (_selected >= 0 && _selected < _display.Count ? _display[_selected].item : null));

    /// <summary>当前焦点是否为可直接启动的应用/游戏磁贴（全屏模式下按 A 使用专属启动音效）。</summary>
    public bool IsFullscreenAppSelected => !_moving && !_choiceOpen && !_renaming && !_uninstallConfirmOpen && !_powerOpen && !_perfOpen && !_sysOptOpen && !_dlOpen &&
        !_wallpaperOpen && !_fileTransferOpen && !_searchOpen && !_drawerEditing &&
        (!_inDrawer || _drawerExpanded) &&
        (IsViewingAllApps
            ? FocusedDrawerAllApp() is not null
            : (_inDrawer ? FocusedDrawerItem() :
                (_selected >= 0 && _selected < _display.Count ? _display[_selected].item : null)) is { Kind: LaunchKind.App });

    /// <summary>性能面板是否展开：面板内的操作音效与主页磁贴开关保持一致（用 success 音而非 A 键确认音）</summary>
    public bool IsPerformancePanelOpen => _perfOpen;

    public bool IsToggleTileSource(object? source)
    {
        if (_moving) return false;
        for (var el = source as DependencyObject; el is not null; el = VisualTreeHelper.GetParent(el))
        {
            if (el is not Border border) continue;
            if (_drawerInnerTiles.Contains(border)) return IsToggleItem(border.Tag as LaunchItem);
            if (_tiles.Contains(border) && border.Tag is int index && index >= 0 && index < _display.Count)
                return IsToggleItem(_display[index].item);
        }
        return false;
    }

    /// <summary>点击源是否落在主页磁贴上：磁贴是自绘 Border（不是标准控件），供全局点击音效判定用</summary>
    public bool IsTileSource(object? source)
    {
        for (var el = source as DependencyObject; el is not null; el = VisualTreeHelper.GetParent(el))
        {
            if (el is Border border && _tiles.Contains(border)) return true;
        }
        return false;
    }

    public void FocusGrid(bool deferLayout = false)
    {
        // 呼出主页时兜底复位：切页/组展开动画若在启动器隐藏期间被打断，状态会卡在"动画中"，
        // 造成后续切页无响应、磁贴停在半滑出位置；重新呼出时按静止状态恢复。
        PageSlide.X = 0;
        TileScroll.Opacity = 1;
        _pageSlideSb?.Stop();
        _pageSlideSb = null;
        _pageAnimating = false;
        _groupAnimating = false;
        if (deferLayout) return;
        // 首次启动时窗口尺寸可能还没定下来，磁贴按早期宽度排过一次会整块偏右；
        // 尺寸变化或尚未排布时按当前实际尺寸复核容量和居中位置。
        if (_layoutGrid is null || Math.Abs(ActualWidth - _lastFocusedWidth) > 0.5)
        {
            _lastFocusedWidth = ActualWidth;
            QueueResizeLayout();
        }
        if (_tiles.Count > 0) UpdateSelection(animate: false);
    }
}

