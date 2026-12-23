#nullable enable
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Styling;
using SkiaSharp;
using System;
using System.Diagnostics;

namespace CapeLandLauncher.Controls;

public sealed class LiquidTabPill : Control
{
    public static readonly StyledProperty<double> TargetOffsetXProperty =
        AvaloniaProperty.Register<LiquidTabPill, double>(nameof(TargetOffsetX));

    public static readonly StyledProperty<double> PillWidthProperty =
        AvaloniaProperty.Register<LiquidTabPill, double>(nameof(PillWidth), 104.0);

    public static readonly StyledProperty<double> CornerRadiusProperty =
        AvaloniaProperty.Register<LiquidTabPill, double>(nameof(CornerRadius), 10.0);

    public double TargetOffsetX
    {
        get => GetValue(TargetOffsetXProperty);
        set => SetValue(TargetOffsetXProperty, value);
    }

    public double PillWidth
    {
        get => GetValue(PillWidthProperty);
        set => SetValue(PillWidthProperty, value);
    }

    public double CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    private const string SkslSource = """
        uniform float2 u_origin;
        uniform float2 u_size;
        uniform float u_radius;
        uniform float u_stretch;
        uniform float u_dark;

        float sdRoundBox(float2 p, float2 b, float r) {
            float2 q = abs(p) - b + r;
            return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
        }

        half4 main(float2 fragCoord) {
            float2 local = fragCoord - u_origin;
            float2 halfSize = u_size * 0.5;
            float2 p = local - halfSize;
            float r = min(u_radius, min(halfSize.x, halfSize.y));
            float d = sdRoundBox(p, halfSize, r);
            if (d > 0.0) return half4(0.0);

            float2 uv = clamp(local / max(u_size, float2(1.0)), 0.0, 1.0);
            float rim = smoothstep(-2.2, -0.15, d);
            float topSpecular = smoothstep(0.48, 0.0, uv.y) * smoothstep(-6.0, -0.4, d);
            float flow = clamp(u_stretch / 48.0, 0.0, 1.0);
            float sheenWave = exp(-pow((uv.x - 0.5) * 2.1, 2.0)) * flow;

            if (u_dark > 0.5) {
                float body = mix(0.16, 0.30, 1.0 - uv.y);
                float alpha = body + topSpecular * 0.28 + rim * 0.36 + sheenWave * 0.24;
                half3 col = mix(half3(0.86, 0.91, 1.0), half3(1.0), half(topSpecular + rim * 0.65 + sheenWave));
                return half4(col * half(alpha), half(clamp(alpha, 0.0, 0.95)));
            } else {
                float body = mix(0.90, 0.99, 1.0 - uv.y);
                float alpha = body + rim * 0.08 + sheenWave * 0.05;
                return half4(half3(1.0) * half(clamp(alpha, 0.0, 1.0)), half(clamp(alpha, 0.0, 1.0)));
            }
        }
        """;

    private static readonly Lazy<SKRuntimeEffect?> RuntimeEffect = new(() =>
    {
        try
        {
            return SKRuntimeEffect.Create(SkslSource, out _);
        }
        catch
        {
            return null;
        }
    }, true);

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastTickSec;
    private bool _isAttached;
    private bool _frameScheduled;

    private float _leadX;
    private float _trailX;
    private float _leadVel;
    private float _trailVel;
    private bool _initialized;

    public LiquidTabPill()
    {
        IsHitTestVisible = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;
        if (!_initialized)
        {
            _leadX = (float)TargetOffsetX;
            _trailX = _leadX;
            _initialized = true;
        }
        _lastTickSec = _clock.Elapsed.TotalSeconds;
        ActualThemeVariantChanged += OnThemeVariantChanged;
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _isAttached = false;
        _frameScheduled = false;
        ActualThemeVariantChanged -= OnThemeVariantChanged;
    }

    private void OnThemeVariantChanged(object? sender, EventArgs e) => InvalidateVisual();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TargetOffsetXProperty)
        {
            if (!_initialized)
            {
                _leadX = (float)TargetOffsetX;
                _trailX = _leadX;
                _initialized = true;
            }
            _lastTickSec = _clock.Elapsed.TotalSeconds;
            ScheduleNextFrame();
        }
    }

    private void ScheduleNextFrame()
    {
        if (!_isAttached || _frameScheduled) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;

        _frameScheduled = true;
        topLevel.RequestAnimationFrame(OnAnimationFrame);
    }

    private void OnAnimationFrame(TimeSpan _)
    {
        _frameScheduled = false;
        if (!_isAttached) return;

        double now = _clock.Elapsed.TotalSeconds;
        float dt = (float)Math.Clamp(now - _lastTickSec, 0.001, 0.033);
        _lastTickSec = now;

        float target = (float)TargetOffsetX;

        const float leadStiffness = 260f;
        const float leadDamping = 24f;
        const float trailStiffness = 105f;
        const float trailDamping = 17f;

        float leadForce = (target - _leadX) * leadStiffness - _leadVel * leadDamping;
        _leadVel += leadForce * dt;
        _leadX += _leadVel * dt;

        float trailForce = (target - _trailX) * trailStiffness - _trailVel * trailDamping;
        _trailVel += trailForce * dt;
        _trailX += _trailVel * dt;

        bool settled =
            MathF.Abs(target - _leadX) < 0.08f &&
            MathF.Abs(target - _trailX) < 0.08f &&
            MathF.Abs(_leadVel) < 0.5f &&
            MathF.Abs(_trailVel) < 0.5f;

        if (settled)
        {
            _leadX = target;
            _trailX = target;
            _leadVel = 0f;
            _trailVel = 0f;
            InvalidateVisual();
            return;
        }

        InvalidateVisual();
        ScheduleNextFrame();
    }

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width < 4 || Bounds.Height < 4) return;

        float pillW = (float)PillWidth;
        float maxW = (float)Bounds.Width;
        float left = Math.Clamp(MathF.Min(_leadX, _trailX), 0f, maxW);
        float right = Math.Clamp(MathF.Max(_leadX, _trailX) + pillW, 0f, maxW);
        float stretch = MathF.Abs(_leadX - _trailX);
        float squishY = MathF.Min(7.0f, stretch * 0.16f);

        float drawW = MathF.Max(pillW * 0.5f, right - left);
        float drawH = MathF.Max(18f, (float)Bounds.Height - squishY);
        float drawY = ((float)Bounds.Height - drawH) * 0.5f;

        bool isDark = ActualThemeVariant != ThemeVariant.Light;

        context.Custom(new LiquidPillDrawOp(
            new Rect(Bounds.Size),
            left,
            drawY,
            drawW,
            drawH,
            (float)CornerRadius,
            stretch,
            isDark));
    }

    private sealed class LiquidPillDrawOp : ICustomDrawOperation
    {
        [ThreadStatic] private static float[]? t_originVec;
        [ThreadStatic] private static float[]? t_sizeVec;
        [ThreadStatic] private static SKColor[]? t_fallbackColors;

        private readonly float _x;
        private readonly float _y;
        private readonly float _w;
        private readonly float _h;
        private readonly float _radius;
        private readonly float _stretch;
        private readonly bool _isDark;

        public Rect Bounds { get; }

        public LiquidPillDrawOp(Rect bounds, float x, float y, float w, float h, float radius, float stretch, bool isDark)
        {
            Bounds = bounds;
            _x = x;
            _y = y;
            _w = w;
            _h = h;
            _radius = radius;
            _stretch = stretch;
            _isDark = isDark;
        }

        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose() { }

        private static float[] FillVec2(ref float[]? slot, float x, float y)
        {
            slot ??= new float[2];
            slot[0] = x;
            slot[1] = y;
            return slot;
        }

        public void Render(ImmediateDrawingContext context)
        {
            var feature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (feature == null) return;

            using var lease = feature.Lease();
            SKCanvas canvas = lease.SkCanvas;

            var rect = new SKRect(_x, _y, _x + _w, _y + _h);
            float r = MathF.Min(_radius, MathF.Min(_w, _h) * 0.5f);

            if (!_isDark)
            {
                using var shadowPaint = new SKPaint
                {
                    Color = new SKColor(15, 23, 42, 28),
                    IsAntialias = true,
                    MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 3.0f)
                };
                var shadowRect = new SKRect(_x, _y + 1.5f, _x + _w, _y + _h + 1.5f);
                canvas.DrawRoundRect(shadowRect, r, r, shadowPaint);
            }

            SKRuntimeEffect? effect = lease.GrContext != null ? RuntimeEffect.Value : null;
            if (effect != null)
            {
                try
                {
                    var uniforms = new SKRuntimeEffectUniforms(effect);
                    uniforms["u_origin"] = FillVec2(ref t_originVec, _x, _y);
                    uniforms["u_size"] = FillVec2(ref t_sizeVec, _w, _h);
                    uniforms["u_radius"] = r;
                    uniforms["u_stretch"] = _stretch;
                    uniforms["u_dark"] = _isDark ? 1f : 0f;

                    using var shader = effect.ToShader(false, uniforms);
                    using var paint = new SKPaint { Shader = shader, IsAntialias = true };
                    canvas.DrawRoundRect(rect, r, r, paint);
                    return;
                }
                catch
                {
                }
            }

            t_fallbackColors ??= new SKColor[2];
            t_fallbackColors[0] = _isDark ? new SKColor(255, 255, 255, 76) : new SKColor(255, 255, 255, 252);
            t_fallbackColors[1] = _isDark ? new SKColor(255, 255, 255, 34) : new SKColor(246, 248, 252, 240);

            using var grad = SKShader.CreateLinearGradient(
                new SKPoint(_x, _y),
                new SKPoint(_x, _y + _h),
                t_fallbackColors,
                null,
                SKShaderTileMode.Clamp);
            using var fallbackPaint = new SKPaint { Shader = grad, IsAntialias = true };
            canvas.DrawRoundRect(rect, r, r, fallbackPaint);
        }
    }
}