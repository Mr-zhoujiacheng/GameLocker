using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Devices.Enumeration;
using Windows.System;

namespace GameLocker;

public sealed partial class StatusBarControlCenterWindow
{
    private SystemPanel _radio;
    private CancellationTokenSource? _radioWork;
    private bool _settingRadio;
    private bool IsWifiPage => _radio == SystemPanel.Wifi;

    private void ShowOverview()
    {
        StopRadioScan();
        RadioPage.Visibility = Visibility.Collapsed;
        Overview.Visibility = Visibility.Visible;
        RadioRows.Children.Clear();
    }

    private void OpenRadioPage(SystemPanel radio)
    {
        _radio = radio;
        RadioTitle.Text = IsWifiPage ? "Wi-Fi" : "蓝牙";
        RadioSettingsText.Text = IsWifiPage ? "更多 Wi-Fi 设置" : "更多蓝牙设置";
        AutomationProperties.SetName(RadioToggle, RadioTitle.Text);
        Overview.Visibility = Visibility.Collapsed;
        RadioPage.Visibility = Visibility.Visible;
        RadioBack.Focus(FocusState.Programmatic);
        RefreshRadioPage();
    }

    private void OnRadioBack(object sender, RoutedEventArgs e)
    {
        ShowOverview();
        _ = RefreshAsync();
    }

    private void OnRadioKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Escape or VirtualKey.GamepadB)) return;
        e.Handled = true;
        OnRadioBack(sender, e);
    }

    private void OnRadioSettings(object sender, RoutedEventArgs e) =>
        OpenRadioSettings(IsWifiPage ? "ms-settings:network-wifi" : "ms-settings:bluetooth");

    private async void OpenRadioSettings(string uri)
    {
        HideImmediately();
        try
        {
            if (await Launcher.LaunchUriAsync(new Uri(uri))) return;
            if (uri == "ms-availablenetworks:" && await Launcher.LaunchUriAsync(new Uri("ms-settings:network-wifi"))) return;
        }
        catch (Exception ex) { DebugLog.Write("[控制中心] 系统连接入口不可用 " + ex.GetType().Name); }
        FloatingToastService.Show("无法打开系统连接设置", warning: true);
    }

    private void OnRadioRefresh(object sender, RoutedEventArgs e) => RefreshRadioPage();

    private void OnRadioToggled(object sender, RoutedEventArgs e)
    {
        if (!_settingRadio && _visible && RadioPage.Visibility == Visibility.Visible)
            RefreshRadioPage(changePower: true);
    }

    private void StopRadioScan()
    {
        _radioWork?.Cancel();
        _radioWork?.Dispose();
        _radioWork = null;
        RadioProgress.IsIndeterminate = false;
    }

    private CancellationToken BeginRadioWork(string status)
    {
        StopRadioScan();
        _radioWork = new();
        RadioProgress.IsIndeterminate = true;
        RadioStatus.Text = status;
        RadioToggle.IsEnabled = RadioRefresh.IsEnabled = RadioRows.IsHitTestVisible = false;
        return _radioWork.Token;
    }

    private void EnableRadioControls()
    {
        RadioToggle.IsEnabled = RadioRefresh.IsEnabled = RadioRows.IsHitTestVisible = true;
    }

    private async void RefreshRadioPage(bool changePower = false, string? notice = null)
    {
        var token = BeginRadioWork(changePower ? "正在切换…" : "正在读取状态…");
        RadioRows.Children.Clear();
        RadioScroll.ChangeView(null, 0, null, true);
        try
        {
            if (changePower)
            {
                await SystemPanelService.ToggleAsync(_radio);
                await Task.Delay(350, token);
            }
            await SystemPanelService.RefreshRadiosAsync();
            if (token.IsCancellationRequested) return;
            var enabled = SystemPanelService.RadioEnabled(_radio);
            _settingRadio = true;
            try
            {
                RadioToggle.Visibility = enabled.HasValue ? Visibility.Visible : Visibility.Collapsed;
                RadioToggle.IsOn = enabled == true;
            }
            finally { _settingRadio = false; }
            EnableRadioControls();
            if (enabled == false)
            {
                RadioStatus.Text = IsWifiPage ? "打开 Wi-Fi 以查看可用网络" : "打开蓝牙以查找附近的设备";
                return;
            }

            if (IsWifiPage)
            {
                RadioStatus.Text = notice ?? "正在查找可用网络…";
                var queue = DispatcherQueue;
                await Task.Run(() => AvailableWifi.ScanAsync(rows => queue.TryEnqueue(() =>
                {
                    if (!token.IsCancellationRequested) DisplayNetworks(rows);
                }), token), token);
                if (!token.IsCancellationRequested)
                    RadioStatus.Text = notice ?? (RadioRows.Children.Count == 0 ? "未找到可用网络，请刷新重试" : "选择网络以管理连接");
            }
            else
            {
                RadioStatus.Text = notice ?? "正在查找设备，请将设备设为可配对状态";
                await NearbyBluetooth.ScanAsync(DispatcherQueue, DisplayBluetooth, token);
                if (!token.IsCancellationRequested)
                    RadioStatus.Text = notice ?? (RadioRows.Children.Count == 0 ? "未发现设备，请确认设备处于配对模式" : "查找完成，点击刷新可重新查找");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            DebugLog.Write($"[控制中心] {_radio} 查找失败 {ex.GetType().Name} 0x{ex.HResult:X}");
            RadioStatus.Text = ex switch
            {
                UnauthorizedAccessException when IsWifiPage => "无法读取可用网络，请检查 Windows 位置权限，或打开更多 Wi-Fi 设置。",
                InvalidOperationException => ex.Message,
                _ => "查找失败，请刷新或打开系统设置"
            };
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                EnableRadioControls();
                RadioProgress.IsIndeterminate = false;
            }
        }
    }

    private void DisplayNetworks(IReadOnlyList<AvailableWifi.Network> networks)
    {
        RadioRows.Children.Clear();
        if (networks.Count == 0) return;
        AddSection("可用网络");
        foreach (var network in networks)
        {
            var label = network.Name.Length == 0 ? "隐藏的网络" : network.Name;
            var status = network.Connected ? "已连接" : network.Profile.Length > 0 ? "已保存" : "";
            var security = network.Secure ? "安全" : "开放";
            var detail = (status.Length > 0 ? status + " · " : "") + $"{security} · {network.Signal}%";
            var glyph = network.Signal switch { >= 80 => "\uE701", >= 55 => "\uE875", >= 30 => "\uE874", _ => "\uE873" };
            var system = !network.Connected && (network.Profile.Length == 0 || !network.Connectable);
            AddRadioRow(glyph, label, detail, network.Connected, network.Connected ? "断开连接" : system ? "系统连接" : "连接",
                () =>
                {
                    if (system) OpenRadioSettings("ms-availablenetworks:");
                    else ChangeConnection(network);
                });
        }
    }

    private async void ChangeConnection(AvailableWifi.Network network)
    {
        var token = BeginRadioWork(network.Connected ? "正在断开连接…" : "正在连接…");
        string? notice = null;
        try { await Task.Run(() => AvailableWifi.ChangeConnectionAsync(network, token), token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception) { notice = "连接状态未更新，请在 Windows 中检查网络"; }
        if (!token.IsCancellationRequested) RefreshRadioPage(notice: notice);
    }

    private void DisplayBluetooth(NearbyBluetooth.Device[] devices)
    {
        RadioRows.Children.Clear();
        foreach (var group in devices.GroupBy(d => d.Paired))
        {
            AddSection(group.Key ? "你的设备" : "新设备");
            foreach (var device in group)
            {
                var pair = !device.Paired && device.Info.Pairing.CanPair;
                var status = device.Connected ? "已连接" : device.Paired ? "已配对" : "附近的设备";
                AddRadioRow("\uE702", device.Name, status, device.Connected, pair ? "配对" : "管理",
                    () =>
                    {
                        if (pair) PairDevice(device.Info);
                        else OpenRadioSettings("ms-settings:bluetooth");
                    });
            }
        }
    }

    private async void PairDevice(DeviceInformation device)
    {
        var token = BeginRadioWork("正在配对，请按 Windows 提示操作…");
        string notice;
        try
        {
            var result = await device.Pairing.PairAsync();
            notice = result.Status switch
            {
                DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired => "设备已配对",
                DevicePairingResultStatus.PairingCanceled => "已取消配对",
                _ => "配对未完成，请打开更多蓝牙设置"
            };
        }
        catch (Exception) { notice = "请在更多蓝牙设置中完成配对"; }
        if (!token.IsCancellationRequested) RefreshRadioPage(notice: notice);
    }

    private void AddSection(string title) => RadioRows.Children.Add(new TextBlock
    {
        Text = title, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Foreground = LauncherPageTheme.MutedInk, Margin = new Thickness(3, 4, 0, 3)
    });

    private void AddRadioRow(string glyph, string name, string detail, bool connected, string action, Action invoke)
    {
        var row = new Grid
        {
            ColumnSpacing = 10, Padding = new Thickness(12, 8, 9, 8), CornerRadius = new CornerRadius(9),
            Background = connected ? LauncherPageTheme.AccentTint : LauncherPageTheme.Surface,
            BorderBrush = connected ? LauncherPageTheme.AccentBorder : LauncherPageTheme.Border,
            BorderThickness = new Thickness(1)
        };
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 17, VerticalAlignment = VerticalAlignment.Center,
            Foreground = connected ? LauncherPageTheme.Accent : LauncherPageTheme.Ink });
        var labels = new StackPanel { Spacing = 2 };
        labels.Children.Add(new TextBlock { Text = name, FontSize = 13, Foreground = LauncherPageTheme.Ink,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        labels.Children.Add(new TextBlock { Text = detail, FontSize = 11, Foreground = LauncherPageTheme.MutedInk });
        Grid.SetColumn(labels, 1);
        row.Children.Add(labels);
        var button = new Button { Content = action, FontSize = 12, MinWidth = 60,
            Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(7),
            VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(button, action + " " + name);
        button.Click += (_, _) => { if (RadioRows.IsHitTestVisible) invoke(); };
        Grid.SetColumn(button, 2);
        row.Children.Add(button);
        RadioRows.Children.Add(row);
    }
}
