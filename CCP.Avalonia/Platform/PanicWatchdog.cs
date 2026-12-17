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
            _ = Task.Run(RunGuarded);   // this can be the hook or the D-Bus reader, which must never wait
            return;
        }
        Arm(op.GetTask());
    }

    private static int _pending;

    /// <summary>A panic press is queued on the UI thread and has not run yet. Whatever would start
    /// something on the same thread meanwhile (the Chaos countdown's BeginRun) waits for it.</summary>
    internal static bool PanicPending => Volatile.Read(ref _pending) > 0;

    /// <summary>WPF ArmPanicWatchdog: a background watcher, never a wait on the calling thread.</summary>
    internal static Task Arm(Task handler, TimeSpan? timeout = null)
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
                RunGuarded();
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
        RunGuarded(reason);
    }

    private static void RunGuarded() => RunGuarded(null);

    private static void RunGuarded(string? reason)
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
            _mutesFollowPress = reason == null;   // row C35: only the watchdog's fallback answers to a press
            Teardown();
        }
        catch (Exception ex)
        {
            try { Log.Error(ex, "Panic fallback teardown failed"); } catch { }
        }
        finally
        {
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
        BoundedSteps(
            ("radio", () => MuteUnlessSettled(RadioService.MuteForPanic)),
            ("companion voice", CompanionEffects.StopAudio),
            ("whispers", Views.Overlays.SubliminalWhisperShow.StopWhisperAudioForPanic),
            ("video volume", () => MuteUnlessSettled(() => Views.Overlays.VlcVolumePump.SilenceAllForPanic())));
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
    // press in a finally (SettlePress); a mute that comes after a no-stop settle is skipped, and one that was landing
    // while the handler settled is undone again on the window's thread.
    private static readonly object SoundGate = new();
    private static int _pressQueued;            // the latest press queued through QueueWatched
    private static int _pressSettledNoStop = -1; // the latest press whose handler decided it stops nothing
    private static bool _soundsMuted;            // the fallback muted, and no handler has settled since
    [ThreadStatic] private static int _pressRunning;   // the watched press whose handler runs on this thread (0: none)

    /// <summary>Test seam: puts back the member's own video and radio levels (window's thread).</summary>
    internal static Action RestoreSounds { get; set; } = RestoreSoundsNow;

    private static void RestoreSoundsNow()
    {
        // The overlay's own volume push keeps the member's mute; the radio's gain on the existing instance only.
        try { RadioService.RestoreGainAfterPanicFallback(); }
        catch (Exception ex) { try { Log.Warning(ex, "Panic: radio gain restore failed"); } catch { } }
        try { if (Views.Overlays.VlcVolumePump.AnyLive) Views.Overlays.MandatoryVideoOverlay.Instance.UpdateVolume(); }
        catch (Exception ex) { try { Log.Warning(ex, "Panic: video volume restore failed"); } catch { } }
    }

    /// <summary>True while the teardown runs for a watched press (the watchdog); false for another caller (the
    /// Lockdown fail-safe), whose mutes are never skipped and never undone by a press.</summary>
    private static volatile bool _mutesFollowPress = true;

    private static void MuteUnlessSettled(Action mute)
    {
        if (!_mutesFollowPress) { mute(); return; }
        int press;
        lock (SoundGate)
        {
            if (_pressSettledNoStop == _pressQueued)
            {
                try { Log.Information("PANIC FALLBACK: mute skipped, the press was already settled with nothing stopped"); } catch { }
                return;
            }
            press = _pressQueued;
            _soundsMuted = true;
        }
        mute();
        bool undo;
        lock (SoundGate) undo = _pressSettledNoStop == press;   // the handler settled while this mute was landing
        if (undo) PostRecovery(RestoreSoundsGuarded);
    }

    private static void RestoreSoundsGuarded()
    {
        try { RestoreSounds(); }
        catch (Exception ex) { try { Log.Warning(ex, "Panic: sound restore failed"); } catch { } }
    }

    /// <summary>Row C35: called in a finally of the panic handler on every path. <paramref name="stoppedAll"/> says
    /// whether the press ran the stop of everything. A press that stopped nothing puts back the levels the fallback
    /// muted (only when it is the latest press queued, so a newer press's fallback is left for that press).</summary>
    internal static void SettlePress(bool stoppedAll)
    {
        bool restore;
        lock (SoundGate)
        {
            var press = _pressRunning;
            if (press != 0 && press != _pressQueued) return;   // a newer press is queued: it settles itself
            if (stoppedAll) { _soundsMuted = false; return; }
            if (press != 0) _pressSettledNoStop = press;
            restore = _soundsMuted;
            _soundsMuted = false;
        }
        if (restore) RestoreSoundsGuarded();
    }

    /// <summary>Test seam: forget every press (the state is process-wide).</summary>
    internal static void ResetPressStateForTest()
    {
        lock (SoundGate) { _pressQueued = 0; _pressSettledNoStop = -1; _soundsMuted = false; }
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
    internal static void QueuePressForTest() { lock (SoundGate) ++_pressQueued; }

    /// <summary>Test seam: the fallback's two mutes, gated as in the teardown.</summary>
    internal static void MuteForTest(Action mute) => MuteUnlessSettled(mute);

    /// <summary>Test seam: each step's name as it starts, in order.</summary>
    internal static Action<string>? StepStarting { get; set; }

    private static void Step(string name, Action step)
    {
        try { StepStarting?.Invoke(name); } catch { }
        try { step(); }
        catch (Exception ex) { try { Log.Warning("PANIC FALLBACK: {Step} step failed: {Error}", name, ex.Message); } catch { } }
    }
}
