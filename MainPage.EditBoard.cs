using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace GameLocker;

public sealed partial class MainPage
{
    private Storyboard? _editModeTransition;
    private bool _leavingEditMode;

    /// <summary>同步编辑标记和手柄提示，进出编辑时让磁贴区轻轻收放。</summary>
    private void ApplyEditHeader(bool animate)
    {
        StopEditModeTransition();
        var playTransition = animate && HeaderMotionEnabled;
        _leavingEditMode = playTransition && !_moving;
        MascotLayer.Opacity = 1;
        MascotLayer.IsHitTestVisible = true;
        PositionMascot();
        Mascot.SetPageActive(!_moving && _pageWorkActive);
        RefreshHomeHints(force: true);
        if (playTransition) PlayEditModeTransition(entering: _moving);
    }

    private void PlayEditModeTransition(bool entering)
    {
        var transition = new Storyboard { FillBehavior = FillBehavior.Stop };
        var duration = TimeSpan.FromMilliseconds(entering ? 235 : 200);
        var peakTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(entering ? 65 : 55));
        var peakScale = entering ? 0.982 : 1.010;
        foreach (var axis in new[] { nameof(ScaleTransform.ScaleX), nameof(ScaleTransform.ScaleY) })
        {
            var scale = new DoubleAnimationUsingKeyFrames
            {
                KeyFrames =
                {
                    new LinearDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero), Value = 1 },
                    new EasingDoubleKeyFrame
                    {
                        KeyTime = peakTime, Value = peakScale,
                        EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                    },
                    new EasingDoubleKeyFrame
                    {
                        KeyTime = KeyTime.FromTimeSpan(duration), Value = 1,
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    }
                }
            };
            Storyboard.SetTarget(scale, EditModeTileScale);
            Storyboard.SetTargetProperty(scale, axis);
            transition.Children.Add(scale);
        }

        var useMechaTitle = EditModeIndicator.Visibility != Visibility.Visible;
        UIElement indicator = useMechaTitle ? MechaDeckTitle : EditModeIndicator;
        var fade = new DoubleAnimation
        {
            From = entering ? 0.25 : 1,
            To = entering ? 1 : useMechaTitle ? 0.25 : 0,
            Duration = duration
        };
        Storyboard.SetTarget(fade, indicator);
        Storyboard.SetTargetProperty(fade, nameof(UIElement.Opacity));
        transition.Children.Add(fade);

        transition.Completed += (_, _) =>
        {
            if (ReferenceEquals(_editModeTransition, transition)) FinishEditModeTransition();
        };
        _editModeTransition = transition;
        transition.Begin();
    }

    private void FinishEditModeTransition()
    {
        _editModeTransition = null;
        if (_leavingEditMode)
        {
            _leavingEditMode = false;
            RefreshHomeHints(force: true);
        }
        PositionMascot();
    }

    private void StopEditModeTransition()
    {
        if (_editModeTransition is not { } transition) return;
        transition.Stop();
        FinishEditModeTransition();
    }

    /// <summary>系统是否允许动画（供提示条等轻量动效判断）</summary>
    private static bool HeaderMotionEnabled => new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
}
