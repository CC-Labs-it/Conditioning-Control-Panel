using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls.Super;
using ConditioningControlPanel.Controls.Preview;
using ConditioningControlPanel.Controls.Preview.Scenes;

namespace ConditioningControlPanel.Avalonia.Views.Windows.Street;

/// <summary>
/// Everything that is drawn over the page during a step: the dimmed surroundings, the cable from the real control
/// to the sign, the hand that shows the gesture, EMI and the sparks. It never takes a click.
/// </summary>
internal sealed class StreetStage : Panel
{
    private sealed class Layer(Action<DrawingContext> draw) : Control
    {
        public override void Render(DrawingContext dc) => draw(dc);
    }
    private sealed class Pulse { internal double U; internal Action? Done; }

    private readonly StreetClock _clock;
    private readonly StreetBar _bar;
    private readonly Color _light;
    private readonly Layer _dim, _wire, _hand;
    private readonly MatrixTransform _emiAt = new();
    private readonly List<Pulse> _pulses = new();
    private Control? _target, _row;
    private ScrollViewer? _host;
    private EffectPreview? _preview;
    private PreviewBubbleGlass.BubbleItem? _bubble;
    private Rect? _rowBox, _previewBox, _frameBox;
    private string? _label;
    private Rect _barBox;
    private double _k = 1, _shade, _shake, _on, _handTime = -.75, _swing;
    private bool _touched, _lit;

    internal StreetEmi Emi { get; }
    internal StreetFx Fx { get; }
    internal double Scale => _k;
    internal bool Aimed => _target != null;
    internal bool Touched => _touched;
    internal Rect? TargetBox => _rowBox ?? _previewBox;
    internal double Shade => _shade;
    /// <summary>The preview's glowing frame and its name, while a step has something to show there.</summary>
    internal Rect? FrameBox => _label == null ? null : _frameBox;
    internal string? Label => _label;

    internal StreetStage(StreetClock clock, StreetBar bar, Color light, string outfit)
    {
        _clock = clock;
        _bar = bar;
        _light = light;
        IsHitTestVisible = false;
        ZIndex = 9990;
        _dim = new Layer(DrawDim);
        _wire = new Layer(DrawWire);
        _hand = new Layer(DrawHand);
        Emi = new StreetEmi(clock, 92, outfit);
        Fx = new StreetFx(clock);
        Children.Add(_dim);
        Children.Add(_wire);
        Children.Add(new Panel
        {
            Width = 92, Height = 94, HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left,
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top, RenderTransform = _emiAt,
            RenderTransformOrigin = RelativePoint.TopLeft, Children = { Emi }
        });
        Children.Add(_hand);
        Children.Add(Fx);
        _clock.Frame += Tick;
        bar.LayoutUpdated += Moved;
        DetachedFromVisualTree += (_, _) => { _clock.Frame -= Tick; bar.LayoutUpdated -= Moved; Drop(); };
    }

    /// <summary>Plugs the cable into a control. The lit area is its whole row, not only the thumb.</summary>
    internal void Aim(Control target, ScrollViewer? host, EffectPreview? preview, string? label = null)
    {
        Drop();
        _label = label;
        _target = target;
        _host = host ?? target.FindAncestorOfType<ScrollViewer>();
        _preview = target as EffectPreview ?? preview;
        _row = target;
        if (target is Slider or CheckBox or TextBox)
            foreach (var parent in target.GetVisualAncestors().OfType<Control>())
            {
                if (parent is ScrollViewer || parent.Bounds.Height > 80 || parent.Bounds.Height < 1) break;
                _row = parent;
            }
        target.LayoutUpdated += Moved;
        StreetClock.Play(() => _clock.Tween(380, Ease.Out, p => { _shade = .56 * p; _dim.InvalidateVisual(); }));
        Locate();
    }

    private void Drop()
    {
        if (_target != null) _target.LayoutUpdated -= Moved;
        _target = null;
    }

    private void Moved(object? sender, EventArgs e) => Locate();

    internal Point? Middle(Visual? visual, double x = .5, double y = .5) =>
        visual?.TransformToVisual(this) is { } to ? to.Transform(new Point(visual.Bounds.Width * x, visual.Bounds.Height * y)) : null;

    private Rect? Box(Visual? visual, Rect area) =>
        visual is { IsEffectivelyVisible: true } && visual.TransformToVisual(this) is { } to ? area.TransformToAABB(to) : null;

    private void Locate()
    {
        if (!this.IsAttachedToVisualTree() || _bar.Body.TransformToVisual(this) is not { } to) return;
        _k = to.M11;
        var bar = new Rect(0, 0, StreetBar.W, StreetBar.H).TransformToAABB(to);
        Rect? view = Box(_host, new Rect(_host?.Bounds.Size ?? default)), row = null, preview = null, frame = null;
        Rect? Seen(Rect? box) => box is not { } b ? null : view is not { } v ? b : b.Intersect(v) is { Width: > 24, Height: > 14 } cut ? cut : null;
        if (_target != null)
        {
            if (_preview is { PageWideEnough: true }) (preview, frame) = (Seen(Box(_preview, _preview.RasterBand)), Seen(Box(_preview, new Rect(_preview.Bounds.Size))));
            // A roomy page scrolls its options inside the host, beside a preview that stands still.
            if (_target.FindAncestorOfType<ScrollViewer>() is { } own && own != _host) view = Box(own, new Rect(own.Bounds.Size));
            if (_target is not EffectPreview) row = Seen(Box(_row, new Rect(_row!.Bounds.Size)))?.Inflate(new Thickness(6 * _k, 3 * _k));
        }
        var place = Matrix.CreateScale(_k, to.M22) * Matrix.CreateTranslation(to.Transform(new Point(158, -90)));
        if (_emiAt.Matrix != place) _emiAt.Matrix = place;
        if (bar == _barBox && row == _rowBox && preview == _previewBox && frame == _frameBox) return;
        (_barBox, _rowBox, _previewBox, _frameBox) = (bar, row, preview, frame);
        _dim.InvalidateVisual();
        _wire.InvalidateVisual();
        _hand.InvalidateVisual();
    }

    /// <summary>The first touch puts the hand away and stops the pulse. The cable stays.</summary>
    internal void Touch()
    {
        if (_touched) return;
        _touched = true;
        _hand.InvalidateVisual();
        _wire.InvalidateVisual();
    }

    /// <summary>Sends light down the cable; <paramref name="done"/> runs when it reaches the sign.</summary>
    internal void Send(Action done)
    {
        if (StreetClock.Calm || Ends() == null) { done(); return; }
        _pulses.Add(new Pulse { Done = done });
        _clock.Warm(480);
    }

    /// <summary>The sign is lit: the page comes back to full light and the cable stays on.</summary>
    internal void Light()
    {
        Touch();
        _lit = true;
        if (StreetClock.Calm) _on = 1;
        double from = _shade;
        StreetClock.Play(() => _clock.Tween(700, Ease.Both, p => { _shade = from * (1 - p); _dim.InvalidateVisual(); }));
        _wire.InvalidateVisual();
    }

    private void Tick(double dt)
    {
        Locate();
        if (_target == null) return;
        _shake *= Math.Exp(-3 * dt);
        _on = StreetClock.Calm ? _lit ? 1 : 0 : Ease.Chase(_on, _lit ? 1 : 0, 9, dt);
        _swing = StreetClock.Calm ? 0 : Math.Sin(_clock.Now * 1.3) * 2 + Math.Sin(_clock.Now * 15) * _shake;
        for (int i = _pulses.Count - 1; i >= 0; i--)
        {
            var pulse = _pulses[i];
            pulse.U += dt / .36;
            if (pulse.U <= 1.02) continue;
            _pulses.RemoveAt(i);
            _shake = 5;
            pulse.Done?.Invoke();
        }
        _handTime += dt;
        _wire.InvalidateVisual();
        if (!_touched) _hand.InvalidateVisual();
    }

    private void DrawDim(DrawingContext dc)
    {
        if (_shade < .005) return;
        Geometry shade = new RectangleGeometry(new Rect(Bounds.Size));
        foreach (var (box, round) in new[] { (_rowBox, 14d), (FrameBox ?? _previewBox, 16d), (_barBox.Width > 0 ? _barBox : (Rect?)null, 28d) })
            if (box is { } hole)
                shade = new CombinedGeometry(GeometryCombineMode.Exclude, shade, new RectangleGeometry(hole) { RadiusX = round * _k, RadiusY = round * _k });
        dc.DrawGeometry(StreetGlass.Ink(StreetGlass.Fade(Color.Parse("#080612"), _shade)), null, shade);
    }

    private (Point From, Point To)? Ends()
    {
        var end = Middle(_bar.Sign, .5, .04);
        if (end == null) return null;
        if (_rowBox is { } row) return (new Point(row.Left, row.Center.Y), end.Value);
        return _previewBox is { } p ? (new Point(p.Center.X, p.Bottom - 4 * _k), end.Value) : null;
    }

    private Point[]? Curve()
    {
        if (Ends() is not { } ends) return null;
        var (a, b) = ends;
        double dx = a.X - b.X, dy = b.Y - a.Y, s = _k;
        // Close by, the tube drops down the gutter beside the row. From across the page it hangs.
        bool hang = dx > 330 * s;
        Point c1 = hang ? new(a.X - dx * .24, a.Y + Math.Max(40 * s, dy * .7)) : new(a.X - 58 * s, a.Y + dy * .08);
        Point c2 = hang ? new(b.X + dx * .06, b.Y - Math.Max(70 * s, dy * .6)) : new(b.X - Math.Clamp(70 * s - dx * .3, -40 * s, 90 * s), b.Y - Math.Max(40 * s, dy * .3));
        var points = new Point[65];
        for (int i = 0; i <= 64; i++)
        {
            double t = i / 64d, q = 1 - t, w = Math.Sin(t * Math.PI) * _swing * s;
            double x = q * q * q * a.X + 3 * q * q * t * c1.X + 3 * q * t * t * c2.X + t * t * t * b.X;
            double y = q * q * q * a.Y + 3 * q * q * t * c1.Y + 3 * q * t * t * c2.Y + t * t * t * b.Y;
            points[i] = hang ? new(x, y + w) : new(x + w, y);
        }
        return points;
    }

    private static Point On(Point[] p, double u)
    {
        double f = Math.Clamp(u, 0, 1) * 64;
        int i = Math.Min(63, (int)f);
        return p[i] + (p[i + 1] - p[i]) * (f - i);
    }

    private static Geometry Part(Point[] p, double from, double to)
    {
        from = Math.Clamp(from, 0, 1);
        to = Math.Clamp(to, 0, 1);
        var cut = new List<Point> { On(p, from) };
        for (int i = (int)Math.Ceiling(from * 64); i < to * 64; i++) cut.Add(p[i]);
        cut.Add(On(p, to));
        return StreetGlass.Path(cut);
    }

    private void DrawWire(DrawingContext dc)
    {
        double s = _k, now = _clock.Now;
        if (_target != null && !_touched && !_lit && TargetBox is { } box)
        {
            // The glow that pulses until the first click.
            double beat = StreetClock.Calm ? .8 : .45 + .4 * Math.Cos(now * 3);
            foreach (var (width, alpha) in new[] { (11d, .22), (4d, 1d) })
                dc.DrawRectangle(null, StreetGlass.Line(StreetGlass.Ink(StreetGlass.Fade(_light, alpha * beat)), width * s), box, 14 * s, 14 * s);
        }
        if (FrameBox is { } screen) DrawFrame(dc, screen);
        if (Curve() is not { } wire) return;
        double tube = 7 * s;
        StreetGlass.Tube(dc, Part(wire, 0, 1), tube);
        if (_on > .01) StreetGlass.Tube(dc, Part(wire, 0, 1), tube, _light, _on);
        if (!_touched && !StreetClock.Calm)
        {
            double u = now * .42 % 1.35;
            if (u < 1) StreetGlass.Bead(dc, On(wire, 1 - u), 4.6 * s * Math.Min(1, Math.Min(u * 9, (1 - u) * 9)), _light);
        }
        foreach (var pulse in _pulses)
        {
            double e = pulse.U * pulse.U * .4 + pulse.U * .6;
            StreetGlass.Tube(dc, Part(wire, e - .2, e), tube, _light);
            StreetGlass.Bead(dc, On(wire, e), tube, _light);
        }
        var plug = _touched || _lit ? _light : Color.Parse("#6B618F");
        StreetGlass.Plug(dc, wire[0], 13 * s, plug);
        StreetGlass.Plug(dc, wire[64], 12 * s, plug);
    }

    // A slow breath, never a flash: the frame stays lit and only its halo swells.
    private void DrawFrame(DrawingContext dc, Rect box)
    {
        double s = _k, beat = StreetClock.Calm ? .85 : .72 + .28 * Math.Sin(_clock.Now * 2.1);
        foreach (var (width, alpha) in new[] { (26d, .13 * beat), (14d, .28 * beat), (5d, 1d) })
            dc.DrawRectangle(null, StreetGlass.Line(StreetGlass.Ink(StreetGlass.Fade(_light, alpha)), width * s), box, 16 * s, 16 * s);
        var words = StreetText.Ink(_label!, 19 * s, FontWeight.SemiBold, StreetGlass.Ink("#140B24"));
        double w = words.WidthIncludingTrailingWhitespace + 34 * s, h = 34 * s;
        var tag = new Rect(box.Center.X - w / 2, box.Top - h * .62, w, h);
        dc.DrawRectangle(StreetGlass.Ink(StreetGlass.Mix(Color.Parse("#130E24"), _light, .3)), null, tag.Translate(new Vector(0, 4 * s)), h / 2, h / 2);
        dc.DrawRectangle(StreetGlass.Ink(_light), null, tag, h / 2, h / 2);
        dc.DrawText(words, new Point(tag.X + 17 * s, tag.Center.Y - words.Height / 2 + 1.5 * s));
    }

    private static readonly Geometry Hand = Geometry.Parse("M13 5.5a4.2 4.2 0 0 1 8.4 0V20a4 4 0 0 1 5.6 2.3 4 4 0 0 1 5.4 2.2 3.7 3.7 0 0 1 5.1 3.5v6.5C37.5 42.5 32 48 24.5 48h-3c-5 0-8.3-2.2-11.2-6L3.5 31.5c-1.7-2.7.3-5.8 3.3-5.3 1.6.3 2.9 1.2 3.9 2.5L13 31.5Z");
    private static readonly Geometry Knuckles = Geometry.Parse("M21.4 20v7M27 22.5v5M32.4 24.7v4");

    /// <summary>Where the hand's fingertip is now, or nothing. It drags sliders and taps the rest.</summary>
    internal Point? HandAt(out double alpha, out double press)
    {
        alpha = press = 1;
        if (_target == null || _touched || _lit || (!StreetClock.Calm && _handTime < 0)) return null;
        double length = _target is Slider ? 2.5 : 1.9, u = StreetClock.Calm ? .5 : _handTime / length % 1;
        double In(double from, double over) => Ease.Both(Math.Clamp((u - from) / over, 0, 1));
        if (!StreetClock.Calm) alpha = Math.Clamp(u * 7, 0, 1) * Math.Clamp((1 - u) * 7, 0, 1);
        if (_target is Slider slider)
        {
            if (_rowBox == null) return null;
            double at = (slider.Value - slider.Minimum) / Math.Max(1e-6, slider.Maximum - slider.Minimum);
            double go = at > .55 ? at - .42 : at + .42, inset = 10 / Math.Max(20, slider.Bounds.Width);
            press = 1 - .13 * (Math.Clamp((u - .12) * 12, 0, 1) - Math.Clamp((u - .76) * 12, 0, 1));
            return Middle(slider, inset + (1 - 2 * inset) * Ease.Mix(at, go, In(.24, .46)));
        }
        Point? spot;
        if (_target is EffectPreview { SceneInstance: BubblesPreviewScene scene } preview)
        {
            if (_previewBox == null) return null;
            // One bubble for a whole tap; a new one each time round.
            bool Good(PreviewBubbleGlass.BubbleItem b) => b.Opacity > .5 && preview.RasterBand.Deflate(30).Contains(Spot(b));
            Point Spot(PreviewBubbleGlass.BubbleItem b) => new(preview.ScreenRect.X + b.CenterXPx, preview.ScreenRect.Y + b.CenterYPx);
            if (_bubble == null || u < .03 || !scene.Items.Contains(_bubble)) _bubble = scene.Items.Where(Good).OrderBy(b => Math.Abs(Spot(b).Y - preview.RasterBand.Center.Y)).FirstOrDefault();
            if (_bubble == null) return null;
            spot = preview.TransformToVisual(this) is { } to ? to.Transform(Spot(_bubble)) : null;
        }
        else
        {
            if (_rowBox == null) return null;
            spot = Middle(_target is SuperBox super ? super.V2Toggle : _target, .5, .6);
        }
        press = 1 - .16 * Math.Sin(Math.PI * Math.Clamp((u - .42) / .2, 0, 1));
        double away = 1 - In(0, .35);
        return spot + new Vector(50, 60) * (away * _k);
    }

    private void DrawHand(DrawingContext dc)
    {
        if (HandAt(out double alpha, out double press) is not { } tip) return;
        double z = 1.24 * _k * press;
        using var fade = dc.PushOpacity(alpha);
        using var place = dc.PushTransform(Matrix.CreateTranslation(-17, -2) * Matrix.CreateScale(z, z) * Matrix.CreateTranslation(tip.X, tip.Y));
        using (dc.PushTransform(Matrix.CreateTranslation(0, 3.4))) dc.DrawGeometry(StreetGlass.Ink("#77000000"), null, Hand);
        dc.DrawGeometry(Brushes.White, StreetGlass.Line(StreetGlass.Ink("#1B1230"), 2.6), Hand);
        dc.DrawGeometry(null, StreetGlass.Line(StreetGlass.Ink("#B9AED2"), 2), Knuckles);
    }
}
