using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

// Every case owns its clock, queue and preference. No process settings, dispatcher
// or shared UiMotionPreference.OsProbe overrides are needed.
public sealed class MacSystemMotionTests
{
    private sealed class Desktop
    {
        internal long Now;
        internal bool Main = true, Window = true, Accept = true, Throw;
        internal bool? Reduce;
        internal int WindowChecks, Reads;
        internal readonly ConcurrentQueue<Action> Pending = new();
        internal readonly MacSystemMotion Motion;

        internal Desktop()
        {
            Motion = new(() => Now, () => Main,
                action =>
                {
                    if (!Accept) return false;
                    Pending.Enqueue(action);
                    return true;
                },
                () => { Interlocked.Increment(ref WindowChecks); return Window; },
                () =>
                {
                    Interlocked.Increment(ref Reads);
                    if (Throw) throw new InvalidOperationException();
                    return Reduce;
                });
        }

        internal bool Enabled => Motion.AnimationsEnabled;
    }

    [Theory]
    [InlineData("NSWindow", true)]
    [InlineData("NSVIEW", true)]
    [InlineData("Headless", false)]
    [InlineData("HWND", false)]
    [InlineData("XID", false)]
    [InlineData(null, false)]
    public void OnlyAnAppKitHandleIdentifiesTheDesktop(string? descriptor, bool expected)
    {
        Assert.Equal(expected, MacSystemMotion.MacHandle(1, descriptor));
        Assert.False(MacSystemMotion.MacHandle(0, descriptor));
    }

    [Fact]
    public void RenderingWithoutAnAppKitWindowKeepsTheOriginalFallback()
    {
        var desktop = new Desktop { Window = false, Reduce = true };
        Assert.True(desktop.Enabled);
        Assert.Equal(0, desktop.Reads);
        desktop.Window = true; // First real layout in the same tick.
        Assert.False(desktop.Enabled);
        desktop.Window = false;
        desktop.Now += 1000;
        Assert.False(desktop.Enabled);
        Assert.Equal(1, desktop.Reads);
    }

    [Fact]
    public void InitialMissOnTheLiveDesktopWaitsForAConfirmedPreference()
    {
        var desktop = new Desktop();
        Assert.False(desktop.Enabled);
        desktop.Reduce = false;
        desktop.Now = 999;
        for (int i = 0; i < 100; ++i) Assert.False(desktop.Enabled);
        Assert.Equal(1, desktop.Reads);
        desktop.Now = 1000;
        Assert.True(desktop.Enabled);
        desktop.Reduce = true;
        desktop.Now = 2000;
        Assert.False(desktop.Enabled);
        Assert.Equal(3, desktop.Reads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailureAndMissingValuesRetainTheLastGoodSample(bool reduce)
    {
        var desktop = new Desktop { Reduce = reduce };
        Assert.Equal(!reduce, desktop.Enabled);
        desktop.Throw = true;
        desktop.Now += 1000;
        Assert.Equal(!reduce, desktop.Enabled);
        desktop.Throw = false;
        desktop.Reduce = null;
        desktop.Now += 1000;
        Assert.Equal(!reduce, desktop.Enabled);
        desktop.Reduce = !reduce;
        desktop.Now += 1000;
        Assert.Equal(reduce, desktop.Enabled);
        Assert.Equal(4, desktop.Reads);
    }

    [Fact]
    public void ConcurrentReadersShareOnePostAndNeverWaitOrReadOnAWorker()
    {
        var desktop = new Desktop { Reduce = true };
        Assert.False(desktop.Enabled);
        desktop.Main = false;
        desktop.Reduce = false;
        desktop.Now += 1000;
        Parallel.For(0, 64, _ => Assert.False(desktop.Enabled));
        Assert.Single(desktop.Pending);
        Assert.Equal(1, desktop.WindowChecks);
        Assert.Equal(1, desktop.Reads);

        Assert.True(desktop.Pending.TryDequeue(out var callback));
        Assert.NotNull(callback);
        desktop.Main = true;
        callback();
        Assert.True(desktop.Enabled);
        Assert.Equal(2, desktop.Reads);
        Assert.Empty(desktop.Pending);
    }

    [Fact]
    public void WrongThreadCallbackAndRejectedPostKeepTheCapUntilRecovery()
    {
        var desktop = new Desktop { Reduce = true };
        Assert.False(desktop.Enabled);
        desktop.Main = false;
        desktop.Reduce = false;
        desktop.Now += 1000;
        Assert.False(desktop.Enabled);
        Assert.True(desktop.Pending.TryDequeue(out var callback));
        Assert.NotNull(callback);
        callback();
        desktop.Now += 1000;
        desktop.Accept = false;
        Assert.False(desktop.Enabled);
        Assert.Empty(desktop.Pending);
        Assert.Equal(1, desktop.WindowChecks);
        Assert.Equal(1, desktop.Reads);
        desktop.Main = true;
        desktop.Now += 1000;
        Assert.True(desktop.Enabled);
        Assert.Equal(2, desktop.Reads);
    }

    [Theory]
    [InlineData(MotionLevel.Off, false, false, MotionLevel.Off)]
    [InlineData(MotionLevel.Off, true, true, MotionLevel.Off)]
    [InlineData(MotionLevel.Reduced, false, false, MotionLevel.Reduced)]
    [InlineData(MotionLevel.Full, false, true, MotionLevel.Reduced)]
    [InlineData(MotionLevel.Full, true, false, MotionLevel.Reduced)]
    [InlineData(MotionLevel.Full, false, false, MotionLevel.Full)]
    public void TheMacReadingCanOnlyLimitTheChosenLevel(MotionLevel chosen, bool reduce, bool gentle, MotionLevel expected)
    {
        var desktop = new Desktop { Reduce = reduce };
        Assert.Equal(expected, UiMotionPreference.ResolveLevel(chosen, desktop.Enabled, gentle));
    }
}
