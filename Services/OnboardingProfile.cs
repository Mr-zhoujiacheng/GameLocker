using GameLocker.Models;

namespace GameLocker.Services;

/// <summary>首次引导中的窗口出现形态。</summary>
public enum OnboardingWindowStyle
{
    StartMenu,
    DockLeft,
    FloatCenter,
    DockRight
}

/// <summary>
/// 首次安装引导向导的配置模型：集中管理各步骤选择、合法性校验、摘要文案，以及与 <see cref="AppSettings"/> 的双向映射。
/// </summary>
public sealed class OnboardingProfile
{
    // 步骤 1：核心功能（多选，至少选一项）
    public bool StoreSoftware { get; set; } = true;
    public bool StoreGames { get; set; } = true;
    public bool SystemEnabled { get; set; }

    // 步骤 3：窗口停靠形态（单选）
    public OnboardingWindowStyle WindowStyle { get; set; } = OnboardingWindowStyle.StartMenu;

    // 步骤 4：视觉风格与玻璃质感
    public TileTheme Theme { get; set; } = TileTheme.MechaWorkshop;
    public bool GlassEffect { get; set; } = true;

    // 步骤 5：基础使用习惯（多选）
    public bool AutoStart { get; set; }
    public bool HideAfterLaunch { get; set; } = true;
    public bool UiSoundEnabled { get; set; } = true;
    public bool TabletMode { get; set; }

    public bool HasAnyStorageTarget => StoreSoftware || StoreGames || SystemEnabled;

    /// <summary>根据窗口停靠位置推断卡包默认呼出边（与主页停靠边错开）。</summary>
    public DockSide PredictedCardPackSide
    {
        get
        {
            var launcherSide = WindowStyle switch
            {
                OnboardingWindowStyle.DockLeft => DockSide.Left,
                OnboardingWindowStyle.DockRight => DockSide.Right,
                _ => DockSide.Center
            };
            return GameLibrarySummonSettings.ResolveSide(GameLibrarySide.Automatic, launcherSide).Side;
        }
    }

    public string StorageSummary
    {
        get
        {
            var parts = new List<string>(3);
            if (StoreSoftware) parts.Add("抽屉");
            if (StoreGames) parts.Add("卡包");
            if (SystemEnabled) parts.Add("系统顶栏/底栏");
            return parts.Count > 0 ? string.Join(" + ", parts) : "未选择";
        }
    }

    public string WindowStyleName => WindowStyle switch
    {
        OnboardingWindowStyle.StartMenu => "开始菜单模式",
        OnboardingWindowStyle.DockLeft => "左侧停靠",
        OnboardingWindowStyle.FloatCenter => "居中悬浮",
        OnboardingWindowStyle.DockRight => "右侧停靠",
        _ => "开始菜单模式"
    };

    public string WindowSummonHint => WindowStyle switch
    {
        OnboardingWindowStyle.StartMenu => "按 Win 键、F7 或手柄 LT+RT 呼出",
        OnboardingWindowStyle.DockLeft => "左边缘右滑、F7 或手柄 LT+RT 呼出",
        OnboardingWindowStyle.FloatCenter => "顶边缘下滑、F7 或手柄 LT+RT 呼出",
        OnboardingWindowStyle.DockRight => "右边缘左滑、F7 或手柄 LT+RT 呼出",
        _ => "按 F7 或手柄 LT+RT 呼出"
    };

    public static string ThemeName(TileTheme theme) => theme switch
    {
        TileTheme.NeonCyber => "液态玻璃",
        TileTheme.MechaWorkshop => "机甲装备",
        TileTheme.WarmPaper => "暖白纸面",
        TileTheme.NightVoyage => "深黑夜航",
        TileTheme.SilverMist => "雾银柔光",
        TileTheme.BlackGold => "黑金臻选",
        TileTheme.PixelArcade => "像素街机",
        TileTheme.Cyberpunk => "赛博朋克",
        TileTheme.PopComic => "漫绘波普",
        TileTheme.RetroCrt => "荧光终端",
        TileTheme.CrimsonObsidian => "绯红暗刃",
        TileTheme.AuroraEmerald => "极光秘境",
        _ => "机甲装备"
    };

    /// <summary>从当前应用设置构建引导初始值（重开引导时保留用户当前偏好；全新安装默认双选便于体验）。</summary>
    public static OnboardingProfile FromSettings(AppSettings settings, bool isFirstRun)
    {
        var windowStyle = settings.StartMenuMode
            ? OnboardingWindowStyle.StartMenu
            : settings.SidebarSide switch
            {
                DockSide.Left => OnboardingWindowStyle.DockLeft,
                DockSide.Right => OnboardingWindowStyle.DockRight,
                _ => OnboardingWindowStyle.FloatCenter
            };

        return new OnboardingProfile
        {
            StoreSoftware = isFirstRun ? true : (settings.DrawerEnabled || (!settings.GameLibraryEnabled && !settings.SystemEnabled)),
            StoreGames = isFirstRun ? true : settings.GameLibraryEnabled,
            SystemEnabled = settings.SystemEnabled,
            WindowStyle = windowStyle,
            Theme = settings.TileTheme,
            GlassEffect = settings.GlassEffect,
            AutoStart = settings.AutoStart,
            HideAfterLaunch = settings.HideAfterLaunch,
            UiSoundEnabled = settings.UiSoundEnabled,
            TabletMode = settings.TabletMode
        };
    }

    /// <summary>将引导选择落到 <see cref="AppSettings"/>，并标记引导已完成。</summary>
    public void ApplyTo(AppSettings settings)
    {
        settings.DrawerEnabled = StoreSoftware;
        settings.GameLibraryEnabled = StoreGames;

        switch (WindowStyle)
        {
            case OnboardingWindowStyle.StartMenu:
                settings.StartMenuMode = true;
                settings.SidebarSide = DockSide.Center;
                break;
            case OnboardingWindowStyle.DockLeft:
                settings.StartMenuMode = false;
                settings.SidebarSide = DockSide.Left;
                break;
            case OnboardingWindowStyle.FloatCenter:
                settings.StartMenuMode = false;
                settings.SidebarSide = DockSide.Center;
                break;
            case OnboardingWindowStyle.DockRight:
                settings.StartMenuMode = false;
                settings.SidebarSide = DockSide.Right;
                break;
        }

        settings.TileTheme = Theme;
        settings.BackgroundColor = LauncherAppearance.ThemeBackground(Theme);
        settings.GlassEffect = GlassEffect;

        settings.AutoStart = AutoStart;
        settings.HideAfterLaunch = HideAfterLaunch;
        settings.SummonAnimation = true;
        settings.UiSoundEnabled = UiSoundEnabled;
        settings.TabletMode = TabletMode;
        settings.SystemEnabled = SystemEnabled;
        if (SystemEnabled) settings.DockTaskbarMode = 0;
        settings.OnboardingCompleted = true;
    }
}
