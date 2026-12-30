using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Webcam;
using Avalonia.Controls;
using OpenCvSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The Linux webcam engine over a fake frame source: never a real camera. Frames run through the real
/// OpenCV + ONNX Runtime natives and the shipped models, so this also proves both natives load.
/// </summary>
public sealed class WebcamTrackerTests
{
    private sealed class FakeSource : IFrameSource
    {
        /// <summary>Every source made, so the isolation hook can let a wedged one go.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentBag<FakeSource> All = new();
        public FakeSource() => All.Add(this);
        internal static void ReleaseAll() { foreach (var f in All) f.Released.Set(); }

        public bool OpenResult = true;
        public int Opens, Reads;
        public Action? Opening;
        public Action? Reading;
        public volatile bool Disposed;
        /// <summary>Set = the next Read blocks until <see cref="Released"/>, as a wedged driver does, and
        /// signals <see cref="Blocked"/> first. A flag, not a gate reset: a Read already past its counter
        /// when the gate closed would block without ever being counted (the old 25 s wedge).</summary>
        public volatile bool Wedge;
        public readonly ManualResetEventSlim Blocked = new(false), Released = new(false);
        public bool Open() { Opens++; Opening?.Invoke(); return OpenResult; }
        public bool Read(Mat bgr)
        {
            Interlocked.Increment(ref Reads);
            if (Wedge) { Blocked.Set(); Released.Wait(); }
            Reading?.Invoke();
            bgr.Create(480, 640, MatType.CV_8UC3);
            bgr.SetTo(Scalar.All(0)); // no face in it: the detector says so and nothing fires
            Thread.Sleep(5);
            return true;
        }
        public void Dispose() => Disposed = true;
    }

    // On the shared test dispatcher: the tracker posts state changes to the UI thread, and the first
    // touch of Dispatcher.UIThread must not come from a bare test thread.
    private static void WithConsent(bool consent, Action body) => AvaloniaTestDispatcher.Run(() =>
    {
        var s = ConditioningControlPanel.CoreSettings.Current;
        var old = (s.WebcamConsentGiven, s.WebcamConsentVersion, WebcamTracker.SourceFactory);
        try
        {
            s.WebcamConsentGiven = consent;
            s.WebcamConsentVersion = consent ? WebcamConsent.ConsentVersion : "";
            body();
        }
        finally
        {
            WebcamTracker.Instance.Stop();
            // A failed wedge test must not poison the rest: let any wedged loop go and wait for it to
            // close, or every later Start refuses with "still closing".
            FakeSource.ReleaseAll();
            SpinWait.SpinUntil(() => !WebcamTracker.Instance.IsClosing, TimeSpan.FromSeconds(20));
            (s.WebcamConsentGiven, s.WebcamConsentVersion, WebcamTracker.SourceFactory) = old;
        }
    });

    [Fact]
    public void ShutdownDoesNotWaitForBlockedOpenAndDiscardsLateSuccess()
    {
        WithConsent(true, () =>
        {
            var tracker = new WebcamTracker();
            var source = new FakeSource();
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            source.Opening = () => { entered.Set(); release.Wait(); };
            WebcamTracker.SourceFactory = () => source;
            var start = tracker.StartAsync();
            try
            {
                Assert.True(entered.Wait(TimeSpan.FromSeconds(20)));
                var shutdown = System.Threading.Tasks.Task.Run(tracker.Shutdown);
                Assert.True(shutdown.Wait(TimeSpan.FromSeconds(2)));
            }
            finally { release.Set(); }
            Assert.True(start.Wait(TimeSpan.FromSeconds(20)));
            Assert.False(start.Result);
            Assert.True(source.Disposed);
            Assert.False(tracker.IsRunning);
            try
            {
                Assert.False(tracker.Start());
                Assert.Equal(1, source.Opens);
            }
            finally { tracker.Stop(); }
        });
    }

    private sealed class DriftHook : IDisposable
    {
        public bool Disposed;
        public IDisposable? Native;
        public void Dispose() { Disposed = true; Native?.Dispose(); }
    }

    [System.Runtime.InteropServices.DllImport("libX11.so.6")] private static extern IntPtr XOpenDisplay(IntPtr name);
    [System.Runtime.InteropServices.DllImport("libX11.so.6")] private static extern int XCloseDisplay(IntPtr display);
    [System.Runtime.InteropServices.DllImport("libX11.so.6")] private static extern int XFlush(IntPtr display);
    [System.Runtime.InteropServices.DllImport("libXtst.so.6")] private static extern int XTestFakeMotionEvent(IntPtr display, int screen, int x, int y, ulong delay);
    [System.Runtime.InteropServices.DllImport("libXtst.so.6")] private static extern int XTestFakeButtonEvent(IntPtr display, uint button, bool press, ulong delay);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DriftHookTracksConsentCalibrationAndAppliesClicksUntilStopped(bool native)
    {
        if (native) Assert.SkipWhen(!X11GazeDriftMouseHook.Available(), "XInput2 display unavailable");
        if (native)
        {
            var oldWayland = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
            try { Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", "wayland-test"); Assert.False(GazeDriftMouseHook.Available()); }
            finally { Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", oldWayland); }
        }
        WithConsent(true, () =>
        {
            var t = WebcamTracker.Instance;
            var settings = ConditioningControlPanel.CoreSettings.Current;
            var oldCal = t.Calibration;
            var oldEnabled = settings.WebcamAutoDriftCorrection;
            var hook = new DriftHook();
            Action<int, int>? click = null;
            int installs = 0, delivered = 0;
            try
            {
                WebcamTracker.SourceFactory = () => new FakeSource();
                settings.WebcamAutoDriftCorrection = true;
                t.SetCalibrationLive(null);
                using var drift = new ConditioningControlPanel.Avalonia.Platform.GazeDriftCorrection(t, settings, cb =>
                { installs++; click = cb; if (native) { hook.Native = X11GazeDriftMouseHook.Start((x, y) => { Interlocked.Increment(ref delivered); cb(x, y); }); Assert.NotNull(hook.Native); } return hook; });
                Assert.True(t.Start(), t.LastError);
                drift.Refresh();
                Assert.Equal(0, installs);
                t.SetCalibrationLive(new WebcamCalibrationData());
                drift.Refresh();
                Assert.Equal(1, installs);
                // While the fake camera is inside a frame only the newest point is kept, so wait for each one to land.
                int landed = 0;
                Action<global::Avalonia.Point> count = _ => landed++;
                t.OnGazeMove += count;
                for (int i = 0; i < 5; i++)
                {
                    t.EmitProjectedGaze(100, 100, DateTime.UtcNow);
                    for (int w = 0; w < 50 && landed <= i; w++) { global::Avalonia.Threading.Dispatcher.UIThread.RunJobs(); if (landed <= i) Thread.Sleep(1); }
                }
                t.OnGazeMove -= count;
                if (native)
                {
                    var display = XOpenDisplay(IntPtr.Zero);
                    try { XTestFakeMotionEvent(display, -1, 200, 100, 0); XTestFakeButtonEvent(display, 1, true, 0); XTestFakeButtonEvent(display, 1, false, 0); XFlush(display); }
                    finally { XCloseDisplay(display); }
                    for (int i = 0; i < 25 && t.Calibration!.RuntimeOffset == null; i++) { Thread.Sleep(10); global::Avalonia.Threading.Dispatcher.UIThread.RunJobs(); }
                }
                else click!(200, 100);
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.Equal(15, t.Calibration!.RuntimeOffset!.Dx, 4);
                click(200, 100); // queued before disable must not apply after it
                settings.WebcamAutoDriftCorrection = false;
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.True(hook.Disposed);
                if (native) { var d = XOpenDisplay(IntPtr.Zero); XTestFakeButtonEvent(d, 1, true, 0); XTestFakeButtonEvent(d, 1, false, 0); XFlush(d); XCloseDisplay(d); Thread.Sleep(40); Assert.Equal(1, Volatile.Read(ref delivered)); }
                Assert.Equal(15, t.Calibration!.RuntimeOffset!.Dx, 4);
                drift.Dispose();
                settings.WebcamAutoDriftCorrection = true;
                drift.Refresh();
                Assert.Equal(1, installs);
            }
            finally
            {
                t.Stop();
                t.SetCalibrationLive(oldCal);
                settings.WebcamAutoDriftCorrection = oldEnabled;
            }
        });
    }

    [Fact]
    public void NoConsent_NeverOpensTheSource()
    {
        var src = new FakeSource();
        WithConsent(false, () =>
        {
            WebcamTracker.SourceFactory = () => src;
            WebcamTracker.Instance.SetTrackingState(WebcamTrackingState.Stopped);
            Assert.False(WebcamTracker.Instance.Start());
            Assert.Equal(0, src.Opens);
            Assert.NotNull(WebcamTracker.Instance.LastError);
            // WPF refuses before any state change: the chips keep saying Stopped, not Error.
            Assert.Equal(WebcamTrackingState.Stopped, WebcamTracker.Instance.State);
        });
    }

    [Fact]
    public void MissingCamera_FailsCleanlyWithAMessage()
    {
        var src = new FakeSource { OpenResult = false };
        WithConsent(true, () =>
        {
            WebcamTracker.SourceFactory = () => src;
            Assert.False(WebcamTracker.Instance.Start());
            Assert.False(WebcamTracker.Instance.IsRunning);
            Assert.StartsWith("No camera could be opened", WebcamTracker.Instance.LastError);
            Assert.Equal(WebcamTrackingState.CameraDenied, WebcamTracker.Instance.State);
            Assert.True(src.Disposed);
        });
    }

    /// <summary>WPF WebcamTrackingService.cs:617-645 (restack b163, #4038): an open that never returns is
    /// abandoned after the timeout as CameraInUse, the source is disposed only once the driver returns, and
    /// the next Start waits for that like a wedged capture loop.</summary>
    [Fact]
    public void WedgedOpen_TimesOutAsInUseAndHoldsTheNextStartUntilTheDriverReturns()
    {
        var src = new FakeSource();
        using var driver = new ManualResetEventSlim(false);
        src.Opening = () => driver.Wait(TimeSpan.FromSeconds(20));
        var timeout = WebcamTracker.Instance.CameraOpenTimeout;
        try
        {
            WithConsent(true, () =>
            {
                WebcamTracker.SourceFactory = () => src;
                WebcamTracker.Instance.CameraOpenTimeout = TimeSpan.FromMilliseconds(200);
                Assert.False(WebcamTracker.Instance.Start());
                Assert.Equal(WebcamTrackingState.CameraInUse, WebcamTracker.Instance.State);
                Assert.False(WebcamTracker.Instance.StartWasStopped);
                Assert.Equal(Loc.Get("webcam_camera_unavailable_detail"), WebcamTracker.Instance.LastError);
                Assert.True(WebcamTracker.Instance.IsClosing);
                Assert.False(src.Disposed);
                Assert.False(WebcamTracker.Instance.Start());
                Assert.StartsWith("The previous camera session is still closing", WebcamTracker.Instance.LastError);
                driver.Set();
                Assert.True(SpinWait.SpinUntil(() => !WebcamTracker.Instance.IsClosing, TimeSpan.FromSeconds(10)));
                Assert.True(src.Disposed);
                Assert.Equal(1, src.Opens);
            });
        }
        finally
        {
            driver.Set();
            WebcamTracker.Instance.CameraOpenTimeout = timeout;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StopDuringOpenRetainsStoppedAndReleasesTheUnpublishedSource(bool opened) => WithConsent(true, () =>
    {
        var tracker = WebcamTracker.Instance;
        var src = new FakeSource { OpenResult = opened, Opening = tracker.Stop };
        WebcamTracker.SourceFactory = () => src;
        Assert.False(tracker.Start());
        Assert.True(tracker.StartWasStopped);
        Assert.Equal(WebcamTrackingState.Stopped, tracker.State);
        Assert.False(tracker.IsRunning);
        Assert.False(tracker.IsStarting);
        Assert.True(src.Disposed);
        Assert.Equal(0, src.Reads);
        Assert.StartsWith("Webcam tracking was stopped", tracker.LastError);
    });

    [Fact]
    public void Consented_FramesFlowThroughTheModels_AndStopReleasesTheSource()
    {
        var src = new FakeSource();
        WithConsent(true, () =>
        {
            WebcamTracker.SourceFactory = () => src;
            WebcamTracker.Instance.FrameErrors = 0;
            Assert.True(WebcamTracker.Instance.Start(), WebcamTracker.Instance.LastError);
            Assert.True(WebcamTracker.Instance.IsRunning);
            Assert.True(WebcamStatus.IsLive(WebcamTracker.Instance.State));
            WebcamTracker.Instance.SetTrackingState(WebcamTrackingState.Error); // an old session's failure cannot hide a live capture
            Assert.True(WebcamStatus.IsLive(WebcamTracker.Instance.State));
            WaitFor(() => Volatile.Read(ref src.Reads) >= 5);
            Assert.Equal(0, WebcamTracker.Instance.FrameErrors); // the loop swallows; nothing may have thrown
            WebcamTracker.Instance.Stop();
            Assert.False(WebcamTracker.Instance.IsRunning);
            Assert.Equal(WebcamTrackingState.Stopped, WebcamTracker.Instance.State);
            Assert.True(src.Disposed);
        });
    }

    [Fact]
    public void RealStartStopAndFailedOpen_DriveTheTrackingState()
    {
        var src = new FakeSource();
        WithConsent(true, () =>
        {
            var t = WebcamTracker.Instance;
            WebcamTracker.SourceFactory = () => src;
            Assert.True(t.Start(), t.LastError);
            Assert.Equal(WebcamTrackingState.Tracking, t.State); // black frames: never found, never lost
            t.Stop();
            Assert.Equal(WebcamTrackingState.Stopped, t.State);
            WebcamTracker.SourceFactory = () => new FakeSource { OpenResult = false };
            Assert.False(t.Start());
            Assert.Equal(WebcamTrackingState.CameraDenied, t.State); // WPF: Open false on every backend
        });
    }

    [Fact]
    public void LiveCapture_LightsThePlayEyeCards()
    {
        var src = new FakeSource();
        WithConsent(true, () =>
        {
            LabWebcamStatusTests.Setup();
            WebcamTracker.SourceFactory = () => src;
            var play = new ConditioningControlPanel.Avalonia.Views.Tabs.PlayTabView();
            var host = new global::Avalonia.Controls.Window { Content = play };
            try
            {
                host.Show();
                Assert.True(WebcamTracker.Instance.Start(), WebcamTracker.Instance.LastError);
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.Equal(1.0, play.FindControl<Control>("PlayGazeCard")!.Opacity);
                Assert.Equal(1.0, play.FindControl<Control>("PlayFocusCard")!.Opacity);
                Assert.False(play.FindControl<Control>("PlayGazeNeedsTracker")!.IsVisible);
                Assert.False(play.FindControl<Control>("PlayFocusNeedsTracker")!.IsVisible);
                Assert.True(play.TryFindResource("SuccessGreenBrush", out var green));
                Assert.Same(green, play.FindControl<global::Avalonia.Controls.Shapes.Ellipse>("WebcamStatusChipPlayDot")!.Fill);
            }
            finally { host.Close(); }
        });
    }

    private static void WaitFor(Func<bool> cond)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        while (!cond() && DateTime.UtcNow < until) Thread.Sleep(20);
        Assert.True(cond());
    }

    [Fact]
    public void Detectors_RunOnASyntheticFrame_WithoutThrowing()
    {
        var dir = WebcamTracker.ModelDir;
        using var face = new BlazeFaceDetector(Path.Combine(dir, "face_detection_short_range.onnx"), Path.Combine(dir, "blazeface_anchors.json"));
        using var mesh = new FaceMeshDetector(Path.Combine(dir, "face_landmark.onnx"));
        using var iris = new IrisDetector(Path.Combine(dir, "iris_landmark.onnx"));
        using var bgr = new Mat(480, 640, MatType.CV_8UC3, new Scalar(90, 120, 160));
        Cv2.Circle(bgr, new Point(320, 240), 120, new Scalar(150, 180, 220), -1);

        Assert.Null(face.Detect(bgr)); // flat blob, no face
        var lm = mesh.Detect(bgr, new Rect(200, 120, 240, 240));
        Assert.True(lm == null || lm.Length == 468);
        var eye = iris.Detect(bgr, new[] { 260f, 220f }, new[] { 300f, 220f }, isRightEye: true);
        Assert.NotNull(eye);
        Assert.Equal(71, eye!.Contour.Length);
    }

    [Theory]
    [InlineData("D:\\a\\_work\\onnxruntime\\core\\platform\\windows\\telemetry\\etw_sink.cc(123): error", true)]
    [InlineData("Error in ETW registration: 0x8007046E", true)]
    [InlineData("Network path not found", false)]
    [InlineData("mismatch between model and runtime", false)]
    public void IsEtwFailure_MatchesEtwOnlyAsAWordOrTheSink(string message, bool expected)
    {
        Assert.Equal(expected, WebcamTracker.IsEtwFailure(new Exception(message)));
        Assert.Equal(expected, WebcamTracker.IsEtwFailure(new TypeInitializationException("OrtEnv", new Exception(message))));
    }

    /// <summary>WPF WebcamTrackingService.cs:1039-1045,1770-1789: an ETW model-load failure latches for the
    /// session, so a later Start refuses with Error even once the models would load.</summary>
    [Fact]
    public void EtwModelLoadFailure_LatchesAndLaterStartsRefuse()
    {
        var dir = WebcamTracker.ModelDir;
        var src = new FakeSource();
        WithConsent(true, () =>
        {
            var t = WebcamTracker.Instance;
            try
            {
                WebcamTracker.SourceFactory = () => src;
                WebcamTracker.ModelFileExists = _ => true;   // past the file check, so the load itself throws
                WebcamTracker.ModelDir = Path.Combine(Path.GetTempPath(), "ccp-missing-plain-models");
                Assert.False(t.Start());
                Assert.False(t.ModelInitPermanentlyFailed);

                WebcamTracker.ModelDir = Path.Combine(Path.GetTempPath(), "ccp-missing-etw_sink-models");
                Assert.False(t.Start());
                Assert.True(t.ModelInitPermanentlyFailed);
                Assert.Equal(WebcamTrackingState.Error, t.State);

                WebcamTracker.ModelDir = dir;
                WebcamTracker.ModelFileExists = File.Exists;
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                // WPF :865-871 opens the camera before the models load, so the two failed starts opened it.
                int opensBefore = src.Opens;
                var published = new List<WebcamTrackingState>();
                t.OnTrackingStateChanged += published.Add;
                Assert.False(t.Start());
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                t.OnTrackingStateChanged -= published.Add;
                Assert.Equal(Loc.Get("webcam_etw_unavailable_detail"), t.LastError);
                Assert.Equal(WebcamTrackingState.Error, t.State);
                Assert.DoesNotContain(WebcamTrackingState.Starting, published);   // WPF goes straight to Error
                Assert.Equal(opensBefore, src.Opens);   // the latched start never touches the camera
            }
            finally { WebcamTracker.ModelDir = dir; WebcamTracker.ModelFileExists = File.Exists; t.ModelInitPermanentlyFailed = false; }
        });
    }

    [Fact]
    public void CameraReadException_ReportsErrorAndReleasesSource() => WithConsent(true, () =>
    {
        var tracker = WebcamTracker.Instance;
        var src = new FakeSource { Wedge = true, Reading = () => throw new IOException("Fake camera disconnected") };
        WebcamTracker.SourceFactory = () => src;
        try
        {
            Assert.True(tracker.StartAsync().GetAwaiter().GetResult(), tracker.LastError);
            Assert.True(src.Blocked.Wait(TimeSpan.FromSeconds(20)));
            src.Released.Set();

            WaitFor(() => src.Disposed && tracker.State == WebcamTrackingState.Error);
            Assert.False(tracker.IsRunning);
            Assert.NotNull(tracker.LastError);
        }
        finally
        {
            src.Released.Set();
        }
    });

    [Fact]
    public void RevokingConsent_WhileRunning_ClosesTheCamera()
    {
        var src = new FakeSource();
        WithConsent(true, () =>
        {
            WebcamTracker.SourceFactory = () => src;
            Assert.True(WebcamTracker.Instance.Start(), WebcamTracker.Instance.LastError);
            ConditioningControlPanel.CoreSettings.Current.WebcamConsentGiven = false;
            WaitFor(() => src.Disposed);
            WaitFor(() => !WebcamTracker.Instance.IsRunning);
        });
    }

    [Fact]
    public void WedgedStop_AbandonsTheLoop_RefusesStart_UntilItReleasesTheCamera()
    {
        var wedged = new FakeSource();
        var next = new FakeSource();
        WithConsent(true, () =>
        {
            WebcamTracker.SourceFactory = () => wedged;
            Assert.True(WebcamTracker.Instance.Start(), WebcamTracker.Instance.LastError);
            WaitFor(() => Volatile.Read(ref wedged.Reads) >= 1);
            wedged.Wedge = true;
            Assert.True(wedged.Blocked.Wait(TimeSpan.FromSeconds(20))); // a Read is now blocked
            WebcamTracker.Instance.Stop();                          // 5 s join times out
            Assert.False(WebcamTracker.Instance.IsRunning);
            Assert.Equal(WebcamTrackingState.Error, WebcamTracker.Instance.State);
            Assert.False(wedged.Disposed);

            WebcamTracker.SourceFactory = () => next;
            Assert.False(WebcamTracker.Instance.Start());
            Assert.StartsWith("The previous camera session is still closing", WebcamTracker.Instance.LastError);
            Assert.Equal(0, next.Opens);

            wedged.Released.Set();              // driver lets go: the abandoned loop closes its camera
            WaitFor(() => wedged.Disposed);
            WaitFor(() => !WebcamTracker.Instance.IsClosing);
            Assert.True(WebcamTracker.Instance.Start(), WebcamTracker.Instance.LastError);
        });
    }
}
