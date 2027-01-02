namespace GameLocker.Services;

/// <summary>Switch 全屏主题昼夜模式：白夜自动切换、固定白天、固定夜间。</summary>
public enum SwitchColorMode
{
    Auto = 0,
    Day = 1,
    Night = 2
}

/// <summary>
/// Switch 全屏主题昼夜切换时钟：
/// 支持固定白天（纯净白色）、固定夜间（深邃黑色）以及白夜自动切换（06:00–17:59 白天 / 18:00–05:59 夜间）。
/// </summary>
internal static class SwitchThemeClock
{
    internal const int DayStartHour = 6;
    internal const int NightStartHour = 18;

    /// <summary>当前生效的 Switch 昼夜模式（由 SettingsService 启动加载与用户切换时同步）。</summary>
    internal static SwitchColorMode Mode { get; set; } = SwitchColorMode.Auto;

    internal static bool IsDaytime(DateTime localTime) =>
        localTime.Hour >= DayStartHour && localTime.Hour < NightStartHour;

    internal static bool IsDaytime(DateTime localTime, SwitchColorMode mode) => mode switch
    {
        SwitchColorMode.Day => true,
        SwitchColorMode.Night => false,
        _ => IsDaytime(localTime)
    };

    internal static bool IsDaytimeNow() => IsDaytime(DateTime.Now, Mode);

    /// <summary>单击循环切换：白天 → 夜间 → 白夜自动 → 白天。</summary>
    internal static SwitchColorMode NextMode(SwitchColorMode current) => current switch
    {
        SwitchColorMode.Day => SwitchColorMode.Night,
        SwitchColorMode.Night => SwitchColorMode.Auto,
        _ => SwitchColorMode.Day
    };
}
