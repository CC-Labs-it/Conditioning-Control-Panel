using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Desk proof for the right-dock mirror of her 3D tube (owner 2026-12-10): draws the tube headless docked left
/// and docked right with her real encrypted pack, then the drawn tube (the pill on Classic) the same two ways as the
/// reference. Runs only when CCP_TUBE_FLIP_PROOF_DIR names a folder and CCP_AVATAR3D_PACK names her pack, so CI skips it.</summary>
[Collection(RunsAloneCollection.Name)]
public class AvatarTubeFlipProofRenderTests
{
    [Fact]
    public Task RendersTheTubeDockedLeftAndRight() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var dir = Environment.GetEnvironmentVariable("CCP_TUBE_FLIP_PROOF_DIR");
        if (string.IsNullOrEmpty(dir)) Assert.Skip("CCP_TUBE_FLIP_PROOF_DIR not set");
        var packDir = Environment.GetEnvironmentVariable("CCP_AVATAR3D_PACK");
        if (string.IsNullOrEmpty(packDir) || !File.Exists(Path.Combine(packDir, "pack.bin"))) Assert.Skip("CCP_AVATAR3D_PACK names no pack");
        if (Application.Current == null) AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().WithInterFont()
            .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        using var pack = Avatar3dTestPack.Use(packDir!);
        Directory.CreateDirectory(dir!);

        var root = Path.Combine(Path.GetTempPath(), "tube-flip-proof-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var service = new SettingsService(Path.Combine(root, "settings.json"));
        service.Current.AvatarGeneration = "v2"; service.Current.AvatarEnabled = true; service.Current.AvatarTubeDetached = false;
        var (savedSettings, savedMod) = (CoreSettings.ServiceProvider, CoreMods.ActiveModIdProvider);
        CoreSettings.ServiceProvider = () => service; CoreMods.ActiveModIdProvider = () => "builtin-ccp-default";
        var main = new Window { Width = 1000, Height = 700, Position = new PixelPoint(2000, 200) };
        AvatarTubeWindow? tube = null;
        var notes = new System.Text.StringBuilder();
        try
        {
            main.Show();
            tube = new AvatarTubeWindow(main);
            tube.Show(); Dispatcher.UIThread.RunJobs();
            await tube.RefreshRainPlayback();
            for (int i = 0; i < 80 && !tube.Tube3dShowing; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
            Assert.True(tube.Tube3dShowing, "her 3D tube from the pack");

            async Task Save(string file)
            {
                for (int i = 0; i < 30; i++) { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
                HeadlessRendering.RenderLiveTree(tube!);
                var frame = tube!.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                frame.Save(Path.Combine(dir!, file));
                tube.TryMeasureArtInsetsPx(out var l, out var r, out var axis);
                notes.AppendLine($"{file}: 3D {tube.Tube3dShowing}, frame flipped {tube.IsTubeArtFlipped}, 3D flipped {tube.IsTube3dArtFlipped}, "
                    + $"main x {main.Position.X}..{main.Position.X + (int)main.ClientSize.Width}, tube x {tube.Position.X} w {(int)tube.Width}, insets {l}/{r} axis {axis:F1}, input rect {tube.InputRect}");
            }

            await Save("01-3d-docked-left.png");
            main.Position = new PixelPoint(0, 200); Dispatcher.UIThread.RunJobs();
            await Save("02-3d-docked-right.png");

            // The reference: the drawn tube (WPF's rule, ported in ApplyTubeArtFlip) the same two ways.
            service.Current.AvatarGeneration = "v1";
            await tube.RefreshRainPlayback(); Dispatcher.UIThread.RunJobs();
            for (int i = 0; i < 40 && tube.Tube3dShowing; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
            main.Position = new PixelPoint(2000, 200); Dispatcher.UIThread.RunJobs();
            await Save("03-drawn-docked-left.png");
            main.Position = new PixelPoint(0, 200); Dispatcher.UIThread.RunJobs();
            await Save("04-drawn-docked-right.png");
            File.WriteAllText(Path.Combine(dir!, "notes.txt"), notes.ToString());
        }
        finally
        {
            tube?.Close(); main.Close(); Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = savedSettings; CoreMods.ActiveModIdProvider = savedMod;
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    });
}
