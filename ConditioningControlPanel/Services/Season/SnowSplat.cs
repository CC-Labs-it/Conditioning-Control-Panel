using System;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>
    /// Fine snow drawn straight into the surface's pixels (snow v2, owner 2026-12-01: "the snow seems to flicker ...
    /// the particles are still not fine enough"). A 1 to 2 px flake drawn as a squeezed sprite samples its blob at a
    /// different spot every frame as it drifts across the pixel grid, so its brightness pumps: on screen that is a
    /// twinkle over the whole snowfall. Here every dot is a small soft kernel whose weights are normalised to the
    /// same total light wherever it sits, so a drifting flake keeps its brightness to the pixel.
    /// </summary>
    internal sealed class SnowSplat
    {
        private SKPixmap? _pm;
        private int _w, _h, _stride;
        private float _ppd;
        private readonly float[] _wts = new float[64];
        public int Drawn;

        /// <summary>Start drawing into the canvas's own pixels. False when the surface is not a raster one.</summary>
        public bool Begin(SKSurface surface, SKCanvas cv)
        {
            cv.Flush();
            _pm = surface.PeekPixels();
            if (_pm == null || _pm.ColorType != SKColorType.Bgra8888) { _pm = null; return false; }
            _w = _pm.Width; _h = _pm.Height; _stride = _pm.RowBytes / 4;
            var m = cv.TotalMatrix;
            _ppd = m.ScaleX;
            return _ppd > 0;
        }

        public void End() { _pm?.Dispose(); _pm = null; }

        private Span<uint> Pixels()
        {
            var ro = _pm!.GetPixelSpan();
            return MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(MemoryMarshal.Cast<byte, uint>(ro)), _stride * _h);
        }

        /// <summary>One soft dot at layer DIP (x, y), <paramref name="diamDip"/> across, white-ish tint, 0..1 alpha.</summary>
        public void Dot(float x, float y, float diamDip, float alpha, byte r, byte g, byte b)
        {
            if (_pm == null || alpha <= 0.004f) return;
            float px = x * _ppd, py = y * _ppd, d = Math.Max(0.6f, diamDip * _ppd);
            // a kernel at least about 2 px wide, so even the finest dot spreads its light over neighbours smoothly
            float R = Math.Max(1.35f, d * 0.75f);
            int x0 = (int)MathF.Floor(px - R), x1 = (int)MathF.Ceiling(px + R);
            int y0 = (int)MathF.Floor(py - R), y1 = (int)MathF.Ceiling(py + R);
            if (x1 < 0 || y1 < 0 || x0 >= _w || y0 >= _h) return;
            int kw = x1 - x0 + 1, kh = y1 - y0 + 1;
            if (kw * kh > _wts.Length) { R = 3.4f; x0 = (int)MathF.Floor(px - R); x1 = x0 + 7; y0 = (int)MathF.Floor(py - R); y1 = y0 + 7; kw = 8; kh = 8; }
            float r2 = R * R, sum = 0;
            for (int j = 0; j < kh; j++)
            {
                float dy = y0 + j + 0.5f - py;
                for (int i = 0; i < kw; i++)
                {
                    float dx = x0 + i + 0.5f - px, q = 1 - (dx * dx + dy * dy) / r2;
                    float wv = q > 0 ? q * q : 0;
                    _wts[j * kw + i] = wv; sum += wv;
                }
            }
            if (sum <= 0) return;
            // total light = alpha times the dot's area (at least a pixel's worth for the visible ones)
            float mass = alpha * Math.Max(0.35f, MathF.PI * d * d * 0.25f);
            float k = mass / sum;
            var pix = Pixels();
            for (int j = 0; j < kh; j++)
            {
                int yy = y0 + j;
                if (yy < 0 || yy >= _h) continue;
                int row = yy * _stride;
                for (int i = 0; i < kw; i++)
                {
                    int xx = x0 + i;
                    if (xx < 0 || xx >= _w) continue;
                    float a = _wts[j * kw + i] * k;
                    if (a <= 0.002f) continue;
                    if (a > alpha) a = alpha;
                    ref uint p = ref pix[row + xx];
                    uint v = p;
                    float inv = 1 - a;
                    uint db = v & 0xFF, dg = (v >> 8) & 0xFF, dr = (v >> 16) & 0xFF, da = v >> 24;
                    uint nb = (uint)(b * a + db * inv + 0.5f), ng = (uint)(g * a + dg * inv + 0.5f);
                    uint nr = (uint)(r * a + dr * inv + 0.5f), na = (uint)(255 * a + da * inv + 0.5f);
                    p = Math.Min(255u, nb) | Math.Min(255u, ng) << 8 | Math.Min(255u, nr) << 16 | Math.Min(255u, na) << 24;
                }
            }
            Drawn++;
        }
    }
}
