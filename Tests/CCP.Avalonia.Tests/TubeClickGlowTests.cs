using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Avalonia.Helpers;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class TubeClickGlowTests
{
    [Fact]
    public Task ClickPulsesAndPanicRestoresTheAvatarShadow() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var settings = CoreSettings.Current;
        var enabled = settings.AvatarEnabled;
        settings.AvatarEnabled = true;
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            var tube = Assert.IsType<ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow>(shell.Tube);
            var image = tube.FindControl<Image>("ImgAvatar")!;
            // Use one known static layer regardless of the saved avatar or Rain settings.
            foreach (var name in new[] { "ImgAvatarB", "ImgAvatarAnimated", "ImgAvatarAnimatedB" })
                tube.FindControl<Image>(name)!.IsVisible = false;
            image.IsVisible = true;
            image.Opacity = 1;
            using var bitmap = new WriteableBitmap(new PixelSize(1, 1), new Vector(96, 96));
            image.Source = bitmap;
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
            var original = Assert.IsType<DropShadowEffect>(image.Effect);
            tube.HandleAvatarClick();
            var glow = Assert.IsType<DropShadowEffect>(image.Effect);
            Assert.NotSame(original, glow);
            tube.StepAvatarGlow(200);
            Assert.Equal(60, glow.BlurRadius);
            Assert.Equal(1, glow.Opacity);
            tube.StepAvatarGlow(300);
            Assert.Equal(40, glow.BlurRadius);
            Assert.Equal(0.8, glow.Opacity, 2);
            tube.StepAvatarGlow(400);
            Assert.Same(original, image.Effect);

            tube.HandleAvatarClick();
            tube.StepAvatarGlow(200);
            PanicSurfaces.All.Single(x => x.Id == "tube-speech").Stop(shell);
            Assert.Same(original, image.Effect);
            tube.StepAvatarGlow(200);
            Assert.Same(original, image.Effect);

            // A new click is user initiated, so panic's trigger quiet must not suppress it.
            ConditioningControlPanel.Services.Safety.PanicAftermath.ArmQuiet();
            Assert.True(ConditioningControlPanel.Services.Safety.PanicAftermath.TriggersSilenced());
            tube.HandleAvatarClick();
            var afterPanic = Assert.IsType<DropShadowEffect>(image.Effect);
            Assert.NotSame(original, afterPanic);
            tube.StepAvatarGlow(200);
            Assert.Equal(60, afterPanic.BlurRadius);
            Assert.Equal(1, afterPanic.Opacity);
            tube.StepAvatarGlow(400);
            Assert.Same(original, image.Effect);

            tube.HandleAvatarClick();
            tube.StepAvatarGlow(200);
            PanicSurfaces.All.Single(x => x.Id == "tube-speech").Stop(shell);
            Assert.Same(original, image.Effect);
        }
        finally
        {
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
            shell.MarkExitRequestedForTest();
            shell.Close();
            settings.AvatarEnabled = enabled;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ClickGlowUsesSharedBeatAndStopsOnPanicOrHide() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var settings = CoreSettings.Current;
        var enabled = settings.AvatarEnabled;
        var previousTime = BeatLoop.Time;
        var clock = new SteppedTime();
        BeatLoop.Time = clock;
        settings.AvatarEnabled = true;
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            var tube = Assert.IsType<ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow>(shell.Tube);
            var image = tube.FindControl<Image>("ImgAvatar")!;
            foreach (var name in new[] { "ImgAvatarB", "ImgAvatarAnimated", "ImgAvatarAnimatedB" })
                tube.FindControl<Image>(name)!.IsVisible = false;
            image.IsVisible = true;
            image.Opacity = 1;
            using var bitmap = new WriteableBitmap(new PixelSize(1, 1), new Vector(96, 96));
            image.Source = bitmap;
            var original = Assert.IsType<DropShadowEffect>(image.Effect);

            tube.HandleAvatarClick();
            var glow = Assert.IsType<DropShadowEffect>(image.Effect);
            var loop = Assert.Single(BeatLoop.Running.Where(x => ReferenceEquals(x.Owner, image)));
            Assert.True(loop.OnFrameBeat);
            clock.Advance(TimeSpan.FromMilliseconds(200));
            BeatLoop.StepAll();
            Assert.Equal(60, glow.BlurRadius);
            clock.Advance(TimeSpan.FromMilliseconds(200));
            BeatLoop.StepAll();
            Assert.Same(original, image.Effect);
            Assert.False(loop.IsRunning);

            tube.HandleAvatarClick();
            loop = Assert.Single(BeatLoop.Running.Where(x => ReferenceEquals(x.Owner, image)));
            PanicSurfaces.All.Single(x => x.Id == "tube-speech").Stop(shell);
            Assert.False(loop.IsRunning);
            Assert.Same(original, image.Effect);

            tube.HandleAvatarClick();
            loop = Assert.Single(BeatLoop.Running.Where(x => ReferenceEquals(x.Owner, image)));
            image.IsVisible = false;
            Assert.False(loop.IsRunning);
            Assert.Same(original, image.Effect);
        }
        finally
        {
            shell.MarkExitRequestedForTest();
            shell.Close();
            settings.AvatarEnabled = enabled;
            BeatLoop.Time = previousTime;
        }
        return Task.CompletedTask;
    });

    /// <summary>WPF ChatInput.cs:118-141 pulses ImgAvatarAnimated's shadow too: here the animated layer has no
    /// Effect, so the click crossfades its baked glow into a wide (blur 60, opacity 1) bake and back, and
    /// panic ends it. Gentle visuals stretch the rise to 300 ms.</summary>
    [Fact]
    public Task ClickPulsesTheAnimatedLayersBakedGlowWithoutAnEffect() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        // Gentle Visuals reads the settings SERVICE (GentleVisuals.On): with none seeded it is always off.
        var oldProvider = CoreSettings.ServiceProvider;
        var dir = System.IO.Directory.CreateTempSubdirectory("tube-glow-");
        var service = new ConditioningControlPanel.Services.SettingsService(System.IO.Path.Combine(dir.FullName, "settings.json"));
        CoreSettings.ServiceProvider = () => service;
        var settings = CoreSettings.Current;
        var enabled = settings.AvatarEnabled;
        var gentle = settings.GentleVisuals;
        // The pulse's beat reads a stepped clock: under load a real frame could land past its 400 ms and end it.
        var previousTime = BeatLoop.Time;
        var clock = new SteppedTime();
        BeatLoop.Time = clock;
        double since = 0;
        void At(double ms) { clock.Advance(TimeSpan.FromMilliseconds(ms - since)); since = ms; BeatLoop.StepAll(); }
        settings.AvatarEnabled = true;
        settings.GentleVisuals = false;
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            var tube = Assert.IsType<ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow>(shell.Tube);
            // On screen first: a hidden tube parks the pulse's beat loop, which ends the pulse (BeatLoop.OnParked),
            // and showing it settles the portrait, so the layer is set up after.
            CoreSettings.Current.GentleVisuals = false;
            if (!tube.IsVisible) tube.Show();
            Dispatcher.UIThread.RunJobs();
            var layer = tube.FindControl<ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarGlowImage>("ImgAvatarAnimatedB")!;
            tube.FindControl<Image>("ImgAvatarAnimated")!.IsVisible = false;
            layer.IsVisible = true;
            layer.Transitions = null;   // a clip crossfade in flight would ease the opacity set below
            layer.Opacity = 1;
            using var bitmap = new WriteableBitmap(new PixelSize(40, 60), new Vector(96, 96));
            layer.Source = bitmap;
            layer.ShowGlow(GlowCells());
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
            Assert.True(layer.HasGlow);
            Assert.Null(layer.Effect);

            tube.HandleAvatarClick(); since = 0;
            Assert.True(layer.IsEffectivelyVisible);
            Assert.Null(layer.Effect);
            At(100);
            Assert.Equal(0.5, layer.GlowPulse, 3);
            Assert.True(layer.HasPulseGlow);
            At(200);
            Assert.Equal(1, layer.GlowPulse, 3);
            At(300);
            Assert.Equal(0.5, layer.GlowPulse, 3);
            At(400);
            Assert.Equal(0, layer.GlowPulse);
            Assert.False(layer.HasPulseGlow);
            Assert.True(layer.HasGlow);   // the resting glow stays
            Assert.Null(layer.Effect);

            tube.HandleAvatarClick(); since = 0;
            At(200);
            PanicSurfaces.All.Single(x => x.Id == "tube-speech").Stop(shell);
            Assert.Equal(0, layer.GlowPulse);
            tube.StepAvatarGlow(250);
            Assert.Equal(0, layer.GlowPulse);

            CoreSettings.Current.GentleVisuals = true;   // the live settings object (the shell may have swapped it)
            tube.HandleAvatarClick(); since = 0;
            At(200);
            Assert.True(layer.GlowPulse < 0.7, $"gentle rise reached {layer.GlowPulse} at 200 ms");
            At(300);
            Assert.Equal(1, layer.GlowPulse, 3);
            At(500);
            Assert.Equal(0, layer.GlowPulse);
        }
        finally
        {
            ConditioningControlPanel.Services.Safety.PanicAftermath.EndQuiet();
            settings.GentleVisuals = gentle;
            CoreSettings.Current.GentleVisuals = gentle;
            shell.MarkExitRequestedForTest();
            shell.Close();
            settings.AvatarEnabled = enabled;
            BeatLoop.Time = previousTime;
            CoreSettings.ServiceProvider = oldProvider;
            try { dir.Delete(true); } catch { }
        }
        return Task.CompletedTask;
    });

    private static ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarGlowCells GlowCells()
    {
        const int w = 40, h = 60, stride = w * 4;
        var px = new byte[stride * h];
        for (int y = 20; y < 40; y++) for (int x = 12; x < 28; x++) px[y * stride + x * 4 + 3] = 255;
        return ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarGlow.Bake(px, w, h, stride, dipPerPixel: 1, blurRadiusDip: 10, opacity: 0.6);
    }

    /// <summary>The wide bake reaches further than the resting glow, from the baked cells alone.</summary>
    [Fact]
    public void WideGlowSpreadsPastTheRestingGlow()
    {
        var cells = GlowCells();
        var wide = ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarGlow.Widen(cells)!;
        Assert.True(wide.PadFine > cells.Pad);
        Assert.Equal(4, wide.Factor);
        // A frame cell 7 cells (14 DIP) left of the blob: past the resting glow's reach, inside the wide one.
        int fy = 30 / cells.Cell + cells.Pad, fx = 12 / cells.Cell + cells.Pad - 7;
        Assert.Equal(0, cells.Glow![fy * cells.Cols + fx]);
        byte WideAt(int fineX, int fineY) => wide.Glow[((fineY + wide.PadFine) / wide.Factor) * wide.Cols + (fineX + wide.PadFine) / wide.Factor];
        Assert.True(WideAt(fx, fy) > 0, "the wide glow reaches 14 DIP out");
        int cx = 20 / cells.Cell + cells.Pad;
        Assert.True(WideAt(cx, fy) >= WideAt(fx, fy), "brightest over her");
        Assert.True(wide.Glow.Length < cells.Glow.Length, "coarse cells keep the bake small");
        // IN and OUT: up over the rise, down over 200 ms.
        Assert.Equal(0.5, ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow.AvatarGlowAmount(100, 200), 3);
        Assert.Equal(1, ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow.AvatarGlowAmount(200, 200), 3);
        Assert.Equal(0.5, ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow.AvatarGlowAmount(300, 200), 3);
        Assert.Equal(0, ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow.AvatarGlowAmount(400, 200), 3);
        Assert.Equal(2.0 / 3, ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow.AvatarGlowAmount(200, 300), 3);
    }
}
