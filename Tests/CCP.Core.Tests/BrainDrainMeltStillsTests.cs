using System;
using System.IO;
using System.Runtime.InteropServices;
using ConditioningControlPanel.Services;
using SkiaSharp;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// The melt at low, middle and high intensity on a drawn stand-in desktop (no real desktop or media is read),
/// beside WPF 7.4.5's own chain on WPF's own SkiaSharp (2.88, which this project runs): the capture shrunk 4x,
/// then <c>BrainDrainCapturePump.CaptureOnce</c>'s melt branch verbatim (blur input, drifted turbulence through a
/// bilinear paint filter, displacement map, centre scale, default paint) against <see cref="BrainDrainFrameFx"/>.
/// Both are then stretched to the screen the way the host draws a frame (bilinear, the drain's draw alpha, over
/// the sharp desktop). The comparison always runs; stills are written only with CCP_TEST_EVIDENCE_DIR.
/// The Avalonia proof (<c>BrainDrainMeltProofTests</c>) pins that the real host canvas draws exactly that stretch.
/// </summary>
public sealed class BrainDrainMeltStillsTests
{
    private static readonly string? Evidence = Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR");
    internal const int W = 1280, H = 720, D = 4, SW = W / D, SH = H / D;
    internal const float Phase = 3.2f;

    /// <summary>The stand-in desktop: three text windows, a ringed picture tile and a taskbar row.</summary>
    internal static void Desktop(SKCanvas c)
    {
        using var sky = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(W, H),
            new[] { new SKColor(0x2A, 0x24, 0x48), new SKColor(0x6B, 0x3A, 0x7A), new SKColor(0x1D, 0x5C, 0x78) }, null, SKShaderTileMode.Clamp);
        using (var bg = new SKPaint { Shader = sky }) c.DrawRect(0, 0, W, H, bg);
        using var p = new SKPaint { IsAntialias = true, TextSize = 20 };
        void Win(float x, float y, float w, float h, SKColor title)
        {
            p.Color = new SKColor(0xF4, 0xF1, 0xEA); c.DrawRoundRect(x, y, w, h, 8, 8, p);
            p.Color = title; c.DrawRoundRect(x, y, w, 34, 8, 8, p); c.DrawRect(x, y + 20, w, 14, p);
            p.Color = new SKColor(0x30, 0x30, 0x38);
            for (float ty = y + 66; ty < y + h - 14; ty += 28) c.DrawText("the quick brown fox jumps over the lazy dog", x + 18, ty, p);
        }
        Win(80, 70, 560, 360, new SKColor(0xE8, 0x5C, 0x9C));
        Win(700, 160, 500, 300, new SKColor(0x4C, 0xA8, 0xE0));
        Win(260, 450, 620, 230, new SKColor(0x7C, 0xC8, 0x6C));
        for (int i = 0; i < 9; i++)
        {
            p.Color = i % 2 == 0 ? new SKColor(0xF0, 0xB0, 0x40) : new SKColor(0x90, 0x30, 0x80);
            c.DrawCircle(1080, 560, 120 - i * 13, p);
        }
        p.Color = SKColors.White;
        for (int x = 0; x < W; x += 64) c.DrawRect(x, H - 24, 40, 6, p);
    }

    private static byte[] Pixels(SKImage image)
    {
        var info = new SKImageInfo(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var px = new byte[image.Width * image.Height * 4];
        var h = GCHandle.Alloc(px, GCHandleType.Pinned);
        try { image.ReadPixels(info, h.AddrOfPinnedObject(), image.Width * 4, 0, 0); }
        finally { h.Free(); }
        return px;
    }

    private static SKImage Image(byte[] px, int w, int h) =>
        SKImage.FromPixelCopy(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul), px, w * 4);

    /// <summary>WPF BrainDrainCapturePump.CaptureOnce, melt branch, as written there.</summary>
    private static SKImage WpfChain(SKImage raw, float sigma, float amp)
    {
        const int T = BrainDrainLook.NoiseTilePx;
        float freq = BrainDrainLook.NoiseCellsPerTile / T;
        using var noise = SKShader.CreatePerlinNoiseTurbulence(freq, freq * BrainDrainLook.NoiseCellAspect,
            BrainDrainLook.NoiseOctaves, BrainDrainLook.NoiseSeed, new SKSizeI(T, T));
        using var tileSurface = SKSurface.Create(new SKImageInfo(T, T, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var tp = new SKPaint { Shader = noise }) { tileSurface.Canvas.Clear(SKColors.Transparent); tileSurface.Canvas.DrawRect(0, 0, T, T, tp); }
        using var tile = tileSurface.Snapshot();
        float coverage = BrainDrainLook.TileCoverage(Math.Min(SW, SH));
        var (dx, dy) = BrainDrainLook.Drift(Phase, D, coverage);
        float s = coverage / T;
        using var drift = SKShader.CreateImage(tile, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat, SKMatrix.CreateScaleTranslation(s, s, dx, dy));
#pragma warning disable CS0618 // WPF's own spelling on SkiaSharp 2.88
        using var noisePaint = new SKPaint { FilterQuality = SKFilterQuality.Low, Shader = drift };
#pragma warning restore CS0618
        using var noiseFilter = SKImageFilter.CreatePaint(noisePaint);
        using var blur = sigma > 0.05f ? SKImageFilter.CreateBlur(sigma, sigma) : null;
        using var melt = SKImageFilter.CreateDisplacementMapEffect(SKColorChannel.R, SKColorChannel.G, amp, noiseFilter, blur);
        using var paint = new SKPaint { ImageFilter = melt };
        using var surface = SKSurface.Create(new SKImageInfo(SW, SH, SKColorType.Bgra8888, SKAlphaType.Premul));
        float g = BrainDrainLook.Gutter(amp);
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);
        c.Save();
        c.Translate(SW * 0.5f, SH * 0.5f);
        c.Scale((SW + 2f * g) / SW, (SH + 2f * g) / SH);
        c.Translate(-SW * 0.5f, -SH * 0.5f);
        c.DrawImage(raw, 0, 0, paint);
        c.Restore();
        return surface.Snapshot();
    }

    /// <summary>FNV-1a of the premultiplied turbulence tile on WPF's SkiaSharp 2.88; the Avalonia proof pins the
    /// same value on the head's 3.119, so the warp reads the same noise on both.</summary>
    internal const ulong WpfNoiseFingerprint = 17231227396902879771UL;

    [Fact]
    public void TheNoiseTileFingerprint()
    {
        const int T = BrainDrainLook.NoiseTilePx;
        float freq = BrainDrainLook.NoiseCellsPerTile / T;
        using var noise = SKShader.CreatePerlinNoiseTurbulence(freq, freq * BrainDrainLook.NoiseCellAspect,
            BrainDrainLook.NoiseOctaves, BrainDrainLook.NoiseSeed, new SKSizeI(T, T));
        using var bitmap = new SKBitmap(new SKImageInfo(T, T, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        using (var paint = new SKPaint { Shader = noise }) { canvas.Clear(SKColors.Transparent); canvas.DrawRect(0, 0, T, T, paint); }
        var bytes = new byte[T * T * 4];
        Marshal.Copy(bitmap.GetPixels(), bytes, 0, bytes.Length);
        ulong h = 14695981039346656037UL;
        foreach (var b in bytes) { h ^= b; h *= 1099511628211UL; }
        Assert.Equal(WpfNoiseFingerprint, h);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(60)]
    [InlineData(100)]
    public void MeltMatchesWpfAtLowMiddleAndHighIntensity(int intensity)
    {
        using var deskSurface = SKSurface.Create(new SKImageInfo(W, H, SKColorType.Bgra8888, SKAlphaType.Premul));
        Desktop(deskSurface.Canvas);
        using var desk = deskSurface.Snapshot();
        using var smallSurface = SKSurface.Create(new SKImageInfo(SW, SH, SKColorType.Bgra8888, SKAlphaType.Premul));
#pragma warning disable CS0618
        using (var shrink = new SKPaint { FilterQuality = SKFilterQuality.Medium })   // stands in for GDI HALFTONE
#pragma warning restore CS0618
            smallSurface.Canvas.DrawImage(desk, new SKRect(0, 0, SW, SH), shrink);
        using var raw = smallSurface.Snapshot();
        var rawPx = Pixels(raw);

        float sigma = BrainDrainLook.Sigma(intensity, D), amp = BrainDrainLook.MeltAmplitude(intensity, D);
        var ours = (byte[])rawPx.Clone();
        new BrainDrainFrameFx().Apply(ours, SW, SH, sigma, melt: true, amp, Phase, D);
        var plain = (byte[])rawPx.Clone();
        BrainDrainFrameFx.Blur(plain, SW, SH, sigma);
        using var expectedSmall = WpfChain(raw, sigma, amp);
        var expected = Pixels(expectedSmall);

        // The whole frame, edge rows and coverage included: both blurs are Decal onto a transparent surface, so the
        // frame thins at the monitor edges the same way (WPF BrainDrainCapturePump.cs:402, 439, 511).
        int exact = 0, n = 0; double gap = 0, warp = 0;
        for (int y = 0; y < SH; y++)
            for (int x = 0; x < SW; x++)
            {
                int o = (y * SW + x) * 4;
                bool same = true;
                for (int ch = 0; ch < 4; ch++)
                {
                    gap += Math.Abs(ours[o + ch] - expected[o + ch]);
                    warp += Math.Abs(plain[o + ch] - expected[o + ch]);
                    if (Math.Abs(ours[o + ch] - expected[o + ch]) > 3) same = false;
                }
                if (same) exact++;
                n++;
            }
        gap /= n * 4; warp /= n * 4;
        Assert.True(warp > 1.0, $"WPF's chain barely moved the frame at {intensity} ({warp:F2})");
        Assert.True(gap < warp * 0.2, $"intensity {intensity}: ours is {gap:F2} from WPF's chain, the warp itself {warp:F2}");
        Assert.True(exact > n * 0.85, $"intensity {intensity}: only {exact} of {n} pixels within 3 levels of WPF's");

        if (Evidence is not { Length: > 0 }) return;
        byte alpha = (byte)Math.Round(BrainDrainLook.AlphaFor(intensity) * 255);
        SKImage OnScreen(SKImage frame)
        {
            using var surface = SKSurface.Create(new SKImageInfo(W, H, SKColorType.Bgra8888, SKAlphaType.Premul));
            surface.Canvas.DrawImage(desk, 0, 0);
#pragma warning disable CS0618 // the host's paint (UndertowCanvas: FilterQuality.Low, white at the draw alpha)
            using var stretch = new SKPaint { FilterQuality = SKFilterQuality.Low, Color = SKColors.White.WithAlpha(alpha) };
#pragma warning restore CS0618
            surface.Canvas.DrawImage(frame, new SKRect(0, 0, W, H), stretch);
            return surface.Snapshot();
        }
        using var oursSmall = Image(ours, SW, SH);
        using var left = OnScreen(oursSmall);
        using var right = OnScreen(expectedSmall);
        Directory.CreateDirectory(Evidence);
        using var sheet = SKSurface.Create(new SKImageInfo(W * 2 + 20, H + 56, SKColorType.Bgra8888, SKAlphaType.Premul));
        var sc = sheet.Canvas;
        sc.Clear(new SKColor(0x14, 0x12, 0x1C));
        sc.DrawImage(left, 0, 56);
        sc.DrawImage(right, W + 20, 56);
        using var ink = new SKPaint { Color = SKColors.White, IsAntialias = true, TextSize = 24 };
        string F(double v) => v.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
        sc.DrawText($"this head: BrainDrainFrameFx  (intensity {intensity}, amp {F(amp)} src px, sigma {F(sigma)}, alpha {alpha})", 12, 36, ink);
        sc.DrawText($"expected: WPF 7.4.5 chain on SkiaSharp 2.88, same frame, clock {F(Phase)} s  (gap {F(gap)} vs warp {F(warp)})", W + 32, 36, ink);
        using var png = sheet.Snapshot().Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(Evidence, $"BrainDrain-melt-{intensity}.png"), png.ToArray());
    }
}
