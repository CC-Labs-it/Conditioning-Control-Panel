using System;
using System.Diagnostics;
using System.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Review Y7 (row B29): the last stop a fail-fast exit or a terminating crash makes for the toys is one bounded
/// attempt. A stop that hangs returns within the limit, a stop that throws is swallowed, and a quick stop runs.
/// Stand-in stops only: no toy, no haptics service.
/// </summary>
public sealed class ToyLastStopTests
{
    [Fact]
    public void A_stop_that_hangs_returns_within_the_limit()
    {
        using var never = new ManualResetEventSlim(false);
        var clock = Stopwatch.StartNew();
        Assert.False(ToyLastStop.TryStop(() => never.Wait(), ToyLastStop.LimitMs));
        Assert.InRange(clock.ElapsedMilliseconds, 0, ToyLastStop.LimitMs + 400);
        never.Set();   // let the parked background thread end
    }

    [Fact]
    public void A_stop_that_throws_is_swallowed()
    {
        Assert.True(ToyLastStop.TryStop(() => throw new InvalidOperationException("toy gone"), ToyLastStop.LimitMs));
    }

    [Fact]
    public void A_quick_stop_runs_and_the_limit_is_short()
    {
        var ran = 0;
        Assert.True(ToyLastStop.TryStop(() => Interlocked.Increment(ref ran), ToyLastStop.LimitMs));
        Assert.Equal(1, ran);
        Assert.InRange(ToyLastStop.LimitMs, 100, 1000);
    }
}
