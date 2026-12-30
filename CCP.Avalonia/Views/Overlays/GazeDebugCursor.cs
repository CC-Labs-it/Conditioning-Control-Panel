using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

// WPF Services/Tracking/GazeDebugCursorService.cs, whole: a translucent click-through "where am I looking" cursor on ONE
// overlay over the whole virtual screen (:168-187, :258-261), reference-counted by key (:91-121: the Lab "debug-toggle",
// the calibration window's "calibration-verify"), hidden while the face is lost (:270-281),
// re-asserted topmost every 200 ms without activation (:316-329), drawn as WPF's Skia sprite dot and additive comet
// (:387-445). Focus Gaze only tints it (GazeFocusService SetLocked), as GazeFocus.cs does here. The Skia drawing runs on
// the render thread from an immutable per-frame snapshot, so no Skia object is shared with the UI thread except the
// immutable dot sprite.
internal sealed class GazeDebugCursor : Window
{
    internal const string DebugToggleKey = "debug-toggle";
    internal const string VerifyKey = "calibration-verify";

    internal static GazeDebugCursor? Active { get; private set; }
    private static readonly HashSet<string> Requesters = new(StringComparer.Ordinal);
    internal static Func<Window, bool> MakeClickThrough = w => X11Overlay.SetClickThrough(w, true);
    internal static Func<Window, bool> IsTransparent = w => w.ActualTransparencyLevel != WindowTransparencyLevel.None;
    /// <summary>Before the map: X11 override-redirect, so no window manager clamps a window wider than one monitor or
    /// focuses it; Windows WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE at HWND_TOPMOST. Then the virtual-screen geometry.</summary>
    internal static Func<Window, PixelRect, bool> Present = (w, rect) => X11Overlay.SetOverrideRedirect(w, rect, passive: true, topmost: true);
    private readonly CursorDrawing _drawing = new();
    private long _lastTick;
    private readonly FrameClock _clock;
    private readonly FrameClock _stackingClock;
    private PixelRect _span;
    private static WebcamTracker Tracker => WebcamTracker.Instance;

    internal GazeDebugCursor() : this(null, null) { }

    internal GazeDebugCursor(global::ConditioningControlPanel.Avalonia.Controls.Fx.IFrameSource? stackingFrames, Action<Window>? raise)
    {
        WindowDecorations = WindowDecorations.None;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = ShowActivated = CanResize = Focusable = IsHitTestVisible = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = 640; Height = 400;
        Content = _drawing;
        _clock = new FrameClock(this) { Interval = TimeSpan.FromMilliseconds(33) };
        _clock.Tick += (_, _) => Advance();
        // WPF GazeDebugCursorService.cs:316-329: reassert even after the trail expires.
        _stackingClock = stackingFrames == null ? new FrameClock(this) : new FrameClock(stackingFrames);
        _stackingClock.Interval = TimeSpan.FromMilliseconds(200);
        _stackingClock.Tick += (_, _) =>
        {
            try { if (raise != null) raise(this); else X11Overlay.Raise(this); }
            catch (Exception ex) { Serilog.Log.Debug(ex, "Gaze cursor stacking failed"); }
        };
        Opened += (_, _) => _stackingClock.Start();
        Closed += (_, _) =>
        {
            Tracker.OnGazeMove -= Move;
            Tracker.OnFaceLost -= FaceLost;
            Tracker.StateChanged -= StateChanged;
            FaceLost();
            _stackingClock.Stop();
            if (Active == this) { Active = null; HangContext.Leave("gazeDebugCursor"); }
        };
    }

    /// <summary>WPF Show(key): the cursor stays up while any key holds it.</summary>
    internal static void Show(string key)
    {
        if (string.IsNullOrEmpty(key)) return;
        Requesters.Add(key);
        if (Active == null) Open();
        if (Active == null) Requesters.Remove(key);   // no overlay on this desktop: nothing holds it
    }

    /// <summary>WPF Hide(key): the last key released closes the overlay.</summary>
    internal static void Hide(string key)
    {
        if (string.IsNullOrEmpty(key)) return;
        Requesters.Remove(key);
        if (Requesters.Count == 0) Active?.Close();
    }

    internal static bool IsShowing(string key) => Requesters.Contains(key);

    private static bool s_quiet;
    /// <summary>Not drawn for now, whoever holds it: a calibration bubble wants the eyes on its own middle.</summary>
    internal static bool Quiet
    {
        get => s_quiet;
        set { s_quiet = value; if (Active is { } w) w._drawing.IsVisible = !value; }
    }

    /// <summary>The Lab / Devices toggle (WPF MainWindow.LabTab.cs: Show("debug-toggle")).</summary>
    internal static void ShowCursor() => Show(DebugToggleKey);

    /// <summary>Panic, revoke and the shell closing: every key is dropped and the overlay closes at once.</summary>
    internal static void CloseActive()
    {
        Requesters.Clear();
        Active?.Close();
    }

    private static void Open()
    {
        var w = new GazeDebugCursor();
        try
        {
            w.Span(VirtualScreen(w));
            var win32 = X11Overlay.BackendOf(w.TryGetPlatformHandle()) == OverlayBackend.Win32;
            if (!win32 && !MakeClickThrough(w)) { w.Close(); return; }
            Active = w;
            w._drawing.IsVisible = !s_quiet;
            w.Show();
            w.Span(w._span);   // again after the map, as ScrolllerCreditChip does: Show may re-apply the XAML size
            if ((win32 && !MakeClickThrough(w)) || !IsTransparent(w)) { w.Close(); return; }
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "Gaze cursor overlay unavailable");
            w.Close();
            return;
        }
        Tracker.OnGazeMove += w.Move;
        Tracker.OnFaceLost += w.FaceLost;
        Tracker.StateChanged += w.StateChanged;
        HangContext.Enter("gazeDebugCursor");
    }

    /// <summary>WPF SystemParameters.VirtualScreen*: the bounding box of every monitor, in desktop pixels.</summary>
    internal static PixelRect VirtualScreen(Window w) => VirtualScreen(Features.ScreenList.Enumerate(w));

    internal static PixelRect VirtualScreen(IReadOnlyList<Screen> all)
    {
        int count = all.Count;
        if (count == 0) return new PixelRect(0, 0, 640, 400);
        var span = all[0].Bounds;
        for (int i = 1; i < count; i++) span = span.Union(all[i].Bounds);
        return span;
    }

    internal static Screen? ResolveCalibratedScreen(IReadOnlyList<Screen> screens, MonitorBoundsRecord mb)
    {
        int count = screens.Count;
        if (count == 0) return null;
        bool hasName = !string.IsNullOrEmpty(mb.DeviceName);
        Screen? byPos = null;
        Screen? primary = null;
        for (int i = 0; i < count; i++)
        {
            var s = screens[i];
            if (hasName && WebcamScreens.Matches(s, mb.DeviceName)) return s;
            if (byPos == null && s.Bounds.X == mb.X && s.Bounds.Y == mb.Y) byPos = s;
            if (primary == null && s.IsPrimary) primary = s;
        }
        return byPos ?? primary ?? screens[0];
    }

    internal PixelRect SpanPx => _span;

    private void Span(PixelRect span)
    {
        _span = span;
        bool presented;
        try { presented = Present(this, span); }
        catch (Exception ex) { Serilog.Log.Debug(ex, "Gaze cursor overlay placement failed"); presented = false; }
        if (presented) return;
        Position = span.Position;
        var scale = X11Overlay.BoundsScaling(this, span);
        Width = Math.Max(1, span.Width / scale);
        Height = Math.Max(1, span.Height / scale);
    }

    internal bool Locked => _drawing.Locked;
    internal Color BodyColor => _drawing.Locked ? CursorDrawing.GoldColor : CursorDrawing.PinkColor;
    internal Color BloomColor => BodyColor;
    internal Color TrailColor => BodyColor;
    internal void SetLocked(bool locked) { _drawing.Locked = locked; _drawing.InvalidateVisual(); }
    internal bool HasGaze => _drawing.HasGaze;
    internal bool ClockRunning => _clock.IsEnabled;
    internal int TrailCount => _drawing.History.Count;
    internal Point? DotPosition => _drawing.Position;
    internal void Advance(double? seconds = null)
    {
        var now = Environment.TickCount64;
        _drawing.History.Tick(seconds ?? (now - _lastTick) / 1000.0, null);
        _lastTick = now;
        _drawing.InvalidateVisual();
        if (_drawing.History.Count == 0) _clock.Stop();
    }
    private void StateChanged() { if (!Tracker.IsRunning) FaceLost(); }
    private void FaceLost() { _drawing.Clear(); _clock.Stop(); }

    /// <summary>WPF TryOverlayLocal (:469-492): monitor-local DIPs -> desktop pixels (the calibrated monitor's origin,
    /// the calibration's DPI scale) -> this overlay's DIPs. A monitor change re-spans the overlay (WPF :255-265).</summary>
    internal void Move(Point p)
    {
        if (Tracker.Calibration?.MonitorBounds is not { } mb || !double.IsFinite(p.X) || !double.IsFinite(p.Y)) return;
        var all = Features.ScreenList.Enumerate(this);
        var screen = ResolveCalibratedScreen(all, mb) ?? Screens.Primary;
        if (screen == null) return;
        var span = VirtualScreen(all);
        if (span != _span) { Span(span); _drawing.Clear(); }
        var calibrationScale = mb.DpiScale is > 0.25 and < 8 ? mb.DpiScale : 1;
        double physX = p.X * calibrationScale + screen.Bounds.X, physY = p.Y * calibrationScale + screen.Bounds.Y;
        var scale = RenderScaling > 0 ? RenderScaling : 1;
        // Prefer _span's origin (the physical pixel origin we placed the overlay at): on X11 override-redirect
        // windows with negative virtual-screen origins, Avalonia's cached Position can lag behind XMoveResizeWindow.
        var originX = _span.Width > 0 ? _span.X : Position.X;
        var originY = _span.Height > 0 ? _span.Y : Position.Y;
        _drawing.Move(new Point((physX - originX) / scale, (physY - originY) / scale));
        if (!_clock.IsEnabled) _lastTick = Environment.TickCount64;
        _clock.Start();
    }

    /// <summary>The dot and the comet, drawn exactly as WPF OnPaintSurface (:387-445).</summary>
    internal sealed class CursorDrawing : Control
    {
        internal static readonly Color PinkColor = Color.FromRgb(0xFF, 0x69, 0xB4), GoldColor = Color.FromRgb(0xFF, 0xD0, 0x80);
        internal const float DotRadius = 8f;
        internal GazeCursorTrail History { get; } = new();
        internal bool Locked { get; set; }
        private Point? _position;
        internal Point? Position => _position;
        internal bool HasGaze => _position != null;

        public CursorDrawing() { IsHitTestVisible = false; }

        internal void Move(Point point)
        {
            _position = point;
            History.Tick(0, (point.X, point.Y));
            InvalidateVisual();
        }

        internal void Clear() { _position = null; History.Clear(); InvalidateVisual(); }

        public override void Render(DrawingContext context)
        {
            if (_position is not { } p) return;
            var nodes = new GazeCursorTrail.Node[History.Count];
            for (int i = 0; i < nodes.Length; i++) nodes[i] = History[i];
            context.Custom(new Op(new Rect(Bounds.Size), nodes, (float)p.X, (float)p.Y, Locked));
        }

        private sealed class Op : ICustomDrawOperation
        {
            private readonly GazeCursorTrail.Node[] _trail;
            private readonly float _x, _y;
            private readonly bool _locked;
            public Op(Rect bounds, GazeCursorTrail.Node[] trail, float x, float y, bool locked)
            { Bounds = bounds; _trail = trail; _x = x; _y = y; _locked = locked; }
            public Rect Bounds { get; }
            public bool HitTest(Point p) => false;
            public bool Equals(ICustomDrawOperation? other) => false;
            public void Dispose() { }

            public void Render(ImmediateDrawingContext context)
            {
                var lease = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
                if (lease == null) return;
                using var leased = lease.Lease(); global::ConditioningControlPanel.Avalonia.Platform.GpuSweep.Tick(leased.GrContext);
                try { Draw(leased.SkCanvas, _trail, _x, _y, _locked); }
                catch (Exception ex) { Serilog.Log.Debug("Gaze cursor draw failed: {E}", ex.Message); }
            }
        }

        private static readonly SKColor IdleBody = new(0xFF, 0x69, 0xB4), LockedBody = new(0xFF, 0xD0, 0x80), CoreWhite = new(0xFF, 0xFF, 0xFF);
        private static readonly object SpriteGate = new();
        private static SKImage? _sprite;
        private static bool _spriteFailed;

        /// <summary>WPF BuildDotSprite (:370-385): a 128 px white radial, alpha 255 / 150 / 0 at 0 / 0.35 / 1.</summary>
        private static SKImage? Sprite()
        {
            lock (SpriteGate)
            {
                if (_sprite != null || _spriteFailed) return _sprite;
                try
                {
                    const int s = 128;
                    using var surface = SKSurface.Create(new SKImageInfo(s, s, SKColorType.Bgra8888, SKAlphaType.Premul));
                    var c = surface.Canvas;
                    c.Clear(SKColors.Transparent);
                    float r = s / 2f;
                    using var shader = SKShader.CreateRadialGradient(new SKPoint(r, r), r,
                        new[] { new SKColor(255, 255, 255, 255), new SKColor(255, 255, 255, 150), new SKColor(255, 255, 255, 0) },
                        new[] { 0f, 0.35f, 1f }, SKShaderTileMode.Clamp);
                    using var paint = new SKPaint { Shader = shader, IsAntialias = true };
                    c.DrawCircle(r, r, r, paint);
                    return _sprite = surface.Snapshot();
                }
                catch (Exception ex)
                {
                    _spriteFailed = true;
                    Serilog.Log.Warning("Gaze cursor: dot sprite could not be built: {E}", ex.Message);
                    return null;
                }
            }
        }

        /// <summary>WPF OnPaintSurface: additive comet strokes (glow blurred 4, alpha 70, 2.5 to 10 px; core alpha 140,
        /// 1 to 3.4 px, both easing with age squared), then the dot: bloom 3.2 r alpha 60 and body 1.6 r alpha 190 in the
        /// body tint, a white core 0.7 r alpha 220, all additive, and a 1.6 px white rim at r alpha 210 blended normally.</summary>
        internal static void Draw(SKCanvas canvas, IReadOnlyList<GazeCursorTrail.Node> trail, float cx, float cy, bool locked)
        {
            var body = locked ? LockedBody : IdleBody;
            if (trail.Count >= 2)
            {
                using var glow = new SKPaint { Style = SKPaintStyle.Stroke, IsAntialias = true, BlendMode = SKBlendMode.Plus, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 4f) };
                using var core = new SKPaint { Style = SKPaintStyle.Stroke, IsAntialias = true, BlendMode = SKBlendMode.Plus, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
                for (int i = 1; i < trail.Count; i++)
                {
                    var a = trail[i - 1];
                    var b = trail[i];
                    float t = 1f - b.Age / GazeCursorTrail.LifeSeconds;
                    if (t <= 0f) continue;
                    float ease = t * t;
                    glow.Color = body.WithAlpha((byte)(70 * ease));
                    glow.StrokeWidth = 2.5f + 7.5f * ease;
                    canvas.DrawLine(a.X, a.Y, b.X, b.Y, glow);
                    core.Color = body.WithAlpha((byte)(140 * ease));
                    core.StrokeWidth = 1f + 2.4f * ease;
                    canvas.DrawLine(a.X, a.Y, b.X, b.Y, core);
                }
            }
            if (Sprite() is { } sprite)
            {
                using var bodyTint = SKColorFilter.CreateBlendMode(body, SKBlendMode.Modulate);
                using var whiteTint = SKColorFilter.CreateBlendMode(CoreWhite, SKBlendMode.Modulate);
                using var paint = new SKPaint { BlendMode = SKBlendMode.Plus, IsAntialias = true };
                void Dot(float radius, byte alpha, SKColorFilter tint)
                {
                    paint.ColorFilter = tint;
                    paint.Color = new SKColor(255, 255, 255, alpha);
                    canvas.DrawImage(sprite, new SKRect(cx - radius, cy - radius, cx + radius, cy + radius),
                        new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
                }
                Dot(DotRadius * 3.2f, 60, bodyTint);
                Dot(DotRadius * 1.6f, 190, bodyTint);
                Dot(DotRadius * 0.7f, 220, whiteTint);
                paint.ColorFilter = null;
            }
            using var rim = new SKPaint { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeWidth = 1.6f, Color = CoreWhite.WithAlpha(210) };
            canvas.DrawCircle(cx, cy, DotRadius, rim);
        }
    }
}
