using System;
using ConditioningControlPanel.Models;
using SkiaSharp;

// Same namespace as BrainDrainVisualPolicy and BrainDrainKeepClear (OverlayService's neighbours).
namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// The Brain Drain look as numbers, lifted from WPF so both heads mean the same thing at the same dial value:
    /// <c>Services/Compositor/BrainDrainLayer.cs:258-322</c> (blur radius, draw alpha, melt amplitude),
    /// <c>Services/PerformanceProfile.cs:111-126</c> (capture rate and downscale per tier) and
    /// <c>Services/Compositor/BrainDrainCapturePump.cs:208-217,441-474</c> (the melt's noise field and drift).
    /// Every sigma and amplitude here is in SOURCE pixels, i.e. on the frame already shrunk by the downscale.
    /// </summary>
    internal static class BrainDrainLook
    {
        /// <summary>Blur radius per intensity point (WPF BrainDrainLayer.RadiusScale, the 2026-07-31 subtle retune).</summary>
        internal const double RadiusScale = 0.14;

        /// <summary>WPF PerformanceProfile.BrainDrainDownscale: Performance shrinks the capture 8x, the rest 4x.</summary>
        internal static int Downscale(PerformanceTier tier) => tier == PerformanceTier.Performance ? 8 : 4;

        /// <summary>WPF BrainDrainLayer.Start: min(high refresh ? 60 : 30, PerformanceProfile.BrainDrainFps(tier)).</summary>
        internal static int Fps(PerformanceTier tier, bool highRefresh) => Math.Min(highRefresh ? 60 : 30, tier switch
        {
            PerformanceTier.Performance => 15,
            PerformanceTier.Balanced => 20,
            _ => 30,
        });

        /// <summary>WPF BrainDrainLayer.Sigma: source radius (intensity x 0.14 / downscale) over WPF's radius-to-sigma 3.</summary>
        internal static float Sigma(int intensity, int downscale) =>
            (float)(intensity * RadiusScale / Math.Max(1, downscale) / 3.0);

        /// <summary>WPF BrainDrainLayer.SetIntensity: amp = 1 + intensity x 0.045 quoted at downscale 4, so the
        /// on-screen warp is the same on every tier; clamped at the legacy 200 ceiling.</summary>
        internal static float MeltAmplitude(int intensity, int downscale) =>
            (float)((1.0 + Math.Clamp(intensity, 0, 200) * 0.045) * 4.0 / Math.Max(1, downscale));

        /// <summary>WPF BrainDrainLayer.AlphaFor: 0.10 at 1 rising on a 0.66 power to 0.85 at 100, never opaque.</summary>
        internal static double AlphaFor(int intensity) =>
            Math.Round((0.10 + 0.75 * Math.Pow((Math.Clamp(intensity, 1, 100) - 1) / 99.0, 0.66)) * 255) / 255;

        // WPF BrainDrainCapturePump.cs:208-217.
        internal const float NoiseCellFraction = 0.20f;
        internal const float NoiseCellAspect = 0.65f;
        internal const int NoiseOctaves = 2;
        internal const float NoiseSeed = 7f;
        internal const int NoiseTilePx = 256;
        internal const float NoiseCellsPerTile = 12f;
        internal const float MeltDriftPxPerSec = 6f;
        internal const float MeltSwayPx = 2.5f;
        internal const float MeltSwayRate = 0.55f;   // rad/s

        /// <summary>WPF EnsureNoiseTile: one cell is a fifth of the capture's short edge, twelve cells to a tile.</summary>
        internal static float TileCoverage(int shortEdge) => Math.Max(8f, shortEdge * NoiseCellFraction) * NoiseCellsPerTile;

        /// <summary>WPF CaptureOnce: the noise field's offset after <paramref name="phaseSeconds"/> of wall clock.
        /// It drifts down at 6 source px a second (wrapped into one tile period) and sways sideways
        /// 2.5 px at 0.55 rad/s, both quoted at downscale 4.</summary>
        internal static (float Dx, float Dy) Drift(float phaseSeconds, int downscale, float tileCoverage)
        {
            float tierScale = 4f / Math.Max(1, downscale);
            float dx = MeltSwayPx * tierScale * MathF.Sin(phaseSeconds * MeltSwayRate);
            float dy = (MeltDriftPxPerSec * tierScale * phaseSeconds) % tileCoverage;
            return (dx, dy);
        }

        /// <summary>WPF CaptureOnce: the warp is drawn scaled up about the centre by this many px a side, so the
        /// transparent bleed a displacement leaves at the frame edge falls off-frame (max offset amp/2, +2 slack).</summary>
        internal static float Gutter(float amplitude) => amplitude * 0.5f + 2f;
    }

    /// <summary>
    /// The pump thread's picture work for one Brain Drain frame: the gaussian blur and, in "melting glass" mode,
    /// the slowly drifting Perlin displacement warp (WPF <c>BrainDrainCapturePump.CaptureOnce</c>). It runs on the
    /// SMALL capture (the frame is already shrunk by the tier's downscale), and the host only stretches the result,
    /// so the warp costs what WPF's does (AGENTS.md SKIA STRETCH TRAP: warp the small pixels, then stretch).
    ///
    /// <para>Works on any frame source: plain opaque BGRA bytes in, the same bytes out. WPF draws the raw capture
    /// scaled about the centre by the gutter through a paint whose image filter is
    /// <c>DisplacementMap(R, G, amp, Paint(drifted turbulence tile, bilinear), Blur(sigma))</c>, on SkiaSharp 2.88's
    /// raster backend. That is reproduced here step by step: the capture is drawn into the frame under the centre
    /// scale with the paint's default nearest sampling, blurred there with the CTM-mapped sigma, and displaced the
    /// way Skia's raster displacement does it - per frame pixel, the 8-bit premultiplied noise layer (the same Skia
    /// turbulence tile, sampled bilinearly through the same scale-and-drift matrix under the same CTM) is
    /// unpremultiplied, the offset <c>amp' x R/255 + 0.5 - amp'/2</c> (amp' = amp mapped by the CTM scale) is truncated
    /// toward zero, and the source pixel at that whole-pixel offset is copied. The truncation and the nearest copy
    /// are what give WPF's melt its slightly stepped, glassy edges. The displacement is done in C# rather than
    /// through <c>SKImageFilter.CreateDisplacementMapEffect</c> because Core compiles against SkiaSharp 2.88 while
    /// the Avalonia head runs 3.119, and the bilinear noise sampling WPF asks for through
    /// <c>SKPaint.FilterQuality</c> has no spelling both versions honour.</para>
    ///
    /// <para>One instance per pump thread; not thread-safe.</para>
    /// </summary>
    internal sealed class BrainDrainFrameFx
    {
        private float[]? _noise;   // premultiplied B,G,R,A bytes as floats, NoiseTilePx squared x 4
        private byte[]? _scratch;

        /// <summary>Blur (and melt) <paramref name="pixels"/> in place: opaque BGRA, <paramref name="width"/> x
        /// <paramref name="height"/>. <paramref name="meltAmplitude"/> at or under 0.05 is a plain blur (WPF's
        /// own threshold), and a sigma at or under 0.05 skips the gaussian but still warps, as WPF does.</summary>
        internal void Apply(byte[] pixels, int width, int height, float sigma, bool melt, float meltAmplitude,
                            float phaseSeconds, int downscale)
        {
            if (width <= 0 || height <= 0) return;
            if (melt && meltAmplitude > 0.05f) Warp(pixels, width, height, meltAmplitude, phaseSeconds, downscale, sigma);
            else Blur(pixels, width, height, sigma);
        }

        /// <summary>WPF BrainDrainCapturePump.cs:431-439,524-529: the gaussian on the small capture.</summary>
        internal static void Blur(byte[] pixels, int width, int height, float sigma)
        {
            if (sigma <= 0.05f) return;
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var src = new SKBitmap(info);
            using var dst = new SKBitmap(info);
            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, src.GetPixels(), checked(width * height * 4));
            using var filter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
            using var paint = new SKPaint { ImageFilter = filter };
            using (var canvas = new SKCanvas(dst))
            {
                canvas.DrawBitmap(src, 0, 0, paint);
                canvas.Flush();
            }
            System.Runtime.InteropServices.Marshal.Copy(dst.GetPixels(), pixels, 0, checked(width * height * 4));
        }

        /// <summary>The melt (see the class remarks): centre scale, blur at <paramref name="sigma"/> (0 = none),
        /// then the truncated whole-pixel displacement.</summary>
        internal void Warp(byte[] pixels, int width, int height, float amplitude, float phaseSeconds, int downscale, float sigma = 0f)
        {
            EnsureNoise();
            var noise = _noise!;
            int length = checked(width * height * 4);
            if (_scratch == null || _scratch.Length < length) _scratch = new byte[length];
            var scaled = _scratch;

            float gutter = BrainDrainLook.Gutter(amplitude);
            float sx = (width + 2f * gutter) / width, sy = (height + 2f * gutter) / height;
            float cx = width * 0.5f, cy = height * 0.5f;
            int maxX = width - 1, maxY = height - 1, stride = width * 4;

            // 1. The capture drawn under the centre scale, nearest (WPF's _meltPaint sets no filter quality).
            for (int y = 0; y < height; y++)
            {
                int ly = Math.Clamp((int)MathF.Floor(cy + (y + 0.5f - cy) / sy), 0, maxY);
                int srcRow = ly * stride, row = y * stride;
                for (int x = 0; x < width; x++)
                {
                    int lx = Math.Clamp((int)MathF.Floor(cx + (x + 0.5f - cx) / sx), 0, maxX);
                    Buffer.BlockCopy(pixels, srcRow + lx * 4, scaled, row + x * 4, 4);
                }
            }
            // 2. The blur runs in the scaled frame, its sigma mapped by the same CTM.
            Blur(scaled, width, height, sigma * sx);

            // 3. The displacement.
            float coverage = BrainDrainLook.TileCoverage(Math.Min(width, height));
            var (dx, dy) = BrainDrainLook.Drift(phaseSeconds, downscale, coverage);
            float tileScale = BrainDrainLook.NoiseTilePx / coverage;   // local px -> tile px
            float ampX = amplitude * sx, ampY = amplitude * sy;
            const int T = BrainDrainLook.NoiseTilePx;
            for (int y = 0; y < height; y++)
            {
                float ty = (cy + (y + 0.5f - cy) / sy - dy) * tileScale - 0.5f;
                int ty0 = (int)MathF.Floor(ty);
                float fy = ty - ty0;
                int ry0 = Wrap(ty0, T) * T * 4, ry1 = Wrap(ty0 + 1, T) * T * 4;
                int row = y * stride;
                for (int x = 0; x < width; x++)
                {
                    float tx = (cx + (x + 0.5f - cx) / sx - dx) * tileScale - 0.5f;
                    int tx0 = (int)MathF.Floor(tx);
                    float fx = tx - tx0;
                    int c0 = Wrap(tx0, T) * 4, c1 = Wrap(tx0 + 1, T) * 4;
                    float w00 = (1 - fx) * (1 - fy), w10 = fx * (1 - fy), w01 = (1 - fx) * fy, w11 = fx * fy;
                    int a00 = ry0 + c0, a10 = ry0 + c1, a01 = ry1 + c0, a11 = ry1 + c1;
                    // The noise layer is 8-bit premultiplied: interpolate, round to bytes, then unpremultiply.
                    int a = (int)(noise[a00 + 3] * w00 + noise[a10 + 3] * w10 + noise[a01 + 3] * w01 + noise[a11 + 3] * w11 + 0.5f);
                    int r = 0, g = 0;
                    if (a > 0)
                    {
                        int pr = (int)(noise[a00 + 2] * w00 + noise[a10 + 2] * w10 + noise[a01 + 2] * w01 + noise[a11 + 2] * w11 + 0.5f);
                        int pg = (int)(noise[a00 + 1] * w00 + noise[a10 + 1] * w10 + noise[a01 + 1] * w01 + noise[a11 + 1] * w11 + 0.5f);
                        r = Math.Min(255, (pr * 255 + a / 2) / a);
                        g = Math.Min(255, (pg * 255 + a / 2) / a);
                    }
                    // Skia: scaleAdj = 0.5 - scale x 0.5, then truncated toward zero.
                    int srcX = x + (int)(ampX / 255f * r + (0.5f - ampX * 0.5f));
                    int srcY = y + (int)(ampY / 255f * g + (0.5f - ampY * 0.5f));
                    if (srcX < 0) srcX = 0; else if (srcX > maxX) srcX = maxX;
                    if (srcY < 0) srcY = 0; else if (srcY > maxY) srcY = maxY;
                    int o = row + x * 4, p = srcY * stride + srcX * 4;
                    pixels[o] = scaled[p];
                    pixels[o + 1] = scaled[p + 1];
                    pixels[o + 2] = scaled[p + 2];
                    pixels[o + 3] = 255;   // frames are opaque (the pump's contract)
                }
            }
        }

        private static int Wrap(int v, int n) { v %= n; return v < 0 ? v + n : v; }

        /// <summary>WPF EnsureNoiseTile: the stitched turbulence raster, built once (it does not depend on the
        /// frame size; the matrix scales it).</summary>
        private void EnsureNoise()
        {
            if (_noise != null) return;
            const int T = BrainDrainLook.NoiseTilePx;
            float freq = BrainDrainLook.NoiseCellsPerTile / T;
            using var shader = SKShader.CreatePerlinNoiseTurbulence(freq, freq * BrainDrainLook.NoiseCellAspect,
                BrainDrainLook.NoiseOctaves, BrainDrainLook.NoiseSeed, new SKSizeI(T, T));
            using var bitmap = new SKBitmap(new SKImageInfo(T, T, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var canvas = new SKCanvas(bitmap))
            using (var paint = new SKPaint { Shader = shader })
            {
                canvas.Clear(SKColors.Transparent);
                canvas.DrawRect(0, 0, T, T, paint);
                canvas.Flush();
            }
            var bytes = new byte[T * T * 4];
            System.Runtime.InteropServices.Marshal.Copy(bitmap.GetPixels(), bytes, 0, bytes.Length);
            var noise = new float[bytes.Length];
            for (int i = 0; i < bytes.Length; i++) noise[i] = bytes[i];
            _noise = noise;
        }
    }
}
