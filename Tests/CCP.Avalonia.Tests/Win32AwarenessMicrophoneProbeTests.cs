using System;
using System.Diagnostics;
using System.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

public class Win32AwarenessMicrophoneProbeTests
{
    [Fact]
    public void SweepResultIsCachedForFiveSeconds()
    {
        int calls = 0;
        var probe = new Win32AwarenessMicrophoneProbe(() => ++calls == 1, work => work());
        var now = new DateTime(2026, 1, 1);
        Assert.True(probe.IsInUse(now));
        Assert.True(probe.IsInUse(now.AddSeconds(4.999)));
        Assert.Equal(1, calls);
        Assert.False(probe.IsInUse(now.AddSeconds(5)));
        Assert.Equal(2, calls);
    }

    /// <summary>Preview bug 37: the awareness poll asks on the UI thread, and a capture-endpoint sweep that hangs
    /// while an audio device changes state used to hang the UI thread with it (3 to 5.6 s on SOD's machine). The
    /// caller now gets the last finished answer at once, and a hung sweep is never joined by a second one.</summary>
    [Fact]
    public void ASweepThatHangsNeverHoldsTheCaller()
    {
        using var release = new ManualResetEventSlim(false);
        int calls = 0;
        var probe = new Win32AwarenessMicrophoneProbe(() => { Interlocked.Increment(ref calls); release.Wait(TimeSpan.FromSeconds(10)); return true; });
        var now = new DateTime(2026, 1, 1);
        try
        {
            var clock = Stopwatch.StartNew();
            Assert.False(probe.IsInUse(now));                       // nothing known yet, answered at once
            Assert.False(probe.IsInUse(now.AddSeconds(6)));         // past the cache, the sweep still hangs
            Assert.True(clock.ElapsedMilliseconds < 2_000, $"the caller waited {clock.ElapsedMilliseconds} ms");
            SpinWait.SpinUntil(() => Volatile.Read(ref calls) == 1, 2_000);
            Assert.Equal(1, Volatile.Read(ref calls));                // no second sweep piled on the hung one
        }
        finally { release.Set(); }
        Assert.True(SpinWait.SpinUntil(() => probe.IsInUse(now.AddSeconds(4)), 5_000));   // the finished answer arrives; still inside the cache, so no new sweep may start
        Assert.Equal(1, Volatile.Read(ref calls));
    }

    [Fact]
    public void NativeSweepIsSafeOnWindows()
    {
        if (OperatingSystem.IsWindows()) _ = new Win32AwarenessMicrophoneProbe().IsInUse(DateTime.Now);
    }
}
