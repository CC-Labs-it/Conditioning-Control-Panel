using System;
using System.Collections.Generic;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Browser;
using ConditioningControlPanel.Services.Dares;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.Webcam;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class DareMeterHeadTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 24, 10, 0, 0, TimeSpan.Zero);

    private static DareBet Bet(string id, DareKind kind, string? target = null, bool camera = false, DareType type = DareType.Cant) => new(
        id, DareSide.To, new DareFriend("u_f", "Fen", null), type, new DareWhat(kind, target), DareDeadline.ThreeHours,
        T0.AddHours(3), camera, new DareStake(DareStakeKind.Sp, 50), new DareStake(DareStakeKind.Sp, 50),
        Array.Empty<DareSeal>(), DareState.Running, null, 0, 0, null, null, null, T0.AddMinutes(-5), T0, null, null);

    private sealed class FakeTimer : IUiTimer
    {
        public TimeSpan Interval { get; set; }
        public bool Running { get; private set; }
        public event EventHandler? Tick;
        public void Start() => Running = true;
        public void Stop() => Running = false;
        public void OnUiThread(Action action) => action();
        public void Fire() { if (Running) Tick?.Invoke(this, EventArgs.Empty); }
    }

    private sealed class FakeHost : IDareMeterHost
    {
        public Func<DareLive> Live = () => DareMeterHead.AppLive();
        public readonly List<FakeTimer> Timers = new();
        private Action<int>? _flash;
        private Action? _bubble;

        public DareLive ReadLive() => Live();
        public IUiTimer CreateTimer() { var t = new FakeTimer(); Timers.Add(t); return t; }
        public IDisposable Subscribe(Action<int> onFlash, Action onBubble)
        {
            (_flash, _bubble) = (onFlash, onBubble);
            return new Unsub(() => (_flash, _bubble) = (null, null));
        }

        public void RaiseFlash(int count) => _flash?.Invoke(count);
        public void RaiseBubble() => _bubble?.Invoke();

        private sealed class Unsub(Action dispose) : IDisposable { public void Dispose() => dispose(); }
    }

    private sealed class FakeCamera : IDareCameraProbe
    {
        public bool Running { get; set; }
        public bool FaceSeen { get; set; }
        public bool HeldOff { get; set; }
        public int Starts, Stops;
        public bool TryStart() { Starts++; Running = true; return true; }
        public void Stop() { Stops++; Running = false; }
    }

    [Fact]
    public void Hooks_count_events_and_a_paused_session_keeps_counting() => AvaloniaTestDispatcher.Run(() =>
    {
        var savedProviders = (CoreSession.IsEngineRunningProvider, CoreSession.IsSessionRunningProvider, CoreSession.IsSessionPausedProvider);
        var host = new FakeHost();
        var cam = new FakeCamera();
        var now = T0.AddMinutes(1);
        var meter = new DareMeter();
        meter.Track(new[]
        {
            Bet("p", DareKind.Pics, "100"),
            Bet("b", DareKind.Bubbles, type: DareType.Duel),
            Bet("s", DareKind.Session, "medium"),
            Bet("v", DareKind.Video, "15"),
            Bet("m", DareKind.Minutes, "30"),
        });
        try
        {
            DareMeterHead.Start(meter, host, cam, () => now);
            host.RaiseFlash(3);
            host.RaiseBubble();
            DareTaps.RaiseSessionFinished(SessionDifficulty.Hard);

            Assert.Equal(3, meter.Reading("p")!.Value.Count);
            Assert.Equal(1, meter.Reading("b")!.Value.Count);
            Assert.Equal(1, meter.Reading("s")!.Value.Count);

            CoreSession.IsEngineRunningProvider = () => false;
            CoreSession.IsSessionRunningProvider = () => true;
            CoreSession.IsSessionPausedProvider = () => true;
            // WPF keeps a paused session live (App.IsSessionRunning stays true on pause).
            Assert.True(DareMeterHead.AppLive().Session);

            BrowserMediaSession.Shared.OnMediaPlaying(120);
            Assert.True(DareMeterHead.AppLive().Video);
            for (var i = 0; i < 65; i++) { now = now.AddSeconds(1); host.Timers[0].Fire(); }
            Assert.Equal(1, meter.Reading("v")!.Value.Count);
            Assert.Equal(1, meter.Reading("m")!.Value.Count);
        }
        finally
        {
            BrowserMediaSession.Shared.OnMediaStopped("test");
            DareMeterHead.Stop();
            (CoreSession.IsEngineRunningProvider, CoreSession.IsSessionRunningProvider, CoreSession.IsSessionPausedProvider) = savedProviders;
        }
    });

    private sealed class OpenableSource : IFrameSource
    {
        public volatile bool Disposed;
        public bool Open() => true;
        public bool Read(OpenCvSharp.Mat bgr)
        {
            bgr.Create(480, 640, OpenCvSharp.MatType.CV_8UC3);
            bgr.SetTo(OpenCvSharp.Scalar.All(0));
            System.Threading.Thread.Sleep(5);
            return true;
        }
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void Camera_probe_start_queued_before_a_panic_stop_never_opens() => AvaloniaTestDispatcher.Run(() =>
    {
        var s = CoreSettings.Current;
        var saved = (s.WebcamConsentGiven, s.WebcamConsentVersion, WebcamTracker.SourceFactory);
        var src = new OpenableSource();
        try
        {
            s.WebcamConsentGiven = true;
            s.WebcamConsentVersion = WebcamConsent.ConsentVersion;
            WebcamTracker.SourceFactory = () => src;
            // The panic / Lockdown-end stop lands after the Dares start is queued but before the pool runs it.
            WebcamTracker.StartHopForTest = () => { WebcamTracker.StartHopForTest = null; WebcamTracker.Instance.StopAsync().Wait(); };
            Assert.True(new AvaloniaDareCameraProbe().TryStart());
            System.Threading.SpinWait.SpinUntil(() => WebcamTracker.Instance.IsRunning || src.Disposed, TimeSpan.FromSeconds(20));
            Assert.False(WebcamTracker.Instance.IsRunning);
            Assert.True(src.Disposed);
            Assert.True(WebcamTracker.Instance.StartWasStopped);
        }
        finally
        {
            WebcamTracker.StartHopForTest = null;
            WebcamTracker.Instance.Stop();
            (s.WebcamConsentGiven, s.WebcamConsentVersion, WebcamTracker.SourceFactory) = saved;
        }
    });

    [Fact]
    public void Camera_probe_honours_held_off_and_consent() => AvaloniaTestDispatcher.Run(() =>
    {
        var s = CoreSettings.Current;
        var saved = (s.CameraHeldOff, s.WebcamConsentGiven, s.WebcamConsentVersion);
        try
        {
            var probe = new AvaloniaDareCameraProbe();
            s.CameraHeldOff = true;
            s.WebcamConsentGiven = false;
            s.WebcamConsentVersion = "";
            Assert.True(probe.HeldOff);
            Assert.False(probe.TryStart());
            s.CameraHeldOff = false;
            Assert.False(probe.HeldOff);
            Assert.False(WebcamConsent.IsCurrent(s));
        }
        finally
        {
            (s.CameraHeldOff, s.WebcamConsentGiven, s.WebcamConsentVersion) = saved;
        }
    });

    // The WPF moment: its sampler never stops, so counting resumes when the engine runs again.
    private static void AssertCountsAfterEngineStart(FakeHost host, DareMeter meter, Action tick, int minutesBefore)
    {
        var shell = new MainShellWindow();
        try { shell.OnEngineStarted(); }
        finally { shell.Close(); EngineCrashSentinel.Clear(); }
        var sampler = host.Timers[^1];
        Assert.True(sampler.Running);
        host.RaiseFlash(2);
        for (var i = 0; i < 65; i++) { tick(); sampler.Fire(); }
        Assert.Equal(2, meter.Reading("p")!.Value.Count);
        Assert.Equal(minutesBefore + 1, meter.Reading("m")!.Value.Count);
    }

    [Fact]
    public void Panic_stops_dare_meter_counting_and_camera() => AvaloniaTestDispatcher.Run(() =>
    {
        var host = new FakeHost { Live = () => new DareLive(Engine: true, Session: false, Video: false) };
        var cam = new FakeCamera { FaceSeen = true };
        var now = T0.AddMinutes(1);
        var meter = new DareMeter();
        meter.Track(new[] { Bet("m", DareKind.Minutes, "30", camera: true), Bet("p", DareKind.Pics, "100") });
        try
        {
            DareMeterHead.Start(meter, host, cam, () => now);
            for (var i = 0; i < 65; i++) { now = now.AddSeconds(1); host.Timers[0].Fire(); }
            for (var i = 0; i < 4; i++) { now = now.AddMilliseconds(500); host.Timers[1].Fire(); }
            Assert.True(host.Timers[0].Running);
            Assert.True(host.Timers[1].Running);
            Assert.Equal(DareCameraState.Watching, DareMeterHead.CameraState);
            Assert.Equal(1, cam.Starts);

            var before = meter.Reading("m")!.Value;
            PanicSurfaces.StopAll("test-panic", aftermathArmed: true);

            Assert.False(host.Timers[0].Running);
            Assert.False(host.Timers[1].Running);
            Assert.Equal(1, cam.Stops);
            Assert.Equal(DareCameraState.Idle, DareMeterHead.CameraState);

            // Even late events or ticks after panic must not advance counts.
            host.RaiseFlash(4);
            for (var i = 0; i < 65; i++) { now = now.AddSeconds(1); host.Timers[0].Fire(); }
            Assert.Equal(0, meter.Reading("p")!.Value.Count);
            Assert.Equal(before.Count, meter.Reading("m")!.Value.Count);
            Assert.Equal(before.CountedSeconds, meter.Reading("m")!.Value.CountedSeconds);

            AssertCountsAfterEngineStart(host, meter, () => now = now.AddSeconds(1), before.Count);
        }
        finally { DareMeterHead.Stop(); }
    });

    [Fact]
    public void Lockdown_end_stops_dare_meter_counting_and_camera() => AvaloniaTestDispatcher.Run(() =>
    {
        var prevLockdown = LockdownService.Current;
        var s = CoreSettings.Current;
        var savedSafety = (s.StrictLockEnabled, s.PanicKeyEnabled);
        var lockdown = new LockdownService();
        LockdownService.Current = lockdown;
        var host = new FakeHost { Live = () => new DareLive(Engine: true, Session: false, Video: false) };
        var cam = new FakeCamera { FaceSeen = true };
        var now = T0.AddMinutes(1);
        var meter = new DareMeter();
        meter.Track(new[] { Bet("m", DareKind.Minutes, "30", camera: true), Bet("p", DareKind.Pics, "100") });
        try
        {
            lockdown.Activate(TimeSpan.FromMinutes(10));
            DareMeterHead.Start(meter, host, cam, () => now);
            for (var i = 0; i < 65; i++) { now = now.AddSeconds(1); host.Timers[0].Fire(); }
            for (var i = 0; i < 4; i++) { now = now.AddMilliseconds(500); host.Timers[1].Fire(); }
            Assert.True(host.Timers[0].Running);
            Assert.True(host.Timers[1].Running);
            Assert.Equal(DareCameraState.Watching, DareMeterHead.CameraState);

            var before = meter.Reading("m")!.Value;
            lockdown.Deactivate();

            Assert.False(host.Timers[0].Running);
            Assert.False(host.Timers[1].Running);
            Assert.Equal(1, cam.Stops);
            Assert.Equal(DareCameraState.Idle, DareMeterHead.CameraState);

            host.RaiseFlash(4);
            for (var i = 0; i < 65; i++) { now = now.AddSeconds(1); host.Timers[0].Fire(); }
            Assert.Equal(0, meter.Reading("p")!.Value.Count);
            Assert.Equal(before.Count, meter.Reading("m")!.Value.Count);
            Assert.Equal(before.CountedSeconds, meter.Reading("m")!.Value.CountedSeconds);

            AssertCountsAfterEngineStart(host, meter, () => now = now.AddSeconds(1), before.Count);
        }
        finally
        {
            if (lockdown.IsActive) lockdown.Deactivate();
            DareMeterHead.Stop();
            lockdown.Dispose();
            LockdownService.Current = prevLockdown;
            (s.StrictLockEnabled, s.PanicKeyEnabled) = savedSafety;
        }
    });
}
