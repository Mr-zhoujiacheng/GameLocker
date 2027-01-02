namespace GameLocker.Services;

/// <summary>
/// Switch 全屏主题昼夜切换时钟：
/// 白天（06:00–17:59）使用纯净白色主题，晚上（18:00–05:59）自动切换为深邃黑色主题。
/// </summary>
internal static class SwitchThemeClock
{
    internal const int DayStartHour = 6;
    internal const int NightStartHour = 18;

    internal static bool IsDaytime(DateTime localTime) =>
        localTime.Hour >= DayStartHour && localTime.Hour < NightStartHour;

    internal static bool IsDaytimeNow() => IsDaytime(DateTime.Now);
}
