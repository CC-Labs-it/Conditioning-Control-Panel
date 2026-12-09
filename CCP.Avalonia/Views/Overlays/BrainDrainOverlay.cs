using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Super;
using SkiaSharp;
namespace ConditioningControlPanel.Avalonia.Views.Overlays;
// WPF OverlayService.cs:456-465,2232-2250,2598-2610,3199-3248,3760-3764: passive blur hosts.
// Windows and Linux (X11 composer, ScreenCast portal) blur off-thread desktop frames; KWin's native blur is the
// fallback where a desktop gives no frames.
internal static class BrainDrainOverlay
{
    private static readonly List<Window> Hosts = new();
    // Each Windows host draws through an UndertowCanvas (WPF BrainDrainLayer.Render): the plain blur, or the
    // Super Undertow lens cut in it while Undertow is lit. The window opacity carries the blur alpha.
    private static readonly Dictionary<Window, (BrainDrainCapturePump Pump, UndertowCanvas Canvas, PixelRect Bounds)> Frames = new();
    private static long _lastUndertowStep;
    private static BeatLoop? FrameBeat;
    private static readonly DispatcherTimer FirstFrameWatchdog = new() { Interval = TimeSpan.FromSeconds(3) };
    private static bool _receivedFrame;
    internal static DateTime LastNoticeUtc = DateTime.MinValue;
    private static void NotifyNoFrames()
    {
        var now = DateTime.UtcNow;
        if (now - LastNoticeUtc < TimeSpan.FromMinutes(5)) return;
        LastNoticeUtc = now;
        App.Notifications.Show(Loc.Get("brain_drain_capture_failed"), NotificationType.Warning, TimeSpan.FromSeconds(12));
    }
    /// <summary>One pump per monitor: Windows shrinks the desktop through GDI; Linux hands the pump this desktop's own
    /// frames (<see cref="DesktopFrames"/>: X11 composed without our overlays, or the ScreenCast portal).</summary>
    internal static Func<PixelRect, TimeSpan, BrainDrainCapturePump?> CreatePump = (bounds, interval) => DesktopFrames.OnWindows()
        ? new BrainDrainCapturePump(bounds, interval)
        : DesktopFrames.Source is { } source ? LinuxPump(source, bounds, interval) : null;

    /// <summary>The Linux frame, blurred on the worker at the pump's sigma as the GDI path blurs its own (WPF CaptureDesktop).</summary>
    private static BrainDrainCapturePump LinuxPump(IDesktopFrameSource source, PixelRect bounds, TimeSpan interval)
    {
        BrainDrainCapturePump? pump = null;
        pump = new BrainDrainCapturePump(() =>
        {
            var frame = source.Capture(bounds, 4);
            if (frame != null && System.Threading.Volatile.Read(ref pump) is { } p)
                BrainDrainCapturePump.Blur(frame.Pixels, frame.Width, frame.Height, p.Sigma);
            if (frame != null) source.Shown(bounds, frame);   // what the host will draw (the Wayland stream sees it)
            return frame;
        }, interval);
        return pump;
    }
    /// <summary>True where the drain draws frames of its own (Windows, and Linux with a frame source). Those frames win over
    /// KWin's blur-behind where both exist, so the picture, the strength curve and the Undertow lens match WPF everywhere;
    /// KWin's blur stays the fallback for a desktop that gives no frames.</summary>
    internal static Func<bool> FramesAvailable = () => DesktopFrames.OnWindows() || DesktopFrames.Available;
    private static Window? _owner;
    private static AppSettings? _settings;
    private static SettingsService? _service;
    private static bool? _clear;
    private static bool _blurUnavailableLogged;
    private static DateTime _retryAfterUtc = DateTime.MinValue; private static int _retrySeconds = 5;
    private static readonly DispatcherTimer Timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private static readonly Func<Window, bool> DefaultPrepare = w => FramesAvailable()
        ? X11Overlay.SetClickThrough(w, true) && DesktopFrames.Adopt(w) : X11Overlay.EnableDesktopBlur(w);
    internal static Func<Window, bool> Prepare = DefaultPrepare;
    internal static Func<bool> CanUseDesktopBlur = () => FramesAvailable() || X11Overlay.HasKwinBlur();
    internal static Func<IReadOnlyList<Window>, IReadOnlyList<BrainDrainKeepClear.BandEntry>> ReadBand = X11Overlay.VisibleOwnBand;
    internal static Action<Control> InvalidateFrame = canvas => canvas.InvalidateVisual();
    /// <summary>True while a host carries captured frames (Windows, and Linux with a frame source), so Super Undertow can
    /// cut its lens in them. KWin's native blur fallback has no frames to cut, so Undertow never lights on it.</summary>
    internal static bool CarriesFrames => Frames.Count > 0;
    /// <summary>The frame canvases, one per monitor (tests and the render proof).</summary>
    internal static IEnumerable<UndertowCanvas> Canvases => Frames.Values.Select(f => f.Canvas);
    // WPF OverlayCaptureAffinity.cs:44-57 swallows a missing exclusion call. X11 and Wayland have no call that keeps one window
    // out of other apps' screen captures, so there the drain shows (our own frames still leave it out, DesktopFrames.Adopt).
    internal static Func<Window, uint, bool> Capture = (w, affinity) => !DesktopFrames.OnWindows() || Win32Overlay.SetCaptureAffinity(w, affinity);
    /// <summary>The blur's alpha. X11 carries it in the window opacity (as Windows does); a Wayland compositor need not
    /// honour an XWayland window's <c>_NET_WM_WINDOW_OPACITY</c> (sway ignores it), so there the canvas draws the frame
    /// at that alpha into a per-pixel transparent window, which every compositor blends.</summary>
    internal static Action<Window, double> Alpha = (w, a) => { if (!PixelAlpha(w.Content, a)) X11Overlay.SetOpacity(w, a); };
    internal static bool PixelAlpha(object? content, double alpha)
    {
        if (!DesktopFrames.PixelAlpha() || content is not UndertowCanvas canvas) return false;
        canvas.Alpha = (byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255);
        InvalidateFrame(canvas);
        return true;
    }
    internal static Action<Window> Raise = w => X11Overlay.Raise(w);
    internal static Action<Window, Window> Below = (w, a) => X11Overlay.InsertBelow(w, a);
    internal static Func<Window, IReadOnlyList<(PixelRect Bounds, double Scaling, bool IsPrimary)>> Screens =
        w => ScreenList.Enumerate(w).Select(s => (s.Bounds, s.Scaling, s.IsPrimary)).ToArray();
    internal static Func<IEnumerable<Window>> OwnWindows = () =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows ?? Array.Empty<Window>();
    internal static Func<Window, IntPtr> Handle = w => w.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
    internal static IReadOnlyList<Window> Active => Hosts;
    internal static bool Polling => Timer.IsEnabled;
    static BrainDrainOverlay()
    {
        Timer.Tick += (_, _) => Reconcile();
        FirstFrameWatchdog.Tick += (_, _) => {
            FirstFrameWatchdog.Stop();
            if (Frames.Count > 0 && !_receivedFrame && DesktopFrames.Pending()) { FirstFrameWatchdog.Start(); return; }   // the share dialog is open
            if (Frames.Count > 0 && !_receivedFrame) NotifyNoFrames();
        };

    }
    internal static void Start(Window owner)
    {
        if (!CoreSession.IsEngineRunning && App.Sessions?.IsRunning != true || App.Sessions?.IsPaused == true)
        { CloseAll(); return; }
        if (!ReferenceEquals(_owner, owner))
        {
            CloseAll(); _owner = owner; owner.Closed += OwnerClosed;
            _service = CoreSettings.Service;
            if (_service != null) _service.CurrentReplaced += SettingsReplaced;
            Timer.Start();
        }
        Reconcile();
    }
    private static void OwnerClosed(object? sender, EventArgs e) => CloseAll();
    private static void SettingsReplaced() => Changed(null, new PropertyChangedEventArgs(null));
    private static void Changed(object? sender, PropertyChangedEventArgs e)
    {
        void Apply() { if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(AppSettings.AllowOverlayCapture)) { _retryAfterUtc = DateTime.MinValue; _retrySeconds = 5; } Reconcile(); }
        if (Dispatcher.UIThread.CheckAccess()) Apply(); else Dispatcher.UIThread.Post(Apply);
    }
    internal static void Reconcile(DateTime? now = null)
    {
        if (_owner == null) return;
        if (!CoreSession.IsEngineRunning && App.Sessions?.IsRunning != true || App.Sessions?.IsPaused == true)
        { CloseAll(); return; }
        var s = CoreSettings.Current; var utcNow = now ?? DateTime.UtcNow;
        var affinity = Win32Overlay.CaptureAffinity(s.AllowOverlayCapture); // WPF OverlayCaptureAffinity.cs:27-28,51.
        if (!ReferenceEquals(s, _settings))
        {
            if (_settings != null) _settings.PropertyChanged -= Changed;
            _settings = s; s.PropertyChanged += Changed;
        }
        if (!BrainDrainVisualPolicy.WantsBlur(s.BrainDrainEnabled, s.BrainDrainBlurStrength))
        { CloseHosts(); _blurUnavailableLogged = false; _retryAfterUtc = DateTime.MinValue; _retrySeconds = 5; return; } // WPF :2247,2577-2579.
        if (ReferenceEquals(Prepare, DefaultPrepare) && !CanUseDesktopBlur())
        {
            CloseHosts();
            if (!_blurUnavailableLogged)
            {
                _blurUnavailableLogged = true;
                Serilog.Log.Information("Brain Drain: compositor blur unavailable on this desktop; skipped");
                NotifyNoFrames();   // the old failure path's rate-limited toast, so the switch is not silently dead
            }
            return;
        }
        _blurUnavailableLogged = false;
        // Hosts built for our own frames, but the desktop has since refused them (the share dialog was cancelled):
        // rebuild on what is left (KWin's blur where there is one).
        if (Frames.Count > 0 && !FramesAvailable()) CloseHosts();
        if (utcNow < _retryAfterUtc) return;
        var screens = Screens(_owner);
        if (screens.Count == 0) { CloseHosts(); NotifyNoFrames(); return; } // WPF OverlayService.cs:2324-2330.
        var targets = screens.Where(x => s.DualMonitorEnabled || x.IsPrimary).ToArray();
        if (targets.Length == 0 && screens.Count > 0) targets = new[] { screens[0] };
        // WPF OverlayService.cs:2985-3023: retain full physical bounds and scaling.
        if (Hosts.Count != targets.Length || Hosts.Where((w, i) => i < targets.Length && (!Equals(w.Tag, targets[i]) || w.Position != targets[i].Bounds.Position)).Any())
        {
            CloseHosts(); _retryAfterUtc = utcNow.AddSeconds(_retrySeconds); _retrySeconds = Math.Min(_retrySeconds * 2, 60); // WPF :3803-3810,3858-3872.
            // WPF BrainDrainLayer.cs:113-116 and PerformanceProfile.cs:111-116.
            var cap = AmbientFxCanvas.Env.CurrentTier switch
            {
                PerformanceTier.Performance => 15,
                PerformanceTier.Balanced => 20,
                _ => 30
            };
            var interval = TimeSpan.FromSeconds(1.0 / Math.Min(s.BrainDrainHighRefresh ? 60 : 30, cap));
            foreach (var screen in targets)
            {
                var b = screen.Bounds; var scale = screen.Scaling > 0 ? screen.Scaling : 1;
                // WPF OverlayService.cs:2786-2830: passive per-screen, transparent, click-through.
                var w = new Window { SystemDecorations = WindowDecorations.None, ShowInTaskbar = false,
                    ShowActivated = false, Focusable = false, IsHitTestVisible = false, CanResize = false,
                    Topmost = true, Background = Brushes.Transparent,
                    TransparencyLevelHint = FramesAvailable() ? new[] { WindowTransparencyLevel.Transparent }
                        : new[] { WindowTransparencyLevel.Blur, WindowTransparencyLevel.Transparent },
                    Tag = screen, Position = b.Position, Width = b.Width / scale, Height = b.Height / scale };
                try
                {
                    if (Capture(w, affinity))
                    {
                        w.Show();
                        if (Capture(w, affinity) && Prepare(w))
                        {
                            Hosts.Add(w);
                            var pump = CreatePump(b, interval);
                            if (pump != null)
                            {
                                var canvas = new UndertowCanvas(b, scale);
                                w.Content = canvas; Frames.Add(w, (pump, canvas, b));
                                FrameBeat ??= new BeatLoop(canvas, _ => PresentFrames()); FrameBeat.Start();
                                if (!FirstFrameWatchdog.IsEnabled) FirstFrameWatchdog.Start();
                            }
                            continue;
                        }
                    }
                    w.Close(); CloseHosts(); Serilog.Log.Warning("Brain Drain: capture protection or compositor blur unavailable"); NotifyNoFrames(); return;
                }
                catch { w.Close(); CloseHosts(); return; }
            }
        }
        // WPF OverlayService.cs:2814-2823,3786: creation, live change and replacement.
        foreach (var w in Hosts) if (!Capture(w, affinity)) { CloseHosts(); _retryAfterUtc = utcNow.AddSeconds(_retrySeconds); _retrySeconds = Math.Min(_retrySeconds * 2, 60); return; } _retryAfterUtc = DateTime.MinValue; _retrySeconds = 5;
        // WPF BrainDrainLayer.cs:240-256: source-space sigma, independent of monitor DPI.
        // WPF Compositor/BrainDrainLayer.cs:296-301, rounded alpha at 1..100 strength; a running pulse rides on top.
        ApplyLook(s);
        // Forced off transition raises the blur again. Ordinary ticks only repair an actual drift.
        if (_clear != s.BrainDrainKeepPicturesClear)
            foreach (var w in Hosts) Raise(w);
        _clear = s.BrainDrainKeepPicturesClear;
        SinkKeepClear();
    }
    internal static bool IsShowing => Hosts.Count > 0;
    private static int? _pulseIntensity;
    private static bool _pulseSlam;
    internal static int? PulseIntensity => _pulseIntensity;
    /// <summary>WPF OverlayService.PulseOverlays (:675-688) and its gentle twin (:747-783): the overlay pulse (gaze
    /// reward) doubles the blur strength, capped at 200, for a second. <paramref name="weight"/> 1 with
    /// <paramref name="slam"/> is WPF BrainDrainLayer.Pulse (boosted blur at full draw alpha); Gentle Visuals eases
    /// the intensity along the envelope on the usual alpha curve; null restores the live setting.</summary>
    internal static void SetPulse(double? weight, bool slam)
    {
        if (weight is not { } k) { _pulseIntensity = null; _pulseSlam = false; }
        else
        {
            int steady = Math.Clamp(CoreSettings.Current.BrainDrainBlurStrength, 1, 100), peak = Math.Min(steady * 2, 200);
            _pulseIntensity = (int)Math.Round(steady + (peak - steady) * Math.Clamp(k, 0, 1));
            _pulseSlam = slam;
        }
        if (Hosts.Count > 0) ApplyLook(CoreSettings.Current);
    }
    private static void ApplyLook(AppSettings s)
    {
        int intensity = _pulseIntensity ?? Math.Clamp(s.BrainDrainBlurStrength, 1, 100);
        foreach (var entry in Frames.Values) entry.Pump.SetBlur(intensity);
        double alpha = _pulseIntensity != null && _pulseSlam ? 1.0 : AlphaFor(intensity);
        foreach (var w in Hosts) Alpha(w, alpha);
        ShownAlpha = alpha;
    }
    /// <summary>The hosts' opacity now (worker threads read it: the Wayland stream takes our host back out with it).</summary>
    internal static volatile float ShownAlphaValue;
    internal static double ShownAlpha { get => ShownAlphaValue; set => ShownAlphaValue = (float)value; }
    internal static double AlphaFor(int intensity) => Math.Round((.10 + .75 * Math.Pow((Math.Clamp(intensity, 1, 100) - 1) / 99.0, .66)) * 255) / 255;
    // WPF OverlayService.cs:3199-3215: sink after the rest of the z-order sweep.
    internal static void SinkKeepClear()
    {
        if (CoreSettings.Current.BrainDrainKeepPicturesClear != true || Hosts.Count == 0) return;
        var windows = OwnWindows().Where(w => w.IsVisible && w.Topmost).ToList();
        windows.AddRange(Hosts.Where(w => !windows.Contains(w)));
        var byHandle = windows.Where(w => Handle(w) != IntPtr.Zero).ToDictionary(Handle);
        var drains = Hosts.Select(Handle).ToHashSet();
        var band = ReadBand(windows).Select(e => e with { Drain = drains.Contains(e.Hwnd) }).ToArray();
        BrainDrainKeepClear.Sink(true, band, (w, a) => Below(byHandle[w], byHandle[a]));
    }
    // The UI only takes completed byte arrays; desktop GDI calls stay on the worker.
    internal static void PresentFrames()
    {
        var fresh = new List<UndertowCanvas>(Frames.Count);
        foreach (var w in Frames.Keys.ToArray())
        {
            var state = Frames[w]; var frame = state.Pump.Take();
            if (frame == null) continue;
            _receivedFrame = true;
            try
            {
                // The pump's buffer goes back to its pool, so the canvas gets its own copy (opaque BGRA, as the pump writes it).
                var image = SKImage.FromPixelCopy(new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Opaque),
                    frame.Pixels, frame.Width * 4);
                if (image == null) continue;
                state.Canvas.SetFrame(image);
                fresh.Add(state.Canvas);
            }
            finally { frame.Dispose(); }
        }
        // WPF BrainDrainLayer.Update: Undertow steps once a tick while the pump runs, and a repaint is due only for
        // a new frame (WPF BrainDrainCapturePump.cs:529 publishes every frame) or a lens that moved (#853).
        bool lens = StepUndertow();
        foreach (var state in Frames.Values)
            if (lens || fresh.Contains(state.Canvas)) InvalidateFrame(state.Canvas);
    }

    /// <summary>One Undertow step on the monitor under the cursor (WPF ScreenWidthAt); true when the lens moved.</summary>
    private static bool StepUndertow()
    {
        if (Frames.Count == 0) return false;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double dt = _lastUndertowStep == 0 ? 1 / 30.0 : Math.Min(0.25, System.Diagnostics.Stopwatch.GetElapsedTime(_lastUndertowStep, now).TotalSeconds);
        _lastUndertowStep = now;
        double width = Frames.Values.First().Bounds.Width;
        if (SuperStageHost.CursorProvider() is { } c)
            foreach (var f in Frames.Values)
                if (f.Bounds.Contains(new PixelPoint(c.X, c.Y))) { width = f.Bounds.Width; break; }
        return UndertowOverlay.Step(dt, width);
    }
    private static void CloseHosts()
    {
        FirstFrameWatchdog.Stop(); _receivedFrame = false;
        FrameBeat?.Stop(); FrameBeat = null;
        foreach (var state in Frames.Values)
        {
            state.Pump.Shutdown(); state.Canvas.SetFrame(null);
        }
        Frames.Clear();
        _lastUndertowStep = 0;
        UndertowOverlay.Stop(); // WPF BrainDrainLayer.ReleaseCaptures -> StopUndertow
        foreach (var w in Hosts) w.Close();
        Hosts.Clear(); _clear = null;
    }
    internal static void CloseAll()
    {
        Timer.Stop(); _blurUnavailableLogged = false; _retryAfterUtc = DateTime.MinValue; _retrySeconds = 5;
        if (_settings != null) _settings.PropertyChanged -= Changed;
        if (_service != null) _service.CurrentReplaced -= SettingsReplaced;
        if (_owner != null) _owner.Closed -= OwnerClosed;
        _settings = null; _service = null; _owner = null;
        CloseHosts();
    }
}
