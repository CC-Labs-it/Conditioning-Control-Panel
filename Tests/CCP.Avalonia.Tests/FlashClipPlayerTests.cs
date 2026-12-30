using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using ConditioningControlPanel.Models;
using LibVLCSharp.Shared;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Fyp;
using ConditioningControlPanel.Services.Flash;
using ConditioningControlPanel;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class FlashClipPlayerTests
{
    private sealed class Fake : IDisposable { public void Dispose() { } }
    private sealed class OnDispose(Action action) : IDisposable { public void Dispose() => action(); }
    private sealed class FrozenClock : TimeProvider { public override long GetTimestamp() => 1; }
    private sealed class Blocked(ManualResetEventSlim gate) : IDisposable { public void Dispose() => gate.Wait(); }
    private static Bitmap Picture() => new(global::ConditioningControlPanel.Avalonia.Helpers.ShippedAsset.Open("features/flash.png"));

    [Fact]
    public Task RefusedFlashUpgradesAfterCloseAndFadingFlashCanBeEvicted() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var old = FlashClipPlayer.Create;
        var file = Path.GetTempFileName();
        var windows = new List<FlashOverlayWindow>();
        var starts = 0;
        using var frame = Picture();
        try
        {
            FlashClipPlayer.Create = (_, _, _, show) => { starts++; show(frame); return new Fake(); };
            for (var i = 0; i < 9; i++)
            {
                var poster = Picture();
                var w = new FlashOverlayWindow(poster);
                windows.Add(w); w.Show();
                FlashOverlay.StartClip(w, poster, file, 100, 1);
            }
            Assert.Equal(8, starts);
            Assert.Equal(8, FlashClipPlayer.Budget.Live);
            Assert.Same(frame, windows[0].Picture);
            Assert.NotSame(frame, windows[8].Picture);
            windows[0].Close();
            Assert.Equal(8, starts); // Rebinding the beat must not start a player during CloseAll.
            Assert.Contains(BeatLoop.Running, loop => loop.Owner == windows[1]);
            BeatLoop.StepAll();
            Assert.Equal(9, starts);
            Assert.Same(frame, windows[8].Picture);
            Assert.Equal(8, FlashClipPlayer.Budget.Live);
            windows[1].Run(1, TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(1));
            windows[1].Expire();
            FlashOverlay.ClipTick();
            var poster10 = Picture();
            var w10 = new FlashOverlayWindow(poster10); windows.Add(w10); w10.Show();
            FlashOverlay.StartClip(w10, poster10, file, 100, 1);
            Assert.Equal(10, starts);
            Assert.NotSame(frame, windows[1].Picture);
            Assert.Same(frame, w10.Picture);
            Assert.Equal(8, FlashClipPlayer.Budget.Live);
        }
        finally
        {
            foreach (var w in windows) w.Close();
            FlashClipPlayer.Create = old;
            File.Delete(file);
            for (var i = 0; i < 200 && FlashClipPlayer.TearingDown != 0; i++) await Task.Delay(10);
        }
        Assert.Equal(0, FlashClipPlayer.Budget.Live);
        Assert.DoesNotContain(BeatLoop.Running, loop => windows.Any(w => ReferenceEquals(w, loop.Owner)));
    });

    [Fact]
    public Task NoClipDoesNotStartPlayer() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var old = FlashClipPlayer.Create;
        var starts = 0;
        var poster = Picture();
        var w = new FlashOverlayWindow(poster); w.Show();
        try
        {
            FlashClipPlayer.Create = (_, _, _, _) => { starts++; return new Fake(); };
            FlashOverlay.StartClip(w, poster, null, 100, 1);
            Assert.Equal(0, starts);
            Assert.Same(poster, w.Picture);
        }
        finally { w.Close(); FlashClipPlayer.Create = old; }
        return Task.CompletedTask;
    });
    [Fact]
    public async Task NativePlayerDecodesIntoTheWindow()
    {
        var clip = Path.Combine(AppContext.BaseDirectory, "Assets", "bubblecount-2s.mp4");
        Assert.True(File.Exists(clip));
        LibVLC? isolated = null;
        try { LibVlcAudio.InitializeNative(); isolated = new LibVLC("--aout=dummy"); }
        catch (Exception e) { Assert.Skip("LibVLC unavailable: " + e.Message); }
        using var engine = isolated!;
        var shared = typeof(LibVlcAudio).GetProperty("Shared", BindingFlags.Static | BindingFlags.NonPublic)!;
        var options = typeof(LibVlcAudio).GetField("_sharedOptions", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previous = shared.GetValue(null);
        var previousOptions = options.GetValue(null);
        var factory = FlashClipPlayer.Create;
        shared.SetValue(null, null);
        try
        {
            var decoded = new TaskCompletionSource<Bitmap>(TaskCreationOptions.RunContinuationsAsynchronously);
            var tornDown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = false;
            FlashClipPlayer.Create = (path, width, speed, show) =>
            {
                var native = new FlashClipPlayer.NativePlayer(engine, path, width, speed, frame =>
                {
                    show(frame);
                    decoded.TrySetResult(frame);
                });
                started = true;
                return new OnDispose(() => { try { native.Dispose(); } finally { tornDown.TrySetResult(); } });
            };
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                var poster = Picture();
                var w = new FlashOverlayWindow(poster); w.Show();
                try
                {
                    FlashOverlay.StartClip(w, poster, clip, 64, 1);
                    Assert.Equal(1, FlashClipPlayer.Budget.Live);
                    var frame = await decoded.Task.WaitAsync(TimeSpan.FromSeconds(15));
                    Assert.Same(frame, w.Picture);
                    Assert.IsType<WriteableBitmap>(w.Picture);
                }
                finally
                {
                    w.Close();
                    if (started) await tornDown.Task.WaitAsync(TimeSpan.FromSeconds(15));
                    for (var i = 0; i < 500 && FlashClipPlayer.TearingDown != 0; i++) await Task.Delay(10);
                    Dispatcher.UIThread.RunJobs();
                }
                Assert.Equal(0, FlashClipPlayer.Budget.Live);
                Assert.Equal(0, FlashClipPlayer.TearingDown);
            });
            Assert.Null(shared.GetValue(null));
            Assert.Same(previousOptions, options.GetValue(null));
        }
        finally
        {
            FlashClipPlayer.Create = factory;
            shared.SetValue(null, previous);
            options.SetValue(null, previousOptions);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public Task CloseAllAndStopReleaseLeases(int stop) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var old = FlashClipPlayer.Create;
        var oldStop = CoreFlash.StopProvider;
        var oldStart = CoreFlash.StartProvider;
        var oldShow = CoreFlash.ShowProvider;
        var oldAmbient = CoreFlash.AmbientShowProvider;
        var oldBusy = CoreFlash.IsBusyProvider;
        var oldConsumer = RemoteFlashSource.ClipConsumer;
        var file = Path.GetTempFileName();
        var w = new FlashOverlayWindow(Picture());
        try
        {
            FlashClipPlayer.Create = (_, _, _, _) => new Fake();
            FlashOverlay.SeedCore(() => null, () => { });
            Assert.True(RemoteFlashSource.ClipConsumer);
            w.Show();
            FlashOverlay.Active.Add((w, new PixelRect(0, 0, 100, 100)));
            FlashOverlay.StartClip(w, (Bitmap)w.Picture!, file, 100, 1);
            Assert.Equal(1, FlashClipPlayer.Budget.Live);
            if (stop == 1) CoreFlash.StopProvider!();
            else if (stop == 2) PanicSurfaces.All.Single(s => s.Id == "flash").Stop(null);
            else FlashOverlay.CloseAll(final: false);
            Assert.Equal(0, FlashClipPlayer.Budget.Live);
        }
        finally
        {
            FlashOverlay.Active.RemoveAll(x => x.Window == w);
            w.Close();
            FlashClipPlayer.Create = old;
            CoreFlash.StopProvider = oldStop; CoreFlash.StartProvider = oldStart;
            CoreFlash.ShowProvider = oldShow; CoreFlash.AmbientShowProvider = oldAmbient; CoreFlash.IsBusyProvider = oldBusy;
            RemoteFlashSource.ClipConsumer = oldConsumer;
            File.Delete(file);
            for (var i = 0; i < 200 && FlashClipPlayer.TearingDown != 0; i++) await Task.Delay(10);
        }
    });

    [Fact]
    public Task RemotePrefetchLoadsPosterAndStartsItsClip() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var dir = Directory.CreateTempSubdirectory("ccp-remote-play-").FullName;
        var posterPath = Path.Combine(dir, "poster.png");
        var clipPath = Path.Combine(dir, "clip.mp4");
        using (var image = Picture()) image.Save(posterPath);
        File.WriteAllBytes(clipPath, new byte[] { 1, 2, 3 });
        var s = ConditioningControlPanel.CoreSettings.Current;
        var oldSource = s.MediaSource;
        var oldConsent = s.RemoteMediaConsented;
        var oldRoot = CorePaths.EffectiveAssetsProvider;
        var oldPresent = FlashOverlay.Present;
        var oldFactory = FlashClipPlayer.Create;
        var oldSettings = RemoteFlashSource.Settings;
        var oldFetch = RemoteFlashSource.Fetch;
        var oldDownload = RemoteFlashSource.Download;
        var oldConsumer = RemoteFlashSource.ClipConsumer;
        var probe = new global::Avalonia.Controls.Window();
        var screen = probe.Screens.All[0];
        using var frame = Picture();
        try
        {
            RemoteFlashSource.CleanupCache();
            s.MediaSource = "online"; s.RemoteMediaConsented = true;
            CorePaths.EffectiveAssetsProvider = () => dir;
            RemoteFlashSource.Settings = () => s;
            RemoteFlashSource.ClipConsumer = true;
            RemoteFlashSource.Fetch = _ => Task.FromResult((new List<FypAssetManifest.Entry> { new()
            { Id = "one", Url = "https://example.invalid/clip.mp4", PosterUrl = "https://example.invalid/poster.png", Origin = "online", Type = "video" } }, (string?)null));
            RemoteFlashSource.Download = (url, _, _) => Task.FromResult<string?>(url.EndsWith(".mp4") ? clipPath : posterPath);
            RemoteFlashSource.EnsurePrefetch();
            await RemoteFlashSource.Prefetching;
            var owned = RemoteFlashSource.ClipPath("https://example.invalid/clip.mp4");
            Assert.NotNull(owned);
            Assert.True(File.Exists(owned));
            var load = typeof(FlashOverlay).GetMethod("LoadPictures", BindingFlags.NonPublic | BindingFlags.Static)!;
            var pictures = (List<(Bitmap Bitmap, PixelRect Rect, string Path, Screen Screen)>)load.Invoke(null,
                new object?[] { 1, new[] { screen }, new[] { 0 }, s, new List<PixelRect>(), null })!;
            var picture = Assert.Single(pictures);
            var starts = 0;
            FlashOverlay.Present = (_, _, _) => true;
            FlashClipPlayer.Create = (path, _, _, show) => { Assert.Equal(owned, path); starts++; show(frame); return new Fake(); };
            Assert.True(FlashOverlay.Show(picture.Bitmap, picture.Rect, picture.Path, picture.Screen, 1, TimeSpan.Zero,
                TimeSpan.FromSeconds(10), false, false, 0));
            Assert.Equal(1, starts);
            Assert.Same(frame, FlashOverlay.Active[^1].Window.Picture);
        }
        finally
        {
            FlashOverlay.CloseAll(final: false);
            RemoteFlashSource.CleanupCache();
            (RemoteFlashSource.Settings, RemoteFlashSource.Fetch, RemoteFlashSource.Download, RemoteFlashSource.ClipConsumer) =
                (oldSettings, oldFetch, oldDownload, oldConsumer);
            CorePaths.EffectiveAssetsProvider = oldRoot;
            FlashOverlay.Present = oldPresent; FlashClipPlayer.Create = oldFactory;
            s.MediaSource = oldSource; s.RemoteMediaConsented = oldConsent;
            probe.Close();
            for (var i = 0; i < 200 && FlashClipPlayer.TearingDown != 0; i++) await Task.Delay(10);
            Directory.Delete(dir, true);
        }
    });

    [Fact]
    public async Task NonFlashClipsShareFiveSlotsAndLeaveTheRestForFlashes()
    {
        var old = FlashClipPlayer.Create;
        var file = Path.GetTempFileName();
        var players = new List<FlashClipPlayer>();
        try
        {
            FlashClipPlayer.Create = (_, _, _, _) => new Fake();
            for (var i = 0; i < FlashClipPlayer.MaxSharedPlayers; i++)
                players.Add(FlashClipPlayer.TryStart(file, 100, 1, _ => { }, () => { }, out _)!);
            Assert.Null(FlashClipPlayer.TryStart(file, 100, 1, _ => { }, () => { }, out var sharedAtCap));
            Assert.True(sharedAtCap);
            var flash = FlashClipPlayer.TryStart(file, 100, 1, _ => { }, () => { }, out var flashAtCap, flash: true);
            Assert.False(flashAtCap); Assert.NotNull(flash); players.Add(flash);
        }
        finally
        {
            foreach (var player in players) player?.Dispose();
            FlashClipPlayer.Create = old;
            File.Delete(file);
            for (var i = 0; i < 200 && FlashClipPlayer.TearingDown != 0; i++) await Task.Delay(10);
        }
        Assert.Equal(0, FlashClipPlayer.Budget.Live);
    }

    [Fact]
    public Task PendingTeardownsRefuseStartsUntilTheyDrain() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var old = FlashClipPlayer.Create;
        var file = Path.GetTempFileName();
        using var gate = new ManualResetEventSlim();
        var players = new List<FlashClipPlayer>();
        FlashClipPlayer? extra = null;
        try
        {
            FlashClipPlayer.Create = (_, _, _, _) => new Blocked(gate);
            for (var i = 0; i < 8; i++)
            {
                var player = FlashClipPlayer.TryStart(file, 100, 1, _ => { }, () => { }, out var refused, flash: true);
                Assert.False(refused); Assert.NotNull(player); players.Add(player);
            }
            foreach (var player in players) player.Dispose();
            Assert.Equal(0, FlashClipPlayer.Budget.Live);
            Assert.Equal(8, FlashClipPlayer.TearingDown);
            Assert.False(FlashClipPlayer.CanStartFlash);
            extra = FlashClipPlayer.TryStart(file, 100, 1, _ => { }, () => { }, out var atCap, flash: true);
            Assert.True(atCap); Assert.Null(extra);
        }
        finally
        {
            extra?.Dispose();
            foreach (var player in players) player.Dispose();
            gate.Set();
            for (var i = 0; i < 500 && FlashClipPlayer.TearingDown != 0; i++) await Task.Delay(10);
            FlashClipPlayer.Create = old;
            File.Delete(file);
        }
        Assert.Equal(0, FlashClipPlayer.TearingDown);
        Assert.True(FlashClipPlayer.CanStartFlash);
    });

    [Fact]
    public Task ShatterKeepsAStableCopyAfterVideoFrameChangesAndIsDisposed() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        using var frame = new WriteableBitmap(new PixelSize(32, 32), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using (var pixels = frame.Lock()) Marshal.WriteInt32(pixels.Address, unchecked((int)0xff123456));
        var w = new FlashOverlayWindow(Picture()) { Width = 160, Height = 160 };
        w.Show(); w.SetPicture(frame);
        WriteableBitmap? snapshot = null;
        try
        {
            Assert.True(w.TryBeginShatter(MotionLevel.Full, new Random(3)));
            var shards = ((Panel)w.Content!).Children.OfType<Panel>().Last();
            var copies = shards.Children.Cast<Border>().Select(b => (WriteableBitmap)((Image)b.Child!).Source!).ToArray();
            Assert.NotEmpty(copies);
            snapshot = copies[0];
            Assert.All(copies, copy => Assert.NotSame(frame, copy));
            Assert.All(copies, copy => Assert.Same(copies[0], copy));
            using (var pixels = frame.Lock()) Marshal.WriteInt32(pixels.Address, unchecked((int)0xffabcdef));
            frame.Dispose();
            using (var frozen = copies[0].Lock())
                Assert.Equal(unchecked((int)0xff123456), Marshal.ReadInt32(frozen.Address));
        }
        finally { w.Close(); }
        Assert.Throws<ObjectDisposedException>(() => { _ = snapshot!.PixelSize; });
        return Task.CompletedTask;
    });

    [Fact]
    public Task GlitchKeepsFrameWhenItsPlayerIsEvicted() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var oldFactory = FlashClipPlayer.Create;
        var oldClock = FlashOverlay.Clock;
        var file = Path.GetTempFileName();
        var windows = new List<FlashOverlayWindow>();
        using var frame = new WriteableBitmap(new PixelSize(32, 32), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using (var pixels = frame.Lock()) Marshal.WriteInt32(pixels.Address, unchecked((int)0xff123456));
        var freed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        WriteableBitmap? snapshot = null;
        var starts = 0;
        try
        {
            FlashOverlay.Clock = new FrozenClock();
            FlashClipPlayer.Create = (_, _, _, show) =>
            {
                if (++starts != 1) return new Fake();
                show(frame);
                return new OnDispose(() => Dispatcher.UIThread.Post(() => { frame.Dispose(); freed.TrySetResult(); }));
            };
            for (var i = 0; i < 8; i++)
            {
                var poster = Picture();
                var w = new FlashOverlayWindow(poster) { Width = 160, Height = 160 };
                windows.Add(w); w.Show(); FlashOverlay.StartClip(w, poster, file, 100, 1);
            }
            var first = windows[0];
            first.BeginExit(FlashExit.Begin(FlashExitStyle.Glitch, MotionLevel.Full, 3));
            var slices = first.Slices!.Children.Cast<Image>().Select(i => (WriteableBitmap)i.Source!).ToArray();
            Assert.Equal(7, slices.Length);
            snapshot = slices[0];
            Assert.All(slices, slice => { Assert.NotSame(frame, slice); Assert.Same(snapshot, slice); });
            using (var pixels = frame.Lock()) Marshal.WriteInt32(pixels.Address, unchecked((int)0xffabcdef));
            var waitingPoster = Picture();
            var waiting = new FlashOverlayWindow(waitingPoster) { Width = 160, Height = 160 };
            windows.Add(waiting); waiting.Show(); FlashOverlay.StartClip(waiting, waitingPoster, file, 100, 1);
            Assert.Equal(9, starts);
            await freed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Throws<ObjectDisposedException>(() => { _ = frame.PixelSize; });
            using (var frozen = snapshot.Lock()) Assert.Equal(unchecked((int)0xff123456), Marshal.ReadInt32(frozen.Address));
            first.Close();
            Assert.Throws<ObjectDisposedException>(() => { _ = snapshot.PixelSize; });
        }
        finally
        {
            foreach (var w in windows) w.Close();
            FlashClipPlayer.Create = oldFactory; FlashOverlay.Clock = oldClock;
            File.Delete(file);
            for (var i = 0; i < 500 && FlashClipPlayer.TearingDown != 0; i++) await Task.Delay(10);
        }
        Assert.Equal(0, FlashClipPlayer.Budget.Live);
    });

    [Fact]
    public Task StagedFlashBindsClipBeatToVisibleStageWindowAndIsNotParked() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var oldFactory = FlashClipPlayer.Create;
        var oldConfigure = SharedOverlayHost.Configure;
        var file = Path.GetTempFileName();
        var windows = new List<FlashOverlayWindow>();
        var starts = 0;
        using var frame = Picture();
        try
        {
            SharedOverlayHost.Configure = (stage, _) => { stage.Width = 400; stage.Height = 300; return true; };
            FlashClipPlayer.Create = (_, _, _, show) => { starts++; show(frame); return new Fake(); };

            var screen = new PixelRect(0, 0, 400, 300);
            var rect = new PixelRect(10, 10, 120, 120);
            for (var i = 0; i < 9; i++)
            {
                var poster = Picture();
                var w = new FlashOverlayWindow(poster);
                Assert.True(w.TryStage(screen, 1, rect, unified: true));
                w.Show();
                windows.Add(w);
                FlashOverlay.StartClip(w, poster, file, 100, 1);
            }
            Assert.Equal(8, starts);
            Assert.NotSame(frame, windows[8].Picture);
            var stageWindow = windows[0].StageWindow;
            Assert.NotNull(stageWindow);
            var loop = Assert.Single(BeatLoop.Running, l => ReferenceEquals(l.Owner, stageWindow));
            Assert.False(loop.Parked);
            Assert.True(loop.IsTicking);

            // Closing one staged flash frees a slot; the active beat upgrades the 9th staged flash from its poster.
            windows[0].Close();
            BeatLoop.StepAll();
            Assert.Equal(9, starts);
            Assert.Same(frame, windows[8].Picture);
        }
        finally
        {
            foreach (var w in windows) w.Close();
            SharedOverlayHost.Configure = oldConfigure;
            FlashClipPlayer.Create = oldFactory;
            File.Delete(file);
            for (var i = 0; i < 200 && FlashClipPlayer.TearingDown != 0; i++) await Task.Delay(10);
        }
        Assert.Equal(0, FlashClipPlayer.Budget.Live);
    });

    private sealed class CaptureSink : ILogEventSink
    {
        internal readonly ConcurrentQueue<LogEvent> Events = new();
        public void Emit(LogEvent logEvent) => Events.Enqueue(logEvent);
    }

    private sealed class ThrowingSink : ILogEventSink
    {
        public void Emit(LogEvent logEvent) => throw new InvalidOperationException("sink failure");
    }

    [Fact]
    public void CreateFailureReleasesLeaseLogsOnceAtWarningAndRedactsPath()
    {
        var oldFactory = FlashClipPlayer.Create;
        var oldLogger = Log.Logger;
        var dir = Directory.CreateTempSubdirectory("ccp-clip-diag-").FullName;
        var file = Path.Combine(dir, "private-scrolller-clip.mp4");
        File.WriteAllBytes(file, new byte[] { 1, 2, 3 });
        var sink = new CaptureSink();
        using var logger = new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(sink).CreateLogger();
        try
        {
            FlashClipPlayer.ResetStartFailuresForTests();
            Log.Logger = logger;
            FlashClipPlayer.Create = (_, _, _, _) => throw new InvalidOperationException("LibVLC unavailable");

            for (var i = 0; i < 3; i++)
            {
                var player = FlashClipPlayer.TryStart(file, 100, 1, _ => { }, () => { }, out var atCap, flash: true);
                Assert.Null(player);
                Assert.False(atCap);
                Assert.Equal(0, FlashClipPlayer.Budget.Live);
                Assert.Equal(0, FlashClipPlayer.Budget.LiveShared);
            }

            Assert.Equal(3, FlashClipPlayer.StartFailures);
            Assert.Equal(1, FlashClipPlayer.TrackedFailureCount);
            Assert.Single(sink.Events, e => e.Level == LogEventLevel.Warning);
            Assert.Equal(2, sink.Events.Count(e => e.Level == LogEventLevel.Debug));

            var warning = sink.Events.Single(e => e.Level == LogEventLevel.Warning);
            Assert.NotNull(warning.Exception);
            Assert.Contains("file .mp4", warning.RenderMessage());
            Assert.Contains("LibVLC unavailable", warning.RenderMessage());
            foreach (var e in sink.Events)
            {
                var msg = e.RenderMessage();
                Assert.DoesNotContain(file, msg);
                Assert.DoesNotContain("private-scrolller-clip", msg);
            }

            FlashClipPlayer.Create = (_, _, _, _) => throw new InvalidOperationException("Clip playback refused");
            for (var i = 0; i < 2; i++)
            {
                Assert.Null(FlashClipPlayer.TryStart(file, 100, 1, _ => { }, () => { }, out var atCap));
                Assert.False(atCap);
            }

            Assert.Equal(5, FlashClipPlayer.StartFailures);
            Assert.Equal(2, FlashClipPlayer.TrackedFailureCount);
            Assert.Equal(2, sink.Events.Count(e => e.Level == LogEventLevel.Warning));
            Assert.Equal(3, sink.Events.Count(e => e.Level == LogEventLevel.Debug));

            using var brokenLogger = new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(new ThrowingSink()).CreateLogger();
            Log.Logger = brokenLogger;
            Assert.Null(FlashClipPlayer.TryStart(file, 100, 1, _ => { }, () => { }, out var atCapAfterThrow));
            Assert.False(atCapAfterThrow);
            Assert.Equal(6, FlashClipPlayer.StartFailures);
            Assert.Equal(0, FlashClipPlayer.Budget.Live);
        }
        finally
        {
            Log.Logger = oldLogger;
            FlashClipPlayer.Create = oldFactory;
            FlashClipPlayer.ResetStartFailuresForTests();
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task RepeatedFailuresStayBoundedAndChurnDoesNotLeakLeases()
    {
        var oldFactory = FlashClipPlayer.Create;
        var oldLogger = Log.Logger;
        var file = Path.GetTempFileName();
        var sink = new CaptureSink();
        using var logger = new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(sink).CreateLogger();
        try
        {
            FlashClipPlayer.ResetStartFailuresForTests();
            Log.Logger = logger;

            for (var i = 0; i < 100; i++)
            {
                var attempt = i;
                for (var wait = 0; wait < 200 && FlashClipPlayer.TearingDown >= FlashClipPlayer.MaxTearingDown; wait++)
                    await Task.Delay(5, TestContext.Current.CancellationToken);

                FlashClipPlayer.Create = (_, _, _, _) => throw new InvalidOperationException($"clip error #{attempt}");
                var failed = FlashClipPlayer.TryStart(file, 100, 1, _ => { }, () => { }, out var failedAtCap, flash: attempt % 2 == 0);
                Assert.Null(failed);
                Assert.False(failedAtCap);
                Assert.Equal(0, FlashClipPlayer.Budget.Live);

                FlashClipPlayer.Create = (_, _, _, _) => new Fake();
                var ok = FlashClipPlayer.TryStart(file, 100, 1, _ => { }, () => { }, out var okAtCap, flash: attempt % 2 == 0);
                Assert.False(okAtCap);
                Assert.NotNull(ok);
                ok!.Dispose();
                Assert.Equal(0, FlashClipPlayer.Budget.Live);
            }

            for (var i = 0; i < 500 && FlashClipPlayer.TearingDown != 0; i++) await Task.Delay(10, TestContext.Current.CancellationToken);

            Assert.Equal(100, FlashClipPlayer.StartFailures);
            Assert.Equal(FlashClipPlayer.MaxLoggedFailures, FlashClipPlayer.TrackedFailureCount);
            Assert.Equal(FlashClipPlayer.MaxLoggedFailures, sink.Events.Count(e => e.Level == LogEventLevel.Warning));
            Assert.Equal(100 - FlashClipPlayer.MaxLoggedFailures, sink.Events.Count(e => e.Level == LogEventLevel.Debug));
            Assert.Equal(0, FlashClipPlayer.Budget.Live);
            Assert.Equal(0, FlashClipPlayer.Budget.LiveShared);
            Assert.Equal(0, FlashClipPlayer.TearingDown);
            Assert.True(FlashClipPlayer.CanStartFlash);
        }
        finally
        {
            Log.Logger = oldLogger;
            FlashClipPlayer.Create = oldFactory;
            FlashClipPlayer.ResetStartFailuresForTests();
            File.Delete(file);
            for (var i = 0; i < 500 && FlashClipPlayer.TearingDown != 0; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task TryStartReturnsBeforeGatedNativeStartupCompletesAndDecodesOffUiThread()
    {
        var clip = Path.Combine(AppContext.BaseDirectory, "Assets", "bubblecount-2s.mp4");
        Assert.True(File.Exists(clip));
        LibVLC? isolated = null;
        try { LibVlcAudio.InitializeNative(); isolated = new LibVLC("--aout=dummy"); }
        catch (Exception e) { Assert.Skip("LibVLC unavailable: " + e.Message); }
        using var engine = isolated!;
        var shared = typeof(LibVlcAudio).GetProperty("Shared", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previous = shared.GetValue(null);
        var oldCheckpoint = FlashClipPlayer.NativePlayer.StartupCheckpointForTests;
        var entered = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var gate = new ManualResetEventSlim(false);
        var decoded = new TaskCompletionSource<Bitmap>(TaskCreationOptions.RunContinuationsAsynchronously);
        FlashClipPlayer? player = null;

        try
        {
            shared.SetValue(null, engine);
            FlashClipPlayer.NativePlayer.StartupCheckpointForTests = (stage, ct) =>
            {
                if (stage != 0) return;
                entered.TrySetResult(Environment.CurrentManagedThreadId);
                gate.Wait(ct);
            };

            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                var uiThreadId = Environment.CurrentManagedThreadId;
                player = FlashClipPlayer.TryStart(clip, 64, 1,
                    frame => decoded.TrySetResult(frame),
                    () => { }, out var atCap, flash: true);

                Assert.False(atCap);
                Assert.NotNull(player);
                Assert.False(player!.IsDisposed);
                Assert.Equal(1, FlashClipPlayer.Budget.Live);
                Assert.False(decoded.Task.IsCompleted);

                var startupThreadId = await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.NotEqual(uiThreadId, startupThreadId);
                Assert.False(decoded.Task.IsCompleted);

                gate.Set();
                var frame = await decoded.Task.WaitAsync(TimeSpan.FromSeconds(15));
                Assert.IsType<WriteableBitmap>(frame);

                player.Dispose();
                player = null;
                for (var i = 0; i < 500 && FlashClipPlayer.TearingDown != 0; i++) await Task.Delay(10);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, FlashClipPlayer.Budget.Live);
                Assert.Equal(0, FlashClipPlayer.TearingDown);
            });
        }
        finally
        {
            gate.Set();
            player?.Dispose();
            for (var i = 0; i < 500 && FlashClipPlayer.TearingDown != 0; i++) await Task.Delay(10);
            FlashClipPlayer.NativePlayer.StartupCheckpointForTests = oldCheckpoint;
            shared.SetValue(null, previous);
        }
    }

    [Fact]
    public async Task MidStartupPanicStopCancelsNativeInitWithZeroLeaksAndNoLateCallbacks()
    {
        var clip = Path.Combine(AppContext.BaseDirectory, "Assets", "bubblecount-2s.mp4");
        Assert.True(File.Exists(clip));
        LibVLC? isolated = null;
        try { LibVlcAudio.InitializeNative(); isolated = new LibVLC("--aout=dummy"); }
        catch (Exception e) { Assert.Skip("LibVLC unavailable: " + e.Message); }
        using var engine = isolated!;
        var shared = typeof(LibVlcAudio).GetProperty("Shared", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previous = shared.GetValue(null);
        var oldCheckpoint = FlashClipPlayer.NativePlayer.StartupCheckpointForTests;
        var oldPostSinkFree = FlashClipPlayer.PostSinkFree;
        var reachedBeforePlay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var gate = new ManualResetEventSlim(false);
        var reachedPlay = 0;
        var postedSinkFrees = 0;

        try
        {
            shared.SetValue(null, engine);
            FlashClipPlayer.PostSinkFree = action =>
            {
                Interlocked.Increment(ref postedSinkFrees);
                Dispatcher.UIThread.Post(action);
            };
            FlashClipPlayer.NativePlayer.StartupCheckpointForTests = (stage, ct) =>
            {
                if (stage == 1)
                {
                    reachedBeforePlay.TrySetResult();
                    gate.Wait(ct);
                }
                else if (stage == 2)
                {
                    Interlocked.Exchange(ref reachedPlay, 1);
                }
            };

            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                var poster = Picture();
                var w = new FlashOverlayWindow(poster);
                w.Show();
                FlashOverlay.Active.Add((w, new PixelRect(0, 0, 100, 100)));
                try
                {
                    FlashOverlay.StartClip(w, poster, clip, 64, 1);
                    Assert.Equal(1, FlashClipPlayer.Budget.Live);

                    await reachedBeforePlay.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    PanicSurfaces.All.Single(s => s.Id == "flash").Stop(null);

                    Assert.Equal(0, FlashClipPlayer.Budget.Live);
                    for (var i = 0; i < 500 && FlashClipPlayer.TearingDown != 0; i++) await Task.Delay(10);
                    Dispatcher.UIThread.RunJobs();

                    Assert.Equal(0, FlashClipPlayer.Budget.Live);
                    Assert.Equal(0, FlashClipPlayer.TearingDown);
                    Assert.Equal(0, Volatile.Read(ref reachedPlay));
                    Assert.Equal(0, Volatile.Read(ref postedSinkFrees));
                    Assert.Null(w.Picture);

                    // Direct TryStart mid-startup Dispose() also cancels before Play and invokes zero show callbacks.
                    reachedBeforePlay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    gate.Reset();
                    var directCallbacks = 0;
                    var direct = FlashClipPlayer.TryStart(clip, 64, 1,
                        _ => Interlocked.Increment(ref directCallbacks),
                        () => { }, out var atCap, flash: true);
                    Assert.False(atCap);
                    Assert.NotNull(direct);
                    await reachedBeforePlay.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    direct!.Dispose();
                    Assert.Equal(0, FlashClipPlayer.Budget.Live);
                    for (var i = 0; i < 500 && FlashClipPlayer.TearingDown != 0; i++) await Task.Delay(10);
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(0, FlashClipPlayer.TearingDown);
                    Assert.Equal(0, Volatile.Read(ref reachedPlay));
                    Assert.Equal(0, Volatile.Read(ref directCallbacks));
                    Assert.Equal(0, Volatile.Read(ref postedSinkFrees));
                }
                finally
                {
                    gate.Set();
                    FlashOverlay.Active.RemoveAll(x => x.Window == w);
                    w.Close();
                    for (var i = 0; i < 500 && FlashClipPlayer.TearingDown != 0; i++) await Task.Delay(10);
                    Dispatcher.UIThread.RunJobs();
                }
            });
        }
        finally
        {
            gate.Set();
            FlashClipPlayer.NativePlayer.StartupCheckpointForTests = oldCheckpoint;
            FlashClipPlayer.PostSinkFree = oldPostSinkFree;
            shared.SetValue(null, previous);
        }
    }

    [Fact]
    public async Task AsyncStartupFailureReleasesBudgetLeaseWithZeroDispatcherLeaks()
    {
        var clip = Path.Combine(AppContext.BaseDirectory, "Assets", "bubblecount-2s.mp4");
        Assert.True(File.Exists(clip));
        LibVLC? isolated = null;
        try { LibVlcAudio.InitializeNative(); isolated = new LibVLC("--aout=dummy"); }
        catch (Exception e) { Assert.Skip("LibVLC unavailable: " + e.Message); }
        using var engine = isolated!;
        var shared = typeof(LibVlcAudio).GetProperty("Shared", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previous = shared.GetValue(null);
        var oldCheckpoint = FlashClipPlayer.NativePlayer.StartupCheckpointForTests;
        var oldPostSinkFree = FlashClipPlayer.PostSinkFree;
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var postedSinkFrees = 0;
        var frameCallbacks = 0;
        FlashClipPlayer? player = null;

        try
        {
            shared.SetValue(null, engine);
            FlashClipPlayer.PostSinkFree = action =>
            {
                Interlocked.Increment(ref postedSinkFrees);
                Dispatcher.UIThread.Post(action);
            };
            FlashClipPlayer.NativePlayer.StartupCheckpointForTests = (stage, _) =>
            {
                if (stage == 1)
                {
                    failed.TrySetResult();
                    throw new InvalidOperationException("Simulated async VLC startup failure");
                }
            };

            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                player = FlashClipPlayer.TryStart(clip, 64, 1,
                    _ => Interlocked.Increment(ref frameCallbacks),
                    () => { }, out var atCap, flash: true);

                Assert.False(atCap);
                Assert.NotNull(player);

                await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                for (var i = 0; i < 500 && (!player!.IsDisposed || FlashClipPlayer.TearingDown != 0); i++)
                    await Task.Delay(10);

                Assert.True(player!.IsDisposed);
                Assert.Equal(0, FlashClipPlayer.Budget.Live);
                Assert.Equal(0, FlashClipPlayer.TearingDown);
                Assert.Equal(0, Volatile.Read(ref frameCallbacks));
                Assert.Equal(0, Volatile.Read(ref postedSinkFrees));
            });
        }
        finally
        {
            player?.Dispose();
            for (var i = 0; i < 500 && FlashClipPlayer.TearingDown != 0; i++) await Task.Delay(10);
            FlashClipPlayer.NativePlayer.StartupCheckpointForTests = oldCheckpoint;
            FlashClipPlayer.PostSinkFree = oldPostSinkFree;
            shared.SetValue(null, previous);
        }
    }

}
