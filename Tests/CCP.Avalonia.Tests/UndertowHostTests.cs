using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls.Super;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Super;
using ConditioningControlPanel.SuperCore;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane G7: Super Undertow rides the Windows Brain Drain blur host (WPF BrainDrainLayer.Update and
/// Render). The host hands its captured frames to an <see cref="UndertowCanvas"/> per monitor, steps the lens
/// once a beat, repaints only on a new frame or a moved lens (WPF #853) and stops the lens with the blur.
/// A stand-in pump supplies the frames; nothing reads the desk's screen or mouse.</summary>
public sealed class UndertowHostTests
{
    private static Task Run(bool premium, MotionLevel motion, Func<Window, AppSettings, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current == null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var provider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        var saved = (CoreEntitlement.HasPremiumProvider, SuperAccess.TryingProvider, SuperStageHost.CursorProvider,
            SuperStageHost.ClickProvider, UndertowOverlay.BlurShowing, CoreSession.IsEngineRunningProvider, UndertowOverlay.ClickProvider);
        var bd = (BrainDrainOverlay.Prepare, BrainDrainOverlay.Capture, BrainDrainOverlay.Alpha, BrainDrainOverlay.Screens,
            BrainDrainOverlay.CreatePump, BrainDrainOverlay.InvalidateFrame, BrainDrainOverlay.Raise, BrainDrainOverlay.Below);
        var platform = (BrainDrainOverlay.FramesAvailable, BrainDrainOverlay.Unmanage, BrainDrainOverlay.PrepareInput);
        var notices = global::ConditioningControlPanel.Avalonia.App.Notifications;
        var all = Environment.GetEnvironmentVariable("CCP_SUPER_ALL");
        Window? owner = null;
        try
        {
            Environment.SetEnvironmentVariable("CCP_SUPER_ALL", null);   // the gate as shipped
            global::ConditioningControlPanel.Avalonia.App.Notifications = new();
            var s = service.Current;
            s.BrainDrainEnabled = true;
            s.BrainDrainBlurStrength = 100;
            s.DualMonitorEnabled = false;
            s.BrainDrainKeepPicturesClear = false;
            s.SuperModes = SuperModeRule.With(s.SuperModes, SuperEffect.Undertow, SuperMode.Both);
            (s.MotionLevel, s.GentleVisuals) = (motion, false);
            CoreSettings.ServiceProvider = () => service;
            CoreEntitlement.HasPremiumProvider = () => premium;
            SuperAccess.TryingProvider = () => null;
            SuperStageHost.CursorProvider = () => (400, 300);
            SuperStageHost.ClickProvider = () => (false, false);
            UndertowOverlay.ClickProvider = () => (false, false);
            CoreSession.IsEngineRunningProvider = () => true;
            // The shipped seam: the lens follows the host's frames, not a stand-in flag.
            UndertowOverlay.BlurShowing = () => BrainDrainOverlay.CarriesFrames;
            BrainDrainOverlay.CloseAll();
            BrainDrainOverlay.Prepare = _ => true;
            BrainDrainOverlay.Capture = (_, _) => true;
            BrainDrainOverlay.Alpha = (w, a) => w.Opacity = a;
            BrainDrainOverlay.Raise = _ => { };
            BrainDrainOverlay.Below = (_, _) => { };
            // The stub pumps are a desktop that gives frames (Windows, or Linux with a frame source). Unstubbed, a Linux
            // runner reads FramesAvailable false and the 500 ms Reconcile tears the framed host down mid-test
            // (BrainDrainOverlay.cs:367), so the canvas had nothing to draw on the Linux shard only.
            BrainDrainOverlay.FramesAvailable = () => true;
            BrainDrainOverlay.PrepareInput = _ => true;
            BrainDrainOverlay.Unmanage = (_, _) => true;
            BrainDrainOverlay.Screens = _ => new[] { (new PixelRect(0, 0, 800, 600), 1.0, true) };
            owner = new Window(); owner.Show();
            await body(owner, s);
        }
        finally
        {
            BrainDrainOverlay.CloseAll();
            owner?.Close();
            UndertowOverlay.Stop();
            (CoreEntitlement.HasPremiumProvider, SuperAccess.TryingProvider, SuperStageHost.CursorProvider,
                SuperStageHost.ClickProvider, UndertowOverlay.BlurShowing, CoreSession.IsEngineRunningProvider, UndertowOverlay.ClickProvider) = saved;
            (BrainDrainOverlay.Prepare, BrainDrainOverlay.Capture, BrainDrainOverlay.Alpha, BrainDrainOverlay.Screens,
                BrainDrainOverlay.CreatePump, BrainDrainOverlay.InvalidateFrame, BrainDrainOverlay.Raise, BrainDrainOverlay.Below) = bd;
            (BrainDrainOverlay.FramesAvailable, BrainDrainOverlay.Unmanage, BrainDrainOverlay.PrepareInput) = platform;
            global::ConditioningControlPanel.Avalonia.App.Notifications = notices;
            Environment.SetEnvironmentVariable("CCP_SUPER_ALL", all);
            CoreSettings.ServiceProvider = provider;
        }
    });

    /// <summary>A pump that hands out <paramref name="frames"/> quarter-size grey frames, then nothing.</summary>
    private static void Pump(int frames)
    {
        int left = frames;
        BrainDrainOverlay.CreatePump = (_, _, _) => new BrainDrainCapturePump(() =>
        {
            if (System.Threading.Interlocked.Decrement(ref left) < 0) return null;
            var px = new byte[200 * 150 * 4];
            Array.Fill(px, (byte)0x80);
            for (int i = 3; i < px.Length; i += 4) px[i] = 255;   // the pump hands over opaque BGRA
            return new BrainDrainCapturePump.Frame(200, 150, px);
        }, TimeSpan.FromMilliseconds(10));
    }

    private static async Task<UndertowCanvas> FirstFrame()
    {
        var canvas = Assert.IsType<UndertowCanvas>(Assert.Single(BrainDrainOverlay.Active).Content);
        for (int i = 0; i < 100 && canvas.FirstFrameByte() == null; i++) { await Task.Delay(20); BrainDrainOverlay.PresentFrames(); }
        Assert.NotNull(canvas.FirstFrameByte());
        return canvas;
    }

    private static async Task Beats(int n) { for (int i = 0; i < n; i++) { await Task.Delay(33); BrainDrainOverlay.PresentFrames(); } }

    private static SKBitmap Drawn(UndertowCanvas c)
    {
        using var surface = SKSurface.Create(new SKImageInfo(800, 600, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Transparent);
        Assert.True(c.Draw(surface.Canvas));
        using var img = surface.Snapshot();
        return SKBitmap.FromImage(img);
    }

    [Fact]
    public Task The_lens_opens_in_the_Brain_Drain_blur_under_the_cursor() => Run(premium: true, MotionLevel.Full, async (owner, _) =>
    {
        Pump(1000);
        BrainDrainOverlay.Start(owner);
        Assert.True(BrainDrainOverlay.CarriesFrames);
        var canvas = await FirstFrame();
        await Beats(40);
        Assert.True(UndertowOverlay.On);
        Assert.True(UndertowOverlay.State.Placed);
        using var px = Drawn(canvas);
        Assert.True(px.GetPixel(400, 300).Alpha < 40, "sharp under the cursor");
        Assert.Equal(255, px.GetPixel(60, 60).Alpha);   // the opaque blur far from it (WPF's Decal blur thins only the monitor edge)
        Assert.True(px.GetPixel(0, 0).Alpha < 255, "the blur thins at the monitor edge, as WPF's");
    });

    [Fact]
    public Task A_free_account_gets_the_plain_blur_from_the_same_canvas() => Run(premium: false, MotionLevel.Full, async (owner, _) =>
    {
        Pump(1000);
        BrainDrainOverlay.Start(owner);
        var canvas = await FirstFrame();
        await Beats(10);
        Assert.False(UndertowOverlay.On);
        using var px = Drawn(canvas);
        Assert.Equal(255, px.GetPixel(400, 300).Alpha);
    });

    /// <summary>WPF UndertowLensTests.Off_has_no_knock... and #853 on the host: a resting lens under a still
    /// cursor with no new frame asks for no repaint.</summary>
    [Fact]
    public Task A_resting_lens_with_no_new_frame_repaints_nothing() => Run(premium: true, MotionLevel.Off, async (owner, _) =>
    {
        Pump(1);
        BrainDrainOverlay.Start(owner);
        await FirstFrame();
        await Beats(5);
        Assert.True(UndertowOverlay.On);
        int repaints = 0;
        BrainDrainOverlay.InvalidateFrame = _ => repaints++;
        await Beats(5);
        Assert.Equal(0, repaints);
    });

    [Fact]
    public Task Closing_the_blur_takes_the_lens_down() => Run(premium: true, MotionLevel.Full, async (owner, _) =>
    {
        Pump(1000);
        BrainDrainOverlay.Start(owner);
        await FirstFrame();
        await Beats(10);
        Assert.True(UndertowOverlay.On);
        BrainDrainOverlay.CloseAll();   // the panic surface "brain-drain" and every stop
        Assert.False(BrainDrainOverlay.CarriesFrames);
        Assert.False(UndertowOverlay.On);
        Assert.False(UndertowOverlay.State.Placed);
    });

    /// <summary>Audit d5 A2: WPF picks the drain's route once per start (OverlayService.cs:2399-2470). With the "Unified
    /// overlay renderer" switch off it is the legacy window, a plain blur that ignores the melt (:2336-2341) and has no
    /// Undertow lens (the lens lives only in the compositor's BrainDrainLayer, :399-400). The switch flipping mid-run
    /// changes nothing until the next start.</summary>
    [Fact]
    public Task With_the_unified_renderer_off_the_drain_is_a_plain_blur_with_no_melt_and_no_lens() => Run(premium: true, MotionLevel.Full, async (owner, s) =>
    {
        s.UnifiedOverlayHost = false;
        s.BrainDrainMeltEnabled = true;
        var looks = new List<BrainDrainOverlay.PumpLook>();
        Pump(1000);
        var make = BrainDrainOverlay.CreatePump;
        BrainDrainOverlay.CreatePump = (b, i, look) => { looks.Add(look); return make(b, i, look); };
        BrainDrainOverlay.Start(owner);
        await FirstFrame();
        await Beats(10);
        Assert.False(BrainDrainOverlay.RunOnStage);
        Assert.NotEmpty(looks);
        Assert.All(looks, l => Assert.False(l.Melt));
        Assert.False(UndertowOverlay.On);

        s.UnifiedOverlayHost = true;   // mid-run: the run keeps its route
        await Beats(5);
        Assert.False(BrainDrainOverlay.RunOnStage);
        Assert.False(UndertowOverlay.On);

        BrainDrainOverlay.CloseAll();  // the next start reads the switch again: melt and lens are back
        looks.Clear();
        BrainDrainOverlay.Start(owner);
        await FirstFrame();
        await Beats(10);
        Assert.True(BrainDrainOverlay.RunOnStage);
        Assert.All(looks, l => Assert.True(l.Melt));
        Assert.True(UndertowOverlay.On);
    });

    /// <summary>Audit d5 A4: WPF steps the lens and repaints a moved lens on every engine frame at the display's refresh
    /// (CompositorEngine.cs:248, BrainDrainLayer.cs:344, 454-461). Here the lit lens rides its own frame clock; the 30 fps
    /// beat stops stepping it while that clock runs (one step a frame, never two) and the capture pump is untouched.</summary>
    [Fact]
    public Task The_lit_lens_steps_on_its_own_frame_clock_and_the_beat_leaves_it_alone() => Run(premium: true, MotionLevel.Full, async (owner, _) =>
    {
        Pump(1000);
        BrainDrainOverlay.Start(owner);
        var pumpsBefore = BrainDrainOverlay.Active.Count;
        await FirstFrame();
        await Beats(10);
        Assert.True(UndertowOverlay.On);
        Assert.True(BrainDrainOverlay.LensClockArmed);

        int repaints = 0;
        BrainDrainOverlay.InvalidateFrame = _ => repaints++;
        SuperStageHost.CursorProvider = () => (600, 300);
        BrainDrainOverlay.LensFrame();
        Assert.True(repaints > 0, "a moved lens repaints in the frame it moved");
        Assert.True(BrainDrainOverlay.LensClockRunning);
        double x = UndertowOverlay.State.X;
        BrainDrainOverlay.PresentFrames();
        Assert.Equal(x, UndertowOverlay.State.X);
        Assert.Equal(pumpsBefore, BrainDrainOverlay.Active.Count);

        BrainDrainOverlay.CloseAll();
        Assert.False(BrainDrainOverlay.LensClockArmed);
    });

    /// <summary>Stills (CCP_TEST_EVIDENCE_DIR only): the real host canvas over a real Scrolller picture, the blur captured
    /// from that picture, the lens open under the cursor; and the same run with the renderer switch off (plain blur).</summary>
    [Fact]
    public Task Stills_of_the_lens_and_of_the_plain_blur_with_the_switch_off() => Run(premium: true, MotionLevel.Full, async (owner, s) =>
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        using var desk = SteamTintVeilTests.Desktop(800, 600);
        using var small = desk.Resize(new SKImageInfo(200, 150, SKColorType.Bgra8888, SKAlphaType.Premul), SKFilterQuality.Medium);
        var bytes = small.Bytes;
        BrainDrainOverlay.CreatePump = (_, interval, look) => new BrainDrainCapturePump(
            () => new BrainDrainCapturePump.Frame(200, 150, (byte[])bytes.Clone()), TimeSpan.FromMilliseconds(10), look.Downscale, look.Melt, look.NoiseShort);
        async Task Shot(string name)
        {
            BrainDrainOverlay.Start(owner);
            var canvas = await FirstFrame();
            await Beats(40);
            using var shot = desk.Copy();
            using (var c = new SKCanvas(shot)) Assert.True(canvas.Draw(c));
            using var img = SKImage.FromBitmap(shot);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(dir, name), data.ToArray());
            BrainDrainOverlay.CloseAll();
        }
        s.BrainDrainMeltEnabled = true;
        await Shot("z11-a2-switch-on-melt-and-lens.png");
        Assert.False(UndertowOverlay.On);
        s.UnifiedOverlayHost = false;
        await Shot("z11-a2-switch-off-plain-blur-no-lens.png");
        s.UnifiedOverlayHost = true;
    });
}
