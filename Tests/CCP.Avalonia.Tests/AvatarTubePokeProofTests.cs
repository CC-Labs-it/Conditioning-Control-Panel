using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Desk proof for her turn and pokes (avwear-1215 lane TUBE): drives the tube headless with her real ENCRYPTED pack through
/// idle, a drag and release, two tummy pokes, a head poke, a leg poke and back to idle, and writes every drawn frame of her
/// layers as raw RGBA with a line per frame (time, clip, layer opacities, turn state). Nothing is played: her laughs are
/// only logged. Runs only when CCP_AVATAR_PROOF_DIR and CCP_AVATAR3D_PACK are set, so CI skips it.
/// </summary>
[Collection(RunsAloneCollection.Name)]
public class AvatarTubePokeProofTests
{
    [Fact]
    public Task RecordsHerTurnAndPokesInTheRealTube() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var dir = Environment.GetEnvironmentVariable("CCP_AVATAR_PROOF_DIR");
        if (string.IsNullOrEmpty(dir)) Assert.Skip("CCP_AVATAR_PROOF_DIR not set");
        var packDir = Environment.GetEnvironmentVariable("CCP_AVATAR3D_PACK");
        if (string.IsNullOrEmpty(packDir) || !File.Exists(Path.Combine(packDir, "pack.bin"))) Assert.Skip("CCP_AVATAR3D_PACK names no pack");
        if (Application.Current == null) AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().WithInterFont()
            .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
            .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        using var pack = Avatar3dTestPack.Use(packDir!);
        var frames = Path.Combine(dir!, "frames");
        Directory.CreateDirectory(frames);

        var root = Path.Combine(Path.GetTempPath(), "avatar3d-poke-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var service = new SettingsService(Path.Combine(root, "settings.json"));
        service.Current.AvatarGeneration = "v2"; service.Current.AvatarEnabled = true; service.Current.MasterVolume = 60;
        var (savedSettings, savedMod) = (CoreSettings.ServiceProvider, CoreMods.ActiveModIdProvider);
        CoreSettings.ServiceProvider = () => service; CoreMods.ActiveModIdProvider = () => "builtin-sissyhypno";
        var log = new List<string>();
        var clock = Stopwatch.StartNew();
        var tube = new AvatarTubeWindow(null)
        {
            ClipSoundPlayer = (data, name, gain, tag) => { log.Add($"{clock.ElapsedMilliseconds,6} laugh asked: {name}"); return () => { }; },
        };
        try
        {
            tube.Show(); await tube.RefreshRainPlayback();
            Assert.Equal("avatar3d_emotes", tube.RainFolder);
            tube.TurnEaseAllowed = () => true;
            var a = tube.FindControl<Image>("ImgAvatarAnimated")!; var b = tube.FindControl<Image>("ImgAvatarAnimatedB")!;
            var turn = tube.FindControl<Image>("ImgAvatarTurn")!;
            var host = (Visual)tube.FindControl<Grid>("ClickBounceHost")!.GetVisualParent()!;
            int n = 0;
            clock.Restart();

            void Shot()
            {
                HeadlessRendering.RenderLiveTree(tube);
                var size = new PixelSize((int)Math.Ceiling(host.Bounds.Width * 2), (int)Math.Ceiling(host.Bounds.Height * 2));
                using var rtb = new RenderTargetBitmap(size, new Vector(192, 192));
                rtb.Render(host);
                var px = new byte[size.Width * size.Height * 4];
                var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(px.Length);
                try { rtb.CopyPixels(new PixelRect(size), buf, px.Length, size.Width * 4); System.Runtime.InteropServices.Marshal.Copy(buf, px, 0, px.Length); }
                finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
                File.WriteAllBytes(Path.Combine(frames, $"f{n:D4}.rgba"), px);
                double Op(Image i) => i.IsVisible ? i.Opacity : 0;
                log.Add($"{clock.ElapsedMilliseconds,6} frame {n++:D4} {size.Width}x{size.Height} clip {tube.RainClip} active {tube.RainActiveImageName} A {Op(a):F2} B {Op(b):F2} turn {Op(turn):F2} {tube.TurnState} {tube.TurnAngle:F0}");
            }
            async Task Rec(int ms, Action<long>? each = null)
            {
                long start = clock.ElapsedMilliseconds;
                for (long t; (t = clock.ElapsedMilliseconds - start) < ms;)
                {
                    each?.Invoke(t);
                    Shot();
                    await Task.Delay(1);
                }
            }
            Point At(double x, double y)
            {
                var img = tube.FindControl<Image>(tube.RainActiveImageName)!;
                double w = img.Bounds.Width, h = img.Bounds.Height, s = Math.Min(w / 384, h / 618);
                return img.TranslatePoint(new Point((w - 384 * s) / 2 + x * s, (h - 618 * s) / 2 + y * s), tube)!.Value;
            }
            void Say(string what) => log.Add($"{clock.ElapsedMilliseconds,6} --- {what}");

            Say("idle"); await Rec(2000);
            var press = At(192, 300);
            Say("press on her"); Assert.True(tube.TurnPress(press, null)); await tube.TurnLoaded;
            Say("drag right");
            await Rec(1400, t => tube.TurnMove(press + new Point(AvatarTubeWindow.TurnThresholdDip + t * 0.2, 0)));
            Say($"let go at {tube.TurnAngle:F0} degrees"); tube.TurnRelease();
            await Rec(1500);
            Say("tummy poke 1"); tube.FireAvatarClick(At(190, 320)); await Rec(1200);
            Say("tummy poke 2"); tube.FireAvatarClick(At(190, 320)); await Rec(3000);
            Say("head poke"); tube.FireAvatarClick(At(190, 140)); await Rec(2500);
            Say("leg poke"); tube.FireAvatarClick(At(190, 480)); await Rec(6000);
            Say("end");
            File.WriteAllLines(Path.Combine(dir!, "poke-proof.txt"), log);
        }
        finally
        {
            tube.Close(); CoreSettings.ServiceProvider = savedSettings; CoreMods.ActiveModIdProvider = savedMod;
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    });
}
