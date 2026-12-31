using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Windows.Street;

/// <summary>The street as a pass: five chapters side by side on one lit track, a card and its Sparkles for every
/// step, and a window with a prize behind glass after every six.</summary>
internal sealed class StreetScene : Control
{
    internal const double W = 1360, H = 860, Track = 285, Floor = 742;
    /// <summary>What <see cref="Hit"/> answers for the first prize window. The other four follow.</summary>
    internal const int Gate = 30;
    private const double CardTop = 331, CardWide = 156, CardHigh = 262, GateTop = 104, GateHigh = 622;
    private static readonly double[] Xs = [112, 282, 452, 622, 792, 962];
    private static readonly Color Night = Color.Parse("#0B0914"), Cellar = Color.Parse("#120E22"), Sill = Color.Parse("#0B0817");

    internal sealed class Stop { internal double Lit, Amp, Bump, Lift; internal bool Hover; }
    internal sealed class Arch { internal double Open, Glow, Ready; internal bool Hover; }
    private sealed record House(double X, double Width, double Height, (double X, double Y, double At)[] Windows);

    /// <summary>One chapter's shades, mixed once.</summary>
    private sealed record Shades(Color Light, Color Deep, Color Lamp, Color Top, Color Bottom, Color Edge, Color Tube, Color Coin, Color Near);

    private static readonly Shades[] Tints = StreetPlan.Chapters.Select(c => new Shades(c.Light, c.Deep, StreetGlass.Mix(c.Light, c.Deep, .3),
        StreetGlass.Mix(c.Deep, Color.Parse("#241D3D"), .18), StreetGlass.Mix(c.Deep, Cellar, .55), StreetGlass.Mix(c.Light, Color.Parse("#2A2344"), .5),
        StreetGlass.Mix(c.Light, Color.Parse("#2A2344"), .45), StreetGlass.Mix(c.Deep, Cellar, .5), StreetGlass.Mix(c.Deep, Cellar, .2))).ToArray();
    private static readonly Geometry Fan = Rays(400);
    private static readonly Geometry[] Sheen = [Slant(-150, -92, 640), Slant(-66, -42, 640)];

    private readonly StreetClock _clock;
    private readonly string[] _keys, _names;
    private readonly int[] _worth;
    private readonly bool[] _paid;
    private readonly List<House> _far = new(), _near = new();
    private readonly Dictionary<(string, double, uint, double), FormattedText> _ink = new();
    private readonly double[] _wake = new double[5];
    internal readonly Stop[] Stops = Enumerable.Range(0, 30).Select(_ => new Stop()).ToArray();
    internal readonly Arch[] Arches = Enumerable.Range(0, 5).Select(_ => new Arch()).ToArray();

    internal double Camera { get; set; }
    internal int Selected { get; set; }
    /// <summary>The step that is up, or -1. Its card glows until it is done.</summary>
    internal int Next { get; set; } = -1;
    internal bool Busy { get; set; }

    internal StreetScene(StreetClock clock, DiscoveryBook book, DiscoveryPlan plan)
    {
        _clock = clock;
        Width = W;
        Height = H;
        ClipToBounds = true;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        _keys = Enumerable.Range(0, 30).Select(i => StreetPlan.Sign(plan.At(i))).ToArray();
        _names = Enumerable.Range(0, 30).Select(i => StreetPlan.Name(plan.At(i))).ToArray();
        _worth = Enumerable.Range(0, 30).Select(i => DiscoveryRewards.Worth(book, i)).ToArray();
        _paid = Enumerable.Range(0, 30).Select(i => DiscoveryRewards.Paid(book, i)).ToArray();
        long seed = 7;
        double Next() => (seed = seed * 16807 % 2147483647) / 2147483647d;
        for (double x = -60; x < W * 5;)
        {
            double w = 60 + Next() * 90, h = 70 + Next() * 125;
            _far.Add(new(x, w, h, []));
            x += w + 4 + Next() * 20;
        }
        for (double x = -60; x < W * 5 + 400;)
        {
            double w = 100 + Next() * 120, h = 40 + Next() * 110;
            var windows = new List<(double, double, double)>();
            for (int r = 0; r < (int)((h - 16) / 24); r++)
            for (int c = 0; c < (int)((w - 22) / 22); c++)
                if (Next() < .5) windows.Add((14 + c * 22, 14 + r * 24, Next()));
            _near.Add(new(x, w, h, windows.ToArray()));
            x += w + 8 + Next() * 50;
        }
    }

    internal static double XOf(int slot) => slot / 6 * W + Xs[slot % 6];
    internal static double GateX(int chapter) => chapter * W + (chapter == 4 ? 1203 : 1198);
    private static double GateWide(int chapter) => chapter == 4 ? 276 : 248;
    internal int Chapter => Math.Clamp((int)Math.Round(Camera / W), 0, 4);

    internal int Hit(Point at)
    {
        double x = at.X + Camera;
        for (int i = 0; i < 30; i++)
            if (Math.Abs(x - XOf(i)) < CardWide / 2 && at.Y > Track - 30 && at.Y < CardTop + CardHigh) return i;
        for (int c = 0; c < 5; c++)
            if (Math.Abs(x - GateX(c)) < GateWide(c) / 2 && at.Y > GateTop && at.Y < GateTop + GateHigh) return Gate + c;
        return -1;
    }

    internal void Tick(double dt)
    {
        bool calm = StreetClock.Calm;
        for (int i = 0; i < 30; i++)
        {
            var s = Stops[i];
            double lift = i == Selected ? 1 : 0, amp = s.Hover || (lift > 0 && s.Lit > .5) ? 1 : 0;
            s.Lift = calm ? lift : Ease.Chase(s.Lift, lift, 12, dt);
            s.Amp = calm ? 0 : Ease.Chase(s.Amp, amp, 9, dt);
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

    // ---- painting

    private static IBrush Shade(params (double At, Color Ink)[] stops) => new ImmutableLinearGradientBrush(
        stops.Select(s => new ImmutableGradientStop(s.At, s.Ink)).ToArray(), startPoint: new RelativePoint(0, 0, RelativeUnit.Relative), endPoint: new RelativePoint(0, 1, RelativeUnit.Relative));

    private static IBrush Orb(Color inside, Color outside, double y, double reach) => new ImmutableRadialGradientBrush(
        [new ImmutableGradientStop(0, inside), new ImmutableGradientStop(1, outside)], center: new RelativePoint(.5, y, RelativeUnit.Relative),
        gradientOrigin: new RelativePoint(.5, y, RelativeUnit.Relative), radiusX: new RelativeScalar(reach, RelativeUnit.Relative), radiusY: new RelativeScalar(reach, RelativeUnit.Relative));

    /// <summary>Fourteen beams from one point.</summary>
    internal static Geometry Rays(double reach)
    {
        var fan = new StreamGeometry();
        using var g = fan.Open();
        for (int i = 0; i < 14; i++)
        {
            double a = i * Math.Tau / 14 - Math.PI / 2;
            g.BeginFigure(default, true);
            g.LineTo(new Point(Math.Cos(a - .09), Math.Sin(a - .09)) * reach);
            g.LineTo(new Point(Math.Cos(a + .09), Math.Sin(a + .09)) * reach);
            g.EndFigure(true);
        }
        return fan;
    }

    private static Geometry Slant(double from, double to, double high)
    {
        var glass = new StreamGeometry();
        using var g = glass.Open();
        double lean = high * .53;
        g.BeginFigure(new Point(from + lean, 0), true);
        g.LineTo(new Point(to + lean, 0));
        g.LineTo(new Point(to, high));
        g.LineTo(new Point(from, high));
        g.EndFigure(true);
        return glass;
    }

    public override void Render(DrawingContext dc)
    {
        double f = Math.Clamp(Camera / W, 0, 4);
        int left = (int)f, right = Math.Min(4, left + 1);
        double t = f - left;
        Town(dc, Ease.Mix(_wake[left], _wake[right], t), StreetGlass.Mix(Tints[left].Deep, Tints[right].Deep, t), StreetGlass.Mix(Tints[left].Light, Tints[right].Light, t));
        using var place = dc.PushTransform(Matrix.CreateTranslation(-Camera, 0));
        Rail(dc);
        for (int c = 0; c < 5; c++) if (Seen(GateX(c), 170)) Window(dc, c);
        for (int i = 0; i < 30; i++) if (i != Selected && Seen(XOf(i), 110)) Card(dc, i);
        if (Selected is >= 0 and < 30 && Seen(XOf(Selected), 110)) Card(dc, Selected);
        for (int i = 0; i < 30; i++) if (Seen(XOf(i), 110)) Coin(dc, i);
    }

    private bool Seen(double x, double reach) => x - Camera > -reach && x - Camera < W + reach;

    private void Town(DrawingContext dc, double wake, Color deep, Color light)
    {
        Color Air(Color with, double k) => StreetGlass.Mix(deep, with, k);
        dc.DrawRectangle(Shade((0, Air(Color.Parse("#0C0A18"), .72)), (1, Air(light, .34))), null, new Rect(0, 0, W, Track));
        IBrush far = StreetGlass.Ink(Air(light, .07)), wall = StreetGlass.Ink(Air(light, .2)), roof = StreetGlass.Ink(Air(light, .5)), dead = StreetGlass.Ink("#38080614");
        foreach (var b in _far)
        {
            double x = b.X - Camera * .35;
            if (x < W && x + b.Width > 0) dc.DrawRectangle(far, null, new Rect(x, Track - b.Height, b.Width, b.Height));
        }
        var glow = Enumerable.Range(0, 6).Select(i => (IBrush)StreetGlass.Ink(Color.FromArgb((byte)(255 * (.15 + .13 * i)), 255, 224, 150))).ToArray();
        foreach (var b in _near)
        {
            double x = b.X - Camera * .7, y = Track - b.Height;
            if (x > W || x + b.Width < 0) continue;
            dc.DrawRectangle(wall, null, new Rect(x, y, b.Width, b.Height));
            dc.DrawRectangle(roof, null, new Rect(x, y, b.Width, 2));
            foreach (var w in b.Windows)
            {
                double on = Math.Clamp((.25 + wake - w.At) * 5, 0, 1);
                dc.DrawRectangle(on > 0 ? glow[(int)(on * 5)] : dead, null, new Rect(x + w.X, y + w.Y, 10, 13));
            }
        }
        dc.DrawRectangle(Shade((0, Air(Cellar, .3)), (.62, Air(Color.Parse("#0F0B1F"), .6)), (1, Air(Sill, .82))), null, new Rect(0, Track, W, H - Track));
        var joint = new ImmutablePen(StreetGlass.Ink(StreetGlass.Fade(Air(Sill, .62), .5)), 2);
        int row = 0;
        for (double y = Track + 14; y < Floor; y += 32, row++)
        {
            dc.DrawLine(joint, new Point(0, y), new Point(W, y));
            for (double x = -(Camera % 80) - row % 2 * 40; x < W + 80; x += 80) dc.DrawLine(joint, new Point(x, y), new Point(x, Math.Min(Floor, y + 32)));
        }
        dc.DrawRectangle(StreetGlass.Ink(Air(Sill, .8)), null, new Rect(0, Floor, W, H - Floor));
        dc.DrawRectangle(StreetGlass.Ink(Air(light, .35)), null, new Rect(0, Floor, W, 3));
    }

    private void Rail(DrawingContext dc)
    {
        const double top = Track - 13;
        double from = Math.Max(-60, Camera - 40), to = Math.Min(GateX(4), Camera + W + 40);
        dc.DrawRectangle(StreetGlass.Ink(Night), null, new Rect(from, top - 4, to - from, 34));
        dc.DrawRectangle(Shade((0, Color.Parse("#4B4270")), (.45, Color.Parse("#2A2344")), (1, Color.Parse("#171228"))), null, new Rect(from, top, to - from, 26));
        void Fill(double a, double b, double lit, Shades s)
        {
            if (lit <= 0 || b < from || a > to) return;
            dc.DrawRectangle(Shade((0, s.Light), (.34, Colors.White), (.44, Colors.White), (.66, s.Light), (1, s.Deep)), null, new Rect(a, top, (b - a) * lit, 26));
        }
        for (int i = 0; i < 30; i++) Fill(i == 0 ? -60 : i % 6 == 0 ? GateX(i / 6 - 1) : XOf(i - 1), XOf(i), Stops[i].Lit, Tints[i / 6]);
        for (int c = 0; c < 5; c++) Fill(XOf(c * 6 + 5), GateX(c), Arches[c].Glow, Tints[c]);
    }

    private void Card(DrawingContext dc, int i)
    {
        var s = Stops[i];
        var tint = Tints[i / 6];
        double x = XOf(i), now = _clock.Now, grow = 1 + .06 * s.Lift, middle = CardTop + CardHigh / 2;
        bool calm = StreetClock.Calm;
        dc.DrawRectangle(StreetGlass.Ink(Night), null, new Rect(x - 9, 304, 18, 28));
        dc.DrawRectangle(StreetGlass.Ink("#2A2344"), null, new Rect(x - 6, 304, 12, 28));
        using var bump = dc.PushTransform(Matrix.CreateTranslation(-x, -middle) * Matrix.CreateScale(1 + s.Bump, 1 - s.Bump * .8) * Matrix.CreateTranslation(x, middle));
        using var lift = dc.PushTransform(Matrix.CreateTranslation(-x, -CardTop) * Matrix.CreateScale(grow, grow) * Matrix.CreateTranslation(x, CardTop));
        var box = new Rect(x - CardWide / 2, CardTop, CardWide, CardHigh);
        dc.DrawRectangle(StreetGlass.Ink("#66000000"), null, box.Deflate(2).Translate(new Vector(0, 14)), 24, 24);
        if (i == Next)
            using (dc.PushOpacity(calm ? .75 : .525 + .225 * Math.Cos(now * Math.Tau / 2.8)))
                dc.DrawRectangle(null, new ImmutablePen(StreetGlass.Ink(tint.Light), 6), box.Inflate(6), 30, 30);
        var edge = StreetGlass.Mix(StreetGlass.Mix(tint.Edge, tint.Light, s.Lit), Colors.White, s.Hover ? 1 : s.Lift);
        dc.DrawRectangle(StreetGlass.Ink(Night), null, box.Inflate(4), 28, 28);
        dc.DrawRectangle(StreetGlass.Ink(edge), null, box, 24, 24);
        dc.DrawRectangle(Shade((0, StreetGlass.Mix(tint.Top, tint.Light, s.Lit)), (1, StreetGlass.Mix(tint.Bottom, tint.Lamp, s.Lit))), null, box.Deflate(4), 20, 20);
        var pane = new Rect(box.X + 11, CardTop + 11, CardWide - 22, 162);
        dc.DrawRectangle(StreetGlass.Ink("#0C0A18"), null, pane, 15, 15);
        dc.DrawRectangle(Orb(StreetGlass.Fade(tint.Light, .4 * (.55 + .45 * s.Lit)), StreetGlass.Fade(tint.Light, 0), .5, .5), null, pane, 15, 15);
        double rest = Math.Max(s.Lift, i == Next ? 1 : 0) * .3 + .42;
        NeonTile.DrawStreet(dc, _keys[i], x, pane.Center.Y, 122, s.Lit, now, s.Amp);
        if (s.Lit < 1) NeonTile.DrawStreet(dc, _keys[i], x, pane.Center.Y, 122, 1, now, s.Amp, rest * (1 - s.Lit));
        Words(dc, _names[i], x, CardTop + 214, CardWide - 18, 76, 19, s.Lit > .5 ? "#140D22" : "#FFFFFF");
    }

    /// <summary>The star and the number of a step, on the track above its card. Where nothing is paid it is just a number.</summary>
    private void Coin(DrawingContext dc, int i)
    {
        var s = Stops[i];
        var tint = Tints[i / 6];
        double x = XOf(i), got = s.Lit > 0 && (_paid[i] || _worth[i] == 0) ? s.Lit : 0;
        // Done, but its Sparkles are still to come: a golden edge and no tick.
        bool waits = s.Lit > .5 && got == 0;
        using var bump = dc.PushTransform(Matrix.CreateTranslation(-x, -Track) * Matrix.CreateScale(1 + s.Bump, 1 - s.Bump * .8) * Matrix.CreateTranslation(x, Track));
        var box = new Rect(x - 59, Track - 28, 118, 56);
        var edge = waits ? Color.Parse("#FFC53D") : StreetGlass.Mix(i == Next ? Colors.White : tint.Edge, Colors.White, got);
        dc.DrawRectangle(StreetGlass.Ink(Night), null, box.Inflate(4), 32, 32);
        dc.DrawRectangle(StreetGlass.Ink(edge), null, box, 28, 28);
        dc.DrawRectangle(StreetGlass.Ink(StreetGlass.Mix(i == Next ? tint.Near : tint.Coin, tint.Light, got)), null, box.Deflate(4), 24, 24);
        var words = Ink((_worth[i] > 0 ? _worth[i] : i % 6 + 1).ToString(CultureInfo.CurrentCulture), 27, got > .5 ? "#170F26" : "#FFE08A", 0, FontWeight.Bold);
        double wide = words.WidthIncludingTrailingWhitespace, start = x - wide / 2;
        if (_worth[i] > 0)
        {
            start += 19;
            if (StreetFx.Star is { } star) dc.DrawImage(star, new Rect(start - 41, Track - 18.5, 37, 37));
        }
        dc.DrawText(words, new Point(start, Track - words.Height / 2 + 2));
        if (got > 0) Tick(dc, new Point(x + 52, Track - 23), 16 * got, 3);
    }

    private static void Tick(DrawingContext dc, Point at, double r, double rim)
    {
        dc.DrawEllipse(Brushes.White, null, at, r, r);
        dc.DrawEllipse(StreetGlass.Ink("#23B566"), null, at, Math.Max(0, r - rim), Math.Max(0, r - rim));
        var pen = StreetGlass.Line(Brushes.White, r * .21);
        Point P(double x, double y) => new(at.X + (x - 10) * r * .054, at.Y + (y - 10) * r * .054);
        dc.DrawLine(pen, P(3.5, 10.5), P(8, 15));
        dc.DrawLine(pen, P(8, 15), P(16.5, 5.5));
    }

    /// <summary>The prize window at the end of a chapter.</summary>
    private void Window(DrawingContext dc, int c)
    {
        var arch = Arches[c];
        var tint = Tints[c];
        bool grand = c == 4, calm = StreetClock.Calm;
        double x = GateX(c), wide = GateWide(c), r = grand ? 142 : 124;
        var box = new Rect(x - wide / 2, GateTop, wide, GateHigh);
        RoundedRect Arched(double inset, double foot) => new(box.Deflate(inset), Math.Max(0, r - inset), Math.Max(0, r - inset), foot, foot);
        if (arch.Ready > 0)
            using (dc.PushOpacity(arch.Ready * (calm ? .85 : .575 + .275 * Math.Cos(_clock.Now * Math.Tau / 2.4))))
                dc.DrawRectangle(null, new ImmutablePen(StreetGlass.Ink(tint.Light), 8), Arched(-12, 36));
        dc.DrawRectangle(StreetGlass.Ink(Night), null, Arched(0, 26));

        var room = new Rect(x - wide / 2 + 18, GateTop + 18, wide - 36, 436);
        using (dc.PushClip(new RoundedRect(room, r - 18, r - 18, 0, 0)))
        {
            dc.DrawRectangle(Orb(tint.Light, tint.Deep, .56, .74), null, room);
            using (dc.PushTransform(Matrix.CreateTranslation(x, room.Y + room.Height * .56)))
            using (dc.PushOpacity(grand ? .42 : .3))
                dc.DrawGeometry(Brushes.White, null, Fan);
            double size = grand ? 228 : 200, high = size * 869 / 859;
            StreetEmi.Draw(dc, StreetPlan.Chapters[c].Prize, new Rect(x - size / 2, room.Bottom - 12 - high, size, high), "^_^");
            if (arch.Open < 1)
                using (dc.PushTransform(Matrix.CreateTranslation(x, room.Y - room.Height * 1.01 * arch.Open)))
                {
                    dc.DrawGeometry(StreetGlass.Ink("#2EFFFFFF"), null, Sheen[0]);
                    dc.DrawGeometry(StreetGlass.Ink("#22FFFFFF"), null, Sheen[1]);
                    dc.DrawRectangle(StreetGlass.Ink("#B0FFFFFF"), null, new Rect(-room.Width / 2, room.Height - 12, room.Width, 12));
                    dc.DrawRectangle(StreetGlass.Ink(tint.Deep), null, new Rect(-32, room.Height - 9, 64, 6), 3, 3);
                }
        }
        dc.DrawRectangle(Shade((0, StreetGlass.Mix(tint.Light, Colors.White, .44)), (.3, tint.Light), (1, tint.Deep)), null, new Rect(room.X, GateTop + 440, room.Width, 16));
        double lit = Math.Max(arch.Glow, arch.Open);
        dc.DrawRectangle(null, new ImmutablePen(StreetGlass.Ink(StreetGlass.Mix(tint.Tube, tint.Light, lit)), 12), Arched(10, 16));
        dc.DrawRectangle(null, new ImmutablePen(StreetGlass.Ink(StreetGlass.Fade(Colors.White, arch.Hover ? 1 : .22 + .78 * lit)), 3), Arched(9.5, 17));
        var foot = new Rect(room.X, GateTop + 456, room.Width, GateHigh - 474);
        dc.DrawRectangle(Shade((0, tint.Top), (1, tint.Bottom)), null, new RoundedRect(foot, 0, 0, 12, 12));
        Words(dc, StreetPlan.Chapters[c].PrizeName, x, foot.Y + 54, foot.Width - 16, 60, grand ? 32 : 25, grand ? "#FFE08A" : "#FFFFFF", FontWeight.Bold);
        for (int j = 0; j < 6; j++)
        {
            var at = new Point(x + (j - 2.5) * 23, foot.Y + 101);
            bool on = Stops[c * 6 + j].Lit > .5;
            dc.DrawEllipse(on ? Brushes.White : StreetGlass.Ink("#8379A3"), null, at, 8, 8);
            dc.DrawEllipse(on ? StreetGlass.Ink(tint.Light) : StreetGlass.Ink(Night), null, at, 5, 5);
        }
        if (arch.Open > 0) Tick(dc, new Point(x + wide / 2 - 39, GateTop + 47), 25 * arch.Open, 4);
    }

    private FormattedText Ink(string text, double size, string ink, double wide = 0, FontWeight weight = FontWeight.SemiBold)
    {
        var color = Color.Parse(ink);
        var id = (text, size, color.ToUInt32(), wide);
        if (_ink.TryGetValue(id, out var made)) return made;
        made = StreetText.Ink(text, size, weight, StreetGlass.Ink(color));
        if (wide > 0) { made.TextAlignment = TextAlignment.Center; made.MaxTextWidth = wide; made.LineHeight = size * 1.16; }
        return _ink[id] = made;
    }

    // A name in the middle of a box. Long ones get smaller until they fit.
    private void Words(DrawingContext dc, string text, double x, double y, double wide, double high, double size, string ink, FontWeight weight = FontWeight.SemiBold)
    {
        var words = Ink(text, StreetText.Fit(text, size, wide, high, weight), ink, wide, weight);
        dc.DrawText(words, new Point(x - wide / 2, y - words.Height / 2));
    }
}
