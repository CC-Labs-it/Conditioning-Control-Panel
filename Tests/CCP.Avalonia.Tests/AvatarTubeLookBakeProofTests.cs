using System;
using System.IO;
using System.Linq;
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
using ConditioningControlPanel.Services.Companion;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Desk proof for her look bake on the tube (owner pick 2026-12-10): draws the tube headless with her shipped pack,
/// builds a baked look's idle clip from frames the bake page rendered (tools/stage/bake-proof.mjs in ccp-avatar) the way
/// the app does (Avatar3dClipWriter into the look's encrypted pack), lands it, and writes PNGs before, at the reveal
/// puff's peak and after the switch. Runs only when CCP_LOOKBAKE_PROOF_DIR, CCP_AVATAR3D_PACK (her encrypted pack) and
/// CCP_LOOKBAKE_RAW (the page's frames, warrior-idle-NNN.raw) are set, so CI skips it.
/// </summary>
[Collection(RunsAloneCollection.Name)]
public class AvatarTubeLookBakeProofTests
{
    [Fact]
    public Task TheTubeRevealsAndSwitchesToABakedLook() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var dir = Environment.GetEnvironmentVariable("CCP_LOOKBAKE_PROOF_DIR");
        var packDir = Environment.GetEnvironmentVariable("CCP_AVATAR3D_PACK");
        var raw = Environment.GetEnvironmentVariable("CCP_LOOKBAKE_RAW");
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(raw) || string.IsNullOrEmpty(packDir) || !File.Exists(Path.Combine(packDir, "pack.bin")))
            Assert.Skip("CCP_LOOKBAKE_PROOF_DIR, CCP_AVATAR3D_PACK and CCP_LOOKBAKE_RAW are not all set");
        if (Application.Current == null) AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().WithInterFont()
            .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        using var pack = Avatar3dTestPack.Use(packDir!);
        Directory.CreateDirectory(dir!);

        var root = Path.Combine(Path.GetTempPath(), "lookbake-proof-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var service = new SettingsService(Path.Combine(root, "settings.json"));
        service.Current.AvatarGeneration = "v2"; service.Current.AvatarEnabled = true;
        var (savedSettings, savedMod) = (CoreSettings.ServiceProvider, CoreMods.ActiveModIdProvider);
        var (savedRoot, savedLook) = (Avatar3dLookBaker.CacheRoot, Avatar3dLookWatch.SavedLook);
        CoreSettings.ServiceProvider = () => service; CoreMods.ActiveModIdProvider = () => "builtin-ccp-default";
        Avatar3dLookBaker.CacheRoot = () => Path.Combine(root, "looks");
        var tube = new AvatarTubeWindow(null);
        try
        {
            tube.Show(); await tube.RefreshRainPlayback();
            for (int i = 0; i < 80 && !tube.Tube3dShowing; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
            var a = tube.FindControl<Image>("ImgAvatarAnimated")!; var b = tube.FindControl<Image>("ImgAvatarAnimatedB")!;
            async Task Idle(int atMs)
            {
                await tube.PlayRainClip("idle");
                var player = tube.RainActivePlayer!; long at = player.FrameStarted + atMs; player.Now = () => at; player.Tick(at);
                a.Transitions = b.Transitions = null;
                var active = tube.FindControl<Image>(tube.RainActiveImageName)!; (ReferenceEquals(active, a) ? b : a).Opacity = 0; active.Opacity = 1;
            }
            void Save(string file)
            {
                for (int i = 0; i < 6; i++) { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
                HeadlessRendering.RenderLiveTree(tube);
                (tube.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame")).Save(Path.Combine(dir!, file));
            }
            await Idle(2000);
            Save("10-before.png");

            // her baked look, as the app writes it: the page's frames, one clip, the look's encrypted pack
            const string record = "{\"v\":1,\"look\":\"warrior\",\"parts\":[\"outfit_warrior_top\",\"outfit_warrior_pants\",\"outfit_warrior_boots\",\"outfit_warrior_gloves\",\"outfit_warrior_belt\"],\"hair\":\"monica\",\"tints\":{\"hair\":\"#2b1a12\",\"lips\":\"#b0123a\"},\"morphs\":{}}";
            var hash = Avatar3dLookHash.Of(record)!;
            var frames = Directory.GetFiles(raw!, "warrior-idle-*.raw").OrderBy(f => f, StringComparer.Ordinal).ToArray();
            Assert.Equal(147, frames.Length);
            var clip = new Avatar3dClipWriter(384, 618, 15);
            foreach (var f in frames) clip.AddFrame(File.ReadAllBytes(f));
            var built = clip.Build();
            if (Environment.GetEnvironmentVariable("CCP_LOOKBAKE_DUMP") is { Length: > 0 } dump) File.WriteAllBytes(dump, built);   // a private desk check, never in a cut
            var writer = new Avatar3dLookCache(Path.Combine(root, "looks")).Begin(hash);
            writer.Add("emotes/idle.webp", built);
            writer.Complete();

            // the bake lands for the look she wears: the reveal's puff, the switch at its peak, the new look after it
            Avatar3dLookWatch.SavedLook = () => record;
            var steps = new System.Collections.Generic.List<Action>();
            tube.LookRevealScheduler = (run, delay) => { steps.Add(run); return new Gone(); };
            tube.LookReplay = () => { };
            tube.OnHerLookBaked(hash);
            await tube.LookRevealSettled;
            File.WriteAllText(Path.Combine(dir!, "11-reveal.txt"), $"reveal: {tube.LookRevealPlaying}, 3D tube: {tube.Tube3dShowing}\n");
            if (tube.LookPuffPlayer is { } puff)
            {
                long at = puff.FrameStarted + AvatarTubeWindow.LookRevealPeakFrame * 1000 / AvatarTubeWindow.LookRevealPuffFps;
                puff.Now = () => at; puff.Tick(at);
                Save("11-reveal-start.png");
                steps[0]();   // she fades into the haze
                var host = tube.FindControl<Grid>("AvatarBounceHost")!;
                host.Transitions = null; host.Opacity = 0.35;   // part way down her fade, as the eye sees it near the peak
                Save("11-reveal-peak.png");
                host.Opacity = 0;
            }
            steps[^1]();   // the peak: the swap, she comes back
            var h2 = tube.FindControl<Grid>("AvatarBounceHost")!; h2.Transitions = null; h2.Opacity = 0.5;
            Save("11-reveal-back.png");
            Assert.Equal(hash, Avatar3dShipped.Look?.Hash);
            tube.FinishLookReveal();
            await Idle(2000);
            File.AppendAllText(Path.Combine(dir!, "11-reveal.txt"), $"after: clip {tube.RainClip}, uri {ShippedAsset.ResolveUri("avatar3d_emotes/idle.webp")}, ready {tube.RainActivePlayer?.IsReady}\n");
            Save("12-after.png");
        }
        finally
        {
            tube.Close();
            CoreSettings.ServiceProvider = savedSettings; CoreMods.ActiveModIdProvider = savedMod;
            Avatar3dLookBaker.CacheRoot = savedRoot; Avatar3dLookWatch.SavedLook = savedLook;
            Avatar3dShipped.WearLook(null, null);
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    });

    private sealed class Gone : IDisposable { public void Dispose() { } }
}
