using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Animation;
using ConditioningControlPanel.Services.Safety;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;   // ScreenList
using ConditioningControlPanel.Services;                  // SpiralFrames
using ConditioningControlPanel.Services.Compositor;       // CompositorLayers
using Serilog;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// The Spiral overlay: one click-through, topmost <see cref="SpiralOverlayWindow"/> per targeted
    /// monitor, all showing the same pre-decoded GIF frames. The Avalonia counterpart of
    /// <c>OverlayService</c>'s spiral region (ConditioningControlPanel/Services/Notifications/OverlayService.cs:
    /// StartSpiral, CreateSpiralGifWindow, GifFrameTimer_Tick, StopSpiral), shaped like
    /// <see cref="PinkFilterOverlay"/> (static, idempotent <see cref="Refresh"/>) and opening its windows
    /// the way <see cref="SubliminalOverlay"/> does (click-through + override-redirect before Show).
    ///
    /// <para>Frames decode once per path off the UI thread (WPF's compositor path; the legacy path
    /// hitched ~1s) through the shared <see cref="SpiralFrames.Plan"/> budget, and are cached across
    /// stop/start. A frame tick only swaps <c>Image.Source</c> on each window: no decode, no bitmap
    /// allocation. The timer exists only while windows are up, so nothing ticks while stopped.</para>
    /// </summary>
    internal static partial class SpiralOverlay
    {
        static SpiralOverlay() => MemoryTrim.Trimming += compact =>
        {
            if (compact) Dispatcher.UIThread.Post(ReleaseCachedFramesIfStopped);
        };

        /// <summary>Headless tests have no X11 window to make click-through; this lets them drive the
        /// real show/animate/close path. Never set outside tests.</summary>
        internal static bool SkipPlatformChecksForTests;

        private sealed class HostedSpiral
        {
            internal readonly SharedOverlayHost.Lease Lease;
            internal readonly Grid Root;
            internal readonly Image Image;
            internal readonly PixelRect Bounds;
            internal readonly double Scale;
            internal WhirlpoolCanvas? Pool;

            internal HostedSpiral(SharedOverlayHost.Lease lease, Grid root, Image image, PixelRect bounds, double scale)
                => (Lease, Root, Image, Bounds, Scale) = (lease, root, image, bounds, scale);

            internal void SetPool(bool on)
            {
                if (on == (Pool != null)) return;
                if (on)
                {
                    Pool = new WhirlpoolCanvas(Bounds, Scale) { ZIndex = CompositorLayers.Whirlpool };
                    Lease.Canvas.Children.Add(Pool);
                }
                else
                {
                    Lease.Canvas.Children.Remove(Pool!);
                    Pool = null;
                }
            }
        }

        private static readonly List<SpiralOverlayWindow> Windows = new();
        // WPF OverlayService.cs:1589 SpiralLayer: GIF spirals (and Whirlpool) on the shared per-screen stage.
        private static readonly List<HostedSpiral> Hosted = new();
        internal static IEnumerable<WhirlpoolCanvas> HostedPools => Hosted.Where(h => h.Pool != null).Select(h => h.Pool!);
        internal static void SetHostedPool(bool on) { for (var i = 0; i < Hosted.Count; i++) Hosted[i].SetPool(on); }
        private static bool _hostMode;
        private static IDisposable? _hostFade;
        private static int[] _shownOn = Array.Empty<int>();
        private static List<Bitmap> _frames = new();
        private static string _framesKey = "";
        private static TimeSpan _delay = TimeSpan.FromMilliseconds(50);
        private static DispatcherTimer? _timer;
        private static int _index;
        private static bool _refused;
        private static readonly List<Action> Fading = new();

        /// <summary>The off-thread decode in flight, if any (tests await it).</summary>
        internal static Task? Decoding { get; private set; }
        private static string? _wantedPath;
        private static Visual? _decodeHost;

        /// <summary>Refresh calls so far (tests: the session tick only refreshes on a change).</summary>
        internal static int Refreshes { get; private set; }

        internal static bool IsShowing => Windows.Count > 0 || Hosted.Count > 0;
        internal static bool IsActiveOrDecoding => IsShowing || (_wantedPath != null && Decoding is { IsCompleted: false });
        internal static bool IsAnimating => _timer is { IsEnabled: true };
        internal static int FrameIndex => _index;
        internal static IReadOnlyList<SpiralOverlayWindow> Shown => Windows;
        /// <summary>The window an overlay pulse beats on: a classic window, else the stage hosting the spiral.</summary>
        internal static Window? PulseOwner => Windows.Count > 0 ? Windows[0]
            : Hosted.Count > 0 ? TopLevel.GetTopLevel(Hosted[0].Root) as Window : null;

        private static readonly SpiralPool Pool = new();
        private static string? _sourcePath;
        private static string? _configuredPath;
        private static bool? _randomizeAtStart;
        private static bool _repicked;
        private static DispatcherTimer? _reconcileTimer;
        private static Window? _owner;
        private static (int Index, PixelRect Bounds, double Scale)[]? _layout;
        private static bool _dualMonitor;
        private static int _runId;
        // WPF OverlayService.cs:1562,1590-1594 remembers a failed decode instead of retry churn.
        // Suppress each failed candidate for this run, or until its file metadata changes.
        private static readonly Dictionary<string, (DateTime Write, long Length)> FailedSources = new();

        private static (DateTime Write, long Length) FileVersion(string path)
        {
            try
            {
                var file = new FileInfo(path);
                return (file.LastWriteTimeUtc, file.Exists ? file.Length : -1);
            }
            catch { return (default, -1); }
        }

        private static bool IsUnchangedFailure(string path)
        {
            if (!FailedSources.TryGetValue(path, out var failed)) return false;
            if (failed == FileVersion(path)) return true;
            FailedSources.Remove(path);
            if (_framesKey == path) _framesKey = "";
            return false;
        }

        // WPF OverlayService.cs:463,797-802: retry an absent spiral every 500 ms.
        // Decode completion still gets one immediate retry; subsequent attempts yield to the timer.
        internal static void Reconcile(Visual host)
        {
            if (!IsShowing && Decoding is not { IsCompleted: false })
            {
                _sourcePath = null;
                _randomizeAtStart = null; // WPF OverlayService.cs:416 rereads policy on restart.
                _repicked = false;
            }
            bool was = IsShowing;
            Refresh(host);
            // A refresh that ended with no window (a failed decode) tells the stage too. Only on a
            // change: every sync restarts the stage clock, so a sync per tick would drop a step.
            if (IsShowing != was) SyncSuper();
        }

        /// <summary>A Chaos run started or ended: move a live spiral (and its Whirlpool) between the shared stage and its own windows.</summary>
        internal static void RefreshForChaosRun()
        {
            // Called from run cleanup (panic too): a failed move must not stop the rest of it.
            try { if (IsShowing && _owner is { } owner) Refresh(owner); }
            catch (Exception ex) { Log.Warning(ex, "Spiral: Chaos run refresh failed"); }
        }

        private static void StartReconciler(Visual host)
        {
            if (_reconcileTimer != null) return;
            // WPF disposes overlays only when the main window exits, so a secondary host never owns them.
            var owner = (Application.Current?.ApplicationLifetime as global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow
                        ?? host as Window;
            if (!ReferenceEquals(_owner, owner))
            {
                UnbindOwner();
                _owner = owner;
                if (_owner != null) _owner.Closed += OwnerClosed;
            }
            _reconcileTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _reconcileTimer.Tick += (_, _) => Reconcile(host);
            _reconcileTimer.Start();
        }

        private static void OwnerClosed(object? sender, EventArgs e)
        {
            VoiceOpacity = null;
            CloseAll();
        }

        private static void UnbindOwner()
        {
            if (_owner != null) _owner.Closed -= OwnerClosed;
            _owner = null;
        }

        internal static bool IsReconciling => _reconcileTimer is { IsEnabled: true };

        /// <summary>Pick once per run; repainting opacity never resamples the pool.
        /// Monitor rebuilds and failed starts clear the pick through the reconciler.
        /// Explicit file changes take effect live. Randomize changes take effect next start.</summary>
        internal static string SourcePath()
        {
            var settings = CoreSettings.Current;
            if (_sourcePath != null && _configuredPath == settings.SpiralPath && File.Exists(_sourcePath)) return _sourcePath;
            _randomizeAtStart ??= settings.SpiralRandomize;
            _configuredPath = settings.SpiralPath;
            var configured = !string.IsNullOrEmpty(settings.SpiralPath) && File.Exists(settings.SpiralPath)
                ? settings.SpiralPath : null;
            _sourcePath = _randomizeAtStart == true
                ? Pool.Pick(configured, Path.Combine(CorePaths.UserData, "Spirals")) : null;
            return _sourcePath ?? configured ?? CoreModArt.SpiralOverridePath()
                ?? Path.Combine(AppContext.BaseDirectory, "Resources", "spiral.gif");
        }

        // WPF ShowOverlaySustained: voice owns a runtime hold, never the saved feature flag.
        // ponytail: retain the request through asynchronous decode; panic clears it even if no window opened.
        internal static double? VoiceOpacity { get; private set; }
        internal static void SetVoiceHold(Visual host, bool on)
        {
            VoiceOpacity = on ? Math.Clamp(CoreSettings.Current.SpiralOpacity / 100.0, 0, 1) : null;
            Refresh(host);
        }
        // WPF Session/SessionEngine.cs:799,814: a later session tick overwrites the
        // sustained opacity, while its visibility hold remains owned by the voice action.
        internal static bool ApplySessionOpacity(double? percent)
        {
            if (VoiceOpacity == null || percent == null) return false;
            var next = Math.Clamp(percent.Value / 100.0, 0, 1);
            var changed = VoiceOpacity != next;
            VoiceOpacity = next;
            return changed;
        }
        // WPF OverlayService.StopSpiral (:2200-2226, SpiralLayer.GentleFades): a stop fades under Gentle Visuals
        // even while a timed payload holds the spiral. The hold is dropped first so a reconcile mid-fade cannot
        // bring the payload back; panic and the shell close still cut at once (they follow with CloseAll).
        internal static void Stop() { VoiceOpacity = null; PayloadHold.Clear(); FadeOut(); }
        // WPF OverlayService.cs:1129,1189: a Deeper band shares the sustained hold at its own opacity.
        internal static void SetSustained(Visual host, double? opacity) { VoiceOpacity = opacity is { } o ? Math.Clamp(o, 0, 1) : null; Refresh(host); }

        /// <summary>The painted alpha: the slider through WPF's #722 curve. A ramping session's value
        /// holds it instead (WPF _rampSpiralOpacity; SetSustainedOverlayOpacity clamps to 0..1).</summary>
        // WPF ResolveAdHocOverlayOpacity: a bubble payload raises a live spiral, never lowers it.
        internal static double PaintedOpacity => SpiralFrames.Paint(HasTimedPayload
            ? Math.Max(VoiceOpacity ?? (CoreSettings.Current.SpiralEnabled && ShouldShow() ? SliderFraction : 0), PayloadHold.Opacity)
            : VoiceOpacity ?? SliderFraction);
        private static double SliderFraction => Math.Clamp((App.Sessions?.SpiralOpacity ?? CoreSettings.Current.SpiralOpacity) / 100.0, 0, 1);

        private static double? _pulseWeight;
        private static double _pulseBase, _pulsePeak;
        private static double PulseOpacity => (_pulseWeight is { } k
            ? Math.Clamp(_pulseBase + (_pulsePeak - _pulseBase) * k, 0, 1) : PaintedOpacity)
            * ConditioningControlPanel.Services.Super.SuperStepAside.Ease(Veil);

        /// <summary>WPF <c>SpiralLayer</c>'s step-aside veil: 1 = the spiral fully drawn, 0 = stepped
        /// aside for the Whirlpool (<see cref="WhirlpoolOverlay"/>).</summary>
        internal static double Veil { get; private set; } = 1;
        private static bool _stepAside;
        internal static bool VeilSettled => Veil == (_stepAside ? 0 : 1);

        /// <summary>WPF <c>OverlayService.PushStepAside</c>: the spiral steps aside while the Whirlpool
        /// really replaces it, unless something else holds the overlay (a voice hold, a timed pop, a
        /// session ramp). A spiral not on screen snaps, so a fresh show never flashes. UI thread.
        /// Only the compositor's spiral steps aside on WPF (OverlayService.cs:286-306, the layer exists only on the
        /// compositor GIF route, :1668): with the "Unified overlay renderer" switch off (no pool draws then, the stage's
        /// EngineUp asks the same switch) or a video spiral (WPF keeps its MediaElement windows), it keeps drawing.</summary>
        internal static void PushStepAside()
        {
            bool held = VoiceOpacity.HasValue || HasTimedPayload || App.Sessions?.SpiralOpacity != null;
            bool replaces = false;
            try
            {
                replaces = UnifiedRenderer.On && !(_wantedPath is { } p && IsVideo(p))
                    && ConditioningControlPanel.Services.Super.SuperAccess.ReplacesBase(ConditioningControlPanel.Services.Super.SuperEffect.Vortex);
            }
            catch (Exception ex) { Log.Debug("Spiral: step-aside read failed: {E}", ex.Message); }
            _stepAside = ConditioningControlPanel.Services.Super.SuperStepAside.Hides(replaces, held);
            if (!IsShowing) Veil = _stepAside ? 0 : 1;
            else if (!VeilSettled) WhirlpoolOverlay.Start();
        }

        internal static void SnapVeil()
        {
            _stepAside = false;
            Veil = 1;
            foreach (var w in Windows) w.Spiral.Opacity = PulseOpacity;
            foreach (var h in Hosted) h.Image.Opacity = PulseOpacity;
        }

        /// <summary>One tick of the veil, on the Whirlpool's clock.</summary>
        internal static void StepVeil(double dt)
        {
            if (VeilSettled) return;
            Veil = ConditioningControlPanel.Services.Super.SuperStepAside.Step(Veil, _stepAside, dt,
                ConditioningControlPanel.Services.Super.SuperStepAside.FadeSecondsFor(UiMotionPreference.ResolveLevel(
                    CoreSettings.Current.MotionLevel, UiMotionPreference.AnimationsEnabled, GentleVisuals.On)));
            foreach (var w in Windows) w.Spiral.Opacity = PulseOpacity;
            foreach (var h in Hosted) h.Image.Opacity = PulseOpacity;
        }

        /// <summary>The Super stage follows these windows (the pool rides them): tell it whenever they
        /// come, go or change. Never throws into a spiral refresh.</summary>
        private static void SyncSuper()
        {
            try { ConditioningControlPanel.Services.Super.SuperStageHost.Sync(); }
            catch (Exception ex) { Log.Debug("Spiral: Super sync failed: {E}", ex.Message); }
        }

        internal static void SetPulse(double? weight)
        {
            // WPF OverlayService.cs:659-660: ramp base, settings peak, both fixed for this pulse.
            if (_pulseWeight == null && weight != null)
            {
                _pulseBase = PaintedOpacity;
                _pulsePeak = Math.Min(SpiralFrames.Paint(CoreSettings.Current.SpiralOpacity / 100.0) * 2, 1);
            }
            _pulseWeight = weight;
            foreach (var w in Windows) w.Spiral.Opacity = PulseOpacity;
            foreach (var h in Hosted) h.Image.Opacity = PulseOpacity;
        }

        internal static Action<string, object?> EmiMoment = (moment, context) => global::ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiDeskService.Instance.Fire(moment, context);
        internal static readonly TimedOverlayHold PayloadHold = new();
        internal static bool HasTimedPayload => PayloadHold.IsActive;
        internal static bool CanShowTimed => SkipPlatformChecksForTests || (!_refused && X11Overlay.IsAvailable && X11Overlay.IsCompositing);
        internal static void ShowTimed(Visual host, int ms, double opacity)
        {
            try { EmiMoment("overlaySpiralUp", new { channel = "spiral", n = Math.Max(50, ms) / 1000 }); }
            catch { }
            var release = PayloadHold.Acquire(opacity);
            Refresh(host);
            global::Avalonia.Threading.DispatcherTimer.RunOnce(() =>
            {
                if (release()) Refresh(host);
            }, TimeSpan.FromMilliseconds(Math.Max(50, ms)));
        }

        /// <summary>WPF RefreshOverlays' spiral half: show, hide, move or repaint to match the settings.</summary>
        public static void Refresh(Visual host)
        {
            Refreshes++;
            if (RemoteCommands.OverlaysStopped && PinkFilterOverlay.AiHold) PinkFilterOverlay.Stop();
            var s = CoreSettings.Current;
            if (VoiceOpacity == null && !HasTimedPayload && (!s.SpiralEnabled || !ShouldShow())) { FadeOut(); return; }

            // No compositor means no per-pixel alpha; a recorded native refusal is permanent.
            // Gate before the timer and decode so unsupported platforms do no periodic work.
            if (!SkipPlatformChecksForTests && (_refused || !X11Overlay.IsAvailable || !X11Overlay.IsCompositing))
            {
                CloseAll();
                return;
            }
            StartReconciler(TopLevel.GetTopLevel(host) ?? host);
            var screens = ScreenList.Enumerate(host);
            var primary = -1;
            for (var i = 0; i < screens.Count; i++) if (screens[i].IsPrimary) { primary = i; break; }
            var want = PinkFilterOverlay.ResolveScreenIndices(s.SpiralTargetMonitor, s.GlobalTargetMonitor, s.DualMonitorEnabled, screens.Count, primary);
            if (want.Length == 0) { _wantedPath = null; CloseWindows(); return; }
            var layout = want.Select(i => (i, screens[i].Bounds, screens[i].Scaling)).ToArray();
            // WPF OverlayService.cs:759-765: a monitor rebuild starts with a fresh random pick.
            // Include geometry so a resolution/scale change cannot leave an old-sized window up.
            if (_layout != null && (!_layout.SequenceEqual(layout) || _dualMonitor != s.DualMonitorEnabled))
            {
                CloseWindows();
                _sourcePath = null;
                _randomizeAtStart = null; // WPF OverlayService.cs:416 rereads policy on restart.
                _repicked = false;
            }
            _layout = layout;
            _dualMonitor = s.DualMonitorEnabled;

            var path = SourcePath();
            _wantedPath = path;   // #4512: a decode for any other path is stale
            if (IsUnchangedFailure(path))
            {
                if (Windows.Count > 0) CloseWindows();
                // One immediate random re-pick; later ticks can try other candidates or changed files.
                if (_sourcePath != null && !_repicked) { _repicked = true; _sourcePath = null; Refresh(host); }
                return;
            }
            var video = IsVideo(path);
            if (_framesKey != path)
            {
                CloseWindows();
                if (!video)
                {
                    BeginDecode(TopLevel.GetTopLevel(host) ?? host, path);
                    return;
                }
                foreach (var old in _frames) old.Dispose();
                (_frames, _framesKey, _index) = (new List<Bitmap>(), path, 0);
            }
            PushStepAside();
            var opacity = PulseOpacity;
            // WPF OverlayService.cs:1581: only the GIF path uses the compositor; video keeps its windows.
            // Whirlpool rides the shared stage at CompositorLayers.Whirlpool (72), eliminating 3 extra full-screen GLX windows.
            // A Chaos run's bubbles keep their own windows (BubbleOverlay.OnDemandStageAllowed), so the spiral stays on the stage
            // under a playing video as WPF's SpiralLayer does (OverlayService.cs:3246-3251).
            var hostMode = s.UnifiedOverlayHost && !video;

            if (IsShowing && hostMode == _hostMode && want.SequenceEqual(_shownOn))
            {
                foreach (var w in Windows) w.Spiral.Opacity = opacity;   // WPF UpdateSpiralOpacity
                foreach (var h in Hosted) h.Image.Opacity = opacity;
                // WPF BaseLayer gentle fade: re-showing mid fade-out turns the same stage back up.
                if (_hostFade != null)
                {
                    _hostFade.Dispose();
                    _hostFade = null;
                    foreach (var h in Hosted) h.Root.Opacity = 1;
                }
                return;
            }

            CloseWindows();
            _hostMode = hostMode;
            foreach (var i in want)
            {
                if (hostMode && ShowHosted(screens[i].Bounds, screens[i].Scaling, _frames[_index % _frames.Count])) continue;
                var w = new SpiralOverlayWindow();
                w.Place(screens[i].Bounds, screens[i].Scaling);
                if (!video) w.Spiral.Source = _frames[_index % _frames.Count];
                w.Spiral.Opacity = opacity;
                // Click-through and override-redirect (with the geometry) before Show, the order
                // FlashOverlay/SubliminalOverlay use: a stale WM replay cannot mis-size it, and a
                // topmost screen-sized window that ate clicks would lock the desktop.
                if (!X11Overlay.SetClickThrough(w, true) | !X11Overlay.SetOverrideRedirect(w, screens[i].Bounds)
                    && !SkipPlatformChecksForTests)
                {
                    Log.Warning("Spiral: the platform refused a click-through topmost overlay window, so the spiral is not shown");
                    _refused = true;
                    w.Close();
                    CloseAll();
                    return;
                }
                if (GentleVisuals.On)
                {
                    w.Opacity = 0;
                    w.Transitions = new Transitions { new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromSeconds(GentleVisuals.FadeSeconds) } };
                }
                w.Show();
                Windows.Add(w);
                w.Closed += (_, _) =>
                {
                    if (!Windows.Remove(w)) return;
                    if (!IsShowing) { _timer?.Stop(); _timer = null; StopVideo(); _shownOn = Array.Empty<int>(); SyncSuper(); QuestMinutes.Follow(false); }
                };
                if (GentleVisuals.On) w.Opacity = 1;
            }
            _shownOn = want;
            SyncSuper();
            QuestMinutes.Follow(IsShowing);
            if (video && Windows.Count > 0)
            {
                var version = FileVersion(path);
                var videoWindows = Windows.ToArray();
                try { _videoPlayer = VideoStart(path, frame => ShowVideoFrame(videoWindows, frame)); }
                catch (Exception ex) { Log.Warning(ex, "Spiral: video could not start"); }
                if (_videoPlayer == null) { FailedSources[path] = version; CloseWindows(); return; }
            }
            if (_frames.Count > 1 && IsShowing)
            {
                _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = FrameDelay };
                _timer.Tick += (_, _) => Tick();
                _timer.Start();
            }
            Log.Debug("Spiral showing on {Count} screen(s) at {Opacity}%", Windows.Count + Hosted.Count, s.SpiralOpacity);
        }

        // WPF SpiralLayer.cs:31,130: ZIndex Spiral (above subliminals), UniformToFill. A refused stage falls back to a window.
        private static bool ShowHosted(PixelRect bounds, double scale, Bitmap frame)
        {
            var lease = SharedOverlayHost.Acquire(bounds);
            if (lease == null) return false;
            var image = new Image { Source = frame, Opacity = PulseOpacity, Stretch = Stretch.UniformToFill };
            var root = new Grid { ClipToBounds = true, IsHitTestVisible = false, ZIndex = CompositorLayers.Spiral, Children = { image } };
            if (GentleVisuals.On)
            {
                root.Opacity = 0;
                root.Transitions = new Transitions { new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromSeconds(GentleVisuals.FadeSeconds) } };
            }
            lease.Canvas.Children.Add(root);
            var stageScale = TopLevel.GetTopLevel(lease.Canvas) is Window stage && stage.DesktopScaling > 0
                ? stage.DesktopScaling : (scale > 0 ? scale : 1);
            var entry = new HostedSpiral(lease, root, image, bounds, stageScale);
            if (WhirlpoolOverlay.On) entry.SetPool(true);
            Hosted.Add(entry);
            root.Opacity = 1;
            return true;
        }

        /// <summary>WPF GifFrameTimer_Tick: next frame on every window. Allocation-free.</summary>
        internal static TimeSpan FrameDelay => TimeSpan.FromMilliseconds(
            ConditioningControlPanel.Services.Safety.GentleVisuals.ScaleDelayMs(_delay.TotalMilliseconds));

        internal static void Tick()
        {
            if (_frames.Count == 0 || !IsShowing) return;
            if (_timer != null) _timer.Interval = FrameDelay;
            _index = (_index + 1) % _frames.Count;
            var frame = _frames[_index];
            for (var i = 0; i < Windows.Count; i++) Windows[i].Spiral.Source = frame;
            foreach (var h in Hosted) h.Image.Source = frame;
        }

        private static void FadeOut()
        {
            if (Hosted.Count > 0 && Windows.Count == 0 && GentleVisuals.On)
            {
                // Keep frames, timer and run so a re-show reverses the fade (see Refresh).
                if (_hostFade != null) return;
                var fade = TimeSpan.FromSeconds(GentleVisuals.FadeSeconds);
                foreach (var h in Hosted)
                {
                    h.Root.Transitions = new Transitions { new DoubleTransition { Property = Visual.OpacityProperty, Duration = fade } };
                    h.Root.Opacity = 0;
                }
                _hostFade = DispatcherTimer.RunOnce(() => { _hostFade = null; CloseAll(); }, fade);
                return;
            }
            if (Windows.Count == 0 && Hosted.Count == 0) { ResetRun(); return; } // do not cut an earlier fade
            if (!GentleVisuals.On || Hosted.Count > 0) { CloseAll(); return; }

            _timer?.Stop();
            _timer = null;
            var windows = Windows.ToArray();
            Windows.Clear();
            _shownOn = Array.Empty<int>();
            SyncSuper();
            var player = _videoPlayer;
            _videoPlayer = null;
            // A later decode must not dispose the last frame while the old windows use it.
            var frames = _frames;
            frames.RemoveAll(frame =>
            {
                if (windows.Any(window => ReferenceEquals(window.Spiral.Source, frame))) return false;
                frame.Dispose();
                return true;
            });
            _frames = new List<Bitmap>();
            _framesKey = "";
            _index = 0;
            ResetRun(keepOwner: true);
            App.Sessions?.RefreshCornerGifPolicy();

            var duration = TimeSpan.FromSeconds(GentleVisuals.FadeSeconds);
            foreach (var window in windows)
            {
                window.Transitions = new Transitions { new DoubleTransition { Property = Visual.OpacityProperty, Duration = duration } };
                window.Opacity = 0;
            }
            IDisposable? timer = null;
            void Finish()
            {
                if (!Fading.Remove(Finish)) return;
                timer?.Dispose();
                StopVideo(player, windows);
                foreach (var window in windows)
                {
                    try { window.Close(); }
                    catch (Exception ex) { Log.Debug("Spiral: failed to close a window: {E}", ex.Message); }
                }
                foreach (var frame in frames) frame.Dispose();
                if (Fading.Count == 0 && _reconcileTimer == null) UnbindOwner();
            }
            Fading.Add(Finish);
            timer = DispatcherTimer.RunOnce(Finish, duration);
        }

        /// <summary>WPF RecreateOverlays (OverlayService.cs:3519-3546) for the spiral: its own windows are closed and built
        /// again on the same run (the pick, the minute clock and every hold kept). Hosted spirals are left to the stage.</summary>
        internal static void RecreateWindows()
        {
            if (Windows.Count == 0 || _owner is not { } owner) return;
            CloseWindows();
            Refresh(owner);
        }

        /// <summary>Cut active and fading windows immediately, including their media.</summary>
        public static void CloseAll()
        {
            while (Fading.Count > 0) Fading[0]();
            ResetRun();
            CloseWindows();
            SyncSuper();
        }

        /// <summary>Releases cached decoded GIF frames after a panic or engine stop when no spiral is showing or fading.</summary>
        internal static void ReleaseCachedFramesIfStopped()
        {
            if (IsShowing || Fading.Count > 0 || Decoding is { IsCompleted: false } || _frames.Count == 0) return;
            foreach (var f in _frames) f.Dispose();
            _frames.Clear();
            _framesKey = "";
            _index = 0;
        }

        private static void ResetRun(bool keepOwner = false)
        {
            _wantedPath = null;
            _decodeHost = null;
            _pulseWeight = null;
            // WPF OverlayService.cs:1562,1633,1731 retries outside the failed compositor route.
            _runId++;
            if (FailedSources.ContainsKey(_framesKey)) _framesKey = "";
            FailedSources.Clear();
            _reconcileTimer?.Stop();
            _reconcileTimer = null;
            if (!keepOwner) UnbindOwner();
            _layout = null;
            _sourcePath = null;
            _configuredPath = null;
            _randomizeAtStart = null;
            _repicked = false;
            PayloadHold.Clear();
            QuestMinutes.Follow(false);
        }

        private static void CloseWindows()
        {
            _timer?.Stop();
            _timer = null;
            StopVideo();
            var windows = Windows.ToArray();
            Windows.Clear();
            foreach (var w in windows)
            {
                try { w.Close(); }
                catch (Exception ex) { Log.Debug("Spiral: failed to close a window: {E}", ex.Message); }
            }
            _hostFade?.Dispose();
            _hostFade = null;
            foreach (var h in Hosted) { h.SetPool(false); h.Lease.Canvas.Children.Remove(h.Root); h.Lease.Dispose(); }
            Hosted.Clear();
            _shownOn = Array.Empty<int>();
            // Rebuilding windows keeps the logical run and minute clock (WPF AchievementService.cs:203,246-253).
            // WPF OverlayService.cs:2094: the fullscreen spiral left, so a session may raise its corner GIF again.
            App.Sessions?.RefreshCornerGifPolicy();
        }

        /// <summary>WPF AchievementService:249-275 - achievement and quest minutes while the spiral is on
        /// screen or rebuilding; deactivation restarts the continuous run (spiral_eyes).</summary>
        internal static readonly OverlayQuestMinutes QuestMinutes = new(
            m => { App.Achievements?.TrackSpiralMinutes(m); App.Quests?.TrackSpiralMinutes(m); },
            () => App.Achievements?.ResetContinuousSpiral());

        /// <summary>Same gate as the pink tint (WPF RefreshOverlays returns early unless the engine runs):
        /// an AI overlay start, or an unpaused engine or session. Unseeded means the card owns it.</summary>
        private static bool ShouldShow()
            => !RemoteCommands.OverlaysStopped && (PinkFilterOverlay.AiHold || RemoteCommands.OverlayRunning || (App.Sessions?.IsPaused != true
               && (CoreSession.IsEngineRunningProvider is null || CoreSession.IsEngineRunning || App.Sessions?.IsRunning == true)));

        private static bool IsWarmableSpiralExtension(string path) =>
            path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase);

        /// <summary>WPF OverlayService.WarmSpiralCache (:1907-1936): decode the GIF/animated WebP spiral off-thread so
        /// the first chaos spiral does not hitch. No-op when already warm; never fails the caller.</summary>
        internal static void WarmCache()
        {
            try
            {
                var path = SourcePath();
                if (!IsWarmableSpiralExtension(path) ||
                    (_framesKey == path && _frames.Count > 0) || Decoding is { IsCompleted: false }) return;
                _wantedPath = path;
                Decoding = DecodeThenRefresh(path, warmUpOnly: true);
            }
            catch (Exception ex) { Log.Debug("Spiral: warm-up failed: {E}", ex.Message); }
        }

        private static void BeginDecode(Visual host, string path)
        {
            _decodeHost = host;
            if (Decoding is { IsCompleted: false }) return;
            Decoding = DecodeThenRefresh(path, warmUpOnly: false);
        }

        private static async Task DecodeThenRefresh(string path, bool warmUpOnly = false)
        {
            var runId = _runId;
            var version = FileVersion(path);
            await Task.Yield();
            var (frames, delay) = await Task.Run(() =>
            {
                if (warmUpOnly && path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)
                    && !ConditioningControlPanel.Services.Arcademy.ArcademyLocalAssets.IsAnimatedWebpFile(path))
                    return (new List<Bitmap>(), TimeSpan.Zero);
                return Decode(path);
            });
            var host = _decodeHost;
            _decodeHost = null;
            if (runId != _runId || _wantedPath != path)
            {
                // WPF :1923-1929: a warm-up nobody waits on still fills the cache if nothing is on screen.
                if (host == null && frames.Count > 0 && _framesKey != path && Windows.Count == 0 && Hosted.Count == 0)
                {
                    foreach (var old in _frames) old.Dispose();
                    (_frames, _framesKey, _delay, _index) = (frames, path, delay, 0);
                }
                else foreach (var frame in frames) frame.Dispose();
                Decoding = null;
                if (host != null && IsReconciling) Refresh(host);
                return;
            }
            if (frames.Count == 0)
            {
                if (!warmUpOnly)
                {
                    FailedSources[path] = version;
                    Log.Warning("Spiral: no frames decoded from {Path}; spiral not shown", path);
                }
            }
            else
            {
                foreach (var old in _frames) old.Dispose();
                (_frames, _framesKey, _delay, _index) = (frames, path, delay, 0);
            }
            Decoding = null;
            if (host != null) Refresh(host);
        }

        /// <summary>WPF DecodeGifFrames on SkiaSharp: every frame composited in order (so partial GIF
        /// frames are correct), the kept ones scaled to the <see cref="SpiralFrames.Plan"/> size.</summary>
        /// <param name="fitLongSide">When &gt; 0, frames are scaled further so the long side is at most this many
        /// pixels (the corner GIF decodes to the pixels its overlay occupies, WPF CornerGifMedia).</param>
        /// <param name="maxFrames">When &gt; 0, at most this many frames are kept, strided across the whole
        /// animation (the chaos wash keeps 40, WPF ChaosFlashOverlay.cs:222 after the #476 OOM).</param>
        /// <param name="flash">Plan with the flash rules instead (<see cref="FlashFrames"/>): <paramref name="fitLongSide"/>
        /// is the display long side, capped at 2048, and <paramref name="maxFrames"/> is ignored.</param>
        /// <param name="maxMemoryBytes">When positive, cap kept frames by their scaled byte size (minimum ten).</param>
        /// <param name="maxDecodedFrames">When positive, bound the frames visited, including discarded frames.</param>
        /// <param name="maxSourcePixels">When positive, reject larger source canvases before allocating them.</param>
        /// <param name="averageFrameDelay">Use WPF AnimatedWebp timing (average kept frame, times the stride).</param>
        /// <param name="cancellationToken">Cancel a removed cascade faller's pending decode.</param>
        /// <param name="allFramesBudgetBytes">When positive, keep every frame if the scaled frames fit this many bytes.</param>
        /// <param name="averageKeptFramesOnly">When true (with <paramref name="flash"/> false), average only kept frames with positive duration (under 10 ms -> 100 ms) times the stride.</param>
        /// <param name="timeBudget">When set, stop decoding after this long and keep the frames made so far (at least one).</param>
        /// <param name="maxWait">Remaining burst time, checked before waiting and again before starting a decode.</param>
        internal static (List<Bitmap> Frames, TimeSpan Delay) Decode(string path, int fitLongSide = 0, int maxFrames = 0,
            List<TimeSpan>? frameDurations = null, bool flash = false, long maxMemoryBytes = 0, int maxDecodedFrames = 0,
            long maxSourcePixels = 0, bool averageFrameDelay = false, CancellationToken cancellationToken = default, long allFramesBudgetBytes = 0,
            bool averageKeptFramesOnly = false, TimeSpan? timeBudget = null, Func<TimeSpan>? maxWait = null) =>
            RunGatedDecode(() => DecodeCore(path, fitLongSide, maxFrames, frameDurations, flash, maxMemoryBytes,
                maxDecodedFrames, maxSourcePixels, averageFrameDelay, cancellationToken, allFramesBudgetBytes, averageKeptFramesOnly, timeBudget), cancellationToken, maxWait);

        // WPF AnimatedWebp.cs:62-84: bound native decode memory across concurrent callers.
        private static readonly SemaphoreSlim DecodeGate = new(2, 2);

        internal static T RunGatedDecode<T>(Func<T> decode, CancellationToken cancellationToken = default, Func<TimeSpan>? maxWait = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var left = maxWait?.Invoke();
            if (left <= TimeSpan.Zero || !DecodeGate.Wait(left ?? Timeout.InfiniteTimeSpan, cancellationToken))
                throw new TimeoutException("Picture decoders are busy");
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (maxWait?.Invoke() <= TimeSpan.Zero) throw new TimeoutException("Flash burst expired");
                return decode();
            }
            finally { DecodeGate.Release(); }
        }

        private static (List<Bitmap> Frames, TimeSpan Delay) DecodeCore(string path, int fitLongSide, int maxFrames,
            List<TimeSpan>? frameDurations, bool flash, long maxMemoryBytes, int maxDecodedFrames, long maxSourcePixels,
            bool averageFrameDelay, CancellationToken cancellationToken, long allFramesBudgetBytes, bool averageKeptFramesOnly, TimeSpan? timeBudget)
        {
            var frames = new List<Bitmap>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var codec = SKCodec.Create(path);
                if (codec is null) return (frames, TimeSpan.FromMilliseconds(100));
                // WPF AnimatedWebp.cs:175: refuse an oversized canvas (>4096x4096 for flashes) before allocating it.
                var sourceCap = maxSourcePixels > 0 ? maxSourcePixels : (flash ? FlashFrames.MaxSourcePixels : 0);
                if (sourceCap > 0 && (codec.Info.Width <= 0 || codec.Info.Height <= 0 ||
                    (long)codec.Info.Width * codec.Info.Height > sourceCap))
                    return (frames, TimeSpan.FromMilliseconds(100));
                var count = Math.Max(1, codec.FrameCount);
                var info = codec.FrameInfo;
                var plan = SpiralFrames.Plan(codec.Info.Width, codec.Info.Height, count,
                    info.Length > 0 ? info[0].Duration : 100);
                var decodeCount = count;
                if (flash)
                {
                    var f = FlashFrames.Plan(codec.Info.Width, codec.Info.Height, count, fitLongSide);
                    (plan.Width, plan.Height, plan.Frames, plan.Step, decodeCount) = (f.Width, f.Height, f.Keep, f.Step, f.DecodeCount);
                }
                else if (fitLongSide > 0 && Math.Max(plan.Width, plan.Height) > fitLongSide)
                {
                    var k = fitLongSide / (double)Math.Max(plan.Width, plan.Height);
                    plan.Width = Math.Max(1, (int)Math.Round(plan.Width * k));
                    plan.Height = Math.Max(1, (int)Math.Round(plan.Height * k));
                }
                // Keep every frame only when the displayed frames fit the budget; else keep the stride above.
                if (!flash && allFramesBudgetBytes > 0 && (long)count * plan.Width * plan.Height * 4 <= allFramesBudgetBytes)
                    (plan.Frames, plan.Step) = (count, 1);
                if (!flash && maxMemoryBytes > 0)
                {
                    // Cascade frames are budgeted at their displayed size, not their source size.
                    plan = SpiralFrames.Plan(plan.Width, plan.Height, count,
                        info.Length > 0 ? info[0].Duration : 100);
                    long bytesPerFrame = (long)plan.Width * plan.Height * 4;
                    int memoryFrames = (int)Math.Max(10, maxMemoryBytes / Math.Max(1, bytesPerFrame));
                    maxFrames = maxFrames > 0 ? Math.Min(maxFrames, memoryFrames) : memoryFrames;
                }
                if (maxDecodedFrames > 0) decodeCount = Math.Min(decodeCount, maxDecodedFrames);
                if (!flash && maxFrames > 0 && plan.Frames > maxFrames)
                {
                    var step = (int)Math.Ceiling(decodeCount / (double)maxFrames);
                    (plan.Frames, plan.Step) = (maxFrames, step);
                }
                // Sampling past a hard decode ceiling can leave even a long GIF with just frame zero.
                if (decodeCount < count && plan.Frames > 0)
                    plan.Step = Math.Min(plan.Step, (int)Math.Ceiling(decodeCount / (double)plan.Frames));
                var full = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                using var canvas = new SKBitmap(full);
                // Bitmap takes its own copy. At native size the decoder canvas is already in
                // the requested format, so it can supply that copy directly for every frame.
                using var scaled = plan.Width == full.Width && plan.Height == full.Height ? null :
                    new SKBitmap(new SKImageInfo(plan.Width, plan.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
                var pixels = scaled ?? canvas;
                int canvasStateFrame = -1;
                int backupStateFrame = -1;
                byte[]? backup = null;
                long keptMs = 0;
                var keptTimed = 0;
                long visitedMs = 0;
                var visitedCount = 0;
                for (var i = 0; i < decodeCount && (frameDurations != null
                    ? i < (long)plan.Frames * plan.Step : frames.Count < plan.Frames); i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (frames.Count > 0 && clock.Elapsed > timeBudget)
                    {
                        Log.Information("Animation decode out of time after {Ms} ms: kept {Kept} of {Planned} frames from {Path}",
                            clock.ElapsedMilliseconds, frames.Count, plan.Frames, CornerGifPlanner.LogWhere(path));
                        break;
                    }
                    var hasInfo = i < info.Length;
                    var fi = hasInfo ? info[i] : default;
                    var req = hasInfo ? fi.RequiredFrame : -1;
                    var willRestorePrev = hasInfo && fi.DisposalMethod == SKCodecAnimationDisposalMethod.RestorePrevious;
                    if (willRestorePrev)
                    {
                        backup ??= new byte[canvas.ByteCount];
                        canvas.GetPixelSpan().CopyTo(backup);
                        backupStateFrame = canvasStateFrame;
                    }
                    if (req == -1)
                    {
                        canvas.Erase(SKColors.Transparent);
                        canvasStateFrame = -1;
                    }
                    int priorArg = canvasStateFrame == req ? req : -1;
                    var r = codec.GetPixels(full, canvas.GetPixels(), new SKCodecOptions(i, priorArg));
                    if (r != SKCodecResult.Success && r != SKCodecResult.IncompleteInput) break;
                    canvasStateFrame = i;

                    var rawMs = hasInfo ? fi.Duration : 100;
                    var normalizedMs = SpiralFrames.NormalizeDelayMs(rawMs);
                    visitedMs += normalizedMs;
                    visitedCount++;
                    if (frameDurations != null)
                    {
                        // A sampled frame holds for the sum of the source frames it replaces.
                        // Unlike ambient spirals, round GIFs keep long holds and unequal delays.
                        if (i % plan.Step == 0) frameDurations.Add(TimeSpan.Zero);
                        frameDurations[^1] += TimeSpan.FromMilliseconds(normalizedMs);
                    }
                    if (i % plan.Step == 0)
                    {
                        if (hasInfo && fi.Duration > 0) { keptMs += fi.Duration; keptTimed++; }
                        if (scaled != null) canvas.ScalePixels(scaled, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
                        frames.Add(new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, pixels.GetPixels(),
                            new PixelSize(plan.Width, plan.Height), new Vector(96, 96), pixels.RowBytes));
                    }

                    if (willRestorePrev)
                    {
                        System.Runtime.InteropServices.Marshal.Copy(backup!, 0, canvas.GetPixels(), backup!.Length);
                        canvasStateFrame = backupStateFrame;
                    }
                    else if (hasInfo && fi.DisposalMethod == SKCodecAnimationDisposalMethod.RestoreBackgroundColor)
                    {
                        var nextReq = i + 1 < count && i + 1 < info.Length ? info[i + 1].RequiredFrame : -1;
                        if (nextReq == -1)
                        {
                            canvas.Erase(SKColors.Transparent);
                            canvasStateFrame = -1;
                        }
                        else
                        {
                            canvas.Erase(SKColors.Transparent, fi.FrameRect);
                            canvasStateFrame = i;
                        }
                    }
                }
                cancellationToken.ThrowIfCancellationRequested();
                Log.Information("Spiral: decoded {Count} frames ({W}x{H}) from {Path}", frames.Count, plan.Width, plan.Height, CornerGifPlanner.LogWhere(path));
                double delay;
                if (flash)
                {
                    // The loop can finish once it has copied the last sample. Include the
                    // tail of that stride from the header without decoding any extra pixels.
                    if (frames.Count == plan.Frames)
                        for (var i = visitedCount; i < decodeCount && i < info.Length; i++)
                            visitedMs += SpiralFrames.NormalizeDelayMs(info[i].Duration);
                    // A long hold can coincide with every retained frame. The skipped frames have
                    // their own delays, so account for the whole decoded span before averaging.
                    delay = plan.Step > 1 && frames.Count > 0
                        ? Math.Clamp((double)visitedMs / frames.Count, 10, 2000)
                        : FlashFrames.DelayMs(keptMs, keptTimed, plan.Step);
                }
                else if (averageKeptFramesOnly)
                {
                    // WPF AnimatedWebp.cs:235-244: average only kept frames with positive duration, then account for the stride.
                    double average = keptTimed > 0 ? (double)keptMs / keptTimed : 100;
                    if (average < 10) average = 100;
                    delay = Math.Clamp(average * plan.Step, 10, 2000);
                }
                else
                {
                    double average = visitedCount > 0 ? (double)visitedMs / visitedCount : 100.0;
                    delay = Math.Clamp(average * plan.Step, 10.0, 2000.0);
                }
                return (frames, TimeSpan.FromMilliseconds(delay));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                foreach (var frame in frames) frame.Dispose();
                throw;
            }
            catch (Exception ex)
            {
                Log.Warning("Spiral: failed to decode {Path}: {E}", CornerGifPlanner.LogWhere(path), ex.Message);
                // A duration is recorded before its bitmap; drop it if that bitmap threw.
                if (frameDurations?.Count > frames.Count)
                    frameDurations.RemoveRange(frames.Count, frameDurations.Count - frames.Count);
                return (frames, TimeSpan.FromMilliseconds(100));
            }
        }
    }

    /// <summary>One screen of spiral: WPF CreateSpiralGifWindow's borderless, transparent, topmost,
    /// no-taskbar, no-activate window holding a centred UniformToFill Image in a clipping Grid. The
    /// Win32 style mapping is <see cref="TintOverlayWindow"/>'s.</summary>
    internal sealed class SpiralOverlayWindow : Window
    {
        private readonly Panel _layers;
        private readonly List<IDisposable> _tileBindings = new();
        private Rect[] _tileRects = Array.Empty<Rect>();
        private WhirlpoolCanvas? _pool;
        private PixelRect _px;
        /// <summary>The monitor rect this window was placed on, in device pixels (WPF ReassertBoundsFor's expected rect).</summary>
        internal PixelRect TargetPx => _px;
        private double _scale = 1;

        internal readonly Image Spiral = new()
        {
            Stretch = Stretch.UniformToFill,
            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
        };

        public SpiralOverlayWindow()
        {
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
            Width = 640;
            Height = 400;
            Content = _layers = new Panel { ClipToBounds = true, Children = { Spiral } };
            ScalingChanged += (_, _) => TintOverlayWindow.RestoreBoundsAfterScaling(this, _px);
        }

        /// <summary>The monitor this window covers, in device pixels, for the pool.</summary>
        internal void Place(PixelRect px, double scale)
        {
            _px = px;
            _scale = scale > 0 ? scale : 1;
        }

        internal WhirlpoolCanvas? Pool => _pool;

        /// <summary>The Whirlpool over the picture, or gone.</summary>
        internal void SetPool(bool on)
        {
            if (on == (_pool != null)) return;
            if (on) _layers.Children.Add(_pool = new WhirlpoolCanvas(_px, _scale));
            else { _layers.Children.Remove(_pool!); _pool = null; }
        }

        internal void InvalidatePool() => _pool?.InvalidateVisual();

        /// <summary>The Chaos wash: one picture per tile (<see cref="WashTiles"/>), WPF ChaosFlashOverlay
        /// LayoutTiles (ConditioningControlPanel/Chaos/ChaosFlashOverlay.cs:304-358). <see cref="Spiral"/>
        /// stays the first tile and carries the frames; the others read its Source. One tile = the old
        /// centred full-window image.</summary>
        internal void LayoutTiles(IReadOnlyList<Rect> tiles)
        {
            if (tiles.SequenceEqual(_tileRects)) return; // WPF ChaosFlashOverlay.cs:331
            _tileRects = tiles.ToArray();
            foreach (var b in _tileBindings) b.Dispose();
            _tileBindings.Clear();
            foreach (var extra in _layers.Children.OfType<Image>().Where(i => i != Spiral).ToList()) _layers.Children.Remove(extra);
            if (tiles.Count <= 1)
            {
                Spiral.ClearValue(WidthProperty); Spiral.ClearValue(HeightProperty); Spiral.ClearValue(MarginProperty);
                Spiral.ClearValue(ClipToBoundsProperty);
                Spiral.HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center;
                Spiral.VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center;
                return;
            }
            for (var i = 0; i < tiles.Count; i++)
            {
                var img = Spiral;
                if (i > 0)
                {
                    img = new Image { Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
                    _tileBindings.Add(img.Bind(Image.SourceProperty, Spiral.GetObservable(Image.SourceProperty)));
                    _layers.Children.Insert(i, img);
                }
                img.HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left;
                img.VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top;
                img.Width = tiles[i].Width; img.Height = tiles[i].Height; img.ClipToBounds = true;
                img.Margin = new Thickness(tiles[i].X, tiles[i].Y, 0, 0);
            }
        }
    }
}
