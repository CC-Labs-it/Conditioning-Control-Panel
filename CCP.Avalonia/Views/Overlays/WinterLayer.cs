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
using ConditioningControlPanel.Services.Season;
using Serilog;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

public enum WinterWindowKind { Panel, Launcher, Card }

/// <summary>Snowfall overlay host for Avalonia windows (WPF Services/Season/WinterLayer.cs:31-320).</summary>
public sealed class WinterLayer : Control
{
    private const double PanicCooldownSecs = 20.0;
    private static readonly SKColor DustTint = new(214, 228, 255), PlaneTint = new(250, 252, 255);
    private readonly Window _win; private readonly Panel _root; private readonly WinterWindowKind _kind;
    private readonly object _gate = new(); private readonly Stopwatch _sw = Stopwatch.StartNew(); private readonly SnowFall _fall = new(new Random(), 0);
    private readonly SpriteBatch _batch = new(); private readonly SnowSplat _splat = new();
    private readonly DispatcherTimer _timer; private DispatcherTimer? _panicTimer;
    private double _last, _panicUntil; private int _stopGen;
    private float _fallA, _mx = -999, _my = -999; private bool _seeded, _snapIn, _detached, _mouseIn;
    internal Func<double> Clock { get; set; }
    internal bool TimerRunning => _timer.IsEnabled;
    internal int FlakeCount { get { lock (_gate) return _fall.Count; } }
    internal float Density { get { lock (_gate) return _fall.Density; } }

    private WinterLayer(Window win, Panel root, WinterWindowKind kind)
    {
        _win = win; _root = root; _kind = kind; Clock = () => _sw.Elapsed.TotalSeconds;
        IsHitTestVisible = false; Focusable = false; ZIndex = 9990; // WPF WinterLayer.cs:186 IsVisible = false;
        Grid.SetRowSpan(this, 99); Grid.SetColumnSpan(this, 99);
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => Tick());
    }

    public static WinterLayer? Attach(Window win, Panel root, WinterWindowKind kind)
    {
        if (win == null || root == null) return null;
        var layer = new WinterLayer(win, root, kind); root.Children.Add(layer);
        WinterSeason.Changed += layer.OnSeasonChanged; WinterSeason.Panic += layer.OnPanic;
        win.PropertyChanged += layer.OnWinProp; win.Opened += layer.OnOpened; win.Closed += layer.OnClosed;
        win.PointerMoved += layer.OnPtrMove; win.PointerExited += layer.OnPtrExit;
        if (win.IsVisible) layer.Wake(show: true);
        return layer;
    }

    private void OnOpened(object? s, EventArgs e) => Wake(show: true);
    private void OnClosed(object? s, EventArgs e) => Detach();
    private void OnPtrExit(object? s, PointerEventArgs e) { _mouseIn = false; _mx = _my = -999; }
    private void OnWinProp(object? s, AvaloniaPropertyChangedEventArgs e) { if (e.Property == IsVisibleProperty || e.Property == Window.WindowStateProperty) Wake(show: Showing); }
    private void OnPtrMove(object? s, PointerEventArgs e) { if (!IsVisible) return; var p = e.GetPosition(this); _mx = (float)p.X; _my = (float)p.Y; _mouseIn = true; }
    private void OnSeasonChanged() { int g = Volatile.Read(ref _stopGen); if (Dispatcher.UIThread.CheckAccess()) Wake(); else Dispatcher.UIThread.Post(() => { if (Volatile.Read(ref _stopGen) == g) Wake(); }); }
    private void OnPanic() { Interlocked.Increment(ref _stopGen); if (Dispatcher.UIThread.CheckAccess()) PanicClear(); else Dispatcher.UIThread.Post(PanicClear, DispatcherPriority.Send); }
    private bool Showing => !_detached && _win.IsVisible && _win.WindowState != WindowState.Minimized;
    private void StopAndClear() { if (_timer.IsEnabled) _timer.Stop(); lock (_gate) { _fall.Clear(); _fallA = 0; _seeded = false; } }
    private void StopPanicTimer() { _panicTimer?.Stop(); _panicTimer = null; }
    internal void Wake(bool show = false) { if (_detached) return; double now = Clock(); if (show && now >= _panicUntil) _snapIn = true; _last = now; Tick(0f); }

    private void PanicClear()
    {
        if (_detached) return;
        _panicUntil = Clock() + PanicCooldownSecs; _snapIn = false;
        StopPanicTimer(); StopAndClear(); IsVisible = false; InvalidateVisual();
        _panicTimer = new DispatcherTimer(TimeSpan.FromSeconds(Math.Max(0.2, _panicUntil - Clock() + 0.1)), DispatcherPriority.Background, (_, _) => { StopPanicTimer(); Wake(); });
        _panicTimer.Start();
    }
    private void Detach()
    {
        if (_detached) return;
        _detached = true;
        WinterSeason.Changed -= OnSeasonChanged; WinterSeason.Panic -= OnPanic;
        _win.PropertyChanged -= OnWinProp; _win.Opened -= OnOpened; _win.Closed -= OnClosed;
        _win.PointerMoved -= OnPtrMove; _win.PointerExited -= OnPtrExit;
        StopPanicTimer(); StopAndClear(); IsVisible = false; _root.Children.Remove(this);
    }
    internal void Tick(float? fixedDt = null)
    {
        if (_detached) { StopAndClear(); return; }
        double now = Clock(); float dt = fixedDt ?? (float)Math.Clamp(now - _last, 0, 0.1); _last = now;
        bool active = Showing && WinterSeason.IsOn && now >= _panicUntil;
        bool falling = active && WinterSeason.SnowfallOn && _kind != WinterWindowKind.Card;
        if (!active) { IsVisible = false; StopAndClear(); InvalidateVisual(); return; }
        IsVisible = true;
        if (!falling) { StopAndClear(); InvalidateVisual(); return; }
        float w = (float)(Bounds.Width > 0 ? Bounds.Width : _win.Bounds.Width), h = (float)(Bounds.Height > 0 ? Bounds.Height : _win.Bounds.Height);
        if (w <= 0 || h <= 0) { if (!_timer.IsEnabled) _timer.Start(); return; }
        lock (_gate)
        {
            _fall.Density = CoreSettings.Current.WinterHeavySnow ? SnowFall.Heavy : 1f;
            _fallA = _snapIn ? 1f : Math.Min(1f, _fallA + dt / 1.6f); _snapIn = false;
            _fall.Wind.Pointer(_mouseIn, _mx, _my, dt, now);
            _fall.Step(now, dt, w, h, spawn: true, start: !_seeded, _mouseIn, _mx, _my, null); _seeded = true;
        }
        if (!_timer.IsEnabled) _timer.Start(); InvalidateVisual();
    }
    public override void Render(DrawingContext context) => context.Custom(new Op(this, new Rect(Bounds.Size)));
    private static byte A(float a) => (byte)(Math.Clamp(a, 0, 1) * 255);
    internal void Draw(SKSurface? surface, SKCanvas cv)
    {
        lock (_gate)
        {
            if (_detached || _fallA <= 0 || _fall.Count == 0) return;
            var fl = _fall.Flakes; int n = _fall.Count; var m = cv.TotalMatrix;
            bool splat = surface != null && m.TransX == 0 && m.TransY == 0 && _splat.Begin(surface, cv);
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
