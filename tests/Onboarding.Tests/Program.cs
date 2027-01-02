using GameLocker.Models;
using GameLocker.Services;

var failures = 0;

void Check(string name, bool condition, string? detail = null)
{
    if (condition)
    {
        Console.WriteLine($"PASS: {name}");
    }
    else
    {
        failures++;
        Console.WriteLine($"FAIL: {name}" + (detail is not null ? $" ({detail})" : ""));
    }
}

// 1. 全新安装默认双选（软件 + 游戏），方便用户完整体验抽屉与卡包
{
    var s = new AppSettings { DrawerEnabled = false, GameLibraryEnabled = false, StartMenuMode = true };
    var p = OnboardingProfile.FromSettings(s, isFirstRun: true);
    Check("全新安装默认勾选软件与游戏", p.StoreSoftware && p.StoreGames && p.HasAnyStorageTarget);
    Check("全新安装默认窗口形态与设置一致", p.WindowStyle == OnboardingWindowStyle.StartMenu);
    Check("默认摘要显示双开", p.StorageSummary.Contains("抽屉") && p.StorageSummary.Contains("卡包"));
}

// 2. 重开引导保留用户已有设置
{
    var s = new AppSettings
    {
        DrawerEnabled = false,
        GameLibraryEnabled = true,
        StartMenuMode = false,
        SidebarSide = DockSide.Right,
        TileTheme = TileTheme.Cyberpunk,
        GlassEffect = false,
        AutoStart = true,
        HideAfterLaunch = false,
        UiSoundEnabled = false,
        TabletMode = true,
        SystemEnabled = true
    };
    var p = OnboardingProfile.FromSettings(s, isFirstRun: false);
    Check("重开引导保留仅游戏设置", !p.StoreSoftware && p.StoreGames);
    Check("重开引导保留右侧停靠", p.WindowStyle == OnboardingWindowStyle.DockRight);
    Check("重开引导保留主题与磨砂", p.Theme == TileTheme.Cyberpunk && !p.GlassEffect);
    Check("重开引导保留全部使用习惯",
        p.AutoStart && !p.HideAfterLaunch && !p.UiSoundEnabled && p.TabletMode && p.SystemEnabled);
}

// 3. 仅选软件 -> 开启抽屉、关闭卡包，并标记 OnboardingCompleted，弹出动画始终开启
{
    var s = new AppSettings { DrawerEnabled = false, GameLibraryEnabled = true, SummonAnimation = false, OnboardingCompleted = false };
    var p = new OnboardingProfile
    {
        StoreSoftware = true,
        StoreGames = false,
        WindowStyle = OnboardingWindowStyle.DockLeft,
        Theme = TileTheme.WarmPaper,
        GlassEffect = true,
        AutoStart = true,
        HideAfterLaunch = true,
        UiSoundEnabled = false,
        TabletMode = true,
        SystemEnabled = false
    };
    p.ApplyTo(s);
    Check("仅选软件开启抽屉并关闭卡包", s.DrawerEnabled && !s.GameLibraryEnabled);
    Check("左侧停靠关闭开始菜单模式并设 SidebarSide=Left", !s.StartMenuMode && s.SidebarSide == DockSide.Left);
    Check("应用主题同时同步对应背景色",
        s.TileTheme == TileTheme.WarmPaper && s.BackgroundColor == LauncherAppearance.WarmPaperBackground);
    Check("完成引导后弹出动画默认保持开启", s.SummonAnimation);
    Check("完成引导后标记 OnboardingCompleted=true", s.OnboardingCompleted);
    Check("左侧停靠时卡包默认呼出边自动错开到右侧", p.PredictedCardPackSide == DockSide.Right);
}

// 4. 仅选游戏 + 右侧停靠 -> 关闭抽屉、开启卡包、卡包呼出边自动错开到左侧
{
    var s = new AppSettings();
    var p = new OnboardingProfile
    {
        StoreSoftware = false,
        StoreGames = true,
        WindowStyle = OnboardingWindowStyle.DockRight,
        Theme = TileTheme.BlackGold,
        GlassEffect = false
    };
    p.ApplyTo(s);
    Check("仅选游戏关闭抽屉并开启卡包", !s.DrawerEnabled && s.GameLibraryEnabled);
    Check("右侧停靠设 SidebarSide=Right", !s.StartMenuMode && s.SidebarSide == DockSide.Right);
    Check("右侧停靠时卡包自动错开到左侧", p.PredictedCardPackSide == DockSide.Left);
    Check("黑金主题同步背景色", s.BackgroundColor == LauncherAppearance.BlackGoldBackground && !s.GlassEffect);
}

// 5. 居中悬浮与开始菜单模式映射
{
    var s = new AppSettings { StartMenuMode = true, SidebarSide = DockSide.Left };
    new OnboardingProfile { WindowStyle = OnboardingWindowStyle.FloatCenter }.ApplyTo(s);
    Check("居中悬浮关闭开始菜单模式并设 SidebarSide=Center", !s.StartMenuMode && s.SidebarSide == DockSide.Center);

    new OnboardingProfile { WindowStyle = OnboardingWindowStyle.StartMenu }.ApplyTo(s);
    Check("开始菜单模式开启 StartMenuMode 并设 SidebarSide=Center", s.StartMenuMode && s.SidebarSide == DockSide.Center);
}

// 6. 仅选系统功能 -> HasAnyStorageTarget 为 true，应用时开启系统顶栏/底栏；三项都未选时为 false
{
    var s = new AppSettings { DrawerEnabled = true, GameLibraryEnabled = true, SystemEnabled = false, DockTaskbarMode = 1 };
    var sysOnly = new OnboardingProfile { StoreSoftware = false, StoreGames = false, SystemEnabled = true };
    Check("仅选系统功能时 HasAnyStorageTarget 为 true", sysOnly.HasAnyStorageTarget);
    Check("仅选系统功能摘要包含系统顶栏/底栏", sysOnly.StorageSummary.Contains("系统"));
    sysOnly.ApplyTo(s);
    Check("仅选系统功能会开启 SystemEnabled 并重置 DockTaskbarMode", s.SystemEnabled && s.DockTaskbarMode == 0 && !s.DrawerEnabled && !s.GameLibraryEnabled);

    var empty = new OnboardingProfile { StoreSoftware = false, StoreGames = false, SystemEnabled = false };
    Check("三项核心功能均未选时 HasAnyStorageTarget 为 false", !empty.HasAnyStorageTarget);
}

// 7. 全屏模式主题覆盖桌面外观主题并在退出时恢复，且内部全屏主题不污染持久化配置
{
    AppSettings.IsBigScreenSessionActive = false;
    var s = new AppSettings
    {
        TileTheme = TileTheme.WarmPaper,
        XboxBigScreenMode = false,
        BigScreenTheme = BigScreenTheme.PlayStation
    };
    Check("未启用全屏模式时使用原桌面主题", !s.IsBigScreenThemeOverrideActive && s.EffectiveTileTheme == TileTheme.WarmPaper);

    s.XboxBigScreenMode = true;
    Check("启用全屏模式且主题为 PS5 时覆盖为 BigScreenPlayStation",
        s.IsBigScreenThemeOverrideActive && s.EffectiveTileTheme == TileTheme.BigScreenPlayStation && s.TileTheme == TileTheme.WarmPaper);

    s.BigScreenTheme = BigScreenTheme.Xbox;
    Check("切换全屏主题为 Xbox 时同步覆盖为 BigScreenXbox",
        s.EffectiveTileTheme == TileTheme.BigScreenXbox && s.TileTheme == TileTheme.WarmPaper);

    s.BigScreenTheme = BigScreenTheme.Switch;
    Check("切换全屏主题为 Switch 时同步覆盖为 BigScreenSwitch",
        s.EffectiveTileTheme == TileTheme.BigScreenSwitch && s.TileTheme == TileTheme.WarmPaper);

    s.XboxBigScreenMode = false;
    Check("关闭全屏模式后立即恢复原桌面外观主题",
        !s.IsBigScreenThemeOverrideActive && s.EffectiveTileTheme == TileTheme.WarmPaper);

    AppSettings.IsBigScreenSessionActive = true;
    Check("运行时全屏会话激活时临时覆盖桌面主题",
        s.IsBigScreenThemeOverrideActive && s.EffectiveTileTheme == TileTheme.BigScreenSwitch);
    var preview = new AppSettings { TileTheme = TileTheme.BlackGold, IgnoreBigScreenThemeOverride = true };
    Check("色卡预览实例不受全屏会话覆盖影响",
        !preview.IsBigScreenThemeOverrideActive && preview.EffectiveTileTheme == TileTheme.BlackGold);
    AppSettings.IsBigScreenSessionActive = false;

    var jsonOptions = new System.Text.Json.JsonSerializerOptions { Converters = { new TileThemeCompatConverter() } };
    var loadedFromInternal = System.Text.Json.JsonSerializer.Deserialize<TileTheme>("\"BigScreenXbox\"", jsonOptions);
    Check("TileThemeCompatConverter 阻止内部全屏主题读作桌面主题", !AppSettings.IsBigScreenTileTheme(loadedFromInternal));
    var writtenInternal = System.Text.Json.JsonSerializer.Serialize(TileTheme.BigScreenPlayStation, jsonOptions);
    Check("TileThemeCompatConverter 阻止内部全屏主题写入桌面配置", !writtenInternal.Contains("BigScreen"));
}

if (failures > 0)
{
    Console.WriteLine($"FAILED ({failures})");
    return 1;
}

Console.WriteLine("ALL PASS");
return 0;
