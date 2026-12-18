using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace GameLocker.Controls;

public sealed partial class XboxStartupView : UserControl
{
    private const int MinDisplayMs = 460;

    private readonly Storyboard _entrance = new();
    private readonly Storyboard _ambientLoop = new();
    private readonly bool _animate = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
    private readonly long _createdAtMs = Environment.TickCount64;
    private bool _dismissing;

    public XboxStartupView(string? statusText = null)
    {
        InitializeComponent();
        if (!string.IsNullOrWhiteSpace(statusText))
            StatusLabel.Text = statusText;

        if (!_animate)
        {
            Track.Visibility = Visibility.Collapsed;
            OuterPulseRing.Opacity = 0.28;
            InnerPulseRing.Opacity = 0.42;
            return;
        }

        LogoImage.Opacity = 0;
        TitleGroup.Opacity = 0;
        BuildEntranceStoryboard();
        BuildAmbientLoopStoryboard();

        Loaded += (_, _) =>
        {
            if (_dismissing) return;
            _entrance.Begin();
            _ambientLoop.Begin();
        };
        Unloaded += (_, _) => StopAnimations();
    }

    internal void SetStatus(string statusText)
    {
        if (string.IsNullOrWhiteSpace(statusText)) return;
        StatusLabel.Text = statusText;
    }

    private void BuildEntranceStoryboard()
    {
        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };

        AddAnim(_entrance, LogoTransform, "ScaleX", 0.84, 1.0, 520, easeOut);
        AddAnim(_entrance, LogoTransform, "ScaleY", 0.84, 1.0, 520, easeOut);
        AddAnim(_entrance, LogoImage, "Opacity", 0.0, 1.0, 380, easeOut);

        AddAnim(_entrance, TitleTransform, "TranslateY", 12.0, 0.0, 480, easeOut, beginMs: 90);
        AddAnim(_entrance, TitleGroup, "Opacity", 0.0, 1.0, 420, easeOut, beginMs: 90);
    }

    private void BuildAmbientLoopStoryboard()
    {
        var sine = new SineEase { EasingMode = EasingMode.EaseInOut };

        // 流光能量条往复扫过
        var sweep = new DoubleAnimation
        {
            From = -118,
            To = 204,
            Duration = TimeSpan.FromMilliseconds(1050),
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = sine
        };
        Storyboard.SetTarget(sweep, Glint);
        Storyboard.SetTargetProperty(sweep, "X");
        _ambientLoop.Children.Add(sweep);

        // 中央柔光与同心脉冲星环呼吸动效，缓冲较长时也保持鲜活流畅
        AddPulse(_ambientLoop, CenterGlow, "Opacity", 0.56, 1.0, 1800, sine);
        AddPulse(_ambientLoop, InnerRingTransform, "ScaleX", 0.96, 1.05, 1900, sine);
        AddPulse(_ambientLoop, InnerRingTransform, "ScaleY", 0.96, 1.05, 1900, sine);
        AddPulse(_ambientLoop, InnerPulseRing, "Opacity", 0.32, 0.72, 1900, sine);

        AddPulse(_ambientLoop, OuterRingTransform, "ScaleX", 0.94, 1.08, 2400, sine, beginMs: 260);
        AddPulse(_ambientLoop, OuterRingTransform, "ScaleY", 0.94, 1.08, 2400, sine, beginMs: 260);
        AddPulse(_ambientLoop, OuterPulseRing, "Opacity", 0.16, 0.50, 2400, sine, beginMs: 260);
    }

    private void StopAnimations()
    {
        _entrance.Stop();
        _ambientLoop.Stop();
    }

    private static void AddAnim(
        Storyboard sb, DependencyObject target, string property,
        double from, double to, int durationMs, EasingFunctionBase ease, int beginMs = 0)
    {
        var anim = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = TimeSpan.FromMilliseconds(durationMs),
            BeginTime = beginMs > 0 ? TimeSpan.FromMilliseconds(beginMs) : TimeSpan.Zero,
            EasingFunction = ease
        };
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, property);
        sb.Children.Add(anim);
    }

    private static void AddPulse(
        Storyboard sb, DependencyObject target, string property,
        double from, double to, int durationMs, EasingFunctionBase ease, int beginMs = 0)
    {
        var anim = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = TimeSpan.FromMilliseconds(durationMs),
            BeginTime = beginMs > 0 ? TimeSpan.FromMilliseconds(beginMs) : TimeSpan.Zero,
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = ease
        };
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, property);
        sb.Children.Add(anim);
    }

    // 启动画面与游戏库共用一个窗口，避免切换窗口时露出其他应用。
    internal static Grid Wrap(Frame frame, string? statusText = null) =>
        WrapWithCover(frame, statusText).Root;

    internal static (Grid Root, XboxStartupView Cover) WrapWithCover(Frame frame, string? statusText = null)
    {
        var cover = new XboxStartupView(statusText);
        var root = new Grid { Children = { frame, cover } };
        frame.Navigated += OnNavigated;
        return (root, cover);

        void OnNavigated(object sender, Microsoft.UI.Xaml.Navigation.NavigationEventArgs args)
        {
            frame.Navigated -= OnNavigated;
            if (args.Content is FrameworkElement page)
            {
                if (page.IsLoaded)
                    BeginDismissAfterReady();
                else
                    page.Loaded += OnPageLoaded;
            }
            else
            {
                cover.DismissFrom(root);
            }
        }

        void OnPageLoaded(object sender, RoutedEventArgs args)
        {
            ((FrameworkElement)sender).Loaded -= OnPageLoaded;
            BeginDismissAfterReady();
        }

        void BeginDismissAfterReady()
        {
            // 先让大屏首页完成首帧布局与封面绘制，再平滑揭幕，避免白屏或闪跳。
            cover.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, async () =>
            {
                if (cover._dismissing) return;
                if (cover._animate)
                {
                    var elapsed = Environment.TickCount64 - cover._createdAtMs;
                    var remain = MinDisplayMs - elapsed;
                    if (remain > 20)
                        await Task.Delay((int)remain);
                }
                cover.DismissFrom(root);
            });
        }
    }

    internal void DismissFrom(Grid root)
    {
        if (_dismissing) return;
        _dismissing = true;

        if (!_animate)
        {
            StopAnimations();
            root.Children.Remove(this);
            return;
        }

        IsHitTestVisible = false;
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var transition = new Storyboard();
        AddAnim(transition, this, "Opacity", Opacity, 0.0, 380, ease);
        AddAnim(transition, StageTransform, "ScaleX", 1.0, 1.06, 380, ease);
        AddAnim(transition, StageTransform, "ScaleY", 1.0, 1.06, 380, ease);
        transition.Completed += (_, _) =>
        {
            StopAnimations();
            root.Children.Remove(this);
        };
        transition.Begin();
    }
}
