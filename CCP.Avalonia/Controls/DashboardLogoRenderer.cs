using System;
using System.Collections.Generic;
using System.IO;
using SkiaSharp;

namespace ConditioningControlPanel.Controls;

/// <summary>Native rendering of the approved layered logo, in its original 1024px coordinates.</summary>
internal sealed class DashboardLogoRenderer : IDisposable
{
    private const double Tau = Math.PI * 2;
    private const int WaveWidth = 222;
    private const int WaveBlurMargin = 16;
    private const int BadgeBlurMargin = 24;
    private const int ArcBlurMargin = 28;
    private const int SparkHaloHalf = 28;
    private static readonly SKColor LeftSparkColor = new(255, 171, 201);
    private static readonly SKColor RightSparkColor = new(243, 153, 255);
    private static readonly SKColor BadgeSparkColor = new(255, 231, 249);

    private readonly List<IDisposable> _owned = new();
    private readonly SKBitmap _art;
    private readonly double[] _waveEnvelope;
    private readonly WavePart[] _waves;
    private readonly WordPart _word;
    private readonly ArcPart _arc;
    private readonly Badge[] _badges;
    private readonly SKBitmap _sparkHalo;
    private readonly SKColorFilter _sparkTintLeft, _sparkTintRight, _sparkTintBadge;
    private readonly SKPaint _image, _artScalePaint, _strip, _copy, _mask, _layer, _spark, _sparkHaloPaint;
    private readonly SKShader _waveSweep, _arcSweep, _sheen;
    private readonly SKRoundRect _frame;
    private SKBitmap? _artScaled;
    private bool _disposed;

    public DashboardLogoRenderer(Stream artwork)
    {
        try
        {
            using var decoded = SKBitmap.Decode(artwork) ?? throw new InvalidDataException("Logo artwork could not be decoded.");
            _art = Own(new SKBitmap(1024, 1024, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var canvas = new SKCanvas(_art))
                canvas.DrawBitmap(decoded, new SKRect(0, 0, 1024, 1024));
            _art.SetImmutable();
            _image = Own(new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.Low });
            _artScalePaint = Own(new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.Medium });
            _strip = Own(new SKPaint { IsAntialias = false, FilterQuality = SKFilterQuality.Low });
            _copy = Own(new SKPaint { BlendMode = SKBlendMode.Src });
            _mask = Own(new SKPaint { BlendMode = SKBlendMode.DstIn });
            _layer = Own(new SKPaint { BlendMode = SKBlendMode.Screen });
            _spark = Own(new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f });
            _sparkHaloPaint = Own(new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.Low });
            _sparkTintLeft = Own(SKColorFilter.CreateBlendMode(LeftSparkColor, SKBlendMode.Modulate));
            _sparkTintRight = Own(SKColorFilter.CreateBlendMode(RightSparkColor, SKBlendMode.Modulate));
            _sparkTintBadge = Own(SKColorFilter.CreateBlendMode(BadgeSparkColor, SKBlendMode.Modulate));
            _sparkHalo = BakeSparkHalo();
            _frame = Own(new SKRoundRect(new SKRect(0, 0, 1024, 1024), 83));
            _waveEnvelope = new double[WaveWidth];
            for (var x = 0; x < WaveWidth; x++)
                _waveEnvelope[x] = Math.Pow(Math.Sin(Math.PI * x / WaveWidth), 1.3);
            _waves = new[] { WaveAt(12, 400, WaveWidth, 207, 12), WaveAt(790, 400, WaveWidth, 207, 12) };
            _word = WordAt(239, 786, 550, 180, 10);
            _badges = new[] { BadgeAt(279, 188, 94), BadgeAt(512, 113, 93), BadgeAt(749, 189, 94),
                BadgeAt(177, 708, 93), BadgeAt(848, 708, 93) };
            _arc = ArcAt(245, 244, 535, 490, (x, y) =>
            {
                var radius = Math.Sqrt((x - 512) * (x - 512) + (y - 503) * (y - 503));
                return radius > 209 && radius < 245;
            });
            _waveSweep = Own(SKShader.CreateLinearGradient(new SKPoint(-72, 0), new SKPoint(72, 0),
                new[] { SKColors.Transparent, SKColors.White, SKColors.Transparent }, new[] { 0f, .5f, 1f }, SKShaderTileMode.Clamp));
            _arcSweep = Own(SKShader.CreateSweepGradient(new SKPoint(267, 259),
                new[] { SKColors.White, new SKColor(255, 255, 255, 204), SKColors.Transparent, SKColors.Transparent, SKColors.White },
                new[] { 0f, .028f, .12f, .90f, 1f }));
            _sheen = Own(SKShader.CreateLinearGradient(new SKPoint(-85, 0), new SKPoint(85, 0),
                new[] { SKColors.Transparent, new SKColor(255, 211, 249), SKColors.Transparent },
                new[] { 0f, .5f, 1f }, SKShaderTileMode.Clamp));
        }
        catch { Dispose(); throw; }
    }

    /// <summary>Draws one frame. <paramref name="energy"/> is the drive, 0..1: the control never sends
    /// less than <see cref="AnimatedLogoImage.IdleFloor"/> at rest (the logo lives without a mouse)
    /// and eases up to 1 on hover. Allocation-free per frame at steady size: every bitmap, canvas,
    /// paint and shader is built once in the constructor (and the cached scaled base refreshes only
    /// on resize).</summary>
    public void Draw(SKCanvas canvas, int width, int height, double phase, double energy)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (width <= 0 || height <= 0) return;
        phase = double.IsFinite(phase) ? phase % Tau : 0;
        if (phase < 0) phase += Tau;
        energy = double.IsFinite(energy) ? Math.Clamp(energy, 0, 1) : 0;
        EnsureScaledArt(width, height);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawBitmap(_artScaled!, 0, 0, _copy);
        canvas.Save();
        canvas.Scale(width / 1024f, height / 1024f);
        canvas.ClipRoundRect(_frame, SKClipOperation.Intersect, true);
        var stripStep = width <= 512 ? 4 : 2;
        for (var i = 0; i < _waves.Length; i++) DrawWave(canvas, _waves[i], i, phase, energy, stripStep);
        DrawWord(canvas, phase);
        DrawArc(canvas, phase, energy);
        DrawBadges(canvas, phase, energy);
        DrawSparks(canvas, phase, energy);
        DrawSheen(canvas, phase, energy);
        canvas.Restore();
    }

    private void EnsureScaledArt(int width, int height)
    {
        if (_artScaled != null && _artScaled.Width == width && _artScaled.Height == height) return;
        _artScaled?.Dispose();
        _artScaled = null;
        var scaled = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        try
        {
            using var canvas = new SKCanvas(scaled);
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(width / 1024f, height / 1024f);
            canvas.ClipRoundRect(_frame, SKClipOperation.Intersect, true);
            canvas.DrawBitmap(_art, 0, 0, _artScalePaint);
            scaled.SetImmutable();
            _artScaled = scaled;
        }
        catch { scaled.Dispose(); throw; }
    }

    private void DrawWave(SKCanvas canvas, WavePart part, int index, double phase, double energy, int step)
    {
        part.WorkCanvas.Clear(SKColors.Transparent);
        part.LightCanvas.Clear(SKColors.Transparent);
        var power = 2.8 + 6.5 * energy;
        var h = part.Height;
        var bh = h + WaveBlurMargin * 2;
        var progress = (phase / Tau * 3 + index * .47) % 1;
        var center = (float)((index == 0 ? progress : 1 - progress) * part.Width);
        var sweepMin = center - 72f;
        var sweepMax = center + 72f;
        for (var x = 0; x < part.Width; x += step)
        {
            var x2 = Math.Min(x + step, part.Width);
            var u = (double)x / part.Width;
            var dy = (float)(_waveEnvelope[x] * power * (Math.Sin(u * Tau * 1.7 - phase * 3 + index) * .7
                + Math.Sin(u * Tau * 3.1 + phase * 2) * .3));
            part.WorkCanvas.DrawBitmap(part.Art, new SKRect(x, 0, x2, h), new SKRect(x, dy, x2, h + dy), _strip);
            if (x2 > sweepMin && x < sweepMax)
            {
                var bx = x + WaveBlurMargin;
                var bx2 = x2 + WaveBlurMargin;
                part.LightCanvas.DrawBitmap(part.GlowCombined, new SKRect(bx, 0, bx2, bh), new SKRect(bx, dy, bx2, bh + dy), _strip);
            }
        }
        if (sweepMin < 0)
            part.LightCanvas.DrawBitmap(part.GlowCombined, new SKRect(0, 0, WaveBlurMargin, bh), new SKRect(0, 0, WaveBlurMargin, bh), _copy);
        if (sweepMax > part.Width)
        {
            var rightX = part.Width + WaveBlurMargin;
            part.LightCanvas.DrawBitmap(part.GlowCombined, new SKRect(rightX, 0, rightX + WaveBlurMargin, bh), new SKRect(rightX, 0, rightX + WaveBlurMargin, bh), _copy);
        }
        Feather(part.WorkCanvas, part.Width, part.Height, part.Feather, part.HorizontalFeather, part.VerticalFeather);
        canvas.DrawBitmap(part.Work, part.X, part.Y, _image);
        var coreAlpha = Alpha(Math.Clamp(.28 + .8 * energy, 0, 1));
        if (coreAlpha == 0) return;
        var left = Math.Max(part.X - WaveBlurMargin, part.X + sweepMin);
        var right = Math.Min(part.X + part.Width + WaveBlurMargin, part.X + sweepMax);
        if (right <= left) return;
        _layer.Color = SKColors.White.WithAlpha(coreAlpha);
        canvas.SaveLayer(new SKRect(left, part.Y - WaveBlurMargin, right, part.Y + h + WaveBlurMargin), _layer);
        canvas.DrawBitmap(part.Light, part.X - WaveBlurMargin, part.Y - WaveBlurMargin, _image);
        canvas.Save();
        canvas.Translate(part.X + center, 0);
        _mask.Shader = _waveSweep;
        canvas.DrawPaint(_mask);
        _mask.Shader = null;
        canvas.Restore();
        canvas.Restore();
    }

    private void DrawWord(SKCanvas canvas, double phase)
    {
        var part = _word;
        part.WorkCanvas.Clear(SKColors.Transparent);
        var scale = (float)(1.006 + .019 * (1 - Math.Cos(phase)) * .5);
        part.WorkCanvas.Save();
        part.WorkCanvas.Translate(part.Width / 2f + (float)(2.5 * Math.Sin(phase)),
            part.Height / 2f + (float)(1.4 * Math.Sin(phase)));
        part.WorkCanvas.Scale(scale);
        part.WorkCanvas.DrawBitmap(part.Art, -part.Width / 2f, -part.Height / 2f, _image);
        part.WorkCanvas.Restore();
        Feather(part.WorkCanvas, part.Width, part.Height, part.Feather, part.HorizontalFeather, part.VerticalFeather);
        canvas.DrawBitmap(part.Work, part.X, part.Y, _image);
    }

    private void DrawArc(SKCanvas canvas, double phase, double energy)
    {
        var alpha = Math.Clamp(.45 + .68 * energy, 0, 1);
        var coreAlpha = Alpha(alpha);
        if (coreAlpha == 0) return;
        var bloomAlpha = Alpha(alpha * .55);
        var m = bloomAlpha > 0 ? ArcBlurMargin : 0;
        _layer.Color = SKColors.White;
        canvas.SaveLayer(new SKRect(_arc.X - m, _arc.Y - m, _arc.X + _arc.Width + m, _arc.Y + _arc.Height + m), _layer);
        _image.Color = SKColors.White.WithAlpha(coreAlpha);
        canvas.DrawBitmap(_arc.Glow, _arc.X, _arc.Y, _image);
        if (bloomAlpha > 0)
        {
            _image.BlendMode = SKBlendMode.Screen;
            _image.Color = SKColors.White.WithAlpha(bloomAlpha);
            canvas.DrawBitmap(_arc.GlowBlurred, _arc.X - ArcBlurMargin, _arc.Y - ArcBlurMargin, _image);
            _image.BlendMode = SKBlendMode.SrcOver;
        }
        _image.Color = SKColors.White;
        canvas.Save();
        canvas.Translate(_arc.X, _arc.Y);
        canvas.RotateDegrees((float)((phase * 2 + .4) * 180 / Math.PI), 267, 259);
        _mask.Shader = _arcSweep;
        canvas.DrawPaint(_mask);
        _mask.Shader = null;
        canvas.Restore();
        canvas.Restore();
    }

    private void DrawBadges(SKCanvas canvas, double phase, double energy)
    {
        for (var i = 0; i < _badges.Length; i++)
        {
            var badge = _badges[i];
            var pulse = i < 3 ? Periodic(phase * 2, i * .57, .36)
                : Periodic(phase * 3, i == 3 ? .45 : 3.75, .60);
            var strength = (i < 3 ? .22 : .46) + energy * .48;
            Glow(canvas, badge.Glow, badge.GlowBlurred, badge.PartX, badge.PartY, BadgeBlurMargin, pulse * strength, .55);
        }
    }

    private void Glow(SKCanvas canvas, SKBitmap bitmap, SKBitmap blurred, float x, float y, int blurMargin, double alpha, double bloom)
    {
        alpha = Math.Clamp(alpha, 0, 1);
        var coreAlpha = Alpha(alpha);
        if (coreAlpha == 0) return;
        _image.BlendMode = SKBlendMode.Screen;
        _image.Color = SKColors.White.WithAlpha(coreAlpha);
        canvas.DrawBitmap(bitmap, x, y, _image);
        var bloomAlpha = Alpha(alpha * bloom);
        if (bloomAlpha > 0)
        {
            _image.Color = SKColors.White.WithAlpha(bloomAlpha);
            canvas.DrawBitmap(blurred, x - blurMargin, y - blurMargin, _image);
        }
        _image.Color = SKColors.White;
        _image.BlendMode = SKBlendMode.SrcOver;
    }

    private void DrawSparks(SKCanvas canvas, double phase, double energy)
    {
        var count = (int)Math.Round(6 + energy * 18);
        for (var i = 0; i < count; i++)
        {
            var right = i % 2 == 1;
            var life = (phase / Tau * 3 + i * .381966) % 1;
            var x = (right ? 803 : 225) + (right ? 1 : -1) * (life * 34 + i % 4 * 5);
            var y = 518 + Math.Sin(i * 7.1) * 23 + Math.Sin(life * Math.PI) * (right ? 1 : -1) * (12 + 20 * energy);
            var alpha = Math.Pow(Math.Sin(life * Math.PI), 4) * (.12 + .7 * energy);
            Star(canvas, x, y, 1.1 + energy * 1.8, alpha,
                right ? RightSparkColor : LeftSparkColor,
                right ? _sparkTintRight : _sparkTintLeft);
        }
        if (energy <= .02) return;
        for (var i = 0; i < _badges.Length; i++)
        {
            var badge = _badges[i];
            var angle = phase * (i % 2 == 1 ? 1 : -1) + i * 1.9;
            Star(canvas, badge.X + Math.Cos(angle) * (badge.Radius - 5), badge.Y + Math.Sin(angle) * (badge.Radius - 5),
                3.2, energy * Periodic(phase * 2, i * .8, .55), BadgeSparkColor, _sparkTintBadge);
        }
    }

    private void Star(SKCanvas canvas, double x, double y, double size, double alpha, SKColor color, SKColorFilter haloTint)
    {
        var a = Alpha(alpha);
        if (a == 0) return;
        _sparkHaloPaint.Color = SKColors.White.WithAlpha(a);
        _sparkHaloPaint.ColorFilter = haloTint;
        canvas.DrawBitmap(_sparkHalo, (float)(x - SparkHaloHalf), (float)(y - SparkHaloHalf), _sparkHaloPaint);
        _sparkHaloPaint.ColorFilter = null;
        _spark.Color = color.WithAlpha(a);
        canvas.DrawLine((float)(x - size), (float)y, (float)(x + size), (float)y, _spark);
        canvas.DrawLine((float)x, (float)(y - size), (float)x, (float)(y + size), _spark);
    }

    private void DrawSheen(SKCanvas canvas, double phase, double energy)
    {
        if (energy < .01) return;
        canvas.Save();
        canvas.Translate(123, 0);
        canvas.Skew(-.24f, 0);
        canvas.Translate((float)(-350 + phase / Tau * 1750), 0);
        _image.Shader = _sheen;
        _image.BlendMode = SKBlendMode.Screen;
        _image.Color = SKColors.White.WithAlpha(Alpha(.10 * energy));
        canvas.DrawRect(-85, 0, 170, 1024, _image);
        _image.Shader = null;
        _image.Color = SKColors.White;
        _image.BlendMode = SKBlendMode.SrcOver;
        canvas.Restore();
    }

    private SKBitmap CropArt(int x, int y, int width, int height)
    {
        var art = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(art);
        canvas.DrawBitmap(_art, -x, -y);
        return art;
    }

    private SKBitmap ExtractGlow(SKBitmap art, int x, int y, Func<int, int, bool>? predicate = null)
    {
        var glow = Own(CreateGlowBitmap(art, x, y, predicate));
        glow.SetImmutable();
        return glow;
    }

    private static SKBitmap CreateGlowBitmap(SKBitmap art, int x, int y, Func<int, int, bool>? predicate = null)
    {
        var width = art.Width;
        var height = art.Height;
        var pixels = art.Pixels;
        for (var j = 0; j < height; j++)
            for (var i = 0; i < width; i++)
            {
                var color = pixels[j * width + i];
                var hot = Math.Max(color.Red, color.Blue);
                var alpha = Smooth((hot - 75) / 135.0) * Smooth((hot - color.Green - 24) / 65.0);
                pixels[j * width + i] = color.WithAlpha(predicate == null || predicate(x + i, y + j) ? Alpha(alpha) : (byte)0);
            }
        var glow = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        glow.Pixels = pixels;
        return glow;
    }

    private SKBitmap BakeBlur(SKBitmap source, float sigma, int margin)
    {
        var blurred = Own(new SKBitmap(source.Width + margin * 2, source.Height + margin * 2, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var blur = SKImageFilter.CreateBlur(sigma, sigma);
        using var paint = new SKPaint { ImageFilter = blur };
        using var canvas = new SKCanvas(blurred);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawBitmap(source, margin, margin, paint);
        blurred.SetImmutable();
        return blurred;
    }

    private SKBitmap BakeSparkHalo()
    {
        const int size = SparkHaloHalf * 2 + 1;
        var halo = Own(new SKBitmap(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var blur = SKImageFilter.CreateBlur(7, 7);
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.5f,
            Color = SKColors.White,
            ImageFilter = blur,
        };
        using var canvas = new SKCanvas(halo);
        canvas.Clear(SKColors.Transparent);
        const float c = SparkHaloHalf;
        const float arm = 2.5f;
        canvas.DrawLine(c - arm, c, c + arm, c, paint);
        canvas.DrawLine(c, c - arm, c, c + arm, paint);
        halo.SetImmutable();
        return halo;
    }

    private WavePart WaveAt(int x, int y, int width, int height, int feather)
    {
        var art = Own(CropArt(x, y, width, height));
        using var glow = CreateGlowBitmap(art, x, y);
        art.SetImmutable();
        var glowCombined = Own(new SKBitmap(width + WaveBlurMargin * 2, height + WaveBlurMargin * 2, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var blur = SKImageFilter.CreateBlur(5, 5))
        using (var blurPaint = new SKPaint { BlendMode = SKBlendMode.Screen, Color = SKColors.White.WithAlpha(Alpha(.6)), ImageFilter = blur })
        using (var canvas = new SKCanvas(glowCombined))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawBitmap(glow, WaveBlurMargin, WaveBlurMargin);
            canvas.DrawBitmap(glow, WaveBlurMargin, WaveBlurMargin, blurPaint);
        }
        glowCombined.SetImmutable();
        var work = Own(new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        var light = Own(new SKBitmap(width + WaveBlurMargin * 2, height + WaveBlurMargin * 2, SKColorType.Bgra8888, SKAlphaType.Premul));
        return new WavePart(x, y, width, height, feather, art, glowCombined, work, light,
            Own(new SKCanvas(work)), Own(new SKCanvas(light)),
            FeatherShader(width, 0, feather), FeatherShader(0, height, feather));
    }

    private WordPart WordAt(int x, int y, int width, int height, int feather)
    {
        var art = Own(CropArt(x, y, width, height));
        art.SetImmutable();
        var work = Own(new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        return new WordPart(x, y, width, height, feather, art, work, Own(new SKCanvas(work)),
            FeatherShader(width, 0, feather), FeatherShader(0, height, feather));
    }

    private ArcPart ArcAt(int x, int y, int width, int height, Func<int, int, bool> predicate)
    {
        SKBitmap glow;
        using (var art = CropArt(x, y, width, height))
            glow = ExtractGlow(art, x, y, predicate);
        var glowBlurred = BakeBlur(glow, 9, ArcBlurMargin);
        return new ArcPart(x, y, width, height, glow, glowBlurred);
    }

    private Badge BadgeAt(int x, int y, int radius)
    {
        var px = x - radius - 14;
        var py = y - radius - 14;
        var size = radius * 2 + 28;
        SKBitmap glow;
        using (var art = CropArt(px, py, size, size))
            glow = ExtractGlow(art, px, py, (ix, iy) => (ix - x) * (ix - x) + (iy - y) * (iy - y) < (radius + 8) * (radius + 8));
        var glowBlurred = BakeBlur(glow, 8, BadgeBlurMargin);
        return new Badge(x, y, radius, px, py, glow, glowBlurred);
    }

    private SKShader FeatherShader(int width, int height, int edge)
    {
        var fraction = (float)edge / Math.Max(width, height);
        return Own(SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(width, height),
            new[] { SKColors.Transparent, SKColors.White, SKColors.White, SKColors.Transparent },
            new[] { 0f, fraction, 1 - fraction, 1f }, SKShaderTileMode.Clamp));
    }

    private void Feather(SKCanvas workCanvas, int width, int height, int edge, SKShader horizontal, SKShader vertical)
    {
        // Only the outer edge bands differ from opaque white; the interior is a DstIn no-op.
        _mask.Shader = horizontal;
        workCanvas.DrawRect(0, 0, edge, height, _mask);
        workCanvas.DrawRect(width - edge, 0, edge, height, _mask);
        _mask.Shader = vertical;
        workCanvas.DrawRect(0, 0, width, edge, _mask);
        workCanvas.DrawRect(0, height - edge, width, edge, _mask);
        _mask.Shader = null;
    }

    private T Own<T>(T item) where T : IDisposable { _owned.Add(item); return item; }
    private static byte Alpha(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
    private static double Smooth(double value) { value = Math.Clamp(value, 0, 1); return value * value * (3 - 2 * value); }
    private static double Periodic(double phase, double center, double width) =>
        Math.Exp(-Math.Pow(Math.Atan2(Math.Sin(phase - center), Math.Cos(phase - center)) / width, 2));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _artScaled?.Dispose();
        _artScaled = null;
        for (var i = _owned.Count - 1; i >= 0; i--) _owned[i].Dispose();
        _owned.Clear();
    }

    private sealed record Badge(int X, int Y, int Radius, int PartX, int PartY, SKBitmap Glow, SKBitmap GlowBlurred);
    private sealed record WavePart(int X, int Y, int Width, int Height, int Feather, SKBitmap Art, SKBitmap GlowCombined,
        SKBitmap Work, SKBitmap Light, SKCanvas WorkCanvas, SKCanvas LightCanvas,
        SKShader HorizontalFeather, SKShader VerticalFeather);
    private sealed record WordPart(int X, int Y, int Width, int Height, int Feather, SKBitmap Art, SKBitmap Work, SKCanvas WorkCanvas,
        SKShader HorizontalFeather, SKShader VerticalFeather);
    private sealed record ArcPart(int X, int Y, int Width, int Height, SKBitmap Glow, SKBitmap GlowBlurred);
}