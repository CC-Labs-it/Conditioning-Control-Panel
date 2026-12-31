using System;
using System.Threading;
using Avalonia.Threading;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// The Lockdown fail-safe (owner 2026-12-13, "Fail safe after 15 s"; preview bug 40, ccp-bugs #1890). A Lockdown turns
/// the panic key off on purpose, and its one way out, the exit phrase, is typed into a box on the UI thread, so a UI
/// thread that freezes during a Lockdown left the player with no way out inside the app. This is not a second
/// detector: <see cref="UiHangWatchdog"/> decides the thread is silent, and once that silence reaches
/// <see cref="SilenceMs"/> with a Lockdown running, this ENDS things and never starts, re-arms or relaxes one:
/// <list type="number">
///   <item>The panic key's own off-thread teardown runs (<see cref="PanicWatchdog.RunFallback"/>: toys, remote toys,
///         audio layers, Brain Drain, the playlist, the mantra chant, mind wipe, the duck), on its own thread so a
///         blocked step can never hold up the hang report or the step below.</item>
///   <item>The ordinary end is queued at Send priority (<see cref="LockdownService.Deactivate"/>, which gives back the
///         player's own panic key and Strict Lock, then the panic key's stop pass), so a thread that comes back ends
///         the Lockdown the normal way before anything else it had queued.</item>
///   <item>If the thread has still not answered <see cref="KillAfterMs"/> later, the process ends, through the lock
///         card dead-man's switch's kill (<see cref="LockCardDeadManSwitch.ProcessKill"/>): the frozen windows a
///         Lockdown leaves over the desktop (a fullscreen video, a lock card) are painted by the hung process and
///         nothing but its end takes them away, and the video's own sound stops with it. The next launch's
///         <see cref="LockdownService.RecoverIfNeeded"/> restores the panic key and Strict Lock from the recovery
///         file (fail open), and nothing starts a Lockdown again on its own.</item>
/// </list>
/// The panic key, the 6-blink stop, the voice panic and the exit phrase are untouched: this only adds a way out.
/// </summary>
internal sealed class LockdownFailSafe
{
    /// <summary>How long the UI thread may stay silent during a Lockdown (owner's pick).</summary>
    internal const int SilenceMs = 15_000;
    /// <summary>Still silent this long after the teardown: the process ends so nothing stays painted over the desktop.</summary>
    internal const int KillAfterMs = 5_000;
    internal const string KillMessage = "Lockdown fail-safe: UI thread wedged during a Lockdown";

    internal Func<bool> LockdownRunning { get; set; } = () => LockdownService.Current?.IsActive == true;
    internal Func<bool> Exiting { get; set; } = () => App.IsExiting;
    internal Action Teardown { get; set; } = () => PanicWatchdog.RunFallback("Lockdown fail-safe");
    internal Action<Action> PostRecovery { get; set; } = a => Dispatcher.UIThread.Post(a, DispatcherPriority.Send);
    internal Action EndLockdown { get; set; } = () => LockdownService.Current?.Deactivate();
    internal Action StopEverything { get; set; } = () => Views.Windows.PanicSurfaces.StopAll("lockdown fail-safe");
    internal Action<Action> RunOffThread { get; set; } = work =>
        new Thread(() => work()) { IsBackground = true, Name = "LockdownFailSafe" }.Start();
    internal Action<int> Sleep { get; set; } = Thread.Sleep;
    internal Action<string> Kill { get; set; } = m => LockCardDeadManSwitch.ProcessKill(m);

    private int _fired;
    private volatile bool _answered;

    /// <summary>The fail-safe already went for this hang.</summary>
    internal bool Fired => Volatile.Read(ref _fired) == 1;

    /// <summary>The watchdog's first verdict lands 13 to 15 s into a hang: during a Lockdown it waits for the full
    /// <see cref="SilenceMs"/> and measures again, so the fail-safe goes at 15 s rather than after the report.</summary>
    internal bool WantsFullSilence(long silenceMs, bool started) =>
        started && silenceMs < SilenceMs && !Fired && Running();

    /// <summary>One hung verdict from the watchdog thread (after its grace re-check). True when the fail-safe went.
    /// <paramref name="lastBeat"/> reads the watchdog's last heartbeat, so an answer after the fire spares the process.</summary>
    internal bool OnHung(long silenceMs, bool started, Func<long> lastBeat)
    {
        // Startup has its own 120 s budget and no Lockdown can run before it ends (the next launch never resumes one).
        if (!started || silenceMs < SilenceMs || Exiting() || !Running()) return false;
        if (Interlocked.Exchange(ref _fired, 1) == 1) return false;
        _answered = false;
        long beatAtFire = lastBeat();
        try
        {
            Log.Error("[WATCHDOG] Lockdown fail-safe: the UI thread has been silent for {Sec:F0}s during a Lockdown - stopping everything and ending the Lockdown",
                silenceMs / 1000.0);
            VideoDiag.Log("WATCHDOG", $"Lockdown fail-safe: UI thread silent {silenceMs / 1000.0:F0}s during a Lockdown - stopping everything");
        }
        catch { }
        RunOffThread(() => Guard("teardown", Teardown));
        try { PostRecovery(Recover); }
        catch (Exception ex) { try { Log.Warning(ex, "[WATCHDOG] Lockdown fail-safe: the recovery could not be queued"); } catch { } }
        RunOffThread(() =>
        {
            Sleep(KillAfterMs);
            if (_answered || lastBeat() != beatAtFire || Exiting())
            {
                try { Log.Warning("[WATCHDOG] Lockdown fail-safe: the UI thread answered, the app keeps running"); } catch { }
                return;
            }
            try { Log.Fatal("[WATCHDOG] Lockdown fail-safe: the UI thread is still wedged - ending the process so the screen is freed"); } catch { }
            Kill(KillMessage);
        });
        return true;
    }

    /// <summary>A healthy verdict: the next hang is a new episode.</summary>
    internal void OnHealthy() => Volatile.Write(ref _fired, 0);

    /// <summary>On the UI thread, the moment it is back: the ordinary end of the Lockdown, then the stop pass.</summary>
    private void Recover()
    {
        _answered = true;
        Guard("end the Lockdown", EndLockdown);
        Guard("stop everything", StopEverything);
    }

    private bool Running()
    {
        try { return LockdownRunning(); }
        catch { return false; }
    }

    private static void Guard(string step, Action action)
    {
        try { action(); }
        catch (Exception ex) { try { Log.Warning("[WATCHDOG] Lockdown fail-safe: {Step} failed: {E}", step, ex.Message); } catch { } }
    }
}
