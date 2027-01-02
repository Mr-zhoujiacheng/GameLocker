using System.Text.Json.Serialization;
using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace GameLocker.Models;

/// <summary>快捷项类型</summary>
public enum LaunchKind
{
    /// <summary>本地程序 / 快捷方式 / 文档（经 shell 启动）</summary>
    App,
    /// <summary>网站 URL（交给默认浏览器）</summary>
    Url,
    /// <summary>文件夹（在资源管理器中打开）</summary>
    Folder,
    /// <summary>磁贴组（包含多个成员磁贴，主页按 A 原位展开/收起）</summary>
    Group,
    /// <summary>小组件（WidgetPage 添加，磁贴形态承载实时状态与交互，如音乐控制器）</summary>
    Widget,
    /// <summary>托盘常驻应用（底栏实时追加的合成条目，不写入 items.json；点击唤出/收起它的主窗口）</summary>
    Tray
}

/// <summary>小组件类型</summary>
public enum WidgetKind
{
    /// <summary>音乐控制器（接管系统 SMTC，控制设备当前正在播放的媒体）</summary>
    Music,
    /// <summary>图片组（定向一个文件夹，扫描其中的图片轮番展示）</summary>
    Photos,
    /// <summary>磁贴集（已移除该功能，仅保留此枚举值用于旧配置反序列化与数据迁移）</summary>
    TileSet,
    /// <summary>设置（常驻主页，点击进入软件设置页；不可删除/组合，可移动与改颜色大小）</summary>
    Settings,
    /// <summary>天气（显示当前位置当天天气；A/点击刷新，大小与颜色可改）</summary>
    Weather,
    /// <summary>映射（把一个手柄键或键盘键映射到本磁贴；A/点击触发，大小与颜色可改）</summary>
    Mapping,
    /// <summary>修改器（按当前游戏进程自动下载并打开最新的风灵月影修改器；大小与颜色可改）</summary>
    Trainer,
    /// <summary>游戏存档（一键扫描并备份当前正在玩的游戏的存档；可选备份到本地目录或 天翼云 云端）</summary>
    Backup,
    /// <summary>手柄映射（把若干手柄按键映射成键盘/鼠标/手柄输出；A/点击=开关映射，长按=关闭映射）</summary>
    GamepadMap,
    /// <summary>OptiScaler（检测当前游戏，按 wiki 兼容列表给出适配性，确认后注入 OptiScaler 并重开游戏）</summary>
    OptiScaler,
    /// <summary>磁贴抽屉（主页上一块固定区域，内含多个可命名抽屉作为标签页，收纳磁贴）</summary>
    Drawer,
    /// <summary>回收站（系统回收站快捷入口：A/点击=打开回收站，Y=一键清空回收站）</summary>
    RecycleBin,
    /// <summary>前台应用监测（持续监测当前前台窗口所属进程，换前台窗口即刷新；A=冻结/解冻，Y=强制结束）</summary>
    Foreground,
    /// <summary>系统（一个磁贴收纳系统入口与开关：设置/我的电脑/音量/亮度/WiFi/蓝牙/移动热点/夜间模式；
    /// 右摇杆←→切换，A=打开或开关，LB/RB=调整）</summary>
    System,
    /// <summary>电源（常驻主页，A/点击弹出电源菜单：注销/睡眠/休眠/重启/关机；不可删除/组合，可移动与改颜色大小）</summary>
    Power,
    /// <summary>性能监控（A/点击=开启/关闭置顶悬浮监控条，屏幕上方居中显示帧率/帧延迟/帧波动/CPU/GPU/电池/内存）</summary>
    Monitor,
    /// <summary>文件传输（A/点击=打开局域网传输浮层：搜索同网段设备、连接后互发文件，收到文件需确认）</summary>
    FileTransfer,
    /// <summary>小黄鸭（Lossless Scaling 联动：A/点击=启动并切回游戏后发送补帧热键；磁贴显示安装/运行状态）</summary>
    LosslessScaling,
    /// <summary>屏幕键盘（A/点击=在屏幕左/右边缘打开竖向键盘，点键直接把字符打进当前前台应用）</summary>
    Keyboard,
    /// <summary>小猫咪（订阅式代理：A/点击=开关连接，Y=更新订阅并选最快节点）</summary>
    Clash,
    /// <summary>壁纸（轮番展示在线壁纸，固定大磁贴；A/点击=询问设为桌面或锁屏壁纸）</summary>
    Wallpaper,
    /// <summary>屏幕翻译（A/点击=开关实时翻译；识别聚焦窗口文字并在窗口下方显示译文悬浮字幕条）</summary>
    ScreenTranslate,
    /// <summary>性能控制（用 powercfg 真实切换电源方案与处理器性能偏好 EPP；右摇杆←→切换查看档位/CPU 功耗/CPU 温度/GPU 温度，A=打开调节弹窗）</summary>
    Performance,
    /// <summary>下载模式（A/点击=先设定下载时长与完成动作，随后熄屏静音进入全屏黑色遮罩，只留剩余时间/网速/时钟与两个按钮）</summary>
    DownloadMode,
    // 仅用于反序列化旧版主页游戏库磁贴。
    GameLibrary,
    /// <summary>系统优化（Windows 开关式系统优化集合；主页 A 键默认一键清理/释放内存，并可自定义主页触发动作，Y 键打开优化开关面板）</summary>
    SystemOptimizer
}

/// <summary>系统优化小组件在主页按 A / 单击时触发的快捷功能</summary>
public enum SystemOptimizerAction
{
    /// <summary>清理并释放系统内存（默认）</summary>
    CleanMemory = 0,
    /// <summary>打开系统优化开关面板</summary>
    OpenPanel = 1,
    /// <summary>清理 Windows / 用户临时缓存文件</summary>
    CleanTempFiles = 2,
    /// <summary>刷新系统 DNS 缓存</summary>
    FlushDns = 3,
    /// <summary>深度清理（释放内存 + 清理临时文件 + 刷新 DNS）</summary>
    DeepClean = 4
}

/// <summary>手柄映射的目标类型（仅 GamepadMapping 使用）</summary>
public enum MappingTargetKind
{
    /// <summary>键盘按键（SendInput 注入到前台程序）</summary>
    Key,
    /// <summary>鼠标按键（SendInput 注入到前台程序）</summary>
    Mouse,
    /// <summary>手柄按键（Windows 无法向其它进程注入 XInput，仅在本启动器内派发）</summary>
    Pad
}

/// <summary>一条手柄映射：源手柄键 → 目标（键盘键 / 鼠标键 / 手柄键）</summary>
public class GamepadMapping
{
    /// <summary>源手柄按键（可为组合，如 LB+RB；None=未设置）</summary>
    public GamepadButtons Source { get; set; } = GamepadButtons.None;

    /// <summary>目标类型</summary>
    public MappingTargetKind TargetKind { get; set; } = MappingTargetKind.Key;

    /// <summary>目标键盘虚拟键码（TargetKind=Key 时使用；0=未设置）</summary>
    public int TargetKey { get; set; }

    /// <summary>目标键盘修饰键标志（TargetKind=Key 时使用；见 KeySendService.Mod*）</summary>
    public int TargetMods { get; set; }

    /// <summary>目标鼠标按键（TargetKind=Mouse 时使用；见 KeySendService.Mouse*）</summary>
    public int TargetMouse { get; set; }

    /// <summary>目标手柄按键（TargetKind=Pad 时使用；仅在本启动器内派发）</summary>
    public GamepadButtons TargetPad { get; set; } = GamepadButtons.None;

    /// <summary>深拷贝一条映射（列表编辑与保存时与源对象隔离）</summary>
    public GamepadMapping Clone() => new()
    {
        Source = Source,
        TargetKind = TargetKind,
        TargetKey = TargetKey,
        TargetMods = TargetMods,
        TargetMouse = TargetMouse,
        TargetPad = TargetPad
    };
}

/// <summary>游戏存档目标（仅 WidgetKind.Backup 使用）</summary>
public enum BackupMode
{
    /// <summary>本地：默认 %APPDATA%\GameLocker\backups（可在编辑页指定其他文件夹）</summary>
    Local,
    /// <summary>云端：通过 天翼云 上传到网盘（需先在云端备份设置扫码登录）</summary>
    Cloud
}

/// <summary>图片组轮播速度档位</summary>
public enum PhotoSpeed
{
    /// <summary>快：30 秒</summary>
    Fast,
    /// <summary>慢：3 分钟</summary>
    Slow,
    /// <summary>艺术风格：30 分钟</summary>
    Art
}

/// <summary>性能监控悬浮条在屏幕上的位置（六选一）</summary>
public enum MonitorPosition
{
    TopLeft,
    TopCenter,
    TopRight,
    BottomLeft,
    BottomCenter,
    BottomRight
}

/// <summary>性能监控悬浮条布局样式（横向条 / 竖向栏）</summary>
public enum MonitorLayout
{
    Horizontal,
    Vertical
}

/// <summary>性能监控悬浮条显示哪些数据（可多选，位掩码；编辑页"显示项目"里勾选）</summary>
[Flags]
public enum MonitorMetric
{
    None = 0,
    /// <summary>帧率数字</summary>
    Fps = 1 << 0,
    /// <summary>帧生成时间（ms）</summary>
    FrameTime = 1 << 1,
    /// <summary>帧波动折线</summary>
    FrameGraph = 1 << 2,
    CpuUsage = 1 << 3,
    CpuFreq = 1 << 4,
    CpuTemp = 1 << 5,
    CpuPower = 1 << 6,
    GpuUsage = 1 << 7,
    GpuFreq = 1 << 8,
    GpuPower = 1 << 9,
    /// <summary>电池功耗 / 预计续航</summary>
    Battery = 1 << 10,
    /// <summary>内存占用</summary>
    Memory = 1 << 11,
    /// <summary>GPU 温度（℃）</summary>
    GpuTemp = 1 << 12,
    /// <summary>电池当前电量百分比</summary>
    BatteryPercent = 1 << 13,
    /// <summary>显存占用（GB）</summary>
    GpuVram = 1 << 14,
    /// <summary>当前时间（时:分:秒，24 小时制）</summary>
    Clock = 1 << 15,
    /// <summary>旧版原始帧率选项，仅保留用于配置迁移</summary>
    OriginalFps = 1 << 16,
    /// <summary>TDP 上限（性能控制里保存的持续功耗，未设置显示"自动"）</summary>
    TdpLimit = 1 << 17,
    /// <summary>CPU 睿频状态（开启 / 关闭）</summary>
    CpuBoost = 1 << 18,

    /// <summary>CPU 块的任意一项（用于决定 CPU 块是否显示）</summary>
    CpuAny = CpuUsage | CpuFreq | CpuTemp | CpuPower,
    /// <summary>GPU 块的任意一项（用于决定 GPU 块是否显示）</summary>
    GpuAny = GpuUsage | GpuFreq | GpuPower | GpuTemp,

    /// <summary>默认全开（与旧版一律显示全部指标保持一致）</summary>
    All = Fps | FrameTime | FrameGraph | CpuUsage | CpuFreq | CpuTemp | CpuPower
        | GpuUsage | GpuFreq | GpuPower | Battery | Memory | GpuTemp | BatteryPercent | GpuVram | Clock
        | TdpLimit | CpuBoost
}

/// <summary>性能监控悬浮条主题（6 款差异化视觉风格；保留旧枚举成员名以兼容已有配置）</summary>
public enum MonitorColorTheme
{
    /// <summary>暗玻旗舰：深色磨砂玻璃胶囊 + 多彩高亮指标</summary>
    Default,
    /// <summary>赛博机甲：45° 切角机甲外壳 + 霓虹线框 + LED 分段负载条</summary>
    Neon,
    /// <summary>白瓷浅雾：浅色亮面磨砂玻璃 + 纯白浮卡 + 深色高对比字迹</summary>
    Ice,
    /// <summary>极速仪表：碳纤纹理赛车底盘 + 红金赛道饰条 + 转速表梯度条</summary>
    Sunset,
    /// <summary>复古终端：绿屏 CRT 扫描线 + 等宽像素字体 + 双线终端边框</summary>
    Aurora,
    /// <summary>隐形极简：高透无框悬浮 HUD + 纯白强阴影读数</summary>
    Mono
}

/// <summary>磁贴尺寸（Win10 磁贴风格）</summary>
public enum TileSize
{
    /// <summary>小（1×1）</summary>
    Small,
    /// <summary>长方形（2×1）</summary>
    Wide,
    /// <summary>大（2×2）</summary>
    Large
}

/// <summary>一个可启动的快捷项</summary>
public class LaunchItem
{
    public string Name { get; set; } = "";
    public string Target { get; set; } = "";
    [JsonIgnore] internal string? Arguments { get; set; }
    [JsonIgnore] internal string? WorkingDirectory { get; set; }
    [JsonIgnore] internal string? LaunchIdentity { get; set; }
    public LaunchKind Kind { get; set; } = LaunchKind.App;

    /// <summary>磁贴尺寸（默认长方形）</summary>
    public TileSize Size { get; set; } = TileSize.Wide;

    /// <summary>所属主页页号（0=主主页；副页从 1 开始。磁贴组按组自身页号归属，成员随组显示）</summary>
    public int PageIndex { get; set; }

    /// <summary>副页专属的设置磁贴：跟随所属副页、可删除；主主页的设置磁贴固定在第 0 页且不可删</summary>
    public bool SubPageSettings { get; set; }

    /// <summary>自定义磁贴颜色（#RRGGBB）；为空表示按名称哈希自动配色</summary>
    public string? TileColor { get; set; }

    /// <summary>自定义图标文件名（icons 目录下的 png），为空表示未设置</summary>
    public string? IconFile { get; set; }

    /// <summary>磁贴背景图片文件名（icons 目录下）；设置后整块磁贴铺满图片，不显示图标与名称</summary>
    public string? CoverFile { get; set; }

    /// <summary>磁贴组成员（仅 Kind=Group 时使用）</summary>
    public List<LaunchItem> Members { get; set; } = [];

    /// <summary>小组件类型（仅 Kind=Widget 时使用）</summary>
    public WidgetKind WidgetKind { get; set; } = WidgetKind.Music;

    /// <summary>图片组定向的文件夹绝对路径（仅 WidgetKind.Photos 使用；为空表示未设置）</summary>
    public string? WidgetFolder { get; set; }

    /// <summary>系统小组件当前停在哪一项（仅 WidgetKind.System 使用；见 SystemPanel 枚举顺序，0=Win 设置）</summary>
    public int SystemOption { get; set; }

    /// <summary>系统小组件启用项位掩码（仅 WidgetKind.System 使用；bit = 面板项序号，0 = 全部启用）</summary>
    public int SystemOptionMask { get; set; }

    /// <summary>性能控制小组件当前显示的快捷项（仅 WidgetKind.Performance 使用；见 TileStyle.PerformanceQuickItem）</summary>
    public int PerformanceOption { get; set; }

    /// <summary>性能控制小组件是否启用电源模式快捷项（仅 WidgetKind.Performance 使用）：
    /// 开启后磁贴上 LB/RB 选择档位、A 应用；关闭时 A 打开性能面板</summary>
    public bool PerformancePowerMode { get; set; }

    /// <summary>性能控制小组件是否启用全局锁帧快捷项（仅 WidgetKind.Performance 使用）：
    /// 开启后磁贴上显示当前锁帧值，LB/RB 按 5 帧步进调整、A 应用</summary>
    public bool PerformanceFrameLimit { get; set; }

    /// <summary>性能控制小组件是否启用功耗控制快捷项（仅 WidgetKind.Performance 使用）：
    /// 开启后磁贴上显示持续功耗，LB/RB 按 1W 调整、A 应用（短时/瞬时功耗按比例自动跟随）</summary>
    public bool PerformancePowerLimit { get; set; }

    /// <summary>性能控制小组件是否启用 CPU 频率快捷项（仅 WidgetKind.Performance 使用）：
    /// 开启后磁贴上显示最高频率，LB/RB 按 100MHz 调整、A 应用（0=不限制）</summary>
    public bool PerformanceCpuFrequency { get; set; }

    /// <summary>性能控制小组件是否启用 CPU 睿频快捷项（仅 WidgetKind.Performance 使用）：
    /// 开启后磁贴上显示睿频开关，LB/RB 切换、A 应用</summary>
    public bool PerformanceCpuBoost { get; set; }

    /// <summary>图片组轮播速度档位（仅 WidgetKind.Photos 使用）</summary>
    public PhotoSpeed SlideshowSpeed { get; set; } = PhotoSpeed.Fast;

    /// <summary>图片组切换是否播放淡入动画（仅 WidgetKind.Photos 使用）</summary>
    public bool PhotoAnimation { get; set; } = true;

    /// <summary>磁贴集快照（功能已移除）：仅保留用于旧配置的一次性迁移——把旧磁贴集的快照内容转成一个副页；
    /// 为 null 时不写入 JSON，新配置里不会再出现该字段</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public List<LaunchItem>? Snapshot { get; set; }

    /// <summary>磁贴抽屉的抽屉列表（仅 WidgetKind.Drawer 使用）；为 null 时不写入 JSON。
    /// 每个抽屉是「名称 + 内含磁贴」，主页选中组件时 LB/RB 在各抽屉间导航。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public List<DrawerPage>? Drawers { get; set; }

    /// <summary>映射的手柄按键（仅 WidgetKind.Mapping 使用；None=未映射手柄键）</summary>
    public GamepadButtons MappingPad { get; set; } = GamepadButtons.None;

    /// <summary>映射的键盘虚拟键码（仅 WidgetKind.Mapping 使用；0=未映射键盘键）</summary>
    public int MappingKey { get; set; }

    /// <summary>键盘映射的修饰键标志（仅 WidgetKind.Mapping 使用；见 KeySendService.Mod*）</summary>
    public int MappingMods { get; set; }

    /// <summary>游戏存档目标：本地目录 / 天翼云 云端上传（仅 WidgetKind.Backup 使用）</summary>
    public BackupMode BackupMode { get; set; } = BackupMode.Local;

    /// <summary>游戏存档目标文件夹绝对路径（仅 WidgetKind.Backup 且 BackupMode=Local 时生效；
    /// 为空表示用默认目录 %APPDATA%\GameLocker\backups。Cloud 模式下忽略此值）</summary>
    public string? BackupFolder { get; set; }

    /// <summary>游戏存档保留份数（仅 WidgetKind.Backup 使用；默认保留最近 5 份）</summary>
    public int BackupKeep { get; set; } = 5;

    /// <summary>手柄映射列表（仅 WidgetKind.GamepadMap 使用；一条映射=一个手柄键映射到键盘/鼠标/手柄输出）</summary>
    public List<GamepadMapping> GamepadMappings { get; set; } = [];

    /// <summary>注入用的代理 DLL 文件名（仅 WidgetKind.OptiScaler 使用；空=自动按 wiki 建议，默认 dxgi.dll）</summary>
    public string? OptiDllName { get; set; }

    /// <summary>OptiScaler.ini 的 Dx12Upscaler 项（仅 WidgetKind.OptiScaler 使用；默认 auto）</summary>
    public string OptiDx12Upscaler { get; set; } = "auto";

    /// <summary>OptiScaler.ini 的帧生成开关（仅 WidgetKind.OptiScaler 使用；写 FrameGen 段的 Enabled）</summary>
    public bool OptiFrameGen { get; set; } = true;

    /// <summary>帧生成输入源（写 FrameGen 段的 FGInput；auto/nofg/dlssg/nvngxfg/fsrfg/fsrfg30/xefg/upscaler）</summary>
    public string OptiFgInput { get; set; } = "auto";

    /// <summary>帧生成输出（写 FrameGen 段的 FGOutput；auto/nofg/fsrfg/xefg/dlssg）</summary>
    public string OptiFgOutput { get; set; } = "auto";

    /// <summary>帧生成倍数（写 DLSSG / XeFG 段的 InterpolationCount；auto 或 1=2X … 5=6X）</summary>
    public string OptiFgMultiplier { get; set; } = "auto";

    /// <summary>FSR4 画质档（写 [FSR] 段的 Fsr4Preset；auto 或 0=原生AA … 5=超级性能）</summary>
    public string OptiFsr4Preset { get; set; } = "auto";

    /// <summary>FSR4 附加文件（官方包不含，选 FSR4 时必须注入）：int8=兼容卡（默认）/ fp8=RDNA4</summary>
    public string OptiFsr4Files { get; set; } = "int8";

    /// <summary>显式指定的本地 OptiScaler 包路径（目录或 zip/7z/rar）；为空时"本地包"渠道扫描
    /// %APPDATA%\GameLocker\optiscaler\local 文件夹。仅 OptiChannel=local 时使用。</summary>
    public string? OptiLocalPackage { get; set; }

    /// <summary>要注入的 OptiScaler 版本渠道（仅 WidgetKind.OptiScaler 使用）：stable=官方正式版，
    /// beta=社区镜像的最新预览版（OptiScaler-Betas），local=不联网、直接用本地包文件夹里的包。
    /// 三种渠道 ini 与用法一致，只是取包来源不同。</summary>
    public string OptiChannel { get; set; } = "stable";

    /// <summary>选定的 OptiScaler Release 标签（如 v0.9.4；空=自动取该渠道最新版）</summary>
    public string OptiVersionTag { get; set; } = "";

    /// <summary>选定的 FSR4 附加包 Release 标签（空=自动取最新版）</summary>
    public string OptiFsr4VersionTag { get; set; } = "";

    /// <summary>性能监控悬浮条位置（仅 WidgetKind.Monitor 使用）</summary>
    public MonitorPosition MonitorPos { get; set; } = MonitorPosition.TopCenter;

    /// <summary>性能监控悬浮条样式（仅 WidgetKind.Monitor 使用；横向条 / 竖向栏）</summary>
    public MonitorLayout MonitorLayout { get; set; } = MonitorLayout.Horizontal;

    /// <summary>性能监控悬浮条大小倍率（仅 WidgetKind.Monitor 使用；1.0 = 100%，编辑页按百分比调节，0.7~2.0）</summary>
    public double MonitorScale { get; set; } = 1.0;

    /// <summary>性能监控悬浮条显示哪些数据（仅 WidgetKind.Monitor 使用；默认全开）</summary>
    public MonitorMetric MonitorMetrics { get; set; } = MonitorMetric.All;

    /// <summary>性能监控悬浮条配色方案（仅 WidgetKind.Monitor 使用；背景固定透明，配色作用于标题、数值与色条）</summary>
    public MonitorColorTheme MonitorColor { get; set; } = MonitorColorTheme.Default;

    /// <summary>性能监控悬浮条是否常开（仅 WidgetKind.Monitor 使用）：开启后切出本软件也一直显示；
    /// 关闭则仅在本软件前台或检测到全屏游戏时显示</summary>
    public bool MonitorAlwaysOn { get; set; }

    /// <summary>屏幕键盘贴在屏幕右侧（仅 WidgetKind.Keyboard 使用；false=贴左侧）</summary>
    public bool KeyboardDockRight { get; set; }

    /// <summary>从底栏隐藏该条目（仍保留在启动器磁贴里；默认 false 表示显示在底栏）</summary>
    public bool DockHidden { get; set; }

    /// <summary>
    /// 只在底栏显示、不上启动器主页磁贴（从底栏"添加应用/文件夹/网址/拖入"创建的条目默认 true）。
    /// 条目本身仍保存在 items.json，只是主页不再排布它。
    /// </summary>
    public bool LauncherHidden { get; set; }

    /// <summary>屏幕键盘按 QWERTY 排列字母（仅 WidgetKind.Keyboard 使用；false=按 a–z 顺序）</summary>
    public bool KeyboardQwerty { get; set; }

    /// <summary>屏幕键盘输入方式（仅 WidgetKind.Keyboard 使用；0=全键 1=九键 2=五笔）</summary>
    public int KeyboardMode { get; set; }

    /// <summary>文件传输的可发送目录（仅 WidgetKind.FileTransfer 使用；空=系统下载文件夹，浮层里列出该目录顶层文件）</summary>
    public string? FileTransferSendFolder { get; set; }

    /// <summary>文件传输的接收目录（仅 WidgetKind.FileTransfer 使用；空=系统下载文件夹，收到的文件直接存这里）</summary>
    public string? FileTransferRecvFolder { get; set; }

    /// <summary>手动指定的 LosslessScaling.exe 路径（仅 WidgetKind.LosslessScaling 使用；空=按 Steam 库自动检测）</summary>
    public string? LosslessPath { get; set; }

    /// <summary>插帧引擎：LSFG（默认，小黄鸭）或 FRAYXEL（内置开源双向光流引擎）。</summary>
    public string FrameGenEngine { get; set; } = "LSFG";

    /// <summary>Frayxel 合成档位：standard / balanced（默认）/ performance。</summary>
    public string FrayxelQuality { get; set; } = "balanced";

    /// <summary>Frayxel 插帧模式：fixed（默认，固定倍率）或 adaptive（自适应目标帧率）。</summary>
    public string FrayxelMode { get; set; } = "fixed";

    /// <summary>Frayxel 固定倍率（2..6，默认 2）。</summary>
    public int FrayxelMultiplier { get; set; } = 2;

    /// <summary>Frayxel 自适应目标帧率（30..240，默认 120）。</summary>
    public int FrayxelTargetFps { get; set; } = 120;

    /// <summary>Frayxel HDR 支持（scRGB 线性光，开启时若显示器启用 HDR 则自动启用 HDR 链路）。</summary>
    public bool FrayxelHdr { get; set; }

    /// <summary>Frayxel VRR / 允许撕裂（DXGI_PRESENT_ALLOW_TEARING，降低输出延迟）。</summary>
    public bool FrayxelAllowTearing { get; set; } = true;

    /// <summary>Frayxel WGC 捕获鼠标光标（建议开启，避免游戏内指针被覆盖层遮挡）。</summary>
    public bool FrayxelCaptureCursor { get; set; } = true;

    public string OptiCaptureFrameGeneration { get; set; } = "xefg";
    public string OptiCaptureUpscaler { get; set; } = "ffx";
    public string OptiCaptureVSync { get; set; } = "inherit";
    public string OptiCaptureFpsOverlay { get; set; } = "inherit";
    public string OptiCaptureMenuScale { get; set; } = "inherit";
    public string OptiCaptureMenuLanguage { get; set; } = "zh-CN";
    public string OptiCaptureSharpness { get; set; } = "inherit";

    /// <summary>选中的小黄鸭配置名（Settings.xml 中 Game Profiles 的 Title，仅 WidgetKind.LosslessScaling 使用；
    /// 空=不指定，完全跟随小黄鸭自己的匹配）</summary>
    public string? LosslessProfile { get; set; }

    /// <summary>是否按下方勾选项自动优化小黄鸭配置（仅 WidgetKind.LosslessScaling 使用）；
    /// 优化值直接写进 Settings.xml 的目标配置，在小黄鸭启动前生效</summary>
    public bool LosslessOptimize { get; set; }

    /// <summary>优化：捕获缓冲改为 1 帧（QueueTarget=1）。0=无缓冲延迟最低但容易抖动</summary>
    public bool LosslessOptQueue { get; set; } = true;

    /// <summary>优化：MaxFrameLatency=3。官方推荐 2–3；设为 1 会频繁 CPU/GPU 同步，反而更卡</summary>
    public bool LosslessOptFrameLatency { get; set; } = true;

    /// <summary>优化：优先使用 WGC 捕获（仅 Windows 11 24H2+ 生效，旧系统保持 DXGI）</summary>
    public bool LosslessOptWgc { get; set; } = true;

    /// <summary>优化：开启 G-Sync/VRR 支持（显示器支持可变刷新率时再开）</summary>
    public bool LosslessOptGsync { get; set; }

    /// <summary>优化：按显示器分辨率自动设置 FlowScale（1080p=90 / 1440p=70 / 4K=45）</summary>
    public bool LosslessOptFlowScale { get; set; } = true;

    /// <summary>优化：关闭小黄鸭内置 FPS 计数器，减少覆盖层干扰</summary>
    public bool LosslessOptHideFps { get; set; }

    /// <summary>小猫咪：Clash/Mihomo 订阅链接（仅 WidgetKind.Clash 使用）</summary>
    public string ProxySubscription { get; set; } = "";

    /// <summary>小猫咪：本地混合代理端口（仅 WidgetKind.Clash 使用；默认 7897）</summary>
    public int ProxyPort { get; set; } = 7897;

    /// <summary>小猫咪：当前选中的节点名（仅 WidgetKind.Clash 使用；空=由内核自动决定）</summary>
    public string ProxySelected { get; set; } = "";

    /// <summary>小猫咪：代理模式（"rule"=规则，"global"=全局；仅 WidgetKind.Clash 使用）</summary>
    public string ProxyMode { get; set; } = "rule";

    /// <summary>壁纸来源（仅 WidgetKind.Wallpaper 使用）："bing"=Bing 每日壁纸，"picsum"=Picsum 随机壁纸</summary>
    public string WallpaperSource { get; set; } = "bing";

    /// <summary>收藏的壁纸文件名（仅 WidgetKind.Wallpaper 使用；收藏的壁纸在轮播中出现得更频繁）</summary>
    public List<string> WallpaperLiked { get; set; } = [];

    /// <summary>排除的壁纸文件名（仅 WidgetKind.Wallpaper 使用；排除的壁纸不再参与轮播）</summary>
    public List<string> WallpaperBlocked { get; set; } = [];

    /// <summary>屏幕翻译引擎（仅 WidgetKind.ScreenTranslate 使用）："free"=免费公共接口，"azure"=Azure 翻译</summary>
    public string TranslateEngine { get; set; } = "free";

    /// <summary>Azure 翻译的订阅 Key（仅 WidgetKind.ScreenTranslate 且引擎为 azure 时使用）</summary>
    public string? TranslateApiKey { get; set; }

    /// <summary>Azure 翻译的资源区域（如 eastasia；仅 WidgetKind.ScreenTranslate 且引擎为 azure 时使用）</summary>
    public string? TranslateRegion { get; set; }

    /// <summary>识别/翻译的源语言（仅 WidgetKind.ScreenTranslate 使用）："auto"/"zh"/"en"/"ja"</summary>
    public string TranslateSource { get; set; } = "auto";

    /// <summary>译文目标语言（仅 WidgetKind.ScreenTranslate 使用）："zh"/"en"/"ja"</summary>
    public string TranslateTarget { get; set; } = "zh";

    /// <summary>系统优化小组件在主页按 A / 点击触发的快捷动作（仅 WidgetKind.SystemOptimizer 使用，默认清理内存）</summary>
    public SystemOptimizerAction OptimizerHomeAction { get; set; } = SystemOptimizerAction.CleanMemory;

    /// <summary>深拷贝一个快捷项（含组成员），用于复制/迁移时与源数据隔离</summary>
    public LaunchItem Clone() => new()
    {
        Name = Name,
        Target = Target,
        Kind = Kind,
        Size = Size,
        PageIndex = PageIndex,
        TileColor = TileColor,
        IconFile = IconFile,
        CoverFile = CoverFile,
        WidgetKind = WidgetKind,
        WidgetFolder = WidgetFolder,
        SystemOption = SystemOption,
        SystemOptionMask = SystemOptionMask,
        PerformanceOption = PerformanceOption,
        PerformancePowerMode = PerformancePowerMode,
        PerformanceFrameLimit = PerformanceFrameLimit,
        PerformancePowerLimit = PerformancePowerLimit,
        PerformanceCpuFrequency = PerformanceCpuFrequency,
        PerformanceCpuBoost = PerformanceCpuBoost,
        SlideshowSpeed = SlideshowSpeed,
        PhotoAnimation = PhotoAnimation,
        MappingPad = MappingPad,
        MappingKey = MappingKey,
        MappingMods = MappingMods,
        BackupMode = BackupMode,
        BackupFolder = BackupFolder,
        BackupKeep = BackupKeep,
        OptiDllName = OptiDllName,
        OptiDx12Upscaler = OptiDx12Upscaler,
        OptiFrameGen = OptiFrameGen,
        OptiFgInput = OptiFgInput,
        OptiFgOutput = OptiFgOutput,
        OptiFgMultiplier = OptiFgMultiplier,
        OptiFsr4Preset = OptiFsr4Preset,
        OptiFsr4Files = OptiFsr4Files,
        OptiLocalPackage = OptiLocalPackage,
        OptiChannel = OptiChannel,
        OptiVersionTag = OptiVersionTag,
        OptiFsr4VersionTag = OptiFsr4VersionTag,
        MonitorPos = MonitorPos,
        MonitorLayout = MonitorLayout,
        MonitorScale = MonitorScale,
        MonitorColor = MonitorColor,
        MonitorMetrics = MonitorMetrics,
        MonitorAlwaysOn = MonitorAlwaysOn,
        FileTransferSendFolder = FileTransferSendFolder,
        FileTransferRecvFolder = FileTransferRecvFolder,
        LosslessPath = LosslessPath,
        FrameGenEngine = FrameGenEngine,
        FrayxelQuality = FrayxelQuality,
        FrayxelMode = FrayxelMode,
        FrayxelMultiplier = FrayxelMultiplier,
        FrayxelTargetFps = FrayxelTargetFps,
        FrayxelHdr = FrayxelHdr,
        FrayxelAllowTearing = FrayxelAllowTearing,
        FrayxelCaptureCursor = FrayxelCaptureCursor,
        OptiCaptureFrameGeneration = OptiCaptureFrameGeneration,
        OptiCaptureUpscaler = OptiCaptureUpscaler,
        OptiCaptureVSync = OptiCaptureVSync,
        OptiCaptureFpsOverlay = OptiCaptureFpsOverlay,
        OptiCaptureMenuScale = OptiCaptureMenuScale,
        OptiCaptureMenuLanguage = OptiCaptureMenuLanguage,
        OptiCaptureSharpness = OptiCaptureSharpness,
        LosslessProfile = LosslessProfile,
        LosslessOptimize = LosslessOptimize,
        LosslessOptQueue = LosslessOptQueue,
        LosslessOptFrameLatency = LosslessOptFrameLatency,
        LosslessOptWgc = LosslessOptWgc,
        LosslessOptGsync = LosslessOptGsync,
        LosslessOptFlowScale = LosslessOptFlowScale,
        LosslessOptHideFps = LosslessOptHideFps,
        ProxySubscription = ProxySubscription,
        ProxyPort = ProxyPort,
        ProxySelected = ProxySelected,
        ProxyMode = ProxyMode,
        WallpaperSource = WallpaperSource,
        WallpaperLiked = [.. WallpaperLiked],
        WallpaperBlocked = [.. WallpaperBlocked],
        TranslateEngine = TranslateEngine,
        TranslateApiKey = TranslateApiKey,
        TranslateRegion = TranslateRegion,
        TranslateSource = TranslateSource,
        TranslateTarget = TranslateTarget,
        OptimizerHomeAction = OptimizerHomeAction,
        GamepadMappings = [.. GamepadMappings.Select(m => m.Clone())],
        DockHidden = DockHidden,
        LauncherHidden = LauncherHidden,
        Members = [.. Members.Select(m => m.Clone())],
        Drawers = Drawers is null ? null : [.. Drawers.Select(d => d.Clone())]
    };

    /// <summary>图标存放目录（%APPDATA%\GameLocker\icons）</summary>
    public static readonly string IconsDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GameLocker", "icons");

    /// <summary>无图标时界面显示的字形（按类型区分）</summary>
    [JsonIgnore]
    public string Glyph => Kind switch
    {
        LaunchKind.Url => "\uE774",    // globe
        LaunchKind.Folder => "\uE8B7", // folder
        LaunchKind.Group => "\uE71D",  // 应用网格（磁贴组）
        LaunchKind.Widget => WidgetKind switch
        {
            WidgetKind.Photos => "\uE8B9",          // 相册图片（图片组）
            WidgetKind.TileSet => "\uE80A",         // 集合（磁贴集）
            WidgetKind.Settings => "\uE713",        // 齿轮（设置）
            WidgetKind.Weather => "\uE753",         // 云朵（天气）
            WidgetKind.Mapping => "\uE71B",         // 快捷链接（磁贴映射）
            WidgetKind.Trainer => "\uE90F",         // 修改工具（修改器）
            WidgetKind.Backup => "\uE74E",          // 磁盘保存（游戏存档）
            WidgetKind.GamepadMap => "\uE7FC",      // 游戏手柄（手柄映射）
            WidgetKind.OptiScaler => "\uE8C8",      // 层叠画幅（OptiScaler）
            WidgetKind.Drawer => "\uE8F1",          // 抽屉收纳（磁贴抽屉）
            WidgetKind.RecycleBin => "\uE74D",      // 回收站
            WidgetKind.Foreground => "\uE769",      // 冻结暂停（前台应用）
            WidgetKind.System => "\uE9E9",          // 控台滑杆（系统）
            WidgetKind.Power => "\uE7E8",           // 电源按钮（电源）
            WidgetKind.Monitor => "\uE7F4",         // 显示器监视（性能监控）
            WidgetKind.FileTransfer => "\uE8AB",    // 双向传输（文件传输）
            WidgetKind.LosslessScaling => "\uE768", // 补帧运行（小黄鸭）
            WidgetKind.Keyboard => "\uE765",        // 软键盘（屏幕键盘）
            WidgetKind.Clash => "\U0001F431",       // 猫咪剪影（小猫咪）
            WidgetKind.Wallpaper => "\uE91B",       // 桌面壁纸（壁纸）
            WidgetKind.ScreenTranslate => "\uE8C1", // 双语翻译（屏幕翻译）
            WidgetKind.Performance => "\uE945",     // 高能闪电（性能控制）
            WidgetKind.DownloadMode => "\uE896",    // 下载箭头（下载模式）
            WidgetKind.SystemOptimizer => "\uE9D9", // 系统调校（系统优化）
            _ => "\uE8D6"                           // 音乐音符（音乐控制器）
        },
        _ => "\uE7F8"                  // desktop
    };

    [JsonIgnore]
    public bool HasCover => !string.IsNullOrEmpty(CoverFile) && IsValidImageFile(CoverFilePath);

    /// <summary>映射小组件当前映射的按键显示名（手柄键或键盘键；未设置为"未设置"）</summary>
    [JsonIgnore]
    public string MappingLabel => KeySendService.MappingLabel((int)MappingPad, MappingKey, MappingMods);

    /// <summary>手柄映射条数摘要（如 "3 条映射"；0 条为"未设置映射"）</summary>
    [JsonIgnore]
    public string GamepadMapLabel => GamepadMappings.Count == 0 ? "未设置映射" : $"{GamepadMappings.Count} 条映射";

    /// <summary>存在且非空（0 字节的残留文件会导致解码失败、磁贴空白）</summary>
    private static bool IsValidImageFile(string path)
    {
        try { return new FileInfo(path).Length > 0; }
        catch { return false; }
    }

    [JsonIgnore]
    public string CoverFilePath => Path.Combine(IconsDir, CoverFile ?? "");

    /// <summary>解码后的图片源缓存（key=路径+解码宽度；弱引用，磁贴移除后可被回收）</summary>
    private static readonly Dictionary<string, WeakReference<BitmapImage>> ImageCache =
        new(StringComparer.OrdinalIgnoreCase);
    private const int ImageCacheLimit = 256;

    /// <summary>清空解码缓存（图标文件被重新生成后调用，避免继续使用旧图）</summary>
    public static void ClearImageCache() => ImageCache.Clear();

    /// <summary>按路径复用 BitmapImage，并按磁贴显示尺寸限制解码宽，避免重建磁贴时反复解码大图</summary>
    internal static ImageSource? CachedImage(string path, int decodeWidth)
    {
        var key = path + "#" + decodeWidth;
        if (ImageCache.TryGetValue(key, out var weak) && weak.TryGetTarget(out var cached)) return cached;
        try
        {
            var bmp = new BitmapImage();
            if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
            bmp.UriSource = new Uri(path);
            if (ImageCache.Count >= ImageCacheLimit) ImageCache.Clear();
            ImageCache[key] = new WeakReference<BitmapImage>(bmp);
            return bmp;
        }
        catch { return null; }
    }

    /// <summary>ImageBrush.ImageSource 绑定（UI 线程求值，无图片为 null）</summary>
    [JsonIgnore]
    public ImageSource? CoverImage
    {
        get
        {
            if (!HasCover) return null;
            return CachedImage(CoverFilePath, 640);
        }
    }

    /// <summary>有背景图片时不显示图标/名称</summary>
    [JsonIgnore]
    public bool ShowIconAndName => !HasCover;

    [JsonIgnore]
    public bool HasIcon => ShowIconAndName && !string.IsNullOrEmpty(IconFile) && File.Exists(IconFilePath);

    [JsonIgnore]
    public string IconFilePath => Path.Combine(IconsDir, IconFile ?? "");

    /// <summary>Image.Source 绑定（UI 线程求值，无图标为 null）</summary>
    [JsonIgnore]
    public ImageSource? IconImage
    {
        get
        {
            if (!HasIcon) return null;
            return CachedImage(IconFilePath, 256);
        }
    }

    [JsonIgnore]
    public Visibility IconVisibility => HasIcon ? Visibility.Visible : Visibility.Collapsed;

    [JsonIgnore]
    public Visibility GlyphVisibility => HasIcon ? Visibility.Collapsed : Visibility.Visible;
}
