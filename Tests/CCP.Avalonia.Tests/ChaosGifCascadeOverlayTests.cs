using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Flash;
using ConditioningControlPanel.Services.Fyp;
using ConditioningControlPanel.Services;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using Xunit;
using ConditioningControlPanel.Avalonia.Platform;

namespace CCP.Avalonia.Tests;

/// <summary>chaos-gif-cascade: the WPF ChaosGifCascadeOverlay rain on a stepped clock: one clip at once,
/// a second after the spawn interval, an animated gif advancing frames, the rain draining and arming the
/// hide grace, a restart reusing the window, and the panic registry closing it.</summary>
public sealed class ChaosGifCascadeOverlayTests
{
    // 4x4, three frames, 30 ms each (same GIF as CornerGifOverlayTests).
    private const string TinyGif =
        "R0lGODlhBAAEAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQAAwAAACwAAAAABAAEAAAICQABCBxIsCCAgAAh+QQBAwABACwAAAAABAAEAIEA/wAAAAAAAAAAAAAICQABCBxIsCCAgAAh+QQBAwABACwAAAAABAAEAIEAAP8AAAAAAAAAAAAICQABCBxIsCCAgAA7";

    private sealed class SteppedClock : TimeProvider
    {
        public long Now = TimeSpan.FromSeconds(10).Ticks;
        public override long GetTimestamp() => Now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public void Advance(double sec) => Now += TimeSpan.FromSeconds(sec).Ticks;
    }

    [Fact]
    public void RemotePicksDeduplicateUrlsAndFallBackToLocal()
    {
        var root = Directory.CreateTempSubdirectory("ccp-cascade-pick-").FullName;
        try
        {
            var settings = new AppSettings { MediaSource = "online", RemoteMediaConsented = true };
            var store = new ContentPackStore(() => root, () => settings, () => { }, tempDir: () => root);
            var packs = new PackMediaPool(ContentPackStore.ImageType, new Random(1), () => store);
            var remote = new RemoteFlashItem("https://example.invalid/a", "/poster.gif", "");
            int draws = 0;
            var picks = ChaosGifCascadeOverlay.PickFiles(10, new[] { "/local.png" }, packs, settings, 2,
                () => ++draws < 3 ? remote : new RemoteFlashItem("https://example.invalid/b", "/other.gif", ""));
            Assert.Equal(3, picks.Count); // duplicate URL never occupies a second slot
            Assert.Equal(3, draws);
            Assert.Contains("/local.png", picks);
            Assert.Contains(picks, p => p.EndsWith("/poster.gif", StringComparison.Ordinal));
            var fallback = ChaosGifCascadeOverlay.PickFiles(1, new[] { "/local.png" }, packs, settings, 1, () => null);
            Assert.Equal(new[] { "/local.png" }, fallback);
            settings.MediaSource = "local";
            Assert.Empty(ChaosGifCascadeOverlay.PickFiles(1, Array.Empty<string>(), packs, settings, 1, () => remote));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task OnlineOnlyShowPrefetchesRainsPosterAndPanicClearsIt()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-cascade-remote-").FullName;
        var poster = Path.Combine(dir, "poster.gif");
        File.WriteAllBytes(poster, Convert.FromBase64String(TinyGif));
        try
        {
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (Application.Current is null)
                    global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                var s = CoreSettings.Current;
                var oldSource = s.MediaSource; var oldConsent = s.RemoteMediaConsented;
                var oldMotion = s.MotionLevel;
                var oldRoot = CorePaths.EffectiveAssetsProvider;
                var oldSettings = RemoteFlashSource.Settings; var oldFetch = RemoteFlashSource.Fetch;
                var oldDownload = RemoteFlashSource.Download; var oldConsumer = RemoteFlashSource.ClipConsumer;
                var oldSkip = ChaosGifCascadeOverlay.SkipPlatformChecksForTests;
                var oldFlashSkip = ChaosFlashOverlay.SkipPlatformChecksForTests;
                var oldManual = ChaosGifCascadeOverlay.ManualFramesForTests;
                var oldBefore = ChaosGifCascadeOverlay.BeforeDecodeForTests;
                var oldFactory = FlashClipPlayer.Create;
                var fetchGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var entry = new FypAssetManifest.Entry { Id = "rain", Url = "https://example.invalid/rain.mp4",
                    PosterUrl = "https://example.invalid/poster.gif", Origin = "online", Type = "video" };
                int decodeThread = 0; int uiThread = Environment.CurrentManagedThreadId;
                int starts = 0; string? startedPath = null;
                try
                {
                    ChaosGifCascadeOverlay.CloseActive(); RemoteFlashSource.CleanupCache();
                    s.MediaSource = "online"; s.RemoteMediaConsented = true; s.MotionLevel = MotionLevel.Off;
                    CorePaths.EffectiveAssetsProvider = () => dir;
                    RemoteFlashSource.Settings = () => s; RemoteFlashSource.ClipConsumer = false;
                    RemoteFlashSource.Fetch = async _ => { await fetchGate.Task; return (new List<FypAssetManifest.Entry> { entry }, (string?)null); };
                    RemoteFlashSource.Download = (_, _, _) => Task.FromResult<string?>(poster);
                    FlashClipPlayer.Create = (path, _, _, _) => { starts++; startedPath = path; return new PlayerProbe(() => { }); };
                    ChaosGifCascadeOverlay.SkipPlatformChecksForTests = true;
                    ChaosFlashOverlay.SkipPlatformChecksForTests = true;
                    ChaosGifCascadeOverlay.ManualFramesForTests = true;
                    ChaosGifCascadeOverlay.BeforeDecodeForTests = _ => decodeThread = Environment.CurrentManagedThreadId;
                    int credits = ConditioningControlPanel.Avalonia.Controls.ScrolllerCreditChip.HolderCount;
                    ChaosGifCascadeOverlay.Show(1, 2, 100, 3, 1);
                    Assert.True(RemoteFlashSource.ClipConsumer);
                    await ChaosGifCascadeOverlay.LastPick!;
                    fetchGate.SetResult(); await RemoteFlashSource.Prefetching;
                    Dispatcher.UIThread.RunJobs();
                    ChaosGifCascadeOverlay.Show(1, 2, 100, 3, 1);
                    await ChaosGifCascadeOverlay.LastPick!;
                    Dispatcher.UIThread.RunJobs();
                    var rain = Assert.IsType<ChaosGifCascadeOverlay>(ChaosGifCascadeOverlay.Active);
                    var image = Assert.IsType<Image>(Assert.Single(rain.Surface.Children));
                    Assert.Equal(credits + 1, ConditioningControlPanel.Avalonia.Controls.ScrolllerCreditChip.HolderCount);
                    Assert.False(Assert.Single(rain.Cascade.Fallers).Animated); // remote poster skips GIF file probes
                    await Decoded();
                    Assert.NotNull(image.Source);
                    Assert.NotEqual(uiThread, decodeThread);
                    Assert.Equal(0, starts); // Motion Off keeps the remote poster
                    s.MotionLevel = MotionLevel.Full;
                    ChaosGifCascadeOverlay.Show(1, 2, 100, 3, 1);
                    await ChaosGifCascadeOverlay.LastPick!;
                    Dispatcher.UIThread.RunJobs();
                    await Decoded();
                    Assert.Equal(1, starts);
                    Assert.Equal(RemoteFlashSource.ClipPath(entry.Url), startedPath);
                    PanicSurfaces.All.Single(x => x.Id == "gif-cascade").Stop(null);
                    Assert.Null(ChaosGifCascadeOverlay.Active);
                    Assert.Equal(credits, ConditioningControlPanel.Avalonia.Controls.ScrolllerCreditChip.HolderCount);
                    Assert.Empty(rain.Surface.Children);
                    await rain.PendingDecodes;
                    Dispatcher.UIThread.RunJobs();
                    Assert.Empty(rain.Surface.Children);
                }
                finally
                {
                    fetchGate.TrySetResult();
                    ChaosGifCascadeOverlay.CloseActive();
                    await RemoteFlashSource.Prefetching;
                    RemoteFlashSource.CleanupCache();
                    (RemoteFlashSource.Settings, RemoteFlashSource.Fetch, RemoteFlashSource.Download, RemoteFlashSource.ClipConsumer) =
                        (oldSettings, oldFetch, oldDownload, oldConsumer);
                    (s.MediaSource, s.RemoteMediaConsented, s.MotionLevel) = (oldSource, oldConsent, oldMotion);
                    CorePaths.EffectiveAssetsProvider = oldRoot;
                    ChaosGifCascadeOverlay.SkipPlatformChecksForTests = oldSkip;
                    ChaosFlashOverlay.SkipPlatformChecksForTests = oldFlashSkip;
                    ChaosGifCascadeOverlay.ManualFramesForTests = oldManual;
                    ChaosGifCascadeOverlay.BeforeDecodeForTests = oldBefore;
                    FlashClipPlayer.Create = oldFactory;
                }
            });
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class PlayerProbe : IDisposable
    {
        private readonly Action _disposed;
        public PlayerProbe(Action disposed) => _disposed = disposed;
        public void Dispose() => _disposed();
    }

    private static List<string> RemotePick(string root, string poster, string clip)
    {
        var settings = new AppSettings { MediaSource = "online", RemoteMediaConsented = true };
        var store = new ContentPackStore(() => root, () => settings, () => { }, tempDir: () => root);
        var packs = new PackMediaPool(ContentPackStore.ImageType, new Random(1), () => store);
        return ChaosGifCascadeOverlay.PickFiles(1, Array.Empty<string>(), packs, settings, 1,
            () => new RemoteFlashItem("https://example.invalid/clip.mp4", poster, clip));
    }

    [Theory]
    [InlineData("panic")]
    [InlineData("restart")]
    [InlineData("fall")]
    public async Task RemoteClipsRespectBudgetMotionAndTeardown(string ending)
    {
        var root = Directory.CreateTempSubdirectory("ccp-rain-clips-").FullName;
        var poster = Path.Combine(root, "poster.gif"); var path = Path.Combine(root, "clip.mp4");
        File.WriteAllBytes(poster, Convert.FromBase64String(TinyGif)); File.WriteAllBytes(path, new byte[] { 1 });
        try
        {
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (Application.Current is null)
                    global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                var oldFactory = FlashClipPlayer.Create; var oldMotion = CoreSettings.Current.MotionLevel;
                var oldSkip = ChaosGifCascadeOverlay.SkipPlatformChecksForTests;
                var oldFlashSkip = ChaosFlashOverlay.SkipPlatformChecksForTests;
                var oldManual = ChaosGifCascadeOverlay.ManualFramesForTests;
                var callbacks = new List<Action<global::Avalonia.Media.Imaging.Bitmap>>();
                int disposed = 0; int posterFirst = 0;
                using var frame = new global::Avalonia.Media.Imaging.Bitmap(poster);
                try
                {
                    ChaosGifCascadeOverlay.CloseActive();
                    CoreSettings.Current.MotionLevel = MotionLevel.Full;
                    ChaosGifCascadeOverlay.SkipPlatformChecksForTests = true;
                    ChaosFlashOverlay.SkipPlatformChecksForTests = true;
                    ChaosGifCascadeOverlay.ManualFramesForTests = true;
                    FlashClipPlayer.Create = (clip, _, _, show) =>
                    {
                        if (clip == path && ChaosGifCascadeOverlay.Active!.Surface.Children.OfType<Image>().Last().Source != null) posterFirst++;
                        callbacks.Add(show);
                        return new PlayerProbe(() => Interlocked.Increment(ref disposed));
                    };
                    var picks = RemotePick(root, poster, path);
                    void ShowRain() => ChaosGifCascadeOverlay.ShowWithFiles(picks, 2, 10, 100, 1, 1, 1);
                    ShowRain();
                    var rain = Assert.IsType<ChaosGifCascadeOverlay>(ChaosGifCascadeOverlay.Active);
                    await Decoded();
                    for (int i = 0; i < 3; i++) { rain.Cascade.Step(.51); await Decoded(); }
                    Assert.Equal(4, rain.Cascade.Fallers.Count);
                    Assert.Equal(3, rain.Cascade.AnimatedAlive);
                    Assert.Equal(3, callbacks.Count);
                    Assert.Equal(3, posterFirst);
                    var first = Assert.IsType<Image>(rain.Surface.Children[0]);
                    var still = first.Source;
                    Assert.NotNull(still);
                    callbacks[0](frame);
                    Assert.Same(frame, first.Source);
                    CoreSettings.Current.MotionLevel = MotionLevel.Off;
                    rain.Frame();
                    Assert.Same(still, first.Source);
                    callbacks[0](frame);
                    Assert.Same(still, first.Source);
                    CoreSettings.Current.MotionLevel = MotionLevel.Full;
                    callbacks[0](frame);
                    Assert.Same(frame, first.Source);
                    if (ending == "panic") PanicSurfaces.All.Single(x => x.Id == "gif-cascade").Stop(null);
                    else if (ending == "restart") ShowRain();
                    else rain.Cascade.Clear();
                    Assert.Null(first.Source);
                    Assert.Equal(ending == "restart" ? 1 : 0, rain.Cascade.AnimatedAlive);
                    callbacks[0](frame); // a late player frame must not restore the old image
                    Assert.Null(first.Source);
                    for (int i = 0; i < 200 && Volatile.Read(ref disposed) < 3; i++) await Task.Delay(10);
                    Assert.Equal(3, Volatile.Read(ref disposed));
                }
                finally
                {
                    ChaosGifCascadeOverlay.CloseActive();
                    if (ChaosGifCascadeOverlay.LastDecode is { } pending) await pending;
                    Dispatcher.UIThread.RunJobs();
                    for (int i = 0; i < 200 && FlashClipPlayer.TearingDown != 0; i++) await Task.Delay(10);
                    FlashClipPlayer.Create = oldFactory; CoreSettings.Current.MotionLevel = oldMotion;
                    ChaosGifCascadeOverlay.SkipPlatformChecksForTests = oldSkip;
                    ChaosFlashOverlay.SkipPlatformChecksForTests = oldFlashSkip;
                    ChaosGifCascadeOverlay.ManualFramesForTests = oldManual;
                }
            });
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemoteStillReturnsAnimationSlotWhenClipCannotStart(bool refused)
    {
        var root = Directory.CreateTempSubdirectory("ccp-rain-no-clip-").FullName;
        var poster = Path.Combine(root, "poster.gif"); var path = Path.Combine(root, "clip.mp4");
        File.WriteAllBytes(poster, Convert.FromBase64String(TinyGif));
        if (refused) File.WriteAllBytes(path, new byte[] { 1 });
        try
        {
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (Application.Current is null)
                    global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                var oldFactory = FlashClipPlayer.Create; var oldMotion = CoreSettings.Current.MotionLevel;
                var oldSkip = ChaosGifCascadeOverlay.SkipPlatformChecksForTests;
                var oldFlashSkip = ChaosFlashOverlay.SkipPlatformChecksForTests;
                var oldManual = ChaosGifCascadeOverlay.ManualFramesForTests;
                try
                {
                    ChaosGifCascadeOverlay.CloseActive(); CoreSettings.Current.MotionLevel = MotionLevel.Full;
                    ChaosGifCascadeOverlay.SkipPlatformChecksForTests = true; ChaosFlashOverlay.SkipPlatformChecksForTests = true;
                    ChaosGifCascadeOverlay.ManualFramesForTests = true;
                    FlashClipPlayer.Create = (_, _, _, _) => throw new InvalidOperationException("refused");
                    ChaosGifCascadeOverlay.ShowWithFiles(RemotePick(root, poster, path), 2, 10, 100, 1, 1, 1);
                    var rain = Assert.IsType<ChaosGifCascadeOverlay>(ChaosGifCascadeOverlay.Active);
                    Assert.Equal(1, rain.Cascade.AnimatedAlive);
                    await Decoded();
                    Assert.Equal(0, rain.Cascade.AnimatedAlive);
                    Assert.NotNull(Assert.IsType<Image>(Assert.Single(rain.Surface.Children)).Source);
                    rain.Cascade.Step(.51);
                    Assert.Equal(1, rain.Cascade.AnimatedAlive); // the returned slot can be reused
                    await Decoded();
                    Assert.Equal(0, rain.Cascade.AnimatedAlive);
                }
                finally
                {
                    ChaosGifCascadeOverlay.CloseActive();
                    FlashClipPlayer.Create = oldFactory; CoreSettings.Current.MotionLevel = oldMotion;
                    ChaosGifCascadeOverlay.SkipPlatformChecksForTests = oldSkip;
                    ChaosFlashOverlay.SkipPlatformChecksForTests = oldFlashSkip;
                    ChaosGifCascadeOverlay.ManualFramesForTests = oldManual;
                }
            });
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScrolllerCreditFollowsFallerAndPanic(bool panic)
    {
        var dir = Directory.CreateTempSubdirectory("ccp-rain-credit-").FullName;
        var path = Path.Combine(dir, "ccp_temp_remote_test.gif");
        File.WriteAllBytes(path, Convert.FromBase64String(TinyGif));
        try
        {
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (Application.Current is null)
                    global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                var oldRain = ChaosGifCascadeOverlay.SkipPlatformChecksForTests;
                var oldFlash = ChaosFlashOverlay.SkipPlatformChecksForTests;
                var oldManual = ChaosGifCascadeOverlay.ManualFramesForTests;
                try
                {
                    ChaosGifCascadeOverlay.CloseActive();
                    ChaosGifCascadeOverlay.SkipPlatformChecksForTests = true;
                    ChaosFlashOverlay.SkipPlatformChecksForTests = true;
                    ChaosGifCascadeOverlay.ManualFramesForTests = true;
                    int before = ConditioningControlPanel.Avalonia.Controls.ScrolllerCreditChip.HolderCount;
                    Show(path);
                    var rain = ChaosGifCascadeOverlay.Active!;
                    Assert.Equal(before + 1, ConditioningControlPanel.Avalonia.Controls.ScrolllerCreditChip.HolderCount);
                    if (panic) PanicSurfaces.All.Single(x => x.Id == "gif-cascade").Stop(null);
                    else rain.Cascade.Clear();
                    Assert.Equal(before, ConditioningControlPanel.Avalonia.Controls.ScrolllerCreditChip.HolderCount);
                    await rain.PendingDecodes;
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(before, ConditioningControlPanel.Avalonia.Controls.ScrolllerCreditChip.HolderCount);
                }
                finally
                {
                    ChaosGifCascadeOverlay.CloseActive();
                    ChaosGifCascadeOverlay.SkipPlatformChecksForTests = oldRain;
                    ChaosFlashOverlay.SkipPlatformChecksForTests = oldFlash;
                    ChaosGifCascadeOverlay.ManualFramesForTests = oldManual;
                }
            });
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void PackBatchRetriesDuplicatesAcrossShuffleCyclesAndCapsAtPoolSize()
    {
        var root = Directory.CreateTempSubdirectory("ccp-cascade-packs-").FullName;
        var dir = Directory.CreateDirectory(Path.Combine(root, ".packs", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "content")).FullName;
        var manifest = new InstalledPackManifest { PackId = "pack", PackGuid = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa" };
        for (int i = 0; i < 4; i++)
        {
            var name = $"{i}.enc";
            File.WriteAllBytes(Path.Combine(dir, name), PackEncryptionService.Encrypt(new byte[] { (byte)i }));
            manifest.Files.Add(new PackFileEntry { OriginalName = $"{i}.png", ObfuscatedName = name, FileType = "image", Extension = ".png" });
        }
        PackEncryptionService.SaveEncryptedManifest(Newtonsoft.Json.JsonConvert.SerializeObject(manifest), Path.Combine(Directory.GetParent(dir)!.FullName, ".manifest.enc"));
        var settings = new AppSettings();
        var store = new ContentPackStore(() => root, () => settings, () => { }, tempDir: () => Path.Combine(root, "temp"));
        try
        {
            for (int seed = 0; seed < 20; seed++)
            {
                var pool = new PackMediaPool(ContentPackStore.ImageType, new Random(seed), () => store);
                try
                {
                    Assert.NotNull(pool.TryDraw(0)); // leave the next batch crossing a cycle boundary
                    var batch = ChaosGifCascadeOverlay.PickFiles(20, Array.Empty<string>(), pool);
                    Assert.Equal(4, batch.Count);
                    Assert.Equal(4, batch.Select(p => File.ReadAllBytes(p)[0]).Distinct().Count());
                    Assert.Equal(5, pool.TempCount); // duplicate draws do not decrypt
                }
                finally { pool.CleanupTemps(); }
            }
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task RainsSpawnsAnimatesDrainsAndPanicClosesIt()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-gifcascade-").FullName;
        var gif = Path.Combine(dir, "tiny.gif");
        File.WriteAllBytes(gif, Convert.FromBase64String(TinyGif));
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var clock = new SteppedClock();
            ChaosGifCascadeOverlay? rain = null;
            ChaosGifCascadeOverlay? rain2 = null;   // the window opened after the run shutdown decodes too
            var oldClock = ChaosGifCascadeOverlay.Clock;
            var oldSkip = ChaosGifCascadeOverlay.SkipPlatformChecksForTests;
            var oldManual = ChaosGifCascadeOverlay.ManualFramesForTests;
            var oldMotion = CoreSettings.Current.MotionLevel;
            try
            {
                ChaosGifCascadeOverlay.CloseActive();
                ChaosGifCascadeOverlay.Clock = clock;
                CoreSettings.Current.MotionLevel = MotionLevel.Off;
                Show(gif);                                   // headless: no X11 compositor -> refuse, no window
                Assert.Null(ChaosGifCascadeOverlay.Active);
                Assert.True(ChaosGifCascadeOverlay.Refused);
                ChaosGifCascadeOverlay.CloseActive();        // clears Refused
                ChaosGifCascadeOverlay.SkipPlatformChecksForTests = true;
                ChaosGifCascadeOverlay.ManualFramesForTests = true;
                Show(gif);

                var w = rain = ChaosGifCascadeOverlay.Active!;
                Assert.NotNull(w);
                Assert.Equal(TimeSpan.Zero, w.FrameInterval);  // every composed frame, as WPF Rendering
                Assert.Equal(w.DesktopScaling, w.Scale);       // the factor SetOverrideRedirect sizes with
                Assert.True(w.IsVisible);
                Assert.True(ChaosGifCascadeOverlay.IsRaining);
                var video = ConditioningControlPanel.Avalonia.Views.Overlays.MandatoryVideoOverlay.Instance.Scheduler;
                try
                {
                    Assert.True(video.Trigger(path: gif));   // WPF VideoService :1916: held behind the rain
                    Assert.False(video.IsPlaying);           // the head wires CascadeIsRaining (review P2)
                }
                finally { video.ForceCleanup(); }
                clock.Advance(7);
                w.Frame();
                Assert.False(w.Cascade.Spawning);
                Assert.True(ChaosGifCascadeOverlay.IsRaining);
                ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3 });
                ChaosRunHost.Overlay!.FinishCountdown();
                ChaosRunHost.StopTimerForTests();
                ChaosMeta.State.LessonsComplete.Remove("blindfold");
                ChaosMeta.State.LessonProgress.Remove("blindfold");
                var spec = ChaosBubbleVariants.Build(ChaosBubbleVariants.All.First(), 1);
                ChaosRunHost.OnDefused(new ConditioningControlPanel.Services.AmbientBubble { Spec = spec });
                Assert.Equal(1, ChaosLessons.Progress("blindfold"));
                ChaosRunHost.ForceShutdown();
                Show(gif);
                w = rain2 = ChaosGifCascadeOverlay.Active!;
                var first = Assert.IsType<Image>(Assert.Single(w.Surface.Children));
                Assert.Equal(0.9, first.Opacity, 3);
                Assert.Equal(400, first.Width);
                await Decoded();
                Assert.NotNull(first.Source);
                Assert.True(w.Cascade.Fallers[0].Animated);   // a small gif inside the animated budget

                var src = first.Source;
                // WPF keeps local GIFs animating at Motion Off; only remote clips freeze.
                clock.Advance(0.1);
                w.Frame();
                Assert.NotSame(src, first.Source);
                src = first.Source;
                clock.Advance(0.6);                          // past the 598.8 ms spawn interval
                w.Frame();
                Assert.Equal(2, w.Surface.Children.Count);
                Assert.NotSame(src, first.Source);           // the gif stepped a frame

                for (int i = 0; i < 400 && ChaosGifCascadeOverlay.IsRaining; i++) { clock.Advance(0.1); w.Frame(); }
                Assert.False(ChaosGifCascadeOverlay.IsRaining);
                Assert.Empty(w.Surface.Children);
                Assert.True(w.IsHideGraceArmed);             // WPF keeps the empty window up 8 s, then hides

                Show(gif);                                   // a follow-up cascade reuses the window
                Assert.Same(w, ChaosGifCascadeOverlay.Active);
                Assert.False(w.IsHideGraceArmed);
                Assert.Single(w.Surface.Children);

                PanicSurfaces.All.Single(x => x.Id == "gif-cascade").Stop(null);
                Assert.Null(ChaosGifCascadeOverlay.Active);
                Assert.False(ChaosGifCascadeOverlay.IsRaining);
                Assert.False(w.IsVisible);
            }
            finally
            {
                ChaosRunHost.ForceShutdown();
                ChaosGifCascadeOverlay.CloseActive();
                if (rain != null) await rain.PendingDecodes;
                if (rain2 != null) await rain2.PendingDecodes;   // Windows keeps tiny.gif locked while one decodes
                Dispatcher.UIThread.RunJobs();
                ChaosGifCascadeOverlay.Clock = oldClock;
                ChaosGifCascadeOverlay.SkipPlatformChecksForTests = oldSkip;
                ChaosGifCascadeOverlay.ManualFramesForTests = oldManual;
                CoreSettings.Current.MotionLevel = oldMotion;
            }
        });
        Directory.Delete(dir, true);
    }

    [Fact]
    public async Task Live_bubble_detonation_fires_payload_with_global_duration_and_panic_cancels_pending_pick()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-rain-path-").FullName;
        Directory.CreateDirectory(Path.Combine(dir, "images"));
        File.WriteAllBytes(Path.Combine(dir, "images", "tiny.gif"), Convert.FromBase64String(TinyGif));
        try
        {
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (Application.Current is null)
                    global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                var clock = new SteppedClock();
                ChaosGifCascadeOverlay? rain = null;
                var previousAssets = CorePaths.EffectiveAssetsProvider;
                var previousFirer = EffectPayload.Firer;
                var previousDuration = EffectPayload.GlobalDurationMult;
                var previousAudio = CoreAudio.PlayOneShotProvider;
                try
                {
                    CorePaths.EffectiveAssetsProvider = () => dir;
                    EffectPayload.Firer = global::ConditioningControlPanel.Avalonia.App.FireChaosPayload;
                    EffectPayload.GlobalDurationMult = 2;
                    ChaosGifCascadeOverlay.SkipPlatformChecksForTests = true;
                    ChaosGifCascadeOverlay.ManualFramesForTests = true;
                    ChaosGifCascadeOverlay.Clock = clock;
                    ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3 });
                    ChaosRunHost.Overlay!.FinishCountdown();
                    ChaosRunHost.StopTimerForTests();
                    var bubble = BubbleOverlay.SpawnChaos(new EffectBubbleSpec
                    {
                        VariantId = "htlink", IsLive = true, FuseMs = 5000, SizePx = 200,
                        Payload = new GifCascadePayload { DurationMult = 9 }
                    });
                    // A real failed hold: no focus detonates on press, through the run callback.
                    var cues = new List<string>();
                    CoreAudio.PlayOneShotProvider = (path, _, _, _, _) => cues.Add(Path.GetFileNameWithoutExtension(path));
                    ChaosRunHost.State!.Focus = 0;
                    BubbleOverlay.Press(bubble, bubble.CenterX, bubble.CenterY);
                    Assert.Contains("fx_rain_start", cues); // detonation must preserve the htlink variant
                    Assert.NotNull(ChaosGifCascadeOverlay.LastPick);
                    await ChaosGifCascadeOverlay.LastPick!;
                    Dispatcher.UIThread.RunJobs();
                    var w = rain = ChaosGifCascadeOverlay.Active!;
                    Assert.NotNull(w);
                    Assert.True(ChaosGifCascadeOverlay.IsRaining);
                    var image = Assert.IsType<Image>(Assert.Single(w.Surface.Children));
                    Assert.Equal(GifCascadePayload.GIF_SIZE, image.Width);
                    Assert.Equal(GifCascadePayload.OPACITY, image.Opacity);
                    Assert.Equal(GifCascadePayload.START_SCALE, w.Cascade.StartScale);
                    Assert.Equal(GifCascadePayload.FALL_SPEED, w.Cascade.FallSpeed);
                    await Decoded();
                    Assert.NotNull(image.Source);
                    // 6 * global 2 = 12 seconds, ignoring the per-instance multiplier as WPF does.
                    for (int i = 0; i < 61; i++) { clock.Advance(0.1); w.Frame(); }
                    Assert.True(w.Cascade.Spawning);
                    for (int i = 0; i < 60; i++) { clock.Advance(0.1); w.Frame(); }
                    Assert.False(w.Cascade.Spawning);
                    Assert.NotEmpty(w.Cascade.Fallers);
                    ChaosRunHost.ForceShutdown();
                    Assert.Null(ChaosGifCascadeOverlay.Active);

                    // End/panic must also invalidate a pool pick whose UI continuation has not run.
                    new GifCascadePayload().Fire();
                    var pending = ChaosGifCascadeOverlay.LastPick!;
                    PanicSurfaces.All.Single(x => x.Id == "gif-cascade").Stop(null);
                    await pending;
                    Dispatcher.UIThread.RunJobs();
                    Assert.Null(ChaosGifCascadeOverlay.Active);
                }
                finally
                {
                    try
                    {
                        ChaosRunHost.ForceShutdown();
                        ChaosGifCascadeOverlay.CloseActive();
                        if (rain != null) await rain.PendingDecodes;
                        Dispatcher.UIThread.RunJobs();
                        ChaosGifCascadeOverlay.Clock = TimeProvider.System;
                        ChaosGifCascadeOverlay.SkipPlatformChecksForTests = false;
                        ChaosGifCascadeOverlay.ManualFramesForTests = false;
                    }
                    finally
                    {
                        CorePaths.EffectiveAssetsProvider = previousAssets;
                        EffectPayload.Firer = previousFirer;
                        EffectPayload.GlobalDurationMult = previousDuration;
                        CoreAudio.PlayOneShotProvider = previousAudio;
                    }
                }
            });
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Heavy_detonations_are_dropped_during_pick_grace_and_real_rain_then_reset_on_shutdown()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var now = DateTime.UtcNow;
            var previousClock = BubbleOverlay.Field.Clock;
            BubbleOverlay.Field.Clock = () => now;
            int fired = 0;
            var previousFirer = EffectPayload.Firer;
            EffectPayload.Firer = _ => fired++;
            void Detonate(EffectPayload payload) =>
                ChaosRunHost.FirePayloadForDetonation(new EffectBubbleSpec { Payload = payload });
            try
            {
                ChaosRunHost.ForceShutdown();
                Detonate(new GifCascadePayload());
                Detonate(new GifCascadePayload());
                Detonate(new VideoPayload());
                Assert.Equal(1, fired);
                Detonate(new FlashPayload());
                Assert.Equal(2, fired); // light effects still fire
                now = now.AddSeconds(10.9);
                Detonate(new GifCascadePayload());
                Assert.Equal(2, fired);
                now = now.AddSeconds(0.2);
                ChaosGifCascadeOverlay.SkipPlatformChecksForTests = true;
                ChaosGifCascadeOverlay.ManualFramesForTests = true;
                Show("missing.gif"); // decoding may fail, but the faller is still real rain
                Detonate(new GifCascadePayload());
                Assert.Equal(2, fired);
                ChaosGifCascadeOverlay.CloseActive();
                Detonate(new GifCascadePayload());
                Assert.Equal(3, fired);
                ChaosRunHost.ForceShutdown();
                Detonate(new GifCascadePayload());
                Assert.Equal(4, fired);
            }
            finally
            {
                BubbleOverlay.Field.Clock = previousClock;
                EffectPayload.Firer = previousFirer;
                ChaosRunHost.ForceShutdown();
                ChaosGifCascadeOverlay.SkipPlatformChecksForTests = false;
                ChaosGifCascadeOverlay.ManualFramesForTests = false;
            }
            return Task.CompletedTask;
        });
    }

    // WPF ChaosModeService.cs:2321-2337: sound is chosen by variant and never plays for a dropped rain.
    [Theory]
    [InlineData("htlink", true)]
    [InlineData("other", false)]
    public async Task Rain_stinger_uses_variant_and_only_plays_after_heavy_gate_accepts(string variant, bool sounds)
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var now = DateTime.UtcNow;
            var previousClock = BubbleOverlay.Field.Clock;
            BubbleOverlay.Field.Clock = () => now;
            var previousFirer = EffectPayload.Firer;
            var previousAudio = CoreAudio.PlayOneShotProvider;
            var previousVolume = CoreSettings.Current.MasterVolume;
            CoreSettings.Current.MasterVolume = 100;
            var events = new List<(string Key, float Volume)>();
            CoreAudio.PlayOneShotProvider = (path, volume, _, _, _) =>
                events.Add((Path.GetFileNameWithoutExtension(path), volume));
            EffectPayload.Firer = _ => events.Add(("fire", 0f));
            var spec = new EffectBubbleSpec { VariantId = variant, Payload = new GifCascadePayload() };
            var expected = sounds
                ? new[] { ("fx_rain_start", 0.45f), ("fire", 0f) }
                : new[] { ("fire", 0f) };
            try
            {
                ChaosRunHost.ForceShutdown();
                ChaosRunHost.FirePayloadForDetonation(spec);
                Assert.Equal(expected, events); // accepted: variant sound at 0.45, then payload
                ChaosRunHost.FirePayloadForDetonation(spec);
                Assert.Equal(expected, events); // dropped: neither sound nor payload
                now = now.AddSeconds(11.1);
                ChaosRunHost.FirePayloadForDetonation(spec);
                Assert.Equal(expected.Concat(expected), events);
            }
            finally
            {
                BubbleOverlay.Field.Clock = previousClock;
                EffectPayload.Firer = previousFirer;
                CoreAudio.PlayOneShotProvider = previousAudio;
                CoreSettings.Current.MasterVolume = previousVolume;
                ChaosRunHost.ForceShutdown();
            }
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData("heavy")]
    [InlineData("htlink")]
    [InlineData("other")]
    public async Task Frozen_clock_cases_restore_the_callers_clock(string testCase)
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            var previousClock = BubbleOverlay.Field.Clock;
            Func<DateTime> sentinel = () => DateTime.UnixEpoch;
            BubbleOverlay.Field.Clock = sentinel;
            try
            {
                if (testCase == "heavy")
                    await Heavy_detonations_are_dropped_during_pick_grace_and_real_rain_then_reset_on_shutdown();
                else
                    await Rain_stinger_uses_variant_and_only_plays_after_heavy_gate_accepts(testCase, testCase == "htlink");
                Assert.Same(sentinel, BubbleOverlay.Field.Clock);
            }
            finally { BubbleOverlay.Field.Clock = previousClock; }
        });
    }

    [Fact]
    public async Task Teardown_waits_for_older_decode_even_after_newest_decode_finishes()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-rain-readers-").FullName;
        var gif = Path.Combine(dir, "tiny.gif");
        File.WriteAllBytes(gif, Convert.FromBase64String(TinyGif));
        try
        {
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (Application.Current is null)
                    global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                using var release = new ManualResetEventSlim();
                var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                int readers = 0;
                ChaosGifCascadeOverlay? rain = null;
                Task? first = null;
                try
                {
                    ChaosGifCascadeOverlay.CloseActive();
                    ChaosGifCascadeOverlay.SkipPlatformChecksForTests = true;
                    ChaosGifCascadeOverlay.ManualFramesForTests = true;
                    ChaosGifCascadeOverlay.BeforeDecodeForTests = path =>
                    {
                        if (Interlocked.Increment(ref readers) != 1) return;
                        using var stream = File.OpenRead(path);
                        reading.SetResult();
                        release.Wait(); // hold a real reader, as the Windows CI failure did
                    };
                    Show(gif);
                    rain = ChaosGifCascadeOverlay.Active!;
                    first = ChaosGifCascadeOverlay.LastDecode!;
                    await reading.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    Show(gif); // restart removes the first faller while its decode still reads
                    await Decoded();
                    Assert.False(first.IsCompleted);
                    var pending = rain.PendingDecodes;
                    Assert.False(pending.IsCompleted); // newest alone is insufficient
                    ChaosGifCascadeOverlay.CloseActive();
                    Assert.Null(ChaosGifCascadeOverlay.Active); // panic still closes immediately
                    Assert.False(pending.IsCompleted);
                    release.Set();
                    await pending;
                    Dispatcher.UIThread.RunJobs(); // dispose late frames for removed fallers
                    using var exclusive = File.Open(gif, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                }
                finally
                {
                    release.Set();
                    ChaosGifCascadeOverlay.CloseActive();
                    if (first != null) await first;
                    if (rain != null) await rain.PendingDecodes;
                    Dispatcher.UIThread.RunJobs();
                    ChaosGifCascadeOverlay.BeforeDecodeForTests = null;
                    ChaosGifCascadeOverlay.SkipPlatformChecksForTests = false;
                    ChaosGifCascadeOverlay.ManualFramesForTests = false;
                }
            });
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("live")]
    [InlineData("heavy")]
    [InlineData("htlink")]
    [InlineData("other")]
    public async Task Nested_cases_restore_the_callers_providers_duration_and_volume(string testCase)
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var previous = (CorePaths.EffectiveAssetsProvider, EffectPayload.Firer,
                EffectPayload.GlobalDurationMult, CoreAudio.PlayOneShotProvider, CoreSettings.Current.MasterVolume);
            Func<string> assets = () => Path.Combine(TestUserDataProfile.Root, "sentinel-assets");
            Action<EffectPayload> firer = _ => { };
            CorePaths.EffectiveAssetsProvider = assets;
            EffectPayload.Firer = firer;
            EffectPayload.GlobalDurationMult = 1.25;
            CoreAudio.PlayOneShotProvider = (_, _, _, _, _) => { };
            var audio = CoreAudio.PlayOneShotProvider;
            CoreSettings.Current.MasterVolume = 37;
            try
            {
                if (testCase == "live")
                    await Live_bubble_detonation_fires_payload_with_global_duration_and_panic_cancels_pending_pick();
                else if (testCase == "heavy")
                    await Heavy_detonations_are_dropped_during_pick_grace_and_real_rain_then_reset_on_shutdown();
                else
                    await Rain_stinger_uses_variant_and_only_plays_after_heavy_gate_accepts(testCase, testCase == "htlink");
                Assert.Same(assets, CorePaths.EffectiveAssetsProvider);
                Assert.Same(firer, EffectPayload.Firer);
                Assert.Equal(1.25, EffectPayload.GlobalDurationMult);
                Assert.Same(audio, CoreAudio.PlayOneShotProvider);
                Assert.Equal(37, CoreSettings.Current.MasterVolume);
            }
            finally
            {
                (CorePaths.EffectiveAssetsProvider, EffectPayload.Firer, EffectPayload.GlobalDurationMult,
                    CoreAudio.PlayOneShotProvider, CoreSettings.Current.MasterVolume) = previous;
            }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task EligibleLocalGifKeepsItsSlotUntilDespawn(bool failedDecode) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var skip = ChaosGifCascadeOverlay.SkipPlatformChecksForTests;
        var manual = ChaosGifCascadeOverlay.ManualFramesForTests;
        var previousClock = ChaosGifCascadeOverlay.Clock;
        var clock = new SteppedClock();
        var dir = Directory.CreateTempSubdirectory("ccp-gif-budget-").FullName;
        var gif = Path.Combine(dir, "local.gif");
        // A single-frame GIF still qualifies for a slot, like a local GIF that fails to decode.
        const string oneFrameGif = "R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7";
        try
        {
            File.WriteAllBytes(gif, failedDecode ? System.Text.Encoding.ASCII.GetBytes("not a gif") : Convert.FromBase64String(oneFrameGif));
            ChaosGifCascadeOverlay.CloseActive();
            ChaosGifCascadeOverlay.Clock = clock;
            ChaosGifCascadeOverlay.SkipPlatformChecksForTests = true;
            ChaosGifCascadeOverlay.ManualFramesForTests = true;
            Show(gif);
            var w = ChaosGifCascadeOverlay.Active!;
            for (var i = 0; i < GifCascade.MaxAnimated; i++)
            {
                if (i > 0) { clock.Advance(0.6); w.Frame(); }
                Assert.Equal(i + 1, w.Cascade.Fallers.Count);
                await Decoded();
                Assert.True(w.Cascade.Fallers[i].Animated);
                Assert.Equal(i + 1, w.Cascade.AnimatedAlive);
                var image = Assert.IsType<Image>(w.Surface.Children[i]);
                if (failedDecode) Assert.Null(image.Source); else Assert.NotNull(image.Source);
            }

            // Three reservations make the next valid animated GIF fall as a still.
            File.WriteAllBytes(gif, Convert.FromBase64String(TinyGif));
            clock.Advance(0.6);
            w.Frame();
            var capped = w.Cascade.Fallers[3];
            Assert.False(capped.Animated);
            Assert.Equal(GifCascade.MaxAnimated, w.Cascade.AnimatedAlive);
            await Decoded();
            var still = Assert.IsType<Image>(w.Surface.Children[3]);
            var stillSource = Assert.IsAssignableFrom<global::Avalonia.Media.IImage>(still.Source);
            clock.Advance(0.1);
            w.Frame();
            Assert.Same(stillSource, still.Source);

            // A slot comes back when the original faller leaves, so the next GIF animates.
            var first = w.Cascade.Fallers[0];
            first.Y = w.Height + w.Cascade.Size + 1;
            clock.Advance(0.1);
            w.Frame();
            Assert.DoesNotContain(first, w.Cascade.Fallers);
            Assert.Equal(GifCascade.MaxAnimated - 1, w.Cascade.AnimatedAlive);
            clock.Advance(0.6);
            w.Frame();
            Assert.True(w.Cascade.Fallers[^1].Animated);
            Assert.Equal(GifCascade.MaxAnimated, w.Cascade.AnimatedAlive);
            await Decoded();
            var animated = Assert.IsType<Image>(w.Surface.Children[^1]);
            var animatedSource = Assert.IsAssignableFrom<global::Avalonia.Media.IImage>(animated.Source);
            clock.Advance(0.1);
            w.Frame();
            Assert.NotSame(animatedSource, animated.Source);
            Assert.Same(stillSource, still.Source);
        }
        finally
        {
            ChaosGifCascadeOverlay.CloseActive();
            ChaosGifCascadeOverlay.Clock = previousClock;
            ChaosGifCascadeOverlay.SkipPlatformChecksForTests = skip;
            ChaosGifCascadeOverlay.ManualFramesForTests = manual;
            Directory.Delete(dir, true);
        }
    });

    [Fact]
    public async Task CascadeTestsRestoreStateBeforeTheNextTest()
    {
        var skip = ChaosGifCascadeOverlay.SkipPlatformChecksForTests;
        var manual = ChaosGifCascadeOverlay.ManualFramesForTests;
        var motion = CoreSettings.Current.MotionLevel;
        try
        {
            ChaosGifCascadeOverlay.SkipPlatformChecksForTests = false;
            ChaosGifCascadeOverlay.ManualFramesForTests = false;
            CoreSettings.Current.MotionLevel = MotionLevel.Reduced;
            // Direct calls keep both cases inside one isolation hook, exposing order-dependent leaks.
            await EligibleLocalGifKeepsItsSlotUntilDespawn(failedDecode: true);
            Assert.False(ChaosGifCascadeOverlay.SkipPlatformChecksForTests);
            Assert.False(ChaosGifCascadeOverlay.ManualFramesForTests);
            await RainsSpawnsAnimatesDrainsAndPanicClosesIt();
            Assert.False(ChaosGifCascadeOverlay.SkipPlatformChecksForTests);
            Assert.False(ChaosGifCascadeOverlay.ManualFramesForTests);
            Assert.Equal(MotionLevel.Reduced, CoreSettings.Current.MotionLevel);
        }
        finally
        {
            ChaosGifCascadeOverlay.SkipPlatformChecksForTests = skip;
            ChaosGifCascadeOverlay.ManualFramesForTests = manual;
            CoreSettings.Current.MotionLevel = motion;
        }
    }

    [Fact]
    public Task AFailedAnimatedDecodeKeepsItsSlotUntilDespawn() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var broken = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".gif");
        File.WriteAllText(broken, "not a gif");
        var oldSkip = ChaosGifCascadeOverlay.SkipPlatformChecksForTests;
        var oldManual = ChaosGifCascadeOverlay.ManualFramesForTests;
        try
        {
            ChaosGifCascadeOverlay.CloseActive();
            ChaosGifCascadeOverlay.SkipPlatformChecksForTests = true;
            ChaosGifCascadeOverlay.ManualFramesForTests = true;
            Show(broken);
            var w = ChaosGifCascadeOverlay.Active!;
            Assert.Equal(1, w.Cascade.AnimatedAlive);
            await Decoded();
            // WPF: a local GIF keeps its slot until despawn; ReleaseSlotIfStill is for remote clips only.
            Assert.Equal(1, w.Cascade.AnimatedAlive);
            Assert.True(w.Cascade.CanAnimate(true, 1));
        }
        finally
        {
            ChaosGifCascadeOverlay.CloseActive();
            ChaosGifCascadeOverlay.SkipPlatformChecksForTests = oldSkip;
            ChaosGifCascadeOverlay.ManualFramesForTests = oldManual;
            File.Delete(broken);
        }
    });

    [Fact]
    public Task TestsRestoreOverridesBeforeTheNextTestRuns() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var motion = CoreSettings.Current.MotionLevel;
        try
        {
            await AFailedAnimatedDecodeKeepsItsSlotUntilDespawn();
            Assert.False(ChaosGifCascadeOverlay.SkipPlatformChecksForTests);
            Assert.False(ChaosGifCascadeOverlay.ManualFramesForTests);
            CoreSettings.Current.MotionLevel = MotionLevel.Reduced;
            await RainsSpawnsAnimatesDrainsAndPanicClosesIt();
            Assert.Equal(MotionLevel.Reduced, CoreSettings.Current.MotionLevel);
            Assert.False(ChaosGifCascadeOverlay.SkipPlatformChecksForTests);
            Assert.False(ChaosGifCascadeOverlay.ManualFramesForTests);
        }
        finally { CoreSettings.Current.MotionLevel = motion; }
    });

    // Restack b192 (#4003 #4012): WPF AnimatedWebp decode bounds, timing, gate and cancellation.
    [Theory]
    [InlineData(4, 40, 400, 60)]       // 120 frames, 96-frame ceiling samples every second frame
    [InlineData(400, 40, 400, 30)]   // 24 MiB at 400x400 samples every fourth frame
    [InlineData(4, 200, 400, 86)]    // 600 frames, stride 7 under the 96-frame budget
    [InlineData(4, 340, 400, 86)]    // The 420 undecoded frames cannot thin out the first 600.
    [InlineData(1290, 40, 100, 60)]  // budget uses display size, not the larger source
    public async Task AnimatedCascadeDecodeRespectsWpfFrameAndMemoryBudgets(int size, int repeats, int pixels, int expected)
    {
        var path = Path.Combine(Path.GetTempPath(), "ccp-cascade-" + Guid.NewGuid().ToString("N") + ".gif");
        File.WriteAllBytes(path, BuildGif(size, repeats));
        try
        {
            await AvaloniaTestDispatcher.RunAsync(() =>
            {
                if (Application.Current is null)
                    global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                var (frames, _) = ChaosGifCascadeOverlay.Decode(path, pixels, true);
                try { Assert.Equal(expected, frames.Count); }
                finally { foreach (var frame in frames) frame.Dispose(); }
                return Task.CompletedTask;
            });
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task OversizedAnimatedCascadeFallsBackToOneStill()
    {
        var path = Path.Combine(Path.GetTempPath(), "ccp-cascade-large-" + Guid.NewGuid().ToString("N") + ".gif");
        File.WriteAllBytes(path, BuildGif(4097, 1));
        try
        {
            await AvaloniaTestDispatcher.RunAsync(() =>
            {
                if (Application.Current is null)
                    global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                var (frames, _) = ChaosGifCascadeOverlay.Decode(path, 400, true);
                try { Assert.Single(frames); }
                finally { foreach (var frame in frames) frame.Dispose(); }
                return Task.CompletedTask;
            });
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(1, 3, 9, 0, 60)]
    [InlineData(40, 3, 9, 0, 120)] // 120 frames, every second kept
    [InlineData(1, 1, 1, 0, 10)]  // valid 10 ms kept frames preserved
    [InlineData(1, 0, 0, 0, 100)] // corrupt 0 ms frames fall back to 100 ms
    public async Task CascadeUsesAverageKeptFrameDuration(int repeats, byte first, byte second, byte third, int expectedMs)
    {
        var data = BuildGif(4, repeats);
        var controls = Enumerable.Range(0, data.Length - 7)
            .Where(i => data[i] == 0x21 && data[i + 1] == 0xF9 && data[i + 2] == 0x04).ToArray();
        byte[] delays = { first, second, third }; // GIF delays are hundredths of a second
        for (int i = 0; i < controls.Length; i++) { data[controls[i] + 4] = delays[i % 3]; data[controls[i] + 5] = 0; }
        var path = Path.Combine(Path.GetTempPath(), "ccp-cascade-timing-" + Guid.NewGuid().ToString("N") + ".gif");
        File.WriteAllBytes(path, data);
        try
        {
            await AvaloniaTestDispatcher.RunAsync(() =>
            {
                if (Application.Current is null)
                    global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                var (frames, delay) = ChaosGifCascadeOverlay.Decode(path, 400, true);
                try { Assert.True(frames.Count > 1); Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), delay); }
                finally { foreach (var frame in frames) frame.Dispose(); }
                return Task.CompletedTask;
            });
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task StridedCascadeTimingUsesOnlyRetainedFrames()
    {
        var data = BuildGif(4, 40); // 120 frames: the 96-frame limit keeps even indices
        var controls = Enumerable.Range(0, data.Length - 7)
            .Where(i => data[i] == 0x21 && data[i + 1] == 0xF9 && data[i + 2] == 0x04).ToArray();
        for (int i = 0; i < controls.Length; i++)
        {
            data[controls[i] + 4] = (byte)(i % 2 == 0 ? 3 : 9); // 30 ms kept, 90 ms skipped
            data[controls[i] + 5] = 0;
        }
        var path = Path.Combine(Path.GetTempPath(), "ccp-cascade-stride-" + Guid.NewGuid().ToString("N") + ".gif");
        File.WriteAllBytes(path, data);
        try
        {
            await AvaloniaTestDispatcher.RunAsync(() =>
            {
                if (Application.Current is null)
                    global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                var (frames, delay) = ChaosGifCascadeOverlay.Decode(path, 400, true);
                try { Assert.Equal(60, frames.Count); Assert.Equal(TimeSpan.FromMilliseconds(60), delay); }
                finally { foreach (var frame in frames) frame.Dispose(); }
                return Task.CompletedTask;
            });
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(false, "panic")]
    [InlineData(true, "panic")]
    [InlineData(false, "fall")]
    [InlineData(true, "fall")]
    [InlineData(false, "restart")]
    [InlineData(true, "restart")]
    public async Task RemovedFallersCancelQueuedDecodes(bool animated, string ending)
    {
        const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";
        var dir = Directory.CreateTempSubdirectory("ccp-cascade-cancel-").FullName;
        var path = Path.Combine(dir, animated ? "clip.gif" : "still.png");
        File.WriteAllBytes(path, Convert.FromBase64String(animated ? TinyGif : png));
        try
        {
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (Application.Current is null)
                    global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                var previousSkip = ChaosGifCascadeOverlay.SkipPlatformChecksForTests;
                var previousManual = ChaosGifCascadeOverlay.ManualFramesForTests;
                using var entered = new CountdownEvent(2);
                using var release = new ManualResetEventSlim();
                Task Hold() => Task.Factory.StartNew(() => SpiralOverlay.RunGatedDecode(() =>
                {
                    entered.Signal(); release.Wait(); return 0;
                }), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                var holder1 = Hold(); var holder2 = Hold();
                var queued = new System.Collections.Generic.List<Task>();
                try
                {
                    Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
                    ChaosGifCascadeOverlay.SkipPlatformChecksForTests = true;
                    ChaosGifCascadeOverlay.ManualFramesForTests = true;
                    void ShowShort() => ChaosGifCascadeOverlay.ShowWithFiles(new() { path }, 1.67, 1, 400, 30, 0.9, 0.45);
                    ShowShort();
                    var w = Assert.IsType<ChaosGifCascadeOverlay>(ChaosGifCascadeOverlay.Active);
                    queued.Add(ChaosGifCascadeOverlay.LastDecode!);
                    w.Cascade.Step(0.65); // second faller, both decodes waiting for the held permits
                    queued.Add(ChaosGifCascadeOverlay.LastDecode!);
                    Assert.NotSame(queued[0], queued[1]);
                    Assert.Equal(2, w.Cascade.Fallers.Count);
                    await Task.Delay(200);
                    Assert.All(queued, t => Assert.False(t.IsCompleted));

                    if (ending == "panic") PanicSurfaces.All.Single(x => x.Id == "gif-cascade").Stop(null);
                    else if (ending == "fall")
                    {
                        for (int i = 0; i < 100 && w.Cascade.IsRaining; i++) w.Cascade.Step(0.1);
                        Assert.False(w.Cascade.IsRaining);
                    }
                    else ShowShort(); // restart clears the old fallers before creating a new one

                    await Task.WhenAll(queued).WaitAsync(TimeSpan.FromSeconds(5)); // no permit has been released
                    Dispatcher.UIThread.RunJobs();
                    if (ending != "restart") ShowShort();
                    var next = ChaosGifCascadeOverlay.LastDecode!;
                    queued.Add(next);
                    await Task.Delay(100);
                    Assert.False(next.IsCompleted); // the new faller is still allowed to wait and decode
                    release.Set();
                    await Task.WhenAll(holder1, holder2, next).WaitAsync(TimeSpan.FromSeconds(10));
                    Dispatcher.UIThread.RunJobs();
                    var live = Assert.IsType<ChaosGifCascadeOverlay>(ChaosGifCascadeOverlay.Active);
                    Assert.NotNull(Assert.IsType<Image>(Assert.Single(live.Surface.Children)).Source);
                }
                finally
                {
                    ChaosGifCascadeOverlay.CloseActive();
                    release.Set();
                    await Task.WhenAll(holder1, holder2);
                    if (queued.Count > 0) await Task.WhenAll(queued).WaitAsync(TimeSpan.FromSeconds(10));
                    Dispatcher.UIThread.RunJobs();
                    ChaosGifCascadeOverlay.SkipPlatformChecksForTests = previousSkip;
                    ChaosGifCascadeOverlay.ManualFramesForTests = previousManual;
                }
            });
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CascadeDecodeWaitsForTheSharedTwoPermitGate(bool animated)
    {
        var path = Path.Combine(Path.GetTempPath(), "ccp-cascade-gate-" + Guid.NewGuid().ToString("N") + ".gif");
        File.WriteAllBytes(path, Convert.FromBase64String(TinyGif));
        try
        {
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (Application.Current is null)
                    global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                using var entered = new CountdownEvent(2);
                using var release = new ManualResetEventSlim();
                using var started = new ManualResetEventSlim();
                Task Hold() => Task.Factory.StartNew(() => SpiralOverlay.RunGatedDecode(() =>
                {
                    entered.Signal(); release.Wait(); return 0;
                }), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                var first = Hold(); var second = Hold();
                Task<(System.Collections.Generic.List<global::Avalonia.Media.Imaging.Bitmap> Frames, TimeSpan Delay)>? decode = null;
                try
                {
                    Assert.True(entered.Wait(TimeSpan.FromSeconds(10)), "two decodes should enter the gate");
                    decode = Task.Factory.StartNew(() =>
                    {
                        started.Set();
                        return ChaosGifCascadeOverlay.Decode(path, 400, animated);
                    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                    Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
                    Assert.False(decode.Wait(TimeSpan.FromMilliseconds(300)), "a third decode must wait");
                }
                finally
                {
                    release.Set();
                    await Task.WhenAll(first, second);
                    if (decode != null)
                    {
                        var result = await decode;
                        foreach (var frame in result.Frames) frame.Dispose();
                    }
                }
            });
        }
        finally { File.Delete(path); }
    }

    internal static byte[] BuildGif(int size, int repeats)
    {
        var data = Convert.FromBase64String(TinyGif);
        data[6] = (byte)size; data[7] = (byte)(size >> 8);
        data[8] = (byte)size; data[9] = (byte)(size >> 8);
        int firstFrame = Enumerable.Range(0, data.Length - 2)
            .First(i => data[i] == 0x21 && data[i + 1] == 0xF9 && data[i + 2] == 0x04);
        using var result = new MemoryStream();
        result.Write(data, 0, firstFrame);
        for (int i = 0; i < repeats; i++) result.Write(data, firstFrame, data.Length - firstFrame - 1);
        result.WriteByte(0x3B);
        return result.ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClosingCancelsPendingImagePick(bool initialConsumer)
    {
        var dir = Directory.CreateTempSubdirectory("ccp-rain-close-").FullName;
        var gif = Path.Combine(dir, "tiny.gif");
        File.WriteAllBytes(gif, Convert.FromBase64String(TinyGif));
        try
        {
            AvaloniaTestDispatcher.Run(() =>
            {
                if (Application.Current is null)
                    AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                var originalConsumer = RemoteFlashSource.ClipConsumer;
                var oldSettings = RemoteFlashSource.Settings;
                var oldFetch = RemoteFlashSource.Fetch;
                try
                {
                    // Keep this test off the network and prove its own pending prefetch is settled.
                    RemoteFlashSource.CleanupCache();
                    RemoteFlashSource.Prefetching.GetAwaiter().GetResult();
                    RemoteFlashSource.ClipConsumer = initialConsumer;
                    RemoteFlashSource.Settings = () => new AppSettings { MediaSource = "online", RemoteMediaConsented = true };
                    int fetches = 0;
                    RemoteFlashSource.Fetch = async ct =>
                    {
                        Interlocked.Increment(ref fetches);
                        await Task.Delay(Timeout.Infinite, ct);
                        return (new List<FypAssetManifest.Entry>(), (string?)null);
                    };
                    var oldConsumer = RemoteFlashSource.ClipConsumer;
                    var oldPicker = ChaosGifCascadeOverlay.PickForTests;
                    var oldSkip = ChaosGifCascadeOverlay.SkipPlatformChecksForTests;
                    var oldManual = ChaosGifCascadeOverlay.ManualFramesForTests;
                    ChaosGifCascadeOverlay.CloseActive();
                    ChaosGifCascadeOverlay.SkipPlatformChecksForTests = true;
                    ChaosGifCascadeOverlay.ManualFramesForTests = true;
                    ChaosGifCascadeOverlay.PickForTests = (_, _) => new() { gif };
                    try
                    {
                        ChaosGifCascadeOverlay.Show(1, 3, 400, 3.6, 0.9, 0.45);
                        ChaosGifCascadeOverlay.LastPick!.GetAwaiter().GetResult();
                        // The pick has posted the show, but it has not run on the UI thread.
                        ChaosGifCascadeOverlay.CloseActive();
                        Dispatcher.UIThread.RunJobs();
                        Assert.Null(ChaosGifCascadeOverlay.Active);
                    }
                    finally
                    {
                        ChaosGifCascadeOverlay.CloseActive();
                        try
                        {
                            RemoteFlashSource.CleanupCache();
                            RemoteFlashSource.Prefetching.GetAwaiter().GetResult();
                        }
                        finally
                        {
                            RemoteFlashSource.ClipConsumer = oldConsumer;
                            ChaosGifCascadeOverlay.PickForTests = oldPicker;
                            ChaosGifCascadeOverlay.SkipPlatformChecksForTests = oldSkip;
                            ChaosGifCascadeOverlay.ManualFramesForTests = oldManual;
                        }
                    }
                    Assert.Equal(initialConsumer, RemoteFlashSource.ClipConsumer);
                    Assert.True(RemoteFlashSource.Prefetching.IsCompleted);
                    Assert.True(Volatile.Read(ref fetches) > 0);
                    Assert.Equal(0, RemoteFlashSource.ReadyCount);
                }
                finally
                {
                    RemoteFlashSource.CleanupCache();
                    RemoteFlashSource.Prefetching.GetAwaiter().GetResult();
                    RemoteFlashSource.Settings = oldSettings;
                    RemoteFlashSource.Fetch = oldFetch;
                    RemoteFlashSource.ClipConsumer = originalConsumer;
                }
            });
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void WebpAnimationFlagDistinguishesStillsAndMissingFiles()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".webp");
        try
        {
            var head = new byte[21];
            System.Text.Encoding.ASCII.GetBytes("RIFF").CopyTo(head, 0);
            System.Text.Encoding.ASCII.GetBytes("WEBPVP8X").CopyTo(head, 8);
            File.WriteAllBytes(path, head);
            Assert.False(ChaosGifCascadeOverlay.IsAnimatedWebp(path));
            head[20] = 2;
            File.WriteAllBytes(path, head);
            Assert.True(ChaosGifCascadeOverlay.IsAnimatedWebp(path));
            head[0] = 0;
            File.WriteAllBytes(path, head);
            Assert.False(ChaosGifCascadeOverlay.IsAnimatedWebp(path));
        }
        finally { File.Delete(path); }
        Assert.False(ChaosGifCascadeOverlay.IsAnimatedWebp(path));
    }

    [Fact]
    public async Task WebpFallersReserveSlotsOnlyForAnimatedImages()
    {
        // Valid 2x2 still and two-frame animated WebPs. Replace the file only after each decode
        // completes, so every spawn picks deterministically without racing the background reader.
        const string still = "UklGRjwAAABXRUJQVlA4IDAAAADQAQCdASoCAAIAAUAmJaACdLoB+AADsAD+8ut//NgVzXPv9//S4P0uD9Lg/9KQAAA=";
        const string animated = "UklGRsQAAABXRUJQVlA4WAoAAAACAAAAAQAAAQAAQU5JTQYAAAAAAAAAAABBTk1GSgAAAAAAAAAAAAEAAAEAAGQAAAJWUDggMgAAADABAJ0BKgIAAgABQCYloAADcAD+8ut///mwP/bz/wR6Af//0uD//pcH//S4P/SkAAAAQU5NRkYAAAAAAAAAAAABAAABAABkAAAAVlA4IC4AAAA0AQCdASoCAAIAAAAmJaAAA3AA/vtV4///S4P/+lwf/9Lg/9Lg//rV5Vesq6AA";
        var dir = Directory.CreateTempSubdirectory("ccp-cascade-webp-").FullName;
        var path = Path.Combine(dir, "image.webp");
        File.WriteAllBytes(path, Convert.FromBase64String(still));
        try
        {
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (Application.Current is null)
                    AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                var clock = new SteppedClock();
                try
                {
                    ChaosGifCascadeOverlay.CloseActive();
                    ChaosGifCascadeOverlay.Clock = clock;
                    ChaosGifCascadeOverlay.SkipPlatformChecksForTests = true;
                    ChaosGifCascadeOverlay.ManualFramesForTests = true;
                    Show(path);
                    var w = ChaosGifCascadeOverlay.Active!;
                    await Decoded();
                    for (int i = 1; i < 3; i++) { clock.Advance(0.6); w.Frame(); await Decoded(); }
                    Assert.Equal(3, w.Cascade.Fallers.Count);
                    Assert.All(w.Cascade.Fallers, f => Assert.False(f.Animated));
                    Assert.Equal(0, w.Cascade.AnimatedAlive);

                    File.WriteAllBytes(path, Convert.FromBase64String(animated));
                    for (int i = 0; i < 4; i++) { clock.Advance(0.6); w.Frame(); await Decoded(); }
                    Assert.Equal(7, w.Cascade.Fallers.Count);
                    Assert.All(w.Cascade.Fallers.Skip(3).Take(3), f => Assert.True(f.Animated));
                    Assert.False(w.Cascade.Fallers[6].Animated);
                    Assert.Equal(GifCascade.MaxAnimated, w.Cascade.AnimatedAlive);
                    w.Cascade.Clear();
                    Assert.Equal(0, w.Cascade.AnimatedAlive);
                }
                finally
                {
                    ChaosGifCascadeOverlay.CloseActive();
                    ChaosGifCascadeOverlay.Clock = TimeProvider.System;
                    ChaosGifCascadeOverlay.SkipPlatformChecksForTests = false;
                    ChaosGifCascadeOverlay.ManualFramesForTests = false;
                }
            });
        }
        finally { Directory.Delete(dir, true); }
    }

    // Restack b62 (#3762): WPF ChaosModeService.cs:2164-2174,2260,2308-2309. A mandatory video that ends
    // mid-run keeps the heavy gate shut 3 s more, never shortens a floor, and a dropped detonation says so.
    private sealed class GateVideoHost : global::ConditioningControlPanel.Services.IMandatoryVideoHost
    {
        public int FloatingLimit => 1; public int FloatingUp => 0;
        public void Show(string path, bool strict) { }
        public double CloseAll() => 0;
        public void ShowMessage(global::ConditioningControlPanel.Services.AttentionVerdict verdict, int ms, Action then) => then();
    }

    private static async Task WithCountingRun(global::ConditioningControlPanel.Services.MandatoryVideoScheduler? video,
        Func<Func<DateTime>, Action<DateTime>, Func<int>, Task> body)
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var now = DateTime.UnixEpoch;
            var previousClock = BubbleOverlay.Field.Clock;
            var previousFirer = EffectPayload.Firer;
            var previousVideo = CoreEngine.Video;
            int fired = 0;
            try
            {
                ChaosRunHost.ForceShutdown();
                BubbleOverlay.Field.Clock = () => now;
                EffectPayload.Firer = _ => fired++;
                if (video != null) CoreEngine.Video = video;
                ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3 });
                ChaosRunHost.Overlay!.FinishCountdown();
                ChaosRunHost.StopTimerForTests();
                await body(() => now, t => now = t, () => fired);
            }
            finally
            {
                ChaosRunHost.ForceShutdown();
                video?.ForceCleanup();
                BubbleOverlay.Field.Clock = previousClock;
                EffectPayload.Firer = previousFirer;
                CoreEngine.Video = previousVideo;
            }
        });
    }

    private static void DetonateSpec(EffectPayload payload) =>
        ChaosRunHost.FirePayloadForDetonation(new EffectBubbleSpec { Payload = payload });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Video_end_quarantines_heavy_detonations_for_three_seconds(bool forced)
    {
        var video = new global::ConditioningControlPanel.Services.MandatoryVideoScheduler(new GateVideoHost());
        await WithCountingRun(video, (getNow, setNow, fired) =>
        {
            Assert.True(video.Trigger(path: "gate-test.mp4"));
            if (forced) video.ForceCleanup(); else video.End();
            Assert.False(video.IsPlaying);
            DetonateSpec(new GifCascadePayload());
            Assert.Equal(0, fired());
            Assert.Contains(ConditioningControlPanel.Localization.Loc.GetF("chaos_heavy_fizzle", new GifCascadePayload().DisplayName),
                ChaosRunHost.State!.RecentEvents);
            setNow(getNow().AddMilliseconds(2999));
            DetonateSpec(new GifCascadePayload());
            Assert.Equal(0, fired());
            setNow(getNow().AddMilliseconds(1));
            DetonateSpec(new GifCascadePayload());
            Assert.Equal(1, fired());
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Video_end_never_shortens_an_existing_heavy_reservation()
    {
        var video = new global::ConditioningControlPanel.Services.MandatoryVideoScheduler(new GateVideoHost());
        await WithCountingRun(video, (getNow, setNow, fired) =>
        {
            var start = getNow();
            DetonateSpec(new GifCascadePayload());   // reserves DURATION_SEC + 5 = 11 s
            Assert.Equal(1, fired());
            Assert.True(video.Trigger(path: "gate-test.mp4"));
            video.End();
            setNow(start.AddSeconds(10.999));
            DetonateSpec(new GifCascadePayload());
            Assert.Equal(1, fired());
            setNow(start.AddSeconds(11));
            DetonateSpec(new GifCascadePayload());
            Assert.Equal(2, fired());
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("panic")]
    public async Task Run_teardown_unsubscribes_from_the_original_video_scheduler(string ending)
    {
        var video = new global::ConditioningControlPanel.Services.MandatoryVideoScheduler(new GateVideoHost());
        await WithCountingRun(video, (getNow, setNow, fired) =>
        {
            CoreEngine.Video = new global::ConditioningControlPanel.Services.MandatoryVideoScheduler(new GateVideoHost());
            if (ending == "stop") ChaosRunHost.RequestStop();
            else ChaosRunHost.ForceShutdown();
            Assert.True(video.Trigger(path: "gate-test.mp4"));
            video.End();   // the old publisher must not re-arm the ended run's gate
            DetonateSpec(new GifCascadePayload());
            Assert.Equal(1, fired());
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task RunWhenClear_fires_immediately_when_not_raining_and_handles_edge_cases()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var oldDispatch = ChaosGifCascadeOverlay.CanDispatchForTests;
            try
            {
                ChaosGifCascadeOverlay.CloseActive();
                Assert.False(ChaosGifCascadeOverlay.IsRaining);

                int ran = 0, expired = 0;
                ChaosGifCascadeOverlay.RunWhenClear(() => ran++, TimeSpan.FromSeconds(5), "immediate", () => expired++);
                Assert.Equal(1, ran);
                Assert.Equal(0, expired);
                Assert.Equal(0, ChaosGifCascadeOverlay.PendingClearWaiters);

                // Immediate exception is caught and does not invoke onExpired (WPF lines 154-159).
                ChaosGifCascadeOverlay.RunWhenClear(() => throw new InvalidOperationException("boom"),
                    TimeSpan.FromSeconds(5), "immediate-throw", () => expired++);
                Assert.Equal(0, expired);

                // Null action is a silent no-op.
                ChaosGifCascadeOverlay.RunWhenClear(null!, TimeSpan.FromSeconds(5), "null", () => expired++);
                Assert.Equal(0, expired);

                // Unavailable dispatcher invokes onExpired unconditionally to release caller latches.
                ChaosGifCascadeOverlay.CanDispatchForTests = () => false;
                ChaosGifCascadeOverlay.RunWhenClear(() => ran++, TimeSpan.FromSeconds(5), "no-dispatcher", () => expired++);
                Assert.Equal(1, ran);
                Assert.Equal(1, expired);
            }
            finally
            {
                ChaosGifCascadeOverlay.CanDispatchForTests = oldDispatch;
                ChaosGifCascadeOverlay.CloseActive();
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task RunWhenClear_waits_while_raining_and_fires_once_cascade_clears()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var clock = new SteppedClock();
            var oldClock = ChaosGifCascadeOverlay.Clock;
            var oldSkip = ChaosGifCascadeOverlay.SkipPlatformChecksForTests;
            var oldManual = ChaosGifCascadeOverlay.ManualFramesForTests;
            try
            {
                ChaosGifCascadeOverlay.CloseActive();
                ChaosGifCascadeOverlay.Clock = clock;
                ChaosGifCascadeOverlay.SkipPlatformChecksForTests = true;
                ChaosGifCascadeOverlay.ManualFramesForTests = true;

                Show("missing.gif");
                var w = ChaosGifCascadeOverlay.Active!;
                Assert.True(ChaosGifCascadeOverlay.IsRaining);

                int ran = 0, expired = 0;
                ChaosGifCascadeOverlay.RunWhenClear(() => ran++, TimeSpan.FromSeconds(10), "wait-clear", () => expired++);
                Assert.Equal(0, ran);
                Assert.Equal(0, expired);
                Assert.Equal(1, ChaosGifCascadeOverlay.PendingClearWaiters);

                clock.Advance(2);
                ChaosGifCascadeOverlay.PollClearWaitersForTests();
                Assert.Equal(0, ran);
                Assert.Equal(0, expired);
                Assert.Equal(1, ChaosGifCascadeOverlay.PendingClearWaiters);

                // Drain naturally without CloseActive, then poll.
                w.Cascade.Clear();
                Assert.False(ChaosGifCascadeOverlay.IsRaining);
                ChaosGifCascadeOverlay.PollClearWaitersForTests();
                Assert.Equal(1, ran);
                Assert.Equal(0, expired);
                Assert.Equal(0, ChaosGifCascadeOverlay.PendingClearWaiters);

                // WPF lines 173-182: clearing right at the exact deadline still fires action, not onExpired.
                Show("missing.gif");
                w = ChaosGifCascadeOverlay.Active!;
                int atDeadlineRan = 0, atDeadlineExpired = 0;
                ChaosGifCascadeOverlay.RunWhenClear(() => atDeadlineRan++, TimeSpan.FromSeconds(5), "at-deadline", () => atDeadlineExpired++);
                clock.Advance(5);
                w.Cascade.Clear();
                ChaosGifCascadeOverlay.PollClearWaitersForTests();
                Assert.Equal(1, atDeadlineRan);
                Assert.Equal(0, atDeadlineExpired);
                Assert.Equal(0, ChaosGifCascadeOverlay.PendingClearWaiters);
            }
            finally
            {
                ChaosGifCascadeOverlay.CloseActive();
                ChaosGifCascadeOverlay.Clock = oldClock;
                ChaosGifCascadeOverlay.SkipPlatformChecksForTests = oldSkip;
                ChaosGifCascadeOverlay.ManualFramesForTests = oldManual;
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task RunWhenClear_invokes_onExpired_on_timeout_and_on_deferred_exception()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var clock = new SteppedClock();
            var oldClock = ChaosGifCascadeOverlay.Clock;
            var oldSkip = ChaosGifCascadeOverlay.SkipPlatformChecksForTests;
            var oldManual = ChaosGifCascadeOverlay.ManualFramesForTests;
            try
            {
                ChaosGifCascadeOverlay.CloseActive();
                ChaosGifCascadeOverlay.Clock = clock;
                ChaosGifCascadeOverlay.SkipPlatformChecksForTests = true;
                ChaosGifCascadeOverlay.ManualFramesForTests = true;

                Show("missing.gif");
                var w = ChaosGifCascadeOverlay.Active!;
                int ran = 0, expired = 0;
                ChaosGifCascadeOverlay.RunWhenClear(() => ran++, TimeSpan.FromSeconds(5), "timeout", () => expired++);
                clock.Advance(4.9);
                ChaosGifCascadeOverlay.PollClearWaitersForTests();
                Assert.Equal(0, ran);
                Assert.Equal(0, expired);

                clock.Advance(0.1);
                ChaosGifCascadeOverlay.PollClearWaitersForTests();
                Assert.Equal(0, ran);
                Assert.Equal(1, expired);
                Assert.Equal(0, ChaosGifCascadeOverlay.PendingClearWaiters);

                // Deferred action throwing invokes onExpired once (WPF lines 184-189).
                int throwExpired = 0;
                ChaosGifCascadeOverlay.RunWhenClear(() => throw new InvalidOperationException("deferred"),
                    TimeSpan.FromSeconds(5), "deferred-throw", () => throwExpired++);
                w.Cascade.Clear();
                ChaosGifCascadeOverlay.PollClearWaitersForTests();
                Assert.Equal(1, throwExpired);
                Assert.Equal(0, ChaosGifCascadeOverlay.PendingClearWaiters);
            }
            finally
            {
                ChaosGifCascadeOverlay.CloseActive();
                ChaosGifCascadeOverlay.Clock = oldClock;
                ChaosGifCascadeOverlay.SkipPlatformChecksForTests = oldSkip;
                ChaosGifCascadeOverlay.ManualFramesForTests = oldManual;
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task RunWhenClear_survives_CloseActive_and_panic_drops_the_BubblePayloadHost_deferral()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var clock = new SteppedClock();
            var oldClock = ChaosGifCascadeOverlay.Clock;
            var oldSkip = ChaosGifCascadeOverlay.SkipPlatformChecksForTests;
            var oldManual = ChaosGifCascadeOverlay.ManualFramesForTests;
            var oldVideo = CoreEngine.Video;
            var runningField = typeof(BubbleOverlay).GetField("_running",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            var oldRunning = (bool)runningField.GetValue(null)!;
            var video = new global::ConditioningControlPanel.Services.MandatoryVideoScheduler(
                new GateVideoHost(), clock, () => new[] { "/v/deferred.mp4" });
            try
            {
                ChaosGifCascadeOverlay.CloseActive();
                ChaosGifCascadeOverlay.Clock = clock;
                ChaosGifCascadeOverlay.SkipPlatformChecksForTests = true;
                ChaosGifCascadeOverlay.ManualFramesForTests = true;
                CoreEngine.Video = video;
                runningField.SetValue(null, true);

                // 1. WPF CloseActive (:120) leaves the poll running: the next tick sees no rain and fires.
                Show("missing.gif");
                int ran = 0, expired = 0;
                ChaosGifCascadeOverlay.RunWhenClear(() => ran++, TimeSpan.FromSeconds(30), "close-test", () => expired++);
                Assert.Equal(1, ChaosGifCascadeOverlay.PendingClearWaiters);
                ChaosGifCascadeOverlay.CloseActive();
                ChaosGifCascadeOverlay.PollClearWaitersForTests();
                Assert.Equal(1, ran);
                Assert.Equal(0, expired);
                Assert.Equal(0, ChaosGifCascadeOverlay.PendingClearWaiters);

                // 2. BubblePayloadHost defers a VideoPayload via RunWhenClear and fires when rain drains.
                Show("missing.gif");
                var w = ChaosGifCascadeOverlay.Active!;
                BubblePayloadHost.Run(new VideoPayload());
                Assert.False(video.IsPlaying);
                Assert.Equal(1, ChaosGifCascadeOverlay.PendingClearWaiters);
                w.Cascade.Clear();
                ChaosGifCascadeOverlay.PollClearWaitersForTests();
                Assert.True(video.IsPlaying);
                Assert.Equal(0, ChaosGifCascadeOverlay.PendingClearWaiters);
                video.ForceCleanup();

                // 3. Panic ("bubble-host" surface -> BubblePayloadHost.Stop) drops a deferred video without firing it.
                Show("missing.gif");
                BubblePayloadHost.Run(new VideoPayload());
                Assert.Equal(1, ChaosGifCascadeOverlay.PendingClearWaiters);
                PanicSurfaces.All.Single(x => x.Id == "bubble-host").Stop(null);
                ChaosGifCascadeOverlay.CloseActive();
                ChaosGifCascadeOverlay.PollClearWaitersForTests();
                Dispatcher.UIThread.RunJobs();
                Assert.False(video.IsPlaying);
                Assert.Equal(0, ChaosGifCascadeOverlay.PendingClearWaiters);

                runningField.SetValue(null, true);   // the panic surface stopped the bubble field
                // 4. BubblePayloadHost.Stop() disposes its waiter cleanly while rain keeps running.
                Show("missing.gif");
                w = ChaosGifCascadeOverlay.Active!;
                BubblePayloadHost.Run(new VideoPayload());
                Assert.Equal(1, ChaosGifCascadeOverlay.PendingClearWaiters);
                BubblePayloadHost.Stop();
                Assert.Equal(0, ChaosGifCascadeOverlay.PendingClearWaiters);
                w.Cascade.Clear();
                ChaosGifCascadeOverlay.PollClearWaitersForTests();
                Assert.False(video.IsPlaying);
            }
            finally
            {
                BubblePayloadHost.Stop();
                ChaosGifCascadeOverlay.CloseActive();
                video.Stop();
                CoreEngine.Video = oldVideo;
                runningField.SetValue(null, oldRunning);
                ChaosGifCascadeOverlay.Clock = oldClock;
                ChaosGifCascadeOverlay.SkipPlatformChecksForTests = oldSkip;
                ChaosGifCascadeOverlay.ManualFramesForTests = oldManual;
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ChaosPinOnTop_controls_topmost_in_run_and_non_run_show_forces_topmost()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var oldSkip = ChaosGifCascadeOverlay.SkipPlatformChecksForTests;
            var oldManual = ChaosGifCascadeOverlay.ManualFramesForTests;
            var oldPin = CoreSettings.Current.ChaosPinOnTop;
            try
            {
                ChaosRunHost.ForceShutdown();
                ChaosGifCascadeOverlay.CloseActive();
                ChaosGifCascadeOverlay.SkipPlatformChecksForTests = true;
                ChaosGifCascadeOverlay.ManualFramesForTests = true;

                // During a Chaos run with ChaosPinOnTop=false, the cascade is born and stays non-topmost.
                CoreSettings.Current.ChaosPinOnTop = false;
                ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3 });
                Show("missing.gif");
                var w = ChaosGifCascadeOverlay.Active!;
                Assert.False(w.Topmost);
                w.Topmost = true;
                ChaosGifCascadeOverlay.RaiseActive();
                Assert.False(w.Topmost);

                // Turning ChaosPinOnTop on lets RaiseActive re-pin it.
                CoreSettings.Current.ChaosPinOnTop = true;
                ChaosGifCascadeOverlay.RaiseActive();
                Assert.True(w.Topmost);

                // Leave it unpinned, end the run, then trigger outside a run (dashboard/Emi/BackRoom):
                // WPF line 108 forces Topmost=true even when ChaosPinOnTop is false.
                CoreSettings.Current.ChaosPinOnTop = false;
                ChaosGifCascadeOverlay.RaiseActive();
                Assert.False(w.Topmost);
                ChaosRunHost.ForceShutdown();
                Show("missing.gif");
                Assert.True(ChaosGifCascadeOverlay.Active!.Topmost);
            }
            finally
            {
                ChaosRunHost.ForceShutdown();
                ChaosGifCascadeOverlay.CloseActive();
                CoreSettings.Current.ChaosPinOnTop = oldPin;
                ChaosGifCascadeOverlay.SkipPlatformChecksForTests = oldSkip;
                ChaosGifCascadeOverlay.ManualFramesForTests = oldManual;
            }
            return Task.CompletedTask;
        });
    }

    private static void Show(string gif) => ChaosGifCascadeOverlay.ShowWithFiles(new() { gif },
        GifCascade.PayloadSpawnRatePerSec, GifCascade.PayloadDurationSec, GifCascade.PayloadGifSize,
        GifCascade.PayloadFallSpeed, GifCascade.PayloadOpacity, GifCascade.PayloadStartScale);

    /// <summary>The decode runs on the thread pool; await it, then run the attach it posted.</summary>
    private static async Task Decoded()
    {
        if (ChaosGifCascadeOverlay.LastDecode is { } d) await d;
        Dispatcher.UIThread.RunJobs();
    }
}
