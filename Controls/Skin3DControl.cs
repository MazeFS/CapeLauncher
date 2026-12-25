using Avalonia;
using Avalonia.Controls;
using CapeLandLauncher.Services;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Windows.Input;

namespace CapeLandLauncher.Controls;

public enum SkinAnimationMode
{
    Idle,
    Walk,
    Wave,
    LookAround,
    Inspect
}

public sealed class Skin3DControl : Panel
{
    public static readonly StyledProperty<byte[]?> SkinBytesProperty =
        AvaloniaProperty.Register<Skin3DControl, byte[]?>(nameof(SkinBytes));

    public static readonly StyledProperty<byte[]?> CapeBytesProperty =
        AvaloniaProperty.Register<Skin3DControl, byte[]?>(nameof(CapeBytes));

    public static readonly StyledProperty<ICommand?> ClickCommandProperty =
        AvaloniaProperty.Register<Skin3DControl, ICommand?>(nameof(ClickCommand));

    public static readonly StyledProperty<bool> EnableRareAnimationsProperty =
        AvaloniaProperty.Register<Skin3DControl, bool>(nameof(EnableRareAnimations), true);

    public static readonly StyledProperty<bool> IsRenderingActiveProperty =
        AvaloniaProperty.Register<Skin3DControl, bool>(nameof(IsRenderingActive), true);

    public static readonly StyledProperty<int> InspectTriggerProperty =
        AvaloniaProperty.Register<Skin3DControl, int>(nameof(InspectTrigger));

    public static readonly StyledProperty<bool> TrackMouseProperty =
        AvaloniaProperty.Register<Skin3DControl, bool>(nameof(TrackMouse), true);

    public byte[]? SkinBytes
    {
        get => GetValue(SkinBytesProperty);
        set => SetValue(SkinBytesProperty, value);
    }

    public byte[]? CapeBytes
    {
        get => GetValue(CapeBytesProperty);
        set => SetValue(CapeBytesProperty, value);
    }

    public ICommand? ClickCommand
    {
        get => GetValue(ClickCommandProperty);
        set => SetValue(ClickCommandProperty, value);
    }

    public bool EnableRareAnimations
    {
        get => GetValue(EnableRareAnimationsProperty);
        set => SetValue(EnableRareAnimationsProperty, value);
    }

    public bool IsRenderingActive
    {
        get => GetValue(IsRenderingActiveProperty);
        set => SetValue(IsRenderingActiveProperty, value);
    }

    public int InspectTrigger
    {
        get => GetValue(InspectTriggerProperty);
        set => SetValue(InspectTriggerProperty, value);
    }

    public bool TrackMouse
    {
        get => GetValue(TrackMouseProperty);
        set => SetValue(TrackMouseProperty, value);
    }

    private static readonly SKPaint PaintFront = CreateShadePaint(1.00f);
    private static readonly SKPaint PaintTop = CreateShadePaint(0.95f);
    private static readonly SKPaint PaintSide = CreateShadePaint(0.87f);
    private static readonly SKPaint PaintBack = CreateShadePaint(0.80f);
    private static readonly SKPaint PaintBot = CreateShadePaint(0.74f);
    private static readonly Comparison<ProjectedFace> DepthComparison = static (a, b) => a.Depth.CompareTo(b.Depth);
    private static readonly float[] GlowPositions = { 0f, 0.55f, 1f };
    private static readonly float[] ShadowPositions = { 0f, 0.48f, 1f };
    private static readonly double[] RefreshRatePresets = { 60.0, 75.0, 90.0, 120.0, 144.0, 165.0, 240.0 };

    private readonly Image _viewport;
    private readonly List<ProjectedFace> _faces = new(96);
    private readonly SKPaint _effectPaint = new() { IsAntialias = true };
    private readonly SKColor[] _glowColors = new SKColor[3];
    private readonly SKColor[] _shadowColors = new SKColor[3];

    private TopLevel? _topLevel;
    private SKBitmap? _skinBitmap;
    private SKBitmap? _capeBitmap;
    private bool _hasSecondLayer = true;
    private bool _isLegacy32;
    private bool _isSlimSkin;
    private SKSurface? _skSurface;
    private SKImageInfo _surfaceInfo;
    private WriteableBitmap? _bufA;
    private WriteableBitmap? _bufB;
    private bool _useBufA;
    private bool _isAttached;
    private bool _frameScheduled;

    private SKShader? _cachedShadowShader;
    private float _cachedShadowRadius = -1f;
    private byte _cachedShadowAlpha;

    private float _yaw = 22f;
    private float _pitch = 8f;
    private float _targetYaw = 22f;
    private float _targetPitch = 8f;
    private float _inspectYawOffset;
    private bool _isDragging;

    private bool _hasPrevFrameTime;
    private TimeSpan _prevFrameTime;
    private double _smoothFrameDt = 1.0 / 60.0;
    private double _detectedHz = 60.0;
    private long _frameCounter;
    private bool _hasMovedWhilePressed;
    private Point _pressPos;
    private Point _lastPointerPos;

    private float _mouseNormX;
    private float _mouseNormY;
    private float _smoothGlowX;
    private float _smoothGlowY;
    private double _lastMouseMoveSec = -10.0;

    private readonly Stopwatch _animClock = Stopwatch.StartNew();
    private double _lastFrameTime;
    private double _inspectStartTime;
    private readonly Random _rng = new();

    private SkinAnimationMode _currentMode = SkinAnimationMode.Idle;
    private double _nextModeSwitchTime = 6.5;

    private float _bobY;
    private float _bodyYaw, _bodyPitch;
    private float _headYaw, _headPitch;
    private float _leftArmX, _leftArmZ, _rightArmX, _rightArmZ;
    private float _leftLegX, _rightLegX;
    private float _capeX = -0.15f;

    public Skin3DControl()
    {
        Background = Brushes.Transparent;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Hand);

        _viewport = new Image
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        RenderOptions.SetBitmapInterpolationMode(_viewport, BitmapInterpolationMode.None);
        Children.Add(_viewport);
    }

    public void TriggerInspect()
    {
        double now = _animClock.Elapsed.TotalSeconds;
        _currentMode = SkinAnimationMode.Inspect;
        _inspectStartTime = now;
        _inspectYawOffset = 0f;
        _nextModeSwitchTime = now + 9.0;
        ScheduleNextFrame();
    }

    private static SKPaint CreateShadePaint(float brightness)
    {
        var filter = SKColorFilter.CreateColorMatrix(new[]
        {
            brightness, 0, 0, 0, 0,
            0, brightness, 0, 0, 0,
            0, 0, brightness, 0, 0,
            0, 0, 0, 1, 0
        });
        return new SKPaint { IsAntialias = false, ColorFilter = filter };
    }


    private static SKBitmap? DecodeBytes(byte[]? bytes)
    {
        if (bytes == null || bytes.Length < 24) return null;
        try { return SKBitmap.Decode(bytes); }
        catch { return null; }
    }

    private static SKBitmap LoadDefaultSkinBitmap()
    {
        try
        {
            var uri = new Uri("avares://CapeLandLauncher/Assets/steve.png");
            if (AssetLoader.Exists(uri))
            {
                using var stream = AssetLoader.Open(uri);
                var decoded = SKBitmap.Decode(stream);
                if (decoded != null) return decoded;
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "Skin3DControl:LoadDefaultSkinBitmap");
        }

        return new SKBitmap(64, 64, SKColorType.Bgra8888, SKAlphaType.Premul);
    }

    private void UpdateSkinBitmap(byte[]? bytes)
    {
        var old = _skinBitmap;
        var next = DecodeBytes(bytes) ?? LoadDefaultSkinBitmap();
        _skinBitmap = next;
        _hasSecondLayer = next.Height >= next.Width;
        _isLegacy32 = next.Height * 2 == next.Width;
        _isSlimSkin = IsSlimSkin(next);
        old?.Dispose();
    }

    private void UpdateCapeBitmap(byte[]? bytes)
    {
        var old = _capeBitmap;
        _capeBitmap = DecodeBytes(bytes);
        old?.Dispose();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;

        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel != null)
        {
            _topLevel.PointerMoved += OnTopLevelPointerMoved;
            _topLevel.PointerExited += OnTopLevelPointerExited;
            if (_topLevel is Window win)
                win.PropertyChanged += OnHostWindowPropertyChanged;
        }

        UpdateSkinBitmap(SkinBytes);
        UpdateCapeBitmap(CapeBytes);
        _lastFrameTime = _animClock.Elapsed.TotalSeconds;
        _hasPrevFrameTime = false;
        _frameCounter = 0;
        RenderFrame();
        ScheduleNextFrame();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _isAttached = false;
        _frameScheduled = false;

        if (_topLevel != null)
        {
            _topLevel.PointerMoved -= OnTopLevelPointerMoved;
            _topLevel.PointerExited -= OnTopLevelPointerExited;
            if (_topLevel is Window win)
                win.PropertyChanged -= OnHostWindowPropertyChanged;
            _topLevel = null;
        }

        _viewport.Source = null;

        _cachedShadowShader?.Dispose();
        _cachedShadowShader = null;
        _cachedShadowRadius = -1f;

        _skSurface?.Dispose();
        _skSurface = null;
        _bufA?.Dispose();
        _bufB?.Dispose();
        _bufA = null;
        _bufB = null;

        _skinBitmap?.Dispose();
        _skinBitmap = null;
        _capeBitmap?.Dispose();
        _capeBitmap = null;
    }

    private void OnHostWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty &&
            sender is Window win &&
            win.WindowState != WindowState.Minimized &&
            IsRenderingActive &&
            IsVisible)
        {
            _lastFrameTime = _animClock.Elapsed.TotalSeconds;
            ScheduleNextFrame();
        }
    }

    private void OnTopLevelPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!TrackMouse || !_isAttached || !IsRenderingActive || Bounds.Width < 16 || Bounds.Height < 16)
            return;

        Point pos = e.GetPosition(this);
        double headCenterX = Bounds.Width * 0.5;
        double headCenterY = Bounds.Height * 0.30;

        double normX = Math.Clamp((pos.X - headCenterX) / Math.Max(180.0, Bounds.Width * 0.85), -1.0, 1.0);
        double normY = Math.Clamp((pos.Y - headCenterY) / Math.Max(160.0, Bounds.Height * 0.75), -1.0, 1.0);

        _mouseNormX = (float)normX;
        _mouseNormY = (float)normY;
        _lastMouseMoveSec = _animClock.Elapsed.TotalSeconds;
    }

    private void OnTopLevelPointerExited(object? sender, PointerEventArgs e)
    {
        _lastMouseMoveSec = -10.0;
        _mouseNormX = 0f;
        _mouseNormY = 0f;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == SkinBytesProperty)
        {
            if (_isAttached)
            {
                UpdateSkinBitmap(SkinBytes);
                RenderFrame();
            }
        }
        else if (change.Property == CapeBytesProperty)
        {
            if (_isAttached)
            {
                UpdateCapeBitmap(CapeBytes);
                RenderFrame();
            }
        }
        else if (change.Property == InspectTriggerProperty && change.GetNewValue<int>() > 0)
        {
            TriggerInspect();
        }
        else if (change.Property == IsRenderingActiveProperty && IsRenderingActive)
        {
            _lastFrameTime = _animClock.Elapsed.TotalSeconds;
            RenderFrame();
            ScheduleNextFrame();
        }
        else if ((change.Property == BoundsProperty || change.Property == IsVisibleProperty) && IsVisible)
        {
            RenderFrame();
            if (IsRenderingActive) ScheduleNextFrame();
        }
    }

    private void ScheduleNextFrame()
    {
        if (!_isAttached || _frameScheduled || !IsRenderingActive || !IsVisible) return;
        if (_topLevel is Window win && win.WindowState == WindowState.Minimized) return;

        var topLevel = _topLevel ?? TopLevel.GetTopLevel(this);
        if (topLevel == null) return;

        _frameScheduled = true;
        topLevel.RequestAnimationFrame(OnAnimationFrame);
    }

    private void OnAnimationFrame(TimeSpan frameTime)
    {
        _frameScheduled = false;
        if (!_isAttached || !IsRenderingActive || !IsVisible) return;
        if (_topLevel is Window win && win.WindowState == WindowState.Minimized) return;

        if (_hasPrevFrameTime)
        {
            double frameDt = (frameTime - _prevFrameTime).TotalSeconds;
            if (frameDt > 0.0005 && frameDt < 0.1)
            {
                _smoothFrameDt += (frameDt - _smoothFrameDt) * 0.12;
                _detectedHz = SnapRefreshRate(1.0 / _smoothFrameDt);
            }
        }
        _prevFrameTime = frameTime;
        _hasPrevFrameTime = true;
        _frameCounter++;

        double now = _animClock.Elapsed.TotalSeconds;
        bool isHighActivity =
            _isDragging ||
            MathF.Abs(_targetYaw - _yaw) > 0.05f ||
            _currentMode != SkinAnimationMode.Idle ||
            (TrackMouse && (now - _lastMouseMoveSec) < 1.5);

        int frameSkip = isHighActivity ? 1 : Math.Max(2, (int)Math.Round(_detectedHz / 60.0));
        if (frameSkip <= 1 || _frameCounter % frameSkip == 0)
            RenderFrame();

        ScheduleNextFrame();
    }

    private static double SnapRefreshRate(double hz)
    {
        double best = RefreshRatePresets[0];
        double bestDelta = double.MaxValue;
        for (int i = 0; i < RefreshRatePresets.Length; i++)
        {
            double delta = Math.Abs(hz - RefreshRatePresets[i]);
            if (delta < bestDelta)
            {
                bestDelta = delta;
                best = RefreshRatePresets[i];
            }
        }
        return best;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _isDragging = true;
        _hasMovedWhilePressed = false;
        if (_currentMode == SkinAnimationMode.Inspect)
        {
            _currentMode = SkinAnimationMode.Idle;
            _inspectYawOffset = 0f;
        }
        _targetYaw = _yaw;
        _targetPitch = _pitch;
        _pressPos = e.GetPosition(this);
        _lastPointerPos = _pressPos;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_isDragging) return;

        var pos = e.GetPosition(this);
        if (Point.Distance(_pressPos, pos) >= 5.0)
            _hasMovedWhilePressed = true;

        var delta = pos - _lastPointerPos;
        _lastPointerPos = pos;

        _targetYaw -= (float)delta.X * 0.75f;
        _targetPitch = Math.Clamp(_targetPitch - (float)delta.Y * 0.55f, -45f, 45f);
        ScheduleNextFrame();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_isDragging && !_hasMovedWhilePressed && ClickCommand?.CanExecute(null) == true)
            ClickCommand.Execute(null);

        _isDragging = false;
        e.Pointer.Capture(null);
    }

    private void UpdateAnimations(double nowSec)
    {
        float dt = (float)Math.Clamp(nowSec - _lastFrameTime, 0.001, 0.1);
        _lastFrameTime = nowSec;
        float t = (float)nowSec;

        if (_currentMode == SkinAnimationMode.Inspect)
        {
            double elapsed = nowSec - _inspectStartTime;
            if (elapsed >= 2.2)
            {
                _currentMode = SkinAnimationMode.Idle;
                _inspectYawOffset = 0f;
            }
        }
        else if (EnableRareAnimations && nowSec >= _nextModeSwitchTime)
        {
            if (_currentMode != SkinAnimationMode.Idle)
            {
                _currentMode = SkinAnimationMode.Idle;
                _nextModeSwitchTime = nowSec + 7.0 + _rng.NextDouble() * 4.5;
            }
            else
            {
                int roll = _rng.Next(100);
                _currentMode = roll switch
                {
                    < 40 => SkinAnimationMode.Walk,
                    < 75 => SkinAnimationMode.LookAround,
                    _ => SkinAnimationMode.Wave
                };
                _nextModeSwitchTime = nowSec + (_currentMode == SkinAnimationMode.Wave ? 3.2 : 4.8);
            }
        }

        float breath = MathF.Sin(t * 2.0f);
        float targetBobY = breath * 0.14f;
        float targetBodyYaw = MathF.Sin(t * 0.65f) * 0.03f;
        float targetBodyPitch = breath * 0.015f;
        float targetHeadYaw = MathF.Sin(t * 0.85f) * 0.07f;
        float targetHeadPitch = MathF.Sin(t * 1.15f) * 0.035f + breath * 0.02f;
        float targetLeftArmX = MathF.Sin(t * 1.7f) * 0.06f;
        float targetLeftArmZ = -0.06f - breath * 0.018f;
        float targetRightArmX = -MathF.Sin(t * 1.7f) * 0.06f;
        float targetRightArmZ = 0.06f + breath * 0.018f;
        float targetLeftLegX = 0f;
        float targetRightLegX = 0f;
        float targetCapeX = -0.16f - MathF.Sin(t * 1.85f) * 0.055f;
        _inspectYawOffset = 0f;

        switch (_currentMode)
        {
            case SkinAnimationMode.Walk:
                float phase = t * 4.8f;
                float swing = MathF.Sin(phase) * 0.58f;
                targetBobY = -MathF.Abs(MathF.Cos(phase)) * 0.42f;
                targetBodyYaw = MathF.Sin(phase) * 0.075f;
                targetBodyPitch = -0.05f;
                targetLeftArmX = swing;
                targetRightArmX = -swing;
                targetLeftLegX = -swing * 0.88f;
                targetRightLegX = swing * 0.88f;
                targetHeadPitch = MathF.Sin(phase * 2f) * 0.045f + 0.04f;
                targetCapeX = -0.38f - MathF.Abs(MathF.Sin(phase)) * 0.16f;
                break;

            case SkinAnimationMode.LookAround:
                float lookWave = MathF.Sin(t * 1.55f);
                targetHeadYaw = lookWave * 0.45f;
                targetHeadPitch = MathF.Cos(t * 1.1f) * 0.12f;
                targetBodyYaw = lookWave * 0.14f;
                break;

            case SkinAnimationMode.Wave:
                targetBodyYaw = -0.08f;
                targetBodyPitch = 0.03f;
                targetHeadYaw = -0.16f;
                targetHeadPitch = -0.05f;
                targetRightArmX = 2.42f;
                targetRightArmZ = 0.30f + MathF.Sin(t * 7.8f) * 0.28f;
                targetLeftArmZ = -0.10f;
                break;

            case SkinAnimationMode.Inspect:
                float p = Math.Clamp((float)((nowSec - _inspectStartTime) / 2.2), 0f, 1f);
                float spinEase = p < 0.5f
                    ? 4f * p * p * p
                    : 1f - MathF.Pow(-2f * p + 2f, 3f) / 2f;
                _inspectYawOffset = 360f * spinEase;

                float pose = MathF.Sin(p * MathF.PI);
                targetBobY = 0.18f * pose;
                targetBodyPitch = -0.04f * pose;
                targetHeadYaw = MathF.Sin(p * MathF.PI * 2f) * 0.32f;
                targetHeadPitch = 0.16f * pose;
                targetRightArmX = 0.72f * pose;
                targetRightArmZ = 0.28f * pose + 0.06f;
                targetLeftArmX = -0.22f * pose;
                targetLeftArmZ = -0.18f * pose - 0.06f;
                targetCapeX = -0.16f - 0.28f * pose;
                break;
        }

        bool mouseActive = TrackMouse && !_isDragging && (nowSec - _lastMouseMoveSec) < 3.5;
        if (mouseActive && _currentMode is SkinAnimationMode.Idle or SkinAnimationMode.Walk)
        {
            float yawRad = _yaw * (MathF.PI / 180f);
            float facingFactor = MathF.Cos(yawRad);
            if (facingFactor > -0.20f)
            {
                float weight = Math.Clamp((facingFactor + 0.20f) / 0.55f, 0f, 1f);
                targetHeadYaw = _mouseNormX * 0.46f * weight;
                targetHeadPitch = -_mouseNormY * 0.30f * weight;
                if (_currentMode == SkinAnimationMode.Idle)
                {
                    targetBodyYaw = _mouseNormX * 0.11f * weight;
                    targetBodyPitch = -_mouseNormY * 0.05f * weight;
                }
            }
        }

        float smooth = 1f - MathF.Exp(-8.5f * dt);
        _bobY += (targetBobY - _bobY) * smooth;
        _bodyYaw += (targetBodyYaw - _bodyYaw) * smooth;
        _bodyPitch += (targetBodyPitch - _bodyPitch) * smooth;
        _headYaw += (targetHeadYaw - _headYaw) * smooth;
        _headPitch += (targetHeadPitch - _headPitch) * smooth;
        _leftArmX += (targetLeftArmX - _leftArmX) * smooth;
        _leftArmZ += (targetLeftArmZ - _leftArmZ) * smooth;
        _rightArmX += (targetRightArmX - _rightArmX) * smooth;
        _rightArmZ += (targetRightArmZ - _rightArmZ) * smooth;
        _leftLegX += (targetLeftLegX - _leftLegX) * smooth;
        _rightLegX += (targetRightLegX - _rightLegX) * smooth;
        _capeX += (targetCapeX - _capeX) * smooth;

        float glowTargetX = mouseActive ? _mouseNormX : MathF.Sin(t * 0.4f) * 0.2f;
        float glowTargetY = mouseActive ? _mouseNormY : MathF.Cos(t * 0.35f) * 0.15f;
        float glowSmooth = 1f - MathF.Exp(-3.5f * dt);
        _smoothGlowX += (glowTargetX - _smoothGlowX) * glowSmooth;
        _smoothGlowY += (glowTargetY - _smoothGlowY) * glowSmooth;

        float rotSmooth = 1f - MathF.Exp((_isDragging ? -26f : -14f) * dt);
        _yaw += (_targetYaw - _yaw) * rotSmooth;
        _pitch += (_targetPitch - _pitch) * rotSmooth;
    }

    private void RenderFrame()
    {
        if (!_isAttached || !IsVisible || Bounds.Width < 16 || Bounds.Height < 16)
            return;

        double maxSide = Math.Max(Bounds.Width, Bounds.Height);
        double ratio = Math.Min(2.0, 660.0 / maxSide);
        int pxW = Math.Max(64, (int)Math.Round(Bounds.Width * ratio));
        int pxH = Math.Max(64, (int)Math.Round(Bounds.Height * ratio));

        if (_skSurface == null || _surfaceInfo.Width != pxW || _surfaceInfo.Height != pxH)
        {
            _viewport.Source = null;
            _skSurface?.Dispose();
            _bufA?.Dispose();
            _bufB?.Dispose();

            _surfaceInfo = new SKImageInfo(pxW, pxH, SKColorType.Bgra8888, SKAlphaType.Premul);
            _skSurface = SKSurface.Create(_surfaceInfo);

            var size = new PixelSize(pxW, pxH);
            var dpi = new Avalonia.Vector(96, 96);
            _bufA = new WriteableBitmap(size, dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);
            _bufB = new WriteableBitmap(size, dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);
        }

        if (_skSurface == null || _bufA == null || _bufB == null) return;

        if (_skinBitmap == null)
            UpdateSkinBitmap(SkinBytes);

        double nowSec = _animClock.Elapsed.TotalSeconds;
        UpdateAnimations(nowSec);

        var canvas = _skSurface.Canvas;
        canvas.Clear(SKColors.Transparent);

        float scale = MathF.Min(pxW / 24f, pxH / 38f);
        if (scale > 0.1f)
        {
            DrawDynamicBackdropGlow(canvas, pxW, pxH, (float)nowSec);
            DrawGroundShadow(canvas, pxW, pxH, scale);
        }

        bool inertiaActive = MathF.Abs(_targetYaw - _yaw) > 0.05f;
        float autoYaw = (_isDragging || inertiaActive)
            ? _yaw
            : _yaw + _inspectYawOffset + MathF.Sin((float)nowSec * 0.55f) * 6f;

        DrawCharacter(canvas, pxW, pxH, _skinBitmap!, _capeBitmap, autoYaw, _pitch);

        var target = _useBufA ? _bufA : _bufB;
        _useBufA = !_useBufA;

        using (var fb = target.Lock())
        {
            _skSurface.ReadPixels(_surfaceInfo, fb.Address, fb.RowBytes, 0, 0);
        }

        _viewport.Source = target;
    }

    private void DrawDynamicBackdropGlow(SKCanvas canvas, int pxW, int pxH, float t)
    {
        float gx = pxW * 0.5f + _smoothGlowX * (pxW * 0.06f);
        float gy = pxH * 0.45f + _smoothGlowY * (pxH * 0.04f) + _bobY * 2.5f;
        float radius = MathF.Min(pxW, pxH) * 0.46f;
        float pulse = 1.0f + 0.14f * MathF.Sin(t * 1.4f);

        byte centerAlpha = (byte)Math.Clamp(MathF.Round(22f * pulse), 12, 30);
        byte midAlpha = (byte)Math.Clamp(MathF.Round(8f * pulse), 4, 14);

        _glowColors[0] = new SKColor(195, 210, 245, centerAlpha);
        _glowColors[1] = new SKColor(140, 160, 215, midAlpha);
        _glowColors[2] = SKColors.Transparent;

        using var shader = SKShader.CreateRadialGradient(
            new SKPoint(gx, gy),
            radius,
            _glowColors,
            GlowPositions,
            SKShaderTileMode.Clamp);

        _effectPaint.Shader = shader;
        canvas.DrawCircle(gx, gy, radius, _effectPaint);
        _effectPaint.Shader = null;
    }

    private void DrawGroundShadow(SKCanvas canvas, int pxW, int pxH, float scale)
    {
        float footX = pxW * 0.5f;
        float footY = pxH * 0.51f + 16.5f * scale;
        float lift = Math.Max(0f, -_bobY);
        float shrink = Math.Clamp(1.0f - lift * 0.12f, 0.78f, 1.05f);
        float radiusX = MathF.Round(7.4f * scale * shrink * 10f) * 0.1f;
        byte shadowAlpha = (byte)Math.Clamp(MathF.Round(92f * shrink), 40, 105);

        if (_cachedShadowShader == null || MathF.Abs(_cachedShadowRadius - radiusX) > 0.05f || _cachedShadowAlpha != shadowAlpha)
        {
            _cachedShadowShader?.Dispose();
            _shadowColors[0] = new SKColor(0, 0, 0, shadowAlpha);
            _shadowColors[1] = new SKColor(0, 0, 0, (byte)(shadowAlpha / 2));
            _shadowColors[2] = SKColors.Transparent;
            _cachedShadowShader = SKShader.CreateRadialGradient(
                SKPoint.Empty,
                MathF.Max(1f, radiusX),
                _shadowColors,
                ShadowPositions,
                SKShaderTileMode.Clamp);
            _cachedShadowRadius = radiusX;
            _cachedShadowAlpha = shadowAlpha;
        }

        canvas.Save();
        canvas.Translate(footX, footY);
        canvas.Scale(1.0f, 0.32f);

        _effectPaint.Shader = _cachedShadowShader;
        canvas.DrawCircle(0, 0, radiusX, _effectPaint);
        _effectPaint.Shader = null;
        canvas.Restore();
    }

    private static bool IsSlimSkin(SKBitmap skin)
    {
        if (skin.Height < skin.Width || skin.Width < 64) return false;
        int s = Math.Max(1, skin.Width / 64);
        if (skin.GetPixel(44 * s, 20 * s).Alpha == 0) return false;

        for (int y = 20; y < 32; y++)
        {
            if (skin.GetPixel(54 * s, y * s).Alpha != 0) return false;
            if (skin.GetPixel(55 * s, y * s).Alpha != 0) return false;
        }
        return true;
    }

    private void DrawCharacter(SKCanvas canvas, int pxW, int pxH, SKBitmap skin, SKBitmap? cape, float yawDeg, float pitchDeg)
    {
        float scale = MathF.Min(pxW / 24f, pxH / 38f);
        if (scale <= 0.1f) return;

        float cx = pxW * 0.5f;
        float cy = pxH * 0.51f + _bobY * scale;

        float yaw = yawDeg * (MathF.PI / 180f);
        float pitch = pitchDeg * (MathF.PI / 180f);
        var viewRot = Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateRotationX(pitch);
        var upperBodyRot = Matrix4x4.CreateRotationY(_bodyYaw) * Matrix4x4.CreateRotationX(_bodyPitch) * viewRot;

        float uvScale = Math.Max(1f, skin.Width / 64f);
        _faces.Clear();

        bool hasSecondLayer = _hasSecondLayer;
        bool isLegacy32 = _isLegacy32;
        bool isSlim = _isSlimSkin;
        float armW = isSlim ? 3f : 4f;
        float armPivotX = isSlim ? 5.50f : 6.00f;

        var headPivot = new Vector3(0, -8, 0);
        var headRot = Matrix4x4.CreateRotationY(_headYaw) * Matrix4x4.CreateRotationX(_headPitch);
        AddBoxFaces(_faces, skin, uvScale, new Vector3(0, -4, 0), new Vector3(8, 8, 8), 0f,
            headPivot, headRot, upperBodyRot, cx, cy, scale, HeadUv(false), 0f);
        if (hasSecondLayer)
            AddBoxFaces(_faces, skin, uvScale, new Vector3(0, -4, 0), new Vector3(8, 8, 8), 0.36f,
                headPivot, headRot, upperBodyRot, cx, cy, scale, HeadUv(true), 0.05f);

        var torsoPivot = new Vector3(0, -2, 0);
        AddBoxFaces(_faces, skin, uvScale, new Vector3(0, 0, 0), new Vector3(8, 12, 4), 0f,
            torsoPivot, Matrix4x4.Identity, upperBodyRot, cx, cy, scale, TorsoUv(false), 0f);
        if (hasSecondLayer)
            AddBoxFaces(_faces, skin, uvScale, new Vector3(0, 0, 0), new Vector3(8, 12, 4), 0.24f,
                torsoPivot, Matrix4x4.Identity, upperBodyRot, cx, cy, scale, TorsoUv(true), 0.05f);

        var rArmPivot = new Vector3(-armPivotX, -6, 0);
        var rArmRot = Matrix4x4.CreateRotationZ(_rightArmZ) * Matrix4x4.CreateRotationX(_rightArmX);
        var rArmBaseUv = isSlim ? RightArmSlimUv(false) : RightArmUv(false);
        AddBoxFaces(_faces, skin, uvScale, new Vector3(0, 4, 0), new Vector3(armW, 12, 4), 0f,
            rArmPivot, rArmRot, upperBodyRot, cx, cy, scale, rArmBaseUv, 0f);
        if (hasSecondLayer)
        {
            var rArmOverUv = isSlim ? RightArmSlimUv(true) : RightArmUv(true);
            AddBoxFaces(_faces, skin, uvScale, new Vector3(0, 4, 0), new Vector3(armW, 12, 4), 0.24f,
                rArmPivot, rArmRot, upperBodyRot, cx, cy, scale, rArmOverUv, 0.05f);
        }

        var lArmPivot = new Vector3(armPivotX, -6, 0);
        var lArmRot = Matrix4x4.CreateRotationZ(_leftArmZ) * Matrix4x4.CreateRotationX(_leftArmX);
        var lArmBaseUv = isLegacy32 ? RightArmUv(false) : (isSlim ? LeftArmSlimUv(false) : LeftArmUv(false));
        AddBoxFaces(_faces, skin, uvScale, new Vector3(0, 4, 0), new Vector3(armW, 12, 4), 0f,
            lArmPivot, lArmRot, upperBodyRot, cx, cy, scale, lArmBaseUv, 0f);
        if (hasSecondLayer)
        {
            var lArmOverUv = isSlim ? LeftArmSlimUv(true) : LeftArmUv(true);
            AddBoxFaces(_faces, skin, uvScale, new Vector3(0, 4, 0), new Vector3(armW, 12, 4), 0.24f,
                lArmPivot, lArmRot, upperBodyRot, cx, cy, scale, lArmOverUv, 0.05f);
        }

        var rLegPivot = new Vector3(-2.00f, 4, 0);
        var rLegRot = Matrix4x4.CreateRotationX(_rightLegX);
        AddBoxFaces(_faces, skin, uvScale, new Vector3(0, 6, 0), new Vector3(4, 12, 4), 0f,
            rLegPivot, rLegRot, viewRot, cx, cy, scale, RightLegUv(false), 0f);
        if (hasSecondLayer)
            AddBoxFaces(_faces, skin, uvScale, new Vector3(0, 6, 0), new Vector3(4, 12, 4), 0.24f,
                rLegPivot, rLegRot, viewRot, cx, cy, scale, RightLegUv(true), 0.05f);

        var lLegPivot = new Vector3(2.00f, 4, 0);
        var lLegRot = Matrix4x4.CreateRotationX(_leftLegX);
        AddBoxFaces(_faces, skin, uvScale, new Vector3(0, 6, 0), new Vector3(4, 12, 4), 0f,
            lLegPivot, lLegRot, viewRot, cx, cy, scale, isLegacy32 ? RightLegUv(false) : LeftLegUv(false), 0f);
        if (hasSecondLayer)
            AddBoxFaces(_faces, skin, uvScale, new Vector3(0, 6, 0), new Vector3(4, 12, 4), 0.24f,
                lLegPivot, lLegRot, viewRot, cx, cy, scale, LeftLegUv(true), 0.05f);

        if (cape != null)
        {
            float capeUvScale = Math.Max(1f, cape.Width / 64f);
            var capePivot = new Vector3(0, -8, -2.5f);
            var capeRot = Matrix4x4.CreateRotationX(_capeX);
            AddBoxFaces(_faces, cape, capeUvScale, new Vector3(0, 8, -0.5f), new Vector3(10, 16, 1), 0f,
                capePivot, capeRot, upperBodyRot, cx, cy, scale, CapeUv(), -0.15f);
        }

        _faces.Sort(DepthComparison);

        foreach (var face in _faces)
        {
            canvas.Save();
            var m = face.Matrix;
            canvas.Concat(ref m);
            canvas.DrawBitmap(face.Texture, face.SrcRect, face.DestRect, face.Paint);
            canvas.Restore();
        }
    }

    private readonly record struct ProjectedFace(SKBitmap Texture, SKRect SrcRect, SKRect DestRect, SKMatrix Matrix, float Depth, SKPaint Paint);
    private readonly record struct BoxUvs(SKRect Front, SKRect Back, SKRect Left, SKRect Right, SKRect Top, SKRect Bottom);

    private static Vector3 TransformVertex(
        Vector3 v,
        Vector3 localCenter,
        Matrix4x4 localRot,
        Vector3 pivot,
        Matrix4x4 viewRot)
    {
        var p = Vector3.Transform(v + localCenter, localRot) + pivot;
        return Vector3.Transform(p, viewRot);
    }

    private static void AddBoxFaces(
        List<ProjectedFace> output, SKBitmap texture, float uvScale,
        Vector3 localCenter, Vector3 size, float inflate,
        Vector3 pivot, Matrix4x4 localRot, Matrix4x4 viewRot,
        float cx, float cy, float scale, BoxUvs uvs, float depthBias)
    {
        float hx = size.X * 0.5f + inflate;
        float hy = size.Y * 0.5f + inflate;
        float hz = size.Z * 0.5f + inflate;

        var p000 = TransformVertex(new Vector3(-hx, -hy, -hz), localCenter, localRot, pivot, viewRot);
        var p100 = TransformVertex(new Vector3(hx, -hy, -hz), localCenter, localRot, pivot, viewRot);
        var p010 = TransformVertex(new Vector3(-hx, hy, -hz), localCenter, localRot, pivot, viewRot);
        var p110 = TransformVertex(new Vector3(hx, hy, -hz), localCenter, localRot, pivot, viewRot);
        var p001 = TransformVertex(new Vector3(-hx, -hy, hz), localCenter, localRot, pivot, viewRot);
        var p101 = TransformVertex(new Vector3(hx, -hy, hz), localCenter, localRot, pivot, viewRot);
        var p011 = TransformVertex(new Vector3(-hx, hy, hz), localCenter, localRot, pivot, viewRot);
        var p111 = TransformVertex(new Vector3(hx, hy, hz), localCenter, localRot, pivot, viewRot);

        TryAddQuad(output, texture, uvScale, uvs.Front, p001, p101, p011, p111, cx, cy, scale, depthBias, PaintFront);
        TryAddQuad(output, texture, uvScale, uvs.Back, p100, p000, p110, p010, cx, cy, scale, depthBias, PaintBack);
        TryAddQuad(output, texture, uvScale, uvs.Right, p000, p001, p010, p011, cx, cy, scale, depthBias, PaintSide);
        TryAddQuad(output, texture, uvScale, uvs.Left, p101, p100, p111, p110, cx, cy, scale, depthBias, PaintSide);
        TryAddQuad(output, texture, uvScale, uvs.Top, p000, p100, p001, p101, cx, cy, scale, depthBias, PaintTop);
        TryAddQuad(output, texture, uvScale, uvs.Bottom, p011, p111, p010, p110, cx, cy, scale, depthBias, PaintBot);
    }

    private static void TryAddQuad(
        List<ProjectedFace> output, SKBitmap texture, float uvScale, SKRect baseUv,
        Vector3 tl, Vector3 tr, Vector3 bl, Vector3 br,
        float cx, float cy, float scale, float depthBias, SKPaint paint)
    {
        float x0 = cx + tl.X * scale, y0 = cy + tl.Y * scale;
        float x1 = cx + tr.X * scale, y1 = cy + tr.Y * scale;
        float x2 = cx + bl.X * scale, y2 = cy + bl.Y * scale;

        float cross = (x1 - x0) * (y2 - y0) - (y1 - y0) * (x2 - x0);
        if (cross <= 0.01f) return;

        float w = baseUv.Width;
        float h = baseUv.Height;

        var matrix = new SKMatrix(
            (x1 - x0) / w, (x2 - x0) / h, x0,
            (y1 - y0) / w, (y2 - y0) / h, y0,
            0f, 0f, 1f
        );

        var srcRect = new SKRect(baseUv.Left * uvScale, baseUv.Top * uvScale, baseUv.Right * uvScale, baseUv.Bottom * uvScale);
        var destRect = new SKRect(-0.03f, -0.03f, w + 0.03f, h + 0.03f);

        float avgDepth = (tl.Z + tr.Z + bl.Z + br.Z) * 0.25f + depthBias;
        output.Add(new ProjectedFace(texture, srcRect, destRect, matrix, avgDepth, paint));
    }

    private static SKRect R(float x, float y, float w, float h) => new(x, y, x + w, y + h);
    private static BoxUvs HeadUv(bool o) { float ox = o ? 32 : 0; return new(R(8 + ox, 8, 8, 8), R(24 + ox, 8, 8, 8), R(16 + ox, 8, 8, 8), R(0 + ox, 8, 8, 8), R(8 + ox, 0, 8, 8), R(16 + ox, 0, 8, 8)); }
    private static BoxUvs TorsoUv(bool o) { float oy = o ? 16 : 0; return new(R(20, 20 + oy, 8, 12), R(32, 20 + oy, 8, 12), R(28, 20 + oy, 4, 12), R(16, 20 + oy, 4, 12), R(20, 16 + oy, 8, 4), R(28, 16 + oy, 8, 4)); }
    private static BoxUvs RightArmUv(bool o) { float oy = o ? 16 : 0; return new(R(44, 20 + oy, 4, 12), R(52, 20 + oy, 4, 12), R(48, 20 + oy, 4, 12), R(40, 20 + oy, 4, 12), R(44, 16 + oy, 4, 4), R(48, 16 + oy, 4, 4)); }
    private static BoxUvs LeftArmUv(bool o) { float ox = o ? 16 : 0; return new(R(36 + ox, 52, 4, 12), R(44 + ox, 52, 4, 12), R(40 + ox, 52, 4, 12), R(32 + ox, 52, 4, 12), R(36 + ox, 48, 4, 4), R(40 + ox, 48, 4, 4)); }
    private static BoxUvs RightArmSlimUv(bool o) { float oy = o ? 16 : 0; return new(R(44, 20 + oy, 3, 12), R(51, 20 + oy, 3, 12), R(47, 20 + oy, 4, 12), R(40, 20 + oy, 4, 12), R(44, 16 + oy, 3, 4), R(47, 16 + oy, 3, 4)); }
    private static BoxUvs LeftArmSlimUv(bool o) { float ox = o ? 16 : 0; return new(R(36 + ox, 52, 3, 12), R(43 + ox, 52, 3, 12), R(39 + ox, 52, 4, 12), R(32 + ox, 52, 4, 12), R(36 + ox, 48, 3, 4), R(39 + ox, 48, 3, 4)); }
    private static BoxUvs RightLegUv(bool o) { float oy = o ? 16 : 0; return new(R(4, 20 + oy, 4, 12), R(12, 20 + oy, 4, 12), R(8, 20 + oy, 4, 12), R(0, 20 + oy, 4, 12), R(4, 16 + oy, 4, 4), R(8, 16 + oy, 4, 4)); }
    private static BoxUvs LeftLegUv(bool o) { float ox = o ? -16 : 0; return new(R(20 + ox, 52, 4, 12), R(28 + ox, 52, 4, 12), R(24 + ox, 52, 4, 12), R(16 + ox, 52, 4, 12), R(20 + ox, 48, 4, 4), R(24 + ox, 48, 4, 4)); }
    private static BoxUvs CapeUv() => new(R(12, 1, 10, 16), R(1, 1, 10, 16), R(0, 1, 1, 16), R(11, 1, 1, 16), R(1, 0, 10, 1), R(11, 0, 10, 1));
}