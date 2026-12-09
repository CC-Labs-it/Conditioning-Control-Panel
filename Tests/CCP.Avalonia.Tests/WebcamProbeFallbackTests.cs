using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Webcam;
using OpenCvSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class WebcamProbeFallbackTests
{
    private sealed class FakeCapture(string mode) : OpenCvFrameSource.ICapture
    {
        public bool Disposed;
        public int Reads;
        public readonly List<(VideoCaptureProperties Key, double Value)> Settings = new();
        public bool IsOpened() => mode != "closed";
        public void Set(VideoCaptureProperties property, double value) => Settings.Add((property, value));
        public bool Read(Mat frame)
        {
            Reads++;
            if (mode == "empty" || (mode == "warm" && Reads <= 7)) return false;
            frame.Create(8, 8, MatType.CV_8UC3);
            frame.SetTo(Scalar.All(mode == "motion" && Reads > 1 ? 3 : 0));
            if (mode is "good" or "warm") frame.Set(0, 0, new Vec3b(200, 200, 200));
            return true;
        }
        public void Dispose() => Disposed = true;
    }

    private static void WithConsent(Action body) => AvaloniaTestDispatcher.Run(() =>
    {
        var s = CoreSettings.Current;
        var oldDevice = Environment.GetEnvironmentVariable("CCP_WEBCAM_DEVICE");
        var old = (s.WebcamConsentGiven, s.WebcamConsentVersion, WebcamTracker.SourceFactory, WebcamTracker.StartHopForTest);
        try
        {
            Environment.SetEnvironmentVariable("CCP_WEBCAM_DEVICE", "0");
            s.WebcamConsentGiven = true;
            s.WebcamConsentVersion = WebcamConsent.ConsentVersion;
            body();
        }
        finally
        {
            WebcamTracker.StartHopForTest = null;
            WebcamTracker.Instance.Stop();
            Environment.SetEnvironmentVariable("CCP_WEBCAM_DEVICE", oldDevice);
            (s.WebcamConsentGiven, s.WebcamConsentVersion, WebcamTracker.SourceFactory, WebcamTracker.StartHopForTest) = old;
        }
    });

    [Fact]
    public void LinuxV4l2_FlatFirstFrames_RejectsDefaultAndFallsBackToMjpg()
    {
        long ms = 0;
        var handles = new List<FakeCapture>();
        var apis = new List<VideoCaptureAPIs>();
        var retries = new List<(int Attempt, int Total)>();
        using var source = new OpenCvFrameSource
        {
            Now = () => DateTime.UnixEpoch.AddMilliseconds(ms),
            Delay = n => ms += n,
            Retrying = (a, t) => retries.Add((a, t)),
            Create = (index, api) =>
            {
                Assert.Equal(2, index);
                Assert.All(handles, h => Assert.True(h.Disposed));
                apis.Add(api);
                var cap = new FakeCapture(handles.Count == 0 ? "flat" : "good");
                handles.Add(cap);
                return cap;
            }
        };
        Assert.True(source.Open(2, linux: true, windows: false));
        Assert.Equal(new[] { VideoCaptureAPIs.V4L2, VideoCaptureAPIs.V4L2 }, apis);
        Assert.Equal(new[] { (2, 2) }, retries);
        Assert.Equal(3000, ms);
        Assert.DoesNotContain(handles[0].Settings, p => p.Key == VideoCaptureProperties.FourCC);
        Assert.Contains((VideoCaptureProperties.BufferSize, 1.0), handles[0].Settings);
        Assert.True(handles[0].Disposed);
        int mjpg = VideoWriter.FourCC('M', 'J', 'P', 'G');
        Assert.Contains((VideoCaptureProperties.FourCC, (double)mjpg), handles[1].Settings);
        Assert.Contains((VideoCaptureProperties.BufferSize, 1.0), handles[1].Settings);
        Assert.False(handles[1].Disposed);
        source.Dispose();
        Assert.All(handles, h => Assert.True(h.Disposed));
    }

    [Theory]
    [InlineData("motion", true, 1, 200)]
    [InlineData("warm", true, 1, 1400)]
    [InlineData("flat", false, 2, 6000)]
    public void LinuxV4l2_ProbeWarmupAndExhaustedFlatFeedMatchSpec(string mode, bool expected, int expectedAttempts, long elapsedMs)
    {
        long ms = 0;
        var handles = new List<FakeCapture>();
        using var source = new OpenCvFrameSource
        {
            Now = () => DateTime.UnixEpoch.AddMilliseconds(ms),
            Delay = n => ms += n,
            Create = (_, _) => { var cap = new FakeCapture(mode); handles.Add(cap); return cap; }
        };
        Assert.Equal(expected, source.Open(0, linux: true, windows: false));
        Assert.Equal(expectedAttempts, handles.Count);
        Assert.Equal(elapsedMs, ms);
        if (!expected)
        {
            Assert.True(source.AnyOpened);
            Assert.Equal(WebcamTrackingState.CameraInUse, WebcamTracker.FailedOpenState(source));
            Assert.All(handles, h => Assert.True(h.Disposed));
        }
    }

    [Fact]
    public void LinuxV4l2_StopDuringWarmup_ReleasesDeviceAndSkipsMjpgRetry() => WithConsent(() =>
    {
        var tracker = new WebcamTracker();
        var handles = new List<FakeCapture>();
        try
        {
            WebcamTracker.SourceFactory = () => new OpenCvFrameSource
            {
                Create = (_, _) => { var cap = new FakeCapture("flat"); handles.Add(cap); return cap; },
                Delay = _ => tracker.Stop()
            };
            Assert.False(tracker.Start());
            Assert.Single(handles);
            Assert.True(handles[0].Disposed);
            Assert.True(tracker.StartWasStopped);
            Assert.False(tracker.IsRunning);
            Assert.Equal(WebcamTrackingState.Stopped, tracker.State);
        }
        finally { tracker.Stop(); }
    });

    [Fact]
    public void ShutdownDuringWarmup_ReleasesDeviceSkipsRetryAndBlocksRestart() => WithConsent(() =>
    {
        var tracker = new WebcamTracker();
        var handles = new List<FakeCapture>();
        try
        {
            WebcamTracker.SourceFactory = () => new OpenCvFrameSource
            {
                Create = (_, _) => { var cap = new FakeCapture("flat"); handles.Add(cap); return cap; },
                Delay = _ => tracker.Shutdown()
            };
            Assert.False(tracker.Start());
            Assert.Single(handles);
            Assert.True(handles[0].Disposed);
            Assert.True(tracker.StartWasStopped);
            Assert.False(tracker.IsRunning);
            Assert.Equal(WebcamTrackingState.Stopped, tracker.State);

            Assert.False(tracker.Start());
            Assert.Single(handles);
        }
        finally { tracker.Stop(); }
    });

    [Fact]
    public void StopDuringDriverCreate_SkipsConfigurationProbeAndMjpgRetry() => WithConsent(() =>
    {
        var tracker = new WebcamTracker();
        var handles = new List<FakeCapture>();
        try
        {
            WebcamTracker.SourceFactory = () => new OpenCvFrameSource
            {
                Create = (_, _) => { var cap = new FakeCapture("good"); handles.Add(cap); tracker.Stop(); return cap; }
            };
            Assert.False(tracker.Start());
            Assert.Single(handles);
            Assert.True(handles[0].Disposed);
            Assert.Empty(handles[0].Settings);
            Assert.Equal(0, handles[0].Reads);
            Assert.True(tracker.StartWasStopped);
            Assert.False(tracker.IsRunning);
            Assert.Equal(WebcamTrackingState.Stopped, tracker.State);
        }
        finally { tracker.Stop(); }
    });

    [Fact]
    public void StopWinsOverQueuedOrRacingStartAndReleasesDeviceCleanly() => WithConsent(() =>
    {
        var tracker = new WebcamTracker();
        int creates = 0;
        try
        {
            WebcamTracker.SourceFactory = () => new OpenCvFrameSource
            {
                Create = (_, _) => { Interlocked.Increment(ref creates); return new FakeCapture("good"); }
            };
            WebcamTracker.StartHopForTest = () => { WebcamTracker.StartHopForTest = null; tracker.StopAsync().GetAwaiter().GetResult(); };
            Assert.False(tracker.StartAsync().GetAwaiter().GetResult());
            Assert.Equal(0, creates);
            Assert.True(tracker.StartWasStopped);
            Assert.False(tracker.IsRunning);
            Assert.Equal(WebcamTrackingState.Stopped, tracker.State);

            WebcamTracker.StartHopForTest = () => { WebcamTracker.StartHopForTest = null; tracker.Stop(); };
            Assert.False(tracker.Start());
            Assert.Equal(0, creates);
            Assert.True(tracker.StartWasStopped);
            Assert.False(tracker.IsRunning);
            Assert.Equal(WebcamTrackingState.Stopped, tracker.State);

            var handles = new List<FakeCapture>();
            WebcamTracker.SourceFactory = () => new OpenCvFrameSource
            {
                Create = (_, _) => { var cap = new FakeCapture("good"); handles.Add(cap); return cap; }
            };
            Assert.True(tracker.Start(), tracker.LastError);
            Assert.Single(handles);
            Assert.False(handles[0].Disposed);
            tracker.Stop();
            Assert.False(tracker.IsRunning);
            Assert.Equal(WebcamTrackingState.Stopped, tracker.State);
            Assert.True(handles[0].Disposed);
        }
        finally { tracker.Stop(); }
    });

    [Fact]
    public void WinRtFallback_EnumeratesWhenPrimaryIsEmpty_AppliesUnnamedFallbackAndEnforcesTimeout()
    {
        var primary = new[] { new WindowsCameras.WebcamDevice(0, "DirectShow Cam") };
        var mf = new[] { new WindowsCameras.WebcamDevice(0, "MF Cam") };
        var fromWinRt = WindowsCameras.EnumerateWithFallback(
            () => Array.Empty<WindowsCameras.WebcamDevice>(),
            () => WindowsCameras.EnumerateWinRtStrict(() => Task.FromResult<IReadOnlyList<string?>>(new string?[] { "WinRT Cam", "  " }), TimeSpan.FromSeconds(1)),
            () => throw new InvalidOperationException("MF should not run when WinRT succeeds"));
        Assert.Equal(new[] { new WindowsCameras.WebcamDevice(0, "WinRT Cam"), new WindowsCameras.WebcamDevice(1, WindowsCameras.DeviceName(null)) }, fromWinRt);
        Assert.Same(primary, WindowsCameras.EnumerateWithFallback(
            () => primary,
            () => throw new InvalidOperationException("WinRT should not run when DirectShow succeeds"),
            () => throw new InvalidOperationException("MF should not run")));

        using var stall = new ManualResetEventSlim(false);
        Func<Task<IReadOnlyList<string?>>> stalled = () => Task.Run<IReadOnlyList<string?>>(() => { stall.Wait(TimeSpan.FromSeconds(5)); return Array.Empty<string?>(); });
        try
        {
            Assert.Throws<TimeoutException>(() => WindowsCameras.CameraPresent(
                true, () => Array.Empty<WindowsCameras.WebcamDevice>(),
                () => WindowsCameras.EnumerateWinRtStrict(stalled, TimeSpan.FromMilliseconds(50)), () => false));
            Assert.Same(mf, WindowsCameras.EnumerateWithFallback(
                () => Array.Empty<WindowsCameras.WebcamDevice>(),
                () => WindowsCameras.EnumerateWinRtStrict(stalled, TimeSpan.FromMilliseconds(50)), () => mf));
        }
        finally { stall.Set(); }

        if (!OperatingSystem.IsWindows())
            Assert.Empty(WindowsCameras.EnumerateWinRtStrict());
    }
}
