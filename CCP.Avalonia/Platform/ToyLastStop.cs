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

    /// <summary>The mixer's exit stop runs first (it zeroes every layer, refuses any later drive and tells every
    /// provider to stop), then the remote loop ends. Row C4: each in its own try and in this order, so a frozen or
    /// crashing thread that holds the remote driver's lock cannot keep the mixer stop from starting.</summary>
    private static void StopToys()
    {
        try { CoreHaptics.Service?.ShutdownStop(); } catch { }
        try { RemoteCommands.StopHaptics(); } catch { }
    }

    /// <summary>The stop <see cref="Run"/> and <see cref="Begin()"/> make. Tests swap it.</summary>
    internal static Action Stop { get; set; } = StopToys;

    /// <summary>The one last stop, bounded by <see cref="LimitMs"/>. Never throws.</summary>
    internal static void Run() => Begin().Finish();

    /// <summary>Row C45: STARTS the one last stop on its own background thread and returns at once, so the caller
    /// can write its crash report while the toys stop; <see cref="Pending.Finish"/> then waits for what is left of
    /// <see cref="LimitMs"/>. Row C60: the stop and the report run side by side, so a native fault inside a
    /// provider's stop can end the process in the middle of the report's write, which the old order (report, then
    /// stop) could not; the toys are never worse off, only the report can be lost. The toys come first on purpose:
    /// a level left on a body costs more than a missing report. Never throws.</summary>
    internal static Pending Begin() => Begin(Stop, () => LibVlcAudio.Instance?.RestoreDucksForBackstop(LimitMs));

    internal static Pending Begin(Action stop, Action? restore = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        static Thread? Start(Action work, string name)
        {
            try
            {
                var thread = new Thread(() => { try { work(); } catch { } })
                { IsBackground = true, Name = name };
                thread.Start();
                return thread;
            }
            catch { return null; }
        }
        var toys = Start(stop, "CCP toy last stop");
        var volume = restore == null ? null : Start(restore, "CCP last volume restore");
        return new Pending(toys, volume, clock);
    }

    /// <summary>A last stop that <see cref="Begin()"/> started.</summary>
    internal sealed class Pending
    {
        private readonly Thread? _thread;
        private readonly System.Diagnostics.Stopwatch _clock;

        private readonly Thread? _volume;
        internal Pending(Thread? thread, Thread? volume, System.Diagnostics.Stopwatch clock)
        { _thread = thread; _volume = volume; _clock = clock; }

        /// <summary>Waits for what is left of <paramref name="limitMs"/> since the stop started. True when the stop
        /// finished in time. Never throws.</summary>
        internal bool Finish(int limitMs = LimitMs)
        {
            try
            {
                int Remaining() => (int)Math.Max(0, limitMs - _clock.ElapsedMilliseconds);
                var stopped = _thread != null && _thread.Join(Remaining());
                _volume?.Join(Remaining());
                return stopped;
            }
            catch { return false; }
        }
    }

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
