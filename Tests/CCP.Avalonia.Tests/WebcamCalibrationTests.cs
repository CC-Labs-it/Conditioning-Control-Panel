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
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Webcam;
using OpenCvSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Webcam slice 5: the 16-point calibration over Core WebcamCalibrationFit, fed synthetic iris
/// vectors on a tracker whose frame source is blank (never a camera).</summary>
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

    [Fact]
    public void MouthPrompts_ConsumeEventsAndUnsubscribeOnPanic() => WithTracker(start: true, (tracker, _) =>
    {
        var win = OpenAndContinue();
        var prompt = win.FindControl<TextBlock>("TxtValidationPrompt")!;
        var detail = win.FindControl<TextBlock>("TxtValidationDetail")!;
        var field = typeof(WebcamTracker).GetField("OnMouthOpen", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        Action? Mouths() => (Action?)field.GetValue(tracker);
        Assert.True(Gaze(win, () => prompt.Text == "Open your mouth wide"));
        Assert.NotNull(Mouths());
        void PumpUntil(Func<bool> done)
        {
            // Await the asynchronous TCS continuation without spending the synthetic gesture timeout:
            // run the dispatcher until a text change satisfies done() (a signal, not a sleep).
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            void Check(object? s, AvaloniaPropertyChangedEventArgs e) { if (done()) cts.Cancel(); }
            prompt.PropertyChanged += Check; detail.PropertyChanged += Check;
            try { if (!done()) Dispatcher.UIThread.MainLoop(cts.Token); }
            finally { prompt.PropertyChanged -= Check; detail.PropertyChanged -= Check; }
            Assert.True(done());
        }
        Mouths()!.Invoke();
        PumpUntil(() => detail.Text == "Detected.");
        Clock.Advance(700);
        PumpUntil(() => detail.Text == "Good — close, and once more in a moment…");
        Clock.Advance(1000);
        PumpUntil(() => prompt.Text == "Open your mouth wide again");
        Assert.NotNull(Mouths());
        var queued = Mouths();
        tracker.Stop(); Dispatcher.UIThread.RunJobs();
        Assert.Null(Mouths());
        var text = detail.Text;
        queued!(); Assert.Equal(text, detail.Text);
    });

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

    /// <summary>Audit c31 item 15: Verify's live cursor is the shared gaze cursor overlay held by WPF's
    /// "calibration-verify" key (WebcamCalibrationWindow.xaml.cs:519, :556), spanning the virtual screen, and a
    /// tracker stop (panic) that closes the window releases it (WPF :185).</summary>
    [Fact]
    public void Verify_HoldsTheSharedGazeCursor_AndATrackerStopReleasesIt() => WithTracker(start: true, (tracker, _) =>
    {
        var make = (ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.MakeClickThrough, ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.IsTransparent);
        ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.IsTransparent = _ => true;
        ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.MakeClickThrough = _ => true;
        try
        {
            var win = OpenAndContinue();
            Assert.True(Gaze(win, () => win.FindControl<Border>("VerifyPanel")!.IsVisible));
            Assert.Null(win.FindControl<Control>("VerifyCursor"));   // no in-window dot any more
            win.FindControl<Button>("BtnVerifyAccuracy")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.IsShowing(
                ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.VerifyKey));
            var cursor = Assert.IsType<ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor>(
                ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.Active);
            Assert.Equal(ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.VirtualScreen(cursor), cursor.SpanPx);
            GazeHandlers(tracker)!(new global::Avalonia.Point(400, 300));
            Assert.True(cursor.HasGaze);
            tracker.Stop(); Dispatcher.UIThread.RunJobs();
            Assert.False(win.IsVisible);
            Assert.False(ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.IsShowing(
                ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.VerifyKey));
            Assert.Null(ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.Active);
        }
        finally
        {
            ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.CloseActive();
            (ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.MakeClickThrough, ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.IsTransparent) = make;
        }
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
        // Verify and the bubble test hold the shared gaze cursor overlay (audit c31 item 15); headless has no
        // click-through, so the overlay is allowed here and closed after each body.
        var makeClickThrough = (ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.MakeClickThrough, ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.IsTransparent);
        ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.IsTransparent = _ => true;
        ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.MakeClickThrough = _ => true;
        try
        {
            s.WebcamConsentGiven = true;
            s.WebcamConsentVersion = WebcamConsent.ConsentVersion;
            WebcamTracker.SourceFactory = () => new BlankSource();
            WebcamCalibrationData.DeleteIfExists();
            tracker.Calibration = sentinel;
            // The bubble test scores LastPreLockGaze when the tracker has one. These tests feed the gaze
            // handlers directly, so a point an earlier test emitted on the shared Instance (the drift hook
            // test, #4289) must not stand in for the aim here.
            ClearPreLockGaze(tracker);
            if (start) Assert.True(tracker.Start(), tracker.LastError);
            body(tracker, sentinel);
        }
        finally
        {
            WebcamCalibrationWindow.Time = TimeProvider.System;
            ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.CloseActive();
            (ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.MakeClickThrough, ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.IsTransparent) = makeClickThrough;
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

    private static WebcamCalibrationWindow OpenAndContinue()
    {
        var win = new WebcamCalibrationWindow { WindowState = WindowState.Normal, Width = 1280, Height = 720 };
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

    /// <summary>Looks at whichever dot is up, feeding one iris sample per 10 ms of window time, until
    /// <paramref name="done"/> or <paramref name="ms"/> of window time have passed.</summary>
    private static bool Gaze(WebcamCalibrationWindow win, Func<bool> done, int ms = 60000)
    {
        int k = 0;
        for (int t = 0; t < ms; t += 10, Clock.Advance(10))
        {
            if (win.ActiveDotIndex is var i and >= 0 && i < win.Positions.Length)
            {
                var (ix, iy) = Iris(win.Positions[i].Screen.X, win.Positions[i].Screen.Y, k++);
                win.OnHeadPose(0, 0);
                win.OnRawIris(ix, iy);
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
        Assert.True(Gaze(win, () => verify.IsVisible), win.FindControl<TextBlock>("TxtErrorDetail")!.Text);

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
                Assert.True(Gaze(win, () => verify.IsVisible), win.FindControl<TextBlock>("TxtErrorDetail")!.Text);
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
    [InlineData(true)]    // Escape during the gesture checks, with the candidate already live
    [InlineData(false)]   // panic: tracking stops during the gesture checks
    public void Cancel_SavesNothing_AndPutsTheOldCalibrationBack(bool escape) => WithTracker(start: true, (tracker, sentinel) =>
    {
        var win = OpenAndContinue();
        var validation = win.FindControl<Grid>("ValidationPanel")!;
        // Both stop with the unsaved candidate already live, so they prove the restore.
        Assert.True(Gaze(win, () => validation.IsVisible && tracker.Calibration?.Mode == "SixteenPoint"));
        if (escape) win.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        else tracker.Stop();
        Assert.True(Gaze(win, () => !win.IsVisible, 3000));
        Assert.False(File.Exists(WebcamCalibrationData.FilePath));
        Assert.Same(sentinel, tracker.Calibration);
        Assert.False(WebcamCalibrationWindow.IsShowing);
    });

    [Fact]
    public void RevokeDuringCalibration_IsNotUndoneByTheClose() => WithTracker(start: true, (tracker, _) =>
    {
        var win = OpenAndContinue();
        var validation = win.FindControl<Grid>("ValidationPanel")!;
        Assert.True(Gaze(win, () => validation.IsVisible && tracker.Calibration?.Mode == "SixteenPoint"));
        var s = CoreSettings.Current;
        var old = (s.WebcamConsentDate, s.WebcamTriggersEnabled, s.FocusGameEnabled);
        WebcamTracker.RevokeConsent();   // stops tracking, drops the calibration; the window closes
        (s.WebcamConsentDate, s.WebcamTriggersEnabled, s.FocusGameEnabled) = old;
        Assert.True(Gaze(win, () => !win.IsVisible, 3000));
        Assert.Null(tracker.Calibration);
        Assert.False(File.Exists(WebcamCalibrationData.FilePath));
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

    [Fact]
    public void Verify_ShowsALiveGazeCursor_For15Seconds() => WithTracker(start: true, (tracker, _) =>
    {
        var win = OpenAndContinue();
        var verify = win.FindControl<Border>("VerifyPanel")!;
        Assert.True(Gaze(win, () => verify.IsVisible));
        bool Holding() => ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.IsShowing(
            ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.VerifyKey);
        var status = win.FindControl<TextBlock>("TxtVerifyStatus")!;
        var gazeField = typeof(WebcamTracker).GetField("OnGazeMove", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        Action<global::Avalonia.Point>? Gazes() => (Action<global::Avalonia.Point>?)gazeField.GetValue(tracker);

        Assert.Null(Gazes());
        win.FindControl<Button>("BtnVerifyAccuracy")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("Move your eyes around — the pink dot should track them. 15s left.", status.Text);
        Assert.True(Holding());   // WPF :519 App.GazeCursor.Show("calibration-verify")

        Clock.Advance(1000); Dispatcher.UIThread.RunJobs();
        Assert.Equal("Move your eyes around — the pink dot should track them. 14s left.", status.Text);
        for (int i = 0; i < 14; i++) { Clock.Advance(1000); Dispatcher.UIThread.RunJobs(); }
        Assert.False(Holding());
        Assert.Null(Gazes());
        Assert.Equal("Click Verify to preview accuracy with a live gaze cursor, or close when ready.", status.Text);
        win.FindControl<Button>("BtnVerifyDone")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BubbleTest_PopsFourTargetsAndReleasesLockOnCloseOrCameraStop(bool stop) => WithTracker(start: true, (tracker, _) =>
    {
        var win = OpenAndContinue();
        var verify = win.FindControl<Border>("VerifyPanel")!;
        Assert.True(Gaze(win, () => verify.IsVisible));
        var popSounds = new List<(string Path, float Volume)>();
        CoreSettings.Current.MasterVolume = 100;
        CoreAudio.PlayOneShotProvider = (path, volume, _, _, _) => popSounds.Add((path, volume));
        var bubble = win.FindControl<global::Avalonia.Controls.Shapes.Ellipse>("TestBubble")!;
        var status = win.FindControl<TextBlock>("TxtBubbleTestStatus")!;
        var summary = win.FindControl<TextBlock>("TxtVerifyStatus")!;
        win.FindControl<Button>("BtnVerifyBubbleTest")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("Bubble 1 / 4 — pop it with your eyes.", status.Text);
        if (Environment.GetEnvironmentVariable("CCP_WEBCAM_BUBBLE_RENDER") is { Length: > 0 } proof)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            using var frame = win.CaptureRenderedFrame();
            frame!.Save(proof);
        }
        var gazeField = typeof(WebcamTracker).GetField("OnGazeMove", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        void Feed(global::Avalonia.Point point) => ((Action<global::Avalonia.Point>)gazeField.GetValue(tracker)!)(point);
        for (int i = 0; i < 500 && !verify.IsVisible; i++)
        {
            double x = Canvas.GetLeft(bubble) + bubble.Width / 2;
            double y = Canvas.GetTop(bubble) + bubble.Height / 2;
            Feed(new global::Avalonia.Point(x, y));
            Dispatcher.UIThread.RunJobs();
            Clock.Advance(33); Dispatcher.UIThread.RunJobs();
        }
        Assert.True(verify.IsVisible);
        Assert.StartsWith("Popped 4 / 4 · average accuracy ", summary.Text);
        Assert.Equal(4, popSounds.Count);
        Assert.All(popSounds, sound =>
        {
            Assert.EndsWith("/bubbles/Pop.mp3", sound.Path.Replace('\\', '/'));
            Assert.Equal((float)Math.Pow(0.5, 1.5), sound.Volume, 6); // WPF BubblePop, distinct from RingFull
        });
        Assert.False(bubble.IsVisible);
        Assert.False(ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.IsShowing(
            ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.BubbleTestKey));   // WPF :848

        win.FindControl<Button>("BtnVerifyBubbleTest")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        double tx = Canvas.GetLeft(bubble) + bubble.Width / 2;
        double ty = Canvas.GetTop(bubble) + bubble.Height / 2;
        if (stop) tracker.Stop(); // the existing camera panic surface stops this tracker
        else win.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.False(win.IsVisible);
        var lockField = typeof(WebcamTracker).GetField("_gazeLock", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var cleared = (GazeLock)lockField.GetValue(tracker)!;
        Assert.Equal((tx + 20, ty), cleared.Apply(tx + 20, ty));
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

    private static Action<global::Avalonia.Point>? GazeHandlers(WebcamTracker tracker) =>
        (Action<global::Avalonia.Point>?)typeof(WebcamTracker).GetField("OnGazeMove", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(tracker);

    /// <summary>The tracker's current gaze attractor (Core GazeLock's private target), null when cleared.</summary>
    private static object? Attractor(WebcamTracker tracker)
    {
        var lk = typeof(WebcamTracker).GetField("_gazeLock", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(tracker)!;
        return typeof(GazeLock).GetField("_target", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(lk);
    }

    private static global::Avalonia.Point BubbleCenter(WebcamCalibrationWindow win)
    {
        var b = win.FindControl<global::Avalonia.Controls.Shapes.Ellipse>("TestBubble")!;
        return new global::Avalonia.Point(Canvas.GetLeft(b) + b.Width / 2, Canvas.GetTop(b) + b.Height / 2);
    }

    [Fact]
    public void BubbleTest_PopsFourBubbles_AndSavesTheTrimFromTheAim() => WithTracker(start: true, (tracker, _) =>
    {
        var win = OpenAndContinue();
        var verify = win.FindControl<Border>("VerifyPanel")!;
        Assert.True(Gaze(win, () => verify.IsVisible));
        win.FindControl<Button>("BtnVerifyBubbleTest")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(win.FindControl<Grid>("BubbleTestPanel")!.IsVisible);
        Assert.True(ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.IsShowing(
            ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.BubbleTestKey));   // WPF :831
        Assert.Equal("Bubble 1 / 4 — pop it with your eyes.", win.FindControl<TextBlock>("TxtBubbleTestStatus")!.Text);
        Assert.NotNull(Attractor(tracker));

        // Look 40 right of and 30 above each bubble: inside the dwell ellipse, so all four pop, and that
        // steady aim error is what the recal fit takes out.
        var seen = new List<global::Avalonia.Point>();
        for (int t = 0; t < 60000 && !verify.IsVisible; t += 11)
        {
            var c = BubbleCenter(win);
            if (seen.Count == 0 || seen[^1] != c) seen.Add(c);
            GazeHandlers(tracker)?.Invoke(new global::Avalonia.Point(c.X + 40, c.Y - 30));
            Clock.Advance(11);
            Dispatcher.UIThread.RunJobs();
        }

        var spots = BubbleAccuracyTest.ProbeSpots(win.Bounds.Width, win.Bounds.Height, 114);
        Assert.Equal(spots.Select(p => new global::Avalonia.Point(p.X, p.Y)), seen);
        Assert.Equal("Popped 4 / 4 · average accuracy 50 px · recalibrated from your aim (50→0 px). Run it again to verify!",
            win.FindControl<TextBlock>("TxtVerifyStatus")!.Text);
        var trim = tracker.Calibration!.GazeTrim!;
        Assert.Equal((-40.0, 30.0), (Math.Round(trim.X0, 6), Math.Round(trim.Y0, 6)));
        Assert.Equal(-40, WebcamCalibrationData.Load()!.GazeTrim!.X0, 6);   // saved to the profile file, as WPF
        Assert.Null(Attractor(tracker));
        Assert.Null(GazeHandlers(tracker));
        Assert.False(ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.IsShowing(
            ConditioningControlPanel.Avalonia.Views.Overlays.GazeDebugCursor.BubbleTestKey));
        win.FindControl<Button>("BtnVerifyDone")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    });

    [Fact]
    public void BubbleTest_NoGaze_TimesOutEveryBubble_AndAppliesNothing() => WithTracker(start: true, (tracker, _) =>
    {
        var win = OpenAndContinue();
        var verify = win.FindControl<Border>("VerifyPanel")!;
        Assert.True(Gaze(win, () => verify.IsVisible));
        var saved = tracker.Calibration;
        win.FindControl<Button>("BtnVerifyBubbleTest")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(Gaze(win, () => win.FindControl<TextBlock>("TxtBubbleTestStatus")!.Text == "Moving on…", 10200));
        Assert.True(Gaze(win, () => verify.IsVisible, 4 * 10600));
        Assert.Equal("Couldn't pop any bubbles — tracking may be off for this setup. Consider recalibrating.",
            win.FindControl<TextBlock>("TxtVerifyStatus")!.Text);
        Assert.Same(saved, tracker.Calibration);
        Assert.Null(WebcamCalibrationData.Load()!.GazeTrim);
        win.FindControl<Button>("BtnVerifyDone")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    });

    [Fact]
    public void BubbleTest_PanicClosesTheWindow_AndClearsTheAttractor() => WithTracker(start: true, (tracker, _) =>
    {
        var win = OpenAndContinue();
        var verify = win.FindControl<Border>("VerifyPanel")!;
        Assert.True(Gaze(win, () => verify.IsVisible));
        win.FindControl<Button>("BtnVerifyBubbleTest")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.NotNull(Attractor(tracker));
        PanicSurfaces.StopAll("test");   // the real panic pass; its last entry stops the camera
        // The camera entry is fire-and-forget (StopAsync on the pool), so wait for its real completion, bounded.
        Assert.True(SpinWait.SpinUntil(() => Gaze(win, () => !win.IsVisible, 10), 5000));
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
