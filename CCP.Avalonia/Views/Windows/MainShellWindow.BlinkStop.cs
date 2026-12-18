// PORTED from ConditioningControlPanel/MainWindow/MainWindow.LabTab.cs (WPF 7.1.5) :156-283:
// WireRapidBlinkRecalibrateShortcut / TriggerRapidBlinkRecalibrateAsync / StopAllForRecalibration,
// gated by CCP.Core Services/Safety/BlinkStopGate (never more permissive than the panic key).
//
// The stop pass is exactly WPF StopAllForRecalibration's set (decision 2026-10-12 in
// docs/avalonia-decisions.html): a recalibration stop, not a panic. It pauses the session (never ends
// it) and leaves the camera, mic and program run alone. Additions to the WPF set: it switches keyword triggers
// off through the panic pass's own row (hard rule 6, restack fixkwstop), and it stops the toys through the panic
// pass's toy rows (hard rule 6, row B23).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Safety;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        // The detector's 500 ms cooldown makes 6 blinks span >= 2.5 s; 3.5 s is the achievable
        // window and far above the natural rate (~1 per 3-4 s). WPF LabTab.cs:163-164.
        internal const int RapidBlinkRecalCount = 6;
        internal const int RapidBlinkRecalWindowMs = 3500;
        private readonly Queue<DateTime> _rapidBlinkTimes = new();
        private bool _rapidBlinkRecalInProgress;

        /// <summary>The panic surfaces WPF StopAllForRecalibration (LabTab.cs:268-284) reaches: BlinkTrainer.Stop;
        /// KillAllAudio (App.xaml.cs:1745-1793: Mantra, Autonomy, LockCard.Stop(dismissOpenCards) at :1778,
        /// the tube's voice); Autonomy.CancelActivePulses; the session PAUSE + StopEngine (StartStop.cs:443-516:
        /// SkillTree, LockCardWindow.ForceCloseAll). Run in registry order.</summary>
        internal static readonly HashSet<string> BlinkStopIds = new()
            { "dares-cards", "dares", "leash-task", "winter", "sparkle-flight", "goon-toys", "gaze-refine", "blink-trainer", "audio-playlist", "radio", "mantra-chant", "companion-audio", "mantra", "keyword-triggers", "takeover", "engine", "pink-rush", "lock-cards", "tube-speech",
              "lights-down", "wallpaper", "audio-duck", "audio-sync", "haptics", "remote-haptics" };
        // audio-sync, haptics, remote-haptics (review Y5, row B23): the toy rows of the panic pass
        // (PanicSurfaces.ToyStopIds). Hard rule 6: six blinks that stop the show and leave a toy running are more
        // permissive than the panic key. Stricter than WPF StopAllForRecalibration, which left haptics alone.
        // lights-down, wallpaper, audio-duck: WPF KillAllAudio (App.xaml.cs:1960 LightsDownService.Panic, :2023-2024
        // Wallpaper.StopCollage + Deactivate, :2032 Audio.ForceUnduck), the same rows as the remote stop (RemoteStopPass).
        // keyword-triggers: hard rule 6 (a stop gesture is never more permissive than the panic key) with the
        // owner call 2026-10-10 that panic switches keyword triggers off. The same registry row as the panic
        // pass (KeywordTriggerHead.SwitchOffForPanic, Awareness tab repaint), so there is one switch-off path.
        // Stricter than WPF StopAllForRecalibration, which leaves them armed (restack fixkwstop).
        // mantra-chant + companion-audio: WPF KillAllAudio stops (and opts out of) the chant and Audio.StopSound;
        // the chant runs on its own timer, so the engine stop never reaches it (review 2026-11-06).
        // audio-playlist: WPF KillAllAudio (App.xaml.cs:1853) stops the audio player with a playlist first.
        // radio: WPF KillAllAudio -> WinterSeason.RaisePanic (App.xaml.cs:1943) -> RadioService.Panic stops the radio.
        // goon-toys: WPF KillAllAudio (App.xaml.cs:1310) ends a running Goon toy cue.
        // sparkle-flight: WPF LabTab.cs:230 stops the flight and its bells right after the leash, before StopAllForRecalibration.

        /// <summary>Test seam: replaces the restart-camera + "Recalibrate?" offer after the stop pass.</summary>
        internal Func<Task>? BlinkRecalOfferForTests;

        private void InitializeRapidBlinkStop()
        {
            var tracker = WebcamTracker.Instance;
            Action onBlink = () =>
            {
                var observed = tracker.BlinkAt ?? DateTime.UtcNow;
                Dispatcher.UIThread.Post(() => OnRapidBlink(observed));
            };
            Opened += (_, _) => { tracker.OnBlink -= onBlink; tracker.OnBlink += onBlink; };   // Opened fires on every Hide/Show
            Closed += (_, _) => tracker.OnBlink -= onBlink;
        }

        /// <summary>One blink (UI thread). True when this blink completed a run and fired the stop.</summary>
        internal bool OnRapidBlink(DateTime nowUtc)
        {
            // WPF :174-178: opt-in toggle; never while calibrating (its verify step asks for blinks) or mid-trigger.
            if (!CoreSettings.Current.BlinkRecalibrateShortcutEnabled) return false;
            if (_rapidBlinkRecalInProgress || WebcamCalibrationWindow.IsShowing) return false;

            var s = CoreSettings.Current;
            var block = BlinkStopGate.Check(   // WPF :186-190
                blinkTrainerRunning: Overlays.BlinkTrainerSession.IsRunning,
                lockdownActive: LockdownActive,
                panicKeyEnabled: s.PanicKeyEnabled,
                strictLockEnabled: s.StrictLockEnabled);
            if (block != BlinkStopGate.Block.None)
            {
                if (_rapidBlinkTimes.Count > 0) Log.Debug("Rapid-blink stop ignored: {Reason}", block);
                _rapidBlinkTimes.Clear();
                return false;
            }

            _rapidBlinkTimes.Enqueue(nowUtc);
            var cutoff = nowUtc.AddMilliseconds(-RapidBlinkRecalWindowMs);
            while (_rapidBlinkTimes.Count > 0 && _rapidBlinkTimes.Peek() < cutoff) _rapidBlinkTimes.Dequeue();
            if (_rapidBlinkTimes.Count < RapidBlinkRecalCount) return false;

            _rapidBlinkTimes.Clear();
            _ = TriggerRapidBlinkRecalibrateAsync();
            return true;
        }

        private async Task TriggerRapidBlinkRecalibrateAsync()
        {
            if (_rapidBlinkRecalInProgress) return;
            _rapidBlinkRecalInProgress = true;
            try
            {
                Log.Information("Rapid 6-blink gesture: stopping all activity and offering recalibration.");
                StopAllForRecalibration(this);
                if (BlinkRecalOfferForTests != null) { await BlinkRecalOfferForTests(); return; }

                var tracker = WebcamTracker.Instance;
                var owner = new object();
                await OfferBlinkCalibration(() => tracker.IsRunning, () => tracker.StartOwnedAsync(owner),
                    () => tracker.StopOwnedAsync(owner), () => CoreSettings.Current.FocusGazeEnabled,
                    () => Dialogs.MessageDialog.AskYesNoAsync(this, "Recalibrate?",
                        "You blinked to stop everything. Recalibrate webcam tracking now?", Dialogs.MessageIcon.Question),
                    () => WebcamCalibrationWindow.ShowDialogWithRecalibrate(this));
            }
            catch (Exception ex) { Log.Warning(ex, "Rapid-blink recalibration failed"); }
            finally
            {
                _rapidBlinkRecalInProgress = false;
                _rapidBlinkTimes.Clear();
            }
        }

        internal static async Task OfferBlinkCalibration(Func<bool> running, Func<Task<bool>> start, Func<Task> stop,
            Func<bool> focus, Func<Task<bool>> ask, Func<Task> calibrate)
        {
            var opened = !running() && await start();
            var calibrated = false;
            try
            {
                if (!running() || !await ask()) return;
                await calibrate();
                calibrated = true;
            }
            finally
            {
                if (opened && !calibrated && !focus()) await stop();
            }
        }

        /// <summary>WPF StopAllForRecalibration (:268): the <see cref="BlinkStopIds"/> surfaces only.
        /// One failing stop never skips the rest.</summary>
        internal static void StopAllForRecalibration(MainShellWindow? shell)
        {
            PanicSurfaces.StopToysFirst();   // row C47: the toys before every other row; the toy rows below stop them again
            // WPF LabTab.cs:229,270: park the task before closing the help card and the other stops.
            var leash = PanicSurfaces.All.FirstOrDefault(x => x.Id == "leash-task");
            try { leash?.Stop(shell); }
            catch (Exception ex) { Log.Warning(ex, "Blink stop: leash-task failed"); }
            try { global::ConditioningControlPanel.Avalonia.Controls.HelpPopover.CloseActive(); }
            catch (Exception ex) { Log.Warning(ex, "Blink stop: help popover failed"); }
            try { shell?.CloseNotificationHistoryPopup(); }
            catch (Exception ex) { Log.Warning(ex, "Blink stop: notification history failed"); }
            foreach (var surface in PanicSurfaces.All.Where(x => x.Id != "leash-task" && BlinkStopIds.Contains(x.Id)))
            {
                try { surface.Stop(shell); }
                catch (Exception ex) { Log.Warning(ex, "Blink stop: {Id} failed", surface.Id); }
            }
            // WPF LabTab.cs:287 InteractionQueue.ForceReset, last: the slot and the queued requests go.
            try { LockCardWindow.ForceResetQueue(); }
            catch (Exception ex) { Log.Warning(ex, "Blink stop: interaction queue reset failed"); }
        }
    }
}
