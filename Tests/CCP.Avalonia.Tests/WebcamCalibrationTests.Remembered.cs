using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using CCP.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Webcam;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>What teaches the gaze dot that remembers its person, and what it replaces. Eyes that never existed
/// (<see cref="MadeUpEyes"/>), on the same blank tracker.</summary>
public sealed partial class WebcamCalibrationTests
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    private static void WithEyes(Action<WebcamTracker, MadeUpEyes> body) => WithTracker(start: false, (tracker, _) =>
    {
        var old = (WebcamTracker.Clock, MonitorCentimetres.Ask);
        try
        {
            WebcamTracker.Clock = () => 1000 + Clock.GetTimestamp() / 1000.0;
            MonitorCentimetres.Ask = _ => (MadeUpEyes.WidthCm, MadeUpEyes.HeightCm);
            tracker.Remembered.Forget();
            Assert.True(tracker.Start(), tracker.LastError);
            body(tracker, new MadeUpEyes());
        }
        finally
        {
            tracker.Stop();
            tracker.Remembered.Forget();
            tracker.ClearGazeAttractor();
            (WebcamTracker.Clock, MonitorCentimetres.Ask) = old;
        }
    });

    /// <summary>One frame of the made-up eyes on a place of a window that covers the screen.</summary>
    private static void See(WebcamTracker tracker, MadeUpEyes eyes, Point at, Size on) => tracker.Remembered.Seen(
        eyes.Look(at.X / on.Width * MadeUpEyes.Width, at.Y / on.Height * MadeUpEyes.Height, WebcamTracker.Seconds));

    /// <summary>A whole calibration with these eyes, up to <paramref name="done"/>.</summary>
    private static bool Calibrate(WebcamCalibrationWindow win, WebcamTracker tracker, MadeUpEyes eyes, Func<bool> done)
    {
        int n = 0;
        return Gaze(win, () =>
        {
            if (++n % 3 == 0 && win.ActiveDotIndex is var i and >= 0 && i < win.Positions.Length)
                See(tracker, eyes, new Point(win.Positions[i].Screen.X, win.Positions[i].Screen.Y), win.Bounds.Size);
            return done();
        });
    }

    /// <summary>Everything learned so far: that is what the file gets.</summary>
    private static List<GazeLook> Known(WebcamTracker tracker)
    {
        tracker.Remembered.Flush();
        Assert.True(tracker.Remembered.WaitUntilIdle(Long));
        return tracker.Remembered.Screen is { } screen ? GazeMemoryFile.Load(screen.Key) : new();
    }

    private static string[] Memories() => Directory.GetFiles(CorePaths.UserData, GazeMemoryFile.Pattern);

    [Fact]
    public void AFinishedCalibration_IsRemembered_InALockedFile_UntilTheConsentGoes() => WithEyes((tracker, eyes) =>
    {
        var win = OpenAndContinue();
        var verify = win.FindControl<Border>("VerifyPanel")!;
        var validation = win.FindControl<Grid>("ValidationPanel")!;
        Assert.True(Calibrate(win, tracker, eyes, () => validation.IsVisible));
        Assert.Empty(Known(tracker));                              // not saved yet, so not learned yet
        Assert.True(Gaze(win, () => verify.IsVisible));
        Assert.Equal(16, Known(tracker).Count);
        Assert.True(tracker.Remembered.Trusted);
        Assert.Equal("test camera|0,0|1280x720|70x39", tracker.Remembered.Screen!.Key);
        Assert.Equal((1280.0, 720.0), (tracker.Remembered.Screen.Width, tracker.Remembered.Screen.Height));
        win.FindControl<Button>("BtnVerifyDone")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(tracker.Remembered.Collecting);
        Assert.True(tracker.Remembered.Trusted);

        var file = Assert.Single(Memories());
        if (OperatingSystem.IsWindows())
        {
            var unlock = GazeMemoryFile.Unlock;
            try { GazeMemoryFile.Unlock = null; Assert.Empty(GazeMemoryFile.Load(tracker.Remembered.Screen.Key)); }   // locked to this account
            finally { GazeMemoryFile.Unlock = unlock; }
        }
        else Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));

        var s = CoreSettings.Current;
        var old = (s.WebcamConsentDate, s.WebcamTriggersEnabled, s.FocusGameEnabled);
        WebcamTracker.RevokeConsent();
        (s.WebcamConsentDate, s.WebcamTriggersEnabled, s.FocusGameEnabled) = old;
        Assert.Empty(Memories());
        Assert.False(tracker.Remembered.Trusted);
        Assert.Equal(0, tracker.Remembered.Looks);
    });

    [Fact]
    public void ACancelledCalibration_TeachesNothing() => WithEyes((tracker, eyes) =>
    {
        var win = OpenAndContinue();
        Assert.True(Calibrate(win, tracker, eyes, () => win.FindControl<Grid>("ValidationPanel")!.IsVisible));
        win.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Assert.True(Gaze(win, () => !win.IsVisible, 3000));
        Assert.Empty(Known(tracker));
        Assert.False(tracker.Remembered.Collecting);
        Assert.False(tracker.Remembered.Trusted);
    });

    /// <summary>The owner's limit: 20 seconds. Sixteen dots at .6 s to get there and .55 s to rest.</summary>
    [Fact]
    public void TheDots_TakeLessThanTwentySeconds() => WithEyes((tracker, eyes) =>
    {
        var win = OpenAndContinue();
        long from = Clock.GetTimestamp();
        Assert.True(Calibrate(win, tracker, eyes, () => win.FindControl<Grid>("ValidationPanel")!.IsVisible));
        Assert.InRange(Clock.GetTimestamp() - from, 16000, 20000);
    });

    [Fact]
    public void BubbleTest_WithTheDotThatRemembers_TeachesIt_AndLeavesTheOldTrimAlone() => WithEyes((tracker, eyes) =>
    {
        var win = OpenAndContinue();
        var verify = win.FindControl<Border>("VerifyPanel")!;
        Assert.True(Calibrate(win, tracker, eyes, () => verify.IsVisible));
        Assert.Equal(16, Known(tracker).Count);
        win.FindControl<Button>("BtnVerifyBubbleTest")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (int t = 0; t < 60000 && !verify.IsVisible; t += 11)
        {
            var c = BubbleCenter(win);
            if (t % 33 == 0) See(tracker, eyes, c, win.Bounds.Size);
            GazeHandlers(tracker)?.Invoke(new Point(c.X + 40, c.Y - 30));   // what the old way would now take out as its own error
            Clock.Advance(11);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.Equal("Popped 4 / 4 · average accuracy 50 px", win.FindControl<TextBlock>("TxtVerifyStatus")!.Text!.TrimEnd('.'));
        Assert.Null(tracker.Calibration!.GazeTrim);
        Assert.Equal(20, Known(tracker).Count);
        win.FindControl<Button>("BtnVerifyDone")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    });

    [Fact]
    public void QuickRecal_WithTheDotThatRemembers_TeachesIt_AndKeepsTheOldOffset() => WithEyes((tracker, eyes) =>
    {
        WebcamTracker.Clock = () => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;   // this window waits on the real one
        var screen = new Window().Screens.All[0].Bounds;
        tracker.SetCalibrationLive(new WebcamCalibrationData
        {
            RuntimeOffset = new RuntimeOffsetData { Dx = 5, Dy = 7 },
            MonitorBounds = new MonitorBoundsRecord { Width = screen.Width, Height = screen.Height, X = screen.X, Y = screen.Y },
        });
        eyes.Teach(tracker.Remembered);
        Assert.Equal(16, Known(tracker).Count);
        var win = new WebcamQuickRecalWindow();
        win.Show();
        var status = win.FindControl<TextBlock>("TxtStatus")!; string? last = null;
        for (var sw = System.Diagnostics.Stopwatch.StartNew(); sw.ElapsedMilliseconds < 15000 && win.IsVisible; Thread.Sleep(15))
        {
            See(tracker, eyes, new Point(.5, .5), new Size(1, 1));
            GazeHandlers(tracker)?.Invoke(new Point(win.Bounds.Width / 2 + 60, win.Bounds.Height / 2));
            Dispatcher.UIThread.RunJobs();
            last = status.Text;
        }
        Assert.False(win.IsVisible);
        Assert.Equal("Done.", last);
        Assert.Equal((5.0, 7.0), (tracker.Calibration!.RuntimeOffset!.Dx, tracker.Calibration.RuntimeOffset.Dy));
        Assert.Equal(17, Known(tracker).Count);
    });

    private sealed class Now : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddMilliseconds(Clock.GetTimestamp());
    }

    [Theory]
    [InlineData("still", 100, 1)]
    [InlineData("floating", 100, 1)]
    [InlineData("floating by", 100, 0)]   // the eyes were there before it, on something else
    [InlineData("still", 300, 0)]      // the eyes may rest anywhere on one this big
    [InlineData("blink", 100, 0)]      // a blink: nobody knows for how long the eyes were there
    public void ABubblePoppedByLooking_TeachesWhereItWas(string how, double size, int learned) => WithEyes((tracker, eyes) =>
    {
        var s = CoreSettings.Current;
        var old = (s.FlashGazePopEnabled, s.FlashGazeLingerEnabled, s.VideoGazeClickEnabled, s.RestrictGazeContentToCalibratedScreen);
        (s.FlashGazePopEnabled, s.FlashGazeLingerEnabled, s.VideoGazeClickEnabled, s.RestrictGazeContentToCalibratedScreen) = (false, false, false, false);
        tracker.SetCalibrationLive(null);
        eyes.Teach(tracker.Remembered);
        Assert.Equal(16, Known(tracker).Count);
        var popped = new List<AmbientBubble>();
        var gaze = new GazeFocus { Clock = new Now(), CanRun = () => true, PopBubble = popped.Add };
        var bubble = new AmbientBubble { X = 600, Y = 400, Size = size, Clickable = true };
        BubbleOverlay.Field.Bubbles.Add(bubble);
        var places = new List<(double At, double X)>();
        void Frame(Point at) { Clock.Advance(33); See(tracker, eyes, at, new Size(MadeUpEyes.Width, MadeUpEyes.Height)); }
        try
        {
            for (int i = 0; i < 30; i++) Frame(how == "floating by" ? new Point(650, 450) : new Point(1500, 900));   // where the eyes were before
            gaze.MasterEnabled = true;
            for (int i = 0; i < 40 && popped.Count == 0; i++)
            {
                if (how == "floating") bubble.X += 5;
                var middle = new Point(bubble.X + size / 2, bubble.Y + size / 2);
                Frame(middle);
                places.Add((WebcamTracker.Seconds, middle.X));
                gaze.HandleGazeMove(middle);
                gaze.Tick();
                if (how == "blink" && i == 12) gaze.HandleBlink();
            }
            Assert.Equal(bubble, Assert.Single(popped));
            var known = Known(tracker);
            Assert.Equal(16 + learned, known.Count);
            if (learned == 0) return;
            // Eyes and camera run behind a floating bubble: each frame gets the place of a fifth of a second before.
            double end = places[^1].At, want = places.Last(p => p.At <= end - .2 + 1e-6).X;
            Assert.InRange(known[^1].Seen[^1].X / MadeUpEyes.WidthCm * MadeUpEyes.Width - want, -.5, .5);
            Assert.InRange(known[^1].Seen[^1].Y / MadeUpEyes.HeightCm * MadeUpEyes.Height - 450, -.5, .5);
        }
        finally
        {
            gaze.Stop();
            BubbleOverlay.Field.Bubbles.Remove(bubble);
            (s.FlashGazePopEnabled, s.FlashGazeLingerEnabled, s.VideoGazeClickEnabled, s.RestrictGazeContentToCalibratedScreen) = old;
        }
    });

    private sealed class Hook : IDisposable { public void Dispose() { } }

    [Fact]
    public void AClick_CorrectsTheOldWay_ButNotTheDotThatRemembers() => WithEyes((tracker, eyes) =>
    {
        var s = CoreSettings.Current;
        bool old = s.WebcamAutoDriftCorrection;
        Action<int, int>? click = null;
        try
        {
            s.WebcamAutoDriftCorrection = true;
            tracker.SetCalibrationLive(new WebcamCalibrationData());
            using var drift = new ConditioningControlPanel.Avalonia.Platform.GazeDriftCorrection(tracker, s, c => { click = c; return new Hook(); });
            drift.Refresh();
            double? Clicked()
            {
                for (int i = 0; i < 5; i++) { tracker.EmitProjectedGaze(100, 100, DateTime.UtcNow); Dispatcher.UIThread.RunJobs(); }
                click!(200, 100);
                Dispatcher.UIThread.RunJobs();
                return tracker.Calibration!.RuntimeOffset?.Dx;
            }
            eyes.Teach(tracker.Remembered);
            Assert.True(tracker.Remembered.Trusted);
            Assert.Null(Clicked());
            tracker.Remembered.Forget();
            Assert.Equal(15, Clicked()!.Value, 4);
        }
        finally { s.WebcamAutoDriftCorrection = old; }
    });

    [Fact]
    public void TheDotThatRemembers_IsHeldOnItsTarget_AndLeftAloneBesideIt() => WithEyes((tracker, _) =>
    {
        var seen = new List<Point>();
        void Move(Point p) => seen.Add(p);
        tracker.OnGazeMove += Move;
        try
        {
            tracker.SetGazeAttractor(500, 500, 50);
            for (int i = 0; i < 40; i++) { tracker.EmitRememberedGaze(530, 500, DateTime.UtcNow); Dispatcher.UIThread.RunJobs(); }
            Assert.InRange(seen[^1].X, 500, 503);
            tracker.EmitRememberedGaze(605, 480, DateTime.UtcNow); Dispatcher.UIThread.RunJobs();
            Assert.Equal(new Point(605, 480), seen[^1]);           // there at once, no gliding, no pull from two radii away
            Assert.Equal(new Point(605, 480), tracker.LastPreLockGaze);
        }
        finally { tracker.OnGazeMove -= Move; }
    });

    [Fact]
    public void AMonitorsSize_IsWhatItSays_UnlessThatCannotBe()
    {
        var old = MonitorCentimetres.Ask;
        try
        {
            var big = new PixelRect(0, 0, 2560, 1440);
            MonitorCentimetres.Ask = _ => (69.8, 39.3);
            Assert.Equal((69.8, 39.3), MonitorCentimetres.Of(big, 1.25));
            foreach (var said in new (double, double)?[] { null, (0, 0), (14, 7.9), (39.3, 69.8), (160, 160), (double.NaN, 39) })
            {
                MonitorCentimetres.Ask = _ => said;
                var (w, h) = MonitorCentimetres.Of(big, 1.25);
                Assert.Equal((54.2, 30.5), (Math.Round(w, 1), Math.Round(h, 1)));   // 2048 x 1152 at 96 to the inch
            }
            MonitorCentimetres.Ask = _ => throw new InvalidOperationException("no such monitor");
            Assert.Equal(67.7, MonitorCentimetres.Of(big, 1).Width, 1);
            Assert.True(MonitorCentimetres.Same(big, new PixelRect(0, 0, 2559, 1440)));    // calibrations keep whole DIPs
            Assert.False(MonitorCentimetres.Same(big, new PixelRect(0, 0, 1920, 1080)));
            Assert.False(MonitorCentimetres.Same(big, new PixelRect(-1680, 235, 2560, 1440)));
        }
        finally { MonitorCentimetres.Ask = old; }
    }
}
