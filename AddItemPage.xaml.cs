using System.Linq;
using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;

namespace GameLocker;

/// <summary>文件浏览列表项（顶层 public：供 x:Bind 的 x:DataType 引用）</summary>
public sealed record FileEntry(string Name, string Path, bool IsFolder, bool IsParent, bool IsSelectCurrent = false, bool IsDrive = false)
{
    public string Glyph => IsDrive ? "\uEDA2"
        : IsSelectCurrent ? "\uE73E" : IsParent ? "\uE74A" : IsFolder ? "\uE8B7" : "\uE7F8";

    /// <summary>列表右侧的类型标签：磁盘 / 上级目录 / 当前文件夹 / 文件夹 / 扩展名</summary>
    public string Kind => IsDrive ? "磁盘"
        : IsSelectCurrent ? "当前文件夹"
        : IsParent ? "上级目录"
        : IsFolder ? "文件夹"
        : System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant() is { Length: > 0 } ext ? ext : "文件";
}

/// <summary>浏览模式用途</summary>
public enum BrowseMode
{
    /// <summary>选程序（.exe）</summary>
    Program,
    /// <summary>选文件夹</summary>
    Folder,
    /// <summary>选图标（exe/ico/图片）</summary>
    Icon,
    /// <summary>选磁贴背景图片（仅图片）</summary>
    Cover
}

/// <summary>小猫咪编辑页的节点下拉项：Value 为空表示"自动"，Delay 为延迟毫秒（0=没测到）</summary>
public sealed record ProxyNodeOption(string Value, string Label, int Delay)
{
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush FastBrush =
        new(Windows.UI.Color.FromArgb(0xFF, 0x4A, 0xD1, 0x64));
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush MidBrush =
        new(Windows.UI.Color.FromArgb(0xFF, 0xE8, 0xB3, 0x3B));
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush SlowBrush =
        new(Windows.UI.Color.FromArgb(0xFF, 0xE8, 0x55, 0x55));
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush UnknownBrush =
        new(Windows.UI.Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));

    /// <summary>延迟文字：自动项留空，超时显示"—"</summary>
    public string DelayText => Value.Length == 0 ? "" : Delay > 0 ? $"{Delay} ms" : "—";

    /// <summary>红黄绿圆点：≤150ms 绿、≤400ms 黄、更慢红；没测到=灰；自动项不画圆点</summary>
    public Microsoft.UI.Xaml.Media.SolidColorBrush? DotBrush => Value.Length == 0
        ? null
        : Delay <= 0 ? UnknownBrush
        : Delay <= 150 ? FastBrush
        : Delay <= 400 ? MidBrush
        : SlowBrush;
}

/// <summary>
/// 添加/编辑页（独立页面，完全手柄操作）。
/// 表单模式：方向=移动焦点，A=文本框聚焦输入/切换类型/按下按钮，B/Select=返回主页。
/// 浏览模式：列出当前目录的文件夹与文件（按用途过滤），方向=选择，A=进入/选中，B=返回表单。
/// 编辑模式：OnNavigatedTo 传入 LaunchItem 时预填表单，保存时更新原项。
/// </summary>
public sealed partial class AddItemPage : Page, ISettingsGamepad
{
    private Control[] _formControls = [];
    /// <summary>与 _formControls 平行的分区归属（0 概览 / 1 启动 / 2 外观 / 3 专属 / 4 高级 / -1 无分区）</summary>
    private int[] _formZones = [];
    private int _formIndex;
    private bool _browsing;
    /// <summary>文本框编辑态：此时 B 只退出输入，不退出页面</summary>
    private bool _editingText;
    /// <summary>卡片栈当前页下标（0=基本 1=专属 2=高级 3=外观）</summary>
    private int _pageIndex;

    /// <summary>用户是否手动切过页：没切过时前台始终是第一张可见页（外观只待在后面）</summary>
    private bool _pageSwitchedByUser;
    /// <summary>当前可见页（首页永远是 0；其余页有内容才出现）</summary>
    private readonly List<int> _visiblePages = [0];
    /// <summary>卡片右上角的翻页圆点：只做进度展示，不可聚焦、不可点击</summary>
    private readonly List<Border> _pageDots = [];
    /// <summary>是否有未保存的修改（B / 返回时用于守卫）</summary>
    private bool _dirty;
    /// <summary>初始化填表期间不记改动</summary>
    private bool _suppressDirty;
    private readonly HashSet<Control> _dirtyHooked = [];
    /// <summary>窄窗口下的等价按键列表：按钮 → 对应手柄键</summary>
    private BrowseMode _browseMode;
    private string _currentDir = "";

    // 编辑模式状态
    private LaunchItem? _editing;

    /// <summary>壁纸编辑页当前操作的小组件（收藏/排除/下载都作用在它的当前壁纸上）</summary>
    private LaunchItem? _wallpaperItem;
    private List<string> _wallpaperLiked = [];
    private List<string> _wallpaperBlocked = [];
    private string _origTarget = "";
    private string _origName = "";

    /// <summary>编辑对象为磁贴组：隐藏"类型/路径/浏览"区，保存时不改 Kind/Target</summary>
    private bool _isGroup;

    /// <summary>编辑对象为小组件磁贴：仅可改名称与颜色，隐藏路径/类型/大小/图标/图片区</summary>
    private bool _isWidget;
    private bool UsesEditCategoryTabs => _editing is not null;

    /// <summary>正在按全局设置回填"接管系统屏幕键盘"开关：此时不回写设置</summary>
    private bool _syncingKbTakeOver;

    /// <summary>本次会话中已提取/选择的图标文件名（null=未改动）</summary>
    private string? _pendingIcon;

    /// <summary>本次会话中磁贴背景图片的改动（null=未改动；""=清除）</summary>
    private string? _pendingCover;

    /// <summary>图片组：本次会话选定的文件夹（null=未改动）</summary>
    private string? _pendingPhotoFolder;

    /// <summary>游戏存档：本次会话选定的备份文件夹（null=未改动）</summary>
    private string? _pendingBackupFolder;

    /// <summary>磁贴抽屉：本次会话编辑中的抽屉列表（含名称）</summary>
    private List<DrawerPage> _pendingDrawers = [];

    /// <summary>磁贴抽屉：当前正在编辑的抽屉下标</summary>
    private int _drawerCursor;

    /// <summary>小猫咪：节点列表正在加载（防止重复请求）</summary>
    private bool _proxyNodesLoading;

    /// <summary>小猫咪：正在按保存的节点回填下拉框（此时不触发 SelectionChanged 的状态提示）</summary>
    private bool _fillingProxyNodes;

    /// <summary>小猫咪：内核版本/更新正在处理（防止重复点击）</summary>
    private bool _proxyCoreUpdating;

    /// <summary>小猫咪：正在按保存的配置回填代理模式/端口（此时不触发重新拉取节点）</summary>
    private bool _syncingProxyForm;

    /// <summary>当前浏览是否为"图片组选文件夹"（区别于普通 Folder 类型项选路径）</summary>
    private bool _pickingPhotoFolder;

    /// <summary>当前浏览是否为"游戏存档选文件夹"</summary>
    private bool _pickingBackupFolder;

    /// <summary>文件传输：本次会话选定的可发送/接收目录（null=未改动；""=恢复默认下载文件夹）</summary>
    private string? _pendingFtSendFolder;
    private string? _pendingFtRecvFolder;

    /// <summary>当前浏览是在给"文件传输"选可发送目录还是接收目录</summary>
    private bool _pickingFtSendFolder;
    private bool _pickingFtRecvFolder;

    /// <summary>小黄鸭：本次会话选定的程序路径（null=未改动；""=恢复自动检测）</summary>
    private string? _pendingLosslessPath;

    /// <summary>当前浏览是否为"小黄鸭选程序"（区别于普通程序项，结果不写入 TargetBox）</summary>
    private bool _pickingLosslessPath;

    private string? _pendingRtssDirectory;
    private bool _pickingRtssDirectory;

    /// <summary>上次载入的小黄鸭配置列表指纹（标题+路径）；展开下拉时据此判断是否需要重读 Settings.xml</summary>
    private string _losslessProfileSignature = "";

    /// <summary>系统小组件：启用的面板项胶囊按钮（下标 = SystemPanelService.Order 的序号）</summary>
    private ToggleButton[] _sysOptBoxes = [];

    /// <summary>系统小组件：胶囊右侧的勾/叉状态图标（与 _sysOptBoxes 同下标）</summary>
    private FontIcon[] _sysOptMarks = [];

    /// <summary>性能监控：显示项目胶囊按钮（与 _monOptMetrics 同下标）</summary>
    private ToggleButton[] _monOptBoxes = [];

    /// <summary>性能监控：胶囊右侧的勾/叉状态图标（与 _monOptBoxes 同下标）</summary>
    private FontIcon[] _monOptMarks = [];

    /// <summary>性能控制：快捷项胶囊按钮（电源模式 / 锁帧 / 功耗 / 频率 / 睿频）</summary>
    private ToggleButton[] _perfOptBoxes = [];

    /// <summary>正在按配置回填监控胶囊：此时不触发"至少保留一项"的自动勾回</summary>
    private bool _fillingMonitorMetrics;

    /// <summary>性能监控：各胶囊对应的位掩码</summary>
    private static readonly MonitorMetric[] MonOptMetrics =
    [
        MonitorMetric.Fps, MonitorMetric.FrameTime, MonitorMetric.FrameGraph, MonitorMetric.Memory,
        MonitorMetric.CpuUsage, MonitorMetric.CpuFreq, MonitorMetric.CpuTemp, MonitorMetric.CpuPower,
        MonitorMetric.GpuUsage, MonitorMetric.GpuFreq, MonitorMetric.GpuPower, MonitorMetric.GpuTemp,
        MonitorMetric.BatteryPercent, MonitorMetric.Battery, MonitorMetric.GpuVram, MonitorMetric.Clock,
        MonitorMetric.TdpLimit, MonitorMetric.CpuBoost
    ];

    // 胶囊选中/未选视觉（代码直设，不走 VisualState）
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush SysChipOnBrush = MakeBrush(0x33, 0x2E, 0x6B, 0xE6);
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush SysChipOffBrush = MakeBrush(0x0F, 0xFF, 0xFF, 0xFF);
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush SysChipOnTextBrush = MakeBrush(0xFF, 0xFF, 0xFF, 0xFF);
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush SysChipOffTextBrush = MakeBrush(0xE6, 0xEE, 0xF9);
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush SysChipOnMarkBrush = MakeBrush(0xBB, 0xD8, 0xFF);
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush SysChipOffMarkBrush = MakeBrush(0x59, 0xFF, 0xFF, 0xFF);

    // ---- 映射小组件的按键捕获状态（实现 ISettingsGamepad，MainWindow 据此转发原始手柄按键） ----

    /// <summary>是否处于映射按键捕获模式</summary>
    public bool IsCapturing => _mappingCapturing;
    private bool _mappingCapturing;
    /// <summary>本次捕获/编辑得到的手柄键（0=未映射手柄键）</summary>
    private int _pendingPad;
    /// <summary>本次捕获/编辑得到的键盘虚拟键码（0=未映射键盘键）</summary>
    private int _pendingKey;
    /// <summary>本次捕获/编辑得到的键盘修饰键标志</summary>
    private int _pendingMods;
    /// <summary>捕获过程中实时累积的修饰键状态（键盘按键按住期间）</summary>
    private int _liveMods;

    // ---- 手柄映射小组件：可视化手柄编辑状态 ----

    /// <summary>捕获模式：区分映射小组件捕获与手柄映射的目标捕获</summary>
    private enum CaptureMode { Mapping, MapTargetKey, MapTargetPad }
    private CaptureMode _captureMode = CaptureMode.Mapping;
    /// <summary>当前正在捕获的映射（手柄映射捕获时用；映射小组件捕获为 null）</summary>
    private GamepadMapping? _captureMapping;

    /// <summary>本次会话编辑的映射列表（深拷贝；保存时写回 item.GamepadMappings）</summary>
    private List<GamepadMapping>? _pendingGamepadMappings;

    /// <summary>手柄图上当前选中的源手柄键（None=未选中，此时编辑面板收起）</summary>
    private GamepadButtons _selectedMapSource = GamepadButtons.None;

    /// <summary>手柄图上的一个可点击热区（对应一个手柄键，既可点击也可用手柄 A 键确认）</summary>
    private sealed class MapZoneUi
    {
        public GamepadButtons Button;
        public Button Hit = null!;
        public Microsoft.UI.Xaml.Shapes.Shape Visual = null!;
        public TextBlock Label = null!;
        public Windows.Foundation.Point Center;
    }

    private readonly List<MapZoneUi> _mapZones = [];
    private readonly List<UIElement> _mapCallouts = [];
    private Image _mapBaseImage = null!;
    private readonly SolidColorBrush MapGreenBrush = MakeBrush(0xA0, 0xE5, 0x9E);
    private readonly SolidColorBrush MapRedBrush = MakeBrush(0xFF, 0x97, 0x97);

    /// <summary>手柄图底图在画布中的尺寸（Assets/gamepad-base.png 为 460×311.6，1:1 铺满画布）</summary>
    /// <summary>前卡顶部内缩量：有后卡时露出后卡的一条头（40），单页时只留常规间距（18）。
    /// 用来算"卡片底边贴底"所需的最小高度</summary>
    private double _cardTopInset = 18;

    private const double PadCanvasWidth = 460;

    private const double PadCanvasHeight = 311.6;

    /// <summary>手柄热区布局：键 / 相对画布的左边距 / 上边距 / 宽 / 高 / 标注文字 / 是否圆形。
    /// 坐标是把参考实现（YeManCC）GamepadVisualizer 的手柄按键位置，经底图裁剪映射换算到 460×311.6 画布后得到，
    /// 因此热区与底图上的按键轮廓一一对应。</summary>
    private static readonly (GamepadButtons Btn, double X, double Y, double W, double H, string Text, bool Round)[] ZoneLayout =
    [
        // 顶部扳机（机身肩部凸起的上半）与肩键（其下方的弧带）
        (GamepadButtons.LeftTrigger,   71.75, 3.60, 65.8, 30.0, "LT", false),
        (GamepadButtons.RightTrigger,  324.35, 3.60, 65.8, 30.0, "RT", false),
        (GamepadButtons.LeftShoulder,  58.31, 37.61, 86.8, 36.0, "LB", false),
        (GamepadButtons.RightShoulder, 316.79, 37.61, 86.8, 36.0, "RB", false),
        // 西瓜键：热区正好套住底图中心的 Xbox 标志，故不写字（标志本身即说明） / 视图 / 菜单
        (GamepadButtons.Guide,         209.90, 60.10, 40.0, 40.0, "", true),
        (GamepadButtons.View,          180.61, 123.75, 23.7, 23.4, "Select", true),
        (GamepadButtons.Menu,          251.47, 123.75, 23.7, 23.4, "Start", true),
        // 左摇杆按下 / 右摇杆按下
        (GamepadButtons.LeftThumb,     74.13, 105.28, 61.1, 60.3, "L3", true),
        (GamepadButtons.RightThumb,    257.42, 175.28, 67.2, 66.4, "R3", true),
        // 十字键：四块按同一中心（168.57, 209.25）严丝合缝拼成一个十字，中间不留空洞
        (GamepadButtons.DPadUp,        154.71, 170.44, 27.7, 38.81, "↑", false),
        (GamepadButtons.DPadDown,      154.71, 209.25, 27.7, 38.76, "↓", false),
        (GamepadButtons.DPadLeft,      125.03, 194.10, 43.54, 30.3, "←", false),
        (GamepadButtons.DPadRight,     168.57, 194.10, 43.54, 30.3, "→", false),
        // 右侧 ABXY（菱形排布，与真实手柄按键间距一致）
        (GamepadButtons.Y,             342.20, 93.18, 33.2, 32.8, "Y", true),
        (GamepadButtons.B,             373.00, 120.57, 33.2, 32.8, "B", true),
        (GamepadButtons.A,             342.20, 151.01, 33.2, 32.8, "A", true),
        (GamepadButtons.X,             311.39, 120.57, 33.2, 32.8, "X", true),
    ];

    /// <summary>热区外的额外命中留白（触及目标更大；顶部扳机/肩键用更小的值以免互相压盖）</summary>
    private const double ZoneHitPadding = 10;

    private const double ShoulderHitPadding = 4;

    /// <summary>鼠标目标循环顺序（目标类型=鼠标时，点击"切换鼠标键"依次轮换）</summary>
    private static readonly int[] MouseOrder =
    [
        KeySendService.MouseLeft, KeySendService.MouseRight, KeySendService.MouseMiddle,
        KeySendService.MouseX1, KeySendService.MouseX2, KeySendService.MouseWheelUp, KeySendService.MouseWheelDown
    ];

    // 手柄图配色（底图浅灰线稿 + 按键半透明填充：未映射=淡蓝灰、映射=强调蓝、当前选中=琥珀描边）。
    // 实例字段：保证画刷在 UI 线程构造时创建
    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush ZoneFillBrush = MakeBrush(0xF5, 0x1E, 0x27, 0x33);
    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush ZoneStrokeBrush = MakeBrush(0x8F, 0xA3, 0xBF);
    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush MappedFillBrush = MakeBrush(0xE0, 0x2E, 0x6B, 0xE6);
    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush MappedStrokeBrush = MakeBrush(0xBB, 0xD8, 0xFF);
    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush SelectedStrokeBrush = MakeBrush(0xFF, 0xD1, 0x66);
    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush LabelBrush = MakeBrush(0xE6, 0xEE, 0xF9);
    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush LabelMappedBrush = MakeBrush(0xFF, 0xFF, 0xFF);

    // 手柄导航光标描边（白色 0xCC，与全局卡片式控件的光标高亮一致）
    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush CursorBrush = SelectionGlow.CursorBrush;
    private SelectionGlow? _glow;
    /// <summary>电源参数卡片的默认描边（光标移走时恢复）</summary>
    private readonly Microsoft.UI.Xaml.Media.Brush _perfSeparateCardBorder;

    private static Microsoft.UI.Xaml.Media.SolidColorBrush MakeBrush(byte r, byte g, byte b)
        => new(Windows.UI.Color.FromArgb(255, r, g, b));

    private static Microsoft.UI.Xaml.Media.SolidColorBrush MakeBrush(byte a, byte r, byte g, byte b)
        => new(Windows.UI.Color.FromArgb(a, r, g, b));

    /// <summary>从底栏开始按钮的"自定义"卡片进入：保存时只进底栏，不占启动器主页。</summary>
    public static bool PendingDockAdd;
    private readonly bool _dockAdd;

    public AddItemPage()
    {
        InitializeComponent();
        // 页面用手绘光标：控件被自动聚焦时不再画系统焦点框，避免两个框
        // （FocusWithRing 指定的光标控件与文本输入框仍保留焦点框）
        FocusRing.Attach(this);
        if (Content is Panel root) _glow = SelectionGlow.Attach(root, SelectionGlow.GlowProfile.Compact);
        _dockAdd = PendingDockAdd;
        PendingDockAdd = false;
        _perfSeparateCardBorder = PerfSeparateCard.BorderBrush;
        // 用户第一次真实交互（焦点进入 / 指针 / 键盘）之后才开始记录"未保存改动"；手柄在 HandleGamepad 里解除
        AddHandler(PointerPressedEvent, new PointerEventHandler(OnPagePointerPressed), true);
        Loaded += (_, _) => WireFieldKeyboardButtons();
        GotFocus += OnPageGotFocus;
        KeyDown += (_, _) => _suppressDirty = false;
        // 触屏滚动指示条：滚动与尺寸变化时重算；滚动停下后再把光标光晕贴一次
        FormScroll.ViewChanged += (_, _) => OnFormScrollChanged();
        HintBar.HintTapped += key =>
        {
            if (_browsing)
                HandleBrowse(Controls.GamepadHintBar.ToGamepadButtons(key));
        };
        _sysOptBoxes = [SysOptSettings, SysOptThisPc, SysOptVolume, SysOptBrightness, SysOptWifi, SysOptBluetooth, SysOptHotspot, SysOptNightLight];
        _sysOptMarks = [SysOptSettingsMark, SysOptThisPcMark, SysOptVolumeMark, SysOptBrightnessMark, SysOptWifiMark, SysOptBluetoothMark, SysOptHotspotMark, SysOptNightLightMark];
        for (var i = 0; i < _sysOptBoxes.Length; i++)
        {
            var chip = _sysOptBoxes[i];
            var mark = _sysOptMarks[i];
            chip.Checked += (_, _) => ApplySysChipVisual(chip, mark, true);
            chip.Unchecked += (_, _) => ApplySysChipVisual(chip, mark, false);
        }
        // 性能控制快捷项：电源模式 / 全局锁帧（与系统小组件同一套选中胶囊视觉）
        _perfOptBoxes = [PerfOptPowerMode, PerfOptFrameLimit, PerfOptPowerLimit, PerfOptCpuFrequency, PerfOptCpuBoost];
        PerfOptPowerMode.Checked += (_, _) => ApplySysChipVisual(PerfOptPowerMode, PerfOptPowerModeMark, true);
        PerfOptPowerMode.Unchecked += (_, _) => ApplySysChipVisual(PerfOptPowerMode, PerfOptPowerModeMark, false);
        PerfOptFrameLimit.Checked += (_, _) => ApplySysChipVisual(PerfOptFrameLimit, PerfOptFrameLimitMark, true);
        PerfOptFrameLimit.Unchecked += (_, _) => ApplySysChipVisual(PerfOptFrameLimit, PerfOptFrameLimitMark, false);
        PerfOptPowerLimit.Checked += (_, _) => ApplySysChipVisual(PerfOptPowerLimit, PerfOptPowerLimitMark, true);
        PerfOptPowerLimit.Unchecked += (_, _) => ApplySysChipVisual(PerfOptPowerLimit, PerfOptPowerLimitMark, false);
        PerfOptCpuFrequency.Checked += (_, _) => ApplySysChipVisual(PerfOptCpuFrequency, PerfOptCpuFrequencyMark, true);
        PerfOptCpuFrequency.Unchecked += (_, _) => ApplySysChipVisual(PerfOptCpuFrequency, PerfOptCpuFrequencyMark, false);
        PerfOptCpuBoost.Checked += (_, _) => ApplySysChipVisual(PerfOptCpuBoost, PerfOptCpuBoostMark, true);
        PerfOptCpuBoost.Unchecked += (_, _) => ApplySysChipVisual(PerfOptCpuBoost, PerfOptCpuBoostMark, false);
        _monOptBoxes = [MonOptFps, MonOptFrameTime, MonOptGraph, MonOptMemory,
            MonOptCpuUsage, MonOptCpuFreq, MonOptCpuTemp, MonOptCpuPower,
            MonOptGpuUsage, MonOptGpuFreq, MonOptGpuPower, MonOptGpuTemp,
            MonOptBatteryPercent, MonOptBattery, MonOptVram, MonOptClock,
            MonOptTdp, MonOptCpuBoost];
        _monOptMarks = [MonOptFpsMark, MonOptFrameTimeMark, MonOptGraphMark, MonOptMemoryMark,
            MonOptCpuUsageMark, MonOptCpuFreqMark, MonOptCpuTempMark, MonOptCpuPowerMark,
            MonOptGpuUsageMark, MonOptGpuFreqMark, MonOptGpuPowerMark, MonOptGpuTempMark,
            MonOptBatteryPercentMark, MonOptBatteryMark, MonOptVramMark, MonOptClockMark,
            MonOptTdpMark, MonOptCpuBoostMark];
        for (var i = 0; i < _monOptBoxes.Length; i++)
        {
            var chip = _monOptBoxes[i];
            var mark = _monOptMarks[i];
            chip.Checked += (_, _) => ApplySysChipVisual(chip, mark, true);
            chip.Unchecked += (_, _) =>
            {
                ApplySysChipVisual(chip, mark, false);
                // 悬浮条至少保留一项，取消最后一项时立即勾回去
                if (!_fillingMonitorMetrics && SelectedMonitorMetrics() == MonitorMetric.None)
                    chip.IsChecked = true;
            };
        }
        // 监控条大小：按钮步进（手柄可聚焦、A 键可触发；Slider 手柄调不动，已换成 −/+）
        MonSizeMinus.Click += (_, _) => SetMonSizePercent(_monSizePercent - 10);
        MonSizePlus.Click += (_, _) => SetMonSizePercent(_monSizePercent + 10);
        BuildGamepadMapDiagram();
        GamepadMapFields.SizeChanged += (_, args) =>
        {
            if (Math.Abs(args.NewSize.Width - args.PreviousSize.Width) >= 1)
                RefreshGamepadMapLayout();
        };
        // 屏幕键盘·接管系统键盘是全局设置，从设置读取；回填期间不回写
        _syncingKbTakeOver = true;
        KbTakeOverToggle.IsOn = SettingsService.Current.TakeOverSystemKeyboard;
        _syncingKbTakeOver = false;
        KbTakeOverToggle.Toggled += OnKbTakeOverChanged;
        // OptiScaler 下拉框选项来自服务层数组，保证与写入配置的值一致
        FillOptiCombo(OptiDllCombo, OptiScalerService.ProxyOptions);
        FillOptiCombo(OptiVersionCombo, OptiScalerService.VersionChannelOptions);
        // 具体版本先只放"最新版"，进编辑页后异步补上 GitHub 上可下载的版本列表
        FillOptiCombo(OptiVersionTagCombo, [("", "最新版（自动）")]);
        FillOptiCombo(OptiFsr4VersionCombo, [("", "最新版（自动）")]);
        _suppressOptiTagEvent = true;
        OptiVersionTagCombo.SelectedIndex = 0;
        OptiFsr4VersionCombo.SelectedIndex = 0;
        _suppressOptiTagEvent = false;
        OptiVersionCombo.SelectedIndex = 0;
        FillOptiCombo(OptiUpscalerCombo, OptiScalerService.UpscalerOptions);
        FillOptiCombo(OptiFgInputCombo, OptiScalerService.FgInputOptions);
        FillOptiCombo(OptiFgOutputCombo, OptiScalerService.FgOutputOptions);
        FillOptiCombo(OptiFgMultiplierCombo, OptiScalerService.FgMultiplierOptions);
        FillOptiCombo(OptiFsr4PresetCombo, OptiScalerService.Fsr4PresetOptions);
        FillOptiCombo(OptiFsr4FilesCombo, OptiScalerService.Fsr4FilesOptions);
        // FSR4 必须注入模型文件：没有"不注入"选项，新建默认 INT8（抑制事件，避免构造时就去拉版本列表）
        _suppressFsr4FilesEvent = true;
        OptiFsr4FilesCombo.SelectedIndex = 0;
        _suppressFsr4FilesEvent = false;
        UpdateOptiFsr4Row();  // 画质提升默认"自动" → 先收起 FSR4 画质档
        UpdateOptiFgRows();   // 帧生成默认关闭 → 先收起输入/输出/倍数三项（内部会重建手柄导航序列）

        foreach (var option in ColorRadios.Concat([SmallSizeRadio, WideSizeRadio, LargeSizeRadio]))
        {
            option.Checked += (_, _) => UpdateAppearancePreview();
            option.Click += (_, _) => { if (_isWidget) FocusWidgetFormControl(option); };
        }

        foreach (var type in new[] { AppRadio, UrlRadio, FolderRadio })
            type.Checked += (_, _) => UpdateTargetFieldLabel();

        // 窗口尺寸变化时重排设置卡片。
        FormScroll.SizeChanged += (_, _) => LayoutForm();
        Loaded += (_, _) => LayoutForm();
    }

    private const double InlineEditHeaderMinWidth = 430;

    /// <summary>按视口宽度重排表单、页签和保存栏。</summary>
    private void LayoutForm()
    {
        if (FormHost is null || FormPanel is null || FormScroll is null) return;
        MigrateWidgetNameBox();
        var avail = FormScroll.ActualWidth - FormScroll.Padding.Left - FormScroll.Padding.Right;
        if (avail <= 0) return;
        FormHost.Width = avail;
        FormPanel.Spacing = avail < 520 ? 12 : 16;
        FormPanel.Width = avail;
        LayoutEditHeader(FormPanel.Width);
        LayoutAppearance(FormPanel.Width);
        LayoutProjectSettings(FormPanel.Width);
        EditPageNavigation.Width = FormPanel.Width;
        LayoutWidgetSettings(FormPanel.Width);
        LayoutOptiCaptureOptions(FormPanel.Width - 34);
        // 卡片底边统一"贴到底"：内容不够高时也撑满可视区（像外观页那样一直到底部），
        // 内容更多时卡片自然变高、交给外层滚动（MinHeight 不封顶）
        var viewport = FormScroll.ViewportHeight;
        if (viewport > 120)
            CardFront.MinHeight = Math.Max(240, viewport - _cardTopInset);
        // 保存按钮 + 两侧 LT/RT 键帽整体与表单同宽
        UpdateEditPageNavigation();
    }

    private void UpdateTargetFieldLabel()
    {
        (TargetBox.Header, TargetBox.PlaceholderText) = UrlRadio.IsChecked == true
            ? ("网址", "例如 https://example.com")
            : FolderRadio.IsChecked == true
                ? ("文件夹路径", @"例如 C:\Games")
                : ("程序路径", @"例如 C:\Games\Game.exe");
    }

    private void LayoutEditHeader(double width)
    {
        EditHeader.Width = width;
        var stacked = width < InlineEditHeaderMinWidth;
        Grid.SetRow(EditHeaderHints, stacked ? 1 : 0);
        Grid.SetColumn(EditHeaderHints, stacked ? 0 : 2);
        Grid.SetColumnSpan(EditHeaderHints, stacked ? 3 : 1);
        EditHeader.RowSpacing = stacked ? 4 : 0;
        EditHeaderHints.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        EditHeaderHints.MaxWidth = stacked ? width : 300;
    }

    // ---- 程序路径行拖放（T7）：把 exe / 文件夹直接拖进来当启动目标 ----

    private void OnTargetDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "拖进来作为启动目标";
        e.DragUIOverride.IsCaptionVisible = true;
    }

    private async void OnTargetDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var path = items.FirstOrDefault()?.Path;
            if (string.IsNullOrEmpty(path)) return;
            if (Directory.Exists(path)) FolderRadio.IsChecked = true;
            else AppRadio.IsChecked = true;
            TargetBox.Text = path;
            MarkDirty();
        }
        catch { /* 虚拟项目等读不到路径时忽略 */ }
    }

    /// <summary>八个磁贴颜色单选（Tag=#RRGGBB）+ 无颜色（Tag=none）</summary>
    private RadioButton[] ColorRadios =>
    [
        ColorAutoRadio, ColorNoneRadio, ColorBlueRadio, ColorRedRadio, ColorGreenRadio,
        ColorPurpleRadio, ColorTealRadio, ColorYellowRadio, ColorPinkRadio, ColorIndigoRadio,
    ];

    /// <summary>程序内回填"具体版本 / FSR4 版本"下拉时，抑制 SelectionChanged 触发的后台下载</summary>
    private bool _suppressOptiTagEvent;

    /// <summary>编辑初始化时要回填的版本标签（各自用一次）</summary>
    private string _savedOptiTag = "";
    private string _savedFsr4Tag = "";

    /// <summary>版本列表请求代次：渠道/变体快速切换时只采纳最后一次请求的结果</summary>
    private int _optiVersionGen;
    private int _fsr4VersionGen;

    /// <summary>已拉过版本列表的 FSR4 变体（避免每次展开都重复请求 GitHub）</summary>
    private string _fsr4LoadedVariant = "";

    /// <summary>编辑初始化时程序内回填下拉，抑制 SelectionChanged 的副作用（加载/下载）</summary>
    private bool _suppressOptiVersionEvent;
    private bool _suppressFsr4FilesEvent;

    /// <summary>把 OptiScalerService 里的选项数组灌进下拉框（Tag=写入配置的值）</summary>
    private static void FillOptiCombo(ComboBox cb, (string Value, string Label)[] options)
    {
        cb.Items.Clear();
        foreach (var o in options)
            cb.Items.Add(new ComboBoxItem { Content = o.Label, Tag = o.Value });
    }

    /// <summary>下拉框当前项对应的配置值（空串=自动）</summary>
    private static string OptiComboValue(ComboBox cb) =>
        (cb.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    /// <summary>按配置值反查下拉框索引并选中（找不到或空值=第一项"自动"）</summary>
    private static void SelectOptiCombo(ComboBox cb, (string Value, string Label)[] options, string? value)
    {
        var want = value ?? "";
        var idx = Array.FindIndex(options, o => string.Equals(o.Value, want, StringComparison.OrdinalIgnoreCase));
        cb.SelectedIndex = idx < 0 ? 0 : idx;
    }

    /// <summary>表单导航序列：只纳入"有效可见"的控件（自身与所属分组容器都 Visible），
    /// 并按页面从上到下的视觉顺序排列。手柄映射编辑时标题/路径/类型/图标整块被隐藏，
    /// 若仍按控件自身 Visibility 入列，方向键会走进看不见的 TextBox/单选——
    /// 表现就是"进手柄映射编辑后光标看不见、往下走了再往上回不到图区"。</summary>
    private void RebuildFormControls()
    {
        var vis = Microsoft.UI.Xaml.Visibility.Visible;
        // 先按当前内容刷新卡片栈（页显隐 / 标题 / 圆点），下面的序列才能拿到最新的圆点
        RefreshPages();
        var list = new List<Control>();
        if (NameBox.Visibility == vis) list.Add(NameBox);
        if (KindColumn.Visibility == vis) { list.Add(AppRadio); list.Add(UrlRadio); list.Add(FolderRadio); }
        // 路径 + 浏览（手柄映射/小组件/磁贴组编辑时整块隐藏，按容器判定）
        if (TargetRow.Visibility == vis) { list.Add(TargetBox); list.Add(BrowseButton); }
        // 图片组定向文件夹 / 轮播速度与动画
        if (PhotoFolderRow.Visibility == vis) list.Add(PhotoFolderButton);
        if (PhotoSettingsPanel.Visibility == vis)
        {
            list.Add(SpeedFastRadio);
            list.Add(SpeedSlowRadio);
            list.Add(SpeedArtRadio);
        }
        // 壁纸：来源 / 轮番速度 / 收藏与排除 / 下载到本地
        if (WallpaperRow.Visibility == vis)
        {
            list.Add(WpSourceBingRadio);
            list.Add(WpSourcePicsumRadio);
            list.Add(WpSpeedFastRadio);
            list.Add(WpSpeedSlowRadio);
            list.Add(WpSpeedArtRadio);
            list.Add(WpLikeButton);
            list.Add(WpBlockButton);
            list.Add(WpClearButton);
            list.Add(WpDownloadButton);
            list.Add(WpOpenFolderButton);
            list.Add(WpClearCacheButton);
        }
        // 文件传输：可发送目录 / 接收目录
        if (FileTransferRow.Visibility == vis)
        {
            list.Add(FtSendFolderButton);
            list.Add(FtRecvFolderButton);
        }
        // 小黄鸭：插帧引擎 / 程序路径（选择 / 恢复自动检测）/ 配置下拉 / 新建配置 / 优化开关与逐项勾选
        if (LosslessRow.Visibility == vis)
        {
            list.Add(LosslessEngineCombo);
            if (OptiCaptureOptions.Visibility == vis)
            {
                list.Add(OptiCaptureFrameGenCombo);
                list.Add(OptiCaptureUpscalerCombo);
                list.Add(OptiCaptureVSyncCombo);
                list.Add(OptiCaptureSharpnessCombo);
                list.Add(OptiCaptureFpsOverlayCombo);
                list.Add(OptiCaptureMenuScaleCombo);
                list.Add(OptiCaptureMenuLanguageCombo);
                list.Add(OptiCaptureUpdateButton);
            }
            if (LosslessPathPanel.Visibility == vis)
            {
                list.Add(LosslessBrowseButton);
                list.Add(LosslessClearButton);
            }
            if (LosslessProfilePanel.Visibility == vis)
            {
                list.Add(LosslessProfileCombo);
                list.Add(LosslessNewProfileButton);
            }
            if (LosslessOptimizeWrap.Visibility == vis)
            {
                list.Add(LosslessOptimizeSwitch);
                if (LosslessOptimizePanel.Visibility == vis)
                {
                    list.Add(LosslessOptQueue);
                    list.Add(LosslessOptFrameLatency);
                    list.Add(LosslessOptWgc);
                    list.Add(LosslessOptGsync);
                    list.Add(LosslessOptFlowScale);
                    list.Add(LosslessOptHideFps);
                }
            }
        }
        // 小猫咪：订阅链接 / 代理模式 / 本地代理端口 / 内核版本与更新 / 节点下拉
        if (ProxyRow.Visibility == vis)
        {
            list.Add(ProxySubscriptionBox);
            list.Add(ProxyRuleRadio);
            list.Add(ProxyGlobalRadio);
            list.Add(ProxyPortBox);
            list.Add(ProxyNodeCombo);
            list.Add(ProxyNodeRefreshButton);
            list.Add(ProxyCoreUpdateButton);
        }
        // 屏幕翻译：翻译引擎 / Azure 密钥与区域 / 源语言 / 目标语言
        if (ScreenTranslateRow.Visibility == vis)
        {
            list.Add(TranslateEngineCombo);
            if (TranslateAzurePanel.Visibility == vis)
            {
                list.Add(TranslateKeyBox);
                list.Add(TranslateRegionBox);
            }
            list.Add(TranslateSourceCombo);
            list.Add(TranslateTargetCombo);
        }
        // 映射小组件：按键捕获按钮 + 旁边的"显示键盘"
        if (MappingRow.Visibility == vis)
        {
            list.Add(MappingCaptureButton);
            list.Add(MappingKeyboardButton);
        }
        // 修改器小组件：打开已下载修改器目录按钮
        if (TrainerRow.Visibility == vis) list.Add(OpenTrainerFolderButton);
        // 性能监控：悬浮条位置（六选一）/ 大小 / 配色（组合色）
        if (MonitorRow.Visibility == vis)
        {
            list.Add(MonSizeMinus);
            list.Add(MonSizePlus);
            list.Add(MonColorDefault);
            list.Add(MonColorNeon);
            list.Add(MonColorIce);
            list.Add(MonColorSunset);
            list.Add(MonColorMono);
            list.Add(MonColorAurora);
            list.Add(MonAlwaysOnToggle);
            list.Add(MonPosTopLeft);
            list.Add(MonPosTopCenter);
            list.Add(MonPosTopRight);
            list.Add(MonPosBottomLeft);
            list.Add(MonPosBottomCenter);
            list.Add(MonPosBottomRight);
            list.AddRange(_monOptBoxes);
        }
        // 屏幕键盘：输入方式 + 字母排列 + 贴左 / 贴右 + 接管系统键盘
        if (KeyboardRow.Visibility == vis)
        {
            list.Add(KbmFull);
            list.Add(KbmNine);
            list.Add(KbmWubi);
            list.Add(KbOrderAbc);
            list.Add(KbOrderQwerty);
            list.Add(KbDockLeft);
            list.Add(KbDockRight);
            list.Add(KbTakeOverToggle);
        }
        // 游戏存档小组件：备份方式 / 保留份数，以及按方式显示的本地面板或云端面板
        if (BackupRow.Visibility == vis)
        {
            list.Add(BackupLocalRadio);
            list.Add(BackupCloudRadio);
            if (BackupLocalPanel.Visibility == vis)
            {
                list.Add(BackupFolderButton);
                list.Add(OpenBackupFolderButton);
            }
            if (BackupCloudPanel.Visibility == vis) list.Add(CloudSettingsButton);
            list.Add(Keep3Radio);
            list.Add(Keep5Radio);
            list.Add(Keep10Radio);
        }
        // 手柄映射小组件：手柄图上的每个按键热区；选中某个键后再加入其输出类型/捕获/删除
        if (GamepadMapRow.Visibility == vis)
        {
            foreach (var zone in _mapZones)
                list.Add(zone.Hit);
            if (GamepadMapEditor.Visibility == vis)
            {
                list.Add(GamepadMapKeyRadio);
                list.Add(GamepadMapMouseRadio);
                list.Add(GamepadMapPadRadio);
                list.Add(GamepadMapCaptureButton);
                // 输出类型为鼠标/手柄时该按钮收起，不纳入导航
                if (GamepadMapKeyboardButton.Visibility == vis) list.Add(GamepadMapKeyboardButton);
                list.Add(GamepadMapDeleteButton);
            }
        }
        // OptiScaler 小组件：版本渠道 + 具体版本 / 注入 DLL 名 / 画质提升 / FSR4 独立分组（画质档、文件、具体版本）/ 本地包 / 一键还原与打开目录
        if (OptiScalerRow.Visibility == vis)
        {
            list.Add(OptiVersionCombo);
            // 本地包渠道没有网上版本可选 → "具体版本"已收起，不纳入导航
            if (OptiVersionTagCell.Visibility == vis) list.Add(OptiVersionTagCombo);
            if (OptiLocalRow.Visibility == vis) list.Add(OptiLocalFolderButton);
            list.Add(OptiDllCombo);
            list.Add(OptiUpscalerCombo);
            // 仅"画质提升"选到 FSR4 时才显示 FSR4 画质档 / 文件 / 具体版本 → 收起时不纳入导航
            if (OptiFsr4Cell.Visibility == vis)
            {
                list.Add(OptiFsr4PresetCombo);
                list.Add(OptiFsr4FilesCombo);
                if (OptiFsr4VersionCell.Visibility == vis) list.Add(OptiFsr4VersionCombo);
            }
            list.Add(OptiFrameGenToggle);
            // 两列并排的视觉顺序：帧生成 → 输入 → 输出 → 倍数；关闭时后三格收起，不纳入导航
            if (OptiFgInputCell.Visibility == vis) list.Add(OptiFgInputCombo);
            if (OptiFgOutputCell.Visibility == vis) list.Add(OptiFgOutputCombo);
            if (OptiFgMultiplierCell.Visibility == vis) list.Add(OptiFgMultiplierCombo);
            // 一键还原：有备份时先选游戏（下拉），再按还原按钮
            if (OptiRestoreCombo.Items.Count > 0) list.Add(OptiRestoreCombo);
            list.Add(OptiRestoreButton);
            list.Add(OptiOpenFolderButton);
        }
        // 磁贴抽屉：抽屉名称 + 上一个/下一个切换 + 新增/删除
        if (DrawerRow.Visibility == vis)
        {
            list.Add(DrawerNameBox);
            list.Add(DrawerPrevButton);
            list.Add(DrawerNextButton);
            list.Add(DrawerAddButton);
            list.Add(DrawerDeleteButton);
        }
        // 组件标题（仅手柄映射，位于类型/大小/颜色行上方）/ 系统小组件的启用项 / 类型 / 磁贴大小 / 磁贴颜色（各自容器隐藏时跳过）
        if (TitleColumn.Visibility == vis) list.Add(WidgetTitleBox);
        if (SystemOptionsPanel.Visibility == vis) list.AddRange(_sysOptBoxes);
        if (PerformanceOptionsPanel.Visibility == vis)
        {
            list.AddRange(_perfOptBoxes);
            list.Add(PerfSeparateProfilesToggle);
            list.Add(PerfFrameLimitBackendCombo);
            if (PerfRtssDirectoryRow.Visibility == vis)
            {
                list.Add(PerfRtssDirectoryBox);
                list.Add(PerfRtssBrowseButton);
            }
        }
        if (SizeColumn.Visibility == vis) { list.Add(SmallSizeRadio); list.Add(WideSizeRadio); list.Add(LargeSizeRadio); }
        if (ColorColumn.Visibility == vis) list.AddRange(ColorRadios);
        // 图标 / 磁贴图片
        if (IconRow.Visibility == vis) list.Add(IconButton);
        if (CoverRow.Visibility == vis)
        {
            list.Add(CoverButton);
            if (CoverClearButton.Visibility == vis) list.Add(CoverClearButton);
        }
        // 保存按钮不进手柄导航序列：手柄保存走 X 键，方向键停在页面最后一项

        // 父级被折叠（例如卡片切走的那一页）时，控件自身的 Visibility 仍是 Visible，必须按祖先判定
        list = list.SelectMany(WidgetNavigationControls)
            .Where(control => (!_isWidget || control.IsEnabled) && IsEffectivelyShown(FormNavigationTarget(control))).ToList();

        // 重建后按"控件引用"回填光标下标：列表顺序变化/条目增减都不会让光标跳到别的控件
        var prev = _formControls is { Length: > 0 } && _formIndex >= 0 && _formIndex < _formControls.Length
            ? _formControls[_formIndex] : null;
        _formControls = list.ToArray();
        _formZones = new int[_formControls.Length];
        for (var i = 0; i < _formControls.Length; i++)
            _formZones[i] = ZoneOf(_formControls[i]);
        if (prev is not null)
        {
            var i = Array.IndexOf(_formControls, prev);
            _formIndex = i >= 0 ? i : Math.Clamp(_formIndex, 0, Math.Max(0, _formControls.Length - 1));
        }

        HookDirtyTracking();
        // 内容高度变了 → 滚动指示条长度/位置跟着变
        // 模板里的键盘按钮：布局完成后挂一次 Click（重复调用幂等）
        DispatcherQueue.TryEnqueue(WireFieldKeyboardButtons);
        // 新出现的输入框也补上键盘图标
    }

    /// <summary>给新出现的控件挂"有改动"监听（每控件只挂一次）；初始化填表期间由 _suppressDirty 屏蔽</summary>
    private void HookDirtyTracking()
    {
        foreach (var control in _formControls)
        {
            if (!_dirtyHooked.Add(control)) continue;
            switch (control)
            {
                case TextBox tb: tb.TextChanged += (_, _) => MarkDirty(); break;
                case ToggleSwitch ts: ts.Toggled += (_, _) => MarkDirty(); break;
                case RadioButton radio when _widgetInlineChoices.ContainsKey(radio): break;
                case ToggleButton tgb:
                    tgb.Checked += (_, _) => MarkDirty();
                    tgb.Unchecked += (_, _) => MarkDirty();
                    break;
                // 打开浏览器不算修改，选定目标后才标记。
                case Button btn when ReferenceEquals(btn, BrowseButton) || ReferenceEquals(btn, IconButton)
                    || ReferenceEquals(btn, CoverButton) || ReferenceEquals(btn, CoverClearButton)
                    || ReferenceEquals(btn, PhotoFolderButton) || ReferenceEquals(btn, BackupFolderButton)
                    || ReferenceEquals(btn, FtSendFolderButton) || ReferenceEquals(btn, FtRecvFolderButton)
                    || ReferenceEquals(btn, LosslessBrowseButton) || ReferenceEquals(btn, PerfRtssBrowseButton):
                    break;
                case Button btn: btn.Click += (_, _) => MarkDirty(); break;
            }
        }
    }

    private void MarkDirty()
    {
        if (_suppressDirty || _dirty) return;
        _dirty = true;
        UpdateSaveButtonState();
    }

    /// <summary>控件及其所有祖先都可见（折叠页/折叠行里的控件不能进导航序列）</summary>
    private static bool IsEffectivelyShown(FrameworkElement control)
    {
        for (DependencyObject? node = control; node is not null;
             node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement fe && fe.Visibility != Microsoft.UI.Xaml.Visibility.Visible) return false;
            if (node is Page) break;
        }
        return true;
    }

    /// <summary>光标落在输入框时用它自己的描边表示（外面不再套一圈粗白圈，避免双框）</summary>
    private void HighlightTextBox(TextBox? box)
    {
        if (_accentTextBox is not null && !ReferenceEquals(_accentTextBox, box))
        {
            _accentTextBox.BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                Windows.UI.Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            _accentTextBox.BorderThickness = new Thickness(1);
        }
        _accentTextBox = box;
        if (box is not null)
        {
            box.BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                Windows.UI.Color.FromArgb(0x7F, 0xBB, 0xD8, 0xFF));
            box.BorderThickness = new Thickness(1.5);
        }
    }

    private TextBox? _accentTextBox;

    /// <summary>给输入框模板里的键盘图标按钮挂 Click（模板不能直接绑事件，运行时补挂；幂等）</summary>
    private void WireFieldKeyboardButtons()
    {
        foreach (var button in FindDescendants<Button>(FormPanel))
        {
            if (button.Name != "FieldKeyboardButton" || (button.Tag as string) == "wired") continue;
            button.Tag = "wired";
            button.Click += (s, _) =>
            {
                if (s is not Button b) return;
                for (var node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(b);
                     node is not null;
                     node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node))
                {
                    if (node is TextBox box)
                    {
                        box.Focus(FocusState.Programmatic);
                        break;
                    }
                }
                OnScreenKeyboard.Toggle(dockRight: true, qwerty: true, KeyboardMode.Full);
            };
        }
    }

    private static IEnumerable<T> FindDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T hit) yield return hit;
            foreach (var nested in FindDescendants<T>(child)) yield return nested;
        }
    }

    /// <summary>页面级指针按下：解除改动屏蔽；点在输入框的键盘图标上则调起屏幕键盘</summary>
    private void OnPagePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _suppressDirty = false;
        // 模板里的按钮不能直接绑事件：这里顺着 OriginalSource 往上找"键盘图标"按钮
        for (var node = e.OriginalSource as DependencyObject; node is not null;
             node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node))
        {
            if (node is Button { Name: "FieldKeyboardButton" } button)
            {
                for (var up = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(button);
                     up is not null;
                     up = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(up))
                {
                    if (up is TextBox box)
                    {
                        box.Focus(FocusState.Programmatic);
                        break;
                    }
                }
                return;   // 开关键盘交给 Click（抬起）处理，避免"按下开、抬起关"
            }
            if (node is TextBox || node is Page) break;
        }
    }

    /// <summary>焦点进入：解除改动屏蔽；文本框获焦（触屏点进来）时把该行滚到视口上三分之一，
    /// 给系统软键盘留出空间（T5）</summary>
    private void OnPageGotFocus(object sender, RoutedEventArgs e)
    {
        _suppressDirty = false;
        if (e.OriginalSource is not TextBox box) return;
        try
        {
            var p = box.TransformToVisual(FormScroll).TransformPoint(new Windows.Foundation.Point(0, 0));
            var target = FormScroll.VerticalOffset + p.Y - FormScroll.ViewportHeight / 3;
            FormScroll.ChangeView(null, Math.Clamp(target, 0, FormScroll.ScrollableHeight), null, false);
        }
        catch { }
    }

    // ---- 滚动时刷新光标（不再画滚动指示条）----

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _scrollSettleTimer;

    /// <summary>滚动停稳后把光标重贴一次（早期 ViewChanged 拿不到最终偏移）</summary>
    private void OnFormScrollChanged()
    {
        if (_scrollSettleTimer is null)
        {
            _scrollSettleTimer = DispatcherQueue.CreateTimer();
            _scrollSettleTimer.IsRepeating = false;
            _scrollSettleTimer.Tick += (_, _) => _glow?.Refresh();
        }
        _scrollSettleTimer.Stop();
        _scrollSettleTimer.Interval = TimeSpan.FromMilliseconds(140);
        _scrollSettleTimer.Start();
    }

    private void UpdateSaveButtonState(bool saved = false)
    {
        SaveStatusText.Text = _dirty ? "有未保存的修改" : saved ? "已保存" : "暂无修改";
        if (_dirty || saved)
            SaveStatusText.Foreground = _dirty ? UnsavedChangesBrush : SavedChangesBrush;
        else
            SaveStatusText.ClearValue(TextBlock.ForegroundProperty);

        SaveStatusDot.Fill = UnsavedChangesBrush;
        SaveStatusDot.Visibility = _dirty ? Visibility.Visible : Visibility.Collapsed;
        SaveStatusCheck.Visibility = saved && !_dirty ? Visibility.Visible : Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(SaveButton, SaveStatusText.Text);

        if (_dirty)
        {
            SaveButton.Background = WidgetChoiceSelectedBackground;
            SaveButton.BorderBrush = WidgetChoiceSelectedBorder;
            SaveButton.Foreground = SavedChangesBrush;
        }
        else
        {
            SaveButton.ClearValue(Control.BackgroundProperty);
            SaveButton.ClearValue(Control.BorderBrushProperty);
            SaveButton.ClearValue(Control.ForegroundProperty);
        }
    }

    private static readonly SolidColorBrush UnsavedChangesBrush =
        new(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xD2, 0x80));
    private static readonly SolidColorBrush SavedChangesBrush =
        new(Windows.UI.Color.FromArgb(0xFF, 0xBB, 0xD8, 0xFF));

    /// <summary>页面容器（卡片栈的一页一张内容）</summary>
    private StackPanel[] PageBodies => [PageBasic, SectionExtraBody, SectionAdvancedBody, SectionLookBody];

    /// <summary>控件所属页（用于方向导航的"同页优先"屏障）</summary>
    private int ZoneOf(Control control)
    {
        var pages = PageBodies;
        for (var i = 0; i < pages.Length; i++)
            if (IsInsidePanel(control, pages[i])) return i;
        return -1;
    }

    // ---- 卡片栈（基本 / 外观 / 专属 / 高级，一次只在前台放一张）----

    /// <summary>刷新卡片栈：有内容的页才显示；当前页失效回第一页；标题与圆点同步</summary>
    private void RefreshPages()
    {
        var pages = PageBodies;
        MigrateWidgetNameBox();

        _visiblePages.Clear();
        // "基本"页（名称 + 启动与来源）只有普通项目才有
        if (!_isWidget) _visiblePages.Add(0);
        for (var i = 1; i < pages.Length; i++)
        {
            if (pages[i].Children.Any(HasVisiblePageContent)) _visiblePages.Add(i);
        }
        if (!_pageSwitchedByUser || !_visiblePages.Contains(_pageIndex))
            _pageIndex = _visiblePages.Count > 0 ? _visiblePages[0] : -1;
        ApplyPageState();
    }

    private bool HasVisiblePageContent(UIElement element)
    {
        if (element.Visibility != Visibility.Visible) return false;
        // 磁贴预览在打开外观页时才生成，仍是有效内容。
        if (ReferenceEquals(element, AppearancePreviewCard)) return true;

        return element switch
        {
            Panel panel => panel.Children.Any(HasVisiblePageContent),
            Border { Child: { } child } => HasVisiblePageContent(child),
            Control or Image => true,
            _ => false
        };
    }

    /// <summary>把当前页号应用到界面：内容显隐、标题、圆点、后卡边缘</summary>
    private void ApplyPageState()
    {
        var pages = PageBodies;
        var vis = Microsoft.UI.Xaml.Visibility.Visible;
        var col = Microsoft.UI.Xaml.Visibility.Collapsed;
        for (var i = 0; i < pages.Length; i++)
            pages[i].Visibility = i == _pageIndex ? vis : col;
        CardStack.Visibility = _pageIndex >= 0 ? vis : col;
        CardTitle.Text = _pageIndex >= 0 ? PageTitleOf(_pageIndex) : "";
        UpdateEditCategoryTabs();
        PageDots.Visibility = UsesEditCategoryTabs ? col : vis;
        var showCategoryTabs = UsesEditCategoryTabs && _visiblePages.Count > 1;
        CardHeading.Visibility = showCategoryTabs ? col : vis;
        if (!UsesEditCategoryTabs) BuildPageDots();
        // 后卡：露出"下一张"的标题当背影；只有一页时整张后卡收起，前卡也回到常规上边距
        var stacked = !UsesEditCategoryTabs && _visiblePages.Count > 1;
        CardBack.Visibility = stacked ? vis : col;
        CardBackButton.Visibility = CardBack.Visibility;
        _cardTopInset = stacked ? 40 : showCategoryTabs ? 0 : 18;
        CardFront.Margin = new Thickness(0, _cardTopInset, 0, 0);
        var backPage = BackCardPage();
        if (stacked && backPage >= 0) CardBackTitle.Text = PageTitleOf(backPage);
        if (FormScroll.ViewportHeight > 120)
            CardFront.MinHeight = Math.Max(240, FormScroll.ViewportHeight - _cardTopInset);
        UpdateAppearancePreview();
        LayoutForm();
    }

    private void UpdateEditPageNavigation()
    {
        EditPageNavigation.Visibility = !_browsing && _visiblePages.Count > 1
            ? Visibility.Visible : Visibility.Collapsed;
        var index = _visiblePages.IndexOf(_pageIndex);
        PrevCardButton.IsEnabled = index > 0;
        NextCardButton.IsEnabled = index >= 0 && index < _visiblePages.Count - 1;
        if (FormPanel.Width > 0)
            FooterSaveBar.Width = FormPanel.Width;
    }

    /// <summary>后卡代表哪一页：当前页的下一张（到末尾回到第一张），没有后卡时返回 -1</summary>
    private int BackCardPage()
    {
        if (_visiblePages.Count <= 1) return -1;
        var at = _visiblePages.IndexOf(_pageIndex);
        if (at < 0) return -1;
        return _visiblePages[(at + 1) % _visiblePages.Count];
    }

    /// <summary>小组件的"基本"页只有名称框：把名称框挪到专属页顶部，"基本"页整页去掉（幂等）</summary>
    private void MigrateWidgetNameBox()
    {
        var photo = _isWidget && _editing?.WidgetKind == WidgetKind.Photos;
        var destination = !_isWidget ? ProjectNameFields : photo ? PhotoSourceFields : WidgetNameFields;
        WidgetNameCard.Visibility = _isWidget && !photo ? NameBox.Visibility : Visibility.Collapsed;
        if (NameBox.Parent is not Panel parent || ReferenceEquals(parent, destination)) return;

        parent.Children.Remove(NameBox);
        destination.Children.Insert(_isWidget && !photo ? 0 : 1, NameBox);
    }

    /// <summary>页标题（专属页跟着磁贴类型变）</summary>
    private string PageTitleOf(int page) => page switch
    {
        0 => "基本",
        1 => ExtraSectionName(),
        2 => _editing?.WidgetKind is WidgetKind.ScreenTranslate or WidgetKind.Clash ? ExtraSectionName() : "高级",
        _ => "外观"
    };

    /// <summary>按可见页画圆点：当前页是长条、其余是圆点；纯展示，不接收焦点与点击</summary>
    private void BuildPageDots()
    {
        // 页集合没变就不重建，避免无谓的重建；页数变化时整组重画
        var same = _pageDots.Count == _visiblePages.Count;
        if (same)
        {
            for (var i = 0; i < _visiblePages.Count; i++)
                if (!ReferenceEquals((string?)_pageDots[i].Tag, _visiblePages[i].ToString()))
                { same = false; break; }
        }
        if (!same)
        {
            PageDots.Children.Clear();
            _pageDots.Clear();
        }
        if (_visiblePages.Count <= 1) { PageDots.Children.Clear(); _pageDots.Clear(); return; }
        if (!same)
        {
            foreach (var page in _visiblePages)
            {
                var dot = new Border
                {
                    Width = 8,
                    Height = 8,
                    CornerRadius = new CornerRadius(4),
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false,
                    Tag = page.ToString(),
                    Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                        Windows.UI.Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF))
                };
                PageDots.Children.Add(dot);
                _pageDots.Add(dot);
            }
        }
        for (var i = 0; i < _pageDots.Count && i < _visiblePages.Count; i++)
        {
            var current = _visiblePages[i] == _pageIndex;
            _pageDots[i].Width = current ? 18 : 8;
            _pageDots[i].Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(current
                ? Windows.UI.Color.FromArgb(0xFF, 0xBB, 0xD8, 0xFF)
                : Windows.UI.Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF));
        }
    }

    private bool _pageSwitching;

    /// <summary>切到指定页：卡片先向一侧滑出（旧页退场），换页后从另一侧滑入（新页进场）</summary>
    private void SwitchPage(int page)
    {
        if (_pageSwitching || _widgetChoiceSource is not null || !_visiblePages.Contains(page) || page == _pageIndex) return;
        _pageSwitchedByUser = true;
        var from = _visiblePages.IndexOf(_pageIndex);
        var to = _visiblePages.IndexOf(page);
        if (from < 0 || to < 0) return;
        _ = AnimatePageSwitchAsync(page, to > from ? 1 : -1);
    }

    private async Task AnimatePageSwitchAsync(int page, int dir)
    {
        _pageSwitching = true;
        EndTextEditing(focusCursor: false);   // 正在输入时切页：先把键盘焦点收回来
        _glow?.Hide();                        // 旧卡的光标不要留到新卡上
        HighlightTextBox(null);
        try
        {
            await RunStoryboardAsync(BuildCardStoryboard(dir, outgoing: true));
            _pageIndex = page;
            ApplyPageState();
            RebuildFormControls();
            FormScroll.ChangeView(null, 0, null, true);
            await RunStoryboardAsync(BuildCardStoryboard(dir, outgoing: false));
            for (var i = 0; i < _formControls.Length; i++)
            {
                if (ZoneOf(_formControls[i]) != page) continue;
                _formIndex = i;
                FocusForm(i);
                break;
            }
        }
        finally
        {
            CardTransform.TranslateX = 0;
            CardTransform.ScaleX = 1;
            CardTransform.ScaleY = 1;
            CardFront.Opacity = 1;
            CardBackTransform.Y = 0;
            _pageSwitching = false;
        }
    }

    /// <summary>卡片切换动画：出=向对侧滑出 + 微缩 + 淡出，后卡轻轻上浮；入=从另一侧滑回 + 还原</summary>
    private Storyboard BuildCardStoryboard(int dir, bool outgoing)
    {
        var sb = new Storyboard();
        var ease = new CubicEase { EasingMode = outgoing ? EasingMode.EaseIn : EasingMode.EaseOut };
        var ms = outgoing ? 150 : 220;
        var dx = 46 * dir;
        // 旧卡：往侧后方沉下去（下移 + 微缩 + 淡出）；新卡：从下方抬起来归位
        AddAnim(sb, CardTransform, "TranslateX", outgoing ? 0 : dx, outgoing ? -dx : 0, ms, ease);
        AddAnim(sb, CardTransform, "TranslateY", outgoing ? 0 : -26, outgoing ? 30 : 0, ms, ease);
        AddAnim(sb, CardTransform, "ScaleX", outgoing ? 1 : 0.95, outgoing ? 0.95 : 1, ms, ease);
        AddAnim(sb, CardTransform, "ScaleY", outgoing ? 1 : 0.95, outgoing ? 0.95 : 1, ms, ease);
        AddAnim(sb, CardFront, "Opacity", outgoing ? 1 : 0, outgoing ? 0 : 1, ms, ease);
        // 后卡不往上抬（往上会被标题栏/滚动区裁掉），改成轻微下沉再归位
        AddAnim(sb, CardBackTransform, "Y", outgoing ? 0 : 10, outgoing ? 10 : 0, ms, ease);
        return sb;
    }

    private static void AddAnim(Storyboard sb, DependencyObject target, string property,
        double from, double to, int ms, EasingFunctionBase ease)
    {
        var animation = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
            EasingFunction = ease,
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        sb.Children.Add(animation);
    }

    private static Task RunStoryboardAsync(Storyboard sb)
    {
        var tcs = new TaskCompletionSource<bool>();
        void Done(object? sender, object e)
        {
            sb.Completed -= Done;
            tcs.TrySetResult(true);
        }
        sb.Completed += Done;
        sb.Begin();
        return tcs.Task;
    }
    /// <summary>点上面露出的后卡：切到它代表的那一页（所以来回点就能来回切）</summary>
    private void OnCardBackClick(object sender, RoutedEventArgs e)
    {
        var target = BackCardPage();
        if (target >= 0) SwitchPage(target);
    }

    /// <summary>相邻页切换（LT/RT、键帽点按、左右滑动、点后卡共用）：到头就停，不循环</summary>
    /// <summary>相邻页切换（LT/RT、键帽点按、左右滑动共用）：到头就停，不循环</summary>
    private void SwitchPageRelative(int delta)
    {
        var at = _visiblePages.IndexOf(_pageIndex);
        if (at < 0) return;
        var next = at + delta;
        if (next < 0 || next >= _visiblePages.Count) return;
        SwitchPage(_visiblePages[next]);
    }

    private void OnPrevCardClick(object sender, RoutedEventArgs e) => SwitchPageRelative(-1);

    private void OnNextCardClick(object sender, RoutedEventArgs e) => SwitchPageRelative(1);

    /// <summary>左右滑动卡片切页（触摸 / 触控笔）</summary>
    private void OnCardSwipe(object sender, ManipulationCompletedRoutedEventArgs e)
    {
        var dx = e.Cumulative.Translation.X;
        if (Math.Abs(dx) < 56) return;
        var at = _visiblePages.IndexOf(_pageIndex);
        if (at < 0) return;
        var next = dx < 0 ? at + 1 : at - 1;
        if (next < 0 || next >= _visiblePages.Count) return;
        SwitchPage(_visiblePages[next]);
    }


    /// <summary>控件（按导航目标）是否落在指定页容器内</summary>
    private bool IsInsidePanel(Control control, DependencyObject section)
    {
        for (var node = FormNavigationTarget(control) as DependencyObject;
             node is not null;
             node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, section)) return true;
        }
        return false;
    }

    /// <summary>专属设置分区标题跟着磁贴类型走（小黄鸭 / 性能监控 / 手柄映射……）</summary>
    private string ExtraSectionName()
    {
        if (!_isWidget) return "专属设置";
        var kind = _editing?.WidgetKind ?? WidgetKind.Music;
        return kind switch
        {
            WidgetKind.Music => "音乐组件",
            WidgetKind.Photos => "图片组",
            WidgetKind.Wallpaper => "壁纸",
            WidgetKind.Mapping => "按键映射",
            WidgetKind.Trainer => "修改器",
            WidgetKind.Backup => "存档备份",
            WidgetKind.GamepadMap => "手柄映射",
            WidgetKind.OptiScaler => "OptiScaler",
            WidgetKind.LosslessScaling => "小黄鸭",
            WidgetKind.Drawer => "磁贴抽屉",
            WidgetKind.System => "系统面板",
            WidgetKind.Performance => "性能控制",
            WidgetKind.Monitor => "性能监控",
            WidgetKind.FileTransfer => "文件传输",
            WidgetKind.Keyboard => "屏幕键盘",
            WidgetKind.Clash => "小猫咪",
            WidgetKind.ScreenTranslate => "屏幕翻译",
            WidgetKind.DownloadMode => "下载模式",
            WidgetKind.Foreground => "前台监测",
            WidgetKind.RecycleBin => "回收站",
            WidgetKind.Settings => "设置",
            WidgetKind.Weather => "天气",
            WidgetKind.Power => "电源",
            _ => "专属设置"
        };
    }

    /// <summary>系统小组件：按位掩码勾选"显示的项目"（bit = 面板项序号）</summary>
    private void CheckSystemOptions(int mask)
    {
        for (var i = 0; i < _sysOptBoxes.Length; i++)
        {
            var on = (mask & (1 << i)) != 0;
            _sysOptBoxes[i].IsChecked = on;
            ApplySysChipVisual(_sysOptBoxes[i], _sysOptMarks[i], on); // 事件在 null→false 时不触发，显式兜底
        }
    }

    /// <summary>胶囊选中视觉：底色/文字色/右侧勾(选中)或叉(未选)。
    /// 该自定义模板下 VisualState 的 Setter 实测不生效，改为代码直设。</summary>
    private static void ApplySysChipVisual(ToggleButton chip, FontIcon mark, bool on)
    {
        chip.Background = on ? SysChipOnBrush : SysChipOffBrush;
        chip.Foreground = on ? SysChipOnTextBrush : SysChipOffTextBrush;
        mark.Glyph = on ? "\uE73E" : "\uE711";
        mark.Foreground = on ? SysChipOnMarkBrush : SysChipOffMarkBrush;
    }

    /// <summary>系统小组件：把勾选结果读成位掩码（0 = 一个都没勾）</summary>
    private int SelectedSystemMask()
    {
        var mask = 0;
        for (var i = 0; i < _sysOptBoxes.Length; i++)
            if (_sysOptBoxes[i].IsChecked == true) mask |= 1 << i;
        return mask;
    }

    /// <summary>按配置勾选色板选项，空值对应自动配色</summary>
    private void CheckColor(string? hex)
    {
        var tag = string.IsNullOrEmpty(hex) ? "auto" : hex;
        foreach (var r in ColorRadios)
            r.IsChecked = string.Equals((string)r.Tag, tag, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>当前选中的磁贴颜色（无选中返回 null=自动配色）</summary>
    private string? SelectedColor()
    {
        foreach (var r in ColorRadios)
            if (r.IsChecked == true) return ReferenceEquals(r, ColorAutoRadio) ? null : (string?)r.Tag;
        return null;
    }

    /// <summary>编辑模式：预填表单并按类型裁剪可见区域</summary>
    private void InitForEdit(LaunchItem item)
    {
        _editing = item;
        _origTarget = item.Target;
        _origName = item.Name;
        _pendingIcon = null;
        _pendingCover = null;
        _isGroup = item.Kind == LaunchKind.Group;
        _isWidget = item.Kind == LaunchKind.Widget;
        if (_isWidget) InitializeWidgetSettings();
        _pendingPhotoFolder = null;
        _pendingBackupFolder = null;
        _pendingFtSendFolder = null;
        _pendingFtRecvFolder = null;
        NameBox.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        NameBox.Header = "显示名称";
        NameBox.PlaceholderText = "例如：Steam";
        NameBox.Text = item.Name;
        TargetBox.Text = item.Target;
        AppRadio.IsChecked = item.Kind == LaunchKind.App;
        UrlRadio.IsChecked = item.Kind == LaunchKind.Url;
        FolderRadio.IsChecked = item.Kind == LaunchKind.Folder;
        CheckSize(_isWidget && item.WidgetKind == WidgetKind.Performance ? TileSize.Large : item.Size);
        CheckColor(item.TileColor);
        ShowPreview(item.IconFile);
        ShowCoverPreview(item.CoverFile);
        // 组没有"类型/路径"概念，隐藏对应区域（RebuildFormControls 按容器可见性自动跳过）
        var vis = _isGroup ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
        TargetRow.Visibility = vis;
        KindColumn.Visibility = vis;
        // 小组件：隐藏路径/类型；音乐保留"名称+颜色"，
        // 图片组保留"名称+大小+图片文件夹+轮播速度/动画/展示模式"（无颜色），
        // 设置等小组件保留"名称+大小+颜色"
        if (_isWidget)
        {
            var w = Microsoft.UI.Xaml.Visibility.Collapsed;
            TargetRow.Visibility = w;
            KindColumn.Visibility = w;
            var isPhoto = item.WidgetKind == WidgetKind.Photos;
            var isWallpaper = item.WidgetKind == WidgetKind.Wallpaper;
            // 图标/图片：小组件均不可换（固定样式或整块铺图）。
            // 两张卡片的容器也要一起收起，否则"外观"页在磁贴颜色下面会留下两个空白卡片。
            IconCoverSection.Visibility = w;
            IconHeaderText.Visibility = w;
            IconRow.Visibility = w;
            CoverHeaderText.Visibility = w;
            CoverRow.Visibility = w;
            // 音乐固定 2×2、系统固定"长"不可改大小；其余小组件（图片组/设置/电源/天气/映射/修改器/游戏存档/手柄映射）可编辑大小。
            // 颜色：图片组不需要（整块铺图）
            SizeColumn.Visibility = isPhoto || item.WidgetKind is WidgetKind.Settings or WidgetKind.Power or WidgetKind.Weather or WidgetKind.Mapping or WidgetKind.Trainer or WidgetKind.Backup or WidgetKind.GamepadMap or WidgetKind.OptiScaler or WidgetKind.RecycleBin or WidgetKind.Foreground or WidgetKind.Monitor or WidgetKind.DownloadMode or WidgetKind.LosslessScaling or WidgetKind.Keyboard or WidgetKind.Clash or WidgetKind.ScreenTranslate
                ? Microsoft.UI.Xaml.Visibility.Visible : w;
            ColorColumn.Visibility = isPhoto || isWallpaper || TileStyle.HidesTileColor
                ? w : Microsoft.UI.Xaml.Visibility.Visible;
            PhotoFolderRow.Visibility = isPhoto
                ? Microsoft.UI.Xaml.Visibility.Visible : w;
            PhotoSettingsPanel.Visibility = isPhoto
                ? Microsoft.UI.Xaml.Visibility.Visible : w;
            // 映射：名称、大小、颜色 + 按键捕获（无图标/图片）
            var isMapping = item.WidgetKind == WidgetKind.Mapping;
            MappingRow.Visibility = isMapping
                ? Microsoft.UI.Xaml.Visibility.Visible : w;
            // 修改器：名称、大小、颜色 + 「已下载修改器」（点击跳转存放目录）
            var isTrainer = item.WidgetKind == WidgetKind.Trainer;
            TrainerRow.Visibility = isTrainer ? Microsoft.UI.Xaml.Visibility.Visible : w;
            if (isTrainer) TrainerFolderText.Text = TrainerService.TrainersDir;
            // 游戏存档：大小、颜色 + 备份方式 / 备份文件夹 / 保留份数 / 打开目录（名称固定，不可编辑）
            var isBackup = item.WidgetKind == WidgetKind.Backup;
            BackupRow.Visibility = isBackup ? Microsoft.UI.Xaml.Visibility.Visible : w;
            if (isBackup)
            {
                // 游戏存档磁贴固定显示"游戏存档"，名称不参与编辑 → 隐藏顶部"显示名称"输入框
                if (string.IsNullOrWhiteSpace(NameBox.Text)) NameBox.Text = "游戏存档";
                NameBox.Visibility = w;
                BackupCloudRadio.IsChecked = item.BackupMode == BackupMode.Cloud;
                BackupLocalRadio.IsChecked = item.BackupMode != BackupMode.Cloud;
                BackupFolderText.Text = string.IsNullOrEmpty(item.BackupFolder) ? "默认目录" : item.BackupFolder!;
                Keep3Radio.IsChecked = item.BackupKeep == 3;
                Keep10Radio.IsChecked = item.BackupKeep == 10;
                Keep5Radio.IsChecked = item.BackupKeep is not 3 and not 10; // 兜底：非 3/10 一律按 5
                UpdateBackupPanels();
            }
            // 性能监控：大小、颜色 + 悬浮条位置 / 大小 / 配色（磁贴固定显示“性能监控”，无需自定义名称）
            var isMonitor = item.WidgetKind == WidgetKind.Monitor;
            MonitorRow.Visibility = isMonitor ? Microsoft.UI.Xaml.Visibility.Visible : w;
            if (isMonitor)
            {
                if (string.IsNullOrWhiteSpace(NameBox.Text)) NameBox.Text = "性能监控";
                NameBox.Visibility = w;
                CheckMonitorSettings(item.MonitorPos, item.MonitorScale);
                CheckMonitorColor(item.MonitorColor);
                MonAlwaysOnToggle.IsOn = item.MonitorAlwaysOn;
                CheckMonitorMetrics(item.MonitorMetrics);
            }
            // 下载模式：名称固定为「下载模式」，不参与编辑（时长与完成动作在磁贴 A 进入时选择）
            if (item.WidgetKind == WidgetKind.DownloadMode)
            {
                if (string.IsNullOrWhiteSpace(NameBox.Text)) NameBox.Text = "下载模式";
                NameBox.Visibility = w;
            }
            // 屏幕键盘：大小、颜色 + 输入方式、贴边方向、字母排列（磁贴固定显示"屏幕键盘"，无需自定义名称）
            var isKeyboard = item.WidgetKind == WidgetKind.Keyboard;
            KeyboardRow.Visibility = isKeyboard ? Microsoft.UI.Xaml.Visibility.Visible : w;
            if (isKeyboard)
            {
                if (string.IsNullOrWhiteSpace(NameBox.Text)) NameBox.Text = "屏幕键盘";
                NameBox.Visibility = w;
                KbmFull.IsChecked = item.KeyboardMode == 0;
                KbmNine.IsChecked = item.KeyboardMode == 1;
                KbmWubi.IsChecked = item.KeyboardMode == 2;
                KbDockLeft.IsChecked = !item.KeyboardDockRight;
                KbDockRight.IsChecked = item.KeyboardDockRight;
                KbOrderAbc.IsChecked = !item.KeyboardQwerty;
                KbOrderQwerty.IsChecked = item.KeyboardQwerty;
            }
            // 文件传输：大小、颜色 + 可发送目录 / 接收目录（留空=系统下载文件夹；名称固定，不可编辑）
            var isFileTransfer = item.WidgetKind == WidgetKind.FileTransfer;
            FileTransferRow.Visibility = isFileTransfer ? Microsoft.UI.Xaml.Visibility.Visible : w;
            if (isFileTransfer)
            {
                if (string.IsNullOrWhiteSpace(NameBox.Text)) NameBox.Text = "文件传输";
                NameBox.Visibility = w;
                FtSendFolderText.Text = string.IsNullOrWhiteSpace(item.FileTransferSendFolder)
                    ? "未设置（默认：下载文件夹）" : item.FileTransferSendFolder!;
                FtRecvFolderText.Text = string.IsNullOrWhiteSpace(item.FileTransferRecvFolder)
                    ? "未设置（默认：下载文件夹）" : item.FileTransferRecvFolder!;
            }
            // 小黄鸭：大小、颜色 + 程序路径 / 补帧热键 / 自动补帧（磁贴固定显示"小黄鸭"，无需自定义名称）
            var isLossless = item.WidgetKind == WidgetKind.LosslessScaling;
            LosslessRow.Visibility = isLossless ? Microsoft.UI.Xaml.Visibility.Visible : w;
            if (isLossless)
            {
                if (string.IsNullOrWhiteSpace(NameBox.Text)) NameBox.Text = "小黄鸭";
                NameBox.Visibility = w;
                _pendingLosslessPath = item.LosslessPath;
                _pickingLosslessPath = false;
                SelectComboByTag(OptiCaptureFrameGenCombo, OptiCaptureProfile.NormalizeFrameGeneration(item.OptiCaptureFrameGeneration));
                SelectComboByTag(OptiCaptureUpscalerCombo, OptiCaptureProfile.NormalizeUpscaler(item.OptiCaptureUpscaler));
                LoadOptiCaptureOptions(item);
                ResetOptiCaptureUpdateUi();
                SelectFrameGenEngine(item.FrameGenEngine);
                LosslessPathText.Text = string.IsNullOrWhiteSpace(item.LosslessPath)
                    ? "自动检测（Steam 库）" : item.LosslessPath!;
                ReloadLosslessProfiles(item.LosslessProfile);
                LosslessOptimizeSwitch.IsOn = item.LosslessOptimize;
                LosslessOptQueue.IsChecked = item.LosslessOptQueue;
                LosslessOptFrameLatency.IsChecked = item.LosslessOptFrameLatency;
                LosslessOptWgc.IsChecked = item.LosslessOptWgc;
                LosslessOptGsync.IsChecked = item.LosslessOptGsync;
                LosslessOptFlowScale.IsChecked = item.LosslessOptFlowScale;
                LosslessOptHideFps.IsChecked = item.LosslessOptHideFps;
                // The panel visibility was set by SelectFrameGenEngine; keep LSFG controls hidden for OptiScaler.
                UpdateLosslessEnginePanels();
            }
            // 小猫咪：订阅链接 / 代理模式 / 本地代理端口 / 节点下拉（磁贴固定显示 "Clash"，不允许改名）
            var isProxy = item.WidgetKind == WidgetKind.Clash;
            ProxyRow.Visibility = isProxy ? Microsoft.UI.Xaml.Visibility.Visible : w;
            if (isProxy)
            {
                NameBox.Text = "Clash";
                NameBox.Visibility = w;
                _syncingProxyForm = true;
                ProxySubscriptionBox.Text = item.ProxySubscription ?? "";
                var global = string.Equals((item.ProxyMode ?? "rule").Trim(), "global",
                    StringComparison.OrdinalIgnoreCase);
                ProxyGlobalRadio.IsChecked = global;
                ProxyRuleRadio.IsChecked = !global;
                ProxyPortBox.Text = (item.ProxyPort is >= 1 and <= 65535 ? item.ProxyPort : 7897).ToString();
                // 只显示上一次「测速」的节点缓存，进入编辑页不联网；没测过就只放"自动"
                FillProxyNodeOptions([], item.ProxySelected ?? "");
                ShowCachedProxyNodes(item.ProxySubscription ?? "",
                    string.Equals((item.ProxyMode ?? "rule").Trim(), "global", StringComparison.OrdinalIgnoreCase)
                        ? "global" : "rule", item.ProxySelected ?? "");
                _syncingProxyForm = false;
                _ = LoadProxyCoreVersionAsync();
            }
            // 屏幕翻译：大小、颜色 + 翻译引擎 / Azure 密钥与区域 / 源语言 / 目标语言（磁贴固定显示"屏幕翻译"，无需自定义名称）
            var isTranslate = item.WidgetKind == WidgetKind.ScreenTranslate;
            ScreenTranslateRow.Visibility = isTranslate ? Microsoft.UI.Xaml.Visibility.Visible : w;
            if (isTranslate)
            {
                if (string.IsNullOrWhiteSpace(NameBox.Text)) NameBox.Text = "屏幕翻译";
                NameBox.Visibility = w;
                SelectTranslateCombo(TranslateEngineCombo, item.TranslateEngine);
                TranslateKeyBox.Text = item.TranslateApiKey ?? "";
                TranslateRegionBox.Text = item.TranslateRegion ?? "";
                SelectTranslateCombo(TranslateSourceCombo, item.TranslateSource);
                SelectTranslateCombo(TranslateTargetCombo, item.TranslateTarget);
                UpdateTranslateAzureRow();
            }
            // 壁纸：固定大磁贴、名称固定「壁纸」；来源 / 轮番速度 / 个性喜好 / 下载到本地
            WallpaperRow.Visibility = isWallpaper ? Microsoft.UI.Xaml.Visibility.Visible : w;
            if (isWallpaper)
            {
                NameBox.Text = "壁纸";
                NameBox.Visibility = w;
                _wallpaperItem = item;
                _wallpaperLiked = [.. item.WallpaperLiked];
                _wallpaperBlocked = [.. item.WallpaperBlocked];
                var picsum = string.Equals(item.WallpaperSource, "picsum", StringComparison.OrdinalIgnoreCase);
                WpSourcePicsumRadio.IsChecked = picsum;
                WpSourceBingRadio.IsChecked = !picsum;
                WpSpeedFastRadio.IsChecked = item.SlideshowSpeed == PhotoSpeed.Fast;
                WpSpeedSlowRadio.IsChecked = item.SlideshowSpeed == PhotoSpeed.Slow;
                WpSpeedArtRadio.IsChecked = item.SlideshowSpeed == PhotoSpeed.Art;
                UpdateWallpaperPreferenceText();
                _ = LoadWallpaperPreviewAsync(item);
            }
            // OptiScaler：名称、大小、颜色 + 注入 DLL 名 / ini 关键项 / 本地包 / 一键还原
            var isOptiScaler = item.WidgetKind == WidgetKind.OptiScaler;
            OptiScalerRow.Visibility = isOptiScaler ? Microsoft.UI.Xaml.Visibility.Visible : w;
            if (isOptiScaler)
            {
                // 磁贴固定显示图标 + "OptiScaler"名称，无需用户自定义 → 隐藏顶部"显示名称"输入框
                // （NameBox.Text 仍保留原值，保存时不改变名称；InitForEdit 每次会把它重置为 Visible，不会残留）
                if (string.IsNullOrWhiteSpace(NameBox.Text)) NameBox.Text = "OptiScaler";
                NameBox.Visibility = w;
                SelectOptiCombo(OptiDllCombo, OptiScalerService.ProxyOptions, item.OptiDllName);
                // 保存过的具体版本先记下，等版本列表拉回来后回填（下拉里一开始只有"最新版"）
                _savedOptiTag = item.OptiVersionTag ?? "";
                _savedFsr4Tag = item.OptiFsr4VersionTag ?? "";
                _suppressOptiVersionEvent = true;
                SelectOptiCombo(OptiVersionCombo, OptiScalerService.VersionChannelOptions, item.OptiChannel);
                _suppressOptiVersionEvent = false;
                SelectOptiCombo(OptiUpscalerCombo, OptiScalerService.UpscalerOptions, item.OptiDx12Upscaler);
                SelectOptiCombo(OptiFgInputCombo, OptiScalerService.FgInputOptions, item.OptiFgInput);
                SelectOptiCombo(OptiFgOutputCombo, OptiScalerService.FgOutputOptions, item.OptiFgOutput);
                SelectOptiCombo(OptiFgMultiplierCombo, OptiScalerService.FgMultiplierOptions, item.OptiFgMultiplier);
                SelectOptiCombo(OptiFsr4PresetCombo, OptiScalerService.Fsr4PresetOptions, item.OptiFsr4Preset);
                _suppressFsr4FilesEvent = true;
                SelectOptiCombo(OptiFsr4FilesCombo, OptiScalerService.Fsr4FilesOptions, item.OptiFsr4Files);
                _suppressFsr4FilesEvent = false;
                UpdateOptiFsr4Row();  // 按"画质提升"的取值决定 FSR4 画质档是否展开
                OptiFrameGenToggle.IsOn = item.OptiFrameGen;
                UpdateOptiLocalRow(); // 版本渠道选"本地包"时展开文件夹提示
                // 版本列表：渠道/变体没变化时 SelectionChanged 不会触发，这里主动加载并按保存值回填
                _ = ReloadOptiVersionsAsync();
                OptiRestoreStatus.Text = OptiScalerService.HasBackup()
                    ? "选择上面下拉里的游戏，再按「一键还原」。" : "";
                RefreshOptiBackups();
            }
            // 手柄映射：标题、大小、颜色 + 可视化手柄图（点击手柄键 → 键盘/鼠标/手柄输出）
            var isGamepadMap = item.WidgetKind == WidgetKind.GamepadMap;
            GamepadMapRow.Visibility = isGamepadMap ? Microsoft.UI.Xaml.Visibility.Visible : w;
            // 组件标题输入框（独立一行，显示在类型/大小/颜色行的上方）仅手柄映射小组件显示
            TitleColumn.Visibility = isGamepadMap ? Microsoft.UI.Xaml.Visibility.Visible : w;
            if (isGamepadMap)
            {
                // 手柄映射：拷入映射列表；每次进入编辑都从"未选中任何手柄键"开始
                _pendingGamepadMappings = item.GamepadMappings.Select(m => m.Clone()).ToList();
                _selectedMapSource = GamepadButtons.None;
                RefreshGamepadMapAll();
                // 标题走与大小/颜色并排的"组件标题"输入框，顶部名称框隐藏；留空则磁贴显示"手柄映射"
                NameBox.Visibility = w;
                WidgetTitleBox.Text = item.Name;
            }
            // 前台应用监测：名称不参与展示（磁贴固定显示"当前前台应用"的图标/进程名/状态）→ 隐藏顶部"显示名称"输入框
            // （NameBox.Text 仍保留原值，保存时若分支不改名称则不变；InitForEdit 每次会把它重置为 Visible，不会残留）
            if (item.WidgetKind == WidgetKind.Foreground)
            {
                if (string.IsNullOrWhiteSpace(NameBox.Text)) NameBox.Text = "前台应用";
                NameBox.Visibility = w;
            }
            // 系统：名称不参与展示（磁贴按当前面板项显示"Win 设置/音量/亮度…"）→ 隐藏顶部"显示名称"输入框；
            // 大小固定"长"（SizeColumn 已隐藏），改为显示"勾选的项目"（勾选项才参与右摇杆切换）
            var isSystem = item.WidgetKind == WidgetKind.System;
            SystemOptionsPanel.Visibility = isSystem ? Visibility.Visible : w;
            if (isSystem)
            {
                if (string.IsNullOrWhiteSpace(NameBox.Text)) NameBox.Text = "系统";
                NameBox.Visibility = w;
                CheckSystemOptions(SystemPanelService.NormalizeMask(item.SystemOptionMask));
            }
            // 性能控制：磁贴按当前查看项显示名称/读数（不展示自定义名称）→ 隐藏顶部"显示名称"输入框；
            // 大小固定 2×2 大磁贴（SizeColumn 已隐藏），仅颜色可改
            var isPerformance = item.WidgetKind == WidgetKind.Performance;
            PerformanceOptionsPanel.Visibility = isPerformance ? Visibility.Visible : w;
            if (isPerformance)
            {
                if (string.IsNullOrWhiteSpace(NameBox.Text)) NameBox.Text = "性能控制";
                NameBox.Visibility = w;
                PerfOptPowerMode.IsChecked = item.PerformancePowerMode;
                ApplySysChipVisual(PerfOptPowerMode, PerfOptPowerModeMark, item.PerformancePowerMode);
                PerfOptFrameLimit.IsChecked = item.PerformanceFrameLimit;
                ApplySysChipVisual(PerfOptFrameLimit, PerfOptFrameLimitMark, item.PerformanceFrameLimit);
                PerfOptPowerLimit.IsChecked = item.PerformancePowerLimit;
                ApplySysChipVisual(PerfOptPowerLimit, PerfOptPowerLimitMark, item.PerformancePowerLimit);
                PerfOptCpuFrequency.IsChecked = item.PerformanceCpuFrequency;
                ApplySysChipVisual(PerfOptCpuFrequency, PerfOptCpuFrequencyMark, item.PerformanceCpuFrequency);
                PerfOptCpuBoost.IsChecked = item.PerformanceCpuBoost;
                ApplySysChipVisual(PerfOptCpuBoost, PerfOptCpuBoostMark, item.PerformanceCpuBoost);
                PerfSeparateProfilesToggle.IsOn = SettingsService.Current.SeparatePowerProfiles;
                PerfRtssDirectoryBox.Text = SettingsService.Current.RtssDirectory ?? "";
                _pendingRtssDirectory = null;
                _pickingRtssDirectory = false;
                SelectComboByTag(PerfFrameLimitBackendCombo, SettingsService.Current.FrameLimitBackend);
                UpdatePerfRtssDirectoryRow();
            }
            if (isMapping)
            {
                _pendingPad = (int)item.MappingPad;
                _pendingKey = item.MappingKey;
                _pendingMods = item.MappingMods;
                _mappingCapturing = false;
                MappingText.Text = item.MappingLabel;
                // 标题与映射按键无关联，可单独填写；留空则磁贴显示映射按键名
                NameBox.Header = "标题";
                NameBox.PlaceholderText = "留空则显示映射按键名";
            }
            if (isPhoto)
            {
                PhotoFolderText.Text = string.IsNullOrEmpty(item.WidgetFolder)
                    ? "未选择" : item.WidgetFolder;
                SpeedFastRadio.IsChecked = item.SlideshowSpeed == PhotoSpeed.Fast;
                SpeedSlowRadio.IsChecked = item.SlideshowSpeed == PhotoSpeed.Slow;
                SpeedArtRadio.IsChecked = item.SlideshowSpeed == PhotoSpeed.Art;
            }
            // 磁贴抽屉：名称、颜色 + 抽屉列表（改名/增删）；大小固定"长"尺寸，抽屉里的磁贴在主页放入
            var isDrawer = item.WidgetKind == WidgetKind.Drawer;
            DrawerRow.Visibility = isDrawer ? Microsoft.UI.Xaml.Visibility.Visible : w;
            if (isDrawer)
            {
                _pendingDrawers = (item.Drawers ?? []).Select(d => d.Clone()).ToList();
                if (_pendingDrawers.Count == 0) _pendingDrawers.Add(new DrawerPage { Name = "抽屉1", Items = [] });
                _drawerCursor = 0;
                RefreshDrawerRow();
            }
        }
        else
        {
            TitleColumn.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            SystemOptionsPanel.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            PerformanceOptionsPanel.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            SizeColumn.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            ColorColumn.Visibility = TileStyle.HidesTileColor
                ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
            IconCoverSection.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            IconHeaderText.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            IconRow.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            CoverHeaderText.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            CoverRow.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            PhotoFolderRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            PhotoSettingsPanel.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            MappingRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            TrainerRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            BackupRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            GamepadMapRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            OptiScalerRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            MonitorRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            FileTransferRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            LosslessRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            ProxyRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            WallpaperRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            ScreenTranslateRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        }
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _appearancePreviewReady = false;
        _formIndex = 0;
        _suppressDirty = true;   // 下面填表过程不算"用户改动"
        _dirty = false;
        _pageSwitchedByUser = false;   // 每次进来都从第一张卡开始（外观留在后面）
        // 弹窗提示条始终使用可点按的胶囊样式（表单、浏览两种模式保持一致）
        HintBar.TouchMode = true;
        HintBar.SetHints("DPAD:选择|A:确认/切换|B:返回");

        if (e.Parameter is LaunchItem item)
        {
            InitForEdit(item);
            ApplyEditPageTitle();
        }
        else
        {
            // 添加模式：清空
            _editing = null;
            _isGroup = false;
            _isWidget = false;
            _pendingPhotoFolder = null;
            _pendingBackupFolder = null;
            _pendingGamepadMappings = null;
            _selectedMapSource = GamepadButtons.None;
            GamepadMapEditor.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            PhotoFolderRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            PhotoSettingsPanel.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            MappingRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            TrainerRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            BackupRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            GamepadMapRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            OptiScalerRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            MonitorRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            FileTransferRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            LosslessRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            ProxyRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            WallpaperRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            ScreenTranslateRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            TranslateEngineCombo.SelectedIndex = 0;
            TranslateKeyBox.Text = "";
            TranslateRegionBox.Text = "";
            TranslateSourceCombo.SelectedIndex = 0;
            TranslateTargetCombo.SelectedIndex = 0;
            _pendingLosslessPath = null;
            _pickingLosslessPath = false;
            LosslessPathText.Text = "自动检测（Steam 库）";
            LosslessOptimizeSwitch.IsOn = false;
            LosslessOptQueue.IsChecked = true;
            LosslessOptFrameLatency.IsChecked = true;
            LosslessOptWgc.IsChecked = true;
            LosslessOptGsync.IsChecked = false;
            LosslessOptFlowScale.IsChecked = true;
            LosslessOptHideFps.IsChecked = false;
            LosslessOptimizePanel.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            DrawerRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            _pendingDrawers = [];
            _drawerCursor = 0;
            TitleColumn.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            SystemOptionsPanel.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            PerformanceOptionsPanel.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            // 上一次编辑的是小组件时这块是收起的，新建快捷项要恢复
            IconCoverSection.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            IconHeaderText.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            IconRow.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            CoverHeaderText.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            CoverRow.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            WidgetTitleBox.Text = "";
            _pendingIcon = null;
            _pendingCover = null;
            PageTitle.Text = "添加快捷项";
            PageSubtitle.Text = "NEW SHORTCUT";
            NameBox.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            NameBox.Header = "显示名称";
            NameBox.PlaceholderText = "例如：Steam";
            NameBox.Text = "";
            TargetBox.Text = "";
            AppRadio.IsChecked = true;
            CheckSize(TileSize.Wide);
            CheckColor(null);
            ShowPreview(null);
            ShowCoverPreview(null);
            TargetRow.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            KindColumn.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        }
        _appearancePreviewReady = true;
        if (_editing is { Kind: LaunchKind.Widget, WidgetKind: WidgetKind.Photos })
            SlideshowService.CurrentChanged += OnAppearancePhotoChanged;
        UpdateAppearancePreview();
        LayoutForm();
        RebuildFormControls(); // 导航序列只含有效可见控件，并按页面视觉顺序排列
        _formIndex = 0;        // 最上面的第一个可聚焦控件（手柄映射编辑时=手柄图上的 LT 热区）
        FocusForm(_formIndex);
        // 初始化填表结束：从这里开始任何改动才算"未保存"
        _dirty = false;
        UpdateSaveButtonState();
    }

    /// <summary>手柄按键（MainWindow 转发，已在 UI 线程）</summary>
    public void HandleGamepad(GamepadButtons buttons)
    {
        _suppressDirty = false;   // 手柄开始操作 → 之后的改动都算用户改动
        if (_browsing) HandleBrowse(buttons);
        else HandleForm(buttons);
    }

    // ---- 表单模式 ----

    private void HandleForm(GamepadButtons b)
    {
        if (_widgetChoiceSource is not null) { HandleWidgetChoiceGamepad(b); return; }
        if (_pageSwitching) return;

        // LT / RT：上一张 / 下一张卡片（与左右滑动、圆点、页脚键帽等价）
        if (b.HasFlag(GamepadButtons.LeftTrigger)) { SwitchPageRelative(-1); return; }
        if (b.HasFlag(GamepadButtons.RightTrigger)) { SwitchPageRelative(1); return; }

        // 文本框编辑态：B 只退出输入（不退出页面、不丢修改），X 直接保存，方向键退出编辑并移动光标
        if (_editingText)
        {
            if (b.HasFlag(GamepadButtons.B) || b.HasFlag(GamepadButtons.View))
            {
                EndTextEditing(focusCursor: true);
                return;
            }
            if (b.HasFlag(GamepadButtons.X)) { EndTextEditing(focusCursor: false); _ = SaveAsync(); return; }
            if (b.HasFlag(GamepadButtons.A)) return;
            var isDPad = b.HasFlag(GamepadButtons.DPadUp) || b.HasFlag(GamepadButtons.DPadDown)
                || b.HasFlag(GamepadButtons.DPadLeft) || b.HasFlag(GamepadButtons.DPadRight);
            if (!isDPad) return;
            EndTextEditing(focusCursor: false);   // 退出编辑后继续走下面的方向导航
        }

        if (b.HasFlag(GamepadButtons.DPadUp)) MoveRow(-1);
        else if (b.HasFlag(GamepadButtons.DPadDown)) MoveRow(1);
        else if (b.HasFlag(GamepadButtons.DPadLeft)) MoveCol(-1);
        else if (b.HasFlag(GamepadButtons.DPadRight)) MoveCol(1);

        if (b.HasFlag(GamepadButtons.A)) ActivateForm();
        else if (b.HasFlag(GamepadButtons.X)) _ = SaveAsync();
        else if (b.HasFlag(GamepadButtons.B) || b.HasFlag(GamepadButtons.View))
            Cancel();
    }

    /// <summary>进入文本编辑态：页脚左侧提示"B 完成输入"，此时 B 不再退出页面</summary>
    private void BeginTextEditing()
    {
        _editingText = true;
    }

    /// <summary>退出文本编辑态（focusCursor=true 时把光标框还原到当前行）</summary>
    private void EndTextEditing(bool focusCursor)
    {
        if (!_editingText) return;
        _editingText = false;
        // 把实际键盘焦点从文本框收回页面，否则退出编辑后打字仍会写进输入框
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        Focus(FocusState.Programmatic);
        if (focusCursor && _formIndex >= 0 && _formIndex < _formControls.Length) FocusForm(_formIndex);
    }

    private void MoveForm(int delta)
    {
        var next = Math.Clamp(_formIndex + delta, 0, _formControls.Length - 1);
        if (next == _formIndex) return;
        _formIndex = next;
        FocusForm(next);
    }

    /// <summary>上下：按方向取最近控件</summary>
    private void MoveRow(int delta) => MoveDirection(0, delta);

    /// <summary>左右：按方向取最近控件</summary>
    private void MoveCol(int delta) => MoveDirection(delta, 0);

    /// <summary>
    /// 方向最近邻导航（实时取控件在页面中的实际矩形，滚动/缩放后依然准确）：
    /// 只在移动方向一侧的控件里，按"边缘推进距离 + 侧向错开量"取最近者。
    /// 不用中心点距离——新版面两列宽窄不一，中心距离会把旁边更宽的控件算远、跳过紧邻的小控件。
    /// 找不到候选时可向下落到保存按钮。
    /// </summary>
    private void MoveDirection(int dx, int dy)
    {
        if (_formControls.Length == 0) return;

        if (!TryRect(_formControls[_formIndex], out var cr)) { MoveForm(dx != 0 ? dx : dy); return; }

        var curX = cr.X + cr.Width / 2;
        var curY = cr.Y + cr.Height / 2;
        var horizontal = dx != 0;
        var sign = horizontal ? dx : dy;
        var currentZone = _formZones.Length == _formControls.Length ? _formZones[_formIndex] : -1;

        var best = -1;
        var bestScore = double.MaxValue;
        var bestPrimary = double.MaxValue;

        for (var i = 0; i < _formControls.Length; i++)
        {
            if (i == _formIndex) continue;
            if (!TryRect(_formControls[i], out var r)) continue; // 折叠/未布局控件自动跳过

            var cx = r.X + r.Width / 2;
            var cy = r.Y + r.Height / 2;

            // 中心必须在移动方向前方：同排/同行的控件（中心几乎对齐）不算"前方"
            var centerDelta = horizontal ? (cx - curX) * sign : (cy - curY) * sign;
            if (centerDelta < 1) continue;

            // 从当前控件边缘到候选近边的推进距离（<=0 表示紧贴或轻微重叠）
            var edge = horizontal
                ? (sign > 0 ? r.X - (cr.X + cr.Width) : cr.X - (r.X + r.Width))
                : (sign > 0 ? r.Y - (cr.Y + cr.Height) : cr.Y - (r.Y + r.Height));

            // 侧向重叠量：>0 表示正对（有交叠带），<=0 表示错开，按错开间隙惩罚
            var crossOverlap = horizontal
                ? Math.Min(cr.Y + cr.Height, r.Y + r.Height) - Math.Max(cr.Y, r.Y)
                : Math.Min(cr.X + cr.Width, r.X + r.Width) - Math.Max(cr.X, r.X);
            var crossGap = crossOverlap > 0 ? 0 : -crossOverlap;

            // 分区屏障：同区候选优先（跨区加一个大惩罚，只有该方向没有同区控件时才会跨区）
            var zonePenalty = currentZone >= 0 && _formZones[i] != currentZone ? 600 : 0;

            var score = Math.Max(0, edge) + crossGap * 3 + zonePenalty;
            if (score < bestScore - 0.001 ||
                (Math.Abs(score - bestScore) <= 0.001 && centerDelta < bestPrimary))
            {
                bestScore = score;
                bestPrimary = centerDelta;
                best = i;
            }
        }

        if (best >= 0) { _formIndex = best; FocusForm(best); return; }

        // 找不到候选就停在原地（保存按钮不在导航序列里）
    }


    /// <summary>整行开关以外层卡片作为导航范围，避免右侧小开关被向下导航跳过。</summary>
    private FrameworkElement FormNavigationTarget(Control control) =>
        control is ComboBox source && _widgetChoices.TryGetValue(source, out var choice) ? choice.Button
        : ReferenceEquals(control, PerfSeparateProfilesToggle) ? PerfSeparateCard
        : ReferenceEquals(control, OptiFrameGenToggle) ? OptiFrameGenCard : control;

    private bool TryRect(Control c, out Windows.Foundation.Rect rect)
    {
        rect = default;
        var target = FormNavigationTarget(c);
        if (target.ActualWidth <= 0 || target.ActualHeight <= 0) return false;
        // 统一换到页面根坐标：吸顶导航胶囊在滚动区之外，只有同一个参照系才能和表单项比较上下关系
        var frame = Content as FrameworkElement ?? FormPanel;
        try
        {
            rect = target.TransformToVisual(frame)
                     .TransformBounds(new Windows.Foundation.Rect(0, 0, target.ActualWidth, target.ActualHeight));
            return true;
        }
        catch { return false; }
    }

    private TileSize SelectedSize()
    {
        if (SmallSizeRadio.IsChecked == true) return TileSize.Small;
        if (LargeSizeRadio.IsChecked == true) return TileSize.Large;
        return TileSize.Wide;
    }

    private void CheckSize(TileSize size)
    {
        SmallSizeRadio.IsChecked = size == TileSize.Small;
        WideSizeRadio.IsChecked = size == TileSize.Wide;
        LargeSizeRadio.IsChecked = size == TileSize.Large;
    }

    /// <summary>按配置回填监控悬浮条的位置 / 大小（旧配置无这些字段时走默认值）</summary>
    private void CheckMonitorSettings(MonitorPosition pos, double scale)
    {
        MonPosTopLeft.IsChecked = pos == MonitorPosition.TopLeft;
        MonPosTopCenter.IsChecked = pos == MonitorPosition.TopCenter;
        MonPosTopRight.IsChecked = pos == MonitorPosition.TopRight;
        MonPosBottomLeft.IsChecked = pos == MonitorPosition.BottomLeft;
        MonPosBottomCenter.IsChecked = pos == MonitorPosition.BottomCenter;
        MonPosBottomRight.IsChecked = pos == MonitorPosition.BottomRight;

        // 大小按百分比回填，按 10% 取整（旧配置的 0.75 / 1.0 / 1.3 会落到 80% / 100% / 130%）
        SetMonSizePercent((int)(Math.Round(scale * 10) * 10));
    }

    /// <summary>按配置回填监控条配色（组合色；旧配置无该字段时默认青彩）</summary>
    private void CheckMonitorColor(MonitorColorTheme color)
    {
        MonColorDefault.IsChecked = color == MonitorColorTheme.Default;
        MonColorNeon.IsChecked = color == MonitorColorTheme.Neon;
        MonColorIce.IsChecked = color == MonitorColorTheme.Ice;
        MonColorSunset.IsChecked = color == MonitorColorTheme.Sunset;
        MonColorAurora.IsChecked = color == MonitorColorTheme.Aurora;
        MonColorMono.IsChecked = color == MonitorColorTheme.Mono;
    }

    /// <summary>按配置回填"显示项目"胶囊（旧配置无该字段时默认全开）</summary>
    private void CheckMonitorMetrics(MonitorMetric metrics)
    {
        _fillingMonitorMetrics = true;
        try
        {
            for (var i = 0; i < _monOptBoxes.Length; i++)
            {
                var on = (metrics & MonOptMetrics[i]) != 0;
                _monOptBoxes[i].IsChecked = on;
                ApplySysChipVisual(_monOptBoxes[i], _monOptMarks[i], on); // 事件在 null→false 时不触发，显式兜底
            }
        }
        finally { _fillingMonitorMetrics = false; }
    }

    /// <summary>把"显示项目"胶囊勾选结果读成位掩码（0 = 一项都没勾）</summary>
    private MonitorMetric SelectedMonitorMetrics()
    {
        var mask = MonitorMetric.None;
        for (var i = 0; i < _monOptBoxes.Length; i++)
            if (_monOptBoxes[i].IsChecked == true) mask |= MonOptMetrics[i];
        return mask;
    }

    private MonitorPosition SelectedMonitorPos()
    {
        if (MonPosTopLeft.IsChecked == true) return MonitorPosition.TopLeft;
        if (MonPosTopRight.IsChecked == true) return MonitorPosition.TopRight;
        if (MonPosBottomLeft.IsChecked == true) return MonitorPosition.BottomLeft;
        if (MonPosBottomCenter.IsChecked == true) return MonitorPosition.BottomCenter;
        if (MonPosBottomRight.IsChecked == true) return MonitorPosition.BottomRight;
        return MonitorPosition.TopCenter;
    }

    private double SelectedMonitorScale() => _monSizePercent / 100.0;

    /// <summary>当前监控条大小百分比（70~200，10% 一档）</summary>
    private int _monSizePercent = 100;

    /// <summary>设置监控条大小百分比并刷新文字，超出范围时停在边界</summary>
    private void SetMonSizePercent(int percent)
    {
        _monSizePercent = Math.Clamp(percent, 70, 200);
        MonSizeValueText.Text = $"{_monSizePercent}%";
        // 到边界后禁用对应按钮，手柄焦点不会停在无效项上
        MonSizeMinus.IsEnabled = _monSizePercent > 70;
        MonSizePlus.IsEnabled = _monSizePercent < 200;
    }

    private MonitorColorTheme SelectedMonitorColor()
    {
        if (MonColorNeon.IsChecked == true) return MonitorColorTheme.Neon;
        if (MonColorIce.IsChecked == true) return MonitorColorTheme.Ice;
        if (MonColorSunset.IsChecked == true) return MonitorColorTheme.Sunset;
        if (MonColorAurora.IsChecked == true) return MonitorColorTheme.Aurora;
        if (MonColorMono.IsChecked == true) return MonitorColorTheme.Mono;
        return MonitorColorTheme.Default;
    }

    private PhotoSpeed SelectedSpeed()
    {
        if (SpeedSlowRadio.IsChecked == true) return PhotoSpeed.Slow;
        if (SpeedArtRadio.IsChecked == true) return PhotoSpeed.Art;
        return PhotoSpeed.Fast;
    }

    /// <summary>游戏存档：当前选中的保留份数</summary>
    private int SelectedBackupKeep()
    {
        if (Keep3Radio.IsChecked == true) return 3;
        if (Keep10Radio.IsChecked == true) return 10;
        return 5;
    }

    /// <summary>屏幕翻译：按 Tag 读取当前下拉选项对应的配置值</summary>
    private static string TranslateComboValue(ComboBox cb, string fallback) =>
        (cb.SelectedItem as ComboBoxItem)?.Tag as string ?? fallback;

    private string SelectedTranslateEngine() => TranslateComboValue(TranslateEngineCombo, "free");
    private string SelectedTranslateSource() => TranslateComboValue(TranslateSourceCombo, "auto");
    private string SelectedTranslateTarget() => TranslateComboValue(TranslateTargetCombo, "zh");

    /// <summary>屏幕翻译：按配置值反查下拉选项并选中（找不到=第一项）</summary>
    private static void SelectTranslateCombo(ComboBox cb, string? value)
    {
        var want = value ?? "";
        for (var i = 0; i < cb.Items.Count; i++)
        {
            if (cb.Items[i] is ComboBoxItem it
                && string.Equals(it.Tag as string ?? "", want, StringComparison.OrdinalIgnoreCase))
            {
                cb.SelectedIndex = i;
                return;
            }
        }
        cb.SelectedIndex = 0;
    }

    /// <summary>翻译引擎切到 Azure 时展开密钥/区域输入框；收起时从导航序列中移除</summary>
    private void OnTranslateEngineChanged(object sender, SelectionChangedEventArgs e) => UpdateTranslateAzureRow();

    private void UpdateTranslateAzureRow()
    {
        var azure = SelectedTranslateEngine() == "azure";
        TranslateAzurePanel.Visibility = azure ? Visibility.Visible : Visibility.Collapsed;
        TranslateEngineHelp.Text = azure
            ? "Azure 需要订阅密钥和区域。识别文本仅发送给 Azure。"
            : "免费接口使用有道、腾讯、必应或 MyMemory，可能同时请求两个提供商。";
        RebuildFormControls();
    }

    /// <summary>OptiScaler：当前选中的注入 DLL 名（null=自动，按 wiki 建议/默认 dxgi.dll）</summary>
    private string? SelectedOptiDll()
    {
        var v = OptiComboValue(OptiDllCombo);
        return v.Length == 0 ? null : v;
    }

    /// <summary>OptiScaler：当前选中的 Dx12Upscaler（写入 OptiScaler.ini）</summary>
    private string SelectedOptiUpscaler()
    {
        var v = OptiComboValue(OptiUpscalerCombo);
        return v.Length == 0 ? "auto" : v;
    }

    private void OnOptiFrameGenToggled(object sender, RoutedEventArgs e) => UpdateOptiFgRows();

    private void OnOptiUpscalerChanged(object sender, SelectionChangedEventArgs e) => UpdateOptiFsr4Row();

    /// <summary>
    /// 只有"画质提升"选到 FSR4 时才需要 FSR4 画质档（Fsr4Preset）→ 其余取值一律收起该子项，
    /// 避免无关选项占位；同时重建导航序列。
    /// </summary>
    private void UpdateOptiFsr4Row()
    {
        var show = OptiComboValue(OptiUpscalerCombo) == "fsr4";
        OptiFsr4Cell.Visibility = show
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;
        if (show) EnsureFsr4Versions();
        RebuildFormControls();
    }

    /// <summary>展开 FSR4 分组时确保"FSR4 具体版本"列表已拉取（同一变体只拉一次）；XMX 是固定版本，直接填本地项</summary>
    private void EnsureFsr4Versions()
    {
        var variant = OptiComboValue(OptiFsr4FilesCombo);
        if (variant == OptiScalerService.XmxVariant)
        {
            _suppressOptiTagEvent = true;
            FillOptiCombo(OptiFsr4VersionCombo,
                [(OptiScalerService.XmxTag, "FSR4 OR DLSS4")]);
            OptiFsr4VersionCombo.SelectedIndex = 0;
            _suppressOptiTagEvent = false;
            OptiFsr4VersionStatus.Text = "Intel Arc / XMX 专用模型，选中后自动下载（约 30MB）";
            OptiFsr4VersionCell.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            return;
        }
        if (variant is not ("int8" or "fp8")) variant = OptiScalerService.DefaultFsr4Variant;
        OptiFsr4VersionCell.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        if (_suppressFsr4FilesEvent || _fsr4LoadedVariant == variant) return;
        _ = ReloadFsr4VersionsAsync(variant);
    }

    /// <summary>
    /// 帧生成总闸关闭时输入/输出/倍数不生效 → 三格（小标题 + 下拉框）整体收起，
    /// 行高与间距一并归零，后面的"本地包"随之上移；同时重建导航序列，避免手柄光标走到已隐藏的控件上。
    /// </summary>
    private void UpdateOptiFgRows()
    {
        var vis = OptiFrameGenToggle.IsOn
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;
        OptiFgMultiplierCell.Visibility = vis;
        OptiFgInputCell.Visibility = vis;
        OptiFgOutputCell.Visibility = vis;
        RebuildFormControls();
    }

    /// <summary>接管系统屏幕键盘开关 → 保存全局设置并立即开始/停止监听</summary>
    private void OnKbTakeOverChanged(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (_syncingKbTakeOver) return;
        SettingsService.Update(s => s.TakeOverSystemKeyboard = KbTakeOverToggle.IsOn);
        SystemKeyboardWatcher.Apply(KbTakeOverToggle.IsOn);
    }

    private void ActivateForm()
    {
        if (_formControls.Length == 0) return;
        switch (_formControls[_formIndex])
        {
            case TextBox tb:
                BeginTextEditing();           // B 只退出输入，不退出页面
                FocusRing.FocusWithRing(tb);  // 弹出输入法后可物理键盘输入
                // 手柄 A 也要能叫出屏幕键盘（已经开着就不再切换，避免一按就关）
                if (!OnScreenKeyboard.IsVisible) OnScreenKeyboard.Toggle(dockRight: true, qwerty: true, KeyboardMode.Full);
                break;
            case ComboBox cb when _widgetChoices.ContainsKey(cb):
                OpenWidgetChoice(cb);
                break;
            // 手柄映射：输出类型三选一（键盘/鼠标/手柄）——需先于通用 RadioButton 分支
            case RadioButton rb0 when ReferenceEquals(rb0, GamepadMapKeyRadio)
                || ReferenceEquals(rb0, GamepadMapMouseRadio)
                || ReferenceEquals(rb0, GamepadMapPadRadio):
                var wasChecked = rb0.IsChecked;
                ApplyGamepadMapKind(rb0);
                if (wasChecked != rb0.IsChecked && SettingsService.Current.UiSoundEnabled)
                    UiSound.Play(UiSoundKind.Select);
                break;
            // 手柄映射：手柄图上的按键热区（A 键即选中该键并展开其编辑面板）
            case Button btn0 when _mapZones.Any(z => ReferenceEquals(z.Hit, btn0)):
                SelectGamepadMapSource(_mapZones.First(z => ReferenceEquals(z.Hit, btn0)).Button);
                break;
            // 窄窗口等价列表：点行 = 选中该手柄键
            case RadioButton radio when _widgetInlineChoices.ContainsKey(radio):
                CommitInlineWidgetChoice(radio);
                break;
            case RadioButton rb:
                if (rb.IsChecked != true)
                {
                    rb.IsChecked = true;
                    if (rb.IsChecked == true && SettingsService.Current.UiSoundEnabled)
                        UiSound.Play(UiSoundKind.Select);
                }
                break;
            // 系统小组件：显示项目胶囊（A = 勾选/取消勾选）
            case ToggleButton tb:
                var wasToggled = tb.IsChecked;
                tb.IsChecked = !(tb.IsChecked ?? false);
                if (wasToggled != tb.IsChecked && SettingsService.Current.UiSoundEnabled)
                    UiSound.Play(UiSoundKind.Select);
                break;
            case ToggleSwitch ts:
                var wasOn = ts.IsOn;
                ts.IsOn = !ts.IsOn;
                if (wasOn != ts.IsOn && SettingsService.Current.UiSoundEnabled)
                    UiSound.Play(UiSoundKind.Select);
                break;
            case Button btn when ReferenceEquals(btn, BrowseButton):
                // 按当前类型进入对应浏览：文件夹→选目录，其余→选 exe
                EnterBrowse(FolderRadio.IsChecked == true ? BrowseMode.Folder : BrowseMode.Program);
                break;
            case Button btn when ReferenceEquals(btn, IconButton):
                EnterBrowse(BrowseMode.Icon);
                break;
            case Button btn when ReferenceEquals(btn, CoverButton):
                EnterBrowse(BrowseMode.Cover);
                break;
            case Button btn when ReferenceEquals(btn, CoverClearButton):
                ClearCover();
                break;
            case Button btn when ReferenceEquals(btn, PhotoFolderButton):
                // 图片组：进入文件夹浏览，结果写入 _pendingPhotoFolder（不改 TargetBox/类型）
                _pickingPhotoFolder = true;
                EnterBrowse(BrowseMode.Folder);
                break;
            case Button btn when ReferenceEquals(btn, MappingCaptureButton):
                StartMappingCapture();
                break;
            // 映射小组件：捕获键位旁边的"显示键盘"→ 打开屏幕键盘
            case Button btn when ReferenceEquals(btn, MappingKeyboardButton):
                OnScreenKeyboard.ShowLast();
                break;
            // 手柄映射：捕获/切换选中键的输出目标
            case Button btn when ReferenceEquals(btn, GamepadMapCaptureButton):
                DoGamepadMapCapture();
                break;
            // 手柄映射："显示键盘"→ 打开屏幕键盘
            case Button btn when ReferenceEquals(btn, GamepadMapKeyboardButton):
                OnScreenKeyboard.ShowLast();
                break;
            // 手柄映射：删除选中键的映射
            case Button btn when ReferenceEquals(btn, GamepadMapDeleteButton):
                DoGamepadMapDelete();
                break;
            case Button btn when ReferenceEquals(btn, OpenTrainerFolderButton):
                // 修改器：A 键打开已下载修改器目录
                TrainerService.OpenTrainersFolder();
                break;
            // OptiScaler：打开本地包文件夹 / 一键还原 / 打开数据目录
            case Button btn when ReferenceEquals(btn, OptiLocalFolderButton):
                OptiScalerService.OpenLocalFolder();
                break;
            case Button btn when ReferenceEquals(btn, OptiRestoreButton):
                RestoreSelectedOptiBackup();
                break;
            case Button btn when ReferenceEquals(btn, OptiOpenFolderButton):
                OptiScalerService.OpenFolder();
                break;
            // 文件传输：选择发送目录 / 接收目录
            case Button btn when ReferenceEquals(btn, FtSendFolderButton):
                _pickingFtSendFolder = true;
                EnterBrowse(BrowseMode.Folder);
                break;
            case Button btn when ReferenceEquals(btn, FtRecvFolderButton):
                _pickingFtRecvFolder = true;
                EnterBrowse(BrowseMode.Folder);
                break;
            case Button btn when ReferenceEquals(btn, PerfRtssBrowseButton):
                OnPerfRtssBrowseClick(btn, new RoutedEventArgs());
                break;
            // 小黄鸭：选择程序 / 恢复自动检测
            case Button btn when ReferenceEquals(btn, LosslessBrowseButton):
                _pickingLosslessPath = true;
                EnterBrowse(BrowseMode.Program);
                break;
            case Button btn when ReferenceEquals(btn, LosslessClearButton):
                _pendingLosslessPath = "";
                LosslessPathText.Text = "自动检测（Steam 库）";
                break;
            // 磁贴抽屉：上一个 / 下一个 / 新增 / 删除
            case Button btn when ReferenceEquals(btn, DrawerPrevButton):
                MoveDrawerCursor(-1);
                break;
            case Button btn when ReferenceEquals(btn, DrawerNextButton):
                MoveDrawerCursor(1);
                break;
            case Button btn when ReferenceEquals(btn, DrawerAddButton):
                OnDrawerAddClick(btn, new RoutedEventArgs());
                break;
            case Button btn when ReferenceEquals(btn, DrawerDeleteButton):
                OnDrawerDeleteClick(btn, new RoutedEventArgs());
                break;
            case Button btn when ReferenceEquals(btn, BackupFolderButton):
                // 游戏存档：进入文件夹浏览，结果写入 _pendingBackupFolder（不改 TargetBox/类型）
                _pickingBackupFolder = true;
                EnterBrowse(BrowseMode.Folder);
                break;
            case Button btn when ReferenceEquals(btn, OpenBackupFolderButton):
                // 游戏存档：A 键打开当前备份目标目录
                OpenBackupFolder();
                break;
            // 小猫咪：重新拉取订阅节点并测速
            case Button btn when ReferenceEquals(btn, ProxyNodeRefreshButton):
                _ = LoadProxyNodesAsync();
                break;
            case Button btn when ReferenceEquals(btn, OptiCaptureUpdateButton):
                OnOptiCaptureUpdateClick(btn, new RoutedEventArgs());
                break;
            // 小猫咪：检查并更新内核版本
            case Button btn when ReferenceEquals(btn, ProxyCoreUpdateButton):
                OnProxyCoreUpdateClick(btn, new RoutedEventArgs());
                break;
            case Button btn when ReferenceEquals(btn, CloudSettingsButton):
                // 游戏存档：A 键跳到 设置 → 云端备份 配置 天翼云
                App.Main?.NavigateSettings(typeof(CloudPage));
                break;
            // 性能监控：悬浮条大小 −/+ 各调一档
            case Button btn when ReferenceEquals(btn, MonSizeMinus):
                SetMonSizePercent(_monSizePercent - 10);
                break;
            case Button btn when ReferenceEquals(btn, MonSizePlus):
                SetMonSizePercent(_monSizePercent + 10);
                break;
            case Button btn when ReferenceEquals(btn, SaveButton):
                _ = SaveAsync();
                break;
        }
    }

    private void FocusForm(int i)
    {
        if (i < 0 || i >= _formControls.Length) return;
        var c = _formControls[i];
        // 任何光标移动都结束文本编辑态
        _editingText = false;
        if (c is TextBox focusBox)
        {
            _glow?.Hide();
            HighlightTextBox(focusBox);
        }
        else
        {
            HighlightTextBox(null);
            _glow?.Show(FormNavigationTarget(c), 8);
        }
        // 手柄图热区（Button）的"光标"用热区自身描边表达：默认焦点视觉在 BorderThickness=0 的
        // 透明按钮上看不见，必须显式画一圈白框
        UpdateZoneCursor(_mapZones.FirstOrDefault(z => ReferenceEquals(z.Hit, c))?.Hit);
        UpdateSysChipCursor(c is ToggleButton tb && !(c is RadioButton) ? tb : null);
        UpdateLosslessCheckCursor(c as CheckBox);
        // 先清掉上一项的系统焦点框：页面用自绘光标/选框，残留的焦点框不会跟着光标走
        FocusRing.HideCurrent(XamlRoot);
        // 自绘光标控件先把实际焦点移到页面，避免下拉框模板仍处于 Focused，
        // 导致电源参数卡片与上一项/下一项下拉框同时亮框。
        if (c is ToggleButton or ToggleSwitch or ComboBox)
        {
            IsTabStop = true;
            UseSystemFocusVisuals = false;
            Focus(FocusState.Programmatic);
        }
        UpdateToggleCursor(c as ToggleSwitch);
        UpdateComboCursor(c as ComboBox);
        if (c is RadioButton rb)
        {
            // 单选按钮：移动只移动光标（高亮），不聚焦——WinUI 键盘聚焦会自动勾选，
            // 导致"移动即变更"；按 A 才真正切换选中。
            // 注意：RadioButton 继承自 ToggleButton，必须先判断 RadioButton，否则会被当成胶囊处理
            UpdateRadioCursor(rb);
            UpdateToggleCursor(null);
            UpdateComboCursor(null);
            EnsureVisible(c);
            return;
        }
        if (c is CheckBox cbx)
        {
            // 复选框（CheckBox 继承 ToggleButton，须先于胶囊分支判断）：
            // 只画白色描边光标，按 A 才切换，避免 XAML 焦点机制干扰
            UpdateRadioCursor(null);
            UpdateToggleCursor(null);
            UpdateComboCursor(null);
            EnsureVisible(cbx);
            return;
        }
        if (c is ToggleButton chip)
        {
            // 胶囊：只移动光标高亮，不聚焦——与单选按钮同理，避免 XAML 焦点机制干扰 A 键的勾选/取消
            UpdateRadioCursor(null);
            UpdateToggleCursor(null);
            UpdateComboCursor(null);
            EnsureVisible(chip);
            return;
        }
        if (c is ToggleSwitch ts)
        {
            // 开关同理：移动只高亮，按 A 才切换
            UpdateRadioCursor(null);
            UpdateToggleCursor(ts);
            UpdateComboCursor(null);
            EnsureVisible(c);
            return;
        }
        if (c is ComboBox combo)
        {
            // 下拉框同理：不聚焦（否则键盘上下键会直接改选中项），只高亮，按 A 才展开
            UpdateRadioCursor(null);
            UpdateToggleCursor(null);
            UpdateComboCursor(combo);
            EnsureVisible(c);
            return;
        }
        UpdateRadioCursor(null);
        UpdateToggleCursor(null);
        UpdateComboCursor(null);
        FocusRing.FocusWithRing(c);
        EnsureVisible(c); // 窄窗口下焦点控件自动滚入可视区
    }

    /// <summary>高亮光标所在单选按钮（白色 0xCC 描边，与全局卡片式样式一致）。
    /// 非光标控件清除本地 BorderBrush，让样式自带的默认描边生效（不能用 Transparent 硬覆盖）</summary>
    private void UpdateRadioCursor(RadioButton? cursor)
    {
        foreach (var ctl in _formControls)
        {
            if (ctl is not RadioButton r) continue;
            if (ReferenceEquals(r, cursor)) r.BorderBrush = CursorBrush;
            else r.ClearValue(RadioButton.BorderBrushProperty);
        }
    }

    /// <summary>高亮光标所在开关（描边）；自绘开关没有边框，改用外层卡片描边</summary>
    private void UpdateToggleCursor(ToggleSwitch? cursor)
    {
        UpdateCard(PerfSeparateCard, ReferenceEquals(cursor, PerfSeparateProfilesToggle));
        UpdateCard(OptiFrameGenCard, ReferenceEquals(cursor, OptiFrameGenToggle));
        foreach (var ctl in _formControls)
        {
            if (ctl is not ToggleSwitch t) continue;
            if (ReferenceEquals(t, cursor) && ReferenceEquals(FormNavigationTarget(t), t)) t.BorderBrush = CursorBrush;
            else t.ClearValue(ToggleSwitch.BorderBrushProperty);
        }

        void UpdateCard(Border card, bool selected)
        {
            card.BorderBrush = selected ? CursorBrush : _perfSeparateCardBorder;
            card.BorderThickness = new Thickness(selected ? 2 : 1);
        }
    }

    /// <summary>高亮光标所在的优化复选框（白色描边卡片；非光标项恢复样式自带描边）</summary>
    private void UpdateLosslessCheckCursor(CheckBox? cursor)
    {
        foreach (var ctl in _formControls)
        {
            if (ctl is not CheckBox c) continue;
            if (ReferenceEquals(c, cursor)) c.BorderBrush = CursorBrush;
            else c.ClearValue(CheckBox.BorderBrushProperty);
        }
    }

    /// <summary>高亮光标所在下拉框（描边，与单选/开关的光标语义一致）</summary>
    private void UpdateComboCursor(ComboBox? cursor)
    {
        foreach (var (source, choice) in _widgetChoices)
        {
            if (ReferenceEquals(source, cursor)) choice.Button.BorderBrush = CursorBrush;
            else choice.Button.ClearValue(Control.BorderBrushProperty);
        }
    }

    /// <summary>高亮光标所在的"显示项目"胶囊（系统 / 性能监控），白色描边走 CursorRing，与选中态/焦点态互不覆盖</summary>
    private void UpdateSysChipCursor(ToggleButton? cursor)
    {
        foreach (var b in _sysOptBoxes)
        {
            if (ReferenceEquals(b, cursor)) b.BorderBrush = CursorBrush;
            else b.ClearValue(ToggleButton.BorderBrushProperty);
        }
        foreach (var b in _monOptBoxes)
        {
            if (ReferenceEquals(b, cursor)) b.BorderBrush = CursorBrush;
            else b.ClearValue(ToggleButton.BorderBrushProperty);
        }
        foreach (var b in _perfOptBoxes)
        {
            if (ReferenceEquals(b, cursor)) b.BorderBrush = CursorBrush;
            else b.ClearValue(ToggleButton.BorderBrushProperty);
        }
    }

    /// <summary>高亮光标所在的手柄图热区（白框），其余热区收起描边</summary>
    private void UpdateZoneCursor(Button? cursor)
    {
        foreach (var z in _mapZones)
        {
            var on = ReferenceEquals(z.Hit, cursor);
            z.Hit.BorderBrush = on ? CursorBrush : null;
            z.Hit.BorderThickness = new Thickness(on ? 2 : 0);
        }
    }

    /// <summary>把控件滚动到可视区，并保留上下文：上方留 44px 余量（保证分组标题/说明不在视野外），
    /// 下方留 8px；光标在首个控件时整页滚回顶部、在页脚保存按钮时滚到底（与外观页同款行为），
    /// 目标偏移钳在可滚动范围并关闭滚动动画——方向键连发时不会丢滚动请求。</summary>
    private void EnsureVisible(Control c)
    {
        try
        {
            // 首个/末个控件：直接滚到顶/底，避免"往下走了再往上回不到上方"
            if (_formIndex == 0) { FormScroll.ChangeView(null, 0, null, true); return; }
            SelectionGlow.ScrollIntoView(FormScroll, FormNavigationTarget(c), topMargin: 44);
        }
        catch { }
    }

    /// <summary>顶栏返回：挑选中先退出挑选，否则放弃本次编辑回到主页（与 B 键一致）</summary>
    private void OnPageBackClick(object sender, RoutedEventArgs e)
    {
        if (_browsing) ExitBrowse();
        else Cancel();
    }

    private void Cancel()
    {
        // 直接放弃本次编辑（不再弹"放弃修改 / 继续编辑"确认）
        _dirty = false;
        // 图标文件按目标路径哈希命名，可能被多个快捷项共用，取消时不删除（孤立文件无害）
        if (App.Main is { } main) main.PendingDrawerInsert = null;   // 放弃本次新建：连带放弃"放进抽屉"的一次性请求
        if (_dockAdd) App.Main?.ReturnToDock(this);
        else App.Main?.ShowMainPage();
    }

    // ---- 磁贴抽屉：抽屉列表的切换 / 改名 / 增删（内容在主页放入）----

    /// <summary>把当前抽屉的名称与状态写进抽屉行（切换/增删后调用）</summary>
    private void RefreshDrawerRow()
    {
        if (_pendingDrawers.Count == 0)
        {
            _drawerCursor = 0;
            DrawerNameBox.Text = "";
            DrawerStatusText.Text = "暂无抽屉，点「新增抽屉」新建";
            return;
        }
        _drawerCursor = Math.Clamp(_drawerCursor, 0, _pendingDrawers.Count - 1);
        var page = _pendingDrawers[_drawerCursor];
        DrawerNameBox.Text = page.Name;
        DrawerStatusText.Text = $"第 {_drawerCursor + 1} / {_pendingDrawers.Count} 个 · 已放 {page.Items.Count} 个磁贴";
    }

    private void OnDrawerNameChanged(object sender, TextChangedEventArgs e)
    {
        if (_drawerCursor < 0 || _drawerCursor >= _pendingDrawers.Count) return;
        _pendingDrawers[_drawerCursor].Name = DrawerNameBox.Text;
    }

    private void OnDrawerPrevClick(object sender, RoutedEventArgs e) => MoveDrawerCursor(-1);
    private void OnDrawerNextClick(object sender, RoutedEventArgs e) => MoveDrawerCursor(1);

    private void MoveDrawerCursor(int delta)
    {
        if (_pendingDrawers.Count == 0) return;
        _drawerCursor = (_drawerCursor + delta + _pendingDrawers.Count) % _pendingDrawers.Count;
        RefreshDrawerRow();
    }

    private void OnDrawerAddClick(object sender, RoutedEventArgs e)
    {
        _pendingDrawers.Add(new DrawerPage { Name = DrawerService.NextName(_pendingDrawers), Items = [] });
        _drawerCursor = _pendingDrawers.Count - 1;
        RefreshDrawerRow();
    }

    private void OnDrawerDeleteClick(object sender, RoutedEventArgs e)
    {
        // 至少保留一个抽屉：全删光会让组件没有可显示的内容
        if (_pendingDrawers.Count <= 1) { DrawerStatusText.Text = "至少保留一个抽屉"; return; }
        _pendingDrawers.RemoveAt(_drawerCursor);
        if (_drawerCursor >= _pendingDrawers.Count) _drawerCursor = _pendingDrawers.Count - 1;
        RefreshDrawerRow();
    }

    private async Task SaveAsync()
    {
        // 手柄映射小组件的标题走与大小/颜色并排的"组件标题"框，其余走顶部名称框
        var name = (_isWidget && _editing?.WidgetKind == WidgetKind.GamepadMap
            ? WidgetTitleBox.Text : NameBox.Text).Trim();
        var target = TargetBox.Text.Trim();
        // 映射小组件、手柄映射小组件标题可与按键无关且可留空（留空即显示按键名/"手柄映射"），不作必填校验
        var nameRequired = !(_isWidget && _editing?.WidgetKind is WidgetKind.Mapping or WidgetKind.GamepadMap);
        if ((nameRequired && string.IsNullOrWhiteSpace(name))
            || (!_isGroup && !_isWidget && string.IsNullOrWhiteSpace(target)))
        {
            PageTitle.Text = _isGroup ? "名称不能为空"
                : _isWidget ? "名称不能为空" : "名称和路径不能为空";
            return;
        }

        var kind = _isGroup ? LaunchKind.Group
            : _isWidget ? LaunchKind.Widget
            : UrlRadio.IsChecked == true ? LaunchKind.Url
            : FolderRadio.IsChecked == true ? LaunchKind.Folder
            : LaunchKind.App;
        var items = ConfigService.Load();

        if (_editing != null)
        {
            // 定位原项（按 Target + 名称，组只匹配组）；抽屉内层磁贴不在顶层列表，
            // 必须连同抽屉一起找，否则会报"未找到原快捷项"而改不动抽屉里的磁贴
            var it = DrawerService.FindAnywhere(items, x => x.Target == _origTarget && x.Name == _origName)
                  ?? DrawerService.FindAnywhere(items, x => x.Target == _origTarget && (!_isGroup || x.Kind == LaunchKind.Group));
            if (it is null) { PageTitle.Text = "未找到原快捷项"; return; }

            it.Name = name;
            // 小组件：音乐改名称与颜色；设置改名称、大小与颜色；图片组改名称、大小、文件夹与轮播设置（无颜色）
            if (_isWidget)
            {
                if (it.WidgetKind == WidgetKind.Photos)
                {
                    it.Size = SelectedSize();
                    it.SlideshowSpeed = SelectedSpeed();
                    it.PhotoAnimation = true;
                    if (_pendingPhotoFolder != null)
                    {
                        it.WidgetFolder = _pendingPhotoFolder;
                        SlideshowService.Rescan(it.WidgetFolder,
                            SlideshowService.IntervalOf(it.SlideshowSpeed)); // 换文件夹后立即重扫
                    }
                }
                else if (it.WidgetKind is WidgetKind.Settings or WidgetKind.Power)
                {
                    // 设置 / 电源：常驻磁贴，可改名称、大小与颜色（不可删除）
                    it.Size = SelectedSize();
                    it.TileColor = SelectedColor();
                }
                else if (it.WidgetKind == WidgetKind.Weather)
                {
                    // 天气：改名称、大小与颜色（数据由服务刷新，无其他配置）
                    it.Size = SelectedSize();
                    it.TileColor = SelectedColor();
                }
                else if (it.WidgetKind == WidgetKind.Monitor)
                {
                    // 性能监控：改名称、大小、颜色，以及悬浮条位置 / 大小 / 配色
                    it.Size = SelectedSize();
                    it.TileColor = SelectedColor();
                    it.MonitorPos = SelectedMonitorPos();
                    it.MonitorScale = SelectedMonitorScale();
                    it.MonitorColor = SelectedMonitorColor();
                    it.MonitorAlwaysOn = MonAlwaysOnToggle.IsOn;
                    var mm = SelectedMonitorMetrics();
                    it.MonitorMetrics = mm == MonitorMetric.None ? MonitorMetric.All : mm;
                }
                else if (it.WidgetKind == WidgetKind.FileTransfer)
                {
                    // 文件传输：改名称、大小、颜色，以及可发送目录 / 接收目录（空=系统下载文件夹）
                    it.Size = SelectedSize();
                    it.TileColor = SelectedColor();
                    if (_pendingFtSendFolder != null)
                        it.FileTransferSendFolder = _pendingFtSendFolder.Length == 0 ? null : _pendingFtSendFolder;
                    if (_pendingFtRecvFolder != null)
                        it.FileTransferRecvFolder = _pendingFtRecvFolder.Length == 0 ? null : _pendingFtRecvFolder;
                }
                else if (it.WidgetKind == WidgetKind.Keyboard)
                {
                    // 屏幕键盘：改大小、颜色、输入方式、贴边方向与字母排列（键盘打开时立即生效）
                    it.Size = SelectedSize();
                    it.TileColor = SelectedColor();
                    it.KeyboardMode = KbmNine.IsChecked == true ? 1 : KbmWubi.IsChecked == true ? 2 : 0;
                    it.KeyboardDockRight = KbDockRight.IsChecked == true;
                    it.KeyboardQwerty = KbOrderQwerty.IsChecked == true;
                    OnScreenKeyboard.ApplyDock(it.KeyboardDockRight);
                    OnScreenKeyboard.ApplyLayout(it.KeyboardQwerty);
                    OnScreenKeyboard.ApplyMode((KeyboardMode)it.KeyboardMode);
                }
                else if (it.WidgetKind == WidgetKind.LosslessScaling)
                {
                    // 小黄鸭：改大小、颜色、程序路径与要应用的配置
                    it.Size = SelectedSize();
                    it.TileColor = SelectedColor();
                    it.LosslessPath = string.IsNullOrWhiteSpace(_pendingLosslessPath) ? null : _pendingLosslessPath.Trim();
                    it.FrameGenEngine = SelectedFrameGenEngine();
                    it.OptiCaptureFrameGeneration = OptiCaptureProfile.NormalizeFrameGeneration(ComboTag(OptiCaptureFrameGenCombo, "xefg"));
                    it.OptiCaptureUpscaler = OptiCaptureProfile.NormalizeUpscaler(ComboTag(OptiCaptureUpscalerCombo, "ffx"));
                    SaveOptiCaptureOptions(it);
                    var profile = CurrentLosslessProfile();
                    it.LosslessProfile = string.IsNullOrWhiteSpace(profile) ? null : profile;
                    it.LosslessOptimize = LosslessOptimizeSwitch.IsOn;
                    it.LosslessOptQueue = LosslessOptQueue.IsChecked == true;
                    it.LosslessOptFrameLatency = LosslessOptFrameLatency.IsChecked == true;
                    it.LosslessOptWgc = LosslessOptWgc.IsChecked == true;
                    it.LosslessOptGsync = LosslessOptGsync.IsChecked == true;
                    it.LosslessOptFlowScale = LosslessOptFlowScale.IsChecked == true;
                    it.LosslessOptHideFps = LosslessOptHideFps.IsChecked == true;
                    LosslessScalingService.InvalidateCache(); // 路径变化后让磁贴状态立即重新检测
                }
                else if (it.WidgetKind == WidgetKind.DownloadMode)
                {
                    // 下载模式：只改名称、大小与颜色（下载时长与完成动作在磁贴 A 进入时选择）
                    it.Size = SelectedSize();
                    it.TileColor = SelectedColor();
                }
                else if (it.WidgetKind == WidgetKind.Clash)
                {
                    // 小猫咪：改大小、颜色与订阅链接 / 代理模式 / 本地代理端口 / 指定节点；名称固定为 "Clash"
                    it.Name = "Clash";
                    it.Size = SelectedSize();
                    it.TileColor = SelectedColor();
                    it.ProxySubscription = ProxySubscriptionBox.Text.Trim();
                    var port = int.TryParse(ProxyPortBox.Text.Trim(), out var p) && p is >= 1 and <= 65535 ? p : 7897;
                    it.ProxyPort = port;
                    it.ProxyMode = ProxyGlobalRadio.IsChecked == true ? "global" : "rule";
                    it.ProxySelected = (ProxyNodeCombo.SelectedItem as ProxyNodeOption)?.Value ?? "";
                    // 内核可能正在跑：立即把新的模式与选中节点生效（没跑则等下次连接时重建配置）
                    _ = ProxyService.ApplyAsync(it);
                }
                else if (it.WidgetKind == WidgetKind.ScreenTranslate)
                {
                    // 屏幕翻译：改大小、颜色与翻译引擎 / Azure 密钥与区域 / 源语言 / 目标语言
                    it.Size = SelectedSize();
                    it.TileColor = SelectedColor();
                    it.TranslateEngine = SelectedTranslateEngine();
                    var key = TranslateKeyBox.Text.Trim();
                    it.TranslateApiKey = key.Length > 0 ? key : null;
                    var region = TranslateRegionBox.Text.Trim();
                    it.TranslateRegion = region.Length > 0 ? region : null;
                    it.TranslateSource = SelectedTranslateSource();
                    it.TranslateTarget = SelectedTranslateTarget();
                    // 正在翻译时用新设置对已锁定窗口重译，改语言/引擎立即生效
                    if (ScreenTranslateService.IsRunning) ScreenTranslateService.Start(it);
                }
                else if (it.WidgetKind == WidgetKind.Wallpaper)
                {
                    // 壁纸：名称固定「壁纸」、固定大磁贴；改来源 / 关键词 / Key / 轮番速度 / 个性喜好
                    it.Name = "壁纸";
                    it.Size = TileSize.Large;
                    ApplyWallpaperFormTo(it);
                    it.WallpaperLiked = [.. _wallpaperLiked];
                    it.WallpaperBlocked = [.. _wallpaperBlocked];
                    WallpaperService.Register(it); // 立即按新来源与速度重建轮播池
                }
                else if (it.WidgetKind == WidgetKind.Mapping)
                {
                    // 映射：改标题、大小、颜色与映射按键（手柄键或键盘键二选一）；
                    // 标题与按键无关联——标题留空时磁贴改为显示按键名（it.Name 已由通用逻辑写入）
                    it.Size = SelectedSize();
                    it.TileColor = SelectedColor();
                    it.MappingPad = (GamepadButtons)_pendingPad;
                    it.MappingKey = _pendingKey;
                    it.MappingMods = _pendingMods;
                }
                else if (it.WidgetKind == WidgetKind.Trainer)
                {
                    // 修改器：改名称、大小与颜色（取哪个修改器由当前游戏进程决定，无其他配置）
                    it.Size = SelectedSize();
                    it.TileColor = SelectedColor();
                }
                else if (it.WidgetKind == WidgetKind.GamepadMap)
                {
                    // 手柄映射：改名称、大小、颜色与映射列表（源手柄键 → 键盘/鼠标/手柄输出）
                    it.Size = SelectedSize();
                    it.TileColor = SelectedColor();
                    // 只保存已设好目标的条目（选中过按键但没设目标的不写入）
                    it.GamepadMappings = (_pendingGamepadMappings ?? [])
                        .Where(HasTarget).Select(m => m.Clone()).ToList();
                    // 若该磁贴的映射正开启，刷新登记引用使编辑立即生效（开关状态保持不变）
                    GamepadRemapService.Refresh(it);
                }
                else if (it.WidgetKind == WidgetKind.Backup)
                {
                    // 游戏存档：改名称、大小、颜色、备份方式与保留份数；云端直传不使用本地备份文件夹
                    it.Size = SelectedSize();
                    it.TileColor = SelectedColor();
                    it.BackupMode = BackupCloudRadio.IsChecked == true ? BackupMode.Cloud : BackupMode.Local;
                    if (it.BackupMode == BackupMode.Local)
                    {
                        if (_pendingBackupFolder != null)
                            it.BackupFolder = _pendingBackupFolder.Length == 0 ? null : _pendingBackupFolder;
                    }
                    else
                    {
                        it.BackupFolder = null;
                    }
                    it.BackupKeep = SelectedBackupKeep();
                }
                else if (it.WidgetKind == WidgetKind.OptiScaler)
                {
                    // OptiScaler：改名称、大小、颜色、注入 DLL 名、版本与 ini 关键项（空=自动/最新版）
                    it.Size = SelectedSize();
                    it.TileColor = SelectedColor();
                    it.OptiDllName = SelectedOptiDll();
                    it.OptiChannel = OptiComboValue(OptiVersionCombo);
                    // 本地包不联网，不存在"具体版本"
                    it.OptiVersionTag = it.OptiChannel == "local" ? "" : OptiComboValue(OptiVersionTagCombo);
                    it.OptiDx12Upscaler = SelectedOptiUpscaler();
                    it.OptiFrameGen = OptiFrameGenToggle.IsOn;
                    it.OptiFgInput = OptiComboValue(OptiFgInputCombo);
                    it.OptiFgOutput = OptiComboValue(OptiFgOutputCombo);
                    it.OptiFgMultiplier = OptiComboValue(OptiFgMultiplierCombo);
                    it.OptiFsr4Preset = OptiComboValue(OptiFsr4PresetCombo);
                    var fsr4Files = OptiComboValue(OptiFsr4FilesCombo);
                    it.OptiFsr4Files = fsr4Files is "fp8" or OptiScalerService.XmxVariant
                        ? fsr4Files : OptiScalerService.DefaultFsr4Variant;
                    // XMX 版本固定，不读下拉框
                    it.OptiFsr4VersionTag = it.OptiFsr4Files == OptiScalerService.XmxVariant
                        ? OptiScalerService.XmxTag : OptiComboValue(OptiFsr4VersionCombo);
                }
                else if (it.WidgetKind == WidgetKind.RecycleBin)
                {
                    // 回收站：改名称、大小与颜色（A 打开回收站、Y 清空，无其他配置）
                    it.Size = SelectedSize();
                    it.TileColor = SelectedColor();
                }
                else if (it.WidgetKind == WidgetKind.Foreground)
                {
                    // 前台应用监测：改大小与颜色（磁贴内容为"当前前台应用"，A 冻结/解冻、Y 结束，无其他配置）
                    it.Size = SelectedSize();
                    it.TileColor = SelectedColor();
                }
                else if (it.WidgetKind == WidgetKind.System)
                {
                    // 系统：大小固定"长"；可改颜色与"显示的项目"（勾选的才参与右摇杆切换）
                    var mask = SelectedSystemMask();
                    if (mask == 0)
                    {
                        PageTitle.Text = "系统小组件至少要勾选一个项目";
                        return;
                    }
                    it.Size = TileSize.Wide;
                    it.TileColor = SelectedColor();
                    it.SystemOptionMask = mask;
                    // 当前停留的项被去掉了：回落到第一个勾选项，避免磁贴停在不可切换的项上
                    it.SystemOption = SystemPanelService.NormalizeOption(mask, it.SystemOption);
                }
                else if (it.WidgetKind == WidgetKind.Performance)
                {
                    var backend = ComboTag(PerfFrameLimitBackendCombo, "Vendor");
                    var directory = (_pendingRtssDirectory ?? PerfRtssDirectoryBox.Text).Trim();
                    if (backend == "RTSS"
                        && (string.IsNullOrWhiteSpace(directory)
                            || !Directory.Exists(directory)
                            || !File.Exists(Path.Combine(directory, "RTSS.exe"))
                            || !File.Exists(Path.Combine(directory, "RTSSHooks64.dll"))))
                    {
                        PageTitle.Text = "RTSS 目录必须包含 RTSS.exe 和 RTSSHooks64.dll";
                        return;
                    }
                    var result = await Task.Run(() => FrameLimitService.Configure(backend, directory));
                    if (!result.Ok)
                    {
                        PageTitle.Text = result.Message;
                        return;
                    }
                    PowerProfileService.SetSeparateProfiles(PerfSeparateProfilesToggle.IsOn);

                    // 性能控制：大小固定"大"（2×2）；改颜色与快捷项开关（电源模式 / 全局锁帧）
                    it.Size = TileSize.Large;
                    it.TileColor = SelectedColor();
                    it.PerformancePowerMode = PerfOptPowerMode.IsChecked == true;
                    it.PerformanceFrameLimit = PerfOptFrameLimit.IsChecked == true;
                    it.PerformancePowerLimit = PerfOptPowerLimit.IsChecked == true;
                    it.PerformanceCpuFrequency = PerfOptCpuFrequency.IsChecked == true;
                    it.PerformanceCpuBoost = PerfOptCpuBoost.IsChecked == true;
                }
                else if (it.WidgetKind == WidgetKind.Drawer)
                {
                    // 磁贴抽屉：改颜色（抽屉药丸的强调色）与抽屉列表（名称/增删）；
                    // 大小固定"长"尺寸，抽屉里的磁贴在主页放入（此处不改）
                    if (_pendingDrawers.Any(d => string.IsNullOrWhiteSpace(d.Name)))
                    {
                        PageTitle.Text = "抽屉名称不能为空";
                        return;
                    }
                    it.TileColor = SelectedColor();
                    DrawerService.ApplyEdits(it, _pendingDrawers);
                }
                else
                {
                    it.TileColor = SelectedColor();
                }
            }
            else
            {
                if (!_isGroup) it.Target = target;
                it.Kind = kind;
                it.Size = SelectedSize();
                it.TileColor = SelectedColor();
                if (_pendingIcon != null) it.IconFile = _pendingIcon;
                // 程序/文件夹项且仍无图标：自动从 target 提取（组无 target，跳过）
                else if (!_isGroup && kind != LaunchKind.Url && string.IsNullOrEmpty(it.IconFile))
                    it.IconFile = await IconExtractService.ExtractAsync(target);
                if (_pendingCover != null)
                    it.CoverFile = _pendingCover.Length == 0 ? null : _pendingCover;
            }
        }
        else
        {
            var it = new LaunchItem
            {
                Name = name,
                Target = target,
                Kind = kind,
                PageIndex = App.Main?.CurrentHomePage ?? 0,   // 新建磁贴归到主页当前所在页
                Size = SelectedSize(),
                TileColor = SelectedColor(),
                IconFile = _pendingIcon,
                CoverFile = string.IsNullOrEmpty(_pendingCover) ? null : _pendingCover
            };
            if (_dockAdd)
            {
                it.LauncherHidden = true;
                it.DockHidden = false;
            }
            if (kind != LaunchKind.Url && it.IconFile == null)
                it.IconFile = await IconExtractService.ExtractAsync(target);
            // 从主页抽屉内部按 X 发起的新建：直接放进该抽屉（放不下则报错且不落盘）
            var req = _dockAdd ? null : App.Main?.PendingDrawerInsert;
            if (req is not null)
            {
                App.Main!.PendingDrawerInsert = null;   // 一次性请求，消费即清
                if (!DrawerService.TryInsert(items, req, it, out var error))
                {
                    PageTitle.Text = error ?? "抽屉放不下这个磁贴";
                    return;
                }
            }
            else
            {
                items.Add(it);
            }
        }

        ConfigService.Save(items);
        _dirty = false;                 // 已落盘，离开时不再拦截
        UpdateSaveButtonState(saved: true);
        MonitorService.ApplySettings(); // 监控正在运行时：位置/大小/透明度立即生效
        if (_dockAdd)
        {
            _ = DockHost.ApplyAsync();  // 从底栏添加后立刻重绘底栏图标
            FloatingToastService.Show($"「{items[^1].Name}」已加到底栏");
            App.Main?.ReturnToDock(this);
        }
        else
        {
            App.Main?.ShowMainPage();
            if (_editing is not null) FloatingToastService.Show("已保存");
        }
    }

    /// <summary>把壁纸编辑页的来源/轮番速度写回目标项（保存与"下载到本地"共用）</summary>
    private void ApplyWallpaperFormTo(LaunchItem target)
    {
        target.WallpaperSource = WpSourcePicsumRadio.IsChecked == true ? "picsum" : "bing";
        target.SlideshowSpeed = WpSpeedFastRadio.IsChecked == true ? PhotoSpeed.Fast
            : WpSpeedArtRadio.IsChecked == true ? PhotoSpeed.Art : PhotoSpeed.Slow;
    }

    /// <summary>进入编辑页：先显示当前壁纸，本地还没有缓存时顺手拉两张（不阻塞页面）</summary>
    private async Task LoadWallpaperPreviewAsync(LaunchItem item)
    {
        ShowWallpaperPreview(item);
        if (WallpaperService.CurrentFile(item) is null)
        {
            await WallpaperService.DownloadMoreAsync(item, 2);
            ShowWallpaperPreview(item);
        }
    }

    private void ShowWallpaperPreview(LaunchItem item)
    {
        WpPreview.Source = WallpaperService.CurrentImage(item);
        var file = WallpaperService.CurrentFile(item);
        WpCurrentText.Text = file is null ? "当前壁纸：—" : "当前壁纸：" + Path.GetFileName(file);
        WpStatusText.Text = $"本地已缓存 {WallpaperService.CachedCount(item)} 张壁纸";
    }

    private void UpdateWallpaperPreferenceText()
    {
        WpPreferenceText.Text = $"已收藏 {_wallpaperLiked.Count} 张 · 已排除 {_wallpaperBlocked.Count} 张";
    }

    private void OnWpLikeClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => ToggleWallpaperPreference(true);

    private void OnWpBlockClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => ToggleWallpaperPreference(false);

    /// <summary>收藏 / 排除当前壁纸：两者互斥，收藏的多出现、排除的不再出现</summary>
    private void ToggleWallpaperPreference(bool like)
    {
        if (_wallpaperItem is null) return;
        var file = WallpaperService.CurrentFile(_wallpaperItem);
        if (file is null)
        {
            WpStatusText.Text = "还没有可用的壁纸，先点「下载到本地」";
            return;
        }
        var name = Path.GetFileName(file);
        _wallpaperLiked.RemoveAll(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        _wallpaperBlocked.RemoveAll(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        if (like) _wallpaperLiked.Add(name); else _wallpaperBlocked.Add(name);
        UpdateWallpaperPreferenceText();
        WpStatusText.Text = like ? "已收藏这张（轮播中会更常出现）" : "已排除这张（之后不再出现）";
    }

    private void OnWpClearClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        _wallpaperLiked.Clear();
        _wallpaperBlocked.Clear();
        UpdateWallpaperPreferenceText();
        WpStatusText.Text = "已清空收藏与排除";
    }

    private async void OnWpDownloadClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (_wallpaperItem is null) return;
        var target = _wallpaperItem.Clone();
        ApplyWallpaperFormTo(target); // 用界面上的最新来源/关键词下载，不必先保存
        WpDownloadButton.IsEnabled = false;
        WpStatusText.Text = "正在下载壁纸…";
        try
        {
            var (_, message) = await WallpaperService.DownloadMoreAsync(target, 10);
            ShowWallpaperPreview(target);
            WpStatusText.Text = message;
        }
        finally
        {
            WpDownloadButton.IsEnabled = true;
        }
    }

    /// <summary>在资源管理器中打开壁纸缓存目录（不存在则先创建）</summary>
    private void OnWpOpenFolderClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(WallpaperService.CacheDir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = WallpaperService.CacheDir,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            WpStatusText.Text = "打开文件夹失败：" + ex.Message;
        }
    }

    /// <summary>清除本地缓存的壁纸（收藏/排除名单保留），随后自动重新下载</summary>
    private void OnWpClearCacheClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (_wallpaperItem is null) return;
        var target = _wallpaperItem.Clone();
        ApplyWallpaperFormTo(target);
        var (_, message) = WallpaperService.ClearCache(target);
        ShowWallpaperPreview(target);
        WpStatusText.Text = message;
    }

    private void OnPerfFrameLimitBackendChanged(object sender, SelectionChangedEventArgs e)
        => UpdatePerfRtssDirectoryRow();

    /// <summary>整张卡片可点：自绘开关不参与命中测试，触屏/鼠标点卡片任意位置切换</summary>
    private void OnWidgetToggleCardTapped(object sender, TappedRoutedEventArgs e)
    {
        var toggle = ReferenceEquals(sender, KeyboardTakeOverCard) ? KbTakeOverToggle
            : ReferenceEquals(sender, MonAlwaysOnCard) ? MonAlwaysOnToggle
            : ReferenceEquals(sender, OptiFrameGenCard) ? OptiFrameGenToggle
            : PerfSeparateProfilesToggle;
        FocusWidgetFormControl(toggle);
        toggle.IsOn = !toggle.IsOn;
        if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Select);
    }

    private void UpdatePerfRtssDirectoryRow()
    {
        if (PerfRtssDirectoryRow is null) return;
        PerfRtssDirectoryRow.Visibility = ComboTag(PerfFrameLimitBackendCombo, "Vendor") == "RTSS"
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;
        RebuildFormControls();
    }

    private void OnPerfRtssDirectoryChanged(object sender, TextChangedEventArgs e)
        => _pendingRtssDirectory = PerfRtssDirectoryBox.Text;

    private void OnPerfRtssBrowseClick(object sender, RoutedEventArgs e)
    {
        _pickingRtssDirectory = true;
        EnterBrowse(BrowseMode.Folder);
    }

    private void OnSaveClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => _ = SaveAsync();
    private void OnBrowseClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        => EnterBrowse(FolderRadio.IsChecked == true ? BrowseMode.Folder : BrowseMode.Program);
    private void OnIconClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => EnterBrowse(BrowseMode.Icon);
    private void OnPhotoFolderClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        _pickingPhotoFolder = true;
        EnterBrowse(BrowseMode.Folder);
    }

    // 文件传输：可发送目录 / 接收目录
    private void OnFtSendFolderClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        _pickingFtSendFolder = true;
        EnterBrowse(BrowseMode.Folder);
    }

    private void OnFtRecvFolderClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        _pickingFtRecvFolder = true;
        EnterBrowse(BrowseMode.Folder);
    }

    // 小黄鸭：选择程序 / 恢复自动检测 / 捕获补帧热键
    private void OnLosslessBrowseClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        _pickingLosslessPath = true;
        EnterBrowse(BrowseMode.Program);
    }

    private void OnLosslessClearClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        _pendingLosslessPath = "";
        LosslessPathText.Text = "自动检测（Steam 库）";
    }

    /// <summary>小黄鸭「优化」总开关：打开后展开逐项优化勾选，并同步表单导航序列</summary>
    private void OnLosslessOptimizeToggled(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        LosslessOptimizePanel.Visibility = LosslessOptimizeSwitch.IsOn
            ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        RebuildFormControls();
    }

    /// <summary>当前选中的插帧引擎（LSFG / OPTISCALER）</summary>
    private string SelectedFrameGenEngine() =>
        LosslessScalingService.NormalizeFrameGenEngine((LosslessEngineCombo.SelectedItem as ComboBoxItem)?.Tag as string);

    private void SelectFrameGenEngine(string? engine)
    {
        SelectComboByTag(LosslessEngineCombo, LosslessScalingService.NormalizeFrameGenEngine(engine));
        UpdateLosslessEnginePanels();
    }

    private void OnLosslessEngineChanged(object sender, Microsoft.UI.Xaml.Controls.SelectionChangedEventArgs e)
    {
        UpdateLosslessEnginePanels();
        RebuildFormControls();
    }

    /// <summary>LSFG 与 OptiScaler 配置面板互斥。</summary>
    private void UpdateLosslessEnginePanels()
    {
        var isLsfg = SelectedFrameGenEngine() == LosslessScalingService.EngineLsfg;
        OptiCaptureOptions.Visibility = isLsfg ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
        var vis = isLsfg ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        LosslessPathAndProfile.Visibility = vis;
        LosslessPathPanel.Visibility = vis;
        LosslessProfilePanel.Visibility = vis;
        LosslessOptimizeWrap.Visibility = vis;
        LosslessEngineHint.Visibility = vis;
        LosslessOptimizePanel.Visibility = isLsfg && LosslessOptimizeSwitch.IsOn
            ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    }

    private static string ComboTag(ComboBox combo, string fallback) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? fallback;

    private static void SelectComboByTag(ComboBox combo, string? tag)
    {
        var value = tag?.Trim().ToUpperInvariant();
        combo.SelectedIndex = 0;
        if (string.IsNullOrEmpty(value)) return;
        for (var i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem c
                && string.Equals(c.Tag as string, value, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
    }

    /// <summary>小黄鸭：当前下拉选中的配置名（空串=不指定，跟随小黄鸭）</summary>
    private string CurrentLosslessProfile() =>
        (LosslessProfileCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    /// <summary>
    /// 把小黄鸭的 Game Profiles 读进下拉框（第一项=不指定）。列表没变化时只校正选中项，
    /// 避免展开下拉的瞬间重建列表导致弹层闪一下。
    /// </summary>
    private void ReloadLosslessProfiles(string? selected)
    {
        var profiles = LosslessScalingService.ReadProfiles();
        var signature = string.Join("|", profiles.Select(p => $"{p.Title}>{p.Path}"));
        if (LosslessProfileCombo.Items.Count == 0 || signature != _losslessProfileSignature)
        {
            _losslessProfileSignature = signature;
            LosslessProfileCombo.Items.Clear();
            LosslessProfileCombo.Items.Add(new ComboBoxItem { Content = "不指定（跟随小黄鸭）", Tag = "" });
            foreach (var p in profiles)
            {
                var file = string.IsNullOrWhiteSpace(p.Path) ? "" : Path.GetFileName(p.Path.Replace('/', '\\'));
                var label = file.Length == 0 ? p.Title : $"{p.Title}（{file}）";
                LosslessProfileCombo.Items.Add(new ComboBoxItem { Content = label, Tag = p.Title });
            }
            // 已保存但后来在小黄鸭里删掉的配置：保留一项，免得保存时静默丢失
            if (!string.IsNullOrWhiteSpace(selected)
                && !profiles.Any(p => string.Equals(p.Title, selected, StringComparison.OrdinalIgnoreCase)))
                LosslessProfileCombo.Items.Add(new ComboBoxItem { Content = $"{selected}（已不存在）", Tag = selected });
        }
        SelectLosslessProfile(selected);
    }

    /// <summary>按下拉项的值选中配置；找不到则回到"不指定"</summary>
    private void SelectLosslessProfile(string? title)
    {
        var want = title ?? "";
        for (var i = 0; i < LosslessProfileCombo.Items.Count; i++)
        {
            if (LosslessProfileCombo.Items[i] is ComboBoxItem it
                && string.Equals(it.Tag as string ?? "", want, StringComparison.OrdinalIgnoreCase))
            {
                LosslessProfileCombo.SelectedIndex = i;
                return;
            }
        }
        if (LosslessProfileCombo.Items.Count > 0) LosslessProfileCombo.SelectedIndex = 0;
    }

    // 小黄鸭：「新建配置」= 打开小黄鸭主窗口，让用户在小黄鸭里添加/编辑配置
    private void OnLosslessNewProfileClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) =>
        _ = OpenLosslessForProfileAsync();

    private async Task OpenLosslessForProfileAsync()
    {
        if (_editing is null) return;
        // 用本次编辑里刚选的程序路径（未改过则沿用已保存的）
        var draft = _editing.Clone();
        draft.LosslessPath = string.IsNullOrWhiteSpace(_pendingLosslessPath) ? null : _pendingLosslessPath!.Trim();

        LosslessProfileHint.Text = "正在打开小黄鸭…";
        var ok = await LosslessScalingService.OpenAsync(draft);
        LosslessProfileHint.Text = ok
            ? "已打开小黄鸭：新建/编辑配置后回到这里，重新展开下拉框即可刷新。"
            : "未检测到小黄鸭：请先安装，或用上面的「选择…」指定 LosslessScaling.exe。";
    }

    private void OnCoverClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => EnterBrowse(BrowseMode.Cover);
    private void OnCoverClearClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => ClearCover();
    // 修改器编辑：「已下载修改器」一键跳转到存放修改器的目录
    private void OnOpenTrainerFolderClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => TrainerService.OpenTrainersFolder();
    // 游戏存档编辑：「备份文件夹」进入文件夹浏览 / 「打开备份目录」打开当前目标目录
    private void OnBackupFolderClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        _pickingBackupFolder = true;
        EnterBrowse(BrowseMode.Folder);
    }
    private void OnOpenBackupFolderClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => OpenBackupFolder();

    // ---- 小猫咪编辑：代理模式（规则/全局）与节点下拉（自动获取订阅节点 + 延迟圆点）----

    /// <summary>把节点列表灌进下拉框（首项"自动（由内核决定）"），并尽量选中 saved 节点</summary>
    private void FillProxyNodeOptions(List<ProxyService.NodeEntry> nodes, string selected)
    {
        if (ProxyNodeCombo is null) return;
        _fillingProxyNodes = true;
        try
        {
            ProxyNodeCombo.Items.Clear();
            ProxyNodeCombo.Items.Add(new ProxyNodeOption("", "自动（由内核决定）", 0));
            foreach (var n in nodes)
                ProxyNodeCombo.Items.Add(new ProxyNodeOption(n.Name, n.Name, n.Delay));

            var want = (selected ?? "").Trim();
            var index = 0;
            if (want.Length > 0)
            {
                for (var i = 1; i < ProxyNodeCombo.Items.Count; i++)
                {
                    var opt = ProxyNodeCombo.Items[i] as ProxyNodeOption;
                    if (opt != null && string.Equals(opt.Value, want, StringComparison.Ordinal))
                    {
                        index = i;
                        break;
                    }
                }
            }
            ProxyNodeCombo.SelectedIndex = index;
        }
        finally
        {
            _fillingProxyNodes = false;
        }
    }

    /// <summary>按表单里的订阅链接/端口/模式拉取节点并测速，灌进节点下拉框</summary>
    private async Task LoadProxyNodesAsync()
    {
        if (ProxyNodeCombo is null || ProxyNodeStatusText is null || ProxyNodeRefreshButton is null) return;
        if (ProxyRow.Visibility != Microsoft.UI.Xaml.Visibility.Visible) return;   // 当前不是小猫咪编辑页
        if (_proxyNodesLoading) return;

        var subscription = ProxySubscriptionBox.Text.Trim();
        if (subscription.Length == 0)
        {
            FillProxyNodeOptions([], "");
            ProxyNodeStatusText.Text = "先填订阅链接并保存，再回来这里选节点。";
            return;
        }

        _proxyNodesLoading = true;
        ProxyNodeRefreshButton.IsEnabled = false;
        ProxyNodeStatusText.Text = "正在拉取订阅节点并测速…（首次可能需要一会儿）";
        var wanted = (ProxyNodeCombo.SelectedItem as ProxyNodeOption)?.Value ?? "";
        var typedPort = int.TryParse(ProxyPortBox.Text.Trim(), out var typed) && typed is >= 1 and <= 65535 ? typed : 7897;
        // 用临时项调内核：不影响已保存的配置，只用来取节点与延迟
        var probe = new LaunchItem
        {
            Kind = LaunchKind.Widget,
            WidgetKind = WidgetKind.Clash,
            ProxySubscription = subscription,
            ProxyPort = typedPort,
            ProxyMode = ProxyGlobalRadio.IsChecked == true ? "global" : "rule",
            ProxySelected = ""
        };
        try
        {
            var (ok, message, nodes) = await ProxyService.FetchNodesAsync(probe);
            if (ProxyRow.Visibility != Microsoft.UI.Xaml.Visibility.Visible) return;   // 已经离开编辑页
            // 端口被占用时内核会自动避开，把实际端口写回表单，免得保存后连不上
            if (probe.ProxyPort is >= 1 and <= 65535 && probe.ProxyPort != typedPort)
                ProxyPortBox.Text = probe.ProxyPort.ToString();
            FillProxyNodeOptions(nodes, wanted);
            ProxyNodeStatusText.Text = ok
                ? $"{message}；圆点：绿=快（≤150ms），黄=一般（≤400ms），红=慢"
                : message;
        }
        catch (Exception ex)
        {
            ProxyNodeStatusText.Text = "获取节点失败：" + ex.Message;
        }
        finally
        {
            _proxyNodesLoading = false;
            if (ProxyNodeRefreshButton is not null) ProxyNodeRefreshButton.IsEnabled = true;
        }
    }

    /// <summary>切换规则/全局：两者的节点集合不同；不联网，先显示该模式上一次测速的结果</summary>
    private void OnProxyModeChanged(object sender, RoutedEventArgs e)
    {
        if (ProxyRow is null || ProxyGlobalRadio is null) return;   // XAML 解析阶段
        if (_syncingProxyForm || _fillingProxyNodes) return;
        if (ProxyRow.Visibility != Microsoft.UI.Xaml.Visibility.Visible) return;
        var wanted = (ProxyNodeCombo.SelectedItem as ProxyNodeOption)?.Value ?? "";
        ShowCachedProxyNodes(ProxySubscriptionBox.Text,
            ProxyGlobalRadio.IsChecked == true ? "global" : "rule", wanted);
    }

    /// <summary>用最近一次「测速」的缓存填充节点下拉（不联网）；没有缓存就只保留"自动"并提示点测速</summary>
    private void ShowCachedProxyNodes(string subscription, string mode, string wanted)
    {
        if (ProxyNodeCombo is null || ProxyNodeStatusText is null) return;
        var cached = ProxyService.CachedNodes(subscription, mode);
        FillProxyNodeOptions(cached, wanted);
        ProxyNodeStatusText.Text = cached.Count > 0
            ? $"上次测速结果（{cached.Count} 个节点）；点「测速」可重新拉取。圆点：绿=快（≤150ms），黄=一般（≤400ms），红=慢"
            : "还没有测速数据：点「测速」拉取节点并显示延迟（进入编辑页不会自动拉取）";
    }

    /// <summary>读取并显示当前内核版本（未下载时给出提示），不联网</summary>
    private async Task LoadProxyCoreVersionAsync()
    {
        if (ProxyCoreVersionText is null) return;
        var version = await ProxyService.GetCoreVersionAsync();
        if (ProxyRow.Visibility != Microsoft.UI.Xaml.Visibility.Visible) return;
        ProxyCoreVersionText.Text = version.Length > 0
            ? $"当前内核 {version}"
            : "尚未下载内核，首次连接时自动下载";
    }

    /// <summary>检查并更新内核：查 GitHub 最新版，确认有新版本后下载替换（内核运行中会先停再重启）</summary>
    private async void OnProxyCoreUpdateClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (_proxyCoreUpdating || ProxyCoreUpdateButton is null) return;
        _proxyCoreUpdating = true;
        ProxyCoreUpdateButton.IsEnabled = false;
        ProxyCoreStatusText.Text = "正在检查最新内核版本…";
        try
        {
            var result = await ProxyService.CheckAndUpdateCoreAsync();
            if (ProxyRow.Visibility != Microsoft.UI.Xaml.Visibility.Visible) return;
            ProxyCoreStatusText.Text = result.Message;
            if (result.Version.Length > 0) ProxyCoreVersionText.Text = $"当前内核 {result.Version}";
        }
        catch (Exception ex)
        {
            ProxyCoreStatusText.Text = "检查更新失败：" + ex.Message;
        }
        finally
        {
            _proxyCoreUpdating = false;
            if (ProxyCoreUpdateButton is not null) ProxyCoreUpdateButton.IsEnabled = true;
        }
    }

    /// <summary>选中节点后把当前选择（含延迟）提示出来</summary>
    private void OnProxyNodeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProxyNodeStatusText is null) return;
        if (_fillingProxyNodes || _syncingProxyForm) return;
        var opt = ProxyNodeCombo.SelectedItem as ProxyNodeOption;
        if (opt is null || opt.Value.Length == 0)
        {
            ProxyNodeStatusText.Text = "自动：由内核在节点中选择（圆点：绿=快，黄=一般，红=慢）";
            return;
        }
        ProxyNodeStatusText.Text = opt.Delay > 0
            ? $"已选 {opt.Value}（{opt.Delay} ms）"
            : $"已选 {opt.Value}（未测到延迟）";
    }

    private void OnProxyNodeRefreshClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => _ = LoadProxyNodesAsync();

    // OptiScaler 编辑：版本渠道（正式版/测试版/本地包，本地包展开文件夹）+ 具体版本浏览下载 /
    // FSR4 版本浏览下载 / 一键还原 / 打开数据目录
    private void OnOptiVersionChanged(object sender, Microsoft.UI.Xaml.Controls.SelectionChangedEventArgs e)
    {
        if (OptiLocalRow is null || OptiVersionTagCombo is null) return; // XAML 解析阶段
        UpdateOptiLocalRow();
        if (_suppressOptiVersionEvent) return;
        _ = ReloadOptiVersionsAsync();
    }

    /// <summary>版本渠道选到"本地包"时展开本地包文件夹行（紧跟版本下拉下方），并重建手柄导航序列</summary>
    private void UpdateOptiLocalRow()
    {
        var isLocal = string.Equals(OptiComboValue(OptiVersionCombo), "local", StringComparison.OrdinalIgnoreCase);
        OptiLocalRow.Visibility = isLocal ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        // 本地包没有"网上版本"可选 → 收起"具体版本"
        OptiVersionTagCell.Visibility = isLocal ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
        if (isLocal) OptiLocalFolderText.Text = OptiScalerService.LocalPackageFolder;
        RebuildFormControls();
    }

    /// <summary>按当前渠道拉取 GitHub 上可下载的版本列表灌进"具体版本"下拉；失败只保留"最新版"</summary>
    private async Task ReloadOptiVersionsAsync()
    {
        if (OptiVersionCombo is null || OptiVersionTagCombo is null) return;
        var channel = OptiComboValue(OptiVersionCombo);
        var want = _savedOptiTag;   // 仅编辑初始化时非空
        _savedOptiTag = "";
        var gen = ++_optiVersionGen;

        // 当前页不是 OptiScaler 小组件：不联网，避免每开一次编辑页都打 GitHub API
        if (OptiScalerRow.Visibility != Microsoft.UI.Xaml.Visibility.Visible) return;

        if (channel == "local")
        {
            _suppressOptiTagEvent = true;
            OptiVersionTagCombo.Items.Clear();
            _suppressOptiTagEvent = false;
            OptiVersionStatus.Text = "本地包不联网，直接使用文件夹里的包";
            return;
        }

        OptiVersionStatus.Text = "正在获取可下载版本…";
        var options = await OptiScalerService.GetVersionOptionsAsync(channel);
        if (gen != _optiVersionGen) return;   // 已切换渠道，丢弃过期结果

        if (options.Length == 0) options = [("", "最新版（自动）")];
        _suppressOptiTagEvent = true;
        FillOptiCombo(OptiVersionTagCombo, options);
        SelectOptiCombo(OptiVersionTagCombo, options, want);
        _suppressOptiTagEvent = false;

        OptiVersionStatus.Text = options.Length <= 1
            ? "无法获取版本列表（请检查网络；注入时仍会尝试最新版）"
            : $"共 {options.Length - 1} 个可下载版本，✓ 表示已下载，选中后自动下载";
    }

    /// <summary>用户选定"具体版本"：后台预下载，注入时直接用缓存</summary>
    private async void OnOptiVersionTagChanged(object sender, Microsoft.UI.Xaml.Controls.SelectionChangedEventArgs e)
    {
        if (_suppressOptiTagEvent || OptiVersionStatus is null) return;
        var channel = OptiComboValue(OptiVersionCombo);
        var tag = OptiComboValue(OptiVersionTagCombo);
        await PrefetchAsync(channel, tag, OptiVersionStatus);
    }

    /// <summary>FSR4 文件变体切换：两种变体都要注入，切换后重新拉取该仓库可下载的版本</summary>
    private void OnOptiFsr4FilesChanged(object sender, Microsoft.UI.Xaml.Controls.SelectionChangedEventArgs e)
    {
        if (OptiFsr4VersionCell is null) return;
        _fsr4LoadedVariant = "";   // 变体变了 → 版本列表需要重新拉
        EnsureFsr4Versions();
        RebuildFormControls();

        // XMX 只有一个固定版本，下拉里点不出"变化"，选中变体即开始下载
        if (!_suppressFsr4FilesEvent && OptiComboValue(OptiFsr4FilesCombo) == OptiScalerService.XmxVariant)
            _ = PrefetchAsync(OptiScalerService.XmxVariant, OptiScalerService.XmxTag, OptiFsr4VersionStatus);
    }

    /// <summary>按 FSR4 变体拉取可下载版本列表灌进"FSR4 版本"下拉</summary>
    private async Task ReloadFsr4VersionsAsync(string variant)
    {
        var want = _savedFsr4Tag;
        _savedFsr4Tag = "";
        var gen = ++_fsr4VersionGen;

        OptiFsr4VersionStatus.Text = "正在获取可下载版本…";
        var options = await OptiScalerService.GetFsr4VersionOptionsAsync(variant);
        if (gen != _fsr4VersionGen) return;

        if (options.Length == 0) options = [("", "最新版（自动）")];
        // 只有真正拿到列表才标记已加载；失败时下次展开会重试
        _fsr4LoadedVariant = options.Length > 1 ? variant : "";
        _suppressOptiTagEvent = true;
        FillOptiCombo(OptiFsr4VersionCombo, options);
        SelectOptiCombo(OptiFsr4VersionCombo, options, want);
        _suppressOptiTagEvent = false;

        OptiFsr4VersionStatus.Text = options.Length <= 1
            ? "无法获取版本列表（请检查网络；注入时仍会尝试最新版）"
            : $"共 {options.Length - 1} 个可下载版本，✓ 表示已下载，选中后自动下载";
    }

    /// <summary>用户选定 FSR4 版本：后台预下载（XMX 只有一个固定版本，选中变体时就开始下载）</summary>
    private async void OnOptiFsr4VersionChanged(object sender, Microsoft.UI.Xaml.Controls.SelectionChangedEventArgs e)
    {
        if (_suppressOptiTagEvent || OptiFsr4VersionStatus is null) return;
        var variant = OptiComboValue(OptiFsr4FilesCombo);
        if (variant != OptiScalerService.XmxVariant && variant is not ("int8" or "fp8"))
            variant = OptiScalerService.DefaultFsr4Variant;
        var tag = OptiComboValue(OptiFsr4VersionCombo);
        await PrefetchAsync(variant, tag, OptiFsr4VersionStatus);
    }

    /// <summary>后台预下载选中版本，并把服务层的下载进度写到状态文本上（channel=stable/beta，variant=int8/fp8/xmx）</summary>
    private async Task PrefetchAsync(string channel, string tag, TextBlock status)
    {
        var what = channel == OptiScalerService.XmxVariant ? "FSR4 OR DLSS4"
            : tag.Length == 0 ? "最新版" : tag;
        status.Text = $"正在后台下载 {what}…";
        var failed = false;
        void Handler(OptiScalerMessage m)
        {
            if (m.Error) failed = true;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!string.IsNullOrEmpty(m.Text)) status.Text = m.Text;
            });
        }

        OptiScalerService.StatusChanged += Handler;
        try
        {
            if (channel is "int8" or "fp8" || channel == OptiScalerService.XmxVariant)
                await OptiScalerService.PrefetchFsr4Async(channel, tag);
            else
                await OptiScalerService.PrefetchAsync(channel, tag);
        }
        finally
        {
            OptiScalerService.StatusChanged -= Handler;
        }
        // 下载成功后刷新下拉项，给刚下完的版本补上 ✓
        if (!failed)
        {
            if (channel is "int8" or "fp8") await RefreshFsr4TagLabelsAsync(channel);
            else await RefreshOptiTagLabelsAsync();
        }
        status.Text = failed ? "下载失败（注入时会再试一次）" : $"{what} 已就绪";
    }

    /// <summary>下载完成后刷新"具体版本"下拉的 ✓ 标记（Release 列表走 10 分钟缓存，不会重复请求）</summary>
    private async Task RefreshOptiTagLabelsAsync()
    {
        if (OptiVersionTagCombo is null ||
            OptiScalerRow.Visibility != Microsoft.UI.Xaml.Visibility.Visible) return;
        var channel = OptiComboValue(OptiVersionCombo);
        if (channel == "local") return;
        var current = OptiComboValue(OptiVersionTagCombo);
        var options = await OptiScalerService.GetVersionOptionsAsync(channel);
        if (options.Length == 0) return;
        _suppressOptiTagEvent = true;
        FillOptiCombo(OptiVersionTagCombo, options);
        SelectOptiCombo(OptiVersionTagCombo, options, current);
        _suppressOptiTagEvent = false;
    }

    /// <summary>下载完成后刷新"FSR4 版本"下拉的 ✓ 标记</summary>
    private async Task RefreshFsr4TagLabelsAsync(string variant)
    {
        if (OptiFsr4VersionCombo is null ||
            OptiFsr4VersionCell.Visibility != Microsoft.UI.Xaml.Visibility.Visible) return;
        var current = OptiComboValue(OptiFsr4VersionCombo);
        var options = await OptiScalerService.GetFsr4VersionOptionsAsync(variant);
        if (options.Length == 0) return;
        _suppressOptiTagEvent = true;
        FillOptiCombo(OptiFsr4VersionCombo, options);
        SelectOptiCombo(OptiFsr4VersionCombo, options, current);
        _suppressOptiTagEvent = false;
    }

    private void OnOptiLocalFolderClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        => OptiScalerService.OpenLocalFolder();

    private void OnOptiRestoreClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        => RestoreSelectedOptiBackup();

    /// <summary>还原下拉里选中的那个游戏（不是"上一次注入的游戏"），完成后刷新备份列表</summary>
    private void RestoreSelectedOptiBackup()
    {
        if (OptiRestoreCombo.Items.Count == 0)
        {
            OptiRestoreStatus.Text = "没有可还原的备份";
            return;
        }
        var key = OptiComboValue(OptiRestoreCombo);
        var result = OptiScalerService.Restore(key);
        RefreshOptiBackups();
        // 还原成功后该备份目录会被删除；Refresh 在无备份时会写"暂无备份"，这里以还原结果为准
        OptiRestoreStatus.Text = OptiRestoreCombo.Items.Count == 0
            ? $"{result}（没有其他备份了）" : result;
    }

    /// <summary>刷新"已备份的游戏"下拉：按时间倒序，优先保持当前选中；没有备份时禁用下拉并给提示</summary>
    private void RefreshOptiBackups()
    {
        var options = OptiScalerService.GetBackupOptions();
        var prev = OptiComboValue(OptiRestoreCombo);
        FillOptiCombo(OptiRestoreCombo, options);
        if (options.Length > 0)
        {
            var want = options.Any(o => string.Equals(o.Value, prev, StringComparison.OrdinalIgnoreCase))
                ? prev
                : OptiScalerService.DefaultBackupKey();
            SelectOptiCombo(OptiRestoreCombo, options, want);
        }
        OptiRestoreCombo.IsEnabled = options.Length > 0;
        if (options.Length == 0) OptiRestoreStatus.Text = "暂无备份：注入一次 OptiScaler 后会自动备份被覆盖的文件";
        RebuildFormControls();
    }

    private void OnOptiOpenFolderClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => OptiScalerService.OpenFolder();

    // 备份方式切换：本地面板 / 云端面板互换（云端面板只展示 天翼云 配置状态）
    private void OnBackupModeChanged(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (BackupCloudPanel is null) return; // XAML 解析阶段（IsChecked="True" 触发）此时控件尚未创建
        UpdateBackupPanels();
        RebuildFormControls();
    }

    /// <summary>按当前备份方式切换面板，并刷新云端（天翼云）配置状态</summary>
    private void UpdateBackupPanels()
    {
        var cloud = BackupCloudRadio.IsChecked == true;
        var visible = Microsoft.UI.Xaml.Visibility.Visible;
        var collapsed = Microsoft.UI.Xaml.Visibility.Collapsed;
        BackupLocalPanel.Visibility = cloud ? collapsed : visible;
        BackupCloudPanel.Visibility = cloud ? visible : collapsed;

        var name = CloudBackupProvider.DisplayName;
        CloudStateText.Text = !CloudBackupProvider.IsSignedIn
            ? $"{name}未登录（无法云端备份）"
            : $"{name}：{CloudBackupProvider.AccountName} → {CloudBackupProvider.RootFolder}";
        CloudHintText.Text = $"备份会上传到{(name == "百度网盘" ? "百度网盘" : "天翼云盘")}；" +
            "请先打开上方「云端备份设置」，用对应网盘 App 扫码登录。";
    }

    // 游戏存档编辑：「打开云端备份设置」跳到 设置 → 云端备份
    private void OnCloudSettingsClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) =>
        App.Main?.NavigateSettings(typeof(CloudPage));

    /// <summary>打开当前编辑中的备份目标目录（按未保存的方式/文件夹选择计算，不写回配置）</summary>
    private void OpenBackupFolder()
    {
        // 云端直传没有本地目标目录：直接不打开
        if (BackupCloudRadio.IsChecked == true) return;

        var tmp = new LaunchItem
        {
            BackupMode = BackupMode.Local,
            BackupFolder = _pendingBackupFolder ?? _editing?.BackupFolder
        };
        SaveBackupService.OpenBackupsFolder(tmp);
    }

    // ---- 按键捕获（键盘在页面 KeyDown/KeyUp 捕获，手柄由 MainWindow 转发到 CaptureButtons） ----
    // 同一套捕获状态服务两处：映射小组件（源可为手柄键或键盘键）与 手柄映射（源=手柄键，目标=键盘键/手柄键/鼠标键）

    private void OnMappingCaptureClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => StartMappingCapture();

    /// <summary>映射小组件：捕获键位旁边"显示键盘"→ 打开本程序的屏幕键盘（触屏输入用）</summary>
    private void OnMappingKeyboardClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        => OnScreenKeyboard.ShowLast();

    /// <summary>映射小组件的按键捕获入口（源：手柄键或键盘键，二选一）</summary>
    private void StartMappingCapture() => StartCapture(CaptureMode.Mapping);

    /// <summary>进入按键捕获：清空待定缓冲，按模式给出提示，并把焦点收回页面以接收键盘事件</summary>
    private void StartCapture(CaptureMode mode, GamepadMapping? mapping = null)
    {
        _captureMode = mode;
        _captureMapping = mapping;
        _mappingCapturing = true;
        _pendingPad = 0;
        _pendingKey = 0;
        _pendingMods = 0;
        _liveMods = 0;
        switch (mode)
        {
            case CaptureMode.Mapping:
                MappingText.Text = "请按下手柄或键盘按键…";
                break;
            case CaptureMode.MapTargetKey:
                GamepadMapHintText.Text = "请按下要输出的键盘按键…";
                GamepadMapHintBox.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
                break;
            case CaptureMode.MapTargetPad:
                GamepadMapHintText.Text = "请按下要输出的手柄按键…";
                GamepadMapHintBox.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
                break;
        }
        App.Main?.KeyboardHook.SetSuspended(true); // 捕获期间暂停呼出键，避免按下呼出键把窗口收起
        Focus(FocusState.Programmatic); // 键盘事件落到页面（否则可能被按钮/文本框吞掉）
    }

    /// <summary>捕获结束：按模式定格结果并交还焦点到表单</summary>
    private void EndMappingCapture()
    {
        var mode = _captureMode;
        var mapping = _captureMapping;
        _mappingCapturing = false;
        _captureMapping = null;
        _captureMode = CaptureMode.Mapping;
        App.Main?.KeyboardHook.SetSuspended(false);
        switch (mode)
        {
            case CaptureMode.Mapping:
                MappingText.Text = KeySendService.MappingLabel(_pendingPad, _pendingKey, _pendingMods);
                break;
            case CaptureMode.MapTargetKey:
                if (mapping is not null && _pendingKey != 0)
                {
                    mapping.TargetKind = MappingTargetKind.Key;
                    mapping.TargetKey = _pendingKey;
                    mapping.TargetMods = _pendingMods;
                }
                break;
            case CaptureMode.MapTargetPad:
                if (mapping is not null && _pendingPad != 0)
                {
                    mapping.TargetKind = MappingTargetKind.Pad;
                    mapping.TargetPad = (GamepadButtons)_pendingPad;
                }
                break;
        }
        GamepadMapHintBox.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        if (mode != CaptureMode.Mapping) RefreshGamepadMapAll();
        FocusForm(_formIndex);
    }

    /// <summary>MainWindow 在捕获模式转发的原始手柄按键：键盘目标模式忽略；否则累加为手柄键（可组合）</summary>
    public void CaptureButtons(GamepadButtons buttons)
    {
        if (!_mappingCapturing) return;
        if (_captureMode == CaptureMode.MapTargetKey) return; // 键盘目标只接受键盘输入
        _pendingPad |= (int)buttons;
        _pendingKey = 0;
        _pendingMods = 0;
        if (_captureMode == CaptureMode.Mapping)
            MappingText.Text = GamepadService.Describe((GamepadButtons)_pendingPad);
    }

    /// <summary>MainWindow 在所有手柄键松开时通知：若已捕获到手柄键则结束捕获</summary>
    public void NotifyAllReleased()
    {
        if (!_mappingCapturing || _pendingPad == 0) return;
        if (_captureMode == CaptureMode.MapTargetKey) return;
        EndMappingCapture();
    }

    /// <remarks>捕获期间吞掉按键事件，避免误触发表单操作；单独按修饰键只累积不结束</remarks>
    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        if (!_mappingCapturing) { base.OnKeyDown(e); return; }
        // 手柄目标模式只接受手柄输入，吞掉键盘事件避免误操作
        if (_captureMode == CaptureMode.MapTargetPad) { e.Handled = true; return; }
        var vk = (int)e.Key;
        if (KeySendService.IsModifier(vk))
        {
            _liveMods |= KeySendService.ModFlag(vk);
        }
        else
        {
            _pendingPad = 0;
            _pendingKey = vk;
            _pendingMods = _liveMods;
            if (_captureMode == CaptureMode.Mapping)
                MappingText.Text = KeySendService.Describe(vk, _liveMods);
            else if (_captureMode == CaptureMode.MapTargetKey)
                GamepadMapHintText.Text = KeySendService.Describe(vk, _liveMods);
        }
    }

    protected override void OnKeyUp(KeyRoutedEventArgs e)
    {
        if (!_mappingCapturing) { base.OnKeyUp(e); return; }
        if (_captureMode == CaptureMode.MapTargetPad) { e.Handled = true; return; }
        var vk = (int)e.Key;
        if (KeySendService.IsModifier(vk)) { _liveMods &= ~KeySendService.ModFlag(vk); return; }
        if (_pendingKey == vk) EndMappingCapture(); // 主键抬起即定格（此时修饰键仍按住，组合已记录）
    }

    // ---- 手柄映射：可视化手柄图编辑（按键热区参考 YeManCC 的 GamepadVisualizer）----

    private enum MapCalloutEdge { Left, Right, Top, Bottom }

    private sealed record MapCallout(MapZoneUi Zone, StackPanel Label);

    private const double MapCalloutGap = 8;

    /// <summary>创建一次按键热区，调整图示布局时保留鼠标和手柄的焦点。</summary>
    private void BuildGamepadMapDiagram()
    {
        _mapBaseImage = new Image
        {
            Source = new BitmapImage(new Uri("ms-appx:///Assets/gamepad-base.png")),
            Opacity = 0.72,
            IsHitTestVisible = false,
            Stretch = Stretch.Fill
        };
        GamepadMapCanvas.Children.Add(_mapBaseImage);

        foreach (var (btn, _, _, _, _, text, round) in ZoneLayout)
        {
            Microsoft.UI.Xaml.Shapes.Shape visual = round
                ? new Microsoft.UI.Xaml.Shapes.Ellipse()
                : new Microsoft.UI.Xaml.Shapes.Rectangle { RadiusX = 7, RadiusY = 7 };
            var label = new TextBlock
            {
                Text = text is "Select" ? "↔" : text is "Start" ? "☰" : text,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var content = new Grid();
            content.Children.Add(visual);
            content.Children.Add(label);

            var hit = new Button
            {
                Content = content,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                UseSystemFocusVisuals = false
            };
            var zone = new MapZoneUi { Button = btn, Hit = hit, Visual = visual, Label = label };
            hit.Click += (_, _) => SelectGamepadMapSource(zone.Button);
            GamepadMapCanvas.Children.Add(hit);
            _mapZones.Add(zone);
        }
    }

    /// <summary>选中、设置或删除映射后，同步更新手柄图和编辑面板。</summary>
    private void RefreshGamepadMapAll()
    {
        foreach (var zone in _mapZones)
        {
            var mapping = MapFor(zone.Button);
            var mapped = HasTarget(mapping);
            var selected = zone.Button == _selectedMapSource;
            zone.Visual.Fill = mapped ? MappedFillBrush : ZoneFillBrush;
            zone.Visual.Stroke = selected ? SelectedStrokeBrush : mapped ? MappedStrokeBrush : ZoneStrokeBrush;
            zone.Visual.StrokeThickness = selected ? 2.6 : 1.5;
            zone.Label.Foreground = mapped ? LabelMappedBrush : zone.Button switch
            {
                GamepadButtons.A => MapGreenBrush,
                GamepadButtons.B => MapRedBrush,
                GamepadButtons.X => MappedStrokeBrush,
                GamepadButtons.Y => SelectedStrokeBrush,
                _ => LabelBrush
            };
            var source = GamepadService.Describe(zone.Button);
            var name = mapped ? $"{source} → {TargetTextOf(mapping!)}" : source;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(zone.Hit, name);
            ToolTipService.SetToolTip(zone.Hit, name);
        }

        RefreshGamepadMapLayout();
        RefreshGamepadMapEditor();
        RebuildFormControls();
    }

    private void RefreshGamepadMapLayout()
    {
        if (GamepadMapRow.Visibility != Visibility.Visible || _mapZones.Count == 0) return;
        foreach (var element in _mapCallouts) GamepadMapCanvas.Children.Remove(element);
        _mapCallouts.Clear();

        var available = GamepadMapFields.ActualWidth;
        var width = Math.Clamp(available > 0 ? available : 560, 360, 680);
        var labelWidth = Math.Clamp(width * 0.205, 86, 128);
        var padLeft = labelWidth + 16;
        var padScale = (width - 2 * padLeft) / PadCanvasWidth;
        var padHeight = PadCanvasHeight * padScale;

        var groups = _mapZones.Select(zone => (Zone: zone, Mapping: MapFor(zone.Button)))
            .Where(item => HasTarget(item.Mapping))
            .ToLookup(item => MapCalloutSide(item.Zone.Button));

        MapCallout[] MakeCallouts(MapCalloutEdge edge)
        {
            var group = groups[edge];
            var horizontal = edge is MapCalloutEdge.Top or MapCalloutEdge.Bottom;
            var maxWidth = horizontal ? Math.Min(152, width / Math.Max(1, group.Count()) - 12) : labelWidth;
            var alignment = horizontal ? TextAlignment.Center
                : edge == MapCalloutEdge.Left ? TextAlignment.Right : TextAlignment.Left;
            return group.Select(item =>
            {
                var label = ControlHelp.CreateCalloutLabel(null, TargetTextOf(item.Mapping!), maxWidth, alignment);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(label,
                    Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
                label.Measure(new Windows.Foundation.Size(maxWidth, double.PositiveInfinity));
                return new MapCallout(item.Zone, label);
            }).ToArray();
        }

        var left = MakeCallouts(MapCalloutEdge.Left);
        var right = MakeCallouts(MapCalloutEdge.Right);
        var top = MakeCallouts(MapCalloutEdge.Top);
        var bottom = MakeCallouts(MapCalloutEdge.Bottom);

        var topHeight = HorizontalCalloutHeight(top);
        var bodyHeight = Math.Max(padHeight + 16, Math.Max(VerticalCalloutHeight(left), VerticalCalloutHeight(right)));
        var padTop = topHeight + (bodyHeight - padHeight) / 2;
        var bodyBottom = topHeight + bodyHeight;

        GamepadMapCanvas.Width = width;
        GamepadMapCanvas.Height = bodyBottom + HorizontalCalloutHeight(bottom);
        _mapBaseImage.Width = PadCanvasWidth * padScale;
        _mapBaseImage.Height = padHeight;
        Canvas.SetLeft(_mapBaseImage, padLeft);
        Canvas.SetTop(_mapBaseImage, padTop);
        PositionMapZones(padLeft, padTop, padScale);

        PlaceSideCallouts(left, leftSide: true, width, labelWidth, topHeight, bodyBottom);
        PlaceSideCallouts(right, leftSide: false, width, labelWidth, topHeight, bodyBottom);
        PlaceHorizontalCallouts(top, above: true, width, topHeight);
        PlaceHorizontalCallouts(bottom, above: false, width, bodyBottom);
    }

    private static MapCalloutEdge MapCalloutSide(GamepadButtons button) => button switch
    {
        GamepadButtons.Guide or GamepadButtons.View or GamepadButtons.Menu => MapCalloutEdge.Top,
        GamepadButtons.DPadRight or GamepadButtons.RightThumb => MapCalloutEdge.Bottom,
        GamepadButtons.LeftTrigger or GamepadButtons.LeftShoulder or GamepadButtons.LeftThumb
            or GamepadButtons.DPadUp or GamepadButtons.DPadLeft or GamepadButtons.DPadDown => MapCalloutEdge.Left,
        _ => MapCalloutEdge.Right
    };

    private static double VerticalCalloutHeight(MapCallout[] entries) =>
        entries.Sum(entry => entry.Label.DesiredSize.Height) + Math.Max(0, entries.Length - 1) * MapCalloutGap;

    private static double HorizontalCalloutHeight(MapCallout[] entries) =>
        entries.Length == 0 ? 0 : entries.Max(entry => entry.Label.DesiredSize.Height) + 16;

    private void PositionMapZones(double offsetX, double offsetY, double scale)
    {
        for (var i = 0; i < _mapZones.Count; i++)
        {
            var zone = _mapZones[i];
            var (btn, x, y, w, h, _, round) = ZoneLayout[i];
            var cx = x + w / 2;
            var cy = y + h / 2;
            zone.Center = new Windows.Foundation.Point(offsetX + cx * scale, offsetY + cy * scale);

            // 窄图上的热区可以外扩，但不能盖住相邻键的中心。
            var clearance = ZoneLayout.Where(other => other.Btn != btn).Min(other =>
                Math.Max(Math.Abs(cx - other.X - other.W / 2) - w / 2,
                         Math.Abs(cy - other.Y - other.H / 2) - h / 2));
            var hitPad = btn is GamepadButtons.LeftTrigger or GamepadButtons.RightTrigger
                or GamepadButtons.LeftShoulder or GamepadButtons.RightShoulder ? ShoulderHitPadding : ZoneHitPadding;
            var padding = Math.Clamp(clearance * scale - 1, 0, hitPad);

            zone.Visual.Width = w * scale;
            zone.Visual.Height = h * scale;
            zone.Label.FontSize = Math.Clamp(h * scale * 0.54, 8, 15);
            var content = (Grid)zone.Hit.Content;
            content.Width = zone.Hit.Width = zone.Visual.Width + padding * 2;
            content.Height = zone.Hit.Height = zone.Visual.Height + padding * 2;
            zone.Hit.CornerRadius = new CornerRadius(round ? zone.Hit.Width / 2 : 5);
            Canvas.SetLeft(zone.Hit, zone.Center.X - zone.Hit.Width / 2);
            Canvas.SetTop(zone.Hit, zone.Center.Y - zone.Hit.Height / 2);
        }
    }

    private void PlaceSideCallouts(MapCallout[] entries, bool leftSide, double width, double labelWidth,
        double top, double bottom)
    {
        var remaining = VerticalCalloutHeight(entries);
        var labelX = leftSide ? 0 : width - labelWidth;
        var lineX = leftSide ? labelWidth + 4 : labelX - 4;
        var elbowX = leftSide ? lineX + 10 : lineX - 10;
        foreach (var entry in entries.OrderBy(entry => entry.Zone.Center.Y))
        {
            var y = Math.Clamp(entry.Zone.Center.Y - 10, top, Math.Max(top, bottom - remaining));
            var lineY = y + 10;
            AddMapCallout(entry, labelX, y, new(lineX, lineY), new(elbowX, lineY), entry.Zone.Center);
            top = y + entry.Label.DesiredSize.Height + MapCalloutGap;
            remaining -= entry.Label.DesiredSize.Height + MapCalloutGap;
        }
    }

    private void PlaceHorizontalCallouts(MapCallout[] entries, bool above, double width, double edge)
    {
        var ordered = entries.OrderBy(entry => entry.Zone.Center.X).ToArray();
        for (var i = 0; i < ordered.Length; i++)
        {
            var entry = ordered[i];
            var labelWidth = entry.Label.Width;
            var x = ordered.Length == 1
                ? Math.Clamp(entry.Zone.Center.X, labelWidth / 2, width - labelWidth / 2)
                : (i + 0.5) * width / ordered.Length;
            var y = above ? edge - 16 - entry.Label.DesiredSize.Height : edge + 13;
            var lineY = above ? edge - 13 : edge + 9;
            AddMapCallout(entry, x - labelWidth / 2, y, new(x, lineY),
                new(x, above ? edge + 2 : edge - 3), entry.Zone.Center);
        }
    }

    private void AddMapCallout(MapCallout entry, double x, double y, params Windows.Foundation.Point[] points)
    {
        var line = ControlHelp.CreateCalloutLine(points);
        Canvas.SetLeft(entry.Label, x);
        Canvas.SetTop(entry.Label, y);
        GamepadMapCanvas.Children.Insert(1, line);
        GamepadMapCanvas.Children.Add(entry.Label);
        _mapCallouts.Add(line);
        _mapCallouts.Add(entry.Label);
    }

    /// <summary>刷新输出编辑面板：仅在选中某个手柄键后显示</summary>
    private void RefreshGamepadMapEditor()
    {
        GamepadMapEditorPrompt.Visibility = _selectedMapSource == GamepadButtons.None ? Visibility.Visible : Visibility.Collapsed;
        if (_selectedMapSource == GamepadButtons.None)
        {
            GamepadMapEditor.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            return;
        }
        GamepadMapEditor.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        var m = MapFor(_selectedMapSource);
        GamepadMapEditorTitle.Text = $"已选手柄键：{GamepadService.Describe(_selectedMapSource)}"
            + (m is null ? "（尚未设置输出）" : $" → {TargetTextOf(m)}");
        GamepadMapKeyRadio.IsChecked = m is null || m.TargetKind == MappingTargetKind.Key;
        GamepadMapMouseRadio.IsChecked = m?.TargetKind == MappingTargetKind.Mouse;
        GamepadMapPadRadio.IsChecked = m?.TargetKind == MappingTargetKind.Pad;
        GamepadMapCaptureButton.Content = m is null
            ? "设置键盘键…"
            : m.TargetKind switch
            {
                MappingTargetKind.Mouse => "切换鼠标键",
                MappingTargetKind.Pad => "设置手柄键…",
                _ => "设置键盘键…"
            };
        // 只有输出类型为键盘时才显示"显示键盘"（鼠标/手柄输出用不到键盘）
        GamepadMapKeyboardButton.Visibility = m is null || m.TargetKind == MappingTargetKind.Key
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;
        GamepadMapDeleteButton.IsEnabled = m is not null;
    }

    /// <summary>取某手柄键的映射（未设置返回 null）</summary>
    private GamepadMapping? MapFor(GamepadButtons btn)
        => _pendingGamepadMappings?.FirstOrDefault(m => m.Source == btn);

    /// <summary>取当前选中手柄键的映射；不存在则新建（默认键盘输出）</summary>
    private GamepadMapping? EnsureMap()
    {
        if (_selectedMapSource == GamepadButtons.None) return null;
        var m = MapFor(_selectedMapSource);
        if (m is null)
        {
            m = new GamepadMapping { Source = _selectedMapSource, TargetKind = MappingTargetKind.Key };
            _pendingGamepadMappings ??= [];
            _pendingGamepadMappings.Add(m);
        }
        return m;
    }

    /// <summary>该映射是否已设好输出（未设好的只在编辑期存在：不保存、图上也不算"已映射"）</summary>
    private static bool HasTarget(GamepadMapping? m)
    {
        if (m is null) return false;
        return m.TargetKind switch
        {
            MappingTargetKind.Mouse => m.TargetMouse != 0,
            MappingTargetKind.Pad => m.TargetPad != GamepadButtons.None,
            _ => m.TargetKey != 0
        };
    }

    /// <summary>目标文案：键盘键 / 鼠标键 / 手柄键（未设置显示对应提示）</summary>
    private static string TargetTextOf(GamepadMapping m) => m.TargetKind switch
    {
        MappingTargetKind.Mouse => KeySendService.MouseLabel(m.TargetMouse),
        MappingTargetKind.Pad => m.TargetPad == GamepadButtons.None ? "未设置手柄键" : GamepadService.Describe(m.TargetPad),
        _ => m.TargetKey == 0 ? "未设置键盘键" : KeySendService.Describe(m.TargetKey, m.TargetMods)
    };

    /// <summary>选中手柄图上的某个键：展开其输出编辑面板（映射在首次设置输出时才真正创建）</summary>
    private void SelectGamepadMapSource(GamepadButtons btn)
    {
        _selectedMapSource = btn;
        GamepadMapHintBox.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        RefreshGamepadMapAll();
        var zone = _mapZones.FirstOrDefault(z => z.Button == btn);
        if (zone is not null)
        {
            var index = Array.IndexOf(_formControls, zone.Hit);
            if (index >= 0) _formIndex = index;
            FocusForm(_formIndex);
        }
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_selectedMapSource == btn && GamepadMapEditor.Visibility == Visibility.Visible)
                GamepadMapEditor.StartBringIntoView();
        });
    }

    private void OnGamepadMapKindClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => ApplyGamepadMapKind(sender);

    /// <summary>切换选中手柄键的输出类型（键盘/鼠标/手柄）</summary>
    private void ApplyGamepadMapKind(object sender)
    {
        var kind = ReferenceEquals(sender, GamepadMapMouseRadio) ? MappingTargetKind.Mouse
            : ReferenceEquals(sender, GamepadMapPadRadio) ? MappingTargetKind.Pad
            : MappingTargetKind.Key;
        var m = EnsureMap();
        if (m is not null) m.TargetKind = kind;
        RefreshGamepadMapAll();
    }

    private void OnGamepadMapCaptureClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => DoGamepadMapCapture();

    /// <summary>手柄映射编辑："显示键盘"→ 打开本程序的屏幕键盘（触屏点选目标键位用）</summary>
    private void OnGamepadMapKeyboardClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        => OnScreenKeyboard.ShowLast();

    /// <summary>设置/切换选中手柄键的输出：鼠标输出循环切换按键，键盘/手柄输出进入按键捕获</summary>
    private void DoGamepadMapCapture()
    {
        var m = EnsureMap();
        if (m is null) return;
        switch (m.TargetKind)
        {
            case MappingTargetKind.Mouse:
                var pos = Array.IndexOf(MouseOrder, m.TargetMouse);
                m.TargetMouse = MouseOrder[(pos + 1) % MouseOrder.Length]; // pos=-1 时取第一个
                RefreshGamepadMapAll();
                break;
            case MappingTargetKind.Pad:
                StartCapture(CaptureMode.MapTargetPad, m);
                break;
            default:
                StartCapture(CaptureMode.MapTargetKey, m);
                break;
        }
    }

    private void OnGamepadMapDeleteClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => DoGamepadMapDelete();

    /// <summary>删除选中手柄键的映射</summary>
    private void DoGamepadMapDelete()
    {
        var m = MapFor(_selectedMapSource);
        if (m is null) return;
        _pendingGamepadMappings?.Remove(m);
        RefreshGamepadMapAll();
    }


    /// <remarks>切走页面时结束捕获，避免 MainWindow 仍向本页转发原始按键</remarks>
    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _appearancePreviewReady = false;
        SlideshowService.CurrentChanged -= OnAppearancePhotoChanged;
        CloseWidgetChoice(restoreFocus: false);
        _optiCaptureUpdateCancellation?.Cancel();
        _mappingCapturing = false;
        _captureMapping = null;
        _captureMode = CaptureMode.Mapping;
        GamepadMapHintBox.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        App.Main?.KeyboardHook.SetSuspended(false); // 捕获中途离开页面时恢复呼出键
    }

    // ---- 浏览模式 ----

    private void EnterBrowse(BrowseMode mode)
    {
        _browsing = true;
        _browseMode = mode;
        UpdateEditCategoryTabs();
        UpdateEditPageNavigation();
        FormScroll.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        FooterBar.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed; // 选文件时页脚让位给列表
        _glow?.Hide(); // 表单被遮住后不能留下上一次的光标光晕
        _editingText = false;
        BrowsePanel.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        PlayBrowseCardEnter();
        PageTitle.Text = mode switch
        {
            BrowseMode.Icon => "选择图标（exe / ico / 图片）",
            BrowseMode.Cover => "选择磁贴图片（png / jpg / bmp…）",
            BrowseMode.Folder => "选择文件夹",
            _ => "选择程序（.exe）"
        };
        HintBar.TouchMode = true;
        HintBar.SetHints(mode is BrowseMode.Folder
            ? "DPAD:选择|A:进入/选中|B:返回"
            : "DPAD:选择|A:进入/确认|B:返回");
        BrowseFilter.Text = mode switch
        {
            BrowseMode.Icon => "只列出可执行文件与图片（.exe / .ico / .png / .jpg …），进入文件夹继续浏览",
            BrowseMode.Cover => "只列出图片文件（.png / .jpg / .bmp …），进入文件夹继续浏览",
            BrowseMode.Folder => "A 进入文件夹，选择列表中的“选择当前文件夹”后按 A 确认",
            _ => "只列出可执行程序（.exe），进入文件夹继续浏览"
        };
        ShowDrives();
    }

    /// <summary>浏览起点：磁盘列表（选择磁盘后进入）</summary>
    private void ShowDrives()
    {
        _currentDir = "";
        BrowseTitle.Text = "此电脑";
        PathText.Text = "选择磁盘后进入";
        FileList.ItemsSource = null;

        var drives = new List<FileEntry>();
        try
        {
            foreach (var d in DriveInfo.GetDrives().OrderBy(d => d.Name))
            {
                try { if (!d.IsReady) continue; } catch { continue; }
                drives.Add(new FileEntry(DriveLabel(d), d.RootDirectory.FullName, true, false, IsDrive: true));
            }
        }
        catch { /* 枚举失败的磁盘跳过 */ }

        FileList.ItemsSource = drives;
        BrowseSummary.Text = drives.Count == 0 ? "" : $"{drives.Count} 个磁盘";
        BrowseEmpty.Visibility = drives.Count == 0
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;
        try { if (drives.Count > 0) FileList.SelectedIndex = 0; } catch { }
    }

    private static string DriveLabel(DriveInfo d)
    {
        var type = d.DriveType switch
        {
            DriveType.Removable => "可移动磁盘",
            DriveType.Network => "网络驱动器",
            DriveType.CDRom => "光驱",
            _ => "本地磁盘"
        };
        var label = d.VolumeLabel?.Trim();
        var root = d.Name.TrimEnd('\\');
        return string.IsNullOrEmpty(label) ? $"{type} ({root})" : $"{label} ({root})";
    }

    /// <summary>编辑页标题：小组件显示"组件设置"，自定义磁贴显示"项目编辑"，其余保持各自标题；副标题为对应英文标签</summary>
    private void ApplyEditPageTitle()
    {
        var (title, subtitle) = _editing is null ? ("添加快捷项", "NEW SHORTCUT")
            : _isGroup ? ("编辑磁贴组", "TILE GROUP")
            : _isWidget && _editing.WidgetKind == WidgetKind.Drawer ? ("编辑磁贴抽屉", "DRAWER")
            : _isWidget ? ("组件设置", "WIDGET SETTINGS")
            : ("项目编辑", "ITEM EDIT");
        PageTitle.Text = title;
        PageSubtitle.Text = subtitle;
    }

    /// <summary>浏览卡片从下方弹上来（和卡片切换同一套缓动）</summary>
    private void PlayBrowseCardEnter()
    {
        if (BrowseCard is null || BrowseCardTransform is null) return;
        BrowseCard.Opacity = 0;
        BrowseCardTransform.TranslateY = 320;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var sb = new Storyboard();
        AddAnim(sb, BrowseCardTransform, "TranslateY", 320, 0, 300, ease);
        AddAnim(sb, BrowseCard, "Opacity", 0, 1, 190, ease);
        _ = RunStoryboardAsync(sb);
    }

    /// <summary>浏览卡片落回下方（和弹出对称；落完把面板藏掉并复位变换）</summary>
    private async void PlayBrowseCardExit()
    {
        if (BrowseCard is null || BrowseCardTransform is null || BrowsePanel.Visibility != Microsoft.UI.Xaml.Visibility.Visible)
        {
            BrowsePanel.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            return;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var sb = new Storyboard();
        AddAnim(sb, BrowseCardTransform, "TranslateY", 0, 320, 210, ease);
        AddAnim(sb, BrowseCard, "Opacity", 1, 0, 170, ease);
        await RunStoryboardAsync(sb);
        BrowsePanel.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        BrowseCardTransform.TranslateY = 0;
        BrowseCard.Opacity = 1;
    }

    private void ExitBrowse()
    {
        _browsing = false;
        _pickingPhotoFolder = false; // 取消浏览时同样复位，避免影响下次普通文件夹选择
        _pickingBackupFolder = false;
        _pickingFtSendFolder = false;
        _pickingFtRecvFolder = false;
        _pickingLosslessPath = false;
        _pickingRtssDirectory = false;
        // 卡片先往下落（落完再隐藏），表单立刻恢复，和弹出动画对称
        PlayBrowseCardExit();
        FormScroll.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        FooterBar.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        RefreshPages();
        ApplyEditPageTitle();
        // 弹窗提示条始终使用可点按的胶囊样式（表单、浏览两种模式保持一致）
        HintBar.TouchMode = true;
        HintBar.SetHints("DPAD:选择|A:确认/切换|B:返回");
        FocusForm(_formIndex);
    }

    private void ActivateEntry(FileEntry entry)
    {
        if (entry.IsSelectCurrent) SelectFolder(_currentDir);
        else if (entry.IsParent) GoParent();
        else if (entry.IsFolder) NavigateTo(entry.Path);
        else if (_browseMode == BrowseMode.Cover) _ = SelectCover(entry);
        else if (_browseMode == BrowseMode.Icon) SelectIcon(entry);
        else if (_pickingLosslessPath) SelectLosslessExe(entry);
        else SelectExe(entry);
    }

    /// <summary>触屏点击列表项：与手柄 A 键行为一致</summary>
    private void OnFileListItemClick(object sender, ItemClickEventArgs e)
    {
        if (!_browsing || e.ClickedItem is not FileEntry entry) return;
        ActivateEntry(entry);
    }

    /// <summary>拖入项悬停在浏览面板：接受文件系统拖拽</summary>
    private void OnBrowseDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "跳转到拖入的位置";
        e.DragUIOverride.IsCaptionVisible = true;
    }

    /// <summary>拖入文件夹 → 直接进入；拖入文件 → 进入所在目录并选中该文件</summary>
    private async void OnBrowseDrop(object sender, DragEventArgs e)
    {
        if (!_browsing || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var path = items.FirstOrDefault()?.Path;
            if (string.IsNullOrEmpty(path)) return;
            if (Directory.Exists(path))
            {
                NavigateTo(path);
                return;
            }
            var parent = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                NavigateTo(parent, path);
        }
        catch { /* 拖入项不可读（虚拟项目等）时忽略 */ }
    }

    private void HandleBrowse(GamepadButtons b)
    {
        // B/View 优先处理：空目录也要能返回
        if (b.HasFlag(GamepadButtons.B) || b.HasFlag(GamepadButtons.View))
        {
            ExitBrowse();
            return;
        }

        var count = FileList.Items.Count;
        if (count == 0) return;
        var sel = FileList.SelectedIndex < 0 ? 0 : FileList.SelectedIndex;

        if (b.HasFlag(GamepadButtons.DPadUp)) sel = Math.Max(0, sel - 1);
        else if (b.HasFlag(GamepadButtons.DPadDown)) sel = Math.Min(count - 1, sel + 1);
        FileList.SelectedIndex = sel;
        // 只靠列表选中高亮表示位置：再给列表/条目设焦点会额外叠一圈系统焦点框（两层选框）
        FocusRing.HideCurrent(XamlRoot);
        if (FileList.SelectedItem != null)
            FileList.ScrollIntoView(FileList.SelectedItem);

        if (b.HasFlag(GamepadButtons.A) && FileList.SelectedItem is FileEntry entry)
            ActivateEntry(entry);
    }

    private async void NavigateTo(string dir, string? selectPath = null)
    {
        _currentDir = dir;
        var folderName = System.IO.Path.GetFileName(dir.TrimEnd('\\', '/'));
        BrowseTitle.Text = string.IsNullOrEmpty(folderName) ? dir : folderName;
        PathText.Text = dir;
        FileList.ItemsSource = null;

        var mode = _browseMode;
        // 目录枚举放后台线程，避免大目录阻塞 UI（卡死）
        var entries = await Task.Run(() =>
        {
            var list = new List<FileEntry>();
            // 各浏览用途对应的文件通配（文件夹模式只列目录）
            var patterns = mode switch
            {
                BrowseMode.Icon => new[] { "*.exe", "*.ico", "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif" },
                BrowseMode.Cover => new[] { "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp" },
                BrowseMode.Folder => [],
                _ => new[] { "*.exe" }
            };
            try
            {
                var parent = Directory.GetParent(dir);
                if (parent != null)
                    list.Add(new FileEntry("上一级", parent.FullName, true, true));

                if (mode is BrowseMode.Folder)
                {
                    var curName = Path.GetFileName(dir);
                    list.Add(new FileEntry(
                        string.IsNullOrEmpty(curName) ? dir : $"✔ 选择当前文件夹：{curName}",
                        dir, false, false, IsSelectCurrent: true));
                }

                foreach (var d in Directory.EnumerateDirectories(dir)
                             .Where(d => !IsHidden(d))
                             .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
                    list.Add(new FileEntry(Path.GetFileName(d), d, true, false));

                foreach (var pattern in patterns)
                    foreach (var f in Directory.EnumerateFiles(dir, pattern)
                                 .Where(f => !IsHidden(f))
                                 .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
                        list.Add(new FileEntry(Path.GetFileNameWithoutExtension(f), f, false, false));
                list = list.DistinctBy(e => e.Path).ToList();
            }
            catch { /* 无权限目录：显示已收集到的条目 */ }
            return list;
        });

        if (_currentDir != dir || _browseMode != mode) return; // 期间已切换状态，丢弃过期结果

        FileList.ItemsSource = entries;
        // 卡片头部统计 + 空目录占位
        var dirCount = entries.Count(e => e.IsFolder && !e.IsParent);
        var fileCount = entries.Count(e => !e.IsFolder && !e.IsParent && !e.IsSelectCurrent);
        BrowseSummary.Text = dirCount == 0 && fileCount == 0
            ? ""
            : $"{dirCount} 个文件夹 · {fileCount} 个文件";
        BrowseEmpty.Visibility = entries.Count == 0
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;
        // 越界防护：只有存在"上一级"且还有其他条目时才选到第 2 项；
        // Items 可能尚未同步到控件，设置失败不影响浏览
        try
        {
            var dropped = selectPath == null ? -1
                : entries.FindIndex(e => string.Equals(e.Path, selectPath, StringComparison.OrdinalIgnoreCase));
            if (dropped >= 0) FileList.SelectedIndex = dropped;
            else if (entries.Count > 0)
                FileList.SelectedIndex = entries[0].IsParent && entries.Count > 1 ? 1 : 0;
            if (FileList.SelectedItem != null) FileList.ScrollIntoView(FileList.SelectedItem);
        }
        catch { }
    }

    private static bool IsHidden(string path)
    {
        // junction/特殊系统项上 GetAttributes 会抛异常，必须就地吞掉
        try { return (File.GetAttributes(path) & FileAttributes.Hidden) != 0; }
        catch { return false; }
    }

    private void GoParent()
    {
        var parent = Directory.GetParent(_currentDir);
        // 位于磁盘根目录时"上一级"回到磁盘列表
        if (parent == null) ShowDrives();
        else NavigateTo(parent.FullName);
    }

    private void SelectExe(FileEntry entry)
    {
        TargetBox.Text = entry.Path;
        if (string.IsNullOrWhiteSpace(NameBox.Text)) NameBox.Text = entry.Name;
        AppRadio.IsChecked = true;
        ExitBrowse();
    }

    /// <summary>小黄鸭选程序：只记录到 _pendingLosslessPath，不改 TargetBox/类型（Target 是组件标识）</summary>
    private void SelectLosslessExe(FileEntry entry)
    {
        _pendingLosslessPath = entry.Path;
        MarkDirty();
        LosslessPathText.Text = entry.Path;
        _pickingLosslessPath = false;
        ExitBrowse();
    }

    /// <summary>选文件夹：填入当前浏览目录并置类型为文件夹</summary>
    private void SelectFolder(string dir)
    {
        if (_pickingRtssDirectory)
        {
            _pendingRtssDirectory = dir;
            PerfRtssDirectoryBox.Text = dir;
            _pickingRtssDirectory = false;
            ExitBrowse();
            return;
        }
        // 游戏存档选目标文件夹：只记录到 _pendingBackupFolder，不改 TargetBox/类型（Target 是组件标识）
        if (_pickingBackupFolder)
        {
            _pendingBackupFolder = dir;
            MarkDirty();
            BackupFolderText.Text = dir;
            _pickingBackupFolder = false;
            ExitBrowse();
            return;
        }
        // 图片组选定向文件夹：只记录到 _pendingPhotoFolder，不改 TargetBox/类型（Target 是组件标识）
        if (_pickingPhotoFolder)
        {
            _pendingPhotoFolder = dir;
            MarkDirty();
            PhotoFolderText.Text = dir;
            _pickingPhotoFolder = false;
            ExitBrowse();
            return;
        }
        // 文件传输选可发送目录：只记录到 _pendingFtSendFolder，不改 TargetBox/类型
        if (_pickingFtSendFolder)
        {
            _pendingFtSendFolder = dir;
            MarkDirty();
            FtSendFolderText.Text = dir;
            _pickingFtSendFolder = false;
            ExitBrowse();
            return;
        }
        // 文件传输选接收目录：只记录到 _pendingFtRecvFolder，不改 TargetBox/类型
        if (_pickingFtRecvFolder)
        {
            _pendingFtRecvFolder = dir;
            MarkDirty();
            FtRecvFolderText.Text = dir;
            _pickingFtRecvFolder = false;
            ExitBrowse();
            return;
        }
        TargetBox.Text = dir;
        if (string.IsNullOrWhiteSpace(NameBox.Text))
            NameBox.Text = Path.GetFileName(dir) is { Length: > 0 } n ? n : dir;
        FolderRadio.IsChecked = true;
        ExitBrowse();
    }

    /// <summary>选图标：提取/复制为 PNG 并更新预览（保存时才落盘到配置）</summary>
    private async void SelectIcon(FileEntry entry)
    {
        PageTitle.Text = "正在提取图标…";
        var fileName = await IconExtractService.ExtractAsync(entry.Path);
        if (fileName != null)
        {
            _pendingIcon = fileName;
            MarkDirty();
            ShowPreview(fileName);
        }
        ExitBrowse();
    }

    /// <summary>选磁贴背景图片：复制为 PNG 并更新预览（保存时才落盘到配置）</summary>
    private async Task SelectCover(FileEntry entry)
    {
        PageTitle.Text = "正在处理图片…";
        var fileName = await IconExtractService.ExtractAsync(entry.Path);
        if (fileName != null)
        {
            _pendingCover = fileName;
            MarkDirty();
            ShowCoverPreview(fileName);
        }
        ExitBrowse();
    }

    /// <summary>清除磁贴背景图片（恢复图标+名称显示）</summary>
    private void ClearCover()
    {
        _pendingCover = "";
        MarkDirty();
        ShowCoverPreview(null);
    }

    /// <summary>表单磁贴图片预览</summary>
    private void ShowCoverPreview(string? coverFile)
    {
        var path = coverFile == null ? null : Path.Combine(LaunchItem.IconsDir, coverFile);
        if (path != null && File.Exists(path))
        {
            try { CoverPreviewImage.Source = new BitmapImage(new Uri(path)); } catch { }
            CoverPreviewImage.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            CoverPreviewGlyph.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            CoverClearButton.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        }
        else
        {
            CoverPreviewImage.Source = null;
            CoverPreviewImage.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            CoverPreviewGlyph.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            CoverClearButton.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        }
        RebuildFormControls();
    }

    /// <summary>表单图标预览</summary>
    private void ShowPreview(string? iconFile)
    {
        var path = iconFile == null ? null : Path.Combine(LaunchItem.IconsDir, iconFile);
        if (path != null && File.Exists(path))
        {
            PreviewImage.Source = new BitmapImage(new Uri(path));
            PreviewImage.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            PreviewGlyph.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        }
        else
        {
            PreviewImage.Source = null;
            PreviewImage.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            PreviewGlyph.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
            PreviewGlyph.Glyph = UrlRadio.IsChecked == true ? "\uE774"
                : FolderRadio.IsChecked == true ? "\uE8B7" : "\uE7F8";
        }
        UpdateAppearancePreview();
    }
}
