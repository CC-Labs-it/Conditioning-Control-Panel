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
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Desk proof for the dressing smoke (owner 2026-12-14): draws the real tube window headless, with her clips and her
/// tube layers (the smoke included) encrypted into a throwaway pack the way the app reads them, and writes a PNG for
/// each state: before, rolling in, full cover, the clear, after, and the still under Reduced and Motion Off. Runs only
/// when CCP_SMOKE_PROOF_DIR, CCP_SMOKE_EMOTES (her clips folder) and CCP_SMOKE_TUBE (her tube layers folder with the
/// smoke) are set, so CI skips it. No window on screen, no sound.
/// </summary>
[Collection(RunsAloneCollection.Name)]
public class AvatarTubeSmokeProofTests
{
    [Fact]
    public Task TheSmokeCoversHerAndClears() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var dir = Environment.GetEnvironmentVariable("CCP_SMOKE_PROOF_DIR");
        var emotes = Environment.GetEnvironmentVariable("CCP_SMOKE_EMOTES");
        var tubeDir = Environment.GetEnvironmentVariable("CCP_SMOKE_TUBE");
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(emotes) || string.IsNullOrEmpty(tubeDir)
            || !File.Exists(Path.Combine(tubeDir, "smoke_loop.webp")))
            Assert.Skip("CCP_SMOKE_PROOF_DIR, CCP_SMOKE_EMOTES and CCP_SMOKE_TUBE are not all set");
        if (Application.Current == null) AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().WithInterFont()
            .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        using var pack = Avatar3dTestPack.Build(emotes, tubeDir);
        Directory.CreateDirectory(dir!);
        var root = Path.Combine(Path.GetTempPath(), "smoke-proof-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var service = new SettingsService(Path.Combine(root, "settings.json"));
        service.Current.AvatarGeneration = "v2"; service.Current.AvatarEnabled = true;
        var (savedSettings, savedMod) = (CoreSettings.ServiceProvider, CoreMods.ActiveModIdProvider);
        CoreSettings.ServiceProvider = () => service; CoreMods.ActiveModIdProvider = () => "builtin-ccp-default";
        var tube = new AvatarTubeWindow(null);
        var log = new System.Text.StringBuilder();
        try
        {
            tube.Show(); await tube.RefreshRainPlayback();
            for (int i = 0; i < 80 && !tube.Tube3dShowing; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
            log.AppendLine($"3D tube: {tube.Tube3dShowing}");
            tube.Tube3dMotion = () => new AvatarTubeWindow.Tube3dMotionState(true, 1, true);   // Full
            bool roomOpen = true;
            tube.SmokeRoomOpen = () => roomOpen;
            tube.SmokeBakeRunning = _ => false;
            var a = tube.FindControl<Image>("ImgAvatarAnimated")!; var b = tube.FindControl<Image>("ImgAvatarAnimatedB")!;
            var her = tube.FindControl<Grid>("ClickBounceHost")!;
            async Task Idle(int atMs)
            {
                await tube.PlayRainClip("idle");
                var player = tube.RainActivePlayer!; long at = player.FrameStarted + atMs; player.Now = () => at; player.Tick(at);
                a.Transitions = b.Transitions = null;
                var active = tube.FindControl<Image>(tube.RainActiveImageName)!; (ReferenceEquals(active, a) ? b : a).Opacity = 0; active.Opacity = 1;
            }
            void At(RainClipPlayer? p, int frame)   // steps a player frame by frame up to an absolute frame (past the end: it completes)
            {
                for (int i = 0; p != null && i < 400 && !p.IsComplete && (p.FrameIndex < frame || frame >= p.FrameCount); i++)
                {
                    long at = p.FrameStarted + 1000 / 12 + 1;
                    p.Now = () => at; p.Tick(at);
                    if (p.FrameIndex >= frame && frame < p.FrameCount) break;
                }
            }
            void Settle(double herOpacity)
            {
                her.Transitions = null; her.Opacity = herOpacity;
                var smoke = tube.FindControl<Image>("ImgTube3dSmoke")!; smoke.Transitions = null;
            }
            void Save(string file)
            {
                for (int i = 0; i < 6; i++) { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
                HeadlessRendering.RenderLiveTree(tube);
                (tube.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame")).Save(Path.Combine(dir!, file));
                log.AppendLine($"{file}: smoke {tube.SmokeState ?? "none"}, her opacity {her.Opacity}");
            }

            await Idle(2000);
            Save("20-before.png");

            tube.OnDressingRoomOpenedForSmoke();
            await tube.SmokeSettled;
            At(tube.SmokeShotPlayer, 14); Settle(1);
            Save("21-rolling-in.png");
            At(tube.SmokeShotPlayer, 999);   // the roll in ends: the loop takes over, she fades under the cover
            await tube.SmokeSettled;
            Settle(0);
            Save("22-full-cover.png");
            Settle(1);   // full cover with her still at full opacity: the smoke alone must hide her
            Save("22b-full-cover-her-not-faded.png");
            Settle(0);

            roomOpen = false;
            tube.OnDressingRoomClosedForSmoke(DressingRoomHost.CloseBack);
            Dispatcher.UIThread.RunJobs();
            await tube.SmokeSettled;
            At(tube.SmokeLoopPlayer, 999);   // the loop's turn ends: the clear starts on loop frame 0
            Dispatcher.UIThread.RunJobs();
            At(tube.SmokeShotPlayer, 14); Settle(1);
            Save("23-clearing.png");
            At(tube.SmokeShotPlayer, 24);
            Save("23b-clearing.png");
            At(tube.SmokeShotPlayer, 999);
            Dispatcher.UIThread.RunJobs();
            Save("24-after.png");

            // Reduced / Gentle: the still, mid fade and at full cover
            tube.Tube3dMotion = () => new AvatarTubeWindow.Tube3dMotionState(true, 0.5, true);
            var held = new System.Collections.Generic.List<Action>();
            tube.SmokeScheduler = (run, _) => { held.Add(run); return new Gone(); };
            roomOpen = true;
            tube.OnDressingRoomOpenedForSmoke();
            var layer = tube.FindControl<Image>("ImgTube3dSmoke")!;
            layer.Transitions = null; layer.Opacity = 0.5;
            Save("25-reduced-fading-in.png");
            layer.Opacity = 1; held[^1]();
            Settle(0);
            Save("26-reduced-full-cover.png");
            tube.EndSmokeNow();

            // Motion Off: the same cover, cut in
            tube.Tube3dMotion = () => new AvatarTubeWindow.Tube3dMotionState(false, 1, false);
            tube.OnDressingRoomOpenedForSmoke();
            Save("27-motion-off-cover.png");
            tube.EndSmokeNow();
            Save("28-motion-off-cleared.png");
        }
        finally
        {
            File.WriteAllText(Path.Combine(dir!, "20-smoke.txt"), log.ToString());
            tube.Close();
            CoreSettings.ServiceProvider = savedSettings; CoreMods.ActiveModIdProvider = savedMod;
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    });

    private sealed class Gone : IDisposable { public void Dispose() { } }
}
