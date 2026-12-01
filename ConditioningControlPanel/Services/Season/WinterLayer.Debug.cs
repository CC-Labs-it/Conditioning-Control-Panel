#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>
    /// DEBUG-only desk proof for the settled snow (env CCP_SNOW_TRACE = a file): pictures of the whole window with
    /// the snow layer in it, shortly after the window shows and again later, a copy with every edge's box top (green)
    /// and measured ground (red) drawn over it, and enlarged crops of a few tiles and rail icons. Release never builds it.
    /// </summary>
    public sealed partial class WinterLayer
    {
        private double _shownAt = -1;
        private int _dumpN;
        private static readonly double[] DumpAt = { 0.3, 1.5, 4, 10 };

        private void DumpWhenDue(double now)
        {
            if (!Trace.On || _w <= 0) return;
            SnowSilhouette.DebugColumn ??= s => Trace.Line("     " + s);
            if (_shownAt < 0) { _shownAt = now; Trace.Line($"{now:F2} {_kind} first tick with a size {_w:F0}x{_h:F0} edges={_scene.Ledges.Count}"); }
            if (_dumpN < DumpAt.Length && now - _shownAt >= DumpAt[_dumpN])
            {
                string tag = "t" + DumpAt[_dumpN].ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
                _dumpN++;
                try { DumpPicture(tag, now); } catch (Exception ex) { Trace.Line("dump failed: " + ex.Message); }
            }
        }

        private void DumpPicture(string tag, double now)
        {
            string file = Trace.File!;
            string stem = Path.Combine(Path.GetDirectoryName(file) ?? ".", Path.GetFileNameWithoutExtension(file) + "-" + _kind + "-" + tag);
            double w = _root.ActualWidth, h = _root.ActualHeight;
            if (w < 1 || h < 1) return;
            int pw = (int)Math.Ceiling(w), ph = (int)Math.Ceiling(h);

            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, w, h));
                dc.DrawRectangle(new VisualBrush(_root)
                {
                    Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top,
                    ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, w, h),
                    ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, w, h),
                }, null, new Rect(0, 0, w, h));
            }
            var plain = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
            plain.Render(dv);
            Save(plain, stem + ".png");

            var red = new Pen(Brushes.Red, 1); var green = new Pen(Brushes.Lime, 1);
            var dv2 = new DrawingVisual();
            int shown = 0, withCap = 0;
            using (var dc = dv2.RenderOpen())
            {
                dc.DrawImage(plain, new Rect(0, 0, pw, ph));
                foreach (var l in _scene.Ledges)
                {
                    if (!l.Shown || l.Occluded) continue;
                    shown++; if (l.Cap != null) withCap++;
                    dc.DrawLine(green, new Point(l.X0, l.Y), new Point(l.X1, l.Y));
                    Point? prev = null;
                    for (int c = 0; c < l.N; c++)
                    {
                        float g = l.G(c);
                        if (float.IsNaN(g)) { prev = null; continue; }
                        var p = new Point(l.X0 + c * l.CellW, l.Y + g);
                        if (prev != null) dc.DrawLine(red, prev.Value, p);
                        prev = p;
                    }
                }
            }
            var lines = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
            lines.Render(dv2);
            Save(lines, stem + "-lines.png");
            Trace.Line($"{now:F2} dump {tag}: ledges shown={shown} with cap picture={withCap} aCaps={_aCaps:F2} -> {stem}.png");

            // crops, three times enlarged, of the plain picture and of the one with lines: a spread of edges by size
            var pick = new List<SnowLedge>();
            foreach (var l in _scene.Ledges) if (l.Shown && !l.Occluded) pick.Add(l);
            pick.Sort((a, b) => (a.Y * 10000 + a.X0).CompareTo(b.Y * 10000 + b.X0));
            int step = Math.Max(1, pick.Count / 8), n = 0;
            for (int i = 0; i < pick.Count && n < 9; i += step, n++)
            {
                var l = pick[i];
                var r = new Int32Rect((int)Math.Max(0, l.X0 - 14), (int)Math.Max(0, l.Y - 34), 0, 0);
                r.Width = (int)Math.Min(pw - r.X, l.Width + 28);
                r.Height = (int)Math.Min(ph - r.Y, Math.Min(l.Rh, 70) + 44);
                if (r.Width < 4 || r.Height < 4) continue;
                string name = (l.Key as FrameworkElement)?.Name;
                if (string.IsNullOrEmpty(name)) name = l.Key?.GetType().Name ?? "edge";
                Save(Zoom(new CroppedBitmap(plain, r)), $"{stem}-crop{n}-{name}.png");
                Save(Zoom(new CroppedBitmap(lines, r)), $"{stem}-crop{n}-{name}-lines.png");
            }
        }

        private static BitmapSource Zoom(BitmapSource src)
        {
            var dv = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.NearestNeighbor);
            using (var dc = dv.RenderOpen()) dc.DrawImage(src, new Rect(0, 0, src.PixelWidth * 3, src.PixelHeight * 3));
            var rtb = new RenderTargetBitmap(src.PixelWidth * 3, src.PixelHeight * 3, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            return rtb;
        }

        private static void Save(BitmapSource bmp, string path)
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var fs = File.Create(path);
            enc.Save(fs);
        }
    }
}
#endif
