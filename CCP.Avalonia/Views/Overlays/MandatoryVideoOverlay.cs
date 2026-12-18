using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using LibVLCSharp.Shared;
using ConditioningControlPanel.Services.Video;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// The Avalonia <see cref="IMandatoryVideoHost"/>, after WPF VideoService.StartVideoPlayback /
    /// CreateLibVLCVideoWindow / SetupStrictHandlers / SetupAttention / CloseAll: a borderless, topmost,
    /// full-screen black window per targeted screen (GlobalTargetMonitor/DualMonitorEnabled, secondaries
    /// capped as WPF ShouldFillSecondaryMonitors), the clip letterboxed in each over WPF's blurred fill
    /// (VideoBlurredBackgroundEnabled), with the attention targets on top. One decoder on the shared
    /// LibVLC feeds every screen (WPF ran one muted decoder per secondary), with audio at
    /// master x video volume; other apps are ducked while it plays (AudioDuckingEnabled).
    /// The Esc grace pause (WPF #735) draws its Paused/Resume card inside each video window, not as a
    /// separate topmost window; the clip guards (Core <see cref="MandatoryVideoScheduler.Guard"/>) run
    /// on a 1 s UI timer: a dead (8 s) or lost (5 s without frames) output replays the clip once, as
    /// WPF's vout heal, but on the same shared LibVLC (docs/avalonia-decisions.html). Ambient bubbles
    /// are paused by the Core scheduler.
    /// Missing against WPF: off-thread player rescue, the gaze attention input and remaining z-order parity.
    /// </summary>
    internal sealed partial class MandatoryVideoOverlay : IMandatoryVideoHost
    {
        public bool BrowserMediaBlocksScheduledVideo => Views.Windows.LockCardWindow.WebVideoClaimed
            || (CoreSettings.Current.ProtectBrowserVideoPlayback && Views.Tabs.SettingsTabView.InterruptingBrowserMediaBusy);

        public bool FeedOwnsTheScreen => Dispatcher.UIThread.Invoke(global::ConditioningControlPanel.Avalonia.Views.Games.GameWindow.IsForYouOnScreen);

        public void Freeze() => SubliminalWhisperShow.FreezeForVideo();
        public void FinishFreeze(bool cancelled) => SubliminalWhisperShow.FinishVideoFreeze(cancelled);
        public static MandatoryVideoOverlay Instance { get; } = new();
        private MandatoryVideoScheduler _scheduler = null!;
        public MandatoryVideoScheduler Scheduler   // tests swap in a fixed library
        {
            get => _scheduler;
            internal set
            {
                if (_scheduler != null)
                {
                    _scheduler.NoVideos -= ShowNoVideos;
                    _scheduler.VideoCancelled -= CancelPendingCreditLinks;
                    _scheduler.VideoCancelled -= ReleaseInAppQuietForForceCleanup;
                }
                _scheduler = value;
                value.NoVideos += ShowNoVideos;
                value.VideoCancelled += CancelPendingCreditLinks;
                value.VideoCancelled += ReleaseInAppQuietForForceCleanup;
            }
        }

        private Action? _refreshFloating;
        internal Action<Window> ApplyFloatingPassive { get; set; } = X11Overlay.SetPassive;
        internal Func<Window, PixelRect[]?, bool, bool> FloatingInputRegionWriter { get; set; } =
            (window, rects, sync) => X11Overlay.SetWindowInputRegion(window, rects, sync);
        internal Action<Window> DenyVideoMouseActivate { get; set; } = w => Win32Window.DenyMouseActivate(w);
        internal Action<Window, bool> MakeVideoNonActivating { get; set; } = (w, tool) => Win32Window.MakeNonActivating(w, tool);
        internal Action<Window> RaiseVideoWindow { get; set; } = DefaultRaiseVideoWindow;

        private static void DefaultRaiseVideoWindow(Window window)
        {
            if (!window.IsVisible) return;
            Win32Window.RaiseNonActivating(window);
            X11Overlay.RaiseManaged(window);
            X11Overlay.LiftKeptOnTop(except: window);
        }
        /// <summary>One screen's window: blurred fill + scrim, the clip, and the attention plane.</summary>
        internal sealed record Surface(Window Window, Image Fill, Border Scrim, Image Video, Canvas Layer, Border Grace, TextBlock Countdown, VideoButtons Buttons, Panel Picture, FloatingVideoReveal? Reveal = null)
        {
            /// <summary>Floating only: the grace card's own screen-centred window while paused (WPF GracePauseOverlayWindow).</summary>
            internal Window? GraceHost { get; set; }
            /// <summary>Floating only: the size budget the picture is fitted in, and the size it got (FitFloatingFrame).</summary>
            internal (Size Box, Size Fit)? Fitted { get; set; }
            internal global::Avalonia.Platform.Screen? Screen { get; init; }
            internal EventHandler<KeyEventArgs>? PanicTunnel { get; init; }
            internal Action<KeyEventArgs>? OnKey { get; init; }
        }

        private readonly List<Surface> _surfaces = new();
        private readonly List<Window> _messages = new();
        private readonly List<Target> _targets = new();
        private readonly List<List<Target>> _attentionBatches = new();
        private bool _attentionHoldArmed;
        private readonly List<(List<Target> Targets, AttentionToyButtonBinding Binding)> _toyBatches = new();
        private List<double> _spawnTimes = new();
        private MediaPlayer? _player;
        private double _videoFadeSeconds;
        private Services.Video.VideoReveal? _videoReveal;
        private Media? _media;
        private VlcFrameSink? _sink;
        private WriteableBitmap? _fill;
        private bool _attention, _gracePaused, _graceConsumed, _safetyLengthArmed;
        private volatile bool _closing;
        private IDisposable? _duckLease;
        internal bool HoldsAudioDuck => Volatile.Read(ref _duckLease) != null && Scheduler.IsPlaying;
        /// <summary>"Quiet other audio during mandatory videos" (WPF main #6819): the app's own background audio (brain
        /// drain, the radio, the layered bed), which the duck above does not reach. Never other programs.</summary>
        internal static readonly ConditioningControlPanel.Services.Audio.VideoAudioQuiet InAppQuiet = new(() => new ConditioningControlPanel.Services.Audio.IVideoQuietTarget?[]
        {
            Platform.BrainDrainPlayer.Instance, Platform.RadioService.IfCreated, Platform.LayeredAudio.Instance,
        });
        /// <summary>1 while this video holds <see cref="InAppQuiet"/>; released beside the duck lease.</summary>
        private int _didQuiet;
        /// <summary>WPF ForceCleanup (panic, stuck video, session switch): levels come back, but paused radio or brain
        /// drain stays paused (a restore must never undo a panic). Runs before the scheduler's CloseAll, so the resuming
        /// release there finds nothing held.</summary>
        private void ReleaseInAppQuietForForceCleanup()
        {
            if (Interlocked.Exchange(ref _didQuiet, 0) == 0) return;
            try { InAppQuiet.End(resume: false); }
            catch (Exception ex) { Log.Debug("ForceCleanup: in-app audio restore failed - {Error}", ex.Message); }
        }
        /// <summary>WPF _safetyTimer / _fallbackSafetyTimer: wall clock, length + 5 s (else the fallback).
        /// Only a grace pause suspends it; a voice pause (PausePrimary) does not.</summary>
        internal readonly ConditioningControlPanel.Services.Video.VideoSafetyDeadline SafetyDeadline = new();
        private long _watchedMs;
        private VideoPlaybackClock? _cutClock;
        internal VideoWedgeWatchdog? _wedge;
        internal bool VetoStrictClose(bool playing) => MandatoryVideoScheduler.StrictVetoesClose(playing, _closing, _wedge?.StallSeen == true);
        // Quarantined graphs must survive even if the blocked native call eventually returns.
        private static readonly List<object> _quarantinedPlayback = new();
        internal int StopGraceMs { get; set; } = 5000; // WPF: 1 s plus 4 s straggler grace
        private IMandatoryPlayback? _playback;
        private double _primaryDurationSeconds;
        private Task? _pendingStop;
        private LibVLC? _pendingStopOwner, _playingEngine, _videoEngine;
        private bool _engineUnusable;
        private static readonly List<LibVLC> _retiredVideoEngines = new();
        internal int PendingStopWaitMs { get; set; } = 2000;
        internal Func<bool>? ReplaceEngineForTests { get; set; }
        internal Func<LibVLC?>? PlaybackEngineForTests { get; set; }
        private readonly Func<IMandatoryPlayback>? _playbackFactory;
        internal Random CutRandom { get; set; } = Random.Shared;
        private bool _cutStartChosen;
        /// <summary>LibVLC passes of the current clip (WPF VideoService.cs:68 _loopPasses); 1 = plays once.</summary>
        internal int LoopPasses { get; private set; } = 1;

        // UI thread only. Poll the native position after choosing the slice, never credit the seek.
        private void SampleCutPlayback()
        {
            if (_cutClock == null || _playback == null || _gracePaused) return;
            if (!_cutStartChosen && (_playback.IsPlaying || _browser != null) && _playback.IsSeekable && _playback.Length > 0)
            {
                _cutStartChosen = true;
                var segment = Scheduler.RandomSegmentSeconds;
                var start = segment > 0 ? VideoLengthCapRules.StartOffsetMs(segment, _playback.Length, CutRandom)
                    : CoreSettings.Current.VideoCutRandomStart
                        ? VideoLengthCapRules.StartOffsetMs(CoreSettings.Current.VideoMaxDurationSeconds, _playback.Length, CutRandom) : 0;
                if (start > 0)
                {
                    _playback.Time = start;
                    _cutClock.ResetPosition();
                    return; // wait for the native seek before taking a baseline
                }
            }
            if (_browser != null) return;
            _cutClock.Observe(_playback.Time, (long)Time.GetElapsedTime(0).TotalMilliseconds, LoopPasses > 1 ? _playback.Length : 0);
        }

        // WPF Services/Video/VideoService.cs:2783: the primary player's raw millisecond clock
        // (raised through PlaybackTimeMsChanged below).
        internal void ReportPlaybackTime(long milliseconds)
        {
            Interlocked.Exchange(ref _watchedMs, milliseconds);
            RaisePlaybackTime(milliseconds);
        }
        /// <summary>Stopwatch timestamp of the last frame shown (tests age it to fake a lost output).</summary>
        internal long FrameTs;
        private bool _healUsed, _strict;
        private string _path = "";
        private readonly Stopwatch _sinceFrame = new();
        /// <summary>Max-length cap seconds this clip spent before its one heal replay.</summary>
        private double _capSpent;
        /// <summary>Test seam (like <see cref="FrameTs"/>): seconds added to this play's clip clock; reset per play.</summary>
        internal double PlayedSkew { get; set; }
        private DateTime _lastGraceUtc, _gracePausedAt;
        /// <summary>The grace pause's wall clock (dedup, countdown, auto-resume); tests step it.</summary>
        internal TimeProvider Time { get; set; } = TimeProvider.System;
        private DateTime Now => Time.GetUtcNow().UtcDateTime;
        private DispatcherTimer? _graceTimer, _guard;
        private readonly Stopwatch _sinceShow = new();
        /// <summary>WPF <c>DateTime.Now - _startTime</c> (VideoService.cs:5646): the attention clock. Only a grace pause
        /// holds it (ResumeFromGrace shifts <c>_startTime</c>, :6468); a voice or Deeper hold (PausePrimary, :647-657)
        /// leaves it running, so targets keep spawning, moving and expiring through such a hold.</summary>
        private readonly Stopwatch _attentionClock = new();
        private readonly Stopwatch _sinceReady = new();

        // WPF VideoService.cs:2305: the game owns its lead-in, answer and retry cards too. A forced Test
        // (WPF VideoFeatureControl.xaml.cs:547-553, ForceReset then TriggerVideo) plays at once.
        public bool BubbleCountActive => !Views.Windows.LockCardWindow.ForcedRun && CoreEngine.BubbleCount?.IsBusy == true;

        private MandatoryVideoOverlay() : this(null) { }

        /// <summary>Tests only: an injected decoder replaces LibVLC and the windows.</summary>
        internal MandatoryVideoOverlay(Func<IMandatoryPlayback>? playbackFactory)
        {
            _playbackFactory = playbackFactory;
            FloatingRoute = playbackFactory != null ? _ => true
                : path => ConditioningControlPanel.Services.Video.Browser.BrowserVideoGate.ShouldUseBrowser(path);
            Scheduler = new MandatoryVideoScheduler(this)
            {
                DurationOf = LengthOf,
                RemoteMedia = true,
                CascadeIsRaining = () => Views.Chaos.ChaosGifCascadeOverlay.IsRaining,
                // WPF VideoService _packVideoQueue: active content-pack clips join the pick.
                PackVideos = new ConditioningControlPanel.Services.PackMediaPool(ConditioningControlPanel.Services.ContentPackStore.VideoType),
            };
        }

        /// <summary>WPF VideoService.MetadataCache: created on first use; a miss starts a background
        /// LibVLC parse when the shared engine is available, while browser meta backfills without it.</summary>
        private static readonly object _lengthsLock = new();
        private static VideoMetadataCache? _lengths;
        private static LibVLC? _lengthsOwner;
        internal static VideoMetadataCache MetadataCache()
        {
            var vlc = LibVlcAudio.Shared;
            lock (_lengthsLock)
            {
                if (_lengths == null || !ReferenceEquals(_lengthsOwner, vlc))
                {
                    _lengths?.Flush();
                    _lengthsOwner = vlc;
                    _lengths = new VideoMetadataCache(vlc);
                }
                return _lengths;
            }
        }
        internal static double? LengthOf(string path)
        {
            var cache = MetadataCache();
            var d = cache.TryGetDuration(path);
            if (d == null) _ = cache.GetOrComputeDurationAsync(path);
            return d;
        }
        // WPF EmiOffers.VideoCtx reads the warm cache only: never claim a length it has not measured.
        internal static double? TryCachedLengthOf(string path) => _lengths?.TryGetDuration(path);

        /// <summary>WPF FypAssetManifest.cs:101-106 (App.Video.MetadataCache.TryGetDuration): the cache
        /// is created (loading its file) on first use, but a miss stays unknown without a parse.</summary>
        internal static double? CachedLengthOf(string path) => MetadataCache().TryGetDuration(path);

        /// <summary>The global panic listener can stop a video right now (LockCardWindow #875's
        /// PanicHookIsInstalled). Tests swap it.</summary>
        internal static Func<bool> PanicListenerLive = () => PanicListeners.Live;

        /// <summary>WPF VideoService.PrimaryPlaybackTimeMsChanged (:677): the playhead the funscript
        /// follows (FunScriptService.SubscribePlaybackTime, seeded in App). Raised on LibVLC's thread.</summary>
        internal event Action<long>? PlaybackTimeMsChanged;

        internal void RaisePlaybackTime(long ms)
        {
            try { PlaybackTimeMsChanged?.Invoke(ms); }
            catch (Exception ex) { Log.Debug("PlaybackTimeMsChanged handler error: {Error}", ex.Message); }
        }

        /// <summary>The FunScriptService.SubscribePlaybackTime seam (WPF App.xaml.cs:3218-3223).</summary>
        internal static Action? SubscribePlaybackTime(Action<long> handler)
        {
            Instance.PlaybackTimeMsChanged += handler;
            return () => Instance.PlaybackTimeMsChanged -= handler;
        }

        internal IReadOnlyList<Window> Windows => AllSurfaces.Select(s => s.Window).ToList();
        internal IReadOnlyList<Surface> Surfaces => _surfaces;
        internal IReadOnlyList<Window> Messages => _messages;
        internal VlcFrameSink? Sink => _sink;
        internal bool PlaybackActive => _playback != null;

        /// <summary>WPF VideoService.GetPrimaryDurationSeconds (:580): length of the active primary clip in seconds, or 0.</summary>
        public double GetPrimaryDurationSeconds()
        {
            try
            {
                if (_closing) return 0;
                var playback = Volatile.Read(ref _playback);
                if (playback != null && (playback is not NativeMandatoryPlayback || Dispatcher.UIThread.CheckAccess()))
                {
                    var len = playback.Length;
                    if (len > 0) return len / 1000.0;
                }
                var cached = Volatile.Read(ref _primaryDurationSeconds);
                return cached > 0 && double.IsFinite(cached) ? cached : 0;
            }
            catch { return 0; }
        }
        internal Func<IMandatoryPlayback>? RoutedPlaybackForTests { get; set; }
        internal int LiveTargets => _targets.Count;
        internal IEnumerable<Target> GazeTargets => _gracePaused ? Enumerable.Empty<Target>() : _targets.AsEnumerable().Reverse();
        /// <summary>This clip arms the attention checks (never on a floating window).</summary>
        internal bool AttentionArmed => _attention;
        /// <summary>Milliseconds from Show to the first frame on screen; -1 until then.</summary>
        internal long FirstFrameMs { get; set; } = -1;
        /// <summary>Total ms spent downscaling blur fills, and how many (CCP perf check).</summary>
        internal double FillMs { get; private set; }
        internal int FillCount { get; private set; }

        internal Func<double?> VideoMinutes = () => App.Achievements?.Progress?.TotalVideoMinutes;
        internal Action FirstVideoMoment = () => Views.Windows.EmiDesk.EmiDeskService.Instance.Fire("firstVideoEver", null);

        public void Show(string path, bool strict) => Show(path, strict, null);
        public void Show(string path, bool strict, Action? started) => Dispatcher.UIThread.Invoke(() =>
        {
            // WPF VideoService.cs:3174-3185: offer the moment before either playback route.
            try { if (VideoMinutes() <= 0) FirstVideoMoment(); }
            catch (Exception ex) { Log.Debug(ex, "First video moment failed"); }
            _healUsed = false;   // WPF PlayVideo: one output heal per clip; the heal's replay keeps it spent
            _forceLibVlc = false;   // each clip gets one browser attempt
            _capSpent = 0;
            // WPF VideoService.cs:3082-3085: a cached remote clip keeps its URL identity (credit, remote guards).
            _source = Scheduler.ShowingPath ?? path;
            // WPF VideoService.cs:3091-3096: the configuration up front, in the video/panic trace.
            var cfg = CoreSettings.Current;
            VideoDiag.Log("VIDEO", string.Format(
                "BEGIN {0} strict={1} voutRetry={2} blurBg={3} hwDecode={4} dualMon={5}",
                Path.GetFileName(path), strict, false, cfg.VideoBlurredBackgroundEnabled,
                cfg.VideoForceHardwareDecoding, cfg.DualMonitorEnabled));
            _attentionLeadFromPreRoll = true;   // the run's own clip: its attention clock started with the pre-roll
            Play(path, strict, () => { if (Floating) SpawnTogetherExtras(); started?.Invoke(); });
        });

        private void Play(string path, bool strict, Action? started = null)
        {
            _videoReveal?.Dispose();
            _videoReveal = null;
            var muted = _userMuted;
            if (_playback != null || _surfaces.Count > 0) CloseAll();
            var generation = Interlocked.Increment(ref _escapeGeneration);
            var pending = _pendingStop;
            if (pending != null && !pending.IsCompletedSuccessfully)
            {
                _ = AwaitStopAsync(pending, _pendingStopOwner, generation, path, strict, muted, started);
                return;
            }
            if ((_engineUnusable || LibVlcAudio.IsRetired(_videoEngine)) && !ReplaceVideoEngine(_videoEngine ?? _pendingStopOwner))
            {
                Dispatcher.UIThread.Post(() => { if (generation == EscapeGeneration) Scheduler.End(); });
                return;
            }
            _pendingStop = null;
            if (PlayReady(path, strict, muted)) started?.Invoke();
        }

        // WPF VideoService.cs:7848-7882: do not build a player over the preceding Stop.
        // Await without blocking the dispatcher, and invalidate the continuation on any later close/play.
        private async Task AwaitStopAsync(Task pending, LibVLC? owner, int generation, string path, bool strict, bool muted, Action? started)
        {
            VideoDiag.Log("VIDEO", $"pre-roll: 1 previous Stop() task(s) still running - waiting up to {PendingStopWaitMs}ms");
            var sw = Stopwatch.StartNew();
            await Task.WhenAny(pending, Task.Delay(PendingStopWaitMs)).ConfigureAwait(false);
            if (!pending.IsCompleted) VideoDiag.Log("VIDEO", $"pre-roll: previous Stop() overran {sw.ElapsedMilliseconds}ms, stillRunning=True");
            Dispatcher.UIThread.Post(() =>
            {
                if (generation != EscapeGeneration) return;
                if ((!pending.IsCompletedSuccessfully || _engineUnusable || LibVlcAudio.IsRetired(owner)) && !ReplaceVideoEngine(owner))
                {
                    Dispatcher.UIThread.Post(() => { if (generation == EscapeGeneration) Scheduler.End(); });
                    return;
                }
                if (ReferenceEquals(_pendingStop, pending)) _pendingStop = null;
                try { if (PlayReady(path, strict, muted)) started?.Invoke(); }
                catch (Exception ex)
                {
                    Log.Error(ex, "VideoService: deferred show failed");
                    if (generation == EscapeGeneration)
                    {
                        if (Scheduler.IsPlaying) Scheduler.End(); else CloseAll();
                    }
                }
            });
        }

        private bool ReplaceVideoEngine(LibVLC? owner)
        {
            _engineUnusable = true;
            // At the cap WPF keeps playing on the current instance (VideoService.cs:1127-1137).
            if (!LibVlcAudio.Retire(owner)) { _engineUnusable = false; return true; }
            if (ReplaceEngineForTests is { } replace)
            {
                if (!replace()) return false;
                _engineUnusable = false;
                return true;
            }
            if (_playbackFactory != null) { _engineUnusable = false; return true; }
            if (owner != null)
            {
                lock (_retiredVideoEngines)
                    if (!_retiredVideoEngines.Contains(owner)) _retiredVideoEngines.Add(owner);
            }
            try
            {
                var replacement = LibVlcAudio.CreateIsolatedVideo();
                if (ReferenceEquals(replacement, owner) || ReferenceEquals(replacement, LibVlcAudio.Shared))
                    throw new InvalidOperationException("A fresh video engine is required");
                _videoEngine = replacement;
                _engineUnusable = false;
                return true;
            }
            catch (Exception ex) { Log.Warning(ex, "VideoService: replacement video engine failed"); return false; }
        }

        private const int WedgeStopBudgetMs = 3000;

        /// <summary>WPF VideoService.cs:7593-7632, 7653-7715: on the watchdog thread while the UI thread is
        /// wedged, so the player fields and floater list are not changing under this read.</summary>
        private void RescueWedge(VideoWedgeLadder.WedgeAction action)
        {
            var generation = EscapeGeneration;
            if (action == VideoWedgeLadder.WedgeAction.StopPlayers)
            {
                var players = _floaters.Select(f => f.Playback).Append(_playback)
                    .OfType<IMandatoryPlayback>().Where(p => p is not BrowserPlayback).ToArray();
                var stops = players.Select(p => Task.Run(() =>
                {
                    try { p.Stop(); }
                    catch (Exception ex) { Log.Debug(ex, "Wedge rescue: player stop failed"); }
                })).ToArray();
                VideoDiag.Log("WEDGE", $"UI THREAD WEDGED during playback - rung 1: off-thread player Stop() ({stops.Length} player(s))");
                if (!Task.WaitAll(stops, WedgeStopBudgetMs))
                {
                    Log.Warning("VideoService: a wedge rescue player stop is still running after {Ms} ms", WedgeStopBudgetMs);
                    VideoDiag.Log("WEDGE", $"at least one Stop() is STILL running after {WedgeStopBudgetMs}ms - leaving it to the quarantine path");
                }
            }
            else
            {
                VideoDiag.Log("WEDGE", "still wedged - rung 2: retiring the shared LibVLC instance");
                _engineUnusable = true;   // the next clip builds on a fresh engine
                LibVlcAudio.Retire(_playingEngine);
            }
            // Generation-guarded: a teardown that already ran (and its replacement clip) is left alone.
            Dispatcher.UIThread.Post(() => { if (generation == EscapeGeneration) Scheduler.RescueWedge(); });
        }

        internal Action GuardPresentation(Action callback)
        {
            var generation = EscapeGeneration;
            return () => { if (generation == EscapeGeneration) callback(); };
        }
        internal Action<T> GuardPresentation<T>(Action<T> callback)
        {
            var generation = EscapeGeneration;
            return value => { if (generation == EscapeGeneration) callback(value); };
        }

        private bool PlayReady(string path, bool strict, bool muted)
        {
            _wedge?.Dispose();   // a Show that failed before any surface skipped CloseAll: never leak its 1 s timers
            _wedge = new VideoWedgeWatchdog(cleaning: () => Volatile.Read(ref _closing), rescue: RescueWedge);
            _userMuted = muted;   // the output heal replays the same clip: its mute button state stays
            (_path, _strict) = (path, strict);
            ResetCreditBadges();
            WatchForLocks();
            _attentionLead = _attentionLeadFromPreRoll ? Scheduler.SecondsSincePreRoll : 0;
            _attentionLeadFromPreRoll = false;
            _sinceShow.Restart();
            _attentionClock.Restart();
            _sinceReady.Reset();
            _sinceFrame.Reset();
            PlayedSkew = 0;
            FirstFrameMs = -1;
            (_revealPlayingAtMs, _revealAdvancedMs, _revealLastTimeMs) = (null, 0, -1);
            _floatingOnScreen = false;
            _watchedMs = 0;
            Volatile.Write(ref _primaryDurationSeconds, 0);
            _cutClock = CoreSettings.Current.VideoMaxDurationSeconds > 0 || Scheduler.RandomSegmentSeconds > 0 ? new VideoPlaybackClock() : null;
            _cutStartChosen = false;
            FillMs = FillCount = 0;
            _graceConsumed = false;   // WPF PlayVideo: one grace pause per clip, replays included
            SafetyDeadline.Reset();
            SafetyDeadline.Arm(Now, 0);   // WPF StartFallbackSafetyTimer: armed before the length is known
            _safetyLengthArmed = false;
            // WPF DecidePresentation: full screen or ONE floating window, on a random targeted screen.
            Floating = Floats(strict);
            // WPF TryStartFloatingRun (FloatingInstances.cs:165-173) makes a LibVLC clip's run one window; joined windows
            // here are LibVLC players whatever the run's route, so "Most at once" holds for every clip (FloatingLimit).
            // WPF VideoService.cs:3372-3379: LibVLC needs the pass count before the Media exists, so it comes from
            // the duration cache; an unknown length plays once. LibVLC never fills: "Fill the minimum" loops here.
            LoopPasses = VideoMinLoop.Passes(LoopShortClipApplies(path), CoreSettings.Current.VideoMinDurationSeconds,
                (long)Math.Round((CachedDuration(path) ?? 0) * 1000));
            _videoFadeSeconds = Floating ? Services.Safety.GentleVisuals.FadeSeconds : 0;
            _revealAudioHeld = _volumeHeld = false;
            // WPF LightsDownService.Attach: VideoStarted posts TryStart, after the windows exist.
            Dispatcher.UIThread.Post(() => LightsDownOverlay.Start(this));

            // The injected decoder omits native allocation (and windows, except a floating one); lifecycle methods stay shared.
            if (_playbackFactory != null)
            {
                _playingEngine = PlaybackEngineForTests?.Invoke();
                Volatile.Write(ref _playback, _playbackFactory());
                _wedge.ArmPlayback();
                FirstFrameMs = 0;
                FrameTs = Stopwatch.GetTimestamp();
                if (Floating) { _surfaces.Add(Build(null, strict)); RevealVideoSurfaces(); }
                BeginEnhancement(path);
                return true;
            }
            var s = CoreSettings.Current;
            var host = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            var screens = Targets(host, s.FillAllMonitorsWithVideo || Floating);
            if (Floating) screens = new() { screens[_random.Next(screens.Count)] };
            foreach (var screen in screens) _surfaces.Add(Build(screen, strict));
            _attention = ConditioningControlPanel.Services.Video.MandatoryVideoPresentation.AttentionChecksApply(s.AttentionChecksEnabled, Floating);
            // WPF VideoService.cs:3207: the browser engine first, before the duck so its own audio is never swept.
            var browser = TryStartBrowser(path);

            var vlc = RoutedPlaybackForTests == null ? _videoEngine ?? LibVlcAudio.Shared : null;
            if (vlc == null && !browser && RoutedPlaybackForTests == null)
            {
                Log.Warning("VideoService: LibVLC is not available - cannot play {Path}", path);
                VideoDiag.Log("VIDEO", "StartVideoPlayback ABORT - LibVLC is not available");
                Dispatcher.UIThread.Post(Scheduler.End);
                return false;
            }
            // WPF StartVideoPlayback prologue: duck other apps (one ref, released in CloseAll), sleep the
            // bouncing text, and arm the attention checks.
            if (s.AudioDuckingEnabled && Volatile.Read(ref _duckLease) == null)
                Volatile.Write(ref _duckLease, CoreAudio.AcquireDuck(s.DuckingLevel, isAlive: () => HoldsAudioDuck));
            // WPF main #6819: quiet the app's own background audio, one hold per video, released in CloseAll like the duck.
            var quietMode = ConditioningControlPanel.Services.Audio.VideoAudioQuiet.ModeFor(s.MandatoryVideoQuietInAppAudio, s.MandatoryVideoQuietMode);
            if (Volatile.Read(ref _didQuiet) == 0 && InAppQuiet.Begin(quietMode))
            {
                Volatile.Write(ref _didQuiet, 1);
                VideoDiag.Log("VIDEO", $"prologue: in-app audio quiet ({quietMode})");
            }
            BouncingTextOverlay.PauseForVideo(true);
            // WPF VideoService.cs:3542-3550: windows are up and the duck is done; the pre-roll stall does not count.
            // WPF VideoService.Browser.cs:229-235 disarms: no native player to rescue. Stay unarmed but keep the 28 s escape hatch.
            if (_surfaces.Count > 0 && !browser) _wedge?.ArmPlayback();
            VideoDiag.Log("VIDEO", $"show complete +{_sinceShow.ElapsedMilliseconds}ms - {_surfaces.Count} window(s) on screen");
            if (browser)
            {
                StartBrowserClocks(path);
                if (_attention) DispatcherTimer.RunOnce(SetupAttention, TimeSpan.FromSeconds(2));   // WPF VideoService.Browser.cs:238
                return true;
            }
            if (RoutedPlaybackForTests is { } routedPlayback)
            {
                Volatile.Write(ref _playback, routedPlayback());
                return true;
            }

            // WPF VideoService.cs:3494: software decode unless the user opted into GPU decode.
            _playingEngine = vlc;
            Volatile.Write(ref _player, Untitled(new MediaPlayer(vlc!) { EnableHardwareDecoding = s.VideoForceHardwareDecoding }));
            Volatile.Write(ref _playback, new NativeMandatoryPlayback(_player!));
            // Silent until the volume re-applied after Play lands (WPF VideoService.cs:4007-4015). A floating clip holds
            // its audio track, which its sound focus owns; a full-screen one holds its own mute (StartupSilence).
            var starting = _player!;
            StartupSilence? silence = null;
            _volumeHeld = Floating;
            if (Floating) _playback.SetAudioOff(true);
            else
            {
                silence = new StartupSilence(on => starting.Mute = on);
                silence.Hold();
            }
            // DirectSound lists and takes its device before Play. Picked on Playing, it restarted the output mid-sound (#1964).
            if (OperatingSystem.IsWindows()) LibVlcAudio.ApplyPreferredDevice(starting);
            ApplyVolume(starting, () => silence?.VolumeWritten());
            var volume = _volumePlayer;
            var blur = s.VideoBlurredBackgroundEnabled;
            Media? sinkMedia = null;
            _sink = new VlcFrameSink(_player, () => sinkMedia, GuardPresentation<WriteableBitmap>(bmp =>
            {
                foreach (var x in _surfaces)
                {
                    if (Floating) FitFloatingFrame(x, bmp.PixelSize);
                    x.Video.Source = bmp;
                }
                if (!blur) return;
                // WPF BlurVmemSurface: the frame UniformToFill, blurred (radius 48), under a 90/255 black
                // scrim, only where the clip's aspect leaves bars. Here the blur is a 64-px-wide copy
                // the upscale smooths - a fraction of a millisecond per frame, not a full-screen blur.
                var aspect = (double)bmp.PixelSize.Width / bmp.PixelSize.Height;
                _fill?.Dispose();
                _fill = new WriteableBitmap(new PixelSize(FillWidth, Math.Max(1, (int)Math.Round(FillWidth / aspect))), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
                foreach (var x in _surfaces)
                {
                    var sb = x.Window.Bounds;
                    var on = MandatoryVideoScheduler.NeedsBlurFill(aspect, sb.Width > 0 && sb.Height > 0 ? sb.Width / sb.Height : 16.0 / 9);
                    x.Fill.Source = on ? _fill : null;
                    x.Fill.IsVisible = x.Scrim.IsVisible = on;
                }
            }), GuardPresentation(() =>
            {
                FrameTs = Stopwatch.GetTimestamp();
                if (FirstFrameMs < 0)
                {
                    FirstFrameMs = _sinceShow.ElapsedMilliseconds;
                    if (!_gracePaused && !PrimaryPaused) _sinceFrame.Start();   // WPF arms the length/max timers once playing
                    Log.Information("VideoService: first frame after {Ms} ms", FirstFrameMs);
                    VideoDiag.Log("VOUT", $"first frame after {FirstFrameMs}ms");
                    // WPF player.js:915 and VideoService.FloatingInstances.cs:603:
                    // animate independently of decoded frames, then reveal the controls.
                    RevealVideoSurfaces();
                }
                var fill = _surfaces.Any(x => x.Fill.IsVisible);
                if (fill && _sink?.Bitmap is { } src && _fill != null)
                {
                    var t = Stopwatch.GetTimestamp();
                    Downscale(src, _fill);
                    FillMs += Stopwatch.GetElapsedTime(t).TotalMilliseconds;
                    FillCount++;
                }
                foreach (var x in _surfaces)
                {
                    x.Video.InvalidateVisual();
                    if (fill) x.Fill.InvalidateVisual();
                }
            }), largest: LargestShown(_surfaces.FirstOrDefault(), Floating));
            var live = _player;
            _player.Playing += (_, _) =>
            {
                silence?.Playing();
                volume?.Reapply(() => Dispatcher.UIThread.Post(() => { if (_player == live) ReleaseVolumeHold(); }));
            };
            // Teardown runs on the UI thread, so checking _player there never touches a disposed player.
            _player.Playing += (_, _) => Dispatcher.UIThread.Post(() => { if (OnPlayerPlaying(_player == live))
            {
                LibVlcAudio.ApplyPreferredDevice(live);
                ConditioningControlPanel.Services.Audio.RecentSounds.Shared.Note("video", path, CoreEngine.IsRunning || ConditioningControlPanel.CoreSession.IsSessionRunning, false, DateTime.Now);   // WPF VideoService.cs:1697
                live.SetRate(ConditioningControlPanel.Services.Video.MandatoryVideoPlaybackRules.PlaybackRate(
                    s.GentleVisuals, s.GentleSpeed));
                _refreshFloating?.Invoke();
            } });
            _player.Paused += (_, _) => Dispatcher.UIThread.Post(() => { if (_player == live) _refreshFloating?.Invoke(); });
            _player.LengthChanged += (_, e) =>
            {
                if (_closing || !ReferenceEquals(Volatile.Read(ref _player), live) || e.Length <= 0) return;
                Volatile.Write(ref _primaryDurationSeconds, e.Length / 1000.0);
            };
            _player.TimeChanged += (_, e) =>
            {
                if (_player != live) return;
                Interlocked.Exchange(ref _watchedMs, e.Time);
                RaisePlaybackTime(e.Time);
            };
            _player.EndReached += (_, _) =>
            {
                Dispatcher.UIThread.Post(() =>   // never tear down on LibVLC's own thread
                {
                    if (_player != live) return;
                    // Read the length here, not in the event: a libvlc call inside its own event waits on the
                    // input lock a concurrent Stop holds while it joins this thread (restack fixw4d).
                    var len = live?.Length ?? 0;
                    if (len > 0 && _cutClock == null) Interlocked.Exchange(ref _watchedMs, len);
                    // WPF OnEnded: a clip that really played to its end earns Circe's "video" note.
                    if (Scheduler.IsPlaying && FirstFrameMs >= 0) App.ChasterNote("video");
                    VideoDiag.Log("VIDEO", $"END (natural-end path) - playing={Scheduler.IsPlaying}, windows={_surfaces.Count}");
                    OnPrimaryPictureEnded();
                });
            };
            _player.EncounteredError += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (_player != live) return;
                VideoDiag.Log("VIDEO", "player EncounteredError - ending the clip");
                EndPrimary("player error");
            });
            _media = new Media(vlc, path, VideoSelectionRules.IsRemoteMediaPath(path) ? FromType.FromLocation : FromType.FromPath);
            sinkMedia = _media;
            foreach (var option in ConditioningControlPanel.Services.Video.RemoteVideoOptions.For(path)) _media.AddOption(option);
            if (MandatoryVideoScheduler.SoftwareDecodeOption(s.VideoForceHardwareDecoding) is { } swDecode) _media.AddOption(swDecode);
            // WPF VideoService.cs:4061-4066: VLC replays the input itself, with no EndReached between passes, so the run ends once.
            if (LoopPasses > 1) _media.AddOption($":input-repeat={LoopPasses - 1}");
            VideoDiag.Log("VIDEO", $"win[primary]: Play() issued +{_sinceShow.ElapsedMilliseconds}ms");
            _player.Play(_media);
            VideoDiag.Log("VIDEO", $"win[primary]: Play() returned +{_sinceShow.ElapsedMilliseconds}ms");
            BeginEnhancement(path);
            // WPF VideoService.cs:3410: discover the companion script only after playback starts.
            try { CoreHaptics.Service?.FunScript.OnVideoStarted(path); }
            catch (Exception ex) { Log.Debug("FunScript start hook failed: {Error}", ex.Message); }
            _sinceReady.Restart();
            _guard = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _guard.Tick += (_, _) => GuardTick();
            _guard.Start();
            if (_attention) DispatcherTimer.RunOnce(SetupAttention, TimeSpan.FromSeconds(2));   // WPF: Task.Delay(2000)
            return true;
        }

        internal static Border DecorateFloating(Window w)
        {
            var content = (Control)w.Content!;
            w.Content = null;
            var frame = new Border
            {
                CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(4),
                Background = Brushes.Black, Child = content,
            };
            content.SizeChanged += (_, _) => content.Clip = new RectangleGeometry
            {
                Rect = new Rect(content.Bounds.Size), RadiusX = 6, RadiusY = 6,
            };
            w.Background = Brushes.Transparent;
            w.TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
            w.Content = frame;
            return frame;
        }

        /// <summary>This clip shows as a floating window (AppSettings.MandatoryVideoFloating), decided per clip.</summary>
        internal bool Floating { get; private set; }
        private volatile bool _floatingOnScreen;   // read by the global keyboard hook

        /// <summary>WPF DecidePresentation: floating is for an ordinary video only - never a strict one,
        /// a Lockdown, a Chaos run or a DtRH descent.</summary>
        public bool IsFloating(bool strict) => Floats(strict);

        internal static bool Floats(bool strict) => ConditioningControlPanel.Services.Video.MandatoryVideoPresentation.ShouldFloat(
            CoreSettings.Current.MandatoryVideoFloating, strict,
            ConditioningControlPanel.Services.LockdownService.Current?.IsActive == true, LockedRun);   // WPF VideoService.Floating.cs:50-54

        /// <summary>WPF VideoService.UpdateMasterVolume / UpdateVideoVolume: a playing clip follows
        /// Settings · Audio live. UI thread (teardown runs there too).</summary>
        internal void UpdateVolume()
        {
            PlayerVolume = EffectivePlayerVolume;
            _sessionVolume.Push(PlayerVolume);
            foreach (var f in _floaters) ApplyInstanceVolume(f);
            _browser?.SetVolume(PlayerVolume = EffectivePlayerVolume);
            _refreshFloating?.Invoke();
        }

        internal bool PrimaryPaused { get; private set; }

        /// <summary>WPF PausePrimary/PlayPrimary: pause the shared player for every screen. A voice
        /// resume cannot release the grace card. Freeze attention/health clocks while held so a
        /// deliberately paused output is never mistaken for a stalled decoder.</summary>
        internal void PausePrimary()
        {
            if (_playback == null || _closing || PrimaryPaused) return;
            PrimaryPaused = true;
            _playback.SetPause(true);
            _sinceShow.Stop();
            _sinceFrame.Stop();
        }

        internal void PlayPrimary()
        {
            if (_gracePaused || !PrimaryPaused || _playback == null || _closing) return;
            PrimaryPaused = false;
            _sinceShow.Start();
            if (FirstFrameMs >= 0) _sinceFrame.Start();
            FrameTs = Stopwatch.GetTimestamp();
            _playback.SetPause(false);
        }

        /// <summary>WPF VideoService.VideoScreens -> App.ResolveScreens (ccp-bugs #1154): the Video
        /// card's own pick (All, or a connected monitor), else the global "Show content on" pick -
        /// Default and an unplugged index both follow it, without rewriting the setting.</summary>
        internal static int VideoTarget(int video, int global, int screenCount) =>
            video == Services.UI.MonitorTarget.All || (video >= 0 && video < screenCount) ? video : global;

        private static List<global::Avalonia.Platform.Screen?> Targets(Window? host, bool fillAll)
        {
            var s = CoreSettings.Current;
            var screens = host is null ? Array.Empty<global::Avalonia.Platform.Screen>() : ScreenList.Enumerate(host);
            var targets = new List<global::Avalonia.Platform.Screen?>();
            if (screens.Count == 0) { targets.Add(null); return targets; }   // headless: one window where the platform puts it
            var primaryIdx = Math.Max(0, screens.ToList().FindIndex(x => x.IsPrimary));
            var idx = PinkFilterOverlay.ResolveScreenIndices(VideoTarget(s.VideoTargetMonitor, s.GlobalTargetMonitor, screens.Count), s.GlobalTargetMonitor,
                s.DualMonitorEnabled, screens.Count, primaryIdx);
            var first = idx.Contains(primaryIdx) ? primaryIdx : idx[0];
            targets.Add(screens[first]);
            if (MandatoryVideoScheduler.ShouldFillSecondaryMonitors(idx.Length, fillAll))
                targets.AddRange(idx.Where(i => i != first).Select(i => screens[i]));
            return targets;
        }

        /// <param name="inst">A joining floating window (MandatoryVideoOverlay.FloatingInstances.cs): its own buttons,
        /// player and close; null for the run's own clip.</param>
        internal Surface Build(global::Avalonia.Platform.Screen? screen, bool strict, FloatingInstance? inst = null)
        {
            var fill = new Image { Stretch = Stretch.UniformToFill, IsVisible = false };
            RenderOptions.SetBitmapInterpolationMode(fill, BitmapInterpolationMode.HighQuality);
            var scrim = new Border { Background = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), IsVisible = false };
            var video = new Image { Stretch = Stretch.Uniform };
            var picture = new Panel { Children = { fill, scrim, video },
                Opacity = Services.Video.MandatoryVideoPresentation.PictureOpacity(false, 0, _videoFadeSeconds) };
            var layer = new Canvas { ClipToBounds = true };
            var (grace, countdown) = GraceCard();
            var buttons = inst == null ? new VideoButtons(ToggleUserMute, CloseFromButton)
                : new VideoButtons(ToggleUserMute,   // WPF VideoService.Controls.cs:67,157-159: the shared mute; a lock refuses and hides the X
                    () => { if (!CloseAllowed) HideCloseButtons(); else CloseInstance(inst, "close button"); });
            var creditClip = inst?.Clip ?? _source;
            var creditButton = CreditButton(creditClip, inst, out var creditBadge);
            var outroCard = BuildCreditOutro(creditClip, creditBadge, creditButton, inst);
            WatchForLocks();
            var root = new Panel { ClipToBounds = true, Children = { picture } };
            if (outroCard != null) root.Children.Add(outroCard);
            root.Children.Add(layer);
            root.Children.Add(buttons.Row);
            root.Children.Add(creditButton);
            var w = new Window
            {
                Title = "CCP Video",
                WindowDecorations = WindowDecorations.None,
                Topmost = true,
                ShowInTaskbar = false,
                CanResize = false,
                Background = Brushes.Black,
                // The WPF browser player credits Scrolller during playback (VideoService.Browser.cs:158) and on the end card (player.css:73,182).
                Content = root,
            };
            var floating = Floating || inst != null;
            // A floating window can be smaller than the 360x200 card: its card opens in its own window (WPF VideoService.cs:6440).
            if (!floating) root.Children.Insert(root.Children.IndexOf(layer) + 1, grace);
            if (inst == null) CoverGentleEntrance(root);
            if (floating)
            {
                // WPF: a floating window never takes focus from what is under it (panic and Esc reach
                // it through the global hooks), and it moves with the mouse.
                w.ShowActivated = false;
                PlaceFloating(w, screen, _random, AllSurfaces.Select(x => x.Window).ToList());
                var frame = DecorateFloating(w);
                // WPF FloatingInstances.cs:258: a press on a window takes the sound.
                w.AddHandler(InputElement.PointerPressedEvent, (_, _) => TouchFloating(w),
                    global::Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
                Func<bool> audible = inst == null
                    ? () => _playback?.IsPlaying == true && !_userMuted && PlayerVolume > 0 && HasFloatingSound(w)
                    : () => inst.Playback?.IsPlaying == true && !_userMuted && !_externalMuted && !inst.Held && HasFloatingSound(w);
                w.Opened += (_, _) =>
                {
                    ApplyFloatingPassive(w);
                    var floatingFrame = new FloatingVideoFrame(w, frame: frame, audible: audible);
                    _refreshFloating += floatingFrame.Refresh;
                    w.Closed += (_, _) => _refreshFloating -= floatingFrame.Refresh;
                };
            }
            else
            {
                Place(w, screen);
                w.Opened += (_, _) =>
                {
                    DenyVideoMouseActivate(w);
                    if (Chaos.ChaosRunHost.IsActive) MakeVideoNonActivating(w, false);
                };
            }
            void OnKey(KeyEventArgs e)
            {
                // WPF main 642a040e9e (#1594 #1595): a floating video leaves Escape alone unless it is the panic key.
                if (e.Key == Key.Escape && !VideoTakesEscape()) return;
                var s = CoreSettings.Current;
                // #1980, as WPF: the user switching the panic key off is their lock, not a broken listener, so
                // strict holds. Only a listener that died or never registered opens Escape (#875).
                var live = PanicListenerLive();
                var lockdown = LockdownService.Current;
                var lockdownActive = lockdown?.IsActive == true;
                var panicKey = HotkeyNames.Canonical(s.PanicKey);   // "Enter" prints as "Return"
                if (MandatoryVideoScheduler.GraceKey(strict, e.Key.ToString(), s.PanicKeyEnabled, panicKey, live, lockdownActive) is { } fromPanic
                    && TryGracePause(fromPanic))
                {
                    e.Handled = true;
                    return;
                }
                switch (MandatoryVideoScheduler.KeyAction(strict, e.Key.ToString(), e.KeyModifiers.HasFlag(KeyModifiers.Alt), s.PanicKeyEnabled, panicKey,
                    live, lockdownActive))
                {
                    case VideoKeyAction.Dismiss: e.Handled = true; Scheduler.End(); break;
                    case VideoKeyAction.ForceStop: e.Handled = true; Scheduler.ForceCleanup(); break;
                    case VideoKeyAction.Swallow:
                        e.Handled = true;
                        if (lockdownActive && e.Key == Key.Escape)
                        {
                            try { lockdown?.NotifyEscapeAttempt(Services.Possession.EscapeKinds.SystemKey); }
                            catch { }
                        }
                        break;
                }
            }
            w.KeyDown += (_, e) => OnKey(e);
            // The panic key always wins: tunnel it so a focused Resume button cannot take it as a click
            // when the panic key is Enter/Space (the WPF card was a separate window). Other keys bubble as before.
            void PanicTunnel(object? _, KeyEventArgs e)
            {
                var s = CoreSettings.Current;
                if (!s.PanicKeyEnabled || !HotkeyNames.Matches(e.Key, s.PanicKey)) return;
                OnKey(e);
                e.Handled = true;
            }
            w.AddHandler(InputElement.KeyDownEvent, PanicTunnel, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
            // WPF: strict vetoes a user close while playing; a non-strict close is a dismiss.
            w.Closing += (_, e) => { if (strict && VetoStrictClose(Scheduler.IsPlaying)) e.Cancel = true; };
            var watchdog = inst == null ? _wedge : null;
            IntPtr wedgeHandle = IntPtr.Zero;
            w.Opened += (_, _) =>
            {
                var handle = w.TryGetPlatformHandle();
                wedgeHandle = handle?.Handle ?? IntPtr.Zero;
                watchdog?.Add(wedgeHandle, X11Overlay.BackendOf(handle));
            };
            w.Closed += (_, _) => watchdog?.Remove(wedgeHandle);
            w.Closed += (_, _) =>
            {
                if (inst != null) { if (!FinishVanishing(inst)) CloseInstance(inst, "window closed"); }
                else if (!_closing && _surfaces.Any(x => x.Window == w)) EndPrimary("window closed");
            };
            WireChaosTimerStacking(w);
            var reveal = floating ? new FloatingVideoReveal(w, inst == null ? HoldRevealAudio : held => { inst.Held = held; ApplyInstanceVolume(inst); }, animate: inst != null) { InputRegionWriter = FloatingInputRegionWriter } : null;
            if (!floating)
            {
                w.Show();
                w.WindowState = WindowState.FullScreen;
                if (OperatingSystem.IsWindows() && screen != null)
                    SettleVideoScreen(w, screen);
                w.Activate();
                RaiseVideoWindow(w);
            }
            return new Surface(w, fill, scrim, video, layer, grace, countdown, buttons, picture, reveal) { Screen = screen, PanicTunnel = PanicTunnel, OnKey = OnKey };
        }

        /// <summary>Schedules the delayed chaos restack kick; tests step it instead of sleeping on wall time.</summary>
        internal static Action<Action, TimeSpan> ScheduleChaosRestack = (action, delay) => DispatcherTimer.RunOnce(action, delay);

        /// <summary>WPF ChaosModeService.cs:816-828 and VideoService.cs:5810-5822:
        /// lift the Pocket Watch after video activation settles, without taking keyboard focus.</summary>
        private static void WireChaosTimerStacking(Window video)
        {
            void Raise()
            {
                // Capture the watch so a delayed kick cannot affect a later run.
                var watch = Chaos.ChaosWaveTimerWindow.Active;
                void Kick()
                {
                    if (!video.IsVisible) return;
                    // WPF RaiseGameLayerAboveVideo: the whole game layer, chrome included (#4245), E-Stim
                    // bolts and halo too (WPF ChaosModeService.cs:761, restack b120 #3501).
                    Chaos.ChaosRunHost.RaiseGameLayerAboveVideo(() =>
                    {
                        if (watch != null && ReferenceEquals(watch, Chaos.ChaosWaveTimerWindow.Active))
                            Chaos.ChaosWaveTimerWindow.RaiseActive();
                    });
                }
                Dispatcher.UIThread.Post(Kick);
                ScheduleChaosRestack(Kick, TimeSpan.FromMilliseconds(60));
            }
            video.Opened += (_, _) => Raise();
            video.Activated += (_, _) => Raise();
            video.AddHandler(InputElement.PointerPressedEvent, (_, _) => Raise(),
                global::Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        }

        /// <summary>WPF GracePauseOverlayWindow's card: 360x200, centred, #1A1A2E with a 2 px pink edge,
        /// the pause glyph, "Paused", a pink Resume pill (0.85 on hover, 0.7 pressed) and the countdown.</summary>
        private (Border, TextBlock) GraceCard()
        {
            var pink = new SolidColorBrush(Color.Parse("#FF69B4"));
            var countdown = new TextBlock { FontSize = 13, Foreground = new SolidColorBrush(Color.FromRgb(0xB0, 0xA8, 0xC8)), HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
            // A real Button like WPF's, so Tab + Enter/Space reach it (P17); the pill is a local template.
            var resume = new Button
            {
                Background = pink,
                Padding = new Thickness(26, 8),
                HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center,
                Cursor = new Cursor(StandardCursorType.Hand),
                Content = new TextBlock { Text = "▶  " + Loc.Get("btn_video_grace_resume"), FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White },
                Template = new global::Avalonia.Controls.Templates.FuncControlTemplate<Button>((b, _) => new Border
                {
                    CornerRadius = new CornerRadius(20),
                    [!Border.BackgroundProperty] = b[!Button.BackgroundProperty],
                    [!Border.PaddingProperty] = b[!Button.PaddingProperty],
                    Child = new global::Avalonia.Controls.Presenters.ContentPresenter
                    {
                        HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center,
                        VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
                        [!global::Avalonia.Controls.Presenters.ContentPresenter.ContentProperty] = b[!Button.ContentProperty],
                    },
                }),
            };
            resume.PropertyChanged += (_, e) =>
            {
                if (e.Property == Button.IsPressedProperty || e.Property == InputElement.IsPointerOverProperty)
                    resume.Opacity = resume.IsPressed ? 0.7 : resume.IsPointerOver ? 0.85 : 1;
            };
            resume.Click += (_, e) => { e.Handled = true; ResumeFromGrace("resume button"); };
            var card = new Border
            {
                Width = 360,
                Height = 200,
                HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.Parse("#1A1A2E")),
                BorderBrush = pink,
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(24, 18),
                BoxShadow = BoxShadows.Parse("0 0 24 0 #BF000000"),
                IsVisible = false,
                Child = new StackPanel
                {
                    VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = "⏸", FontSize = 40, Foreground = pink, HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 2) },
                        new TextBlock { Text = Loc.Get("video_grace_paused_title"), FontSize = 24, FontWeight = FontWeight.Bold, Foreground = Brushes.White, HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 12) },
                        resume,
                        countdown,
                    },
                },
            };
            return (card, countdown);
        }

        // ---- grace pause (WPF TryGracePauseFromPanic / DoGracePause / ResumeFromGrace, #735) ----

        internal bool GracePaused => _gracePaused;
        /// <summary>WPF DareMeterHooks.AppLive video predicate: playing unpaused primary clip or any floating instance.</summary>
        internal bool IsLiveForDares => (Scheduler.IsPlaying && !_gracePaused && !PrimaryPaused && _playback?.IsPlaying == true) || _floaters.Count > 0;

        /// <summary>WPF VideoService.WantsGlobalEscape (:6361): a NON-strict clip is on screen, so a plain Esc
        /// from the global hook may reach it when its window lost focus (Platform/Win32Input.EscapeDoor).</summary>
        internal bool OnScreen => !Floating || _floatingOnScreen || _floaters.Any(f => f.Revealed);
        internal bool WantsGlobalEscape => Scheduler.IsPlaying && (_surfaces.Count > 0 || _floaters.Count > 0) && OnScreen && !_closing && !_strict
            && VideoTakesEscape();   // #1594 #1595: a floating video never hears another app's Escape

        /// <summary>WPF VideoService.VideoTakesEscape: always on a full-screen clip, on a floating one only when
        /// Escape is the panic key (PanicPolicy.VideoTakesEscape).</summary>
        internal bool VideoTakesEscape()
        {
            var s = CoreSettings.Current;
            return ConditioningControlPanel.Services.Safety.PanicPolicy.VideoTakesEscape(Floating, s.PanicKeyEnabled, s.PanicKey);
        }

        /// <summary>WPF TryEscapeFromGlobalKey (:6386), UI thread: the window handler's Esc, re-checked here
        /// because a focused window may already have taken the same keystroke.</summary>
        internal bool TryEscapeFromGlobalKey()
        {
            if (!WantsGlobalEscape) return false;
            var s = CoreSettings.Current;
            if (TryGracePause(ConditioningControlPanel.Services.Safety.PanicPolicy.EscapeIsThePanicKey(s.PanicKeyEnabled, s.PanicKey)))
            {
                VideoDiag.Log("PANIC", "ESC consumed as video grace pause (global hook, unfocused video)");
                return true;
            }
            VideoDiag.Log("PANIC", "ESC received by the global hook - dismissing the unfocused video via Cleanup");
            Scheduler.End();
            return true;
        }

        /// <summary>The first Esc/panic press of a clip pauses it behind the card for up to 60 s; the
        /// panic key only when panic does not override everything (PanicOverridesAll off).
        /// Never throws: a failure here returns false so the panic press still stops everything.</summary>
        internal bool TryGracePause(bool fromPanicKey)
        {
            try { return GracePause(fromPanicKey); }
            catch (Exception ex)
            {
                Log.Warning(ex, "VideoService: grace pause failed; panic proceeds");
                VideoDiag.Log("PANIC", "grace pause THREW - falling through to the normal panic ladder: " + ex.Message);
                return false;
            }
        }

        internal GraceDecision EvaluateGraceRequest(bool playerExists, double since) =>
            MandatoryVideoScheduler.EvaluateGrace(Scheduler.IsPlaying && playerExists && OnScreen,
                _closing, _gracePaused, _graceConsumed, since);

        private bool GracePause(bool fromPanicKey)
        {
            var primaryHoldingOrGone = (_playback == null && _surfaces.Count == 0) || _creditOutroHolding;
            if (!OnScreen || (primaryHoldingOrGone && _floaters.All(f => f.OutroHolding))) return false;
            if (!ConditioningControlPanel.Services.Safety.PanicPolicy.AllowGracePause(fromPanicKey,
                    ConditioningControlPanel.Services.Safety.PanicPolicy.OverrideEnabled(CoreSettings.Current))) return false;
            var now = Now;
            var since = _lastGraceUtc == default ? double.MaxValue : (now - _lastGraceUtc).TotalMilliseconds;
            var d = EvaluateGraceRequest(_playback != null || _floaters.Count > 0, since);
            if (d == GraceDecision.ConsumedDedup)
            {
                VideoDiag.Log("PANIC", $"grace pause dedup - same keystroke as the pause {since:F0}ms ago, swallowed");
                return true;
            }
            if (d != GraceDecision.Pause) return false;
            SampleCutPlayback();
            _gracePaused = true;
            SafetyDeadline.PauseForGrace(now);
            _lastGraceUtc = _gracePausedAt = now;
            _playback?.SetPause(true);
            _browser?.ShowViews(false);   // the grace card sits under the native web view otherwise
            PausePlaybackClocks();   // freezes the ready budget as well as the show and frame clocks
            SetFloatingPaused(true);   // WPF FloatingInstances.cs:368: the grace pause holds every window

            if (Floating) ShowGraceCards();
            else foreach (var x in _surfaces) { x.Layer.IsHitTestVisible = false; x.Grace.IsVisible = true; }
            SetCountdown(MandatoryVideoScheduler.GraceWindowSeconds);
            _graceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _graceTimer.Tick += (_, _) => GraceTick();
            _graceTimer.Start();
            Log.Information("VideoService: grace pause engaged ({Window}s window)", MandatoryVideoScheduler.GraceWindowSeconds);
            VideoDiag.Log("PANIC", $"GRACE PAUSE engaged - video held, auto-resume in {MandatoryVideoScheduler.GraceWindowSeconds}s");
            return true;
        }

        /// <summary>WPF ShowGraceOverlays for floating clips: a separate topmost 360x200 card centred on the
        /// clip's screen, so a small floating window never clips the Resume button.</summary>
        internal static void ShowGraceHost(Surface x)
        {
            if (x.GraceHost != null || x.Grace.Parent != null) return;
            var host = x.GraceHost = new Window
            {
                Title = "CCP Video",
                WindowDecorations = WindowDecorations.None,
                Topmost = true,
                ShowInTaskbar = false,
                ShowActivated = false,   // never steal focus (WPF GracePauseOverlayWindow.cs:147)
                CanResize = false,
                Background = Brushes.Transparent,
                TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent },
                Width = 360,
                Height = 200,
                Content = x.Grace,
            };
            // The panic key routes as on the video window: a focused Resume never takes Enter/Space as a click.
            if (x.PanicTunnel != null) host.AddHandler(InputElement.KeyDownEvent, x.PanicTunnel, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
            // The screen the clip opened on (WPF FloatingScreens); headless has none, so the platform's primary.
            if ((x.Screen ?? x.Window.Screens.Primary ?? x.Window.Screens.All.FirstOrDefault()) is { } screen)
            {
                var b = screen.Bounds;
                host.WindowStartupLocation = WindowStartupLocation.Manual;
                host.Position = new PixelPoint(b.X + (int)((b.Width - 360 * screen.Scaling) / 2), b.Y + (int)((b.Height - 200 * screen.Scaling) / 2));
            }
            host.Show();
        }

        internal static void CloseGraceHost(Surface x)
        {
            if (x.GraceHost is not { } host) return;
            x.GraceHost = null;
            host.Content = null;
            host.Close();
        }

        /// <summary>WPF StartGraceCountdown's 1 s tick: refresh "Resuming in Ns", resume at 0.</summary>
        internal void GraceTick()
        {
            if (!_gracePaused) return;
            var left = MandatoryVideoScheduler.GraceSecondsRemaining((Now - _gracePausedAt).TotalSeconds);
            if (left <= 0) ResumeFromGrace("auto-resume");
            else SetCountdown(left);
        }

        private void SetCountdown(int left)
        {
            foreach (var x in AllSurfaces) x.Countdown.Text = Loc.GetF("video_grace_auto_resume_in", left);
        }

        internal void PausePlaybackClocks()
        {
            _sinceShow.Stop();
            _attentionClock.Stop();
            _sinceReady.Stop();
            _sinceFrame.Stop();
        }

        internal void ResumePlaybackClocks()
        {
            _sinceShow.Start();
            _attentionClock.Start();
            _sinceReady.Start();
            if (FirstFrameMs >= 0) _sinceFrame.Start();
        }

        internal void ResumeFromGrace(string reason)
        {
            if (!_gracePaused) return;
            _gracePaused = false;
            SafetyDeadline.ResumeFromGrace(Now);
            if (_creditOutroShownTs != null) _creditOutroPausedMs += Math.Max(0, (long)(Now - _gracePausedAt).TotalMilliseconds);
            _stallSince = Now;   // WPF VideoService.cs:6636 (#735): the pause never eats the stall grace
            _graceConsumed = true;   // spent whether it ended by hand or by timeout
            _graceTimer?.Stop();
            _graceTimer = null;
            foreach (var x in AllSurfaces) { x.Grace.IsVisible = false; x.Layer.IsHitTestVisible = true; CloseGraceHost(x); }
            SetFloatingPaused(false);
            PrimaryPaused = false; // WPF ResumeFromGrace -> PlayPrimary releases the paused player
            ResumePlaybackClocks();
            FrameTs = Stopwatch.GetTimestamp();
            _cutClock?.ResetPosition();
            _browser?.ShowViews(true);
            _playback?.SetPause(false);
            Log.Information("VideoService: grace pause released ({Reason}) after {Sec:F1}s", reason, (Now - _gracePausedAt).TotalSeconds);
            VideoDiag.Log("PANIC", $"grace pause RELEASED ({reason}) after {(Now - _gracePausedAt).TotalSeconds:F1}s - playback resumed");
        }

        /// <summary>WPF safety/fallback/max-length timers and the vout watchdog, as one tick: a clip
        /// that shows no frame, stalls, overruns or passes the user's max ends like a dismiss.</summary>
        internal void GuardTick()
        {
            // The injected decoder (tests) has no windows: a live playback is the clip to guard (#3822).
            if (_gracePaused || _creditOutroHolding || _playback == null || !Scheduler.IsPlaying) return;
            // WPF StartSafetyTimer (VideoService.cs:6838-6870): once the length is known, length + 5 s of
            // wall clock; the timer keeps running through a voice pause, so a held clip still ends.
            // WPF VideoService.cs:6953-6957: a loop or fill run is every pass or planned clip, or the guillotine cuts it.
            var runLength = _browser?.PlannedSeconds ?? VideoMinLoop.SafetySeconds(_playback.Length / 1000.0, LoopPasses);
            if (_playback.Length > 0)
            {
                Volatile.Write(ref _primaryDurationSeconds, _playback.Length / 1000.0);
                if (!_safetyLengthArmed && runLength > 0)
                {
                    SafetyDeadline.Arm(Now, runLength);
                    _safetyLengthArmed = true;
                }
            }
            var enhanced = EnhancementOwnsLength(_playback.Length / 1000.0);
            if (SafetyDeadline.Expired(Now))
            {
                // #536: an enhancement-driven clip past its deadline ends only on a stalled playhead.
                if (!enhanced)
                {
                    Log.Warning("VideoService: safety timeout after {Sec:F1}s - ending the clip", Elapsed);
                    VideoDiag.Log("VIDEO", $"safety timeout after {Elapsed:F1}s - ending the clip");
                    EndPrimary("safety timeout");
                    return;
                }
                if (EnhancementStalled(Now))
                {
                    Log.Warning("VideoService: enhancement-driven video stalled {Grace}s with no playback progress - ending the clip",
                        EnhancementStallGraceSeconds);
                    EndPrimary("stalled");
                    return;
                }
            }
            if (PrimaryPaused) return;
            if (_browser != null) FrameTs = Stopwatch.GetTimestamp();   // the page's own stall check (code 100) owns a lost picture
            SampleCutPlayback();
            var framed = FirstFrameMs >= 0;
            // A playing clip with no frame is revealed at the budget, as WPF FloatingFirstFrame.
            if (UpdateFloatingReveal(_sinceReady.Elapsed.TotalSeconds, _playback.IsPlaying, _playback.IsPlaying ? _playback.Time : -1)
                    == ConditioningControlPanel.Services.Video.MandatoryVideoPresentation.FirstFrameVerdict.Skip) return;
            var played = (framed ? _sinceFrame.Elapsed.TotalSeconds : Elapsed) + PlayedSkew;
            var remote = VideoSelectionRules.IsRemoteMediaPath(_source);
            if (framed)
            {
                var playedMs = (long)Math.Round((_capSpent + (_cutClock == null ? played : _cutClock.PlayedMs / 1000.0 + PlayedSkew)) * 1000.0);
                var durationMs = _playback.Length > 0 ? _playback.Length : (long)Math.Round(GetPrimaryDurationSeconds() * 1000.0);
                UpdatePrimaryCreditOutro(_playback.Time, playedMs, durationMs);
            }
            // The played-time "overran" guard is the same length guillotine: the deadline above owns it then.
            var why = MandatoryVideoScheduler.Guard(Elapsed, played, framed,
                _playback.HasVideo, enhanced ? double.PositiveInfinity : runLength,
                Stopwatch.GetElapsedTime(FrameTs).TotalSeconds, CoreSettings.Current.VideoMaxDurationSeconds, _capSpent,
                _browser != null ? _browser.PlayedMs / 1000.0 + PlayedSkew : _cutClock == null ? null : _cutClock.PlayedMs / 1000.0 + PlayedSkew, remote);
            if (why == null) return;
            if (MandatoryVideoScheduler.GuardHeals(why, _healUsed, remote))
            {
                // WPF DispatchVoutHeal(retry): the same clip once more, same strictness.
                Log.Warning("VideoService: clip guard fired ({Why}) after {Sec:F1}s - replaying the clip once", why, Elapsed);
                VideoDiag.Log("HEAL", $"clip guard fired ({why}) after {Elapsed:F1}s - replaying the clip once");
                Scheduler.NoteReplay();
                var spent = _capSpent + (_cutClock == null ? played : _cutClock.PlayedMs / 1000.0 + PlayedSkew);
                // WPF DispatchVoutHeal -> CloseAll -> FinalizeWatchCredit credits each attempt.
                var muted = _userMuted;
                var duration = GetPrimaryDurationSeconds();
                if (duration <= 0 && !string.IsNullOrEmpty(_source))
                    duration = (Scheduler.DurationOf == LengthOf ? TryCachedLengthOf(_source) : Scheduler.DurationOf?.Invoke(_source)) ?? 0;
                var watched = ClosePrimary(retire: true);
                if (watched >= 1) CoreProgression.TrackVideoWatched(watched, duration);
                _userMuted = muted;
                Play(_path, _strict);
                _capSpent = spent;   // the replay continues the clip's max-length cap (BUG-7NAKK79CZ2)
                _healUsed = true;
                return;
            }
            Log.Warning("VideoService: clip guard fired ({Why}) after {Sec:F1}s - ending the clip", why, Elapsed);
            VideoDiag.Log("HEAL", $"giving up on this video ({why} after {Elapsed:F1}s) - ending the clip");
            // WPF VideoService.cs:6759-6762: the duration cap also releases a queued credit link.
            if (why == "max length") OpenQueuedCreditLink();
            EndPrimary("guard");
        }

        /// <summary>WPF FloatingFirstFrame then player.js:915: present the floating windows (a copied frame or the
        /// playing budget), then the picture fades on its own clock and the controls follow it.</summary>
        private void RevealVideoSurfaces()
        {
            foreach (var surface in _surfaces)
            {
                surface.Reveal?.Present();
                if (Floating) RaiseVideoWindow(surface.Window);
            }
            _floatingOnScreen = _surfaces.Count > 0;
            // WPF FloatingInstances.cs:633: shown, it joins the sound rotation (behind the holder with Keep sound).
            if (Floating && _surfaces.Count > 0 && !_audioFocus.Items.Contains(_surfaces[0].Window))
            {
                _audioFocus.Join(_surfaces[0].Window, CoreSettings.Current.MandatoryVideoFloatingKeepSound);
                ApplyAudioFocus();
            }
            if (_videoReveal != null || _surfaces.Count == 0) return;
            var window = _surfaces[0].Window;
            // WPF VideoService.Browser.cs:630: delay controls until the page's own gentle fade completes.
            var fadeSeconds = _browser != null ? Services.Safety.GentleVisuals.FadeSeconds : _videoFadeSeconds;
            _videoReveal = new Services.Video.VideoReveal(fadeSeconds,
                tick => window.RequestAnimationFrame(_ => tick()),
                opacity => { if (_browser == null) foreach (var x in _surfaces) x.Picture.Opacity = opacity; },
                ShowVideoControls);
            _videoReveal.Start();
        }

        /// <summary>Audit d4 (VideoService.cs:937-945): WPF opens its video engine with <c>--no-video-title-show</c>, so a clip
        /// never opens with its file name written over the picture. The engine here now carries the same flag
        /// (<see cref="LibVlcAudio.EngineOptions"/>, GAPS Z4-R), and each mandatory player also turns the title off itself;
        /// without either LibVLC blends the name into the frame it hands the overlay for the first five seconds. <c>--no-osd</c>, mouse and keyboard events
        /// need nothing here: no LibVLC interface or hotkey module runs, and the frames go to our own window.</summary>
        internal static MediaPlayer Untitled(MediaPlayer player)
        {
            player.SetVideoTitleDisplay(LibVLCSharp.Shared.Position.Disable, 0);
            return player;
        }

        /// <summary>WPF CheckReveal (FloatingInstances.cs:576-601): ms on the ready clock when the clip first played, and
        /// how much it has played since (the 1 s / 400 ms proof for a clip with no frame report).</summary>
        private long? _revealPlayingAtMs;
        private long _revealAdvancedMs, _revealLastTimeMs = -1;

        /// <remarks>Audit d4 B2: WPF's "playing" is the page's HTML <c>playing</c> event (FloatingInstances.cs:663-667),
        /// which a slow remote clip does not raise until it has data to play, so such a clip is skipped 4 s after the page
        /// took the load (FloatingFirstFrame.Decide), never shown black. LibVLC reports Playing as soon as the stream opens
        /// and then sits buffering with its clock still, so here a clip counts as playing only once its played time moves
        /// (back-dated to when it began to move); a playing state with a still clock is skipped at the budget as WPF.</remarks>
        internal static void NoteRevealProgress(bool playing, long readyMs, long timeMs, ref long? playingAtMs, ref long advancedMs, ref long lastTimeMs)
        {
            if (!playing) return;
            // Played time only (WPF's page reports playedMs, :687): a jump of over a second between two polls is a
            // seek (the random start, a cut), not progress.
            if (timeMs >= 0 && lastTimeMs >= 0 && timeMs - lastTimeMs is > 0 and <= 1000 and var step)
            {
                playingAtMs ??= readyMs - step;
                advancedMs += step;
            }
            if (timeMs >= 0) lastTimeMs = timeMs;
        }

        internal ConditioningControlPanel.Services.Video.MandatoryVideoPresentation.FirstFrameVerdict UpdateFloatingReveal(double readySeconds, bool playing, long timeMs = -1)
        {
            var verdict = ConditioningControlPanel.Services.Video.MandatoryVideoPresentation.FirstFrameVerdict.Wait;
            if (!Floating || OnScreen) return verdict;
            var readyMs = (long)Math.Round(readySeconds * 1000);
            NoteRevealProgress(playing, readyMs, timeMs, ref _revealPlayingAtMs, ref _revealAdvancedMs, ref _revealLastTimeMs);
            verdict = ConditioningControlPanel.Services.Video.MandatoryVideoPresentation.DecideFirstFrame(FirstFrameMs >= 0,
                _revealPlayingAtMs is { } at ? readyMs - at : null, _revealAdvancedMs, readyMs);
            if (verdict == ConditioningControlPanel.Services.Video.MandatoryVideoPresentation.FirstFrameVerdict.Reveal)
                RevealVideoSurfaces();
            else if (verdict == ConditioningControlPanel.Services.Video.MandatoryVideoPresentation.FirstFrameVerdict.Skip)
            {
                Log.Warning("VideoService: floating clip skipped: playback never started after 4 s");
                EndPrimary("no first frame");
            }
            return verdict;
        }

        // The native fullscreen transition and the new render scale can settle on different turns.
        // Recheck the target after both, with a bounded lifetime even when a test clip closes early.
        internal static void SettleVideoScreen(Window window, global::Avalonia.Platform.Screen screen)
        {
            void Fit()
            {
                if (!window.IsVisible || screen.Bounds.Width <= 0 || screen.Bounds.Height <= 0
                    || Services.UI.DisplayChangeCoordinator.SpawnsSuppressed) return;
                Win32Overlay.FitVideoScreen(window, screen.Bounds, screen.Scaling);
            }
            Fit();
            Dispatcher.UIThread.Post(Fit, DispatcherPriority.Loaded);
            DispatcherTimer.RunOnce(Fit, TimeSpan.FromMilliseconds(150));
            // A simultaneous display change can suppress the first checks for 900 ms.
            DispatcherTimer.RunOnce(Fit, TimeSpan.FromMilliseconds(1050));
        }

        private static void Place(Window w, global::Avalonia.Platform.Screen? screen)
        {
            if (screen == null) return;
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Position = screen.Bounds.Position;
            w.Width = screen.Bounds.Width / screen.Scaling;
            w.Height = screen.Bounds.Height / screen.Scaling;
        }

        /// <summary>WPF FloatRectOn: MandatoryVideoFloatingSizePercent of the work area's width, 16:9, at a
        /// random spot wholly on it (Core FloatingRect, in the area's DIPs). No screen known (headless):
        /// the window's primary screen.</summary>
        internal static void PlaceFloating(Window w, global::Avalonia.Platform.Screen? screen, Random random, IReadOnlyList<Window>? others = null)
        {
            screen ??= w.Screens.Primary ?? w.Screens.All.FirstOrDefault();
            if (screen == null) return;
            var area = screen.WorkingArea;
            var scale = screen.Scaling > 0 ? screen.Scaling : 1;
            // WPF FloatingInstances.cs:519: never exactly on a window already up (its current spot, in this area's DIPs).
            var taken = others?.Select(o => ((int)((o.Position.X - area.X) / scale), (int)((o.Position.Y - area.Y) / scale), (int)o.Width, (int)o.Height)).ToList();
            var (x, y, width, height) = ConditioningControlPanel.Services.Video.MandatoryVideoPresentation.FloatingRect(
                (int)(area.Width / scale), (int)(area.Height / scale), random, CoreSettings.Current.MandatoryVideoFloatingSizePercent, taken);
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Position = new PixelPoint(area.X + (int)Math.Round(x * scale), area.Y + (int)Math.Round(y * scale));
            w.Width = width;
            w.Height = height;
        }

        // The provisional 16:9 placement is a size budget. Once the decoder knows the
        // actual frame, fit it inside that box without moving its centre off the monitor.
        internal static Size FloatingFrameSize(Size box, PixelSize video)
        {
            if (video.Width <= 0 || video.Height <= 0 || !(box.Width > 0 && box.Height > 0)) return box;
            var scale = Math.Min(box.Width / video.Width, box.Height / video.Height);
            return new Size(Math.Max(1, video.Width * scale), Math.Max(1, video.Height * scale));
        }

        /// <summary>The most screen pixels the clip in <paramref name="surface"/> can take (VlcFrameSink.Within), the picture
        /// being fitted whole in its window: the largest monitor, or the floating window's own fixed size at the highest
        /// scale it can be dragged to. Default (no limit) when a size is not known.</summary>
        internal static PixelSize LargestShown(Surface? surface, bool floating)
        {
            try
            {
                if (surface is not { Window: { } w }) return default;
                double width = 0, height = 0, scale = w.RenderScaling;
                foreach (var screen in w.Screens.All)
                {
                    width = Math.Max(width, screen.Bounds.Width);
                    height = Math.Max(height, screen.Bounds.Height);
                    scale = Math.Max(scale, screen.Scaling);
                }
                if (floating) (width, height) = (w.Width * scale, w.Height * scale);
                return width > 0 && height > 0 && width < 32768 && height < 32768
                    ? new PixelSize((int)Math.Ceiling(width), (int)Math.Ceiling(height)) : default;
            }
            catch (Exception ex) { Log.Debug("VideoService: shown size not known - {Error}", ex.Message); return default; }
        }

        /// <summary>VLC can correct the picture's shape after the first fit, so each fit starts from the first box, around
        /// the window's current centre (it may have been dragged). A size this did not set becomes the new box.</summary>
        internal static void FitFloatingFrame(Surface surface, PixelSize video)
        {
            static bool Same(Size a, Size b) => Math.Abs(a.Width - b.Width) < 1 && Math.Abs(a.Height - b.Height) < 1;
            var window = surface.Window;
            var now = new Size(window.Width, window.Height);
            var box = surface.Fitted is { } last && Same(now, last.Fit) ? last.Box : now;
            var fit = FloatingFrameSize(box, video);
            surface.Fitted = (box, fit);
            if (Same(now, fit)) return;
            var pos = window.Position;
            var scale = window.RenderScaling;
            window.Width = fit.Width;
            window.Height = fit.Height;
            window.Position = new PixelPoint(pos.X + (int)Math.Round((now.Width - fit.Width) * scale / 2),
                pos.Y + (int)Math.Round((now.Height - fit.Height) * scale / 2));
        }

        internal const int FillWidth = 64;

        /// <summary>Box-average <paramref name="src"/> into the small <paramref name="dst"/> (4x4 samples
        /// per cell), then one 3x3 box pass; the bilinear upscale to full screen does the rest.
        /// <para>Never holds both bitmaps' locks at once (preview bug 40, ccp-bugs #1890): the render thread
        /// draws the fill and then the video, taking each lock in turn, and a UI thread that waited for one
        /// while holding the other could be re-entered by a window message into a wait for that same render
        /// pass, so neither thread ever moved again. The samples go to a managed array under the video's
        /// lock alone, then the fill is written under its own.</para></summary>
        internal static void Downscale(WriteableBitmap src, WriteableBitmap dst)
        {
            var dsz = dst.PixelSize;
            int dw = dsz.Width, dh = dsz.Height;
            var tmp = new int[dw * dh * 3];
            using (var s = src.Lock())
            {
                int sw = s.Size.Width, sh = s.Size.Height;
                for (var y = 0; y < dh; y++)
                for (var x = 0; x < dw; x++)
                {
                    int b = 0, g = 0, r = 0;
                    for (var j = 0; j < 4; j++)
                    {
                        var row = s.Address + Math.Min(sh - 1, (y * 4 + j) * sh / (dh * 4)) * s.RowBytes;
                        for (var i = 0; i < 4; i++)
                        {
                            var p = row + Math.Min(sw - 1, (x * 4 + i) * sw / (dw * 4)) * 4;
                            b += Marshal.ReadByte(p); g += Marshal.ReadByte(p, 1); r += Marshal.ReadByte(p, 2);
                        }
                    }
                    var o = (y * dw + x) * 3;
                    tmp[o] = b >> 4; tmp[o + 1] = g >> 4; tmp[o + 2] = r >> 4;
                }
            }
            using var d = dst.Lock();   // the video's lock is already released here
            for (var y = 0; y < dh; y++)
            for (var x = 0; x < dw; x++)
            {
                int b = 0, g = 0, r = 0, n = 0;
                for (var yy = Math.Max(0, y - 1); yy <= Math.Min(dh - 1, y + 1); yy++)
                for (var xx = Math.Max(0, x - 1); xx <= Math.Min(dw - 1, x + 1); xx++)
                {
                    var o = (yy * dw + xx) * 3;
                    b += tmp[o]; g += tmp[o + 1]; r += tmp[o + 2]; n++;
                }
                Marshal.WriteInt32(d.Address + y * d.RowBytes + x * 4, unchecked((int)0xFF000000u) | (r / n) << 16 | (g / n) << 8 | (b / n));
            }
        }

        // ---- attention checks (WPF SetupAttention / SpawnTarget / ExpireDueSpawns) ----

        private readonly Random _random = new();

        private void SetupAttention()
        {
            if (_creditOutroHolding || !_attention || !Scheduler.IsPlaying || _surfaces.Count == 0) return;
            var s = CoreSettings.Current;
            var total = MandatoryVideoScheduler.AttentionTargetCount(s.AttentionDensity, s.RandomizeAttentionTargets, _random);
            _spawnTimes = MandatoryVideoScheduler.AttentionSpawnTimes(total, (_playback?.Length ?? 0) / 1000.0, _random, s.AttentionLifespan);
            _lastFrame = null;
            Log.Information("Attention: {Count} targets over {Duration}s", _spawnTimes.Count, (_playback?.Length ?? 0) / 1000);
            NextFrame();
        }

        /// <summary>Seconds since Show (the clip guards' clock).</summary>
        internal double Elapsed => _sinceShow.Elapsed.TotalSeconds;

        /// <summary>The pre-roll and window build before this clip's Show (WPF sets <c>_startTime</c> in the PlayVideo
        /// prologue, VideoService.cs:3167, 1.3 s before StartVideoPlayback). Zero for a replay that skips the pre-roll
        /// (WPF FallbackToLibVlc resets <c>_startTime</c> at its own start, VideoService.Browser.cs:461).</summary>
        private double _attentionLead;
        private bool _attentionLeadFromPreRoll;

        /// <summary>Seconds on the attention spawn clock (WPF DateTime.Now - _startTime, :5646, :5903, :5997).</summary>
        internal double AttentionElapsed => _attentionLead + _attentionClock.Elapsed.TotalSeconds;

        // One batch is one spawn even when it has a target on every screen.
        internal int CutShortAttentionBatches(double elapsed) => _attentionBatches.Count(batch =>
            batch.Count > 0 && batch[0].Due > elapsed && batch.Any(_targets.Contains));

        private TimeSpan? _lastFrame;

        /// <summary>Spawn, expire and move on every rendered frame of the first window (WPF: a 20 ms
        /// spawn tick plus CompositionTarget.Rendering motion per target).</summary>
        private void NextFrame()
        {
            if (_surfaces.Count == 0) return;
            var w = _surfaces[0].Window;
            w.RequestAnimationFrame(now =>
            {
                if (!_attention || _surfaces.Count == 0 || _surfaces[0].Window != w) return;
                AttentionFrame(now);
                NextFrame();
            });
        }

        /// <summary>WPF CheckSpawnTargets (VideoService.cs:5643-5653, gate <c>ShouldSpawnTick(_videoPlaying, _gracePaused)</c>):
        /// only a grace pause holds the targets (still, unclickable, expiry clock stopped). A voice or Deeper hold
        /// (PausePrimary) does not: WPF's 20 ms tick runs through it, so targets keep spawning, moving and timing out.</summary>
        internal void AttentionFrame(TimeSpan now)
        {
            if (_gracePaused) { _lastFrame = null; return; }
            Step(AttentionElapsed, _lastFrame is { } l ? Math.Clamp((now - l).TotalSeconds, 0, 0.25) : 1 / 60.0);
            _lastFrame = now;
        }

        /// <summary>One frame: spawn what is due, expire what is overdue, move the rest.</summary>
        internal void Step(double elapsed, double dt)
        {
            while (_spawnTimes.Count > 0 && elapsed >= _spawnTimes[0])
            {
                _spawnTimes.RemoveAt(0);
                Spawn(elapsed);
            }
            var expired = false;
            foreach (var t in _targets.ToList())
            {
                if (elapsed >= t.Due) { t.Remove(); _targets.Remove(t); expired = true; continue; }
                t.Move(dt);
            }
            if (expired) _attentionBatches.RemoveAll(batch => !batch.Any(_targets.Contains));
            ReleaseToyBatches();
            if (_targets.Count == 0) ReleaseAttentionHold();
        }

        private void ReleaseToyBatches()
        {
            if (_toyBatches.Count == 0) return;   // per-frame path: no allocation when no toy is armed
            foreach (var batch in _toyBatches.ToList())
                if (!batch.Targets.Any(t => _targets.Contains(t)))
                {
                    batch.Binding.Dispose();
                    _toyBatches.Remove(batch);
                }
        }

        internal static string PickAttentionTargetText(IDictionary<string, bool> pool, Random random)
        {
            var enabled = pool.Where(p => p.Value).Select(p => p.Key).ToList();
            return MandatoryVideoScheduler.FormatTriggerText(enabled.Count > 0 ? enabled[random.Next(enabled.Count)] : Loc.Get("video_attention_default_target"));
        }

        /// <summary>WPF SpawnTarget: one target per screen from the enabled pool ("CLICK ME" when
        /// empty); catching any one of the batch scores once and clears the rest.</summary>
        internal void Spawn(double elapsed)
        {
            var s = CoreSettings.Current;
            var text = PickAttentionTargetText(s.AttentionPool, _random);
            Scheduler.NoteSpawn();
            var batch = new List<Target>();
            var caught = false;
            void Hit(Target t)
            {
                if (caught || !_targets.Contains(t)) return;
                caught = true;
                PlayPop();
                Scheduler.NoteHit();
                foreach (var o in batch) { _targets.Remove(o); if (o != t) o.Remove(); }
                _attentionBatches.Remove(batch);
                t.FadeOut();
                if (_targets.Count == 0) ReleaseAttentionHold();
                ReleaseToyBatches();
                Log.Information("ATTENTION: Hit {Hits}/{Spawned}", Scheduler.AttentionHits, Scheduler.AttentionSpawned);
            }
            foreach (var x in _surfaces)
            {
                // The native web view covers the layer, so a browser surface gets the target inside its page.
                var page = _browser?.Views.FirstOrDefault(v => x.Picture.Children.Contains(v.View));
                var t = page != null
                    ? new Target(page, x.Window, text, Math.Max(40, s.AttentionSize), elapsed + s.AttentionLifespan, _random)
                    : new Target(x.Layer, text, Math.Max(40, s.AttentionSize), elapsed + s.AttentionLifespan, _random);
                t.OnHit = () => Hit(t);   // gaze and pointer share the one batch catch
                if (t.Root != null) t.Root.PointerPressed += (_, e) => { e.Handled = true; t.Hit(); };
                batch.Add(t);
                _targets.Add(t);
            }
            // WPF SpawnTarget (VideoService.cs:5772-5798) spawns on every targeted screen; one with no video window
            // (3+ monitors without "Fill all monitors") gets the target in its own topmost window (WPF FloatingText).
            if (_surfaces.Count > 0)
                foreach (var screen in UncoveredAttentionScreens())
                {
                    var t = new Target(screen, text, Math.Max(40, s.AttentionSize), elapsed + s.AttentionLifespan, _random);
                    t.OnHit = () => Hit(t);
                    // WPF FloatingText.Hit: nothing scores behind the grace pause's Resume card.
                    t.Root!.PointerPressed += (_, e) => { e.Handled = true; if (!_gracePaused) t.Hit(); };
                    batch.Add(t);
                    _targets.Add(t);
                }
            if (batch.Count > 0)
            {
                _attentionBatches.Add(batch);
                _attentionHoldArmed = true;
                Views.Windows.EmiDesk.EmiDeskService.Instance.Fire("attentionCheckShown");
            }
            var binding = AttentionToyButtonBinding.Arm(CoreHaptics.Service,
                () => batch.Any(t => _targets.Contains(t)),
                () => Hit(batch.First(t => _targets.Contains(t))));
            if (binding != null) _toyBatches.Add((batch, binding));
        }

        /// <summary>The targeted screens (WPF PlaybackScreens -> VideoScreens) that carry no video window of this clip.</summary>
        internal Func<IReadOnlyList<global::Avalonia.Platform.Screen?>> AttentionScreens { get; set; } = () =>
            Targets((Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow, fillAll: true);

        private List<global::Avalonia.Platform.Screen> UncoveredAttentionScreens()
        {
            var covered = _surfaces.Select(x => x.Screen?.Bounds).ToHashSet();
            return AttentionScreens().OfType<global::Avalonia.Platform.Screen>()
                .Where(screen => !covered.Contains(screen.Bounds)).ToList();
        }

        private void ReleaseAttentionHold()
        {
            if (!_attentionHoldArmed) return;
            _attentionHoldArmed = false;
            Views.Windows.EmiDesk.EmiDeskService.Instance.LineEngine.ReleaseHold("attentionCheckShown");
        }

        internal static void PlayPop()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Resources", "sounds", "bubbles", new[] { "Pop.mp3", "Pop2.mp3", "Pop3.mp3" }[Random.Shared.Next(3)]);
            CoreAudio.PlayOneShot(path, 0.6f * (CoreSettings.Current.MasterVolume / 100f), "target-pop");
        }

        /// <summary>WPF InWindowAttentionTarget + AttentionTargetVisual.Build: a gradient pill (or bare
        /// floating text) with black-outlined bold text, bouncing at 187.5 DIP/s inside 8% margins.</summary>
        internal sealed class Target
        {
            internal const double Speed = 187.5, Outline = 7.5;
            internal const string TargetShadow = "3.54 3.54 15 0 #99000000";
            public readonly Border? Root;   // null for a page target
            public readonly double Due;
            private readonly Canvas? _layer;
            internal Action? OnHit;
            private bool _hit, _pageGone, _ownGone;
            private bool Live => Page != null ? !_pageGone : Own != null ? !_ownGone : _layer!.Children.Contains(Root!);
            /// <summary>WPF FloatingText (VideoService.cs:8940-9245): a target on a screen with no video window lives in
            /// its own small topmost window, bouncing inside that screen's work area.</summary>
            internal readonly Window? Own;
            private readonly PixelRect _area;
            private readonly double _scale = 1;
            internal void Hit() { if (_hit || !Live) return; _hit = true; OnHit?.Invoke(); }
            internal Rect GazeBounds
            {
                get
                {
                    if (Page != null) return _pageGone ? default : _pageBounds;
                    if (!Live || TopLevel.GetTopLevel(Root) is not { } top) return default;
                    var p = Root.PointToScreen(default);
                    var k = top.RenderScaling;
                    return new Rect(p.X / k, p.Y / k, _w, _h);
                }
            }
            private double _x, _y, _vx, _vy, _minX, _minY, _maxX, _maxY;
            private readonly double _w, _h;

            // WPF BrowserAttentionTarget (AttentionTargets.cs:538-644): the page paints, moves and fades it;
            // the host keeps text, style, lifetime and scoring, and the page's reported bounds for gaze.
            private static int _pageSeq;
            internal readonly BrowserVideoSurface? Page;
            internal readonly string? Id;
            private readonly Window? _window;
            private Rect _pageBounds;

            public Target(BrowserVideoSurface page, Window window, string text, int size, double due, Random r)
            {
                (Page, _window, Due) = (page, window, due);
                Id = "at" + Interlocked.Increment(ref _pageSeq);
                var s = CoreSettings.Current;
                static string Css(string? hex, string fallback) => Color.TryParse(hex, out var c)
                    ? $"rgba({c.R},{c.G},{c.B},{(c.A / 255.0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)})" : fallback;
                var a = r.NextDouble() * Math.PI * 2;
                page.Attention("attentionShow", new
                {
                    id = Id, text, size, font = s.AttentionFont,
                    color1 = Css(s.AttentionColor1, "#FF1493"), color2 = Css(s.AttentionColor2, "#FF69B4"),
                    textColor = Css(s.AttentionTextColor, "#FF1493"), borderColor = Css(s.AttentionBorderColor, "#FF1493"),
                    floating = s.AttentionFloatingText, showBorder = s.AttentionShowBorder,
                    xPct = r.NextDouble(), yPct = r.NextDouble(), vx = Math.Cos(a) * Speed, vy = Math.Sin(a) * Speed,
                    reportMotion = s.VideoGazeClickEnabled,   // the 10 Hz move reports only feed gaze
                });
            }

            /// <summary>WPF UpdateBounds: the page fills its window, so viewport fractions map onto the window's DIP rectangle.</summary>
            internal void PageMoved(double x, double y, double w, double h)
            {
                if (_pageGone || _window is not { } win || win.Bounds.Width <= 0 || win.Bounds.Height <= 0) return;
                var k = win.RenderScaling;
                double W = win.Bounds.Width, H = win.Bounds.Height;
                _pageBounds = new Rect(win.Position.X / k + x * W, win.Position.Y / k + y * H, w * W, h * H);
            }

            private void HidePage(bool fade)
            {
                if (_pageGone) return;
                _pageGone = true;
                Page!.Attention("attentionHide", new { id = Id, fade });
            }

            public Target(Canvas layer, string text, int size, double due, Random r)
            {
                _layer = layer;
                Due = due;
                Root = Build(text, size, out _w, out _h);
                double aw = layer.Bounds.Width > 0 ? layer.Bounds.Width : _w * 3, ah = layer.Bounds.Height > 0 ? layer.Bounds.Height : _h * 3;
                _minX = Math.Min(150, aw * 0.08);
                _minY = Math.Min(100, ah * 0.08);
                _maxX = Math.Max(_minX + _w, aw - _minX);
                _maxY = Math.Max(_minY + _h, ah - _minY);
                _x = _minX + r.NextDouble() * Math.Max(0, _maxX - _w - _minX);
                _y = _minY + r.NextDouble() * Math.Max(0, _maxY - _h - _minY);
                var a = r.NextDouble() * Math.PI * 2;
                (_vx, _vy) = (Math.Cos(a) * Speed, Math.Sin(a) * Speed);
                Place();
                layer.Children.Add(Root);
            }

            public Target(global::Avalonia.Platform.Screen screen, string text, int size, double due, Random r)
            {
                Due = due;
                Root = Build(text, size, out _w, out _h);
                _area = screen.WorkingArea;
                _scale = screen.Scaling > 0 ? screen.Scaling : 1;
                double aw = _area.Width / _scale, ah = _area.Height / _scale;
                // WPF FloatingText: margins of the work area (MarginFor 150 / 100), a random spot, 3 DIP per 16 ms.
                _minX = Math.Min(150, aw * 0.08);
                _minY = Math.Min(100, ah * 0.08);
                _maxX = aw - _minX;
                _maxY = ah - _minY;
                _x = Math.Clamp(_minX + r.NextDouble() * Math.Max(0, _maxX - _w - _minX), _minX, Math.Max(_minX, _maxX - _w));
                _y = Math.Clamp(_minY + r.NextDouble() * Math.Max(0, _maxY - _h - _minY), _minY, Math.Max(_minY, _maxY - _h));
                var a = r.NextDouble() * Math.PI * 2;
                (_vx, _vy) = (Math.Cos(a) * Speed, Math.Sin(a) * Speed);
                Own = new Window
                {
                    Title = "CCP Attention", WindowDecorations = WindowDecorations.None, CanResize = false,
                    Topmost = true, ShowInTaskbar = false, ShowActivated = false,
                    // WPF's hit zone: an alpha-1 fill, so the whole pill takes the click.
                    Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
                    TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent },
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Content = Root,
                };
                // Before any geometry and before the map (X11Overlay.SetOverrideRedirect: a WM replays a geometry
                // request made before override-redirect), so the window never appears as an activatable frame.
                try { PresentOwnWindow(Own, OwnPixelRect); }
                catch (Exception ex) { Log.Debug("Attention target window: passive overlay setup failed - {Error}", ex.Message); }
                (Own.Width, Own.Height) = (_w, _h);
                Place();
                Own.Show();
            }

            /// <summary>The window's spot in screen pixels: the work-area origin plus the DIP position at the screen's scale.</summary>
            internal PixelRect OwnPixelRect => new(
                _area.X + (int)Math.Round(_x * _scale), _area.Y + (int)Math.Round(_y * _scale),
                Math.Max(1, (int)Math.Ceiling(_w * _scale)), Math.Max(1, (int)Math.Ceiling(_h * _scale)));

            /// <summary>WPF FloatingText (VideoService.cs:9089-9116): a tool window, out of Alt+Tab, pinned topmost with
            /// SWP_NOACTIVATE. Here the head's passive overlay recipe (the clickable flash's, FlashOverlay.Present): on
            /// Windows WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE at HWND_TOPMOST, so a click scores without taking focus from
            /// the video window that holds the Esc and panic handlers; on X11 an override-redirect window, which the
            /// window manager never stacks under another window or focuses. Headless and Wayland: false, and the window
            /// stays the plain Topmost, ShowActivated = false one.</summary>
            internal static Func<Window, PixelRect, bool> PresentOwnWindow =
                (w, rect) => X11Overlay.SetOverrideRedirect(w, rect, passive: true, topmost: true);

            /// <summary>WPF FloatingText's 16 ms timer (VideoService.cs:9078-9086): every second tick the window is put
            /// back at the top of the topmost band without activation, so a subliminal or flash opened later never
            /// covers the target.</summary>
            internal static Func<Window, bool> RaiseOwnWindow = w => X11Overlay.Raise(w);
            internal const double OwnRaiseSeconds = 0.032;
            private double _ownRaiseClock;

            /// <summary>WPF AttentionTargetVisual.Build: the styled pill for the current settings, sized
            /// like WPF. Shared with the editor's Test target (AttentionTestTarget).</summary>
            internal static Border Build(string text, int size, out double w, out double h)
            {
                var s = CoreSettings.Current;
                Color C(string? hex, Color fb) => Color.TryParse(hex, out var c) ? c : fb;
                var pink = Color.FromRgb(255, 20, 147);
                var floating = s.AttentionFloatingText;
                var border = !floating && s.AttentionShowBorder;
                var label = new OutlinedText(text, size, s.AttentionFont, new SolidColorBrush(C(s.AttentionTextColor, pink)));
                var root = new Border
                {
                    Background = floating ? Brushes.Transparent : new LinearGradientBrush
                    {
                        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                        GradientStops = { new GradientStop(C(s.AttentionColor1, pink), 0), new GradientStop(C(s.AttentionColor2, Color.FromRgb(255, 105, 180)), 1) },
                    },
                    CornerRadius = new CornerRadius(floating ? 0 : 20),
                    BorderBrush = border ? new SolidColorBrush(C(s.AttentionBorderColor, pink)) : null,
                    BorderThickness = new Thickness(border ? 3 : 0),
                    // WPF AttentionTargets.cs:160-166: DropShadowEffect depth 5 at the default 315 degrees
                    // (5 cos 45 = 3.54 right and down), blur 15, opacity 0.6.
                    BoxShadow = floating ? default : BoxShadows.Parse(TargetShadow),
                    Cursor = new Cursor(StandardCursorType.Hand),
                    Child = label,
                };
                w = Math.Max(label.Width + 60, 150);
                h = Math.Max(label.Height + 40, 60);
                root.Width = w;
                root.Height = h;
                return root;
            }

            public double X => _x;

            public void Move(double dt)
            {
                if (Page != null) return;   // the page bounces it
                _x += _vx * dt;
                _y += _vy * dt;
                if (_x < _minX) { _x = _minX; _vx = Math.Abs(_vx); }
                if (_x + _w > _maxX) { _x = _maxX - _w; _vx = -Math.Abs(_vx); }
                if (_y < _minY) { _y = _minY; _vy = Math.Abs(_vy); }
                if (_y + _h > _maxY) { _y = _maxY - _h; _vy = -Math.Abs(_vy); }
                Place();
                if (Own == null || _ownGone || (_ownRaiseClock += dt) < OwnRaiseSeconds) return;
                _ownRaiseClock = 0;
                try { RaiseOwnWindow(Own); }
                catch (Exception ex) { Log.Debug("Attention target window: topmost re-assert failed - {Error}", ex.Message); }
            }

            private void Place()
            {
                if (Own != null)
                {
                    if (!_ownGone) Own.Position = new PixelPoint(_area.X + (int)Math.Round(_x * _scale), _area.Y + (int)Math.Round(_y * _scale));
                    return;
                }
                Canvas.SetLeft(Root!, _x); Canvas.SetTop(Root!, _y);
            }

            public void Remove()
            {
                if (Page != null) HidePage(false);
                else if (Own != null) { if (_ownGone) return; _ownGone = true; Own.Close(); }
                else _layer!.Children.Remove(Root!);
            }

            /// <summary>WPF: the caught target fades out over 300 ms (FloatingText: 0.15 opacity per 30 ms, about 210 ms, then closes).</summary>
            public void FadeOut()
            {
                if (Page != null) { HidePage(true); return; }
                if (Own != null)
                {
                    Root!.IsHitTestVisible = false;
                    Own.Transitions = new global::Avalonia.Animation.Transitions
                    {
                        new global::Avalonia.Animation.DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(210) },
                    };
                    Own.Opacity = 0;
                    DispatcherTimer.RunOnce(Remove, TimeSpan.FromMilliseconds(210));
                    return;
                }
                Root!.IsHitTestVisible = false;
                Root.Transitions = new global::Avalonia.Animation.Transitions
                {
                    new global::Avalonia.Animation.DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(300) },
                };
                Root.Opacity = 0;
                DispatcherTimer.RunOnce(Remove, TimeSpan.FromMilliseconds(320));
            }
        }

        /// <summary>WPF AttentionTargetVisual text: bold, centred lines at 0.95 line height, a 7.5 DIP
        /// black round-joined stroke behind the fill.</summary>
        private sealed class OutlinedText : Control
        {
            private readonly Geometry? _geo;
            private readonly IBrush _fill;

            public OutlinedText(string text, int size, string? font, IBrush fill)
            {
                _fill = fill;
                var ft = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily($"{(string.IsNullOrWhiteSpace(font) ? "Segoe UI" : font)}, Segoe UI, Arial, {AppFonts.Inter}"), FontStyle.Normal, FontWeight.Bold), size, fill)
                { TextAlignment = TextAlignment.Center, LineHeight = size * 0.95 };
                _geo = ft.BuildGeometry(default);
                var b = _geo?.Bounds ?? default;
                if (_geo != null) _geo.Transform = new TranslateTransform(-b.X + Target.Outline, -b.Y + Target.Outline);
                Width = b.Width + Target.Outline * 2;
                Height = b.Height + Target.Outline * 2;
                HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center;
                VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center;
                IsHitTestVisible = false;
            }

            public override void Render(DrawingContext dc)
            {
                if (_geo == null) return;
                dc.DrawGeometry(null, new Pen(Brushes.Black, Target.Outline, lineJoin: PenLineJoin.Round), _geo);
                dc.DrawGeometry(_fill, null, _geo);
            }
        }

        // ---- verdict message and teardown ----

        /// <summary>WPF ShowMessage: the verdict in 64 px bold magenta on black, one maximized
        /// non-activating window per screen, for <paramref name="ms"/>; mod lines when a mod sets them.</summary>
        public void ShowMessage(AttentionVerdict verdict, int ms, Action then) => Dispatcher.UIThread.Invoke(() =>
        {
            var m = App.Mods;
            var text = verdict switch
            {
                AttentionVerdict.Mercy => m?.GetAttentionCheckMercyMessage() ?? Loc.Get("video_attention_mercy"),
                AttentionVerdict.Troll => m?.GetAttentionCheckTrollMessage() ?? Loc.Get("video_attention_troll"),
                _ => m?.GetAttentionCheckFailMessage() ?? Loc.Get("video_attention_fail"),
            };
            var host = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            foreach (var screen in Targets(host, fillAll: true))
            {
                var w = new Window
                {
                    WindowDecorations = WindowDecorations.None,
                    Background = Brushes.Black,
                    Topmost = true,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Content = new TextBlock
                    {
                        Text = text,
                        Foreground = Brushes.Magenta,
                        FontSize = 64,
                        FontWeight = FontWeight.Bold,
                        FontFamily = new FontFamily("Impact, Arial Black, Segoe UI"),
                        TextAlignment = TextAlignment.Center,
                        HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center,
                        VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
                    },
                };
                Place(w, screen);
                w.Show();
                w.WindowState = WindowState.Maximized;
                _messages.Add(w);
            }
            var muted = _mutedAtClose;   // WPF: an attention-check replay skips Cleanup, so it stays muted
            DispatcherTimer.RunOnce(() =>
            {
                foreach (var w in _messages) w.Close();
                _messages.Clear();
                _userMuted = muted;
                then();
                if (!Scheduler.IsPlaying) _userMuted = false;   // mercy, or stopped meanwhile: the run is over
            }, TimeSpan.FromMilliseconds(ms));
        });

        internal void CloseMessages() { foreach (var w in _messages.ToList()) { try { w.Close(); } catch { } } _messages.Clear(); }

        // Tests supply an owner without replacing the headless application's lifetime.
        internal static Func<Window?> NoVideosOwner = () =>
            (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        internal System.Threading.Tasks.Task NoVideosRun { get; private set; } = System.Threading.Tasks.Task.CompletedTask;

        /// <summary>WPF's guidance dialog when the library is empty (once per launch).</summary>
        private void ShowNoVideos()
        {
            // WPF VideoService.cs:2448 reads the funnel at trigger time; a refill before the post runs must not flip it.
            var s = Scheduler;
            var filterEmptied = NoVideosReason.LengthFilterEmptied(s.LastFunnelEnabled, s.LastFunnelDuration);
            var message = NoVideosMessage(s);
            Dispatcher.UIThread.Post(() =>
            {
                var owner = NoVideosOwner();
                if (owner == null) return;
                NoVideosRun = ShowNoVideosAsync(owner, message, filterEmptied);
            });
        }

        /// <summary>WPF VideoService.cs:2463-2469: the guidance box, then - AFTER it closes, and only when
        /// the length filter did not cause the empty library - the remote-media offer.</summary>
        internal static async System.Threading.Tasks.Task ShowNoVideosAsync(Window owner, string message, bool filterEmptied)
        {
            try
            {
                await Dialogs.MessageDialog.ShowAsync(owner, Loc.Get("video_no_videos_title"), message);
                if (!filterEmptied) RemoteMediaOffer.Offer("videos", owner);
            }
            catch (Exception ex) { Log.Debug("VideoService: no-videos dialog failed: {Error}", ex.Message); }
        }

        /// <summary>WPF TriggerVideo's guidance text: #1352 names the length filter when it emptied a
        /// library that has files, else the add-files hint.</summary>
        internal static string NoVideosMessage(MandatoryVideoScheduler s)
        {
            var c = CoreSettings.Current;
            var packs = ContentPackStore.Current;
            return NoVideosReason.Message(Path.Combine(CorePaths.EffectiveAssets, "videos"),
                s.LastFunnelEnabled, s.LastFunnelDuration, c.VideoMinDurationSeconds, c.VideoMaxDurationSeconds,
                packs?.InstalledPackIds.Count ?? 0, packs?.GetActivePackIds().Count ?? 0);
        }

        private int _escapeGeneration;
        internal int EscapeGeneration => System.Threading.Volatile.Read(ref _escapeGeneration);

        /// <summary>WPF VideoService.cs:1843-1898: lock or suspend force-cleans an active video,
        /// including pre-roll, without scheduling a replacement. OS callbacks may be off-thread.</summary>
        internal void SystemUnavailable()
        {
            var scheduler = Scheduler;
            if (!scheduler.IsPlaying && _surfaces.Count == 0) return;
            Dispatcher.UIThread.Post(() =>
            {
                try { scheduler.ForceCleanup(); }
                catch (Exception ex) { Log.Warning(ex, "VideoService: system-away cleanup failed"); }
            });
        }

        /// <summary>Every window of the run, joined floating windows first (WPF CloseFloatingInstances), then the run's clip.</summary>
        public double CloseAll() => Dispatcher.UIThread.Invoke(() =>
        {
            // WPF VideoService.cs:7600, 7986: the teardown's begin and end bracket the trace.
            var closeSw = Stopwatch.StartNew();
            VideoDiag.Log("CLOSE", $"CloseAll begin (windows={_surfaces.Count + _floaters.Count})");
            try { return CloseAllCore(); }
            finally { VideoDiag.Log("CLOSE", $"CloseAll end after {closeSw.ElapsedMilliseconds}ms of UI-thread time"); }
        });

        private double CloseAllCore()
        {
            if (!Scheduler.CleanEnd && !Scheduler.NaturalEnding) CancelPendingCreditLinks();
            // WPF OnVideoTeardown (VideoService.cs:7616), before decoder teardown: a full-screen dim goes now,
            // a floating one fades; the panic key's own lights-down surface closes it at once.
            LightsDownOverlay.EndOfVideo();
            CloseFloatingInstances("close all");
            return ClosePrimary(retire: false);
        }

        /// <param name="retire">The run goes on (other floating windows, or the heal's replay): keep the duck and the paused text.</param>
        private double ClosePrimary(bool retire)
        {
            foreach (var x in _surfaces) _audioFocus.Remove(x.Window);
            EndEnhancement();
            System.Threading.Interlocked.Increment(ref _escapeGeneration);
            _floatingOnScreen = false;
            FirstFrameMs = -1; // a pending replay has not presented a frame
            SampleCutPlayback();
            var watched = _browser?.PlayedMs ?? _cutClock?.PlayedMs;
            _closing = true;
            DropEntrance();
            if (!Scheduler.SoftExit) DropExitCurtains();
            try
            {
                PrimaryPaused = false;
                // WPF VideoService.cs:7944: stop script output before native player teardown.
                try { CoreHaptics.Service?.FunScript.OnVideoStopped(); }
                catch (Exception ex) { Log.Debug("FunScript stop hook failed: {Error}", ex.Message); }
                _videoReveal?.Dispose();
                _videoReveal = null;
                _attention = _gracePaused = false;
                ResetCreditBadges();
                SafetyDeadline.Reset();
                // WPF ResetUserMute: the next video has its sound (ShowMessage carries it into a verdict replay).
                _mutedAtClose = _userMuted;
                if (!retire) _userMuted = false;
                _graceTimer?.Stop();
                _guard?.Stop();
                _graceTimer = _guard = null;
                _spawnTimes.Clear();
                _attentionBatches.Clear();
                // In-window targets go with their windows; a target in its own window (WPF FloatingText) closes here.
                foreach (var t in _targets.Where(t => t.Own != null).ToList()) t.Remove();
                _targets.Clear();
                ReleaseAttentionHold();
                ReleaseToyBatches();
                // WPF VideoService.cs:7536-7580, 7731-7787: vmem has no native
                // child window to detach. Never join Stop on the dispatcher.
                var playback = _playback;
                var player = _player;
                var owner = _playingEngine;
                var media = _media;
                var sink = _sink;
                sink?.Detach();
                if (playback is NativeMandatoryPlayback native) native.PrepareForTeardown();
                var volumeClose = _volumePlayer?.CloseAsync() ?? Task.CompletedTask;
                _volumePlayer = null;
                Volatile.Write(ref _playback, null);
                Volatile.Write(ref _primaryDurationSeconds, 0);
                _browser = null;
                CloseControlHosts();
                Volatile.Write(ref _player, null);
                _playingEngine = null;
                _media = null;
                _sink = null;
                if (playback is BrowserPlayback page)
                {
                    // No native decoder to wedge: its views are UI controls, and the one browser session
                    // must be free before a LibVLC replay (WPF FallbackToLibVlc, VideoService.Browser.cs:361).
                    try { page.Stop(); } catch { }
                    try { page.Dispose(); } catch { }
                    playback = null;
                }
                if (playback != null)
                {
                    var graph = (playback, player, owner, media, sink);
                    var stopClock = Stopwatch.StartNew();
                    var graceMs = StopGraceMs;
                    long stopElapsed = -1;
                    var stop = Task.Run(() =>
                    {
                        try { playback.Stop(); }
                        finally
                        {
                            Interlocked.Exchange(ref stopElapsed, stopClock.ElapsedMilliseconds);
                            if (stopElapsed >= graceMs) LibVlcAudio.Retire(owner);
                        }
                    });
                    _pendingStop = stop;
                    _pendingStopOwner = owner;
                    _ = FinishStopAsync();
                    async Task FinishStopAsync()
                    {
                        var finished = await Task.WhenAny(stop, Task.Delay(graceMs)).ConfigureAwait(false);
                        if (finished != stop || Interlocked.Read(ref stopElapsed) >= graceMs || stop.IsFaulted || stop.IsCanceled)
                        {
                            VideoDiag.Log("CLOSE", $"player Stop() WEDGED past the {graceMs}ms grace - detaching anyway (poisoning signature)");
                            lock (_quarantinedPlayback) _quarantinedPlayback.Add(graph);
                            LibVlcAudio.Retire(owner);
                            Views.Windows.BubbleCountWindow.RecordMandatoryNativePoisoning();
                            return;
                        }
                        try
                        {
                            await stop.ConfigureAwait(false);
                            await volumeClose.ConfigureAwait(false);
                            playback.Dispose();
                            media?.Dispose();
                            Dispatcher.UIThread.Post(() => sink?.Free());
                        }
                        catch (Exception ex)
                        {
                            lock (_quarantinedPlayback) _quarantinedPlayback.Add(graph);
                            LibVlcAudio.Retire(owner);
                            Views.Windows.BubbleCountWindow.RecordMandatoryNativePoisoning();
                            Log.Warning(ex, "Mandatory video native cleanup failed; player quarantined");
                        }
                    }
                }
                else
                {
                    media?.Dispose();
                    sink?.Free();
                }
                foreach (var x in _surfaces)
                {
                    CloseGraceHost(x);
                    x.Video.Source = x.Fill.Source = null;
                    x.Reveal?.Cancel();   // a window never presented stays hidden; its audio stays held
                    CloseGentleSurface(x.Window, Scheduler.SoftExit);
                }
                _surfaces.Clear();
                _fill?.Dispose();
                _fill = null;
                if (!retire && Interlocked.Exchange(ref _duckLease, null) is { } duckLease) duckLease.Dispose();
                if (!retire && Interlocked.Exchange(ref _didQuiet, 0) == 1)
                {
                    try { InAppQuiet.End(); }
                    catch (Exception ex) { Log.Debug("CloseAll: in-app audio restore failed - {Error}", ex.Message); }
                }
                if (!retire) BouncingTextOverlay.PauseForVideo(false);
                if (FillCount > 0) Log.Information("VideoService: blur fill {Avg:F3} ms/frame over {N} frames", FillMs / FillCount, FillCount);
            }
            finally { _wedge?.Dispose(); _wedge = null; _closing = false; }
            if (!retire) Platform.MemoryTrim.Trim("video-end");
            var position = Interlocked.Exchange(ref _watchedMs, 0);
            _cutClock = null;
            return (watched ?? position) / 1000.0;
        }
    }
}
