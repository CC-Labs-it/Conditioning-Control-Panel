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
            SuperStageHost.ClickProvider, UndertowOverlay.BlurShowing, CoreSession.IsEngineRunningProvider);
        var bd = (BrainDrainOverlay.Prepare, BrainDrainOverlay.Capture, BrainDrainOverlay.Alpha, BrainDrainOverlay.Screens,
            BrainDrainOverlay.CreatePump, BrainDrainOverlay.InvalidateFrame, BrainDrainOverlay.Raise, BrainDrainOverlay.Below);
        var platform = (BrainDrainOverlay.FramesAvailable, BrainDrainOverlay.Unmanage);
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
                SuperStageHost.ClickProvider, UndertowOverlay.BlurShowing, CoreSession.IsEngineRunningProvider) = saved;
            (BrainDrainOverlay.Prepare, BrainDrainOverlay.Capture, BrainDrainOverlay.Alpha, BrainDrainOverlay.Screens,
                BrainDrainOverlay.CreatePump, BrainDrainOverlay.InvalidateFrame, BrainDrainOverlay.Raise, BrainDrainOverlay.Below) = bd;
            (BrainDrainOverlay.FramesAvailable, BrainDrainOverlay.Unmanage) = platform;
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
}
