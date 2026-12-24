using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Webcam;
using OpenCvSharp;
using Xunit;
using Window = Avalonia.Controls.Window;

namespace CCP.Avalonia.Tests;

/// <summary>Both calibrations: their bubbles, over Core WebcamCalibrationFit, fed synthetic iris vectors on a tracker
/// whose frame source is blank (never a camera).</summary>
public sealed partial class WebcamCalibrationTests
{
    /// <summary>A plausible eye: iris vector roughly linear in screen position with a mild bend.</summary>
    private static (double X, double Y) Iris(double x, double y, int k = 0)
    {
        double ix = (x - 640) / 3000.0, iy = (y - 360) / 3000.0;
        double jitter = ((k * 7919) % 11 - 5) * 1e-5;
        return (ix + 0.3 * ix * iy + jitter, iy + 0.2 * ix * ix - jitter);
    }

    [Fact]
    public void Fit_MapsEveryDotBackOntoItself()
    {
        var grid = WebcamCalibrationFit.BuildGrid(1280, 720);
        var samples = grid.Select(g => Enumerable.Range(0, 25)
            .Select(k => { var (ix, iy) = Iris(g.Screen.X, g.Screen.Y, k); return (ix, iy, 0.0, 0.0, false); }).ToList()).ToList();
        var fit = WebcamCalibrationFit.Fit(samples, Array.Empty<(double, double)>(), grid.Select(g => g.Screen).ToArray(), 1280, 720);

        var data = Assert.IsType<WebcamCalibrationData>(fit.Data);
        Assert.False(fit.TooInaccurate);
        Assert.Equal("SixteenPoint", data.Mode);
        Assert.Equal(1280, data.MonitorBounds!.Width);
        Assert.Equal(7, data.Polynomial!.X.Length);
        foreach (var g in grid)
        {
            var (ix, iy) = Iris(g.Screen.X, g.Screen.Y);
            var p = GazeEngine.Project(data, ix, iy)!.Value;
            Assert.InRange(Math.Abs(p.X - g.Screen.X), 0, 5);
            Assert.InRange(Math.Abs(p.Y - g.Screen.Y), 0, 5);
        }
    }

    /// <summary>The calibrated way carries on underneath. Thirteen bubbles in any order give it what WPF's sixteen dots do,
    /// also when RememberedGaze.Judge left out some that the eyes missed.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    public void Fit_LearnsFromTheBubblesToo(int missed)
    {
        var places = CalibrationBubbles.Shuffled(CalibrationBubbles.All(1280, 720), 1280, 720, new Random(5)).Skip(missed).ToArray();
        var samples = places.Select(p => Enumerable.Range(0, 25).Select(k => { var (ix, iy) = Iris(p.X, p.Y, k); return (ix, iy, 0.0, 0.0, false); }).ToList()).ToList();
        var fit = WebcamCalibrationFit.Fit(samples, Array.Empty<(double, double)>(), places.Select(p => new Point2d(p.X, p.Y)).ToArray(), 1280, 720);
        var data = Assert.IsType<WebcamCalibrationData>(fit.Data);
        Assert.False(fit.TooInaccurate);
        foreach (var (x, y) in new[] { (40.0, 40.0), (640.0, 360.0), (1240.0, 680.0), (333.0, 500.0), (900.0, 120.0) })
        {
            var (ix, iy) = Iris(x, y);
            var p = GazeEngine.Project(data, ix, iy)!.Value;
            Assert.InRange(Math.Abs(p.X - x) + Math.Abs(p.Y - y), 0, 12);
        }
        // Left and right in the games: how the eyes looked on the bubbles at both sides.
        Assert.InRange(data.LeftRefVec![0], Iris(40, 360).X - .02, Iris(40, 360).X + .02);
        Assert.InRange(data.RightRefVec![0], Iris(1240, 360).X - .02, Iris(1240, 360).X + .02);
    }

    [Fact]
    public void Tracker_UsesCoreMarAndDropsStoppedRunEvents() => WithTracker(start: false, (_, _) =>
    {
        var tracker = new WebcamTracker();
        var lm = Enumerable.Range(0, 468).Select(_ => new float[3]).ToArray();
        lm[308][0] = 1;
        int fires = 0, events = 0;
        tracker.OnMouthOpen += () => events++;
        var epoch = new DateTime(2026, 1, 1);
        for (int i = 0; i < 60; i++)
        {
            float mar = i < 20 ? .1f : .6f;
            lm[81][1] = lm[13][1] = lm[311][1] = mar;
            if (tracker.ProcessMouthLandmarks(lm, epoch.AddMilliseconds(i * 30))) fires++;
        }
        Assert.Equal(1, fires);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, events); // never deliver an event from an idle/stopped capture run
    });

    private sealed class IdleSource : IFrameSource
    {
        public readonly ManualResetEventSlim Entered = new(), Release = new();
        public bool Open() => true;
        // A live capture run, parked in Read so no detected face can race the synthetic landmark input (P67).
        public bool Read(Mat bgr) { Entered.Set(); Release.Wait(); return false; }
        public void Dispose() { }
    }

    [Fact]
    public void Tracker_LiveCaptureDeliversMouthEventAndStopDropsQueuedDelivery() => WithTracker(start: false, (_, _) =>
    {
        var source = new IdleSource();
        WebcamTracker.SourceFactory = () => source;
        var tracker = new WebcamTracker();
        var lm = Enumerable.Range(0, 468).Select(_ => new float[3]).ToArray();
        lm[308][0] = 1;
        var epoch = new DateTime(2026, 1, 1);
        int events = 0;
        tracker.OnMouthOpen += () => events++;
        void Feed(int offset)
        {
            int fired = 0;
            for (int i = 0; i < 60; i++)
            {
                lm[81][1] = lm[13][1] = lm[311][1] = i < 20 ? .1f : .6f;
                if (tracker.ProcessMouthLandmarks(lm, epoch.AddMilliseconds(offset + i * 30))) fired++;
            }
            Assert.Equal(1, fired);
        }
        try
        {
            Assert.True(tracker.Start(), tracker.LastError);
            Assert.True(tracker.IsRunning);
            Assert.True(source.Entered.Wait(TimeSpan.FromSeconds(5))); // the capture thread is really parked
            Feed(0); Assert.Equal(0, events);
            Dispatcher.UIThread.RunJobs(); Assert.Equal(1, events);
            Feed(3000); Assert.Equal(1, events); // queued, not yet delivered
            source.Release.Set();
            tracker.Stop();
            Dispatcher.UIThread.RunJobs(); Assert.Equal(1, events);
        }
        finally { source.Release.Set(); tracker.Stop(); }
    });

    /// <summary>The gaze dot is the shared overlay (audit c31 item 15), spanning the virtual screen. Somebody who has it on
    /// from the Lab does not see it while the calibration wants the eyes on its bubbles. On the last page it is there at
    /// once, without a button, and a tracker stop (panic) that closes the window releases it.</summary>
    [Fact]
    public void TheGazeDot_HidesFromTheBubbles_AndIsLiveOnTheLastPage() => WithTracker(start: true, (tracker, _) =>
    {
        GazeDebugCursor.Show(GazeDebugCursor.DebugToggleKey);
        var win = OpenAndContinue();
        Assert.True(Gaze(win.Stage, () => win.Stage.Active == 3));
        Assert.True(GazeDebugCursor.Quiet);
        Assert.False(GazeDebugCursor.IsShowing(GazeDebugCursor.VerifyKey));
        Assert.True(Gaze(win.Stage, () => LastPage(win)));
        GazeDebugCursor.Hide(GazeDebugCursor.DebugToggleKey);
        Assert.True(Gaze(win.Stage, () => GazeDebugCursor.IsShowing(GazeDebugCursor.VerifyKey), 100));
        Assert.False(GazeDebugCursor.Quiet);
        var cursor = Assert.IsType<GazeDebugCursor>(GazeDebugCursor.Active);
        Assert.Equal(GazeDebugCursor.VirtualScreen(cursor), cursor.SpanPx);
        GazeHandlers(tracker)!(new global::Avalonia.Point(400, 300));
        Assert.True(cursor.HasGaze);
        tracker.Stop(); Dispatcher.UIThread.RunJobs();
        Assert.False(win.IsVisible);
        Assert.False(GazeDebugCursor.IsShowing(GazeDebugCursor.VerifyKey));
        Assert.Null(GazeDebugCursor.Active);
    });

    private sealed class BlankSource : IFrameSource
    {
        public bool Open() => true;
        public bool Read(Mat bgr) { bgr.Create(480, 640, MatType.CV_8UC3); bgr.SetTo(Scalar.All(0)); Thread.Sleep(20); return true; }
        public void Dispose() { }
    }

    /// <summary>Runs <paramref name="body"/> with a running blank tracker, a sentinel live calibration and
    /// no calibration file, restoring all of it afterwards.</summary>
    /// <summary>The splash fade is an Avalonia Animation on the headless render timer, which ticks on WALL
    /// time: 200 bare ticks can finish inside the 200 ms fade on a fast runner (Windows CI flake). Pump for up
    /// to 2 s instead - still under the 2.8 s error hold, so a hold instead of a fade stays red.</summary>
    private static void PumpUntilSplashGone(MainShellWindow shell)
    {
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (shell.WebcamLoadingSplashForTests != null && deadline.Elapsed < TimeSpan.FromSeconds(2))
        { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
    }

    internal static void WithTracker(bool start, Action<WebcamTracker, WebcamCalibrationData> body) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var s = CoreSettings.Current;
        var old = (s.WebcamConsentGiven, s.WebcamConsentVersion, s.WebcamCalibrated, s.WebcamCalibrationMode, WebcamTracker.SourceFactory,
            s.MasterVolume, CoreAudio.PlayOneShotProvider);
        var tracker = WebcamTracker.Instance;
        var oldCal = tracker.Calibration;
        var sentinel = new WebcamCalibrationData { Mode = "Sentinel" };
        WebcamCalibrationWindow.Time = Clock = new ManualClock();
        // The last page holds the shared gaze cursor overlay (audit c31 item 15); headless has no
        // click-through, so the overlay is allowed here and closed after each body.
        var makeClickThrough = (GazeDebugCursor.MakeClickThrough, GazeDebugCursor.IsTransparent);
        GazeDebugCursor.IsTransparent = _ => true;
        GazeDebugCursor.MakeClickThrough = _ => true;
        try
        {
            s.WebcamConsentGiven = true;
            s.WebcamConsentVersion = WebcamConsent.ConsentVersion;
            WebcamTracker.SourceFactory = () => new BlankSource();
            WebcamCalibrationData.DeleteIfExists();
            tracker.Calibration = sentinel;
            // The last page scores LastPreLockGaze when the tracker has one. These tests feed the gaze
            // handlers directly, so a point an earlier test emitted on the shared Instance (the drift hook
            // test, #4289) must not stand in for the aim here.
            ClearPreLockGaze(tracker);
            if (start) Assert.True(tracker.Start(), tracker.LastError);
            body(tracker, sentinel);
        }
        finally
        {
            WebcamCalibrationWindow.Time = TimeProvider.System;
            GazeDebugCursor.CloseActive();
            (GazeDebugCursor.MakeClickThrough, GazeDebugCursor.IsTransparent) = makeClickThrough;
            tracker.Stop();
            Dispatcher.UIThread.RunJobs(); // close windows even when a body assertion throws
            WebcamCalibrationData.DeleteIfExists();
            tracker.Calibration = oldCal;
            ClearPreLockGaze(tracker);
            (s.WebcamConsentGiven, s.WebcamConsentVersion, s.WebcamCalibrated, s.WebcamCalibrationMode, WebcamTracker.SourceFactory,
                s.MasterVolume, CoreAudio.PlayOneShotProvider) = old;
        }
    });

    private static void ClearPreLockGaze(WebcamTracker tracker) =>
        typeof(WebcamTracker).GetField("_lastPreLockGaze", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(tracker, null);

    /// <summary>The bubbles in the same order every time, whichever bubble a test lets the eyes miss.</summary>
    private static (double X, double Y)[] SameOrder((double X, double Y)[] places, double w, double h) => CalibrationBubbles.Shuffled(places, w, h, new Random(1));

    private static WebcamCalibrationWindow OpenAndContinue(double w = 1280, double h = 720)
    {
        var win = new WebcamCalibrationWindow { WindowState = WindowState.Normal, Width = w, Height = h };
        win.Stage.Order = SameOrder;
        win.Show();
        Dispatcher.UIThread.RunJobs();
        win.FindControl<Button>("BtnIntroContinue")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        return win;
    }

    private static ManualClock Clock = new();

    /// <summary>The window's clock, stepped by the test: a wait ends exactly when the test advances past it,
    /// whatever the machine load, so the flow never depends on wall-clock time.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private long _now;
        private readonly List<(long Due, TimerCallback Cb, object? State)> _timers = new();
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _now;
        public override ITimer CreateTimer(TimerCallback cb, object? state, TimeSpan due, TimeSpan period)
        {
            var t = (_now + (long)due.TotalMilliseconds, cb, state);
            _timers.Add(t);
            return new Handle(() => _timers.Remove(t));
        }
        public void Advance(int ms)
        {
            _now += ms;
            foreach (var t in _timers.Where(t => t.Due <= _now).ToList()) { _timers.Remove(t); t.Cb(t.State); }
        }
        private sealed class Handle(Action remove) : ITimer
        {
            public bool Change(TimeSpan due, TimeSpan period) => false;
            public void Dispose() => remove();
            public ValueTask DisposeAsync() { remove(); return default; }
        }
    }

    private static bool LastPage(WebcamCalibrationWindow win) => win.FindControl<Border>("VerifyPanel")!.IsVisible;
    private static string? Error(Window win) => win.FindControl<Border>("ErrorPanel")!.IsVisible ? win.FindControl<TextBlock>("TxtErrorDetail")!.Text : null;

    /// <summary>Looks at whichever bubble of a calibration is up, feeding one iris sample per 10 ms of window time, until
    /// <paramref name="done"/> or <paramref name="ms"/> of window time have passed.</summary>
    /// <param name="at">Which bubble the eyes are on, given the one that is up and for how many ms. Below 0: nowhere, the eyes are not seen.</param>
    private static bool Gaze(BubbleStage stage, Func<bool> done, int ms = 60000, Func<int, long, int>? at = null, int frameMs = 10, Action<global::Avalonia.Point>? also = null)
    {
        int k = 0, bubble = -1; long since = 0;
        var way = new Queue<global::Avalonia.Point>();              // eyes trail a bubble they follow by 150 ms
        for (int t = 0; t < ms; t += 10, Clock.Advance(10))
        {
            if (stage.Active is var i and >= 0)
            {
                if (i != bubble) (bubble, since) = (i, Clock.GetTimestamp());
                int on = at?.Invoke(i, Clock.GetTimestamp() - since) ?? i;
                if (stage.BubbleAt is { } floats) way.Enqueue(floats);
                if (way.Count > 15) way.Dequeue();
                if (stage.Places.Length > 1) way.Clear();
                if (on >= 0 && t % frameMs == 0)
                {
                    var place = on == i && way.Count > 0 ? way.Peek() : stage.Places[on];
                    var (ix, iy) = Iris(place.X, place.Y, k++);
                    also?.Invoke(place);
                    stage.OnHeadPose(0, 0);
                    stage.OnRawIris(ix, iy);
                }
            }
            else if (stage.Words == null)                          // it waits for what the dot learns, and that takes real time
            {
                WebcamTracker.Instance.Remembered.WaitUntilIdle(Long);
                Thread.Sleep(1);
            }
            Dispatcher.UIThread.RunJobs();
            if (done()) return true;
        }
        return done();
    }

    [Fact]
    public void FullRun_SavesTheWpfProfileFile_AndGoesLive() => WithTracker(start: true, (tracker, sentinel) =>
    {
        var win = OpenAndContinue();
        var verify = win.FindControl<Border>("VerifyPanel")!;
        Assert.True(Gaze(win.Stage, () => verify.IsVisible), Error(win));
        Assert.Equal(13, win.Stage.Places.Distinct().Count());

        var saved = WebcamCalibrationData.Load();
        Assert.NotNull(saved);
        Assert.Equal("SixteenPoint", saved!.Mode);
        Assert.Equal(7, saved.Polynomial!.Y.Length);
        Assert.Equal(3, saved.Homography!.Length);
        Assert.Equal("SixteenPoint", tracker.Calibration!.Mode);
        Assert.True(CoreSettings.Current.WebcamCalibrated);
        win.FindControl<Button>("BtnVerifyDone")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(win.IsVisible);
    });

    [Fact]
    public void SavingCalibrationDismissesTheLegacyNotice() => WithTracker(start: true, (_, _) =>
    {
        var notices = global::ConditioningControlPanel.Avalonia.App.Notifications;
        var oldRemove = notices.RemoveLater;
        var dismissed = CoreSettings.Current.DismissedNotificationKeys;
        var hadDismissal = dismissed.Remove(WebcamCalibrationWindow.LegacyNoticeKey);
        var host = new StackPanel();
        try
        {
            notices.RemoveLater = (remove, _) => remove();
            notices.AttachHost(host);
            notices.ShowSticky(WebcamCalibrationWindow.LegacyNoticeKey, "legacy");
            bool LegacyVisible() => host.Children.OfType<Border>().Any(b => b.Child is Grid g &&
                g.Children.OfType<TextBlock>().Any(t => t.Text == "legacy"));
            Assert.True(LegacyVisible());
            var win = OpenAndContinue();
            try
            {
                var verify = win.FindControl<Border>("VerifyPanel")!;
                Assert.True(Gaze(win.Stage, () => verify.IsVisible), Error(win));
                Assert.False(LegacyVisible());
                Assert.DoesNotContain(WebcamCalibrationWindow.LegacyNoticeKey, CoreSettings.Current.DismissedNotificationKeys);
            }
            finally { win.Close(); }
        }
        finally
        {
            notices.Dismiss(WebcamCalibrationWindow.LegacyNoticeKey);
            notices.RemoveLater = oldRemove;
            notices.AttachHost(new StackPanel());
            if (hadDismissal) dismissed.Add(WebcamCalibrationWindow.LegacyNoticeKey);
        }
    });

    [Theory]
    [InlineData(true)]    // Escape
    [InlineData(false)]   // panic: tracking stops
    public void Cancel_SavesNothing_AndLeavesTheOldCalibrationAlone(bool escape) => WithTracker(start: true, (tracker, sentinel) =>
    {
        var win = OpenAndContinue();
        Assert.True(Gaze(win.Stage, () => win.Stage.Active == 12));   // the last bubble
        Assert.Same(sentinel, tracker.Calibration);
        if (escape) win.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        else tracker.Stop();
        Assert.True(Gaze(win.Stage, () => !win.IsVisible, 3000));
        Gaze(win.Stage, () => false, 3000);                          // what was under way comes to its end
        Assert.False(File.Exists(WebcamCalibrationData.FilePath));
        Assert.Same(sentinel, tracker.Calibration);
        Assert.False(WebcamCalibrationWindow.IsShowing);
        Assert.False(GazeDebugCursor.Quiet);
        Assert.Null(Handlers(tracker, nameof(WebcamTracker.OnRawIris)));
    });

    [Fact]
    public void RevokeDuringCalibration_IsNotUndoneByTheClose() => WithTracker(start: true, (tracker, _) =>
    {
        var win = OpenAndContinue();
        Assert.True(Gaze(win.Stage, () => win.Stage.Active == 12));
        var s = CoreSettings.Current;
        var old = (s.WebcamConsentDate, s.WebcamTriggersEnabled, s.FocusGameEnabled);
        WebcamTracker.RevokeConsent();   // stops tracking, drops the calibration; the window closes
        (s.WebcamConsentDate, s.WebcamTriggersEnabled, s.FocusGameEnabled) = old;
        Assert.True(Gaze(win.Stage, () => !win.IsVisible, 3000));
        Gaze(win.Stage, () => false, 3000);
        Assert.Null(tracker.Calibration);
        Assert.False(File.Exists(WebcamCalibrationData.FilePath));
    });

    /// <summary>Escape on the last page: the calibration is done and saved, and whoever asked for it goes on.</summary>
    [Fact]
    public void EscapeOnTheLastPage_IsNoCancel() => WithTracker(start: true, (tracker, sentinel) =>
    {
        var owner = new Window(); owner.Show();
        var asked = WebcamCalibrationWindow.ShowDialogWithRecalibrate(owner);
        Dispatcher.UIThread.RunJobs();
        var win = Assert.Single(owner.OwnedWindows.OfType<WebcamCalibrationWindow>());
        win.FindControl<Button>("BtnIntroContinue")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(Gaze(win.Stage, () => LastPage(win)), Error(win));
        win.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Dispatcher.UIThread.RunJobs();
        Assert.True(asked.IsCompleted && asked.Result == true);
        Assert.NotSame(sentinel, tracker.Calibration);
        owner.Close();
    });

    /// <summary>Owner: "we need to give the user always a cupple of sec when the text on screen tells us something". The
    /// words of both calibrations, also when the eyes were not seen, and the last page's before its first bubble.</summary>
    [Fact]
    public void EveryText_StaysLongEnoughToReadIt() => WithTracker(start: true, (tracker, _) =>
    {
        var read = new List<(string Words, long Ms)>();
        void Watch(BubbleStage stage, Func<bool> done, Func<int, long, int>? at)
        {
            string? words = null; long since = 0;
            void Note()
            {
                if (stage.Words == words) return;
                if (words != null) read.Add((words, Clock.GetTimestamp() - since));
                (words, since) = (stage.Words, Clock.GetTimestamp());
            }
            Assert.True(Gaze(stage, () => { Note(); return done(); }, at: at));
        }
        var screen = new Window().Screens.All[0].Bounds;
        var win = OpenAndContinue(screen.Width, screen.Height);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Look at each bubble until it pops", win.Stage.Words);
        Watch(win.Stage, () => LastPage(win), (bubble, _) => bubble == 2 && read.Count < 2 ? -1 : bubble);   // away from the webcam during the third bubble
        long page = Clock.GetTimestamp();
        Assert.True(Gaze(win.Stage, () => win.Stage.BubbleAt != null));
        read.Add(("The pink dot follows your eyes", Clock.GetTimestamp() - page));
        win.Close();

        var quick = new WebcamQuickRecalWindow();
        quick.Show();
        Watch(quick.Stage, () => !quick.IsVisible, null);
        Assert.Equal(new[] { "Look at each bubble until it pops", "Couldn't see your eyes", "The pink dot follows your eyes", "Look at each bubble until it pops", "Done." }, read.Select(r => r.Words));   // only the irises are fed here, so Quick Recal is the one for the calibrated way
        Assert.All(read, r => Assert.True(r.Ms >= 2000, $"\"{r.Words}\" for {r.Ms} ms"));
    });

    /// <summary>Such as 1080p with everything at 200 %, or a small laptop at 150 %.</summary>
    [Theory]
    [InlineData(960, 540)]
    [InlineData(911, 512)]
    public void TheLastPage_BubblesComeUpBesideTheWords_OnASmallScreen(double w, double h) => WithTracker(start: true, (_, _) =>
    {
        var win = OpenAndContinue(w, h);
        Assert.True(Gaze(win.Stage, () => LastPage(win)));
        var words = new[] { "VerifyPanel", "ShortcutHintBanner" }.Select(n => win.FindControl<Border>(n)!.Bounds.Inflate(50)).ToArray();
        var seen = new HashSet<global::Avalonia.Point>();
        for (int t = 0; t < 120000 && seen.Count < 8; t += 100)
        {
            if (win.Stage.BubbleAt is { } at)
            {
                Assert.All(words, r => Assert.False(r.Contains(at), $"{at} is on the words {r} in {win.Bounds.Size}"));
                seen.Add(at);
            }
            Clock.Advance(100); Dispatcher.UIThread.RunJobs();
        }
        Assert.Equal(8, seen.Count);
        win.Close();
    });

    [Theory]
    [InlineData("#FF69B4", true)]     // CCP's own stays as it is
    [InlineData("#2855F0", false)]    // Infection Control
    [InlineData("#000000", false)]
    [InlineData("#FFFFFF", true)]
    public void ADarkModsColour_CanBeReadOnThePanels(string mod, bool stays)
    {
        var (was, now) = (global::Avalonia.Media.Color.Parse(mod), global::ConditioningControlPanel.Avalonia.Controls.Fx.GazeBackdrop.Readable(global::Avalonia.Media.Color.Parse(mod)));
        Assert.Equal(stays, was == now);
        Assert.True(now.R * .3 + now.G * .59 + now.B * .11 > 110, $"{now}");
    }

    /// <summary>A bubble gets a second try. After that the window says why it stops, and nothing has changed.</summary>
    [Fact]
    public void EyesThatAreNotSeen_EndTheCalibration_WithAReason() => WithTracker(start: true, (tracker, sentinel) =>
    {
        var win = OpenAndContinue();
        Assert.True(Gaze(win.Stage, () => Error(win) != null, at: (bubble, _) => bubble == 5 ? -1 : bubble));
        Assert.Equal(WebcamCalibrationWindow.EyesNotSeen, Error(win));
        Assert.Same(sentinel, tracker.Calibration);
        Assert.Null(win.Stage.BubbleAt);
        Assert.Null(win.Stage.Words);
        win.Close();
    });

    [Fact]
    public void Save_IsAtomic_AFailedSaveKeepsTheOldFile() => WithTracker(start: false, (_, _) =>
    {
        Assert.True(new WebcamCalibrationData { Mode = "Old" }.Save());
        var tmp = WebcamCalibrationData.FilePath + ".tmp";
        Directory.CreateDirectory(tmp);   // the temp write cannot happen
        try
        {
            Assert.False(new WebcamCalibrationData { Mode = "New" }.Save());
            Assert.False(WebcamTracker.Instance.ApplyCalibration(new WebcamCalibrationData { Mode = "New" }));
            Assert.Equal("Old", WebcamCalibrationData.Load()!.Mode);
            Assert.NotEqual("New", WebcamTracker.Instance.Calibration?.Mode);
        }
        finally { Directory.Delete(tmp); }
        Assert.True(new WebcamCalibrationData { Mode = "New" }.Save());
        Assert.Equal("New", WebcamCalibrationData.Load()!.Mode);
        Assert.False(File.Exists(tmp));
    });

    [Fact]
    public void NoCamera_ShowsWpfMessage() => WithTracker(start: false, (tracker, _) =>
    {
        var win = new WebcamCalibrationWindow { WindowState = WindowState.Normal, Width = 1280, Height = 720 };
        win.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.True(win.FindControl<Border>("ErrorPanel")!.IsVisible);
        Assert.Equal("Webcam tracking is not running. Start tracking before calibrating.", win.FindControl<TextBlock>("TxtErrorDetail")!.Text);
        win.Close();
    });

    /// <summary>Bubbles that pop by looking: around the words, one after another, for as long as the page is open. While the
    /// calibrated way is the one shown, they correct it: each is looked at 40 right of and 30 above its middle, and that
    /// steady error is what comes out.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]    // the existing camera panic surface stops this tracker
    public void TheLastPage_BubblesPopByLooking_AndPutTheCalibratedWayRight(bool stop) => WithTracker(start: true, (tracker, _) =>
    {
        var win = OpenAndContinue();
        Assert.True(Gaze(win.Stage, () => LastPage(win)), Error(win));
        var pops = new List<(string Path, float Volume)>();
        CoreSettings.Current.MasterVolume = 100;
        CoreAudio.PlayOneShotProvider = (path, volume, _, _, _) => pops.Add((path, volume));
        var words = new[] { "VerifyPanel", "ShortcutHintBanner" }.Select(n => win.FindControl<Border>(n)!.Bounds).ToArray();
        var seen = new List<global::Avalonia.Point>();
        for (int t = 0; t < 60000 && pops.Count < 4; t += 11)
        {
            if (win.Stage.BubbleAt is { } at)
            {
                if (seen.Count == 0 || seen[^1] != at) seen.Add(at);
                Assert.NotNull(Attractor(tracker));
                GazeHandlers(tracker)!(new global::Avalonia.Point(at.X + 40, at.Y - 30));
            }
            Clock.Advance(11);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.Equal(4, pops.Count);
        Assert.Equal(new[] { "Pop.mp3", "Pop2.mp3", "Pop3.mp3" }, pops.Select(p => Path.GetFileName(p.Path)).Distinct().Order());
        Assert.All(pops, p => Assert.Equal((float)Math.Pow(.5, 1.5), p.Volume, 6));   // WPF BubblePop
        Assert.Equal(4, seen.Count);
        Assert.All(seen, p => Assert.DoesNotContain(words, w => w.Inflate(60).Contains(p)));
        var trim = tracker.Calibration!.GazeTrim!;
        Assert.Equal((-40.0, 30.0), (Math.Round(trim.X0, 6), Math.Round(trim.Y0, 6)));
        Assert.Equal(-40, WebcamCalibrationData.Load()!.GazeTrim!.X0, 6);   // saved to the profile file, as WPF
        Assert.True(LastPage(win));

        for (int t = 0; t < 1000 && win.Stage.BubbleAt == null; t += 10) { Clock.Advance(10); Dispatcher.UIThread.RunJobs(); }
        Assert.NotNull(Attractor(tracker));                         // the next one is up already
        if (stop) tracker.Stop();
        else win.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.False(win.IsVisible);
        Assert.Null(Attractor(tracker));
        Assert.Null(GazeHandlers(tracker));
    });

    [Fact]
    public void TheLastPage_ABubbleNobodyLooksAt_Goes_AndChangesNothing() => WithTracker(start: true, (tracker, _) =>
    {
        var win = OpenAndContinue();
        Assert.True(Gaze(win.Stage, () => LastPage(win)), Error(win));
        var saved = tracker.Calibration;
        var seen = new List<global::Avalonia.Point>();
        for (int t = 0; t < 40000; t += 10)
        {
            if (win.Stage.BubbleAt is { } at && (seen.Count == 0 || seen[^1] != at)) seen.Add(at);
            Clock.Advance(10); Dispatcher.UIThread.RunJobs();
        }
        Assert.InRange(seen.Count, 4, 5);
        Assert.Same(saved, tracker.Calibration);
        win.FindControl<Button>("BtnVerifyDone")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(win.IsVisible);
    });

    private sealed class ClosedSource : IFrameSource
    {
        public bool Open() => false;
        public bool Read(Mat bgr) => false;
        public void Dispose() { }
    }

    [Fact]
    public void StartingTracking_ShowsTheLoadingSplash_ThenClosesItAtReady() => WithTracker(start: false, (tracker, _) =>
    {
        var shell = new MainShellWindow();
        shell.Show();
        Dispatcher.UIThread.RunJobs();
        var seen = new List<(double P, string? Text)>();
        WebcamLoadingSplash? shownSplash = null;
        Action<double, string> spy = (p, _) =>
        {
            // Capture the real splash before its 200 ms wall-clock fade can finish during RunJobs.
            shownSplash ??= shell.WebcamLoadingSplashForTests;
            seen.Add((p, shell.WebcamLoadingSplashForTests?.FindControl<TextBlock>("TxtStatus")!.Text));
        };
        tracker.OnStartupProgress += spy;   // after the shell's handler, so it sees the splash the shell made
        try
        {
            Assert.True(tracker.Start(), tracker.LastError);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { 0.08, 0.25, 0.55, 0.92, 1.0 }, seen.Select(x => x.P));
            // WPF WebcamTrackingService.cs:855-889: engine 0.08, camera 0.25, models 0.55, capture 0.92.
            Assert.Equal(new[] { "Preparing eye-tracking engine…", "Opening camera…", "Loading AI models…", "Starting capture…" }, seen.Take(4).Select(x => x.Text));
            Assert.Equal("Ready", seen[4].Text);
            var splash = Assert.IsType<WebcamLoadingSplash>(shownSplash);
            PumpUntilSplashGone(shell);
            Assert.Null(shell.WebcamLoadingSplashForTests);   // faded and closed
            Assert.False(splash.IsVisible);

            // A start that fails says why on the splash instead of vanishing (WPF #300).
            tracker.Stop();
            WebcamTracker.SourceFactory = () => new ClosedSource();
            Assert.False(tracker.Start());
            Dispatcher.UIThread.RunJobs();
            // WPF MainWindow.LabTab.cs:646-648: no camera opened reads as CameraDenied, WPF's fixed line, not the tracker's text.
            Assert.Equal(WebcamTrackingState.CameraDenied, tracker.State);
            Assert.Equal("Camera access denied — enable it in Windows Settings ▸ Privacy ▸ Camera, then try again.",
                shell.WebcamLoadingSplashForTests!.FindControl<TextBlock>("TxtStatus")!.Text);
        }
        finally { tracker.OnStartupProgress -= spy; shell.Close(); }
    });

    // WPF MainWindow.LabTab.cs:637-656, the three fixed lines; every other state leaves the splash up.
    [Theory]
    [InlineData(WebcamTrackingState.CameraInUse, true, "Camera unavailable — it may be in use by another app, or blocked by antivirus / Windows camera privacy.")]
    [InlineData(WebcamTrackingState.CameraDenied, true, "Camera access denied — enable it in Windows Settings ▸ Privacy ▸ Camera, then try again.")]
    [InlineData(WebcamTrackingState.Error, true, "Eye-tracking engine failed to start. See the webcam debug log for details.")]
    [InlineData(WebcamTrackingState.Stopped, true, null)]
    [InlineData(WebcamTrackingState.Starting, false, null)]
    [InlineData(WebcamTrackingState.Tracking, false, null)]
    [InlineData(WebcamTrackingState.FaceLost, false, null)]
    public void WebcamSplashSpeaksWpfsThreeLines(WebcamTrackingState state, bool ends, string? line)
    {
        Assert.Equal(ends, MainShellWindow.WebcamSplashEnds(state, out var shown));
        Assert.Equal(line, shown);
    }

    [Fact]
    public void AFailedModelLoadShowsWpfsEngineLine() => WithTracker(start: false, (tracker, _) =>
    {
        var shell = new MainShellWindow();
        shell.Show();
        Dispatcher.UIThread.RunJobs();
        Action<double, string> spy = (_, _) => { };
        tracker.OnStartupProgress += spy;
        var oldDir = WebcamTracker.ModelDir;
        try
        {
            tracker.Stop();
            WebcamTracker.ModelDir = Path.Combine(Path.GetTempPath(), "ccp-q5-no-models-" + Guid.NewGuid().ToString("N"));
            Assert.False(tracker.Start());
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(WebcamTrackingState.Error, tracker.State);
            Assert.NotNull(tracker.LastError);   // the tracker's own text stays in the log
            Assert.Equal("Eye-tracking engine failed to start. See the webcam debug log for details.",
                shell.WebcamLoadingSplashForTests!.FindControl<TextBlock>("TxtStatus")!.Text);
        }
        finally { WebcamTracker.ModelDir = oldDir; tracker.OnStartupProgress -= spy; shell.Close(); }
    });

    /// <summary>Opens only when the test releases it, so a Stop can land mid-start deterministically.</summary>
    private sealed class GatedSource(bool opened) : IFrameSource
    {
        public readonly ManualResetEventSlim Entered = new(), Release = new();
        public bool Open() { Entered.Set(); Release.Wait(TimeSpan.FromSeconds(30)); return opened; }
        public bool Read(Mat bgr) => false;
        public void Dispose() { }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PanicDuringStart_ClosesTheSplash_WithoutAnError(bool opened) => WithTracker(start: false, (tracker, _) =>
    {
        var shell = new MainShellWindow();
        shell.Show();
        Dispatcher.UIThread.RunJobs();
        var src = new GatedSource(opened);
        WebcamTracker.SourceFactory = () => src;
        try
        {
            var start = tracker.StartAsync();
            Assert.True(src.Entered.Wait(TimeSpan.FromSeconds(30)));
            Dispatcher.UIThread.RunJobs();
            var splash = shell.WebcamLoadingSplashForTests!;
            Assert.Equal("Opening camera…", splash.FindControl<TextBlock>("TxtStatus")!.Text);
            tracker.Stop();   // what panic calls
            src.Release.Set();
            Assert.False(start.Result);
            Assert.True(tracker.StartWasStopped);
            Assert.Equal(WebcamTrackingState.Stopped, tracker.State);
            Assert.False(tracker.IsRunning);
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual(tracker.LastError, splash.FindControl<TextBlock>("TxtStatus")!.Text);
            PumpUntilSplashGone(shell);
            Assert.Null(shell.WebcamLoadingSplashForTests);   // faded at once, no 2.8 s error hold
        }
        finally { src.Release.Set(); shell.Close(); }
    });

    [Fact]
    public void QuickRecal_OpensOnTheCalibratedMonitor() => WithTracker(start: false, (tracker, _) =>
    {
        var screen = new global::Avalonia.Controls.Window().Screens.All[0];
        tracker.Calibration = new WebcamCalibrationData { MonitorBounds = new MonitorBoundsRecord { X = screen.Bounds.X, Y = screen.Bounds.Y } };
        var win = new WebcamQuickRecalWindow();
        Assert.Equal(WindowStartupLocation.Manual, win.WindowStartupLocation);
        Assert.Equal(screen.Bounds.Position, win.Position);
        // WPF App.GetWebcamCalibrationScreen/ApplyCalibrationScreenPlacement (App.xaml.cs:1408-1457): the user's
        // monitor choice, and an unplugged saved monitor falls back to primary - never left to CenterScreen.
        var s = CoreSettings.Current;
        var oldScreen = s.WebcamCalibrationScreen;
        try
        {
            s.WebcamCalibrationScreen = "unplugged-display";
            var primary = System.Linq.Enumerable.FirstOrDefault(new global::Avalonia.Controls.Window().Screens.All, x => x.IsPrimary) ?? screen;
            var fallback = new WebcamQuickRecalWindow();
            Assert.Equal(WindowStartupLocation.Manual, fallback.WindowStartupLocation);
            Assert.Equal(primary.Bounds.Position, fallback.Position);
        }
        finally { s.WebcamCalibrationScreen = oldScreen; }
    });

    private static object? Handlers(WebcamTracker tracker, string which) =>
        typeof(WebcamTracker).GetField(which, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(tracker);
    private static Action<global::Avalonia.Point>? GazeHandlers(WebcamTracker tracker) => (Action<global::Avalonia.Point>?)Handlers(tracker, nameof(WebcamTracker.OnGazeMove));

    /// <summary>The tracker's current gaze attractor (Core GazeLock's private target), null when cleared.</summary>
    private static object? Attractor(WebcamTracker tracker)
    {
        var lk = typeof(WebcamTracker).GetField("_gazeLock", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(tracker)!;
        return typeof(GazeLock).GetField("_target", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(lk);
    }

    [Fact]
    public void TheLastPage_PanicClosesTheWindow_AndClearsTheAttractor() => WithTracker(start: true, (tracker, _) =>
    {
        var win = OpenAndContinue();
        Assert.True(Gaze(win.Stage, () => win.Stage.BubbleAt != null && LastPage(win)), Error(win));
        Assert.NotNull(Attractor(tracker));
        PanicSurfaces.StopAll("test");   // the real panic pass; its last entry stops the camera
        // The camera entry is fire-and-forget (StopAsync on the pool), so wait for its real completion, bounded.
        Assert.True(SpinWait.SpinUntil(() => Gaze(win.Stage, () => !win.IsVisible, 10), 5000));
        Assert.Null(Attractor(tracker));
        Assert.Null(GazeHandlers(tracker));
    });

    private sealed class ClosedCapture : OpenCvFrameSource.ICapture
    {
        public bool IsOpened() => false;
        public bool Read(Mat frame) => false;
        public void Set(VideoCaptureProperties property, double value) { }
        public void Dispose() { }
    }

    /// <summary>WPF WebcamTrackingService.cs:1311-1315: the camera opens at 0.25 and each slower backend steps the bar
    /// toward 0.45 (0.25 + 0.20 x attempt index / attempts); the models (0.55) wait until a camera opened.</summary>
    [Fact]
    public void ASlowCameraStepsTheSplashBetweenWpfsCameraMarks() => WithTracker(start: false, (tracker, _) =>
    {
        var seen = new List<double>();
        Action<double, string> spy = (p, _) => seen.Add(p);
        tracker.OnStartupProgress += spy;
        try
        {
            tracker.Stop();
            WebcamTracker.SourceFactory = () => new OpenCvFrameSource { Create = (_, _) => new ClosedCapture() };
            Assert.False(tracker.Start());
            Dispatcher.UIThread.RunJobs();
            var n = OpenCvFrameSource.Attempts(OperatingSystem.IsLinux(), OperatingSystem.IsWindows()).Length;
            var expected = new List<double> { 0.08, 0.25 };
            for (int attempt = 2; attempt <= n; attempt++) expected.Add(0.25 + 0.20 * (attempt - 1) / n);
            Assert.Equal(expected, seen);   // no 0.55: the models never load without a camera
        }
        finally { tracker.OnStartupProgress -= spy; }
    });
}
