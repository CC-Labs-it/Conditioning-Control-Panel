using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Controls
{
    public partial class AmbientFxCanvas
    {
        internal readonly record struct FogSprite(float X, float Y, float Size, float Alpha);
        internal readonly record struct PlusSprite(float X, float Y, float Width, float Height, float Alpha, Color Color, IImmutableBrush? FallbackBrush, float Angle = 0f, bool SoftGlow = false);

        private static readonly Lazy<SKImage> DotSprite = new(() => BakeRadial(128, 0f));
        private static readonly Lazy<SKImage> GlowDotSprite = new(() => BakeRadial(160, 0.28f));
        // WPF _paint FilterQuality.Medium (ConditioningControlPanel/Controls/AmbientFxCanvas.cs:363), as SkiaSharp maps it.
        private static readonly SKSamplingOptions SpriteSampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);

        private static SKImage BakeRadial(int size, float coreStop)
        {
            using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
            surface.Canvas.Clear(SKColors.Transparent);
            float r = size / 2f;
            using var shader = SKShader.CreateRadialGradient(new SKPoint(r, r), r,
                new[] { SKColors.White, SKColors.White, SKColors.White.WithAlpha(0) },
                new[] { 0f, Math.Clamp(coreStop, 0f, 0.9f), 1f }, SKShaderTileMode.Clamp);
            using var paint = new SKPaint { IsAntialias = true, Shader = shader };
            surface.Canvas.DrawCircle(r, r, r, paint);
            return surface.Snapshot();
        }

        private static void AddPlusSprite(List<PlusSprite> dst, IBrush? brush, Color color, float cx, float cy, float w, float h, float alpha, float angle = 0f, bool softGlow = false)
        {
            float a = Math.Clamp(alpha, 0f, 1f);
            if (brush != null && a > 0.0015f) dst.Add(new PlusSprite(cx, cy, w, h, a, color, brush as IImmutableBrush, angle, softGlow));
        }

        private void CollectFog(List<PlusSprite> dst, float w, float h, float min, float intensity)
        {
            foreach (var p in _puffs)
            {
                float a = p.BaseA * (0.70f + 0.30f * (float)Math.Sin(p.Phase + _fogT * p.PhaseSpd)) * intensity * _mistAlpha;
                if (a <= 0.004f) continue;
                float d = p.R * min * 2f;
                AddPlusSprite(dst, _mistDot, _mistColor, Frac2(p.X + p.VX * _fogT) * w, Frac2(p.Y + p.VY * _fogT) * h, d, d, a);
            }
        }

        internal static void PaintFog(SKCanvas canvas, FogSprite[] sprites, Color color, SKRect bounds) =>
            PaintPlusSprites(canvas, Array.ConvertAll(sprites, s => new PlusSprite(s.X, s.Y, s.Size, s.Size, s.Alpha, color, null)), bounds);

        internal static void PaintPlusSprites(SKCanvas canvas, PlusSprite[] sprites, SKRect bounds)
        {
            if (sprites.Length == 0) return;
            canvas.SaveLayer(bounds, null);
            SKColorFilter? filter = null;
            Color? lastColor = null;
            try
            {
                using var paint = new SKPaint { IsAntialias = true, BlendMode = SKBlendMode.Plus };
                foreach (var sprite in sprites)
                {
                    byte alpha = (byte)Math.Clamp(sprite.Alpha * 255f, 0f, 255f);
                    if (alpha == 0) continue;
                    if (filter == null || lastColor != sprite.Color)
                    {
                        filter?.Dispose();
                        filter = SKColorFilter.CreateBlendMode(new SKColor(sprite.Color.R, sprite.Color.G, sprite.Color.B), SKBlendMode.Modulate);
                        paint.ColorFilter = filter;
                        lastColor = sprite.Color;
                    }
                    paint.Color = SKColors.White.WithAlpha(alpha);
                    var img = sprite.SoftGlow ? GlowDotSprite.Value : DotSprite.Value;
                    float hw = sprite.Width / 2f, hh = sprite.Height / 2f;
                    if (sprite.Angle != 0f)
                    {
                        canvas.Save(); canvas.Translate(sprite.X, sprite.Y); canvas.RotateDegrees(sprite.Angle);
                        canvas.DrawImage(img, new SKRect(-hw, -hh, hw, hh), SpriteSampling, paint);
                        canvas.Restore();
                    }
                    else canvas.DrawImage(img, new SKRect(sprite.X - hw, sprite.Y - hh, sprite.X + hw, sprite.Y + hh), SpriteSampling, paint);
                }
            }
            finally { filter?.Dispose(); canvas.Restore(); }
        }

        private sealed class PlusDrawOp : ICustomDrawOperation
        {
            private readonly PlusSprite[] _sprites;
            public PlusDrawOp(Rect bounds, PlusSprite[] sprites) => (Bounds, _sprites) = (bounds, sprites);
            public Rect Bounds { get; }
            public bool HitTest(Point p) => false;
            public bool Equals(ICustomDrawOperation? other) => false;
            public void Dispose() { }
            public void Render(ImmediateDrawingContext context)
            {
                var feature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
                if (feature != null)
                {
                    using var lease = feature.Lease();
                    PaintPlusSprites(lease.SkCanvas, _sprites, new SKRect(0, 0, (float)Bounds.Width, (float)Bounds.Height));
                    return;
                }
                foreach (var sprite in _sprites)
                {
                    if (sprite.FallbackBrush is not IImmutableBrush brush) continue;
                    double a = Math.Clamp(sprite.Alpha, 0f, 1f);
                    if (a <= 0.0015) continue;
                    using var opacity = context.PushOpacity(a, Bounds);
                    if (sprite.Angle != 0f)
                    {
                        using var transform = context.PushPreTransform(Matrix.CreateRotation(sprite.Angle * Math.PI / 180.0) * Matrix.CreateTranslation(sprite.X, sprite.Y));
                        context.DrawEllipse(brush, null, default, sprite.Width / 2.0, sprite.Height / 2.0);
                    }
                    else context.DrawEllipse(brush, null, new Point(sprite.X, sprite.Y), sprite.Width / 2.0, sprite.Height / 2.0);
                }
            }
        }
    }
}
