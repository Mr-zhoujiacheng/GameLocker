using System.Text.Json;
using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace GameLocker;

public sealed partial class AddItemPage
{
    private bool _cloudBackupActive;
    private bool? _backupSettingsSplit;
    private CancellationTokenSource? _cloudOperation;
    private CloudQrState _cloudQrState;
    private string? _cloudDirectoryFeedbackText;

    private enum CloudQrState { Closed, Loading, Ready, Retry }

    private bool IsBaiduCloud => BaiduProviderRadio.IsChecked == true;
    private string CloudName => IsBaiduCloud ? "百度网盘" : "天翼云盘";
    private string CurrentCloudRoot => IsBaiduCloud
        ? SettingsService.Current.BaiduRootFolder
        : SettingsService.Current.TianyiRootFolder;

    private void OnBackupModeChanged(object sender, RoutedEventArgs e)
    {
        if (BackupCloudPanel is null) return; // 本地选项的初始 Checked 可能在 XAML 加载期间触发。
        UpdateBackupPanels();
        RebuildFormControls();
        MarkDirty();
    }

    private void UpdateBackupPanels()
    {
        var cloud = BackupCloudRadio.IsChecked == true;
        BackupLocalPanel.Visibility = cloud ? Visibility.Collapsed : Visibility.Visible;
        BackupCloudPanel.Visibility = cloud ? Visibility.Visible : Visibility.Collapsed;
        SetCloudBackupActive(cloud);
    }

    private void SetCloudBackupActive(bool active)
    {
        if (_cloudBackupActive == active) return;
        if (active)
        {
            var baidu = SettingsService.Current.CloudProvider == CloudProvider.Baidu;
            (baidu ? BaiduProviderRadio : TianyiProviderRadio).IsChecked = true;
            CloudRootBox.Text = CurrentCloudRoot;
            RefreshCloudAccount();
        }
        else
        {
            CancelCloudOperation();
            SetCloudAccountMessage("");
            SetCloudStatus(CloudDirectoryStatus, "");
            SetCloudConnectionStatus();
        }
        _cloudBackupActive = active;
    }

    private void OnCloudProviderChanged(object sender, RoutedEventArgs e)
    {
        if (!_cloudBackupActive) return;
        SettingsService.Update(s => s.CloudProvider = IsBaiduCloud ? CloudProvider.Baidu : CloudProvider.Tianyi);
        CancelCloudOperation();
        CloudRootBox.Text = CurrentCloudRoot;
        SetCloudAccountMessage("");
        SetCloudStatus(CloudDirectoryStatus, "");
        SetCloudConnectionStatus();
        RefreshCloudAccount();
    }

    private void OnCloudActionClick(object sender, RoutedEventArgs e) => ActivateCloudBackupAction((Button)sender);

    private bool IsCloudBackupAction(Control control) =>
        ReferenceEquals(control, CloudLoginButton) || ReferenceEquals(control, CloudLogoutButton) ||
        ReferenceEquals(control, CloudSaveButton) || ReferenceEquals(control, CloudTestButton);

    private void ActivateCloudBackupAction(Button button)
    {
        if (!_cloudBackupActive || !button.IsEnabled) return;
        if (ReferenceEquals(button, CloudLoginButton)) _ = LoginCloudAsync();
        else if (ReferenceEquals(button, CloudLogoutButton)) LogoutCloud();
        else if (ReferenceEquals(button, CloudSaveButton)) SaveCloudDirectory();
        else if (ReferenceEquals(button, CloudTestButton)) _ = TestCloudAsync();
    }

    private void SaveCloudDirectory()
    {
        var root = CloudRootBox.Text.Trim();
        if (root.Length == 0) root = "GameLocker";
        if (root.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || root is "." or "..")
        {
            ShowCloudDirectoryStatus("请输入单个有效的云端目录名", saved: false);
            return;
        }
        SettingsService.Update(s =>
        {
            if (IsBaiduCloud) s.BaiduRootFolder = root;
            else s.TianyiRootFolder = root;
        });
        CloudRootBox.Text = root;
        ShowCloudDirectoryStatus("云端目录已保存", saved: true);
    }

    private void OnCloudDirectorySizeChanged(object sender, SizeChangedEventArgs e)
    {
        var stacked = e.NewSize.Width < 242;
        Grid.SetColumnSpan(CloudRootBox, stacked ? 2 : 1);
        Grid.SetRow(CloudSaveButton, stacked ? 1 : 0);
        Grid.SetColumn(CloudSaveButton, stacked ? 0 : 1);
        Grid.SetColumnSpan(CloudSaveButton, stacked ? 2 : 1);
        CloudSaveButton.HorizontalAlignment = stacked ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        CloudSaveButton.Margin = stacked ? new Thickness(0, 6, 0, 0) : new Thickness(8, 0, 0, 0);
    }

    private void OnCloudDirectoryTextChanged(object sender, TextChangedEventArgs e)
    {
        if (CloudDirectoryStatus is not null && CloudRootBox.Text != _cloudDirectoryFeedbackText)
            SetCloudStatus(CloudDirectoryStatus, "");
    }

    private void ShowCloudDirectoryStatus(string message, bool saved)
    {
        _cloudDirectoryFeedbackText = CloudRootBox.Text;
        CloudDirectoryStatus.Foreground = saved ? LauncherPageTheme.Success : LauncherPageTheme.Danger;
        SetCloudStatus(CloudDirectoryStatus, message);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!_cloudBackupActive || !IsEffectivelyShown(CloudDirectoryStatus)) return;
            FrameworkElement target = CloudDirectoryCard.ActualHeight + 16 <= FormScroll.ViewportHeight ? CloudDirectoryCard : CloudDirectoryStatus;
            SelectionGlow.ScrollIntoView(FormScroll, target);
        });
    }

    private async Task LoginCloudAsync()
    {
        if (_cloudQrState == CloudQrState.Loading) return;
        var opening = _cloudQrState == CloudQrState.Closed;
        CancelCloudOperation(closeQr: false);
        using var operation = new CancellationTokenSource();
        _cloudOperation = operation;
        var ct = operation.Token;
        var name = CloudName;
        SetCloudConnectionStatus();
        SetCloudQrState(CloudQrState.Loading);
        SetCloudAccountMessage(opening ? "正在获取二维码…" : "正在刷新二维码…");
        if (opening)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (ct.IsCancellationRequested || !IsEffectivelyShown(CloudQrPlate)) return;
                var target = CloudAccountCard.ActualHeight + 16 <= FormScroll.ViewportHeight ? CloudAccountCard : CloudQrPlate;
                SelectionGlow.ScrollIntoView(FormScroll, target);
            });
        }
        try
        {
            if (IsBaiduCloud)
            {
                using var login = new BaiduLoginSession();
                await ShowCloudQrAsync(await login.CreateQrAsync(ct), ct);
                SetCloudAccountMessage($"用{name} App 扫码并确认。");
                var account = await login.WaitForLoginAsync(ReportProgress, ct);
                ct.ThrowIfCancellationRequested();
                var error = await BaiduCloudService.TestAsync(account).WaitAsync(ct);
                ct.ThrowIfCancellationRequested();
                if (error is not null) throw new IOException(error);
                SecretProtector.Save(JsonSerializer.Serialize(account), "baidu");
            }
            else
            {
                using var login = new TianyiLoginSession();
                await ShowCloudQrAsync(await login.CreateQrAsync(ct), ct);
                SetCloudAccountMessage($"用{name} App 扫码并确认。");
                var account = await login.WaitForLoginAsync(ReportProgress, ct);
                ct.ThrowIfCancellationRequested();
                var error = await TianyiCloudService.TestAsync(account).WaitAsync(ct);
                ct.ThrowIfCancellationRequested();
                if (error is not null) throw new IOException(error);
                SecretProtector.Save(JsonSerializer.Serialize(account));
            }
            SetCloudQrState(CloudQrState.Closed);
            RefreshCloudAccount();
            SetCloudAccountMessage($"{name}登录成功，可以备份存档了");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                DebugLog.Write($"云端登录（{name}）失败：{ex.GetType().Name}: {ex.Message}");
                SetCloudQrState(CloudQrState.Retry);
                SetCloudAccountMessage(ex.Message);
            }
        }
        finally { if (ReferenceEquals(_cloudOperation, operation)) _cloudOperation = null; }

        void ReportProgress(string text)
        {
            if (!ct.IsCancellationRequested) SetCloudAccountMessage(text);
        }
    }

    private async Task ShowCloudQrAsync(byte[] bytes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
        }
        var image = new BitmapImage();
        await image.SetSourceAsync(stream);
        ct.ThrowIfCancellationRequested();
        CloudQrImage.Source = image;
        SetCloudQrState(CloudQrState.Ready);
    }

    private void CancelCloudOperation(bool closeQr = true)
    {
        _cloudOperation?.Cancel();
        _cloudOperation = null;
        if (closeQr) SetCloudQrState(CloudQrState.Closed);
    }

    private void SetCloudQrState(CloudQrState state)
    {
        _cloudQrState = state;
        var showQr = state != CloudQrState.Closed;
        var loading = state == CloudQrState.Loading;
        if (state != CloudQrState.Ready) CloudQrImage.Source = null;
        CloudQrPlate.Visibility = showQr ? Visibility.Visible : Visibility.Collapsed;
        CloudQrImage.Visibility = state == CloudQrState.Ready ? Visibility.Visible : Visibility.Collapsed;
        CloudQrProgress.IsActive = loading;
        CloudQrProgress.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        CloudQrUnavailable.Visibility = state == CloudQrState.Retry ? Visibility.Visible : Visibility.Collapsed;
        CloudScanTitle.Visibility = showQr ? Visibility.Visible : Visibility.Collapsed;
        CloudScanTitle.Text = state == CloudQrState.Retry ? "需要重新获取二维码" : "用手机扫码";
        CloudRefreshIcon.Visibility = showQr ? Visibility.Visible : Visibility.Collapsed;
        UpdateCloudLoginAction();
        CloudAccountStatus.Foreground = state == CloudQrState.Retry ? LauncherPageTheme.Danger : LauncherPageTheme.MutedInk;
        LayoutCloudAccount();
    }

    private void UpdateCloudLoginAction()
    {
        var signedIn = CloudLogoutButton.IsEnabled;
        var primary = _cloudQrState == CloudQrState.Closed && !signedIn;
        var label = _cloudQrState switch
        {
            CloudQrState.Loading => "获取中…",
            CloudQrState.Closed => signedIn ? "重新扫码" : "扫码登录",
            _ => "刷新二维码"
        };
        CloudLoginLabel.Text = label;
        AutomationProperties.SetName(CloudLoginButton, label);
        CloudLoginButton.Background = primary ? LauncherPageTheme.Accent : LauncherPageTheme.Surface;
        CloudLoginButton.BorderBrush = primary ? null : LauncherPageTheme.Border;
        CloudLoginButton.Foreground = primary ? LauncherPageTheme.OnAccent : LauncherPageTheme.Ink;
    }

    private void OnCloudAccountSizeChanged(object sender, SizeChangedEventArgs e) => LayoutCloudAccount();

    private void LayoutCloudAccount()
    {
        if (CloudLoginButton is null) return;
        var showQr = _cloudQrState != CloudQrState.Closed;
        var narrow = CloudAccountGrid.ActualWidth is > 0 and < 314;
        var sideBySide = showQr && !narrow;
        var hasMessage = CloudAccountStatus.Visibility == Visibility.Visible;
        var hasLogout = CloudLogoutButton.Visibility == Visibility.Visible;
        var headerAction = !showQr && !narrow && !hasLogout && !hasMessage;
        var centered = showQr && narrow;

        Grid.SetColumnSpan(CloudAccountHeading, headerAction || hasLogout ? 2 : 3);
        Grid.SetColumnSpan(CloudQrPlate, sideBySide ? 1 : 3);
        Grid.SetRowSpan(CloudQrPlate, sideBySide ? 2 : 1);
        CloudQrPlate.HorizontalAlignment = centered ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        CloudQrPlate.Padding = new Thickness(narrow ? 8 : 10);
        CloudQrPlate.Margin = new Thickness(0, narrow ? 10 : 12, 0, 0);
        CloudQrViewport.Width = CloudQrViewport.Height = narrow ? 116 : 138;

        CloudScanCopy.Visibility = showQr || hasMessage ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetRow(CloudScanCopy, centered ? 2 : 1);
        Grid.SetColumn(CloudScanCopy, sideBySide ? 1 : 0);
        Grid.SetColumnSpan(CloudScanCopy, sideBySide ? 2 : 3);
        CloudScanCopy.VerticalAlignment = sideBySide ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        CloudScanCopy.Margin = new Thickness(sideBySide ? 16 : 0, sideBySide ? 12 : 8, 0, 0);
        CloudScanTitle.TextAlignment = CloudAccountStatus.TextAlignment = centered ? TextAlignment.Center : TextAlignment.Left;

        Grid.SetRow(CloudLoginButton, headerAction ? 0 : centered ? 3 : sideBySide || hasMessage ? 2 : 1);
        Grid.SetColumn(CloudLoginButton, headerAction ? 2 : sideBySide ? 1 : 0);
        Grid.SetColumnSpan(CloudLoginButton, headerAction ? 1 : sideBySide ? 2 : 3);
        CloudLoginButton.HorizontalAlignment = centered ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        CloudLoginButton.VerticalAlignment = headerAction ? VerticalAlignment.Center : VerticalAlignment.Top;
        CloudLoginButton.Margin = headerAction ? new Thickness(10, 0, 0, 0)
            : new Thickness(sideBySide ? 16 : 0, 8, 0, 0);
    }

    private void SetCloudAccountMessage(string text)
    {
        if (CloudAccountStatus.Text == text) return;
        SetCloudStatus(CloudAccountStatus, text);
        if (_cloudQrState == CloudQrState.Closed) LayoutCloudAccount();
    }

    private void LogoutCloud()
    {
        CancelCloudOperation();
        try
        {
            SecretProtector.Clear(IsBaiduCloud ? "baidu" : "tianyi");
            SetCloudConnectionStatus();
            RefreshCloudAccount();
            SetCloudAccountMessage($"已退出{CloudName}，云端备份已保留");
        }
        catch (Exception ex) { SetCloudAccountMessage("退出登录失败：" + ex.Message); }
    }

    private async Task TestCloudAsync()
    {
        if (_cloudOperation is not null) return;
        var tianyi = IsBaiduCloud ? null : TianyiCloudService.CurrentAccount();
        var baidu = IsBaiduCloud ? BaiduCloudService.CurrentAccount() : null;
        if (tianyi is null && baidu is null)
        {
            SetCloudConnectionStatus($"请先登录{CloudName}", connected: false);
            return;
        }
        using var operation = new CancellationTokenSource();
        _cloudOperation = operation;
        var ct = operation.Token;
        SetCloudConnectionStatus("正在测试连接…");
        try
        {
            var test = baidu is not null ? BaiduCloudService.TestAsync(baidu) : TianyiCloudService.TestAsync(tianyi!);
            var error = await test.WaitAsync(ct);
            if (!ct.IsCancellationRequested) SetCloudConnectionStatus(error ?? "连接正常", connected: error is null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested) SetCloudConnectionStatus("连接失败：" + ex.Message, connected: false);
        }
        finally { if (ReferenceEquals(_cloudOperation, operation)) _cloudOperation = null; }
    }

    private void RefreshCloudAccount()
    {
        CloudAccountTitle.Text = CloudName + "账号";
        CloudRootHint.Text = $"备份位置：{CloudName} / 云端目录 / 游戏名";
        var user = IsBaiduCloud ? BaiduCloudService.CurrentAccount()?.User : TianyiCloudService.CurrentAccount()?.User;
        CloudAccountText.Text = user is null ? "未登录" : $"已登录 · {user}";
        var signedIn = user is not null;
        var navigationChanged = CloudLogoutButton.IsEnabled != signedIn || CloudTestButton.IsEnabled != signedIn;
        CloudLogoutButton.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
        CloudLogoutButton.IsEnabled = signedIn;
        CloudConnectionRow.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
        CloudTestButton.IsEnabled = signedIn;
        UpdateCloudLoginAction();
        LayoutCloudAccount();
        if (_cloudBackupActive && navigationChanged) RebuildFormControls();
    }

    private void SetCloudConnectionStatus(string message = "连接未检测", bool? connected = null)
    {
        CloudConnectionStatus.Text = message;
        CloudConnectionStatus.Foreground = connected switch
        {
            true => LauncherPageTheme.Success,
            false => LauncherPageTheme.Danger,
            _ => LauncherPageTheme.MutedInk
        };
    }

    private static void SetCloudStatus(TextBlock label, string message)
    {
        label.Text = message;
        label.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
