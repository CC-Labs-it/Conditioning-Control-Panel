using System;
using System.Threading;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// Review Y7 (row B29): a fail-fast exit (the lock card dead-man's switch, the Lockdown fail-safe) or a crash that
/// ends the process sent no last stop to the toys, and a Lovense level has no watchdog of its own. One bounded attempt:
/// the stop runs on its own background thread and the caller waits at most <see cref="LimitMs"/>, so a stop that
/// hangs or throws can never hold up, block or break the exit. Safe from any thread.
/// </summary>
internal static class ToyLastStop
{
    internal const int LimitMs = 500;

    /// <summary>The remote loop ends and the mixer's exit stop runs (it zeroes every layer, refuses any later
    /// drive and tells every provider to stop).</summary>
    private static void StopToys()
    {
        try { RemoteCommands.StopHaptics(); } catch { }
        CoreHaptics.Service?.ShutdownStop();
    }

    /// <summary>The one last stop, bounded by <see cref="LimitMs"/>. Never throws.</summary>
    internal static void Run() => TryStop(StopToys, LimitMs);

    /// <summary>Runs <paramref name="stop"/> on a background thread and waits at most <paramref name="limitMs"/>.
    /// True when it finished in time. Never throws, whatever the stop does.</summary>
    internal static bool TryStop(Action stop, int limitMs)
    {
        try
        {
            var done = new Thread(() => { try { stop(); } catch { } })
            { IsBackground = true, Name = "CCP toy last stop" };
            done.Start();
            return done.Join(Math.Max(0, limitMs));
        }
        catch { return false; }
    }
}
