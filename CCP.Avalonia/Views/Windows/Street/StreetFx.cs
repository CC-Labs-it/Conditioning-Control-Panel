using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;

namespace ConditioningControlPanel.Avalonia.Views.Windows.Street;

/// <summary>Sparks, rings and flying stars over one surface. Draws nothing, and costs nothing, while it is empty.</summary>
internal sealed class StreetFx : Control
{
    internal enum Spark { Dot, Tube, Star }

    private sealed class Bit
    {
        internal double T, Life, X, Y, Vx, Vy, Turn, Spin, Size, Gravity;
        internal Spark Kind;
        internal IImmutableBrush Ink = Brushes.Transparent;
        internal Action<DrawingContext, double>? Draw;
        internal Action? End;
    }

    private readonly StreetClock _clock;
    private readonly List<Bit> _bits = new();
    private readonly Random _random = new();
    internal int Alive => _bits.Count;

    internal StreetFx(StreetClock clock)
    {
        _clock = clock;
        IsHitTestVisible = false;
        AttachedToVisualTree += (_, _) => _clock.Frame += Tick;
        DetachedFromVisualTree += (_, _) => { _clock.Frame -= Tick; Clear(); };
    }

    internal static Bitmap? Star => SparkleStar.Shared;

    internal void Clear()
    {
        foreach (var bit in _bits.ToArray()) bit.End?.Invoke();
        _bits.Clear();
    }

    private static bool Off => StreetClock.Calm || (StreetClock.CalmForTests == null && !AmbientFxCanvas.Env.AllowParticles);

    private void Add(Bit bit)
    {
        _bits.Add(bit);
        _clock.Warm((bit.Life - Math.Min(0, bit.T)) * 1000 + 40);
    }

    internal void Burst(Point at, int count, IReadOnlyList<Color> colors, double speed = 260, double size = 5,
        Spark kind = Spark.Dot, double life = .8, double gravity = 420)
    {
        if (Off) return;
        for (int i = 0; i < count; i++)
        {
            double angle = _random.NextDouble() * Math.Tau, v = speed * (.35 + _random.NextDouble() * .75);
            Add(new Bit
            {
                X = at.X, Y = at.Y, Vx = Math.Cos(angle) * v, Vy = Math.Sin(angle) * v - speed * .25,
                Turn = _random.NextDouble() * 6, Spin = (_random.NextDouble() - .5) * 12, Kind = kind, Gravity = gravity,
                Size = size * (.6 + _random.NextDouble() * .8), Life = life * (.6 + _random.NextDouble() * .6),
                Ink = new ImmutableSolidColorBrush(colors[i % colors.Count])
            });
        }
    }

    internal void Ring(Point at, double radius, Color color, double width = 7, double ms = 480)
    {
        if (Off) return;
        var ink = new ImmutableSolidColorBrush(color);
        Add(new Bit
        {
            Life = ms / 1000,
            Draw = (dc, u) =>
            {
                double r = 8 + (radius - 8) * Ease.Out(u);
                using (dc.PushOpacity(1 - u)) dc.DrawEllipse(null, new ImmutablePen(ink, width * (1 - u) + .5), at, r, r);
            }
        });
    }

    /// <summary>Stars leave one place, arc, and land on another. Each landing calls <paramref name="hit"/>.</summary>
    internal Task Fly(Point from, Point to, int count, Action<int> hit, double size = 15, double ms = 640)
    {
        if (Off)
        {
            for (int i = 0; i < count; i++) hit(i);
            return Task.CompletedTask;
        }
        var all = new TaskCompletionSource();
        int left = count;
        for (int i = 0; i < count; i++)
        {
            int n = i;
            var bend = new Point(from.X + (_random.NextDouble() - .5) * 110, from.Y - 60 - _random.NextDouble() * 90);
            Add(new Bit
            {
                T = -i * .07, Life = ms / 1000,
                End = () => { hit(n); if (--left == 0) all.TrySetResult(); },
                Draw = (dc, u) =>
                {
                    double e = Ease.Both(u), q = 1 - e, s = size * (1 + .5 * Math.Sin(u * Math.PI));
                    double x = q * q * from.X + 2 * q * e * bend.X + e * e * to.X, y = q * q * from.Y + 2 * q * e * bend.Y + e * e * to.Y;
                    DrawStar(dc, x, y, s, u * 5 + n);
                }
            });
        }
        return all.Task;
    }

    /// <summary>A short floating word such as "+30".</summary>
    internal void Word(Point at, string text, Color color, double size = 38, double ms = 1000)
    {
        if (Off) return;
        var label = StreetText.Ink(text, size, FontWeight.Bold, new ImmutableSolidColorBrush(color));
        var shape = label.BuildGeometry(new Point(-label.Width / 2, -label.Height / 2));
        var edge = new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#1B0F2C")), size * .24, lineJoin: PenLineJoin.Round);
        Add(new Bit
        {
            Life = ms / 1000,
            Draw = (dc, u) =>
            {
                double s = Ease.Thud(Math.Clamp(u * 4, 0, 1));
                using var place = dc.PushTransform(Matrix.CreateScale(s, s) * Matrix.CreateTranslation(at.X, at.Y - 46 * Ease.Out(u)));
                using var fade = dc.PushOpacity(u < .7 ? 1 : (1 - u) / .3);
                if (shape != null) dc.DrawGeometry(null, edge, shape);
                dc.DrawText(label, new Point(-label.Width / 2, -label.Height / 2));
            }
        });
    }

    private void Tick(double dt)
    {
        if (_bits.Count == 0) return;
        foreach (var bit in _bits.ToArray())
        {
            bit.T += dt;
            if (bit.T < 0) continue;
            if (bit.T >= bit.Life) { _bits.Remove(bit); bit.End?.Invoke(); continue; }
            double drag = 1 - 1.6 * dt;
            bit.Vx *= drag;
            bit.Vy = bit.Vy * drag + bit.Gravity * dt;
            bit.X += bit.Vx * dt;
            bit.Y += bit.Vy * dt;
            bit.Turn += bit.Spin * dt;
        }
        InvalidateVisual();
    }

    private static void DrawStar(DrawingContext dc, double x, double y, double s, double turn)
    {
        if (Star is not { } star) return;
        using (dc.PushTransform(Matrix.CreateRotation(turn) * Matrix.CreateTranslation(x, y)))
            dc.DrawImage(star, new Rect(-s, -s, s * 2, s * 2));
    }

    public override void Render(DrawingContext dc)
    {
        foreach (var bit in _bits)
        {
            if (bit.T < 0) continue;
            double u = Math.Clamp(bit.T / bit.Life, 0, 1);
            if (bit.Draw != null) { bit.Draw(dc, u); continue; }
            using var fade = dc.PushOpacity(u < .7 ? 1 : (1 - u) / .3);
            switch (bit.Kind)
            {
                case Spark.Star: DrawStar(dc, bit.X, bit.Y, bit.Size * 1.6, bit.Turn); break;
                case Spark.Tube:
                    var reach = new Vector(Math.Cos(bit.Turn), Math.Sin(bit.Turn)) * bit.Size * 1.6;
                    var middle = new Point(bit.X, bit.Y);
                    dc.DrawLine(new ImmutablePen(bit.Ink, bit.Size, lineCap: PenLineCap.Round), middle - reach, middle + reach);
                    dc.DrawLine(new ImmutablePen(Brushes.White, bit.Size * .38, lineCap: PenLineCap.Round), middle - reach, middle + reach);
                    break;
                default:
                    double r = bit.Size * (1 - u * .8) * .6;
                    dc.DrawEllipse(bit.Ink, null, new Point(bit.X, bit.Y), r, r);
                    break;
            }
        }
    }
}

/// <summary>The street's round lettering. Letters drop in one after another and a long name shrinks to fit.</summary>
internal sealed class StreetText : Control
{
    internal static readonly FontFamily Face = new(AppFonts.Fredoka);
    private readonly StreetClock _clock;
    private readonly double _size;
    private readonly FontWeight _weight;
    private readonly List<(FormattedText Glyph, double X)> _letters = new();
    private string _text = "";
    private IBrush _ink = Brushes.White;
    private double _width, _height, _born = double.NegativeInfinity;
    private bool _moving;

    internal double Step { get; init; } = .024;
    internal bool Centered { get; init; }
    internal string Text => _text;

    internal StreetText(StreetClock clock, double size, FontWeight weight = FontWeight.SemiBold)
    {
        _clock = clock;
        _size = size;
        _weight = weight;
        IsHitTestVisible = false;
        AttachedToVisualTree += (_, _) => _clock.Frame += Tick;
        DetachedFromVisualTree += (_, _) => _clock.Frame -= Tick;
    }

    internal static FormattedText Ink(string text, double size, FontWeight weight, IBrush brush) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(Face, FontStyle.Normal, weight), size, brush);

    private static readonly Dictionary<(string, double, double, double, FontWeight), double> Fits = new();

    /// <summary>The largest size at which a text fits a box without breaking a word, never under 12.</summary>
    internal static double Fit(string text, double size, double wide, double high, FontWeight weight)
    {
        var id = (text, size, wide, high, weight);
        if (Fits.TryGetValue(id, out var known)) return known;
        double s = size;
        for (; s > 12; s--)
        {
            var all = Ink(text, s, weight, Brushes.White);
            all.MaxTextWidth = wide;
            all.LineHeight = s * 1.16;
            // Japanese and Chinese break anywhere, everything else only between words.
            if (all.Height <= high && System.Linq.Enumerable.All(text.Split(' '), w => w.Length == 0 || w[0] is > '\u2E7F' and < '\uAC00' ||
                Ink(w, s, weight, Brushes.White).Width <= wide)) break;
        }
        return Fits[id] = s;
    }

    internal void Say(string text, IBrush? ink = null, bool drop = true)
    {
        _text = text;
        _ink = ink ?? _ink;
        _letters.Clear();
        global::Avalonia.Automation.AutomationProperties.SetName(this, text);
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            var letter = elements.GetTextElement();
            var before = Ink(text[..elements.ElementIndex], _size, _weight, _ink);
            _letters.Add((Ink(letter, _size, _weight, _ink), before.WidthIncludingTrailingWhitespace));
        }
        var whole = Ink(text, _size, _weight, _ink);
        _width = whole.WidthIncludingTrailingWhitespace;
        _height = whole.Height;
        _moving = drop && !StreetClock.Calm;
        _born = _moving ? _clock.Now : double.NegativeInfinity;
        if (_moving) _clock.Warm(420 + _letters.Count * Step * 1000);
        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size available) => new(Math.Min(_width, available.Width), _height);

    private void Tick(double dt)
    {
        if (!_moving) return;
        if (_clock.Now - _born > .4 + _letters.Count * Step) _moving = false;
        InvalidateVisual();
    }

    public override void Render(DrawingContext dc)
    {
        double fit = _width > Bounds.Width && _width > 0 ? Math.Max(.4, Bounds.Width / _width) : 1;
        double left = Centered ? (Bounds.Width - _width * fit) / 2 : 0;
        using var place = dc.PushTransform(Matrix.CreateScale(fit, fit) * Matrix.CreateTranslation(left, (Bounds.Height - _height * fit) / 2));
        for (int i = 0; i < _letters.Count; i++)
        {
            var (glyph, x) = _letters[i];
            double t = Math.Clamp((_clock.Now - _born - i * Step) / .36, 0, 1);
            if (!_moving || t >= 1) { dc.DrawText(glyph, new Point(x, 0)); continue; }
            if (t <= 0) continue;
            double e = Ease.Thud(t), s = .7 + .3 * e, mx = x + glyph.Width / 2, my = _height / 2;
            using var fade = dc.PushOpacity(Math.Min(1, t * 3));
            using var drop = dc.PushTransform(Matrix.CreateTranslation(-mx, -my) * Matrix.CreateScale(s, s)
                * Matrix.CreateRotation(-.21 * (1 - e)) * Matrix.CreateTranslation(mx, my - 22 * (1 - e)));
            dc.DrawText(glyph, new Point(x, 0));
        }
    }
}
