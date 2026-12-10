using System;
using System.Runtime.InteropServices;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using SkiaSharp;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// The Brain Drain melt ("melting glass") moved to Core for the Avalonia head: the numbers WPF's
/// <c>BrainDrainLayer.SetIntensity</c>, <c>PerformanceProfile</c> and <c>BrainDrainCapturePump.CaptureOnce</c> use,
/// and the warp itself checked against WPF's own Skia filter chain.
/// </summary>
public class BrainDrainMeltTests
{
    // ---- the numbers (WPF BrainDrainLayer.cs:258-322, PerformanceProfile.cs:111-126) ----

    [Theory]
    [InlineData(30, 4, 2.35)]    // "a whisper of shimmer"
    [InlineData(60, 4, 3.7)]     // "gently liquid"
    [InlineData(100, 4, 5.5)]    // "clearly melting, still readable"
    [InlineData(100, 8, 2.75)]   // Performance tier: same on screen, half in source px
    [InlineData(500, 4, 10.0)]   // the legacy 200 ceiling
    [InlineData(0, 4, 1.0)]
    public void MeltAmplitudeFollowsWpfCurve(int intensity, int downscale, double expected) =>
        Assert.Equal(expected, BrainDrainLook.MeltAmplitude(intensity, downscale), 4);

    [Theory]
    [InlineData(100, 4, 100 * 0.14 / 4 / 3.0)]
    [InlineData(50, 4, 50 * 0.14 / 4 / 3.0)]
    [InlineData(100, 8, 100 * 0.14 / 8 / 3.0)]
    [InlineData(200, 4, 200 * 0.14 / 4 / 3.0)]   // the pulse's doubled strength
    public void SigmaIsSourceSpaceRadiusOverThree(int intensity, int downscale, double expected) =>
        Assert.Equal(expected, BrainDrainLook.Sigma(intensity, downscale), 5);

    [Theory]
    [InlineData(PerformanceTier.Quality, false, 4, 30)]
    [InlineData(PerformanceTier.Quality, true, 4, 30)]   // the High refresh switch lifts 30 only up to the tier cap (30)
    [InlineData(PerformanceTier.Balanced, true, 4, 20)]
    [InlineData(PerformanceTier.Performance, false, 8, 15)]
    [InlineData(PerformanceTier.Performance, true, 8, 15)]
    public void TierPicksDownscaleAndRate(PerformanceTier tier, bool high, int downscale, int fps)
    {
        Assert.Equal(downscale, BrainDrainLook.Downscale(tier));
        Assert.Equal(fps, BrainDrainLook.Fps(tier, high));
    }

    [Theory]
    [InlineData(1, 26)]
    [InlineData(50, 146)]
    [InlineData(100, 217)]
    [InlineData(200, 217)]
    public void DrawAlphaIsWpfCurve(int intensity, int byteAlpha) =>
        Assert.Equal(byteAlpha / 255.0, BrainDrainLook.AlphaFor(intensity), 6);

    [Fact]
    public void DriftFallsAtSixPxASecondAndSwaysSideways()
    {
        float coverage = BrainDrainLook.TileCoverage(270);
        Assert.Equal(270 * 0.2f * 12, coverage, 3);
        Assert.Equal((0f, 0f), BrainDrainLook.Drift(0, 4, coverage));
        var (dx, dy) = BrainDrainLook.Drift(2f, 4, coverage);
        Assert.Equal(12f, dy, 3);
        Assert.Equal(2.5f * MathF.Sin(1.1f), dx, 4);
        var (dx8, dy8) = BrainDrainLook.Drift(2f, 8, coverage);   // half the source px at /8: same on screen
        Assert.Equal(dy / 2, dy8, 3);
        Assert.Equal(dx / 2, dx8, 4);
        var (_, wrapped) = BrainDrainLook.Drift(coverage / 6f + 1f, 4, coverage);   // wraps inside one tile period
        Assert.InRange(wrapped, 0f, coverage);
        Assert.Equal(6f, wrapped, 2);
    }

    // ---- the warp ----

    private static byte[] Ramp(int w, int h)
    {
        // B = x, G = y, R = a soft diagonal: each pixel says where it came from.
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int o = (y * w + x) * 4;
                px[o] = (byte)x; px[o + 1] = (byte)y; px[o + 2] = (byte)((x + y) / 2); px[o + 3] = 255;
            }
        return px;
    }

    [Fact]
    public void MeltOffIsThePlainBlur()
    {
        var a = Ramp(120, 90); var b = (byte[])a.Clone();
        new BrainDrainFrameFx().Apply(a, 120, 90, 1.1f, melt: false, meltAmplitude: 5.5f, phaseSeconds: 3, downscale: 4);
        BrainDrainFrameFx.Blur(b, 120, 90, 1.1f);
        Assert.Equal(b, a);
        var c = Ramp(120, 90); var d = (byte[])c.Clone();
        new BrainDrainFrameFx().Apply(c, 120, 90, 1.1f, melt: true, meltAmplitude: 0.05f, phaseSeconds: 3, downscale: 4);
        BrainDrainFrameFx.Blur(d, 120, 90, 1.1f);
        Assert.Equal(d, c);   // WPF's 0.05 floor: no warp
    }

    /// <summary>WPF BrainDrainCapturePump (:402 surface Bgra8888 Premul, :439 <c>SKImageFilter.CreateBlur(sigma, sigma)</c>
    /// with Skia's default Decal tile mode, :511 cleared to transparent, :527 the raw capture drawn through it): the
    /// blurred frame thins toward the monitor edges, where nothing lies past the frame. Ours lands on the same bytes,
    /// edge rows and coverage included.</summary>
    [Theory]
    [InlineData(0.3f)]
    [InlineData(1.17f)]
    [InlineData(2.33f)]
    public void TheBlurIsWpfsDecalOntoATransparentSurface(float sigma)
    {
        const int W = 120, H = 90;
        var src = Ramp(W, H);
        var ours = (byte[])src.Clone();
        BrainDrainFrameFx.Blur(ours, W, H, sigma);

        var info = new SKImageInfo(W, H, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        var handle = GCHandle.Alloc(src, GCHandleType.Pinned);
        try
        {
            using var raw = SKImage.FromPixels(new SKImageInfo(W, H, SKColorType.Bgra8888, SKAlphaType.Opaque), handle.AddrOfPinnedObject(), W * 4);
            using var filter = SKImageFilter.CreateBlur(sigma, sigma);   // WPF's spelling: the default tile mode
            using var paint = new SKPaint { ImageFilter = filter };
            surface.Canvas.Clear(SKColors.Transparent);
            surface.Canvas.DrawImage(raw, 0, 0, paint);
        }
        finally { handle.Free(); }
        var wpf = new byte[W * H * 4];
        surface.ReadPixels(info, Marshal.UnsafeAddrOfPinnedArrayElement(wpf, 0), W * 4, 0, 0);

        for (int i = 0; i < wpf.Length; i++) Assert.InRange(ours[i] - wpf[i], -1, 1);
        // The edge really thins: the corner keeps about a quarter of its coverage at a sigma of a pixel or more.
        Assert.Equal(255, ours[((H / 2) * W + W / 2) * 4 + 3]);
        if (sigma > 1f) Assert.InRange(ours[3], 40, 120);
    }

    [Theory]
    [InlineData(2.35f)]
    [InlineData(5.5f)]
    [InlineData(10f)]
    public void EveryPixelMovesAtMostHalfTheAmplitude(float amp)
    {
        const int W = 200, H = 150;
        var px = Ramp(W, H);
        new BrainDrainFrameFx().Warp(px, W, H, amp, phaseSeconds: 1.5f, downscale: 4);
        float g = BrainDrainLook.Gutter(amp), cx = W / 2f, cy = H / 2f;
        int moved = 0;
        for (int y = 2; y < H - 2; y++)
            for (int x = 2; x < W - 2; x++)
            {
                int o = (y * W + x) * 4;
                float qx = cx + (x + 0.5f - cx) * W / (W + 2 * g) - 0.5f;
                float qy = cy + (y + 0.5f - cy) * H / (H + 2 * g) - 0.5f;
                Assert.InRange(px[o] - qx, -amp / 2 - 1f, amp / 2 + 1f);
                Assert.InRange(px[o + 1] - qy, -amp / 2 - 1f, amp / 2 + 1f);
                if (Math.Abs(px[o] - qx) > 0.75f || Math.Abs(px[o + 1] - qy) > 0.75f) moved++;
                Assert.Equal(255, px[o + 3]);
            }
        // Skia truncates the offset after adding 0.5 - amp/2, so at a small amplitude (intensity 30: 2.35 source px)
        // only the brightest noise moves a pixel a whole step; WPF's melt there is mostly the centre scale.
        if (amp >= 5f) Assert.True(moved > (W - 4) * (H - 4) / 5, $"only {moved} pixels moved");
    }

    [Fact]
    public void TheWarpFlowsWithTheClock()
    {
        var a = Ramp(160, 120); var b = Ramp(160, 120);
        var fx = new BrainDrainFrameFx();
        fx.Warp(a, 160, 120, 5.5f, phaseSeconds: 0, downscale: 4);
        fx.Warp(b, 160, 120, 5.5f, phaseSeconds: 4, downscale: 4);
        int differ = 0;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) differ++;
        Assert.True(differ > a.Length / 10, $"only {differ} bytes changed in 4 s");
    }

    /// <summary>WPF's chain verbatim (BrainDrainCapturePump.CaptureOnce, melt branch, blur off): the cached turbulence
    /// tile through a drifted image shader, a paint image filter, the displacement map effect, drawn scaled about
    /// the centre by the gutter. The C# warp must land on the same picture.</summary>
    private static byte[] WpfChain(byte[] source, int w, int h, float amp, float phase, int downscale)
    {
        const int T = BrainDrainLook.NoiseTilePx;
        float freq = BrainDrainLook.NoiseCellsPerTile / T;
        using var noise = SKShader.CreatePerlinNoiseTurbulence(freq, freq * BrainDrainLook.NoiseCellAspect,
            BrainDrainLook.NoiseOctaves, BrainDrainLook.NoiseSeed, new SKSizeI(T, T));
        using var tileSurface = SKSurface.Create(new SKImageInfo(T, T, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var p = new SKPaint { Shader = noise }) { tileSurface.Canvas.Clear(SKColors.Transparent); tileSurface.Canvas.DrawRect(0, 0, T, T, p); }
        using var tile = tileSurface.Snapshot();
        float coverage = BrainDrainLook.TileCoverage(Math.Min(w, h));
        var (dx, dy) = BrainDrainLook.Drift(phase, downscale, coverage);
        float s = coverage / T;
        using var drift = SKShader.CreateImage(tile, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat, SKMatrix.CreateScaleTranslation(s, s, dx, dy));
#pragma warning disable CS0618 // WPF's own spelling on SkiaSharp 2.88
        using var noisePaint = new SKPaint { FilterQuality = SKFilterQuality.Low, Shader = drift };
#pragma warning restore CS0618
        using var noiseFilter = SKImageFilter.CreatePaint(noisePaint);
        using var melt = SKImageFilter.CreateDisplacementMapEffect(SKColorChannel.R, SKColorChannel.G, amp, noiseFilter, null);
        using var meltPaint = new SKPaint { ImageFilter = melt };
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        var handle = GCHandle.Alloc(source, GCHandleType.Pinned);
        try
        {
            using var raw = SKImage.FromPixels(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque), handle.AddrOfPinnedObject(), w * 4);
            float g = BrainDrainLook.Gutter(amp);
            var c = surface.Canvas;
            c.Clear(SKColors.Transparent);
            c.Save();
            c.Translate(w * 0.5f, h * 0.5f);
            c.Scale((w + 2f * g) / w, (h + 2f * g) / h);
            c.Translate(-w * 0.5f, -h * 0.5f);
            c.DrawImage(raw, 0, 0, meltPaint);
            c.Restore();
        }
        finally { handle.Free(); }
        var outPx = new byte[w * h * 4];
        surface.ReadPixels(info, Marshal.UnsafeAddrOfPinnedArrayElement(outPx, 0), w * 4, 0, 0);
        return outPx;
    }

    private static byte[] SmoothPicture(int w, int h)
    {
        // A soft "desktop": broad colour fields and diagonal bands, pre-blurred so neither side's sampling
        // choice (nearest or bilinear) dominates the comparison.
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int o = (y * w + x) * 4;
                px[o] = (byte)(128 + 120 * MathF.Sin(x * 0.11f));
                px[o + 1] = (byte)(128 + 120 * MathF.Sin(y * 0.13f + 1));
                px[o + 2] = (byte)(128 + 120 * MathF.Sin((x + y) * 0.07f));
                px[o + 3] = 255;
            }
        BrainDrainFrameFx.Blur(px, w, h, 1.2f);
        return px;
    }

    [Theory]
    [InlineData(2.35f, 0f)]
    [InlineData(3.7f, 2.5f)]
    [InlineData(5.5f, 7f)]
    public void WarpMatchesWpfSkiaChain(float amp, float phase)
    {
        const int W = 240, H = 160;
        var src = SmoothPicture(W, H);
        var expected = WpfChain(src, W, H, amp, phase, 4);
        var ours = (byte[])src.Clone();
        new BrainDrainFrameFx().Warp(ours, W, H, amp, phase, 4);
        // Baseline: the same scale with no warp at all, so the test can tell "matches" from "did nothing".
        var still = WpfChain(src, W, H, 0.0001f, phase, 4);
        double MeanDiff(byte[] a, byte[] b)
        {
            double sum = 0; int n = 0;
            for (int y = 4; y < H - 4; y++)
                for (int x = 4; x < W - 4; x++)
                    for (int ch = 0; ch < 3; ch++) { int o = (y * W + x) * 4 + ch; sum += Math.Abs(a[o] - b[o]); n++; }
            return sum / n;
        }
        double vsWpf = MeanDiff(ours, expected), warpSize = MeanDiff(still, expected);
        Assert.True(warpSize > 2.0, $"the WPF chain barely warped ({warpSize:F2})");
        Assert.True(vsWpf < warpSize * 0.15, $"ours differs from WPF's chain by {vsWpf:F2} against a warp of {warpSize:F2}");
    }

    /// <summary>Audit d5 A5: WPF's one pump sizes the melt's noise cells off its FIRST monitor's capture for every
    /// monitor (BrainDrainCapturePump.cs:659, slots[0]). The basis defaults to the frame's own short edge and a given one
    /// changes the warp.</summary>
    [Fact]
    public void TheNoiseCellsCanBeSizedOffAnotherMonitor()
    {
        var a = Ramp(120, 90); var b = (byte[])a.Clone(); var c = (byte[])a.Clone();
        new BrainDrainFrameFx().Apply(a, 120, 90, 1.1f, melt: true, meltAmplitude: 5.5f, phaseSeconds: 3, downscale: 4);
        new BrainDrainFrameFx().Apply(b, 120, 90, 1.1f, melt: true, meltAmplitude: 5.5f, phaseSeconds: 3, downscale: 4, noiseShortEdge: 90);
        new BrainDrainFrameFx().Apply(c, 120, 90, 1.1f, melt: true, meltAmplitude: 5.5f, phaseSeconds: 3, downscale: 4, noiseShortEdge: 270);
        Assert.Equal(a, b);      // its own short edge: the same bytes
        Assert.NotEqual(a, c);   // a 4K first monitor's cells: a broader melt on this one
    }
}
