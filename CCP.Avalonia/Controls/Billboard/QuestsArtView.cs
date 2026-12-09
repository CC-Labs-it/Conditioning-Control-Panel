using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Services.Billboard;
using ConditioningControlPanel.Services.Billboard.Providers;
using Env = ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env;

namespace ConditioningControlPanel.Avalonia.Controls.Billboard;

/// <summary>Today's quests as a clipboard. The stamp replays completed progress only.</summary>
public sealed class QuestsArtView : Control, IBillboardArtView
{
    private readonly int _shown, _done;
    private readonly BeatLoop _beat;
    private double _time = 1.6, _held;
    private bool _released;
    private static readonly Color Ink = Color.Parse("#2a1c44"), Mint = Color.Parse("#3ce67d"), Pink = Color.Parse("#ff4fa8"), Accent = Color.Parse(CardHues.Waiting);
    private static readonly Color TwinkleGold = Color.Parse("#ffdb89"), ShadowInk = Color.FromRgb(4, 4, 12);
    private static readonly Geometry Check = Geometry.Parse("M -0.52,0.02 L -0.14,0.38 L 0.52,-0.38");
    private static readonly Geometry Gem = Geometry.Parse("M 0,-1 L 0.75,0 L 0,1 L -0.75,0 Z");
    private static readonly Geometry SparkShape = Geometry.Parse("M 0,-1 Q 0.12,-0.12 1,0 Q 0.12,0.12 0,1 Q -0.12,0.12 -1,0 Q -0.12,-0.12 0,-1 Z");
    private static readonly Geometry Arrow = Geometry.Parse("M -1,-0.34 L 0.1,-0.34 L 0.1,-0.82 L 1,0 L 0.1,0.82 L 0.1,0.34 L -1,0.34 Z");

    // Static immutable brushes cached once to avoid per-frame AvaloniaObject allocations at 30 Hz.
    private static readonly IImmutableBrush VignetteBrush = Radial(0.62, 0.48, 0.85, 0.85, new GradientStop(Color.FromArgb(0, 6, 6, 14), 0.55), new GradientStop(Color.FromArgb(0x70, 6, 6, 14), 1));
    // WPF QuestsArtView.PaintBoard / PaintSlip / PaintStampBody, colour for colour (Mix truncates as WPF's does).
    private static readonly Color Lit = Mix(Accent, Colors.White, 0.86), DoneInk = Color.Parse("#1c1630");
    private static readonly IImmutableBrush BoardFace = Face(Color.Parse("#463466"), Color.Parse("#261c3c"), 0.6, 1);
    private static readonly IImmutableBrush ClipFace = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Mix(Accent, Colors.White, 0.5), 0), new GradientStop(Accent, 0.45), new GradientStop(Mix(Accent, ShadowInk, 0.45), 1) },
    }.ToImmutable();
    private static readonly IImmutableBrush RivetBrush = Fill(Mix(Accent, ShadowInk, 0.3));
    private static readonly IImmutableBrush White55 = Fill(Colors.White, 0.55);
    private static readonly IImmutableBrush DoneFace = Face(Mix(Lit, DoneInk, 0.55), Mix(Lit, DoneInk, 0.68), 0.35, 1);
    private static readonly IImmutableBrush ActiveFace = Face(Lit, Mix(Accent, Colors.White, 0.68), 0.35, 1);
    private static readonly IImmutableBrush DoneBoxBrush = Fill(Mix(Mint, ShadowInk, 0.35));
    private static readonly IImmutableBrush Ink20 = Fill(Ink, 0.2);
    private static readonly IImmutableBrush Ink34 = Fill(Ink, 0.34);
    private static readonly IImmutableBrush White10 = Fill(Colors.White, 0.1);
    private static readonly IImmutableBrush Shade25 = Fill(ShadowInk, 0.25);
    private static readonly IImmutableBrush Shade30 = Fill(ShadowInk, 0.3);
    private static readonly IImmutableBrush Shade35 = Fill(ShadowInk, 0.35);
    private static readonly IImmutableBrush White50 = Fill(Colors.White, 0.5);
    private static readonly Geometry GemFacet = Geometry.Parse("M 0,-1 L -0.75,0 L 0,0.05 Z");
    private static readonly IImmutableBrush StampPadBrush = Fill(Color.Parse("#2a163a"));
    private static readonly IImmutableBrush StampBodyFace = Face(Mix(Pink, Colors.White, 0.3), Mix(Pink, ShadowInk, 0.25));
    private static readonly IImmutableBrush StampNeckFace = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.Parse("#8a629c"), 0), new GradientStop(Color.Parse("#4a305e"), 1) },
    }.ToImmutable();
    private static readonly IImmutableBrush StampKnobFace = Radial(0.35, 0.3, 0.8, 0.8,
        new GradientStop(Mix(Pink, Colors.White, 0.55), 0), new GradientStop(Mix(Pink, ShadowInk, 0.2), 1));
    private static readonly IImmutableBrush BevelRaisedBrush = MakeBevelBrush(false);
    private static readonly IImmutableBrush BevelPressedBrush = MakeBevelBrush(true);
    private static readonly IImmutableBrush SheenBrush = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.FromArgb(0, 255, 255, 255), 0), new GradientStop(Color.FromArgb(0x60, 255, 255, 255), 0.5), new GradientStop(Color.FromArgb(0, 255, 255, 255), 1) },
    }.ToImmutable();

    private static readonly IImmutableBrush ShadowOuterBrush = Fill(ShadowInk, 0.22);
    private static readonly IImmutableBrush ShadowInnerBrush = Fill(ShadowInk, 0.32);
    private static readonly IImmutableBrush ClipRecessBrush = Fill(ShadowInk, 0.75);
    private static readonly IImmutableBrush Mint70 = Fill(Mint, 0.7);
    private static readonly IImmutableBrush Ink08 = Fill(Ink, 0.08);
    private static readonly IImmutableBrush White14 = Fill(Colors.White, 0.14);
    private static readonly IImmutableBrush White16 = Fill(Colors.White, 0.16);
    private static readonly IImmutableBrush PinkSolid = Fill(Pink);
    private static readonly IPen CheckMark85Pen = new ImmutablePen(Fill(Colors.White, 0.85), 0.26, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

    // Lazy 256-slot immutable alpha brush tables for animated particles/halos (zero steady-state allocs).
    private static readonly IImmutableBrush?[] AccentAlpha = new IImmutableBrush?[256];
    private static readonly IImmutableBrush?[] WhiteAlpha = new IImmutableBrush?[256];
    private static readonly IImmutableBrush?[] TwinkleAlpha = new IImmutableBrush?[256];
    private static readonly IImmutableBrush?[] MintAlpha = new IImmutableBrush?[256];
    private static readonly IImmutableBrush?[] ShadeAlpha = new IImmutableBrush?[256];

    // Bounds-dependent immutable brush and pen cache (rebuilt only when Bounds changes).
    private double _cacheW = -1, _cacheH = -1, _sheenBand = -1, _sheenHeight = -1;
    private StreamGeometry? _sheenGeom;
    private IImmutableBrush? _groundBrush;
    private IPen? _boardBevel, _recessBevel, _clipBevel, _clipRecessBevel, _rowRaisedBevel, _rowPressedBevel;
    private IPen? _doneRingPen, _doneBoxBevel, _pendingCirclePen, _pendingBoxBevel, _doneStrikePen, _pointerLinePen;
    private IPen? _stampBaseBevel, _stampBodyBevel, _stampHandleBevel, _stampKnobBevel;

    public QuestsArtView(object? data)
    {
        var counts = QuestClipboard.Data(data);
        (_shown, _done) = QuestClipboard.Fit(counts.Done, counts.Total);
        IsHitTestVisible = false;
        ClipToBounds = true;
        _beat = new BeatLoop(this, t => { _time = _held + t; InvalidateVisual(); });
    }

    public int Shown => _shown;
    public int DoneShown => _done;
    internal bool ShowSheen = true, ShowStamp = true; // Isolate effects in render proofs.
    internal double Seconds => _time;
    internal bool Running => _beat.IsRunning;
    internal void Frame(double t) { _time = t; InvalidateVisual(); }
    // WPF BillboardVectorArt.Particles: a still frame keeps its particles.
    private bool Particles => !_beat.IsRunning || Env.AllowParticles;
    public void Run()
    {
        if (_released) return;
        if (!Env.AllowAmbientLoops) { Hold(); InvalidateVisual(); return; }
        if (!_beat.IsRunning) _beat.Start();
    }
    public void Hold() { if (_beat.IsRunning) _held = _time; _beat.Stop(); }
    public void Release() { Hold(); _released = true; }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { Hold(); base.OnDetachedFromVisualTree(e); }

    private static IImmutableBrush Fill(Color c, double a = 1) => new ImmutableSolidColorBrush(c, Math.Clamp(a, 0, 1));
    private static IImmutableBrush AlphaBrush(Color c, double a)
    {
        if (!double.IsFinite(a)) a = 0;
        int slot = (int)Math.Round(Math.Clamp(a, 0, 1) * 255);
        var table = c == Accent ? AccentAlpha : c == Colors.White ? WhiteAlpha : c == TwinkleGold ? TwinkleAlpha : c == Mint ? MintAlpha : c == ShadowInk ? ShadeAlpha : null;
        if (table == null) return Fill(c, a);
        return table[slot] ??= new ImmutableSolidColorBrush(Color.FromArgb((byte)slot, c.R, c.G, c.B));
    }
    private static double Ease(double k) => 1 - Math.Pow(1 - Math.Clamp(k, 0, 1), 3);
    private static double Back(double k) { k = Math.Clamp(k, 0, 1) - 1; return 1 + 2.70158 * k * k * k + 1.70158 * k * k; }
    private static Color Mix(Color a, Color b, double k)
    {
        k = Math.Clamp(k, 0, 1);
        return Color.FromRgb((byte)(a.R + (b.R - a.R) * k), (byte)(a.G + (b.G - a.G) * k), (byte)(a.B + (b.B - a.B) * k));
    }
    // WPF BillboardVectorArt.Bob: two slow sines.
    private static double Bob(double t, double amp) => Math.Sin(t * 1.35) * amp + Math.Sin(t * 0.61) * amp * 0.35;
    private static IImmutableBrush Face(Color a, Color b, double endX = 0.4, double endY = 1) => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(endX, endY, RelativeUnit.Relative),
        GradientStops = { new GradientStop(a, 0), new GradientStop(b, 1) },
    }.ToImmutable();
    private static IImmutableBrush MakeBevelBrush(bool pressed)
    {
        var g = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative) };
        g.GradientStops.Add(new GradientStop(pressed ? Color.FromArgb(0x80, 0, 0, 0) : Color.FromArgb(0x70, 255, 255, 255), 0));
        g.GradientStops.Add(new GradientStop(pressed ? Color.FromArgb(0, 0, 0, 0) : Color.FromArgb(0, 255, 255, 255), 0.45));
        g.GradientStops.Add(new GradientStop(pressed ? Color.FromArgb(0, 255, 255, 255) : Color.FromArgb(0, 0, 0, 0), 0.6));
        g.GradientStops.Add(new GradientStop(pressed ? Color.FromArgb(0x38, 255, 255, 255) : Color.FromArgb(0x60, 0, 0, 0), 1));
        return g.ToImmutable();
    }
    internal static Pen Bevel(double thickness, bool pressed) => new(pressed ? BevelPressedBrush : BevelRaisedBrush, Math.Max(0.75, thickness));
    private static IPen Round(IBrush brush, double thickness) =>
        new ImmutablePen((IImmutableBrush)brush, Math.Max(0.5, thickness), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
    private static IPen BevelPen(double w, double h, bool pressed) =>
        new ImmutablePen(pressed ? BevelPressedBrush : BevelRaisedBrush, Math.Max(0.75, Math.Clamp(Math.Min(w, h) * 0.05, 1, 2.6)));
    internal static void Shadow(DrawingContext d, Rect r, double radius, double lift)
    {
        if (lift <= 0) return;
        d.DrawRectangle(ShadowOuterBrush, null, new Rect(r.X + lift * 0.9, r.Y + lift * 1.4, r.Width + lift * 0.4, r.Height + lift * 0.4), radius + lift * 0.4, radius + lift * 0.4);
        d.DrawRectangle(ShadowInnerBrush, null, new Rect(r.X + lift * 0.45, r.Y + lift * 0.7, r.Width, r.Height), radius, radius);
    }
    internal static void Plate(DrawingContext d, Rect r, double radius, IBrush fill, double lift = 0, bool pressed = false) =>
        PlateWithPen(d, r, radius, fill, null, lift, pressed);
    private static void PlateWithPen(DrawingContext d, Rect r, double radius, IBrush fill, IPen? bevelPen, double lift = 0, bool pressed = false)
    {
        if (!pressed) Shadow(d, r, radius, lift);
        d.DrawRectangle(fill, null, r, radius, radius);
        double th = Math.Clamp(Math.Min(r.Width, r.Height) * 0.05, 1, 2.6);
        var inner = new Rect(r.X + th / 2, r.Y + th / 2, Math.Max(0, r.Width - th), Math.Max(0, r.Height - th));
        d.DrawRectangle(null, bevelPen ?? Bevel(th, pressed), inner, Math.Max(0, radius - th / 2), Math.Max(0, radius - th / 2));
    }
    internal static void PaintHalo(DrawingContext d, double sw, double sh, double t) =>
        d.DrawRectangle(null, new ImmutablePen(AlphaBrush(Accent, 0.25 + 0.35 * (0.5 + 0.5 * Math.Sin(t * 3.1))), sh * 0.05), new Rect(-sw / 2 - sh * 0.06, -sh * 0.56, sw + sh * 0.12, sh * 1.12), sh * 0.2, sh * 0.2);
    private static void Mark(DrawingContext d, Point c, double r, double alpha = 1)
    {
        using var pose = d.PushTransform(new Matrix(r, 0, 0, r, c.X, c.Y));
        var pen = alpha == 0.85 ? CheckMark85Pen : new ImmutablePen(AlphaBrush(Colors.White, alpha), 0.26, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        d.DrawGeometry(null, pen, Check);
    }
    private static double Hash(int seed, int i, int salt) { double x = Math.Sin(seed * 12.9898 + i * 78.233 + salt * 37.719) * 43758.5453; return x - Math.Floor(x); }
    private static void Spark(DrawingContext d, Point c, double r, Color hue, double a, double turn)
    {
        if (a <= 0.02 || r <= 0.3) return;
        double cs = Math.Cos(turn) * r, sn = Math.Sin(turn) * r;
        using (d.PushTransform(new Matrix(cs, sn, -sn, cs, c.X, c.Y))) d.DrawGeometry(AlphaBrush(hue, a), null, SparkShape);
    }
    private static void Sparks(DrawingContext d, Point box, double br, double sh, double f)
    {
        if (f >= 0.7) return;
        double k = Ease(f / 0.7);
        for (int i = 0; i < 8; i++)
        {
            double a = i * Math.PI / 4 + 0.3, dist = br * (1.3 + 2.4 * k) * (0.8 + 0.4 * Hash(13, i, 2));
            Spark(d, new Point(box.X + Math.Cos(a) * dist, box.Y + Math.Sin(a) * dist * 0.8), sh * 0.13 * (1 - k * 0.6), i % 2 == 0 ? Colors.White : Accent, 1 - k, a);
        }
    }
    private static void Motes(DrawingContext d, double w, double h, double t, Color hue, int count, int seed, Rect area, double speed, double size, double alpha)
    {
        for (int i = 0; i < count; i++)
        {
            double hx = Hash(seed, i, 1), hy = Hash(seed, i, 2), hs = Hash(seed, i, 3), life = (hy + t * speed * (0.6 + 0.8 * hs)) % 1.0;
            double a = alpha * Math.Sin(life * Math.PI) * (0.55 + 0.45 * Math.Sin(t * (2 + hs * 3) + i)), r = size * h * (0.6 + 0.8 * hs);
            if (a > 0.02) d.DrawEllipse(AlphaBrush(hue, a), null, new Point((area.X + hx * area.Width + Math.Sin(t * 0.9 + i * 1.7) * 0.012) * w, (area.Bottom - life * area.Height) * h), r, r);
        }
    }
    private static void Twinkles(DrawingContext d, double w, double h, double t, Color hue, int count, int seed, Rect area, double size)
    {
        for (int i = 0; i < count; i++)
        {
            double u = t / (2.2 + Hash(seed, i, 4) * 2.4) + Hash(seed, i, 5), ph = u - Math.Floor(u);
            int at = i * 7 + (int)Math.Floor(u);
            if (ph >= 0.35) continue;
            double life = Math.Sin(ph / 0.35 * Math.PI);
            Spark(d, new Point((area.X + Hash(seed, at, 6) * area.Width) * w, (area.Y + Hash(seed, at, 7) * area.Height) * h), size * h * (0.5 + 0.5 * life), i % 3 == 0 ? Colors.White : hue, life, ph * 1.2);
        }
    }
    private static IImmutableBrush Radial(double cx, double cy, double rx, double ry, GradientStop a, GradientStop b) => new RadialGradientBrush
    {
        Center = new RelativePoint(cx, cy, RelativeUnit.Relative), GradientOrigin = new RelativePoint(cx, cy, RelativeUnit.Relative),
        RadiusX = new RelativeScalar(rx, RelativeUnit.Relative), RadiusY = new RelativeScalar(ry, RelativeUnit.Relative), GradientStops = { a, b },
    }.ToImmutable();

    private void EnsureBoundsCache(double w, double h)
    {
        if (_cacheW == w && _cacheH == h) return;
        _cacheW = w; _cacheH = h;
        _groundBrush = Radial(0.72, 0.45, 0.75, 0.75 * w / Math.Max(1, h), new GradientStop(Color.Parse("#3b2922"), 0), new GradientStop(Color.Parse("#0c0d1a"), 1));
        double bw = Math.Min(w * 0.36, h * 0.85), bh = QuestClipboard.BoardHeight(h, _shown);
        double ch = Math.Min(bh * 0.11, bw * 0.13);
        double avail = bh - h * 0.155, gap = h * 0.025;
        double sh = Math.Min(h * 0.15, (avail - gap * (_shown - 1)) / _shown), sw = bw * 0.86;
        double s = sh * 1.4;
        _boardBevel = BevelPen(bw, bh, false);
        _recessBevel = BevelPen(bw * 0.92, bh * 0.875, true);
        _clipBevel = BevelPen(bw * 0.38, ch, false);
        _clipRecessBevel = BevelPen(bw * 0.16, ch * 0.32, true);
        _rowRaisedBevel = BevelPen(sw, sh, false);
        _rowPressedBevel = BevelPen(sw, sh, true);
        // WPF Stroke(c, w, a) = round caps, at least 0.5 wide; Bevel(w) at least 0.75 here as before.
        _doneRingPen = Round(Fill(Mint, 0.35), sh * 0.03);
        _doneBoxBevel = new ImmutablePen(BevelPressedBrush, Math.Max(0.75, sh * 0.04));
        _pendingCirclePen = Round(Fill(Ink, 0.45), sh * 0.05);
        _pendingBoxBevel = new ImmutablePen(BevelPressedBrush, Math.Max(0.75, sh * 0.03));
        _doneStrikePen = Round(Mint70, sh * 0.06);
        _pointerLinePen = Round(White55, s * 0.26 * 0.12);
        _stampBaseBevel = BevelPen(s * 0.8, s * 0.13, false);
        _stampBodyBevel = BevelPen(s * 0.72, s * 0.38, false);
        _stampHandleBevel = BevelPen(s * 0.18, s * 0.3, false);
        _stampKnobBevel = new ImmutablePen(BevelRaisedBrush, Math.Max(0.75, s * 0.025));
    }

    public override void Render(DrawingContext d)
    {
        base.Render(d);
        double w = Bounds.Width, h = Bounds.Height, t = _time;
        if (w <= 0 || h <= 0) return;
        EnsureBoundsCache(w, h);
        // WPF Ground(Deep(Accent)) plus CachedGround's vignette; Deep(#ffc94a) = #3b2922.
        var full = new Rect(Bounds.Size);
        d.DrawRectangle(_groundBrush!, null, full);
        d.DrawRectangle(VignetteBrush, null, full);
        bool fx = Particles;
        if (fx) Motes(d, w, h, t, Accent, 12, 23, new Rect(0.5, 0.08, 0.48, 0.86), 0.05, 0.005, 0.4);
        Board(d, w, h, t, fx);
        if (!fx) return;
        Twinkles(d, w, h, t, TwinkleGold, 4, 29, new Rect(0.52, 0.1, 0.44, 0.8), 0.028); // Mix(Accent, White, 0.35)
        Motes(d, w, h, t, Colors.White, 5, 31, new Rect(0.55, 0.2, 0.42, 0.8), 0.1, 0.008, 0.3);
    }

    private void Board(DrawingContext d, double w, double h, double t, bool fx)
    {
        double bw = Math.Min(w * 0.36, h * 0.85), bh = QuestClipboard.BoardHeight(h, _shown);
        double intro = Back(t / 0.7), cy = h * 0.52 + Bob(t, h * 0.008) + (1 - intro) * h * 0.4;
        using var opacity = d.PushOpacity(Math.Clamp(intro * 1.5, 0, 1));
        using var pose = d.PushTransform(Matrix.CreateRotation((-2.5 + Math.Sin(t * 0.7) * 0.8) * Math.PI / 180) * Matrix.CreateTranslation(w * 0.73, cy));
        PlateWithPen(d, new Rect(-bw / 2, -bh / 2, bw, bh), bw * 0.07, BoardFace, _boardBevel, bh * 0.035);
        PlateWithPen(d, new Rect(-bw * 0.46, -bh * 0.415, bw * 0.92, bh * 0.875), bw * 0.05, ShadowOuterBrush, _recessBevel, pressed: true);
        double ch = Math.Min(bh * 0.11, bw * 0.13);
        PlateWithPen(d, new Rect(-bw * 0.19, -bh / 2 - ch / 2, bw * 0.38, ch), ch * 0.22, ClipFace, _clipBevel, ch * 0.16);
        PlateWithPen(d, new Rect(-bw * 0.08, -bh / 2 - ch * 0.2, bw * 0.16, ch * 0.32), ch * 0.16, ClipRecessBrush, _clipRecessBevel, pressed: true);
        foreach (var rx in new[] { -bw * 0.145, bw * 0.145 })   // WPF PaintBoard: the clip's two rivets
        {
            d.DrawEllipse(RivetBrush, null, new Point(rx, -bh / 2), ch * 0.11, ch * 0.11);
            d.DrawEllipse(White55, null, new Point(rx - ch * 0.035, -bh / 2 - ch * 0.035), ch * 0.035, ch * 0.035);
        }
        double avail = bh - h * 0.155, gap = h * 0.025;
        double sh = Math.Min(h * 0.15, (avail - gap * (_shown - 1)) / _shown), sw = bw * 0.86;
        double y0 = -bh / 2 + h * 0.1 + (avail - (_shown * sh + (_shown - 1) * gap)) / 2;
        double p = t < QuestClipboard.LoopStart ? -1 : (t - QuestClipboard.LoopStart) % QuestClipboard.LoopSeconds;
        int target = QuestClipboard.StampTarget(t, _done);
        Point? nextAt = null;
        for (int i = 0; i < _shown; i++)
        {
            bool done = i < _done, next = i == _done;
            double enter = Back((t - 0.25 - i * 0.11) / 0.45);
            if (enter <= 0) continue;
            double dx = next ? -sh * 0.2 : 0;
            if (next && p >= 3.45) dx += Math.Sin((p - 3.45) * 20) * Math.Exp(-(p - 3.45) * 5) * sh * 0.14;
            double dy = (1 - enter) * -bh * 0.45;
            if (i == target && p >= 1.62) dy += Math.Exp(-(p - 1.62) * 9) * Math.Abs(Math.Cos((p - 1.62) * 22)) * sh * 0.07;
            var c = new Point(dx, y0 + i * (sh + gap) + sh / 2 + dy);
            if (next) nextAt = c;
            // WPF tilt = (Hash(7, i, 1) - 0.5) * 3 degrees, plus the next slip's sway.
            double tilt = (Hash(7, i, 1) - 0.5) * 3.0 + (next ? Math.Sin(t * 1.3) * 0.6 : 0);
            using (d.PushOpacity(Math.Clamp(enter * 2, 0, 1)))
            using (d.PushTransform(Matrix.CreateRotation(tilt * Math.PI / 180) * Matrix.CreateTranslation(c.X, c.Y)))
            {
                PlateWithPen(d, new Rect(-sw / 2, -sh / 2, sw, sh), sh * 0.16,
                    done ? DoneFace : ActiveFace, done ? _rowPressedBevel : _rowRaisedBevel, done ? 0 : sh * 0.1, pressed: done);
                var box = new Point(-sw / 2 + sh * 0.5, 0);
                double br = sh * 0.27;
                if (done)
                {
                    d.DrawEllipse(DoneBoxBrush, null, box, br, br);
                    d.DrawEllipse(null, _doneBoxBevel, box, br * 0.94, br * 0.94);
                    d.DrawEllipse(null, _doneRingPen, box, br * 1.32, br * 1.32);
                    Mark(d, box, br * 0.9, 0.85);
                }
                else
                {
                    d.DrawEllipse(Ink08, null, box, br, br);
                    d.DrawEllipse(null, _pendingCirclePen, box, br, br);
                    d.DrawEllipse(null, _pendingBoxBevel, box, br * 0.86, br * 0.86);
                }
                double x = -sw / 2 + sh * 0.98, len = sw - sh * 1.93;
                d.DrawRectangle(done ? White16 : Ink34, null, new Rect(x, -sh * 0.18, len * 0.8, sh * 0.13), sh * 0.06, sh * 0.06);
                d.DrawRectangle(done ? White10 : Ink20, null, new Rect(x, sh * 0.07, len * 0.5, sh * 0.11), sh * 0.05, sh * 0.05);
                if (done) d.DrawLine(_doneStrikePen!, new Point(x - sh * 0.08, -sh * 0.1), new Point(x + len * 0.86, -sh * 0.13));
                using (d.PushTransform(new Matrix(sh * 0.22, 0, 0, sh * 0.22, sw / 2 - sh * 0.45, 0)))
                {
                    if (done) d.DrawGeometry(White14, null, Gem);
                    else
                    {
                        // WPF: the gem's drop shadow, the pink gem, then its lit facet.
                        using (d.PushTransform(Matrix.CreateTranslation(0.12, 0.18))) d.DrawGeometry(Shade25, null, Gem);
                        d.DrawGeometry(PinkSolid, null, Gem);
                        d.DrawGeometry(White50, null, GemFacet);
                    }
                }
                if (next)
                {
                    PaintHalo(d, sw, sh, t);
                    if (ShowSheen) PaintSheenCore(d, new Rect(-sw / 2, -sh / 2, sw, sh), t, this);
                }
                if (i == target && p >= 1.62 && p < 2.82)
                {
                    double f = p - 1.62, flare = Math.Exp(-f * 2.6);
                    d.DrawEllipse(AlphaBrush(Mint, flare * 0.85), null, box, sh * 0.27 * (1 + 0.25 * flare), sh * 0.27 * (1 + 0.25 * flare));
                    Mark(d, box, sh * 0.27 * (0.9 + 0.4 * Math.Exp(-f * 7)), Math.Min(1, 0.85 + flare));
                    double e = Ease(f / 0.55);
                    d.DrawEllipse(null, new ImmutablePen(AlphaBrush(Mint, 0.8 * (1 - e)), sh * 0.06 * (1 - e) + 0.6), box, sh * 0.27 * (1.2 + 1.6 * e), sh * 0.27 * (1.2 + 1.6 * e));
                    if (fx) Sparks(d, box, sh * 0.27, sh, f);
                }
            }
        }
        if (ShowStamp) PaintStampWithPens(d, sh, sw, bh, y0, gap, target, p, _stampBaseBevel, _stampBodyBevel, _stampHandleBevel, _stampKnobBevel);
        if (nextAt is { } at) PaintPointer(d, at, sw, sh, t, p, _pointerLinePen!);
    }

    /// <summary>WPF PaintPointer: drawn on the board, not on the slip, so it keeps level while the slip
    /// sways; a shade copy under it and a white highlight line along its shaft.</summary>
    private static void PaintPointer(DrawingContext d, Point slipCentre, double sw, double sh, double t, double p, IPen line)
    {
        double s = sh * 1.4, size = s * 0.26;
        double poke = p >= 3.25 && p < 3.7 ? Math.Sin((p - 3.25) / 0.45 * Math.PI) * s * 0.16 : 0;
        var at = new Point(slipCentre.X - sw / 2 - size * 1.45 + Math.Sin(t * 3.2) * s * 0.04 + poke, slipCentre.Y);
        using (d.PushTransform(new Matrix(size, 0, 0, size, at.X + size * 0.12, at.Y + size * 0.2))) d.DrawGeometry(Shade35, null, Arrow);
        using (d.PushTransform(new Matrix(size, 0, 0, size, at.X, at.Y))) d.DrawGeometry(PinkSolid, null, Arrow);
        d.DrawLine(line, new Point(at.X - size * 0.8, at.Y - size * 0.22), new Point(at.X, at.Y - size * 0.22));
    }

    private static StreamGeometry CreateSheenGeometry(double band, double height)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(0, 0), true);
            c.LineTo(new Point(band, 0));
            c.LineTo(new Point(band - height * 0.5, height));
            c.LineTo(new Point(-height * 0.5, height));
            c.EndFigure(true);
        }
        return g;
    }

    private StreamGeometry GetSheenGeometry(double band, double height)
    {
        if (_sheenGeom != null && _sheenBand == band && _sheenHeight == height)
            return _sheenGeom;
        _sheenBand = band;
        _sheenHeight = height;
        return _sheenGeom = CreateSheenGeometry(band, height);
    }

    internal static void PaintSheen(DrawingContext d, Rect bounds, double t) => PaintSheenCore(d, bounds, t, null);

    private static void PaintSheenCore(DrawingContext d, Rect bounds, double t, QuestsArtView? owner)
    {
        double u = (t + 0.4) / 2.9, k = (u - Math.Floor(u)) / 0.32;
        if (k <= 0 || k >= 1) return;
        double band = Math.Max(8, bounds.Width * 0.22);
        double x = bounds.Left - band + Ease(k) * (bounds.Width + band * 2 + bounds.Height * 0.5);
        using var clip = d.PushClip(new RoundedRect(bounds, bounds.Height * 0.16));
        using var opacity = d.PushOpacity(0.95 * Math.Sin(k * Math.PI));
        using var shift = d.PushTransform(Matrix.CreateTranslation(x, bounds.Top));
        d.DrawGeometry(SheenBrush, null, owner != null ? owner.GetSheenGeometry(band, bounds.Height) : CreateSheenGeometry(band, bounds.Height));
    }

    internal static Matrix StampTransform(double p, double sh, double bh, double x, double y)
    {
        var f = QuestClipboard.StampFrame(p, sh, bh);
        return Matrix.CreateScale(f.Sx, f.Sy) * Matrix.CreateRotation(f.Tilt * Math.PI / 180) * Matrix.CreateTranslation(x, y + f.Y);
    }

    internal static void PaintStamp(DrawingContext d, double sh, double sw, double bh, double y0, double gap, int target, double p) =>
        PaintStampWithPens(d, sh, sw, bh, y0, gap, target, p, null, null, null, null);

    /// <summary>WPF PaintStamp + PaintStampBody: the shadow on the slip grows as the stamp nears it, then the
    /// stamp side on: dark pad with its mint ink edge, pink block, plum neck, a lit round knob on its shadow.</summary>
    private static void PaintStampWithPens(DrawingContext d, double sh, double sw, double bh, double y0, double gap, int target, double p,
        IPen? baseBevel, IPen? bodyBevel, IPen? handleBevel, IPen? knobBevel)
    {
        if (target >= 0 && p >= 0.6 && p <= 3.2)
        {
            var f = QuestClipboard.StampFrame(p, sh, bh);
            double s = sh * 1.4;
            var contact = new Point(-sw / 2 + sh * 0.5, y0 + target * (sh + gap) + sh / 2);
            double near = 1 - Math.Clamp(-f.Y / (bh * 0.75), 0, 1);
            d.DrawEllipse(AlphaBrush(ShadowInk, (0.12 + 0.28 * near) * f.Alpha), null,
                new Point(contact.X + s * 0.06, contact.Y + sh * 0.1), s * 0.38 * (0.6 + 0.4 * near), s * 0.1 * (0.6 + 0.4 * near));
            using var fade = d.PushOpacity(f.Alpha);
            using var stamp = d.PushTransform(StampTransform(p, sh, bh, contact.X, contact.Y + sh * 0.12));
            PlateWithPen(d, new Rect(-s * 0.4, -s * 0.13, s * 0.8, s * 0.13), s * 0.03, StampPadBrush, baseBevel);
            d.DrawRectangle(Mint70, null, new Rect(-s * 0.36, -s * 0.03, s * 0.72, s * 0.03));
            PlateWithPen(d, new Rect(-s * 0.36, -s * 0.5, s * 0.72, s * 0.38), s * 0.08, StampBodyFace, bodyBevel, s * 0.03);
            PlateWithPen(d, new Rect(-s * 0.09, -s * 0.78, s * 0.18, s * 0.3), s * 0.04, StampNeckFace, handleBevel);
            var kc = new Point(0, -s * 0.9);
            d.DrawEllipse(Shade30, null, new Point(kc.X + s * 0.02, kc.Y + s * 0.03), s * 0.21, s * 0.18);
            d.DrawEllipse(StampKnobFace, null, kc, s * 0.21, s * 0.18);
            d.DrawEllipse(null, knobBevel ?? new ImmutablePen(BevelRaisedBrush, Math.Max(0.75, s * 0.025)), kc, s * 0.2, s * 0.17);
        }
    }
}
