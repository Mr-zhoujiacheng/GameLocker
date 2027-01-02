using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Xaml;

namespace GameLocker;

public sealed partial class MainPage
{
    private void UpdateMechaHomeLayout()
    {
        var mecha = SettingsService.Current.EffectiveTileTheme == TileTheme.MechaWorkshop;
        MechaControlDeck.Visibility = mecha ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetMechaGamepadStatus(bool connected)
    {
        MechaGamepadText.Text = connected ? "手柄已连接" : "手柄未连接";
        MechaGamepadLight.Fill = connected ? LauncherPageTheme.Accent : LauncherPageTheme.MutedInk;
    }
}
