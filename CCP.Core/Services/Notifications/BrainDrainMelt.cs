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
    /// <para>Works on any frame source: plain opaque BGRA bytes in, premultiplied BGRA out (opaque inside, thinning
    /// to transparent at the edges as WPF's Decal blur onto a transparent surface does). WPF draws the raw capture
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
        private int[]? _columns;

        /// <summary>Blur (and melt) <paramref name="pixels"/> in place: opaque BGRA in, premultiplied out, <paramref name="width"/> x
        /// <paramref name="height"/>. <paramref name="meltAmplitude"/> at or under 0.05 is a plain blur (WPF's
        /// own threshold), and a sigma at or under 0.05 skips the gaussian but still warps, as WPF does.
        /// <paramref name="noiseShortEdge"/> sizes the melt's noise cells: WPF's one pump sizes them off its FIRST
        /// monitor's capture for every monitor (BrainDrainCapturePump.cs:659, <c>slots[0]</c>); 0 = this frame's own.</summary>
        internal void Apply(byte[] pixels, int width, int height, float sigma, bool melt, float meltAmplitude,
                            float phaseSeconds, int downscale, int noiseShortEdge = 0)
        {
            if (width <= 0 || height <= 0) return;
            if (melt && meltAmplitude > 0.05f) Warp(pixels, width, height, meltAmplitude, phaseSeconds, downscale, sigma, noiseShortEdge);
            else Blur(pixels, width, height, sigma);
        }

        /// <summary>WPF BrainDrainCapturePump.cs:402, 439, 511, 527: the gaussian on the small capture, drawn with
        /// <c>SKImageFilter.CreateBlur(sigma, sigma)</c> (Skia's default Decal tile mode) onto a premultiplied surface
        /// cleared to transparent. Outside the frame there is nothing, so the blurred frame thins toward the monitor
        /// edges and the real screen shows through there more. In and out are premultiplied BGRA; an opaque capture
        /// comes back opaque inside and partly transparent within about three sigma of an edge.</summary>
        internal static void Blur(byte[] pixels, int width, int height, float sigma)
        {
            if (sigma <= 0.05f) return;
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var src = new SKBitmap(info);
            using var dst = new SKBitmap(info);
            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, src.GetPixels(), checked(width * height * 4));
            using var filter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Decal);
            using var paint = new SKPaint { ImageFilter = filter };
            using (var canvas = new SKCanvas(dst))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.DrawBitmap(src, 0, 0, paint);
                canvas.Flush();
            }
            System.Runtime.InteropServices.Marshal.Copy(dst.GetPixels(), pixels, 0, checked(width * height * 4));
        }

        /// <summary>The melt (see the class remarks): centre scale, blur at <paramref name="sigma"/> (0 = none),
        /// then the truncated whole-pixel displacement.</summary>
        internal void Warp(byte[] pixels, int width, int height, float amplitude, float phaseSeconds, int downscale, float sigma = 0f,
                           int noiseShortEdge = 0)
        {
            EnsureNoise();
            var noise = _noise!;

            float gutter = BrainDrainLook.Gutter(amplitude);
            float sx = (width + 2f * gutter) / width, sy = (height + 2f * gutter) / height;
            float cx = width * 0.5f, cy = height * 0.5f;
            float scaledSigma = sigma * sx;
            // WPF's image under the centre scale reaches the gutter past every frame edge, and the Decal blur and the
            // displacement both read transparent beyond it. The scaled picture is laid out on a margin wide enough for
            // the gutter and three sigma, so its edge and the blur's fall where WPF's do (mostly off-frame).
            int pad = (int)MathF.Ceiling(gutter + 3f * Math.Max(0f, scaledSigma)) + 2;
            int pw = width + 2 * pad, ph = height + 2 * pad;
            int length = checked(pw * ph * 4);
            if (_scratch == null || _scratch.Length < length) _scratch = new byte[length];
            var scaled = _scratch;

            // 1. The capture drawn under the centre scale, nearest (WPF's _meltPaint sets no filter quality);
            //    transparent where the scaled image does not reach. Whole pixels move as one 32-bit word.
            if (_columns == null || _columns.Length < pw) _columns = new int[pw];
            var columns = _columns;
            for (int u = 0; u < pw; u++)
            {
                float fx = cx + (u - pad + 0.5f - cx) / sx;
                columns[u] = fx < 0 || fx >= width ? -1 : (int)fx;
            }
            var frameWords = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(pixels.AsSpan(0, checked(width * height * 4)));
            var scaledWords = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(scaled.AsSpan(0, length));
            for (int v = 0; v < ph; v++)
            {
                float fy = cy + (v - pad + 0.5f - cy) / sy;
                var dstRow = scaledWords.Slice(v * pw, pw);
                if (fy < 0 || fy >= height) { dstRow.Clear(); continue; }
                var srcRow = frameWords.Slice((int)fy * width, width);
                for (int u = 0; u < pw; u++)
                {
                    int lx = columns[u];
                    dstRow[u] = lx < 0 ? 0u : srcRow[lx];
                }
            }
            // 2. The blur runs in the scaled frame (Decal, as WPF's), its sigma mapped by the same CTM.
            Blur(scaled, pw, ph, scaledSigma);   // reads and writes the first pw x ph x 4 bytes only

            // 3. The displacement.
            float coverage = BrainDrainLook.TileCoverage(noiseShortEdge > 0 ? noiseShortEdge : Math.Min(width, height));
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
                int row = y * width;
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
                    int srcX = x + pad + (int)(ampX / 255f * r + (0.5f - ampX * 0.5f));
                    int srcY = y + pad + (int)(ampY / 255f * g + (0.5f - ampY * 0.5f));
                    // Skia's displacement reads transparent outside its input; inside, the premultiplied pixel as is.
                    frameWords[row + x] = (uint)srcX >= (uint)pw || (uint)srcY >= (uint)ph ? 0u : scaledWords[srcY * pw + srcX];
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
