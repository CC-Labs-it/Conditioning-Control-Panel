using System;
using System.Diagnostics;
using System.Threading;
using Avalonia.Threading;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

// An opt-in probe independent of the compositor. One pending callback at a time
// keeps a blocked dispatcher from accumulating more work during a long freeze.
internal static class LinuxPerf
{
    internal static IDisposable? Start()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("CCP_LINUX_PERF") != "1")
            return null;

        int pending = 0;
        var previous = Stopwatch.GetTimestamp();
        var cpu = Environment.CpuUsage.TotalTime;
        return new Timer(_ =>
        {
            if (Interlocked.Exchange(ref pending, 1) != 0) return;
            var posted = Stopwatch.GetTimestamp();
            Dispatcher.UIThread.Post(() =>
            {
                var now = Stopwatch.GetTimestamp();
                try
                {
                    var used = Environment.CpuUsage.TotalTime;
                    var percent = 100 * (used - cpu).TotalSeconds / Stopwatch.GetElapsedTime(previous, now).TotalSeconds;
                    Log.Information("[LinuxPerf] UI wait={Delay:F0} ms, CPU={Cpu:F1}% of one core, RSS={Rss} MiB",
                        Stopwatch.GetElapsedTime(posted, now).TotalMilliseconds, percent, Environment.WorkingSet / 1048576);
                    previous = now;
                    cpu = used;
                }
                finally { Volatile.Write(ref pending, 0); }
            }, DispatcherPriority.Input);
        }, null, 2000, 2000);
    }
}
