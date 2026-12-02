using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace GameLocker;

public sealed partial class MainPage
{
    private void UpdateMechaHomeLayout()
    {
        var mecha = SettingsService.Current.TileTheme == TileTheme.MechaWorkshop;
        MechaControlDeck.Visibility = mecha ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetMechaGamepadStatus(bool connected)
    {
        MechaGamepadText.Text = connected ? "手柄已连接" : "手柄未连接";
        MechaGamepadLight.Fill = new SolidColorBrush(connected
            ? Color.FromArgb(255, 109, 226, 184) : Color.FromArgb(255, 129, 147, 153));
    }
}
