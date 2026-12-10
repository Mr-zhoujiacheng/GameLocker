using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using GameLocker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace GameLocker.Controls;

/// <summary>
/// 高清分关节坐姿猫娘看板娘：
/// - 5 层关节拆分（猫尾 / 左小腿 / 右小腿 / 坐姿臀裙底座 / 上半身与头部）：
///   坐着摇晃时仅上半身围绕腰部轻摆与呼吸，臀裙与双腿稳稳坐在磁贴上沿，尾巴与小腿独立自然律动；
/// - 完整状态过渡：困倦打盹（半眯眼→点头惊醒→缓缓合眼歪头入睡）与醒来伸懒腰，
///   以及耳机平滑降落戴上 / 抬起摘下的过渡动效；
/// - 长按 2 秒显示主题色环形进度条直接进入猫娘衣橱装扮页（无右键菜单）。
/// </summary>
public sealed partial class PixelMascot : UserControl
{
    public const double BaseDipSize = 104.0;
    public const double SeatLineRatio = 0.745;

    private const int CanvasSize = MascotWardrobeService.SpriteSize; // 320
    private const int PoseIdle = 0, PoseBlink = 1, PoseHappy = 2, PoseDrowsy = 3, PoseSleep = 4,
                      PoseWake = 5, PoseDrag = 6, PoseAngry = 7, PoseWink = 8, PoseBlush = 9,
                      PoseTilt = 10, PoseKick = 11;

    private const long DrowsyDurationMs = 1850;
    private const long WakeDurationMs = 640;
    private const double HeadphonesTransitionSec = 0.62;

    private readonly WriteableBitmap _tailSurface = new(CanvasSize, CanvasSize);
    private readonly WriteableBitmap _leftLegSurface = new(CanvasSize, CanvasSize);
    private readonly WriteableBitmap _rightLegSurface = new(CanvasSize, CanvasSize);
    private readonly WriteableBitmap _seatBaseSurface = new(CanvasSize, CanvasSize);
    private readonly WriteableBitmap _upperBodySurface = new(CanvasSize, CanvasSize);
    private readonly WriteableBitmap _overlaySurface = new(CanvasSize, CanvasSize);
    private readonly WriteableBitmap _hudSurface = new(CanvasSize, CanvasSize);

    private readonly byte[] _overlayPremulBuf = new byte[CanvasSize * CanvasSize * 4];
    private readonly byte[] _hudPremulBuf = new byte[CanvasSize * CanvasSize * 4];
    private readonly DispatcherTimer _timer = new();
    private readonly Random _rng = new();

    private string _outfitId = "maid";
    private string _hairColorId = "default";
    private string _accessoryId = "none";
    private bool _isArticulated;
    private bool _isPreviewMode;
    private bool _spriteLoaded;
    private bool _musicPlaying;

    private int _pose = PoseIdle;
    private long _poseStartedAt;
    private long _poseEndsAt;
    private long _nextSpecialAt;
    private long _lastTickAt;
    private long _lastOverlayRenderAt;
    private long _startedAt;
    private int _lastOverlayStateHash = int.MinValue;
    private bool _hudDirty;
    private bool _hudHasContent;

    // 耳机佩戴平滑过渡进度：0.0=完全摘下，1.0=完全戴好
    private double _headphonesProgress;
    private double _headphonesTarget;
    private double _tiltDirection = 1.0;
    private bool _doubleBlink;

    // 平滑插值后的上半身/尾巴/小腿角度，消除状态切换瞬跳
    private double _smoothBodyRot, _smoothBodyTy, _smoothBodySx = 1.0, _smoothBodySy = 1.0;
    private double _smoothTailRot, _smoothLeftLegRot, _smoothRightLegRot;
    private double _smoothWholeTy, _smoothWholeRot;

    public event Action? WardrobeRequested;

    public bool IsPreviewMode
    {
        get => _isPreviewMode;
        set
        {
            _isPreviewMode = value;
            UpdateHitSurfaceBounds();
        }
    }

    public PixelMascot()
    {
        InitializeComponent();
        TailImage.Source = _tailSurface;
        LeftLegImage.Source = _leftLegSurface;
        RightLegImage.Source = _rightLegSurface;
        SeatBaseImage.Source = _seatBaseSurface;
        UpperBodyImage.Source = _upperBodySurface;
        OverlayImage.Source = _overlaySurface;
        HudOverlayImage.Source = _hudSurface;

        _startedAt = _lastTickAt = Environment.TickCount64;
        _timer.Interval = TimeSpan.FromMilliseconds(28); // ~36fps 丝滑关节插值与过渡
        _timer.Tick += OnTick;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += (_, _) => UpdateHitSurfaceBounds();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_isPreviewMode)
        {
            MascotWardrobeService.AppearanceChanged -= OnGlobalAppearanceChanged;
            MascotWardrobeService.AppearanceChanged += OnGlobalAppearanceChanged;
            SyncFromSettings();
        }
        else
        {
            ReloadSprite();
        }
        UpdateHitSurfaceBounds();
        TryStartPlayback();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_isPreviewMode)
            MascotWardrobeService.AppearanceChanged -= OnGlobalAppearanceChanged;
        SuspendPlayback();
    }

    private void OnGlobalAppearanceChanged()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isPreviewMode) return;
            SyncFromSettings();
        });
    }

    internal void SyncFromSettings()
    {
        var s = SettingsService.Current;
        ApplyCustomAppearance(s.MascotOutfit, s.MascotHairColor, s.MascotAccessory);
    }

    /// <summary>直接应用指定服装、发色、头饰（主页与衣橱实时预览共用）。</summary>
    public void ApplyCustomAppearance(string? outfitId, string? hairColorId, string? accessoryId)
    {
        var outfit = MascotWardrobeService.ResolveOutfit(outfitId);
        var hair = MascotWardrobeService.ResolveHair(hairColorId);
        var acc = MascotWardrobeService.ResolveAccessory(accessoryId);

        bool needReloadBase = !_spriteLoaded
            || !string.Equals(_outfitId, outfit.Id, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(_hairColorId, hair.Id, StringComparison.OrdinalIgnoreCase);

        _outfitId = outfit.Id;
        _hairColorId = hair.Id;
        _accessoryId = acc.Id;

        if (needReloadBase) ReloadSprite();
        _lastOverlayStateHash = int.MinValue;
        RenderOverlay(Environment.TickCount64, force: true);
    }

    private void ReloadSprite()
    {
        try
        {
            var layers = MascotWardrobeService.GetArticulatedLayers(_outfitId, _hairColorId);
            if (layers is null) return;
            WritePremulBufferToSurface(layers.TailPremul, _tailSurface);
            WritePremulBufferToSurface(layers.LeftLegPremul, _leftLegSurface);
            WritePremulBufferToSurface(layers.RightLegPremul, _rightLegSurface);
            WritePremulBufferToSurface(layers.SeatBasePremul, _seatBaseSurface);
            WritePremulBufferToSurface(layers.UpperBodyPremul, _upperBodySurface);
            _isArticulated = layers.IsArticulated;
            _spriteLoaded = true;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[坐姿猫娘] 渲染分层立绘失败：{ex.Message}");
        }
    }

    private void UpdateHitSurfaceBounds()
    {
        var h = ActualHeight > 0 ? ActualHeight : (double.IsFinite(Height) && Height > 0 ? Height : BaseDipSize);
        var w = ActualWidth > 0 ? ActualWidth : (double.IsFinite(Width) && Width > 0 ? Width : BaseDipSize);
        if (_isPreviewMode)
        {
            MascotHitSurface.Height = h;
            MascotHitSurface.Margin = new Thickness(0);
        }
        else
        {
            // 仅覆盖上半身到坐姿基线，下方垂落小腿区域穿透给磁贴点击
            MascotHitSurface.Height = Math.Max(32, Math.Round(h * (SeatLineRatio + 0.03)));
            var sideInset = Math.Round(w * 0.14);
            MascotHitSurface.Margin = new Thickness(sideInset, 2, sideInset, 0);
        }
    }

    internal void PrepareIdleFrame()
    {
        if (!_spriteLoaded) SyncFromSettings();
        _pose = PoseIdle;
        _smoothBodyRot = _smoothBodyTy = _smoothTailRot = _smoothLeftLegRot = _smoothRightLegRot = _smoothWholeTy = _smoothWholeRot = 0;
        _smoothBodySx = _smoothBodySy = 1.0;
        ApplyTransforms();
        RenderOverlay(Environment.TickCount64, force: true);
    }

    public void TriggerPreviewReaction(string kind)
    {
        var now = Environment.TickCount64;
        _lastActivityAt = now;
        switch (kind)
        {
            case "happy":
                _deepSleeping = false;
                StartPose(PoseHappy, now, 1350);
                break;
            case "wink":
                _deepSleeping = false;
                StartPose(PoseWink, now, 1150);
                break;
            case "kick":
                _deepSleeping = false;
                StartPose(PoseKick, now, 1700);
                break;
            case "tilt":
                _deepSleeping = false;
                _tiltDirection = -_tiltDirection;
                StartPose(PoseTilt, now, 1650);
                break;
            case "blush":
                _deepSleeping = false;
                StartPose(PoseBlush, now, 1450);
                break;
            case "sleep":
                if (_pose is PoseDrowsy or PoseSleep)
                {
                    _deepSleeping = false;
                    StartPose(PoseWake, now, WakeDurationMs);
                }
                else
                {
                    _deepSleeping = true;
                    StartPose(PoseDrowsy, now, DrowsyDurationMs);
                }
                break;
            default:
                _deepSleeping = false;
                StartPose(PoseIdle, now, 0);
                break;
        }
    }

    internal void SetMusicPlaying(bool playing)
    {
        if (_musicPlaying == playing) return;
        _musicPlaying = playing;
        _headphonesTarget = playing ? 1.0 : 0.0;
        var now = Environment.TickCount64;
        _lastActivityAt = now;
        _deepSleeping = false;
        if (_pose is PoseSleep or PoseDrowsy)
            StartPose(PoseWake, now, WakeDurationMs);
        _lastOverlayStateHash = int.MinValue;
        RenderOverlay(now, force: true);
    }

    private void TryStartPlayback()
    {
        if (!_pageActive || !IsLoaded || _timer.IsEnabled) return;
        if (!_spriteLoaded) SyncFromSettings();

        _lastActivityAt = _lastTickAt = Environment.TickCount64;
        StartIdle(_lastTickAt);
        _timer.Start();
    }

    private void OnTick(object? sender, object e)
    {
        long now = Environment.TickCount64;
        double dt = Math.Clamp((now - _lastTickAt) / 1000.0, 0.008, 0.12);
        _lastTickAt = now;

        UpdateInteraction(now);

        // 耳机戴上 / 摘下平滑过渡推进
        if (Math.Abs(_headphonesProgress - _headphonesTarget) > 0.001)
        {
            double step = dt / HeadphonesTransitionSec;
            if (_headphonesProgress < _headphonesTarget)
                _headphonesProgress = Math.Min(_headphonesTarget, _headphonesProgress + step);
            else
                _headphonesProgress = Math.Max(_headphonesTarget, _headphonesProgress - step);
        }

        // 状态机流转（含困倦过渡 -> 正式入睡）
        if (_pose == PoseDrowsy && _poseEndsAt > 0 && now >= _poseEndsAt)
        {
            StartPose(PoseSleep, now, long.MaxValue);
        }
        else if (_pose != PoseIdle && _pose != PoseSleep && _pose != PoseDrag && _poseEndsAt > 0 && now >= _poseEndsAt)
        {
            StartIdle(now);
        }
        else if (_pose == PoseIdle && !_deepSleeping && !_dragging && now >= _nextSpecialAt)
        {
            StartSpecial(now);
        }

        UpdateArticulatedMotion(now, dt);
        RenderOverlay(now, force: false);
        RenderLongPressHud(now);
    }

    private void StartIdle(long now)
    {
        _pose = PoseIdle;
        _poseStartedAt = now;
        _poseEndsAt = 0;
        _nextSpecialAt = now + 2200 + _rng.Next(2600);
        _lastOverlayStateHash = int.MinValue;
    }

    private void StartSpecial(long now)
    {
        double roll = _rng.NextDouble();
        if (roll < 0.34)
        {
            _doubleBlink = _rng.NextDouble() < 0.35;
            StartPose(PoseBlink, now, _doubleBlink ? 460 : 220);
        }
        else if (roll < 0.54)
        {
            _tiltDirection = _rng.NextDouble() < 0.5 ? -1.0 : 1.0;
            StartPose(PoseTilt, now, 1650);
        }
        else if (roll < 0.72)
        {
            StartPose(PoseKick, now, 1750);
        }
        else if (roll < 0.84)
        {
            StartPose(PoseWink, now, 1050);
        }
        else if (roll < 0.93)
        {
            StartPose(PoseBlush, now, 1450);
        }
        else
        {
            StartPose(PoseHappy, now, 1200);
        }
    }

    private void StartPose(int pose, long now, long durationMs)
    {
        _pose = pose;
        _poseStartedAt = now;
        _poseEndsAt = durationMs == long.MaxValue || durationMs <= 0 ? 0 : now + durationMs;
        _lastOverlayStateHash = int.MinValue;
    }

    /// <summary>
    /// 分关节驱动：
    /// - 坐姿摇晃/呼吸/点头/听歌律动只作用在 UpperBodyHost（围绕腰部支点），臀裙底座稳稳坐住；
    /// - 猫尾独立摆动；左右小腿仅在惬意踢腿/开心/听歌/被拖拽时围绕膝盖独立轻踢。
    /// </summary>
    private void UpdateArticulatedMotion(long now, double dt)
    {
        double t = (now - _startedAt) / 1000.0;
        double poseT = (now - _poseStartedAt) / 1000.0;

        double targetBodyRot = 0, targetBodyTy = 0, targetBodySx = 1.0, targetBodySy = 1.0;
        double targetTailRot = 0, targetLeftLeg = 0, targetRightLeg = 0;
        double targetWholeTy = 0, targetWholeRot = 0;

        // 耳机戴上/摘下瞬间的小幅点头迎合
        double hpMid = Math.Sin(Math.Clamp(_headphonesProgress, 0, 1) * Math.PI);
        double hpFitDip = hpMid * (_headphonesTarget > 0.5 ? 2.2 : -1.2);
        double hpListening = Math.Clamp((_headphonesProgress - 0.55) / 0.45, 0, 1);

        if (_pose == PoseDrowsy)
        {
            // 困倦入睡过渡：先缓缓点头下垂 -> 迷糊惊醒抬一下头 -> 彻底歪头合眼入睡
            double p = Math.Clamp(poseT / (DrowsyDurationMs / 1000.0), 0, 1);
            if (p < 0.42)
            {
                double k = EaseInOut(p / 0.42);
                targetBodyRot = 5.2 * k;
                targetBodyTy = 1.4 * k;
            }
            else if (p < 0.58)
            {
                double k = EaseOut((p - 0.42) / 0.16);
                targetBodyRot = 5.2 - 3.4 * k;
                targetBodyTy = 1.4 - 1.2 * k;
            }
            else
            {
                double k = EaseInOut((p - 0.58) / 0.42);
                targetBodyRot = 1.8 + 5.2 * k;
                targetBodyTy = 0.2 + 2.0 * k;
            }
            double breath = Math.Sin(t * 1.55);
            targetBodySy = 1.0 + 0.018 * breath;
            targetBodySx = 1.0 - 0.008 * breath;
            targetTailRot = Math.Sin(t * 1.1) * 2.5 * (1.0 - p);
        }
        else if (_pose == PoseSleep)
        {
            // 熟睡态：深呼吸 + 上半身惬意轻歪，尾巴与双腿安静放松
            double breath = Math.Sin(t * 1.35);
            targetBodyRot = 7.0 + Math.Sin(t * 0.72) * 0.9;
            targetBodyTy = 2.2 + 0.5 * breath;
            targetBodySy = 1.0 + 0.024 * breath;
            targetBodySx = 1.0 - 0.011 * breath;
            targetTailRot = -3.0 + Math.Sin(t * 0.7) * 0.8;
        }
        else if (_pose == PoseWake)
        {
            // 醒来过渡：轻跳伸懒腰 + 上半身回正 + 尾巴轻翘
            double p = Math.Clamp(poseT / (WakeDurationMs / 1000.0), 0, 1);
            double pop = Math.Sin(p * Math.PI);
            targetBodyRot = (1.0 - EaseOut(p)) * 4.0 - Math.Sin(p * Math.PI) * 2.5;
            targetBodySy = 1.0 + 0.055 * pop;
            targetBodySx = 1.0 - 0.025 * pop;
            targetBodyTy = -3.2 * pop;
            targetWholeTy = -3.0 * pop;
            targetTailRot = 9.0 * pop;
            targetLeftLeg = -5.5 * pop;
            targetRightLeg = 5.5 * pop;
        }
        else if (_pose == PoseDrag)
        {
            // 被拎着横拖时：身体随速度倾斜，双脚惊慌轻晃
            targetBodyRot = Math.Clamp(_dragTiltAngle * 0.85, -13.0, 13.0) + Math.Sin(t * 20.0) * 1.8;
            targetWholeRot = Math.Clamp(_dragTiltAngle * 0.25, -4.5, 4.5);
            targetWholeTy = -2.2 + Math.Sin(t * 16.0) * 1.1;
            targetBodySy = 1.03;
            targetBodySx = 0.975;
            targetTailRot = -Math.Clamp(_dragTiltAngle * 1.1, -16, 16) + Math.Sin(t * 18.0) * 5.0;
            targetLeftLeg = Math.Sin(t * 17.0) * 9.5;
            targetRightLeg = -Math.Sin(t * 17.0) * 9.5;
        }
        else if (_pose == PoseHappy)
        {
            // 开心：上半身轻快摇摆 + 轻弹跳 + 尾巴欢快甩动 + 双腿开心轻踢
            double env = Math.Max(0, 1.0 - poseT / 1.38);
            double bounce = Math.Abs(Math.Sin(poseT * Math.PI * 2.5));
            targetWholeTy = -5.5 * bounce * env;
            targetBodyTy = -2.0 * bounce * env;
            targetBodySy = 1.0 + 0.042 * bounce * env;
            targetBodySx = 1.0 - 0.022 * bounce * env;
            targetBodyRot = Math.Sin(poseT * Math.PI * 3.0) * 4.5 * env;
            targetTailRot = Math.Sin(poseT * 15.0) * 13.0 * env;
            targetLeftLeg = Math.Sin(poseT * 11.0) * 8.5 * env;
            targetRightLeg = -Math.Sin(poseT * 11.0) * 8.5 * env;
        }
        else if (_pose == PoseAngry)
        {
            // 生气：上半身鼓气微抖 + 尾巴僵硬急甩，坐姿不动
            double env = Math.Max(0, 1.0 - poseT / 1.4);
            targetBodyRot = Math.Sin(poseT * 34.0) * 3.8 * env;
            targetBodySy = 1.03;
            targetBodySx = 1.022;
            targetTailRot = Math.Sin(poseT * 24.0) * 14.0 * env;
        }
        else if (_pose == PoseTilt)
        {
            // 歪头卖萌：仅上半身歪向一侧停留再回正，腿稳稳坐着
            double p = Math.Clamp(poseT / 1.65, 0, 1);
            double hold = Math.Sin(p * Math.PI);
            double eased = Math.Pow(hold, 0.65);
            targetBodyRot = _tiltDirection * 6.8 * eased;
            targetBodyTy = 0.8 * eased;
            targetBodySy = 1.0 + 0.015 * Math.Sin(t * 2.4);
            targetTailRot = Math.Sin(t * 3.2) * 7.0;
        }
        else if (_pose == PoseKick)
        {
            // 惬意踢腿：上半身微微轻晃，左右小腿交替自然晃踢，尾巴轻摆
            double p = Math.Clamp(poseT / 1.75, 0, 1);
            double env = Math.Sin(p * Math.PI);
            targetBodyRot = Math.Sin(t * 2.6) * 2.4;
            targetBodySy = 1.0 + 0.016 * Math.Sin(t * 2.4);
            targetTailRot = Math.Sin(t * 4.8) * 9.5;
            targetLeftLeg = Math.Sin(poseT * 9.2) * 8.5 * env;
            targetRightLeg = -Math.Sin(poseT * 9.2) * 8.5 * env;
        }
        else
        {
            // 日常待机 / 听歌律动（只晃动上半身，坐姿下盘稳稳贴边）
            if (hpListening > 0.05)
            {
                double beat = Math.Sin(t * 6.2);
                double beatAbs = Math.Abs(beat);
                targetBodyRot = beat * 4.2 * hpListening + Math.Sin(t * 1.2) * 1.5 * (1.0 - hpListening);
                targetBodyTy = -1.8 * beatAbs * hpListening;
                targetBodySy = 1.0 + 0.022 * beatAbs * hpListening + 0.014 * Math.Sin(t * 2.2) * (1.0 - hpListening);
                targetBodySx = 1.0 - 0.010 * beatAbs * hpListening;
                targetTailRot = Math.Sin(t * 6.2 + 0.6) * 11.0 * hpListening;
                targetLeftLeg = Math.Sin(t * 6.2) * 6.2 * hpListening;
                targetRightLeg = -Math.Sin(t * 6.2) * 6.2 * hpListening;
            }
            else
            {
                double breath = Math.Sin(t * 2.2);
                targetBodySy = 1.0 + 0.016 * breath;
                targetBodySx = 1.0 - 0.007 * breath;
                targetBodyRot = Math.Sin(t * 1.15) * 2.1 + Math.Sin(t * 2.3) * 0.55;
                // 尾巴间歇性优雅摆动（每 9 秒摆 6 秒、歇 3 秒，更有活人感）
                double tailPhase = (t % 9.0) / 9.0;
                double tailAmp = tailPhase < 0.68 ? Math.Sin(tailPhase / 0.68 * Math.PI) : 0.18;
                targetTailRot = Math.Sin(t * 3.1) * (2.0 + 7.5 * tailAmp);
            }

            if (_pose == PoseWink)
                targetBodyRot += -3.5 * Math.Sin(Math.Clamp(poseT / 1.05, 0, 1) * Math.PI);
            else if (_pose == PoseBlush)
                targetBodyRot += Math.Sin(poseT * 9.0) * 2.0;
        }

        // 长按 2 秒蓄力时的轻柔呼吸微抬反馈
        double holdP = GetLongPressProgress(now);
        if (holdP > 0)
        {
            targetBodySy += 0.028 * holdP;
            targetBodySx -= 0.012 * holdP;
            targetBodyRot *= (1.0 - 0.65 * holdP);
        }

        targetBodyTy += hpFitDip;

        // 指数阻尼插值：所有动作切换丝滑衔接，彻底告别生硬瞬跳
        double kFast = 1.0 - Math.Exp(-dt * 14.0);
        double kMed = 1.0 - Math.Exp(-dt * 9.5);
        _smoothBodyRot += (targetBodyRot - _smoothBodyRot) * kMed;
        _smoothBodyTy += (targetBodyTy - _smoothBodyTy) * kFast;
        _smoothBodySx += (targetBodySx - _smoothBodySx) * kFast;
        _smoothBodySy += (targetBodySy - _smoothBodySy) * kFast;
        _smoothTailRot += (targetTailRot - _smoothTailRot) * kFast;
        _smoothLeftLegRot += (targetLeftLeg - _smoothLeftLegRot) * kFast;
        _smoothRightLegRot += (targetRightLeg - _smoothRightLegRot) * kFast;
        _smoothWholeTy += (targetWholeTy - _smoothWholeTy) * kFast;
        _smoothWholeRot += (targetWholeRot - _smoothWholeRot) * kFast;

        ApplyTransforms();
    }

    private void ApplyTransforms()
    {
        UpperBodyTransform.Rotation = _smoothBodyRot;
        UpperBodyTransform.TranslateY = _smoothBodyTy;
        UpperBodyTransform.ScaleX = _smoothBodySx;
        UpperBodyTransform.ScaleY = _smoothBodySy;

        WholeTransform.TranslateY = _smoothWholeTy;
        WholeTransform.Rotation = _isArticulated ? _smoothWholeRot : _smoothWholeRot;

        if (_isArticulated)
        {
            TailTransform.Rotation = _smoothTailRot;
            LeftLegTransform.Rotation = _smoothLeftLegRot;
            RightLegTransform.Rotation = _smoothRightLegRot;
        }
        else
        {
            TailTransform.Rotation = 0;
            LeftLegTransform.Rotation = 0;
            RightLegTransform.Rotation = 0;
        }
    }

    private bool HasAnimatedOverlay() =>
        _headphonesProgress > 0.005
        || _pose is PoseBlink or PoseHappy or PoseDrowsy or PoseSleep or PoseWake or PoseDrag or PoseAngry or PoseWink or PoseBlush or PoseTilt
        || !string.Equals(_accessoryId, "none", StringComparison.OrdinalIgnoreCase);

    private void RenderOverlay(long now, bool force)
    {
        bool active = HasAnimatedOverlay();
        int hpBucket = (int)Math.Round(_headphonesProgress * 30);
        int stateHash = HashCode.Combine(_pose, hpBucket, _accessoryId);

        if (!active)
        {
            if (_lastOverlayStateHash == stateHash && !force) return;
            Array.Clear(_overlayPremulBuf, 0, _overlayPremulBuf.Length);
            WritePremulBufferToSurface(_overlayPremulBuf, _overlaySurface);
            _lastOverlayStateHash = stateHash;
            return;
        }

        if (!force && _lastOverlayStateHash == stateHash && now - _lastOverlayRenderAt < 38)
            return;
        _lastOverlayRenderAt = now;
        _lastOverlayStateHash = stateHash;

        double t = (now - _startedAt) / 1000.0;
        double poseT = (now - _poseStartedAt) / 1000.0;

        using var bmp = new Bitmap(CanvasSize, CanvasSize, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            // 1) 自定义头饰/氛围特效
            DrawAccessoryOverlay(g, t);

            // 2) 耳机佩戴/摘下平滑过渡 + 飘浮音符
            if (_headphonesProgress > 0.005)
                DrawHeadphonesWithTransition(g, t, _headphonesProgress);

            // 3) 像素对齐实时表情（含困倦半闭眼渐变与双眨眼）
            DrawCalibratedExpressions(g, t, poseT);

            // 4) 情绪粒子（爱心、星光、Zzz、醒来叹号、生气井字、惊慌汗滴）
            DrawReactionParticles(g, t, poseT);
        }

        CopyBitmapToWriteableBitmapPremul(bmp, _overlaySurface, _overlayPremulBuf);
    }

    private void RenderLongPressHud(long now)
    {
        double progress = GetLongPressProgress(now);
        if (progress <= 0.001)
        {
            if (_hudHasContent || _hudDirty)
            {
                Array.Clear(_hudPremulBuf, 0, _hudPremulBuf.Length);
                WritePremulBufferToSurface(_hudPremulBuf, _hudSurface);
                _hudHasContent = false;
                _hudDirty = false;
            }
            return;
        }

        _hudHasContent = true;
        _hudDirty = false;

        // 读取当前软件主题强调色作为长按进度环颜色
        var accentUi = LauncherPageTheme.Accent.Color;
        var accent = Color.FromArgb(255, accentUi.R, accentUi.G, accentUi.B);

        using var bmp = new Bitmap(CanvasSize, CanvasSize, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            // 居中于头部/上半身的精致环形进度条
            var rect = new RectangleF(54f, 24f, 194f, 194f);
            using var track = new Pen(Color.FromArgb(85, 20, 24, 36), 9f);
            using var trackRim = new Pen(Color.FromArgb(70, 255, 255, 255), 2f);
            using var glow = new Pen(Color.FromArgb(110, accent.R, accent.G, accent.B), 13f)
            { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var arc = new Pen(accent, 7.5f)
            { StartCap = LineCap.Round, EndCap = LineCap.Round };

            g.DrawEllipse(track, rect);
            g.DrawEllipse(trackRim, rect);
            float sweep = (float)(360.0 * Math.Clamp(progress, 0.02, 1.0));
            g.DrawArc(glow, rect, -90f, sweep);
            g.DrawArc(arc, rect, -90f, sweep);
        }

        CopyBitmapToWriteableBitmapPremul(bmp, _hudSurface, _hudPremulBuf);
    }

    private void DrawCalibratedExpressions(Graphics g, double t, double poseT)
    {
        var skin = Color.FromArgb(255, 255, 238, 227);
        var lashColor = Color.FromArgb(255, 76, 46, 72);
        const float lx = 126f, rx = 175f, ey = 112f;

        if (_pose == PoseBlink)
        {
            double cycle = _doubleBlink ? (poseT % 0.23) / 0.23 : poseT / 0.22;
            if (cycle is > 0.14 and < 0.86)
            {
                CoverEyeWithSkin(g, lx, ey, skin);
                CoverEyeWithSkin(g, rx, ey, skin);
                DrawClosedLash(g, lx, ey + 2f, lashColor, smiling: false);
                DrawClosedLash(g, rx, ey + 2f, lashColor, smiling: false);
            }
        }
        else if (_pose == PoseDrowsy)
        {
            // 困倦入睡眼皮平滑下垂过渡：0~0.42 半闭 -> 0.42~0.58 迷糊睁开一点 -> 0.58~1.0 缓缓全闭
            double p = Math.Clamp(poseT / (DrowsyDurationMs / 1000.0), 0, 1);
            float droop;
            if (p < 0.42) droop = (float)(0.62 * EaseInOut(p / 0.42));
            else if (p < 0.58) droop = (float)(0.62 - 0.36 * EaseOut((p - 0.42) / 0.16));
            else droop = (float)(0.26 + 0.74 * EaseInOut((p - 0.58) / 0.42));

            if (droop >= 0.92f)
            {
                CoverEyeWithSkin(g, lx, ey, skin);
                CoverEyeWithSkin(g, rx, ey, skin);
                DrawClosedLash(g, lx, ey + 3f, lashColor, smiling: false);
                DrawClosedLash(g, rx, ey + 3f, lashColor, smiling: false);
            }
            else if (droop > 0.05f)
            {
                DrawDroopingEyelid(g, lx, ey, droop, skin, lashColor);
                DrawDroopingEyelid(g, rx, ey, droop, skin, lashColor);
            }
        }
        else if (_pose == PoseSleep)
        {
            CoverEyeWithSkin(g, lx, ey, skin);
            CoverEyeWithSkin(g, rx, ey, skin);
            DrawClosedLash(g, lx, ey + 3f, lashColor, smiling: false);
            DrawClosedLash(g, rx, ey + 3f, lashColor, smiling: false);
        }
        else if (_pose == PoseWake)
        {
            // 醒来瞬间眼皮从闭着迅速睁开
            double p = Math.Clamp(poseT / (WakeDurationMs / 1000.0), 0, 1);
            if (p < 0.25)
            {
                float droop = (float)(1.0 - p / 0.25);
                DrawDroopingEyelid(g, lx, ey, droop, skin, lashColor);
                DrawDroopingEyelid(g, rx, ey, droop, skin, lashColor);
            }
        }
        else if (_pose == PoseHappy || (_headphonesProgress > 0.72 && _pose is PoseIdle or PoseKick))
        {
            CoverEyeWithSkin(g, lx, ey, skin);
            CoverEyeWithSkin(g, rx, ey, skin);
            DrawClosedLash(g, lx, ey + 1f, lashColor, smiling: true);
            DrawClosedLash(g, rx, ey + 1f, lashColor, smiling: true);
            DrawBlushBoost(g, 110);
        }
        else if (_pose == PoseWink)
        {
            CoverEyeWithSkin(g, lx, ey, skin);
            DrawClosedLash(g, lx, ey + 1f, lashColor, smiling: true);
            DrawBlushBoost(g, 75);
        }
        else if (_pose == PoseBlush)
        {
            DrawBlushBoost(g, 155);
        }
        else if (_pose == PoseDrag)
        {
            CoverEyeWithSkin(g, lx, ey, skin);
            CoverEyeWithSkin(g, rx, ey, skin);
            DrawChevronEye(g, lx, ey, lashColor, pointRight: true);
            DrawChevronEye(g, rx, ey, lashColor, pointRight: false);
            DrawBlushBoost(g, 110);
        }
        else if (_pose == PoseAngry)
        {
            CoverEyeWithSkin(g, lx, ey, skin);
            CoverEyeWithSkin(g, rx, ey, skin);
            DrawChevronEye(g, lx, ey + 1f, lashColor, pointRight: true);
            DrawChevronEye(g, rx, ey + 1f, lashColor, pointRight: false);
            DrawBlushBoost(g, 130);
        }
        else if (_pose == PoseTilt && poseT is > 0.55 and < 0.75)
        {
            // 歪头中途顺带眨一下眼，更生动
            CoverEyeWithSkin(g, lx, ey, skin);
            CoverEyeWithSkin(g, rx, ey, skin);
            DrawClosedLash(g, lx, ey + 2f, lashColor, smiling: false);
            DrawClosedLash(g, rx, ey + 2f, lashColor, smiling: false);
        }
    }

    private static void DrawDroopingEyelid(Graphics g, float cx, float cy, float droop, Color skin, Color lashColor)
    {
        float h = Math.Clamp(droop, 0f, 1f) * 23f;
        var coverRect = new RectangleF(cx - 16.5f, cy - 11.5f, 33f, h + 3f);
        using (var brush = new SolidBrush(skin))
            g.FillRectangle(brush, coverRect);

        float lashY = cy - 10.5f + h;
        using var pen = new Pen(lashColor, 2.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var path = new GraphicsPath();
        path.AddBezier(cx - 12.5f, lashY - 1f, cx - 5f, lashY + 2.5f, cx + 5f, lashY + 2.5f, cx + 12.5f, lashY - 1f);
        g.DrawPath(pen, path);
    }

    private static void CoverEyeWithSkin(Graphics g, float cx, float cy, Color skin)
    {
        var rect = new RectangleF(cx - 17.5f, cy - 12.5f, 35f, 27.5f);
        using var path = new GraphicsPath();
        path.AddEllipse(rect);
        using var brush = new PathGradientBrush(path)
        {
            CenterColor = skin,
            CenterPoint = new PointF(cx, cy + 1f),
            SurroundColors = [Color.FromArgb(0, skin.R, skin.G, skin.B)],
            FocusScales = new PointF(0.76f, 0.72f)
        };
        g.FillEllipse(brush, rect);
        using var core = new SolidBrush(skin);
        g.FillEllipse(core, cx - 13.5f, cy - 9.0f, 27f, 20.5f);
    }

    private static void DrawClosedLash(Graphics g, float cx, float cy, Color color, bool smiling)
    {
        using var pen = new Pen(color, 3.0f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var path = new GraphicsPath();
        if (smiling)
            path.AddBezier(cx - 12f, cy + 2f, cx - 6f, cy - 8f, cx + 6f, cy - 8f, cx + 12f, cy + 2f);
        else
            path.AddBezier(cx - 12f, cy - 2f, cx - 5f, cy + 6f, cx + 5f, cy + 6f, cx + 12f, cy - 2f);
        g.DrawPath(pen, path);
    }

    private static void DrawChevronEye(Graphics g, float cx, float cy, Color color, bool pointRight)
    {
        using var pen = new Pen(color, 3.0f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        if (pointRight)
            g.DrawLines(pen, [new PointF(cx - 8f, cy - 6f), new PointF(cx + 6f, cy), new PointF(cx - 8f, cy + 6f)]);
        else
            g.DrawLines(pen, [new PointF(cx + 8f, cy - 6f), new PointF(cx - 6f, cy), new PointF(cx + 8f, cy + 6f)]);
    }

    private static void DrawBlushBoost(Graphics g, int alpha)
    {
        DrawSoftRadialGlow(g, 115f, 128f, 18f, 11f, Color.FromArgb(alpha, 255, 118, 152));
        DrawSoftRadialGlow(g, 186f, 128f, 18f, 11f, Color.FromArgb(alpha, 255, 118, 152));
    }

    private static void DrawSoftRadialGlow(Graphics g, float cx, float cy, float rx, float ry, Color center)
    {
        var rect = new RectangleF(cx - rx, cy - ry, rx * 2, ry * 2);
        using var path = new GraphicsPath();
        path.AddEllipse(rect);
        using var brush = new PathGradientBrush(path)
        {
            CenterColor = center,
            SurroundColors = [Color.FromArgb(0, center.R, center.G, center.B)]
        };
        g.FillEllipse(brush, rect);
    }

    /// <summary>
    /// 耳机佩戴/摘下过渡动画：
    /// progress 0→1 时耳机从头顶平滑滑落、耳罩略微张开再贴合双耳，贴合瞬间泛起柔和光环并渐显音符。
    /// </summary>
    private void DrawHeadphonesWithTransition(Graphics g, double t, double progress)
    {
        double eased = EaseOut(Math.Clamp(progress, 0, 1));
        float alphaFactor = (float)Math.Clamp(progress * 1.45, 0, 1);
        float dropY = (float)((1.0 - eased) * -52.0);
        // 贴合瞬间轻微回弹（0.72→1.0）
        float snapBounce = progress > 0.72 ? (float)(Math.Sin((progress - 0.72) / 0.28 * Math.PI) * 2.5) : 0f;
        float spreadX = (float)((1.0 - eased) * 14.0);

        int A(int baseA) => Math.Clamp((int)Math.Round(baseA * alphaFactor), 0, 255);

        var st = g.Save();
        g.TranslateTransform(0, dropY + snapBounce);

        using (var bandShadow = new Pen(Color.FromArgb(A(140), 46, 30, 68), 11f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        using (var bandMain = new Pen(Color.FromArgb(A(245), 92, 66, 136), 8f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        using (var bandGlow = new Pen(Color.FromArgb(A(220), 244, 158, 220), 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            var arcRect = new RectangleF(84f - spreadX, 44f, 134f + spreadX * 2f, 128f);
            g.DrawArc(bandShadow, arcRect, 186f, 168f);
            g.DrawArc(bandMain, arcRect, 186f, 168f);
            g.DrawArc(bandGlow, new RectangleF(88f - spreadX, 47f, 126f + spreadX * 2f, 120f), 192f, 156f);
        }

        DrawEarCup(g, 74f - spreadX, 97f, 22f, 36f, alphaFactor);
        DrawEarCup(g, 206f + spreadX, 97f, 22f, 36f, alphaFactor);

        // 戴好瞬间的柔和粉紫光波
        if (progress is > 0.65 and < 0.99 && _headphonesTarget > 0.5)
        {
            float ringP = (float)((progress - 0.65) / 0.34);
            int ra = (int)(175 * (1.0 - ringP));
            using var wave = new Pen(Color.FromArgb(ra, 244, 158, 220), 2.5f);
            float r = 10f + ringP * 20f;
            g.DrawEllipse(wave, 85f - r, 115f - r, r * 2f, r * 2f);
            g.DrawEllipse(wave, 217f - r, 115f - r, r * 2f, r * 2f);
        }

        g.Restore(st);

        // 戴好后渐显飘浮音符 ♪ ♫
        float noteAlpha = (float)Math.Clamp((progress - 0.58) / 0.42, 0, 1);
        if (noteAlpha > 0.02f)
        {
            float p1 = (float)((t * 0.55) % 1.0);
            float p2 = (float)((t * 0.55 + 0.5) % 1.0);
            DrawFloatingGlyph(g, "♪", 46f + (float)Math.Sin(t * 3.1) * 7f, 92f - p1 * 38f, 20f,
                Color.FromArgb((int)(255 * noteAlpha * Math.Sin(p1 * Math.PI)), 244, 114, 182));
            DrawFloatingGlyph(g, "♫", 232f + (float)Math.Cos(t * 2.8) * 7f, 84f - p2 * 38f, 19f,
                Color.FromArgb((int)(255 * noteAlpha * Math.Sin(p2 * Math.PI)), 167, 139, 250));
        }
    }

    private static void DrawEarCup(Graphics g, float x, float y, float w, float h, float alpha)
    {
        int A(int v) => Math.Clamp((int)Math.Round(v * alpha), 0, 255);
        using var path = CreateRoundedRect(new RectangleF(x, y, w, h), 10f);
        using var fill = new LinearGradientBrush(new RectangleF(x, y, w, h),
            Color.FromArgb(A(250), 108, 78, 156), Color.FromArgb(A(250), 62, 42, 98), 90f);
        using var outline = new Pen(Color.FromArgb(A(255), 48, 28, 66), 2.5f);
        g.FillPath(fill, path);
        g.DrawPath(outline, path);

        using var innerPath = CreateRoundedRect(new RectangleF(x + 4.5f, y + 6f, w - 9f, h - 12f), 5.5f);
        using var pink = new LinearGradientBrush(new RectangleF(x + 4f, y + 6f, w - 8f, h - 12f),
            Color.FromArgb(A(255), 255, 174, 214), Color.FromArgb(A(255), 232, 106, 174), 90f);
        g.FillPath(pink, innerPath);

        using var shine = new SolidBrush(Color.FromArgb(A(190), 255, 255, 255));
        g.FillEllipse(shine, x + 6.5f, y + 9f, 4.5f, 7f);
    }

    private void DrawAccessoryOverlay(Graphics g, double t)
    {
        switch (_accessoryId)
        {
            case "halo":
            {
                float bob = (float)Math.Sin(t * 2.6) * 3.5f;
                var rect = new RectangleF(108f, 11f + bob, 86f, 20f);
                DrawSoftRadialGlow(g, 151f, 21f + bob, 50f, 15f, Color.FromArgb(95, 253, 224, 71));
                using var glow = new Pen(Color.FromArgb(165, 251, 191, 36), 6.5f);
                using var core = new Pen(Color.FromArgb(255, 254, 243, 199), 3.0f);
                g.DrawEllipse(glow, rect);
                g.DrawEllipse(core, rect);
                break;
            }
            case "stars":
            {
                float s1 = 0.78f + 0.25f * (float)Math.Sin(t * 4.2);
                float s2 = 0.78f + 0.25f * (float)Math.Cos(t * 3.7);
                DrawFourPointStar(g, 82f, 64f, 13f * s1, Color.FromArgb(245, 253, 224, 71));
                DrawFourPointStar(g, 226f, 72f, 10f * s2, Color.FromArgb(235, 244, 114, 182));
                DrawFourPointStar(g, 240f, 128f, 8f * s1, Color.FromArgb(220, 125, 211, 252));
                break;
            }
            case "sakura":
            {
                for (int i = 0; i < 4; i++)
                {
                    float phase = (float)((t * 0.28 + i * 0.25) % 1.0);
                    float px = 52f + i * 68f + (float)Math.Sin(t * 2.0 + i * 1.9) * 14f;
                    float py = 24f + phase * 185f;
                    int a = (int)(225 * Math.Sin(phase * Math.PI));
                    DrawSakuraPetal(g, px, py, (float)(t * 70 + i * 65), a);
                }
                break;
            }
            case "hearts":
            {
                for (int i = 0; i < 3; i++)
                {
                    float phase = (float)((t * 0.40 + i * 0.33) % 1.0);
                    float px = (i == 0 ? 58f : i == 1 ? 236f : 210f) + (float)Math.Sin(t * 2.5 + i) * 6f;
                    float py = 128f - phase * 68f;
                    int a = (int)(225 * Math.Sin(phase * Math.PI));
                    DrawHeart(g, px, py, 8.5f, Color.FromArgb(a, 251, 113, 133));
                }
                break;
            }
            case "cyber_ring":
            {
                float bob = (float)Math.Sin(t * 3.0) * 3.0f;
                var rect = new RectangleF(100f, 12f + bob, 102f, 22f);
                DrawSoftRadialGlow(g, 151f, 23f + bob, 58f, 16f, Color.FromArgb(85, 34, 211, 238));
                using var p1 = new Pen(Color.FromArgb(190, 34, 211, 238), 4.0f) { DashStyle = DashStyle.Dash };
                using var p2 = new Pen(Color.FromArgb(220, 192, 132, 252), 2.2f);
                g.DrawEllipse(p1, rect);
                g.DrawEllipse(p2, new RectangleF(108f, 15f + bob, 86f, 16f));
                break;
            }
        }
    }

    private void DrawReactionParticles(Graphics g, double t, double poseT)
    {
        if (_pose == PoseHappy)
        {
            float p = (float)Math.Clamp(poseT / 1.32, 0, 1);
            int a = (int)(255 * Math.Sin(p * Math.PI));
            DrawHeart(g, 76f - p * 12f, 88f - p * 36f, 11f, Color.FromArgb(a, 251, 113, 133));
            DrawHeart(g, 228f + p * 10f, 76f - p * 32f, 9f, Color.FromArgb(a, 244, 114, 182));
            DrawFourPointStar(g, 218f, 52f - p * 18f, 11f, Color.FromArgb(a, 253, 224, 71));
        }
        else if (_pose == PoseDrowsy)
        {
            // 入睡过渡尾段缓缓冒出第一颗淡紫小 z
            double p = Math.Clamp((poseT - 1.1) / 0.75, 0, 1);
            if (p > 0)
            {
                int a = (int)(190 * Math.Sin(p * Math.PI));
                DrawFloatingGlyph(g, "z", (float)(216 + p * 14), (float)(88 - p * 22), 14f,
                    Color.FromArgb(a, 196, 181, 253));
            }
        }
        else if (_pose == PoseSleep)
        {
            for (int i = 0; i < 3; i++)
            {
                float p = (float)((t * 0.36 + i * 0.33) % 1.0);
                int a = (int)(235 * Math.Sin(p * Math.PI));
                DrawFloatingGlyph(g, "z", 214f + p * 26f + i * 4f, 86f - p * 48f, 14f + p * 8f,
                    Color.FromArgb(a, 196, 181, 253));
            }
        }
        else if (_pose == PoseWake)
        {
            float p = (float)Math.Clamp(poseT / (WakeDurationMs / 1000.0), 0, 1);
            int a = (int)(245 * Math.Sin(p * Math.PI));
            DrawFloatingGlyph(g, "!", 218f, 66f - p * 16f, 20f, Color.FromArgb(a, 253, 224, 71));
        }
        else if (_pose == PoseAngry)
        {
            float pulse = 1.0f + 0.16f * (float)Math.Sin(poseT * 18.0);
            DrawAngerMark(g, 216f, 66f, 13f * pulse);
        }
        else if (_pose == PoseDrag)
        {
            float drop = (float)((t * 1.8) % 1.0);
            DrawSweatDrop(g, 216f, 78f + drop * 16f, (int)(240 * (1.0 - drop * 0.35)));
        }
        else if (_pose == PoseWink)
        {
            float p = (float)Math.Clamp(poseT / 1.05, 0, 1);
            int a = (int)(245 * Math.Sin(p * Math.PI));
            DrawFourPointStar(g, 74f, 92f - p * 14f, 11f, Color.FromArgb(a, 253, 224, 71));
        }
        else if (_pose == PoseTilt)
        {
            float p = (float)Math.Clamp(poseT / 1.65, 0, 1);
            int a = (int)(210 * Math.Sin(p * Math.PI));
            float sideX = _tiltDirection > 0 ? 222f : 72f;
            DrawFourPointStar(g, sideX, 74f - p * 10f, 9f, Color.FromArgb(a, 253, 224, 71));
        }
    }

    private static double EaseOut(double x) => 1.0 - Math.Pow(1.0 - Math.Clamp(x, 0, 1), 3);
    private static double EaseInOut(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return x < 0.5 ? 4 * x * x * x : 1 - Math.Pow(-2 * x + 2, 3) / 2;
    }

    private static void DrawFourPointStar(Graphics g, float cx, float cy, float r, Color color)
    {
        if (color.A < 8) return;
        float ir = r * 0.32f;
        PointF[] pts =
        [
            new(cx, cy - r), new(cx + ir, cy - ir), new(cx + r, cy), new(cx + ir, cy + ir),
            new(cx, cy + r), new(cx - ir, cy + ir), new(cx - r, cy), new(cx - ir, cy - ir)
        ];
        using var b = new SolidBrush(color);
        g.FillPolygon(b, pts);
    }

    private static void DrawHeart(Graphics g, float cx, float cy, float s, Color color)
    {
        if (color.A < 8) return;
        using var path = new GraphicsPath();
        path.AddBezier(cx, cy + s * 0.85f, cx - s * 1.25f, cy + s * 0.1f, cx - s * 0.95f, cy - s * 0.95f, cx, cy - s * 0.25f);
        path.AddBezier(cx, cy - s * 0.25f, cx + s * 0.95f, cy - s * 0.95f, cx + s * 1.25f, cy + s * 0.1f, cx, cy + s * 0.85f);
        using var b = new SolidBrush(color);
        g.FillPath(b, path);
    }

    private static void DrawSakuraPetal(Graphics g, float cx, float cy, float angleDeg, int alpha)
    {
        if (alpha < 8) return;
        var st = g.Save();
        g.TranslateTransform(cx, cy);
        g.RotateTransform(angleDeg);
        using var b = new SolidBrush(Color.FromArgb(alpha, 251, 182, 206));
        g.FillEllipse(b, -6f, -3.5f, 12f, 7f);
        g.Restore(st);
    }

    private static void DrawAngerMark(Graphics g, float cx, float cy, float s)
    {
        using var p = new Pen(Color.FromArgb(245, 239, 68, 68), 3.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float o = s * 0.35f;
        g.DrawArc(p, cx - s, cy - s, s * 0.85f, s * 0.85f, 0, 90);
        g.DrawArc(p, cx + o * 0.4f, cy - s, s * 0.85f, s * 0.85f, 90, 90);
        g.DrawArc(p, cx - s, cy + o * 0.4f, s * 0.85f, s * 0.85f, 270, 90);
        g.DrawArc(p, cx + o * 0.4f, cy + o * 0.4f, s * 0.85f, s * 0.85f, 180, 90);
    }

    private static void DrawSweatDrop(Graphics g, float cx, float cy, int alpha)
    {
        if (alpha < 8) return;
        using var path = new GraphicsPath();
        path.AddBezier(cx, cy - 11f, cx + 8f, cy, cx + 8f, cy + 10f, cx, cy + 10f);
        path.AddBezier(cx, cy + 10f, cx - 8f, cy + 10f, cx - 8f, cy, cx, cy - 11f);
        using var fill = new SolidBrush(Color.FromArgb(alpha, 96, 195, 255));
        using var border = new Pen(Color.FromArgb(alpha, 37, 99, 235), 1.8f);
        g.FillPath(fill, path);
        g.DrawPath(border, path);
    }

    private static void DrawFloatingGlyph(Graphics g, string text, float x, float y, float size, Color color)
    {
        if (color.A < 8) return;
        using var font = new Font("Segoe UI", size, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
        using var shadow = new SolidBrush(Color.FromArgb(color.A / 2, 24, 16, 40));
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, shadow, x + 1.5f, y + 1.5f);
        g.DrawString(text, font, brush, x, y);
    }

    private static GraphicsPath CreateRoundedRect(RectangleF r, float radius)
    {
        float d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    private static void CopyBitmapToWriteableBitmapPremul(Bitmap bmp, WriteableBitmap target, byte[]? scratch = null)
    {
        int w = bmp.Width, h = bmp.Height;
        var buf = scratch ?? new byte[w * h * 4];
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            if (data.Stride == w * 4)
            {
                Marshal.Copy(data.Scan0, buf, 0, buf.Length);
            }
            else
            {
                for (int y = 0; y < h; y++)
                    Marshal.Copy(data.Scan0 + y * data.Stride, buf, y * w * 4, w * 4);
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        WritePremulBufferToSurface(buf, target);
    }

    private static void WritePremulBufferToSurface(byte[] premulBgra, WriteableBitmap target)
    {
        using var stream = target.PixelBuffer.AsStream();
        stream.Position = 0;
        stream.Write(premulBgra, 0, premulBgra.Length);
        target.Invalidate();
    }
}
