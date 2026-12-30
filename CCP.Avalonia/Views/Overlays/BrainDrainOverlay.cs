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
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Super;
using ConditioningControlPanel.SuperCore;
using SkiaSharp;
namespace ConditioningControlPanel.Avalonia.Views.Overlays;
// WPF OverlayService.cs:456-465,2232-2250,2598-2610,3199-3248,3760-3764: passive blur hosts.
// Windows and Linux (X11 composer, ScreenCast portal) blur and melt off-thread desktop frames; KWin's native blur is
// the fallback where a desktop gives no frames.
// ONE drain, as WPF's OverlayService keeps it (:23-42, :1101-1106, :1213-1251, :1291-1296): the player's own
// feature, timed holds (a Brain Drain bubble pop, the keyword trigger, a Deeper timed effect) and one sustained
// Deeper band all share the same hosts; the melt flag is fixed for one run (WPF StartBrainDrainBlur :2336-2341).
internal static class BrainDrainOverlay
{
    private static readonly List<Window> Hosts = new();
    // Each Windows host draws through an UndertowCanvas (WPF BrainDrainLayer.Render): the plain blur, or the
    // Super Undertow lens cut in it while Undertow is lit. The window opacity carries the blur alpha.
    private static readonly Dictionary<Window, (BrainDrainCapturePump Pump, UndertowCanvas Canvas, PixelRect Bounds)> Frames = new();
    private static long _lastUndertowStep;
    private static BeatLoop? FrameBeat;
    private static readonly DispatcherTimer FirstFrameWatchdog = new() { Interval = TimeSpan.FromSeconds(3) };
    private static readonly HashSet<PixelRect> ReceivedFrames = new();
    private static readonly Dictionary<PixelRect, FrameStart> PortalFallbacks = new();
    private static IDesktopFrameSource? _portalSource;
    private static bool _meltEnabled, _undertowEnabled;
    internal static DateTime LastNoticeUtc = DateTime.MinValue;
    private static long _frameStart;
    private static void NotifyNoFrames(string cause, bool shareDependent = false, bool shareMismatch = false)
    {
        Serilog.Log.Information("Brain Drain: no frames after {Seconds:F2}s ({Cause})",
            System.Diagnostics.Stopwatch.GetElapsedTime(_frameStart).TotalSeconds, cause);
        // A cancelled portal can race the watchdog before the KWin fallback takes over.
        if (shareDependent && DesktopFrames.ShareRefused) return;
        var now = DateTime.UtcNow;
        if (now - LastNoticeUtc < TimeSpan.FromMinutes(5)) return;
        LastNoticeUtc = now;
        App.Notifications.Show(Loc.Get(shareMismatch ? "brain_drain_share_mismatch" : "brain_drain_capture_failed"),
            NotificationType.Warning, TimeSpan.FromSeconds(12));
    }
    /// <summary>The run's fixed look handed to a pump: the tier's downscale and the melt flag.</summary>
    /// <param name="NoiseShort">The melt's noise cell basis: the run's first monitor's capture short edge (WPF slots[0]).</param>
    internal readonly record struct PumpLook(int Downscale, bool Melt, int NoiseShort = 0);
    /// <summary>One frame source per monitor. Windows grabs the desktop through GDI; Linux hands the pump this desktop's
    /// own frames (<see cref="DesktopFrames"/>: X11 composed without our overlays, or the ScreenCast portal), and the
    /// pump blurs and melts what it hands over (Core <c>BrainDrainFrameFx</c>).</summary>
    internal static Func<PixelRect, TimeSpan, PumpLook, BrainDrainCapturePump?> CreatePump = (bounds, interval, look) => DesktopFrames.OnWindows()
        ? new BrainDrainCapturePump(bounds, interval, look.Downscale, look.Melt, look.NoiseShort)
        // A refused portal retains its source. A pump here would rebuild the KWin fallback every tick.
        : DesktopFrames.Source is { Usable: true } source
            ? new BrainDrainCapturePump(() => source.Capture(bounds, look.Downscale), interval, look.Downscale, look.Melt, look.NoiseShort)
            : null;
    /// <summary>True where the drain draws frames of its own (Windows, and Linux with a frame source). Those frames win over
    /// KWin's blur-behind where both exist, so the picture, the melt, the strength curve and the Undertow lens match WPF
    /// everywhere; KWin's blur stays the fallback for a desktop that gives no frames, and is preferred on Wayland when
    /// neither Melting mode nor Super Undertow needs captured frames (avoiding ScreenCast unblend artifacts).</summary>
    private static readonly Func<bool> DefaultFramesAvailable = () => DesktopFrames.OnWindows() || DesktopFrames.Available;
    internal static Func<bool> FramesAvailable = DefaultFramesAvailable;
    /// <summary>True when KWin's compositor-native blur-behind is advertised (tests swap it).</summary>
    internal static Func<bool> KwinBlurAvailable = X11Overlay.HasKwinBlur;
    /// <summary>True when Super Undertow needs captured frames to cut its sharp cursor lens (tests swap it).</summary>
    internal static Func<bool> UndertowNeedsFrames = () =>
    {
        try
        {
            return RunOnStage && SuperBase.UndertowLit(SuperAccess.IsOn(SuperEffect.Undertow),
                SuperAccess.IsSelected(SuperEffect.Undertow), LentActive);
        }
        catch { return false; }
    };
    /// <summary>Prefer KWin's native compositor blur on Wayland when neither Melt nor Undertow needs frames,
    /// OR whenever HDR is active: KWin's native blur runs inside KWin's own linear HDR compositor with true HDR
    /// color fidelity, zero ScreenCast unblend feedback, and zero capture CPU cost.</summary>
    internal static bool PreferKwinBlur(FrameSession session, bool melt, Func<bool> nativeAvailable, Func<bool> undertowNeedsFrames)
        => PreferKwinBlur(session, melt, nativeAvailable, undertowNeedsFrames, hdrActive: false);

    internal static bool PreferKwinBlur(FrameSession session, bool melt, Func<bool> nativeAvailable, Func<bool> undertowNeedsFrames, bool hdrActive)
        => session == FrameSession.Wayland && nativeAvailable() && (hdrActive || (!melt && !undertowNeedsFrames()));

    /// <summary>True when a fullscreen mandatory video covers <paramref name="monitor"/> above the drain host
    /// (Updated on the UI thread by <see cref="FollowStage"/> and read atomically by the capture pump).</summary>
    private static volatile PixelRect[] _videoCoveredMonitors = Array.Empty<PixelRect>();

    internal static bool IsCoveredByFullscreenVideo(PixelRect monitor)
    {
        var covered = _videoCoveredMonitors;
        for (int i = 0; i < covered.Length; i++)
            if (covered[i] == monitor || covered[i].Intersects(monitor)) return true;
        return false;
    }

    private static void UpdateVideoOcclusion()
    {
        if (SharedOverlayHost.DeeperOverlayBandActive)
        {
            _videoCoveredMonitors = Array.Empty<PixelRect>();
            return;
        }
        var videos = SharedOverlayHost.Anchors();
        if (videos.Count == 0 || Hosts.Count == 0)
        {
            _videoCoveredMonitors = Array.Empty<PixelRect>();
            return;
        }
        List<PixelRect>? covered = null;
        foreach (var h in Hosts)
        {
            var mb = TargetBounds(h);
            if (mb.Width <= 0 || mb.Height <= 0) continue;
            foreach (var v in videos)
            {
                if (!v.IsVisible) continue;
                var scale = v.RenderScaling > 0 ? v.RenderScaling : 1.0;
                int vw = (int)Math.Round(v.Bounds.Width * scale);
                int vh = (int)Math.Round(v.Bounds.Height * scale);
                // Fullscreen / near-fullscreen video (>= 80% of monitor in both dimensions) occludes the drain.
                if (vw >= mb.Width * 0.8 && vh >= mb.Height * 0.8)
                {
                    var vr = new PixelRect(v.Position.X, v.Position.Y, vw, vh);
                    if (vr.Intersects(mb))
                    {
                        (covered ??= new()).Add(mb);
                        break;
                    }
                }
            }
        }
        _videoCoveredMonitors = covered == null ? Array.Empty<PixelRect>() : covered.ToArray();
    }
    private static bool? _runUseFrames;
    private static bool ActiveUseFrames(Window w) => (_runUseFrames ?? FramesAvailable()) && !PortalFallbacks.ContainsKey(TargetBounds(w));
    private static Window? _owner;
    private static AppSettings? _settings;
    private static SettingsService? _service;
    private static bool? _clear;
    private static bool _blurUnavailableLogged;
    private static DateTime _retryAfterUtc = DateTime.MinValue; private static int _retrySeconds = 5;
    private static readonly DispatcherTimer Timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private static readonly Func<Window, bool> DefaultPrepare = w => ActiveUseFrames(w)
        ? X11Overlay.SetClickThrough(w, true)
            && (DesktopFrames.OnWindows() || w.ActualTransparencyLevel != WindowTransparencyLevel.None)
            && DesktopFrames.Adopt(w)
        : X11Overlay.EnableDesktopBlur(w);
    internal static Func<Window, bool> Prepare = DefaultPrepare;
    // XWayland must see an empty input region on the first map, including KWin's managed blur.
    // Keep the post-show checks for capture protection, transparency and frame adoption.
    internal static Func<Window, bool> PrepareInput = w => DesktopFrames.OnWindows() || X11Overlay.SetClickThrough(w, true);
    private static readonly Func<bool> DefaultCanUseDesktopBlur = () => (!DesktopFrames.OnWindows() && KwinBlurAvailable()) || FramesAvailable();
    internal static Func<bool> CanUseDesktopBlur = DefaultCanUseDesktopBlur;
    private static bool _nativeBlurFailed;
    /// <summary>Whether a drain can come up on this desktop at all (frames, or the desktop's own blur).</summary>
    internal static bool CanShow => !ReferenceEquals(Prepare, DefaultPrepare) || CanUseDesktopBlur();
    internal static Func<IReadOnlyList<Window>, IReadOnlyList<BrainDrainKeepClear.BandEntry>> ReadBand = X11Overlay.VisibleOwnBand;
    internal static Action<Control> InvalidateFrame = canvas => canvas.InvalidateVisual();
    /// <summary>True while a host carries captured frames (Windows, and Linux with a frame source), so Super Undertow can
    /// cut its lens in them. KWin's native blur fallback has no frames to cut, so Undertow never lights on it.</summary>
    internal static bool CarriesFrames => Frames.Count > 0;
    /// <summary>The frame canvases, one per monitor (tests and the render proof).</summary>
    internal static IEnumerable<UndertowCanvas> Canvases => Frames.Values.Select(f => f.Canvas);
    // WPF OverlayCaptureAffinity.cs:44-57 swallows a missing exclusion call: "the API is unavailable before Windows 10
    // 2004, where the historical behaviour was already visible in captures". X11 and Wayland have no call that leaves
    // one window out of a screen capture (no X11 extension or EWMH property; the Wayland ext_surface_capture_control
    // proposal and KWin's ExcludeFromCapture are unmerged), so there the drain shows and is visible in captures, as WPF
    // on a Windows without the call. Windows keeps the protect-before-show order below.
    internal static readonly Func<Window, uint, bool> DefaultCapture = (w, affinity) => !DesktopFrames.OnWindows() || Win32Overlay.SetCaptureAffinity(w, affinity);
    internal static Func<Window, uint, bool> Capture = DefaultCapture;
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
    /// <summary>Before Show, off Windows with frames of its own: the drain host goes override-redirect like the stage.
    /// Under a reparenting WM a managed window's raise only restacks its frame among other managed frames, so it never
    /// climbs over an override-redirect stage the app raised itself (seen on openbox: words, stage, then the drain),
    /// and WPF's drain sits over the whole host. The X11 composer leaves every ccp-overlay window out of the frames.
    /// The KWin blur fallback keeps its managed window, which KWin's blur-behind decorates.</summary>
    internal static Func<Window, PixelRect, bool> Unmanage = (w, bounds) =>
        DesktopFrames.OnWindows() || !ActiveUseFrames(w) || X11Overlay.SetOverrideRedirect(w, bounds);
    internal static Action<Window> Raise = w => X11Overlay.Raise(w);
    internal static Action<Window, Window> Below = (w, a) => X11Overlay.InsertBelow(w, a);
    /// <summary>WPF ReassertOne PinBelowVideo: directly under the video on the drain's own monitor.</summary>
    internal static Func<Window, IReadOnlyList<Window>, bool> UnderVideo = X11Overlay.StackBelow;
    internal static Func<Window, IReadOnlyList<(PixelRect Bounds, double Scaling, bool IsPrimary)>> Screens =
        w => ScreenList.Enumerate(w).Select(s => (s.Bounds, s.Scaling, s.IsPrimary)).ToArray();
    internal static Func<IEnumerable<Window>> OwnWindows = () =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows ?? Array.Empty<Window>();
    internal static Func<Window, IntPtr> Handle = w => w.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
    internal static IReadOnlyList<Window> Active => Hosts;
    internal static PixelRect TargetBounds(Window host) =>
        host.Tag is (PixelRect bounds, double, bool) ? bounds : default;
    internal static bool Polling => Timer.IsEnabled;

    // ---- EMI Desk (WPF OverlayService.cs:2362-2363 brainDrainOn, :2672-2679 brainDrainOff) ----
    /// <summary>The desk's Fire (a seam: tests record the moments).</summary>
    internal static Action<string, object?> EmiFire = (moment, ctx) => Views.Windows.EmiDesk.EmiDeskService.Instance.Fire(moment, ctx);
    internal static Func<DateTime> EmiUtcNow = () => DateTime.UtcNow;
    private static DateTime _emiOnSinceUtc = DateTime.MinValue;
    /// <summary>WPF StartBrainDrainBlur past its silent gate: every start request the user sees (the player's own
    /// drain coming up, a timed or Deeper drain, one riding a drain already up), stamped once per run.</summary>
    internal static void NoteEmiOn(int intensity, bool melt)
    {
        try { EmiFire("brainDrainOn", new { n = intensity, melt }); } catch (Exception ex) { Serilog.Log.Debug(ex, "[EmiDesk] brainDrainOn failed"); }
        if (_emiOnSinceUtc == DateTime.MinValue) _emiOnSinceUtc = EmiUtcNow();
    }
    /// <summary>WPF StopBrainDrainBlur: gated on the run stamp, so stops that never had a start stay silent.</summary>
    internal static void NoteEmiOff()
    {
        if (_emiOnSinceUtc == DateTime.MinValue) return;
        int minutes = Math.Max(0, (int)(EmiUtcNow() - _emiOnSinceUtc).TotalMinutes);
        _emiOnSinceUtc = DateTime.MinValue;
        try { EmiFire("brainDrainOff", new { minutes }); } catch (Exception ex) { Serilog.Log.Debug(ex, "[EmiDesk] brainDrainOff failed"); }
    }

    // ---- the run (WPF OverlayService.StartBrainDrainBlur / BrainDrainLayer.Start) ----
    private static bool? _runMelt;          // fixed for one run, null while no run
    private static bool? _runOnStage;       // the route, fixed for one run: WPF reads UseCompositor once per StartBrainDrainBlur
    /// <summary>WPF StartBrainDrainBlur (OverlayService.cs:2399-2470) picks its route once per run: with the "Unified
    /// overlay renderer" switch on the compositor <c>BrainDrainLayer</c> (the melt and Super Undertow live only there,
    /// BrainDrainLayer.cs:399-400), off the legacy per-monitor window, a plain blur that ignores the melt flag (:2336-2341)
    /// and has no lens. This run's route, or the switch when no run is up.</summary>
    internal static bool RunOnStage => _runOnStage ?? UnifiedRenderer.On;
    private static int _adHocIntensity = 50; // strength a timed or sustained drain started the run at (WPF opacity x 100)
    private static int? _rampIntensity;     // WPF _rampBrainDrainOpacity: a Deeper band holds the strength
    private static int _timedHolds;         // WPF _timedBrainDrainHolds
    private static bool _sustained;         // WPF _sustainedBrainDrainHeld
    private static int _holdGeneration;
    private static readonly List<IDisposable> HoldTimers = new();
    /// <summary>The melt flag of the drain on screen (null when none).</summary>
    internal static bool? RunMelt => Hosts.Count > 0 ? _runMelt : null;
    /// <summary>WPF TimedBrainDrainActive: a timed drain is in flight.</summary>
    internal static bool TimedActive => _timedHolds > 0;
    /// <summary>WPF LentBrainDrainActive: a drain lent by a bubble's timer or a Deeper band (Super Undertow rides it).</summary>
    internal static bool LentActive => _timedHolds > 0 || _sustained;
    internal static bool SustainedHeld => _sustained;
    /// <summary>The strength the drain draws at now (tests and the render proof).</summary>
    internal static int LiveIntensity => Intensity(CoreSettings.Current);
    private static bool EngineLive => (CoreSession.IsEngineRunning || App.Sessions?.IsRunning == true) && App.Sessions?.IsPaused != true;
    private static bool BaseWants(AppSettings s) => EngineLive
        && BrainDrainVisualPolicy.WantsBlur(s.BrainDrainEnabled, s.BrainDrainBlurStrength, s.BrainDrainDisableVisualBlur);

    // ---- Gentle Visuals (WPF BrainDrainLayer.GentleFades => true, BaseLayer :67-104): fade in and out ----
    private static double _fade = 1;
    private static bool _fadingOut;
    private static long _fadeStamp;
    // The fade rides the shared 30 fps beat on the drain's own host window (BeatLoop, AmbientBeatLoopsTests ratchet),
    // never a free-running 33 ms timer. The hosts are never activated, so the beat runs unfocused.
    private static BeatLoop? FadeBeat;
    internal static double FadeAlpha => _fade;
    internal static bool FadingOut => _fadingOut;

    static BrainDrainOverlay()
    {
        Timer.Tick += (_, _) => Reconcile();
        FirstFrameWatchdog.Tick += (_, _) => CheckFirstFrames();
    }

    internal static void CheckFirstFrames()
    {
        FirstFrameWatchdog.Stop();
        if (Frames.Count == 0 || _fadingOut) return;
        if (DesktopFrames.Session != FrameSession.Wayland || DesktopFrames.Source is not { } source)
        {
            if (ReceivedFrames.Count == 0) NotifyNoFrames("first frame timeout", shareDependent: true);
            return;
        }
        if (!source.Usable) { Reconcile(); return; }
        // A busy UI thread can delay the presentation beat past the watchdog tick.
        PresentFrames();
        bool fallback = false, mismatch = false, waiting = false;
        foreach (var state in Frames.Values)
        {
            if (ReceivedFrames.Contains(state.Bounds)) continue;
            var status = source.Startup(state.Bounds);
            if (status == FrameStart.Waiting || (status != FrameStart.Unshared && IsCoveredByFullscreenVideo(state.Bounds)))
            { waiting = true; continue; }
            Serilog.Log.Information("Brain Drain: first frame missing on target {Bounds}, portal status {Status}", state.Bounds, status);
            PortalFallbacks[state.Bounds] = status;
            mismatch |= status == FrameStart.Unshared;
            fallback = true;
        }
        if (fallback)
        {
            NotifyNoFrames(mismatch ? "requested monitor not shared" : "first frame timeout", shareDependent: true, shareMismatch: mismatch);
            RecreateHosts();
        }
        else if (waiting) FirstFrameWatchdog.Start();
    }

    private static void RetryPortal()
    {
        DesktopFrames.RetryMissingPortal();
        if (DesktopFrames.Source is not { } source) return;
        if (source.Usable && PortalFallbacks.Count == 0) return;
        // Retire any surviving pumps as well. A new selection can revoke a previously shared display.
        TearDownHosts();
        source.RetryCapture(PortalFallbacks.ContainsValue(FrameStart.Unshared));
        PortalFallbacks.Clear();
        _retryAfterUtc = DateTime.MinValue;
    }

    private static void StopPortal()
    {
        _portalSource?.StopCapture();
        _portalSource = null;
    }

    internal static void Start(Window owner)
    {
        if (!CoreSession.IsEngineRunning && App.Sessions?.IsRunning != true || App.Sessions?.IsPaused == true)
        { CloseAll(); return; }
        if (!ReferenceEquals(_owner, owner))
        {
            if (!LentActive) CloseAll();   // a lent drain keeps running under the new owner
            Adopt(owner);
        }
        Reconcile();
    }
    private static void OwnerClosed(object? sender, EventArgs e) => CloseAll();
    private static void SettingsReplaced() => Changed(null, new PropertyChangedEventArgs(null));
    private static void Changed(object? sender, PropertyChangedEventArgs e)
    {
        void Apply()
        {
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(AppSettings.AllowOverlayCapture)) { _retryAfterUtc = DateTime.MinValue; _retrySeconds = 5; }
            if (CoreSettings.Current.BrainDrainDisableVisualBlur && BubblePayloadHost.MeltActive)
                BubblePayloadHost.StopMelt();
            if (e.PropertyName == nameof(AppSettings.BrainDrainMeltEnabled))
            {
                bool enabled = CoreSettings.Current.BrainDrainMeltEnabled;
                if (enabled && !_meltEnabled) RetryPortal();
                _meltEnabled = enabled;
            }
            if (e.PropertyName == nameof(AppSettings.SuperModes))
            {
                bool enabled = SuperAccess.IsSwitchedOn(SuperEffect.Undertow);
                if (enabled && !_undertowEnabled) RetryPortal();
                _undertowEnabled = enabled;
            }
            Reconcile();
        }
        if (Dispatcher.UIThread.CheckAccess()) Apply(); else Dispatcher.UIThread.Post(Apply);
    }

    private static Window? OwnerFor(Visual? host) =>
        _owner ?? (host == null ? null : TopLevel.GetTopLevel(host) as Window)
        ?? (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    private static void Adopt(Window owner)
    {
        if (ReferenceEquals(_owner, owner)) return;
        if (_owner != null) _owner.Closed -= OwnerClosed;
        _owner = owner; owner.Closed += OwnerClosed;
        if (_service == null) { _service = CoreSettings.Service; if (_service != null) _service.CurrentReplaced += SettingsReplaced; }
        Timer.Start();
    }

    /// <summary>A timed or sustained drain asks for the run: it starts one with its own strength and melt flag, or
    /// rides the drain already up (WPF StartBrainDrainBlur early-returns on a live drain).</summary>
    private static void BeginLent(Window owner, int intensity, bool melt)
    {
        Adopt(owner);
        if (_fadingOut)
        {
            // A drain called back mid fade-out (WPF StopBrainDrainBlur left the layer fading, then StartBrainDrainBlur ->
            // BrainDrainLayer.Start): the run picks the new variant and strength on fresh pumps (Start's StopPump and new
            // pump), the hosts and their last frame stay, and the fade climbs back from where it stands (BaseLayer
            // SetActive: "a re-show mid fade-out climbs from where it is"), never from nothing.
            _fadingOut = false;
            _runMelt = melt;
            _runOnStage = UnifiedRenderer.On;   // a fresh StartBrainDrainBlur reads the route again
            _adHocIntensity = Math.Clamp(intensity, 1, 200);
            RearmPumps();
            NoteEmiOn(_adHocIntensity, melt);   // WPF fires brainDrainOn on every start; the fade-out fired brainDrainOff
            StartFade();
        }
        else if (Hosts.Count == 0)
        {
            _runMelt = melt;
            _runOnStage = UnifiedRenderer.On;
            _adHocIntensity = Math.Clamp(intensity, 1, 200);
        }
    }

    /// <summary>The capture interval and fixed look for a run on the current tier (WPF BrainDrainLayer.Start :128-134).</summary>
    private static (TimeSpan Interval, PumpLook Look) RunLook(AppSettings s)
    {
        var tier = AmbientFxCanvas.Env.CurrentTier;
        int downscale = BrainDrainLook.Downscale(tier);
        return (TimeSpan.FromSeconds(1.0 / BrainDrainLook.Fps(tier, s.BrainDrainHighRefresh)),
            new PumpLook(downscale, _runMelt == true && RunOnStage, _firstMonitor is { } m ? NoiseShortFor(m, downscale) : 0));
    }

    // The run's first target monitor: WPF's one pump sizes the melt noise off its first slot for every monitor.
    private static PixelRect? _firstMonitor;

    /// <summary>WPF BrainDrainCapturePump.CreateSlot (:379-380) then EnsureNoiseTile (:659): the first monitor's capture is
    /// 1/downscale of it in even sizes, at least 2 px, and its short edge sizes the noise cells.</summary>
    internal static int NoiseShortFor(PixelRect monitor, int downscale)
    {
        int d = Math.Max(1, downscale);
        return Math.Min(Math.Max(2, (monitor.Width / d) & ~1), Math.Max(2, (monitor.Height / d) & ~1));
    }

    /// <summary>New pumps on the live hosts for the run's look (WPF BrainDrainLayer.Start: StopPump, then a new pump);
    /// a host whose source cannot give a new pump keeps the one it has.</summary>
    private static void RearmPumps()
    {
        var (interval, look) = RunLook(CoreSettings.Current);
        foreach (var w in Frames.Keys.ToArray())
        {
            var state = Frames[w];
            if (CreatePump(state.Bounds, interval, look) is not { } pump) continue;
            state.Pump.Shutdown();
            Frames[w] = (pump, state.Canvas, state.Bounds);
        }
    }

    /// <summary>WPF OverlayService.ShowOverlayTimed "braindrain" / "braindrain_melt" (:1009-1010, :1101-1106,
    /// :1178-1188): one more timed hold on the drain, released after <paramref name="durationMs"/>. False when
    /// this desktop has no drain to show (the caller then uses the veil).</summary>
    internal static bool ShowTimed(Visual? host, int intensity, bool melt, int durationMs)
    {
        if (CoreSettings.Current.BrainDrainDisableVisualBlur) return false;
        if (!CanShow || OwnerFor(host) is not { } owner) return false;
        // WPF fires brainDrainOn on every StartBrainDrainBlur, a request that rides a live drain included.
        if (Hosts.Count > 0 && !_fadingOut) NoteEmiOn(intensity, melt);
        BeginLent(owner, intensity, melt);
        _timedHolds++;
        var generation = _holdGeneration;
        IDisposable? timer = null;
        timer = DispatcherTimer.RunOnce(() =>
        {
            if (timer != null) HoldTimers.Remove(timer);
            if (generation != _holdGeneration) return;
            if (_timedHolds > 0) _timedHolds--;
            Reconcile();
        }, TimeSpan.FromMilliseconds(Math.Max(50, durationMs)));
        HoldTimers.Add(timer);
        Reconcile();
        if (Hosts.Count > 0) return true;
        // Nothing came up (refused host, backoff): drop the hold so it never blocks a later drain.
        _timedHolds--; HoldTimers.Remove(timer); timer.Dispose();
        return false;
    }

    /// <summary>WPF ShowOverlaySustained (:1213-1251): a Deeper band holds the drain with no timer; the hold counts
    /// only when a drain actually showed, and parks the strength so the settings sync leaves the band alone.</summary>
    internal static bool HoldSustained(Visual? host, int intensity, bool melt)
    {
        if (CoreSettings.Current.BrainDrainDisableVisualBlur) return false;
        if (!CanShow || OwnerFor(host) is not { } owner) return false;
        bool wasUp = Hosts.Count > 0 && !_fadingOut;
        if (wasUp) NoteEmiOn(intensity, melt);   // WPF ShowOverlaySustained -> StartBrainDrainBlur, as ShowTimed
        int current = wasUp ? SteadyIntensity(CoreSettings.Current) : Math.Clamp(intensity, 1, 200);
        BeginLent(owner, intensity, melt);
        _sustained = true;
        Reconcile();
        _sustained = Hosts.Count > 0;
        if (_sustained) _rampIntensity = current;
        return _sustained;
    }

    /// <summary>WPF SetSustainedOverlayOpacity "braindrain" (:1340-1346): a band's ramp moves the strength of a live
    /// hold and never reopens a released one.</summary>
    internal static bool RampSustained(int intensity)
    {
        if (!_sustained || Hosts.Count == 0) return false;
        _rampIntensity = Math.Clamp(intensity, 1, 200);
        if (_pulseIntensity != null && _pulseSlam) { _pulseIntensity = null; _pulseSlam = false; _pulseYielded = true; }
        ApplyLook(CoreSettings.Current);
        return true;
    }

    /// <summary>WPF HideOverlaySustained (:1291-1296): drop the band's hold and its ramp; the drain stays while
    /// a timed hold or the player's own feature still owns it.</summary>
    internal static void ReleaseSustained()
    {
        _sustained = false;
        _rampIntensity = null;
        Reconcile();
    }

    private static int Intensity(AppSettings s) => _pulseIntensity ?? SteadyIntensity(s);
    /// <summary>WPF _currentBrainDrainIntensity: the band's ramp while one holds the drain, else the strength.</summary>
    private static int SteadyIntensity(AppSettings s) => _rampIntensity
        ?? (BaseWants(s) ? Math.Clamp(s.BrainDrainBlurStrength, 1, 100) : _adHocIntensity);
    internal static void Reconcile(DateTime? now = null)
    {
        if (_owner == null) return;
        if (!EngineLive && !LentActive)
        { if (Hosts.Count > 0 && !_fadingOut) BeginFadeOut(); else if (Hosts.Count == 0) CloseAll(); return; }
        var s = CoreSettings.Current; var utcNow = now ?? DateTime.UtcNow;
        var affinity = Win32Overlay.CaptureAffinity(s.AllowOverlayCapture); // WPF OverlayCaptureAffinity.cs:27-28,51.
        if (!ReferenceEquals(s, _settings))
        {
            if (_settings != null) _settings.PropertyChanged -= Changed;
            _settings = s; s.PropertyChanged += Changed;
            _meltEnabled = s.BrainDrainMeltEnabled;
            _undertowEnabled = SuperAccess.IsSwitchedOn(SuperEffect.Undertow);
        }
        if (s.BrainDrainDisableVisualBlur)
        {
            StopPortal();
            if (Hosts.Count > 0 || _fadingOut) EndRun();
            if (BubblePayloadHost.MeltActive) BubblePayloadHost.StopMelt();
            _blurUnavailableLogged = false; _retryAfterUtc = DateTime.MinValue; _retrySeconds = 5;
            return;
        }
        bool baseWants = BaseWants(s);
        if (!baseWants && !LentActive)
        { BeginFadeOut(); _blurUnavailableLogged = false; _retryAfterUtc = DateTime.MinValue; _retrySeconds = 5; return; } // WPF :2247,2577-2579, :3991.
        // A pump's variant is fixed. Check when the player owns it again, including a settings
        // replacement, a failed host awaiting retry or a change made during a timed hold.
        if (!LentActive && _runMelt is { } previous && previous != s.BrainDrainMeltEnabled)
        {
            EndRun(keepShare: true);   // The next look may still need the same pending grant.
            _retryAfterUtc = DateTime.MinValue;
            _retrySeconds = 5;
        }
        if (_fadingOut) { _fadingOut = false; StartFade(); }   // wanted again before the fade finished
        if (Hosts.Count == 0) _frameStart = System.Diagnostics.Stopwatch.GetTimestamp();
        bool? kwin = null;
        bool NativeAvailable() => kwin ??= !DesktopFrames.OnWindows() && KwinBlurAvailable();
        bool CanBlur() => ReferenceEquals(CanUseDesktopBlur, DefaultCanUseDesktopBlur)
            ? NativeAvailable() || FramesAvailable() : CanUseDesktopBlur();
        if (ReferenceEquals(Prepare, DefaultPrepare) && !CanBlur())
        {
            EndRun();
            if (!_blurUnavailableLogged)
            {
                _blurUnavailableLogged = true;
                Serilog.Log.Information("Brain Drain: compositor blur unavailable on this desktop; skipped");
                NotifyNoFrames("compositor blur unavailable", shareDependent: true);
            }
            return;
        }
        _blurUnavailableLogged = false;
        // Hosts built for our own frames, but the desktop has since refused them (the share dialog was cancelled):
        // rebuild on what is left (KWin's blur where there is one).
        if (Frames.Count > 0 && !FramesAvailable()) TearDownHosts();
        if (utcNow < _retryAfterUtc) return;
        var screens = Screens(_owner);
        if (screens.Count == 0) { EndRun(); NotifyNoFrames("no screens"); return; } // WPF OverlayService.cs:2324-2330.
        // WPF BrainDrainLayer.GetTargetScreens (:589-598): the global "Show content on" pick (all, primary, or one pinned monitor).
        var primary = Math.Max(0, screens.ToList().FindIndex(x => x.IsPrimary));
        var targets = PinkFilterOverlay.ResolveScreenIndices(Services.UI.MonitorTarget.FollowGlobal, s.GlobalTargetMonitor,
            s.DualMonitorEnabled, screens.Count, primary).Select(i => screens[i]).ToArray();
        if (targets.Length == 0 && screens.Count > 0) targets = new[] { screens[0] };
        bool fresh = Hosts.Count == 0 && !_recreating;
        _runMelt ??= s.BrainDrainMeltEnabled;   // a run the player's own feature starts takes the Melting switch
        _runOnStage ??= UnifiedRenderer.On;
        _firstMonitor = targets.Length > 0 ? targets[0].Bounds : null;
        // WPF BrainDrainLayer.cs:128-134 and PerformanceProfile.cs:111-126: capture rate and downscale per tier.
        var (interval, look) = RunLook(s);
        bool preferKwin = !_nativeBlurFailed && ReferenceEquals(FramesAvailable, DefaultFramesAvailable)
            && PreferKwinBlur(DesktopFrames.Session, look.Melt, NativeAvailable, UndertowNeedsFrames, HdrDisplayProbe.IsAnyHdrActive);
        bool useFrames = !preferKwin && FramesAvailable();
        var source = useFrames && DesktopFrames.Session == FrameSession.Wayland ? DesktopFrames.Source : null;
        if (!ReferenceEquals(_portalSource, source)) { StopPortal(); _portalSource = source; }
        var portal = source as PortalFrameSource;
        bool topologyChanged = portal?.SetMonitors(screens.Select(sc => sc.Bounds)) == true;
        if (useFrames && PortalFallbacks.Count != 0 && (_nativeBlurFailed || !NativeAvailable()))
        {
            // No compositor blur on this desktop. Keep the granted monitors and close the empty hosts.
            targets = targets.Where(t => !PortalFallbacks.ContainsKey(t.Bounds)).ToArray();
            if (targets.Length == 0) { if (Hosts.Count > 0) TearDownHosts(); return; }
        }
        // WPF OverlayService.cs:2985-3023: retain full physical bounds and scaling.
        if (topologyChanged) HdrDisplayProbe.InvalidateCache();
        if (topologyChanged || Hosts.Count != targets.Length || _runUseFrames != useFrames || Hosts.Where((w, i) => i < targets.Length && (!Equals(w.Tag, targets[i]) || w.Position != targets[i].Bounds.Position)).Any())
        {
            TearDownHosts(); _retryAfterUtc = utcNow.AddSeconds(_retrySeconds); _retrySeconds = Math.Min(_retrySeconds * 2, 60); // WPF :3803-3810,3858-3872.
            _runUseFrames = useFrames;
            if (portal != null)
                Serilog.Log.Information("Brain Drain: ScreenCast targets [{Targets}], displays [{Displays}]",
                    string.Join(", ", targets.Select(t => t.Bounds)), string.Join(", ", screens.Select(sc => sc.Bounds)));
            foreach (var screen in targets)
            {
                var b = screen.Bounds; var scale = screen.Scaling > 0 ? screen.Scaling : 1;
                bool captureFrames = useFrames && !PortalFallbacks.ContainsKey(b);
                // WPF OverlayService.cs:2786-2830: passive per-screen, transparent, click-through.
                var w = new Window { SystemDecorations = WindowDecorations.None, ShowInTaskbar = false,
                    ShowActivated = false, Focusable = false, IsHitTestVisible = false, CanResize = false,
                    Topmost = true, Background = Brushes.Transparent,
                    TransparencyLevelHint = captureFrames ? new[] { WindowTransparencyLevel.Transparent }
                        : new[] { WindowTransparencyLevel.Blur, WindowTransparencyLevel.Transparent },
                    Tag = screen, Position = b.Position, Width = b.Width / scale, Height = b.Height / scale };
                try
                {
                    if (Capture(w, affinity) && PrepareInput(w) && Unmanage(w, b))
                    {
                        w.Show();
                        bool protectedWindow = Capture(w, affinity);
                        bool prepared = protectedWindow && Prepare(w);
                        if (protectedWindow && !prepared && !captureFrames)
                        {
                            _nativeBlurFailed = true;
                            // Rebuild only the working captures before the portal idles out.
                            if (useFrames) _retryAfterUtc = DateTime.MinValue;
                        }
                        if (prepared)
                        {
                            Hosts.Add(w);
                            var pump = captureFrames ? CreatePump(b, interval, look) : null;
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
                    w.Close(); TearDownHosts(); Serilog.Log.Warning("Brain Drain: capture protection or compositor blur unavailable"); NotifyNoFrames("capture protection or blur unavailable"); return;
                }
                catch { w.Close(); TearDownHosts(); return; }
            }
            if (look.Melt && Frames.Count < targets.Length && PortalFallbacks.Count == 0)
                NotifyNoFrames("Melting needs desktop frames, falling back to plain blur", shareDependent: true);
            AnnounceShowing();
            if (fresh && Hosts.Count > 0)
            {
                Serilog.Log.Information("Brain Drain started, intensity {Intensity}%, melt requested {Requested}, unified {Unified}, melt pump {Melt}, frames {Frames}",
                    Intensity(s), _runMelt, RunOnStage, look.Melt && Frames.Count > 0, Frames.Count > 0);
                // WPF passes the blur dial for the player's own drain, the lent strength for a timed or Deeper one.
                NoteEmiOn(baseWants ? s.BrainDrainBlurStrength : _adHocIntensity, _runMelt == true);
                StartFade(fromZero: true);
            }
            else if (Hosts.Count > 0 && _fade < 1)
            {
                // Hosts rebuilt mid-rise (a monitor change): the fade carries on from where it stood on the new hosts.
                _fadeStamp = System.Diagnostics.Stopwatch.GetTimestamp();
                ArmFadeBeat();
            }
        }
        // WPF OverlayService.cs:2814-2823,3786: creation, live change and replacement.
        foreach (var w in Hosts) if (!Capture(w, affinity)) { TearDownHosts(); _retryAfterUtc = utcNow.AddSeconds(_retrySeconds); _retrySeconds = Math.Min(_retrySeconds * 2, 60); return; } _retryAfterUtc = DateTime.MinValue; _retrySeconds = 5;
        // WPF BrainDrainLayer.cs:240-256: source-space sigma, independent of monitor DPI.
        // WPF Compositor/BrainDrainLayer.cs:296-301, rounded alpha at 1..100 strength; a running pulse rides on top.
        ApplyLook(s);
        // Forced off transition raises the blur again. Ordinary ticks only repair an actual drift.
        if (_clear != s.BrainDrainKeepPicturesClear)
            foreach (var w in Hosts) Raise(w);
        _clear = s.BrainDrainKeepPicturesClear;
        UpdateVideoOcclusion();
        SinkKeepClear();
    }
    internal static bool IsShowing => Hosts.Count > 0;
    private static int? _pulseIntensity;
    private static bool _pulseSlam;
    internal static int? PulseIntensity => _pulseIntensity;
    /// <summary>WPF OverlayService.PulseOverlays (:675-688) and its gentle twin (:747-783): the overlay pulse (gaze
    /// reward) doubles the LIVE drain strength (<see cref="SteadyIntensity"/>, WPF <c>_currentBrainDrainIntensity</c>, whoever
    /// set it), capped at 200, for a second, and RestoreAfterPulse (:708-727) goes back to that live value.
    /// <paramref name="weight"/> 1 with <paramref name="slam"/> is WPF BrainDrainLayer.Pulse (:296-302: boosted blur
    /// at full draw alpha, the melt amplitude kept); Gentle Visuals eases the intensity along the envelope through
    /// SetIntensity, which moves the alpha and the melt with it; null restores the live strength.</summary>
    internal static void SetPulse(double? weight, bool slam)
    {
        if (weight is not { } k) { _pulseIntensity = null; _pulseSlam = false; _pulseBase = null; _pulseYielded = false; }
        else
        {
            if (_pulseYielded) return;
            // WPF :677 and :747-748 read _currentBrainDrainIntensity ONCE, when the pulse starts: the live strength,
            // a Deeper band's ramp included (written at :2396 and :2727), never only the saved setting.
            _pulseBase ??= SteadyIntensity(CoreSettings.Current);
            int steady = _pulseBase.Value, peak = Math.Min(steady * 2, 200);
            _pulseIntensity = (int)Math.Round(steady + (peak - steady) * Math.Clamp(k, 0, 1));
            _pulseSlam = slam;
        }
        if (Hosts.Count > 0) ApplyLook(CoreSettings.Current);
    }
    private static int? _pulseBase;
    // WPF's slam (BrainDrainLayer.Pulse, set once) is overwritten by the next ramp tick's SetIntensity (:1345-1346);
    // the gentle envelope re-applies every 33 ms (:776-781), so only the slam yields to the ramp.
    private static bool _pulseYielded;
    private static void ApplyLook(AppSettings s)
    {
        int intensity = Intensity(s);
        bool slam = _pulseIntensity != null && _pulseSlam;
        // WPF BrainDrainLayer.Pulse (:296-302) moves only the blur radius and the draw alpha: the melt keeps the
        // amplitude the live strength last set (SetIntensity), so a slam never doubles the warp.
        int meltStrength = slam ? _pulseBase ?? SteadyIntensity(s) : intensity;
        foreach (var entry in Frames.Values) entry.Pump.SetBlur(intensity, meltStrength);
        double alpha = slam ? 1.0 : AlphaFor(intensity);
        foreach (var w in Hosts) Alpha(w, alpha * _fade);
        ShownAlpha = alpha * _fade;
    }
    /// <summary>The hosts' opacity now (worker threads read it: the Wayland stream takes our host back out with it).</summary>
    internal static volatile float ShownAlphaValue;
    internal static double ShownAlpha { get => ShownAlphaValue; set => ShownAlphaValue = (float)value; }
    internal static double AlphaFor(int intensity) => BrainDrainLook.AlphaFor(intensity);

    /// <summary>Gentle Visuals on: the drain rises from nothing (a fresh run) and walks to full over the fade.</summary>
    private static void StartFade(bool fromZero = false)
    {
        if (!Services.Safety.GentleVisuals.On) { _fade = 1; StopFadeBeat(); return; }
        if (fromZero) _fade = 0;
        _fadeStamp = System.Diagnostics.Stopwatch.GetTimestamp();
        ArmFadeBeat();
        ApplyLook(CoreSettings.Current);
    }

    /// <summary>An ordinary end: under Gentle Visuals the drain fades away before its hosts close; otherwise it
    /// goes at once. Panic and every hard stop use <see cref="CloseAll"/>, which never fades.</summary>
    private static void BeginFadeOut()
    {
        StopPortal();
        if (Hosts.Count == 0 || !Services.Safety.GentleVisuals.On) { EndRun(); return; }
        if (_fadingOut) return;
        _fadingOut = true;
        NoteEmiOff();   // WPF fires at StopBrainDrainBlur, before the layer's own fade
        _fadeStamp = System.Diagnostics.Stopwatch.GetTimestamp();
        ArmFadeBeat();
    }

    private static void ArmFadeBeat()
    {
        if (FadeBeat != null || Hosts.Count == 0) return;
        FadeBeat = new BeatLoop(Hosts[0], t => { if (t > 0) StepFade(); }, pauseWhenInactive: false);   // Start steps at t = 0 at once; a timer first ticks one beat later
        FadeBeat.Start();
    }

    private static void StopFadeBeat() { FadeBeat?.Stop(); FadeBeat = null; }

    private static void StepFade()
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double dt = System.Diagnostics.Stopwatch.GetElapsedTime(_fadeStamp, now).TotalSeconds;
        _fadeStamp = now;
        double seconds = Services.Safety.GentleVisuals.FadeSeconds;
        _fade = Services.Compositor.GentleFade.Step(_fade, _fadingOut ? 0 : 1, dt, seconds);
        if (_fadingOut && _fade <= 0) { EndRun(); return; }
        if (!_fadingOut && _fade >= 1) StopFadeBeat();
        if (Hosts.Count > 0) ApplyLook(CoreSettings.Current);
    }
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

    /// <summary>The drain follows the shared stage (<see cref="SharedOverlayHost.StagePlaced"/>): WPF's reconciler places
    /// the capture-excluded Brain Drain host after the main host on every pass (CompositorEngine.cs:140-147,
    /// OverlayService.cs:3248-3251), so it sits directly over the host, or directly under a playing video above the host,
    /// or over both in a Deeper band; keep-clear then sinks it under every window of ours (OverlayService.cs:3307).
    /// With the unified host off WPF's drain is a legacy window the attention layer covers, so nothing moves.</summary>
    internal static void FollowStage()
    {
        if (Hosts.Count == 0 || !CoreSettings.Current.UnifiedOverlayHost) return;
        var videos = SharedOverlayHost.Anchors();   // a playing video, else a Bubble Count round holding effects
        bool underVideo = videos.Count > 0 && !SharedOverlayHost.DeeperOverlayBandActive;
        foreach (var w in Hosts.ToArray())
        {
            try { if (underVideo) UnderVideo(w, videos); else Raise(w); }
            catch (Exception ex) { Serilog.Log.Debug(ex, "Brain Drain: following the stage failed"); }
        }
        UpdateVideoOcclusion();
        SinkKeepClear();
    }

    /// <summary>Raised (posted to the UI thread) when the drain's hosts come up or all go away. Bouncing text listens:
    /// WPF draws it in its own topmost window re-raised every 0.5 s (BouncingTextService.cs:365-372), so it stays over
    /// the drain, which a slot on the stage under the drain could not.</summary>
    internal static event Action? ShowingChanged;
    private static bool _announcedShowing;
    private static void AnnounceShowing()
    {
        bool now = Hosts.Count > 0;
        if (now == _announcedShowing) return;
        _announcedShowing = now;
        if (ShowingChanged is { } handler) Dispatcher.UIThread.Post(() => handler());
    }
    // The UI only takes completed byte arrays; desktop GDI calls stay on the worker.
    internal static void PresentFrames()
    {
        var fresh = new List<UndertowCanvas>(Frames.Count);
        foreach (var w in Frames.Keys.ToArray())
        {
            var state = Frames[w]; var frame = state.Pump.Take();
            if (frame == null) continue;
            try
            {
                // The pump's buffer goes back to its pool, so the canvas gets its own copy (premultiplied BGRA, as the pump
                // writes it: WPF's Decal blur thins the frame toward the monitor edges, BrainDrainCapturePump.cs:402, 439).
                var image = SKImage.FromPixelCopy(new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Premul),
                    frame.Pixels, frame.Width * 4);
                if (image == null) continue;
                // What this host now draws (blurred and melted): the Wayland stream sees it and takes it back out.
                if (!DesktopFrames.OnWindows()) DesktopFrames.Source?.Shown(state.Bounds, frame);
                state.Canvas.SetFrame(image);
                ReceivedFrames.Add(state.Bounds);
                fresh.Add(state.Canvas);
            }
            finally { frame.Dispose(); }
        }
        // WPF BrainDrainLayer.Update: Undertow steps once a tick while the pump runs, and a repaint is due only for
        // a new frame (WPF BrainDrainCapturePump.cs:529 publishes every frame) or a lens that moved (#853). While the
        // lens is lit its own clock steps it every frame (below); this beat only lights it.
        bool lens = !LensClockRunning && StepUndertow();
        SyncLensClock();
        foreach (var state in Frames.Values)
            if (lens || fresh.Contains(state.Canvas)) InvalidateFrame(state.Canvas);
    }

    // ---- the lens clock (audit d5 A4) ----
    // WPF steps Undertow and repaints a moved lens on every engine frame, at the display's refresh
    // (CompositorEngine.cs:248, BrainDrainLayer.cs:344, 454-461), while the capture pump keeps its own 30 or 60 fps.
    // Here the lit lens rides a frame clock on the drain host's own window (every composed frame of it), so it
    // follows the cursor at the window's frame rate; the capture pump and the 30 fps frame beat are untouched.
    private static FrameClock? LensClock;
    private static long _lastLensFrame;

    /// <summary>The lens clock stepped the lens within the last 100 ms. A host whose frames stop coming (a closed or
    /// hidden window, a headless run) hands the lens straight back to the frame beat.</summary>
    internal static bool LensClockRunning => LensClock != null && _lastLensFrame != 0
        && System.Diagnostics.Stopwatch.GetElapsedTime(_lastLensFrame).TotalSeconds < 0.1;

    /// <summary>The lens clock exists (tests).</summary>
    internal static bool LensClockArmed => LensClock != null;

    private static void SyncLensClock()
    {
        if (!UndertowOverlay.On || Frames.Count == 0) { StopLensClock(); return; }
        if (LensClock != null) return;
        LensClock = new FrameClock(Frames.Values.First().Canvas) { Interval = TimeSpan.Zero };
        LensClock.Tick += (_, _) => LensFrame();
        LensClock.Start();
    }

    /// <summary>One display frame of the lit lens: step it, repaint every monitor only when it moved. Internal for tests.</summary>
    internal static void LensFrame()
    {
        _lastLensFrame = System.Diagnostics.Stopwatch.GetTimestamp();
        if (StepUndertow())
            foreach (var state in Frames.Values) InvalidateFrame(state.Canvas);
        if (!UndertowOverlay.On) StopLensClock();
    }

    private static void StopLensClock()
    {
        LensClock?.Stop();
        LensClock = null;
        _lastLensFrame = 0;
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
    /// <summary>The run is over: hosts close and the next drain picks its own variant.</summary>
    private static void EndRun(bool keepShare = false)
    {
        if (!keepShare) StopPortal();
        if (Hosts.Count > 0 || !BubblePayloadHost.MeltActive) NoteEmiOff();
        TearDownHosts();
        _runMelt = null; _runOnStage = null; _runUseFrames = null; _nativeBlurFailed = false; _rampIntensity = null; _sustained = false;
        _fadingOut = false; _fade = 1; StopFadeBeat();
    }

    /// <summary>Close the hosts only (a monitor change rebuilds them inside the same run).</summary>
    private static void TearDownHosts()
    {
        FirstFrameWatchdog.Stop(); ReceivedFrames.Clear();
        FrameBeat?.Stop(); FrameBeat = null;
        StopLensClock();
        StopFadeBeat();   // its owner is one of the hosts closing here
        foreach (var state in Frames.Values)
        {
            state.Pump.Shutdown(); state.Canvas.SetFrame(null);
        }
        Frames.Clear();
        _lastUndertowStep = 0;
        UndertowOverlay.Stop(); // WPF BrainDrainLayer.ReleaseCaptures -> StopUndertow
        foreach (var w in Hosts) w.Close();
        Hosts.Clear(); _clear = null;
        _videoCoveredMonitors = Array.Empty<PixelRect>();
        AnnounceShowing();
    }
    private static bool _recreating;
    /// <summary>WPF RecreateOverlays (OverlayService.cs:3519-3546): the hosts are closed and built again inside the same
    /// run, so the strength, the melt pick, the fade and every hold carry on (WPF restarted only the player's own drain).</summary>
    internal static void RecreateHosts()
    {
        if (Hosts.Count == 0 || _fadingOut || _owner == null) return;
        TearDownHosts();
        _retryAfterUtc = DateTime.MinValue;
        _recreating = true;
        try { Reconcile(); }
        finally { _recreating = false; }
    }
    internal static void CloseAll()
    {
        // Panic, engine stop and owner close: the drain goes at once (never a Gentle fade) and every hold with it.
        _holdGeneration++; _timedHolds = 0;
        foreach (var t in HoldTimers) t.Dispose();
        HoldTimers.Clear();
        Timer.Stop(); _blurUnavailableLogged = false; _retryAfterUtc = DateTime.MinValue; _retrySeconds = 5;
        if (_settings != null) _settings.PropertyChanged -= Changed;
        if (_service != null) _service.CurrentReplaced -= SettingsReplaced;
        if (_owner != null) _owner.Closed -= OwnerClosed;
        _settings = null; _service = null; _owner = null;
        PortalFallbacks.Clear();
        EndRun();
    }
}
