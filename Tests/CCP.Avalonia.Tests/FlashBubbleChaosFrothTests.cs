using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.SuperCore;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>WPF bubble picture delivery beyond the ambient field: a Chaos run's flash bubble wears and
/// delivers its picture (BubbleService.cs:4933, :5111, :5183), and a Froth carrier takes its parts'
/// pictures in, holds "via Scrolller" for them and delivers them from its centre (BubbleService.Froth.cs:231-237, :405-437).</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class FlashBubbleChaosFrothTests
{
    private const string FaceUri = "avares://CCP.Avalonia/Resources/features/flash.png";

    private static string CopyFace(string path)
    {
        using var src = global::ConditioningControlPanel.Avalonia.Helpers.ShippedAsset.Open(FaceUri);
        using var dst = File.Create(path);
        src.CopyTo(dst);
        return path;
    }

    private static async Task WaitFor(Func<bool> done)
    {
        for (int i = 0; i < 300 && !done(); i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
    }

    private static void StartRun()
    {
        ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3 });
        ChaosRunHost.Overlay!.FinishCountdown();
        ChaosRunHost.StopTimerForTests();
    }

    [Fact]
    public Task A_chaos_flash_bubble_wears_its_picture_and_its_pop_delivers_it() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var (pick, firer, fire) = (BubbleOverlay.PickFlashFace, EffectPayload.Firer, AvApp.FireChaosFlash);
        var path = CopyFace(Path.Combine(Path.GetTempPath(), $"ccp-chaos-face-{Guid.NewGuid():N}.png"));
        FlashOverlay.Delivered? sent = null;
        bool fired = false;
        try
        {
            BubbleOverlay.PickFlashFace = _ => path;
            StartRun();
            EffectPayload.Firer = AvApp.FireChaosPayload;
            AvApp.FireChaosFlash = (_, _, _, _, _, delivery) => { fired = true; sent = delivery; };
            var flash = new FlashPayload { Strength = 50 };
            var b = BubbleOverlay.SpawnChaos(new EffectBubbleSpec { VariantId = "flash", SizePx = 200, Payload = flash });
            await WaitFor(() => BubbleOverlay.TeaseFaces.ContainsKey(b));
            Assert.True(BubbleOverlay.TeaseFaces.ContainsKey(b), "a run's flash bubble showed no picture");   // WPF BubbleService.cs:5183

            BubbleOverlay.PopChaos(b);
            Assert.True(fired, "the treat's flash never fired");
            Assert.NotNull(sent);   // WPF BubbleService.cs:4933, EffectPayload.cs:104-108
            Assert.Equal(path, sent!.Path);
            var c = BubbleOverlay.CenterPx(b);
            Assert.Equal((c.X, c.Y), (sent.X, sent.Y));
            Assert.Equal(b.Size * .60 * BubbleOverlay.ScaleFor(b), sent.Diameter, 6);
        }
        finally
        {
            ChaosRunHost.ForceShutdown();
            (BubbleOverlay.PickFlashFace, EffectPayload.Firer, AvApp.FireChaosFlash) = (pick, firer, fire);
            File.Delete(path);
        }
    });

    [Fact]
    public Task A_chaos_remote_face_holds_its_credit_and_panic_clears_it_at_every_stage() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var remoteScope = new BubbleRemoteScope();
        var pick = BubbleOverlay.PickFlashFace;
        var skip = ChaosFlashOverlay.SkipPlatformChecksForTests;
        var poster = CopyFace(Path.Combine(Path.GetTempPath(), ConditioningControlPanel.Services.Fyp.Online.ScrolllerDiskCache.FileNameFor($"https://images.scrolller.com/{Guid.NewGuid():N}.png")));
        using var gate = new ManualResetEventSlim(true);
        try
        {
            ChaosFlashOverlay.SkipPlatformChecksForTests = true;   // headless: the credit window passes ScrolllerCreditChip.Hold
            BubbleOverlay.PickFlashFace = _ => { gate.Wait(5000); return "\0" + poster; };
            var holders = ScrolllerCreditChip.HolderCount;

            // Panic while the pick is still in flight: the face never lands and nothing holds the credit.
            gate.Reset();
            StartRun();
            var early = BubbleOverlay.SpawnChaos(new EffectBubbleSpec { VariantId = "flash", SizePx = 200, Payload = new FlashPayload() });
            PanicSurfaces.All.Single(x => x.Id == "chaos").Stop(null!);
            gate.Set();
            await Task.Delay(300);
            Dispatcher.UIThread.RunJobs();
            Assert.False(BubbleOverlay.TeaseFaces.ContainsKey(early));
            Assert.Equal(holders, ScrolllerCreditChip.HolderCount);

            // WPF BubbleService.cs:5489: "via Scrolller" while the remote face is up; panic takes both.
            StartRun();
            var flash = new FlashPayload();
            var b = BubbleOverlay.SpawnChaos(new EffectBubbleSpec { VariantId = "flash", SizePx = 200, Payload = flash });
            await WaitFor(() => BubbleOverlay.TeaseFaces.ContainsKey(b));
            Assert.True(BubbleOverlay.TeaseFaces.ContainsKey(b), "the remote poster never showed on the run's bubble");
            Assert.Equal("\0" + poster, flash.ImagePath);
            Assert.Equal(holders + 1, ScrolllerCreditChip.HolderCount);
            PanicSurfaces.All.Single(x => x.Id == "chaos").Stop(null!);
            Assert.False(BubbleOverlay.TeaseFaces.ContainsKey(b));
            Assert.Equal(holders, ScrolllerCreditChip.HolderCount);
        }
        finally
        {
            gate.Set();
            ChaosRunHost.ForceShutdown();
            BubbleOverlay.PickFlashFace = pick;
            ChaosFlashOverlay.SkipPlatformChecksForTests = skip;
            Dispatcher.UIThread.RunJobs();
            File.Delete(poster);
        }
    });

    [Fact]
    public Task A_froth_carrier_keeps_a_parts_remote_picture_with_its_credit_delivers_it_and_panic_clears_it() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var skip = ChaosFlashOverlay.SkipPlatformChecksForTests;
        var provider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        var carrier = new AmbientBubble { Screen = -1, X = 100, Y = 100, Size = 200, Clickable = true };
        var partFlash = new FlashPayload { Ambient = true };
        var part = new AmbientBubble { Screen = -1, X = 160, Y = 160, Size = 100, Clickable = true, AmbientTrigger = true,
            Spec = new EffectBubbleSpec { VariantId = "flash", Payload = partFlash } };
        try
        {
            CoreSettings.ServiceProvider = () => service;
            using var remoteScope = new BubbleRemoteScope();
            ChaosFlashOverlay.SkipPlatformChecksForTests = true;
            var holders = ScrolllerCreditChip.HolderCount;
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.Field.Bubbles.Add(carrier);
            BubbleOverlay.Field.Bubbles.Add(part);
            // The part shows a remote face and holds "via Scrolller" for it (as LoadFlashFace and LoadTeaseFace leave it:
            // the pick first, WPF _flashFacePath, then the payload's picture once the face drew).
            part.FlashFacePath = "\0poster.png";
            partFlash.ImagePath = "\0poster.png";
            BubbleOverlay.TeaseFaces[part] = (new() { new Bitmap(global::ConditioningControlPanel.Avalonia.Helpers.ShippedAsset.Open(FaceUri)) }, 100, Environment.TickCount64, false);
            Assert.True(ScrolllerCreditChip.Hold(part, default));
            Assert.Equal(holders + 1, ScrolllerCreditChip.HolderCount);

            BubbleOverlay.Field.StepFroth(true, 0.03, 45, FrothOptions.MaxSizeDefault, _ => { });
            Assert.DoesNotContain(part, BubbleOverlay.Field.Bubbles);   // merged into the carrier
            BubbleOverlay.PruneTeaseFaces();
            // WPF BubbleService.Froth.cs:405-437: the picture moves in as a still and the credit stays up.
            Assert.False(BubbleOverlay.TeaseFaces.ContainsKey(part));
            Assert.Single(BubbleOverlay.FrothFaces[carrier]);
            Assert.Equal(holders + 1, ScrolllerCreditChip.HolderCount);

            // WPF BubbleService.Froth.cs:231-237: the part's picture leaves from the carrier's centre.
            BubbleOverlay.Pop(carrier);
            var c = BubbleOverlay.CenterPx(carrier);
            var sent = FlashOverlay.DeliveryOf(partFlash);
            Assert.NotNull(sent);
            Assert.Equal(("\0poster.png", c.X, c.Y), (sent!.Path, sent.X, sent.Y));
            Assert.Equal(carrier.FrothRadius * BubbleOverlay.ScaleFor(carrier), sent.Diameter, 6);

            // Panic: the carrier's pictures and its credit go with it.
            PanicSurfaces.All.Single(x => x.Id == "bubble-host").Stop(null!);
            Assert.False(BubbleOverlay.FrothFaces.ContainsKey(carrier));
            Assert.Equal(holders, ScrolllerCreditChip.HolderCount);
        }
        finally
        {
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.PruneTeaseFaces();
            if (BubbleOverlay.TeaseFaces.Remove(part, out var face)) foreach (var f in face.Frames) f.Dispose();
            ScrolllerCreditChip.Release(part);
            ScrolllerCreditChip.Release(carrier);
            ChaosFlashOverlay.SkipPlatformChecksForTests = skip;
            CoreSettings.ServiceProvider = provider;
            Dispatcher.UIThread.RunJobs();
        }
        return Task.CompletedTask;
    });

    // WPF BubbleService.Froth.cs:231-237, :401, :432: a part carries its pick (_flashFacePath) from the moment it
    // was picked, so a part whose face never loaded still delivers that picture, with "via Scrolller".
    [Fact]
    public Task A_froth_part_whose_face_never_loaded_still_delivers_its_picture_with_the_credit() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var skip = ChaosFlashOverlay.SkipPlatformChecksForTests;
        var provider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        var carrier = new AmbientBubble { Screen = -1, X = 100, Y = 100, Size = 200, Clickable = true };
        var partFlash = new FlashPayload { Ambient = true };
        var part = new AmbientBubble { Screen = -1, X = 160, Y = 160, Size = 100, Clickable = true, AmbientTrigger = true,
            Spec = new EffectBubbleSpec { VariantId = "flash", Payload = partFlash } };
        try
        {
            CoreSettings.ServiceProvider = () => service;
            using var remoteScope = new BubbleRemoteScope();
            ChaosFlashOverlay.SkipPlatformChecksForTests = true;
            var holders = ScrolllerCreditChip.HolderCount;
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.Field.Bubbles.Add(carrier);
            BubbleOverlay.Field.Bubbles.Add(part);
            // Picked, but the face never drew: no TeaseFaces entry, no ImagePath on the payload yet.
            part.FlashFacePath = "\0poster.png\0\0https://scrolller.com/x";
            Assert.False(BubbleOverlay.TeaseFaces.ContainsKey(part));
            Assert.Null(partFlash.ImagePath);

            BubbleOverlay.Field.StepFroth(true, 0.03, 45, FrothOptions.MaxSizeDefault, _ => { });
            Assert.DoesNotContain(part, BubbleOverlay.Field.Bubbles);
            BubbleOverlay.PruneTeaseFaces();
            Assert.False(BubbleOverlay.FrothFaces.ContainsKey(carrier));          // no still to draw
            Assert.Equal(holders + 1, ScrolllerCreditChip.HolderCount);           // but the credit came in

            BubbleOverlay.Pop(carrier);
            var c = BubbleOverlay.CenterPx(carrier);
            var sent = FlashOverlay.DeliveryOf(partFlash);
            Assert.NotNull(sent);
            Assert.Equal((part.FlashFacePath, c.X, c.Y), (sent!.Path, sent.X, sent.Y));
            Assert.True(FlashOverlay.IsRemoteLead(sent));                         // the flash window wears "via Scrolller"

            PanicSurfaces.All.Single(x => x.Id == "bubble-host").Stop(null!);
            Assert.Equal(holders, ScrolllerCreditChip.HolderCount);
        }
        finally
        {
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.PruneTeaseFaces();
            ScrolllerCreditChip.Release(part);
            ScrolllerCreditChip.Release(carrier);
            ChaosFlashOverlay.SkipPlatformChecksForTests = skip;
            CoreSettings.ServiceProvider = provider;
            Dispatcher.UIThread.RunJobs();
        }
        return Task.CompletedTask;
    });

    // WPF BubbleService.Froth.cs:233-238: only the part's pick (FacePath) is re-aimed at the carrier; a part with no
    // pick fires its payload as it stands, with no origin, whatever the payload itself holds (2026-12-09).
    [Fact]
    public Task A_froth_part_with_no_pick_fires_its_payload_untouched() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var skip = ChaosFlashOverlay.SkipPlatformChecksForTests;
        var provider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        var carrier = new AmbientBubble { Screen = -1, X = 100, Y = 100, Size = 200, Clickable = true };
        var partFlash = new FlashPayload { Ambient = true, ImagePath = "pics/local.png" };
        var part = new AmbientBubble { Screen = -1, X = 160, Y = 160, Size = 100, Clickable = true, AmbientTrigger = true,
            Spec = new EffectBubbleSpec { VariantId = "flash", Payload = partFlash } };
        try
        {
            CoreSettings.ServiceProvider = () => service;
            ChaosFlashOverlay.SkipPlatformChecksForTests = true;
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.Field.Bubbles.Add(carrier);
            BubbleOverlay.Field.Bubbles.Add(part);
            Assert.Null(part.FlashFacePath);

            BubbleOverlay.Field.StepFroth(true, 0.03, 45, FrothOptions.MaxSizeDefault, _ => { });
            Assert.DoesNotContain(part, BubbleOverlay.Field.Bubbles);
            BubbleOverlay.PruneTeaseFaces();

            BubbleOverlay.Pop(carrier);
            Assert.Null(partFlash.OriginPx);                                     // not re-aimed at the carrier
            Assert.Equal("pics/local.png", partFlash.ImagePath);
            PanicSurfaces.All.Single(x => x.Id == "bubble-host").Stop(null!);
        }
        finally
        {
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.PruneTeaseFaces();
            ScrolllerCreditChip.Release(part);
            ScrolllerCreditChip.Release(carrier);
            ChaosFlashOverlay.SkipPlatformChecksForTests = skip;
            CoreSettings.ServiceProvider = provider;
            Dispatcher.UIThread.RunJobs();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_froth_carrier_draws_the_pictures_it_took_in() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>().UseSkia().WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var oldImage = BubbleOverlay.Image;
        var w = new BubbleOverlayWindow(0, new PixelRect(0, 0, 300, 300), 1);
        var blue = new WriteableBitmap(new PixelSize(16, 16), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = blue.Lock())
            for (int i = 0; i < 16 * 16; i++) System.Runtime.InteropServices.Marshal.WriteInt32(fb.Address, i * 4, unchecked((int)0xFF0000FF));
        var carrier = new AmbientBubble { X = 100, Y = 100, Size = 100, Screen = 0 };
        try
        {
            BubbleOverlay.Image = null;   // the fallback circle: a known pale sprite
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.Field.Bubbles.Add(carrier);
            BubbleOverlay.FrothFaces[carrier] = new() { blue };
            var layer = (Control)w.Content!;
            layer.Measure(new Size(300, 300)); layer.Arrange(new Rect(0, 0, 300, 300));
            using var image = new RenderTargetBitmap(new PixelSize(300, 300));
            image.Render(layer);
            var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(4);
            try
            {
                image.CopyBgraPixels(new PixelRect(150, 150, 1, 1), buf, 4, 4);
                var px = unchecked((uint)System.Runtime.InteropServices.Marshal.ReadInt32(buf));
                // WPF BubbleLayer.Froth.cs:35-72: one picture sits in the middle of the glass.
                Assert.True((px & 0xFF) > 0x80 && ((px >> 16) & 0xFF) < 0x60, $"the carrier did not draw its picture: {px:X8}");
            }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
        }
        finally
        {
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.PruneTeaseFaces();   // disposes the still with its carrier
            w.Close();
            BubbleOverlay.Image = oldImage;
        }
        return Task.CompletedTask;
    });
}
