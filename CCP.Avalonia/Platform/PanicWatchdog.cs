// PORTED from ConditioningControlPanel/MainWindow/MainWindow.xaml.cs ArmPanicWatchdog (:1025) and
// RunEmergencyPanicTeardown (:1046), #919b. The listener (Win32PanicKey / X11PanicKey / the portal) runs on its own
// thread here, so a wedged UI thread can no longer lose the key itself; it can still sit on the queued
// handler. This watches that handler from a background thread and, if it has not finished inside
// 2 s, runs the thread-safe part of the stop off the UI thread.
// The screen OCR stops here too and its restart is queued (WPF :1157, :1192; restack b221, #4551).

using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Services;

using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

internal static class PanicWatchdog
{
    /// <summary>WPF PanicWatchdogTimeout.</summary>
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    private static int _fallbackRunning;
    internal static Action<Action> PostRecovery { get; set; } = action => Dispatcher.UIThread.Post(action);   // tests

    /// <summary>WPF's Dispatcher.HasShutdownStarted guard (MainWindow.xaml.cs:1073). Avalonia exposes only the
    /// ShutdownStarted event, so the flag is latched from it: a fallback never races the app's own teardown.</summary>
    private static volatile bool _shutdownStarted;
    private static int _shutdownHooked;

    /// <summary>Test seam for the shutdown latch.</summary>
    internal static bool ShutdownStartedForTest { set => _shutdownStarted = value; }

    private static void HookShutdown()
    {
        if (Interlocked.Exchange(ref _shutdownHooked, 1) == 1) return;
        try { Dispatcher.UIThread.ShutdownStarted += (_, _) => _shutdownStarted = true; }
        catch (Exception ex) { Log.Debug(ex, "Panic watchdog: could not watch dispatcher shutdown"); }
    }

    /// <summary>Test seam: the off-thread teardown (swapped to observe it without real services).</summary>
    internal static Action Teardown { get; set; } = RunEmergencyTeardown;

    /// <summary>Queues <paramref name="handler"/> on the UI thread and watches it. Safe from any thread;
    /// returns at once (the hook callback must never wait).</summary>
    internal static void QueueWatched(Action handler)
    {
        HookShutdown();
        DispatcherOperation op;
        int press;
        lock (SoundGate) press = ++_pressQueued;   // row C35: a new press, not yet settled by its handler
        Interlocked.Increment(ref _pending);
        try
        {
            op = Dispatcher.UIThread.InvokeAsync(() =>
            {
                var outer = _pressRunning;
                _pressRunning = press;
                try { handler(); }
                finally { _pressRunning = outer; Interlocked.Decrement(ref _pending); }
            });
        }
        catch (Exception ex)
        {
            Interlocked.Decrement(ref _pending);
            // The dispatcher refused the post (shutting down or broken): the press must still stop things.
            Log.Error(ex, "Panic: could not queue the handler; tearing down off-thread");
            _ = Task.Run(() => RunGuarded(null, press));   // this can be the hook or the D-Bus reader, which must never wait
            return;
        }
        Arm(op.GetTask(), null, press);
    }

    private static int _pending;

    /// <summary>A panic press is queued on the UI thread and has not run yet. Whatever would start
    /// something on the same thread meanwhile (the Chaos countdown's BeginRun) waits for it.</summary>
    internal static bool PanicPending => Volatile.Read(ref _pending) > 0;

    /// <summary>WPF ArmPanicWatchdog: a background watcher, never a wait on the calling thread.</summary>
    internal static Task Arm(Task handler, TimeSpan? timeout = null) => Arm(handler, timeout, 0);

    /// <summary>Row C49: <paramref name="press"/> is the watched press the fallback answers to (0: none).</summary>
    private static Task Arm(Task handler, TimeSpan? timeout, int press)
    {
        // Attached here, not after the wait: a handler can still throw once the fallback has run.
        handler.ContinueWith(t => Log.Error(t.Exception, "Panic: the press handler threw"),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        return Task.Run(async () =>
        {
            try
            {
                var finished = await Task.WhenAny(handler, Task.Delay(timeout ?? Timeout)).ConfigureAwait(false);
                if (finished == handler) return;   // as WPF: a thrown handler is logged and not torn down
                RunGuarded(null, press);
            }
            catch (Exception ex)
            {
                try { Log.Error(ex, "Panic watchdog failed"); } catch { }
            }
        });
    }

    /// <summary>The same off-thread teardown for another caller that cannot reach the UI thread: the Lockdown
    /// fail-safe (<see cref="LockdownFailSafe"/>). One teardown, one guard, the same shutdown latch.</summary>
    internal static void RunFallback(string reason)
    {
        HookShutdown();
        RunGuarded(reason, 0);   // row C49: the fail-safe's own teardown answers to no press
    }

    private static void RunGuarded(string? reason, int press)
    {
        if (_shutdownStarted)
        {
            try { Log.Information("PANIC FALLBACK skipped - the app is already shutting down"); } catch { }
            return;
        }
        if (Interlocked.Exchange(ref _fallbackRunning, 1) == 1) return;
        int? suspension = null;
        try
        {
            try { suspension = KeywordTriggerHead.SuspendOcrForPanic(); }
            catch (Exception ex) { try { Log.Warning(ex, "Panic OCR stop failed"); } catch { } }
            try
            {
                if (reason != null) Log.Warning("PANIC FALLBACK ({Reason}): tearing down off-thread", reason);
                else Log.Warning("PANIC FALLBACK: the UI thread did not handle the panic key within {Ms}ms - tearing down off-thread",
                    (int)Timeout.TotalMilliseconds);
            }
            catch { }
            _teardownPress = press;   // row C49: the press this teardown answers to (0: none)
            Teardown();
        }
        catch (Exception ex)
        {
            try { Log.Error(ex, "Panic fallback teardown failed"); } catch { }
        }
        finally
        {
            _teardownPress = 0;
            Interlocked.Exchange(ref _fallbackRunning, 0);
            try
            {
                if (suspension is int id) PostRecovery(() =>
                {
                    try { KeywordTriggerHead.RecoverOcrAfterPanic(id); }
                    catch (Exception ex) { try { Log.Warning(ex, "Panic OCR recovery failed"); } catch { } }
                });
            }
            catch (Exception ex) { try { Log.Warning(ex, "Panic OCR recovery could not be queued"); } catch { } }
        }
    }

    /// <summary>WPF RunEmergencyPanicTeardown: ONLY thread-safe steps, each guarded on its own. No overlay
    /// hiding: overlays are the UI thread's to drop when it comes back and runs the real handler.</summary>
    private static void RunEmergencyTeardown()
    {
        Step("race engine download", RaceEngineDownload.Cancel);
        Step("Linux game shells", Views.Games.LinuxRaceHost.KillAll);
        Step("goon toys", ConditioningControlPanel.Services.GoonGame.GoonToyCues.Close); // WPF MainWindow.xaml.cs:1170, before PanicStop
        // Row B77 (review PK1 a): the mixer's stop alone leaves a funscript (its own render timer) and the audio-sync drive
        // running. Both stops are thread-safe (no dispatcher call, no UI object), in the panic pass's order: audio sync,
        // then the funscript, then the mixer. The audio-sync stop clears the mixer's layers first and then waits up to 1 s
        // on its own chunk worker, so it runs bounded: the mixer's stop below is never more than BoundedStepMs later.
        BoundedStep("audio sync", () => AudioSyncHost.Service?.StopSync());
        Step("funscript", () => CoreHaptics.Service?.FunScript.OnVideoStopped());
        Step("haptics", () => CoreHaptics.Service?.PanicStop());
        Step("remote haptics", RemoteCommands.StopHaptics);
        // WPF RunEmergencyPanicTeardown (main 7e14c2870): the hold the real handler would open first; thread-safe.
        Step("chaster hold", () => ConditioningControlPanel.Services.Safety.PanicChasterHold.Open("panic fallback"));
        Step("ai follow-ups", () => ConditioningControlPanel.Services.Commands.AiCommandService.CancelAll());
        // The quiet the real handler arms (PanicAftermath, thread-safe): nothing AI-driven starts meanwhile.
        Step("panic quiet", () => ConditioningControlPanel.Services.Safety.PanicAftermath.ArmQuiet());
        // Row B88 (review PK1 b): the sounds the panic pass stops on the window's thread. Each runs bounded, as
        // ToyLastStop does, since each ends in a LibVLC call or a lock a frozen window thread may hold. None posts to
        // or waits on the window's thread, none touches a window, and none mutes the app in the Windows mixer.
        // Row C35: the four start together and are joined once, so a wedged player holds the steps after them up
        // BoundedStepMs in all, not four times over; the two MUTES are undone by the press's handler when it
        // decides the press stops nothing (SettlePress).
        // Row C49: the two mutes belong to the press this teardown runs for, read once here, so a step thread that
        // starts late never takes a later teardown's press.
        var press = _teardownPress;
        BoundedSteps(
            ("radio", () => MuteForPress(PanicSound.Radio, press, RadioService.MuteForPanic)),
            ("companion voice", CompanionEffects.StopAudio),
            ("whispers", Views.Overlays.SubliminalWhisperShow.StopWhisperAudioForPanic),
            ("video volume", () => MuteForPress(PanicSound.Video, press, () => Views.Overlays.VlcVolumePump.SilenceAllForPanic())));
        // Conditional, as WPF (#668): with the standalone Audio Layers master on, the bed is the user's.
        Step("audio layers", () => { if (!CoreSettings.Current.AudioLayersEnabled) LayeredAudio.Instance?.Stop(); });
        Step("brain drain", () => BrainDrainPlayer.Instance?.Stop());
        Step("audio playlist", App.StopAudioPlaylist); // WPF MainWindow.xaml.cs:1117
        Step("mantra chant", () => App.MantraChant.StopEmergency()); // WPF MainWindow.xaml.cs:1112
        Step("mind wipe", () => CoreMindWipe.StopProvider?.Invoke());
        Step("unduck", () => LibVlcAudio.Instance?.ForceUnduck());
        Log.Information("PANIC FALLBACK complete");
    }

    /// <summary>How long a bounded step may hold up the steps after it (rows B77, B88), as ToyLastStop bounds its stop.</summary>
    internal const int BoundedStepMs = 300;

    /// <summary>A step that might wait (on a worker, or a LibVLC call on a wedged player) runs on its own background
    /// thread; the fallback waits for it at most <see cref="BoundedStepMs"/> and then goes on, the step left behind
    /// with a Warning. The steps run one after another, so one hang must never stop every later step.</summary>
    private static void BoundedStep(string name, Action step)
    {
        try
        {
            var thread = new Thread(() => Step(name, step)) { IsBackground = true, Name = "CCP panic fallback: " + name };
            thread.Start();
            if (!thread.Join(BoundedStepMs))
                try { Log.Warning("PANIC FALLBACK: {Step} step did not finish within {Ms}ms; left behind", name, BoundedStepMs); } catch { }
        }
        catch (Exception ex) { try { Log.Warning("PANIC FALLBACK: {Step} step could not start: {Error}", name, ex.Message); } catch { } }
    }

    /// <summary>Row C35: several bounded steps started together, each on its own background thread, and joined ONCE
    /// against one deadline of <see cref="BoundedStepMs"/> in all; a step still running then is left behind with a
    /// Warning, as <see cref="BoundedStep"/> does.</summary>
    private static void BoundedSteps(params (string Name, Action Step)[] steps)
    {
        var started = new System.Collections.Generic.List<(string Name, Thread Thread)>(steps.Length);
        foreach (var (name, step) in steps)
            try
            {
                var thread = new Thread(() => Step(name, step)) { IsBackground = true, Name = "CCP panic fallback: " + name };
                thread.Start();
                started.Add((name, thread));
            }
            catch (Exception ex) { try { Log.Warning("PANIC FALLBACK: {Step} step could not start: {Error}", name, ex.Message); } catch { } }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var (name, thread) in started)
        {
            var left = Math.Max(0, BoundedStepMs - (int)clock.ElapsedMilliseconds);
            bool done;
            try { done = thread.Join(left); } catch { done = false; }
            if (done) continue;
            try { StepLeftBehind?.Invoke(name); } catch { }
            try { Log.Warning("PANIC FALLBACK: {Step} step did not finish within {Ms}ms; left behind", name, BoundedStepMs); } catch { }
        }
    }

    /// <summary>Test seam: the name of each grouped step left behind at the shared deadline.</summary>
    internal static Action<string>? StepLeftBehind { get; set; }

    // ---- Row C35: the fallback's mutes never outlive a press that stopped nothing ----
    // The watchdog fires when the handler has not FINISHED in 2 s, so a busy window counts, and the handler may then
    // take the press as a grace pause, a game's pause, a lock card, the palette, a hand-off or a Chaos descent: nothing
    // is stopped, and a clip or the radio left at volume 0 by the fallback would play silent. The handler settles its
    // press in a finally (SettlePress).
    // Row C49: each mute belongs to the press whose watchdog fired (captured when the teardown starts), never to the
    // newest press queued when the mute runs, so a later press that stops nothing cannot undo it: after a press that
    // stopped everything, the fallback's mute can be the only silence left on a radio or a video whose own stop failed.
    // A mute that comes after its press settled with nothing stopped is skipped; every other mute lands; a sound is put
    // back only for its own press, only when that press stopped nothing, and only once its mute has returned (C50).
    private static readonly object SoundGate = new();
    private static int _pressQueued;              // the latest press queued through QueueWatched
    private static int _lastSettled = -1;         // the latest watched press its handler settled (-1: none)
    private static bool _lastSettledStopped;      // ... and whether that press stopped everything
    private static readonly int[] _owed = new int[2];   // per sound: the press whose landed mute waits for its settle (0: none)
    private static readonly int[] _landing = new int[2]; // per sound: press mutes still inside the player
    [ThreadStatic] private static int _pressRunning;   // the watched press whose handler runs on this thread (0: none)

    /// <summary>The watched press whose fallback teardown is running (0: none, as for the Lockdown fail-safe's own
    /// teardown). Set by the guarded run before the teardown starts; the teardown copies it into its mute closures.</summary>
    private static volatile int _teardownPress;

    /// <summary>The two sounds the fallback mutes and a press that stopped nothing may put back.</summary>
    internal enum PanicSound { Radio = 0, Video = 1 }

    /// <summary>Test seam: puts back the member's own level of ONE sound (window's thread).</summary>
    internal static Action<PanicSound> RestoreSound { get; set; } = RestoreSoundNow;

    private static void RestoreSoundNow(PanicSound sound)
    {
        // The overlay's own volume push keeps the member's mute; the radio's gain on the existing instance only.
        if (sound == PanicSound.Radio) RadioService.RestoreGainAfterPanicFallback();
        else if (Views.Overlays.VlcVolumePump.AnyLive) Views.Overlays.MandatoryVideoOverlay.Instance.UpdateVolume();
    }

    private static void MuteForPress(PanicSound sound, int press, Action mute)
    {
        if (press == 0) { mute(); return; }   // no press: the mute lands and owes nothing
        lock (SoundGate)
        {
            if (_lastSettled == press && !_lastSettledStopped)
            {
                try { Log.Information("PANIC FALLBACK: mute skipped, the press was already settled with nothing stopped"); } catch { }
                return;
            }
            _landing[(int)sound]++;   // a mute left behind in a wedged player keeps this sound's restores away: silence, never sound
        }
        bool restore;
        try { mute(); }
        finally
        {
            lock (SoundGate)
            {
                _landing[(int)sound]--;
                // the press settled, stopping nothing, while this mute landed; no other mute of the sound in the player
                restore = _lastSettled == press && !_lastSettledStopped && _landing[(int)sound] == 0;
                if (_lastSettled != press) _owed[(int)sound] = press;    // not settled yet: its settle decides
            }
        }
        if (restore) PostRecovery(() => RestoreSoundGuarded(sound));
    }

    private static void RestoreSoundGuarded(PanicSound sound)
    {
        try { RestoreSound(sound); }
        catch (Exception ex) { try { Log.Warning(ex, "Panic: {Sound} level restore failed", sound); } catch { } }
    }

    /// <summary>Row C35: called in a finally of the panic handler on every path. <paramref name="stoppedAll"/> says
    /// whether the press ran the stop of everything. Row C49: every watched press is recorded; a sound whose landed
    /// mute belongs to this press is put back only when the press stopped nothing. Press 0 (the Stop button's route,
    /// not watched) never puts anything back.</summary>
    internal static void SettlePress(bool stoppedAll)
    {
        bool radio = false, video = false;
        lock (SoundGate)
        {
            var press = _pressRunning;
            if (press == 0) return;
            _lastSettled = press;
            _lastSettledStopped = stoppedAll;
            // A sound with another press's mute still inside its player is left to that press (row C50).
            if (_owed[(int)PanicSound.Radio] == press) { _owed[(int)PanicSound.Radio] = 0; radio = !stoppedAll && _landing[(int)PanicSound.Radio] == 0; }
            if (_owed[(int)PanicSound.Video] == press) { _owed[(int)PanicSound.Video] = 0; video = !stoppedAll && _landing[(int)PanicSound.Video] == 0; }
        }
        if (radio) RestoreSoundGuarded(PanicSound.Radio);
        if (video) RestoreSoundGuarded(PanicSound.Video);
    }

    /// <summary>Test seam: forget every press (the state is process-wide).</summary>
    internal static void ResetPressStateForTest()
    {
        lock (SoundGate)
        {
            _pressQueued = 0; _lastSettled = -1; _lastSettledStopped = false;
            _owed[0] = 0; _owed[1] = 0; _landing[0] = 0; _landing[1] = 0;
        }
        _teardownPress = 0;
        _pressRunning = 0;
    }

    /// <summary>Test seam: run <paramref name="handler"/> as the latest watched press queued.</summary>
    internal static void RunAsQueuedPressForTest(Action handler)
    {
        int press;
        lock (SoundGate) press = _pressQueued;
        var outer = _pressRunning;
        _pressRunning = press;
        try { handler(); } finally { _pressRunning = outer; }
    }

    /// <summary>Test seam: a press queued whose handler has not run yet.</summary>
    internal static int QueuePressForTest() { lock (SoundGate) return ++_pressQueued; }

    /// <summary>Test seam: the fallback's radio mute for the latest press queued, gated as in the teardown.</summary>
    internal static void MuteForTest(Action mute)
    {
        int press;
        lock (SoundGate) press = _pressQueued;
        MuteForPress(PanicSound.Radio, press, mute);
    }

    /// <summary>Test seam: the fallback's mute of <paramref name="sound"/> for <paramref name="press"/> (0: none).</summary>
    internal static void MuteForTest(Action mute, int press, PanicSound sound) => MuteForPress(sound, press, mute);

    /// <summary>Test seam: run <paramref name="handler"/> as the handler of watched press <paramref name="press"/>.</summary>
    internal static void RunAsPressForTest(int press, Action handler)
    {
        var outer = _pressRunning;
        _pressRunning = press;
        try { handler(); } finally { _pressRunning = outer; }
    }

    /// <summary>Test seam: each step's name as it starts, in order.</summary>
    internal static Action<string>? StepStarting { get; set; }

    private static void Step(string name, Action step)
    {
        try { StepStarting?.Invoke(name); } catch { }
        try { step(); }
        catch (Exception ex) { try { Log.Warning("PANIC FALLBACK: {Step} step failed: {Error}", name, ex.Message); } catch { } }
    }
}
