using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Windows.Street;

/// <summary>The street itself: five chapters side by side, thirty signs on one wire, and a gate after every six.</summary>
internal sealed class StreetScene : Control
{
    internal const double W = 1360, H = 860, Ground = 704;
    private static readonly double[] Xs = [140, 320, 500, 680, 860, 1035];
    private static readonly double[][] Ys =
        [[560, 404, 540, 372, 530, 430], [540, 396, 510, 560, 384, 490], [404, 556, 380, 520, 366, 510], [552, 376, 490, 560, 400, 470], [510, 370, 548, 392, 556, 420]];

    internal sealed class Stop { internal double Lit, Amp, Bump, Lift; internal bool Hover; }
    internal sealed class Arch { internal double Open, Glow; }
    private sealed record House(double X, double Width, double Height, int Roof, (double X, double Y, double At)[] Windows);

    private readonly StreetClock _clock;
    private readonly DiscoveryBook _book;
    private readonly string[] _keys, _names;
    private readonly Point[] _anchors = new Point[35];
    private readonly Point[][] _wires;
    private readonly List<House> _far = new(), _near = new();
    private readonly Dictionary<(string, double, uint, FontWeight), FormattedText> _ink = new();
    private readonly double[] _wake = new double[5];
    internal readonly Stop[] Stops = Enumerable.Range(0, 30).Select(_ => new Stop()).ToArray();
    internal readonly Arch[] Arches = Enumerable.Range(0, 5).Select(_ => new Arch()).ToArray();

    internal double Camera { get; set; }
    internal int Selected { get; set; }
    internal bool Busy { get; set; }

    internal StreetScene(StreetClock clock, DiscoveryBook book, DiscoveryPlan plan)
    {
        _clock = clock;
        _book = book;
        Width = W;
        Height = H;
        ClipToBounds = true;
        _keys = Enumerable.Range(0, 30).Select(i => StreetPlan.Sign(plan.At(i))).ToArray();
        _names = Enumerable.Range(0, 30).Select(i => StreetPlan.Name(plan.At(i))).ToArray();
        for (int c = 0; c < 5; c++)
        {
            for (int j = 0; j < 6; j++) _anchors[c * 7 + j] = new(c * W + Xs[j], Ys[c][j]);
            _anchors[c * 7 + 6] = new(c * W + 1222, 560);
        }
        _wires = Enumerable.Range(0, 34).Select(i => Enumerable.Range(0, 25).Select(k => Along(i + k / 24d)).ToArray()).ToArray();
        long seed = 7;
        double Next() => (seed = seed * 16807 % 2147483647) / 2147483647d;
        for (double x = -60; x < W * 5 + 200;)
        {
            double w = 70 + Next() * 110, h = 250 + Next() * 330;
            _far.Add(new(x, w, h, 0, []));
            x += w + 6 + Next() * 26;
        }
        for (double x = -60; x < W * 5 + 400;)
        {
            double w = 120 + Next() * 150, h = 110 + Next() * 250;
            var windows = new List<(double, double, double)>();
            for (int r = 0; r < (int)((h - 24) / 30); r++)
            for (int c = 0; c < (int)((w - 26) / 24); c++)
                if (Next() < .42) windows.Add((16 + c * 24, 18 + r * 30, Next()));
            _near.Add(new(x, w, h, (int)(Next() * 3), windows.ToArray()));
            x += w + 10 + Next() * 70;
        }
    }

    internal static int AnchorOf(int slot) => slot + slot / 6;
    internal static int GateOf(int chapter) => chapter * 7 + 6;
    internal Point Anchor(int index) => _anchors[index];
    internal int Chapter => Math.Clamp((int)Math.Round(Camera / W), 0, 4);

    /// <summary>A point along the whole wire; whole numbers are signs and gates.</summary>
    internal Point Along(double u)
    {
        u = Math.Clamp(u, 0, 34);
        int i = Math.Min(33, (int)u);
        double t = u - i;
        return new(Ease.Mix(_anchors[i].X, _anchors[i + 1].X, t), Ease.Mix(_anchors[i].Y, _anchors[i + 1].Y, Ease.Both(t)) + 104 * t * (1 - t));
    }

    /// <summary>Centre and size of a sign on screen.</summary>
    internal (Point At, double Size) Spot(int slot)
    {
        var a = _anchors[AnchorOf(slot)];
        var stop = Stops[slot];
        double bob = slot == Selected && !StreetClock.Calm ? Math.Sin(_clock.Now * 2.1) * 3.4 * stop.Lift : 0;
        return (new(a.X - Camera, a.Y - 86 - stop.Lift * 84 + bob), (140 + 30 * stop.Lift) * (1 + stop.Bump));
    }

    internal int Hit(Point at)
    {
        for (int i = 0; i < 30; i++)
        {
            var (spot, size) = Spot(i);
            if (Math.Abs(at.X - spot.X) < 66 && at.Y > spot.Y - size / 2 && at.Y < _anchors[AnchorOf(i)].Y + 34) return i;
        }
        return -1;
    }

    internal void Tick(double dt)
    {
        bool calm = StreetClock.Calm;
        for (int i = 0; i < 30; i++)
        {
            var s = Stops[i];
            double lift = i == Selected ? 1 : 0, amp = s.Hover || (lift > 0 && s.Lit > .5) ? 1 : 0;
            s.Lift = calm ? lift : Ease.Chase(s.Lift, lift, 9, dt);
            s.Amp = calm ? 0 : Ease.Chase(s.Amp, amp, 8, dt);
        }
        for (int c = 0; c < 5; c++)
        {
            double lit = 0;
            for (int j = 0; j < 6; j++) lit += Stops[c * 6 + j].Lit / 6;
            _wake[c] = calm ? lit : Ease.Chase(_wake[c], lit, 2.4, dt);
        }
        InvalidateVisual();
    }

    internal void WakeNow() { for (int c = 0; c < 5; c++) _wake[c] = Enumerable.Range(c * 6, 6).Average(i => Stops[i].Lit); }

    public override void Render(DrawingContext dc)
    {
        double f = Math.Clamp(Camera / W, 0, 4);
        int left = (int)f, right = Math.Min(4, left + 1);
        double t = f - left, wake = Ease.Mix(_wake[left], _wake[right], t);
        Color deep = StreetGlass.Mix(StreetPlan.Chapters[left].Deep, StreetPlan.Chapters[right].Deep, t);
        Color light = StreetGlass.Mix(StreetPlan.Chapters[left].Light, StreetPlan.Chapters[right].Light, t);
        Town(dc, wake, deep, light);
        Gates(dc);
        Wires(dc);
        Signs(dc);
    }

    private static IBrush Shade(Color top, Color bottom) => new ImmutableLinearGradientBrush(
        [new ImmutableGradientStop(0, top), new ImmutableGradientStop(1, bottom)], startPoint: new RelativePoint(0, 0, RelativeUnit.Relative), endPoint: new RelativePoint(0, 1, RelativeUnit.Relative));

    private void Town(DrawingContext dc, double wake, Color deep, Color light)
    {
        Color Tone(byte r, byte g, byte b, double k) => StreetGlass.Mix(Color.FromRgb(r, g, b), deep, k);
        dc.DrawRectangle(Shade(Tone(11, 11, 22, wake * .12), Tone(24, 23, 40, .1 + wake * .62)), null, new Rect(0, 0, W, Ground));
        var back = StreetGlass.Ink(Tone(20, 19, 34, .05 + wake * .34));
        foreach (var b in _far)
        {
            double x = b.X - Camera * .35;
            if (x < W && x + b.Width > 0) dc.DrawRectangle(back, null, new Rect(x, Ground - b.Height - 60, b.Width, b.Height + 60));
        }
        IBrush wall = StreetGlass.Ink(Tone(13, 12, 23, wake * .14)), dead = StreetGlass.Ink("#1A787496"), edge = StreetGlass.Ink(StreetGlass.Fade(light, wake * .55));
        var glow = Enumerable.Range(0, 6).Select(i => (IBrush)StreetGlass.Ink(Color.FromArgb((byte)(255 * (.1 + .1 * i)), 255, 214, 138))).ToArray();
        foreach (var b in _near)
        {
            double x = b.X - Camera * .7, y = Ground - b.Height;
            if (x > W || x + b.Width < 0) continue;
            dc.DrawRectangle(wall, null, new Rect(x, y, b.Width, b.Height));
            if (b.Roof == 1) dc.DrawRectangle(wall, null, new Rect(x + b.Width * .6, y - 26, 8, 26));
            if (b.Roof == 2) dc.DrawRectangle(wall, null, new Rect(x + 14, y - 14, 34, 14));
            if (wake > .02) dc.DrawRectangle(edge, null, new Rect(x, y, b.Width, 2));
            foreach (var w in b.Windows)
            {
                double on = Math.Clamp((wake * 1.15 - w.At) * 5, 0, 1);
                dc.DrawRectangle(on > 0 ? glow[(int)(on * 5)] : dead, null, new Rect(x + w.X, y + w.Y, 11, 15));
            }
        }
        dc.DrawRectangle(Shade(Tone(20, 19, 32, wake * .3), Color.Parse("#0A0912")), null, new Rect(0, Ground, W, H - Ground));
        dc.DrawRectangle(StreetGlass.Ink("#12FFFFFF"), null, new Rect(0, Ground, W, 2));
    }

    private void Wires(DrawingContext dc)
    {
        using var place = dc.PushTransform(Matrix.CreateTranslation(-Camera, 0));
        for (int i = 0; i < 34; i++)
        {
            var points = _wires[i];
            if (points[0].X - Camera > W + 80 || points[24].X - Camera < -80) continue;
            int next = i + 1, chapter = next / 7;
            bool gate = next % 7 == 6;
            var light = StreetPlan.Chapters[chapter].Light;
            double lit = gate ? Arches[chapter].Glow : Stops[next - chapter].Lit;
            StreetGlass.Tube(dc, StreetGlass.Path(points), 9);
            if (lit <= 0) continue;
            StreetGlass.Tube(dc, StreetGlass.Path(points.Take(Math.Max(2, (int)Math.Ceiling(25 * lit))).ToArray()), 9, light);
            if (lit >= 1 && !StreetClock.Calm) dc.DrawEllipse(Brushes.White, null, Along(i + (_clock.Now * .32 + i * .37) % 1), 5.5, 5.5);
        }
        int goal = AnchorOf(Selected);
        double k = _clock.Now * .45 % 1.5;
        if (goal > 0 && k < 1 && !Busy && !StreetClock.Calm && !_book.IsComplete(Selected))
            using (dc.PushOpacity(.9 * Math.Sin(k * Math.PI)))
                StreetGlass.Bead(dc, Along(goal - 1 + k), 6, StreetPlan.ChapterOf(Selected).Light);
    }

    private static void Plate(DrawingContext dc, double x, double y, double lit, Color color, double s = 1)
    {
        double w = 60 * s, h = 15 * s, d = 15 * s;
        var side = StreetGlass.Ink(StreetGlass.Mix(Color.Parse("#15111F"), color, lit * .4));
        dc.DrawEllipse(side, null, new Point(x, y + d), w, h);
        dc.DrawRectangle(side, null, new Rect(x - w, y, w * 2, d));
        dc.DrawEllipse(StreetGlass.Ink(StreetGlass.Mix(Color.Parse("#2E2843"), color, lit * .55)), null, new Point(x, y), w, h);
        dc.DrawEllipse(null, StreetGlass.Line(StreetGlass.Ink(StreetGlass.Mix(Color.Parse("#5B5278"), color, lit)), 3.4 * s), new Point(x, y), w - 3, h - 2.4);
        if (lit > .02) dc.DrawEllipse(null, StreetGlass.Line(StreetGlass.Ink(StreetGlass.Fade(Colors.White, lit * .85)), 1.3 * s), new Point(x, y), w - 3, h - 2.4);
    }

    private void Signs(DrawingContext dc)
    {
        double now = _clock.Now;
        bool calm = StreetClock.Calm;
        for (int i = 0; i < 30; i++)
        {
            var a = _anchors[AnchorOf(i)];
            double x = a.X - Camera;
            if (x < -120 || x > W + 120) continue;
            var s = Stops[i];
            var (at, size) = Spot(i);
            var light = StreetPlan.ChapterOf(i).Light;
            if (s.Lit > .02)
                using (dc.PushTransform(Matrix.CreateScale(1, -.42) * Matrix.CreateTranslation(at.X + (calm ? 0 : Math.Sin(now * .9 + i) * 1.6), Ground + 8)))
                    NeonTile.DrawStreet(dc, _keys[i], 0, -(Ground - at.Y) * .36, size * 1.02, 1, now, 0, .17 * s.Lit);
            if (s.Lift < .99)
                dc.DrawLine(StreetGlass.Line(StreetGlass.Ink(StreetGlass.Fade(Color.Parse("#231D36"), 1 - s.Lift)), 7), new Point(x, a.Y), new Point(x, at.Y + size * .3));
            Plate(dc, x, a.Y, Math.Max(s.Lit, s.Lift * .55), light);
            if (s.Lit > .02)
                dc.DrawEllipse(new ImmutableRadialGradientBrush([new ImmutableGradientStop(0, StreetGlass.Fade(light, .1 * s.Lit)), new ImmutableGradientStop(1, StreetGlass.Fade(light, 0))], center: RelativePoint.Center, gradientOrigin: RelativePoint.Center, radiusX: RelativeScalar.Middle, radiusY: RelativeScalar.Middle), null, at, size * .9, size * .9);
            NeonTile.DrawStreet(dc, _keys[i], at.X, at.Y, size, s.Lit, now, s.Amp);
            // The next sign breathes: it wants to be lit.
            if (s.Lit < .02 && s.Lift > .1)
                NeonTile.DrawStreet(dc, _keys[i], at.X, at.Y, size, 1, now, calm ? 0 : .6, s.Lift * (calm ? .34 : .3 + .2 * Math.Sin(now * 2.6)));
            if (i != Selected && s.Lift < .95) Label(dc, _names[i], x, a.Y + 35, s.Lit > .5 || s.Hover ? "#FFF3FF" : "#8E86A8", 1 - s.Lift);
        }
    }

    private FormattedText Ink(string text, double size, string ink, FontWeight weight = FontWeight.Medium)
    {
        var color = Color.Parse(ink);
        var id = (text, size, color.ToUInt32(), weight);
        if (_ink.TryGetValue(id, out var made)) return made;
        made = StreetText.Ink(text, size, weight, StreetGlass.Ink(color));
        made.TextAlignment = TextAlignment.Center;
        made.MaxTextWidth = 168;
        return _ink[id] = made;
    }

    private void Label(DrawingContext dc, string text, double x, double y, string ink, double opacity)
    {
        using var fade = dc.PushOpacity(opacity);
        var words = Ink(text, 17, ink);
        var dark = Ink(text, 17, "#0B0A14");
        foreach (var (dx, dy) in new[] { (-2d, 0d), (2, 0), (0, -2), (0, 2.5) }) dc.DrawText(dark, new Point(x - 84 + dx, y + dy));
        dc.DrawText(words, new Point(x - 84, y));
    }

    private void Gates(DrawingContext dc)
    {
        for (int c = 0; c < 5; c++)
        {
            var a = _anchors[GateOf(c)];
            double x = a.X - Camera;
            if (x < -220 || x > W + 220) continue;
            bool last = c == 4;
            var arch = Arches[c];
            StreetChapter own = StreetPlan.Chapters[c], next = StreetPlan.Chapters[Math.Min(4, c + 1)];
            const double w = 98, top = 316;
            double bottom = a.Y + 4;
            var door = new StreamGeometry();
            using (var g = door.Open())
            {
                g.BeginFigure(new Point(x - w, bottom), true);
                g.LineTo(new Point(x - w, top + w));
                g.ArcTo(new Point(x + w, top + w), new Size(w, w), 0, false, SweepDirection.Clockwise);
                g.LineTo(new Point(x + w, bottom));
                g.EndFigure(true);
            }
            var hole = new Rect(x - w, top, w * 2, bottom - top);
            dc.DrawGeometry(StreetGlass.Ink("#08070F"), null, door);
            using (dc.PushGeometryClip(door))
            {
                using (dc.PushOpacity((last ? .3 : .34) + .45 * arch.Open)) dc.DrawRectangle(Shade(next.Deep, next.Light), null, hole);
                bool gold = last && arch.Open > .5;
                if (last || arch.Open <= .5)
                {
                    double tall = last ? 166 : 140, wide = tall * 859 / 869;
                    var who = StreetEmi.Cast(last ? "plain" : next.Outfit, gold);
                    var place = new Rect(x - wide / 2, bottom - tall - 6, wide, tall);
                    if (who != null) dc.DrawImage(who, place);
                    if (gold)
                    {
                        var face = Ink("^_^", 33, "#6B3206", FontWeight.Bold);
                        dc.DrawText(face, new Point(place.X + wide * .553 - 84, place.Y + tall * .48 - face.Height / 2));
                    }
                }
                double shutter = Ease.Mix((bottom - top) * (last ? 0 : Ease.Mix(.5, .2, StreetPlan.Lit(_book, c) / 6d)), 0, arch.Open);
                for (double y = top; y < top + shutter; y += 17)
                {
                    dc.DrawRectangle(StreetGlass.Ink("#2B2540"), null, new Rect(x - w, y, w * 2, 15));
                    dc.DrawRectangle(StreetGlass.Ink("#413858"), null, new Rect(x - w, y, w * 2, 4));
                }
            }
            var frame = new StreamGeometry();
            using (var g = frame.Open())
            {
                g.BeginFigure(new Point(x - w, bottom), false);
                g.LineTo(new Point(x - w, top + w));
                g.ArcTo(new Point(x + w, top + w), new Size(w, w), 0, false, SweepDirection.Clockwise);
                g.LineTo(new Point(x + w, bottom));
                g.EndFigure(false);
            }
            StreetGlass.Tube(dc, frame, 12);
            if (arch.Glow > 0) StreetGlass.Tube(dc, frame, 12, next.Light, arch.Glow);
            for (int j = 0; j < 6; j++)
            {
                double angle = Math.PI + (.5 + j) / 6 * Math.PI, on = Stops[c * 6 + j].Lit;
                var at = new Point(x + Math.Cos(angle) * (w + 27), top + w + Math.Sin(angle) * (w + 27));
                if (on > .02) dc.DrawEllipse(StreetGlass.Ink(StreetGlass.Fade(own.Light, .28 * on)), null, at, 20, 20);
                dc.DrawEllipse(StreetGlass.Ink("#15111F"), null, at, 10.5, 10.5);
                dc.DrawEllipse(on > .5 ? StreetGlass.Ink(own.Light) : StreetGlass.Dead, null, at, 8, 8);
                if (on > .5) dc.DrawEllipse(Brushes.White, null, at - new Vector(2, 2), 3.2, 3.2);
            }
            NeonTile.DrawStreet(dc, last ? "trophy" : "c" + (c + 2), x, top - 90, 124, arch.Glow, _clock.Now, StreetClock.Calm ? 0 : arch.Glow);
            Plate(dc, x, a.Y, arch.Glow, next.Light, 1.62);
        }
    }
}
