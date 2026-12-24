using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ConditioningControlPanel.Avalonia.Views.Features;

namespace ConditioningControlPanel.Avalonia.Views.Windows.Street;

/// <summary>Glass tube, light and bricks: the drawing every street surface shares.</summary>
internal static class StreetGlass
{
    private static readonly Dictionary<string, IImmutableSolidColorBrush> Inks = new();
    internal static readonly IImmutableBrush Dark = Ink("#0B0816"), Dead = Ink("#4B4468"), Shine = Ink("#8A81A8"), White = Ink("#FFFCFF");

    internal static IImmutableSolidColorBrush Ink(string hex)
    {
        lock (Inks) return Inks.TryGetValue(hex, out var ink) ? ink : Inks[hex] = new ImmutableSolidColorBrush(Color.Parse(hex));
    }
    // Colours that move are never kept.
    internal static IImmutableSolidColorBrush Ink(Color color) => new ImmutableSolidColorBrush(color);

    internal static Color Fade(Color c, double alpha) => Color.FromArgb((byte)(255 * Math.Clamp(alpha, 0, 1)), c.R, c.G, c.B);
    internal static Color Mix(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        byte M(byte x, byte y) => (byte)Math.Round(x + (y - x) * t);
        return Color.FromRgb(M(a.R, b.R), M(a.G, b.G), M(a.B, b.B));
    }

    /// <summary>A panel in the chapter's light, so it stands apart from the purple ones around it (owner, 2026-12-24).</summary>
    internal static void Coat(Border plate, Color light)
    {
        Color Tint(double share) => Mix(Color.Parse("#130E24"), light, share);
        plate.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Tint(.34), 0), new GradientStop(Tint(.2), .55), new GradientStop(Tint(.28), 1) }
        }.ToImmutable();
        plate.BorderBrush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(light, 0), new GradientStop(Tint(.6), 1) }
        }.ToImmutable();
    }

    internal static IPen Line(IBrush ink, double width) => new ImmutablePen((IImmutableBrush)ink, width, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

    internal static Geometry Path(IReadOnlyList<Point> points)
    {
        var shape = new StreamGeometry();
        using var g = shape.Open();
        g.BeginFigure(points[0], false);
        for (int i = 1; i < points.Count; i++) g.LineTo(points[i]);
        g.EndFigure(false);
        return shape;
    }

    /// <summary>A tube along a path. Without a colour the glass is dead; with one it is lit and has a white core.</summary>
    internal static void Tube(DrawingContext dc, Geometry path, double width, Color? light = null, double opacity = 1)
    {
        using var fade = dc.PushOpacity(opacity);
        void Stroke(IBrush ink, double w, double alpha = 1)
        {
            using var a = dc.PushOpacity(alpha);
            dc.DrawGeometry(null, Line(ink, w), path);
        }
        if (light is not { } color)
        {
            Stroke(Dark, width + 4);
            Stroke(Dead, width);
            Stroke(Shine, width * .24, .9);
            return;
        }
        var ink = Ink(color);
        Stroke(ink, width * 3.1, .12);
        Stroke(ink, width * 2, .22);
        Stroke(ink, width);
        Stroke(White, width * .4, .95);
    }

    internal static void Bead(DrawingContext dc, Point at, double r, Color color)
    {
        if (r <= 0) return;
        foreach (var (k, a) in new[] { (3.2, .14), (2.0, .3), (1.15, 1.0) })
            using (dc.PushOpacity(a)) dc.DrawEllipse(Ink(color), null, at, r * k, r * k);
        dc.DrawEllipse(White, null, at, r * .62, r * .62);
    }

    internal static void Plug(DrawingContext dc, Point at, double r, Color color)
    {
        dc.DrawRectangle(Dark, null, new Rect(at.X - r, at.Y - r, r * 2, r * 2), 8, 8);
        double q = r - 3.5;
        dc.DrawRectangle(Ink(color), null, new Rect(at.X - q, at.Y - q, q * 2, q * 2), 5, 5);
        dc.DrawRectangle(Ink("#66FFFFFF"), null, new Rect(at.X - r + 7, at.Y - r + 5, Math.Max(0, r * 2 - 14), 2.5));
    }

    /// <summary>Bricks that only show where a lit sign throws light on them.</summary>
    internal static void Bricks(DrawingContext dc, Size wall, Point at, double reach, Color light, double opacity)
    {
        if (opacity < .01) return;
        var glow = new ImmutableRadialGradientBrush(
            [new ImmutableGradientStop(0, light), new ImmutableGradientStop(1, Fade(light, 0))],
            center: new RelativePoint(at, RelativeUnit.Absolute), gradientOrigin: new RelativePoint(at, RelativeUnit.Absolute),
            radiusX: new RelativeScalar(reach, RelativeUnit.Absolute), radiusY: new RelativeScalar(reach, RelativeUnit.Absolute));
        var pen = new ImmutablePen(glow, 1.4);
        using var fade = dc.PushOpacity(opacity);
        using var near = dc.PushClip(new Rect(at.X - reach, 0, reach * 2, wall.Height));
        double from = Math.Max(0, at.X - reach), to = Math.Min(wall.Width, at.X + reach);
        for (int row = 0; row * 13 < wall.Height; row++)
        {
            double y = row * 13 + .5;
            dc.DrawLine(pen, new Point(from, y), new Point(to, y));
            for (double x = Math.Floor(from / 30) * 30 + row % 2 * 15; x < to; x += 30)
                dc.DrawLine(pen, new Point(x, y), new Point(x, y + 13));
        }
    }
}

/// <summary>One sign as an element of its own.</summary>
internal sealed class StreetSign : Control
{
    private readonly StreetClock _clock;
    private double _sway;
    internal string Key { get; private set; }
    internal double Lit { get; private set; }
    internal bool Dance { get; set; }
    /// <summary>How much colour the sign shows before it is lit.</summary>
    internal double Rest { get; init; }

    internal StreetSign(StreetClock clock, string key, double size)
    {
        _clock = clock;
        Key = key;
        Width = size * 1.17;
        Height = size;
        IsHitTestVisible = false;
        AttachedToVisualTree += (_, _) => _clock.Frame += Tick;
        DetachedFromVisualTree += (_, _) => _clock.Frame -= Tick;
    }

    internal event Action? Changed;
    internal void Set(string key, double lit) { Key = key; Lit = lit; Repaint(); }
    private void Repaint() { InvalidateVisual(); Changed?.Invoke(); }

    internal System.Threading.Tasks.Task To(double lit, double ms = 420)
    {
        double from = Lit;
        return _clock.Tween(ms, Ease.Out, p => { Lit = Ease.Mix(from, lit, p); Repaint(); });
    }

    private void Tick(double dt)
    {
        double was = _sway;
        _sway = StreetClock.Calm ? 0 : Ease.Chase(_sway, Dance ? 1 : 0, 9, dt);
        if (_sway > .01 || was > .01) InvalidateVisual();
    }

    public override void Render(DrawingContext dc)
    {
        NeonTile.DrawStreet(dc, Key, Bounds.Width / 2, Bounds.Height / 2, Bounds.Height, Lit, _clock.Now, _sway);
        if (Rest > 0 && Lit < 1) NeonTile.DrawStreet(dc, Key, Bounds.Width / 2, Bounds.Height / 2, Bounds.Height, 1, _clock.Now, _sway, Rest * (1 - Lit));
    }
}

/// <summary>A star and a number.</summary>
internal static class StreetPay
{
    internal static StackPanel Chip(string text, double size = 18, double star = 25)
    {
        var value = Words(text, size, "#FFD86A");
        return new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center,
            Children = { new Image { Source = StreetFx.Star, Width = star, Height = star }, value }
        };
    }

    internal static TextBlock Words(string text, double size, string ink, FontWeight weight = FontWeight.SemiBold) => new()
    {
        Text = text, FontFamily = StreetText.Face, FontSize = size, FontWeight = weight,
        Foreground = StreetGlass.Ink(ink), VerticalAlignment = VerticalAlignment.Center
    };
}
