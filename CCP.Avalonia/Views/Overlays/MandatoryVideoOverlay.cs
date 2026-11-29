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
            internal set { if (_scheduler != null) _scheduler.NoVideos -= ShowNoVideos; _scheduler = value; value.NoVideos += ShowNoVideos; }
        }

        private Action? _refreshFloating;
        internal Action<Window> ApplyFloatingPassive { get; set; } = X11Overlay.SetPassive;
        internal Action<Window> DenyVideoMouseActivate { get; set; } = w => Win32Window.DenyMouseActivate(w);
        internal Action<Window> MakeVideoNonActivating { get; set; } = Win32Window.MakeNonActivating;
        /// <summary>One screen's window: blurred fill + scrim, the clip, and the attention plane.</summary>
        internal sealed record Surface(Window Window, Image Fill, Border Scrim, Image Video, Canvas Layer, Border Grace, TextBlock Countdown, VideoButtons Buttons, Panel Picture, FloatingVideoReveal? Reveal = null)
        {
            /// <summary>Floating only: the grace card's own screen-centred window while paused (WPF GracePauseOverlayWindow).</summary>
            internal Window? GraceHost { get; set; }
            internal global::Avalonia.Platform.Screen? Screen { get; init; }
            internal EventHandler<KeyEventArgs>? PanicTunnel { get; init; }
            internal Action<KeyEventArgs>? OnKey { get; init; }
        }

        private readonly List<Surface> _surfaces = new();
        private readonly List<Window> _messages = new();
        private readonly List<Target> _targets = new();
        private readonly List<(List<Target> Targets, AttentionToyButtonBinding Binding)> _toyBatches = new();
        private List<double> _spawnTimes = new();
        private MediaPlayer? _player;
        private double _videoFadeSeconds;
        private Services.Video.VideoReveal? _videoReveal;
        private Media? _media;
        private VlcFrameSink? _sink;
        private WriteableBitmap? _fill;
        private bool _closing, _didDuck, _attention, _gracePaused, _graceConsumed, _safetyLengthArmed;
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

        // UI thread only. Poll the native position after choosing the slice, never credit the seek.
        private void SampleCutPlayback()
        {
            if (_cutClock == null || _playback == null || _gracePaused) return;
            if (!_cutStartChosen && _playback.IsPlaying && _playback.IsSeekable && _playback.Length > 0)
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
            _cutClock.Observe(_playback.Time, (long)Time.GetElapsedTime(0).TotalMilliseconds);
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
        private readonly Stopwatch _sinceReady = new();

        // WPF VideoService.cs:2305: the game owns its lead-in, answer and retry cards too.
        public bool BubbleCountActive => CoreEngine.BubbleCount?.IsBusy == true;

        private MandatoryVideoOverlay() : this(null) { }

        /// <summary>Tests only: an injected decoder replaces LibVLC and the windows.</summary>
        internal MandatoryVideoOverlay(Func<IMandatoryPlayback>? playbackFactory)
        {
            _playbackFactory = playbackFactory;
            Scheduler = new MandatoryVideoScheduler(this)
            {
                DurationOf = LengthOf,
                RemoteMedia = true,
                CascadeIsRaining = () => Views.Chaos.ChaosGifCascadeOverlay.IsRaining,
                // WPF VideoService _packVideoQueue: active content-pack clips join the pick.
                PackVideos = new ConditioningControlPanel.Services.PackMediaPool(ConditioningControlPanel.Services.ContentPackStore.VideoType),
            };
        }

        /// <summary>WPF VideoService.MetadataCache: created on first use on the shared LibVLC; a miss starts
        /// a background parse and the clip is kept this refill.</summary>
        private static VideoMetadataCache? _lengths;
        private static LibVLC? _lengthsOwner;
        internal static double? LengthOf(string path)
        {
            var vlc = LibVlcAudio.Shared;
            if (!ReferenceEquals(_lengthsOwner, vlc)) { _lengthsOwner = vlc; _lengths = vlc == null ? null : new VideoMetadataCache(vlc); }
            var d = _lengths?.TryGetDuration(path);
            if (d == null && _lengths != null) _ = _lengths.GetOrComputeDurationAsync(path);
            return d;
        }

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
            await Task.WhenAny(pending, Task.Delay(PendingStopWaitMs)).ConfigureAwait(false);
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
            LibVlcAudio.Retire(owner);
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
            _wedge = new VideoWedgeWatchdog();
            _userMuted = muted;   // the output heal replays the same clip: its mute button state stays
            (_path, _strict) = (path, strict);
            ResetCreditBadges();
            _sinceShow.Restart();
            _sinceReady.Reset();
            _sinceFrame.Reset();
            PlayedSkew = 0;
            FirstFrameMs = -1;
            _floatingOnScreen = false;
            _watchedMs = 0;
            _cutClock = CoreSettings.Current.VideoMaxDurationSeconds > 0 || Scheduler.RandomSegmentSeconds > 0 ? new VideoPlaybackClock() : null;
            _cutStartChosen = false;
            FillMs = FillCount = 0;
            _graceConsumed = false;   // WPF PlayVideo: one grace pause per clip, replays included
            SafetyDeadline.Reset();
            SafetyDeadline.Arm(Now, 0);   // WPF StartFallbackSafetyTimer: armed before the length is known
            _safetyLengthArmed = false;
            // WPF DecidePresentation: full screen or ONE floating window, on a random targeted screen.
            Floating = Floats(strict);
            _videoFadeSeconds = Floating ? Services.Safety.GentleVisuals.FadeSeconds : 0;
            _revealAudioHeld = false;
            // WPF LightsDownService.Attach: VideoStarted posts TryStart, after the windows exist.
            Dispatcher.UIThread.Post(() => LightsDownOverlay.Start(this));

            // The injected decoder omits native allocation (and windows, except a floating one); lifecycle methods stay shared.
            if (_playbackFactory != null)
            {
                _playingEngine = PlaybackEngineForTests?.Invoke();
                _playback = _playbackFactory();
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
                Dispatcher.UIThread.Post(Scheduler.End);
                return false;
            }
            // WPF StartVideoPlayback prologue: duck other apps (one ref, released in CloseAll), sleep the
            // bouncing text, and arm the attention checks.
            if (s.AudioDuckingEnabled && !_didDuck) { CoreAudio.Duck(s.DuckingLevel); _didDuck = true; }
            BouncingTextOverlay.PauseForVideo(true);
            if (browser) { StartBrowserClocks(path); return true; }
            if (RoutedPlaybackForTests is { } routedPlayback)
            {
                _playback = routedPlayback();
                return true;
            }

            // WPF VideoService.cs:3494: software decode unless the user opted into GPU decode.
            _playingEngine = vlc;
            _player = new MediaPlayer(vlc!) { EnableHardwareDecoding = s.VideoForceHardwareDecoding };
            _playback = new NativeMandatoryPlayback(_player);
            ApplyVolume(_player);
            var blur = s.VideoBlurredBackgroundEnabled;
            Media? sinkMedia = null;
            _sink = new VlcFrameSink(_player, () => sinkMedia, GuardPresentation<WriteableBitmap>(bmp =>
            {
                foreach (var x in _surfaces) x.Video.Source = bmp;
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
            }));
            var live = _player;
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
                    OnNaturalVideoEnd();
                });
            };
            _player.EncounteredError += (_, _) => Dispatcher.UIThread.Post(() => { if (_player == live) EndPrimary("player error"); });
            _media = new Media(vlc, path, VideoSelectionRules.IsRemoteMediaPath(path) ? FromType.FromLocation : FromType.FromPath);
            sinkMedia = _media;
            foreach (var option in ConditioningControlPanel.Services.Video.RemoteVideoOptions.For(path)) _media.AddOption(option);
            if (MandatoryVideoScheduler.SoftwareDecodeOption(s.VideoForceHardwareDecoding) is { } swDecode) _media.AddOption(swDecode);
            _player.Play(_media);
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
            if (_player is { } p) ApplyVolume(p);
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
                : new VideoButtons(() => ToggleInstanceMute(inst),   // WPF VideoService.Controls.cs:157-159: a lock refuses and hides the X
                    () => { if (!CloseAllowed) HideCloseButtons(); else CloseInstance(inst, "close button"); });
            var w = new Window
            {
                Title = "CCP Video",
                WindowDecorations = WindowDecorations.None,
                Topmost = true,
                ShowInTaskbar = false,
                CanResize = false,
                Background = Brushes.Black,
                // The WPF browser player credits Scrolller during playback (VideoService.Browser.cs:158).
                Content = new Panel { ClipToBounds = true, Children = { picture, layer, buttons.Row, CreditButton(inst?.Clip ?? _source, inst) } },
            };
            var floating = Floating || inst != null;
            // A floating window can be smaller than the 360x200 card: its card opens in its own window (WPF VideoService.cs:6440).
            if (!floating) ((Panel)w.Content).Children.Insert(2, grace);
            if (inst == null) CoverGentleEntrance((Panel)w.Content!);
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
                    ? () => _player?.IsPlaying == true && !_userMuted && PlayerVolume > 0 && HasFloatingSound(w)
                    : () => inst.Playback?.IsPlaying == true && !inst.UserMuted && !inst.Held && HasFloatingSound(w);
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
                    if (Chaos.ChaosRunHost.IsActive) MakeVideoNonActivating(w);
                };
            }
            void OnKey(KeyEventArgs e)
            {
                // WPF main 642a040e9e (#1594 #1595): a floating video leaves Escape alone unless it is the panic key.
                if (e.Key == Key.Escape && !VideoTakesEscape()) return;
                var s = CoreSettings.Current;
                var live = s.PanicKeyEnabled && PanicListenerLive();
                var panicKey = HotkeyNames.Canonical(s.PanicKey);   // "Enter" prints as "Return"
                if (MandatoryVideoScheduler.GraceKey(strict, e.Key.ToString(), s.PanicKeyEnabled, panicKey, live) is { } fromPanic
                    && TryGracePause(fromPanic))
                {
                    e.Handled = true;
                    return;
                }
                switch (MandatoryVideoScheduler.KeyAction(strict, e.Key.ToString(), e.KeyModifiers.HasFlag(KeyModifiers.Alt), s.PanicKeyEnabled, panicKey,
                    s.PanicKeyEnabled && PanicListenerLive()))
                {
                    case VideoKeyAction.Dismiss: e.Handled = true; Scheduler.End(); break;
                    case VideoKeyAction.ForceStop: e.Handled = true; Scheduler.ForceCleanup(); break;
                    case VideoKeyAction.Swallow: e.Handled = true; break;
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
                if (inst != null) CloseInstance(inst, "window closed");
                else if (!_closing) EndPrimary("window closed");
            };
            WireChaosTimerStacking(w);
            var reveal = floating ? new FloatingVideoReveal(w, inst == null ? HoldRevealAudio : held => { inst.Held = held; ApplyInstanceVolume(inst); }) : null;
            if (!floating)
            {
                w.Show();
                w.WindowState = WindowState.FullScreen;
                w.Activate();
            }
            return new Surface(w, fill, scrim, video, layer, grace, countdown, buttons, picture, reveal) { Screen = screen, PanicTunnel = PanicTunnel, OnKey = OnKey };
        }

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
                DispatcherTimer.RunOnce(Kick, TimeSpan.FromMilliseconds(60));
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
        internal bool CountsForDares => IsLiveForDares;
        /// <summary>WPF DareMeterHooks.AppLive video predicate: playing unpaused primary clip or any floating instance.</summary>
        internal bool IsLiveForDares => (Scheduler.IsPlaying && !_gracePaused && !PrimaryPaused && _playback?.IsPlaying == true) || _floaters.Count > 0;
