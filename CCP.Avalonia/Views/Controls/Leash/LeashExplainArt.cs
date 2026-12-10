// WPF ConditioningControlPanel/Controls/Leash/Explain/LeashExplainArt.cs:21-287 and LeashExplainCard.cs:266-390.
// Static flat vector shapes on a 120 x 80 canvas with BeatLoop entrance motion; no per-frame blur or shadow.
using System;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Localization;
using F = ConditioningControlPanel.Avalonia.Views.Controls.FriendsDrawer;

namespace ConditioningControlPanel.Avalonia.Views.Controls.Leash;

internal sealed class LeashExplainArt
{
    public const double W = 120, H = 80;
    // Immutable: a shared static brush must not belong to the thread that first touched the class.
    private static readonly IBrush Ink = new global::Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromRgb(0x0E, 0x3A, 0x2E)), EyeFill = new global::Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromArgb(0x22, 0xB9, 0x9C, 0xFF));
    private readonly Border[] _panels = new Border[4];
    private readonly TranslateTransform[] _rise = new TranslateTransform[4];
    private readonly ScaleTransform[] _bars = new ScaleTransform[3];
    private readonly ScaleTransform _eye = new(1, 1), _thud = new(1, 1);
    private readonly RotateTransform _bladeA = new(), _bladeB = new();
    private readonly TranslateTransform _left = new(), _right = new();
    private readonly Ellipse[] _bits = new Ellipse[6];
    private BeatLoop? _loop;
    private TopLevel? _top;
    private bool _played;
    internal Canvas[] Scenes { get; }
    internal LeashExplainArt() => Scenes = new[] { Offer(), PutOn(), SeeAndSteer(), Cut() };
    internal void Attach(Control host, Border[] panels)
    {
        for (var i = 0; i < 4; i++)
        {
            _panels[i] = panels[i]; _rise[i] = new TranslateTransform();
            var g = new TransformGroup(); g.Children.Add(_rise[i]); if (i == 3) g.Children.Add(_thud);
            panels[i].RenderTransformOrigin = RelativePoint.Center; panels[i].RenderTransform = g;
        }
        host.AttachedToVisualTree += (_, _) => Play(host);
        host.DetachedFromVisualTree += (_, _) => { if (_loop != null) { MotionFrame(2000); StopMotion(); } };
    }
    private void Play(Control host)
    {
        if (_played) return;
        _played = true;
        if (!AmbientFxCanvas.Env.AllowTransitions || CoreSettings.Current.GentleVisuals || RenderProof.Rendering) return;
        _top = TopLevel.GetTopLevel(host); if (_top != null) _top.Closed += OnClosed;
        AmbientFxCanvas.Env.MotionGateChanged += OnMotionGateChanged;
        _loop = new BeatLoop(host, s => { var ms = s * 1000; if (ms > 0 && (!AmbientFxCanvas.Env.AllowTransitions || ms >= 1550)) { MotionFrame(2000); StopMotion(); return; } MotionFrame(ms); });
        _loop.Start();
    }
    private void OnClosed(object? sender, EventArgs e) => StopMotion();
    private void OnMotionGateChanged() { if (!AmbientFxCanvas.Env.AllowTransitions && _loop != null) { MotionFrame(2000); StopMotion(); } }
    private void StopMotion() { AmbientFxCanvas.Env.MotionGateChanged -= OnMotionGateChanged; if (_top != null) { _top.Closed -= OnClosed; _top = null; } _loop?.Stop(); _loop = null; }
    private static double Progress(double t, double dur) => Math.Clamp(t / dur, 0, 1);
    // WPF BackEase out (Amplitude 0.55, 0.8 for the thud); overshoots about 15% at 0.55.
    private static double Back(double t, double amp = 0.55) => Overlays.FloatingWord.BackOut(t, amp);
    private void MotionFrame(double ms)
    {
        for (var i = 0; i < 4; i++) { var t = Math.Max(0, ms - 40 * i); _panels[i].Opacity = 1 - Math.Pow(1 - Progress(t, 220), 2); _rise[i].Y = 10 * Math.Pow(1 - Progress(t, 260), 2); }
        for (var i = 0; i < 3; i++) _bars[i].ScaleY = ms < 260 ? 1 : 0.2 + 0.8 * Back(Progress(ms - 260 - 70 * i, 340));
        double blink = ms - 520; _eye.ScaleY = blink < 0 || blink >= 260 ? 1 : blink < 110 ? 1 - 0.9 * Progress(blink, 110) : 0.1 + 0.9 * Progress(blink - 110, 150);
        double cut = ms - 760, open = cut < 0 || cut >= 300 ? 0 : cut < 160 ? Math.Sin(Progress(cut, 160) * Math.PI / 2) : 1 - Math.Pow(Progress(cut - 160, 140), 3);
        _bladeA.Angle = -18 * open; _bladeB.Angle = 18 * open;
        double joined = cut < 0 || cut >= 640 ? 0 : cut < 300 ? 5 : 5 * (1 - Back(Progress(cut - 300, 340)));
        _left.X = joined; _right.X = -joined;
        _thud.ScaleX = _thud.ScaleY = cut < 300 || cut >= 640 ? 1 : 1 + 0.05 * (1 - Back(Progress(cut - 300, 340), 0.8));
        var burst = AmbientFxCanvas.Env.AllowParticles && cut >= 300 && cut < 760;
        for (var i = 0; i < _bits.Length; i++)
        {
            var bit = _bits[i]; bit.IsVisible = burst; if (!burst) continue;
            double t = Progress(cut - 300, 460), e = 1 - Math.Pow(1 - t, 2), ang = -Math.PI / 2 + (i - 2.5) * 0.45, dist = 18 + (i % 3) * 4;
            Canvas.SetLeft(bit, 58.25 + Math.Cos(ang) * dist * e); Canvas.SetTop(bit, 62.25 + (Math.Sin(ang) * dist + 6) * e); bit.Opacity = 1 - t;
        }
    }
    private static Canvas Offer()
    {
        var c = NewCanvas("offer"); Person(c, 30, F.Lilac, null); Person(c, 95, null, F.Pink, dashed: true);
        c.Children.Add(PathOf("M42,50 C52,62 60,32 69,42", F.Gold, 2.6)); c.Children.Add(Dot(73.5, 43, 4.5, null, F.Gold, 2.4));
        c.Children.Add(Spark(62, 18, 5, F.Pink)); c.Children.Add(Spark(74, 12, 3, F.Lilac)); return c;
    }
    private Canvas PutOn()
    {
        var c = NewCanvas("puton"); Person(c, 34, F.Pink, null);
        var collar = new Ellipse { Width = 20, Height = 6, Stroke = F.Gold, StrokeThickness = 2.6 };
        Canvas.SetLeft(collar, 24); Canvas.SetTop(collar, 39); c.Children.Add(collar); c.Children.Add(Dot(34, 48, 2.8, F.Gold));
        double[] heights = { 14, 22, 30 };
        for (var i = 0; i < 3; i++)
        {
            var picked = i == 1; _bars[i] = new ScaleTransform(1, 1);
            var bar = new Rectangle { Width = 10, Height = heights[i], RadiusX = 3, RadiusY = 3, Fill = picked ? F.Pink : F.Line2, Tag = picked ? "bar-picked" : "bar", RenderTransformOrigin = new RelativePoint(0.5, 1, RelativeUnit.Relative), RenderTransform = _bars[i] };
            Canvas.SetLeft(bar, 68 + i * 15); Canvas.SetTop(bar, 62 - heights[i]); c.Children.Add(bar);
        }
        c.Children.Add(PathOf("M79,28 L83,33 L87,28", F.Pink, 2));
        c.Children.Add(new Line { StartPoint = new Point(64, 65), EndPoint = new Point(110, 65), Stroke = F.Line, StrokeThickness = 1.5 }); return c;
    }
    private Canvas SeeAndSteer()
    {
        var c = NewCanvas("see");
        c.Children.Add(new Canvas { Width = W, Height = 30, Tag = "leash-explain-eye", RenderTransformOrigin = new RelativePoint(0.5, 0.55, RelativeUnit.Relative), RenderTransform = _eye, Children = { PathOf("M38,17 Q60,0 82,17 Q60,34 38,17 Z", F.Lilac, 2, EyeFill), Dot(60, 17, 6, F.Lilac), Dot(62, 15, 1.8, F.Text) } });
        IBrush?[] marks = { F.Mint, F.Mint, F.Line2, F.Red, F.Mint, F.Mint, null };
        for (var i = 0; i < 7; i++) { var r = new Rectangle { Width = 9, Height = 9, RadiusX = 2, RadiusY = 2 }; if (marks[i] == null) { r.Stroke = F.Pink; r.StrokeThickness = 1.6; } else r.Fill = marks[i]; Canvas.SetLeft(r, 19.5 + i * 12); Canvas.SetTop(r, 36); c.Children.Add(r); }
        c.Children.Add(Chip(34, 64, PathOf("M30,64 L33,67 L38.5,60.5", F.Lilac, 2), F.Lilac, Loc.Get("leash_explain_task")));
        c.Children.Add(Chip(60, 64, PathOf("M60,58.5 L61.45,62 L65.23,62.3 L62.35,64.76 L63.23,68.45 L60,66.48 L56.77,68.45 L57.65,64.76 L54.77,62.3 L58.55,62 Z", F.Gold, 0.6, F.Gold), F.Gold, Loc.Get("leash_explain_reward")));
        c.Children.Add(Chip(86, 64, PathOf("M87.5,58 L82.5,65 L86,65 L84.5,70 L89.5,63 L86,63 Z", F.Red, 0.8, F.Red), F.Red, Loc.Get("leash_explain_punish"))); return c;
    }
    private Canvas Cut()
    {
        var c = NewCanvas("cut"); var pivot = new RelativePoint(60, 36, RelativeUnit.Absolute);
        c.Children.Add(new Canvas { Width = W, Height = H, Tag = "leash-cut-left", RenderTransform = _left, Children = { new Line { StartPoint = new Point(6, 64), EndPoint = new Point(52, 64), Stroke = F.Gold, StrokeThickness = 2.6, StrokeLineCap = PenLineCap.Round }, PathOf("M52,64 L56,61 M52,64 L56,67", F.Gold, 1.4) } });
        c.Children.Add(new Canvas { Width = W, Height = H, Tag = "leash-cut-right", RenderTransform = _right, Children = { new Line { StartPoint = new Point(68, 64), EndPoint = new Point(114, 64), Stroke = F.Gold, StrokeThickness = 2.6, StrokeLineCap = PenLineCap.Round }, PathOf("M68,64 L64,61 M68,64 L64,67", F.Gold, 1.4) } });
        c.Children.Add(new Canvas { Width = W, Height = H, Tag = "leash-blade-b", RenderTransformOrigin = pivot, RenderTransform = _bladeB, Children = { PathOf("M58,35 L97,43 L95,39 L60,32 Z", Ink, 1, F.Mint), PathOf("M59,35 L45,26", F.Mint, 3.2), Dot(39, 22, 7, null, F.Mint, 3) } });
        c.Children.Add(new Canvas { Width = W, Height = H, Tag = "leash-blade-a", RenderTransformOrigin = pivot, RenderTransform = _bladeA, Children = { PathOf("M58,37 L97,29 L95,33 L60,40 Z", Ink, 1, F.Mint), PathOf("M59,37 L45,46", F.Mint, 3.2), Dot(39, 50, 7, null, F.Mint, 3) } });
        c.Children.Add(Dot(60, 36, 2.4, Ink));
        for (var i = 0; i < _bits.Length; i++) { _bits[i] = new Ellipse { Width = 3.5, Height = 3.5, Fill = i % 3 == 0 ? F.Mint : F.Gold, IsVisible = false, Tag = "leash-explain-burst" }; c.Children.Add(_bits[i]); }
        return c;
    }
    // WPF LeashExplainArt.cs:174-191: the bullet glyphs, small drawn copies of panels 3 (eye) and 4 (scissors).
    internal static Control EyeGlyph()
    {
        var c = new Canvas { Width = 18, Height = 12, Tag = "leash-explain-glyph:eye" };
        c.Children.Add(PathOf("M1,6 Q9,-1 17,6 Q9,13 1,6 Z", F.Lilac, 1.5));
        c.Children.Add(Dot(9, 6, 2.6, F.Lilac));
        return c;
    }
    internal static Control ScissorsGlyph()
    {
        var c = new Canvas { Width = 18, Height = 14, Tag = "leash-explain-glyph:scissors" };
        c.Children.Add(PathOf("M8,7 L17,3 M8,7 L17,11", F.Mint, 1.8));
        c.Children.Add(Dot(4, 3.5, 2.6, null, F.Mint, 1.5));
        c.Children.Add(Dot(4, 10.5, 2.6, null, F.Mint, 1.5));
        return c;
    }
    private static Canvas NewCanvas(string tag) => new() { Width = W, Height = H, Tag = "leash-explain-art:" + tag, ClipToBounds = false };
    private static void Person(Canvas c, double x, IBrush? fill, IBrush? stroke, bool dashed = false)
    {
        var head = Dot(x, 26.5, 8.5, fill, stroke, stroke != null ? 2 : 0);
        var shoulders = new Path { Data = Geometry.Parse(FormattableString.Invariant($"M{x - 15},62 C{x - 15},46 {x + 15},46 {x + 15},62 Z")), Fill = fill, Stroke = stroke, StrokeThickness = stroke != null ? 2 : 0 };
        if (dashed) { head.StrokeDashArray = new AvaloniaList<double> { 2.2, 1.6 }; shoulders.StrokeDashArray = new AvaloniaList<double> { 2.2, 1.6 }; }
        c.Children.Add(head); c.Children.Add(shoulders);
    }
    private static Path PathOf(string data, IBrush stroke, double t, IBrush? fill = null) => new() { Data = Geometry.Parse(data), Stroke = stroke, StrokeThickness = t, Fill = fill, StrokeJoin = PenLineJoin.Round, StrokeLineCap = PenLineCap.Round };
    private static Ellipse Dot(double cx, double cy, double r, IBrush? fill, IBrush? stroke = null, double t = 0) { var e = new Ellipse { Width = r * 2, Height = r * 2, Fill = fill, Stroke = stroke, StrokeThickness = t }; Canvas.SetLeft(e, cx - r); Canvas.SetTop(e, cy - r); return e; }
    private static Path Spark(double cx, double cy, double r, IBrush b) => PathOf(FormattableString.Invariant($"M{cx},{cy - r} Q{cx},{cy} {cx + r},{cy} Q{cx},{cy} {cx},{cy + r} Q{cx},{cy} {cx - r},{cy} Q{cx},{cy} {cx},{cy - r} Z"), b, 0.5, b);
    private static Canvas Chip(double cx, double cy, Control icon, IBrush tint, string tip)
    {
        var col = ((ISolidColorBrush)tint).Color; var host = new Canvas { Background = Brushes.Transparent, Tag = "leash-explain-chip" }; ToolTip.SetTip(host, tip);
        host.Children.Add(Dot(cx, cy, 10, new SolidColorBrush(Color.FromArgb(0x2A, col.R, col.G, col.B)), new SolidColorBrush(Color.FromArgb(0x88, col.R, col.G, col.B)), 1.2)); host.Children.Add(icon); return host;
    }
}
