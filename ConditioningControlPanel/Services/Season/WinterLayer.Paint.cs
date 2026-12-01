using System;
using System.Collections.Generic;
using System.Windows;
using SkiaSharp;
using SkiaSharp.Views.Desktop;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>
    /// Drawing for <see cref="WinterLayer"/>, ported from the mockup's frame() / drawCap / drawString / drawHat / drawXtal.
    /// Order: frost, far dust, settled snow, light strings, then the snow in front (SnowScene).
    /// SKIA STRETCH TRAP (AGENTS.md): every bitmap here is small, Bgra8888 premul and drawn with Low filtering.
    /// </summary>
    public sealed partial class WinterLayer
    {
        private static readonly SKColor[] BulbColours =
        {
            SKColor.Parse("#ff5fae"), SKColor.Parse("#ffd36b"), SKColor.Parse("#7ff0c8"), SKColor.Parse("#bfe3ff"), SKColor.Parse("#c39bff"),
        };

        private SKImage[]? _glow;
        private SKBitmap?[] _frost = new SKBitmap?[4];
        private float _frostSize;
        // Refreeze (owner 2026-12-01: a wiped corner never came back). _frost is what is drawn, _frostSrc the
        // untouched frost, _wipe a coarse 0..255 hole mask per corner that the pointer raises and time lowers.
        private readonly SKBitmap?[] _frostSrc = new SKBitmap?[4];
        private readonly byte[]?[] _wipe = new byte[]?[4];
        private readonly double[] _wipedAt = new double[4];
        private readonly bool[] _holed = new bool[4];
        private double _healAcc;
        private SKBitmap? _wipeBmp;
        /// <summary>Mask cells per side: one cell is 4 DIP of the 300 DIP corner.</summary>
        private const int WipeCells = 75;
        /// <summary>Seconds after the last wipe in a corner before it starts to freeze over again.</summary>
        internal const double RefreezeDelaySecs = 4.0;
        /// <summary>Seconds a fully wiped hole takes to freeze over completely, once it starts.</summary>
        internal const double RefreezeSecs = 30.0;

        private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
        private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
        private readonly SKPaint _img = new() { FilterQuality = SKFilterQuality.Low, IsAntialias = false };
        private readonly SKPath _path = new();

        // ---------------- light strings ----------------

        internal sealed class Bulb { public float X, Y, Ang, Ph, Sp; public int C; }
        internal sealed class LightString
        {
            public SKPoint[] Wire = Array.Empty<SKPoint>();
            public List<Bulb> Bulbs = new();
            /// <summary>Boxes the wire is clipped out of, so the string seems to pass behind what sits there.</summary>
            public List<SKRect> Gaps = new();
        }
        private readonly List<LightString> _strings = new();
        private bool _stringsDirty = true;

        /// <summary>How far round a keep-clear box the wire is cut (DIP).</summary>
        internal const float GapPad = 2f;

        /// <summary>
        /// Everything one bulb paints, lamp and the brightest part of its glow, in layer DIP: the socket and lamp hang
        /// down to about 13 P below the wire, and the glow sprite is centred on the lamp, strong to a third of its 26 P
        /// radius and faint past that. A bulb whose footprint meets a keep-clear box is left off the string.
        /// </summary>
        internal static SKRect BulbFootprint(float x, float y) => new(x - 15 * P, y - 5 * P, x + 15 * P, y + 30 * P);

        /// <summary>
        /// One light string from x0 to x1, hanging <paramref name="sag"/> at the middle of each of its <paramref name="seg"/>
        /// spans, five bulbs a span. <paramref name="clear"/> are boxes nothing may be hung in front of (owner 2026-12-01:
        /// "there is a light right in front of emi croupier"): a bulb whose <see cref="BulbFootprint"/> meets one is left
        /// out, and the wire is clipped out of the box grown by <see cref="GapPad"/>, so it passes behind her. The random
        /// twinkle of every other bulb is the same with or without a gap.
        /// </summary>
        internal static LightString MakeString(float x0, float x1, float y, float sag, int seg, int seed, IReadOnlyList<SKRect>? clear = null)
        {
            var r = new Random(seed);
            var s = new LightString();
            if (clear != null)
                foreach (var c in clear)
                    if (!c.IsEmpty) s.Gaps.Add(SKRect.Inflate(c, GapPad, GapPad));
            var wire = new List<SKPoint>();
            float w = (x1 - x0) / seg;
            for (int si = 0; si < seg; si++)
            {
                float xa = x0 + si * w;
                for (int j = 0; j <= 16; j++) { float t = j / 16f; wire.Add(new SKPoint(xa + t * w, y + sag * 4 * t * (1 - t))); }
                for (int b = 0; b < 5; b++)
                {
                    float t = (b + 0.5f) / 5;
                    var bulb = new Bulb
                    {
                        X = xa + t * w, Y = y + sag * 4 * t * (1 - t),
                        Ang = MathF.Atan(sag * 4 * (1 - 2 * t) / w) * 0.8f,
                        C = (si * 5 + b) % 5, Ph = (float)(r.NextDouble() * 6.28), Sp = 1 + (float)r.NextDouble() * 1.4f,
                    };
                    var foot = BulbFootprint(bulb.X, bulb.Y);
                    bool blocked = false;
                    foreach (var g in s.Gaps) if (g.IntersectsWith(foot)) { blocked = true; break; }
                    if (!blocked) s.Bulbs.Add(bulb);
                }
            }
            s.Wire = wire.ToArray();
            return s;
        }

        private void RebuildStrings()
        {
            _stringsDirty = false;
            _strings.Clear();
            if (_w <= 0) return;
            // the window top: along the panel's title bar underline, or the launcher's very top; it leaves a gap where
            // the Sparkles wallet pill (croupier EMI, SHOP, the number) sits under it (its box, read each tick, follows layout)
            float topY = !_topBar.IsEmpty ? (float)_topBar.Bottom - 1 : 2 * P;
            var clear = _wallet.IsEmpty ? null
                : new[] { SKRect.Create((float)_wallet.X, (float)_wallet.Y, (float)_wallet.Width, (float)_wallet.Height) };
            _strings.Add(MakeString(0, _w, topY, 22 * P, Math.Max(3, (int)Math.Round(_w / 230.0)), 11, clear));
            if (!_marquee.IsEmpty && _marquee.Width > 120)
            {
                bool panel = _kind == WinterWindowKind.Panel;
                float y = panel ? (float)_marquee.Bottom - 2 : (float)_marquee.Top;
                _strings.Add(MakeString((float)_marquee.Left, (float)_marquee.Right, y, (panel ? 10 : 12) * P,
                    Math.Max(3, (int)Math.Round(_marquee.Width / 190.0)), 23));
            }
        }

        // ---------------- sprites + frost ----------------

        private static SKImage RadialSprite(SKColor inner, SKColor mid, SKColor outer, float innerR, float midStop)
        {
            var info = new SKImageInfo(64, 64, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surf = SKSurface.Create(info);
            using var p = new SKPaint { IsAntialias = true };
            using var sh = SKShader.CreateRadialGradient(new SKPoint(32, 32), 32, new[] { inner, mid, outer },
                new[] { innerR / 32f, midStop, 1f }, SKShaderTileMode.Clamp);
            p.Shader = sh;
            surf.Canvas.Clear(SKColors.Transparent);
            surf.Canvas.DrawRect(0, 0, 64, 64, p);
            return surf.Snapshot();
        }

        private void EnsureArt()
        {
            if (_glow == null)
            {
                _glow = new SKImage[BulbColours.Length];
                for (int i = 0; i < BulbColours.Length; i++)
                {
                    var c = BulbColours[i];
                    _glow[i] = RadialSprite(c, c.WithAlpha(0x88), c.WithAlpha(0), 0, 0.35f);
                }
            }
            if (_frost[0] == null) BuildFrost();
        }

        /// <summary>Corner order: top-left, top-right, bottom-left, bottom-right. Each bitmap is 1 px per DIP.</summary>
        private void BuildFrost()
        {
            _frostSize = 300 * P;
            int n = (int)Math.Ceiling(_frostSize);
            var r = new Random(7);
            for (int k = 0; k < 4; k++)
            {
                var bmp = new SKBitmap(new SKImageInfo(n, n, SKColorType.Bgra8888, SKAlphaType.Premul));
                using var cv = new SKCanvas(bmp);
                cv.Clear(SKColors.Transparent);
                float cx = (k % 2 == 0) ? 0 : n, cy = (k < 2) ? 0 : n;
                using (var p = new SKPaint { IsAntialias = true })
                using (var sh = SKShader.CreateRadialGradient(new SKPoint(cx, cy), 300 * P,
                    new[] { new SKColor(214, 235, 255, 102), new SKColor(200, 225, 255, 31), new SKColor(200, 225, 255, 0) },
                    new[] { 0f, 0.45f, 1f }, SKShaderTileMode.Clamp))
                {
                    p.Shader = sh;
                    cv.DrawRect(0, 0, n, n, p);
                }
                using var line = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
                float baseAng = MathF.Atan2(n / 2f - cy, n / 2f - cx);
                void Branch(float x, float y, float a, float len, int d)
                {
                    float px = x, py = y; float step = 6 * P; int steps = (int)(len / step);
                    for (int s = 0; s < steps; s++)
                    {
                        a += (float)(r.NextDouble() - 0.5) * 0.28f;
                        float nx = px + MathF.Cos(a) * step, ny = py + MathF.Sin(a) * step;
                        float dist = MathF.Sqrt((nx - cx) * (nx - cx) + (ny - cy) * (ny - cy));
                        float al = Math.Max(0, 0.22f * (1 - dist / (320 * P)));   // owner 2026-12-01: cracks too strong (was 0.42)
                        line.Color = new SKColor(240, 248, 255, (byte)(al * 255));
                        line.StrokeWidth = (d > 1 ? 1.0f : 0.7f) * P;
                        cv.DrawLine(px, py, nx, ny, line);
                        if (d > 0 && r.NextDouble() < 0.2)
                            Branch(nx, ny, a + (r.NextDouble() < 0.5 ? 1 : -1) * 1.05f, len * 0.32f * (1 - (float)s / steps), d - 1);
                        px = nx; py = ny;
                    }
                }
                for (int j = 0; j < 22; j++)
                    Branch(cx + (float)(r.NextDouble() - 0.5) * 40 * P, cy + (float)(r.NextDouble() - 0.5) * 40 * P,
                        baseAng + (float)(r.NextDouble() - 0.5) * 1.7f, SnowLedge.Rnd(r, 50, 280) * P, 3);
                cv.Flush();
                _frostSrc[k] = bmp;
                _frost[k] = bmp.Copy();
                _wipe[k] = new byte[WipeCells * WipeCells];
                _holed[k] = false;
            }
        }

        private SKRect FrostRect(int k) =>
            SKRect.Create(k % 2 == 0 ? 0 : _w - _frostSize, k < 2 ? 0 : _h - _frostSize, _frostSize, _frostSize);

        private static SKPoint FrostCorner(int k, float w, float h) => new(k % 2 == 0 ? 0 : w, k < 2 ? 0 : h);

        /// <summary>The mouse wipes a hole in the frost (mockup: 38 px destination-out). Returns true when it touched any.</summary>
        private bool WipeFrost(float x, float y)
        {
            if (_frost[0] == null) return false;
            bool any = false;
            for (int k = 0; k < 4; k++)
            {
                var rect = FrostRect(k);
                float rad = 38 * P;
                if (x < rect.Left - rad || x > rect.Right + rad || y < rect.Top - rad || y > rect.Bottom + rad) continue;
                var mask = _wipe[k];
                if (mask == null) continue;
                float cell = _frostSize / WipeCells;
                float lx = (x - rect.Left) / cell, ly = (y - rect.Top) / cell, rc = rad / cell;
                int x0 = Math.Max(0, (int)(lx - rc)), x1 = Math.Min(WipeCells - 1, (int)(lx + rc) + 1);
                int y0 = Math.Max(0, (int)(ly - rc)), y1 = Math.Min(WipeCells - 1, (int)(ly + rc) + 1);
                bool changed = false;
                for (int cy = y0; cy <= y1; cy++)
                    for (int cx = x0; cx <= x1; cx++)
                    {
                        float dx = cx + 0.5f - lx, dy = cy + 0.5f - ly;
                        float d = MathF.Sqrt(dx * dx + dy * dy) / rc;
                        if (d >= 1) continue;
                        // soft rim: a full hole in the middle, feathered over the outer third
                        byte v = (byte)(255 * Math.Clamp((1 - d) * 3f, 0f, 1f));
                        int i = cy * WipeCells + cx;
                        if (v > mask[i]) { mask[i] = v; changed = true; }
                    }
                if (!changed) continue;
                _wipedAt[k] = Now;
                _holed[k] = true;
                ComposeFrost(k);
                any = true;
            }
            return any;
        }

        /// <summary>
        /// The refreeze: once a corner has gone RefreezeDelaySecs without a wipe, every hole in it fills back
        /// in at the same slow rate (RefreezeSecs for a full hole). Recomposes about five times a second at
        /// most. Returns true when the frost changed and wants a repaint.
        /// </summary>
        private bool HealFrost(double now, double dt)
        {
            _healAcc += dt;
            if (_healAcc < 0.2) return false;
            double step = _healAcc;
            _healAcc = 0;
            bool any = false;
            for (int k = 0; k < 4; k++)
            {
                if (!_holed[k] || now - _wipedAt[k] < RefreezeDelaySecs) continue;
                var mask = _wipe[k];
                if (mask == null) { _holed[k] = false; continue; }
                int dec = Math.Max(1, (int)Math.Round(255 * step / RefreezeSecs));
                bool left = false;
                for (int i = 0; i < mask.Length; i++)
                {
                    if (mask[i] == 0) continue;
                    mask[i] = (byte)Math.Max(0, mask[i] - dec);
                    if (mask[i] > 0) left = true;
                }
                _holed[k] = left;
                ComposeFrost(k);
                any = true;
            }
            return any;
        }

        /// <summary>Drawn frost for corner k = the untouched frost with the hole mask cut out of it.</summary>
        private void ComposeFrost(int k)
        {
            var src = _frostSrc[k]; var dst = _frost[k]; var mask = _wipe[k];
            if (src == null || dst == null || mask == null) return;
            _wipeBmp ??= new SKBitmap(new SKImageInfo(WipeCells, WipeCells, SKColorType.Alpha8, SKAlphaType.Premul));
            var px = _wipeBmp.GetPixels();
            int rowBytes = _wipeBmp.RowBytes;
            for (int r = 0; r < WipeCells; r++)
                System.Runtime.InteropServices.Marshal.Copy(mask, r * WipeCells, px + r * rowBytes, WipeCells);
            _wipeBmp.NotifyPixelsChanged();
            using var cv = new SKCanvas(dst);
            cv.Clear(SKColors.Transparent);
            cv.DrawBitmap(src, 0, 0);
            using var cut = new SKPaint { BlendMode = SKBlendMode.DstOut, FilterQuality = SKFilterQuality.Low };
            cv.DrawBitmap(_wipeBmp, SKRect.Create(0, 0, dst.Width, dst.Height), cut);
            cv.Flush();
        }

        private void DisposeArt()
        {
            if (_glow != null) foreach (var g in _glow) g.Dispose();
            _glow = null;
            for (int k = 0; k < 4; k++)
            {
                _frost[k]?.Dispose(); _frost[k] = null;
                _frostSrc[k]?.Dispose(); _frostSrc[k] = null;
                _wipe[k] = null; _holed[k] = false;
            }
            _wipeBmp?.Dispose(); _wipeBmp = null;
        }

        // ---------------- paint ----------------

        private void OnPaint(object? sender, SKPaintSurfaceEventArgs e)
        {
            try { Paint(e); }
            catch (Exception ex) { App.Logger?.Debug("WinterLayer.Paint: {E}", ex.Message); }
        }

        private void Paint(SKPaintSurfaceEventArgs e)
        {
            if (_surface == null || _w <= 0) return;
            if (_aCaps <= 0 && _aLights <= 0 && _aFrost <= 0 && !_scene.Busy) return;
            EnsureArt();
            if (_stringsDirty) RebuildStrings();
            var cv = e.Surface.Canvas;
            float s = e.Info.Width / _w;
            cv.Save();
            cv.Scale(s, s);
            float now = (float)Now;

            // frost from the corners, growing in
            if (_aFrost > 0)
            {
                float rad = _aFrost * 360 * P;
                _img.Color = SKColors.White.WithAlpha((byte)(Math.Min(1f, _aFrost * 1.3f) * 255));
                for (int k = 0; k < 4; k++)
                {
                    var c = FrostCorner(k, _w, _h);
                    cv.Save();
                    _path.Rewind(); _path.AddCircle(c.X, c.Y, rad);
                    cv.ClipPath(_path, SKClipOperation.Intersect, true);
                    cv.DrawBitmap(_frost[k], FrostRect(k), _img);
                    cv.Restore();
                }
                _img.Color = SKColors.White;
            }

            // far dust behind the decorations, the settled caps, the light strings, then everything in front
            _scene.PaintBack(e.Surface, cv);
            _scene.PaintCaps(cv, _aCaps, _calm, Now);
            if (_aLights > 0) foreach (var st in _strings) DrawString(cv, st, _aLights, now);
            _scene.PaintFront(e.Surface, cv, _aCaps);
            cv.Restore();
        }

        private void DrawString(SKCanvas cv, LightString st, float alpha, float now) =>
            DrawString(cv, st, alpha, now, _aTwinkle, _stroke, _fill, _img, _glow);

        /// <summary>A still of light strings over <paramref name="cv"/> (layer DIP), steady and fully faded in: the
        /// offscreen proof of the gap (WinterCroupierHatTests). The real layer draws through the same code.</summary>
        internal static void DrawStill(SKCanvas cv, IEnumerable<LightString> strings)
        {
            using var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
            using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
            using var img = new SKPaint { FilterQuality = SKFilterQuality.Low, IsAntialias = false };
            var glow = new SKImage[BulbColours.Length];
            for (int i = 0; i < glow.Length; i++)
                glow[i] = RadialSprite(BulbColours[i], BulbColours[i].WithAlpha(0x88), BulbColours[i].WithAlpha(0), 0, 0.35f);
            try { foreach (var st in strings) DrawString(cv, st, 1f, 0f, 0f, stroke, fill, img, glow); }
            finally { foreach (var g in glow) g.Dispose(); }
        }

        private static void DrawString(SKCanvas cv, LightString st, float alpha, float now, float twinkle,
                                       SKPaint stroke, SKPaint fill, SKPaint img, SKImage[]? glow)
        {
            if (st.Wire.Length < 2) return;
            byte A(float a) => (byte)(Math.Clamp(a, 0, 1) * 255);
            // the wire passes behind a keep-clear box: clipped out of it. Glows are not clipped (a clipped glow shows a
            // hard edge); the bulbs near the box were left off the string, so only a neighbour's faint rim reaches it
            cv.Save();
            foreach (var g in st.Gaps) cv.ClipRect(g, SKClipOperation.Difference, true);
            stroke.Color = SKColor.Parse("#1d2b22").WithAlpha(A(alpha));
            stroke.StrokeWidth = 1.8f * P;
            cv.DrawPoints(SKPointMode.Polygon, st.Wire, stroke);
            cv.Restore();
            foreach (var b in st.Bulbs)
            {
                // slowest twinkle: 2.4 * 2 rad/s = 0.76 blinks a second (brief: never faster than 3); steady at 0.85 when
                // stood down, and the two blend through _aTwinkle so a flapping gate never jumps a bulb
                float tw = 0.85f + twinkle * (0.55f + 0.45f * MathF.Sin(now * b.Sp * 2 + b.Ph) - 0.85f);
                var col = BulbColours[b.C];
                cv.Save();
                cv.Translate(b.X, b.Y);
                cv.RotateRadians(b.Ang);
                fill.Color = SKColor.Parse("#2a3a2e").WithAlpha(A(alpha));
                cv.DrawRect(-2.2f * P, -1 * P, 4.4f * P, 4 * P, fill);
                fill.Color = col.WithAlpha(A(alpha * (0.55f + 0.45f * tw)));
                cv.DrawOval(0, 8 * P, 3.4f * P, 5.4f * P, fill);
                fill.Color = SKColors.White.WithAlpha(A(alpha * 0.8f));
                cv.DrawOval(-1 * P, 6.5f * P, 1 * P, 1.8f * P, fill);
                cv.Restore();
                if (glow != null)
                {
                    img.BlendMode = SKBlendMode.Plus;
                    img.Color = SKColors.White.WithAlpha(A(alpha * tw * 0.75f));
                    cv.DrawImage(glow[b.C], SKRect.Create(b.X - 26 * P, b.Y - 18 * P, 52 * P, 52 * P), img);
                    img.BlendMode = SKBlendMode.SrcOver;
                }
            }
            img.Color = SKColors.White;
        }
    }
}
