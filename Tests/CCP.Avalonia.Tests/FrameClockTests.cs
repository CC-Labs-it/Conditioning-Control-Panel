using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// IMPORTED from trunk. The FrameClock twin (WPF Controls/FrameClock.cs): frame-locked, skip-to-interval, 30 fps by
/// default, one source per window that stops asking for frames when nobody listens.
/// </summary>
public sealed class FrameClockTests
{
    private static (FrameClock Clock, FakeFrames Frames, List<TimeSpan> Ticks) Make(double intervalMs = 33)
    {
        var frames = new FakeFrames();
        var clock = new FrameClock(frames) { Interval = TimeSpan.FromMilliseconds(intervalMs) };
        var ticks = new List<TimeSpan>();
        var sw = TimeSpan.Zero;
        frames.Subscribe(t => sw = t);   // first subscriber records the frame time the clock saw
        clock.Tick += (_, _) => ticks.Add(sw);
        return (clock, frames, ticks);
    }

    [Theory]
    [InlineData(60, 30, 30)]     // every second frame
    [InlineData(30, 30, 30)]     // every frame
    [InlineData(120, 30, 30)]    // every fourth frame
    [InlineData(144, 28, 29)]    // every fifth frame (34.7 ms): 28.8/s, never faster than asked
    [InlineData(75, 25, 25)]     // every third frame (40 ms)
    public void HoldsThirtyFpsOnWholeFrames(double hz, int min, int max)
    {
        var (clock, frames, ticks) = Make();
        clock.Start();
        frames.Run(hz, 1.0);
        Assert.InRange(ticks.Count, min, max);

        // Skip-to-interval: every gap is a whole number of frames, and all gaps are equal, which is
        // the point of the clock (a free-running 33 ms timer on 60 Hz alternates 1 and 2 frames).
        var gaps = ticks.Zip(ticks.Skip(1), (a, b) => (b - a).TotalMilliseconds).ToArray();
        double frame = 1000.0 / hz;
        Assert.All(gaps, g => Assert.Equal(Math.Round(g / frame), g / frame, 3));
        Assert.Single(gaps.Select(g => Math.Round(g, 3)).Distinct());
    }

    [Fact]
    public void SlackTakesAFrameAFewMsEarly()
    {
        var (clock, frames, ticks) = Make();
        clock.Start();
        frames.Frame(TimeSpan.FromMilliseconds(100));
        frames.Frame(TimeSpan.FromMilliseconds(129));   // 29 ms = 33 - 4 slack: due
        frames.Frame(TimeSpan.FromMilliseconds(157));   // 28 ms: not yet
        frames.Frame(TimeSpan.FromMilliseconds(158.5)); // 29.5 ms: due
        Assert.Equal(new[] { 100.0, 129.0, 158.5 }, ticks.Select(t => t.TotalMilliseconds));
    }

    [Fact]
    public void RepeatedFrameTimeTicksOnce()
    {
        var (clock, frames, ticks) = Make();
        clock.Start();
        frames.Frame(TimeSpan.FromMilliseconds(50));
        frames.Frame(TimeSpan.FromMilliseconds(50));
        Assert.Single(ticks);
    }

    [Fact]
    public void StopLeavesTheSourceAndStartRearmsFresh()
    {
        var (clock, frames, ticks) = Make();
        Assert.False(clock.IsEnabled);
        Assert.Equal(1, frames.Count);            // only the recorder
        clock.Start();
        clock.Start();                            // idempotent
        Assert.Equal(2, frames.Count);
        frames.Frame(TimeSpan.FromMilliseconds(10));
        clock.Stop();
        Assert.False(clock.IsEnabled);
        Assert.Equal(1, frames.Count);
        frames.Frame(TimeSpan.FromMilliseconds(100));
        Assert.Single(ticks);

        // A restart ticks on its first frame even 1 ms after the last tick: the gate was reset.
        clock.Start();
        frames.Frame(TimeSpan.FromMilliseconds(11));
        Assert.Equal(2, ticks.Count);
    }

    [Fact]
    public void IntervalFollowsTheTierRate()
    {
        var (clock, frames, ticks) = Make(1000.0 / 24);   // Balanced tier: 24 fps
        clock.Start();
        frames.Run(60, 1.0);
        Assert.Equal(20, ticks.Count);                       // every third frame on 60 Hz
    }

    /// <summary>One headless frame: the compositor tick, then the jobs it posts (batch finished, render).</summary>
    private static void Pump()
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public Task WindowSourceIsSharedAndGoesIdleWhenNobodyListens() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

        var a = new Border();
        var b = new Border();
        var w = new Window { Width = 100, Height = 100, Content = new StackPanel { Children = { a, b } } };
        w.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var ca = new FrameClock(a) { Interval = TimeSpan.FromMilliseconds(1) };
            var cb = new FrameClock(b) { Interval = TimeSpan.FromMilliseconds(1) };
            int ta = 0, tb = 0;
            // Each tick repaints, as every real subscriber does (FxSurface.Redraw): the composition
            // batch that repaint commits is what brings the next frame round in a headless run, where
            // MediaContext's 16 ms animation DispatcherTimer never fires.
            ca.Tick += (_, _) => { ta++; a.InvalidateVisual(); };
            cb.Tick += (_, _) => { tb++; b.InvalidateVisual(); };
            ca.Start();
            cb.Start();
            Assert.True(ca.IsFrameLocked, "a clock on a shown window must lock to its frames");

            var src = TopLevelFrameSource.For(w);
            Assert.Equal(2, src.SubscriberCount);   // one window source, two clocks
            Assert.True(src.IsRequesting);

            for (int i = 0; i < 5; i++) Pump();
            Assert.True(ta >= 3 && tb >= 3, $"window frames never reached the clocks (a={ta}, b={tb})");

            ca.Stop();
            cb.Stop();
            Assert.Equal(0, src.SubscriberCount);
            for (int i = 0; i < 3; i++) Pump();
            Assert.False(src.IsRequesting, "the window kept asking for frames with no clock listening");
            int before = ta;
            Pump();
            Assert.Equal(before, ta);
        }
        finally
        {
            w.Close();
        }
        return Task.CompletedTask;
    });

    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    [Fact]
    public Task ParkedSourceRequestsNoFramesBetweenBeatsAndResumesOnTheBeat() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var a = new Border();
        var w = new Window { Width = 100, Height = 100, Content = a };
        w.Show();
        var clock = new FrameClock(a) { Interval = TimeSpan.FromMilliseconds(150) };
        try
        {
            Dispatcher.UIThread.RunJobs();
            int ticks = 0;
            clock.Tick += (_, _) => { ticks++; a.InvalidateVisual(); };
            clock.Start();
            var src = TopLevelFrameSource.For(w);
            Pump();
            Assert.Equal(1, ticks);
            // Between beats the source waits on a one-shot timer, not on frames (a 360 Hz loop asked for every one).
            Assert.True(src.IsParked, "a clock between beats must park");
            Assert.False(src.IsRequesting, "a parked source must not hold a frame request");
            for (int i = 0; i < 5; i++)
            {
                Pump();
                Assert.False(src.IsRequesting, "a parked source asked for a frame between beats");
            }
            Assert.Equal(1, ticks);

            // On the beat the timer asks for the frame again, not before it, and the clock ticks on that frame.
            // The timer is armed for the beat (150 ms less the 4 ms gate slack, plus 1 ms), never for the next frame.
            Assert.InRange(src.ParkTimer!.Interval.TotalMilliseconds, 140, 150);
            Thread.Sleep(160);   // blocking: nothing else may bring a frame round meanwhile
            Assert.False(src.IsRequesting);
            // Headless MainLoop never fires DispatcherTimers, so fire the due one by hand (CompanionBarkHeadTests).
            typeof(DispatcherTimer).GetMethod("Promote", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .Invoke(src.ParkTimer, null);
            Dispatcher.UIThread.RunJobs();
            // RunJobs may already render the requested frame when an earlier test left a render pass queued.
            if (ticks == 1)
            {
                Assert.True(src.IsRequesting, "the park timer did not bring the next beat round");
                Pump();
            }
            Assert.Equal(2, ticks);
        }
        finally
        {
            clock.Stop();
            w.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ClockOnAHiddenDetachedOrMinimisedOwnerStopsTicking() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var a = new Border { Width = 10, Height = 10 };
        var panel = new StackPanel { Children = { a } };
        var w = new Window { Width = 100, Height = 100, Content = panel };
        w.Show();
        var clock = new FrameClock(a) { Interval = TimeSpan.FromMilliseconds(1) };   // never parks: only the gate stops it
        try
        {
            Dispatcher.UIThread.RunJobs();
            int ticks = 0;
            clock.Tick += (_, _) => { ticks++; a.InvalidateVisual(); };
            clock.Start();
            var src = TopLevelFrameSource.For(w);

            void Stopped(string why)
            {
                for (int i = 0; i < 3; i++) Pump();
                int at = ticks;
                for (int i = 0; i < 3; i++) Pump();
                Assert.Equal(at, ticks);
                Assert.True(src.IsAsleep, $"{why}: the source still waits on frames");
                Assert.False(src.IsRequesting, $"{why}: the source still holds a frame request");
                Assert.True(clock.IsEnabled, $"{why}: the gate must not stop the clock itself");
            }
            void Ticking(string why)
            {
                int at = ticks;
                for (int i = 0; i < 4; i++) Pump();
                Assert.True(ticks > at, $"{why}: the clock did not resume");
                Assert.False(src.IsAsleep);
            }

            Ticking("shown");
            a.IsVisible = false;
            Stopped("hidden");
            a.IsVisible = true;
            Ticking("shown again");

            panel.IsVisible = false;   // a hidden tab: the ancestor, not the owner
            Stopped("ancestor hidden");
            panel.IsVisible = true;
            Ticking("ancestor shown");

            panel.Children.Remove(a);
            Stopped("detached");
            panel.Children.Add(a);
            Ticking("attached again");

            w.WindowState = WindowState.Minimized;
            Stopped("minimised");
            w.WindowState = WindowState.Normal;
            Ticking("restored");
        }
        finally
        {
            clock.Stop();
            w.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task TwoWindowsShareOneBeatEpochAndParkTimer() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var a = new Border();
        var b = new Border();
        var wa = new Window { Width = 100, Height = 100, Content = a };
        var wb = new Window { Width = 100, Height = 100, Content = b };
        wa.Show();
        wb.Show();
        var ca = new FrameClock(a) { Interval = TimeSpan.FromMilliseconds(150) };
        var cb = new FrameClock(b) { Interval = TimeSpan.FromMilliseconds(150) };
        try
        {
            Dispatcher.UIThread.RunJobs();
            int ta = 0, tb = 0;
            ca.Tick += (_, _) => { ta++; a.InvalidateVisual(); };
            cb.Tick += (_, _) => { tb++; b.InvalidateVisual(); };
            ca.Start();
            Pump();
            Assert.Equal(1, ta);
            var srcA = TopLevelFrameSource.For(wa);
            Assert.True(srcA.IsParked);
            var sharedTimer = srcA.ParkTimer;
            Assert.NotNull(sharedTimer);

            // Second window starts mid-beat: joins the same shared timer rather than creating an out-of-phase one.
            cb.Start();
            Pump();
            var srcB = TopLevelFrameSource.For(wb);
            Assert.True(srcB.IsParked);
            Assert.Same(sharedTimer, srcB.ParkTimer);

            Thread.Sleep(160);
            typeof(DispatcherTimer).GetMethod("Promote", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .Invoke(sharedTimer, null);
            Dispatcher.UIThread.RunJobs();
            if (ta == 1 || tb == 0) Pump();
            Assert.Equal(2, ta);
            Assert.True(tb >= 1, $"second window did not wake in phase (tb={tb})");

            ca.Stop();
            cb.Stop();
            Assert.False(srcA.IsParked);
            Assert.False(srcB.IsParked);
            Assert.False(sharedTimer!.IsEnabled);
        }
        finally
        {
            ca.Stop();
            cb.Stop();
            wa.Close();
            wb.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task LateSubscribeAfterCloseDoesNotRootOrParkSource() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        TopLevelFrameSource.ResetSharedBeatsForTests();
        var a = new Border();
        var w = new Window { Width = 100, Height = 100, Content = a };
        w.Show();
        var clock = new FrameClock(a) { Interval = TimeSpan.FromMilliseconds(150) };
        try
        {
            Dispatcher.UIThread.RunJobs();
            clock.Start();
            Pump();
            var src = TopLevelFrameSource.For(w);
            Assert.True(src.IsParked || src.IsRequesting);
            w.Close();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(0, src.SubscriberCount);
            Assert.False(src.IsRequesting);
            Assert.False(src.IsParked);
            Assert.Equal(0, TopLevelFrameSource.ActiveSourceCountForTests);

            // Late subscribe on an already-closed source must be ignored without rooting or parking.
            Action<TimeSpan> late = _ => { };
            src.Subscribe(late);
            Assert.Equal(0, src.SubscriberCount);
            Assert.False(src.IsRequesting);
            Assert.False(src.IsParked);
            Assert.Equal(0, TopLevelFrameSource.ActiveSourceCountForTests);

            // Fresh TopLevelFrameSource.For on a window already closed must also stay closed.
            var w2 = new Window { Width = 100, Height = 100 };
            w2.Show();
            w2.Close();
            Dispatcher.UIThread.RunJobs();
            var src2 = TopLevelFrameSource.For(w2);
            src2.Subscribe(late);
            Assert.Equal(0, src2.SubscriberCount);
            Assert.False(src2.IsRequesting);
            Assert.False(src2.IsParked);
            Assert.Equal(0, TopLevelFrameSource.ActiveSourceCountForTests);
        }
        finally
        {
            clock.Stop();
            w.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task SharedBeatWakeExceptionDoesNotStrandOtherWindows() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        TopLevelFrameSource.ResetSharedBeatsForTests();
        var a = new Border();
        var b = new Border();
        var wa = new Window { Width = 100, Height = 100, Content = a };
        var wb = new Window { Width = 100, Height = 100, Content = b };
        wa.Show();
        wb.Show();
        var ca = new FrameClock(a) { Interval = TimeSpan.FromMilliseconds(150) };
        var cb = new FrameClock(b) { Interval = TimeSpan.FromMilliseconds(150) };
        try
        {
            Dispatcher.UIThread.RunJobs();
            int tb = 0;
            ca.Tick += (_, _) => a.InvalidateVisual();
            cb.Tick += (_, _) => { tb++; b.InvalidateVisual(); };
            ca.Start();
            Pump();
            cb.Start();
            Pump();
            var srcA = TopLevelFrameSource.For(wa);
            var srcB = TopLevelFrameSource.For(wb);
            Assert.True(srcA.IsParked);
            Assert.True(srcB.IsParked);
            var sharedTimer = srcA.ParkTimer!;
            Assert.Same(sharedTimer, srcB.ParkTimer);

            int wakeCalls = 0;
            srcA.RequestFrameOverride = (_, _) => { wakeCalls++; throw new InvalidOperationException("boom"); };
            int tbBefore = tb;
            Thread.Sleep(160);
            typeof(DispatcherTimer).GetMethod("Promote", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .Invoke(sharedTimer, null);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(1, wakeCalls);
            Assert.False(srcA.IsParked);
            Assert.False(srcA.IsRequesting);
            if (tb == tbBefore)
            {
                Assert.False(srcB.IsParked);
                Assert.True(srcB.IsRequesting, "second window must still be woken when first throws");
                Pump();
            }
            Assert.True(tb > tbBefore, "second window did not tick after first window threw on wake");
        }
        finally
        {
            ca.Stop();
            cb.Stop();
            wa.Close();
            wb.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task SharedBeatParkPreservesEarlierDueAndRearmsOnEarlierDue() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var wa = new Window { Width = 100, Height = 100 };
        var wb = new Window { Width = 100, Height = 100 };
        wa.Show();
        wb.Show();
        var beat = new TopLevelFrameSource.SharedBeat(TimeSpan.FromMilliseconds(150));
        try
        {
            var srcA = TopLevelFrameSource.For(wa);
            var srcB = TopLevelFrameSource.For(wb);

            beat.Park(srcA, TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(100));
            Assert.Equal(TimeSpan.FromMilliseconds(200), beat.TargetDue);
            Assert.True(beat.Timer!.IsEnabled);
            Assert.Equal(TimeSpan.FromMilliseconds(100), beat.Timer.Interval);

            // Parking with a later due must keep the earlier timer and TargetDue intact.
            beat.Park(srcB, TimeSpan.FromMilliseconds(260), TimeSpan.FromMilliseconds(160));
            Assert.Equal(TimeSpan.FromMilliseconds(200), beat.TargetDue);
            Assert.True(beat.Timer.IsEnabled);
            Assert.Equal(TimeSpan.FromMilliseconds(100), beat.Timer.Interval);

            // Parking with an earlier due stops and re-arms the timer for the earlier wake.
            beat.Park(srcB, TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(50));
            Assert.Equal(TimeSpan.FromMilliseconds(150), beat.TargetDue);
            Assert.True(beat.Timer.IsEnabled);
            Assert.Equal(TimeSpan.FromMilliseconds(50), beat.Timer.Interval);
        }
        finally
        {
            beat.Stop();
            wa.Close();
            wb.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task DetachedOwnerFallsBackToTheDispatcherPump() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var clock = new FrameClock(new Border());
        clock.Start();
        try
        {
            Assert.True(clock.IsEnabled);
            Assert.False(clock.IsFrameLocked);
        }
        finally { clock.Stop(); }
        return Task.CompletedTask;
    });
}
