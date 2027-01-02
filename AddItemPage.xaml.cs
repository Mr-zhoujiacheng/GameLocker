using System.Linq;
using GameLocker.Controls;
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
    private static SolidColorBrush UnknownBrush => LauncherPageTheme.MutedInk;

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

    /// <summary>用户是否手动切过页：没切过时始终显示第一张可见页</summary>
    private bool _pageSwitchedByUser;
    /// <summary>当前可用的分类页，根据条目类型和可见内容确定</summary>
    private readonly List<int> _visiblePages = [0];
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

    // ---- 映射小组件的按键捕获状态（实现 ISettingsGamepad，MainWindow 据此转发原始手柄按键） ----

    /// <summary>是否处于映射按键捕获模式</summary>
    public bool IsCapturing => _mappingCapturing || _calibratingBackButton != GamepadButtons.None;
    private bool _mappingCapturing;
    /// <summary>本次捕获/编辑得到的手柄键（0=未映射手柄键）</summary>
    private int _pendingPad;
    /// <summary>本次捕获/编辑得到的键盘虚拟键码（0=未映射键盘键）</summary>
    private int _pendingKey;
    /// <summary>本次捕获/编辑得到的键盘修饰键标志</summary>
    private int _pendingMods;
    /// <summary>捕获过程中实时累积的修饰键状态（键盘按键按住期间）</summary>
    private int _liveMods;
    private int _soloModifierVk;
    private int _soloModifierMods;
    private int _savedMappingPad;
    private int _savedMappingKey;
    private int _savedMappingMods;
    private long _captureStartedAtMs;

    // ---- 手柄映射小组件：可视化手柄编辑状态 ----

    /// <summary>捕获模式：区分映射小组件捕获与手柄映射的目标捕获</summary>
    private enum CaptureMode { Mapping, MapSource, MapTargetKey, MapTargetPad }
    private CaptureMode _captureMode = CaptureMode.Mapping;
    /// <summary>当前正在捕获的映射（手柄映射捕获时用；映射小组件捕获为 null）</summary>
    private GamepadMapping? _captureMapping;

    /// <summary>本次会话编辑的映射列表（深拷贝；保存时写回 item.GamepadMappings）</summary>
    private List<GamepadMapping>? _pendingGamepadMappings;

    /// <summary>手柄图上当前选中的源手柄键（None=未选中，此时编辑面板收起）</summary>
    private GamepadButtons _selectedMapSource = GamepadButtons.None;

    private readonly GamepadMapDiagram _gamepadMapDiagram;
    private GamepadButtons _calibratingBackButton;

    /// <summary>卡片上边距，单分类时保留常规间距，也用于计算卡片最小高度</summary>
    private double _cardTopInset = 18;

    // 手柄导航光标描边（白色 0xCC，与全局卡片式控件的光标高亮一致）
    private readonly Microsoft.UI.Xaml.Media.SolidColorBrush CursorBrush = LauncherPageTheme.Accent;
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
        if (Content is Panel root) _glow = SelectionGlow.Attach(root, SelectionGlow.GlowProfile.Compact, themeBrush: LauncherPageTheme.Accent);
        _dockAdd = PendingDockAdd;
        PendingDockAdd = false;
        _perfSeparateCardBorder = PerfSeparateCard.BorderBrush;
        // 用户第一次真实交互（焦点进入 / 指针 / 键盘）之后才开始记录"未保存改动"；手柄在 HandleGamepad 里解除
        AddHandler(PointerPressedEvent, new PointerEventHandler(OnPagePointerPressed), true);
        Loaded += (_, _) => WireFieldKeyboardButtons();
        GotFocus += OnPageGotFocus;
        KeyDown += (_, _) => _suppressDirty = false;
        PreviewKeyDown += OnCapturePreviewKeyDown;
        PreviewKeyUp += OnCapturePreviewKeyUp;
        // 触屏滚动指示条：滚动与尺寸变化时重算；滚动停下后再把光标光晕贴一次
        FormScroll.ViewChanged += (_, _) => OnFormScrollChanged();
        HintBar.CanTapHeaderHint = key => _browsing || (_isWidget && key is "LB" or "RB");
        HintBar.HintTapped += key =>
        {
            if (_browsing)
                HandleBrowse(Controls.GamepadHintBar.ToGamepadButtons(key));
            else if (_isWidget && (key is "LB" or "RB"))
                HandleForm(Controls.GamepadHintBar.ToGamepadButtons(key));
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
        MonAlwaysOnToggle.Toggled += (_, _) => UpdateMonAlwaysOnVisual();
        UpdateMonAlwaysOnVisual();
        _gamepadMapDiagram = new(_widgetMapCanvas, forceDarkStageInk: true);
        HandheldBackTakeoverService.StateChanged += OnWidgetBackTakeoverStateChanged;
        Unloaded += (_, _) => HandheldBackTakeoverService.StateChanged -= OnWidgetBackTakeoverStateChanged;
        InitializeWidgetMapping();
        _gamepadMapDiagram.SourceSelected += SelectGamepadMapSource;
        var mapLayoutQueued = false;
        GamepadMapFields.SizeChanged += (_, args) =>
        {
            if (Math.Abs(args.NewSize.Width - args.PreviousSize.Width) < 1 || mapLayoutQueued) return;
            mapLayoutQueued = true;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
            {
                mapLayoutQueued = false;
                if (GamepadMapFields.IsLoaded) RefreshGamepadMapLayout();
            });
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
        EditHeader.Width = FormPanel.Width;
        LayoutAppearance(FormPanel.Width);
        LayoutProjectSettings(FormPanel.Width);
        EditPageNavigation.Width = FormPanel.Width;
        LayoutWidgetSettings(FormPanel.Width);
        // LayoutWidgetSettings handles LosslessRow responsive grids.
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
        // 先按当前内容刷新页签和页面显隐，再重建导航序列。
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
        // 小黄鸭：顶部按钮 + 引擎选择 + 对应引擎的参数项
        if (LosslessRow.Visibility == vis)
        {
            if (LosslessOpenAppButton.Visibility == vis) list.Add(LosslessOpenAppButton);
            if (FrayxelSdkRestoreButton.Visibility == vis) list.Add(FrayxelSdkRestoreButton);
            if (FrayxelSdkUpdateButton.Visibility == vis) list.Add(FrayxelSdkUpdateButton);
            list.Add(LosslessEngineCombo);
            if (LosslessFrayxelSection.Visibility == vis)
            {
                list.Add(FrayxelQualityCombo);
                list.Add(FrayxelModeCombo);
                if (FrayxelMultPanel.Visibility == vis) list.Add(FrayxelMultSlider);
                if (FrayxelTargetPanel.Visibility == vis) list.Add(FrayxelTargetSlider);
                list.Add(FrayxelHdrSwitch);
                list.Add(FrayxelTearingSwitch);
                list.Add(FrayxelCursorSwitch);
            }
            else
            {
                list.Add(LosslessBrowseButton);
                list.Add(LosslessClearButton);
                list.Add(LosslessProfileCombo);
                list.Add(LosslessFgAlgoCombo);
                list.Add(LosslessFgModeCombo);
                if (LosslessFgMultPanel.Visibility == vis) list.Add(LosslessFgMultSlider);
                if (LosslessFgTargetPanel.Visibility == vis) list.Add(LosslessFgTargetSlider);
                list.Add(LosslessFlowScaleSlider);
                list.Add(LosslessFgPerfSwitch);
                list.Add(LosslessScalingTypeCombo);
                list.Add(LosslessScalingModeCombo);
                list.Add(LosslessSharpnessSlider);
                list.Add(LosslessCaptureApiCombo);
                list.Add(LosslessSyncModeCombo);
                list.Add(LosslessQueueTargetCombo);
                list.Add(LosslessMaxLatencyCombo);
                list.Add(LosslessHdrSwitch);
                list.Add(LosslessGsyncSwitch);
                list.Add(LosslessDrawFpsSwitch);
                list.Add(LosslessClipCursorSwitch);
                list.Add(LosslessMultiDisplaySwitch);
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
        // 性能监控：悬浮条样式 / 大小 / 配色（组合色）
        if (MonitorRow.Visibility == vis)
        {
            list.Add(MonLayoutHorizontal);
            list.Add(MonLayoutVertical);
            list.Add(MonSizeMinus);
            list.Add(MonSizePlus);
            list.Add(MonColorDefault);
            list.Add(MonColorNeon);
            list.Add(MonColorIce);
            list.Add(MonColorSunset);
            list.Add(MonColorAurora);
            list.Add(MonColorMono);
            list.Add(MonAlwaysOnToggle);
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
        // 系统优化：主页按 A 触发动作
        if (SystemOptimizerRow.Visibility == vis)
        {
            list.Add(SysOptActCleanMem);
            list.Add(SysOptActCleanTemp);
            list.Add(SysOptActFlushDns);
            list.Add(SysOptActDeepClean);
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
            if (BackupCloudPanel.Visibility == vis)
                list.AddRange([TianyiProviderRadio, BaiduProviderRadio, CloudLoginButton, CloudLogoutButton,
                    CloudTestButton, CloudRootBox, CloudSaveButton]);
            list.Add(Keep3Radio);
            list.Add(Keep5Radio);
            list.Add(Keep10Radio);
        }
        // 手柄映射小组件：手柄图上的每个按键/背键热区；选中某个键后再加入其输出类型/捕获/背键校准/删除
        if (GamepadMapRow.Visibility == vis)
        {
            list.Add(GamepadMapPick);
            foreach (var zone in _gamepadMapDiagram.Zones)
                list.Add(zone.Hit);
            list.Add(GamepadMapExtra);
            if (GamepadMapPresets.Visibility == vis) list.AddRange(GamepadMapPresets.Children.OfType<Button>());
            list.AddRange(GamepadMapRules.Children.OfType<Button>());
            if (GamepadMapEditor.Visibility == vis)
            {
                list.Add(GamepadMapKeyRadio);
                list.Add(GamepadMapMouseRadio);
                list.Add(GamepadMapPadRadio);
                if (GamepadMapQuickKeys.Visibility == vis) list.AddRange(GamepadMapQuickKeys.Children.OfType<Button>());
                if (GamepadMapQuickMouse.Visibility == vis) list.AddRange(GamepadMapQuickMouse.Children.OfType<Button>());
                if (GamepadMapCaptureButton.Visibility == vis) list.Add(GamepadMapCaptureButton);
                // 输出类型为鼠标/手柄时该按钮收起，不纳入导航
                if (GamepadMapKeyboardButton.Visibility == vis) list.Add(GamepadMapKeyboardButton);
                if (GamepadMapDeleteButton.IsEnabled) list.Add(GamepadMapDeleteButton);
                if (GamepadMapBackCalibPanel.Visibility == vis)
                {
                    list.Add(GamepadMapBackCalibButton);
                    if (GamepadMapBackClearButton.IsEnabled) list.Add(GamepadMapBackClearButton);
                }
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
            if (ReferenceEquals(control, CloudRootBox) || ReferenceEquals(control, TianyiProviderRadio)
                || ReferenceEquals(control, BaiduProviderRadio) || IsCloudBackupAction(control)
                || control is Button { Tag: Action } || control == GamepadMapPick || control == GamepadMapExtra
                || control == GamepadMapBackCalibButton || control == GamepadMapBackClearButton
                || control == GamepadMapKeyRadio || control == GamepadMapMouseRadio || control == GamepadMapPadRadio
                || control == GamepadMapCaptureButton || control == GamepadMapKeyboardButton
                || _gamepadMapDiagram.Zones.Any(z => z.Hit == control) || !_dirtyHooked.Add(control)) continue;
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
            SaveButton.Background = LauncherPageTheme.Accent;
            SaveButton.BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
            SaveButton.Foreground = LauncherPageTheme.OnAccent;
            SaveKeycapBadge.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0x2E, 0x00, 0x00, 0x00));
        }
        else
        {
            SaveButton.ClearValue(Control.BackgroundProperty);
            SaveButton.ClearValue(Control.BorderBrushProperty);
            SaveButton.ClearValue(Control.ForegroundProperty);
            SaveKeycapBadge.ClearValue(Border.BackgroundProperty);
        }
    }

    private static SolidColorBrush UnsavedChangesBrush => LauncherPageTheme.Warning;
    private static SolidColorBrush SavedChangesBrush => LauncherPageTheme.Accent;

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

    /// <summary>根据内容刷新可用页签，当前页不可用时回到第一页</summary>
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

    /// <summary>显示当前分类，并更新页签与卡片标题</summary>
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
        var showCategoryTabs = _visiblePages.Count > 1;
        CardHeading.Visibility = showCategoryTabs ? col : vis;
        _cardTopInset = showCategoryTabs ? 4 : 6;
        CardFront.Margin = new Thickness(0, _cardTopInset, 0, 0);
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
            _pageSwitching = false;
        }
    }

    /// <summary>卡片切换动画：当前卡滑出、缩小并淡出，目标卡从另一侧滑入</summary>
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
            WidgetKind.LosslessScaling => IsFrayxelEngineSelected() ? "Frayxel" : "小黄鸭",
            WidgetKind.Drawer => "磁贴抽屉",
            WidgetKind.System => "系统面板",
            WidgetKind.Performance => "性能控制",
            WidgetKind.Monitor => "性能监控",
            WidgetKind.FileTransfer => "文件传输",
            WidgetKind.Keyboard => "屏幕键盘",
            WidgetKind.Clash => "小猫咪",
            WidgetKind.ScreenTranslate => "屏幕翻译",
            WidgetKind.DownloadMode => "下载模式",
            WidgetKind.SystemOptimizer => "系统优化",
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
        chip.Background = on ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
        chip.Foreground = LauncherPageTheme.Ink;
        mark.Glyph = on ? "\uE73E" : "\uE711";
        mark.Foreground = on ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
        mark.Opacity = on ? 1.0 : 0.42;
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
            SizeColumn.Visibility = isPhoto || item.WidgetKind is WidgetKind.Settings or WidgetKind.Power or WidgetKind.Weather or WidgetKind.Mapping or WidgetKind.Trainer or WidgetKind.Backup or WidgetKind.GamepadMap or WidgetKind.OptiScaler or WidgetKind.RecycleBin or WidgetKind.Foreground or WidgetKind.Monitor or WidgetKind.DownloadMode or WidgetKind.LosslessScaling or WidgetKind.Keyboard or WidgetKind.Clash or WidgetKind.ScreenTranslate or WidgetKind.SystemOptimizer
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
                CheckMonitorSettings(item.MonitorScale, item.MonitorLayout);
                CheckMonitorColor(item.MonitorColor);
                MonAlwaysOnToggle.IsOn = item.MonitorAlwaysOn;
                UpdateMonAlwaysOnVisual();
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
            // 系统优化：大小、颜色 + 主页按 A 触发动作五选一（名称固定，不可编辑）
            var isSysOpt = item.WidgetKind == WidgetKind.SystemOptimizer;
            SystemOptimizerRow.Visibility = isSysOpt ? Microsoft.UI.Xaml.Visibility.Visible : w;
            if (isSysOpt)
            {
                if (string.IsNullOrWhiteSpace(NameBox.Text)) NameBox.Text = "系统优化";
                NameBox.Visibility = w;
                var action = item.OptimizerHomeAction == SystemOptimizerAction.OpenPanel
                    ? SystemOptimizerAction.CleanMemory : item.OptimizerHomeAction;
                SysOptActCleanMem.IsChecked = action == SystemOptimizerAction.CleanMemory;
                SysOptActCleanTemp.IsChecked = action == SystemOptimizerAction.CleanTempFiles;
                SysOptActFlushDns.IsChecked = action == SystemOptimizerAction.FlushDns;
                SysOptActDeepClean.IsChecked = action == SystemOptimizerAction.DeepClean;
            }
            // 小黄鸭：纯小黄鸭（LSFG）参数设置与本体 Settings.xml 同步
            var isLossless = item.WidgetKind == WidgetKind.LosslessScaling;
            LosslessRow.Visibility = isLossless ? Microsoft.UI.Xaml.Visibility.Visible : w;
            if (isLossless)
            {
                if (string.IsNullOrWhiteSpace(NameBox.Text)) NameBox.Text = "小黄鸭";
                NameBox.Visibility = w;
                LoadLosslessSettings(item);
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
                // 保存过的具体版本或本地包路径先记下，等列表拉回来后回填
                _savedOptiTag = string.Equals(item.OptiChannel, "local", StringComparison.OrdinalIgnoreCase)
                    ? (item.OptiLocalPackage ?? "")
                    : (item.OptiVersionTag ?? "");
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
                _pendingGamepadMappings = item.GamepadMappings.DistinctBy(m => m.Source).Select(m => m.Clone()).ToList();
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
            SystemOptimizerRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            LosslessRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            ProxyRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            WallpaperRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            ScreenTranslateRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        }
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        LauncherPageTheme.ApplyPopup(WidgetChoiceOverlay);
        _appearancePreviewReady = false;
        _formIndex = 0;
        _suppressDirty = true;   // 下面填表过程不算"用户改动"
        _dirty = false;
        _pageSwitchedByUser = false;   // 每次进来都从第一张卡开始（外观留在后面）
        if (e.Parameter is LaunchItem item)
        {
            InitForEdit(item);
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
            SystemOptimizerRow.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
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
        ApplyPageTitle();
        UpdateFormHints();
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

    private void UpdateFormHints()
    {
        HintBar.TouchMode = true;
        HintBar.SetHints(_isWidget ? "DPAD:选择|A:确认|B:返回" : "DPAD:选择|A:确认/切换|B:返回");
    }

    private void HandleForm(GamepadButtons b)
    {
        if (_widgetChoiceSource is not null) { HandleWidgetChoiceGamepad(b); return; }
        if (_pageSwitching) return;

        // LT / RT：上一张 / 下一张卡片，也可以通过顶部页签或左右滑动切换。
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

        if (_isWidget && b.HasFlag(GamepadButtons.LeftShoulder)) { ScrollWidgetForm(-1); return; }
        if (_isWidget && b.HasFlag(GamepadButtons.RightShoulder)) { ScrollWidgetForm(1); return; }

        if (b.HasFlag(GamepadButtons.DPadUp)) MoveRow(-1);
        else if (b.HasFlag(GamepadButtons.DPadDown)) MoveRow(1);
        else if (b.HasFlag(GamepadButtons.DPadLeft) || b.HasFlag(GamepadButtons.DPadRight))
        {
            var delta = b.HasFlag(GamepadButtons.DPadRight) ? 1 : -1;
            if (_formIndex >= 0 && _formIndex < _formControls.Length && _formControls[_formIndex] is Slider slider && slider.IsEnabled)
            {
                var step = slider.StepFrequency > 0 ? slider.StepFrequency : (slider.SmallChange > 0 ? slider.SmallChange : 1.0);
                var next = Math.Clamp(Math.Round((slider.Value + delta * step) / step) * step, slider.Minimum, slider.Maximum);
                if (Math.Abs(next - slider.Value) > 0.0001)
                {
                    slider.Value = next;
                    if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Move);
                }
            }
            else
            {
                MoveCol(delta);
            }
        }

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

    private bool MoveForm(int delta)
    {
        var next = Math.Clamp(_formIndex + delta, 0, _formControls.Length - 1);
        if (next == _formIndex) return false;
        _formIndex = next;
        FocusForm(next);
        return true;
    }

    private void ScrollWidgetForm(int direction)
    {
        if (!_isWidget || direction == 0 || FormScroll.ViewportHeight <= 0) return;
        // 相邻视口留一点重叠，长说明可以连续读下去。
        var current = FormScroll.VerticalOffset;
        var offset = Math.Clamp(current + direction * FormScroll.ViewportHeight * 0.8, 0, FormScroll.ScrollableHeight);
        if (Math.Abs(offset - current) > 0.5) FormScroll.ChangeView(null, offset, null, true);
    }

    /// <summary>上下：按方向取最近控件</summary>
    private void MoveRow(int delta) => MoveDirection(0, delta);

    /// <summary>左右：按方向取最近控件</summary>
    private void MoveCol(int delta) => MoveDirection(delta, 0);

    /// <summary>
    /// 方向最近邻导航（实时取控件在页面中的实际矩形，滚动/缩放后依然准确）：
    /// 只在移动方向一侧的控件里，按"边缘推进距离 + 侧向错开量"取最近者。
    /// 不用中心点距离——新版面两列宽窄不一，中心距离会把旁边更宽的控件算远、跳过紧邻的小控件。
    /// 组件设置没有可选项时，上下键继续滚动说明文字。
    /// </summary>
    private void MoveDirection(int dx, int dy)
    {
        if (_formControls.Length == 0) { ScrollWidgetForm(dy); return; }

        if (!TryRect(_formControls[_formIndex], out var cr))
        {
            if (!MoveForm(dx != 0 ? dx : dy)) ScrollWidgetForm(dy);
            return;
        }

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

        ScrollWidgetForm(dy);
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

    /// <summary>同步“监控条常开”卡片的开关高亮、状态徽章与说明文字</summary>
    private void UpdateMonAlwaysOnVisual()
    {
        if (MonAlwaysOnCard is null || MonAlwaysOnToggle is null) return;
        var on = MonAlwaysOnToggle.IsOn;
        MonAlwaysOnCard.Background = on ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
        MonAlwaysOnCard.BorderBrush = on ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
        MonAlwaysOnBadge.Background = on ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface;
        MonAlwaysOnBadge.BorderBrush = on ? LauncherPageTheme.Accent : LauncherPageTheme.Border;
        MonAlwaysOnDot.Fill = on ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
        MonAlwaysOnBadgeText.Text = on ? "已开启" : "已关闭";
        MonAlwaysOnBadgeText.Foreground = on ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
        MonAlwaysOnDescText.Text = on ? "切出仍置顶常驻" : "仅前台或全屏游戏显示";
        MonAlwaysOnDescText.Foreground = on ? LauncherPageTheme.Ink : LauncherPageTheme.MutedInk;
    }

    /// <summary>按配置回填监控悬浮条的样式 / 大小（旧配置无这些字段时走默认值）</summary>
    private void CheckMonitorSettings(double scale, MonitorLayout layout = MonitorLayout.Horizontal)
    {
        MonLayoutHorizontal.IsChecked = layout != MonitorLayout.Vertical;
        MonLayoutVertical.IsChecked = layout == MonitorLayout.Vertical;

        // 大小按百分比回填，按 10% 取整（旧配置的 0.75 / 1.0 / 1.3 会落到 80% / 100% / 130%）
        SetMonSizePercent((int)(Math.Round(scale * 10) * 10));
    }

    private MonitorLayout SelectedMonitorLayout() =>
        MonLayoutVertical.IsChecked == true ? MonitorLayout.Vertical : MonitorLayout.Horizontal;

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

    /// <summary>系统优化：当前选中的主页按 A 触发动作</summary>
    private SystemOptimizerAction SelectedSystemOptimizerAction()
    {
        if (SysOptActCleanTemp.IsChecked == true) return SystemOptimizerAction.CleanTempFiles;
        if (SysOptActFlushDns.IsChecked == true) return SystemOptimizerAction.FlushDns;
        if (SysOptActDeepClean.IsChecked == true) return SystemOptimizerAction.DeepClean;
        return SystemOptimizerAction.CleanMemory;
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
        var control = _formControls[_formIndex];
        // 翻看说明后，先找回滚出视口的选中项，避免在看不见按钮时误执行操作。
        if (_isWidget && !IsFormControlInView(control))
        {
            EnsureVisible(control, alignFirstToTop: false);
            return;
        }
        switch (control)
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
            case Button { Tag: Action action } when GamepadMapRow.Visibility == Visibility.Visible:
                action();
                break;
            case Button pick when pick == GamepadMapPick:
                OnWidgetPickSource(pick, new RoutedEventArgs());
                break;
            case Button extra when extra == GamepadMapExtra:
                OnWidgetExtraSources(extra, new RoutedEventArgs());
                break;
            case Button calibrate when calibrate == GamepadMapBackCalibButton:
                OnGamepadMapBackCalibClick(calibrate, new RoutedEventArgs());
                break;
            case Button clear when clear == GamepadMapBackClearButton:
                OnGamepadMapBackClearClick(clear, new RoutedEventArgs());
                break;
            case Button btn0 when _gamepadMapDiagram.Zones.Any(z => ReferenceEquals(z.Hit, btn0)):
                SelectGamepadMapSource(_gamepadMapDiagram.Zones.First(z => ReferenceEquals(z.Hit, btn0)).Button);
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
                OnGamepadMapKeyboardClick(btn, new RoutedEventArgs());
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
            case Button btn when ReferenceEquals(btn, LosslessOpenAppButton):
                OnLosslessNewProfileClick(btn, new RoutedEventArgs());
                break;
            case Button btn when ReferenceEquals(btn, FrayxelSdkUpdateButton):
                OnFrayxelSdkUpdateClick(btn, new RoutedEventArgs());
                break;
            case Button btn when ReferenceEquals(btn, FrayxelSdkRestoreButton):
                OnFrayxelSdkRestoreClick(btn, new RoutedEventArgs());
                break;
            // 小猫咪：检查并更新内核版本
            case Button btn when ReferenceEquals(btn, ProxyCoreUpdateButton):
                OnProxyCoreUpdateClick(btn, new RoutedEventArgs());
                break;
            case Button btn when IsCloudBackupAction(btn):
                ActivateCloudBackupAction(btn);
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
        UpdateZoneCursor(_gamepadMapDiagram.Zones.FirstOrDefault(z => ReferenceEquals(z.Hit, c))?.Hit);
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
        foreach (var z in _gamepadMapDiagram.Zones)
        {
            var on = ReferenceEquals(z.Hit, cursor);
            z.Hit.BorderBrush = on ? CursorBrush : null;
            z.Hit.BorderThickness = new Thickness(on ? 2 : 0);
        }
    }

    private bool IsFormControlInView(Control control)
    {
        var target = FormNavigationTarget(control);
        if (!IsEffectivelyShown(target) || target.ActualHeight <= 0 || FormScroll.ViewportHeight <= 0) return false;
        try
        {
            var top = target.TransformToVisual(FormScroll).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            return top < FormScroll.ViewportHeight && top + target.ActualHeight > 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }

    /// <summary>把选中项和它附近的内容滚入可视区，选中首项时滚回表单顶部。</summary>
    private void EnsureVisible(Control c, bool alignFirstToTop = true)
    {
        try
        {
            if (alignFirstToTop && _formIndex == 0) { FormScroll.ChangeView(null, 0, null, true); return; }
            var target = FormNavigationTarget(c);
            // 空间足够时，备份卡片上的按钮、说明和状态一并进入视口。
            if ((ReferenceEquals(c, OptiRestoreCombo) || ReferenceEquals(c, OptiRestoreButton)
                || ReferenceEquals(c, OptiOpenFolderButton)) && OptiBackupCard.ActualHeight > 0
                && OptiBackupCard.ActualHeight + 52 <= FormScroll.ViewportHeight)
                target = OptiBackupCard;
            SelectionGlow.ScrollIntoView(FormScroll, target, topMargin: 44);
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
        LaunchItem? editedMonitor = null;

        if (_editing != null)
        {
            // 定位原项（按 Target + 名称，组只匹配组）；抽屉内层磁贴不在顶层列表，
            // 必须连同抽屉一起找，否则会报"未找到原快捷项"而改不动抽屉里的磁贴
            var it = _editing.WidgetKind == WidgetKind.Monitor && _isWidget
                ? DrawerService.FindAnywhere(items, x => x.Kind == LaunchKind.Widget && x.WidgetKind == WidgetKind.Monitor
                    && x.LauncherHidden == _editing.LauncherHidden)
                : DrawerService.FindAnywhere(items, x => x.Target == _origTarget && x.Name == _origName)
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
                    // 性能监控：改名称、大小、颜色，以及悬浮条样式 / 大小 / 配色（位置通过长按悬浮条拖动保存）
                    it.Size = SelectedSize();
                    it.TileColor = SelectedColor();
                    it.MonitorLayout = SelectedMonitorLayout();
                    it.MonitorScale = SelectedMonitorScale();
                    it.MonitorColor = SelectedMonitorColor();
                    it.MonitorAlwaysOn = MonAlwaysOnToggle.IsOn;
                    editedMonitor = it;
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
                    // 小黄鸭：保存路径与配置并把参数写回小黄鸭本体 Settings.xml
                    SaveLosslessSettings(it);
                }
                else if (it.WidgetKind == WidgetKind.DownloadMode)
                {
                    // 下载模式：只改名称、大小与颜色（下载时长与完成动作在磁贴 A 进入时选择）
                    it.Size = SelectedSize();
                    it.TileColor = SelectedColor();
                }
                else if (it.WidgetKind == WidgetKind.SystemOptimizer)
                {
                    // 系统优化：改大小、颜色与主页按 A 触发动作
                    it.Name = "系统优化";
                    it.Size = SelectedSize();
                    it.TileColor = SelectedColor();
                    it.OptimizerHomeAction = SelectedSystemOptimizerAction();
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
                        .Where(GamepadMapDiagram.HasTarget).Select(m => m.Clone()).ToList();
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
                    if (string.Equals(it.OptiChannel, "local", StringComparison.OrdinalIgnoreCase))
                    {
                        var pickedLocal = OptiComboValue(OptiVersionTagCombo);
                        it.OptiLocalPackage = string.IsNullOrWhiteSpace(pickedLocal) ? null : pickedLocal;
                        it.OptiVersionTag = "";
                    }
                    else
                    {
                        it.OptiLocalPackage = null;
                        it.OptiVersionTag = OptiComboValue(OptiVersionTagCombo);
                    }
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
        if (editedMonitor != null) MonitorService.ApplySettings(editedMonitor);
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
            LosslessProfileCombo.Items.Add(new ComboBoxItem { Content = "默认配置（跟随本体默认）", Tag = "" });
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

    /// <summary>版本渠道选到"本地包"时展开本地包文件夹行（同时保留版本下拉以在多个本地包之间切换），并重建手柄导航序列</summary>
    private void UpdateOptiLocalRow()
    {
        var isLocal = string.Equals(OptiComboValue(OptiVersionCombo), "local", StringComparison.OrdinalIgnoreCase);
        OptiLocalRow.Visibility = isLocal ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        OptiVersionTagCell.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        if (isLocal) OptiLocalFolderText.Text = OptiScalerService.LocalPackageFolder;
        RebuildFormControls();
    }

    /// <summary>按当前渠道拉取可下载/本地缓存的版本列表灌进"具体版本"下拉；本地包渠道列出目录中所有可用版本包</summary>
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
            var locals = await Task.Run(() => OptiScalerService.GetLocalPackageOptions());
            if (gen != _optiVersionGen) return;
            _suppressOptiTagEvent = true;
            if (locals.Length == 0)
            {
                FillOptiCombo(OptiVersionTagCombo, [("", "未找到本地包（请放入下方目录）")]);
                OptiVersionTagCombo.SelectedIndex = 0;
                OptiVersionStatus.Text = "本地包不联网：可放入多个 zip / 7z / rar 或已解压目录，在此自由切换";
            }
            else
            {
                FillOptiCombo(OptiVersionTagCombo, locals);
                SelectOptiCombo(OptiVersionTagCombo, locals, want);
                OptiVersionStatus.Text = $"已识别 {locals.Length} 个本地 OptiScaler 包，切换版本注入时自动干净还原旧版";
            }
            _suppressOptiTagEvent = false;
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
            : $"共 {options.Length - 1} 个可选版本，✓ 表示已缓存，选中后自动下载";
    }

    /// <summary>用户选定"具体版本"：线上渠道后台预下载，本地包渠道直接更新状态</summary>
    private async void OnOptiVersionTagChanged(object sender, Microsoft.UI.Xaml.Controls.SelectionChangedEventArgs e)
    {
        if (_suppressOptiTagEvent || OptiVersionStatus is null) return;
        var channel = OptiComboValue(OptiVersionCombo);
        var tag = OptiComboValue(OptiVersionTagCombo);
        if (channel == "local")
        {
            OptiVersionStatus.Text = string.IsNullOrWhiteSpace(tag)
                ? "请在本地包目录放入 zip / 7z / rar 或已解压目录"
                : $"已选本地包：{System.IO.Path.GetFileName(tag)}";
            return;
        }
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
            ShowOptiRestoreResult("没有可还原的备份");
            return;
        }
        var key = OptiComboValue(OptiRestoreCombo);
        var result = OptiScalerService.Restore(key);
        RefreshOptiBackups();
        // 还原成功后该备份目录会被删除；Refresh 在无备份时会写"暂无备份"，这里以还原结果为准
        ShowOptiRestoreResult(OptiRestoreCombo.Items.Count == 0
            ? $"{result}（没有其他备份了）" : result);
    }

    private void ShowOptiRestoreResult(string text)
    {
        OptiRestoreStatus.Text = text;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_browsing || _pageSwitching || OptiRestoreStatus.XamlRoot is null || !IsEffectivelyShown(OptiRestoreStatus)) return;
            FormScroll.UpdateLayout();
            SelectionGlow.ScrollIntoView(FormScroll, OptiRestoreStatus);
        });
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

    private void OnMappingCaptureClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (_mappingCapturing && _captureMode == CaptureMode.Mapping)
        {
            _pendingPad = _savedMappingPad;
            _pendingKey = _savedMappingKey;
            _pendingMods = _savedMappingMods;
            EndMappingCapture();
            return;
        }
        StartMappingCapture();
    }

    /// <summary>映射小组件：捕获键位旁边"显示键盘"→ 直接进入录制并打开本程序的屏幕键盘（触屏输入用）</summary>
    private void OnMappingKeyboardClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (!_mappingCapturing || _captureMode != CaptureMode.Mapping)
            StartMappingCapture();
        OnScreenKeyboard.ShowForKeyCapture(true, (vk, mods) =>
            DispatcherQueue.TryEnqueue(() => CommitCapturedKeyboardKey(CaptureMode.Mapping, null, vk, mods)));
    }

    /// <summary>映射小组件的按键捕获入口（源：手柄键或键盘键，二选一）</summary>
    private void StartMappingCapture() => StartCapture(CaptureMode.Mapping);

    /// <summary>进入按键捕获：清空待定缓冲，按模式给出提示，并启用全局键盘钩子 + Raw Input + 页面隧道兜底</summary>
    private void StartCapture(CaptureMode mode, GamepadMapping? mapping = null)
    {
        if (mode == CaptureMode.Mapping)
        {
            _savedMappingPad = _pendingPad;
            _savedMappingKey = _pendingKey;
            _savedMappingMods = _pendingMods;
        }
        _captureMode = mode;
        _captureMapping = mapping;
        _mappingCapturing = true;
        _pendingPad = 0;
        _pendingKey = 0;
        _pendingMods = 0;
        _liveMods = 0;
        _soloModifierVk = 0;
        _soloModifierMods = 0;
        _captureStartedAtMs = Environment.TickCount64;
        switch (mode)
        {
            case CaptureMode.Mapping:
                MappingText.Text = "请按下手柄或键盘按键（支持独立 Shift/Ctrl/Alt 或组合键）…";
                break;
            case CaptureMode.MapTargetKey:
                GamepadMapHintText.Text = "请按下要输出的键盘按键（支持独立 Shift/Ctrl/Alt 或组合键）…";
                GamepadMapHintBox.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
                break;
            case CaptureMode.MapTargetPad:
                GamepadMapHintText.Text = "请按下要输出的手柄按键…";
                GamepadMapHintBox.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
                break;
        }
        if (mode is CaptureMode.Mapping or CaptureMode.MapTargetKey)
        {
            App.Main?.KeyboardHook.SetSuspended(false);
            App.Main?.KeyboardHook.BeginCapture(
                (vk, mods) => DispatcherQueue.TryEnqueue(() => CommitCapturedKeyboardKey(mode, mapping, vk, mods)),
                onCancel: null,
                onPreview: preview => DispatcherQueue.TryEnqueue(() => UpdateCapturePreviewText(mode, preview)),
                allowStandaloneModifier: true,
                escapeCancels: false,
                armOemGuard: false);
            OnScreenKeyboard.SetKeyCaptureCallback((vk, mods) =>
                DispatcherQueue.TryEnqueue(() => CommitCapturedKeyboardKey(mode, mapping, vk, mods)));
        }
        else
        {
            App.Main?.KeyboardHook.EndCapture();
            App.Main?.KeyboardHook.SetSuspended(mode == CaptureMode.MapTargetPad);
            if (mode == CaptureMode.MapSource) App.Main?.SetBackButtonPreview(true);
        }
        Focus(FocusState.Programmatic); // 键盘事件落到页面（兜底路径避免被按钮/文本框吞掉）
    }

    private void CommitCapturedKeyboardKey(CaptureMode mode, GamepadMapping? mapping, int vk, int mods)
    {
        if (!_mappingCapturing || _captureMode != mode || vk == 0) return;
        if (mode == CaptureMode.MapTargetKey && _captureMapping != mapping) return;
        _pendingPad = 0;
        _pendingKey = vk;
        _pendingMods = mods & ~KeySendService.ModFlag(vk);
        if (mode == CaptureMode.Mapping) MarkDirty();
        EndMappingCapture();
    }

    private void UpdateCapturePreviewText(CaptureMode mode, string preview)
    {
        if (!_mappingCapturing || _captureMode != mode) return;
        if (mode == CaptureMode.Mapping)
            MappingText.Text = string.IsNullOrEmpty(preview)
                ? "请按下手柄或键盘按键（支持独立 Shift/Ctrl/Alt 或组合键）…"
                : preview;
        else if (mode == CaptureMode.MapTargetKey)
            GamepadMapHintText.Text = string.IsNullOrEmpty(preview)
                ? "请按下要输出的键盘按键（支持独立 Shift/Ctrl/Alt 或组合键）…"
                : preview;
    }

    /// <summary>捕获结束：按模式定格结果并交还焦点到表单</summary>
    private void EndMappingCapture()
    {
        var mode = _captureMode;
        var mapping = _captureMapping;
        _mappingCapturing = false;
        _captureMapping = null;
        _captureMode = CaptureMode.Mapping;
        _liveMods = 0;
        _soloModifierVk = 0;
        _soloModifierMods = 0;
        OnScreenKeyboard.SetKeyCaptureCallback(null);
        if (mode == CaptureMode.MapSource)
        {
            App.Main?.SetBackButtonPreview(false);
            GamepadMapPick.Content = "按手柄选键";
        }
        App.Main?.KeyboardHook.EndCapture();
        App.Main?.KeyboardHook.SetSuspended(false);
        switch (mode)
        {
            case CaptureMode.Mapping:
                MappingText.Text = KeySendService.MappingLabel(_pendingPad, _pendingKey, _pendingMods);
                break;
            case CaptureMode.MapSource:
                if (_pendingPad != 0)
                {
                    SelectGamepadMapSource((GamepadButtons)_pendingPad);
                    return;
                }
                break;
            case CaptureMode.MapTargetKey:
                if (mapping is not null && _pendingKey != 0)
                {
                    MarkDirty();
                    mapping.TargetKind = MappingTargetKind.Key;
                    mapping.TargetKey = _pendingKey;
                    mapping.TargetMods = _pendingMods;
                }
                break;
            case CaptureMode.MapTargetPad:
                if (mapping is not null && _pendingPad != 0)
                {
                    MarkDirty();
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
        if (buttons.HasFlag(GamepadButtons.B) && (_calibratingBackButton != 0 || _captureMode == CaptureMode.MapTargetKey))
        {
            CancelWidgetCapture();
            return;
        }
        if (!_mappingCapturing) return;
        if (_captureMode == CaptureMode.MapTargetKey) return; // 键盘目标只接受键盘输入
        _pendingPad |= (int)buttons;
        _pendingKey = 0;
        _pendingMods = 0;
        if (_captureMode == CaptureMode.Mapping)
            MappingText.Text = GamepadService.Describe((GamepadButtons)_pendingPad);
        else if (_captureMode == CaptureMode.MapSource)
            GamepadMapPickHint.Text = $"已按下 {GamepadService.Describe((GamepadButtons)_pendingPad)}，松开确认";
    }

    /// <summary>MainWindow 在所有手柄键松开时通知：若已捕获到手柄键则结束捕获</summary>
    public void NotifyAllReleased()
    {
        if (!_mappingCapturing || _pendingPad == 0) return;
        if (_captureMode == CaptureMode.MapTargetKey) return;
        EndMappingCapture();
    }

    /// <summary>隧道阶段捕获键盘事件兜底：全局钩子不可用（如独立预览窗）时仍能完整录制键盘与中文输入法按键。</summary>
    private void OnCapturePreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_calibratingBackButton != GamepadButtons.None)
        {
            var targetBack = _calibratingBackButton;
            if ((int)e.Key == 0x1B)
            {
                e.Handled = true;
                StopBackButtonCalibration();
                RefreshGamepadMapEditor();
                RebuildFormControls();
                return;
            }
            if (!KeySendService.TryResolveCaptureKey((int)e.Key, e.KeyStatus.ScanCode, e.KeyStatus.IsExtendedKey, out var calibVk, out var calibExtra))
                return;
            if (e.KeyStatus.WasKeyDown && calibVk is 0x0D or 0x20 && Environment.TickCount64 - _captureStartedAtMs < 400)
            {
                e.Handled = true;
                return;
            }
            e.Handled = true;
            var calibMod = KeySendService.ModFlag(calibVk);
            if (calibMod != 0)
            {
                _liveMods |= calibMod;
                return;
            }
            StopBackButtonCalibration();
            BackButtonInputService.SetConfiguredSignal(targetBack, BackButtonInputService.FormatKeySignal(calibVk, _liveMods | calibExtra));
            RefreshGamepadMapEditor();
            RebuildFormControls();
            return;
        }

        if (!_mappingCapturing) return;
        if (_captureMode is CaptureMode.MapTargetPad or CaptureMode.MapSource)
        {
            if ((int)e.Key == 0x1B) CancelWidgetCapture();
            e.Handled = true;
            return;
        }

        if (!KeySendService.TryResolveCaptureKey((int)e.Key, e.KeyStatus.ScanCode, e.KeyStatus.IsExtendedKey, out var vk, out var extraMods))
            return;
        if (e.KeyStatus.WasKeyDown && vk is 0x0D or 0x20 && Environment.TickCount64 - _captureStartedAtMs < 400)
        {
            e.Handled = true;
            return;
        }
        e.Handled = true;

        var modFlag = KeySendService.ModFlag(vk);
        if (modFlag != 0)
        {
            _liveMods |= modFlag;
            _soloModifierVk = KeySendService.NormalizeStandaloneModifierVk(vk);
            _soloModifierMods = _liveMods & ~KeySendService.ModFlag(_soloModifierVk);
            var preview = _soloModifierMods != 0
                ? $"{KeySendService.Describe(_soloModifierVk, _soloModifierMods)}（松开即绑定，或继续按其它键组合）"
                : $"{KeySendService.VkName(_soloModifierVk)}（松开即绑定 {KeySendService.VkName(_soloModifierVk)}，或继续按其它键组合）";
            UpdateCapturePreviewText(_captureMode, preview);
            return;
        }

        _soloModifierVk = 0;
        _soloModifierMods = 0;
        CommitCapturedKeyboardKey(_captureMode, _captureMapping, vk, _liveMods | extraMods);
    }

    private void OnCapturePreviewKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (_calibratingBackButton != GamepadButtons.None)
        {
            if (KeySendService.TryResolveCaptureKey((int)e.Key, e.KeyStatus.ScanCode, e.KeyStatus.IsExtendedKey, out var calibVk, out _))
            {
                var calibMod = KeySendService.ModFlag(calibVk);
                if (calibMod != 0) { _liveMods &= ~calibMod; e.Handled = true; }
            }
            return;
        }

        if (!_mappingCapturing) return;
        if (_captureMode is CaptureMode.MapTargetPad or CaptureMode.MapSource) { e.Handled = true; return; }
        e.Handled = true;
        if (!KeySendService.TryResolveCaptureKey((int)e.Key, e.KeyStatus.ScanCode, e.KeyStatus.IsExtendedKey, out var vk, out _))
            return;
        var modFlag = KeySendService.ModFlag(vk);
        if (modFlag != 0)
        {
            _liveMods &= ~modFlag;
            if (_soloModifierVk != 0 && _liveMods == 0)
            {
                var soloVk = _soloModifierVk;
                var soloMods = _soloModifierMods;
                _soloModifierVk = 0;
                _soloModifierMods = 0;
                CommitCapturedKeyboardKey(_captureMode, _captureMapping, soloVk, soloMods);
            }
            else if (_liveMods == 0)
            {
                UpdateCapturePreviewText(_captureMode, "");
            }
        }
    }

    /// <remarks>捕获期间吞掉冒泡阶段按键事件，避免误触发表单操作。</remarks>
    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        if (IsCapturing) { e.Handled = true; return; }
        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyRoutedEventArgs e)
    {
        if (IsCapturing) { e.Handled = true; return; }
        base.OnKeyUp(e);
    }

    // ---- 手柄映射：可视化手柄图编辑（自动按掌机品牌加载线稿与背键）----

    private void RefreshGamepadMapAll()
    {
        _gamepadMapDiagram.SetBrand(GamepadBrandProfiles.ResolveActive());
        _gamepadMapDiagram.Update(MapFor, _selectedMapSource);
        RefreshWidgetRules();
        RefreshGamepadMapLayout();
        RefreshGamepadMapEditor();
        RebuildFormControls();
    }

    private void RefreshGamepadMapLayout()
    {
        if (GamepadMapRow.Visibility == Visibility.Visible)
            _gamepadMapDiagram.Arrange(Math.Max(384, GamepadMapFields.ActualWidth - 18), MapFor);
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
        GamepadMapEditorTitle.Content = WidgetRuleContent(_selectedMapSource, m);
        HighlightQuickOutputs(m);
        GamepadMapQuickKeys.Visibility = _widgetOutputKind == MappingTargetKind.Key ? Visibility.Visible : Visibility.Collapsed;
        GamepadMapQuickMouse.Visibility = _widgetOutputKind == MappingTargetKind.Mouse ? Visibility.Visible : Visibility.Collapsed;
        GamepadMapPadHint.Visibility = _widgetOutputKind == MappingTargetKind.Pad ? Visibility.Visible : Visibility.Collapsed;
        GamepadMapCaptureButton.Visibility = _widgetOutputKind == MappingTargetKind.Mouse ? Visibility.Collapsed : Visibility.Visible;
        GamepadMapKeyRadio.IsChecked = _widgetOutputKind == MappingTargetKind.Key;
        GamepadMapMouseRadio.IsChecked = _widgetOutputKind == MappingTargetKind.Mouse;
        GamepadMapPadRadio.IsChecked = _widgetOutputKind == MappingTargetKind.Pad;
        GamepadMapCaptureButton.Content = _widgetOutputKind == MappingTargetKind.Pad ? "录入手柄键" : "录入键盘键";
        GamepadMapKeyboardButton.Visibility = GamepadMapQuickKeys.Visibility;
        GamepadMapDeleteButton.IsEnabled = GamepadMapDiagram.HasTarget(m);
        var isBack = GamepadService.IsSingleBackButton(_selectedMapSource);
        GamepadMapBackCalibPanel.Visibility = isBack ? Visibility.Visible : Visibility.Collapsed;
        if (isBack)
        {
            var calibratingThis = _calibratingBackButton == _selectedMapSource;
            GamepadMapBackSignalText.Text = calibratingThis
                ? "请按下要绑定的物理背键（支持掌机原生 HID 背键或 F13–F24 等固件映射键，按 Esc 取消）…"
                : BackButtonInputService.DescribeSignal(_selectedMapSource, _gamepadMapDiagram.Brand);
            GamepadMapBackCalibButton.Content = calibratingThis ? "取消校准" : "校准物理背键…";
            var hasConfigured = BackButtonInputService.GetConfiguredSignal(_selectedMapSource) is not null;
            GamepadMapBackClearButton.IsEnabled = hasConfigured && !calibratingThis;
        }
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

    private void OnWidgetBackTakeoverStateChanged()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (IsLoaded && GamepadMapEditor.Visibility == Visibility.Visible && GamepadService.IsSingleBackButton(_selectedMapSource))
                RefreshGamepadMapEditor();
        });
    }

    /// <summary>选中手柄图上的某个键：展开其输出编辑面板（映射在首次设置输出时才真正创建）</summary>
    private void SelectGamepadMapSource(GamepadButtons btn)
    {
        CancelWidgetCapture();
        _selectedMapSource = btn;
        _widgetOutputKind = MapFor(btn)?.TargetKind ?? MappingTargetKind.Key;
        GamepadMapHintBox.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        RefreshGamepadMapAll();
        var zone = _gamepadMapDiagram.Zones.FirstOrDefault(z => z.Button == btn);
        if (zone is not null)
        {
            var index = Array.IndexOf(_formControls, zone.Hit);
            if (index >= 0) _formIndex = index;
            FocusForm(_formIndex);
        }
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (IsLoaded && _selectedMapSource == btn && GamepadMapEditor.Visibility == Visibility.Visible)
                SelectionGlow.ScrollIntoView(FormScroll, GamepadMapEditor, topMargin: 44);
        });
    }

    private void OnGamepadMapKindClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => ApplyGamepadMapKind(sender);

    /// <summary>切换选中手柄键的输出类型（键盘/鼠标/手柄）</summary>
    private void ApplyGamepadMapKind(object sender)
    {
        var kind = ReferenceEquals(sender, GamepadMapMouseRadio) ? MappingTargetKind.Mouse
            : ReferenceEquals(sender, GamepadMapPadRadio) ? MappingTargetKind.Pad
            : MappingTargetKind.Key;
        CancelWidgetCapture();
        _widgetOutputKind = kind;
        RefreshGamepadMapEditor();
        RebuildFormControls();
    }

    private void OnGamepadMapCaptureClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => DoGamepadMapCapture();

    /// <summary>手柄映射编辑："显示键盘"→ 打开本程序的屏幕键盘（触屏点选目标键位用）</summary>
    private void OnGamepadMapKeyboardClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        CancelWidgetCapture();
        BeginWidgetKeyCapture(true);
    }

    /// <summary>自定义键盘或手柄输出，鼠标键直接在快捷区选择。</summary>
    private void DoGamepadMapCapture()
    {
        if (_mappingCapturing) { CancelWidgetCapture(); return; }
        CancelWidgetCapture();
        var m = EnsureMap();
        if (m is null) return;
        switch (_widgetOutputKind)
        {
            case MappingTargetKind.Mouse:
                break;
            case MappingTargetKind.Pad:
                StartCapture(CaptureMode.MapTargetPad, m);
                break;
            default:
                BeginWidgetKeyCapture(false);
                break;
        }
    }

    private void OnGamepadMapDeleteClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) => DoGamepadMapDelete();

    /// <summary>删除选中手柄键的映射</summary>
    private void DoGamepadMapDelete()
    {
        CancelWidgetCapture();
        var m = MapFor(_selectedMapSource);
        if (m is null) return;
        _pendingGamepadMappings?.Remove(m);
        MarkDirty();
        RefreshGamepadMapAll();
    }

    private void OnGamepadMapBackCalibClick(object sender, RoutedEventArgs e)
    {
        if (!GamepadService.IsSingleBackButton(_selectedMapSource)) return;
        if (_calibratingBackButton == _selectedMapSource)
        {
            StopBackButtonCalibration();
            RefreshGamepadMapEditor();
            RebuildFormControls();
            return;
        }
        CancelWidgetCapture();
        StartBackButtonCalibration(_selectedMapSource);
    }

    private void OnGamepadMapBackClearClick(object sender, RoutedEventArgs e)
    {
        if (!GamepadService.IsSingleBackButton(_selectedMapSource)) return;
        StopBackButtonCalibration();
        BackButtonInputService.SetConfiguredSignal(_selectedMapSource, null);
        RefreshGamepadMapEditor();
        RebuildFormControls();
    }

    private void StartBackButtonCalibration(GamepadButtons backButton)
    {
        StopBackButtonCalibration();
        _calibratingBackButton = backButton;
        _liveMods = 0;
        _captureStartedAtMs = Environment.TickCount64;
        if (App.Main is { } main)
        {
            main.HandheldButtons.BeginCapture(id => DispatcherQueue.TryEnqueue(() =>
            {
                if (_calibratingBackButton != backButton) return;
                if (HandheldButtonService.IsMsiClawButton(id)) return;
                StopBackButtonCalibration();
                BackButtonInputService.SetConfiguredSignal(backButton, id);
                RefreshGamepadMapEditor();
                RebuildFormControls();
            }));
            main.KeyboardHook.BeginCapture(
                (vk, mods) => DispatcherQueue.TryEnqueue(() =>
                {
                    if (_calibratingBackButton != backButton) return;
                    StopBackButtonCalibration();
                    BackButtonInputService.SetConfiguredSignal(backButton, BackButtonInputService.FormatKeySignal(vk, mods));
                    RefreshGamepadMapEditor();
                    RebuildFormControls();
                }),
                () => DispatcherQueue.TryEnqueue(() =>
                {
                    if (_calibratingBackButton != backButton) return;
                    StopBackButtonCalibration();
                    RefreshGamepadMapEditor();
                    RebuildFormControls();
                }));
        }
        OnScreenKeyboard.SetKeyCaptureCallback((vk, mods) =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_calibratingBackButton != backButton) return;
                StopBackButtonCalibration();
                if (vk != 0x1B)
                    BackButtonInputService.SetConfiguredSignal(backButton, BackButtonInputService.FormatKeySignal(vk, mods));
                RefreshGamepadMapEditor();
                RebuildFormControls();
            }));
        Focus(FocusState.Programmatic);
        RefreshGamepadMapEditor();
        RebuildFormControls();
    }

    private void StopBackButtonCalibration()
    {
        if (_calibratingBackButton == GamepadButtons.None) return;
        _calibratingBackButton = GamepadButtons.None;
        _liveMods = 0;
        OnScreenKeyboard.SetKeyCaptureCallback(null);
        if (App.Main is { } main)
        {
            main.HandheldButtons.EndCapture();
            main.KeyboardHook.EndCapture();
        }
    }


    /// <remarks>切走页面时结束捕获，避免 MainWindow 仍向本页转发原始按键</remarks>
    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _appearancePreviewReady = false;
        SlideshowService.CurrentChanged -= OnAppearancePhotoChanged;
        CloseWidgetChoice(restoreFocus: false);
        SetCloudBackupActive(false);
        // Clean up any pending lossless operations on unload.
        if (_captureMode == CaptureMode.MapSource) App.Main?.SetBackButtonPreview(false);
        OnScreenKeyboard.SetKeyCaptureCallback(null);
        StopBackButtonCalibration();
        _mappingCapturing = false;
        _captureMapping = null;
        _captureMode = CaptureMode.Mapping;
        _liveMods = 0;
        _soloModifierVk = 0;
        _soloModifierMods = 0;
        GamepadMapHintBox.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        App.Main?.KeyboardHook.EndCapture();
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

    /// <summary>按新增或编辑的条目类型设置页头标题</summary>
    private void ApplyPageTitle()
    {
        var (title, subtitle) = _editing is null ? ("自定义添加", "NEW ITEM")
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
        ApplyPageTitle();
        UpdateFormHints();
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
