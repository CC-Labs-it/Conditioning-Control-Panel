using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Flash;
using ConditioningControlPanel.Services.Fyp;
using ConditioningControlPanel.Services.Fyp.Online;
using System.Collections.Generic;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF bubble picture delivery (FlashService.cs:787-859, FlashLayer.cs:435-446) and the
/// bubble flash's motion (bdbf614d15, a24b6bd0c0): the lead flies out of the bubble, then moves.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class FlashBubbleDeliveryTests
{
    private const string FaceUri = "avares://CCP.Avalonia/Resources/features/flash.png";

    [Fact]
    public void The_entrance_starts_as_the_face_circle_and_lands_on_the_target()
    {
        var start = FlashOverlay.DeliverySample(500, 300, 80, 100, 100, 400, 200, 0, MotionLevel.Full);
        Assert.Equal((460d, 260d, 80d, 80d, 0d), start);
        var end = FlashOverlay.DeliverySample(500, 300, 80, 100, 100, 400, 200, FlashOverlay.DeliverySeconds, MotionLevel.Full);
        Assert.Equal((100d, 100d, 400d, 200d, 1d), end);
        Assert.Equal((100d, 100d, 400d, 200d, 1d), FlashOverlay.DeliverySample(500, 300, 80, 100, 100, 400, 200, 0, MotionLevel.Off));
        // Centred on the bubble, kept on its screen.
        Assert.Equal(new PixelRect(300, 250, 400, 100), FlashOverlay.AtBubble(new PixelRect(0, 0, 400, 100), new PixelRect(0, 0, 1920, 1080), 500, 300));
        Assert.Equal(new PixelRect(1520, 0, 400, 100), FlashOverlay.AtBubble(new PixelRect(0, 0, 400, 100), new PixelRect(0, 0, 1920, 1080), 1900, 10));
    }

    [Fact]
    public void A_bubble_hands_over_its_centre_and_face_only_while_its_picture_shows() => AvaloniaTestDispatcher.Run(() =>
    {
        var flash = new FlashPayload { ImagePath = "face.png" };
        var b = new AmbientBubble { Screen = -1, X = 100, Y = 200, Size = 100, Spec = new EffectBubbleSpec { VariantId = "flash", Payload = flash } };
        BubbleOverlay.PrepareFlashDelivery(b);
        Assert.Null(flash.OriginPx);   // no face on screen yet: a plain burst
        using var face = new Bitmap(global::ConditioningControlPanel.Avalonia.Helpers.ShippedAsset.Open(FaceUri));
        BubbleOverlay.TeaseFaces[b] = (new() { face }, 100, Environment.TickCount64, false);
        try
        {
            BubbleOverlay.PrepareFlashDelivery(b);
            Assert.Equal((150d, 250d), flash.OriginPx!.Value);
            Assert.Equal(60, flash.FaceDiameterPx, 6);   // WPF BubbleFace.Diameter: .60 of the sprite
        }
        finally { BubbleOverlay.TeaseFaces.Remove(b); }
    });

    [Theory]
    [InlineData(false, FlashMotionStyle.Pendulum)]
    [InlineData(true, FlashMotionStyle.Pendulum)]
    [InlineData(false, FlashMotionStyle.Still)]
    public Task The_lead_flies_out_of_the_bubble_then_drifts_and_panic_clears_it(bool panicInFlight, FlashMotionStyle style) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var s = CoreSettings.Current;
        var saved = (s.FlashMotionStyle, s.MotionLevel, s.GentleVisuals, s.FlashGlowEnabled, s.FlashClickable, s.FadeDuration, s.FlashOpacity);
        var seams = (FlashOverlay.OverlaysAvailable, FlashOverlay.Present, FlashOverlay.VoiceLead, FlashOverlay.After, FlashOverlay.Clock,
            PrizeOwnership.IsGranted, UiMotionPreference.OsProbe, UiMotionPreference.CacheStamp);
        var clock = new SteppedClock();
        var lead = new TaskCompletionSource();
        var path = Path.Combine(Path.GetTempPath(), $"ccp-bubble-face-{Guid.NewGuid():N}.png");
        var host = new Window();
        try
        {
            using (var src = global::ConditioningControlPanel.Avalonia.Helpers.ShippedAsset.Open(FaceUri)) using (var dst = File.Create(path)) src.CopyTo(dst);
            FlashOverlay.CloseAll(final: false);
            (s.FlashMotionStyle, s.MotionLevel, s.GentleVisuals, s.FlashGlowEnabled, s.FlashClickable, s.FadeDuration, s.FlashOpacity) =
                (style, MotionLevel.Full, false, false, false, 200, 100);   // a 2 s Fade slider
            PrizeOwnership.IsGranted = _ => true;
            UiMotionPreference.OsProbe = () => true;
            UiMotionPreference.CacheStamp = long.MinValue;
            FlashOverlay.OverlaysAvailable = () => true;
            FlashOverlay.Present = (_, _, _) => true;
            // WPF FlashService.cs:822-874: a bubble's picture skips the 1 s pre-announce lead, so it must spawn while the lead still waits.
            FlashOverlay.VoiceLead = () => lead.Task;
            FlashOverlay.After = (action, _) => action();
            FlashOverlay.Clock = clock;
            host.Show();
            var bounds = host.Screens.All[0].Bounds;
            double cx = bounds.X + bounds.Width / 2.0, cy = bounds.Y + bounds.Height / 2.0;

            // A panic while the bubble's picture still loads: nothing spawns afterwards.
            FlashOverlay.TriggerOwned(host, 1, 60_000, null, false, null, delivery: new FlashOverlay.Delivered(path, cx, cy, 80));
            PanicSurfaces.All.Single(x => x.Id == "flash").Stop(null);
            await Task.Delay(200);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(FlashOverlay.Active);

            FlashOverlay.TriggerOwned(host, 1, 60_000, null, false, null, delivery: new FlashOverlay.Delivered(path, cx, cy, 80));
            for (int i = 0; i < 300 && FlashOverlay.Active.Count == 0; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            var (w, target) = Assert.Single(FlashOverlay.Active);
            var k = w.DesktopScaling > 0 ? w.DesktopScaling : 1;
            Assert.NotNull(w.Delivery);
            // a24b6bd0c0: never a tilted rope.
            Assert.Equal(style == FlashMotionStyle.Still ? FlashMotionStyle.Still : FlashMotionStyle.DriftBounce, w.MotionStyle);
            Assert.InRange(Math.Abs(cx - (target.X + target.Width / 2.0)), 0, 1);
            // First frame: the bubble's face circle.
            Assert.Equal(80, w.Width * k, 1);
            Assert.Equal(new PixelPoint((int)Math.Round(cx - 40), (int)Math.Round(cy - 40)), w.Position);
            // WPF FlashService.cs:3614-3618: it fades in over .18 s, not the 2 s Fade slider (the ramp runs on real dispatcher timers).
            var ramp = System.Diagnostics.Stopwatch.StartNew();
            while (w.DisplayedAlpha < 1 && ramp.Elapsed < TimeSpan.FromSeconds(1)) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            Assert.Equal(1, w.DisplayedAlpha, 6);

            var m = FlashOverlay.Drifting.Single(e => e.Window == w).Motion;
            var held = (m.X, m.Y);
            clock.Now += TimeSpan.TicksPerSecond / 10;
            FlashOverlay.DriftTick();
            Assert.Equal(held, (m.X, m.Y));   // bdbf614d15: the motion waits for the landing
            Assert.NotNull(w.Delivery);

            if (panicInFlight)
            {
                PanicSurfaces.All.Single(x => x.Id == "flash").Stop(null);
                Dispatcher.UIThread.RunJobs();
                Assert.False(w.IsVisible);
                Assert.Empty(FlashOverlay.Active);
                Assert.Empty(FlashOverlay.Drifting);
                Assert.False(FlashOverlay.DriftRunning);
                return;
            }

            clock.Now += TimeSpan.TicksPerSecond / 2;
            FlashOverlay.DriftTick();
            Assert.Null(w.Delivery);
            Assert.Equal(target.Position, w.Position);
            Assert.Equal(target.Width, w.Width * k, 1);
            if (style == FlashMotionStyle.Still)
            {
                // WPF FlashLayer.cs:1045: landed and still, it leaves the drift tick so the Whirlpool pulls it.
                Assert.DoesNotContain(FlashOverlay.Drifting, e => e.Window == w);
                Assert.False(FlashOverlay.DriftRunning);
                return;
            }
            clock.Now += TimeSpan.TicksPerSecond / 2;
            FlashOverlay.DriftTick();
            Assert.NotEqual(held, (m.X, m.Y));   // landed: it moves like the rest
        }
        finally
        {
            lead.TrySetResult();
            FlashOverlay.CloseAll(final: false);
            host.Close();
            (s.FlashMotionStyle, s.MotionLevel, s.GentleVisuals, s.FlashGlowEnabled, s.FlashClickable, s.FadeDuration, s.FlashOpacity) = saved;
            (FlashOverlay.OverlaysAvailable, FlashOverlay.Present, FlashOverlay.VoiceLead, FlashOverlay.After, FlashOverlay.Clock,
                PrizeOwnership.IsGranted, UiMotionPreference.OsProbe, UiMotionPreference.CacheStamp) = seams;
            File.Delete(path);
        }
    });

    [Fact]
    public Task A_remote_pick_shows_its_cached_poster_and_delivers_it_with_its_clip() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var remoteScope = new BubbleRemoteScope();
        var pick = BubbleOverlay.PickFlashFace;
        var seams = (FlashOverlay.OverlaysAvailable, FlashOverlay.Present, FlashOverlay.VoiceLead, FlashOverlay.After, FlashClipPlayer.Create);
        var skip = ChaosFlashOverlay.SkipPlatformChecksForTests;
        // The app runs RemoteFlashSource.ClipConsumer: posters sit in .scrolller-cache/ under a sha256 name.
        var poster = Path.Combine(Path.GetTempPath(), ConditioningControlPanel.Services.Fyp.Online.ScrolllerDiskCache.FileNameFor($"https://images.scrolller.com/{Guid.NewGuid():N}.png"));
        var clip = poster + ".mp4";
        string? started = null;
        var flash = new FlashPayload();
        var b = new AmbientBubble { Screen = -1, X = 100, Y = 200, Size = 100, Spec = new EffectBubbleSpec { VariantId = "flash", Payload = flash } };
        var host = new Window();
        try
        {
            using (var src = global::ConditioningControlPanel.Avalonia.Helpers.ShippedAsset.Open(FaceUri)) using (var dst = File.Create(poster)) src.CopyTo(dst);
            File.WriteAllBytes(clip, new byte[16]);
            // The marked form ChaosGifCascadeOverlay.PickFiles returns for a remote item: "\0poster\0clip".
            var marker = "\0" + poster + "\0" + clip;
            BubbleOverlay.PickFlashFace = _ => marker;
            ChaosFlashOverlay.SkipPlatformChecksForTests = true;   // headless: the credit window passes ScrolllerCreditChip.Hold
            var holders = ScrolllerCreditChip.HolderCount;
            BubbleOverlay.Field.Bubbles.Add(b);
            FlashClipPlayer.Create = (_, _, _, _) => new Probe();
            BubbleOverlay.LoadFlashFace(b);
            for (int i = 0; i < 300 && !BubbleOverlay.TeaseFaces.ContainsKey(b); i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            Assert.True(BubbleOverlay.TeaseFaces.ContainsKey(b), "the remote poster never showed on the bubble");
            Assert.Equal(marker, flash.ImagePath);   // the clip travels with the picture
            // WPF BubbleService.cs:5489, :5698: "via Scrolller" is up while the remote face shows, and goes with it.
            Assert.Equal(holders + 1, ScrolllerCreditChip.HolderCount);

            // WPF FlashService.cs:1215, :1226: the delivered remote picture plays its clip.
            FlashOverlay.CloseAll(final: false);
            FlashOverlay.OverlaysAvailable = () => true;
            FlashOverlay.Present = (_, _, _) => true;
            FlashOverlay.VoiceLead = () => Task.CompletedTask;
            FlashOverlay.After = (action, _) => action();
            FlashClipPlayer.Create = (path, _, _, _) => { started = path; return new Probe(); };
            host.Show();
            var bounds = host.Screens.All[0].Bounds;
            ConditioningControlPanel.Services.Remote.RemoteScreenFeed.Open();
            FlashOverlay.TriggerOwned(host, 1, 60_000, null, false, null,
                delivery: new FlashOverlay.Delivered(flash.ImagePath!, bounds.X + bounds.Width / 2.0, bounds.Y + bounds.Height / 2.0, 80));
            for (int i = 0; i < 300 && FlashOverlay.Active.Count == 0; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            Assert.Single(FlashOverlay.Active);
            Assert.Equal(clip, started);
            Assert.NotNull(FlashOverlay.Active[0].Window.CreditMark);   // the delivered lead carries its own credit (WPF FlashService.cs:2045-2059)
            // WPF RemoteControlService.Screen.cs:117-120: the remote screen shows it as an online picture.
            Assert.Contains(ConditioningControlPanel.Services.Remote.RemoteScreenFeed.Read().Events, e => e.Kind == "flash" && e.Src == "online");
            BubbleOverlay.Field.Bubbles.Remove(b);
            BubbleOverlay.PruneTeaseFaces();
            Assert.Equal(holders, ScrolllerCreditChip.HolderCount);
        }
        finally
        {
            ConditioningControlPanel.Services.Remote.RemoteScreenFeed.Close();
            FlashOverlay.CloseAll(final: false);
            host.Close();
            (FlashOverlay.OverlaysAvailable, FlashOverlay.Present, FlashOverlay.VoiceLead, FlashOverlay.After, FlashClipPlayer.Create) = seams;
            BubbleOverlay.PickFlashFace = pick;
            BubbleOverlay.Field.Bubbles.Remove(b);
            BubbleOverlay.PruneTeaseFaces();
            if (BubbleOverlay.TeaseFaces.Remove(b, out var face)) foreach (var f in face.Frames) f.Dispose();
            ScrolllerCreditChip.Release(b);
            ChaosFlashOverlay.SkipPlatformChecksForTests = skip;
            File.Delete(poster);
            File.Delete(clip);
        }
    });

    [Fact]
    public Task A_delivered_remote_picture_is_recorded_by_its_Scrolller_url() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var s = CoreSettings.Current;
        var saved = (s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented);
        var remote = (RemoteFlashSource.Settings, RemoteFlashSource.Fetch, RemoteFlashSource.Download, RemoteFlashSource.ClipConsumer);
        var seams = (FlashOverlay.OverlaysAvailable, FlashOverlay.Present, FlashOverlay.VoiceLead, FlashOverlay.After, FlashClipPlayer.Create, CorePaths.EffectiveAssetsProvider);
        var skip = ChaosFlashOverlay.SkipPlatformChecksForTests;
        var oldHistory = global::ConditioningControlPanel.Avalonia.App.MediaHistory;
        var dir = Directory.CreateTempSubdirectory("ccp-bubble-remote-").FullName;
        const string url = "https://v.scrolller.com/bubble-clip.mp4", posterUrl = "https://images.scrolller.com/bubble-poster.jpg";
        // The app runs RemoteFlashSource.ClipConsumer: the poster sits in .scrolller-cache/ under a sha256 name.
        var poster = Path.Combine(dir, ScrolllerDiskCache.FileNameFor(posterUrl));
        var clip = Path.Combine(dir, "clip.mp4");
        var history = new MediaHistoryService(Path.Combine(dir, "history.json"));
        var flash = new FlashPayload();
        var b = new AmbientBubble { Screen = -1, X = 100, Y = 200, Size = 100, Spec = new EffectBubbleSpec { VariantId = "flash", Payload = flash } };
        var host = new Window();
        try
        {
            using (var src = global::ConditioningControlPanel.Avalonia.Helpers.ShippedAsset.Open(FaceUri)) using (var dst = File.Create(poster)) src.CopyTo(dst);
            File.WriteAllBytes(clip, new byte[16]);
            RemoteFlashSource.CleanupCache();
            (s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented) = ("online", true, false);
            CorePaths.EffectiveAssetsProvider = () => dir;   // no local pictures: the pick is remote
            RemoteFlashSource.Settings = () => s;
            RemoteFlashSource.ClipConsumer = true;
            RemoteFlashSource.Fetch = _ => Task.FromResult((new List<FypAssetManifest.Entry> { new() { Id = "scrolller/sub/1", Url = url, PosterUrl = posterUrl, Origin = "online", Type = "video" } }, (string?)null));
            RemoteFlashSource.Download = (u, _, _) => Task.FromResult<string?>(u == posterUrl ? poster : clip);
            ChaosFlashOverlay.SkipPlatformChecksForTests = true;
            BubbleOverlay.Field.Bubbles.Add(b);
            FlashClipPlayer.Create = (_, _, _, _) => new Probe();
            BubbleOverlay.LoadFlashFace(b);
            for (int i = 0; i < 300 && !BubbleOverlay.TeaseFaces.ContainsKey(b); i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            Assert.True(BubbleOverlay.TeaseFaces.ContainsKey(b), "the remote poster never showed on the bubble");

            FlashOverlay.CloseAll(final: false);
            FlashOverlay.OverlaysAvailable = () => true;
            FlashOverlay.Present = (_, _, _) => true;
            FlashOverlay.VoiceLead = () => Task.CompletedTask;
            FlashOverlay.After = (action, _) => action();
            global::ConditioningControlPanel.Avalonia.App.MediaHistory = history;
            host.Show();
            var bounds = host.Screens.All[0].Bounds;
            FlashOverlay.TriggerOwned(host, 1, 60_000, null, false, null,
                delivery: new FlashOverlay.Delivered(flash.ImagePath!, bounds.X + bounds.Width / 2.0, bounds.Y + bounds.Height / 2.0, 80));
            for (int i = 0; i < 300 && FlashOverlay.Active.Count == 0; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            Assert.Single(FlashOverlay.Active);
            // WPF FlashService.cs:1226-1236: the history row is the item URL, so it reads "via Scrolller" and offers the online actions.
            var entry = Assert.Single(history.GetSnapshot());
            Assert.Equal(url, entry.FilePath);
            Assert.True(ScrolllerCreditRules.IsScrolllerMedia(entry.FilePath));
            Assert.True(MediaHistoryPreviewRules.Plan(entry.FilePath, entry.Type, false, remoteCached: false, remoteConsent: true).IsRemote);
        }
        finally
        {
            FlashOverlay.CloseAll(final: false);
            host.Close();
            global::ConditioningControlPanel.Avalonia.App.MediaHistory = oldHistory;
            (FlashOverlay.OverlaysAvailable, FlashOverlay.Present, FlashOverlay.VoiceLead, FlashOverlay.After, FlashClipPlayer.Create, CorePaths.EffectiveAssetsProvider) = seams;
            BubbleOverlay.Field.Bubbles.Remove(b);
            BubbleOverlay.PruneTeaseFaces();
            if (BubbleOverlay.TeaseFaces.Remove(b, out var face)) foreach (var f in face.Frames) f.Dispose();
            ScrolllerCreditChip.Release(b);
            ChaosFlashOverlay.SkipPlatformChecksForTests = skip;
            await RemoteFlashSource.Prefetching;
            RemoteFlashSource.CleanupCache();
            (RemoteFlashSource.Settings, RemoteFlashSource.Fetch, RemoteFlashSource.Download, RemoteFlashSource.ClipConsumer) = remote;
            (s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented) = saved;
            history.Dispose();
            Directory.Delete(dir, true);
        }
    });

    [Fact]
    public Task Panic_while_a_remote_face_is_up_releases_its_credit() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var remoteScope = new BubbleRemoteScope();
        var pick = BubbleOverlay.PickFlashFace;
        var skip = ChaosFlashOverlay.SkipPlatformChecksForTests;
        var poster = Path.Combine(Path.GetTempPath(), ConditioningControlPanel.Services.Fyp.Online.ScrolllerDiskCache.FileNameFor($"https://images.scrolller.com/{Guid.NewGuid():N}.png"));
        var b = new AmbientBubble { Screen = -1, X = 100, Y = 200, Size = 100, Spec = new EffectBubbleSpec { VariantId = "flash", Payload = new FlashPayload() } };
        try
        {
            using (var src = global::ConditioningControlPanel.Avalonia.Helpers.ShippedAsset.Open(FaceUri)) using (var dst = File.Create(poster)) src.CopyTo(dst);
            BubbleOverlay.PickFlashFace = _ => "\0" + poster;
            ChaosFlashOverlay.SkipPlatformChecksForTests = true;
            var holders = ScrolllerCreditChip.HolderCount;
            BubbleOverlay.Field.Bubbles.Add(b);
            BubbleOverlay.LoadFlashFace(b);
            for (int i = 0; i < 300 && !BubbleOverlay.TeaseFaces.ContainsKey(b); i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            Assert.True(BubbleOverlay.TeaseFaces.ContainsKey(b), "the remote poster never showed on the bubble");
            Assert.Equal(holders + 1, ScrolllerCreditChip.HolderCount);

            // WPF BubbleService.cs:5698 Destroy: panic takes the face and its "via Scrolller" with it.
            PanicSurfaces.All.Single(x => x.Id == "bubble-host").Stop(null!);
            Assert.False(BubbleOverlay.TeaseFaces.ContainsKey(b));
            Assert.Equal(holders, ScrolllerCreditChip.HolderCount);
        }
        finally
        {
            BubbleOverlay.PickFlashFace = pick;
            BubbleOverlay.Field.Bubbles.Remove(b);
            BubbleOverlay.PruneTeaseFaces();
            if (BubbleOverlay.TeaseFaces.Remove(b, out var face)) foreach (var f in face.Frames) f.Dispose();
            ScrolllerCreditChip.Release(b);
            ChaosFlashOverlay.SkipPlatformChecksForTests = skip;
            Dispatcher.UIThread.RunJobs();
            File.Delete(poster);
        }
    });

    [Fact]
    public Task A_flash_face_over_the_tease_size_cap_still_animates() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var pick = BubbleOverlay.PickFlashFace;
        var gif = Path.Combine(Path.GetTempPath(), $"ccp-bubble-big-{Guid.NewGuid():N}.gif");
        var flash = new FlashPayload();
        var b = new AmbientBubble { Screen = -1, X = 100, Y = 200, Size = 100, Spec = new EffectBubbleSpec { VariantId = "flash", Payload = flash } };
        try
        {
            // A two-frame GIF padded past ChaosTuning.TEASE_ANIMATED_MAX_BYTES with comment blocks before its trailer.
            var two = Convert.FromBase64String("R0lGODlhAgACAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQAZAAAACwAAAAAAgACAAAIBgABCAQQEAAh+QQBCgABACwAAAAAAgACAIEAAP8AAAAAAAAAAAAIBgABCAQQEAA7");
            using (var f = File.Create(gif))
            {
                f.Write(two, 0, two.Length - 1);
                f.Write(new byte[] { 0x21, 0xFE });
                var block = new byte[256]; block[0] = 255;
                for (long n = 0; n * 256 <= ChaosTuning.TEASE_ANIMATED_MAX_BYTES; n++) f.Write(block);
                f.Write(new byte[] { 0x00, 0x3B });
            }
            Assert.True(new FileInfo(gif).Length > ChaosTuning.TEASE_ANIMATED_MAX_BYTES);
            BubbleOverlay.PickFlashFace = _ => gif;
            BubbleOverlay.Field.Bubbles.Add(b);
            BubbleOverlay.LoadFlashFace(b);
            for (int i = 0; i < 500 && !BubbleOverlay.TeaseFaces.ContainsKey(b); i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            // WPF BubbleService.cs:5481-5484: the size cap is Tease-only.
            Assert.True(BubbleOverlay.TeaseFaces[b].Animated, "a flash face over 3 MB showed as a still");
            Assert.Equal(2, BubbleOverlay.TeaseFaces[b].Frames.Count);
        }
        finally
        {
            BubbleOverlay.PickFlashFace = pick;
            BubbleOverlay.Field.Bubbles.Remove(b);
            BubbleOverlay.PruneTeaseFaces();
            BubbleOverlay.EndChaos();   // prunes the face and frees its animation slot
            File.Delete(gif);
        }
    });

    [Fact]
    public Task A_transparent_flash_face_shows_the_sprite_not_the_tease_disc() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var oldImage = BubbleOverlay.Image;
        var w = new BubbleOverlayWindow(0, new PixelRect(0, 0, 300, 300), 1);
        using var clear = new WriteableBitmap(new PixelSize(16, 16), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        try
        {
            BubbleOverlay.Image = null;   // the fallback circle: a known pale sprite
            BubbleOverlay.Field.Bubbles.Clear();
            (byte R, byte G, byte B) Centre(bool tease)
            {
                var b = new AmbientBubble { X = 100, Y = 100, Size = 100, Screen = 0,
                    Spec = new EffectBubbleSpec { VariantId = tease ? "tease" : "flash", IsTease = tease, Payload = new FlashPayload() } };
                BubbleOverlay.Field.Bubbles.Clear();
                BubbleOverlay.Field.Bubbles.Add(b);
                BubbleOverlay.TeaseFaces[b] = (new() { clear }, 0, Environment.TickCount64, false);
                try
                {
                    var layer = (Control)w.Content!;
                    layer.Measure(new Size(300, 300)); layer.Arrange(new Rect(0, 0, 300, 300));
                    using var image = new RenderTargetBitmap(new PixelSize(300, 300));
                    image.Render(layer);
                    var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(4);
                    try
                    {
                        image.CopyPixels(new PixelRect(150, 150, 1, 1), buf, 4, 4);
                        var px = unchecked((uint)System.Runtime.InteropServices.Marshal.ReadInt32(buf));
                        return ((byte)(px >> 16), (byte)(px >> 8), (byte)px);
                    }
                    finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
                }
                finally { BubbleOverlay.TeaseFaces.Remove(b); }
            }
            var tease = Centre(true);
            var flash = Centre(false);
            Assert.True(tease.R < 0x40, $"the Tease lost its dark disc: {tease}");   // WPF BubbleService.cs:5457
            Assert.True(flash.R > 0x80 && flash.G > 0x80 && flash.B > 0x80, $"a flash face drew the Tease's dark disc: {flash}");
        }
        finally
        {
            BubbleOverlay.Field.Bubbles.Clear();
            w.Close();
            BubbleOverlay.Image = oldImage;
        }
        return Task.CompletedTask;
    });

    private sealed class Probe : IDisposable { public void Dispose() { } }

    private sealed class SteppedClock : TimeProvider
    {
        public long Now = 1_000_000;
        public override long GetTimestamp() => Now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }
}
