using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using ConditioningControlPanel.Services.Safety;
using Xunit;

namespace CCP.Avalonia.Tests;

public class EmiGlassVideoTests
{
    private sealed class FakeVideoHost : IMandatoryVideoHost
    {
        public int FloatingLimit => 1; public int FloatingUp => 0;
        public string? ShownPath; public bool? ShownStrict; public int Shows;
        public void Show(string path, bool strict) { Shows++; ShownPath = path; ShownStrict = strict; }
        public double CloseAll() => 0;
        public void ShowMessage(AttentionVerdict verdict, int ms, Action then) => then();
    }

    private sealed class ManualClock : TimeProvider
    {
        private readonly List<Timer> _timers = new();
        public void FireAll() { foreach (var t in _timers.ToArray()) t.Fire(); }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        { var t = new Timer(() => callback(state)); _timers.Add(t); return t; }
        private sealed class Timer(Action cb) : ITimer
        {
            private bool _disposed;
            public void Fire() { if (!_disposed) cb(); }
            public bool Change(TimeSpan dueTime, TimeSpan period) => !_disposed;
            public void Dispose() => _disposed = true;
            public ValueTask DisposeAsync() { Dispose(); return default; }
        }
    }

    private static Point GlassCenter(EmiDeskWindow desk) =>
        desk.FindControl<Control>("BodyRoot")!.TranslatePoint(desk.GlassRect.Center, desk)!.Value;

    private static async Task WithDesk(string prefix, Func<string, EmiDeskWindow, Task> body)
    {
        var root = Directory.CreateTempSubdirectory(prefix).FullName;
        try
        {
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                AmbientBeatLoopsTests.Setup();
                var saved = (CoreSettings.ServiceProvider, CorePaths.EffectiveAssetsProvider,
                    EmiDeskWindow.GlassPick, EmiDeskWindow.GlassRollWrong, EmiState.Current.BedtimeUntil);
                var settings = new SettingsService();
                CoreSettings.ServiceProvider = () => settings;
                CorePaths.EffectiveAssetsProvider = () => root;
                EmiDeskWindow.GlassRollWrong = () => false;
                var desk = new EmiDeskWindow();
                try
                {
                    PanicAftermath.EndQuiet(); EmiLineEngine.Instance.ResetForTests();
                    EmiState.Current.BedtimeUntil = DateTime.MinValue; CoreSettings.Current.EmiDeskGlass = true;
                    desk.Show(); Dispatcher.UIThread.RunJobs();
                    await body(root, desk);
                }
                finally
                {
                    PanicAftermath.EndQuiet(); desk.ShutDown(); EmiLineEngine.Instance.ResetForTests();
                    (CoreSettings.ServiceProvider, CorePaths.EffectiveAssetsProvider,
                        EmiDeskWindow.GlassPick, EmiDeskWindow.GlassRollWrong, EmiState.Current.BedtimeUntil) = saved;
                }
            });
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public Task VideoChannelFeasibilityPainterTapAndPanic() => WithDesk("emi-glass-video-", (root, desk) =>
    {
        var oldVideo = CoreEngine.Video;
        var clock = new ManualClock(); var videoHost = new FakeVideoHost();
        var scheduler = new MandatoryVideoScheduler(videoHost, clock);
        CoreEngine.Video = scheduler;
        string[]? seenPool = null;
        EmiDeskWindow.GlassPick = p => { seenPool = p.ToArray(); return p.Contains("video") ? "video" : "offair"; };
        try
        {
            CoreSettings.Current.MotionLevel = MotionLevel.Reduced;
            Assert.False(EmiOffers.EffectFeasible("video"));
            var flip = DateTime.UtcNow.AddSeconds(61);
            desk.PollGlass(flip); Assert.DoesNotContain("video", seenPool!); desk.StopChainForPanic();

            var videosDir = Directory.CreateDirectory(System.IO.Path.Combine(root, "videos"));
            File.WriteAllText(System.IO.Path.Combine(videosDir.FullName, "notes.txt"), "not a video");
            Assert.False(EmiOffers.EffectFeasible("video"));
            var clip = System.IO.Path.Combine(videosDir.FullName, "My_Sample-Clip.mp4");
            File.WriteAllBytes(clip, new byte[] { 0, 0, 0, 0x18 });
            Assert.True(EmiOffers.EffectFeasible("video"));

            flip = DateTime.UtcNow.AddSeconds(61);
            desk.PollGlass(flip); Assert.Contains("video", seenPool!); Assert.Equal("video", desk.GlassChannel);
            desk.AdvanceGlass(flip.AddMilliseconds(220));
            var canvas = Assert.IsType<Canvas>(Assert.Single(desk.GlassHost.Children));
            Assert.Contains(canvas.Children.OfType<Rectangle>(), r => r.Fill is LinearGradientBrush);
            Assert.Single(canvas.Children.OfType<Ellipse>()); Assert.Single(canvas.Children.OfType<Polygon>());
            Assert.Equal("my sample clip", Assert.Single(canvas.Children.OfType<TextBlock>()).Text);

            var scans = canvas.Children.OfType<Rectangle>().TakeLast(6).ToArray();
            var tops = scans.Select(Canvas.GetTop).ToArray();
            desk.AdvanceGlass(flip.AddMilliseconds(420)); Assert.NotEqual(tops, scans.Select(Canvas.GetTop).ToArray());
            CoreSettings.Current.MotionLevel = MotionLevel.Off;
            tops = scans.Select(Canvas.GetTop).ToArray();
            desk.AdvanceGlass(flip.AddMilliseconds(620)); Assert.NotEqual(tops, scans.Select(Canvas.GetTop).ToArray());

            var point = GlassCenter(desk);
            desk.MouseDown(point, MouseButton.Left); Assert.True(desk.GlassIsLive);
            desk.MouseUp(point, MouseButton.Left); Assert.False(desk.GlassIsLive);
            clock.FireAll(); Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, videoHost.Shows); Assert.Equal(clip, videoHost.ShownPath);
            Assert.Equal(false, videoHost.ShownStrict); Assert.True(scheduler.IsPlaying);

            CoreEngine.Stop(); Assert.False(scheduler.IsPlaying);

            flip = DateTime.UtcNow.AddSeconds(61);
            desk.PollGlass(flip); desk.AdvanceGlass(flip.AddMilliseconds(220));
            desk.StopChainForPanic(); Assert.False(desk.GlassIsLive); Assert.Empty(desk.GlassHost.Children);

            flip = DateTime.UtcNow.AddSeconds(61);
            desk.PollGlass(flip); desk.AdvanceGlass(flip.AddMilliseconds(220));
            PanicAftermath.ArmQuiet();
            desk.MouseDown(point, MouseButton.Left); desk.MouseUp(point, MouseButton.Left); clock.FireAll();
            Assert.False(desk.GlassIsLive); Assert.Equal(1, videoHost.Shows);
        }
        finally { scheduler.ForceCleanup(); CoreEngine.Video = oldVideo; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task VideoEndedOwnershipFiresOnceAndUnsubscribesOnShutdownAndPanic() => WithDesk("emi-glass-vid-end-", (root, desk) =>
    {
        var oldVideo = CoreEngine.Video;
        var oldFire = EmiOffers.FireMoment;
        var clock = new ManualClock(); var videoHost = new FakeVideoHost();
        var scheduler = new MandatoryVideoScheduler(videoHost, clock);
        CoreEngine.Video = scheduler;
        var moments = new List<string>();
        EmiOffers.FireMoment = (m, _) => moments.Add(m);
        try
        {
            var videosDir = Directory.CreateDirectory(System.IO.Path.Combine(root, "videos"));
            var clip = System.IO.Path.Combine(videosDir.FullName, "own.mp4");
            File.WriteAllBytes(clip, new byte[] { 0, 0, 0, 0x18 });

            // (a) Natural end fires videoEnded exactly once.
            EmiOffers.FireVideo(fromAsk: false, specificPath: clip, host: desk);
            clock.FireAll(); Assert.True(scheduler.IsPlaying);
            scheduler.End(); Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, moments.Count(m => m == "videoEnded"));

            // (b) Re-arming replaces ownership and unsubscribes the previous scheduler without double-firing.
            var clock2 = new ManualClock(); var scheduler2 = new MandatoryVideoScheduler(new FakeVideoHost(), clock2);
            try
            {
                EmiOffers.FireVideo(fromAsk: false, specificPath: clip, host: desk); clock.FireAll();
                CoreEngine.Video = scheduler2;
                EmiOffers.FireVideo(fromAsk: false, specificPath: clip, host: desk); clock2.FireAll();
                scheduler.End(); Dispatcher.UIThread.RunJobs();
                Assert.Equal(1, moments.Count(m => m == "videoEnded"));
                scheduler2.End(); Dispatcher.UIThread.RunJobs();
                Assert.Equal(2, moments.Count(m => m == "videoEnded"));
            }
            finally { scheduler2.ForceCleanup(); CoreEngine.Video = scheduler; }

            // (c) Panic unsubscribes so a later End does not fire videoEnded.
            EmiOffers.FireVideo(fromAsk: false, specificPath: clip, host: desk); clock.FireAll();
            desk.StopChainForPanic();
            scheduler.End(); Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, moments.Count(m => m == "videoEnded"));

            // (d) Window ShutDown unsubscribes VideoEnded without manual ClearVideoOwnership.
            EmiOffers.FireVideo(fromAsk: false, specificPath: clip, host: desk); clock.FireAll();
            desk.ShutDown();
            scheduler.End(); Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, moments.Count(m => m == "videoEnded"));
        }
        finally { scheduler.ForceCleanup(); CoreEngine.Video = oldVideo; EmiOffers.FireMoment = oldFire; }
        return Task.CompletedTask;
    });

    [Fact]
    public Task VideoEndedSpeaksOnlyOnCleanEndNotForceOrRetry() => WithDesk("emi-glass-vid-clean-", (root, desk) =>
    {
        var oldVideo = CoreEngine.Video;
        var oldFire = EmiOffers.FireMoment;
        var clock = new ManualClock(); var videoHost = new FakeVideoHost();
        var scheduler = new MandatoryVideoScheduler(videoHost, clock);
        CoreEngine.Video = scheduler;
        var moments = new List<string>();
        EmiOffers.FireMoment = (m, _) => moments.Add(m);
        int Ended() => moments.Count(m => m == "videoEnded");
        try
        {
            var videosDir = Directory.CreateDirectory(System.IO.Path.Combine(root, "videos"));
            var clip = System.IO.Path.Combine(videosDir.FullName, "own.mp4");
            File.WriteAllBytes(clip, new byte[] { 0, 0, 0, 0x18 });
            void Play() { EmiOffers.FireVideo(fromAsk: false, specificPath: clip, host: desk); clock.FireAll(); Assert.True(scheduler.IsPlaying); }

            // Video window panic key (VideoKeyAction.ForceStop) calls ForceCleanup: WPF ForceCleanup stays silent.
            Play(); scheduler.ForceCleanup(); Dispatcher.UIThread.RunJobs();
            scheduler.End(); Dispatcher.UIThread.RunJobs();
            var afterForceStop = Ended();

            // Engine Stop.
            Play(); CoreEngine.Stop(); Dispatcher.UIThread.RunJobs();
            Assert.False(scheduler.IsPlaying); var afterEngineStop = Ended() - afterForceStop;

            // Attention-fail retry close: silent, and she keeps the replayed clip.
            var s = CoreSettings.Current;
            s.AttentionChecksEnabled = true; s.MandatoryVideoReplayAfterFailedCheck = true; s.MercySystemEnabled = false;
            Play(); scheduler.NoteSpawn(); scheduler.Ended(); clock.FireAll(); Dispatcher.UIThread.RunJobs();
            Assert.True(scheduler.IsPlaying); var afterRetry = Ended() - afterForceStop - afterEngineStop;
            s.AttentionChecksEnabled = false;

            // The replay's real end speaks once.
            var before = Ended(); scheduler.Ended(); Dispatcher.UIThread.RunJobs();
            // One assert so an unfixed run reports every path at once.
            Assert.Equal((0, 0, 0, 1), (afterForceStop, afterEngineStop, afterRetry, Ended() - before));
        }
        finally { scheduler.ForceCleanup(); CoreEngine.Video = oldVideo; EmiOffers.FireMoment = oldFire; }
        return Task.CompletedTask;
    });
}
