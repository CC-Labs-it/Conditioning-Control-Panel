using System;
using System.Diagnostics;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Services.Season;
using Serilog;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

public enum WinterWindowKind { Panel, Launcher, Card }

/// <summary>Snowfall overlay host for Avalonia windows (WPF Services/Season/WinterLayer.cs:31-320); frost and lights in WinterLayer.Paint.cs.</summary>
public sealed partial class WinterLayer : Control
{
    private const double PanicCooldownSecs = 20.0;
    private static readonly SKColor DustTint = new(214, 228, 255), PlaneTint = new(250, 252, 255);
    private readonly Window _win; private readonly Panel _root; private readonly WinterWindowKind _kind;
    private readonly object _gate = new(); private readonly Stopwatch _sw = Stopwatch.StartNew(); private readonly SnowFall _fall = new(new Random(), 0);
    private readonly SpriteBatch _batch = new(); private readonly SnowSplat _splat = new();
    private readonly BeatLoop _timer; private DispatcherTimer? _panicTimer; // the fast clock rides the window's shared 30 fps beat (WPF FrameClock 33 ms)
    private double _last, _panicUntil; private int _stopGen;
    private SKSurface? _off; private int _offW, _offH; // CPU surface for the fine-snow splat when the lease surface is GPU-backed, rebuilt only on size change
    private float _w, _h, _fallA, _mx = -999, _my = -999; private bool _seeded, _snapIn, _detached, _mouseIn;
    internal Func<double> Clock { get; set; }
    internal bool TimerRunning => _timer.IsRunning;
    internal int FlakeCount { get { lock (_gate) return _fall.Count; } }
    internal int SplatDots { get { lock (_gate) return _splat.Drawn; } }
    internal float Density { get { lock (_gate) return _fall.Density; } }

    private WinterLayer(Window win, Panel root, WinterWindowKind kind)
    {
        _win = win; _root = root; _kind = kind; Clock = () => _sw.Elapsed.TotalSeconds;
        IsHitTestVisible = false; Focusable = false; ZIndex = 9990; // WPF WinterLayer.cs:186 IsVisible = false;
        Grid.SetRowSpan(this, 99); Grid.SetColumnSpan(this, 99);
        _timer = new BeatLoop(this, t => { if (t > 0) Tick(); }); // Start steps t = 0 inline; the caller's Tick already ran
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
        if (win.IsVisible) layer.Wake(show: true);
        return layer;
    }

    private void OnOpened(object? s, EventArgs e) => Wake(show: true);
    private void OnClosed(object? s, EventArgs e) => Detach();
    private void OnPtrExit(object? s, PointerEventArgs e) { _mouseIn = false; _mx = _my = -999; }
    private void OnWinProp(object? s, AvaloniaPropertyChangedEventArgs e) { if (e.Property == IsVisibleProperty || e.Property == Window.WindowStateProperty) Wake(show: Showing); }
    private void OnPtrMove(object? s, PointerEventArgs e) { if (!IsVisible) return; var p = e.GetPosition(this); _mx = (float)p.X; _my = (float)p.Y; _mouseIn = true; if (_aFrost > 0.5f && !Quiet && WipeFrost(_mx, _my)) { InvalidateVisual(); _timer.Start(); } } // WPF WinterLayer.cs:646-654: no wipe while stood down
    private void OnSeasonChanged() { int g = Volatile.Read(ref _stopGen); if (Dispatcher.UIThread.CheckAccess()) Wake(); else Dispatcher.UIThread.Post(() => { if (Volatile.Read(ref _stopGen) == g) Wake(); }); }
    private void OnPanic() { Interlocked.Increment(ref _stopGen); if (Dispatcher.UIThread.CheckAccess()) PanicClear(); else Dispatcher.UIThread.Post(PanicClear, DispatcherPriority.Send); }
    private bool Showing => !_detached && _win.IsVisible && _win.WindowState != WindowState.Minimized;
    private void StopAndClear() { _timer.Stop(); lock (_gate) { _fall.Clear(); _fallA = 0; _seeded = false; } }
    // WPF WinterLayer.cs:165-168 StandsDown: panel and card dressing holds still while ambient loops are off
    private bool Quiet => _kind != WinterWindowKind.Launcher && !(WinterSeason.AllowAmbientLoopsProvider?.Invoke() ?? true);
    private void StopPanicTimer() { _panicTimer?.Stop(); _panicTimer = null; }
    internal void Wake(bool show = false) { if (_detached) return; double now = Clock(); if (show && now >= _panicUntil) _snapIn = true; _last = now; Tick(0f); }

    private void PanicClear()
    {
        if (_detached) return;
        _panicUntil = Clock() + PanicCooldownSecs; _snapIn = false;
        StopPanicTimer(); StopAndClear(); ClearDress(dispose: false); IsVisible = false; InvalidateVisual();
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
        StopPanicTimer(); StopAndClear(); ClearDress(dispose: true); IsVisible = false; _root.Children.Remove(this);
        lock (_gate) { _off?.Dispose(); _off = null; }
    }
    internal void Tick(float? fixedDt = null)
    {
        if (_detached) { StopAndClear(); return; }
        double now = Clock(); float dt = fixedDt ?? (float)Math.Clamp(now - _last, 0, 0.1); _last = now;
        bool visible = Showing && now >= _panicUntil, active = visible && WinterSeason.IsOn;
        bool falling = active && WinterSeason.SnowfallOn && _kind != WinterWindowKind.Card;
        float w = (float)(Bounds.Width > 0 ? Bounds.Width : _win.Bounds.Width), h = (float)(Bounds.Height > 0 ? Bounds.Height : _win.Bounds.Height);
        bool quiet = Quiet, dressing = StepDress(now, dt, visible, active, falling, _snapIn && active, quiet);
        if (!falling)
        {
            // WPF SnowScene.cs:193-201: the snowfall fades out over 1.4 s without spawning, then the air is emptied; panic, a hidden window and a stand-down (WPF WinterLayer.cs:271,329 Still) clear at once
            _snapIn = false; bool fading = false;
            lock (_gate)
            {
                if (visible && !quiet && _fallA > 0 && _fall.Count > 0 && w > 0 && h > 0)
                {
                    _fallA = Math.Max(0f, _fallA - dt / 1.4f);
                    if (fading = _fallA > 0) { _w = w; _h = h; _fall.Wind.Pointer(_mouseIn, _mx, _my, dt, now); _fall.Step(now, dt, w, h, spawn: false, start: false, _mouseIn, _mx, _my, null); }
                }
            }
            if (fading || dressing) { IsVisible = true; _timer.Start(); InvalidateVisual(); return; }
            IsVisible = active; StopAndClear(); InvalidateVisual(); return;
        }
        IsVisible = true;
        if (w <= 0 || h <= 0) { _timer.Start(); return; }
        lock (_gate)
        {
            _w = w; _h = h; _fall.Density = CoreSettings.Current.WinterHeavySnow ? SnowFall.Heavy : 1f;
            _fallA = _snapIn ? 1f : Math.Min(1f, _fallA + dt / 1.6f); _snapIn = false;
            _fall.Wind.Pointer(_mouseIn, _mx, _my, dt, now);
            _fall.Step(now, dt, w, h, spawn: true, start: !_seeded, _mouseIn, _mx, _my, null); _seeded = true;
        }
        _timer.Start(); InvalidateVisual();
    }
    public override void Render(DrawingContext context) => context.Custom(new Op(this, new Rect(Bounds.Size)));
    private static byte A(float a) => (byte)(Math.Clamp(a, 0, 1) * 255);
    internal void Draw(SKSurface? surface, SKCanvas cv)
    {
        lock (_gate)
        {
            if (_detached) return;
            // WPF Paint.cs:311-337 order is frost, far dust, caps, lights, front snow; here the snow is one pass, so it goes over the lights
            DrawFrost(cv); DrawLights(cv);
            if (_fallA <= 0 || _fall.Count == 0) return;
            var m = cv.TotalMatrix;
            // PeekPixels only works on a raster surface; a GPU lease (ANGLE) gets the fine snow through the reusable CPU surface
            if (surface != null && surface.Context == null && m.TransX == 0 && m.TransY == 0 && _splat.Begin(surface, cv)) { DrawFlakes(cv, splat: true); return; }
            float s = m.ScaleX > 0 ? m.ScaleX : 1f;
            int pw = (int)MathF.Ceiling(_w * s), ph = (int)MathF.Ceiling(_h * s);
            if (pw <= 0 || ph <= 0) { DrawFlakes(cv, splat: false); return; }
            if (_off == null || pw != _offW || ph != _offH) { _off?.Dispose(); _off = SKSurface.Create(new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Premul)); (_offW, _offH) = (pw, ph); }
            if (_off == null) { DrawFlakes(cv, splat: false); return; }
            var oc = _off.Canvas; oc.ResetMatrix(); oc.Clear(SKColors.Transparent); oc.Scale(s);
            DrawFlakes(oc, _splat.Begin(_off, oc));
            cv.Save(); cv.Scale(1f / s); cv.DrawSurface(_off, 0, 0); cv.Restore();
        }
    }
    private void DrawFlakes(SKCanvas cv, bool splat)
    {
        {
            var fl = _fall.Flakes; int n = _fall.Count;
            if (splat)
            {
                for (int i = 0; i < n; i++) { ref var f = ref fl[i]; if (f.Band == 0) _splat.Dot(f.X, f.Y, f.Size, f.A * _fallA, DustTint.Red, DustTint.Green, DustTint.Blue); else if (f.Band == 1 && f.Sprite == SnowSprites.Flake) _splat.Dot(f.X, f.Y, f.Size, f.A * (0.85f + 0.15f * MathF.Abs(MathF.Cos(f.Rot * 0.5f))) * _fallA, PlaneTint.Red, PlaneTint.Green, PlaneTint.Blue); }
                _splat.End();
            }
            _batch.Begin(cv);
            for (int i = 0; i < n; i++)
            {
                ref var f = ref fl[i];
                if (f.Band == 0) { if (!splat) _batch.Add(SnowSprites.Flake, f.X, f.Y, f.Size, 0, DustTint.WithAlpha(A(f.A * _fallA))); }
                else if (f.Band == 1)
                {
                    float face = 0.78f + 0.22f * MathF.Abs(MathF.Cos(f.Rot * 0.8f));
                    if (f.Sprite != SnowSprites.Flake || !splat) _batch.Add(f.Sprite, f.X, f.Y, f.Size * (f.Sprite == SnowSprites.Flake ? 1f : 1.35f), f.Rot, PlaneTint.WithAlpha(A(f.A * face * _fallA)));
                    if (f.Spark > 0) { float k = MathF.Sin(f.Spark / 0.5f * MathF.PI); _batch.Add(SnowSprites.Sparkle, f.X, f.Y, f.Size * (2.2f + 1.6f * k), 0.3f, SKColors.White.WithAlpha(A(k * 0.9f * _fallA))); }
                }
                else _batch.Add(SnowSprites.Bokeh, f.X, f.Y, f.Size, 0, SKColors.White.WithAlpha(A(f.A * _fallA)));
            }
            _batch.Flush();
        }
    }

    private sealed class Op(WinterLayer owner, Rect bounds) : ICustomDrawOperation
    {
        public Rect Bounds { get; } = bounds;
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose() { }
        public void Render(ImmediateDrawingContext context) { if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feat) return; using var lease = feat.Lease(); try { owner.Draw(lease.SkSurface, lease.SkCanvas); } catch (Exception ex) { Log.Debug("WinterLayer.Draw: {E}", ex.Message); } }
    }
}
