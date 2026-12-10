using System;
using GameLocker.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace GameLocker.Controls;

public sealed partial class PixelMascot
{
    private const long SleepAfterMs = 60_000;
    private const long ReturnMs = 360;
    private const long TapGapMs = 650, TapHoldMs = 520;
    private const long LongPressShowDelayMs = 280;
    private const long LongPressTriggerMs = 2000;
    private const int AngryTapCount = 5;
    private const double DragThreshold = 6;

    private bool _pageActive, _deepSleeping, _dragging;
    private bool _tapCandidate, _pressWokeMascot, _longPressTriggered;
    private long _lastActivityAt, _pressAt, _lastTapAt;
    private int _tapCount;
    private uint? _pointerId;
    private double _pressX, _pressY, _pressOffset, _anchorX, _trackWidth;
    private double _lastDragX, _dragTiltAngle;
    private long? _returnAt;
    private double _returnFrom;

    internal bool IsPointerCaptured => _pointerId.HasValue;
    internal double HorizontalDragOffset => DragOffset.X;

    internal void SetPageActive(bool active)
    {
        _pageActive = active;
        if (active) TryStartPlayback();
        else SuspendPlayback();
    }

    private void SuspendPlayback()
    {
        _timer.Stop();
        _deepSleeping = false;
        CancelMovement();
    }

    internal void ReportActivity(bool wake = true)
    {
        if (!_timer.IsEnabled) return;
        long now = Environment.TickCount64;
        _lastActivityAt = now;
        if (!wake || (_pose != PoseSleep && _pose != PoseDrowsy)) return;

        _deepSleeping = false;
        StartPose(PoseWake, now, WakeDurationMs);
    }

    internal void SetDragBounds(double anchorX, double trackWidth)
    {
        _anchorX = anchorX;
        _trackWidth = trackWidth;
        if (_dragging || _returnAt.HasValue) DragOffset.X = ClampOffset(DragOffset.X);
    }

    private double ClampOffset(double offset)
    {
        double w = ActualWidth > 0 ? ActualWidth : (double.IsFinite(Width) && Width > 0 ? Width : BaseDipSize);
        double maxLeft = Math.Max(0, _trackWidth - w);
        return Math.Round(Math.Clamp(_anchorX + offset, 0, maxLeft) - _anchorX);
    }

    private double GetLongPressProgress(long now)
    {
        if (_isPreviewMode || !IsPointerCaptured || _dragging || !_tapCandidate || _longPressTriggered)
            return 0;
        long held = now - _pressAt;
        if (held < LongPressShowDelayMs) return 0;
        return Math.Clamp((double)(held - LongPressShowDelayMs) / (LongPressTriggerMs - LongPressShowDelayMs), 0, 1);
    }

    private void UpdateInteraction(long now)
    {
        // 长按满 2 秒：直接进入猫娘装扮编辑页（鼠标左键与触屏通用）
        if (!_isPreviewMode && IsPointerCaptured && !_dragging && _tapCandidate && !_longPressTriggered
            && now - _pressAt >= LongPressTriggerMs)
        {
            _longPressTriggered = true;
            _tapCandidate = false;
            _pointerId = null;
            _hudDirty = true;
            MascotHitSurface.ReleasePointerCaptures();
            if (SettingsService.Current.UiSoundEnabled) UiSound.Play(UiSoundKind.Confirm);
            StartPose(PoseHappy, now, 900);
            WardrobeRequested?.Invoke();
            return;
        }

        if (_returnAt is long start)
        {
            var t = Math.Clamp((double)(now - start) / ReturnMs, 0, 1);
            if (t >= 1)
            {
                StopReturning();
                DragOffset.X = 0;
                _dragTiltAngle = 0;
                if (_pose == PoseDrag) StartIdle(now);
            }
            else
            {
                var prev = DragOffset.X;
                DragOffset.X = ClampOffset(_returnFrom * Math.Pow(1 - t, 3));
                _dragTiltAngle = Math.Clamp((DragOffset.X - prev) * 1.4, -12, 12);
            }
        }
        else if (_dragging)
        {
            _dragTiltAngle *= 0.82;
        }

        if (!_isPreviewMode && !_musicPlaying && !_deepSleeping && !IsPointerCaptured && !_returnAt.HasValue
            && now - _lastActivityAt >= SleepAfterMs)
        {
            _deepSleeping = true;
            StartPose(PoseDrowsy, now, DrowsyDurationMs);
        }
    }

    private void OnMascotPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_timer.IsEnabled || IsPointerCaptured) return;
        var point = e.GetCurrentPoint(null);
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed) return;
        if (!MascotHitSurface.CapturePointer(e.Pointer)) return;

        _pointerId = e.Pointer.PointerId;
        StopReturning();
        _pressX = _lastDragX = point.Position.X;
        _pressY = point.Position.Y;
        _pressOffset = DragOffset.X;
        _pressAt = Environment.TickCount64;
        _tapCandidate = true;
        _longPressTriggered = false;
        _pressWokeMascot = _pose is PoseSleep or PoseDrowsy;
        ReportActivity();
        e.Handled = true;
    }

    private void OnMascotMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_pointerId != e.Pointer.PointerId) return;
        e.Handled = true;
        var point = e.GetCurrentPoint(null).Position;
        double dx = point.X - _pressX;
        double dy = point.Y - _pressY;
        if (Math.Abs(dx) >= DragThreshold || Math.Abs(dy) >= DragThreshold)
        {
            _tapCandidate = false;
            _hudDirty = true;
        }
        if (_isPreviewMode || (!_dragging && Math.Abs(dx) < DragThreshold)) return;

        long now = Environment.TickCount64;
        _lastActivityAt = now;
        if (!_dragging)
        {
            _dragging = true;
            StartPose(PoseDrag, now, long.MaxValue);
        }
        double vx = point.X - _lastDragX;
        _lastDragX = point.X;
        _dragTiltAngle = Math.Clamp(_dragTiltAngle * 0.5 + vx * 0.9, -14.0, 14.0);
        DragOffset.X = ClampOffset(_pressOffset + dx);
    }

    private void OnMascotReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_pointerId != e.Pointer.PointerId) return;
        var point = e.GetCurrentPoint(null).Position;
        long now = Environment.TickCount64;
        bool tapped = _tapCandidate && !_dragging && !_longPressTriggered && now - _pressAt <= TapHoldMs
            && Math.Abs(point.X - _pressX) < DragThreshold && Math.Abs(point.Y - _pressY) < DragThreshold;
        FinishPointer();
        if (tapped) PlayTapReaction(now);
        else _tapCount = 0;
        MascotHitSurface.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void OnMascotCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_pointerId != e.Pointer.PointerId) return;
        _tapCount = 0;
        FinishPointer();
        e.Handled = true;
    }

    private void PlayTapReaction(long now)
    {
        if (_pose == PoseAngry) return;
        _tapCount = now - _lastTapAt <= TapGapMs ? _tapCount + 1 : 1;
        _lastTapAt = now;
        if (_tapCount == AngryTapCount)
        {
            _tapCount = 0;
            StartPose(PoseAngry, now, 1350);
        }
        else if (!_pressWokeMascot)
        {
            StartPose(PoseHappy, now, 1300);
        }
    }

    private void FinishPointer()
    {
        long now = Environment.TickCount64;
        _lastActivityAt = now;
        _pointerId = null;
        _dragging = false;
        _tapCandidate = false;
        _hudDirty = true;
        if (DragOffset.X != 0)
        {
            _returnAt = now;
            _returnFrom = DragOffset.X;
            _timer.Interval = TimeSpan.FromMilliseconds(16);
        }
        else if (_pose == PoseDrag)
        {
            _dragTiltAngle = 0;
            StartIdle(now);
        }
    }

    private void StopReturning()
    {
        if (!_returnAt.HasValue) return;
        _returnAt = null;
        _timer.Interval = TimeSpan.FromMilliseconds(28);
    }

    internal void CancelMovement()
    {
        var hadPointer = IsPointerCaptured;
        _pointerId = null;
        _dragging = false;
        _tapCandidate = false;
        _longPressTriggered = false;
        _tapCount = 0;
        _dragTiltAngle = 0;
        _hudDirty = true;
        StopReturning();
        DragOffset.X = 0;
        if (hadPointer) MascotHitSurface.ReleasePointerCaptures();
        if (_timer.IsEnabled && _pose == PoseDrag) StartIdle(Environment.TickCount64);
    }
}
