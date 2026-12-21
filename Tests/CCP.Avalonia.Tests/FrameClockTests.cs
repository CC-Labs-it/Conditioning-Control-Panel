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
        var w = new Window { Width = 100, Height = 100, Content = a, ShowActivated = false };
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
        var w = new Window { Width = 100, Height = 100, Content = a, ShowActivated = false };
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

    [Fact]
    public Task Harmonic66MsClockCoalescesOntoActive33MsSharedBeat() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        TopLevelFrameSource.ResetSharedBeatsForTests();
        var a = new Border();
        var b = new Border();
        var wa = new Window { Width = 100, Height = 100, Content = a };
        var wb = new Window { Width = 100, Height = 100, Content = b };
        wa.Show();
        wb.Show();
        var ca = new FrameClock(a) { Interval = TimeSpan.FromMilliseconds(33) };
        var cb = new FrameClock(b) { Interval = TimeSpan.FromSeconds(1.0 / 15) };
        try
        {
            Dispatcher.UIThread.RunJobs();
            var srcA = TopLevelFrameSource.For(wa);
            var srcB = TopLevelFrameSource.For(wb);
            Action<TimeSpan>? pendingA = null;
            Action<TimeSpan>? pendingB = null;
            int reqA = 0, reqB = 0, ta = 0, tb = 0;
            srcA.RequestFrameOverride = (_, f) => { reqA++; pendingA = f; };
            srcB.RequestFrameOverride = (_, f) => { reqB++; pendingB = f; };
            ca.Tick += (_, _) => ta++;
            cb.Tick += (_, _) => tb++;

            void StepFrame(ref Action<TimeSpan>? pending, double ms)
            {
                var fn = pending;
                pending = null;
                fn?.Invoke(TimeSpan.FromMilliseconds(ms));
            }
            var promote = typeof(DispatcherTimer).GetMethod("Promote", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

            ca.Start();
            StepFrame(ref pendingA, 0);
            Assert.Equal(1, ta);
            Assert.True(srcA.IsParked);

            // Second window at 66.7 ms coalesces onto the active 33 ms SharedBeat rather than spawning a second beat.
            cb.Start();
            StepFrame(ref pendingB, 0);
            Assert.Equal(1, tb);
            Assert.True(srcB.IsParked);
            Assert.Equal(1, TopLevelFrameSource.SharedBeatCountForTests);
            Assert.Same(srcA.ParkTimer, srcB.ParkTimer);
            var sharedTimer = srcA.ParkTimer!;

            // Beat 1 (+33 ms): only the 33 ms window wakes; the 66.7 ms window stays parked with zero frame request.
            int reqBBefore = reqB;
            promote.Invoke(sharedTimer, null);
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(pendingA);
            Assert.Null(pendingB);
            Assert.Equal(reqBBefore, reqB);
            Assert.True(srcB.IsParked);
            StepFrame(ref pendingA, 33);
            Assert.Equal(2, ta);
            Assert.Equal(1, tb);

            // Beat 2 (+66 ms): both windows wake in lockstep on the exact same shared timer tick.
            promote.Invoke(sharedTimer, null);
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(pendingA);
            Assert.NotNull(pendingB);
            StepFrame(ref pendingA, 66);
            StepFrame(ref pendingB, 66);
            Assert.Equal(3, ta);
            Assert.Equal(2, tb);

            // Stopping the 33 ms window leaves the 66.7 ms window ticking cleanly at 15 Hz (never stranded).
            ca.Stop();
            Assert.True(srcB.IsParked);
            promote.Invoke(sharedTimer, null);
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(pendingB);
            StepFrame(ref pendingB, 132);
            Assert.Equal(3, tb);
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
    public Task WindowCadenceControlStepsDownTo15HzOnCalmIdleAndWakesOnInput() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        TopLevelFrameSource.ResetSharedBeatsForTests();
        var clockTime = new SteppedTime();
        TopLevelFrameSource.CadenceTime = clockTime;
        TopLevelFrameSource.CalmIdleAfter = TimeSpan.FromSeconds(5);

        var a = new Border();
        var w = new Window { Width = 100, Height = 100, Content = a, ShowActivated = false };
        w.Show();
        var clock = new FrameClock(a) { Interval = TimeSpan.FromSeconds(1.0 / 30) };
        try
        {
            Dispatcher.UIThread.RunJobs();
            var src = TopLevelFrameSource.For(w);
            src.EnableWindowCadenceControl();
            Assert.True(src.IsCadenceControlEnabled);

            Action<TimeSpan>? pending = null;
            int ticks = 0;
            src.RequestFrameOverride = (_, f) => pending = f;
            clock.Tick += (_, _) => ticks++;

            void Step(double ms)
            {
                var fn = pending;
                pending = null;
                fn?.Invoke(TimeSpan.FromMilliseconds(ms));
            }

            clock.Start();
            Step(0);
            Assert.Equal(1, ticks);
            Assert.False(src.IsCalmIdle);
            Assert.True(src.IsParked);
            Assert.InRange(src.ParkTimer!.Interval.TotalMilliseconds, 25, 35);

            // After 5 s without input, effective cadence steps down from 33 ms (30 Hz) to 66.7 ms (15 Hz).
            clockTime.Advance(TimeSpan.FromSeconds(5));
            Assert.True(src.IsCalmIdle);
            var promote = typeof(DispatcherTimer).GetMethod("Promote", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            promote.Invoke(src.ParkTimer!, null);
            Dispatcher.UIThread.RunJobs();
            Step(33);
            Assert.Equal(2, ticks);
            Assert.True(src.IsParked);
            Assert.InRange(src.ParkTimer!.Interval.TotalMilliseconds, 58, 70);

            // Next user input instantly leaves calm idle, unparks, and restores 30 Hz cadence.
            w.RaiseEvent(new global::Avalonia.Input.KeyEventArgs { RoutedEvent = global::Avalonia.Input.InputElement.KeyDownEvent, Key = global::Avalonia.Input.Key.A });
            Assert.False(src.IsCalmIdle);
            Assert.False(src.IsParked);
            Assert.True(src.IsRequesting);
            Assert.NotNull(pending);
            Step(66);
            Assert.Equal(3, ticks);
            Assert.True(src.IsParked);
            Assert.InRange(src.ParkTimer!.Interval.TotalMilliseconds, 25, 35);
        }
        finally
        {
            clock.Stop();
            w.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task WindowCadenceControlPausesUnfocusedAfterActivationAndIgnoresNeverActivatedHeadlessWindow() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        TopLevelFrameSource.ResetSharedBeatsForTests();
        var a = new Border();
        var w = new Window { Width = 100, Height = 100, Content = a, ShowActivated = false };
        w.Show();
        var clock = new FrameClock(a) { Interval = TimeSpan.FromMilliseconds(33), PauseWhenInactive = true };
        try
        {
            Dispatcher.UIThread.RunJobs();
            var src = TopLevelFrameSource.For(w);
            src.EnableWindowCadenceControl();

            Action<TimeSpan>? pending = null;
            int ticks = 0;
            src.RequestFrameOverride = (_, f) => pending = f;
            clock.Tick += (_, _) => ticks++;

            void Step(double ms)
            {
                var fn = pending;
                pending = null;
                fn?.Invoke(TimeSpan.FromMilliseconds(ms));
            }

            // Headless windows that are never activated stay unaffected even if deactivated is reported.
            src.SetWindowActive(false);
            Assert.False(src.IsUnfocusedPaused);
            clock.Start();
            Step(0);
            Assert.Equal(1, ticks);

            // Once activated, losing focus pauses the window source until reactivated.
            src.SetWindowActive(true);
            Assert.False(src.IsUnfocusedPaused);
            src.SetWindowActive(false);
            Assert.True(src.IsUnfocusedPaused);
            Assert.False(src.IsParked);
            Assert.False(src.IsRequesting);
            Assert.True(src.Gated(clock));
            Assert.Equal(TimeSpan.MaxValue, src.UntilNextBeat(TimeSpan.FromMilliseconds(100)));

            // Reactivation resumes immediately.
            src.SetWindowActive(true);
            Assert.False(src.IsUnfocusedPaused);
            Assert.True(src.IsRequesting);
            Assert.NotNull(pending);
            Step(100);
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
    public Task TopLevelClosedUnhooksWindowCadenceControlAndShellOptsIn() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        TopLevelFrameSource.ResetSharedBeatsForTests();
        var plain = new Window { Width = 100, Height = 100 };
        plain.Show();
        try
        {
            var plainSrc = TopLevelFrameSource.For(plain);
            Assert.False(plainSrc.IsCadenceControlEnabled);

            int EventCount(string name) =>
                (typeof(WindowBase).GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(plain) as Delegate)?.GetInvocationList().Length ?? 0;
            int activatedBefore = EventCount("Activated");
            int deactivatedBefore = EventCount("Deactivated");

            plainSrc.EnableWindowCadenceControl();
            Assert.True(plainSrc.IsCadenceControlEnabled);
            Assert.Equal(activatedBefore + 1, EventCount("Activated"));
            Assert.Equal(deactivatedBefore + 1, EventCount("Deactivated"));

            plain.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.False(plainSrc.IsCadenceControlEnabled);
            Assert.False(plainSrc.IsUnfocusedPaused);
            Assert.Equal(activatedBefore, EventCount("Activated"));
            Assert.Equal(deactivatedBefore, EventCount("Deactivated"));
            Assert.Equal(0, TopLevelFrameSource.ActiveSourceCountForTests);
        }
        finally { plain.Close(); }

        // Lane h8 (WPF 7.4.5 parity): MainShellWindow does NOT opt in. WPF never steps the panel's motion down while
        // the mouse rests and never freezes a visible panel's one-shots or marquee on focus loss; the loops WPF stops
        // on Deactivated ask IsActive themselves on this head too. A loop on the shell keeps its 30 fps beat when the
        // shell loses focus and after a long still mouse, and parks only when the shell is minimised.
        var clockTime = new SteppedTime();
        TopLevelFrameSource.CadenceTime = clockTime;
        var shell = new global::ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow();
        try
        {
            var shellSrc = TopLevelFrameSource.For(shell);
            Assert.False(shellSrc.IsCadenceControlEnabled);
            var host = new Border();
            shell.Content = host;
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(OperatingSystem.IsLinux(), shellSrc.WatchesPressure);
            Assert.False(shellSrc.IsCadenceControlEnabled);
            var loop = new global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop(host, _ => { });
            loop.Start();
            var clock = (FrameClock)typeof(global::ConditioningControlPanel.Avalonia.Helpers.BeatLoop)
                .GetField("_clock", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(loop)!;
            Assert.True(loop.IsTicking);
            shellSrc.SetWindowActive(true);
            shellSrc.SetWindowActive(false);                          // focus went to another app; the panel stays on screen
            clockTime.Advance(TimeSpan.FromSeconds(30));               // and the mouse has not moved for half a minute
            Assert.False(shellSrc.IsUnfocusedPaused);
            Assert.False(shellSrc.IsCalmIdle);
            Assert.False(shellSrc.Gated(clock));
            Assert.True(loop.IsTicking);
            Assert.Equal(TimeSpan.FromSeconds(1.0 / 30), loop.Interval);
            shell.WindowState = WindowState.Minimized;                 // minimised: WPF draws nothing, the loop parks
            Dispatcher.UIThread.RunJobs();
            Assert.True(loop.Parked);
            Assert.True(shellSrc.Gated(clock));
            loop.Stop();
            shell.MarkExitRequestedForTest();
            shell.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.False(shellSrc.IsCadenceControlEnabled);
            Assert.False(shellSrc.WatchesPressure);
        }
        finally
        {
            shell.MarkExitRequestedForTest();
            shell.Close();
            Dispatcher.UIThread.RunJobs();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Transient16MsAndOrphaned33MsBucketsNeverHijack30HzOr15HzBeats() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        TopLevelFrameSource.ResetSharedBeatsForTests();
        var a = new Border();
        var b = new Border();
        var c = new Border();
        var wa = new Window { Width = 100, Height = 100, Content = a };
        var wb = new Window { Width = 100, Height = 100, Content = b };
        var wc = new Window { Width = 100, Height = 100, Content = c };
        wa.Show();
        wb.Show();
        wc.Show();
        var c16 = new FrameClock(a) { Interval = TimeSpan.FromMilliseconds(16) };
        var c33 = new FrameClock(b) { Interval = TimeSpan.FromMilliseconds(33) };
        var c66 = new FrameClock(c) { Interval = TimeSpan.FromSeconds(1.0 / 15) };
        try
        {
            Dispatcher.UIThread.RunJobs();
            var srcA = TopLevelFrameSource.For(wa);
            var srcB = TopLevelFrameSource.For(wb);
            var srcC = TopLevelFrameSource.For(wc);
            Action<TimeSpan>? pendingA = null, pendingB = null, pendingC = null;
            int ta = 0, tb = 0, tc = 0;
            srcA.RequestFrameOverride = (_, f) => pendingA = f;
            srcB.RequestFrameOverride = (_, f) => pendingB = f;
            srcC.RequestFrameOverride = (_, f) => pendingC = f;
            c16.Tick += (_, _) => ta++;
            c33.Tick += (_, _) => tb++;
            c66.Tick += (_, _) => tc++;

            static void Step(ref Action<TimeSpan>? pending, double ms)
            {
                var fn = pending;
                pending = null;
                fn?.Invoke(TimeSpan.FromMilliseconds(ms));
            }

            // A transient 16 ms one-shot creates a 16 ms bucket, but must never hijack 30 Hz or 15 Hz beats.
            c16.Start();
            Step(ref pendingA, 0);
            Assert.Equal(1, ta);
            var timer16 = srcA.ParkTimer;
            c16.Stop();

            c33.Start();
            Step(ref pendingB, 0);
            Assert.Equal(1, tb);
            Assert.NotSame(timer16, srcB.ParkTimer);

            c66.Start();
            Step(ref pendingC, 0);
            Assert.Equal(1, tc);
            Assert.Same(srcB.ParkTimer, srcC.ParkTimer);
            var timer33 = srcB.ParkTimer;

            // Once 33 ms stops (leaving an orphaned 33 ms bucket while another window keeps ActiveSources alive),
            // a solo 66.7 ms clock must move to its own bucket and never skip its beat on an early frame.
            c16.Interval = TimeSpan.FromMilliseconds(50);
            c16.Start();
            Step(ref pendingA, 10);
            c33.Stop();

            // Early frame at 33 ms must not tick c66 and must not advance a fresh 66.7 ms bucket's gate.
            srcC.UntilNextBeat(TimeSpan.FromMilliseconds(33));
            Assert.False(srcC.BeatDue(c66, TimeSpan.FromMilliseconds(33)));
            Assert.Equal(1, tc);

            // Real 66.7 ms beat at 66 ms must tick cleanly without being skipped.
            Assert.True(srcC.BeatDue(c66, TimeSpan.FromMilliseconds(66)));
            Step(ref pendingC, 66);
            c66.Stop();
            c66.Start();
            Step(ref pendingC, 133);
            Assert.NotSame(timer33, srcC.ParkTimer);
        }
        finally
        {
            c16.Stop();
            c33.Stop();
            c66.Stop();
            wa.Close();
            wb.Close();
            wc.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task SharedBeatTimerOverrunSubtractsDelayAndWakesDueHarmonicEntries() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        TopLevelFrameSource.ResetSharedBeatsForTests();
        var a = new Border();
        var b = new Border();
        var wa = new Window { Width = 100, Height = 100, Content = a };
        var wb = new Window { Width = 100, Height = 100, Content = b };
        wa.Show();
        wb.Show();
        var ca = new FrameClock(a) { Interval = TimeSpan.FromMilliseconds(500) };
        var cb = new FrameClock(b) { Interval = TimeSpan.FromMilliseconds(500) };
        var beat = new TopLevelFrameSource.SharedBeat(TimeSpan.FromMilliseconds(33));
        try
        {
            Dispatcher.UIThread.RunJobs();
            var srcA = TopLevelFrameSource.For(wa);
            var srcB = TopLevelFrameSource.For(wb);
            Action<TimeSpan>? pendingA = null, pendingB = null;
            int wakeA = 0, wakeB = 0;
            srcA.RequestFrameOverride = (_, f) => { wakeA++; pendingA = f; };
            srcB.RequestFrameOverride = (_, f) => { wakeB++; pendingB = f; };
            ca.Start();
            cb.Start();
            var fnA = pendingA; pendingA = null; fnA?.Invoke(TimeSpan.Zero);
            var fnB = pendingB; pendingB = null; fnB?.Invoke(TimeSpan.Zero);
            Assert.False(srcA.IsRequesting);
            Assert.False(srcB.IsRequesting);
            wakeA = 0;
            wakeB = 0;

            var promote = typeof(DispatcherTimer).GetMethod("Promote", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

            // Moderate overrun (~30 ms over a 10 ms wait) must shorten the remaining wait for a later harmonic entry.
            beat.Park(srcA, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(10));
            beat.Park(srcB, TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(160));
            Thread.Sleep(40);
            Dispatcher.UIThread.RunJobs();
            if (wakeA == 0)
            {
                promote.Invoke(beat.Timer!, null);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.Equal(1, wakeA);
            Assert.Equal(0, wakeB);
            Assert.True(beat.Timer!.IsEnabled);
            Assert.InRange(beat.Timer.Interval.TotalMilliseconds, 1, 135);
            beat.Stop();

            // Drain srcA's pending frame so _requested resets to false before the second overrun check.
            fnA = pendingA; pendingA = null; fnA?.Invoke(TimeSpan.FromMilliseconds(10));
            Assert.False(srcA.IsRequesting);

            // Large overrun exceeding the second entry's remaining gap must wake both entries immediately.
            wakeA = 0;
            wakeB = 0;
            beat.Park(srcA, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(10));
            beat.Park(srcB, TimeSpan.FromMilliseconds(115), TimeSpan.FromMilliseconds(25));
            Thread.Sleep(40);
            Dispatcher.UIThread.RunJobs();
            if (wakeA == 0)
            {
                promote.Invoke(beat.Timer!, null);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.Equal(1, wakeA);
            Assert.Equal(1, wakeB);
            Assert.False(beat.Timer!.IsEnabled);
        }
        finally
        {
            ca.Stop();
            cb.Stop();
            beat.Stop();
            wa.Close();
            wb.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task CalmIdleTransitionsWithinSlackNeverDoubleTick() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        TopLevelFrameSource.ResetSharedBeatsForTests();
        var clockTime = new SteppedTime();
        TopLevelFrameSource.CadenceTime = clockTime;
        TopLevelFrameSource.CalmIdleAfter = TimeSpan.FromSeconds(5);

        var a = new Border();
        var b = new Border();
        var wa = new Window { Width = 100, Height = 100, Content = a, ShowActivated = false };
        var wb = new Window { Width = 100, Height = 100, Content = b, ShowActivated = false };
        wa.Show();
        wb.Show();
        var clockA = new FrameClock(a) { Interval = TimeSpan.FromSeconds(1.0 / 30), PauseWhenInactive = true };
        var clockB = new FrameClock(b) { Interval = TimeSpan.FromSeconds(1.0 / 30) };
        try
        {
            Dispatcher.UIThread.RunJobs();
            var srcA = TopLevelFrameSource.For(wa);
            var srcB = TopLevelFrameSource.For(wb);
            srcA.EnableWindowCadenceControl();

            Action<TimeSpan>? pendingA = null, pendingB = null;
            int ticksA = 0, ticksB = 0;
            srcA.RequestFrameOverride = (_, f) => pendingA = f;
            srcB.RequestFrameOverride = (_, f) => pendingB = f;
            clockA.Tick += (_, _) => ticksA++;
            clockB.Tick += (_, _) => ticksB++;

            static void Step(ref Action<TimeSpan>? pending, double ms)
            {
                var fn = pending;
                pending = null;
                fn?.Invoke(TimeSpan.FromMilliseconds(ms));
            }
            var promote = typeof(DispatcherTimer).GetMethod("Promote", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

            // Solo window: entering calm idle 2 ms after an active tick must not double-tick.
            clockA.Start();
            Step(ref pendingA, 0);
            Assert.Equal(1, ticksA);

            clockTime.Advance(TimeSpan.FromSeconds(5));
            Assert.True(srcA.IsCalmIdle);
            Assert.False(srcA.BeatDue(clockA, TimeSpan.FromMilliseconds(2)));
            Assert.Equal(1, ticksA);

            // Calm-idle tick at 33 ms, then user input 2 ms later must not double-tick on the 35 ms frame.
            promote.Invoke(srcA.ParkTimer!, null);
            Dispatcher.UIThread.RunJobs();
            Step(ref pendingA, 33);
            Assert.Equal(2, ticksA);
            Assert.True(srcA.IsParked);

            wa.RaiseEvent(new global::Avalonia.Input.KeyEventArgs { RoutedEvent = global::Avalonia.Input.InputElement.KeyDownEvent, Key = global::Avalonia.Input.Key.A });
            Assert.False(srcA.IsCalmIdle);
            Assert.NotNull(pendingA);
            Step(ref pendingA, 35);
            Assert.Equal(2, ticksA);
            Assert.True(srcA.IsParked);

            promote.Invoke(srcA.ParkTimer!, null);
            Dispatcher.UIThread.RunJobs();
            Step(ref pendingA, 66);
            Assert.Equal(3, ticksA);

            // Alongside an active 30 Hz window sharing SharedBeats[33]: entering or exiting calm idle
            // 2 ms after a tick must also never double-tick.
            clockB.Start();
            Step(ref pendingB, 66);
            Assert.Equal(1, ticksB);

            clockTime.Advance(TimeSpan.FromSeconds(5));
            Assert.True(srcA.IsCalmIdle);
            Assert.False(srcA.BeatDue(clockA, TimeSpan.FromMilliseconds(68)));

            // Both sources were parked for 33 ms at t = 66 ms; at t = 100 ms srcA enters calm-idle 15 Hz pacing.
            promote.Invoke(srcA.ParkTimer!, null);
            Dispatcher.UIThread.RunJobs();
            Step(ref pendingB, 100);
            Step(ref pendingA, 100);
            Assert.Equal(2, ticksB);
            Assert.Equal(4, ticksA);
            Assert.True(srcA.IsParked);
            Assert.Same(srcB.ParkTimer, srcA.ParkTimer);

            // At t = 133 ms only active 30 Hz srcB wakes; calm-idle srcA stays parked.
            promote.Invoke(srcB.ParkTimer!, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(pendingA);
            Step(ref pendingB, 133);
            Assert.Equal(3, ticksB);
            Assert.Equal(4, ticksA);

            // At t = 166 ms both wake in lockstep, then user input 2 ms later must not double-tick srcA.
            promote.Invoke(srcB.ParkTimer!, null);
            Dispatcher.UIThread.RunJobs();
            Step(ref pendingB, 166);
            Step(ref pendingA, 166);
            Assert.Equal(5, ticksA);

            wa.RaiseEvent(new global::Avalonia.Input.KeyEventArgs { RoutedEvent = global::Avalonia.Input.InputElement.KeyDownEvent, Key = global::Avalonia.Input.Key.B });
            Assert.False(srcA.IsCalmIdle);
            Step(ref pendingA, 168);
            Assert.Equal(5, ticksA);
        }
        finally
        {
            clockA.Stop();
            clockB.Stop();
            wa.Close();
            wb.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task InactiveCadenceWindowPausesAmbientButKeepsFiniteClocksAwakeUntilStopped() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        TopLevelFrameSource.ResetSharedBeatsForTests();
        var ambientVisual = new Border();
        var finiteVisual = new Border();
        var w = new Window
        {
            Width = 100,
            Height = 100,
            Content = new StackPanel { Children = { ambientVisual, finiteVisual } },
            ShowActivated = false,
        };
        w.Show();
        var ambientClock = new FrameClock(ambientVisual) { Interval = TimeSpan.FromMilliseconds(33), PauseWhenInactive = true };
        var finiteClock = new FrameClock(finiteVisual) { Interval = TimeSpan.FromMilliseconds(33) };
        try
        {
            Dispatcher.UIThread.RunJobs();
            var src = TopLevelFrameSource.For(w);
            src.EnableWindowCadenceControl();

            Action<TimeSpan>? pending = null;
            int ambientTicks = 0, finiteTicks = 0, rawTicks = 0;
            src.RequestFrameOverride = (_, f) => pending = f;
            ambientClock.Tick += (_, _) => ambientTicks++;
            finiteClock.Tick += (_, _) => finiteTicks++;
            Action<TimeSpan> rawSub = _ => rawTicks++;

            void Step(double ms)
            {
                var fn = pending;
                pending = null;
                fn?.Invoke(TimeSpan.FromMilliseconds(ms));
            }
            var promote = typeof(DispatcherTimer).GetMethod("Promote", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

            // (a) Activate then deactivate: ambient PauseWhenInactive=true clock pauses and window sleeps.
            ambientClock.Start();
            Step(0);
            Assert.Equal(1, ambientTicks);
            src.SetWindowActive(true);
            src.SetWindowActive(false);
            Assert.True(src.IsUnfocusedPaused);
            Assert.True(src.IsAsleep);
            Assert.False(src.IsRequesting);
            Assert.False(src.IsParked);
            Assert.True(src.Gated(ambientClock));
            Assert.False(src.Gated(finiteClock));

            // (b) Finite PauseWhenInactive=false clock (e.g. _xpOdometer, CounterSheetView) wakes and completes while unfocused.
            finiteClock.Start();
            Assert.False(src.IsAsleep);
            Assert.True(src.IsRequesting);
            Step(33);
            Assert.Equal(1, finiteTicks);
            Assert.Equal(1, ambientTicks);
            Assert.True(src.IsParked);

            promote.Invoke(src.ParkTimer!, null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(src.IsRequesting);
            Step(66);
            Assert.Equal(2, finiteTicks);
            Assert.Equal(1, ambientTicks);

            // Raw frame subscriber (e.g. PossessionRuntime.Return) also ticks while unfocused.
            src.Subscribe(rawSub);
            Step(82);
            Assert.Equal(1, rawTicks);
            Assert.Equal(1, ambientTicks);
            src.Unsubscribe(rawSub);

            // (c) Once the finite clock stops and any already-queued frame drains, the inactive window sleeps.
            finiteClock.Stop();
            Step(90);
            Assert.Equal(1, rawTicks);
            Assert.Equal(2, finiteTicks);
            Assert.Equal(1, ambientTicks);
            Assert.True(src.IsAsleep);
            Assert.False(src.IsParked);
            Assert.False(src.IsRequesting);
            Assert.Equal(TimeSpan.MaxValue, src.UntilNextBeat(TimeSpan.FromMilliseconds(120)));

            // Reactivating resumes the paused ambient clock immediately.
            src.SetWindowActive(true);
            Assert.False(src.IsUnfocusedPaused);
            Assert.False(src.IsAsleep);
            Assert.True(src.IsRequesting);
            Step(120);
            Assert.Equal(2, ambientTicks);
        }
        finally
        {
            ambientClock.Stop();
            finiteClock.Stop();
            w.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task HiddenFiniteClockOnInactiveWindowSleepsAndWakesWhenShownWhileUnfocused() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        TopLevelFrameSource.ResetSharedBeatsForTests();
        var hiddenVisual = new Border { Width = 10, Height = 10, IsVisible = false };
        var ambientVisual = new Border { Width = 10, Height = 10 };
        var w = new Window
        {
            Width = 100,
            Height = 100,
            Content = new StackPanel { Children = { hiddenVisual, ambientVisual } },
            ShowActivated = false,
        };
        w.Show();
        var finiteClock = new FrameClock(hiddenVisual) { Interval = TimeSpan.FromMilliseconds(33) };
        var ambientClock = new FrameClock(ambientVisual) { Interval = TimeSpan.FromMilliseconds(33), PauseWhenInactive = true };
        try
        {
            Dispatcher.UIThread.RunJobs();
            var src = TopLevelFrameSource.For(w);
            src.EnableWindowCadenceControl();

            Action<TimeSpan>? pending = null;
            int requestCalls = 0, finiteTicks = 0, ambientTicks = 0;
            src.RequestFrameOverride = (_, f) => { requestCalls++; pending = f; };
            finiteClock.Tick += (_, _) => finiteTicks++;
            ambientClock.Tick += (_, _) => ambientTicks++;

            void Step(double ms)
            {
                var fn = pending;
                pending = null;
                fn?.Invoke(TimeSpan.FromMilliseconds(ms));
            }

            // Deactivate with no subscribers so the window is inactive and not yet asleep.
            src.SetWindowActive(true);
            src.SetWindowActive(false);
            Assert.True(src.IsUnfocusedPaused);
            Assert.False(src.IsAsleep);

            // Subscribing a hidden PauseWhenInactive=false clock on an inactive window must sleep
            // (hooking LayoutUpdated/PropertyChanged) rather than staying unhooked.
            finiteClock.Start();
            Assert.True(src.IsAsleep);
            Assert.False(src.IsRequesting);
            Assert.Null(pending);

            // Showing its owner while the window remains unfocused wakes and ticks without needing focus.
            hiddenVisual.IsVisible = true;
            Pump();
            Assert.True(src.IsUnfocusedPaused);
            Assert.False(src.IsAsleep);
            Assert.True(src.IsRequesting);
            Assert.NotNull(pending);
            Step(33);
            Assert.Equal(1, finiteTicks);

            // Hiding the finite clock's owner while parked on SharedBeat on an inactive window must
            // sleep on wake (not strand) and wake cleanly when shown again while still unfocused.
            Assert.True(src.IsParked);
            var parkTimer = src.ParkTimer!;
            hiddenVisual.IsVisible = false;
            var promote = typeof(DispatcherTimer).GetMethod("Promote", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            promote.Invoke(parkTimer, null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(src.IsAsleep);
            Assert.False(src.IsParked);
            Assert.False(src.IsRequesting);
            Assert.Null(pending);

            hiddenVisual.IsVisible = true;
            Pump();
            Assert.True(src.IsUnfocusedPaused);
            Assert.False(src.IsAsleep);
            Assert.True(src.IsRequesting);
            Assert.NotNull(pending);
            Step(66);
            Assert.Equal(2, finiteTicks);

            // Waking across an already in-flight frame must clear IsAsleep without duplicating the frame request.
            finiteClock.Stop();
            src.SetWindowActive(true);
            ambientClock.Start();
            Assert.True(src.IsRequesting);
            int requestsBefore = requestCalls;
            src.SetWindowActive(false);
            Assert.True(src.IsAsleep);
            Assert.True(src.IsRequesting);

            finiteClock.Start();
            Assert.False(src.IsAsleep);
            Assert.True(src.IsRequesting);
            Assert.Equal(requestsBefore, requestCalls);
            Step(99);
            Assert.Equal(3, finiteTicks);
            Assert.Equal(0, ambientTicks);
        }
        finally
        {
            ambientClock.Stop();
            finiteClock.Stop();
            w.Close();
        }
        return Task.CompletedTask;
    });
}
