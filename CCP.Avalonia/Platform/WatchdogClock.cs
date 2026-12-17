using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>Milliseconds while the machine is awake. Preserve every millisecond of unresponsiveness
/// across suspend, including when a watchdog thread itself is starved. Never infer sleep from a late poll.
/// All watchdog timestamps and reads use the same time base, including grace and fail-safe waits.</summary>
internal static class WatchdogClock
{
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool QueryUnbiasedInterruptTime(out ulong ticks);

    internal static long AwakeMs()
    {
        if (OperatingSystem.IsWindows() && QueryUnbiasedInterruptTime(out var ticks))
            return (long)(ticks / TimeSpan.TicksPerMillisecond);
        // Linux Stopwatch uses CLOCK_MONOTONIC, which excludes suspend.
        return (long)Stopwatch.GetElapsedTime(0).TotalMilliseconds;
    }
}
