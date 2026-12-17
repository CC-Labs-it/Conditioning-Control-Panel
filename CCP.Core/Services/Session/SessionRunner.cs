using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using ConditioningControlPanel.Helpers;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Localization;
using Serilog;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// A session run for heads without WPF: a port (not a move) of WPF SessionEngine
    /// (ConditioningControlPanel/Services/Session/SessionEngine.cs) over the pure pieces in SessionRules,
    /// <see cref="SessionSettingsSnapshot"/>, <see cref="PhrasePoolCustody"/>, <see cref="CoreEngine"/> and
    /// <see cref="SessionLogService"/>. Drives flash, subliminal (+ whispers flag), bouncing text and lock cards.
    ///
    /// Also pause/resume (100 XP per pause), the flash ramp and the pink tint (ramp + ±3 min random start).
    ///
    /// Pop quiz follows WPF: the user-level AppSettings toggle, not the per-session PopQuiz* fields
    /// (dead in WPF too, BuiltInPrograms.cs:430).
    ///
    /// The session-scoped corner GIF too: admission, start/end minute, pause hide, stop handback and
    /// the #474 live edits; the head draws it through <see cref="CoreCornerGif.SessionShowHandler"/>.
    ///
    /// Mandatory videos and the session audio duck level follow WPF SessionEngine too.
    ///
    /// Bubble count follows WPF SessionEngine too (schedule, pause, resume).
    ///
    /// Friends, achievements and EMI Desk are not driven here: the head subscribes to the events below
    /// (EMI's session moments: CCP.Avalonia EmiSessionMoments, off <see cref="Beat"/>,
    /// <see cref="FeatureArrived"/>, <see cref="BubbleRampStep"/> and the start, pause, resume, phase and
    /// stop events). No settings are written for them.
    /// </summary>
    public sealed partial class SessionRunner
    {
        /// <summary>A named engine step outside Resume/Stop (pause:, tick:, start:); failures are counted once per name.</summary>
        private void Step(string name, Action action) => RunStep(name, action);

        private readonly DeferredStartQueue _deferred = new();
        private readonly Stopwatch _stopwatch = new();
        private Timer? _timer;
        private SessionSettingsSnapshot? _snapshot;
        private PhrasePoolCustody? _custody;
        private DateTime _startTime;
        private TimeSpan _lastElapsed;
        internal TimeSpan _pausedElapsed; // internal: tests step the paused clock (ProgramsSessionProgressTests)
        private readonly Random _random = new();

        public SessionLogService SessionLog { get; }
        public Session? CurrentSession { get; private set; }
        public bool IsRunning { get; private set; }
        public int CurrentPhaseIndex { get; private set; }
        public bool IsPaused { get; private set; }
        public int PauseCount { get; private set; }
        /// <summary>WPF OnSessionStarted's run counter (MainWindow.Presets.cs:1976).
        /// Distinguishes repeated runs of the same Session for PanicAftermath.</summary>
        public int RunNumber { get; private set; }
        public int XPPenalty => PauseCount * SessionXp.PausePenalty;

        /// <summary>SessionEngine._randomizedPinkStartMinute: the preset's start ±3 min (RandomizeStartTimes).</summary>
        public double PinkStartMinute { get; private set; }

        /// <summary>The ramped pink tint in percent once it has started, else null. WPF drives the overlay
        /// with it directly (SetSustainedOverlayOpacity) and never writes PinkFilterOpacity (#471).</summary>
        public double? PinkOpacity { get; private set; }

        /// <summary>The exe's Spirals folder the delayed-start guard reads (WPF SessionEngine.cs:827); tests repoint it.</summary>
        internal static string SpiralsFolder { get; set; } = Path.Combine(AppContext.BaseDirectory, "Spirals");

        /// <summary>SessionEngine._randomizedSpiralStartMinute: the preset's start ±3 min.</summary>
        public double SpiralStartMinute { get; private set; }

        /// <summary>The ramped spiral opacity in percent while a RAMPING session drives it, else null.
        /// WPF drives the overlay with it (SetSustainedOverlayOpacity("spiral")) and never writes
        /// SpiralOpacity; a constant session writes it once instead (#897, SessionEngine.cs:731-844).</summary>
        public double? SpiralOpacity { get; private set; }

        /// <summary>The session corner GIF is on screen (WPF _cornerGifWindow != null).</summary>
        public bool CornerGifShown { get; private set; }

        /// <summary>WPF _cornerHandbackOwed: we took the corner, so the first terminal close
        /// re-queues the standalone slots. A hide-only close (pause, live edit) keeps the debt.</summary>
        private bool _cornerHandbackOwed;
        /// <summary>WPF SessionEngine._brainDrainActive: the session's Brain Drain block is live.</summary>
        private bool _brainDrainActive;

        /// <summary>Where the crash journal goes (<see cref="SessionSettingsJournal"/>); the head seeds
        /// CorePaths.UserData. Null (tests, renders) writes none.</summary>
        public string? JournalDir { get; set; }

        /// <summary>Runs right before the settings snapshot: the head hands back the values a running
        /// Takeover pulse borrowed (WPF AutonomyService.SettleSettingPulses).</summary>
        public Action? SettleBeforeSnapshot { get; set; }

        /// <summary>The head's per-day feature log (WPF FeatureDayLogService.Note via SeasonRecapService.TrackFeature).</summary>
        public Action<string>? NoteFeatureDayEvent { get; set; }

        /// <summary>After every live tick: WPF's ProgressUpdated, for the head's clock labels.</summary>
        public event Action? Ticked;

        /// <summary>A session ended; the bool is completed. Raised after the runner is idle again.</summary>
        public event Action<Session, bool>? Stopped;

        /// <summary>WPF SessionEngine.cs:428-431: an incomplete stop not suppressed by the caller, raised just before Stopped.</summary>
        public event Action? Abandoned;
        /// <summary>WPF SessionEngine.cs:190-192: achievement inputs captured at start, before the session's overrides.</summary>
        public bool StartStrictLock { get; private set; }
        public bool StartPanicKey { get; private set; }
        /// <summary>The finished run's elapsed time, valid inside Stopped (WPF finalElapsedTime).</summary>
        public TimeSpan StoppedElapsed { get; private set; }

        /// <summary>WPF SessionEngine.SessionStarted, PhaseChanged (index), ProgressUpdated (timer ticks only),
        /// SessionPaused (pause count) and SessionResumed (time paused): the head's companion barks.</summary>
        public event Action? Started;
        public event Action<int>? PhaseChanged;
        public event Action? Progressed;
        public event Action<int>? Paused;
        public event Action<TimeSpan>? Resumed;
        private DateTime _pauseStartTime;

        /// <summary>WPF MainTimer_Tick's per-second point after ProgressUpdated and before the phase check
        /// (SessionEngine.cs:683-706): the live elapsed time of this tick.</summary>
        public event Action<TimeSpan>? Beat;
        /// <summary>WPF CheckDelayedFeatures' FireDue callback (SessionEngine.cs:883-896): a deferred feature
        /// started, with its human name ("lock cards") and its start minute.</summary>
        public event Action<string, int>? FeatureArrived;
        /// <summary>WPF UpdateRampingValues' bubble frequency ramp (SessionEngine.cs:834-856): the whole
        /// five-minute steps since the bubbles' start minute, raised every tick the ramp runs.</summary>
        public event Action<int>? BubbleRampStep;
        /// <summary>The finished run's XP award (WPF finalXP, SessionXp.Compute), valid inside Stopped; 0 when not completed.</summary>
        public int StoppedXpAward { get; private set; }

        /// <summary>Seeds IsSessionRunning: one runner per head. The pool delegates are the head's
        /// (PhrasePoolCustody.Seed at startup, CCP.Avalonia/Program.cs).</summary>
        public SessionRunner(SessionLogService sessionLog)
        {
            SessionLog = sessionLog;
            CoreSession.IsSessionRunningProvider = () => IsRunning && CurrentSession != null;
            CoreSession.IsSessionPausedProvider = () => IsPaused;
        }

        /// <summary>SessionEngine.RemainingTime.</summary>
        public TimeSpan Remaining => CurrentSession is { } cs && IsRunning
            ? TimeSpan.FromMinutes(cs.DurationMinutes) - Elapsed : TimeSpan.Zero;

        /// <summary>SessionEngine.ElapsedTime: frozen while paused.</summary>
        public TimeSpan Elapsed => !IsRunning ? TimeSpan.Zero
            : IsPaused ? _pausedElapsed
            : SessionClock.Elapsed(_pausedElapsed, _startTime, DateTime.Now, _stopwatch.Elapsed);

        /// <summary>WPF StartSessionAsync (SessionEngine.cs:159-323), after the caller's engine start
        /// (MainWindow.Presets.cs:1619), which this does itself.</summary>
        public void Start(Session session)
        {
            if (IsRunning) throw new InvalidOperationException("A session is already running. Stop it first.");
            if ((_snapshot != null || _custody != null) && !RestoreSettings())
                throw new InvalidOperationException(Loc.Get("session_settings_recovery_failed"));
            // Row B218 (part 10): after the two guards above, so a second start never stops the running session. A start
            // that throws half way is stopped (no completion, no abandon) and its values restored, then the throw goes on.
            try { StartCore(session); }
            catch (Exception ex)
            {
                Log.Warning(ex, "Session start failed half way: stopping it and restoring the settings");
                try { Stop(completed: false, suppressAbandonTracking: true); }
                catch (Exception stopEx) { Log.Warning(stopEx, "Session start failed: the stop after it failed too"); }
                throw;
            }
        }

        private void StartCore(Session session)
        {
            _stepFailures.Clear();
            if (!CoreEngine.IsRunning)
            {
                CoreEngine.Start();
                // WPF starts the engine first: saved standalone slots claim the corner before the session.
                CoreCornerGif.Refresh();
            }
            // SessionEngine.cs:207-230: the session owns Mind Wipe, including its delayed start.
            CoreMindWipe.Stop();
            // WPF SessionEngine.cs:1492-1496: inherited Brain Drain stops; the session timeline owns it below.
            CoreEngine.StopBrainDrain?.Invoke();

            var s = CoreSettings.Current;
            CurrentSession = session;
            IsRunning = true;
            // WPF SessionEngine.cs:158: the hang report names the session that was live when the UI thread died.
            Diagnostics.CoreHangContext.Enter("session:" + (session.Name ?? "?"));
            RunNumber++;
            CurrentPhaseIndex = 0;
            IsPaused = false;
            PauseCount = 0;
            PinkOpacity = SpiralOpacity = null;
            _pausedElapsed = _lastElapsed = TimeSpan.Zero;
            PinkStartMinute = RandomizedStart(session.Settings.PinkFilterEnabled, session.Settings.PinkFilterStartMinute, _random);
            SpiralStartMinute = RandomizedStart(session.Settings.SpiralEnabled, session.Settings.SpiralStartMinute, _random);
            _startTime = DateTime.Now;
            _stopwatch.Restart();

            // Ledger persisted before any override, so a crash mid-session keeps it (as WPF) without
            // leaking session values to disk. Immediate: a debounced save would serialise the overrides.
            try { s.RecordSessionStart(s.ActiveModId); } catch { }
            // WPF SessionEngine.cs:296-318: this season's session and the features it runs, once per start.
            try { SeasonFeatureTracking.RecordSessionStart(s, session.Settings, NoteFeatureDayEvent, DateTime.UtcNow); }
            catch (Exception ex) { Log.Warning(ex, "SeasonRecap: failed to record session feature use"); }
            CoreSettings.SaveImmediate();

            // Main 8fe2a80a0: a Takeover pulse from the last 30 s hands its boosted values back first,
            // or the snapshot keeps them and the restore makes them the user's for good.
            try { SettleBeforeSnapshot?.Invoke(); }
            catch (Exception ex) { Log.Debug(ex, "[Session] Takeover pulse settle failed"); }
            // A field a remote controller holds is snapshotted as the wearer's own (review HB4); the crash journal
            // below is built from the same snapshot, so it carries the same values.
            _snapshot = SessionSettingsSnapshot.Capture(s, Remote.RemoteWearer.OwnValue);
            StartStrictLock = s.StrictLockEnabled;
            StartPanicKey = s.PanicKeyEnabled;
            _custody = PhrasePoolCustody.Begin(s, session.Settings, CoreMods.ActiveModId, session);
            // Main 8a89eaeb0: on disk too, so a crash or kill mid-session cannot leave the session's
            // values in settings.json for good (healed at the next launch).
            if (JournalDir is { } journalDir)
            {
                try
                {
                    var pools = _custody.UserPoolsWhileOverriding();
                    SessionSettingsJournal.Write(journalDir, SessionSettingsJournal.Build(
                        _snapshot.Saved, s.ActiveModId, pools?.Subliminal, pools?.BouncingText, pools?.LockCard));
                }
                catch (Exception ex) { Log.Warning(ex, "[Session] Settings journal not written"); }
            }
            Apply(session.Settings, s);
            ApplyBubbles(session, s);

            // WPF SessionEngine.cs:213-228: escalating Mind Wipe now or at its minute.
            var mw = session.Settings;
            if (mw.MindWipeEnabled)
                StartAt("mind wipe", mw.MindWipeStartMinute,
                    () => CoreMindWipe.StartSession(mw.MindWipeBaseMultiplier, mw.MindWipeVolume / 100.0), () => { });

            // SessionEngine.cs:198: raised at start whenever admitted (WPF does not read the start
            // minute here either; the Tick re-raise below is the delayed-start path).
            if (CanRaiseCornerGif(session.Settings)) ShowCornerGif(session.Settings);

            _timer = new Timer(_ => CoreDispatch.Post(() => Tick(Elapsed)), null, 1000, 1000);
            SessionLog.BeginSession(session);
            // WPF SessionEngine.cs:246 then :310 (first phase announced).
            Step("start:started", () => Started?.Invoke());
            if (session.Phases.Count > 0) Step("start:phase", () => PhaseChanged?.Invoke(0));
            CoreDiscord.Service?.SetSessionActivity(session.Name); // WPF SessionEngine:260, after feature starts
            Log.Information("Session started: {Name}", session.Name);
        }

        /// <summary>Progress from the last engine tick, matching WPF ProgressUpdated.</summary>
        public double ProgressPercent => CurrentSession is { DurationMinutes: > 0 } session
            ? Math.Clamp(_lastElapsed.TotalMinutes / session.DurationMinutes * 100, 0, 100) : 0;

        private double RemainingMinutes =>
            Math.Max(0, (CurrentSession?.DurationMinutes ?? 0) - _lastElapsed.TotalMinutes);

        /// <summary>WPF ApplySessionSettings (SessionEngine.cs:1337-1617), driven features only. No end
        /// minute: WPF honours one only for corner GIF and brain drain.</summary>
        private void Apply(SessionSettings ss, AppSettings s)
        {
            _deferred.Clear();

            s.FlashEnabled = ss.FlashEnabled;
            if (ss.FlashEnabled)
            {
                s.FlashFrequency = ss.FlashPerHour;
                s.FlashOpacity = ss.FlashOpacity;
                s.SimultaneousImages = ss.FlashImages;
                s.FlashClickable = ss.FlashClickable;
                s.CorruptionMode = ss.FlashHydra;
                s.FlashAudioEnabled = ss.FlashAudioEnabled;
                StartAt("flash", ss.FlashStartMinute, CoreFlash.Start, CoreFlash.Stop);
            }
            else CoreFlash.Stop();

            // Pools were overridden by PhrasePoolCustody.Begin.
            s.SubliminalEnabled = ss.SubliminalEnabled;
            if (ss.SubliminalEnabled)
            {
                s.SubliminalFrequency = ss.SubliminalPerMin;
                s.SubliminalOpacity = ss.SubliminalOpacity;
                s.SubliminalDuration = ss.SubliminalFrames;
                StartAt("subliminal", ss.SubliminalStartMinute, CoreSubliminal.Start, CoreSubliminal.Stop);
            }
            else CoreSubliminal.Stop();

            // Whispers are flag-driven: a delayed start holds the flag off until its minute.
            s.SubAudioEnabled = ss.AudioWhispersEnabled && ss.AudioWhispersStartMinute == 0;
            if (ss.AudioWhispersEnabled)
            {
                s.SubAudioVolume = ss.WhisperVolume;
                if (ss.AudioWhispersStartMinute > 0)
                    _deferred.Defer("audio whispers", ss.AudioWhispersStartMinute, () => CoreSettings.Current.SubAudioEnabled = true);
            }

            // WPF Services/Session/SessionEngine.cs:1400-1403.
            if (ss.AudioDuckLevel > 0)
            {
                s.AudioDuckingEnabled = true;
                s.DuckingLevel = ss.AudioDuckLevel;
            }

            s.BouncingTextEnabled = ss.BouncingTextEnabled;
            CoreBouncingText.Stop();   // WPF stops first to reset state, enabled or not
            if (ss.BouncingTextEnabled)
            {
                s.BouncingTextSpeed = ss.BouncingTextSpeed;
                s.BouncingTextSize = ss.BouncingTextSize;
                s.BouncingTextOpacity = ss.BouncingTextOpacity;
                StartAt("bouncing text", ss.BouncingTextStartMinute, CoreBouncingText.Start, () => { });
            }

            s.LockCardEnabled = ss.LockCardEnabled;
            if (ss.LockCardEnabled)
            {
                if (ss.LockCardFrequency.HasValue) s.LockCardFrequency = ss.LockCardFrequency.Value;
                // #736: the window is read when the start actually fires.
                StartAt("lock cards", ss.LockCardStartMinute,
                    () => LockCardScheduler.Instance.Start(RemainingMinutes), LockCardScheduler.Instance.Stop);
            }
            else LockCardScheduler.Instance.Stop();

            // WPF SessionEngine.cs:1602-1614: the session owns both halves, even when its block is off.
            // WPF's second Stop for an off block is the inherited stop Start already ran (SessionEngine.cs:1495).
            _brainDrainActive = ss.BrainDrainEnabled && ss.BrainDrainStartMinute == 0;
            s.BrainDrainEnabled = _brainDrainActive;
            if (_brainDrainActive)
            {
                s.BrainDrainIntensity = ss.BrainDrainStartIntensity;
                CoreEngine.StartBrainDrain?.Invoke();
            }

            // WPF Services/Session/SessionEngine.cs:1528-1547.
            s.MandatoryVideosEnabled = ss.MandatoryVideosEnabled;
            if (ss.MandatoryVideosEnabled)
            {
                if (ss.VideosPerHour.HasValue) s.VideosPerHour = ss.VideosPerHour.Value;
                StartAt("mandatory videos", ss.MandatoryVideosStartMinute,
                    () => CoreEngine.Video?.Start(), () => CoreEngine.Video?.Stop());
            }
            else CoreEngine.Video?.Stop();

            // WPF Services/Session/SessionEngine.cs:1605-1625.
            s.BubbleCountEnabled = ss.BubbleCountEnabled;
            if (ss.BubbleCountEnabled)
            {
                if (ss.BubbleCountFrequency.HasValue) s.BubbleCountFrequency = ss.BubbleCountFrequency.Value;
                StartAt("bubble count", ss.BubbleCountStartMinute,
                    () => CoreEngine.BubbleCount?.Start(), () => CoreEngine.BubbleCount?.Stop());
            }
            else CoreEngine.BubbleCount?.Stop();

            // SessionEngine.cs:1627: pop quiz is a user-level toggle (AppSettings), not per-session.
            if (s.PopQuizEnabled) CoreEngine.PopQuiz?.Start();
            else CoreEngine.PopQuiz?.Stop();

            // SessionEngine.cs:1479: a delayed tint stays off until its randomised minute (Tick).
            s.PinkFilterEnabled = ss.PinkFilterEnabled && ss.PinkFilterStartMinute == 0;
            if (s.PinkFilterEnabled) s.PinkFilterOpacity = ss.PinkFilterStartOpacity;

            // SessionEngine.cs:1384: a delayed spiral stays off until its randomised minute (Tick).
            s.SpiralEnabled = ss.SpiralEnabled && ss.SpiralStartMinute == 0;
            if (s.SpiralEnabled) s.SpiralOpacity = ss.SpiralOpacity;
        }

        /// <summary>SessionEngine.RandomizeStartTimes (SessionEngine.cs:966): a delayed start moves by up to 3 min either way.
        /// </summary>
        internal static double RandomizedStart(bool enabled, int minute, Random random) =>
            enabled && minute > 0 ? Math.Max(0, minute + random.NextDouble() * 6 - 3) : minute;

        /// <summary>SessionEngine.PauseSession (SessionEngine.cs:499): freeze the clock, count the pause,
        /// stop the driven services. The lock-card scheduler only - an open card stays (#875).
        /// The head hides the pink tint (WPF App.Overlay.Stop()).</summary>
        public void Pause()
        {
            if (!IsRunning || IsPaused || CurrentSession == null) return;
            _pausedElapsed = Elapsed;
            IsPaused = true;
            PauseCount++;
            _stopwatch.Stop();
            _timer?.Change(Timeout.Infinite, Timeout.Infinite);
            CoreFlash.Stop();
            CoreSubliminal.Stop();
            LockCardScheduler.Instance.Stop();
            CoreEngine.PopQuiz?.Stop();   // SessionEngine.cs:527, closes an open quiz
            CoreBouncingText.Stop();
            CoreBubbles.Stop(); // WPF SessionEngine.cs:521
            CoreMindWipe.Stop();   // WPF SessionEngine.cs:528
            RemoteCommands.StopOverlays();   // WPF SessionEngine.cs:530: pause stops all overlays
            CoreEngine.Video?.Stop();   // WPF SessionEngine.cs:531
            CoreEngine.BubbleCount?.Stop();   // WPF SessionEngine.cs:526
            CoreAudio.StopSound();   // WPF SessionEngine.cs:532, companion Audio action too
            CloseCornerGif(handBack: false);   // SessionEngine.cs:531: hide only, the claim survives
            CoreEngine.StopBrainDrain?.Invoke();   // WPF SessionEngine.cs:529
            Step("pause:clocks", () => Ticked?.Invoke());
            _pauseStartTime = DateTime.Now;   // WPF SessionEngine.cs:510
            Step("pause:paused", () => Paused?.Invoke(PauseCount));   // WPF :512
            Log.Information("Session paused (pause #{Count}, -100 XP penalty)", PauseCount);
        }

        /// <summary>SessionEngine.ResumeSession (SessionEngine.cs:554): restart only what has reached its
        /// start minute; a still-deferred start fires from Tick as before. Bubbles use the session
        /// switch even before a delayed start or between bursts (SessionEngine.cs:570).</summary>
        public void Resume()
        {
            if (!IsRunning || !IsPaused || CurrentSession is not { } session) return;
            IsPaused = false;
            RemoteCommands.ReleaseOverlayStop(); // WPF local Resume restarts the overlay service after panic
            _startTime = DateTime.Now;
            _stopwatch.Start();
            _timer?.Change(1000, 1000);
            var ss = session.Settings;
            void Step(string name, Action step) => RunStep("resume:" + name, step);
            if (ss.FlashEnabled && !_deferred.IsPending("flash")) Step("flash", CoreFlash.Start);
            if (ss.SubliminalEnabled && !_deferred.IsPending("subliminal")) Step("subliminal", CoreSubliminal.Start);
            if (ss.LockCardEnabled && !_deferred.IsPending("lock cards")) Step("lock-cards", () => LockCardScheduler.Instance.Start(Remaining.TotalMinutes));
            if (ss.BouncingTextEnabled && !_deferred.IsPending("bouncing text")) Step("bouncing-text", CoreBouncingText.Start);
            // WPF SessionEngine.cs:575 resumes with plain Start, not StartSession.
            if (ss.MindWipeEnabled && !_deferred.IsPending("mind wipe"))
                Step("mind-wipe", () => CoreMindWipe.Start(ss.MindWipeBaseMultiplier, ss.MindWipeVolume / 100.0));
            if (CoreSettings.Current.PopQuizEnabled) Step("pop-quiz", () => CoreEngine.PopQuiz?.Start());   // SessionEngine.cs:574
            if (ss.BrainDrainEnabled && _brainDrainActive) Step("brain-drain", () => CoreEngine.StartBrainDrain?.Invoke());   // WPF :600
            if (ss.BubblesEnabled) Step("bubbles", CoreBubbles.Start); // WPF SessionEngine.cs:570
            if (ss.MandatoryVideosEnabled && !_deferred.IsPending("mandatory videos")) Step("mandatory-videos", () => CoreEngine.Video?.Start());   // WPF :580
            if (ss.BubbleCountEnabled && !_deferred.IsPending("bubble count")) Step("bubble-count", () => CoreEngine.BubbleCount?.Start());   // WPF :573
            // SessionEngine.cs:575: the pause closed it; admission is asked afresh.
            var minutes = Elapsed.TotalMinutes;
            if (!CornerGifShown && CanRaiseCornerGif(ss) && minutes >= ss.CornerGifStartMinute
                && (ss.CornerGifEndMinute <= 0 || minutes < ss.CornerGifEndMinute))
                Step("corner-gif", () => ShowCornerGif(ss));
            Step("clocks", () => Ticked?.Invoke());
            Log.Information("Session resumed");
            var pausedFor = DateTime.Now - _pauseStartTime;   // WPF SessionEngine.cs:602-604
            Step("resumed", () => Resumed?.Invoke(pausedFor < TimeSpan.Zero ? TimeSpan.Zero : pausedFor));
        }

        // WPF MainWindow.StartStop.cs:134-141 and SessionEngine.cs:651-682: a user START brought
        // global features back. Resume the parked run, hold back pending starts, re-arm the
        // lock-card window, and replace global Mind Wipe with the session's own.
        public void ResumeAfterEngineStart()
        {
            if (!SessionClockSafety.StartResumesParkedSession(CoreEngine.IsRunning, IsRunning, IsPaused)) return;
            Step("resume:features", Resume);
            if (!CoreEngine.IsRunning || !IsRunning || IsPaused || CurrentSession is not { } session) return;
            bool StillActive() => CoreEngine.IsRunning && IsRunning && !IsPaused && ReferenceEquals(CurrentSession, session);
            var ss = session.Settings;
            foreach (var name in _deferred.PendingNames.Distinct().ToList())
            {
                Action? stop = name switch
                {
                    "flash" => CoreFlash.Stop,
                    "subliminal" => CoreSubliminal.Stop,
                    "bouncing text" => CoreBouncingText.Stop,
                    "mandatory videos" => () => CoreEngine.Video?.Stop(),
                    "lock cards" => LockCardScheduler.Instance.Stop,
                    "bubble count" => () => CoreEngine.BubbleCount?.Stop(),
                    _ => null, // mind wipe below; audio whispers is a settings flag the engine never starts
                };
                if (stop != null) Step("resume:hold-" + name, stop);
            }
            if (!StillActive()) return;
            if (ss.LockCardEnabled && !_deferred.IsPending("lock cards"))
                Step("resume:lock-cards", () =>
                {
                    LockCardScheduler.Instance.Stop();
                    if (StillActive()) LockCardScheduler.Instance.Start(Remaining.TotalMinutes);
                });
            if (!StillActive()) return;
            Step("resume:mind-wipe-stop", CoreMindWipe.Stop);
            if (StillActive() && ss.MindWipeEnabled && !_deferred.IsPending("mind wipe"))
                Step("resume:mind-wipe", () =>
                    CoreMindWipe.StartSession(ss.MindWipeBaseMultiplier, ss.MindWipeVolume / 100.0));
        }

        private void StartAt(string name, int minute, Action start, Action stop)
        {
            if (minute == 0) { start(); return; }
            stop();   // the engine may already have it running
            _deferred.Defer(name, minute, start);
        }

        /// <summary>WPF MainTimer_Tick (SessionEngine.cs:609-662): complete, phase, deferred starts.
        /// The timer posts it with the real clock; tests call it with any elapsed.</summary>
        internal void Tick(TimeSpan elapsed, DateTime? wallTime = null)
        {
            var session = CurrentSession;
            if (!IsRunning || IsPaused || session == null) return;
            _lastElapsed = elapsed;
            var minutes = elapsed.TotalMinutes;
            if (minutes >= session.DurationMinutes) { Stop(true, elapsed, false); return; }

            Step("tick:beat", () => Beat?.Invoke(elapsed));
            Step("tick:phase", () =>
            {
                var phase = SessionTimeline.PhaseIndexAt(session.Phases, minutes);
                if (phase != CurrentPhaseIndex)
                {
                    CurrentPhaseIndex = phase;
                    Log.Information("Phase changed: {Phase}", session.Phases[phase].Name);
                    PhaseChanged?.Invoke(phase);   // WPF SessionEngine.cs:730
                }
            });
            Step("tick:ramp", () => UpdateRamps(session, minutes));
            Step("tick:delayed-features", () => _deferred.FireDue(minutes, (name, startMinute) =>
            {
                try { FeatureArrived?.Invoke(name, startMinute); }
                catch (Exception ex) { Log.Debug(ex, "SessionRunner.FeatureArrived handler failed"); }
            }));

            Step("tick:overlays", () =>
            {
                // Pink delayed start at its randomised minute (SessionEngine.cs:849); the head shows it.
                var s = CoreSettings.Current;
                if (session.Settings.PinkFilterEnabled && !s.PinkFilterEnabled && minutes >= PinkStartMinute)
                {
                    s.PinkFilterEnabled = true;
                    Log.Information("Pink filter activated at {Minutes:F1} minutes (target was {Target:F1})", minutes, PinkStartMinute);
                }
                // Spiral delayed start (SessionEngine.cs:823-851). A non-ramping session never drives the
                // overlay, so its opacity lands in settings here the way an immediate start does.
                if (session.Settings.SpiralEnabled && !s.SpiralEnabled)
                {
                    // WPF SessionEngine.cs:826-838: a custom file or a gif in the exe's Spirals folder, which
                    // every head ships (spiral.gif) - so on a default install this guard passes.
                    var folder = SpiralsFolder;
                    if (!File.Exists(s.SpiralPath) && !(Directory.Exists(folder) && Directory.GetFiles(folder, "*.gif").Length > 0))
                    {
                        session.Settings.SpiralEnabled = false;
                        Log.Warning("Spiral enabled in session but no spiral files found - skipping");
                    }
                    else if (minutes >= SpiralStartMinute)
                    {
                        if (session.Settings.SpiralOpacity == session.Settings.SpiralOpacityEnd) s.SpiralOpacity = session.Settings.SpiralOpacity;
                        s.SpiralEnabled = true;
                        Log.Information("Spiral activated at {Minutes:F1} minutes (target was {Target:F1})", minutes, SpiralStartMinute);
                    }
                }
            });
            Step("tick:bubbles", () => TickBubbles(session.Settings, minutes, wallTime ?? DateTime.Now));
            Step("tick:brain-drain", () => TickBrainDrain(session.Settings, minutes));
            Step("tick:corner-gif", () => TickCornerGif(session.Settings, minutes));
            Step("tick:progress", () => Ticked?.Invoke());
            Step("tick:progressed", () => Progressed?.Invoke());
        }

        /// <summary>SessionEngine.UpdateRampingValues (SessionEngine.cs:699), flash trio + pink.</summary>
        private void UpdateRamps(Session session, double minutes)
        {
            var ss = session.Settings;
            double total = session.DurationMinutes;
            var curve = ss.RampCurve ?? CoreSettings.Current.RampCurve;
            var progress = RampCurves.ApplyCurve(minutes / total, curve);

            // Parked as a session overlay, never written to the persisted fields (see SetSessionFlashRamp).
            int? opacity = null, frequency = null, scale = null;
            if (ss.FlashEnabled && ss.FlashOpacity != ss.FlashOpacityEnd)
                opacity = (int)Lerp(ss.FlashOpacity, ss.FlashOpacityEnd, progress);
            if (ss.FlashEnabled && ss.FlashPerHour != ss.FlashPerHourEnd)
                frequency = (int)Lerp(ss.FlashPerHour, ss.FlashPerHourEnd, progress);
            if (ss.FlashEnabled && ss.FlashScale != 100) scale = ss.FlashScale;
            CoreSettings.Current.SetSessionFlashRamp(opacity, frequency, scale);

            // WPF SessionEngine.cs:834-856: the bubble ramp's whole steps, at WPF's point in the tick (the
            // frequency itself is set in TickBubbles).
            if (ss.BubblesEnabled && !ss.BubblesIntermittent && ss.BubblesStartMinute > 0 && minutes >= ss.BubblesStartMinute)
                BubbleRampStep?.Invoke((int)((minutes - ss.BubblesStartMinute) / 5));

            if (ss.PinkFilterEnabled && minutes >= PinkStartMinute)
            {
                var pink = RampCurves.ApplyCurve((minutes - PinkStartMinute) / (total - PinkStartMinute), curve);
                PinkOpacity = Lerp(ss.PinkFilterStartOpacity, ss.PinkFilterEndOpacity, pink);
            }

            // WPF SessionEngine.cs:874-886: ramp the running player, not the saved preference.
            if (ss.BrainDrainEnabled && _brainDrainActive && ss.BrainDrainStartIntensity != ss.BrainDrainEndIntensity
                && minutes >= ss.BrainDrainStartMinute)
            {
                var duration = Math.Max(0.01, total - ss.BrainDrainStartMinute);
                var brain = RampCurves.ApplyCurve(Math.Clamp((minutes - ss.BrainDrainStartMinute) / duration, 0, 1), curve);
                CoreEngine.SetBrainDrainIntensity?.Invoke(Lerp(ss.BrainDrainStartIntensity, ss.BrainDrainEndIntensity, brain));
            }

            // SessionEngine.cs:731: only when the session actually ramps, so a constant one leaves the
            // user's slider live (#897).
            if (ss.SpiralEnabled && ss.SpiralOpacity != ss.SpiralOpacityEnd && minutes >= SpiralStartMinute)
            {
                var spiral = RampCurves.ApplyCurve((minutes - SpiralStartMinute) / (total - SpiralStartMinute), curve);
                SpiralOpacity = Lerp(ss.SpiralOpacity, ss.SpiralOpacityEnd, spiral);
            }
        }

        // ---- the session corner GIF (WPF SessionEngine.cs:862-896, 1731-1797, 2126-2320) ----

        /// <summary>WPF CanRaiseCornerGif over Core <see cref="CornerGifPlanner.AllowSessionCornerGif"/>.
        /// The user's spiral master is the pre-session snapshot, as WPF UserSpiralAllowed
        /// (SessionEngine.cs:1786): Apply overrides SpiralEnabled with the session's own value.</summary>
        private bool CanRaiseCornerGif(SessionSettings ss)
        {
            var s = CoreSettings.Current;
            return CornerGifPlanner.AllowSessionCornerGif(ss.CornerGifEnabled, s.SessionCornerGifAllowed,
                CoreCornerGif.StandaloneActive, CornerGifPlanner.SessionCornerArtIsSpiral(ss.CornerGifPath),
                _snapshot?.SpiralEnabled ?? s.SpiralEnabled, CoreCornerGif.SpiralOverlayActive);
        }

        /// <summary>WPF SessionEngine.cs:1014-1037: the Brain Drain block's delayed start, then its end,
        /// both in one tick when the clock jumps past them.</summary>
        private void TickBrainDrain(SessionSettings ss, double minutes)
        {
            var s = CoreSettings.Current;
            if (ss.BrainDrainEnabled && !_brainDrainActive && ss.BrainDrainStartMinute > 0
                && minutes >= ss.BrainDrainStartMinute)
            {
                _brainDrainActive = true;
                s.BrainDrainEnabled = true;
                s.BrainDrainIntensity = ss.BrainDrainStartIntensity;
                CoreEngine.StartBrainDrain?.Invoke();
                Log.Information("Brain Drain activated at {Minutes:F1} minutes (target was {Target})", minutes, ss.BrainDrainStartMinute);
            }
            if (_brainDrainActive && ss.BrainDrainEndMinute > 0 && minutes >= ss.BrainDrainEndMinute)
            {
                _brainDrainActive = false;
                s.BrainDrainEnabled = false;
                CoreEngine.StopBrainDrain?.Invoke();
                Log.Information("Brain Drain ended at {Minutes:F1} minutes (target was {Target})", minutes, ss.BrainDrainEndMinute);
            }
        }

        /// <summary>The per-second admission recheck, delayed start and delayed end.</summary>
        private void TickCornerGif(SessionSettings ss, double minutes)
        {
            if (CornerGifShown && !CanRaiseCornerGif(ss))
            {
                CloseCornerGif(handBack: true);
                Log.Information("Corner GIF hidden mid-session (user master, a standalone corner overlay, or the fullscreen spiral now owns the corner)");
            }
            // ponytail: the end-minute guard is ours. WPF re-raises a delayed start after its end
            // minute closed it, so it flickers open and shut every tick from then on.
            if (!CornerGifShown && ss.CornerGifStartMinute > 0 && minutes >= ss.CornerGifStartMinute
                && (ss.CornerGifEndMinute <= 0 || minutes < ss.CornerGifEndMinute) && CanRaiseCornerGif(ss))
            {
                ShowCornerGif(ss);
                Log.Information("Corner GIF activated at {Minutes:F1} minutes (target was {Target})", minutes, ss.CornerGifStartMinute);
            }
            if (ss.CornerGifEnabled && CornerGifShown && ss.CornerGifEndMinute > 0 && minutes >= ss.CornerGifEndMinute)
            {
                CloseCornerGif(handBack: true);
                Log.Information("Corner GIF deactivated at {Minutes:F1} minutes (target was {Target})", minutes, ss.CornerGifEndMinute);
            }
        }

        private void ShowCornerGif(SessionSettings ss)
        {
            if (!CanRaiseCornerGif(ss) || CoreCornerGif.SessionShowHandler is not { } show) return;
            show(new CornerGifOverlaySetting
            {
                Enabled = true,
                GifPath = ss.CornerGifPath,
                Position = ss.CornerGifPosition,
                Size = ss.CornerGifSize > 0 ? ss.CornerGifSize : CornerGifPlanner.DefaultSize,
                Opacity = ss.CornerGifOpacity,
            });
            CornerGifShown = true;
            _cornerHandbackOwed = true;
        }

        private void CloseCornerGif(bool handBack, string? stepName = null)
        {
            bool giveBack = handBack && _cornerHandbackOwed;
            if (handBack) _cornerHandbackOwed = false;
            if (!CornerGifShown && !giveBack) return;
            CornerGifShown = false;
            try { CoreCornerGif.SessionCloseHandler?.Invoke(giveBack); }
            catch (Exception ex)
            {
                if (stepName != null) ReportStepFailure(stepName, ex);
                else Log.Warning(ex, "Corner GIF close failed");
            }
        }

        private bool _refreshingCornerGifPolicy;

        /// <summary>WPF RefreshCornerGifPolicy (SessionEngine.cs:1759): admission re-asked now, for
        /// the Spiral card's session switch, a standalone slot change and the fullscreen spiral
        /// leaving. Takes it down when refused; brings a minute-0 one back when allowed again.</summary>
        public void RefreshCornerGifPolicy()
        {
            if (_refreshingCornerGifPolicy || CurrentSession is not { } session) return;
            _refreshingCornerGifPolicy = true;   // the handback re-enters through the head's refresh
            try
            {
                var ss = session.Settings;
                if (CornerGifShown && !CanRaiseCornerGif(ss)) { CloseCornerGif(handBack: true); return; }
                if (!CornerGifShown && IsRunning && !IsPaused && CanRaiseCornerGif(ss) && ss.CornerGifStartMinute == 0
                    && (ss.CornerGifEndMinute <= 0 || Elapsed.TotalMinutes < ss.CornerGifEndMinute))
                    ShowCornerGif(ss);
            }
            finally { _refreshingCornerGifPolicy = false; }
        }

        /// <summary>WPF UpdateCornerGifPath/Size (#474): the session's own
        /// settings take the edit, and a shown overlay is re-shown with it (hide-only close).</summary>
        public void UpdateCornerGif(Action<SessionSettings> edit)
        {
            if (CurrentSession is not { } session) return;
            edit(session.Settings);
            if (!CornerGifShown) return;
            CloseCornerGif(handBack: false);
            ShowCornerGif(session.Settings);
        }

        /// <summary>WPF SessionEngine.cs:2328: remember the corner even while hidden and move a shown surface.</summary>
        public void UpdateCornerGifPosition(CornerPosition position)
        {
            if (CurrentSession is not { } session) return;
            session.Settings.CornerGifPosition = position;
            if (CornerGifShown) CoreCornerGif.SessionPositionHandler?.Invoke(position);
        }

        /// <summary>WPF SessionEngine.cs:2380: opacity applies only while the session corner is shown.</summary>
        public void UpdateCornerGifOpacity(int opacity)
        {
            if (!CornerGifShown || CurrentSession is not { } session) return;
            session.Settings.CornerGifOpacity = opacity;
            CoreCornerGif.SessionOpacityHandler?.Invoke(opacity);
        }

        private static double Lerp(double a, double b, double t) => a + (b - a) * Math.Clamp(t, 0, 1);

        private readonly SessionClockRules.StepFailures _stepFailures = new();

        internal bool RunStep(string name, Action step) =>
            SessionClockRules.RunStep(step, ex => ReportStepFailure(name, ex));

        private void ReportStepFailure(string name, Exception ex)
        {
            if (_stepFailures.Note(name))
                Log.Error(ex, "Session step failed: {Step}", name);
        }

        // WPF RestoreSettings clears recovery data only after all restoration succeeds.
        // Keep both references and the journal on failure; a later start retries before taking a new snapshot.
        private bool RestoreSettings()
        {
            var s = CoreSettings.Current;
            bool settingsRestored = RunStep("stop:restore-settings", () => _snapshot?.RestoreTo(s));
            bool poolsRestored = RunStep("stop:restore-pools", () => _custody?.Restore(s));
            if (!settingsRestored || !poolsRestored) return false;
            _snapshot = null;
            _custody = null;
            if (JournalDir is { } dir) RunStep("stop:journal", () => SessionSettingsJournal.FinishRestore(dir));
            return true;
        }

        public void Stop(bool completed = false, bool suppressAbandonTracking = false) => Stop(completed, Elapsed, suppressAbandonTracking);

        /// <summary>WPF StopSession (SessionEngine.cs:332-493) + OnSessionStopped's StopEngine.</summary>
        private void Stop(bool completed, TimeSpan elapsed, bool suppressAbandonTracking)
        {
            var session = CurrentSession;
            if (!IsRunning || session == null) return;
            Diagnostics.CoreHangContext.Leave("session:" + (session.Name ?? "?"));   // WPF SessionEngine.cs:337
            IsRunning = IsPaused = false;
            var trace = Diagnostics.CoreStopTrace.Begin("session end");
            void Step(string name, Action step)
            {
                RunStep("stop:" + name, step);
                trace.Mark(name);
            }
            Step("release-pools", () => _custody?.Release());
            _stopwatch.Stop();
            _timer?.Dispose();
            _timer = null;
            _deferred.Clear();
            Step("mind-wipe", CoreMindWipe.Stop);   // WPF SessionEngine.cs:368
            Step("brain-drain", () => CoreEngine.StopBrainDrain?.Invoke());   // WPF SessionEngine.cs:395
            _brainDrainActive = false;
            Step("pop-quiz", () => CoreEngine.PopQuiz?.Stop());   // SessionEngine.cs:372
            Step("corner-gif", () => CloseCornerGif(handBack: true, stepName: "stop:corner-gif"));   // SessionEngine.cs:356

            Step("unduck", CoreAudio.ForceUnduck);   // SessionEngine.cs:407-408, subliminals and flashes may have left audio ducked
            var s = CoreSettings.Current;
            Step("flash-ramp", s.ClearSessionFlashRamp);   // SessionEngine.cs:390, ahead of the restore
            PinkOpacity = SpiralOpacity = null;   // WPF ReleaseOpacityRampHolds
            bool restored = RestoreSettings();
            Step("engine", CoreEngine.Stop);   // MainWindow.Presets.cs:1951
            if (restored) Step("save-settings", () => CoreSettings.Save());

            // WPF SessionEngine.cs:429-430, 498: the log (and so the recap) carries the formula's finalXP, before
            // the bank's skill and Cycle multipliers and whether or not the bank takes it (signed out).
            int xp = 0;
            StoppedXpAward = 0;
            if (completed)
            {
                Step("award", () =>
                {
                    var award = SessionXp.Compute(session.BonusXP, PauseCount, s.PlayerLevel,
                        SessionXp.AwardedDuration(elapsed, session.DurationMinutes));
                    StoppedXpAward = award;
                    xp = award;
                    var before = ProfileAdopt.TotalXp(s);
                    CoreProgression.AddXP(award, "Session");
                    var banked = (int)Math.Round(ProfileAdopt.TotalXp(s) - before);
                    Log.Information("Session completed: {Name}, XP: {XP} (banked {Banked}, paused {PauseCount}x, penalty: -{Penalty})",
                        session.Name, award, banked, PauseCount, XPPenalty);
                });
                Step("save-award", () => CoreSettings.Service?.FlushXp());
                // Dares: a finished session of a difficulty (CONTRACT "Counting", session).
                Step("dares-session", () => Dares.DareTaps.RaiseSessionFinished(session.Difficulty));
            }
            else Log.Information("Session stopped early");

            try { SessionLog.EndSession(completed, elapsed, xp); }
            catch (Exception ex) { Log.Error(ex, "SessionLog.EndSession failed"); }
            // WPF SessionEngine:390 sits between SessionStopped (386) and SessionCompleted (429); Stopped fuses
            // both, so idle goes first: after it, a completion handler starting the next session would be clobbered.
            Step("discord-idle", () => CoreDiscord.Service?.SetIdleActivity());
            if (_stepFailures.Any) Log.Warning("Session steps failed: {Counts}", _stepFailures.Summary());
            CurrentSession = null;
            if (!completed && !suppressAbandonTracking)
            {
                try { Abandoned?.Invoke(); }
                catch (Exception ex) { Log.Warning(ex, "SessionRunner.Abandoned handler failed"); }
            }
            StoppedElapsed = elapsed;
            // WPF SessionEngine.SessionStopped + SessionCompleted, as one call (ProgramEngineBridge).
            // Row B219: each subscriber in its own try (thirteen of them, the Lockdown dose's give-back among them), as
            // LockdownService.RaiseEach does, so one that throws never skips a later one.
            if (Stopped is { } stopped)
                foreach (var handler in stopped.GetInvocationList())
                {
                    try { ((Action<Session, bool>)handler)(session, completed); }
                    catch (Exception ex) { Log.Warning(ex, "SessionRunner.Stopped handler failed"); }
                    trace.Mark(Diagnostics.CoreStopTrace.HandlerName(handler));
                }
            trace.Finish();
        }
    }
}
