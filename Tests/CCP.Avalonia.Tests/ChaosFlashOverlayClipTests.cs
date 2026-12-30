using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Flash;
using ConditioningControlPanel.Services.Fyp;
using ConditioningControlPanel.Services.Fyp.Online;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class ChaosFlashOverlayClipTests
{
    private sealed class TrackedFake(Action onDispose) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) onDispose();
        }
    }

    private static readonly PixelRect[] OneScreen = { new(0, 0, 1280, 720) };
    private static readonly PixelRect[] TwoScreens = { new(0, 0, 1920, 1080), new(1920, 0, 1280, 1024) };

    private static Bitmap Picture() => new(ShippedAsset.Open("features/flash.png"));

    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static async Task DrainTeardownsAsync()
    {
        for (var i = 0; i < 200 && FlashClipPlayer.TearingDown != 0; i++)
            await Task.Delay(10);
    }

    [Fact]
    public Task RemoteWashWithClipPathStartsPlayerSwapsFramesAndDisposesAtEnd() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var poster = ChaosFlashOverlayTests.WriteGif(out var dir);
        var clipFile = Path.Combine(dir, "clip.mp4");
        File.WriteAllBytes(clipFile, new byte[] { 1, 2, 3, 4 });

        var oldRoot = CorePaths.EffectiveAssetsProvider;
        var oldQuery = ScreenList.QueryOverride;
        var oldSchedule = ChaosFlashOverlay.Schedule;
        var oldFactory = FlashClipPlayer.Create;
        var (oldSettings, oldFetch, oldDownload, oldConsumer) =
            (RemoteFlashSource.Settings, RemoteFlashSource.Fetch, RemoteFlashSource.Download, RemoteFlashSource.ClipConsumer);
        var s = CoreSettings.Current;
        var (oldSource, oldConsent, oldFypConsent, oldDual, oldMotion) =
            (s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.DualMonitorEnabled, s.MotionLevel);

        var steps = new List<(Action Run, TimeSpan At)>();
        using var frame1 = Picture();
        using var frame2 = Picture();
        Action<Bitmap>? pushFrame = null;
        string? startedPath = null;
        var posterShownBeforeStart = false;
        var starts = 0;
        var disposes = 0;
        try
        {
            CorePaths.EffectiveAssetsProvider = () => dir;
            ScreenList.QueryOverride = _ =>
                TwoScreens.Select((b, i) => MultiMonitorResultTests.MakeScreen(1, b, b, i == 0)).ToArray();
            ChaosFlashOverlay.SkipPlatformChecksForTests = true;
            ChaosFlashOverlay.Schedule = (a, t) => steps.Add((a, t));
            s.MediaSource = "online";
            s.RemoteMediaConsented = true;
            s.FypOnlineConsented = false;
            s.DualMonitorEnabled = true;
            s.MotionLevel = MotionLevel.Full;

            RemoteFlashSource.CleanupCache();
            RemoteFlashSource.Settings = () => s;
            RemoteFlashSource.ClipConsumer = false;
            RemoteFlashSource.Fetch = _ => Task.FromResult((new List<FypAssetManifest.Entry>
            {
                new()
                {
                    Id = "wash-clip",
                    Url = "https://example.invalid/wash-clip.mp4",
                    PosterUrl = "https://example.invalid/wash-poster.gif",
                    Origin = "online",
                    Type = "video",
                }
            }, (string?)null));
            RemoteFlashSource.Download = (url, _, _) =>
                Task.FromResult<string?>(url.EndsWith(".mp4", StringComparison.Ordinal) ? clipFile : poster);

            // ChaosFlashOverlay.Show enables RemoteFlashSource.ClipConsumer and starts prefetching.
            FlashClipPlayer.Create = (_, _, _, _) => new TrackedFake(() => { });
            ChaosFlashOverlay.Show(new Border(), 1000, 0.25);
            Assert.True(RemoteFlashSource.ClipConsumer);
            await RemoteFlashSource.Prefetching;
            await ChaosFlashOverlay.LastShow!;
            ChaosFlashOverlay.CloseActive();
            await DrainTeardownsAsync();
            steps.Clear();

            Assert.True(RemoteFlashSource.ReadyCount > 0);
            var ownedClip = RemoteFlashSource.ClipPath("https://example.invalid/wash-clip.mp4");
            Assert.NotNull(ownedClip);

            // PickMedia preserves ClipPath while Pick stays backwards-compatible.
            var pickedMedia = ChaosFlashOverlay.PickMedia(Array.Empty<string>(), dir, s);
            Assert.True(pickedMedia.Remote);
            Assert.Equal(ownedClip, pickedMedia.ClipPath);
            var pickedCompat = ChaosFlashOverlay.Pick(Array.Empty<string>(), dir, s);
            Assert.True(pickedCompat.Remote);
            Assert.NotNull(pickedCompat.Path);

            FlashClipPlayer.Create = (path, _, _, show) =>
            {
                starts++;
                startedPath = path;
                pushFrame = show;
                posterShownBeforeStart = ChaosFlashOverlay.Shown.Count == 1 && ChaosFlashOverlay.Shown[0].Spiral.Source != null;
                show(frame1);
                return new TrackedFake(() => Interlocked.Increment(ref disposes));
            };

            ChaosFlashOverlay.Show(new Border(), 1000, 0.25);
            await ChaosFlashOverlay.LastShow!;

            Assert.Equal(1, starts);
            Assert.Equal(ownedClip, startedPath);
            Assert.True(posterShownBeforeStart);
            Assert.Equal(1, ScrolllerCreditChip.HolderCount);
            Assert.Equal(1, FlashClipPlayer.Budget.Live);
            Assert.Equal(1, FlashClipPlayer.Budget.LiveShared);
            Assert.True(ChaosFlashOverlay.IsShowing);
            Assert.True(ChaosFlashOverlay.IsAnimating);

            var stage = Assert.Single(ChaosFlashOverlay.Shown);
            var tiles = ((Panel)stage.Content!).Children.OfType<Image>().ToArray();
            Assert.Equal(2, tiles.Length);
            Assert.Same(frame1, stage.Spiral.Source);
            Assert.Same(frame1, tiles[1].Source);

            pushFrame!(frame2);
            Assert.Same(frame2, stage.Spiral.Source);
            Assert.Same(frame2, tiles[1].Source);

            // Running through fade-out completion disposes the clip player and releases credit and budget leases.
            foreach (var step in steps.ToArray()) step.Run();
            await DrainTeardownsAsync();

            Assert.Equal(1, Volatile.Read(ref disposes));
            Assert.Equal(0, FlashClipPlayer.Budget.Live);
            Assert.Equal(0, FlashClipPlayer.Budget.LiveShared);
            Assert.Equal(0, ScrolllerCreditChip.HolderCount);
            Assert.False(ChaosFlashOverlay.IsShowing);
            Assert.False(ChaosFlashOverlay.IsAnimating);
            Assert.Null(stage.Spiral.Source);
        }
        finally
        {
            ChaosFlashOverlay.CloseActive();
            RemoteFlashSource.CleanupCache();
            (RemoteFlashSource.Settings, RemoteFlashSource.Fetch, RemoteFlashSource.Download, RemoteFlashSource.ClipConsumer) =
                (oldSettings, oldFetch, oldDownload, oldConsumer);
            (s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.DualMonitorEnabled, s.MotionLevel) =
                (oldSource, oldConsent, oldFypConsent, oldDual, oldMotion);
            ChaosFlashOverlay.SkipPlatformChecksForTests = false;
            ChaosFlashOverlay.Schedule = oldSchedule;
            FlashClipPlayer.Create = oldFactory;
            ScreenList.QueryOverride = oldQuery;
            CorePaths.EffectiveAssetsProvider = oldRoot;
            await DrainTeardownsAsync();
            Directory.Delete(dir, true);
        }
        Assert.Equal(0, FlashClipPlayer.Budget.Live);
    });

    [Fact]
    public Task ReplacingClosingAndPanickingWashDisposePlayerAndReturnLeasesToZero() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var poster = ChaosFlashOverlayTests.WriteGif(out var dir);
        var clipFile = Path.Combine(dir, "clip.mp4");
        File.WriteAllBytes(clipFile, new byte[] { 1, 2, 3 });

        var oldSchedule = ChaosFlashOverlay.Schedule;
        var oldFactory = FlashClipPlayer.Create;
        var s = CoreSettings.Current;
        var oldMotion = s.MotionLevel;
        using var frame = Picture();
        var starts = 0;
        var disposes = 0;
        try
        {
            ChaosFlashOverlay.SkipPlatformChecksForTests = true;
            ChaosFlashOverlay.Schedule = (_, _) => { };
            s.MotionLevel = MotionLevel.Full;
            FlashClipPlayer.Create = (_, _, _, show) =>
            {
                starts++;
                show(frame);
                return new TrackedFake(() => Interlocked.Increment(ref disposes));
            };

            // Start first wash, then replace it: the first player must dispose immediately.
            await ChaosFlashOverlay.ShowPick(OneScreen, () => (poster, true, clipFile), 2000, 0.2);
            Assert.Equal(1, starts);
            Assert.Equal(1, FlashClipPlayer.Budget.Live);

            await ChaosFlashOverlay.ShowPick(OneScreen, () => (poster, true, clipFile), 2000, 0.2);
            await DrainTeardownsAsync();
            Assert.Equal(2, starts);
            Assert.Equal(1, Volatile.Read(ref disposes));
            Assert.Equal(1, FlashClipPlayer.Budget.Live);

            // Explicit CloseActive disposes the live player and frees its budget lease.
            ChaosFlashOverlay.CloseActive();
            await DrainTeardownsAsync();
            Assert.Equal(2, Volatile.Read(ref disposes));
            Assert.Equal(0, FlashClipPlayer.Budget.Live);
            Assert.Equal(0, ScrolllerCreditChip.HolderCount);

            // PanicSurfaces.StopAll disposes the live player and frees its budget lease.
            await ChaosFlashOverlay.ShowPick(OneScreen, () => (poster, true, clipFile), 2000, 0.2);
            Assert.Equal(3, starts);
            Assert.Equal(1, FlashClipPlayer.Budget.Live);
            PanicSurfaces.StopAll("chaos-wash-clip panic test");
            await DrainTeardownsAsync();
            Assert.Equal(3, Volatile.Read(ref disposes));
            Assert.Equal(0, FlashClipPlayer.Budget.Live);
            Assert.Equal(0, ScrolllerCreditChip.HolderCount);

            // Rapid replacement churn leaks zero leases.
            for (var i = 0; i < 12; i++)
                await ChaosFlashOverlay.ShowPick(OneScreen, () => (poster, true, clipFile), 2000, 0.2);
            Assert.Equal(1, FlashClipPlayer.Budget.Live);
            ChaosFlashOverlay.CloseActive();
            await DrainTeardownsAsync();
            Assert.Equal(starts, Volatile.Read(ref disposes));
            Assert.Equal(0, FlashClipPlayer.Budget.Live);
        }
        finally
        {
            ChaosFlashOverlay.CloseActive();
            ChaosFlashOverlay.SkipPlatformChecksForTests = false;
            ChaosFlashOverlay.Schedule = oldSchedule;
            FlashClipPlayer.Create = oldFactory;
            s.MotionLevel = oldMotion;
            await DrainTeardownsAsync();
            Directory.Delete(dir, true);
        }
        Assert.Equal(0, FlashClipPlayer.Budget.Live);
    });

    [Fact]
    public Task MotionLevelOffEmptyClipRenderProofAndHeroStayOnPosterWithoutStartingPlayer() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var poster = ChaosFlashOverlayTests.WriteGif(out var dir);
        var clipFile = Path.Combine(dir, "clip.mp4");
        File.WriteAllBytes(clipFile, new byte[] { 1, 2, 3 });

        var oldSchedule = ChaosFlashOverlay.Schedule;
        var oldFactory = FlashClipPlayer.Create;
        var oldRendering = RenderProof.Rendering;
        var s = CoreSettings.Current;
        var oldMotion = s.MotionLevel;
        using var frame = Picture();
        var starts = 0;
        var disposes = 0;
        Action<Bitmap>? pushFrame = null;
        try
        {
            ChaosFlashOverlay.SkipPlatformChecksForTests = true;
            ChaosFlashOverlay.Schedule = (_, _) => { };
            FlashClipPlayer.Create = (_, _, _, show) =>
            {
                starts++;
                pushFrame = show;
                show(frame);
                return new TrackedFake(() => Interlocked.Increment(ref disposes));
            };

            // MotionLevel.Off stays on poster with zero player starts.
            s.MotionLevel = MotionLevel.Off;
            await ChaosFlashOverlay.ShowPick(OneScreen, () => (poster, true, clipFile), 2000, 0.2);
            Assert.Equal(0, starts);
            Assert.Equal(0, FlashClipPlayer.Budget.Live);
            Assert.NotNull(Assert.Single(ChaosFlashOverlay.Shown).Spiral.Source);
            Assert.False(ChaosFlashOverlay.IsAnimating);
            Assert.Equal(1, ScrolllerCreditChip.HolderCount);

            // Empty ClipPath stays on poster with zero player starts.
            s.MotionLevel = MotionLevel.Full;
            await ChaosFlashOverlay.ShowPick(OneScreen, () => (poster, true, ""), 2000, 0.2);
            Assert.Equal(0, starts);
            Assert.Equal(0, FlashClipPlayer.Budget.Live);
            Assert.NotNull(Assert.Single(ChaosFlashOverlay.Shown).Spiral.Source);
            Assert.False(ChaosFlashOverlay.IsAnimating);

            // RenderProof.Rendering stays on poster with zero player starts.
            RenderProof.Rendering = true;
            await ChaosFlashOverlay.ShowPick(OneScreen, () => (poster, true, clipFile), 2000, 0.2);
            RenderProof.Rendering = false;
            Assert.Equal(0, starts);
            Assert.Equal(0, FlashClipPlayer.Budget.Live);
            Assert.NotNull(Assert.Single(ChaosFlashOverlay.Shown).Spiral.Source);

            // Back Room hero stays local-only and never starts a FlashClipPlayer.
            await ChaosFlashOverlay.ShowHeroPath(OneScreen, poster, still: true);
            Assert.Equal(0, starts);
            Assert.Equal(0, FlashClipPlayer.Budget.Live);
            ChaosFlashOverlay.StopHero();

            // Switching MotionLevel to Off mid-wash reverts to poster and disposes the live player on the next frame.
            await ChaosFlashOverlay.ShowPick(OneScreen, () => (poster, true, clipFile), 2000, 0.2);
            Assert.Equal(1, starts);
            Assert.Equal(1, FlashClipPlayer.Budget.Live);
            Assert.Same(frame, Assert.Single(ChaosFlashOverlay.Shown).Spiral.Source);

            s.MotionLevel = MotionLevel.Off;
            pushFrame!(frame);
            await DrainTeardownsAsync();
            Assert.Equal(1, Volatile.Read(ref disposes));
            Assert.Equal(0, FlashClipPlayer.Budget.Live);
            Assert.NotSame(frame, Assert.Single(ChaosFlashOverlay.Shown).Spiral.Source);
            Assert.NotNull(Assert.Single(ChaosFlashOverlay.Shown).Spiral.Source);
            Assert.False(ChaosFlashOverlay.IsAnimating);
        }
        finally
        {
            RenderProof.Rendering = oldRendering;
            ChaosFlashOverlay.CloseActive();
            ChaosFlashOverlay.SkipPlatformChecksForTests = false;
            ChaosFlashOverlay.Schedule = oldSchedule;
            FlashClipPlayer.Create = oldFactory;
            s.MotionLevel = oldMotion;
            await DrainTeardownsAsync();
            Directory.Delete(dir, true);
        }
        Assert.Equal(0, FlashClipPlayer.Budget.Live);
    });

    [Fact]
    public Task EvictedFadingWashRevertsToPosterAndIgnoresLateFrames() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var poster = ChaosFlashOverlayTests.WriteGif(out var dir);
        var clipFile = Path.Combine(dir, "clip.mp4");
        File.WriteAllBytes(clipFile, new byte[] { 1, 2, 3 });

        var oldSchedule = ChaosFlashOverlay.Schedule;
        var oldFactory = FlashClipPlayer.Create;
        var s = CoreSettings.Current;
        var oldMotion = s.MotionLevel;
        using var liveFrame = Picture();
        var steps = new List<(Action Run, TimeSpan At)>();
        var otherPlayers = new List<FlashClipPlayer>();
        Action<Bitmap>? washPushFrame = null;
        object? initialPoster = null;
        var washDisposed = 0;
        var createCount = 0;
        try
        {
            ChaosFlashOverlay.SkipPlatformChecksForTests = true;
            ChaosFlashOverlay.Schedule = (a, t) => steps.Add((a, t));
            s.MotionLevel = MotionLevel.Full;

            FlashClipPlayer.Create = (_, _, _, show) =>
            {
                if (++createCount == 1)
                {
                    initialPoster = ChaosFlashOverlay.Shown[0].Spiral.Source;
                    washPushFrame = show;
                    show(liveFrame);
                    return new TrackedFake(() => Interlocked.Increment(ref washDisposed));
                }
                return new TrackedFake(() => { });
            };

            const int durationMs = 1000;
            var plan = ChaosFlashWash.For(durationMs, 0.25);
            await ChaosFlashOverlay.ShowPick(OneScreen, () => (poster, true, clipFile), durationMs, 0.25);

            var window = Assert.Single(ChaosFlashOverlay.Shown);
            Assert.NotNull(initialPoster);
            Assert.Same(liveFrame, window.Spiral.Source);
            Assert.Equal(1, FlashClipPlayer.Budget.LiveShared);

            // Fill remaining shared slots; while the wash is holding it is not evictable.
            for (var i = 0; i < FlashClipPlayer.MaxSharedPlayers - 1; i++)
            {
                var p = FlashClipPlayer.TryStart(clipFile, 100, 1, _ => { }, () => { }, out var atCap, flash: false);
                Assert.False(atCap);
                Assert.NotNull(p);
                otherPlayers.Add(p!);
            }
            Assert.Equal(FlashClipPlayer.MaxSharedPlayers, FlashClipPlayer.Budget.LiveShared);
            Assert.Null(FlashClipPlayer.TryStart(clipFile, 100, 1, _ => { }, () => { }, out var refusedBeforeFade, flash: false));
            Assert.True(refusedBeforeFade);

            // Step into fade-out (before EndMs): wash becomes evictable and yields its slot to a new shared clip.
            var fadeStep = steps.First(step => step.At > TimeSpan.FromMilliseconds(plan.FadeOutAtMs)
                && step.At < TimeSpan.FromMilliseconds(plan.EndMs));
            fadeStep.Run();

            var newcomer = FlashClipPlayer.TryStart(clipFile, 100, 1, _ => { }, () => { }, out var refusedDuringFade, flash: false);
            Assert.False(refusedDuringFade);
            Assert.NotNull(newcomer);
            otherPlayers.Add(newcomer!);

            await DrainTeardownsAsync();
            Assert.Equal(1, Volatile.Read(ref washDisposed));
            Assert.Same(initialPoster, window.Spiral.Source);
            Assert.True(ChaosFlashOverlay.IsShowing);
            Assert.False(ChaosFlashOverlay.IsAnimating);

            // A late frame callback after eviction must not overwrite the restored poster.
            washPushFrame!(liveFrame);
            Assert.Same(initialPoster, window.Spiral.Source);

            foreach (var p in otherPlayers) p.Dispose();
            otherPlayers.Clear();
            foreach (var step in steps.ToArray()) step.Run();
            await DrainTeardownsAsync();
            Assert.Equal(0, FlashClipPlayer.Budget.Live);
            Assert.Equal(0, FlashClipPlayer.Budget.LiveShared);
        }
        finally
        {
            foreach (var p in otherPlayers) p.Dispose();
            ChaosFlashOverlay.CloseActive();
            ChaosFlashOverlay.SkipPlatformChecksForTests = false;
            ChaosFlashOverlay.Schedule = oldSchedule;
            FlashClipPlayer.Create = oldFactory;
            s.MotionLevel = oldMotion;
            await DrainTeardownsAsync();
            Directory.Delete(dir, true);
        }
        Assert.Equal(0, FlashClipPlayer.Budget.Live);
    });

    [Fact]
    public Task ScrolllerPolicyOffBlocksRemotePickAndClearsLiveClipSurfaceMidWash() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var poster = ChaosFlashOverlayTests.WriteGif(out var dir);
        var clipFile = Path.Combine(dir, "clip.mp4");
        File.WriteAllBytes(clipFile, new byte[] { 1, 2, 3 });

        var oldSchedule = ChaosFlashOverlay.Schedule;
        var oldFactory = FlashClipPlayer.Create;
        var (oldSettings, oldFetch, oldDownload, oldConsumer) =
            (RemoteFlashSource.Settings, RemoteFlashSource.Fetch, RemoteFlashSource.Download, RemoteFlashSource.ClipConsumer);
        var s = CoreSettings.Current;
        var (oldSource, oldConsent, oldFypConsent, oldMotion) =
            (s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.MotionLevel);
        var prevEnabled = ScrolllerPolicy.Enabled;
        var prevCap = ScrolllerPolicy.MaxClipShortSide;

        var steps = new List<(Action Run, TimeSpan At)>();
        using var frame = Picture();
        Action<Bitmap>? pushFrame = null;
        var starts = 0;
        var disposes = 0;
        try
        {
            ChaosFlashOverlay.SkipPlatformChecksForTests = true;
            ChaosFlashOverlay.Schedule = (a, t) => steps.Add((a, t));
            s.MediaSource = "online";
            s.RemoteMediaConsented = true;
            s.FypOnlineConsented = false;
            s.MotionLevel = MotionLevel.Full;

            RemoteFlashSource.CleanupCache();
            RemoteFlashSource.Settings = () => s;
            RemoteFlashSource.ClipConsumer = true;
            RemoteFlashSource.Fetch = _ => Task.FromResult((new List<FypAssetManifest.Entry>
            {
                new()
                {
                    Id = "policy-clip",
                    Url = "https://example.invalid/policy-clip.mp4",
                    PosterUrl = "https://example.invalid/policy-poster.gif",
                    Origin = "online",
                    Type = "video",
                }
            }, (string?)null));
            RemoteFlashSource.Download = (url, _, _) =>
                Task.FromResult<string?>(url.EndsWith(".mp4", StringComparison.Ordinal) ? clipFile : poster);

            RemoteFlashSource.EnsurePrefetch();
            await RemoteFlashSource.Prefetching;
            Assert.True(RemoteFlashSource.ReadyCount > 0);

            FlashClipPlayer.Create = (_, _, _, show) =>
            {
                starts++;
                pushFrame = show;
                show(frame);
                return new TrackedFake(() => Interlocked.Increment(ref disposes));
            };

            // ScrolllerPolicy off prevents PickMedia from drawing remote and clears remote ShowPick without credit or clip playback.
            ScrolllerPolicy.Apply(enabled: false, prevCap);
            var blockedPick = ChaosFlashOverlay.PickMedia(Array.Empty<string>(), dir, s);
            Assert.False(blockedPick.Remote);
            Assert.Null(blockedPick.Path);
            Assert.Null(blockedPick.ClipPath);

            await ChaosFlashOverlay.ShowPick(OneScreen, () => (poster, true, clipFile), 2000, 0.25);
            Assert.Equal(0, starts);
            Assert.Equal(0, ScrolllerCreditChip.HolderCount);
            Assert.False(ChaosFlashOverlay.IsShowing);
            Assert.Null(Assert.Single(ChaosFlashOverlay.Shown).Spiral.Source);

            // Turning ScrolllerPolicy off mid-clip stops/disposes the player and clears the Scrolller surface (never falling back to poster).
            ScrolllerPolicy.Apply(enabled: true, prevCap);
            steps.Clear();
            await ChaosFlashOverlay.ShowPick(OneScreen, () => (poster, true, clipFile), 2000, 0.25);
            var window = Assert.Single(ChaosFlashOverlay.Shown);
            Assert.Equal(1, starts);
            Assert.Equal(1, FlashClipPlayer.Budget.Live);
            Assert.Equal(1, ScrolllerCreditChip.HolderCount);
            Assert.Same(frame, window.Spiral.Source);
            Assert.True(ChaosFlashOverlay.IsShowing);
            Assert.True(ChaosFlashOverlay.IsAnimating);

            ScrolllerPolicy.Apply(enabled: false, prevCap);
            pushFrame!(frame);
            await DrainTeardownsAsync();

            Assert.Equal(1, Volatile.Read(ref disposes));
            Assert.Equal(0, FlashClipPlayer.Budget.Live);
            Assert.Equal(0, ScrolllerCreditChip.HolderCount);
            Assert.Null(window.Spiral.Source);
            Assert.False(ChaosFlashOverlay.IsShowing);
            Assert.False(ChaosFlashOverlay.IsAnimating);
            Assert.Equal(0, ChaosFlashOverlay.Alpha);

            // Late frames and scheduled wash steps cannot re-populate the cleared Scrolller surface.
            pushFrame!(frame);
            foreach (var step in steps.ToArray()) step.Run();
            Assert.Null(window.Spiral.Source);
            Assert.Equal(0, ScrolllerCreditChip.HolderCount);
            Assert.False(ChaosFlashOverlay.IsShowing);
        }
        finally
        {
            ScrolllerPolicy.Apply(prevEnabled, prevCap);
            ChaosFlashOverlay.CloseActive();
            RemoteFlashSource.CleanupCache();
            (RemoteFlashSource.Settings, RemoteFlashSource.Fetch, RemoteFlashSource.Download, RemoteFlashSource.ClipConsumer) =
                (oldSettings, oldFetch, oldDownload, oldConsumer);
            (s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.MotionLevel) =
                (oldSource, oldConsent, oldFypConsent, oldMotion);
            ChaosFlashOverlay.SkipPlatformChecksForTests = false;
            ChaosFlashOverlay.Schedule = oldSchedule;
            FlashClipPlayer.Create = oldFactory;
            await DrainTeardownsAsync();
            Directory.Delete(dir, true);
        }
        Assert.Equal(0, FlashClipPlayer.Budget.Live);
    });
}
