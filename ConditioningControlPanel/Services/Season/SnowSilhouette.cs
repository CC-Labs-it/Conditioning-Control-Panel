using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>
    /// Where snow can actually rest on an element (snow v2, owner 2026-12-01: "instead of snow on each icon, we got
    /// snow on an imaginary line ... the lock icon should be resting on the icon"). The element is rendered once to a
    /// small bitmap and, column by column, the top-most opaque pixel is its ground: a round rail icon gives a dome, the
    /// lock gives its shackle and body, a rounded tile its corners. Rendered when an edge is first seen and again only
    /// when its size changes, never per frame.
    /// </summary>
    internal static class SnowSilhouette
    {
        /// <summary>Alpha (0..255) that counts as solid.</summary>
        public const byte Solid = 90;
        /// <summary>Ground deeper than this below the highest point of the element is ignored (snow never floats
        /// halfway down a tile onto a lower picture).</summary>
        public const float MaxDrop = 40f;

        /// <summary>
        /// Ground per DIP column (local DIP from the element's top), NaN where nothing solid is under the column.
        /// <paramref name="pxPerDip"/> is the bitmap's scale. Lightly smoothed: one-pixel jaggies never show in the cap.
        /// </summary>
        public static float[] FromPixels(ReadOnlySpan<byte> bgra, int w, int h, int stride, float pxPerDip)
        {
            int cols = Math.Max(1, (int)Math.Ceiling(w / pxPerDip));
            var g = new float[cols];
            float top = float.MaxValue;
            for (int c = 0; c < cols; c++)
            {
                int x = Math.Min(w - 1, (int)((c + 0.5f) * pxPerDip));
                g[c] = float.NaN;
                for (int y = 0; y < h; y++)
                {
                    byte a = bgra[y * stride + x * 4 + 3];
                    if (a >= Solid)
                    {
                        // sub-pixel: a half-covered pixel above counts as half a row
                        float frac = y > 0 ? bgra[(y - 1) * stride + x * 4 + 3] / 255f : 0;
                        g[c] = (y - frac) / pxPerDip;
                        break;
                    }
                }
                if (!float.IsNaN(g[c])) top = Math.Min(top, g[c]);
            }
            if (top == float.MaxValue) return g;
            for (int c = 0; c < cols; c++) if (g[c] > top + MaxDrop) g[c] = float.NaN;
            // median of three, then a 1-2-1 blur, both only across solid neighbours
            var m = (float[])g.Clone();
            for (int c = 1; c < cols - 1; c++)
            {
                float a = g[c - 1], b = g[c], d = g[c + 1];
                if (float.IsNaN(a) || float.IsNaN(b) || float.IsNaN(d)) continue;
                m[c] = Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), d));
            }
            for (int c = 0; c < cols; c++)
            {
                if (float.IsNaN(m[c])) { g[c] = float.NaN; continue; }
                float s = m[c] * 2, n = 2;
                if (c > 0 && !float.IsNaN(m[c - 1])) { s += m[c - 1]; n++; }
                if (c < cols - 1 && !float.IsNaN(m[c + 1])) { s += m[c + 1]; n++; }
                g[c] = s / n;
            }
            return g;
        }

        /// <summary>Render the element (its own box, no outer transform) and read its ground. Null when it draws nothing.</summary>
        public static float[]? Measure(FrameworkElement fe)
        {
            try
            {
                double w = fe.ActualWidth, h = Math.Min(fe.ActualHeight, MaxDrop + 120);
                if (w < 1 || h < 1 || w > 4000) return null;
                int pw = (int)Math.Ceiling(w), ph = (int)Math.Ceiling(h);
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    var brush = new VisualBrush(fe)
                    {
                        Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top,
                        ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, w, h),
                        ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, w, h),
                    };
                    dc.DrawRectangle(brush, null, new Rect(0, 0, w, h));
                }
                var rtb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                int stride = pw * 4;
                var px = new byte[stride * ph];
                rtb.CopyPixels(px, stride, 0);
                var g = FromPixels(px, pw, ph, stride, 1f);
                foreach (var v in g) if (!float.IsNaN(v)) return g;
                return null;
            }
            catch { return null; }
        }
    }
}
