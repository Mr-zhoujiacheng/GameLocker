using GameLocker.Models;
using GameLocker.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using Windows.UI;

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
        ApplyBigScreenTheme(SettingsService.Current.BigScreenTheme);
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

    private void ApplyBigScreenTheme(BigScreenTheme theme)
    {
        switch (theme)
        {
            case BigScreenTheme.Xbox:
                RequestedTheme = ElementTheme.Dark;
                BackdropRoot.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x0A, 0x0D, 0x0F));
                AuroraLeft.Background = CreateRadial(0.34, 0.34, 0.54, 0.76, Color.FromArgb(0x52, 0x10, 0x7C, 0x10), Color.FromArgb(0x20, 0x0E, 0x3A, 0x1C), Color.FromArgb(0x00, 0x0A, 0x0D, 0x0F));
                AuroraRight.Background = CreateRadial(0.68, 0.56, 0.50, 0.72, Color.FromArgb(0x46, 0x2E, 0xD8, 0x52), Color.FromArgb(0x18, 0x12, 0x4A, 0x24), Color.FromArgb(0x00, 0x0A, 0x0D, 0x0F));
                CenterGlow.Background = CreateRadial(0.50, 0.44, 0.34, 0.44, Color.FromArgb(0x42, 0x2E, 0xD8, 0x52), Color.FromArgb(0x16, 0x10, 0x7C, 0x10), Color.FromArgb(0x00, 0x0A, 0x0D, 0x0F));
                OuterPulseRing.Stroke = new SolidColorBrush(Color.FromArgb(0x34, 0x2E, 0xD8, 0x52));
                InnerPulseRing.Stroke = new SolidColorBrush(Color.FromArgb(0x56, 0x52, 0xF0, 0x78));
                LogoGlow.Fill = CreateRadial(0.5, 0.5, 0.5, 0.5, Color.FromArgb(0x46, 0x2E, 0xD8, 0x52), Color.FromArgb(0x14, 0x10, 0x7C, 0x10), Color.FromArgb(0x00, 0x0A, 0x0D, 0x0F));
                BrandTitle.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xF6, 0xFA, 0xFC));
                StatusLabel.Foreground = new SolidColorBrush(Color.FromArgb(0xB4, 0xBE, 0xDC, 0xC8));
                Track.Background = new SolidColorBrush(Color.FromArgb(0x26, 0xC8, 0xF5, 0xD6));
                GlintBar.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0), EndPoint = new Point(1, 0),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x00, 0x2E, 0xD8, 0x52) },
                        new GradientStop { Offset = 0.35, Color = Color.FromArgb(0xFF, 0x18, 0xB8, 0x4E) },
                        new GradientStop { Offset = 0.68, Color = Color.FromArgb(0xFF, 0x5E, 0xF5, 0x8A) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x00, 0x5E, 0xF5, 0x8A) }
                    }
                };
                break;

            case BigScreenTheme.Switch:
                var day = SwitchThemeClock.IsDaytimeNow();
                var baseBg = day ? Color.FromArgb(0xFF, 0xF1, 0xF3, 0xF6) : Color.FromArgb(0xFF, 0x1B, 0x1D, 0x24);
                var fadeZero = Color.FromArgb(0x00, baseBg.R, baseBg.G, baseBg.B);
                RequestedTheme = day ? ElementTheme.Light : ElementTheme.Dark;
                BackdropRoot.Background = new SolidColorBrush(baseBg);
                AuroraLeft.Background = CreateRadial(0.28, 0.34, 0.48, 0.68, Color.FromArgb(day ? (byte)0x28 : (byte)0x38, 0x00, 0xB8, 0xE6), Color.FromArgb(day ? (byte)0x0E : (byte)0x14, 0x1A, 0x90, 0xE8), fadeZero);
                AuroraRight.Background = CreateRadial(0.72, 0.56, 0.48, 0.68, Color.FromArgb(day ? (byte)0x24 : (byte)0x32, 0xFF, 0x3B, 0x4E), Color.FromArgb(day ? (byte)0x0C : (byte)0x12, 0xE6, 0x00, 0x12), fadeZero);
                CenterGlow.Background = CreateRadial(0.50, 0.44, 0.32, 0.42, Color.FromArgb(day ? (byte)0x22 : (byte)0x32, 0x1A, 0x90, 0xE8), Color.FromArgb(0x0E, 0x00, 0xB8, 0xE6), fadeZero);
                OuterPulseRing.Stroke = new SolidColorBrush(Color.FromArgb(day ? (byte)0x36 : (byte)0x42, 0x1A, 0x90, 0xE8));
                InnerPulseRing.Stroke = new SolidColorBrush(Color.FromArgb(day ? (byte)0x46 : (byte)0x52, 0xFF, 0x3B, 0x4E));
                LogoGlow.Fill = CreateRadial(0.5, 0.5, 0.5, 0.5, Color.FromArgb(day ? (byte)0x24 : (byte)0x34, 0x1A, 0x90, 0xE8), Color.FromArgb(0x0E, 0x00, 0xB8, 0xE6), fadeZero);
                BrandTitle.Foreground = new SolidColorBrush(day ? Color.FromArgb(0xFF, 0x1E, 0x22, 0x2A) : Color.FromArgb(0xFF, 0xF5, 0xF7, 0xFA));
                StatusLabel.Foreground = new SolidColorBrush(day ? Color.FromArgb(0xFF, 0x5A, 0x64, 0x74) : Color.FromArgb(0xFF, 0xA6, 0xB0, 0xC2));
                Track.Background = new SolidColorBrush(day ? Color.FromArgb(0x1C, 0x00, 0x00, 0x00) : Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
                GlintBar.Background = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0), EndPoint = new Point(1, 0),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x00, 0x00, 0xB8, 0xE6) },
                        new GradientStop { Offset = 0.30, Color = Color.FromArgb(0xFF, 0x00, 0xB8, 0xE6) },
                        new GradientStop { Offset = 0.55, Color = Color.FromArgb(0xFF, 0x1A, 0x90, 0xE8) },
                        new GradientStop { Offset = 0.80, Color = Color.FromArgb(0xFF, 0xFF, 0x3B, 0x4E) },
                        new GradientStop { Offset = 1.00, Color = Color.FromArgb(0x00, 0xFF, 0x3B, 0x4E) }
                    }
                };
                break;
        }
    }

    private static RadialGradientBrush CreateRadial(double cx, double cy, double rx, double ry, Color c0, Color c1, Color c2) => new()
    {
        Center = new Point(cx, cy),
        GradientOrigin = new Point(cx, cy),
        RadiusX = rx,
        RadiusY = ry,
        GradientStops =
        {
            new GradientStop { Offset = 0.00, Color = c0 },
            new GradientStop { Offset = 0.55, Color = c1 },
            new GradientStop { Offset = 1.00, Color = c2 }
        }
    };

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
