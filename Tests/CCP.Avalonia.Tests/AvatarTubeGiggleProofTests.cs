using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Desk proof for her giggle (owner pick 2026-12-10): draws the tube headless with her real ENCRYPTED pack through the
/// giggle clip (the recorded light laugh) and writes PNGs along it, and on Sissy Hypno records which of her laughs the
/// tube would play and when (the player is a capture: nothing is played). Runs only when CCP_AVATAR_PROOF_DIR and
/// CCP_AVATAR3D_PACK are set, so CI skips it.
/// </summary>
[Collection(RunsAloneCollection.Name)]
public class AvatarTubeGiggleProofTests
{
    [Fact]
    public Task RendersHerGiggleAndItsLaughs() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var dir = Environment.GetEnvironmentVariable("CCP_AVATAR_PROOF_DIR");
        if (string.IsNullOrEmpty(dir)) Assert.Skip("CCP_AVATAR_PROOF_DIR not set");
        var packDir = Environment.GetEnvironmentVariable("CCP_AVATAR3D_PACK");
        if (string.IsNullOrEmpty(packDir) || !File.Exists(Path.Combine(packDir, "pack.bin"))) Assert.Skip("CCP_AVATAR3D_PACK names no pack");
        if (Application.Current == null) AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().WithInterFont()
            .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        using var pack = Avatar3dTestPack.Use(packDir!);
        Directory.CreateDirectory(dir!);

        var root = Path.Combine(Path.GetTempPath(), "avatar3d-giggle-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var service = new SettingsService(Path.Combine(root, "settings.json"));
        service.Current.AvatarGeneration = "v2"; service.Current.AvatarEnabled = true; service.Current.MasterVolume = 60;
        var (savedSettings, savedMod) = (CoreSettings.ServiceProvider, CoreMods.ActiveModIdProvider);
        CoreSettings.ServiceProvider = () => service; CoreMods.ActiveModIdProvider = () => "builtin-sissyhypno";
        var timers = new List<(Action Fire, TimeSpan Delay)>();
        var laughs = new List<string>();
        var tube = new AvatarTubeWindow(null)
        {
            ClipSoundScheduler = (fire, delay) => { timers.Add((fire, delay)); return new Noop(); },
            ClipSoundPlayer = (data, name, gain, tag) => { laughs.Add($"{name} {data.Length} bytes gain {gain:F2}"); return () => { }; },
        };
        var report = new List<string>();
        try
        {
            tube.Show(); await tube.RefreshRainPlayback();
            Assert.Equal("avatar3d_emotes", tube.RainFolder);
            var map = tube.EmoteMapForTests!;
            report.Add($"giggle clip_timing: durationMs {map.Timing["giggle"].DurMs}, sound at {map.ClipSounds["giggle"].StartMs} ms, pool {string.Join(", ", map.ClipSounds["giggle"].Pool)}");
            var a = tube.FindControl<Image>("ImgAvatarAnimated")!; var b = tube.FindControl<Image>("ImgAvatarAnimatedB")!;

            for (int round = 0; round < 6; round++)
            {
                timers.Clear();
                await tube.PlayRainClip(round % 2 == 0 ? "giggle" : "idle");
                if (round % 2 == 1) continue;
                var t = Assert.Single(timers);
                report.Add($"giggle {round / 2 + 1}: laugh armed at {t.Delay.TotalMilliseconds} ms");
                t.Fire();
            }
            report.Add("laughs the tube asked to play: " + string.Join(" | ", laughs));
            Assert.Equal(3, laughs.Count);

            await tube.PlayRainClip("giggle");
            var player = tube.RainActivePlayer!;
            report.Add($"giggle frames {player.FrameCount}");
            long start = player.FrameStarted;   // the clip's start (FrameStarted moves on with every frame)
            foreach (var ms in new[] { 0, 700, 1100, 1500, 2300, 3100, 3900, 4700, 5500 })
            {
                long at = start + ms; player.Now = () => at; player.Tick(at);
                a.Transitions = b.Transitions = null;
                var active = Equals(a.Tag, "giggle") ? a : b; var other = ReferenceEquals(active, a) ? b : a;
                active.Opacity = 1; other.Opacity = 0;
                HeadlessRendering.RenderLiveTree(tube);
                var frame = tube.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                frame.Save(Path.Combine(dir!, $"giggle-{ms:D4}ms.png"));
            }
            File.WriteAllLines(Path.Combine(dir!, "giggle-proof.txt"), report);
        }
        finally
        {
            tube.Close(); CoreSettings.ServiceProvider = savedSettings; CoreMods.ActiveModIdProvider = savedMod;
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    });

    private sealed class Noop : IDisposable { public void Dispose() { } }
}
