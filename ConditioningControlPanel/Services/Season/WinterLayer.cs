using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ConditioningControlPanel.Controls;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>Which window a layer dresses: anchors for the light strings differ.</summary>
    public enum WinterWindowKind { Panel, Launcher }

    /// <summary>
    /// The winter look for one window (owner 2026-12-01, brief handoff-1201/WINTER-BRIEF.md lane 1, mockup
    /// xmas/index.src.html): settled snow on the top edges of buttons, cards and chips, dense falling snow in three
    /// depth bands with turbulence and gust fronts, frost growing in from the corners that the mouse wipes, and light
    /// strings on the window top and the marquee. The snow itself lives in <see cref="SnowScene"/> (no WPF, tested
    /// offscreen); this class is the WPF glue, the frost and the lights.
    /// <para>
    /// One click-through <see cref="FxSurface"/> laid over the window's root grid, CPU Skia at 30 fps through
    /// <see cref="FrameClock"/>. Nothing is built outside the season. Falling snow, twinkle and glints run only while
    /// <see cref="WinterSeason.SnowfallOn"/> (which holds the panel stand-down and Gentle visuals); otherwise the layer
    /// keeps its settled snow, frost and steady lights and only wakes a few times a second to follow layout, or at
    /// full rate while a knock's puff settles. Every piece fades in and out; panic clears it at once.
    /// </para>
    /// </summary>
    public sealed partial class WinterLayer
    {
        private const float P = SnowLedge.P;
        /// <summary>How often the window is walked for edges (s). Shown-ness follows the walk, never a timer against it.</summary>
        internal const double WalkEvery = 1.2;
        private static readonly List<WinterLayer> Live = new();

        private readonly Window _window;
        private readonly Panel _root;
        private readonly WinterWindowKind _kind;
        private readonly Random _rng = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        private FxSurface? _surface;
        private readonly FrameClock _fast = new() { Interval = TimeSpan.FromMilliseconds(33) };
        private readonly DispatcherTimer _idle;

        private readonly List<SnowEdges.Found> _found = new();
        private readonly HashSet<string> _anchorNames;
        private readonly Dictionary<string, FrameworkElement> _anchors = new();
        private readonly SnowScene _scene;
        /// <summary>Each edge's real top contour, rendered once per element size (SnowSilhouette).</summary>
        private readonly Dictionary<FrameworkElement, (double W, double H, float[]? G)> _ground = new();

        private double _last, _lastWalk = -10, _panicUntil;
        private float _aCaps, _aLights, _aFrost, _aTwinkle;
        private bool _mouseInside;
        private float _mx = -999, _my = -999;
        private SnowLedge? _hover;
        private bool _dirty;
        private double _geomSig;
        private double _lastEdgeDump = -100;   // DEBUG trace only
        private bool _falling, _calm;

        // geometry the painter reads, refreshed each tick
        private float _w, _h;
        private Rect _topBar = Rect.Empty;
        private Rect _marquee = Rect.Empty;

        private WinterLayer(Window window, Panel root, WinterWindowKind kind)
        {
            _window = window; _root = root; _kind = kind;
            _scene = new SnowScene(_rng, 0);
            _anchorNames = kind == WinterWindowKind.Panel
                ? new HashSet<string> { "MarqueeBanner", "TitleBarBorder" }
                : new HashSet<string> { "WordmarkImage", "ContentRoot" };
            _idle = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
            _idle.Tick += (_, _) => Tick();
            _fast.Tick += (_, _) => Tick();
        }

        /// <summary>
        /// Dress a window for the season. Call once after InitializeComponent with the window's top-level grid.
        /// Cheap outside the season: it only listens for <see cref="WinterSeason.Changed"/>.
        /// </summary>
        public static void Attach(Window window, Panel root, WinterWindowKind kind)
        {
            if (window == null || root == null) return;
            try
            {
                var layer = new WinterLayer(window, root, kind);
                Live.Add(layer);
                WinterSeason.Changed += layer.OnSeasonChanged;
                WinterSeason.Panic += layer.OnPanic;
                // a window appearing is a normal show: the snow is simply there on its first frame
                window.IsVisibleChanged += (_, _) => layer.Wake(show: window.IsVisible);
                window.StateChanged += (_, _) => layer.Wake(show: window.WindowState != WindowState.Minimized);
                window.Loaded += (_, _) => layer.Wake(show: true);
                window.PreviewMouseMove += layer.OnMouseMove;
                window.MouseLeave += layer.OnMouseLeave;
                window.PreviewMouseLeftButtonDown += layer.OnMouseDown;
                window.Closed += (_, _) => layer.Detach();
                if (window.IsLoaded) layer.Wake(show: true);
            }
            catch (Exception ex) { App.Logger?.Debug("WinterLayer.Attach: {E}", ex.Message); }
        }

        private void Detach()
        {
            WinterSeason.Changed -= OnSeasonChanged;
            WinterSeason.Panic -= OnPanic;
            Park(remove: true);
            Live.Remove(this);
        }

        private void OnSeasonChanged()
        {
            if (!_window.Dispatcher.CheckAccess()) { _window.Dispatcher.BeginInvoke(new Action(() => Wake())); return; }
            Wake();
        }

        private void OnPanic()
        {
            void Clear()
            {
                _scene.Clear();
                _aCaps = _aLights = _aFrost = 0;
                _panicUntil = Now + 20;
                _surface?.Redraw();
                Wake();
            }
            if (_window.Dispatcher.CheckAccess()) Clear(); else _window.Dispatcher.BeginInvoke(new Action(Clear));
        }

        private double Now => _clock.Elapsed.TotalSeconds;

        private bool WindowShowing => _window.IsVisible && _window.WindowState != WindowState.Minimized;

        /// <summary>Re-read the gates: build the surface when the season is on, run the right clock.</summary>
        private void Wake(bool show = false)
        {
            try
            {
                if (show) _snapIn = true;
                bool want = WinterSeason.IsOn && WindowShowing;
                if (want && _surface == null) Build();
                if (_surface == null) return;
                _dirty = true;
                if (!WindowShowing) { StopClocks(); return; }
                // the tick decides fast or idle and parks itself once everything faded out
                if (!_fast.IsEnabled && !_idle.IsEnabled) _idle.Start();
                Tick();
            }
            catch (Exception ex) { App.Logger?.Debug("WinterLayer.Wake: {E}", ex.Message); }
        }

        private void Build()
        {
            _surface = new FxSurface { ResolutionScale = 1.0, IsHitTestVisible = false };   // full resolution: fine flakes never shimmer through a stretch
            Grid.SetRowSpan(_surface, 99);
            Grid.SetColumnSpan(_surface, 99);
            Panel.SetZIndex(_surface, 9990);
            _surface.PaintSurface += OnPaint;
            // a show waiting on the first layout draws the moment the surface has a size, inside that same frame
            _surface.SizeChanged += (_, _) => { if (_snapIn) Tick(); };
            _root.Children.Add(_surface);
            // lay the new surface out now, so the very first tick has a size to draw at (it used to stop the clocks
            // on a zero size and draw nothing until something else woke the layer: snow "after a brief moment")
            try { _root.UpdateLayout(); } catch { }
            _lastWalk = -10;
            _last = Now;
        }

        private void StopClocks()
        {
            if (_fast.IsEnabled) _fast.Stop();
            if (_idle.IsEnabled) _idle.Stop();
        }

        /// <summary>Out of season (or closed): stop, free the bitmap and the sprites.</summary>
        private void Park(bool remove)
        {
            StopClocks();
            if (_surface != null && remove)
            {
                _surface.PaintSurface -= OnPaint;
                _root.Children.Remove(_surface);
                _surface = null;
                _scene.ForgetEdges();
                _ground.Clear(); _retry.Clear(); _queue.Clear(); _queued.Clear(); _ids.Clear();
                _scene.Clear();
                DisposeArt();
            }
        }

        private static float Ease(float cur, float target, float dt, double secs)
        {
            float d = (float)(dt / Math.Max(0.01, secs));
            return target > cur ? Math.Min(target, cur + d) : Math.Max(target, cur - d);
        }

        private static double FadeSecs(double s)
        {
            try { return Safety.GentleVisuals.Fade(s); } catch { return s; }
        }

        private void Tick()
        {
            var surface = _surface;
            if (surface == null) { StopClocks(); return; }
            double now = Now;
            float dt = (float)Math.Min(0.1, Math.Max(0, now - _last));
            _last = now;

            bool showing = WindowShowing;
            bool active = showing && WinterSeason.IsOn && now >= _panicUntil;
            _falling = active && WinterSeason.SnowfallOn;
            _calm = !_falling;
            _w = (float)surface.ActualWidth; _h = (float)surface.ActualHeight;
            if (!showing) { StopClocks(); return; }
            if (_w <= 0 || _h <= 0)
            {
                // not laid out yet: retry at frame rate (the surface's SizeChanged also ticks a pending show at once)
                if (!_fast.IsEnabled) { _idle.Stop(); _fast.Start(); }
                return;
            }

            bool snap = _snapIn && active;
            if (snap) _lastWalk = -10;
            if (active) MeasureSome(snap ? 0 : 6, now);

            if (active && (now - _lastWalk >= WalkEvery || (_walkSoon && now - _lastWalk >= 0.1)))
            { _lastWalk = now; _walkSoon = false; Discover(now, snap ? 28 : 0); }
            bool moved = active && UpdateGeometry();

            if (snap)
            {
                _snapIn = false;
                _aCaps = _aLights = _aFrost = 1;
                _aTwinkle = _falling ? 1 : 0;
                _scene.SnapIn(_falling);
            }
            float t = active ? 1 : 0;
            float pc = _aCaps, pl = _aLights, pf = _aFrost, pt = _aTwinkle;
            _aCaps = Ease(_aCaps, t, dt, FadeSecs(0.6));
            _aLights = Ease(_aLights, t, dt, FadeSecs(0.7));
            _aFrost = Ease(_aFrost, t, dt, _calm ? FadeSecs(0.6) : 3.2);
            // twinkle eases in and out with the snowfall gate, so a flapping gate never jumps the bulbs
            _aTwinkle = Ease(_aTwinkle, _falling ? 1 : 0, dt, FadeSecs(0.8));
            bool fading = pc != _aCaps || pl != _aLights || pf != _aFrost || pt != _aTwinkle;

            _scene.Fall.Density = (App.Settings?.Current?.WinterHeavySnow ?? false) ? SnowFall.Heavy : 1f;
            _scene.Step(now, dt, _w, _h, _falling, _calm, _aCaps, _mouseInside, _mx, _my);

            bool animating = _falling || _scene.Busy || fading || _aTwinkle > 0;
            if (animating || moved || _dirty)
            {
                _dirty = false;
                long t0 = Stopwatch.GetTimestamp();
                surface.Redraw();
                if (Trace.On) Trace.Frame(now, (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency, surface.BackingSize, _scene.Particles);
            }

            // nothing left on screen and the season is off: drop the layer entirely
            if (!active && !_scene.Busy && _aCaps <= 0 && _aLights <= 0 && _aFrost <= 0)
            {
                if (!WinterSeason.IsOn) Park(remove: true);
                else StopClocks(); // panic hold or hidden: Wake() restarts it
                if (now < _panicUntil) ScheduleWakeAfterPanic();
                return;
            }

            if (animating && !_fast.IsEnabled) { _idle.Stop(); _fast.Start(); }
            else if (!animating && !_idle.IsEnabled) { _fast.Stop(); _idle.Start(); }
        }

        /// <summary>DEBUG-only trace for desk checks (env CCP_SNOW_TRACE = a file): edge flaps per walk and the
        /// UI-thread cost of each redraw (clear, paint, dirty rect). Release builds never write it.</summary>
        private static class Trace
        {
#if DEBUG
            private static readonly string? Path = Environment.GetEnvironmentVariable("CCP_SNOW_TRACE");
#else
            private static readonly string? Path = null;
#endif
            public static bool On => !string.IsNullOrEmpty(Path);
            private static double _since = -1, _sum, _max; private static int _n;
            public static void Line(string s) { try { System.IO.File.AppendAllText(Path!, s + Environment.NewLine); } catch { } }
            public static void Frame(double now, double ms, (int W, int H) size, int particles)
            {
                if (_since < 0) _since = now;
                _sum += ms; _max = Math.Max(_max, ms); _n++;
                if (now - _since >= 2)
                {
                    Line($"{now:F2} redraw frames={_n} avg={_sum / _n:F2}ms max={_max:F2}ms bitmap={size.W}x{size.H} particles={particles}");
                    _since = now; _sum = _max = 0; _n = 0;
                }
            }
        }

        private DispatcherTimer? _panicTimer;
        private void ScheduleWakeAfterPanic()
        {
            if (_panicTimer != null) return;
            _panicTimer = new DispatcherTimer(DispatcherPriority.Background, _window.Dispatcher)
            { Interval = TimeSpan.FromSeconds(Math.Max(1, _panicUntil - Now + 0.2)) };
            _panicTimer.Tick += (_, _) => { _panicTimer?.Stop(); _panicTimer = null; Wake(); };
            _panicTimer.Start();
        }

        // ---------------- edges ----------------

        private void Discover(double now, int measureNow)
        {
            if (_surface == null) return;
            _anchors.Clear();
            SnowEdges.Find(_root, _surface, _found, _anchorNames, _anchors);
            int wasFound = 0, wasOcc = 0;
            foreach (var l in _scene.Ledges) { if (l.Found) wasFound++; if (l.Found && l.Occluded) wasOcc++; }
            var prev = Trace.On ? _scene.Ledges.ConvertAll(l => (l, l.Found, l.Occluded)) : null;
            _scene.BeginWalk();
            // every edge gets snow at once: measured now when the window has just appeared (within a budget),
            // otherwise a flat provisional cap from its box until the queue measures it (a few frames later),
            // then the cap cross-fades onto the real contour
            foreach (var f in _found)
            {
                var fe = f.Element;
                double aw = fe.ActualWidth, ah = fe.ActualHeight;
                bool have = _ground.TryGetValue(fe, out var gr);
                bool retryDue = have && _retry.TryGetValue(fe, out var rt) && rt.Tries < MaxTries && now >= rt.At;
                if (!have || retryDue || Math.Abs(gr.W - aw) > 1.5 || Math.Abs(gr.H - ah) > 1.5)
                {
                    if (measureNow > 0) { measureNow--; MeasureInto(fe, now); }
                    else if (_queued.Add(fe)) _queue.Add(fe);
                }
                _scene.Saw(fe, f.Bounds, f.Clip, SnowEdges.IsCovered(_root, fe, f.Bounds), now,
                           _ground.TryGetValue(fe, out var g2) ? g2.G : null, (float)ah, StableId(fe));
                if (Trace.On && now - _lastEdgeDump > 8)
                {
                    int cols = 0, solid = 0;
                    if (_ground.TryGetValue(fe, out var g3) && g3.G != null) { cols = g3.G.Length; foreach (var v in g3.G) if (!float.IsNaN(v)) solid++; }
                    Trace.Line($"  edge {fe.GetType().Name} '{fe.Name}' at {f.Bounds.X:F0},{f.Bounds.Y:F0} {f.Bounds.Width:F0}x{f.Bounds.Height:F0} covered={SnowEdges.IsCovered(_root, fe, f.Bounds)} ground={solid}/{cols} id={StableId(fe)}");
                }
            }
            if (Trace.On && now - _lastEdgeDump > 8)
            {
                _lastEdgeDump = now;
                foreach (var l in _scene.Ledges)
                    Trace.Line($"  ledge {l.X0:F0}-{l.X1:F0} y={l.Y:F0} found={l.Found} occluded={l.Occluded}");
            }
            if (_ground.Count > 400) { _ground.Clear(); _retry.Clear(); }
            _scene.EndWalk(now);
            if (prev != null)
            {
                int lost = 0, back = 0, occOn = 0, occOff = 0, isNew = _scene.Ledges.Count - prev.Count;
                foreach (var (l, f0, o0) in prev)
                {
                    if (f0 && !l.Found) lost++; else if (!f0 && l.Found) back++;
                    if (f0 && l.Found && !o0 && l.Occluded) occOn++; else if (f0 && l.Found && o0 && !l.Occluded) occOff++;
                }
                Trace.Line($"{now:F2} walk edges={_found.Count} new={isNew} lost={lost} back={back} covered+={occOn} covered-={occOff}");
            }
            if (_hover != null && !_scene.Ledges.Contains(_hover)) _hover = null;
        }

        /// <summary>Silhouettes that came back empty (the tile was still fading in, or not drawn yet): measured again
        /// with a growing wait, and until then the edge rests on a flat cap from its box, so no tile is ever bare
        /// (owner 2026-12-01: "a minimum of snow should be on any tile that can be hit").</summary>
        private readonly Dictionary<FrameworkElement, (int Tries, double At)> _retry = new();
        private const int MaxTries = 10;

        private float[] MeasureInto(FrameworkElement fe, double now)
        {
            float[]? g = FadingIn(fe) ? null : SnowSilhouette.Measure(fe);
            if (g == null)
            {
                g = FlatGround(fe.ActualWidth);
                int tries = _retry.TryGetValue(fe, out var rt) ? rt.Tries + 1 : 1;
                _retry[fe] = (tries, now + Math.Min(5, 0.5 * tries));
            }
            else _retry.Remove(fe);
            _ground[fe] = (fe.ActualWidth, fe.ActualHeight, g);
            return g;
        }

        /// <summary>A flat ground across the element's top, a few columns in from each corner.</summary>
        private static float[] FlatGround(double w)
        {
            int cols = Math.Max(1, (int)Math.Ceiling(w));
            var g = new float[cols];
            int inset = Math.Min(4, cols / 4);
            for (int i = 0; i < cols; i++) g[i] = i < inset || i >= cols - inset ? float.NaN : 0f;
            return g;
        }

        /// <summary>The element or a parent is part-way through a fade: its picture is not its real silhouette yet.</summary>
        private bool FadingIn(FrameworkElement fe)
        {
            double o = 1;
            DependencyObject? node = fe;
            for (int depth = 0; node != null && depth < 60 && !ReferenceEquals(node, _root); depth++)
            {
                if (node is UIElement u) { o *= u.Opacity; if (o < 0.95) return true; }
                node = VisualTreeHelper.GetParent(node);
            }
            return false;
        }
        private readonly List<FrameworkElement> _queue = new();
        private readonly HashSet<FrameworkElement> _queued = new();
        private readonly Dictionary<FrameworkElement, string> _ids = new();
        private bool _snapIn, _walkSoon;

        /// <summary>Measure a few queued silhouettes this tick and hand them to their edges.</summary>
        private void MeasureSome(int n, double now)
        {
            while (n-- > 0 && _queue.Count > 0)
            {
                var fe = _queue[^1];
                _queue.RemoveAt(_queue.Count - 1);
                _queued.Remove(fe);
                if (!fe.IsVisible) continue;
                var g = MeasureInto(fe, now);
                _scene.SetGroundFor(fe, g, (float)fe.ActualHeight);
                _dirty = true;
            }
        }

        /// <summary>An edge's identity that survives its page being rebuilt: its names and places up the tree.</summary>
        private string StableId(FrameworkElement fe)
        {
            if (_ids.TryGetValue(fe, out var id)) return id;
            var sb = new System.Text.StringBuilder();
            DependencyObject? node = fe;
            int named = 0, depth = 0;
            while (node != null && named < 3 && depth < 40)
            {
                var parent = VisualTreeHelper.GetParent(node);
                string seg = node is FrameworkElement f && !string.IsNullOrEmpty(f.Name) ? f.Name : node.GetType().Name;
                if (node is FrameworkElement f2 && !string.IsNullOrEmpty(f2.Name)) named++;
                else if (parent != null)
                {
                    int n = VisualTreeHelper.GetChildrenCount(parent);
                    for (int i = 0; i < n; i++) if (ReferenceEquals(VisualTreeHelper.GetChild(parent, i), node)) { seg += "#" + i; break; }
                }
                sb.Insert(0, "/" + seg);
                node = parent; depth++;
            }
            id = (_kind == WinterWindowKind.Panel ? "panel" : "launcher") + sb;
            if (_ids.Count > 600) _ids.Clear();
            _ids[fe] = id;
            return id;
        }

        /// <summary>Follow every edge and anchor. Returns true when something moved (so a still frame must repaint).</summary>
        private bool UpdateGeometry()
        {
            double sig = 0;
            foreach (var l in _scene.Ledges)
            {
                var b = l.Found && l.Key is FrameworkElement fe ? SnowEdges.BoundsIn(fe, _surface!) : Rect.Empty;
                // a page switched: an edge left the screen, or an edge of a page seen before came back. Walk again
                // right away instead of waiting out the slow walk, so the new page has its snow on its first frames
                if (l.Key is FrameworkElement ke)
                {
                    bool vis = ke.IsVisible;
                    if ((l.Found && b.IsEmpty) || (!l.Found && vis && !l.SeenVisible)) _walkSoon = true;
                    l.SeenVisible = vis;
                }
                _scene.Move(l, b);
                if (!b.IsEmpty) sig += b.Left * 1.3 + b.Top * 7.1 + b.Width * 0.7 + (l.Shown ? 1 : 0) + (l.Occluded ? 3 : 0);
                if (l.Alpha > 0 && l.Alpha < 1) sig += l.Alpha;   // an edge mid-fade repaints
            }

            _topBar = Rect.Empty; _marquee = Rect.Empty;
            if (_kind == WinterWindowKind.Panel)
            {
                if (_anchors.TryGetValue("TitleBarBorder", out var bar)) _topBar = SnowEdges.BoundsIn(bar, _surface!);
                if (_anchors.TryGetValue("MarqueeBanner", out var mq)) _marquee = SnowEdges.BoundsIn(mq, _surface!);
            }
            else if (_anchors.TryGetValue("ContentRoot", out var cr))
            {
                var b = SnowEdges.BoundsIn(cr, _surface!);
                // the launcher footer row is the last 52 px of ContentRoot (LauncherWindow.xaml row 2)
                if (!b.IsEmpty) _marquee = new Rect(b.Left + 28, b.Bottom - 52, Math.Max(0, b.Width - 56), 0);
            }
            sig += Sig(_topBar) * 3 + Sig(_marquee) * 5 + _w * 11 + _h * 13;
            bool moved = Math.Abs(sig - _geomSig) > 0.01;
            _geomSig = sig;
            if (moved) _stringsDirty = true;
            return moved;
        }

        private static double Sig(Rect r) => r.IsEmpty ? 0 : r.Left + r.Top * 2 + r.Width * 3 + r.Height * 5;

        private void Knock(SnowLedge l, float frac, float cx)
        {
            // a click knocks off a section about 90 DIP wide around the pointer; a second click nearby clears more
            float total = _scene.Knock(l, frac, _calm, Now, cx, 45f);
            if (total > 12 && _w > 0)
            {
                try { SeasonCues.RaiseSnowKnocked(Math.Min(1.0, total / 400.0), cx / _w); } catch { }
            }
            _dirty = true;
            if (!_fast.IsEnabled && _surface != null) { _idle.Stop(); _fast.Start(); }
        }

        // ---------------- input (never handled: the window gets every event as before) ----------------

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (_surface == null || _aCaps <= 0) return;
            var p = e.GetPosition(_surface);
            _mx = (float)p.X; _my = (float)p.Y; _mouseInside = true;
            bool wiped = _aFrost > 0.5f && WipeFrost(_mx, _my);
            // hovering only ploughs under the pointer (SnowScene.Plow); nothing is knocked off the whole edge
            // over a cap the scene ploughs a furrow under the pointer: run at frame rate while it does
            if (_scene.CapNear(_mx, _my) != null) { _dirty = true; if (!_fast.IsEnabled) { _idle.Stop(); _fast.Start(); } }
            // a still layer (stood down) repaints on the next frame for the wipe, then drops back to idle
            if (wiped) { _dirty = true; if (!_fast.IsEnabled) { _idle.Stop(); _fast.Start(); } }
        }

        private void OnMouseLeave(object sender, MouseEventArgs e)
        {
            _mouseInside = false; _hover = null; _mx = _my = -999;
        }

        private void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_surface == null || _aCaps <= 0) return;
            var p = e.GetPosition(_surface);
            var l = _scene.LedgeAt((float)p.X, (float)p.Y);
            if (l != null) Knock(l, 1f, (float)p.X);
        }
    }
}
