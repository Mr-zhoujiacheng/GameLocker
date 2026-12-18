using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameLocker.Controls;

// 游戏映射和组件使用同一套检测、显式确认及恢复流程。
internal sealed class ClawBackPanel
{
    internal StackPanel Root { get; } = new() { Spacing = 7 };
    private readonly TextBlock _status = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly Button _check = new() { Content = "检测微星背键" };
    private readonly Button _apply = new() { Visibility = Visibility.Collapsed };
    private readonly Action _beforeCheck;
    private readonly Action _changed;
    private MsiBackProfile.SetupPlan? _plan;
    private bool _busy;
    private int _revision;

    internal IEnumerable<Button> Actions => Root.Children.OfType<Button>()
        .Where(b => b.Visibility == Visibility.Visible && b.IsEnabled);

    internal ClawBackPanel(Action beforeCheck, Action changed)
    {
        _beforeCheck = beforeCheck;
        _changed = changed;
        if (!HandheldButtonService.IsMsiClawHardware)
        {
            Root.Visibility = Visibility.Collapsed;
            return;
        }
        Bind(_check, () => _ = RunAsync(false));
        Bind(_apply, () => _ = RunAsync(true));
        Root.Children.Add(_check);
        Root.Children.Add(_status);
        Root.Children.Add(_apply);
        Root.Unloaded += (_, _) => Reset();
        Reset();
    }

    private static void Bind(Button button, Action action)
    {
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.MinHeight = 36;
        button.Tag = action;
        button.Click += (_, _) => action();
    }

    internal void Reset()
    {
        ++_revision;
        _plan = null;
        _apply.Visibility = Visibility.Collapsed;
        _status.Text = "可检测 M1 / M2 的控制模式和独立输出。";
    }

    private async Task RunAsync(bool confirm)
    {
        if (_busy || !Root.IsLoaded) return;
        var plan = _plan;
        if (confirm && plan?.After == null) return;
        _beforeCheck();
        var revision = ++_revision;
        _busy = true;
        _plan = null;
        _check.IsEnabled = false;
        _apply.Visibility = Visibility.Collapsed;
        _status.Text = confirm ? "正在保存并回读，请勿断开手柄…" : "正在读取手柄配置…";
        try
        {
            if (confirm)
            {
                if (!plan!.Restore && HasCalibration()) { _status.Text = CalibrationHint; return; }
                await Task.Run(() => MsiBackProfile.ApplyConfirmedAsync(plan));
                if (revision != _revision) return;
                App.Main?.SyncBackButtonListeners();
                _status.Text = plan.Restore ? "已恢复原背键设置。" :
                    "已设置左 M2 为 [、右 M1 为 ]。点「按手柄选键」后按背键验证。";
                return;
            }
            var detected = await Task.Run(MsiBackProfile.InspectAsync);
            if (revision != _revision || !Root.IsLoaded) return;
            App.Main?.SyncBackButtonListeners();
            _status.Text = detected.Status;
            if (detected.After == null) return;
            if (!detected.Restore && HasCalibration()) { _status.Text += "。" + CalibrationHint; return; }
            _status.Text += detected.Restore
                ? "。可将两个背键和 M 键模式恢复为本机备份的设置。"
                : "。确认后将备份并改写手柄配置，切换到宏模式，左 M2 输出 [，右 M1 输出 ]。所有应用都会收到原键。再次检测可恢复。";
            _plan = detected;
            _apply.Content = detected.Restore ? "确认恢复原背键设置" : "确认写入独立背键";
            _apply.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[背键] 微星{(confirm ? "设置" : "检测")}失败 {ex.GetType().Name} 0x{ex.HResult:X8}");
            if (revision != _revision) return;
            _status.Text = ex switch
            {
                InvalidOperationException or InvalidDataException => ex.Message,
                UnauthorizedAccessException => "接口被占用或无权访问，请关闭其他手柄工具后重试。",
                OperationCanceledException => "手柄没有及时回应，请检查手柄模式。",
                _ => $"手柄通信失败（0x{ex.HResult:X8}）。"
            };
            if (confirm) _status.Text += " 请重新检测并核对两个背键。";
        }
        finally
        {
            _busy = false;
            _check.IsEnabled = true;
            if (Root.IsLoaded) _changed();
        }
    }

    private const string CalibrationHint = "已有手动校准。如需改用自动识别，请先清除 M1、M2 的校准。";
    private static bool HasCalibration() =>
        BackButtonInputService.GetConfiguredSignal(GamepadButtons.BackLeft) != null ||
        BackButtonInputService.GetConfiguredSignal(GamepadButtons.BackRight) != null;
}
