#nullable enable
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Styling;
using Avalonia.VisualTree;
using SkiaSharp;
using System;
using System.Diagnostics;

namespace CapeLandLauncher.Controls;

public sealed class LiquidGlassOverlay : Control
{
    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty =
        AvaloniaProperty.Register<LiquidGlassOverlay, CornerRadius>(nameof(CornerRadius), new CornerRadius(12));

    public CornerRadius CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    private const string SkslSource = """
        uniform float2 u_size;
        uniform float2 u_mouse;
        uniform float u_hover;
        uniform float u_radius;
        uniform float u_dark;

        float sdRoundBox(float2 p, float2 b, float r) {
            float2 q = abs(p) - b + r;
            return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
        }

        half4 main(float2 fragCoord) {
            float2 halfSize = u_size * 0.5;
            float2 p = fragCoord - halfSize;
            float r = min(u_radius, min(halfSize.x, halfSize.y));
            float d = sdRoundBox(p, halfSize, r);
            if (d > 0.0) return half4(0.0);

            float2 s = float2(p.x >= 0.0 ? 1.0 : -1.0, p.y >= 0.0 ? 1.0 : -1.0);
            float2 q = abs(p) - halfSize + r;
            float2 m = max(q, 0.0);
            float mLen = length(m);
            float2 edgeNormal = mLen > 0.0001
                ? s * (m / mLen)
                : (q.x > q.y ? float2(s.x, 0.0) : float2(0.0, s.y));

            float2 uv = clamp(fragCoord / max(u_size, float2(1.0)), 0.0, 1.0);

            float rimBand = smoothstep(-3.4, -0.15, d);
            float hairline = smoothstep(-1.25, -0.05, d);
            float meniscus = smoothstep(0.42, 0.0, uv.y) * smoothstep(-8.0, -0.5, d);

            float2 studioLight = normalize(float2(-0.55, -0.83));
            float topReflect = pow(clamp(dot(edgeNormal, studioLight) * 0.5 + 0.5, 0.0, 1.0), 1.6);
            float bottomBounce = pow(clamp(dot(edgeNormal, -studioLight), 0.0, 1.0), 2.0);

            float mouseDist = length(fragCoord - u_mouse);
            float span = max(u_size.x, u_size.y);
            float causticPool = exp(-pow(mouseDist / max(span * 0.36, 16.0), 2.0)) * u_hover;
            float cursorRim = exp(-mouseDist / max(span * 0.28, 14.0)) * rimBand * u_hover;

            float prismShift = dot(edgeNormal, normalize(float2(-0.7, -0.7))) * (0.4 + 0.6 * u_hover);
            half3 prismColor = half3(
                half(1.0 + 0.14 * prismShift),
                half(1.0 + 0.02 * abs(prismShift)),
                half(1.0 - 0.14 * prismShift)
            );

            if (u_dark > 0.5) {
                float baseGlass = mix(0.02, 0.10, 1.0 - uv.y);
                float edgeGlow = hairline * (0.24 * topReflect + 0.08 * bottomBounce) + cursorRim * 0.52;
                float innerLight = meniscus * 0.16 + causticPool * 0.20;
                float alpha = clamp(baseGlass + edgeGlow + innerLight, 0.0, 0.92);

                half3 spec = mix(half3(0.88, 0.93, 1.0), prismColor, half(rimBand));
                half3 finalCol = spec * half(alpha);
                return half4(finalCol, half(alpha));
            } else {
                float depthTint = smoothstep(0.0, 0.65, uv.y) * 0.045 * (1.0 - causticPool * 0.7);
                float specGlow = hairline * (0.48 * topReflect + 0.18 * bottomBounce)
                               + meniscus * 0.26
                               + causticPool * 0.24
                               + cursorRim * 0.45;
                half3 coolShadow = half3(0.58, 0.64, 0.74) * half(depthTint);
                half3 brightGlass = mix(half3(1.0), prismColor, half(rimBand * 0.55)) * half(specGlow);
                float alpha = clamp(depthTint + specGlow, 0.0, 0.90);
                return half4(brightGlass + coolShadow, half(alpha));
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

    private Control? _hostControl;
    private Point _targetMouse;
    private Point _smoothMouse;
    private float _targetHover;
    private float _hoverStrength;

    public LiquidGlassOverlay()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;
        _hostControl = this.FindAncestorOfType<Button>() ?? this.FindAncestorOfType<Control>();
        if (_hostControl != null)
        {
            _hostControl.PointerEntered += OnHostPointerEntered;
            _hostControl.PointerMoved += OnHostPointerMoved;
            _hostControl.PointerExited += OnHostPointerExited;
        }
        ActualThemeVariantChanged += OnThemeVariantChanged;
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _isAttached = false;
        _frameScheduled = false;
        if (_hostControl != null)
        {
            _hostControl.PointerEntered -= OnHostPointerEntered;
            _hostControl.PointerMoved -= OnHostPointerMoved;
            _hostControl.PointerExited -= OnHostPointerExited;
            _hostControl = null;
        }
        ActualThemeVariantChanged -= OnThemeVariantChanged;
    }

    private void OnThemeVariantChanged(object? sender, EventArgs e) => InvalidateVisual();

    private void OnHostPointerEntered(object? sender, PointerEventArgs e)
    {
        _targetMouse = e.GetPosition(this);
        if (_hoverStrength < 0.02f)
            _smoothMouse = _targetMouse;
        _targetHover = 1.0f;
        _lastTickSec = _clock.Elapsed.TotalSeconds;
        ScheduleNextFrame();
    }

    private void OnHostPointerMoved(object? sender, PointerEventArgs e)
    {
        _targetMouse = e.GetPosition(this);
        _targetHover = 1.0f;
        ScheduleNextFrame();
    }

    private void OnHostPointerExited(object? sender, PointerEventArgs e)
    {
        _targetHover = 0.0f;
        _lastTickSec = _clock.Elapsed.TotalSeconds;
        ScheduleNextFrame();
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

        float hoverRate = 1f - MathF.Exp(-12f * dt);
        float mouseRate = 1f - MathF.Exp(-18f * dt);

        _hoverStrength += (_targetHover - _hoverStrength) * hoverRate;
        _smoothMouse = new Point(
            _smoothMouse.X + (_targetMouse.X - _smoothMouse.X) * mouseRate,
            _smoothMouse.Y + (_targetMouse.Y - _smoothMouse.Y) * mouseRate);

        bool settled =
            MathF.Abs(_targetHover - _hoverStrength) < 0.005f &&
            Math.Abs(_targetMouse.X - _smoothMouse.X) < 0.25 &&
            Math.Abs(_targetMouse.Y - _smoothMouse.Y) < 0.25;

        if (settled)
        {
            _hoverStrength = _targetHover;
            _smoothMouse = _targetMouse;
            InvalidateVisual();
            return;
        }

        InvalidateVisual();
        ScheduleNextFrame();
    }

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width < 2 || Bounds.Height < 2) return;

        bool isDark = ActualThemeVariant != ThemeVariant.Light;
        float radius = (float)Math.Max(0, CornerRadius.TopLeft);
        context.Custom(new LiquidGlassDrawOp(
            new Rect(Bounds.Size),
            (float)_smoothMouse.X,
            (float)_smoothMouse.Y,
            _hoverStrength,
            radius,
            isDark));
    }

    private sealed class LiquidGlassDrawOp : ICustomDrawOperation
    {
        [ThreadStatic] private static float[]? t_sizeVec;
        [ThreadStatic] private static float[]? t_mouseVec;
        [ThreadStatic] private static SKColor[]? t_gradColors;

        private readonly float _mouseX;
        private readonly float _mouseY;
        private readonly float _hover;
        private readonly float _radius;
        private readonly bool _isDark;

        public Rect Bounds { get; }

        public LiquidGlassDrawOp(Rect bounds, float mouseX, float mouseY, float hover, float radius, bool isDark)
        {
            Bounds = bounds;
            _mouseX = mouseX;
            _mouseY = mouseY;
            _hover = hover;
            _radius = radius;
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

            float w = (float)Bounds.Width;
            float h = (float)Bounds.Height;
            float r = Math.Min(_radius, Math.Min(w, h) * 0.5f);
            var rect = new SKRect(0, 0, w, h);

            SKRuntimeEffect? effect = lease.GrContext != null ? RuntimeEffect.Value : null;
            if (effect != null)
            {
                try
                {
                    var uniforms = new SKRuntimeEffectUniforms(effect);
                    uniforms["u_size"] = FillVec2(ref t_sizeVec, w, h);
                    uniforms["u_mouse"] = FillVec2(ref t_mouseVec, _mouseX, _mouseY);
                    uniforms["u_hover"] = _hover;
                    uniforms["u_radius"] = r;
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

            t_gradColors ??= new SKColor[2];
            t_gradColors[0] = new SKColor(255, 255, 255, (byte)(_isDark ? 34 : 72));
            t_gradColors[1] = SKColors.Transparent;

            using var meniscusGrad = SKShader.CreateLinearGradient(
                new SKPoint(0, 0),
                new SKPoint(0, h * 0.55f),
                t_gradColors,
                null,
                SKShaderTileMode.Clamp);
            using var meniscusPaint = new SKPaint { Shader = meniscusGrad, IsAntialias = true };
            canvas.DrawRoundRect(rect, r, r, meniscusPaint);

            if (_hover > 0.01f)
            {
                float glowRadius = Math.Max(w, h) * 0.65f;
                byte alpha = (byte)Math.Round((_isDark ? 48 : 80) * _hover);
                t_gradColors[0] = new SKColor(255, 255, 255, alpha);
                t_gradColors[1] = SKColors.Transparent;

                using var radial = SKShader.CreateRadialGradient(
                    new SKPoint(_mouseX, _mouseY),
                    glowRadius,
                    t_gradColors,
                    null,
                    SKShaderTileMode.Clamp);
                using var fallbackPaint = new SKPaint { Shader = radial, IsAntialias = true };
                canvas.DrawRoundRect(rect, r, r, fallbackPaint);
            }
        }
    }
}