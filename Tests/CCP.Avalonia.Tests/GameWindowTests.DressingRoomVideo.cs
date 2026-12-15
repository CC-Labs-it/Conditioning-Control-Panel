using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Video;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Dressing Room + video playback interaction tests: video overlays stay visible above the Dressing Room
/// (embedded browser closes the sheet, mandatory overlays raise above it, Linux Electron shell yields), and the heavy
/// 3D render loop pauses while a video plays and resumes cleanly afterward.</summary>
public sealed partial class GameWindowTests
{
    private sealed class StillVideoTime : TimeProvider, ITimer
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan due, TimeSpan period) => this;
        public bool Change(TimeSpan due, TimeSpan period) => true;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubVideoHost : IMandatoryVideoHost
    {
        public void Show(string path, bool strict) { }
        public double CloseAll() => 0;
        public void ShowMessage(AttentionVerdict verdict, int streak, Action done) => done();
        public int FloatingLimit => 1;
        public int FloatingUp => 0;
    }

    private sealed class StubVideoDecoder : IMandatoryPlayback
    {
        public long Time { get; set; }
        public long Length => 60000;
        public bool IsPlaying => !Paused && !Stopped;
        public bool IsSeekable => true;
        public bool HasVideo => true;
        public bool Paused, Stopped;
        public void SetPause(bool paused) => Paused = paused;
        public void Stop() => Stopped = true;
        public void SetAudioOff(bool off) { }
        public void Dispose() { }
    }

    [Fact]
    public void DressingRoom_FullscreenMandatoryVideo_PausesAndVeilsSheet_ResumesOnEnd_AndUnveilsOnClose() => RunSheet((shell, launcher, sent) =>
    {
        var (oldPanel, oldUrl, oldSched, oldPlaying, oldFull, oldUseShell) = (
            DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.VideoScheduler,
            DressingRoomHost.IsVideoPlaying, DressingRoomHost.IsFullscreenVideo, DressingRoomHost.UseLinuxShell);
        var scheduler = new MandatoryVideoScheduler(new StubVideoHost(), new StillVideoTime(), () => new[] { "/v/clip.mp4" });
        try
        {
            DressingRoomHost.UseLinuxShell = () => false;
            DressingRoomHost.PanelDoor = () => shell;
            DressingRoomHost.PageUrl = () => new Uri("http://127.0.0.1/dressing/room/index.html");
            DressingRoomHost.VideoScheduler = () => scheduler;
            DressingRoomHost.IsVideoPlaying = () => scheduler.IsPlaying;
            DressingRoomHost.IsFullscreenVideo = () => scheduler.IsPlaying;
            launcher.Hide();
            shell.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.True(DressingRoomHost.Open());
            var view = DressingRoomHost.OpenView!;
            view.Posted += json => sent.Add(JObject.Parse(json));
            view.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            Assert.False(DressingRoomHost.IsVideoPaused);
            Assert.False(DressingRoomHost.IsVideoVeiled);
            Assert.False(view.Veiled);

            // Mandatory fullscreen video starts: pauses 3D loop and veils the native web surface.
            Assert.True(scheduler.Trigger());
            Dispatcher.UIThread.RunJobs();
            Assert.True(DressingRoomHost.IsVideoPaused);
            Assert.True(DressingRoomHost.IsVideoVeiled);
            Assert.True(view.Veiled);
            Assert.False(view.PageShownToBrowserNow);
            Assert.Contains(sent, o => (string?)o["type"] == "pause" && (bool?)o["on"] == true);

            // Mandatory video ends cleanly: unveils surface and resumes 3D loop.
            sent.Clear();
            scheduler.End();
            Dispatcher.UIThread.RunJobs();
            Assert.False(DressingRoomHost.IsVideoPaused);
            Assert.False(DressingRoomHost.IsVideoVeiled);
            Assert.False(view.Veiled);
            Assert.True(view.PageShownToBrowserNow);
            Assert.Contains(sent, o => (string?)o["type"] == "pause" && (bool?)o["on"] == false);

            // Closing the Dressing Room while veiled must clear Veiled so the next open is visible.
            Assert.True(scheduler.Trigger());
            Dispatcher.UIThread.RunJobs();
            Assert.True(view.Veiled);
            DressingRoomHost.CloseFor(DressingRoomHost.CloseBack);
            Dispatcher.UIThread.RunJobs();
            Assert.False(DressingRoomHost.IsOpen);
            Assert.False(view.Veiled);
            Assert.False(DressingRoomHost.IsVideoPaused);
            Assert.False(DressingRoomHost.IsVideoVeiled);
        }
        finally
        {
            scheduler.ForceCleanup();
            DressingRoomHost.CloseForPanic();
            (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.VideoScheduler,
                DressingRoomHost.IsVideoPlaying, DressingRoomHost.IsFullscreenVideo, DressingRoomHost.UseLinuxShell) =
                (oldPanel, oldUrl, oldSched, oldPlaying, oldFull, oldUseShell);
        }
    });

    [Fact]
    public void DressingRoom_FloatingMandatoryVideo_Pauses3dLoopWithoutVeiling_AndResumesOnStop() => RunSheet((shell, launcher, sent) =>
    {
        var (oldPanel, oldUrl, oldSched, oldPlaying, oldFull, oldUseShell) = (
            DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.VideoScheduler,
            DressingRoomHost.IsVideoPlaying, DressingRoomHost.IsFullscreenVideo, DressingRoomHost.UseLinuxShell);
        var scheduler = new MandatoryVideoScheduler(new StubVideoHost(), new StillVideoTime(), () => new[] { "/v/float.mp4" });
        try
        {
            DressingRoomHost.UseLinuxShell = () => false;
            DressingRoomHost.PanelDoor = () => shell;
            DressingRoomHost.PageUrl = () => new Uri("http://127.0.0.1/dressing/room/index.html");
            DressingRoomHost.VideoScheduler = () => scheduler;
            DressingRoomHost.IsVideoPlaying = () => scheduler.IsPlaying;
            DressingRoomHost.IsFullscreenVideo = () => false; // floating video
            launcher.Hide();
            shell.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.True(DressingRoomHost.Open());
            var view = DressingRoomHost.OpenView!;
            view.Posted += json => sent.Add(JObject.Parse(json));
            view.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");

            Assert.True(scheduler.Trigger());
            Dispatcher.UIThread.RunJobs();
            Assert.True(DressingRoomHost.IsVideoPaused);
            Assert.False(DressingRoomHost.IsVideoVeiled);
            Assert.False(view.Veiled);
            Assert.Contains(sent, o => (string?)o["type"] == "pause" && (bool?)o["on"] == true);

            sent.Clear();
            scheduler.ForceCleanup();
            Dispatcher.UIThread.RunJobs();
            Assert.False(DressingRoomHost.IsVideoPaused);
            Assert.Contains(sent, o => (string?)o["type"] == "pause" && (bool?)o["on"] == false);
        }
        finally
        {
            scheduler.ForceCleanup();
            DressingRoomHost.CloseForPanic();
            (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.VideoScheduler,
                DressingRoomHost.IsVideoPlaying, DressingRoomHost.IsFullscreenVideo, DressingRoomHost.UseLinuxShell) =
                (oldPanel, oldUrl, oldSched, oldPlaying, oldFull, oldUseShell);
        }
    });

    [Fact]
    public void DressingRoom_EmbeddedBrowserVideo_ClosesPanelSheetSoBrowserIsVisible() => RunSheet((shell, launcher, _) =>
    {
        var (oldPanel, oldUrl, oldUseShell) = (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.UseLinuxShell);
        string? closeReason = null;
        void OnClosed(string reason) => closeReason = reason;
        DressingRoomHost.Closed += OnClosed;
        try
        {
            DressingRoomHost.UseLinuxShell = () => false;
            DressingRoomHost.PanelDoor = () => shell;
            DressingRoomHost.PageUrl = () => new Uri("http://127.0.0.1/dressing/room/index.html");
            launcher.Hide();
            shell.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.True(DressingRoomHost.Open());
            Assert.True(DressingRoomHost.IsOpenIn(shell));

            // Navigating an embedded browser video inside the same shell must close the covering Dressing Room sheet.
            shell.NavigateToUrlInBrowser("https://hypnotube.com/video/example", autoPlayFullscreen: true, userInitiated: false);
            Dispatcher.UIThread.RunJobs();

            Assert.False(DressingRoomHost.IsOpen);
            Assert.Equal(DressingRoomHost.CloseVideo, closeReason);
        }
        finally
        {
            DressingRoomHost.Closed -= OnClosed;
            DressingRoomHost.CloseForPanic();
            (DressingRoomHost.PanelDoor, DressingRoomHost.PageUrl, DressingRoomHost.UseLinuxShell) = (oldPanel, oldUrl, oldUseShell);
        }
    });

    [Fact]
    public void DressingRoom_LinuxElectronShell_PausesAndYieldsOnVideo_AndSkipsFocusSteal() => Run((_, _) =>
    {
        if (!OperatingSystem.IsLinux()) return;
        var (oldUse, oldLaunch, oldUrl, oldSched, oldPlaying, oldFull, oldCoreVideo) = (
            DressingRoomHost.UseLinuxShell, GameWindow.LaunchRaceShell, DressingRoomHost.PageUrl,
            DressingRoomHost.VideoScheduler, DressingRoomHost.IsVideoPlaying, DressingRoomHost.IsFullscreenVideo,
            CoreEngine.Video);
        var scheduler = new MandatoryVideoScheduler(new StubVideoHost(), new StillVideoTime(), () => new[] { "/v/shell.mp4" });
        bool fullscreen = true;
        Process? proc = null;
        LinuxRaceHost? host = null;
        try
        {
            TopLevelFrameSource.ResetSharedBeatsForTests();
            DressingRoomHost.ResetShellFailedForTests();
            DressingRoomHost.UseLinuxShell = () => true;
            DressingRoomHost.PageUrl = () => new Uri("http://127.0.0.1:4567/dressing/room/index.html?ccp_t=0123456789ABCDEF0123456789ABCDEF");
            DressingRoomHost.VideoScheduler = () => scheduler;
            DressingRoomHost.IsVideoPlaying = () => scheduler.IsPlaying;
            DressingRoomHost.IsFullscreenVideo = () => scheduler.IsPlaying && fullscreen;
            CoreEngine.Video = scheduler;
            GameWindow.LaunchRaceShell = (w, u, _) =>
            {
                proc = LinuxRaceHostTests.StartCat();
                host = new LinuxRaceHost(w, proc, launchBackend: "x11", serverOrigin: u.GetLeftPart(UriPartial.Authority));
                return Task.FromResult<LinuxRaceHost?>(host);
            };

            Assert.True(DressingRoomHost.Open());
            Assert.True(DressingRoomHost.ShellLaunchPending.Wait(5000));
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(host);

            host!.Receive(JObject.Parse("{\"type\":\"shell-loaded\",\"displayBackend\":\"x11\"}"));
            Dispatcher.UIThread.RunJobs();

            // Start a fullscreen video and verify DressingRoomHost transitions state to paused + veiled.
            Assert.True(scheduler.Trigger());
            Dispatcher.UIThread.RunJobs();
            Assert.True(DressingRoomHost.IsVideoPaused);
            Assert.True(DressingRoomHost.IsVideoVeiled);

            // Switch to floating mode and re-sync: stays paused, no longer veiled.
            fullscreen = false;
            DressingRoomHost.SyncVideoPause();
            Assert.True(DressingRoomHost.IsVideoPaused);
            Assert.False(DressingRoomHost.IsVideoVeiled);

            // Page sends ready while video is playing: LinuxRaceHost must not steal focus onto Electron.
            host.Receive(JObject.Parse("{\"type\":\"ready\",\"protocol\":1}"));
            Dispatcher.UIThread.RunJobs();
            Assert.True(DressingRoomHost.IsVideoPaused);

            // Video ends: pauses cleared.
            scheduler.End();
            Dispatcher.UIThread.RunJobs();
            Assert.False(DressingRoomHost.IsVideoPaused);
            Assert.False(DressingRoomHost.IsVideoVeiled);
        }
        finally
        {
            scheduler.ForceCleanup();
            DressingRoomHost.CloseForPanic();
            LinuxRaceHost.DisposeAll();
            try { if (proc != null && !proc.HasExited) proc.Kill(); proc?.Dispose(); } catch { }
            (DressingRoomHost.UseLinuxShell, GameWindow.LaunchRaceShell, DressingRoomHost.PageUrl,
                DressingRoomHost.VideoScheduler, DressingRoomHost.IsVideoPlaying, DressingRoomHost.IsFullscreenVideo,
                CoreEngine.Video) = (oldUse, oldLaunch, oldUrl, oldSched, oldPlaying, oldFull, oldCoreVideo);
            DressingRoomHost.ResetShellFailedForTests();
            TopLevelFrameSource.ResetSharedBeatsForTests();
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public void MandatoryVideoOverlay_RaisesVideoWindowOnFullscreenShowAndFloatingReveal() => Run((_, _) =>
    {
        var s = CoreSettings.Current;
        var saved = (s.MandatoryVideoFloating, s.AudioDuckingEnabled, s.GentleVisuals, s.StrictLockEnabled,
            s.AttentionChecksEnabled, s.VideoMaxDurationSeconds, s.FlashEnabled);
        var overlay = new MandatoryVideoOverlay(() => new StubVideoDecoder());
        var raised = new List<Window>();
        overlay.RaiseVideoWindow = w => raised.Add(w);
        overlay.FloatingInputRegionWriter = (_, _, _) => true;
        overlay.Scheduler = new MandatoryVideoScheduler(overlay, new StillVideoTime(), () => new[] { "/v/a.mp4" });
        try
        {
            // Fullscreen video surface raises its window immediately when shown.
            (s.MandatoryVideoFloating, s.AudioDuckingEnabled, s.GentleVisuals, s.StrictLockEnabled,
                s.AttentionChecksEnabled, s.VideoMaxDurationSeconds, s.FlashEnabled) =
                (false, false, false, false, false, 0, false);
            var fullscreenSurface = overlay.Build(null, strict: false);
            try
            {
                Dispatcher.UIThread.RunJobs();
                Assert.Contains(fullscreenSurface.Window, raised);
            }
            finally
            {
                fullscreenSurface.Window.Close();
                Dispatcher.UIThread.RunJobs();
            }

            // Floating video raises its window when revealed on first frame.
            raised.Clear();
            s.MandatoryVideoFloating = true;
            Assert.True(overlay.Scheduler.Trigger(userInitiated: false));
            overlay.Show("/v/a.mp4", strict: false);
            Dispatcher.UIThread.RunJobs();
            Assert.NotEmpty(overlay.Surfaces);
            Assert.Contains(overlay.Surfaces[0].Window, raised);
        }
        finally
        {
            overlay.Scheduler.ForceCleanup();
            overlay.CloseAll();
            Dispatcher.UIThread.RunJobs();
            (s.MandatoryVideoFloating, s.AudioDuckingEnabled, s.GentleVisuals, s.StrictLockEnabled,
                s.AttentionChecksEnabled, s.VideoMaxDurationSeconds, s.FlashEnabled) = saved;
        }
    });

    [Fact]
    public void FrameClock_RunDuringExternalGame_KeepsFloatingVideoClocksTickingWhileAmbientClocksPause() => Run((_, _) =>
    {
        var a = new Border();
        var b = new Border();
        var window = new Window { Width = 200, Height = 200, Content = new StackPanel { Children = { a, b } } };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var ambientClock = new FrameClock(a) { Interval = TimeSpan.FromMilliseconds(1) };
        var videoClock = new FrameClock(b) { Interval = TimeSpan.FromMilliseconds(1), RunDuringExternalGame = true };
        int ambientTicks = 0, videoTicks = 0;
        ambientClock.Tick += (_, _) => { ambientTicks++; a.InvalidateVisual(); };
        videoClock.Tick += (_, _) => { videoTicks++; b.InvalidateVisual(); };
        try
        {
            TopLevelFrameSource.ResetSharedBeatsForTests();
            ambientClock.Start();
            videoClock.Start();
            TopLevelFrameSource.EnterExternalGame();
            Assert.True(TopLevelFrameSource.ExternalGamePaused);

            for (int i = 0; i < 6; i++)
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
            }

            Assert.Equal(0, ambientTicks);
            Assert.True(videoTicks > 0, "Expected video clock with RunDuringExternalGame=true to keep ticking while an external 3D game is open");

            // Stopping the floating video clock while the external game is still open must immediately park/sleep the window source.
            videoClock.Stop();
            var src = TopLevelFrameSource.For(window);
            Assert.False(src.IsParked, "Expected window source to unpark immediately when the last RunDuringExternalGame clock stops");
            int videoTicksAfterStop = videoTicks;
            for (int i = 0; i < 4; i++)
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
            }
            Assert.Equal(videoTicksAfterStop, videoTicks);
            Assert.Equal(0, ambientTicks);
            Assert.False(src.IsRequesting, "Expected zero frame requests once no RunDuringExternalGame clock remains during external game pause");

            TopLevelFrameSource.ExitExternalGame();
            Assert.False(TopLevelFrameSource.ExternalGamePaused);
            a.InvalidateVisual();
            for (int i = 0; i < 6; i++)
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
            }
            Assert.True(ambientTicks > 0, "Expected ambient clock to resume once the external 3D game exits");
        }
        finally
        {
            ambientClock.Stop();
            videoClock.Stop();
            TopLevelFrameSource.ResetSharedBeatsForTests();
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });
}
