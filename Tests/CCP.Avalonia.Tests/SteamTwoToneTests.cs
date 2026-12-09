using System;
using System.IO;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.Services.Super;
using ConditioningControlPanel.SuperCore;
using SkiaSharp;
using Xunit;
using CCP.Avalonia.Testing;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Row prize-worn-looks, the shop's Two-tone fog (WPF SteamLayer.cs:122-139; rule tests ported from WPF FogLooksTests):
/// the fog keeps the filter's own colour, and with Two-tone worn the second colour moves through it on the mix's shared
/// clock. The second tone is filled into each triple-buffer slot on the UI tick, so the render thread still takes no
/// lock of the stage's. Set CCP_TEST_EVIDENCE_DIR to write the stills.
/// </summary>
[Collection(RunsAloneCollection.Name)]
public sealed class SteamTwoToneTests
{
    private static readonly (byte R, byte G, byte B) Own = (255, 105, 180);

    [Fact]
    public void Both_colours_always_show_and_the_mix_moves_but_holds_still_at_motion_off()
    {
        var field = new FogMixField();
        double total = 0; int frames = 0;
        for (double t = 0; t < 600; t += 7)
        {
            field.Fill(48, 27, 16 / 9.0, t);
            int second = 0;
            foreach (var s in field.S) if (FogMix.Shape(s) > 0.5) second++;
            double share = second / (double)field.S.Length;
            Assert.InRange(share, 0.05, 0.95);
            total += share; frames++;
        }
        Assert.InRange(total / frames, 0.25, 0.75);

        var clock = WornFog.Clock;
        try
        {
            double now = 50;
            WornFog.Clock = () => now;
            double t0 = WornFog.MixTime(0);
            now += 3;
            Assert.Equal(t0, WornFog.MixTime(0));
            now += 0.05;
            Assert.Equal(t0 + 0.025, WornFog.MixTime(WornFog.MixSpeed(ConditioningControlPanel.Models.MotionLevel.Reduced)), 6);
            Assert.Equal(0, WornFog.MixSpeed(ConditioningControlPanel.Models.MotionLevel.Off));
            Assert.Equal(1, WornFog.MixSpeed(ConditioningControlPanel.Models.MotionLevel.Full));
        }
        finally { WornFog.Clock = clock; }
    }

    [Fact]
    public void Nothing_worn_is_today_s_flat_colour()
    {
        var read = WornFog.Read;
        try
        {
            WornFog.Read = WornLooks.DefaultOf;
            WornFog.Retarget();
            var shown = WornFog.Shown(Own);
            Assert.False(shown.TwoTone);
            Assert.Equal(Own, shown.Main);
        }
        finally { WornFog.Read = read; WornFog.Retarget(); }
    }

    [Fact]
    public void Two_tone_worn_paints_the_second_colour_through_the_steam_and_off_paints_one() => AvaloniaTestDispatcher.Run(() =>
    {
        var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        var lookProp = typeof(SteamOverlay).GetProperty("Look", flags)!;
        var look0 = lookProp.GetValue(null);
        var (read, clock, ownSecond) = (WornFog.Read, WornFog.Clock, WornFog.OwnSecond);
        double now = 10_000;
        bool mix = true;
        try
        {
            SteamOverlay.Seed();
            lookProp.SetValue(null, ((byte)Own.R, (byte)Own.G, (byte)Own.B, 0.6));
            WornFog.Clock = () => now;
            WornFog.OwnSecond = () => null;
            WornFog.Read = slot => slot == WornLooks.Mix ? (mix ? FogLooks.Twotone : null) : slot == WornLooks.Fog2 ? FogLooks.Mint : WornLooks.DefaultOf(slot);
            WornFog.Retarget();
            now += 60;   // past the cross-fade

            SuperStageHost.Stage.SteamOn = true;
            var field = SuperStageHost.Stage.Field(new System.Drawing.Rectangle(0, 0, 1280, 720).ToString(), 0, 0, 1280, 720);
            Array.Fill(field.Fog, 1f);
            var fog = new SteamCanvas();

            var (pinkTwo, mintTwo) = Shot(fog, "steam-two-tone.png");
            Assert.True(pinkTwo > 0.05, $"the filter's own colour shows ({pinkTwo:P0})");
            Assert.True(mintTwo > 0.05, $"the second colour shows ({mintTwo:P0})");

            mix = false;   // Two-tone taken off: back to one colour once the fade is over
            WornFog.Retarget();
            now += 60;
            Array.Fill(field.Fog, 1f);
            var (pinkOne, mintOne) = Shot(fog, "steam-one-tone.png");
            Assert.True(pinkOne > 0.5, $"one colour fills the fog ({pinkOne:P0})");
            Assert.Equal(0, mintOne);
        }
        finally
        {
            SuperStageHost.Stop();
            lookProp.SetValue(null, look0);
            (WornFog.Read, WornFog.Clock, WornFog.OwnSecond) = (read, clock, ownSecond);
            WornFog.Retarget();
        }
    });

    /// <summary>One UI tick's snapshot drawn as the render thread draws it; the shares of fogged pixels that read as the
    /// pink of the filter and as the mint second colour.</summary>
    private static (double Pink, double Mint) Shot(SteamCanvas fog, string name)
    {
        fog.PublishFromUiTick();
        using var surface = SKSurface.Create(new SKImageInfo(1280, 720, SKColorType.Rgba8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Black);
        fog.Draw(surface.Canvas);
        using var img = surface.Snapshot();
        using var bmp = SKBitmap.FromImage(img);
        int pink = 0, mint = 0, lit = 0;
        for (int y = 4; y < 720; y += 8)
            for (int x = 4; x < 1280; x += 8)
            {
                var c = bmp.GetPixel(x, y);
                if (c.Red + c.Green + c.Blue < 60) continue;
                lit++;
                if (c.Red > c.Green + 30) pink++;
                else if (c.Green > c.Red + 30) mint++;
            }
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            using var png = img.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(dir, name), png.ToArray());
        }
        Assert.True(lit > 0, "the fog drew");
        return (pink / (double)lit, mint / (double)lit);
    }
}
