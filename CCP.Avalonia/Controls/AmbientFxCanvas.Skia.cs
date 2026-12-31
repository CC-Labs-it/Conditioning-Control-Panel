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

        // Bounded RGB color-filter cache so steady palette colors never allocate/dispose native SKColorFilter per frame.
        private const int ColorFilterCacheLimit = 64;
        private const int MaxDisjointCheck = 24;
        private static readonly object ColorFilterCacheLock = new();
        private static readonly Dictionary<uint, SKColorFilter> ColorFilterCache = new();

        [ThreadStatic] private static bool _lastPaintUsedSaveLayer;
        [ThreadStatic] private static SKRect _lastSaveLayerRect;

        internal static bool LastPaintUsedSaveLayer => _lastPaintUsedSaveLayer;
        internal static SKRect LastSaveLayerRect => _lastSaveLayerRect;
        internal static int ColorFilterCacheCount { get { lock (ColorFilterCacheLock) return ColorFilterCache.Count; } }

        internal static void ResetColorFilterCacheForTests()
        {
            // SKObject's finalizer safely unrefs the <= 64 dropped handles after any concurrent render call releases its reference.
            lock (ColorFilterCacheLock) ColorFilterCache.Clear();
        }

        private static SKColorFilter GetOrCreateColorFilter(Color c, out bool ownsFilter)
        {
            uint key = ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
            lock (ColorFilterCacheLock)
            {
                if (ColorFilterCache.TryGetValue(key, out var cached))
                {
                    ownsFilter = false;
                    return cached;
                }
                if (ColorFilterCache.Count < ColorFilterCacheLimit)
                {
                    var created = SKColorFilter.CreateBlendMode(new SKColor(c.R, c.G, c.B), SKBlendMode.Modulate);
                    ColorFilterCache[key] = created;
                    ownsFilter = false;
                    return created;
                }
            }
            var transient = SKColorFilter.CreateBlendMode(new SKColor(c.R, c.G, c.B), SKBlendMode.Modulate);
            ownsFilter = true;
            return transient;
        }

        private static bool IsFiniteRect(in SKRect r) =>
            float.IsFinite(r.Left) && float.IsFinite(r.Top) && float.IsFinite(r.Right) && float.IsFinite(r.Bottom);

        private static bool IsValidSprite(in PlusSprite sprite, out byte alpha)
        {
            alpha = 0;
            if (!float.IsFinite(sprite.X) || !float.IsFinite(sprite.Y)
                || !float.IsFinite(sprite.Width) || !float.IsFinite(sprite.Height)
                || !float.IsFinite(sprite.Alpha) || !float.IsFinite(sprite.Angle)
                || sprite.Width <= 0f || sprite.Height <= 0f)
                return false;
            alpha = (byte)Math.Clamp(sprite.Alpha * 255f, 0f, 255f);
            return alpha != 0;
        }

        private static SKRect SpriteBounds(in PlusSprite sprite)
        {
            float hw = sprite.Width * 0.5f, hh = sprite.Height * 0.5f;
            if (sprite.Angle == 0f)
                return new SKRect(sprite.X - hw, sprite.Y - hh, sprite.X + hw, sprite.Y + hh);
            float rad = sprite.Angle * (MathF.PI / 180f);
            float c = MathF.Abs(MathF.Cos(rad));
            float s = MathF.Abs(MathF.Sin(rad));
            float ex = hw * c + hh * s;
            float ey = hw * s + hh * c;
            return new SKRect(sprite.X - ex, sprite.Y - ey, sprite.X + ex, sprite.Y + ey);
        }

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

        /// <summary>The canvas's one additive layer: the Plus sprites (fog, glow, dust, bursts, bank tokens) and the
        /// vault motes in one transparent layer, so a mote crossing the fog adds light to it the way WPF's single
        /// SKElement surface does (WPF AmbientFxCanvas.cs:1226-1228); the layer then lands over the panel.</summary>
        internal static void PaintAdditive(SKCanvas canvas, PlusSprite[] sprites, VaultSprite[]? vault, SKRect bounds)
        {
            if (vault == null || vault.Length == 0) { PaintPlusSprites(canvas, sprites, bounds); return; }
            int save = canvas.SaveLayer(bounds, null);
            try
            {
                canvas.ClipRect(bounds);
                PaintPlusSprites(canvas, sprites, bounds);
                PaintVaultPlus(canvas, vault);
            }
            finally { canvas.RestoreToCount(save); }
        }

        internal static void PaintPlusSprites(SKCanvas canvas, PlusSprite[] sprites, SKRect bounds)
        {
            _lastPaintUsedSaveLayer = false;
            _lastSaveLayerRect = SKRect.Empty;
            if (sprites.Length == 0 || !IsFiniteRect(bounds) || bounds.IsEmpty) return;

            Span<SKRect> clippedRects = stackalloc SKRect[MaxDisjointCheck];
            int visibleCount = 0;
            bool hasOverlap = false;
            bool needsClip = false;
            SKRect tightRect = SKRect.Empty;

            for (int i = 0; i < sprites.Length; i++)
            {
                ref readonly var sprite = ref sprites[i];
                if (!IsValidSprite(sprite, out _)) continue;

                var raw = SpriteBounds(sprite);
                if (!IsFiniteRect(raw)) continue;
                // 1 px pad accounts for Skia AA and subpixel rounding on rotated or adjacent sprites.
                var padded = SKRect.Inflate(raw, 1f, 1f);
                var clipped = SKRect.Intersect(padded, bounds);
                if (clipped.IsEmpty) continue;

                if (padded.Left < bounds.Left || padded.Top < bounds.Top || padded.Right > bounds.Right || padded.Bottom > bounds.Bottom)
                    needsClip = true;

                tightRect = visibleCount == 0 ? clipped : SKRect.Union(tightRect, clipped);

                if (!hasOverlap)
                {
                    if (visibleCount >= MaxDisjointCheck)
                    {
                        hasOverlap = true;
                    }
                    else
                    {
                        for (int j = 0; j < visibleCount; j++)
                        {
                            if (clipped.IntersectsWith(clippedRects[j])) { hasOverlap = true; break; }
                        }
                        if (!hasOverlap) clippedRects[visibleCount] = clipped;
                    }
                }
                visibleCount++;
            }

            if (visibleCount == 0 || tightRect.IsEmpty) return;

            int outerSave = -1;
            SKColorFilter? filter = null;
            bool ownsFilter = false;
            uint lastKey = uint.MaxValue;
            try
            {
                SKBlendMode blendMode;
                if (hasOverlap)
                {
                    _lastPaintUsedSaveLayer = true;
                    _lastSaveLayerRect = tightRect;
                    outerSave = canvas.SaveLayer(tightRect, null);
                    blendMode = SKBlendMode.Plus;
                }
                else
                {
                    // Pairwise disjoint sprites composite identically with SrcOver directly on the framebuffer,
                    // avoiding offscreen GPU FBO switches. Clip to bounds only if any sprite straddles an edge.
                    if (needsClip)
                    {
                        outerSave = canvas.Save();
                        canvas.ClipRect(bounds);
                    }
                    blendMode = SKBlendMode.SrcOver;
                }

                using var paint = new SKPaint { IsAntialias = true, BlendMode = blendMode };
                for (int i = 0; i < sprites.Length; i++)
                {
                    ref readonly var sprite = ref sprites[i];
                    if (!IsValidSprite(sprite, out byte alpha)) continue;
                    var raw = SpriteBounds(sprite);
                    if (!IsFiniteRect(raw) || SKRect.Intersect(SKRect.Inflate(raw, 1f, 1f), bounds).IsEmpty) continue;

                    uint key = ((uint)sprite.Color.R << 16) | ((uint)sprite.Color.G << 8) | sprite.Color.B;
                    if (filter == null || lastKey != key)
                    {
                        var nextFilter = GetOrCreateColorFilter(sprite.Color, out bool nextOwns);
                        try
                        {
                            paint.ColorFilter = nextFilter;
                        }
                        catch
                        {
                            if (nextOwns) nextFilter.Dispose();
                            throw;
                        }
                        var prevFilter = ownsFilter ? filter : null;
                        filter = nextFilter;
                        ownsFilter = nextOwns;
                        lastKey = key;
                        prevFilter?.Dispose();
                    }
                    paint.Color = SKColors.White.WithAlpha(alpha);
                    var img = sprite.SoftGlow ? GlowDotSprite.Value : DotSprite.Value;
                    float hw = sprite.Width * 0.5f, hh = sprite.Height * 0.5f;
                    if (sprite.Angle != 0f)
                    {
                        int save = canvas.Save();
                        try
                        {
                            canvas.Translate(sprite.X, sprite.Y);
                            canvas.RotateDegrees(sprite.Angle);
                            canvas.DrawImage(img, new SKRect(-hw, -hh, hw, hh), SpriteSampling, paint);
                        }
                        finally { canvas.RestoreToCount(save); }
                    }
                    else canvas.DrawImage(img, new SKRect(sprite.X - hw, sprite.Y - hh, sprite.X + hw, sprite.Y + hh), SpriteSampling, paint);
                }
            }
            finally
            {
                try
                {
                    if (ownsFilter) filter?.Dispose();
                }
                finally
                {
                    if (outerSave >= 0) canvas.RestoreToCount(outerSave);
                }
            }
        }

        private sealed class PlusDrawOp : ICustomDrawOperation
        {
            private readonly PlusSprite[] _sprites;
            private readonly VaultSprite[]? _vault;
            public PlusDrawOp(Rect bounds, PlusSprite[] sprites, VaultSprite[]? vault = null) => (Bounds, _sprites, _vault) = (bounds, sprites, vault);
            public Rect Bounds { get; }
            public bool HitTest(Point p) => false;
            public bool Equals(ICustomDrawOperation? other) => false;
            public void Dispose() { }
            public void Render(ImmediateDrawingContext context)
            {
                var feature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
                if (feature != null)
                {
                    using var lease = feature.Lease(); global::ConditioningControlPanel.Avalonia.Platform.GpuSweep.Tick(lease.GrContext);
                    PaintAdditive(lease.SkCanvas, _sprites, _vault, new SKRect(0, 0, (float)Bounds.Width, (float)Bounds.Height));
                    return;
                }
                if (_vault != null) new VaultDrawOp(Bounds, _vault).Render(context);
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
