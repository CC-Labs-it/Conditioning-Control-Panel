using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Webcam;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class LinuxEyeTrackingCalibrationTests
{
    private static void EnsureAvalonia()
    {
        if (Application.Current is null)
            Program.BuildAvaloniaApp()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static Screen MakeScreen(string name, PixelRect bounds, double scaling, bool primary)
    {
        var screen = (Screen)Activator.CreateInstance(typeof(PlatformScreen),
            new object[] { new PlatformHandle(IntPtr.Zero, "test") })!;
        typeof(Screen).GetProperty(nameof(Screen.DisplayName))!.SetValue(screen, name);
        typeof(Screen).GetProperty(nameof(Screen.Bounds))!.SetValue(screen, bounds);
        typeof(Screen).GetProperty(nameof(Screen.WorkingArea))!.SetValue(screen, bounds);
        typeof(Screen).GetProperty(nameof(Screen.Scaling))!.SetValue(screen, scaling);
        typeof(Screen).GetProperty(nameof(Screen.IsPrimary))!.SetValue(screen, primary);
        return screen;
    }

    private sealed class BlankSource : IFrameSource
    {
        public bool Open() => true;
        public bool Read(OpenCvSharp.Mat bgr) { bgr.Create(480, 640, OpenCvSharp.MatType.CV_8UC3); bgr.SetTo(OpenCvSharp.Scalar.All(0)); Thread.Sleep(20); return true; }
        public void Dispose() { }
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _now;
        private readonly List<(long Due, TimerCallback Cb, object? State)> _timers = new();
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _now;
        public override ITimer CreateTimer(TimerCallback cb, object? state, TimeSpan due, TimeSpan period)
        {
            var entry = (_now + (long)due.TotalMilliseconds, cb, state);
            _timers.Add(entry);
            return new Handle(() => _timers.Remove(entry));
        }
        public void Advance(int ms)
        {
            _now += ms;
            foreach (var entry in _timers.Where(t => t.Due <= _now).ToList())
            {
                _timers.Remove(entry);
                entry.Cb(entry.State);
            }
        }
        private sealed class Handle(Action remove) : ITimer
        {
            public bool Change(TimeSpan due, TimeSpan period) => false;
            public void Dispose() => remove();
            public ValueTask DisposeAsync() { remove(); return default; }
        }
    }

    [Fact]
    public void MultiMonitorFractionalDpi_ReconcilesToWindowDesktopScalingAndRequestsNativeFullscreen() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureAvalonia();
        var oldQuery = ScreenList.QueryOverride;
        var oldPrepare = WebcamCalibrationWindow.PrepareNativeFullscreen;
        var s = CoreSettings.Current;
        var oldScreen = s.WebcamCalibrationScreen;
        var primary = MakeScreen("DP-1", new PixelRect(0, 0, 1920, 1080), 1.0, primary: true);
        var secondaryBounds = new PixelRect(1920, 0, 3328, 1872);
        var secondary = MakeScreen("HDMI-1", secondaryBounds, 124.0 / 96.0, primary: false);
        var prepared = new List<(Window Window, PixelRect Bounds)>();
        var owner = new Window { Width = 600, Height = 400 };
        var cal = new WebcamCalibrationWindow();
        var quick = new WebcamQuickRecalWindow();
        var tracker = new WebcamGazeTrackerWindow();
        try
        {
            ScreenList.QueryOverride = _ => new[] { primary, secondary };
            s.WebcamCalibrationScreen = "HDMI-1";
            WebcamCalibrationWindow.PrepareNativeFullscreen = (w, rect) =>
            {
                prepared.Add((w, rect));
                return true;
            };

            Assert.True(cal.CanResize);
            Assert.True(quick.CanResize);
            Assert.True(tracker.CanResize);

            // Pre-map uses Screen.Scaling (for Windows mixed-DPI / native X11).
            WebcamCalibrationWindow.PlaceOnCalibratedScreen(cal, owner);
            Assert.Equal(WindowStartupLocation.Manual, cal.WindowStartupLocation);
            Assert.Equal(secondaryBounds.Position, cal.Position);
            Assert.InRange(cal.Width, 2576.0, 2577.0);
            Assert.InRange(cal.Height, 1449.0, 1450.0);

            // Once mapped at DesktopScaling == 1.0 (XWayland fractional DPI), reconciliation expands
            // to the full physical monitor DIPs and enters FullScreen after native prep.
            cal.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(prepared, p => ReferenceEquals(p.Window, cal) && p.Bounds == secondaryBounds);
            Assert.Equal(secondaryBounds.Position, cal.Position);
            Assert.Equal(3328.0, cal.Width, 1);
            Assert.Equal(1872.0, cal.Height, 1);
            Assert.Equal(WindowState.FullScreen, cal.WindowState);

            // Quick Recal and Gaze Tracker share the exact same monitor reconciliation and fullscreen path.
            WebcamCalibrationWindow.PlaceOnCalibratedScreen(quick, owner);
            quick.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(prepared, p => ReferenceEquals(p.Window, quick) && p.Bounds == secondaryBounds);
            Assert.Equal(3328.0, quick.Width, 1);
            Assert.Equal(1872.0, quick.Height, 1);
            Assert.Equal(WindowState.FullScreen, quick.WindowState);

            WebcamCalibrationWindow.PlaceOnCalibratedScreen(tracker, owner);
            tracker.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(prepared, p => ReferenceEquals(p.Window, tracker) && p.Bounds == secondaryBounds);
            Assert.Equal(3328.0, tracker.Width, 1);
            Assert.Equal(1872.0, tracker.Height, 1);
            Assert.Equal(WindowState.FullScreen, tracker.WindowState);
        }
        finally
        {
            if (cal.IsVisible) cal.Close();
            if (quick.IsVisible) quick.Close();
            if (tracker.IsVisible) tracker.Close();
            if (owner.IsVisible) owner.Close();
            ScreenList.QueryOverride = oldQuery;
            WebcamCalibrationWindow.PrepareNativeFullscreen = oldPrepare;
            s.WebcamCalibrationScreen = oldScreen;
        }
    });

    [Fact]
    public void MultiMonitorFractionalDpi_CalibrationFitAndLiveGazeMapEdgeToEdge() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureAvalonia();
        var s = CoreSettings.Current;
        var oldSettings = (s.WebcamConsentGiven, s.WebcamConsentVersion, s.WebcamCalibrated, s.WebcamCalibrationMode,
            s.WebcamCalibrationScreen, s.RestrictGazeContentToCalibratedScreen, s.MasterVolume);
        var oldQuery = ScreenList.QueryOverride;
        var oldEnumerate = WebcamScreens.Enumerate;
        var oldPrepare = WebcamCalibrationWindow.PrepareNativeFullscreen;
        var oldSource = WebcamTracker.SourceFactory;
        var oldAudio = CoreAudio.PlayOneShotProvider;
        var oldCursor = (GazeDebugCursor.MakeClickThrough, GazeDebugCursor.IsTransparent);
        var tracker = WebcamTracker.Instance;
        var oldCal = tracker.Calibration;
        var clock = new ManualClock();
        WebcamCalibrationWindow.Time = clock;

        var leftScreen = MakeScreen("DP-1", new PixelRect(-1920, 0, 1920, 1080), 1.0, primary: true);
        // Empty DisplayName exercises the position fallback ("0,0") and fractional Screen.Scaling = 1.5
        // while XWayland RenderScaling stays 1.0.
        var targetBounds = new PixelRect(0, 0, 2560, 1440);
        var targetScreen = MakeScreen("", targetBounds, 1.5, primary: false);

        WebcamCalibrationWindow? win = null;
        try
        {
            s.WebcamConsentGiven = true;
            s.WebcamConsentVersion = WebcamConsent.ConsentVersion;
            s.WebcamCalibrationScreen = WebcamScreens.Name(targetScreen);
            s.RestrictGazeContentToCalibratedScreen = true;
            s.MasterVolume = 0;
            CoreAudio.PlayOneShotProvider = (_, _, _, _, _) => { };
            ScreenList.QueryOverride = _ => new[] { leftScreen, targetScreen };
            WebcamScreens.Enumerate = () => new[] { leftScreen, targetScreen };
            WebcamCalibrationWindow.PrepareNativeFullscreen = (_, _) => false;
            GazeDebugCursor.MakeClickThrough = _ => true;
            GazeDebugCursor.IsTransparent = _ => true;
            WebcamTracker.SourceFactory = () => new BlankSource();
            WebcamCalibrationData.DeleteIfExists();
            Assert.True(tracker.Start(), tracker.LastError);

            win = new WebcamCalibrationWindow();
            win.Stage.Order = (places, w, h) => CalibrationBubbles.Shuffled(places, w, h, new Random(1));
            WebcamCalibrationWindow.PlaceOnCalibratedScreen(win, null);
            win.Show();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            // Window expanded from 2560/1.5 (~1707) to full 2560x1440 at RenderScaling=1.0.
            Assert.Equal(2560.0, win.Bounds.Width, 1);
            Assert.Equal(1440.0, win.Bounds.Height, 1);

            win.FindControl<Button>("BtnIntroContinue")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            // Verify all 13 calibration bubbles span the full 2560x1440 monitor, not a shrunk sub-rect.
            var verify = win.FindControl<Border>("VerifyPanel")!;
            int k = 0;
            bool reachedVerify = false;
            for (int t = 0; t < 60000; t += 10, clock.Advance(10))
            {
                if (win.Stage.Active is var i and >= 0 && i < win.Stage.Places.Length)
                {
                    var p = win.Stage.Places[i];
                    double ix = (p.X - 1280.0) / 3000.0;
                    double iy = (p.Y - 720.0) / 3000.0;
                    double jitter = ((k++ * 7919) % 11 - 5) * 1e-5;
                    win.Stage.OnHeadPose(0, 0);
                    win.Stage.OnRawIris(ix + 0.3 * ix * iy + jitter, iy + 0.2 * ix * ix - jitter);
                }
                else if (win.Stage.Words == null)
                {
                    tracker.Remembered.WaitUntilIdle(TimeSpan.FromSeconds(10));
                    Thread.Sleep(1);
                }
                Dispatcher.UIThread.RunJobs();
                if (verify.IsVisible) { reachedVerify = true; break; }
            }
            Assert.True(reachedVerify, win.FindControl<TextBlock>("TxtErrorDetail")!.Text);
            Assert.Equal(13, win.Stage.Places.Distinct().Count());
            Assert.Equal(WebcamCalibrationFit.EdgeMargin, win.Stage.Places.Min(p => p.X), 1);
            Assert.Equal(2560.0 - WebcamCalibrationFit.EdgeMargin, win.Stage.Places.Max(p => p.X), 1);
            Assert.Equal(WebcamCalibrationFit.EdgeMargin, win.Stage.Places.Min(p => p.Y), 1);
            Assert.Equal(1440.0 - WebcamCalibrationFit.EdgeMargin, win.Stage.Places.Max(p => p.Y), 1);

            // Saved MonitorBounds must preserve full dimensions, valid DeviceName fallback, and RenderScaling.
            var saved = Assert.IsType<WebcamCalibrationData>(WebcamCalibrationData.Load());
            Assert.Equal("0,0", saved.MonitorBounds!.DeviceName);
            Assert.Equal(0, saved.MonitorBounds.X);
            Assert.Equal(0, saved.MonitorBounds.Y);
            Assert.Equal(2560, saved.MonitorBounds.Width);
            Assert.Equal(1440, saved.MonitorBounds.Height);
            Assert.Equal(1.0, saved.MonitorBounds.DpiScale, 3);

            // Live GazeDebugCursor on negative-origin virtual screen (-1920..2560) maps right-edge gaze accurately.
            GazeDebugCursor.Show(GazeDebugCursor.VerifyKey);
            var cursor = Assert.IsType<GazeDebugCursor>(GazeDebugCursor.Active);
            Assert.Equal(new PixelRect(-1920, 0, 4480, 1440), cursor.SpanPx);
            cursor.Move(new Point(2500, 1400));
            Assert.Equal(new Point(2500 - (-1920), 1400), cursor.DotPosition);

            // GazeFocus must accept a target in the outer band (past 2560/1.5 = 1707) on XWayland.
            Assert.True(GazeFocus.TargetOnCalibratedScreen(new Rect(2300, 1200, 100, 100)));
            Assert.False(GazeFocus.TargetOnCalibratedScreen(new Rect(-500, 200, 100, 100)));
        }
        finally
        {
            if (win?.IsVisible == true) win.Close();
            GazeDebugCursor.CloseActive();
            WebcamCalibrationWindow.Time = TimeProvider.System;
            tracker.Stop();
            Dispatcher.UIThread.RunJobs();
            WebcamCalibrationData.DeleteIfExists();
            tracker.Calibration = oldCal;
            ScreenList.QueryOverride = oldQuery;
            WebcamScreens.Enumerate = oldEnumerate;
            WebcamCalibrationWindow.PrepareNativeFullscreen = oldPrepare;
            WebcamTracker.SourceFactory = oldSource;
            CoreAudio.PlayOneShotProvider = oldAudio;
            (GazeDebugCursor.MakeClickThrough, GazeDebugCursor.IsTransparent) = oldCursor;
            (s.WebcamConsentGiven, s.WebcamConsentVersion, s.WebcamCalibrated, s.WebcamCalibrationMode,
                s.WebcamCalibrationScreen, s.RestrictGazeContentToCalibratedScreen, s.MasterVolume) = oldSettings;
        }
    });

    [Fact]
    public void ResolveMonitorIdentity_FallsBackCleanlyWhenScreenFromWindowIsNull()
    {
        var primary = MakeScreen("DP-1", new PixelRect(0, 0, 1920, 1080), 1.0, primary: true);
        var secondary = MakeScreen("HDMI-2", new PixelRect(1920, 0, 2560, 1440), 1.5, primary: false);
        var target = new WebcamCalibrationWindow.TargetMonitorState
        {
            Bounds = secondary.Bounds,
            ScreenScaling = 1.5,
            DeviceName = "HDMI-2",
        };

        // 1. Live origin hits the secondary monitor directly even when ScreenFromWindow is null.
        var byOrigin = WebcamCalibrationWindow.ResolveMonitorIdentity(
            new[] { primary, secondary }, windowScreen: null, liveOrigin: new PixelPoint(1920, 0),
            canvasWidthDip: 2560, canvasHeightDip: 1440, dpiScale: 1.0, target: target, savedMonitorName: "DP-1");
        Assert.Equal(("HDMI-2", 1920, 0), byOrigin);

        // 2. If live origin is off-screen and ScreenFromWindow is null, falls back to target monitor identity.
        var byTarget = WebcamCalibrationWindow.ResolveMonitorIdentity(
            new[] { primary, secondary }, windowScreen: null, liveOrigin: new PixelPoint(-9999, -9999),
            canvasWidthDip: 2560, canvasHeightDip: 1440, dpiScale: 1.0, target: target, savedMonitorName: "DP-1");
        Assert.Equal(("HDMI-2", 1920, 0), byTarget);
    }

    [Fact]
    public void TopLevelFullscreenDialog_DisablesOwnerWithoutTransientOwnershipAndReturnsCloseResult() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureAvalonia();
        var oldMode = OwnedDialog.UseTopLevelFullscreenDialog;
        var owner = new Window { Width = 500, Height = 400 };
        var dialog = new Window { Width = 800, Height = 600 };
        try
        {
            OwnedDialog.UseTopLevelFullscreenDialog = () => true;
            owner.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(owner.IsEnabled);

            var task = dialog.ShowFullscreenDialogSafe<bool?>(owner);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(dialog.Owner);
            Assert.False(owner.IsEnabled);
            Assert.True(dialog.IsVisible);

            dialog.Close(true);
            Dispatcher.UIThread.RunJobs();
            Assert.True(task.IsCompletedSuccessfully);
            Assert.Equal(true, task.Result);
            Assert.True(owner.IsEnabled);

            // Closing the owner while the top-level fullscreen dialog is open closes the dialog too.
            var dialog2 = new Window { Width = 800, Height = 600 };
            var task2 = dialog2.ShowFullscreenDialogSafe<bool?>(owner);
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog2.IsVisible);
            owner.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog2.IsVisible);
            Assert.True(task2.IsCompletedSuccessfully);
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            if (owner.IsVisible) owner.Close();
            OwnedDialog.UseTopLevelFullscreenDialog = oldMode;
        }
    });

    [Fact]
    public void TunnelEscape_CancelsCalibrationQuickRecalAndTrackerEvenWhenHandledByChild() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureAvalonia();
        var cal = new WebcamCalibrationWindow { WindowState = WindowState.Normal, Width = 1280, Height = 720 };
        var quick = new WebcamQuickRecalWindow { WindowState = WindowState.Normal, Width = 1280, Height = 720 };
        var tracker = new WebcamGazeTrackerWindow { WindowState = WindowState.Normal, Width = 1280, Height = 720 };
        try
        {
            cal.Show();
            quick.Show();
            tracker.Show();
            Dispatcher.UIThread.RunJobs();

            // Dispatch Escape on a child button with Handled=true to prove the Tunnel handler still cancels.
            var calBtn = cal.FindControl<Button>("BtnErrorClose")!;
            calBtn.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Handled = true });
            var quickBtn = quick.FindControl<Button>("BtnErrorClose")!;
            quickBtn.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Handled = true });
            var trackerBtn = tracker.FindControl<Button>("BtnClose")!;
            trackerBtn.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Handled = true });
            Dispatcher.UIThread.RunJobs();

            Assert.False(cal.IsVisible);
            Assert.False(quick.IsVisible);
            Assert.False(tracker.IsVisible);
        }
        finally
        {
            if (cal.IsVisible) cal.Close();
            if (quick.IsVisible) quick.Close();
            if (tracker.IsVisible) tracker.Close();
        }
    });

    [Fact]
    public void GazeHotPaths_MatchUnnamedScreensWithoutAllocationAndEnumerateOncePerMove() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureAvalonia();
        var oldQuery = ScreenList.QueryOverride;
        var oldEnumerate = WebcamScreens.Enumerate;
        var oldPresent = GazeDebugCursor.Present;
        var tracker = WebcamTracker.Instance;
        var oldCal = tracker.Calibration;

        var primary = MakeScreen("DP-1", new PixelRect(0, 0, 1920, 1080), 1.0, primary: true);
        var unnamed = MakeScreen("", new PixelRect(-1920, 0, 1920, 1080), 1.0, primary: false);
        var screens = new[] { primary, unnamed };
        var cursor = new GazeDebugCursor();
        try
        {
            Assert.True(WebcamScreens.MatchesName(primary, "dp-1"));
            Assert.False(WebcamScreens.MatchesName(primary, "HDMI-1"));
            Assert.True(WebcamScreens.MatchesName(unnamed, "-1920,0"));
            Assert.False(WebcamScreens.MatchesName(unnamed, "-1920,1"));
            Assert.False(WebcamScreens.MatchesName(unnamed, "not-a-coord"));
            Assert.Same(unnamed, WebcamScreens.Resolve(screens, "-1920,0"));
            Assert.Same(primary, WebcamScreens.Resolve(screens, "missing-screen"));

            var mb = new MonitorBoundsRecord { DeviceName = "-1920,0", X = -1920, Y = 0, DpiScale = 1.0 };
            Assert.Same(unnamed, GazeDebugCursor.ResolveCalibratedScreen(screens, mb));
            Assert.Equal(new PixelRect(-1920, 0, 3840, 1080), GazeDebugCursor.VirtualScreen(screens));

            int enumCalls = 0;
            ScreenList.QueryOverride = _ => { enumCalls++; return screens; };
            WebcamScreens.Enumerate = () => screens;
            GazeDebugCursor.Present = (_, _) => true;
            tracker.SetCalibrationLive(new WebcamCalibrationData { MonitorBounds = mb });

            cursor.Move(new Point(400, 300));
            Assert.Equal(1, enumCalls);
        }
        finally
        {
            if (cursor.IsVisible) cursor.Close();
            tracker.Calibration = oldCal;
            ScreenList.QueryOverride = oldQuery;
            WebcamScreens.Enumerate = oldEnumerate;
            GazeDebugCursor.Present = oldPresent;
        }
    });
}
