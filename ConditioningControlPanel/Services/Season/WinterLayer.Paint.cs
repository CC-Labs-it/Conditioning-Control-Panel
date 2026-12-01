using System;
using System.Collections.Generic;
using System.Windows;
using SkiaSharp;
using SkiaSharp.Views.Desktop;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>
    /// Drawing for <see cref="WinterLayer"/>, ported from the mockup's frame() / drawCap / drawString / drawHat / drawXtal.
    /// Order: frost, far dust, settled snow, light strings, hat, landing flakes, crystals, chunks, soft close flakes.
    /// SKIA STRETCH TRAP (AGENTS.md): every bitmap here is small, Bgra8888 premul and drawn with Low filtering.
    /// </summary>
    public sealed partial class WinterLayer
    {
        private static readonly SKColor[] BulbColours =
        {
            SKColor.Parse("#ff5fae"), SKColor.Parse("#ffd36b"), SKColor.Parse("#7ff0c8"), SKColor.Parse("#bfe3ff"), SKColor.Parse("#c39bff"),
        };

        private SKImage[]? _glow;
        private SKImage? _bokeh;
        private SKBitmap?[] _frost = new SKBitmap?[4];
        private float _frostSize;

        private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
        private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
        private readonly SKPaint _img = new() { FilterQuality = SKFilterQuality.Low, IsAntialias = false };
        private readonly SKPath _path = new();

        // ---------------- light strings ----------------

        private sealed class Bulb { public float X, Y, Ang, Ph, Sp; public int C; }
        private sealed class LightString { public SKPoint[] Wire = Array.Empty<SKPoint>(); public List<Bulb> Bulbs = new(); }
        private readonly List<LightString> _strings = new();
        private bool _stringsDirty = true;

        private static LightString MakeString(float x0, float x1, float y, float sag, int seg, int seed)
        {
            var r = new Random(seed);
            var s = new LightString();
            var wire = new List<SKPoint>();
            float w = (x1 - x0) / seg;
            for (int si = 0; si < seg; si++)
            {
                float xa = x0 + si * w;
                for (int j = 0; j <= 16; j++) { float t = j / 16f; wire.Add(new SKPoint(xa + t * w, y + sag * 4 * t * (1 - t))); }
                for (int b = 0; b < 5; b++)
                {
                    float t = (b + 0.5f) / 5;
                    s.Bulbs.Add(new Bulb
                    {
                        X = xa + t * w, Y = y + sag * 4 * t * (1 - t),
                        Ang = MathF.Atan(sag * 4 * (1 - 2 * t) / w) * 0.8f,
                        C = (si * 5 + b) % 5, Ph = (float)(r.NextDouble() * 6.28), Sp = 1 + (float)r.NextDouble() * 1.4f,
                    });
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
            // the window top: along the panel's title bar underline, or the launcher's very top
            float topY = !_topBar.IsEmpty ? (float)_topBar.Bottom - 1 : 2 * P;
            _strings.Add(MakeString(0, _w, topY, 22 * P, Math.Max(3, (int)Math.Round(_w / 230.0)), 11));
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
            _bokeh ??= RadialSprite(new SKColor(255, 255, 255, 230), new SKColor(240, 246, 255, 115), new SKColor(240, 246, 255, 0), 4, 0.5f);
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
                        float al = Math.Max(0, 0.42f * (1 - dist / (320 * P)));
                        line.Color = new SKColor(240, 248, 255, (byte)(al * 255));
                        line.StrokeWidth = (d > 1 ? 1.3f : 0.9f) * P;
                        cv.DrawLine(px, py, nx, ny, line);
                        if (d > 0 && r.NextDouble() < 0.2)
                            Branch(nx, ny, a + (r.NextDouble() < 0.5 ? 1 : -1) * 1.05f, len * 0.32f * (1 - (float)s / steps), d - 1);
                        px = nx; py = ny;
                    }
                }
                for (int j = 0; j < 30; j++)
                    Branch(cx + (float)(r.NextDouble() - 0.5) * 40 * P, cy + (float)(r.NextDouble() - 0.5) * 40 * P,
                        baseAng + (float)(r.NextDouble() - 0.5) * 1.7f, SnowLedge.Rnd(r, 50, 280) * P, 3);
                cv.Flush();
                _frost[k] = bmp;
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
            using var clear = new SKPaint { IsAntialias = true, BlendMode = SKBlendMode.Clear };
            for (int k = 0; k < 4; k++)
            {
                var rect = FrostRect(k);
                float rad = 38 * P;
                if (x < rect.Left - rad || x > rect.Right + rad || y < rect.Top - rad || y > rect.Bottom + rad) continue;
                var bmp = _frost[k]!;
                using var cv = new SKCanvas(bmp);
                cv.DrawCircle(x - rect.Left, y - rect.Top, rad, clear);
                any = true;
            }
            return any;
        }

        private void DisposeArt()
        {
            if (_glow != null) foreach (var g in _glow) g.Dispose();
            _glow = null;
            _bokeh?.Dispose(); _bokeh = null;
            for (int k = 0; k < 4; k++) { _frost[k]?.Dispose(); _frost[k] = null; }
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
            if (_aCaps <= 0 && _aLights <= 0 && _aHat <= 0 && _aFrost <= 0 && _fall.Flakes.Count == 0 && _fall.Chunks.Count == 0) return;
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

            // far dust, behind the decorations
            _fill.Shader = null;
            _fill.Color = new SKColor(255, 255, 255, 97);
            foreach (var f in _fall.Flakes) if (f.Layer == 0) cv.DrawCircle(f.X, f.Y, f.R, _fill);

            // settled snow
            if (_aCaps > 0) foreach (var l in _ledges) if (l.Shown && !l.Occluded) DrawCap(cv, l, _aCaps, now);

            // light strings
            if (_aLights > 0) foreach (var st in _strings) DrawString(cv, st, _aLights, now);

            // hat on the logo
            if (_aHat > 0 && !_hatAnchor.IsEmpty) DrawHat(cv, _hatAnchor, _aHat);

            // flakes that land, crystals, chunks, soft close ones
            _fill.Color = new SKColor(255, 255, 255, 230);
            foreach (var f in _fall.Flakes) if (f.Layer == 1 && !f.Xtal) cv.DrawCircle(f.X, f.Y, f.R, _fill);
            _stroke.Color = new SKColor(255, 255, 255, 242); _stroke.StrokeWidth = 0.8f * P;
            foreach (var f in _fall.Flakes) if (f.Xtal) DrawXtal(cv, f);
            foreach (var c in _fall.Chunks)
            {
                var col = new SKColor(c.Color);
                _fill.Color = col.WithAlpha((byte)(Math.Clamp(c.A, 0, 1) * col.Alpha));
                cv.DrawCircle(c.X, c.Y, c.R, _fill);
            }
            if (_bokeh != null)
                foreach (var f in _fall.Flakes)
                    if (f.Layer == 2)
                    {
                        float sz = f.R * 4;
                        _img.Color = SKColors.White.WithAlpha((byte)(f.A * 255));
                        cv.DrawImage(_bokeh, SKRect.Create(f.X - sz / 2, f.Y - sz / 2, sz, sz), _img);
                    }
            _img.Color = SKColors.White;
            cv.Restore();
        }

        private void DrawCap(SKCanvas cv, SnowLedge l, float alpha, float now)
        {
            float x0 = l.X0, x1 = l.X1, y = l.Y; var h = l.H; int n = l.N;
            float mean = l.Mean();
            if (mean < 0.05f) return;
            cv.Save();
            var clip = l.Clip;
            if (!clip.IsEmpty && clip.Width < 1e5)
                cv.ClipRect(new SKRect((float)clip.Left, y - 60 * P, (float)clip.Right, y + 14 * P));

            _fill.Shader = null;
            _fill.Color = new SKColor(11, 4, 24, (byte)(alpha * 0.45f * 255 * Math.Min(1f, mean / 2f)));
            cv.DrawRect(x0, y + 1, x1 - x0, 3 * P, _fill);

            _path.Rewind();
            _path.MoveTo(x0 - 2 * P, y + 1.5f * P);
            float c = SnowLedge.Cell;
            for (int i = 0; i < n; i++)
            {
                float t = Math.Min(1f, Math.Min(i / 5f, (n - 1 - i) / 5f));
                float p = 0.3f + 0.7f * MathF.Sin(t * MathF.PI / 2);
                _path.LineTo(Math.Min(x1 + 2 * P, x0 - 2 * P + i * c + (i == n - 1 ? 4 * P : 0)), y - h[i] * p - 1);
            }
            _path.LineTo(x1 + 2 * P, y + 1.5f * P);
            if (mean > 1f)
                foreach (var d in l.Drips)
                {
                    float dx = x0 + d.Frac * (x1 - x0);
                    _path.LineTo(dx + d.W, y + 1.5f * P);
                    _path.QuadTo(dx, y + 1.5f * P + d.L * 2, dx - d.W, y + 1.5f * P);
                }
            _path.Close();

            if (l.Shader == null || l.ShaderY != y)
            {
                l.Shader?.Dispose();
                l.Shader = SKShader.CreateLinearGradient(new SKPoint(0, y - l.MaxH), new SKPoint(0, y + 6 * P),
                    new[] { SKColors.White, SKColor.Parse("#eef4ff"), SKColor.Parse("#b9cff5") }, new[] { 0f, 0.7f, 1f }, SKShaderTileMode.Clamp);
                l.ShaderY = y;
            }
            _fill.Shader = l.Shader;
            _fill.Color = SKColors.White.WithAlpha((byte)(alpha * 255));
            cv.DrawPath(_path, _fill);
            _fill.Shader = null;

            if (!_calm)
            {
                _fill.Color = SKColors.White.WithAlpha((byte)(alpha * 255));
                foreach (var gl in l.Glints)
                {
                    float sn = MathF.Sin(now * gl.Sp + gl.Ph);
                    if (gl.I >= n || sn <= 0.93f || h[gl.I] <= 1.5f * P) continue;
                    float gx = x0 + gl.I * c, gy = y - h[gl.I] * 0.9f - 1, k = (sn - 0.93f) / 0.07f * 3 * P;
                    _path.Rewind();
                    _path.MoveTo(gx - k, gy); _path.LineTo(gx, gy - k * 0.3f); _path.LineTo(gx + k, gy); _path.LineTo(gx, gy + k * 0.3f); _path.Close();
                    _path.MoveTo(gx, gy - k); _path.LineTo(gx + k * 0.3f, gy); _path.LineTo(gx, gy + k); _path.LineTo(gx - k * 0.3f, gy); _path.Close();
                    cv.DrawPath(_path, _fill);
                }
            }
            cv.Restore();
        }

        private void DrawString(SKCanvas cv, LightString st, float alpha, float now)
        {
            if (st.Wire.Length < 2) return;
            byte A(float a) => (byte)(Math.Clamp(a, 0, 1) * 255);
            _stroke.Color = SKColor.Parse("#1d2b22").WithAlpha(A(alpha));
            _stroke.StrokeWidth = 1.8f * P;
            cv.DrawPoints(SKPointMode.Polygon, st.Wire, _stroke);
            foreach (var b in st.Bulbs)
            {
                // slowest twinkle: 2.4 * 2 rad/s = 0.76 blinks a second (brief: never faster than 3)
                float tw = _calm ? 0.85f : 0.55f + 0.45f * MathF.Sin(now * b.Sp * 2 + b.Ph);
                var col = BulbColours[b.C];
                cv.Save();
                cv.Translate(b.X, b.Y);
                cv.RotateRadians(b.Ang);
                _fill.Color = SKColor.Parse("#2a3a2e").WithAlpha(A(alpha));
                cv.DrawRect(-2.2f * P, -1 * P, 4.4f * P, 4 * P, _fill);
                _fill.Color = col.WithAlpha(A(alpha * (0.55f + 0.45f * tw)));
                cv.DrawOval(0, 8 * P, 3.4f * P, 5.4f * P, _fill);
                _fill.Color = SKColors.White.WithAlpha(A(alpha * 0.8f));
                cv.DrawOval(-1 * P, 6.5f * P, 1 * P, 1.8f * P, _fill);
                cv.Restore();
                if (_glow != null)
                {
                    _img.BlendMode = SKBlendMode.Plus;
                    _img.Color = SKColors.White.WithAlpha(A(alpha * tw * 0.75f));
                    cv.DrawImage(_glow[b.C], SKRect.Create(b.X - 26 * P, b.Y - 18 * P, 52 * P, 52 * P), _img);
                    _img.BlendMode = SKBlendMode.SrcOver;
                }
            }
            _img.Color = SKColors.White;
        }

        private void DrawHat(SKCanvas cv, Rect anchor, float alpha)
        {
            // the mockup hat is drawn in its own units with the brim centre at the origin; size it to the logo
            float scale = (float)Math.Max(anchor.Height / 28.0, 0.7) * P;
            float hx = (float)(anchor.Left + anchor.Width * 0.45), hy = (float)(anchor.Top + anchor.Height * 0.12);
            byte a = (byte)(Math.Clamp(alpha, 0, 1) * 255);
            cv.Save();
            cv.Translate(hx, hy);
            cv.Scale(scale, scale);
            cv.RotateRadians(-0.3f);
            _path.Rewind();
            _path.MoveTo(-15, 0); _path.QuadTo(-7, -27, 10, -31); _path.QuadTo(24, -33, 26, -19); _path.QuadTo(15, -22, 15, 0); _path.Close();
            using (var sh = SKShader.CreateLinearGradient(new SKPoint(-15, -30), new SKPoint(20, 0),
                new[] { SKColor.Parse("#ff4a64"), SKColor.Parse("#b3122f") }, null, SKShaderTileMode.Clamp))
            {
                _fill.Shader = sh;
                _fill.Color = SKColors.White.WithAlpha(a);
                cv.DrawPath(_path, _fill);
                _fill.Shader = null;
            }
            _fill.Color = SKColors.White.WithAlpha(a);
            cv.DrawRoundRect(-18, -5, 36, 10, 5, 5, _fill);
            _fill.Color = SKColor.Parse("#dfe8f7").WithAlpha(a);
            cv.DrawRect(-16, 2, 32, 2, _fill);
            _fill.Color = SKColors.White.WithAlpha(a);
            cv.DrawCircle(26, -18, 5.5f, _fill);
            cv.Restore();
        }

        private void DrawXtal(SKCanvas cv, SnowFlake f)
        {
            float R = f.R * 1.5f, m = R * 0.55f, b = R * 0.3f;
            cv.Save();
            cv.Translate(f.X, f.Y);
            cv.RotateRadians(f.Rot);
            for (int k = 0; k < 6; k++)
            {
                float a = k * MathF.PI / 3, c = MathF.Cos(a), s = MathF.Sin(a);
                cv.DrawLine(0, 0, c * R, s * R, _stroke);
                cv.DrawLine(c * m, s * m, c * m + MathF.Cos(a + 0.8f) * b, s * m + MathF.Sin(a + 0.8f) * b, _stroke);
                cv.DrawLine(c * m, s * m, c * m + MathF.Cos(a - 0.8f) * b, s * m + MathF.Sin(a - 0.8f) * b, _stroke);
            }
            cv.Restore();
        }
    }
}
