using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services.BackRoom;
using ConditioningControlPanel.Services.BackRoom.Overlays;
using ConditioningControlPanel.Services.Safety;
using Serilog;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.BackRoom;

/// <summary>
/// Hypno v3 <c>wash</c>, WPF BackRoomWashOverlay: a soft colour wash over the whole virtual screen, up over 80 ms and
/// decaying at 4.5/s, gone at 900 ms. An optional dealt picture sits in the middle of the room window's screen at 42%
/// of its height; with one the clock starts when its first frame is on (or after 400 ms without it), and the caller's
/// <c>shown</c> runs only when the picture itself goes on. Gentle visuals stretch the rise to 300 ms.
/// </summary>
internal sealed class RoomWashOverlay : RoomOverlayWindow
{
    private const int PictureWaitMs = 400;
    private static RoomWashOverlay? _instance;
    internal static RoomWashOverlay? Instance => _instance;

    private readonly Rectangle _fill = new() { IsHitTestVisible = false };
    private readonly Border _box = new() { ClipToBounds = true, IsHitTestVisible = false };
    private readonly Image _picture = new() { Stretch = Stretch.UniformToFill };
    private readonly Player _player;
    private long _startedAt, _waitSince;
    private double _peak;
    private int _riseMs, _endMs;
    private PxRect? _pictureScreenPx;
    private bool _active, _hasPicture;
    internal bool Active => _active;
    internal double FillAlpha => _fill.Opacity;
    internal double PictureAlpha => _box.Opacity;

    private RoomWashOverlay() : base(frameMs: 33, zRank: 2)
    {
        _box.Child = _picture;
        _player = new Player(_picture);
        Stage.Children.Add(_fill);
        Stage.Children.Add(_box);
        Clear();
        Closed += (_, _) => { if (ReferenceEquals(_instance, this)) _instance = null; };
    }

    public static void Show(FxRgb color, double peak, string? picturePath, PxRect? pictureScreenPx, Action? shown = null) => OnUi(() =>
    {
        if (!MayCreate(_instance)) return;
        (_instance ??= new RoomWashOverlay()).Start(color, peak, picturePath, pictureScreenPx, shown);
    });

    public static void Stop() => OnUi(() => { if (_instance is { _active: true } w) { w.Clear(); w.Sleep(); } });

    private void Start(FxRgb color, double peak, string? picturePath, PxRect? screenPx, Action? shown)
    {
        _fill.Fill = new ImmutableSolidColorBrush(Color.FromRgb(color.R, color.G, color.B));
        _peak = Math.Clamp(peak, 0, BackRoomFxPlan.WashPeak);
        _fill.Opacity = _box.Opacity = 0;
        _hasPicture = false;
        _riseMs = BackRoomOverlayGentle.WashRiseMs(GentleVisuals.On);
        _endMs = BackRoomOverlayGentle.WashEndMs(_riseMs);
        _active = true;
        if (!Wake()) { Clear(); return; }   // first, so the layout below reads this window's own scale
        _pictureScreenPx = picturePath != null ? screenPx : null;
        OnRescaled();
        if (_pictureScreenPx == null)
        {
            _player.Stop();
            ForgetPicture();
            _startedAt = Now();
            return;
        }
        _startedAt = 0;
        _waitSince = Now();
        SetPicture(_player, picturePath!, maxDim: 640, maxFrames: 40, budgetMb: 32, ok =>
        {
            if (!_active || _startedAt != 0) return;   // it already went on without the picture
            _hasPicture = ok;
            _startedAt = Now();
            if (ok) shown?.Invoke();
        });
    }

    protected override void OnRescaled()
    {
        var surface = Surface;
        _fill.Width = surface.W;
        _fill.Height = surface.H;
        if (_pictureScreenPx is not { } px) return;
        var screen = Local(px);
        var box = BackRoomOverlayMath.WashPictureBox(screen.W, screen.H);
        Canvas.SetLeft(_box, screen.X + box.X);
        Canvas.SetTop(_box, screen.Y + box.Y);
        _box.Width = box.W;
        _box.Height = box.H;
    }

    protected override bool Frame(long nowMs, long dtMs)
    {
        if (!_active) return false;
        if (_startedAt == 0)
        {
            if (nowMs - _waitSince < PictureWaitMs) return true;
            _startedAt = nowMs;   // no picture in time: the wash goes on without it
        }
        double age = nowMs - _startedAt;
        if (age >= _endMs) { Clear(); return false; }
        double env = BackRoomOverlayGentle.WashEnvelope(age, _riseMs);
        _fill.Opacity = env * _peak;
        _box.Opacity = _hasPicture ? BackRoomOverlayMath.WashPictureAlpha(env, _peak) : 0;
        return true;
    }

    protected override void Halt() => Clear();

    private void Clear()
    {
        _active = false;
        _fill.Opacity = 0;
        _box.Opacity = 0;
        _pictureScreenPx = null;
        _player.Stop();
        ForgetPicture();
    }
}

/// <summary>
/// Hypno v3 <c>gif-from</c>, WPF BackRoomGifFromOverlay: a dealt picture grows out of a game object's rect to cover
/// the screen holding the room window over 700 ms, holds, and fades over the last 900 ms while that screen dims behind
/// it (no dim below full scale). One at a time. The clock starts at the picture's first frame; one not decoded within a
/// second never shows. <c>shown</c> runs when the growth starts. Gentle visuals give the picture a 300 ms rise and the
/// player's gentle fade when that is longer.
/// </summary>
internal sealed class RoomGifFromOverlay : RoomOverlayWindow
{
    private const int PictureWaitMs = 1000;
    private const int DecodeLongSideMax = 960, DecodeFrames = 60;
    private const double DecodeBudgetMb = 64;
    private static readonly IBrush DimBrush = new ImmutableSolidColorBrush(Color.FromRgb(8, 4, 14));

    private static RoomGifFromOverlay? _instance;
    internal static RoomGifFromOverlay? Instance => _instance;

    private readonly Rectangle _dim = new() { Fill = DimBrush, IsHitTestVisible = false };
    private readonly Border _box = new() { ClipToBounds = true, IsHitTestVisible = false };
    private readonly Image _image = new() { Stretch = Stretch.UniformToFill };
    private readonly Player _player;
    private long _startedAt, _waitSince;
    private int _durationMs, _fadeMs;
    private bool _gentle;
    private FxFromTarget _target;
    private PxRect _screen, _from;
    private double _aspect, _scale, _dimLevel;
    private bool _active;
    internal bool Active => _active;
    internal double ImageAlpha => _box.Opacity;
    internal double DimAlpha => _dim.Opacity;
    internal Rect ImageRect => new(Canvas.GetLeft(_box), Canvas.GetTop(_box), _box.Width, _box.Height);

    private RoomGifFromOverlay() : base(frameMs: 16, zRank: 1)
    {
        _box.Child = _image;
        _player = new Player(_image);
        Stage.Children.Add(_dim);
        Stage.Children.Add(_box);
        Clear();
        Closed += (_, _) => { if (ReferenceEquals(_instance, this)) _instance = null; };
    }

    public static void Show(string path, double aspect, FxFromTarget target, int durationMs, double scale, double dim, Action? shown = null) => OnUi(() =>
    {
        if (target.ScreenIndex < 0 || !MayCreate(_instance)) return;
        (_instance ??= new RoomGifFromOverlay()).Start(path, aspect, target, durationMs, scale, dim, shown);
    });

    public static void Stop() => OnUi(() => { if (_instance is { _active: true } w) { w.Clear(); w.Sleep(); } });

    private void Start(string path, double aspect, FxFromTarget target, int durationMs, double scale, double dim, Action? shown)
    {
        _target = target;
        _aspect = aspect;
        _scale = scale;
        _dimLevel = dim;
        _durationMs = Math.Max(1, durationMs);
        _gentle = GentleVisuals.On;
        _fadeMs = BackRoomOverlayGentle.GifFromFadeMs(_gentle, GentleVisuals.FadeSeconds);
        _box.Opacity = _dim.Opacity = 0;
        _active = true;
        _startedAt = 0;
        _waitSince = Now();
        if (!Wake()) { Clear(); return; }
        OnRescaled();
        // The growth is at most the screen's own long edge, so decode no larger than that.
        int maxDim = (int)Math.Clamp(Math.Max(target.ScreenPx.W, target.ScreenPx.H), 320, DecodeLongSideMax);
        SetPicture(_player, path, maxDim, DecodeFrames, DecodeBudgetMb, ok =>
        {
            if (!_active || _startedAt != 0) return;
            if (!ok) { Clear(); return; }
            _startedAt = Now();
            Frame(_startedAt, 0);
            shown?.Invoke();
        });
    }

    protected override void OnRescaled()
    {
        if (!_active) return;
        _screen = Local(_target.ScreenPx);
        var start = Local(_target.RectPx);
        _from = start with { X = start.X - _screen.X, Y = start.Y - _screen.Y };   // the maths works in the screen's own frame
        Canvas.SetLeft(_dim, _screen.X);
        Canvas.SetTop(_dim, _screen.Y);
        _dim.Width = _screen.W;
        _dim.Height = _screen.H;
    }

    protected override bool Frame(long nowMs, long dtMs)
    {
        if (!_active) return false;
        if (_startedAt == 0)
        {
            if (nowMs - _waitSince < PictureWaitMs) return true;
            Clear();   // the moment has passed
            return false;
        }
        double age = nowMs - _startedAt;
        if (age >= _durationMs) { Clear(); return false; }
        var f = BackRoomOverlayGentle.GifFrom(age, _durationMs, _from, _screen.W, _screen.H, _aspect, _scale, _dimLevel, _gentle, _fadeMs);
        Canvas.SetLeft(_box, _screen.X + f.Image.X);
        Canvas.SetTop(_box, _screen.Y + f.Image.Y);
        _box.Width = Math.Max(1, f.Image.W);
        _box.Height = Math.Max(1, f.Image.H);
        _box.Opacity = f.ImageAlpha;
        _dim.Opacity = f.DimAlpha;
        return true;
    }

    protected override void Halt() => Clear();

    private void Clear()
    {
        _active = false;
        _box.Opacity = 0;
        _dim.Opacity = 0;
        _player.Stop();
        ForgetPicture();
    }
}

/// <summary>
/// Hypno v3 <c>tunnel</c>, WPF BackRoomTunnelOverlay: tunnel vision, one radial vignette per screen centred on it. The
/// edges darken toward <c>rgba(6,3,12)</c> while the centre always stays clear; <see cref="TunnelModel"/> eases toward
/// the wanted level and lets go 1500 ms after the last update.
/// </summary>
internal sealed class RoomTunnelOverlay : RoomOverlayWindow
{
    private static RoomTunnelOverlay? _instance;
    internal static RoomTunnelOverlay? Instance => _instance;
    private static readonly Color Ink = Color.FromRgb(6, 3, 12);

    private readonly TunnelModel _model = new();
    private readonly List<(PxRect Local, Rectangle Rect)> _screens = new();
    internal double Level => _model.Level;
    internal IReadOnlyList<Rectangle> Vignettes => _screens.Select(s => s.Rect).ToList();

    private RoomTunnelOverlay() : base(frameMs: 33, zRank: 3)
        => Closed += (_, _) => { if (ReferenceEquals(_instance, this)) _instance = null; };

    public static void Set(double level) => OnUi(() =>
    {
        // Opening a surface just to draw nothing is not worth a window.
        if (level <= 0 && (_instance == null || _instance._model.Idle)) return;
        if (!MayCreate(_instance)) return;
        (_instance ??= new RoomTunnelOverlay()).Want(level);
    });

    /// <summary>Gone at once (suspend, close, exit, that station's station-close).</summary>
    public static void Cancel() => OnUi(() =>
    {
        if (_instance is not { } w) return;
        w._model.Cancel();
        w.Paint(0);
        w.Sleep();
    });

    private void Want(double level)
    {
        _model.Set(level, Now());
        if (!Wake()) { _model.Cancel(); return; }
        if (_screens.Count == 0) Layout();
    }

    protected override void OnRescaled()
    {
        if (_screens.Count == 0) return;
        Layout();
        Paint(_model.Level);
    }

    private void Layout()
    {
        Stage.Children.Clear();
        _screens.Clear();
        foreach (var s in Screens())
        {
            var local = Local(s.BoundsPx);
            var rect = new Rectangle { IsHitTestVisible = false, Width = local.W, Height = local.H, Opacity = 0 };
            Canvas.SetLeft(rect, local.X);
            Canvas.SetTop(rect, local.Y);
            _screens.Add((local, rect));
            Stage.Children.Add(rect);
        }
    }

    protected override bool Frame(long nowMs, long dtMs)
    {
        double level = _model.Step(nowMs, dtMs);
        Paint(level);
        return !_model.Idle;
    }

    private void Paint(double level)
    {
        foreach (var (local, rect) in _screens)
        {
            if (level < TunnelModel.Epsilon) { rect.Opacity = 0; continue; }
            var shape = BackRoomOverlayMath.Tunnel(local.W, local.H, level);
            double clear = shape.Outer > 0 ? Math.Clamp(shape.Inner / shape.Outer, 0, 1) : 0;
            var centre = new RelativePoint(local.W / 2, local.H / 2, RelativeUnit.Absolute);
            var radius = new RelativeScalar(Math.Max(1, shape.Outer), RelativeUnit.Absolute);
            rect.Fill = new ImmutableRadialGradientBrush(
                new[]
                {
                    new ImmutableGradientStop(0, Color.FromArgb(0, Ink.R, Ink.G, Ink.B)),
                    new ImmutableGradientStop(clear, Color.FromArgb(0, Ink.R, Ink.G, Ink.B)),
                    new ImmutableGradientStop(1, Color.FromArgb((byte)Math.Round(255 * shape.Alpha), Ink.R, Ink.G, Ink.B)),
                },
                center: centre, gradientOrigin: centre, radiusX: radius, radiusY: radius);
            rect.Opacity = 1;
        }
    }

    protected override void Halt()
    {
        _model.Cancel();
        Paint(0);
    }

    protected override void OnIdleHidden()
    {
        // Re-read the monitors next time: a display change while hidden must not leave stale vignettes.
        Stage.Children.Clear();
        _screens.Clear();
    }
}

/// <summary>
/// Hypno v3 <c>spiral-loom</c>, WPF BackRoomLoomSpiralOverlay (owner law: every Back Room spiral is Loom-woven): one
/// woven spiral as one field per screen (UniformToFill, centred, clipped to that monitor's cell), in over 1250 ms, out
/// over 500 ms when its time or the 20 s hold cap runs out or it is released. A new spiral replaces the running one,
/// which fades out on its own layer; a third layer keeps a quick third spiral from cutting a fade short. Every frame of
/// the loop decodes off the UI thread (at most 72, 640 px on the long side, less for a squarer weave, never under 360);
/// the slow variant plays at half speed, gentle speed slows it further and gentle fades lengthen the fade-out.
/// </summary>
internal sealed class RoomLoomSpiralOverlay : RoomOverlayWindow
{
    private const int DecodeLongSide = 640, DecodeMinSide = 360;
    private const int MaxLoopFrames = 72;
    private const double DecodeBudgetMb = 72;

    private static RoomLoomSpiralOverlay? _instance;
    internal static RoomLoomSpiralOverlay? Instance => _instance;

    internal sealed class Layer
    {
        public readonly Canvas Root = new() { IsHitTestVisible = false, Opacity = 0 };
        public readonly List<Image> Images = new();
        public Loop? Frames;
        public DispatcherTimer? Timer;
        public int Index;
        public object? Token;
        public string? Path;
        public bool Slow;
        public long StartedAt;
        public int HoldMs, FadeOutMs;
        public double Alpha;
        public long? ReleasedAt;
        public bool Active;
    }

    private readonly Layer[] _layers = { new(), new(), new() };
    private int _current;
    private IReadOnlyList<PxRect>? _cells;
    private Loop? _decoded;
    private readonly HashSet<string> _decoding = new(StringComparer.OrdinalIgnoreCase);
    internal IReadOnlyList<Layer> Layers => _layers;

    private RoomLoomSpiralOverlay() : base(frameMs: 33, zRank: 0)
    {
        foreach (var l in _layers) Stage.Children.Add(l.Root);
        Closed += (_, _) => { if (ReferenceEquals(_instance, this)) _instance = null; };
    }

    public static void Show(string gifPath, int durationMs, double alpha, bool slow) => OnUi(() =>
    {
        if (!MayCreate(_instance)) return;
        (_instance ??= new RoomLoomSpiralOverlay()).Start(gifPath, durationMs, alpha, slow);
    });

    /// <summary>Fade the running spiral out now.</summary>
    public static void Release() => OnUi(() => _instance?.ReleaseCurrent());

    /// <summary>Gone now (suspend, close).</summary>
    public static void Stop() => OnUi(() =>
    {
        if (_instance is not { } w) return;
        foreach (var l in w._layers) w.End(l);
        w.Sleep();
    });

    private void Start(string path, int durationMs, double alpha, bool slow)
    {
        ReleaseCurrent();
        // An idle layer if there is one, else the faintest fading one (never a cut on a bright layer).
        var others = _layers.Where((_, i) => i != _current).ToList();
        var layer = others.FirstOrDefault(l => !l.Active) ?? others.OrderBy(l => l.Root.Opacity).First();
        _current = Array.IndexOf(_layers, layer);
        End(layer);
        layer.Token = new object();
        layer.Active = true;
        layer.Path = path;
        layer.Slow = slow;
        layer.HoldMs = Math.Clamp(durationMs, 0, BackRoomFxPlan.HoldCapMs);
        layer.FadeOutMs = BackRoomOverlayGentle.SpiralFadeOutMs(GentleVisuals.On, GentleVisuals.FadeSeconds);
        layer.Alpha = Math.Clamp(alpha, 0, 1);
        if (!Wake()) { End(layer); return; }
        OnRescaled();

        if (_decoded is { } hit && string.Equals(hit.Key, path, StringComparison.OrdinalIgnoreCase)) { Attach(layer, hit); return; }
        if (!_decoding.Add(path)) return;   // the running decode attaches this layer too
        Task.Run(() => RoomOverlayWindow.DecodeLoop(path, FitLongSide(Probe(path)), MaxLoopFrames, DecodeBudgetMb, stillDim: DecodeLongSide))
            .ContinueWith(t => OnUi(() =>
            {
                _decoding.Remove(path);
                var d = t.IsCompletedSuccessfully ? t.Result : null;
                var waiting = _layers.Where(l => l.Active && l.StartedAt == 0 && l.Path == path).ToList();
                if (!IsAlive || d is not { } ok)
                {
                    if (d is { } stale) foreach (var f in stale.Frames) f.Dispose();
                    if (IsAlive) foreach (var l in waiting) End(l);
                    return;
                }
                var loop = new Loop(path, ok.Frames, ok.Delay);
                var old = _decoded;
                _decoded = loop;
                Collect(old);
                if (waiting.Count == 0) return;
                foreach (var l in waiting) Attach(l, loop);
            }), TaskScheduler.Default);
    }

    /// <summary>(width, height, frames) of a weave, or null. The header only, under the shared gate.</summary>
    private static (int W, int H, int Frames)? Probe(string path)
    {
        try
        {
            return SpiralOverlay.RunGatedDecode(() =>
            {
                using var codec = SKCodec.Create(path);
                return codec == null ? ((int, int, int)?)null : (codec.Info.Width, codec.Info.Height, codec.FrameCount);
            });
        }
        catch (Exception ex) { Log.Debug("[BackRoom] spiral probe: {E}", ex.Message); return null; }
    }

    /// <summary>WPF FitLongSide: the long side to decode at so every frame of the loop fits the budget: 640, less
    /// for a squarer (or longer) weave, never under 360.</summary>
    internal static int FitLongSide((int W, int H, int Frames)? info)
    {
        if (info is not { W: > 0, H: > 0 } i) return DecodeLongSide;
        double longest = Math.Max(i.W, i.H), k = Math.Min(1, DecodeLongSide / longest);
        double bytes = i.W * k * (i.H * k) * 4 * Math.Clamp(i.Frames, 1, MaxLoopFrames);
        double budget = DecodeBudgetMb * 1024 * 1024 * 0.98;
        int side = (int)Math.Min(DecodeLongSide, longest);
        if (bytes > budget) side = (int)Math.Floor(side * Math.Sqrt(budget / bytes));
        return Math.Max(DecodeMinSide, side);
    }

    private void Attach(Layer layer, Loop frames)
    {
        layer.Frames = frames;
        layer.Index = 0;
        foreach (var img in layer.Images) img.Source = frames.Frames[0];
        StartLoop(layer);
        layer.StartedAt = Now();   // the fades count from the first frame on screen
    }

    private static void StartLoop(Layer layer)
    {
        layer.Timer?.Stop();
        layer.Timer = null;
        if (layer.Frames is not { Frames.Count: > 1 } loop) return;
        var ms = BackRoomOverlayGentle.FrameDelayMs(Math.Max(10, loop.Delay.TotalMilliseconds), layer.Slow, GentleVisuals.Speed);
        layer.Timer = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Render, (_, _) =>
        {
            if (layer.Frames is not { Frames.Count: > 0 } f) return;
            layer.Index = (layer.Index + 1) % f.Frames.Count;
            foreach (var img in layer.Images) img.Source = f.Frames[layer.Index];
        });
        layer.Timer.Start();
    }

    /// <summary>One clipped cell per monitor in every layer, checked on each start and on a scale change. Unchanged
    /// cells keep their images (a fading spiral never restarts under a new one).</summary>
    protected override void OnRescaled()
    {
        var cells = BackRoomOverlayMath.ScreenCells(Screens(), VirtualPx, PxPerDip);
        if (_cells != null && _cells.SequenceEqual(cells)) return;
        _cells = cells;
        foreach (var l in _layers)
        {
            foreach (var img in l.Images) img.Source = null;
            l.Root.Children.Clear();
            l.Images.Clear();
            foreach (var c in cells)
            {
                var (cell, img) = BuildCell(c);
                l.Root.Children.Add(cell);
                l.Images.Add(img);
                if (l.Active && l.Frames is { Frames.Count: > 0 } f) img.Source = f.Frames[Math.Min(l.Index, f.Frames.Count - 1)];
            }
        }
    }

    /// <summary>One monitor's cell: a clipped panel at the monitor's place and size, its Image at UniformToFill and
    /// centred in it, so every screen has its own eye at its own centre.</summary>
    internal static (Panel Cell, Image Image) BuildCell(PxRect c)
    {
        var img = new Image
        {
            Stretch = Stretch.UniformToFill, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var cell = new Panel { Width = c.W, Height = c.H, ClipToBounds = true, IsHitTestVisible = false };
        cell.Children.Add(img);
        Canvas.SetLeft(cell, c.X);
        Canvas.SetTop(cell, c.Y);
        return (cell, img);
    }

    private void ReleaseCurrent()
    {
        var l = _layers[_current];
        if (l.Active && l.ReleasedAt == null) l.ReleasedAt = Now();
    }

    protected override bool Frame(long nowMs, long dtMs)
    {
        bool any = false;
        foreach (var l in _layers)
        {
            if (!l.Active) continue;
            if (l.StartedAt == 0)
            {
                // Still decoding: a release before the first frame means it never shows.
                if (l.ReleasedAt != null) End(l); else any = true;
                continue;
            }
            double age = nowMs - l.StartedAt;
            double? released = l.ReleasedAt is { } r ? Math.Max(0, r - l.StartedAt) : null;
            if (BackRoomOverlayGentle.SpiralDone(age, l.HoldMs, released, l.FadeOutMs)) { End(l); continue; }
            l.Root.Opacity = BackRoomOverlayGentle.SpiralEnvelope(age, l.HoldMs, released, l.FadeOutMs) * l.Alpha;
            any = true;
        }
        return any;
    }

    private void End(Layer l)
    {
        var frames = l.Frames;
        l.Active = false;
        l.Token = null;
        l.Path = null;
        l.StartedAt = 0;
        l.ReleasedAt = null;
        l.Frames = null;
        l.Timer?.Stop();
        l.Timer = null;
        l.Root.Opacity = 0;
        foreach (var img in l.Images) img.Source = null;
        Collect(frames);
    }

    /// <summary>Dispose a decode nothing shows and the cache no longer keeps.</summary>
    private void Collect(Loop? frames)
    {
        if (frames == null || ReferenceEquals(frames, _decoded) || _layers.Any(l => ReferenceEquals(l.Frames, frames))) return;
        frames.Dispose();
    }

    protected override void Halt()
    {
        foreach (var l in _layers) End(l);
        var cached = _decoded;
        _decoded = null;
        cached?.Dispose();
    }

    protected override void OnIdleHidden()
    {
        var cached = _decoded;
        _decoded = null;
        if (!_layers.Any(l => ReferenceEquals(l.Frames, cached))) cached?.Dispose();
        _cells = null;   // re-read the monitors next time
    }
}

/// <summary>The four desktop overlays as one: stop them all (a room's StopAll, panic).</summary>
internal static class RoomOverlays
{
    internal static void StopAll() => RoomOverlayWindow.StopAll();
}
