using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace GameLocker.Controls;

public sealed partial class XboxStartupView : UserControl
{
    private readonly Storyboard _loading = new();
    private readonly bool _animate = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;

    public XboxStartupView()
    {
        InitializeComponent();
        if (!_animate)
        {
            Track.Visibility = Visibility.Collapsed;
            return;
        }

        foreach (var property in new[] { "ScaleX", "ScaleY" })
        {
            var scale = new DoubleAnimation
            {
                From = 0.86, To = 1, Duration = TimeSpan.FromMilliseconds(480),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(scale, LogoScale);
            Storyboard.SetTargetProperty(scale, property);
            _loading.Children.Add(scale);
        }
        var sweep = new DoubleAnimation
        {
            From = -100, To = 164, Duration = TimeSpan.FromMilliseconds(960),
            RepeatBehavior = RepeatBehavior.Forever
        };
        Storyboard.SetTarget(sweep, Glint);
        Storyboard.SetTargetProperty(sweep, "X");
        _loading.Children.Add(sweep);
        Loaded += (_, _) => _loading.Begin();
        Unloaded += (_, _) => _loading.Stop();
    }

    // 启动画面与游戏库共用一个窗口，避免切换窗口时露出其他应用。
    internal static Grid Wrap(Frame frame)
    {
        var cover = new XboxStartupView();
        var root = new Grid { Children = { frame, cover } };
        frame.Navigated += OnNavigated;
        return root;

        void OnNavigated(object sender, Microsoft.UI.Xaml.Navigation.NavigationEventArgs args)
        {
            frame.Navigated -= OnNavigated;
            if (args.Content is FrameworkElement page)
                page.Loaded += OnPageLoaded;
            else
                root.Children.Remove(cover);
        }

        void OnPageLoaded(object sender, RoutedEventArgs args)
        {
            ((FrameworkElement)sender).Loaded -= OnPageLoaded;
            if (!cover._animate)
            {
                root.Children.Remove(cover);
                return;
            }
            cover.IsHitTestVisible = false;
            var fade = new DoubleAnimation
            {
                From = 1, To = 0, Duration = TimeSpan.FromMilliseconds(360),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
            };
            Storyboard.SetTarget(fade, cover);
            Storyboard.SetTargetProperty(fade, "Opacity");
            var transition = new Storyboard { Children = { fade } };
            transition.Completed += (_, _) => root.Children.Remove(cover);
            transition.Begin();
        }
    }
}
