using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Desk proof for the new V2 avatar: draws the tube headless with the real clip set and writes PNGs
/// (idle, greeting, a talk clip, two emotion clips, the middle of a cross-fade). Runs only when
/// CCP_AVATAR_PROOF_DIR names a folder and CCP_AVATAR3D_PACK names her ENCRYPTED pack as the cut ships it
/// (tools/avatar3d-pack writes it; her files are not in git), so CI skips it.
/// </summary>
[Collection(RunsAloneCollection.Name)]
public class AvatarTubeProofRenderTests
{
    [Fact]
    public Task RendersTheNewSetToPngs() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var dir = Environment.GetEnvironmentVariable("CCP_AVATAR_PROOF_DIR");
        if (string.IsNullOrEmpty(dir)) Assert.Skip("CCP_AVATAR_PROOF_DIR not set");
        if (Application.Current == null) AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().WithInterFont()
            .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var packDir = Environment.GetEnvironmentVariable("CCP_AVATAR3D_PACK");
        if (string.IsNullOrEmpty(packDir) || !File.Exists(Path.Combine(packDir, "pack.bin"))) Assert.Skip("CCP_AVATAR3D_PACK names no pack");
        using var pack = Avatar3dTestPack.Use(packDir!);
        Assert.True(ShippedAsset.Exists("avatar3d_emotes/emotes.json"), "the pack opens and holds her clips");
        Directory.CreateDirectory(dir!);

        var root = Path.Combine(Path.GetTempPath(), "avatar3d-proof-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var service = new SettingsService(Path.Combine(root, "settings.json"));
        service.Current.AvatarGeneration = "v2"; service.Current.AvatarEnabled = true;
        var (savedSettings, savedMod) = (CoreSettings.ServiceProvider, CoreMods.ActiveModIdProvider);
        CoreSettings.ServiceProvider = () => service; CoreMods.ActiveModIdProvider = () => "builtin-ccp-default";
        var tube = new AvatarTubeWindow(null);   // the shipped defaults: gate on, V2 slot from the pack
        try
        {
            tube.Show(); await tube.RefreshRainPlayback();
            Assert.Equal("avatar3d_emotes", tube.RainFolder);
            var a = tube.FindControl<Image>("ImgAvatarAnimated")!; var b = tube.FindControl<Image>("ImgAvatarAnimatedB")!;

            async Task Show(string clip, int atMs, string file)
            {
                await tube.PlayRainClip(clip);
                Assert.Equal(clip, tube.RainClip);
                var player = tube.RainActivePlayer!; long at = player.FrameStarted + atMs; player.Now = () => at; player.Tick(at);
                a.Transitions = b.Transitions = null;   // settle the fade so the still shows this clip alone
                var active = Equals(a.Tag, clip) ? a : b; var other = ReferenceEquals(active, a) ? b : a;
                active.Opacity = 1; other.Opacity = 0;
                Save(file);
            }
            void Save(string file)
            {
                HeadlessRendering.RenderLiveTree(tube);
                var frame = tube.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                frame.Save(Path.Combine(dir!, file));
            }

            await Show("idle", 2000, "01-idle.png");
            await Show("greeting", 2000, "02-greeting.png");
            await Show("talk_a", 1500, "03-talk_a.png");
            await Show("joy", 2500, "04-joy.png");
            await Show("disappointment", 2500, "05-disappointment.png");

            // The cross-fade: idle going out, surprise coming in, captured live part way through the fade.
            await Show("idle", 2000, "06a-crossfade-from.png");
            await tube.PlayRainClip("surprise");
            var incoming = Equals(a.Tag, "surprise") ? a : b; var outgoing = ReferenceEquals(incoming, a) ? b : a;
            for (int i = 0; i < 12; i++) { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); await Task.Delay(40); }
            File.WriteAllText(Path.Combine(dir!, "06-crossfade.txt"),
                $"live opacities after ~480 ms of a {1000} ms fade: incoming {incoming.Opacity:F2}, outgoing {outgoing.Opacity:F2}\n");
            Save("06-crossfade-live.png");   // the live mid-fade, opacities as the .txt records

            // Her 3D tube layers, also from the pack (owner 2026-12-09), when the tube puts them up here.
            for (int i = 0; i < 80 && !tube.Tube3dShowing; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
            File.WriteAllText(Path.Combine(dir!, "07-tube3d.txt"),
                $"3D tube showing: {tube.Tube3dShowing}, detached: {tube.Tube3dDetached}, tube3d.json in pack: {ShippedAsset.Exists("avatar3d_tube/tube3d.json")}\n");
            if (tube.Tube3dShowing)
            {
                for (int i = 0; i < 40; i++) { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
                Save("07-tube3d.png");
            }
        }
        finally
        {
            tube.Close(); CoreSettings.ServiceProvider = savedSettings; CoreMods.ActiveModIdProvider = savedMod;
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    });
}
