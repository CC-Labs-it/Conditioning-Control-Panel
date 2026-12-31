using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Services.Season;
using Serilog;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

public enum WinterWindowKind { Panel, Launcher, Card }

/// <summary>Snowfall overlay host for Avalonia windows (WPF Services/Season/WinterLayer.cs:31-320); frost and lights in WinterLayer.Paint.cs.</summary>
public sealed partial class WinterLayer : Control
{
    private readonly SnowPacing _pacing = new();
    private const double PanicCooldownSecs = 20.0; private const int MaxTries = 10;
    private const int GpuDotSize = 32;
    private static readonly SKRect GpuDotRect = SKRect.Create(0, 0, GpuDotSize, GpuDotSize);
    private static readonly SKSamplingOptions GpuDotSampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);
    private static readonly SKColor DustTint = new(214, 228, 255), PlaneTint = new(250, 252, 255);
    private readonly Window _win; private readonly Panel _root; private readonly WinterWindowKind _kind;
    private readonly object _gate = new(); private readonly Stopwatch _sw = Stopwatch.StartNew(); private readonly SnowFall _fall = new(new Random(), 0);
    private readonly SpriteBatch _batch = new(); private readonly SnowSplat _splat = new(); private readonly SnowKnock _knock = new(new Random()); // WPF SnowScene knock juice
    private readonly List<SnowLedge> _ledges = new(); private readonly Dictionary<object, SnowLedge> _byKey = new(); private readonly Dictionary<string, float[]> _mem = new();
    private readonly List<SnowEdges.Found> _found = new(); private readonly Dictionary<Control, (double W, double H, float[] G)> _ground = new();
    private readonly Dictionary<Control, (int Tries, double At)> _retry = new(); private readonly Dictionary<Control, string> _ids = new();
    private readonly SKPath _cp = new(), _ct = new(); private readonly SKPaint _cf = new() { IsAntialias = true }, _cl = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round }, _ci = new() { IsAntialias = true }, _gpuPaint = new() { IsAntialias = false };
    private readonly BeatLoop _timer; private readonly DispatcherTimer _idle; private DispatcherTimer? _panicTimer; // the fast clock rides the window's shared 30 fps beat (WPF FrameClock 33 ms); _idle is the 250/1000 ms idle clock
    // WPF SnowScene.cs:27 _nextSeed = 17 (an edge with no stable id)
    private double _last, _panicUntil, _lastWalk = -100, _settleUntil, _showAt = -100; private int _stopGen, _nextSeed = 17, _glintsDrawn;
    // WPF WinterLayer.cs:533-534,421: an edge whose size changed after the walk ran out of time waits here and is measured a few a tick
    private readonly List<Control> _queue = new(); private readonly HashSet<Control> _queued = new();
    /// <summary>Test seam: scales the walk's measuring budget (WPF WinterLayer.cs:399, 80 ms on a show, 30 ms otherwise).</summary>
    internal double BudgetScale = 1;
    private SKSurface? _off; private int _offW, _offH; // CPU surface for the fine-snow splat when the lease is raster/non-readable, rebuilt only on size change
    private SKImage? _gpuDot; private SKRect[]? _gpuTex; private SKRotationScaleMatrix[]? _gpuXf; private SKColor[]? _gpuCol; private int _gpuAtlasDots; // pre-baked fine-snow dot sprite + reusable DrawAtlas batch for GPU leases
    private float _w, _h, _fallA, _capsA, _mx = -999, _my = -999; private bool _seeded, _snapIn, _detached, _mouseIn, _walkSoon, _capsOn, _falling;
    // WPF WinterLayer.cs:143-147: some layout ran in the window (the marquee does it every frame, so only a hint): the next walk comes within 0.4 s
    private bool _layoutSoon; internal const double LayoutWalkEvery = 0.4;
    private readonly Func<float, float, float, int, bool> _land; // WPF SnowScene.Land, handed to SnowFall.Step while the caps show
    internal Func<double> Clock { get; set; }
    internal bool TimerRunning => _timer.IsRunning;
    internal bool IdleRunning => _idle.IsEnabled;
    internal TimeSpan IdleInterval => _idle.Interval;
    internal int WalkCount { get; private set; }
    internal int FlakeCount { get { lock (_gate) return _fall.Count; } }
    internal int SplatDots { get { lock (_gate) return _splat.Drawn; } }
    internal int GpuAtlasDots { get { lock (_gate) return _gpuAtlasDots; } }
    internal bool HasCpuOffscreen { get { lock (_gate) return _off != null; } }
    internal bool HasGpuDot { get { lock (_gate) return _gpuDot != null; } }
    internal float Density { get { lock (_gate) return _fall.Density; } }
    internal int LedgeCount { get { lock (_gate) return _ledges.Count; } }
    internal IReadOnlyList<SnowLedge> Ledges { get { lock (_gate) return _ledges.ToArray(); } }
    internal bool Airborne { get { lock (_gate) return _knock.Airborne; } }
    internal int Melts { get { lock (_gate) return _knock.Melts; } }
    internal bool PloughBusy { get { lock (_gate) return _knock.CapsBusy(Clock()); } }
    internal int GlintsDrawn { get { lock (_gate) return _glintsDrawn; } }
    internal float MouseX => _mx;
    internal bool MouseInside => _mouseIn;

    private WinterLayer(Window win, Panel root, WinterWindowKind kind)
    {
        _win = win; _root = root; _kind = kind; Clock = () => _sw.Elapsed.TotalSeconds;
        _land = (x, py, y, i) => _knock.Land(_fall, x, py, y, i);
        IsHitTestVisible = false; Focusable = false; ZIndex = 9990; IsVisible = false; // hidden until a tick shows it (WPF builds its surface only on show, WinterLayer.cs:204)
        Grid.SetRowSpan(this, 99); Grid.SetColumnSpan(this, 99);
        _timer = new BeatLoop(this, t => { if (t > 0) Tick(); }); // Start steps t = 0 inline; the caller's Tick already ran
        // WPF WinterLayer.cs:80,156-157: with no snow falling the caps still follow layout on a slow idle clock
        _idle = new DispatcherTimer(DispatcherPriority.Background); _idle.Tick += (_, _) => Tick();
    }

    /// <summary>--render-all (RenderProof): mid-fall snow over a 1100x780 window; no window events, no clock.</summary>
    internal WinterLayer() : this(new Window(), new Grid(), WinterWindowKind.Panel)
    {
        IsVisible = true; _w = 1100; _h = 780; _fallA = 1;
        for (int i = 0; i < 90; i++) _fall.Step(i / 30.0, 1 / 30f, _w, _h, spawn: true, start: i == 0, false, -999, -999, null);
    }

    public static WinterLayer? Attach(Window win, Panel root, WinterWindowKind kind)
    {
        if (win == null || root == null) return null;
        var layer = new WinterLayer(win, root, kind); root.Children.Add(layer);
        WinterSeason.Changed += layer.OnSeasonChanged; WinterSeason.Panic += layer.OnPanic;
        win.PropertyChanged += layer.OnWinProp; win.Opened += layer.OnOpened; win.Closed += layer.OnClosed;
        win.PointerMoved += layer.OnPtrMove; win.PointerExited += layer.OnPtrExit; root.LayoutUpdated += layer.OnRootLayout;
        // WPF WinterLayer.cs:104 PreviewMouseLeftButtonDown: seen first and never handled, the window gets every click as before
        win.AddHandler(InputElement.PointerPressedEvent, layer.OnPtrPress, RoutingStrategies.Tunnel, handledEventsToo: true);
        if (win.IsVisible) layer.Wake(show: true);
        return layer;
    }

    private void OnOpened(object? s, EventArgs e) => Wake(show: true);
    private void OnClosed(object? s, EventArgs e) => Detach();
    private void OnPtrExit(object? s, PointerEventArgs e) { _mouseIn = false; _mx = _my = -999; }
    private void OnWinProp(object? s, AvaloniaPropertyChangedEventArgs e) { if (e.Property == IsVisibleProperty || e.Property == Window.WindowStateProperty) Wake(show: Showing); }
    private void OnPtrPress(object? s, PointerPressedEventArgs e)
    {
        // WPF WinterLayer.cs:662-668: stood down, held by panic or with no caps up, a click knocks nothing
        if (_detached || !IsVisible || _capsA <= 0 || Quiet || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var p = e.GetPosition(this); SnowLedge? l; lock (_gate) l = SnowKnock.LedgeAt(_ledges, (float)p.X, (float)p.Y);
        if (l != null) Knock(l, 1f, (float)p.X);
    }
    internal void Knock(SnowLedge l, float frac, float cx)
    {
        // WPF WinterLayer.cs:625-637 (0a44206f78): the holiday card's cap is a picture, not a toy; its x and buttons sit under it
        if (_kind == WinterWindowKind.Card || _detached) return;
        // a click knocks off a section about 90 DIP wide around the pointer; with no snow falling only a soft puff
        float total; lock (_gate) total = _knock.Knock(l, frac, calm: !_falling, Clock(), cx, 45f);
        double w = Bounds.Width > 0 ? Bounds.Width : _win.Bounds.Width; // _w only tracks the window while snow falls
        if (total > 12 && w > 0) { try { SeasonCues.RaiseSnowKnocked(Math.Min(1.0, total / 400.0), cx / w); } catch { } }
        if (!Quiet) { _idle.Stop(); _timer.Start(); }
        InvalidateVisual();
    }
    private void OnPtrMove(object? s, PointerEventArgs e) { if (!IsVisible) return; var p = e.GetPosition(this); PointerAt((float)p.X, (float)p.Y); }
    /// <summary>WPF WinterLayer.cs:642-655: stood down the pointer neither ploughs nor wipes and starts no clock; over a cap the
    /// plough runs on the fast clock (SnowScene.Plow), and a frost wipe repaints.</summary>
    internal void PointerAt(float x, float y)
    {
        if (_detached) return;
        if (!float.IsFinite(x) || !float.IsFinite(y)) return;
        if (Quiet) { _mouseIn = false; return; }
        _mx = x; _my = y; _mouseIn = true;
        bool wiped = _aFrost > 0.5f && WipeFrost(_mx, _my), cap;
        lock (_gate) cap = _capsA > 0 && SnowKnock.CapNear(_ledges, _mx, _my) != null;
        if (wiped || cap) { _idle.Stop(); _timer.Start(); InvalidateVisual(); }
    }
    private void OnSeasonChanged() { int g = Volatile.Read(ref _stopGen); if (Dispatcher.UIThread.CheckAccess()) Wake(); else Dispatcher.UIThread.Post(() => { if (Volatile.Read(ref _stopGen) == g) Wake(); }); }
    private void OnPanic() { Interlocked.Increment(ref _stopGen); if (Dispatcher.UIThread.CheckAccess()) PanicClear(); else Dispatcher.UIThread.Post(PanicClear, DispatcherPriority.Send); }
    private bool Showing => !_detached && _win.IsVisible && _win.WindowState != WindowState.Minimized;
    private void ClearFall() { lock (_gate) { _fall.Clear(); _fallA = 0; _seeded = false; } }
    private void StopClocks() { _timer.Stop(); _idle.Stop(); }
    // WPF SnowScene.cs:493 ForgetEdges: every ledge is remembered, so the snow it built up comes back with the edge
    private void ClearLedges() { lock (_gate) { foreach (var l in _ledges) { Remember(l); l.DisposeCap(); } _ledges.Clear(); _byKey.Clear(); _capsOn = false; } _ground.Clear(); _retry.Clear(); _ids.Clear(); _queue.Clear(); _queued.Clear(); _lastWalk = -100; _walkSoon = false; }
    private void Remember(SnowLedge l) { if (l.StableId == null) return; if (_mem.Count > 800) _mem.Clear(); _mem[l.StableId] = l.Snapshot(); }
    private void StopAndClear() { StopClocks(); ClearFall(); ClearJuice(); ClearLedges(); ClearDress(dispose: false); }
    private void ClearJuice() { lock (_gate) { _knock.Clear(); _knock.ClearCaps(); foreach (var l in _ledges) l.WobbleAt = -10; } }
    // WPF WinterLayer.cs:156-168 StandsDown: panel and card dressing idles at QuietIdleMs 1000 and walks every QuietWalkEvery 4 s while ambient loops are off
    private bool Quiet => _kind != WinterWindowKind.Launcher && !(WinterSeason.AllowAmbientLoopsProvider?.Invoke() ?? true);
    private void StopPanicTimer() { _panicTimer?.Stop(); _panicTimer = null; }
    // WPF WinterLayer.cs:175-178: a show snaps in, notes when it showed (the 8 s settle, :446) and walks fast for SettleSecs.
    // Stricter than WPF, kept: a show during the panic hold never queues a snap-in for when the hold ends (WPF does).
    internal void Wake(bool show = false) { if (_detached) return; double now = Clock(); if (show && now >= _panicUntil) { _snapIn = true; _walkSoon = true; _showAt = now; _settleUntil = Math.Max(_settleUntil, now + 2.5); } _last = now; Tick(0f); }

    private void PanicClear()
    {
        if (_detached) return;
        _panicUntil = Clock() + PanicCooldownSecs; _snapIn = false;
        // WPF WinterLayer.cs:128-139 + SnowScene.cs:468-472: the air empties and the caps, lights and frost vanish, the ledges keep
        // their snow; the twinkle is left where it was (WPF :133 zeroes caps, lights and frost only), so the bulbs come back twinkling
        StopPanicTimer(); StopClocks(); ClearFall(); ClearJuice(); lock (_gate) { _aLights = _aFrost = 0; _capsA = 0; } IsVisible = false; InvalidateVisual();
        _panicTimer = new DispatcherTimer(TimeSpan.FromSeconds(Math.Max(0.2, _panicUntil - Clock() + 0.1)), DispatcherPriority.Background, (_, _) => { StopPanicTimer(); Wake(); });
        _panicTimer.Start();
    }
    private void Detach()
    {
        if (_detached) return;
        _detached = true;
        WinterSeason.Changed -= OnSeasonChanged; WinterSeason.Panic -= OnPanic;
        _win.PropertyChanged -= OnWinProp; _win.Opened -= OnOpened; _win.Closed -= OnClosed;
        _win.PointerMoved -= OnPtrMove; _win.PointerExited -= OnPtrExit; _root.LayoutUpdated -= OnRootLayout;
        _win.RemoveHandler(InputElement.PointerPressedEvent, OnPtrPress);
        StopPanicTimer(); StopAndClear(); ClearDress(dispose: true); IsVisible = false; _root.Children.Remove(this);
        lock (_gate) { _off?.Dispose(); _off = null; _gpuDot?.Dispose(); _gpuDot = null; _gpuPaint.Dispose(); _cp.Dispose(); _ct.Dispose(); _cf.Dispose(); _cl.Dispose(); _ci.Dispose(); }
    }
    internal void Tick(float? fixedDt = null)
    {
        if (_detached) { StopAndClear(); return; }
        double now = Clock(); float dt = fixedDt ?? (float)Math.Clamp(now - _last, 0, 0.1); _last = now;
        // WPF WinterLayer.cs:194,266: hidden or minimised only stops the clocks; the air, the knock juice and the ledges stay
        // as they were, frozen, for the next show (it used to empty the air here)
        if (!Showing) { StopClocks(); IsVisible = false; InvalidateVisual(); return; }
        bool visible = now >= _panicUntil, active = visible && WinterSeason.IsOn, quiet = Quiet;
        bool falling = _falling = active && WinterSeason.SnowfallOn && _kind != WinterWindowKind.Card;
        if (OperatingSystem.IsLinux())
        {
            var auto = falling && CoreSettings.Current.AutoPerformanceMode;
            if (_pacing.Step(now, auto, auto && global::ConditioningControlPanel.Avalonia.Controls.Fx.TopLevelFrameSource.For(_win).IsCalmIdle))
            {
                _timer.Interval = TimeSpan.FromSeconds(1d / _pacing.Rate);
                Log.Information("[Winter] {Kind} snow pacing {Rate} Hz, density scale {Density}", _kind, _pacing.Rate, _pacing.Scale);
            }
        }
        float w = (float)(Bounds.Width > 0 ? Bounds.Width : _win.Bounds.Width), h = (float)(Bounds.Height > 0 ? Bounds.Height : _win.Bounds.Height);
        // WPF WinterLayer.cs:128-139,344-348: held by panic, nothing is up and the clocks stop; the ledges keep what built up
        if (!visible) { _snapIn = false; if (WinterSeason.IsOn) { StopClocks(); ClearFall(); ClearJuice(); } else { StopAndClear(); _capsA = 0; } IsVisible = false; InvalidateVisual(); return; }
        bool snap = _snapIn && active;
        bool dressing = StepDress(now, dt, visible, active, falling, snap, quiet);
        if (active && w > 0 && h > 0) StepLedges(now, snap, quiet);
        // WPF WinterLayer.cs:308,314,320: the caps fade together over 0.6 s (season on or off, panic over), snap in on show, jump when stood down
        float capsT = active ? 1f : 0f; _capsA = snap || quiet ? capsT : Ease(_capsA, capsT, dt, GentleVisuals.Fade(0.6));
        // WPF SnowScene.Step (:177-205), every showing tick, the season going off included: the per-edge fades and the caps
        // building up, the pointer followed once a frame, the edges bucketed for landing flakes and chunks, the pointer
        // ploughing the cap under it (caps over half shown), then the juice and the melts. Stood down (SnowScene.Still,
        // WinterLayer.cs:327-329) nothing stays in the air, no cap wobbles and the pointer never ploughs.
        if (w > 0 && h > 0) StepLedgeFades(dt, quiet);
        if (quiet) ClearJuice();
        else if (w > 0 && h > 0)
            lock (_gate)
            {
                _fall.Wind.Pointer(_mouseIn, _mx, _my, dt, now);
                _knock.Bucket(_ledges, w); if (_capsA > 0.5f) _knock.Plow(_ledges, _fall.Wind, dt, calm: !falling, now); _knock.Step(_fall.Wind, now, dt, h);
                _knock.StepMelts(dt);
            }
        if (!falling)
        {
            // WPF SnowScene.cs:193-201: the snowfall fades out over 1.4 s without spawning, then the air is emptied; a stand-down (WPF WinterLayer.cs:271,329 Still) clears at once
            _snapIn = false; bool fading = false, ledgeAnim = false;
            lock (_gate)
            {
                if (!quiet && _fallA > 0 && _fall.Count > 0 && w > 0 && h > 0)
                {
                    _fallA = Math.Max(0f, _fallA - dt / 1.4f);
                    // WPF SnowScene.cs:200: a fading flake still lands while the caps show
                    if (fading = _fallA > 0) { _w = w; _h = h; _fall.Step(now, dt, w, h, spawn: false, start: false, _mouseIn, _mx, _my, active && _capsA > 0.5f ? _land : null); }
                }
                // WPF SnowScene.Busy: knocked snow in the air, a furrow just ploughed, a flake still melting in or a cap still wobbling keeps the fast clock
                ledgeAnim = _knock.Airborne || _knock.CapsBusy(now);
                foreach (var l in _ledges) if ((l.Alpha > 0 && l.Alpha < 1) || l.CapOld != null || now - l.WobbleAt < 1.2) { ledgeAnim = true; break; }
            }
            // WPF WinterLayer.cs:344-347: season off parks once the caps, dressing and snowfall have faded out and nothing is
            // left in the air (SnowScene.Busy: knocked snow still falling keeps the layer stepping)
            if (!active && !fading && !dressing && !ledgeAnim && _capsA <= 0 && _aLights <= 0 && _aFrost <= 0) { StopAndClear(); IsVisible = false; InvalidateVisual(); return; }
            IsVisible = true; if (!fading) ClearFall();
            // WPF WinterLayer.cs:331,352-353: the 33 ms clock while anything moves (cap/dressing/ledge fade, cap swap, frost refreeze, settling), else the idle clock
            if (fading || dressing || (!quiet && (_capsA != capsT || ledgeAnim || (active && now < _settleUntil)))) { _idle.Stop(); _timer.Start(); }
            else { _timer.Stop(); var every = TimeSpan.FromMilliseconds(quiet ? 1000 : 250); if (_idle.Interval != every) _idle.Interval = every; if (!_idle.IsEnabled) _idle.Start(); }
            InvalidateVisual(); return;
        }
        IsVisible = true;
        if (w <= 0 || h <= 0) { _idle.Stop(); _timer.Start(); return; }
        lock (_gate)
        {
            _w = w; _h = h; _fall.Density = (CoreSettings.Current.WinterHeavySnow ? SnowFall.Heavy : 1f) * _pacing.Scale;
            _fallA = _snapIn ? 1f : Math.Min(1f, _fallA + dt / 1.6f); _snapIn = false;
            // WPF SnowScene.cs:200: landing flakes build the caps up once the caps are over half shown
            _fall.Step(now, dt, w, h, spawn: true, start: !_seeded, _mouseIn, _mx, _my, _capsA > 0.5f ? _land : null); _seeded = true;
        }
        _idle.Stop(); _timer.Start(); InvalidateVisual();
    }
    private static float Ease(float cur, float target, float dt, double secs) { float d = (float)(dt / Math.Max(0.01, secs)); return target > cur ? Math.Min(target, cur + d) : Math.Max(target, cur - d); }
    private void StepLedges(double now, bool snap, bool quiet)
    {
        // WPF WinterLayer.cs:283-284: a show walks at once; otherwise a few queued silhouettes are measured this tick
        if (snap) _lastWalk = -10;
        MeasureSome(snap ? 0 : 6, now);
        // WPF WinterLayer.cs:286-293: the slow walk every 1.2 s (4 s stood down); a settling window or a switched page ten times a
        // second; a layout hint within LayoutWalkEvery, never stood down. A retry is only acted on inside a walk (WPF :416-422)
        // and never schedules one, so a retry left for an element that has gone cannot keep the layer walking every tick.
        bool settling = !quiet && now < _settleUntil;
        if (now - _lastWalk >= (quiet ? 4.0 : 1.2) || ((_walkSoon || settling) && now - _lastWalk >= 0.1)
            || (!quiet && _layoutSoon && now - _lastWalk >= LayoutWalkEvery)) Discover(now, snap);
        PlaceLedges();
        // WPF WinterLayer.cs:295-303: a page just switched under the layer (an edge left, or one seen before came back): walk again
        // in this same tick, so the new page's snow is in the frame that shows the page
        if (_walkSoon && now - _lastWalk >= 0.1) { Discover(now, false); PlaceLedges(); _walkSoon = false; }
    }

    /// <summary>WPF WinterLayer.UpdateGeometry (:580-600) + SnowScene.Move: follow every edge, flag a page switch, carry the tile's fade.</summary>
    private void PlaceLedges()
    {
        lock (_gate)
        {
            _capsOn = true;
            foreach (var l in _ledges)
            {
                var b = l.Found && l.Key is Control c ? SnowEdges.BoundsIn(c, this) : default; bool ok = SnowEdges.HasArea(b);
                if (l.Key is Control kc)
                {
                    bool vis = kc.IsEffectivelyVisible;
                    if ((l.Found && !ok) || (!l.Found && vis && !l.SeenVisible)) _walkSoon = true;
                    l.SeenVisible = vis;
                    if (l.Found && ok) l.Fade = (float)Math.Clamp(OpacityOf(kc) / 0.6, 0, 1);
                }
                if (!l.Found || !ok) l.Shown = false;
                else { l.Shown = !l.Clip.IsEmpty && b.Top >= l.Clip.Top - 2 && b.Top <= l.Clip.Bottom; l.Place((float)b.Left, (float)b.Right, (float)b.Top, (float)b.Height); }
            }
        }
    }

    /// <summary>WPF SnowScene.Step (:183-190), every showing tick: each edge fades in or out over 0.25 s (a page shown again snaps),
    /// and a shown edge builds up while the caps show at all. Stood down (SnowScene.Still, :477-488) every edge sits at its end state.</summary>
    private void StepLedgeFades(float dt, bool quiet)
    {
        lock (_gate)
            foreach (var l in _ledges)
            {
                float t = l.Shown && !l.Occluded ? 1f : 0f;
                if (quiet) { l.Alpha = t; l.SnapNext = false; l.DisposeOld(); }
                else { if (l.SnapNext && t > 0) { l.Alpha = 1f; l.SnapNext = false; } float d = dt > 0 ? dt / 0.25f : 1f; l.Alpha = t > l.Alpha ? Math.Min(t, l.Alpha + d) : Math.Max(t, l.Alpha - d); }
                if (_capsA > 0 && l.Shown && dt > 0) { l.Relax(); l.Grow(dt); }
            }
    }

    /// <summary>WPF WinterLayer.MeasureSome (:539-551): measure a few queued silhouettes this tick and hand them to their edges.</summary>
    private void MeasureSome(int n, double now)
    {
        while (n-- > 0 && _queue.Count > 0)
        {
            var c = _queue[^1];
            _queue.RemoveAt(_queue.Count - 1);
            _queued.Remove(c);
            if (!c.IsEffectivelyVisible) continue;
            MeasureInto(c, now);
            lock (_gate)
                if (_byKey.TryGetValue(c, out var l) && _ground.TryGetValue(c, out var g) && !ReferenceEquals(g.G, l.GroundSrc))
                    l.SetGround(g.G, (float)c.Bounds.Height);
            InvalidateVisual();
        }
    }
    internal int QueuedMeasures => _queue.Count;

    private void Discover(double now, bool snap)
    {
        _walkSoon = false; _layoutSoon = false; WalkCount++; long t0 = Stopwatch.GetTimestamp(); double budget = (snap ? 80 : 30) * BudgetScale; bool unsettled = false; SnowEdges.Find(_root, this, _found);
        foreach (var f in _found)
        {
            var c = f.Element; bool have = _ground.TryGetValue(c, out var gr), due = have && _retry.TryGetValue(c, out var rt) && rt.Tries < MaxTries && now >= rt.At;
            if (!have || due || Math.Abs(gr.W - c.Bounds.Width) > 1.5 || Math.Abs(gr.H - c.Bounds.Height) > 1.5)
            {
                if (Stopwatch.GetElapsedTime(t0).TotalMilliseconds < budget) MeasureInto(c, now);
                else if (!have) { _walkSoon = true; unsettled = true; } // not yet: no cap on a guessed line
                else if (_queued.Add(c)) _queue.Add(c);               // WPF :421: measured a few a tick by MeasureSome
                if (_retry.ContainsKey(c)) unsettled = true;
            }
        }
        lock (_gate)
        {
            int before = _ledges.Count, wasFound = 0, nowFound = 0; foreach (var l in _ledges) { if (l.Found) wasFound++; l.Found = false; }
            foreach (var f in _found) if (_ground.TryGetValue(f.Element, out var g)) Saw(f.Element, f.Bounds, f.Clip, SnowEdges.IsCovered(_root, f.Element, f.Bounds), now, g.G, (float)f.Element.Bounds.Height, StableId(f.Element));
            if (_ground.Count > 400) { _ground.Clear(); _retry.Clear(); }
            for (int i = _ledges.Count - 1; i >= 0; i--) { var l = _ledges[i]; if (now - l.LastSeen <= 30) { if (l.Found) nowFound++; continue; } if (l.StableId != null) { if (_mem.Count > 800) _mem.Clear(); _mem[l.StableId] = l.Snapshot(); } if (l.Key != null) _byKey.Remove(l.Key); _knock.Forget(l); l.DisposeCap(); _ledges.RemoveAt(i); }
            // WPF WinterLayer.cs:443-446: the page is still changing, or nothing is there yet within 8 s of the window showing: keep walking fast
            if (unsettled || nowFound != wasFound || _ledges.Count != before) _settleUntil = Math.Max(_settleUntil, now + 1.5);
            else if (nowFound == 0 && now - _showAt < 8) _settleUntil = Math.Max(_settleUntil, now + 0.5);
        }
        _lastWalk = now;
    }
    private void MeasureInto(Control c, double now) { bool fading = OpacityOf(c) < 0.95; float[]? g = SnowSilhouette.Measure(c); int tries = _retry.TryGetValue(c, out var rt) ? rt.Tries + 1 : 1; if (g == null || (fading && tries <= 2)) { g ??= FlatGround(c.Bounds.Width); _retry[c] = (tries, now + Math.Min(5, 0.4 * tries)); } else _retry.Remove(c); if (_ground.TryGetValue(c, out var had) && Same(had.G, g)) g = had.G; _ground[c] = (c.Bounds.Width, c.Bounds.Height, g); }
    private static bool Same(float[] a, float[] b) { if (a.Length != b.Length) return false; for (int i = 0; i < a.Length; i++) { bool na = float.IsNaN(a[i]), nb = float.IsNaN(b[i]); if (na != nb || (!na && Math.Abs(a[i] - b[i]) > 0.6f)) return false; } return true; }
    private static float[] FlatGround(double w) { int cols = Math.Max(1, (int)Math.Ceiling(w)), inset = Math.Min(4, cols / 4); var g = new float[cols]; for (int i = 0; i < cols; i++) g[i] = i < inset || i >= cols - inset ? float.NaN : 0f; return g; }
    private double OpacityOf(Control c) { double o = 1; Visual? n = c; for (int d = 0; n != null && d < 60 && !ReferenceEquals(n, _root); d++, n = n.GetVisualParent()) { o *= n.Opacity; if (o < 0.02) return 0; } return o; }
    private string StableId(Control c) { if (_ids.TryGetValue(c, out var id)) return id; var sb = new StringBuilder(); Visual? n = c; int named = 0, depth = 0; while (n != null && named < 3 && depth++ < 40) { var p = n.GetVisualParent(); string seg = n is Control f && !string.IsNullOrEmpty(f.Name) ? f.Name : n.GetType().Name; if (n is Control f2 && !string.IsNullOrEmpty(f2.Name)) named++; else if (p != null) { int i = 0; foreach (var ch in p.GetVisualChildren()) { if (ReferenceEquals(ch, n)) { seg += "#" + i; break; } i++; } } sb.Insert(0, "/" + seg); n = p; } id = (_kind == WinterWindowKind.Panel ? "panel" : _kind == WinterWindowKind.Card ? "card" : "launcher") + sb; if (_ids.Count > 600) _ids.Clear(); return _ids[c] = id; }
    // WPF SnowScene.StableHash (:504-507): an edge's shape seed from its stable identity, so the same edge has the same snow on both heads
    internal static int StableHash(string s) { unchecked { int h = 17; foreach (char c in s) h = h * 31 + c; return h & 0x7FFFFFFF; } }
    private void Saw(object key, Rect b, Rect clip, bool occ, double now, float[]? ground, float elemH, string? sid) { if (!_byKey.TryGetValue(key, out var l)) { int seed = sid != null ? StableHash(sid) : _nextSeed++ * 7919 + (int)(b.Left * 3 + b.Top); l = SnowLedge.Create((float)b.Left, (float)b.Right, (float)b.Top, (float)b.Height, seed, key is Control edge ? (float)SnowEdges.GetRoom(edge) : 0); l.Key = key; l.StableId = sid; if (sid != null && _mem.TryGetValue(sid, out var snap)) l.Restore(snap); l.Alpha = occ ? 0 : 1; _byKey[key] = l; _ledges.Add(l); } else if (now - l.LastSeen > 1.8) l.SnapNext = true; if (ground != null && !ReferenceEquals(ground, l.GroundSrc)) l.SetGround(ground, elemH > 0 ? elemH : (float)b.Height); l.Found = true; l.LastSeen = now; l.Occluded = occ; l.Clip = SnowEdges.HasArea(clip) ? new SKRect((float)clip.Left, (float)clip.Top, (float)clip.Right, (float)clip.Bottom) : SKRect.Empty; }
    public override void Render(DrawingContext context) => context.Custom(new Op(this, new Rect(Bounds.Size)));
    private static byte A(float a) => (byte)(Math.Clamp(a, 0, 1) * 255);
    internal void Draw(SKSurface? surface, SKCanvas cv, bool gpuLease = false)
    {
        lock (_gate)
        {
            if (_detached) return;
            bool hasFrost = _aFrost > 0 && _w > 0, hasLights = _aLights > 0 && _w > 0;
            bool hasCaps = _capsOn && _capsA > 0 && _ledges.Count > 0, hasFall = _fallA > 0 && _fall.Count > 0, hasJuice = _capsA > 0 && (_knock.Airborne || _knock.Melts > 0);
            if (!hasFrost && !hasCaps && !hasLights && !hasJuice && !hasFall) return;
            // WPF WinterLayer.Paint.cs:331-353: frost, the far dust behind the decorations, the settled caps, the light
            // strings, then everything in front (the near snow and the knock and plough juice)
            if (hasFrost) DrawFrost(cv);
            if (hasFall) DrawFall(surface, cv, gpuLease, front: false);
            if (hasCaps) PaintCaps(cv, _last);
            if (hasLights) DrawLights(cv);
            if (hasFall || hasJuice) DrawFall(surface, cv, gpuLease, front: true); // the juice lingers after the snowfall stops (WPF PaintFront runs regardless)
        }
    }

    /// <summary>One pass of the falling snow (<paramref name="front"/> false: WPF SnowScene.PaintBack, the far dust;
    /// true: PaintFront, the near snow and the juice), through the cheapest path the canvas allows.</summary>
    private void DrawFall(SKSurface? surface, SKCanvas cv, bool gpuLease, bool front)
    {
        // GPU-backed lease: draw flakes directly onto GPU cv via DrawAtlas (avoids clearing/uploading an 11 MiB CPU surface every frame).
        if (gpuLease || surface?.Context != null) { DrawFlakesGpuLocked(cv, front); return; }
        var m = cv.TotalMatrix;
        // PeekPixels only works on a raster surface; a null/translated CPU surface gets the fine snow through the reusable CPU surface.
        if (surface != null && surface.Context == null && m.TransX == 0 && m.TransY == 0 && _splat.Begin(surface, cv)) { DrawFlakes(cv, splat: true, front); return; }
        float s = float.IsFinite(m.ScaleX) && m.ScaleX > 0 ? m.ScaleX : 1f;
        int pw = (int)MathF.Ceiling(_w * s), ph = (int)MathF.Ceiling(_h * s);
        if (pw <= 0 || ph <= 0) { DrawFlakes(cv, splat: false, front); return; }
        if (_off == null || pw != _offW || ph != _offH) { _off?.Dispose(); _off = SKSurface.Create(new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Premul)); (_offW, _offH) = (pw, ph); }
        if (_off == null) { DrawFlakes(cv, splat: false, front); return; }
        var oc = _off.Canvas; oc.ResetMatrix(); oc.Clear(SKColors.Transparent); oc.Scale(s);
        DrawFlakes(oc, _splat.Begin(_off, oc), front);
        cv.Save(); cv.Scale(1f / s); cv.DrawSurface(_off, 0, 0); cv.Restore();
    }
    private void PaintCaps(SKCanvas cv, double now) { float ppd = Math.Max(0.05f, cv.TotalMatrix.ScaleX); int budget = 2; foreach (var l in _ledges) { if (l.Alpha <= 0) continue; bool stale = (l.CapVersion >= 0 && Math.Abs(l.CapPpd - ppd) > 0.001f) || Math.Abs(l.Width - l.CapWidth) > Math.Max(3f, l.CapWidth * 0.06f); if (stale || (l.CapVersion != l.Version && (l.Urgent || (budget > 0 && now - l.CapAt > 0.2)))) { if (!stale && !l.Urgent) budget--; RenderCap(l, ppd, now); } float a = l.Alpha * l.Fade * _capsA; if (l.Cap == null) { l.DisposeOld(); continue; } /* WPF SnowScene.DrawCap (:588-602): a cross-fade runs out its 0.35 s even while the cap draws at nothing */ float t = 1; if (l.CapOld != null) { t = (float)Math.Clamp((now - l.CapSwapAt) / 0.35, 0, 1); if (t >= 1) l.DisposeOld(); else BlitCap(cv, l, l.CapOld, l.CapOldTop, l.CapOldH, l.CapOldLeft, a * (1 - t * t * t)); } BlitCap(cv, l, l.Cap, l.CapTop, l.CapH, l.CapLeft, a * t); }
        // WPF SnowScene.PaintCaps: glints only while snow falls (calm = no snowfall, which also covers Gentle visuals and the stand-down)
        if (!_falling) return; _batch.Begin(cv); _glintsDrawn += SnowKnock.PaintGlints(_batch, _ledges, _capsA, now); _batch.Flush(); }
    private void BlitCap(SKCanvas cv, SnowLedge l, SKImage img, float capTop, float h, float capLeft, float a) { if (a <= 0) return; cv.Save(); float top = l.Y + capTop; if (!l.Clip.IsEmpty && l.Clip.Width < 1e5) cv.ClipRect(new SKRect(l.Clip.Left, top - 2, l.Clip.Right, top + h + 2)); float wob = SnowKnock.WobbleScale(l, _last); if (wob != 1f) { cv.Translate(0, l.Y); cv.Scale(1, wob); cv.Translate(0, -l.Y); } _ci.Color = SKColors.White.WithAlpha(A(a)); cv.DrawImage(img, new SKRect(l.X0 + capLeft, top, l.X1 - capLeft, top + h), _ci); cv.Restore(); }
    private void RenderCap(SnowLedge l, float ppd, double now)
    {
        l.Urgent = false; l.CapVersion = l.Version; l.CapPpd = ppd; l.CapWidth = l.Width; l.CapAt = now; const float pad = 13, bare = 0.5f; var h = l.H; int n = l.N; if (n < 2) return;
        var gp = new float[n]; float minG = float.MaxValue, maxG = float.MinValue, lastG = float.NaN;
        for (int i = 0; i < n; i++) { gp[i] = l.G(i); if (!float.IsNaN(gp[i])) lastG = gp[i]; else gp[i] = lastG; }
        lastG = float.NaN; for (int i = n - 1; i >= 0; i--) { if (!float.IsNaN(gp[i])) lastG = gp[i]; else gp[i] = float.IsNaN(lastG) ? 0 : lastG; minG = Math.Min(minG, gp[i]); maxG = Math.Max(maxG, gp[i]); }
        float wDip = l.Width + 2 * pad, topOff = minG - (l.MaxH + 6), hDip = maxG + 16 - topOff, mean = l.Mean(); int pw = Math.Max(1, (int)Math.Ceiling(wDip * ppd)), ph = Math.Max(1, (int)Math.Ceiling(hDip * ppd));
        // The outgoing picture keeps its own band while it fades (SnowLedge.CapOld*, "under its own band"). WPF SnowScene.RenderCap
        // (:646-654) sets the new band before the swap, so its old cap is stretched over the new band: a WPF defect, not ported.
        if (l.SwapPending && l.Cap != null) { l.DisposeOld(); l.CapOld = l.Cap; l.CapOldTop = l.CapTop; l.CapOldH = l.CapH; l.CapOldLeft = l.CapLeft; l.CapSwapAt = now; l.Cap = null; }
        l.CapLeft = -pad; l.CapTop = topOff; l.CapH = hDip; l.SwapPending = false; l.Cap?.Dispose(); l.Cap = null; if (mean < 0.05f || pw > 8192) return;
        using var surf = SKSurface.Create(new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Premul)); if (surf == null) return;
        var cv = surf.Canvas; cv.Clear(SKColors.Transparent); cv.Scale(pw / wDip, ph / hDip); cv.Translate(pad, -topOff); float W = l.Width, cw = l.CellW;
        float Hd(int i) => h[i] * (0.55f + 0.45f * MathF.Sin(Math.Min(1f, Math.Min(i / 5f, (n - 1 - i) / 5f)) * MathF.PI / 2));
        float Yc(int i) => gp[i] + 1.6f + (-Hd(i) - 2.2f) * Math.Clamp((h[i] - 0.15f) / 0.75f, 0, 1);
        float h0 = Hd(0), hn = Hd(n - 1), y0 = Yc(0), yn = Yc(n - 1), ovL = h[0] < bare || l.Hold(0) < 0.6f ? 0 : Math.Min(8f, 1.5f + h[Math.Min(2, n - 1)] * 0.35f), ovR = h[n - 1] < bare || l.Hold(n - 1) < 0.6f ? 0 : Math.Min(8f, 1.5f + h[Math.Max(0, n - 3)] * 0.35f);
        if (l.Family == SnowLedge.Cornice) { if (l.Side < 0 && ovL > 0) ovL = Math.Min(18f, 4f + h[Math.Min(2, n - 1)] * 0.7f); if (l.Side > 0 && ovR > 0) ovR = Math.Min(18f, 4f + h[Math.Max(0, n - 3)] * 0.7f); }
        _cp.Rewind(); _ct.Rewind(); bool run = false;
        if (ovL > 0) { _cp.MoveTo(-ovL * 0.45f, gp[0] + 2.5f + ovL * 0.55f); _cp.QuadTo(-ovL * 1.15f, gp[0] - h0 * 0.35f, 0, y0); _ct.MoveTo(-ovL * 0.8f, gp[0] - h0 * 0.3f); _ct.QuadTo(-ovL * 0.5f, gp[0] - h0 - 0.4f, 0, y0); run = true; } else { _cp.MoveTo(0, gp[0] + 1.6f); _cp.LineTo(0, y0); if (h[0] >= bare) { _ct.MoveTo(0, y0); run = true; } }
        for (int i = 1; i < n; i++) { float xa = (i - 1) * cw, xb = i * cw, ya = Yc(i - 1), yb = Yc(i), mx = (xa + xb) / 2, my = (ya + yb) / 2; _cp.QuadTo(xa, ya, mx, my); if (h[i - 1] >= bare && h[i] >= bare) { if (!run) { _ct.MoveTo(xa, ya); run = true; } _ct.QuadTo(xa, ya, mx, my); } else run = false; }
        _cp.LineTo(W, yn); if (run) _ct.LineTo(W, yn);
        if (ovR > 0) { _cp.QuadTo(W + ovR * 1.15f, gp[n - 1] - hn * 0.35f, W + ovR * 0.45f, gp[n - 1] + 2.5f + ovR * 0.55f); if (run) _ct.QuadTo(W + ovR * 0.5f, gp[n - 1] - hn - 0.4f, W + ovR * 0.8f, gp[n - 1] - hn * 0.3f); } else _cp.LineTo(W, gp[n - 1] + 1.6f);
        int di = 0; var drips = l.Drips; for (int i = n - 1; i >= 0; i--) { float x = i * cw; while (di < drips.Length && drips[di].Frac * W >= x) { var d = drips[di++]; float dx = d.Frac * W; int dc = Math.Clamp((int)MathF.Round(dx / Math.Max(0.01f, cw)), 0, n - 1); if (mean <= 1.2f || h[dc] < 1f || l.Hold(dc) < 0.5f) continue; float gy = gp[dc] + 1.6f; _cp.LineTo(dx + d.W, gy); _cp.QuadTo(dx, gy + d.L * 2, dx - d.W, gy); } _cp.LineTo(x, gp[i] + 1.6f); }
        _cp.Close(); int fSnow = 0, lSnow = n - 1; while (fSnow < n - 1 && h[fSnow] < 0.15f) fSnow++; while (lSnow > 0 && h[lSnow] < 0.15f) lSnow--;
        cv.ClipRect(new SKRect(fSnow * cw - (fSnow == 0 ? ovL * 1.3f + 2 : cw), minG - l.MaxH - 6, lSnow * cw + (lSnow == n - 1 ? ovR * 1.3f + 2 : cw), maxG + 16));
        using (var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 1.6f)) { _cf.Shader = null; _cf.MaskFilter = blur; _cf.Color = new SKColor(12, 6, 30, A(0.4f * Math.Min(1f, mean / 4f) + 0.1f)); cv.Save(); cv.Translate(0.6f, 2.2f); cv.DrawPath(_cp, _cf); cv.Restore(); _cf.MaskFilter = null; }
        float peak = 1; for (int i = 0; i < n; i++) peak = Math.Max(peak, Hd(i));
        using (var sh = SKShader.CreateLinearGradient(new SKPoint(0, minG - peak - 1), new SKPoint(0, maxG + 6), new[] { new SKColor(255, 255, 255), new SKColor(240, 245, 255), new SKColor(204, 217, 243), new SKColor(156, 175, 222) }, new[] { 0f, 0.45f, 0.8f, 1f }, SKShaderTileMode.Clamp)) { _cf.Shader = sh; _cf.Color = SKColors.White; cv.DrawPath(_cp, _cf); _cf.Shader = null; }
        // WPF SnowScene.RenderCap: packed-snow texture, faint cool pits and bright grains, the same pattern every render (ledge seed),
        // then a cool shade low on the cap so it reads round. Drawn once into the cached cap picture, never per frame.
        cv.Save(); cv.ClipPath(_cp, SKClipOperation.Intersect, true);
        float maxH = l.MaxH; var tr = new Random(l.Drips.Length * 977 + n * 13 + (int)maxH); int grains = (int)(W * maxH / 9f);
        for (int g = 0; g < grains; g++)
        {
            float x = (float)tr.NextDouble() * W, yy = gp[Math.Clamp((int)(x / Math.Max(0.01f, cw)), 0, n - 1)] - (float)tr.NextDouble() * maxH;
            bool pit = tr.NextDouble() < 0.55;
            _cf.Color = pit ? new SKColor(190, 206, 240, 46) : new SKColor(255, 255, 255, 120);
            cv.DrawCircle(x, yy, 0.35f + (float)tr.NextDouble() * (pit ? 1.1f : 0.6f), _cf);
        }
        using (var sh = SKShader.CreateLinearGradient(new SKPoint(0, minG - Math.Min(8f, peak * 0.45f)), new SKPoint(0, maxG + 4), new[] { new SKColor(150, 170, 222, 0), new SKColor(132, 154, 212, 105) }, null, SKShaderTileMode.Clamp))
        { _cf.Shader = sh; cv.DrawRect(-ovL * 1.2f - 1, minG - peak, W + (ovL + ovR) * 1.2f + 2, peak + maxG - minG + 16, _cf); _cf.Shader = null; }
        cv.Restore();
        _cl.Color = new SKColor(255, 255, 255, 235); _cl.StrokeWidth = 1.1f; cv.DrawPath(_ct, _cl); _cl.Color = new SKColor(255, 255, 255, 70); _cl.StrokeWidth = 3.2f; cv.DrawPath(_ct, _cl);
        cv.Flush(); l.Cap = surf.Snapshot();
    }
    /// <summary>WPF SnowScene.PaintBack (:536-548, <paramref name="front"/> false: the far dust) or PaintFront (:813-881,
    /// true: the fine near flakes and the lingering dust into the pixels, then the sprite flakes and their sparkles, the
    /// melts, the chunks, the puffs and the bokeh). Without a splat the dots go as small flake sprites.</summary>
    private void DrawFlakes(SKCanvas cv, bool splat, bool front)
    {
        var fl = _fall.Flakes; int n = _fall.Count;
        if (splat)
        {
            if (!front) { for (int i = 0; i < n; i++) { ref var f = ref fl[i]; if (f.Band == 0) _splat.Dot(f.X, f.Y, f.Size, f.A * _fallA, DustTint.Red, DustTint.Green, DustTint.Blue); } }
            else
            {
                for (int i = 0; i < n; i++) { ref var f = ref fl[i]; if (f.Band == 1 && f.Sprite == SnowSprites.Flake) _splat.Dot(f.X, f.Y, f.Size, f.A * (0.85f + 0.15f * MathF.Abs(MathF.Cos(f.Rot * 0.5f))) * _fallA, PlaneTint.Red, PlaneTint.Green, PlaneTint.Blue); }
                if (_capsA > 0) _knock.PaintMotes(_splat, _capsA, PlaneTint);
            }
            _splat.End();
        }
        _batch.Begin(cv);
        if (!front) { if (!splat) for (int i = 0; i < n; i++) { ref var f = ref fl[i]; if (f.Band == 0) _batch.Add(SnowSprites.Flake, f.X, f.Y, f.Size, 0, DustTint.WithAlpha(A(f.A * _fallA))); } }
        else DrawFrontSprites(fineDrawn: splat, motesDrawn: splat);
        _batch.Flush();
    }

    /// <summary>WPF SnowScene.PaintFront's sprite half into the open <see cref="_batch"/>: the band-1 flakes (the fine
    /// ones too when nothing was splatted) and their sparkles, the melts, the chunks, the puffs, then the bokeh.</summary>
    private void DrawFrontSprites(bool fineDrawn, bool motesDrawn)
    {
        var fl = _fall.Flakes; int n = _fall.Count;
        bool fall = _fallA > 0;
        if (!motesDrawn && _capsA > 0) _knock.PaintMotes(_batch, _capsA, PlaneTint);
        if (fall)
            for (int i = 0; i < n; i++)
            {
                ref var f = ref fl[i];
                if (f.Band != 1) continue;
                float face = 0.78f + 0.22f * MathF.Abs(MathF.Cos(f.Rot * 0.8f));
                if (f.Sprite != SnowSprites.Flake || !fineDrawn) _batch.Add(f.Sprite, f.X, f.Y, f.Size * (f.Sprite == SnowSprites.Flake ? 1f : 1.35f), f.Rot, PlaneTint.WithAlpha(A(f.A * face * _fallA)));
                if (f.Spark > 0) { float k = MathF.Sin(f.Spark / 0.5f * MathF.PI); _batch.Add(SnowSprites.Sparkle, f.X, f.Y, f.Size * (2.2f + 1.6f * k), 0.3f, SKColors.White.WithAlpha(A(k * 0.9f * _fallA))); }
            }
        if (_capsA > 0) { _knock.PaintMelts(_batch, _capsA, PlaneTint); _knock.PaintPieces(_batch, _capsA); }
        if (fall)
            for (int i = 0; i < n; i++) { ref var f = ref fl[i]; if (f.Band == 2) _batch.Add(SnowSprites.Bokeh, f.X, f.Y, f.Size, 0, SKColors.White.WithAlpha(A(f.A * _fallA))); }
    }

    /// <summary>The splat's own kernel baked twice side by side (WPF SnowSplat.Dot, the only way WPF draws a fine dot): the
    /// left cell is (1 - r^2)^2 across its radius, the right one the same kernel scaled by 4/3 and clipped at full, which is
    /// what the splat's per-pixel cap (a &lt;= alpha) makes of a dot 1.8 device px or wider.</summary>
    private static SKImage? BakeGpuDot()
    {
        var info = new SKImageInfo(GpuDotSize * 2, GpuDotSize, SKColorType.Bgra8888, SKAlphaType.Premul);
        var px = new byte[info.BytesSize];
        float c = GpuDotSize * 0.5f;
        for (int y = 0; y < GpuDotSize; y++)
            for (int x = 0; x < GpuDotSize; x++)
            {
                float dx = (x + 0.5f - c) / c, dy = (y + 0.5f - c) / c, q = 1 - (dx * dx + dy * dy), w = q > 0 ? q * q : 0;
                byte soft = A(w), hard = A(Math.Min(1f, w * 4f / 3f));
                int i = y * info.RowBytes + x * 4, j = i + GpuDotSize * 4;
                px[i] = px[i + 1] = px[i + 2] = px[i + 3] = soft;                                   // premultiplied white
                px[j] = px[j + 1] = px[j + 2] = px[j + 3] = hard;
            }
        using var data = SKData.CreateCopy(px);
        return SKImage.FromPixels(info, data, info.RowBytes);
    }

    private static readonly SKRect GpuDotHardRect = SKRect.Create(GpuDotSize, 0, GpuDotSize, GpuDotSize);

    /// <summary>WPF SnowSplat.Dot (:38-86) as one atlas sprite: the kernel radius R = max(1.35, 0.75 d) device px and the same
    /// total light, alpha times max(0.35, pi d^2 / 4); the kernel's peak is that light over its area (pi R^2 / 3), capped at
    /// alpha. Returns the sprite cell, its device diameter and its alpha.</summary>
    internal static (SKRect Cell, float DiamPx, float Alpha) GpuDotFor(float diamDip, float alpha, float ppd)
    {
        float d = Math.Max(0.6f, diamDip * ppd), r = Math.Max(1.35f, d * 0.75f);
        float peak = Math.Max(0.35f, MathF.PI * d * d * 0.25f) * 3f / (MathF.PI * r * r);
        return peak < 1f ? (GpuDotRect, 2 * r, alpha * peak) : (GpuDotHardRect, 2 * r, alpha);
    }

    /// <summary>Direct GPU flake render path (SKCanvas.DrawAtlas with pre-baked radial dot + SnowSprites atlas). Exposed for tests.</summary>
    internal void DrawFlakesGpu(SKCanvas cv)
    {
        lock (_gate)
        {
            if (_detached || _fallA <= 0 || _fall.Count == 0) return;
            DrawFlakesGpuLocked(cv, front: false);
            DrawFlakesGpuLocked(cv, front: true);
        }
    }

    private void DrawFlakesGpuLocked(SKCanvas cv, bool front)
    {
        var fl = _fall.Flakes;
        int n = _fall.Count;
        _gpuDot ??= BakeGpuDot();
        if (_gpuDot != null)
        {
            if (_gpuTex == null)
            {
                _gpuTex = new SKRect[SpriteBatch.Size];
                _gpuXf = new SKRotationScaleMatrix[SpriteBatch.Size];
                _gpuCol = new SKColor[SpriteBatch.Size];
            }
            var xf = _gpuXf!;
            var col = _gpuCol!;
            var tex = _gpuTex!;
            float rawScale = cv.TotalMatrix.ScaleX;
            float ppd = float.IsFinite(rawScale) ? Math.Max(0.05f, rawScale) : 1f;
            float half = GpuDotSize * 0.5f;
            int k = 0;

            void FlushDots()
            {
                if (k == 0) return;
                for (int i = k; i < SpriteBatch.Size; i++) { tex[i] = GpuDotRect; xf[i] = default; col[i] = SKColors.Transparent; }
                cv.DrawAtlas(_gpuDot, tex, xf, col, SKBlendMode.Modulate, GpuDotSampling, SKRect.Create(_w, _h), _gpuPaint);
                k = 0;
            }

            void QueueDot(float x, float y, float diamDip, float alpha, SKColor tint)
            {
                if (!(alpha > 0.004f) || !float.IsFinite(alpha) || !(diamDip > 0f) || !float.IsFinite(diamDip) || !float.IsFinite(x) || !float.IsFinite(y)) return;
                // the same footprint and light as the CPU splat (WPF SnowSplat.Dot), never a wider, dimmer stand-in
                var (cell, drawPx, a) = GpuDotFor(diamDip, alpha, ppd);
                byte ab = A(a);
                if (ab == 0) return;
                float scale = (drawPx / GpuDotSize) / ppd;
                tex[k] = cell;
                xf[k] = SKRotationScaleMatrix.Create(scale, 0f, x, y, half, half);
                col[k] = tint.WithAlpha(ab);
                _gpuAtlasDots++;
                if (++k == SpriteBatch.Size) FlushDots();
            }

            for (int i = 0; i < n; i++)
            {
                ref var f = ref fl[i];
                if (!front && f.Band == 0) QueueDot(f.X, f.Y, f.Size, f.A * _fallA, DustTint);
                else if (front && f.Band == 1 && f.Sprite == SnowSprites.Flake)
                    QueueDot(f.X, f.Y, f.Size, f.A * (0.85f + 0.15f * MathF.Abs(MathF.Cos(f.Rot * 0.5f))) * _fallA, PlaneTint);
            }
            FlushDots();
        }

        _batch.Begin(cv);
        if (!front) { if (_gpuDot == null) for (int i = 0; i < n; i++) { ref var f = ref fl[i]; if (f.Band == 0) _batch.Add(SnowSprites.Flake, f.X, f.Y, f.Size, 0, DustTint.WithAlpha(A(f.A * _fallA))); } }
        else DrawFrontSprites(fineDrawn: _gpuDot != null, motesDrawn: false);
        _batch.Flush();
    }

    private sealed class Op(WinterLayer owner, Rect bounds) : ICustomDrawOperation
    {
        public Rect Bounds { get; } = bounds;
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose() { }
        public void Render(ImmediateDrawingContext context) { if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feat) return; using var lease = feat.Lease(); global::ConditioningControlPanel.Avalonia.Platform.GpuSweep.Tick(lease.GrContext); bool gpuLease = lease.GrContext != null || lease.SkSurface?.Context != null; try { owner.Draw(lease.SkSurface, lease.SkCanvas, gpuLease); } catch (Exception ex) { Log.Debug("WinterLayer.Draw: {E}", ex.Message); } }
    }
}
