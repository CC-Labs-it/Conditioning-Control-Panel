using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;   // ScreenList
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services.BackRoom;
using ConditioningControlPanel.Services.BackRoom.Overlays;
using ConditioningControlPanel.Services.Safety;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.BackRoom;

/// <summary>
/// The shape every Back Room desktop overlay shares, the Avalonia form of WPF BackRoomOverlayWindow
/// (Services/BackRoom/Overlays/BackRoomOverlayWindow.cs): one click-through, never-activated, topmost window over the
/// whole virtual screen in physical pixels, drawn on a Canvas in its own DIPs. Made once on first use, it idles
/// invisible and hides after eight quiet seconds; a frame loop runs only while something draws, capped per overlay.
/// It maps already click-through and at alpha 0 (the Win32 / X11 shim's recipe, so a full-screen surface never takes
/// a click, also over a WebView2, which a layered WS_EX_TRANSPARENT window passes clicks to), and it is refused
/// without a composited overlay. The overlays stack in the mockup's order whatever order they wake in: spiral,
/// gif-from, wash, tunnel on top. Panic closes every one at once (<see cref="StopAll"/>). UI thread only.
/// </summary>
internal abstract class RoomOverlayWindow : Window
{
    /// <summary>Headless tests have no shim to make a window click-through; this drives the real path. Tests only.</summary>
    internal static bool SkipPlatformChecksForTests;
    /// <summary>The monitors in physical pixels (tests swap it).</summary>
    internal static Func<IReadOnlyList<FxScreenInfo>> Screens = ReadScreens;
    /// <summary>The overlay clock (tests swap it).</summary>
    internal static Func<long> Now = () => Environment.TickCount64;
    /// <summary>What reaches the screens: the room window while it is open, else the main window.</summary>
    internal static Func<Visual?> ScreenHost = () => BubblePayloadHost.HostProvider();

    private const int HideGraceMs = 8000;
    private static readonly List<RoomOverlayWindow> Live = new();
    private static bool _refused;

    protected readonly Canvas Stage = new() { IsHitTestVisible = false };
    private readonly int _frameMs, _zRank;
    private DispatcherTimer? _frames;
    private IDisposable? _hide;
    private PxRect _virtualPx;
    private long _lastFrame;
    private bool _framing;

    /// <param name="zRank">Higher sits above lower (spiral 0, gif-from 1, wash 2, tunnel 3).</param>
    protected RoomOverlayWindow(int frameMs, int zRank)
    {
        _frameMs = frameMs;
        _zRank = zRank;
        SystemDecorations = WindowDecorations.None;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        CanResize = false;
        Focusable = false;
        IsHitTestVisible = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Content = Stage;
        ScalingChanged += (_, _) =>
        {
            TintOverlayWindow.RestoreBoundsAfterScaling(this, PixelOf(_virtualPx));
            try { OnRescaled(); } catch (Exception ex) { Log.Debug("[BackRoom] overlay rescale: {E}", ex.Message); }
        };
        Closed += (_, _) => { StopFrames(); Live.Remove(this); };
        Live.Add(this);
    }

    internal static bool CanShow => SkipPlatformChecksForTests || (!_refused && X11Overlay.IsAvailable && X11Overlay.IsCompositing);

    /// <summary>Tests only: forget a platform refusal.</summary>
    internal static void ResetForTests() { _refused = false; StopAll(); }

    /// <summary>A new effect's home: refused without a composited overlay, and (WPF MayCreate) while a display
    /// change settles and the window does not exist yet.</summary>
    protected static bool MayCreate(object? existing)
        => CanShow && (existing != null || !Services.UI.DisplayChangeCoordinator.SpawnsSuppressed);

    internal static IReadOnlyList<FxScreenInfo> ReadScreens()
    {
        var list = new List<FxScreenInfo>();
        try
        {
            if (ScreenHost() is { } host)
                foreach (var s in ScreenList.Enumerate(host))
                    list.Add(new FxScreenInfo(new PxRect(s.Bounds.X, s.Bounds.Y, s.Bounds.Width, s.Bounds.Height), s.IsPrimary));
        }
        catch (Exception ex) { Log.Debug("[BackRoom] overlay screen list: {E}", ex.Message); }
        return list;
    }

    internal static PxRect VirtualOf(IReadOnlyList<FxScreenInfo> screens)
    {
        if (screens.Count == 0) return new PxRect(0, 0, 1280, 720);
        double l = screens.Min(s => s.BoundsPx.X), t = screens.Min(s => s.BoundsPx.Y);
        return new PxRect(l, t, screens.Max(s => s.BoundsPx.X + s.BoundsPx.W) - l, screens.Max(s => s.BoundsPx.Y + s.BoundsPx.H) - t);
    }

    private static PixelRect PixelOf(PxRect r) => new((int)r.X, (int)r.Y, Math.Max(1, (int)r.W), Math.Max(1, (int)r.H));

    protected PxRect VirtualPx => _virtualPx;
    protected double PxPerDip => RenderScaling > 0 && double.IsFinite(RenderScaling) ? RenderScaling : 1;
    /// <summary>Physical px to this window's canvas DIPs.</summary>
    protected PxRect Local(PxRect px) => BackRoomOverlayMath.ToLocalDip(px, _virtualPx, PxPerDip);
    protected PxRect Surface => Local(_virtualPx);
    internal bool IsFraming => _framing;

    protected virtual void OnRescaled() { }
    protected virtual void OnIdleHidden() { }
    /// <summary>Drop everything on screen now (stop, panic).</summary>
    protected abstract void Halt();
    /// <summary>Draw one frame. False when nothing is left on screen.</summary>
    protected abstract bool Frame(long nowMs, long dtMs);

    /// <summary>Start drawing: visible, stacked under any higher-ranked overlay, frame loop on. False when the
    /// platform refused the overlay (the effect then never shows). Call it before laying anything out.</summary>
    protected bool Wake()
    {
        _hide?.Dispose();
        _hide = null;
        if (!IsVisible)
        {
            // Hidden = idle: the one safe moment to follow a monitor that came or went.
            _virtualPx = VirtualOf(Screens());
            var px = PixelOf(_virtualPx);
            var safe = X11Overlay.SetClickThrough(this, true) & X11Overlay.SetOpacity(this, 0)
                & X11Overlay.SetOverrideRedirect(this, px, passive: false, topmost: true);
            if (!safe && !SkipPlatformChecksForTests)
            {
                _refused = true;
                Log.Warning("[BackRoom] the platform refused a click-through overlay; room effects stay off the desktop");
                StopAll();
                return false;
            }
            if (SkipPlatformChecksForTests) { Position = px.Position; Width = px.Width; Height = px.Height; }
            try { Show(); } catch (Exception ex) { Log.Debug("[BackRoom] overlay show: {E}", ex.Message); return false; }
            X11Overlay.SetOverrideRedirect(this, px, passive: false, topmost: true);
            X11Overlay.SetOpacity(this, 1);
        }
        X11Overlay.Raise(this);
        foreach (var above in Live.Where(o => o._zRank > _zRank && o.IsVisible).OrderBy(o => o._zRank).ToList())
            X11Overlay.Raise(above);
        if (!_framing)
        {
            _framing = true;
            _lastFrame = 0;
            _frames = new DispatcherTimer(TimeSpan.FromMilliseconds(_frameMs), DispatcherPriority.Render, (_, _) => Tick());
            _frames.Start();
        }
        return true;
    }

    /// <summary>Nothing left to draw: frame loop off, hide after the grace.</summary>
    protected void Sleep()
    {
        StopFrames();
        _hide?.Dispose();
        _hide = DispatcherTimer.RunOnce(() =>
        {
            _hide = null;
            if (_framing) return;
            try { Hide(); } catch (Exception ex) { Log.Debug("[BackRoom] overlay hide: {E}", ex.Message); }
            OnIdleHidden();
            DropCache();
        }, TimeSpan.FromMilliseconds(HideGraceMs));
    }

    private void StopFrames()
    {
        _frames?.Stop();
        _frames = null;
        _framing = false;
    }

    /// <summary>One frame now (the timer's tick; tests call it with a stepped clock).</summary>
    internal void Tick()
    {
        long now = Now();
        long dt = _lastFrame == 0 ? _frameMs : now - _lastFrame;
        _lastFrame = now;
        bool more;
        try { more = Frame(now, dt); }
        catch (Exception ex) { Log.Debug("[BackRoom] overlay frame: {E}", ex.Message); more = false; }
        if (!more) Sleep();
    }

    /// <summary>Panic, run end, exit: every overlay cleared and closed now, nothing waits on a grace.</summary>
    internal static void StopAll()
    {
        void Run()
        {
            foreach (var w in Live.ToList())
            {
                try { w.Halt(); } catch (Exception ex) { Log.Debug("[BackRoom] overlay halt: {E}", ex.Message); }
                w.ForgetPicture();
                w.DropCache();
                w.StopFrames();
                w._hide?.Dispose();
                w._hide = null;
                try { w.Close(); } catch (Exception ex) { Log.Debug("[BackRoom] overlay close: {E}", ex.Message); }
            }
            Live.Clear();
        }
        if (Dispatcher.UIThread.CheckAccess()) Run(); else Dispatcher.UIThread.Post(Run);
    }

    protected static void OnUi(Action a)
    {
        void Run() { try { a(); } catch (Exception ex) { Log.Debug("[BackRoom] overlay: {E}", ex.Message); } }
        if (Dispatcher.UIThread.CheckAccess()) Run(); else Dispatcher.UIThread.Post(Run);
    }

    // ---- pictures ----------------------------------------------------------------------------------

    /// <summary>A decoded loop: every frame the budget kept, played at <see cref="Delay"/> a frame.</summary>
    internal sealed class Loop(string key, List<Bitmap> frames, TimeSpan delay)
    {
        public readonly string Key = key;
        public readonly List<Bitmap> Frames = frames;
        public readonly TimeSpan Delay = delay;
        public void Dispose() { foreach (var f in Frames) f.Dispose(); Frames.Clear(); }
    }

    /// <summary>Decode a local picture off the UI thread through the shared two-permit gate: every frame the budget
    /// keeps (WPF AnimatedWebp.DecodeFrames with maxDim / maxFrames / budget), else (not animated) its first frame at
    /// <paramref name="maxDim"/> wide (WPF DecodeStill). Null when nothing decodes. Never a remote url.</summary>
    internal static (List<Bitmap> Frames, TimeSpan Delay)? DecodeLoop(string path, int maxDim, int maxFrames, double budgetMb, int stillDim = 0)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path)) return null;
        try
        {
            var (frames, delay) = SpiralOverlay.Decode(path, fitLongSide: maxDim, maxFrames: maxFrames,
                maxMemoryBytes: (long)(budgetMb * 1024 * 1024), maxSourcePixels: 4096L * 4096, averageFrameDelay: true);
            if (frames.Count >= 2) return (frames, delay);
            foreach (var f in frames) f.Dispose();
            var still = SpiralOverlay.RunGatedDecode(() =>
            {
                using var fs = File.OpenRead(path);
                return Bitmap.DecodeToWidth(fs, Math.Max(1, stillDim > 0 ? stillDim : maxDim));
            });
            return (new List<Bitmap> { still }, TimeSpan.Zero);
        }
        catch (Exception ex) { Log.Debug("[BackRoom] overlay picture decode: {E}", ex.Message); return null; }
    }

    /// <summary>Plays a loop on an Image: frame 0 now, then the loop at its delay, slowed by gentle speed.</summary>
    internal sealed class Player
    {
        private readonly Image _image;
        private DispatcherTimer? _timer;
        private Loop? _loop;
        private int _index;
        public Player(Image image) => _image = image;
        public Loop? Loop => _loop;

        public void Play(Loop loop, bool slow = false)
        {
            Stop();
            _loop = loop;
            _index = 0;
            _image.Source = loop.Frames[0];
            if (loop.Frames.Count < 2) return;
            var ms = BackRoomOverlayGentle.FrameDelayMs(Math.Max(10, loop.Delay.TotalMilliseconds), slow, GentleVisuals.Speed);
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Render, (_, _) =>
            {
                if (_loop is not { Frames.Count: > 0 } l) return;
                _index = (_index + 1) % l.Frames.Count;
                _image.Source = l.Frames[_index];
            });
            _timer.Start();
        }

        public void Stop()
        {
            _timer?.Stop();
            _timer = null;
            _loop = null;
            _image.Source = null;
        }
    }

    /// <summary>
    /// WPF SetPicture: decode <paramref name="path"/> off the UI thread and play it on <paramref name="player"/>;
    /// <paramref name="onReady"/> runs on the UI thread with true once the first frame is on, false when nothing
    /// decoded. The last decode is kept until the window hides (<see cref="DropCache"/>); a superseded request
    /// throws its frames away.
    /// </summary>
    protected void SetPicture(Player player, string path, int maxDim, int maxFrames, double budgetMb, Action<bool> onReady)
    {
        player.Stop();
        var token = _pictureToken = new object();
        var key = path + "|" + maxDim + "|" + maxFrames + "|" + budgetMb;
        if (_cache is { } hit && hit.Key == key) { player.Play(hit); onReady(true); return; }
        Task.Run(() => DecodeLoop(path, maxDim, maxFrames, budgetMb)).ContinueWith(t => OnUi(() =>
        {
            var decoded = t.IsCompletedSuccessfully ? t.Result : null;
            if (!ReferenceEquals(_pictureToken, token) || !IsAlive)
            {
                if (decoded is { } stale) foreach (var f in stale.Frames) f.Dispose();
                return;
            }
            if (decoded is not { } d) { onReady(false); return; }
            DropCache();
            _cache = new Loop(key, d.Frames, d.Delay);
            player.Play(_cache);
            onReady(true);
        }), TaskScheduler.Default);
    }

    private object? _pictureToken;
    private Loop? _cache;
    /// <summary>False once closed (panic): a late decode must not draw.</summary>
    protected bool IsAlive => Live.Contains(this);
    protected void ForgetPicture() => _pictureToken = null;

    protected void DropCache()
    {
        _cache?.Dispose();
        _cache = null;
    }
}
