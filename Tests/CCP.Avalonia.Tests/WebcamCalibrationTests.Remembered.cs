using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using CCP.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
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

    /// <summary>A calibration with these eyes, up to <paramref name="done"/>, else to the last page.</summary>
    private static void Calibrate(WebcamCalibrationWindow win, WebcamTracker tracker, MadeUpEyes eyes, Func<bool>? done = null, Func<int, long, int>? at = null, int frameMs = 30)
    {
        string? stuck = null;
        bool Over() => (done ?? (() => LastPage(win)))() || (stuck = Error(win) ?? (win.OwnedWindows.Count > 0 ? "it asked a question" : LastPage(win) ? "it was done" : win.IsVisible ? null : "it closed")) != null;
        Assert.True(Gaze(win.Stage, Over, 90000, at, frameMs, place => See(tracker, eyes, place, win.Bounds.Size)) && stuck == null, stuck ?? "it never came to that");
    }

    /// <summary>Everything learned so far: that is what the file gets.</summary>
    private static List<GazeLook> Known(WebcamTracker tracker)
    {
        tracker.Remembered.Flush();
        Assert.True(tracker.Remembered.WaitUntilIdle(Long));
        return tracker.Remembered.Screen is { } screen ? GazeMemoryFile.Load(screen.Key).Looks : new();
    }

    /// <summary>Where the dot rests while these eyes look at a place, both as a share of the screen.</summary>
    private static Point Dot(WebcamTracker tracker, MadeUpEyes eyes, double x, double y)
    {
        (double X, double Y)? dot = null;
        for (int i = 0; i < 8; i++) { Clock.Advance(33); dot = tracker.Remembered.Seen(eyes.Look(x * MadeUpEyes.Width, y * MadeUpEyes.Height, WebcamTracker.Seconds)); }
        Assert.NotNull(dot);
        return new Point(dot.Value.X / tracker.Remembered.Screen!.Width, dot.Value.Y / tracker.Remembered.Screen.Height);
    }

    private static string[] Memories() => Directory.GetFiles(CorePaths.UserData, GazeMemoryFile.Pattern);

    /// <param name="nextStart">What could not be deleted at once goes with the next start of the app, or else before the next consent.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFinishedCalibration_IsRemembered_InALockedFile_UntilTheConsentGoes(bool nextStart) => WithEyes((tracker, eyes) =>
    {
        var win = OpenAndContinue();
        Calibrate(win, tracker, eyes, () => win.Stage.Active == 12);
        Assert.Empty(Known(tracker));                              // not saved yet, so not learned yet
        Calibrate(win, tracker, eyes);
        Assert.Equal(13, Known(tracker).Count);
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
            try { GazeMemoryFile.Unlock = null; Assert.Empty(GazeMemoryFile.Load(tracker.Remembered.Screen.Key).Looks); }   // locked to this account
            finally { GazeMemoryFile.Unlock = unlock; }
        }
        else Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));

        var s = CoreSettings.Current;
        var old = (s.WebcamConsentDate, s.WebcamTriggersEnabled, s.FocusGameEnabled);
        var calibration = WebcamCalibrationData.FilePath;
        WebcamTracker.DeleteLeftovers();
        WebcamTracker.ConsentRefused();                            // a consent window closed while the consent stands
        Assert.Single(Memories());                                 // the consent stands, so it stays
        Assert.True(File.Exists(calibration));
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))   // a virus scanner has both open
        using (new FileStream(calibration, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            WebcamTracker.RevokeConsent();
            Assert.False(s.WebcamConsentGiven);
            Assert.False(tracker.Remembered.Trusted);
            Assert.Equal(0, tracker.Remembered.Looks);
        }
        if (nextStart) WebcamTracker.DeleteLeftovers();
        else
        {
            File.WriteAllText(calibration + ".tmp", "half of one");
            tracker.Calibration = new WebcamCalibrationData();     // somebody asked for it meanwhile, and the file was still there
            new WebcamConsentDialog().FindControl<Button>("BtnEnable")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(WebcamConsent.IsCurrent(s));
        }
        (s.WebcamConsentDate, s.WebcamTriggersEnabled, s.FocusGameEnabled) = old;
        Assert.Empty(Memories());
        Assert.False(File.Exists(calibration));
        Assert.False(File.Exists(calibration + ".tmp"));
        Assert.Null(tracker.Calibration);
    });

    /// <summary>A yes to an older text does not cover the eyes: closing the window without a new yes deletes them.</summary>
    [Fact]
    public void AnOutdatedConsentThatIsRefusedForgetsTheEyes() => WithEyes((tracker, eyes) =>
    {
        var s = CoreSettings.Current;
        var version = s.WebcamConsentVersion;
        try
        {
            File.WriteAllBytes(GazeMemoryFile.PathOf("somebody"), new byte[] { 1 });
            s.WebcamConsentVersion = "1.0";
            Assert.False(WebcamConsent.IsCurrent(s));
            var dialog = new WebcamConsentDialog();
            dialog.Show();
            Assert.NotEmpty(Memories());                           // nothing goes while they are still reading
            dialog.Close();
            Assert.Empty(Memories());
        }
        finally { s.WebcamConsentVersion = version; }
    });

    /// <summary>The two ways of finding the dot never take turns: the remembering one's while it is trusted, else the calibrated one's.</summary>
    [Fact]
    public void WhichDotIsShown() => WithEyes((tracker, eyes) =>
    {
        var seen = new List<Point>();
        void Move(Point p) => seen.Add(p);
        tracker.OnGazeMove += Move;
        try
        {
            Point[] Shown((double, double)? remembered, bool failed = false, int wait = 5000)
            {
                seen.Clear();
                tracker.EmitGaze(remembered: remembered, calibrated: (100, 100), failed, DateTime.UtcNow);
                Arrived(() => seen.Count > 0, wait);
                return seen.ToArray();
            }
            Assert.Single(Shown(null));                             // nothing is remembered yet
            eyes.Teach(tracker.Remembered);
            Assert.Equal(new Point(700, 300), Assert.Single(Shown((700, 300))));
            Assert.Empty(Shown(null, wait: 300));                   // a blink: the dot rests, it does not jump to the other way
            Assert.Single(Shown(null, failed: true));               // broken: the calibrated way takes over
        }
        finally { tracker.OnGazeMove -= Move; }
    });

    /// <summary>The tracker holds its events back while a camera frame is under way, so what it sent may come a little later.</summary>
    private static bool Arrived(Func<bool> yet, int ms = 5000)
    {
        for (var sw = System.Diagnostics.Stopwatch.StartNew(); ; Thread.Sleep(1))
        {
            Dispatcher.UIThread.RunJobs();
            if (yet()) return true;
            if (sw.ElapsedMilliseconds > ms) return false;
        }
    }

    [Fact]
    public void ACancelledCalibration_TeachesNothing() => WithEyes((tracker, eyes) =>
    {
        var win = OpenAndContinue();
        Calibrate(win, tracker, eyes, () => win.Stage.Active == 12);
        win.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Assert.True(Gaze(win.Stage, () => !win.IsVisible, 3000));
        Gaze(win.Stage, () => false, 3000);
        Assert.Empty(Known(tracker));
        Assert.False(tracker.Remembered.Collecting);
        Assert.False(tracker.Remembered.Trusted);
    });

    /// <summary>The owner's limit: 20 seconds for a whole try. Thirteen bubbles at half a second to get there and less than
    /// that to rest, and two seconds to read what to do. A webcam that gives half or a third of the frames, as many do
    /// in the evening, may not take all night, and teaches both ways as well. When time runs out all the same, those
    /// bubbles stay away that matter least.</summary>
    [Theory]
    [InlineData(30, 17000, 13)]
    [InlineData(70, 19000, 13)]
    [InlineData(100, 20000, 13)]
    [InlineData(200, 20000, 9)]
    public void AWholeCalibration_TakesLessThanTwentySeconds(int frameMs, int most, int bubbles) => WithEyes((tracker, eyes) =>
    {
        long from = Clock.GetTimestamp();
        var win = OpenAndContinue();
        Calibrate(win, tracker, eyes, frameMs: frameMs);
        Assert.InRange(Clock.GetTimestamp() - from, 13000, most);
        Assert.Equal((bubbles, bubbles), (win.Stage.Places.Length, Known(tracker).Count));
        AssertBothWaysFindTheBubbles(win, tracker, eyes);
        Assert.InRange(Point.Distance(Dot(tracker, eyes, .26, .73), new Point(.26, .73)), 0, bubbles == 13 ? .08 : .18);   // where one of those would have been
    });

    private static void AssertBothWaysFindTheBubbles(WebcamCalibrationWindow win, WebcamTracker tracker, MadeUpEyes eyes)
    {
        AssertTheDotFindsTheBubbles(win, tracker, eyes);
        foreach (var p in win.Stage.Places)
        {
            var (ix, iy) = Iris(p.X, p.Y);
            var old = GazeEngine.Project(tracker.Calibration!, ix, iy)!.Value;
            Assert.InRange(Math.Abs(old.X - p.X) + Math.Abs(old.Y - p.Y), 0, 12);
        }
    }

    private static void AssertTheDotFindsTheBubbles(WebcamCalibrationWindow win, WebcamTracker tracker, MadeUpEyes eyes)
    {
        foreach (var p in win.Stage.Places)
        {
            var its = Dot(tracker, eyes, p.X / win.Bounds.Width, p.Y / win.Bounds.Height);
            Assert.InRange(Math.Abs(its.X - p.X / win.Bounds.Width) + Math.Abs(its.Y - p.Y / win.Bounds.Height), 0, .08);
        }
    }

    /// <summary>The bubbles go by fast, so every other one is reached late: while it is sampled, or only when that would
    /// have been over. The bubble waits, and no way learns what the eyes look like on the bubble before.</summary>
    [Theory]
    [InlineData(750, 30)]
    [InlineData(1050, 30)]
    [InlineData(1050, 100)]   // a slow webcam, which needs longer than that for its samples anyway
    public void EyesThatComeLateToABubble_AreWaitedFor(int late, int frameMs) => WithEyes((tracker, eyes) =>
    {
        long from = Clock.GetTimestamp();
        var win = OpenAndContinue();
        Calibrate(win, tracker, eyes, at: (bubble, ms) => bubble % 2 == 1 && ms < late ? bubble - 1 : bubble, frameMs: frameMs);
        Assert.InRange(Clock.GetTimestamp() - from, 13000, 20000);
        Assert.InRange(win.Stage.Places.Length, frameMs == 30 ? 13 : 9, 13);
        Assert.Equal(win.Stage.Places.Length, Known(tracker).Count);
        AssertBothWaysFindTheBubbles(win, tracker, eyes);
    });

    /// <summary>Lids on their way leave a bubble with too few frames of open eyes for the dot that remembers, while the
    /// calibrated way has enough. The bubble waits for both.</summary>
    [Theory]
    [InlineData(30)]
    [InlineData(70)]
    public void ABlinkOnEveryBubble_CostsNoLook(int frameMs) => WithEyes((tracker, eyes) =>
    {
        var win = OpenAndContinue();
        int bubble = -1; long since = 0;
        Assert.True(Gaze(win.Stage, () => LastPage(win) || Error(win) != null, frameMs: frameMs, also: at =>
        {
            if (win.Stage.Active != bubble) (bubble, since) = (win.Stage.Active, Clock.GetTimestamp());
            if (Clock.GetTimestamp() - since is < 550 or > 850) See(tracker, eyes, at, win.Bounds.Size);
        }));
        Assert.Null(Error(win));
        Assert.Equal((13, 13), (win.Stage.Places.Length, Known(tracker).Count));
        AssertBothWaysFindTheBubbles(win, tracker, eyes);
    });

    [Fact]
    public void ABubbleTheEyesNeverCameTo_IsLearnedByNeitherWay() => WithEyes((tracker, eyes) =>
    {
        var win = OpenAndContinue();
        Calibrate(win, tracker, eyes, at: (bubble, _) => win.Stage.Places[bubble] == new Point(640, 360) ? bubble - 1 : bubble);
        Assert.Equal(12, Known(tracker).Count);
        AssertBothWaysFindTheBubbles(win, tracker, eyes);
    });

    /// <summary>The eyes were on another bubble every time. That is asked before anything changes. The last calibration may
    /// have been a better one, or somebody else's, so whoever sits here says which of them it is to be. What is remembered
    /// stays as it was in any case. With the new one it waits behind: somebody who only was not looking pops the first
    /// bubbles with it, and has their dot back.</summary>
    [Theory]
    [InlineData(true, true, "Try again")]
    [InlineData(true, true, "Keep the last one")]
    [InlineData(true, true, "Use this one")]
    [InlineData(false, true, "Use this one")]   // the last one was made with an older CCP: no eyes are remembered yet
    [InlineData(false, false, "Use this one")]
    [InlineData(false, false, null)]            // Cancel, for whoever has no last one
    public void ACalibrationThatMakesNoSense_IsAskedAbout_AndSpoilsNothing(bool known, bool had, string? answer) => WithEyes((tracker, eyes) =>
    {
        if (known)
        {
            var first = OpenAndContinue();
            Calibrate(first, tracker, eyes);
            Assert.Equal(13, Known(tracker).Count);
            first.Close();
        }
        if (!had) tracker.Calibration = null;
        var before = tracker.Calibration;

        var win = OpenAndContinue();
        MessageDialog? Question() => win.OwnedWindows.OfType<MessageDialog>().SingleOrDefault();
        Calibrate(win, tracker, eyes, () => Question() != null, at: (bubble, _) => (bubble + 5) % 13);
        Assert.Same(before, tracker.Calibration);
        Assert.Equal(known ? 13 : 0, Known(tracker).Count);
        var says = new[] { "BtnOk", "BtnNo", "BtnCancel" }.Select(b => Question()!.FindControl<Button>(b)!).ToList();
        Assert.All(says, b => Assert.True(b.IsVisible));
        Assert.Equal(new[] { "Try again", "Use this one", had ? "Keep the last one" : null }, says.Select(b => (b.Content as TextBlock)?.Text).Select(t => t == Loc.Get("btn_cancel") ? null : t));
        says[answer == "Try again" ? 0 : answer == "Use this one" ? 1 : 2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool kept = answer == "Use this one";
        Assert.True(Gaze(win.Stage, () => LastPage(win) || !win.IsVisible, 5000));
        Assert.Equal(answer == "Try again", win.WantsRecalibrate);
        Assert.Equal(kept, win.IsVisible);
        Assert.Equal(!kept, ReferenceEquals(before, tracker.Calibration));
        Assert.InRange(Known(tracker).Count, known ? 13 : kept ? 9 : 0, known || kept ? 13 : 0);
        Assert.Equal(known && !kept, tracker.Remembers);
        if (known && !kept) Assert.InRange(Point.Distance(Dot(tracker, eyes, .3, .6), new Point(.3, .6)), 0, .08);
        if (known && kept)
        {
            Assert.InRange(PopAll(win, tracker, () => tracker.Remembers, at => tracker.Remembered.Seen(eyes.Look(at.X / 1280 * MadeUpEyes.Width, at.Y / 720 * MadeUpEyes.Height, WebcamTracker.Seconds,
                old: (tracker.Remembered.Screen!.Width - at.X, tracker.Remembered.Screen.Height - at.Y))), at => new Point(1280 - at.X, 720 - at.Y)), 1, 4);
            AssertTheDotFindsTheBubbles(win, tracker, eyes);
        }
        win.Close();
    });

    /// <summary>The last page: the eyes are on each bubble, or where the test puts them, until <paramref name="done"/>.</summary>
    /// <param name="see">One frame of the eyes while a bubble is up.</param>
    /// <param name="dot">Where the dot that is shown is then.</param>
    /// <returns>How many bubbles popped.</returns>
    private static int PopAll(WebcamCalibrationWindow win, WebcamTracker tracker, Func<bool> done, Action<Point> see, Func<Point, Point>? dot = null, int ms = 60000, int frameMs = 30)
    {
        int before = win.Stage.Pops;
        for (int t = 0; t < ms && !done(); t += 10)
        {
            if (win.Stage.BubbleAt is { } at && t % frameMs == 0)
            {
                see(at);
                GazeHandlers(tracker)!(dot?.Invoke(at) ?? at);
            }
            else if (win.Stage.BubbleAt == null) tracker.Remembered.WaitUntilIdle(Long);
            Clock.Advance(10);
            Dispatcher.UIThread.RunJobs();
        }
        return win.Stage.Pops - before;
    }

    /// <summary>The question is open and the webcam goes off (panic, or the consent is taken back), all windows close, or
    /// Escape, which "cancels at any time". Nobody has said that the poor calibration is to be kept.</summary>
    [Theory]
    [InlineData("the webcam goes off")]
    [InlineData("panic")]
    [InlineData("Escape")]
    public void AQuestionThatIsClosedByPanic_IsNoAnswer(string how) => WithEyes((tracker, eyes) =>
    {
        tracker.Calibration = null;                                // else a No would change nothing either
        var win = OpenAndContinue();
        Calibrate(win, tracker, eyes, () => win.OwnedWindows.Count > 0, at: (bubble, _) => (bubble + 5) % 13);
        if (how == "Escape") Assert.Single(win.OwnedWindows).RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        else if (how == "panic") WebcamCalibrationWindow.CloseAllForPanic();
        else tracker.Stop();
        Assert.True(Gaze(win.Stage, () => !win.IsVisible, 3000));
        Gaze(win.Stage, () => false, 3000);
        Assert.Null(tracker.Calibration);
        Assert.False(File.Exists(WebcamCalibrationData.FilePath));
        Assert.Empty(Known(tracker));
        Assert.False(win.WantsRecalibrate);
    });

    /// <summary>Done and Recalibrate have bubbles close by. Whoever goes there with the mouse, or rests their eyes on the
    /// words, looks at no bubble, so none pops. A mouse that only lies there is in nobody's way.</summary>
    [Theory]
    [InlineData("on the button", 0)]
    [InlineData("on the button, the dot a little beside it", 0)]
    [InlineData("beside it, the mouse moves", 0)]
    [InlineData("beside it, the mouse lies still", 1)]
    public void TheLastPage_EyesOnAButton_PopNothing(string how, int pops) => WithEyes((tracker, eyes) =>
    {
        var win = OpenAndContinue();
        Calibrate(win, tracker, eyes);
        var panel = win.FindControl<Border>("VerifyPanel")!.Bounds;
        int frames = 0, popped = 0, near = 0;
        win.MouseMove(new Point(640, 400));
        for (int bubble = 0; near < 3 && bubble < 60; bubble++)
        {
            Assert.True(Gaze(win.Stage, () => win.Stage.BubbleAt != null, 5000));
            var up = win.Stage.BubbleAt!.Value;
            // The nearest place on the panel, for a bubble that a gaze dot over there would pop.
            var there = how == "on the button" ? panel.Deflate(8) : panel.Inflate(40);
            var on = new Point(Math.Clamp(up.X, there.Left, there.Right), Math.Clamp(up.Y, there.Top, there.Bottom));
            if (how.StartsWith("on the button") && !(Math.Abs(on.X - up.X) < 130 && Math.Abs(on.Y - up.Y) < 250))
            {
                Assert.Equal(1, PopAll(win, tracker, () => win.Stage.BubbleAt != up, _ => See(tracker, eyes, up, win.Bounds.Size), null, 9000));
                continue;
            }
            near++;
            if (!how.StartsWith("on the button")) on = up;
            popped += PopAll(win, tracker, () => win.Stage.BubbleAt != up, _ =>
            {
                See(tracker, eyes, on, win.Bounds.Size);
                if (++frames % 10 == 0) win.MouseMove(new Point(640, 400 + (how == "beside it, the mouse moves" ? frames % 100 : 0)));
            }, _ => on, 9000);
        }
        Assert.Equal((3, pops * 3), (near, popped));
        win.Close();
    });

    /// <summary>Somebody CCP knows looks elsewhere on some of the bubbles. It can tell which, so a few of them are no reason to
    /// do it all again; when hardly half are left, the calibrated way could not do much with those.</summary>
    [Theory]
    [InlineData(4, false)]
    [InlineData(6, true)]
    public void SomeBubblesMissed_BySomebodyKnown_TheOthersCount(int missed, bool asked) => WithEyes((tracker, eyes) =>
    {
        var first = OpenAndContinue();
        Calibrate(first, tracker, eyes);
        first.Close();
        var win = OpenAndContinue();
        int Farthest(int bubble) => Enumerable.Range(0, 13).MaxBy(i => Point.Distance(win.Stage.Places[i], win.Stage.Places[bubble]));
        Calibrate(win, tracker, eyes, asked ? () => win.OwnedWindows.Count > 0 : null, at: (bubble, _) => bubble % 2 == 1 && bubble < 2 * missed ? Farthest(bubble) : bubble);
        if (!asked)
        {
            Assert.Equal(13 + 13 - missed, Known(tracker).Count);
            AssertTheDotFindsTheBubbles(win, tracker, eyes);
        }
        win.Close();
    });

    /// <summary>The owner's own first try: the calibrated way could do nothing with his eyes, the dot that remembers could,
    /// and he was asked to do it all again for nothing.</summary>
    [Fact]
    public void WhenOnlyTheCalibratedWayFails_NobodyIsAsked() => WithEyes((tracker, eyes) =>
    {
        var win = OpenAndContinue();
        var noise = new Random(4);
        var irises = Enumerable.Range(0, 13).Select(_ => new Point(noise.NextDouble() * 1280, noise.NextDouble() * 720)).ToArray();
        for (int t = 0; t < 60000 && !LastPage(win); t += 10, Clock.Advance(10))
        {
            if (win.Stage.Active is var i and >= 0 && t % 30 == 0)
            {
                See(tracker, eyes, win.Stage.Places[i], win.Bounds.Size);
                var (ix, iy) = Iris(irises[i].X, irises[i].Y, t);
                win.Stage.OnRawIris(ix, iy);
            }
            else if (win.Stage.Active < 0 && win.Stage.Words == null) { tracker.Remembered.WaitUntilIdle(Long); Thread.Sleep(1); }
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(win.OwnedWindows);
        }
        Assert.True(LastPage(win), Error(win));
        Assert.Equal(13, Known(tracker).Count);                    // also those the calibrated way would have left out
        Assert.True(tracker.Remembered.Trusted);
        win.Close();
    });

    /// <summary>Every bubble popped on the last page teaches the dot that remembers, and the calibrated way, which is not the
    /// one shown, keeps its trim. One nobody popped teaches nothing: nobody knows where the eyes were.</summary>
    [Fact]
    public void TheLastPage_TeachesTheDotThatRemembers_AndLeavesTheOldTrimAlone() => WithEyes((tracker, eyes) =>
    {
        var win = OpenAndContinue();
        Calibrate(win, tracker, eyes);
        Assert.Equal(13, Known(tracker).Count);
        int popped = 0; Point? last = null;
        for (int t = 0; t < 60000 && popped < 5; t += 11)
        {
            if (win.Stage.BubbleAt is { } at)
            {
                Assert.Null(Attractor(tracker));                   // this one is not pulled onto the bubble
                if (t % 33 == 0) See(tracker, eyes, at, win.Bounds.Size);
                GazeHandlers(tracker)!(new Point(at.X + 40, at.Y - 30));   // what the old way would now take out as its own error
                last = at;
            }
            else if (last != null) { popped++; last = null; }
            Clock.Advance(11);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.Equal(5, popped);
        Assert.Null(tracker.Calibration!.GazeTrim);
        Assert.Equal(18, Known(tracker).Count);
        for (int t = 0; t < 20000; t += 10)                        // the eyes are on the words
        {
            if (t % 30 == 0) See(tracker, eyes, new Point(640, 360), win.Bounds.Size);
            GazeHandlers(tracker)!(new Point(640, 360));
            Clock.Advance(10); Dispatcher.UIThread.RunJobs();
        }
        Assert.Equal(18, Known(tracker).Count);
        win.FindControl<Button>("BtnVerifyDone")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    });

    [Theory]
    [InlineData("a little off")]
    [InlineData("well off")]          // the webcam was pushed: everything moves
    [InlineData("other scale")]       // Windows shows things bigger or smaller since: the same places in other numbers
    [InlineData("scale comes late")]  // some desktops tell a window its scale only after it has come up
    [InlineData("odd size")]          // and some give a window, the calibration's too, a size and a scale that do not make up the screen
    [InlineData("a panel")]           // took some of the calibration's window
    [InlineData("other monitor")]     // the bubbles of this window are not on the calibrated one: nothing can be learned from them
    [InlineData("other size")]        // the same monitor, at another resolution since
    [InlineData("eyes not seen")]
    [InlineData("hardly seen")]       // on the first third of the bubble's way
    [InlineData("half seen")]         // looked away in the middle of it, and came back
    [InlineData("slow webcam")]
    [InlineData("very slow webcam")]  // too slow for a floating bubble: the five come up after all
    [InlineData("still loading")]     // opened right after the webcam came on
    [InlineData("stares")]            // at one place, while the bubble floats on
    [InlineData("somebody else")]
    public void QuickRecal_WithTheDotThatRemembers_TeachesIt_AndKeepsTheOldOffset(string how) => WithEyes((tracker, eyes) =>
    {
        var screen = new Window().Screens.All[0].Bounds;
        double scale = how is "other scale" or "scale comes late" ? 1.25 : 1;
        int less = how == "other size" ? 240 : how == "odd size" ? screen.Width / 5 : 0;
        tracker.SetCalibrationLive(new WebcamCalibrationData
        {
            RuntimeOffset = new RuntimeOffsetData { Dx = 5, Dy = 7 },
            MonitorBounds = new MonitorBoundsRecord
            {
                DeviceName = "test", DpiScale = scale, X = screen.X + (how == "other monitor" ? screen.Width : 0), Y = screen.Y,
                Width = (int)((screen.Width - less) / scale), Height = (int)((screen.Height - (how == "a panel" ? 48 : how == "odd size" ? screen.Height / 5 : 0)) / scale),
            },
        });
        eyes.Teach(tracker.Remembered, tracker.Remembered.Screen);
        Assert.Equal(16, Known(tracker).Count);
        double off = how == "well off" ? .15 : 0;                   // of the width
        long from = Clock.GetTimestamp();
        var win = new WebcamQuickRecalWindow();
        if (how == "still loading")
        {
            var its = tracker.Remembered.Screen!;
            tracker.Remembered.UseScreen(its with { Key = "another" });
            tracker.Remembered.UseScreen(its);
        }
        win.Show();
        var heading = win.FindControl<StackPanel>("Heading")!;
        if (how == "odd size") (win.Width, win.Height) = (tracker.Calibration!.MonitorBounds!.Width, tracker.Calibration.MonitorBounds.Height);
        bool late = how == "scale comes late";
        string? last = null, first = null;
        long? up = null, read = null;
        var who = how == "somebody else" ? new MadeUpEyes(2) : eyes;
        bool Done()
        {
            last = win.Stage.Words ?? last;
            if (first == null && last != null) (first, up) = (last, Clock.GetTimestamp());
            Assert.False(win.Stage.Places.Length == 1 && win.Stage.Active == 0 && heading.IsVisible, "words where the bubble comes by");
            if (win.Stage.Active == 0) read ??= Clock.GetTimestamp() - up;
            if (late && last != null)
            {
                late = false;
                Scale(win, 1.25);
                (win.Width, win.Height) = (screen.Width / 1.25, screen.Height / 1.25);
            }
            return !win.IsVisible || Error(win) != null;
        }
        int Seen(int bubble, long ms) => how switch
        {
            "eyes not seen" => -1,
            "hardly seen" => ms < 3000 ? bubble : -1,
            "half seen" => ms is < 3000 or > 5000 ? bubble : -1,
            _ => bubble,
        };
        Assert.True(Gaze(win.Stage, Done, 60000, Seen, how == "slow webcam" ? 100 : how == "very slow webcam" ? 300 : 30,
            at => See(tracker, who, how == "stares" ? new Point(win.Bounds.Width * .4, win.Bounds.Height * .4) : new Point(at.X - off * win.Bounds.Width, at.Y), win.Bounds.Size)));
        Assert.Equal((5.0, 7.0), (tracker.Calibration!.RuntimeOffset!.Dx, tracker.Calibration.RuntimeOffset.Dy));
        bool learned = how is "a little off" or "well off" or "other scale" or "scale comes late" or "odd size" or "a panel" or "half seen" or "slow webcam" or "very slow webcam" or "still loading";
        Assert.Equal(learned, !win.IsVisible);
        if (learned) Assert.InRange(Known(tracker).Count - 16, how switch { "half seen" or "slow webcam" => 9, "very slow webcam" => 5, _ => 14 }, how == "very slow webcam" ? 5 : 16); else Assert.Equal(16, Known(tracker).Count);
        if (learned)
        {
            Assert.Equal(("Follow the bubble with your eyes", "Done."), (first, last));
            Assert.InRange(read!.Value, 2000, 2500);                     // time to read that
            Assert.Equal(how == "other scale" ? .8 : 1, win.Stage.Points, 6);
            Assert.InRange(Clock.GetTimestamp() - from, 11800, how == "very slow webcam" ? 30000 : 13000);
        }
        else
        {
            Assert.Equal(how is "other monitor" or "other size" ? WebcamQuickRecalWindow.OtherScreen : how is "somebody else" or "stares" ? WebcamQuickRecalWindow.NotInLine : WebcamCalibrationWindow.EyesNotSeen, Error(win));
            Assert.Equal(how is "other monitor" or "other size" ? 0 : 1, win.Stage.Places.Length);   // nobody has to follow a bubble for nothing,
            Assert.Equal(how is "other monitor" or "other size", last == null);   // or read about them
        }
        win.Close();
        Assert.False(tracker.Remembered.Collecting);
        Assert.InRange(Dot(tracker, eyes, .35, .3).X, .35 + off - .07, .35 + off + .07);   // also where nobody looked
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ClosedWhileItsWordsAreUp_NothingComesAfterThem(bool quick) => WithTracker(start: true, (tracker, sentinel) =>
    {
        Window win = quick ? new WebcamQuickRecalWindow() : OpenAndContinue();
        var stage = quick ? ((WebcamQuickRecalWindow)win).Stage : ((WebcamCalibrationWindow)win).Stage;
        if (quick) win.Show();
        Assert.True(Gaze(stage, () => stage.Words != null, 1000));
        win.Close();
        Gaze(stage, () => false, 4000);
        Assert.Empty(stage.Places);
        Assert.Null(stage.BubbleAt);
        Assert.Same(sentinel, tracker.Calibration);
    });

    private static void Scale(Window win, double scale)
    {
        var impl = win.PlatformImpl!;
        impl.GetType().GetInterface("IHeadlessWindow")!.GetMethod("SetRenderScaling")!.Invoke(impl, new object[] { scale });
    }

    /// <summary>The dot that remembers broke down in this camera session, so the calibrated way is the one shown, and the
    /// one to put right.</summary>
    [Fact]
    public void QuickRecal_AfterTheDotThatRemembersFailed_CorrectsTheCalibratedWay() => WithEyes((tracker, eyes) =>
    {
        var screen = new Window().Screens.All[0].Bounds;
        var win = OpenAndContinue(screen.Width, screen.Height);
        Calibrate(win, tracker, eyes);
        Assert.Equal(13, Known(tracker).Count);
        win.Close();
        Assert.True(tracker.Remembers);
        tracker.FailRememberedForTest();
        Assert.False(tracker.Remembers);
        Assert.True(tracker.Remembered.Trusted);
        tracker.SetRuntimeOffset(new RuntimeOffsetData { Dx = 150, Dy = -90 }, persist: true);   // so far off it is
        double Miss(double x, double y)
        {
            var (ix, iy) = Iris(x, y);
            var dot = GazeEngine.Project(tracker.Calibration!, ix, iy)!.Value;
            var off = tracker.Calibration!.RuntimeOffset;
            return Point.Distance(new Point(dot.X + (off?.Dx ?? 0), dot.Y + (off?.Dy ?? 0)), new Point(x, y));
        }
        Assert.InRange(Miss(700, 500), 150, 200);
        void Recal()
        {
            var quick = new WebcamQuickRecalWindow();
            quick.Show();
            Assert.True(Gaze(quick.Stage, () => !quick.IsVisible || Error(quick) != null), "it never ended");
            Assert.Null(Error(quick));
        }
        Recal();
        foreach (var (x, y) in new[] { (700.0, 500.0), (300.0, 1000.0), (1700.0, 200.0) }) Assert.InRange(Miss(x, y), 0, 15);

        // Had it been made when Windows showed everything a quarter bigger, its numbers would be that much smaller, and the
        // middle of the screen would be at 768, 432 to it.
        var was = tracker.Calibration!.RuntimeOffset!;
        var on = tracker.Calibration!.MonitorBounds!;
        (on.DpiScale, on.Width, on.Height) = (1.25, (int)(on.Width / 1.25), (int)(on.Height / 1.25));
        Recal();
        Assert.InRange(tracker.Calibration!.RuntimeOffset!.Dx - was.Dx, 768 - 960 - 30, 768 - 960 + 30);
        Assert.InRange(tracker.Calibration!.RuntimeOffset!.Dy - was.Dy, 432 - 540 - 30, 432 - 540 + 30);
    });

    /// <summary>Some Linux desktops move or shrink a window without a frame when it comes up, to make room for their panel.
    /// The bubbles shall be where the calibration has them.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWindowMovedOrShrunkWhenItOpens_IsPutBackOnce(bool quick) => WithTracker(start: true, (_, _) =>
    {
        var screen = new Window().Screens.All[0];
        Window win = quick ? new WebcamQuickRecalWindow() : new WebcamCalibrationWindow();
        if (!quick) WebcamCalibrationWindow.PlaceOnCalibratedScreen(win);
        win.Height -= 44;
        win.Position = new PixelPoint(0, 44);
        win.Show();
        Dispatcher.UIThread.RunJobs();
        win.UpdateLayout();
        Assert.Equal(screen.Bounds.Position, win.Position);
        Assert.Equal(screen.Bounds.Size.ToSize(1), win.Bounds.Size);
        win.Height -= 100;                                         // later it is whoever does it
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(screen.Bounds.Height - 100, win.Height);
        win.Close();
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
            int moves = 0;
            void Count(Point _) => moves++;
            double? Clicked()
            {
                tracker.OnGazeMove += Count;
                try
                {
                    for (int i = 0; i < 5; i++) { int before = moves; tracker.EmitProjectedGaze(100, 100, DateTime.UtcNow); Assert.True(Arrived(() => moves > before)); }
                }
                finally { tracker.OnGazeMove -= Count; }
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
            for (int i = 0; i < 40; i++) { int before = seen.Count; tracker.EmitRememberedGaze(530, 500, DateTime.UtcNow); Assert.True(Arrived(() => seen.Count > before)); }
            Assert.InRange(seen[^1].X, 500, 503);
            int held = seen.Count;
            tracker.EmitRememberedGaze(605, 480, DateTime.UtcNow);
            Assert.True(Arrived(() => seen.Count > held));
            Assert.Equal(new Point(605, 480), seen[held]);         // there at once, no gliding, no pull from two radii away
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
