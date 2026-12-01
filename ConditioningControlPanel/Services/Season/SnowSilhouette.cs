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
        /// <summary>A rise in alpha from one row to the next (0..255) that counts as an element's own edge.</summary>
        public const int Step = 40;
        /// <summary>Ground deeper than this below the highest point of the element is ignored (snow never floats
        /// halfway down a tile onto a lower picture).</summary>
        public const float MaxDrop = 40f;

        /// <summary>
        /// Ground per DIP column (local DIP from the element's top), NaN where nothing solid is under the column.
        /// <paramref name="pxPerDip"/> is the bitmap's scale. Lightly smoothed: one-pixel jaggies never show in the cap.
        /// </summary>
        public static float[] FromPixels(ReadOnlySpan<byte> bgra, int w, int h, int stride, float pxPerDip, float gain = 1f)
        {
            int cols = Math.Max(1, (int)Math.Ceiling(w / pxPerDip));
            var g = new float[cols];
            float top = float.MaxValue;
            for (int c = 0; c < cols; c++)
            {
                int x = Math.Min(w - 1, (int)((c + 0.5f) * pxPerDip));
                g[c] = float.NaN;
                // the visible top is the first SHARP step in alpha going down the column: a glow, a soft shadow or a
                // faint plate above the tile ramps up a few levels a row and is passed over, the tile's own edge is
                // a jump. A column with no sharp step (soft art) falls back to the first solid pixel.
                int soft = -1, prev = 0;
                for (int y = 0; y < h; y++)
                {
                    int a = Math.Min(255, (int)(bgra[y * stride + x * 4 + 3] * gain));
                    if (a - prev >= Step && a >= Solid / 2)
                    {
                        // sub-pixel: an antialiased row counts for the share it covers
                        int below = y + 1 < h ? Math.Min(255, (int)(bgra[(y + 1) * stride + x * 4 + 3] * gain)) : a;
                        float frac = below > a + 8 && prev < 8 ? 1f - a / (float)below : 0;
                        g[c] = (y + frac) / pxPerDip;
                        soft = -2;
                        break;
                    }
                    if (soft < 0 && a >= Solid) soft = y;
                    else if (soft >= 0 && y > soft + 14) break;   // soft art: its own top, never a label far below
                    prev = a;
                }
                if (soft >= 0)
                {
                    float frac = soft > 0 ? Math.Min(255, bgra[(soft - 1) * stride + x * 4 + 3] * gain) / 255f : 0;
                    g[c] = (soft - frac) / pxPerDip;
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

        /// <summary>Strongest alpha of the last measured element (0 = it drew nothing).</summary>
        public static int LastMaxAlpha;
#if DEBUG
        /// <summary>Desk trace: the alpha down two columns of each measured element.</summary>
        public static Action<string>? DebugColumn;
#endif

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
                    // A VisualBrush's absolute Viewbox is in the element's OUTER space: its layout offset inside its
                    // parent and its own transform are part of it. Asking for (0,0,w,h) read the right pixels only
                    // for an element sitting at its parent's origin (the first card of a grid, the first rail
                    // door) and an empty patch for every other one, which then got a flat cap on its box top
                    // (owner 2026-12-01: "the snow is still on those imaginary lines"). Ask for the box where it
                    // really is, and map it back onto w x h.
                    var box = new Rect(0, 0, w, h);
                    var tf = VisualTreeHelper.GetTransform(fe);
                    if (tf != null && !tf.Value.IsIdentity) box = tf.TransformBounds(box);
                    var off = VisualTreeHelper.GetOffset(fe);
                    box.Offset(off.X, off.Y);
                    var brush = new VisualBrush(fe)
                    {
                        Stretch = Stretch.Fill, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top,
                        ViewboxUnits = BrushMappingMode.Absolute, Viewbox = box,
                        ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, w, h),
                    };
                    dc.DrawRectangle(brush, null, new Rect(0, 0, w, h));
                }
                var rtb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                int stride = pw * 4;
                var px = new byte[stride * ph];
                rtb.CopyPixels(px, stride, 0);
                // an element caught part-way through a fade still shows its outline: read it against its own
                // strongest pixel instead of calling a half-faded tile empty
                int maxA = 0;
                for (int i = 3; i < px.Length; i += 4) if (px[i] > maxA) maxA = px[i];
                LastMaxAlpha = maxA;
                if (maxA < 24) return null;
                var g = FromPixels(px, pw, ph, stride, 1f, maxA >= 200 ? 1f : 255f / maxA);
#if DEBUG
                if (DebugColumn != null)
                {
                    var sb = new System.Text.StringBuilder();
                    foreach (double fx in new[] { 0.5, 0.2 })
                    {
                        int x = Math.Min(pw - 1, (int)(pw * fx));
                        sb.Append($" col{x}:");
                        for (int y = 0; y < Math.Min(ph, 44); y++) sb.Append(px[y * stride + x * 4 + 3]).Append(' ');
                    }
                    DebugColumn(sb.ToString());
                }
#endif
                foreach (var v in g) if (!float.IsNaN(v)) { MarkWords(fe, g); return g; }
                return null;
            }
            catch { return null; }
        }

        /// <summary>How much of its cap a column whose ground is a word keeps (owner 2026-12-01: "less amount of snow
        /// on words for readability"): a light dusting, never a drift over the letters.</summary>
        public const float OnWords = 0.18f;

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<float[], float[]> WordScale = new();

        /// <summary>Per-column hold scale for a measured ground (1 = full, <see cref="OnWords"/> over text), or null.</summary>
        public static float[]? HoldScale(float[] ground) => WordScale.TryGetValue(ground, out var s) ? s : null;

        /// <summary>Columns whose ground lands inside a visible text run (a TextBlock under the element) hold only a
        /// dusting, so a card without a solid top never buries its title.</summary>
        private static void MarkWords(FrameworkElement fe, float[] g)
        {
            float[]? scale = null;
            var stack = new System.Collections.Generic.Stack<(DependencyObject Node, int Depth)>();
            stack.Push((fe, 0));
            int seen = 0;
            while (stack.Count > 0 && seen < 600)
            {
                var (node, depth) = stack.Pop();
                seen++;
                if (node is System.Windows.Controls.TextBlock tb && tb.IsVisible && tb.ActualWidth > 0 && tb.ActualHeight > 0)
                {
                    Rect r;
                    try { r = tb.TransformToVisual(fe).TransformBounds(new Rect(0, 0, tb.ActualWidth, tb.ActualHeight)); }
                    catch { continue; }
                    int c0 = Math.Max(0, (int)Math.Floor(r.Left)), c1 = Math.Min(g.Length - 1, (int)Math.Ceiling(r.Right));
                    for (int c = c0; c <= c1; c++)
                    {
                        float y = g[c];
                        if (float.IsNaN(y) || y < r.Top - 3 || y > r.Bottom) continue;
                        scale ??= Fill1(g.Length);
                        scale[c] = OnWords;
                    }
                    continue;
                }
                if (depth >= 40) continue;
                int n = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < n; i++) stack.Push((VisualTreeHelper.GetChild(node, i), depth + 1));
            }
            if (scale != null) WordScale.AddOrUpdate(g, scale);
        }

        private static float[] Fill1(int n) { var a = new float[n]; Array.Fill(a, 1f); return a; }
    }
}
