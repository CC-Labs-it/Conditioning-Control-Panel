using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.Season;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

/// <summary>
/// Corner frost and light strings for <see cref="WinterLayer"/> (WPF Services/Season/WinterLayer.Paint.cs, fades and
/// anchors from WinterLayer.cs:56-71,305-324,602-619,649). Every bitmap is small, Bgra8888 premul, drawn with Low filtering.
/// Frost and string state is touched under <c>_gate</c>: the UI thread wipes and heals, the render thread draws.
/// </summary>
public sealed partial class WinterLayer
{
    private const float P = SnowLedge.P;
    private static readonly SKColor[] BulbColours =
    {
        SKColor.Parse("#ff5fae"), SKColor.Parse("#ffd36b"), SKColor.Parse("#7ff0c8"), SKColor.Parse("#bfe3ff"), SKColor.Parse("#c39bff"),
    };

    private float _aLights, _aFrost, _aTwinkle;
    private SKImage[]? _glow;
    private readonly SKBitmap?[] _frost = new SKBitmap?[4], _frostSrc = new SKBitmap?[4];
    private float _frostSize;

    // WPF Paint.cs:24-37 refreeze: _wipe is a coarse 0..255 hole mask per corner that the pointer raises and time lowers
    private readonly byte[]?[] _wipe = new byte[]?[4];
    private readonly double[] _wipedAt = new double[4];
    private readonly bool[] _holed = new bool[4];
    private double _healAcc;
    private SKBitmap? _wipeBmp;
    private const int WipeCells = 75;
    internal const double RefreezeDelaySecs = 4.0, RefreezeSecs = 30.0;

    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
    private readonly SKPaint _img = new() { FilterQuality = SKFilterQuality.Low, IsAntialias = false };
    private readonly SKPath _path = new();

    internal sealed class Bulb { public float X, Y, Ang, Ph, Sp; public int C; }
    internal sealed class LightString { public SKPoint[] Wire = Array.Empty<SKPoint>(); public List<Bulb> Bulbs = new(); public List<SKRect> Gaps = new(); public SKRect Band; }
    private readonly List<LightString> _strings = new();
    private bool _stringsDirty = true;
    internal const float GapPad = 2f;

    // anchors in layer DIP, refreshed on tick and layout (WPF WinterLayer.cs:602-615); null = not on screen
    private Rect? _topBar, _marquee, _wallet, _back;
    private readonly Dictionary<string, Control> _anchors = new();
    private double _lastFind = -100;
    private static readonly string[] PanelAnchors = { "TitleBarBorder", "MarqueeBanner", "HeaderSparkleWallet", "BtnNavBack" }, LauncherAnchors = { "ContentRoot" };
    private string[] AnchorNames => _kind == WinterWindowKind.Panel ? PanelAnchors : LauncherAnchors;

    internal float LightsAlpha => _aLights;
    internal float FrostAlpha => _aFrost;
    internal float TwinkleAlpha => _aTwinkle;
    internal IReadOnlyList<LightString> Strings { get { lock (_gate) { if (_stringsDirty) RebuildStrings(); return _strings.ToArray(); } } }

    internal int FrostHoleSum(int k) { lock (_gate) return _wipe[k]?.Sum(b => (int)b) ?? 0; }

    /// <summary>WPF Paint.cs:62: what one bulb paints (lamp and the bright part of its glow) in layer DIP.</summary>
    internal static SKRect BulbFootprint(float x, float y) => new(x - 15 * P, y - 5 * P, x + 15 * P, y + 30 * P);

    /// <summary>WPF Paint.cs:72-104: one string, five bulbs a span; a bulb meeting a keep-clear box is left off and the wire is clipped out of it.</summary>
    internal static LightString MakeString(float x0, float x1, float y, float sag, int seg, int seed, IReadOnlyList<SKRect>? clear = null)
    {
        var r = new Random(seed); var s = new LightString();
        if (clear != null) foreach (var c in clear) if (!c.IsEmpty) s.Gaps.Add(SKRect.Inflate(c, GapPad, GapPad));
        var wire = new List<SKPoint>(); float w = (x1 - x0) / seg;
        for (int si = 0; si < seg; si++)
        {
            float xa = x0 + si * w;
            for (int j = 0; j <= 16; j++) { float t = j / 16f; wire.Add(new SKPoint(xa + t * w, y + sag * 4 * t * (1 - t))); }
            for (int b = 0; b < 5; b++)
            {
                float t = (b + 0.5f) / 5;
                var bulb = new Bulb
                {
                    X = xa + t * w, Y = y + sag * 4 * t * (1 - t), Ang = MathF.Atan(sag * 4 * (1 - 2 * t) / w) * 0.8f,
                    C = (si * 5 + b) % 5, Ph = (float)(r.NextDouble() * 6.28), Sp = 1 + (float)r.NextDouble() * 1.4f,
                };
                var foot = BulbFootprint(bulb.X, bulb.Y);
                if (!s.Gaps.Any(g => g.IntersectsWith(foot))) s.Bulbs.Add(bulb);
            }
        }
        s.Wire = wire.ToArray();
        s.Band = new SKRect(x0 - 26 * P, wire.Min(p => p.Y) - 18 * P, x1 + 26 * P, wire.Max(p => p.Y) + 34 * P); // wire plus the glow sprite's reach
        return s;
    }

    private static SKRect Sk(Rect r) => SKRect.Create((float)r.X, (float)r.Y, (float)r.Width, (float)r.Height);

    /// <summary>WPF Paint.cs:106-125: the top string under the title bar (launcher: the very top) clear of the wallet and of the Back button while it shows, one along the marquee.</summary>
    private void RebuildStrings()
    {
        _stringsDirty = false; _strings.Clear();
        if (_w <= 0) return;
        float topY = _topBar is { } tb ? (float)tb.Bottom - 1 : 2 * P;
        var clear = new[] { _wallet, _back }.Where(k => k != null).Select(k => Sk(k!.Value)).ToArray();
        _strings.Add(MakeString(0, _w, topY, 22 * P, Math.Max(3, (int)Math.Round(_w / 230.0)), 11, clear));
        if (_marquee is { Width: > 120 } mq)
        {
            bool panel = _kind == WinterWindowKind.Panel;
            _strings.Add(MakeString((float)mq.Left, (float)mq.Right, panel ? (float)mq.Bottom - 2 : (float)mq.Top, (panel ? 10 : 12) * P, Math.Max(3, (int)Math.Round(mq.Width / 190.0)), 23));
        }
    }

    private Rect? BoundsIn(Control? c) => c != null && c.IsEffectivelyVisible && c.TranslatePoint(default, this) is { } p ? new Rect(p, c.Bounds.Size) : null;

    /// <summary>Read the anchors (re-found by name at most every 1.2 s, or 4 s while stood down, WPF WalkEvery) and the layer size. True when the strings moved.</summary>
    private bool UpdateGeometry(double now)
    {
        var names = AnchorNames;
        if (names.Any(n => !_anchors.TryGetValue(n, out var c) || !c.IsAttachedToVisualTree()) && now - _lastFind >= (Quiet ? 4.0 : 1.2))
        {
            _lastFind = now; _anchors.Clear();
            foreach (var c in _root.GetVisualDescendants().OfType<Control>()) if (c.Name is { } n && names.Contains(n)) _anchors.TryAdd(n, c);
        }
        Rect? top = null, mq = null, wl = null, bk = null;
        if (_kind == WinterWindowKind.Panel)
        {
            top = BoundsIn(_anchors.GetValueOrDefault("TitleBarBorder")); mq = BoundsIn(_anchors.GetValueOrDefault("MarqueeBanner")); wl = BoundsIn(_anchors.GetValueOrDefault("HeaderSparkleWallet"));
            bk = BoundsIn(_anchors.GetValueOrDefault("BtnNavBack"));
        }
        else if (BoundsIn(_anchors.GetValueOrDefault("ContentRoot")) is { } b) mq = new Rect(b.Left + 28, b.Bottom - 52, Math.Max(0, b.Width - 56), 0); // launcher footer row (LauncherWindow.axaml row 2)
        float w = (float)(Bounds.Width > 0 ? Bounds.Width : _win.Bounds.Width), h = (float)(Bounds.Height > 0 ? Bounds.Height : _win.Bounds.Height);
        lock (_gate)
        {
            if (top == _topBar && mq == _marquee && wl == _wallet && bk == _back && w == _w && h == _h) return false;
            (_topBar, _marquee, _wallet, _back) = (top, mq, wl, bk);
            if (w > 0 && h > 0) (_w, _h) = (w, h);
            _stringsDirty = true; return true;
        }
    }

    private void OnRootLayout(object? s, EventArgs e)
    {
        if (_detached || !IsVisible) return;
        _layoutSoon = _capsOn; // WPF WinterLayer.cs:145 OnLayout: only a hint for the next edge walk, never a per-frame trigger
        if ((_aLights > 0 || _aFrost > 0) && UpdateGeometry(Clock())) InvalidateVisual();
    }

    /// <summary>WPF WinterLayer.cs:305-324: frost and lights ease with the season, twinkle with the snowfall, wiped frost heals. True while anything still moves.</summary>
    private bool StepDress(double now, float dt, bool visible, bool active, bool falling, bool snap, bool quiet)
    {
        if (!visible) return false;
        if (active && _kind != WinterWindowKind.Card) UpdateGeometry(now);
        lock (_gate)
        {
            float t = active ? 1 : 0, tw = falling ? 1 : 0, td = _kind == WinterWindowKind.Card ? 0 : t;
            if (snap) { _aLights = _aFrost = 1; _aTwinkle = falling ? 1 : 0; }
            _aLights = Ease(_aLights, t, dt, GentleVisuals.Fade(0.7));
            _aFrost = Ease(_aFrost, t, dt, falling ? 3.2 : GentleVisuals.Fade(0.6));
            _aTwinkle = Ease(_aTwinkle, tw, dt, GentleVisuals.Fade(0.8));
            if (quiet) { _aLights = _aFrost = t; _aTwinkle = 0; }
            if (_kind == WinterWindowKind.Card) _aLights = _aFrost = 0; // a card wears its cap and nothing else
            // WPF WinterLayer.cs:323-324: wiped frost freezes back over stood down too, on the slow clock (dt capped at 0.1 a tick)
            if (_aFrost > 0 && HealFrost(now, dt)) InvalidateVisual();
            // WPF WinterLayer.cs:331 `animating` leaves the refreeze out: a hole heals on whichever clock runs (the 250 ms
            // idle one on a calm panel, dt capped at 0.1, so slower than the nominal 30 s), never holding the 33 ms clock
            return _aLights != td || _aFrost != td || _aTwinkle != tw || _aTwinkle > 0;
        }
    }

    private static SKImage RadialSprite(SKColor c)
    {
        using var surf = SKSurface.Create(new SKImageInfo(64, 64, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var p = new SKPaint { IsAntialias = true };
        using var sh = SKShader.CreateRadialGradient(new SKPoint(32, 32), 32, new[] { c, c.WithAlpha(0x88), c.WithAlpha(0) }, new[] { 0f, 0.35f, 1f }, SKShaderTileMode.Clamp);
        p.Shader = sh; surf.Canvas.Clear(SKColors.Transparent); surf.Canvas.DrawRect(0, 0, 64, 64, p);
        return surf.Snapshot();
    }

    private void EnsureArt()
    {
        _glow ??= BulbColours.Select(RadialSprite).ToArray();
        if (_frost[0] == null) BuildFrost();
    }

    /// <summary>WPF Paint.cs:150-198. Corner order: top-left, top-right, bottom-left, bottom-right; 1 px per DIP.</summary>
    private void BuildFrost()
    {
        _frostSize = 300 * P; int n = (int)Math.Ceiling(_frostSize); var r = new Random(7);
        using var line = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
        for (int k = 0; k < 4; k++)
        {
            var bmp = new SKBitmap(new SKImageInfo(n, n, SKColorType.Bgra8888, SKAlphaType.Premul));
            using var cv = new SKCanvas(bmp);
            cv.Clear(SKColors.Transparent);
            float cx = k % 2 == 0 ? 0 : n, cy = k < 2 ? 0 : n;
            using (var p = new SKPaint { IsAntialias = true })
            using (var sh = SKShader.CreateRadialGradient(new SKPoint(cx, cy), 300 * P,
                new[] { new SKColor(214, 235, 255, 102), new SKColor(200, 225, 255, 31), new SKColor(200, 225, 255, 0) }, new[] { 0f, 0.45f, 1f }, SKShaderTileMode.Clamp))
            { p.Shader = sh; cv.DrawRect(0, 0, n, n, p); }
            float baseAng = MathF.Atan2(n / 2f - cy, n / 2f - cx);
            void Branch(float x, float y, float a, float len, int d)
            {
                float px = x, py = y, step = 6 * P; int steps = (int)(len / step);
                for (int s = 0; s < steps; s++)
                {
                    a += (float)(r.NextDouble() - 0.5) * 0.28f;
                    float nx = px + MathF.Cos(a) * step, ny = py + MathF.Sin(a) * step;
                    float dist = MathF.Sqrt((nx - cx) * (nx - cx) + (ny - cy) * (ny - cy));
                    line.Color = new SKColor(240, 248, 255, (byte)(Math.Max(0, 0.22f * (1 - dist / (320 * P))) * 255)); // WPF e8fc0b800d: cracks at 0.22
                    line.StrokeWidth = (d > 1 ? 1.0f : 0.7f) * P;
                    cv.DrawLine(px, py, nx, ny, line);
                    if (d > 0 && r.NextDouble() < 0.2) Branch(nx, ny, a + (r.NextDouble() < 0.5 ? 1 : -1) * 1.05f, len * 0.32f * (1 - (float)s / steps), d - 1);
                    px = nx; py = ny;
                }
            }
            for (int j = 0; j < 22; j++)
                Branch(cx + (float)(r.NextDouble() - 0.5) * 40 * P, cy + (float)(r.NextDouble() - 0.5) * 40 * P,
                    baseAng + (float)(r.NextDouble() - 0.5) * 1.7f, (50 + (float)r.NextDouble() * 230) * P, 3);
            cv.Flush();
            _frostSrc[k] = bmp; _frost[k] = bmp.Copy(); _wipe[k] = new byte[WipeCells * WipeCells]; _holed[k] = false;
        }
    }

    private SKRect FrostRect(int k) => SKRect.Create(k % 2 == 0 ? 0 : _w - _frostSize, k < 2 ? 0 : _h - _frostSize, _frostSize, _frostSize);

    /// <summary>WPF Paint.cs:206-243: the pointer wipes a 38 DIP soft hole in the frost. True when it touched any.</summary>
    internal bool WipeFrost(float x, float y)
    {
        lock (_gate)
        {
            if (_frost[0] == null) return false;
            bool any = false; float rad = 38 * P, cell = _frostSize / WipeCells;
            for (int k = 0; k < 4; k++)
            {
                var rect = FrostRect(k); var mask = _wipe[k];
                if (mask == null || x < rect.Left - rad || x > rect.Right + rad || y < rect.Top - rad || y > rect.Bottom + rad) continue;
                float lx = (x - rect.Left) / cell, ly = (y - rect.Top) / cell, rc = rad / cell;
                int x0 = Math.Max(0, (int)(lx - rc)), x1 = Math.Min(WipeCells - 1, (int)(lx + rc) + 1);
                int y0 = Math.Max(0, (int)(ly - rc)), y1 = Math.Min(WipeCells - 1, (int)(ly + rc) + 1);
                bool changed = false;
                for (int cy = y0; cy <= y1; cy++)
                    for (int cx = x0; cx <= x1; cx++)
                    {
                        float dx = cx + 0.5f - lx, dy = cy + 0.5f - ly, d = MathF.Sqrt(dx * dx + dy * dy) / rc;
                        if (d >= 1) continue;
                        byte v = (byte)(255 * Math.Clamp((1 - d) * 3f, 0f, 1f)); // full hole in the middle, feathered over the outer third
                        int i = cy * WipeCells + cx;
                        if (v > mask[i]) { mask[i] = v; changed = true; }
                    }
                if (!changed) continue;
                _wipedAt[k] = Clock(); _holed[k] = true; ComposeFrost(k); any = true;
            }
            return any;
        }
    }

    /// <summary>WPF Paint.cs:250-276: RefreezeDelaySecs after the last wipe every hole fills back at one rate (RefreezeSecs for a full hole), recomposed at most five times a second.</summary>
    private bool HealFrost(double now, double dt)
    {
        _healAcc += dt;
        if (_healAcc < 0.2) return false;
        double step = _healAcc; _healAcc = 0; bool any = false;
        for (int k = 0; k < 4; k++)
        {
            if (!_holed[k] || now - _wipedAt[k] < RefreezeDelaySecs) continue;
            var mask = _wipe[k];
            if (mask == null) { _holed[k] = false; continue; }
            int dec = Math.Max(1, (int)Math.Round(255 * step / RefreezeSecs)); bool left = false;
            for (int i = 0; i < mask.Length; i++) { if (mask[i] == 0) continue; mask[i] = (byte)Math.Max(0, mask[i] - dec); if (mask[i] > 0) left = true; }
            _holed[k] = left; ComposeFrost(k); any = true;
        }
        return any;
    }

    /// <summary>WPF Paint.cs:279-296: drawn frost = untouched frost with the hole mask cut out.</summary>
    private void ComposeFrost(int k)
    {
        var src = _frostSrc[k]; var dst = _frost[k]; var mask = _wipe[k];
        if (src == null || dst == null || mask == null) return;
        _wipeBmp ??= new SKBitmap(new SKImageInfo(WipeCells, WipeCells, SKColorType.Alpha8, SKAlphaType.Premul));
        var px = _wipeBmp.GetPixels(); int rowBytes = _wipeBmp.RowBytes;
        for (int row = 0; row < WipeCells; row++) System.Runtime.InteropServices.Marshal.Copy(mask, row * WipeCells, px + row * rowBytes, WipeCells);
        _wipeBmp.NotifyPixelsChanged();
        using var cv = new SKCanvas(dst);
        cv.Clear(SKColors.Transparent); cv.DrawBitmap(src, 0, 0);
        using var cut = new SKPaint { BlendMode = SKBlendMode.DstOut, FilterQuality = SKFilterQuality.Low };
        cv.DrawBitmap(_wipeBmp, SKRect.Create(0, 0, dst.Width, dst.Height), cut);
        cv.Flush();
    }

    /// <summary>Parking and detach: the dressing is gone at once. Detach also frees the art. (Panic zeroes the lights and
    /// the frost itself and leaves the twinkle, WPF WinterLayer.cs:133.)</summary>
    private void ClearDress(bool dispose)
    {
        lock (_gate)
        {
            _aLights = _aFrost = _aTwinkle = 0;
            if (!dispose) return;
            if (_glow != null) foreach (var g in _glow) g.Dispose();
            _glow = null;
            for (int k = 0; k < 4; k++) { _frost[k]?.Dispose(); _frost[k] = null; _frostSrc[k]?.Dispose(); _frostSrc[k] = null; _wipe[k] = null; _holed[k] = false; }
            _wipeBmp?.Dispose(); _wipeBmp = null;
            _fill.Dispose(); _stroke.Dispose(); _img.Dispose(); _path.Dispose();
            _anchors.Clear(); _strings.Clear();
        }
    }

    /// <summary>WPF Paint.cs:311-326: frost from the corners, growing in. Caller holds _gate.</summary>
    private void DrawFrost(SKCanvas cv)
    {
        if (_aFrost <= 0 || _w <= 0) return;
        EnsureArt();
        float rad = _aFrost * 360 * P;
        _img.Color = SKColors.White.WithAlpha((byte)(Math.Min(1f, _aFrost * 1.3f) * 255));
        for (int k = 0; k < 4; k++)
        {
            cv.Save();
            _path.Rewind(); _path.AddCircle(k % 2 == 0 ? 0 : _w, k < 2 ? 0 : _h, rad);
            cv.ClipPath(_path, SKClipOperation.Intersect, true);
            cv.DrawBitmap(_frost[k], FrostRect(k), _img);
            cv.Restore();
        }
        _img.Color = SKColors.White;
    }

    /// <summary>Caller holds _gate.</summary>
    private void DrawLights(SKCanvas cv)
    {
        if (_aLights <= 0 || _w <= 0) return;
        EnsureArt();
        if (_stringsDirty) RebuildStrings();
        foreach (var st in _strings) DrawString(cv, st, _aLights, (float)Clock(), _aTwinkle, _stroke, _fill, _img, _glow);
    }

    /// <summary>WPF Paint.cs:353-395: the wire is clipped out of each gap (glows are not), bulbs twinkle no faster than 0.76 blinks a second.
    /// WPF adds the glows Plus on its own transparent surface; a layer over the string's band is that surface here (a bare Plus would add the window under it too).</summary>
    private static void DrawString(SKCanvas cv, LightString st, float alpha, float now, float twinkle, SKPaint stroke, SKPaint fill, SKPaint img, SKImage[]? glow)
    {
        if (st.Wire.Length < 2) return;
        cv.SaveLayer(st.Band, null);
        cv.Save();
        foreach (var g in st.Gaps) cv.ClipRect(g, SKClipOperation.Difference, true);
        stroke.Color = SKColor.Parse("#1d2b22").WithAlpha(A(alpha)); stroke.StrokeWidth = 1.8f * P;
        cv.DrawPoints(SKPointMode.Polygon, st.Wire, stroke);
        cv.Restore();
        foreach (var b in st.Bulbs)
        {
            float tw = 0.85f + twinkle * (0.55f + 0.45f * MathF.Sin(now * b.Sp * 2 + b.Ph) - 0.85f);
            cv.Save(); cv.Translate(b.X, b.Y); cv.RotateRadians(b.Ang);
            fill.Color = SKColor.Parse("#2a3a2e").WithAlpha(A(alpha)); cv.DrawRect(-2.2f * P, -1 * P, 4.4f * P, 4 * P, fill);
            fill.Color = BulbColours[b.C].WithAlpha(A(alpha * (0.55f + 0.45f * tw))); cv.DrawOval(0, 8 * P, 3.4f * P, 5.4f * P, fill);
            fill.Color = SKColors.White.WithAlpha(A(alpha * 0.8f)); cv.DrawOval(-1 * P, 6.5f * P, 1 * P, 1.8f * P, fill);
            cv.Restore();
            if (glow == null) continue;
            img.BlendMode = SKBlendMode.Plus; img.Color = SKColors.White.WithAlpha(A(alpha * tw * 0.75f));
            cv.DrawImage(glow[b.C], SKRect.Create(b.X - 26 * P, b.Y - 18 * P, 52 * P, 52 * P), img);
            img.BlendMode = SKBlendMode.SrcOver;
        }
        img.Color = SKColors.White;
        cv.Restore();
    }
}
