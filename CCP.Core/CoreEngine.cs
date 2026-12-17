using System;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel
{
    /// <summary>
    /// The plain engine: WPF <c>MainWindow.StartEngine</c> / <c>StopEngine</c>
    /// (ConditioningControlPanel/MainWindow/MainWindow.StartStop.cs:294, :444) for the features
    /// this Core drives - flash, subliminal, bouncing text, bubbles and the lock-card schedule. Saved
    /// flags take effect here and only here; a card toggle writes its flag and, only while
    /// running, applies it live (<see cref="ApplyLive"/>), as the WPF cards do.
    ///
    /// <para>The WPF head keeps its own StartEngine (frozen reference); a head that uses this seeds
    /// <c>CoreSession.IsEngineRunningProvider = () => CoreEngine.IsRunning</c> and
    /// <see cref="StoppedHook"/>.</para>
    /// </summary>
    public static class CoreEngine
    {
        private static volatile bool _running;
        private static volatile bool _visualRun;
        private static bool _stopInProgress;

        public static bool IsRunning => _running;

        public static volatile Func<bool>? IsChaosRunningProvider;

        // WPF StartStop.cs:331-335 starts the overlay only for a visual engine run.
        public static bool IsVisualRun => _running && _visualRun;

        // Head-owned Brain Drain audio. WPF MainWindow.StartStop.cs:411-414,531.
        public static volatile Action? StartBrainDrain, StopBrainDrain;
        /// <summary>A session ramp sets the running player's rate, never the saved preference
        /// (WPF SessionEngine.cs:874-886, App.BrainDrain.Intensity).</summary>
        public static volatile Action<double>? SetBrainDrainIntensity;

        /// <summary>When the running engine started (WPF MainWindow._emiEngineStartedUtc); null when stopped.</summary>
        public static DateTime? StartedUtc { get; private set; }

        /// <summary>The head's half of StopEngineCore: close what is on screen (overlays, lock
        /// cards, the pink tint). Runs after every Stop, running or not.</summary>
        public static volatile Action? StoppedHook;

        /// <summary>The head's start work, after the engine is running (WPF StartStop.cs:365-367).</summary>
        public static volatile Action? StartedHook;

        /// <summary>The head's pop-quiz scheduler (it owns the <see cref="IPopQuizHost"/>); null
        /// on a head with no pop-quiz window.</summary>
        public static volatile PopQuizScheduler? PopQuiz;

        /// <summary>The head's mandatory-video scheduler (it owns the <see cref="IMandatoryVideoHost"/>).</summary>
        public static volatile MandatoryVideoScheduler? Video;

        /// <summary>The head's bubble-count game (it owns the <see cref="IBubbleCountHost"/>).</summary>
        public static volatile BubbleCountScheduler? BubbleCount;

        /// <summary>WPF StartEngine's arming matrix, minus the services no head here has.
        /// A system start or resumed session does not increment TotalSessions (WPF StartStop.cs:341).</summary>
        public static void Start(bool resumingSession = false, bool systemInitiated = false)
        {
            RemoteCommands.ReleaseOverlayStop();
            var s = CoreSettings.Current;
            if (!systemInitiated && !resumingSession) s.TotalSessions++;
            CoreSettings.Save();

            // #668 Audio-Only Hypno (WPF :304): the visual features sit the session out.
            // The head starts the layered audio bed through StartedHook.
            bool audioOnly = s.AudioOnlySession;
            if (!audioOnly) CoreFlash.Start();   // it checks FlashEnabled itself
            if (!audioOnly && s.SubliminalEnabled) CoreSubliminal.Start();
            if (!audioOnly && s.MandatoryVideosEnabled) Video?.Start();   // WPF StartStop.cs:320
            if (!audioOnly && s.BubblesEnabled) CoreBubbles.Start();   // WPF StartStop.cs:339
            if (!audioOnly && s.BubbleCountEnabled) BubbleCount?.Start();   // WPF StartStop.cs:349
            if (!audioOnly && s.LockCardEnabled) LockCardScheduler.Instance.Start();
            if (!audioOnly && s.PopQuizEnabled) PopQuiz?.Start();   // WPF StartStop.cs:393
            if (!audioOnly && s.BouncingTextEnabled) CoreBouncingText.Start();
            else CoreBouncingText.Stop();   // WPF: clean up any leftover state
            if (!audioOnly && s.MindWipeEnabled)   // WPF StartStop.cs:366
            {
                CoreMindWipe.Start(s.MindWipeFrequency, s.MindWipeVolume / 100.0);
                if (s.MindWipeLoop) CoreMindWipe.StartLoop(s.MindWipeVolume / 100.0);
            }

            if (!audioOnly && s.BrainDrainEnabled) StartBrainDrain?.Invoke();
            _visualRun = !audioOnly;
            _running = true;
            StartedUtc = DateTime.UtcNow;
            Log.Information("Engine started - Flash: {Flash}, Subliminal: {Sub}, LockCard: {Lock}, BouncingText: {Bt}",
                s.FlashEnabled, s.SubliminalEnabled, s.LockCardEnabled, s.BouncingTextEnabled);
            try { StartedHook?.Invoke(); }
            catch (Exception ex) { Log.Warning(ex, "Engine start hook failed"); }
        }

        /// <summary>WPF StopEngine: stop every driven service whether or not the engine ran (panic
        /// relies on that), then the head hook. Saved flags are never touched.</summary>
        public static void Stop()
        {
            if (_stopInProgress) return;   // WPF #364 re-entrancy guard
            _stopInProgress = true;
            // Row B157: every step runs in its own try, so one that throws never skips the steps after it or the
            // stopped hook. The engine reads stopped as before; StopIncomplete says a step failed, and the Start
            // button (and the other surfaces that offer Stop) keep offering Stop, whose press runs this again.
            var failed = false;
            void Step(string name, Action step)
            {
                try { step(); }
                catch (Exception ex) { failed = true; Log.Warning(ex, "Engine stop: the {Step} step failed", name); }
            }
            try
            {
                Step("flash", CoreFlash.Stop);
                Step("bubbles", CoreBubbles.Stop);   // WPF StartStop.cs:473, before video
                Step("video", () => Video?.Stop());   // WPF StartStop.cs:477
                Step("bubble count", () => BubbleCount?.Stop());   // WPF StartStop.cs:488
                Step("bubble count cleanup", () => BubbleCount?.ForceCleanup());   // WPF StartStop.cs:517-518 ForceCloseAll (panic)
                Step("bouncing text", CoreBouncingText.Stop);
                Step("subliminal", CoreSubliminal.Stop);
                Step("lock cards", () => LockCardScheduler.Instance.Stop());
                // WPF StartStop.cs:547-553: the engine is stopping, so nothing queued may fire afterwards; the shared
                // interaction queue empties and the web-video slot is freed before the quiz and the cards close.
                Step("interaction queue", () => Services.InteractionQueueCoordinator.Shared.ForceReset());
                Step("pop quiz", () => PopQuiz?.Stop());   // closes an open quiz (WPF StartStop.cs:492)
                Step("brain drain", () => StopBrainDrain?.Invoke());
                Step("mind wipe", CoreMindWipe.Stop);   // WPF StartStop.cs:489, also ends the loop
                _running = false;
                _visualRun = false;
                Step("remote overlays", RemoteCommands.StopOverlays); // remote-only overlays must not survive Stop or panic
                StartedUtc = null;
                Step("xp checkpoint", () => CoreSettings.Service?.FlushXp());
                // Set BEFORE the hook: the hook repaints the Start button itself. A clean stop clears it.
                _stopIncomplete = failed;
                try { StoppedHook?.Invoke(); }
                catch (Exception ex) { _stopIncomplete = true; Log.Warning(ex, "Engine stop hook failed"); }
                if (_stopIncomplete) Log.Warning("Engine stopped with a failed step: Stop stays offered");
                else Log.Information("Engine stopped");
            }
            finally { _stopInProgress = false; }
        }

        private static volatile bool _stopIncomplete;

        /// <summary>Row B157: the last stop had a step (or a step of the head's stopped hook) that threw. Every other
        /// step still ran and <see cref="IsRunning"/> reads false; the surfaces that offer Stop keep offering it, and
        /// the next stop clears this when it runs clean.</summary>
        public static bool StopIncomplete => _stopIncomplete;

        /// <summary>Row B157: what a surface that offers Start or Stop reads: running, or a stop that did not finish.</summary>
        public static bool RunningOrStopIncomplete => _running || _stopIncomplete;

        /// <summary>Row B157: the head's stopped hook marks a step of its own that threw.</summary>
        public static void MarkStopIncomplete() => _stopIncomplete = true;

        /// <summary>Row C53: a press from the marked state ran the stop once more; the mark goes whatever the result.</summary>
        internal static void ClearStopIncomplete() => _stopIncomplete = false;

        /// <summary>WPF ReconcileRunningServices (MainWindow.Presets.cs:2245, #872): after a preset
        /// load, stop every running service whose flag is now off. One-way: never starts one (Mind Wipe
        /// follows its run rule, which can start it, WPF Presets.cs:2265).</summary>
        public static void Reconcile() => Reconcile(stopOnly: false);

        /// <summary>The Remember recall's reconcile (decisions row 2026-12-10-remember-recall-reconcile): WPF
        /// MainWindow.Remember.cs:87 only repaints after a recall, so this stops what the recalled setup
        /// switched off and starts nothing, Mind Wipe included.</summary>
        public static void ReconcileStopOnly() => Reconcile(stopOnly: true);

        private static void Reconcile(bool stopOnly)
        {
            var s = CoreSettings.Current;
            if (!s.FlashEnabled) ApplyLive("flash", false);
            if (!s.SubliminalEnabled) ApplyLive("subliminal", false);
            if (!s.LockCardEnabled) ApplyLive("lockcard", false);
            if (!s.BouncingTextEnabled) ApplyLive("bouncingtext", false);
            if (!s.BubblesEnabled && IsChaosRunningProvider?.Invoke() != true) ApplyLive("bubbles", false);
            if (!s.MandatoryVideosEnabled) ApplyLive("video", false);
            if (!s.BubbleCountEnabled) ApplyLive("bubblecount", false);   // WPF Presets.cs:2261
            if (!s.BrainDrainEnabled) StopBrainDrain?.Invoke();
            CoreMindWipe.ApplyRunRule(stopOnly);   // WPF Presets.cs:2265 (#1304)
        }

        /// <summary>A card or wall toggle already wrote its flag; start or stop the matching
        /// service only while running (WPF FlashFeatureControl.xaml.cs:268, SetWallFeature).</summary>
        public static void ApplyLive(string key, bool on)
        {
            // WPF SetWallFeature "mindwipe": the run rule also stops a loop with the engine off (#1304).
            if (key == "mindwipe") { CoreMindWipe.ApplyRunRule(); return; }
            if (!_running) return;
            switch (key)
            {
                case "flash": if (on) CoreFlash.Start(); else CoreFlash.Stop(); break;
                case "subliminal": if (on) CoreSubliminal.Start(); else CoreSubliminal.Stop(); break;
                case "lockcard": if (on) LockCardScheduler.Instance.Start(); else LockCardScheduler.Instance.Stop(); break;
                case "bouncingtext": if (on) CoreBouncingText.Start(); else CoreBouncingText.Stop(); break;
                case "bubbles": if (on) CoreBubbles.Start(); else CoreBubbles.Stop(); break;
                case "video": if (on) Video?.Start(); else Video?.Stop(); break;   // WPF VideoFeatureControl ChkEnable
                case "bubblecount": if (on) BubbleCount?.Start(); else BubbleCount?.Stop(); break;   // WPF BubbleCountFeatureControl ChkEnable
                case "braindrain": if (on) StartBrainDrain?.Invoke(); else StopBrainDrain?.Invoke(); break; // WPF Presets.cs:1364
            }
        }
    }
}
