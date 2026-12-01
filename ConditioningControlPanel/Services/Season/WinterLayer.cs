using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ConditioningControlPanel.Controls;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>Which window a layer dresses: anchors for the light strings and the hat differ.</summary>
    public enum WinterWindowKind { Panel, Launcher }

    /// <summary>
    /// The winter look for one window (owner 2026-12-01, brief handoff-1201/WINTER-BRIEF.md lane 1, mockup
    /// xmas/index.src.html): settled snow on the top edges of buttons, cards and chips, three layers of falling snow
    /// with patchy density and gusts, frost growing in from the corners that the mouse wipes, light strings on the
    /// window top and the marquee, and a hat on the logo.
    /// <para>
    /// One click-through <see cref="FxSurface"/> laid over the window's root grid, CPU Skia at 30 fps through
    /// <see cref="FrameClock"/>. Nothing is built outside the season: <see cref="Attach"/> only listens until
    /// <see cref="WinterSeason.IsOn"/> turns true. Falling snow, twinkle and glints run only while
    /// <see cref="WinterSeason.SnowfallOn"/> (which holds the panel stand-down and Gentle visuals); otherwise the layer
    /// keeps its settled snow, frost, steady lights and hat and only wakes a few times a second to follow layout, or
    /// at full rate while a knock's chunks fall. Every piece fades in and out; panic clears it at once.
    /// </para>
    /// </summary>
    public sealed partial class WinterLayer
    {
        private const float P = SnowLedge.P;
        private static readonly List<WinterLayer> Live = new();

        private readonly Window _window;
        private readonly Panel _root;
        private readonly WinterWindowKind _kind;
        private readonly Random _rng = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        private FxSurface? _surface;
        private readonly FrameClock _fast = new() { Interval = TimeSpan.FromMilliseconds(33) };
        private readonly DispatcherTimer _idle;

        private readonly Dictionary<FrameworkElement, SnowLedge> _byElement = new();
        private readonly List<SnowLedge> _ledges = new();
        private readonly List<SnowEdges.Found> _found = new();
        private readonly HashSet<string> _anchorNames;
        private readonly Dictionary<string, FrameworkElement> _anchors = new();
        private SnowFall _fall;

        private double _last, _lastWalk = -10, _panicUntil;
        private float _aCaps, _aLights, _aHat, _aFrost;
        private bool _mouseInside;
        private float _mx = -999, _my = -999;
        private SnowLedge? _hover;
        private bool _dirty;
        private double _geomSig;
        private bool _falling, _calm;

        // geometry the painter reads, refreshed each tick
        private float _w, _h;
        private Rect _hatAnchor = Rect.Empty;
        private Rect _topBar = Rect.Empty;
        private Rect _marquee = Rect.Empty;

        private WinterLayer(Window window, Panel root, WinterWindowKind kind)
        {
            _window = window; _root = root; _kind = kind;
            _fall = new SnowFall(_rng);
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
                window.IsVisibleChanged += (_, _) => layer.Wake();
                window.StateChanged += (_, _) => layer.Wake();
                window.Loaded += (_, _) => layer.Wake();
                window.PreviewMouseMove += layer.OnMouseMove;
                window.MouseLeave += layer.OnMouseLeave;
                window.PreviewMouseLeftButtonDown += layer.OnMouseDown;
                window.Closed += (_, _) => layer.Detach();
                if (window.IsLoaded) layer.Wake();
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
            if (!_window.Dispatcher.CheckAccess()) { _window.Dispatcher.BeginInvoke(new Action(Wake)); return; }
            Wake();
        }

        private void OnPanic()
        {
            void Clear()
            {
                _fall.Clear();
                _aCaps = _aLights = _aHat = _aFrost = 0;
                _panicUntil = Now + 20;
                _surface?.Redraw();
                Wake();
            }
            if (_window.Dispatcher.CheckAccess()) Clear(); else _window.Dispatcher.BeginInvoke(new Action(Clear));
        }

        private double Now => _clock.Elapsed.TotalSeconds;

        private bool WindowShowing => _window.IsVisible && _window.WindowState != WindowState.Minimized;

        /// <summary>Re-read the gates: build the surface when the season is on, run the right clock.</summary>
        private void Wake()
        {
            try
            {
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
            _surface = new FxSurface { ResolutionScale = 0.6, IsHitTestVisible = false };
            Grid.SetRowSpan(_surface, 99);
            Grid.SetColumnSpan(_surface, 99);
            Panel.SetZIndex(_surface, 9990);
            _surface.PaintSurface += OnPaint;
            _root.Children.Add(_surface);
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
                foreach (var l in _ledges) l.DisposeShader();
                _ledges.Clear(); _byElement.Clear(); _fall.Clear();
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
            if (!showing || _w <= 0 || _h <= 0) { StopClocks(); return; }

            if (active && now - _lastWalk > 1.2) { _lastWalk = now; Discover(now); }
            bool moved = active && UpdateGeometry(now);

            float t = active ? 1 : 0;
            float pc = _aCaps, pl = _aLights, ph = _aHat, pf = _aFrost;
            _aCaps = Ease(_aCaps, t, dt, FadeSecs(0.6));
            _aLights = Ease(_aLights, t, dt, FadeSecs(0.7));
            _aHat = 0;   // hats belong to WinterHats (lane DRESS); the layer never draws its own (merge 2026-12-01)
            _aFrost = Ease(_aFrost, t, dt, _calm ? FadeSecs(0.6) : 3.2);
            bool fading = pc != _aCaps || pl != _aLights || ph != _aHat || pf != _aFrost;

            bool airborne = _fall.Flakes.Count > 0 || _fall.Chunks.Count > 0;
            if (_falling || airborne)
                _fall.Step(now, dt, _w, _h, _falling, _calm, _ledges, _mouseInside, _mx, _my);
            if (active && _aCaps > 0) foreach (var l in _ledges) if (l.Shown) l.Relax();

            bool animating = _falling || airborne || fading || _fall.Chunks.Count > 0;
            if (animating || moved || _dirty) { _dirty = false; surface.Redraw(); }

            // nothing left on screen and the season is off: drop the layer entirely
            if (!active && !airborne && _aCaps <= 0 && _aLights <= 0 && _aHat <= 0 && _aFrost <= 0)
            {
                if (!WinterSeason.IsOn) Park(remove: true);
                else StopClocks(); // panic hold or hidden: Wake() restarts it
                if (now < _panicUntil) ScheduleWakeAfterPanic();
                return;
            }

            bool fast = animating || _fall.Chunks.Count > 0;
            if (fast && !_fast.IsEnabled) { _idle.Stop(); _fast.Start(); }
            else if (!fast && !_idle.IsEnabled) { _fast.Stop(); _idle.Start(); }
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

        private void Discover(double now)
        {
            if (_surface == null) return;
            _anchors.Clear();
            SnowEdges.Find(_root, _surface, _found, _anchorNames, _anchors);
            foreach (var f in _found)
            {
                if (!_byElement.TryGetValue(f.Element, out var l))
                {
                    l = SnowLedge.Create((float)f.Bounds.Left, (float)f.Bounds.Right, (float)f.Bounds.Top, (float)f.Bounds.Height, _rng);
                    l.Element = f.Element;
                    _byElement[f.Element] = l;
                    _ledges.Add(l);
                }
                l.LastSeen = now;
                l.Clip = f.Clip;
                l.Occluded = SnowEdges.IsCovered(_root, f.Element, f.Bounds);
            }
            // forget edges not seen for a while (tab switched away, element gone)
            for (int i = _ledges.Count - 1; i >= 0; i--)
            {
                var l = _ledges[i];
                if (now - l.LastSeen > 1.0) l.Shown = false;
                if (now - l.LastSeen > 30)
                {
                    if (l.Element != null) _byElement.Remove(l.Element);
                    l.DisposeShader();
                    _ledges.RemoveAt(i);
                }
            }
            if (_hover != null && !_ledges.Contains(_hover)) _hover = null;
        }

        /// <summary>Follow every edge and anchor. Returns true when something moved (so a still frame must repaint).</summary>
        private bool UpdateGeometry(double now)
        {
            double sig = 0;
            foreach (var l in _ledges)
            {
                var fe = l.Element;
                if (fe == null || now - l.LastSeen > 1.0) { l.Shown = false; continue; }
                var b = SnowEdges.BoundsIn(fe, _surface!);
                if (b.IsEmpty) { l.Shown = false; continue; }
                l.Shown = b.Top >= l.Clip.Top - 2 && b.Top <= l.Clip.Bottom;
                l.Place((float)b.Left, (float)b.Right, (float)b.Top, (float)b.Height, _rng);
                sig += b.Left * 1.3 + b.Top * 7.1 + b.Width * 0.7 + (l.Shown ? 1 : 0) + (l.Occluded ? 3 : 0);
            }

            _hatAnchor = Rect.Empty; _topBar = Rect.Empty; _marquee = Rect.Empty;
            if (_kind == WinterWindowKind.Panel)
            {
                if (_anchors.TryGetValue("TitleBarBorder", out var bar))
                {
                    _topBar = SnowEdges.BoundsIn(bar, _surface!);
                    var heart = FirstImage(bar);
                    if (heart != null) _hatAnchor = SnowEdges.BoundsIn(heart, _surface!);
                }
                if (_anchors.TryGetValue("MarqueeBanner", out var mq)) _marquee = SnowEdges.BoundsIn(mq, _surface!);
            }
            else
            {
                if (_anchors.TryGetValue("WordmarkImage", out var logo)) _hatAnchor = SnowEdges.BoundsIn(logo, _surface!);
                if (_anchors.TryGetValue("ContentRoot", out var cr))
                {
                    var b = SnowEdges.BoundsIn(cr, _surface!);
                    // the launcher footer row is the last 52 px of ContentRoot (LauncherWindow.xaml row 2)
                    if (!b.IsEmpty) _marquee = new Rect(b.Left + 28, b.Bottom - 52, Math.Max(0, b.Width - 56), 0);
                }
            }
            sig += Sig(_hatAnchor) + Sig(_topBar) * 3 + Sig(_marquee) * 5 + _w * 11 + _h * 13;
            bool moved = Math.Abs(sig - _geomSig) > 0.01;
            _geomSig = sig;
            if (moved) _stringsDirty = true;
            return moved;
        }

        private static double Sig(Rect r) => r.IsEmpty ? 0 : r.Left + r.Top * 2 + r.Width * 3 + r.Height * 5;

        private static Image? FirstImage(DependencyObject root)
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                if (c is Image img && img.IsVisible) return img;
                var deeper = FirstImage(c);
                if (deeper != null) return deeper;
            }
            return null;
        }

        private SnowLedge? LedgeAt(float x, float y)
        {
            SnowLedge? best = null; float area = float.MaxValue;
            foreach (var l in _ledges)
            {
                if (!l.Shown || l.Occluded) continue;
                if (x >= l.X0 && x <= l.X1 && y >= l.Y - 26 * P && y <= l.Y + l.Rh)
                {
                    float a = l.Width * l.Rh;
                    if (a < area) { area = a; best = l; }
                }
            }
            return best;
        }

        private void Knock(SnowLedge l, float frac)
        {
            float total = l.Knock(frac, _fall.Chunks, _calm, _rng, SnowFall.ChunkCap);
            if (total > 12 && _w > 0)
            {
                try { SeasonCues.RaiseSnowKnocked(Math.Min(1.0, total / 400.0), ((l.X0 + l.X1) / 2) / _w); } catch { }
            }
            _dirty = true;
            if (_fall.Chunks.Count > 0 && !_fast.IsEnabled && _surface != null) { _idle.Stop(); _fast.Start(); }
            else if (!_fast.IsEnabled) Tick();
        }

        // ---------------- input (never handled: the window gets every event as before) ----------------

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (_surface == null || _aCaps <= 0) return;
            var p = e.GetPosition(_surface);
            _mx = (float)p.X; _my = (float)p.Y; _mouseInside = true;
            bool wiped = _aFrost > 0.5f && WipeFrost(_mx, _my);
            var l = LedgeAt(_mx, _my);
            if (l != null && l != _hover) Knock(l, 0.4f);
            _hover = l;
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
            var l = LedgeAt((float)p.X, (float)p.Y);
            if (l != null) Knock(l, 1f);
        }
    }
}
