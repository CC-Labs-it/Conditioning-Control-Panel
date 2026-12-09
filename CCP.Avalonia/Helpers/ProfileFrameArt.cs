using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.FrameCore;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Safety;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Helpers
{
    /// <summary>
    /// WPF Services/Profile/ProfileFrameArt.cs: draws the Prize Counter profile frames (Core <see cref="ProfileFrames"/>)
    /// for this head. The rules live in Core; this only turns the steps into geometry. Two ways in, as WPF:
    /// <list type="bullet">
    /// <item><see cref="Still"/>: one picture per frame and detail at rest (list rows, lobby cards, the header bubble;
    /// WPF CosmeticsCatalog.GetFrameImage).</item>
    /// <item><see cref="Attach"/>: a living frame on an Image (profile card, the customize picker, the Year One card).
    /// The steps that never move are built once; only the moving ones are rebuilt, at 30 fps on the window's shared
    /// beat (<see cref="BeatLoop"/>, which parks while the frame is hidden, its window minimised or inactive), all on
    /// one shared time base so every frame on screen moves in phase (WPF's one Ticker).</item>
    /// </list>
    /// The picture is <see cref="Unit"/> units square and clipped to it, so it keeps the one frame geometry
    /// (ShopCosmetics.FrameWindowRatio) at any size.
    /// </summary>
    internal static class ProfileFrameArt
    {
        public const double Unit = 100;

        /// <summary>WPF Ticker: FrameClock Interval 33 ms.</summary>
        internal static readonly TimeSpan Beat = TimeSpan.FromMilliseconds(33);

        private static readonly Dictionary<string, IImmutableSolidColorBrush> _brushes = new(StringComparer.Ordinal);
        private static readonly Dictionary<(string, double), ImmutablePen> _pens = new();
        private static readonly Dictionary<(string, string, double, double), IImmutableBrush> _gradients = new();
        private static readonly Dictionary<string, FramePicture> _stills = new(StringComparer.Ordinal);
        private static readonly Stopwatch _watch = Stopwatch.StartNew();

        /// <summary>The shared time base (WPF Ticker.Now).</summary>
        internal static double Now => _watch.Elapsed.TotalSeconds;

        private static IImmutableSolidColorBrush BrushOf(string hex)
        {
            lock (_brushes)
            {
                if (_brushes.TryGetValue(hex, out var b)) return b;
                return _brushes[hex] = new ImmutableSolidColorBrush(Color.Parse(hex));
            }
        }

        private static ImmutablePen PenOf(string hex, double width)
        {
            var key = (hex, Math.Round(width, 3));
            lock (_pens)
            {
                if (_pens.TryGetValue(key, out var p)) return p;
                return _pens[key] = new ImmutablePen(BrushOf(hex), key.Item2, null, PenLineCap.Round, PenLineJoin.Round);
            }
        }

        private static IImmutableBrush GradientOf(string from, string to, double g0, double g1)
        {
            var key = (from, to, Math.Round(g0, 4), Math.Round(g1, 4));
            lock (_gradients)
            {
                if (_gradients.TryGetValue(key, out var g)) return g;
                var brush = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, g0 * Unit, RelativeUnit.Absolute),
                    EndPoint = new RelativePoint(0, g1 * Unit, RelativeUnit.Absolute),
                    GradientStops = { new GradientStop(Color.Parse(from), 0), new GradientStop(Color.Parse(to), 1) },
                };
                return _gradients[key] = (IImmutableBrush)brush.ToImmutable();
            }
        }

        /// <summary>The geometry of one step, in units (canvas 0..<see cref="Unit"/>). WPF GeometryOf.</summary>
        internal static Geometry? GeometryOf(FramePrim p)
        {
            const double s = Unit;
            if (p.Kind == FramePrimKind.Ellipse)
            {
                if (p.Rx <= 0 || p.Ry <= 0) return null;
                var e = new EllipseGeometry(new Rect(p.X * s - p.Rx * s, p.Y * s - p.Ry * s, 2 * p.Rx * s, 2 * p.Ry * s));
                if (Math.Abs(p.Rot) > 0.01) e.Transform = new RotateTransform(p.Rot, p.X * s, p.Y * s);
                return e;
            }
            var q = p.Pts;
            if (q == null || q.Length < 4) return null;
            int n = q.Length / 2;
            Point P(int i) => new(q[2 * i] * s, q[2 * i + 1] * s);
            static Point Mid(Point a, Point b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.SetFillRule(p.Hole > 0 ? FillRule.EvenOdd : FillRule.NonZero);
                var filled = p.Fill != null;
                if (p.Smooth && n > 2)
                {
                    if (p.Closed)
                    {
                        c.BeginFigure(Mid(P(n - 1), P(0)), filled);
                        for (var i = 0; i < n; i++) c.QuadraticBezierTo(P(i), Mid(P(i), P((i + 1) % n)));
                        c.EndFigure(true);
                    }
                    else
                    {
                        c.BeginFigure(P(0), filled);
                        for (var i = 1; i < n - 1; i++) c.QuadraticBezierTo(P(i), Mid(P(i), P(i + 1)));
                        c.LineTo(P(n - 1));
                        c.EndFigure(false);
                    }
                }
                else
                {
                    c.BeginFigure(P(0), filled);
                    for (var i = 1; i < n; i++) c.LineTo(P(i));
                    c.EndFigure(p.Closed);
                }
                if (p.Hole > 0)
                {
                    var r = p.Hole * s;
                    c.BeginFigure(new Point(s / 2 + r, s / 2), true);
                    c.ArcTo(new Point(s / 2 - r, s / 2), new Size(r, r), 0, false, SweepDirection.Clockwise);
                    c.ArcTo(new Point(s / 2 + r, s / 2), new Size(r, r), 0, false, SweepDirection.Clockwise);
                    c.EndFigure(true);
                }
            }
            return g;
        }

        /// <summary>One step ready to draw.</summary>
        internal readonly record struct Step(Geometry Geometry, IBrush? Fill, IPen? Pen, double Alpha);

        /// <summary>Steps [from, to) as draw commands. <paramref name="minStroke"/> keeps hairlines visible when the
        /// picture is shown small (units per 0.75 screen pixel). WPF Draw.</summary>
        internal static void Build(List<Step> into, IReadOnlyList<FramePrim> prims, int from, int to, double minStroke)
        {
            for (var i = from; i < to; i++)
            {
                var p = prims[i];
                if (p.Alpha <= 0.002) continue;
                var geo = GeometryOf(p);
                if (geo == null) continue;
                IBrush? fill = null;
                if (p.Fill != null) fill = p.Fill2 == null ? BrushOf(p.Fill) : GradientOf(p.Fill, p.Fill2, p.G0, p.G1);
                var pen = p.Stroke != null && p.Width > 0 ? PenOf(p.Stroke, Math.Max(minStroke, p.Width * Unit)) : null;
                into.Add(new Step(geo, fill, pen, Math.Min(1, p.Alpha)));
            }
        }

        private static double MinStrokeFor(double canvasPx) => canvasPx > 0 ? 0.75 * Unit / canvasPx : 0;

        /// <summary>The picture of the frame at rest (motion off), drawn for a canvas about <paramref name="canvasPx"/>
        /// pixels wide. Null for an id that is not a drawn frame. WPF Still.</summary>
        public static IImage? Still(string? id, double canvasPx = 133)
        {
            if (!ProfileFrames.Knows(id)) return null;
            var detail = ProfileFrames.DetailFor(canvasPx);
            var key = id + "|" + detail;
            lock (_stills)
            {
                if (_stills.TryGetValue(key, out var hit)) return hit;
            }
            var prims = ProfileFrames.Build(id, 0, FrameMotion.Still, detail);
            var steps = new List<Step>();
            Build(steps, prims, 0, prims.Count, MinStrokeFor(detail == 0 ? 32 : detail == 1 ? 133 : 260));
            var picture = new FramePicture(steps);
            lock (_stills) _stills[key] = picture;
            return picture;
        }

        // ---------------------------------------------------------------- living frames

        /// <summary>The motion a frame gets right now (WPF CurrentMotion): the app's motion level (Gentle already caps it
        /// at Reduced), and none on a performance tier that allows no ambient motion.</summary>
        public static FrameMotion CurrentMotion()
        {
            try
            {
                if (!AmbientFxCanvas.Env.AllowAmbientMotion(AmbientFxCanvas.Env.CurrentTier)) return FrameMotion.Still;
                var level = AmbientFxCanvas.Env.Level;
                return FrameMotion.Of(level == MotionLevel.Off ? 2 : level == MotionLevel.Reduced ? 1 : 0, GentleVisuals.On);
            }
            catch { return FrameMotion.Still; }
        }

        /// <summary>Tests: the motion the living frames read (null = <see cref="CurrentMotion"/>).</summary>
        internal static Func<FrameMotion>? MotionOverride;

        private static FrameMotion Motion() => MotionOverride?.Invoke() ?? CurrentMotion();

        private static readonly ConditionalWeakTable<Image, Live> _attached = new();

        /// <summary>Puts a living frame on <paramref name="host"/> (its Source is set here), drawn for a canvas
        /// <paramref name="canvasPx"/> pixels wide. Ids that are not drawn frames clear it and return false. WPF Attach.</summary>
        public static bool Attach(Image host, string? id, double canvasPx)
        {
            Detach(host);
            if (!ProfileFrames.Knows(id)) { host.Source = null; return false; }
            _attached.Add(host, new Live(host, id!, canvasPx));
            return true;
        }

        /// <summary>Takes a living frame off <paramref name="host"/> (it keeps whatever Source it shows).</summary>
        public static void Detach(Image host)
        {
            if (_attached.TryGetValue(host, out var old)) { old.Detach(); _attached.Remove(host); }
        }

        /// <summary>The living frame on <paramref name="host"/>, or null (tests).</summary>
        internal static Live? LiveOn(Image host) => _attached.TryGetValue(host, out var l) ? l : null;

        /// <summary>One living frame: the still runs built once, the moving runs rebuilt each beat. WPF Live.</summary>
        internal sealed class Live
        {
            private readonly Image _host;
            private readonly int _detail;
            private readonly double _minStroke;
            private readonly List<(bool live, int from, int to, List<Step> steps)> _runs = new();
            private readonly BeatLoop _loop;
            private bool _detached;

            internal string Id { get; }
            internal int Detail => _detail;
            internal FramePicture Source { get; }
            internal bool Moving => _loop.IsRunning;
            internal double DrawnAt { get; private set; }

            internal Live(Image host, string id, double canvasPx)
            {
                _host = host; Id = id;
                _detail = ProfileFrames.DetailFor(canvasPx);
                _minStroke = MinStrokeFor(canvasPx);
                var motion = Motion();
                var t = motion.Moves ? Now : 0;
                var prims = ProfileFrames.Build(id, t, motion, _detail);
                var start = 0;
                for (var i = 1; i <= prims.Count; i++)
                {
                    if (i < prims.Count && prims[i].Live == prims[start].Live) continue;
                    var steps = new List<Step>();
                    Build(steps, prims, start, i, _minStroke);
                    _runs.Add((prims[start].Live, start, i, steps));
                    start = i;
                }
                DrawnAt = t;
                Source = new FramePicture(_runs);
                host.Source = Source;
                _loop = new BeatLoop(host, _ => Tick(), Beat);
                host.AttachedToVisualTree += OnAttached;
                host.DetachedFromVisualTree += OnDetached;
                AmbientFxCanvas.Env.MotionGateChanged += Kick;
                if (TopLevel.GetTopLevel(host) != null) Kick();
            }

            private void OnAttached(object? s, VisualTreeAttachmentEventArgs e) => Kick();
            private void OnDetached(object? s, VisualTreeAttachmentEventArgs e) => _loop.Stop();

            /// <summary>WPF Ticker.Kick: a moving level runs the beat; motion off draws one still pose and stops it.</summary>
            internal void Kick()
            {
                if (_detached) return;
                var m = Motion();
                if (!m.Moves)
                {
                    _loop.Stop();
                    Render(0, m);
                    return;
                }
                if (!_loop.IsRunning) _loop.Start();
            }

            private void Tick()
            {
                var m = Motion();
                if (!m.Moves) { Kick(); return; }
                try { Render(Now, m); } catch (Exception ex) { Log.Debug("ProfileFrameArt: draw failed: {E}", ex.Message); }
            }

            internal void Detach()
            {
                _detached = true;
                _loop.Stop();
                _host.AttachedToVisualTree -= OnAttached;
                _host.DetachedFromVisualTree -= OnDetached;
                AmbientFxCanvas.Env.MotionGateChanged -= Kick;
            }

            /// <summary>Rebuilds the moving runs for time <paramref name="t"/>.</summary>
            internal void Render(double t, FrameMotion m)
            {
                var prims = ProfileFrames.Build(Id, t, m, _detail);
                foreach (var run in _runs)
                {
                    if (!run.live) continue;
                    run.steps.Clear();
                    Build(run.steps, prims, run.from, run.to, _minStroke);
                }
                DrawnAt = t;
                Source.Changed();
            }
        }

        /// <summary>A frame as an image: <see cref="Unit"/> units square, replayed from its steps on every draw. A living
        /// one says when its steps changed (DrawingImage.RaiseInvalidated, the invalidation an Image listens to), so its Image redraws.</summary>
        internal sealed class FramePicture : DrawingImage, IImage
        {
            private readonly IReadOnlyList<(bool live, int from, int to, List<Step> steps)> _runs;

            internal FramePicture(List<Step> steps) => _runs = new[] { (false, 0, steps.Count, steps) };
            internal FramePicture(IReadOnlyList<(bool live, int from, int to, List<Step> steps)> runs) => _runs = runs;

            public Size Size => new(Unit, Unit);


            internal void Changed() => RaiseInvalidated(EventArgs.Empty);

            internal int StepCount { get { var n = 0; foreach (var r in _runs) n += r.steps.Count; return n; } }

            public void Draw(DrawingContext context, Rect sourceRect, Rect destRect)
            {
                if (sourceRect.Width <= 0 || sourceRect.Height <= 0) return;
                var m = Matrix.CreateTranslation(-sourceRect.X, -sourceRect.Y)
                        * Matrix.CreateScale(destRect.Width / sourceRect.Width, destRect.Height / sourceRect.Height)
                        * Matrix.CreateTranslation(destRect.X, destRect.Y);
                using (context.PushClip(destRect))
                using (context.PushTransform(m))
                {
                    foreach (var run in _runs)
                        foreach (var s in run.steps)
                        {
                            if (s.Alpha < 0.999)
                            {
                                using (context.PushOpacity(s.Alpha)) context.DrawGeometry(s.Fill, s.Pen, s.Geometry);
                            }
                            else context.DrawGeometry(s.Fill, s.Pen, s.Geometry);
                        }
                }
            }
        }
    }
}
