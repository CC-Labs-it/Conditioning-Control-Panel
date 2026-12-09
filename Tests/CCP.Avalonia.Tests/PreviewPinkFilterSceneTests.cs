using System;
using ConditioningControlPanel.Controls.Preview;
using ConditioningControlPanel.Controls.Preview.Scenes;
using ConditioningControlPanel.Models;
using SkiaSharp;
using Xunit;
using static CCP.Avalonia.Tests.PreviewSceneShot;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The Pink Filter page's Live Preview scene on the Avalonia head (lane P2, 2026-12-09; twin of the WPF
/// PreviewP3Tests pink part). The tint is one rect in the filter colour, as the real tint draws it; the
/// Steam fog is WPF's drawn stand-in. With env CCP_ROWS_DUMP=&lt;dir&gt; the render test saves
/// pinkfilter-idle.png and pinkfilter-mid.png.
/// </summary>
public class PreviewPinkFilterSceneTests
{
    private static PinkFilterPreviewScene Make(AppSettings s, MotionLevel level = MotionLevel.Full, bool lit = false)
    {
        var scene = new PinkFilterPreviewScene(() => s, () => level, () => false, () => lit, () => (255, 105, 180));
        scene.Layout(Screen, Screen);
        return scene;
    }

    private static SKColor RenderAt(IPreviewScene scene, int x, int y)
    {
        using var bmp = new SKBitmap(new SKImageInfo((int)Screen.Width, (int)Screen.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var c = new SKCanvas(bmp);
        c.Clear(SKColors.Transparent);
        scene.Render(c, Screen, Screen);
        c.Flush();
        return bmp.GetPixel(x, y);
    }

    [Fact]
    public void The_id_pinkfilter_finds_the_class_with_a_public_constructor()
    {
        using var scene = ByName("pinkfilter");
        Assert.IsType<PinkFilterPreviewScene>(scene);
        Assert.Contains(nameof(AppSettings.PinkFilterOpacity), scene.Settings);
    }

    [Fact]
    public void A_watched_setting_wakes_it_and_it_sleeps_after_the_wake_window()
    {
        double now = 50;
        using var scene = Make(new AppSettings());
        var d = new PreviewDriver(scene, () => now);
        Assert.False(d.SettingChanged(nameof(AppSettings.SubliminalFrequency)));
        Assert.True(d.SettingChanged(nameof(AppSettings.PinkFilterOpacity)));
        Assert.True(d.WantsClock);
        Assert.InRange(RunFrames(d, s => now += s, PreviewDriver.WakeSeconds + 1), 280, 310);
        Assert.False(d.WantsClock);
        Assert.Equal(0, RunFrames(d, s => now += s, 4));
        Assert.True(d.Click(new SKPoint(100, 300)));
        Assert.True(d.WantsClock);
    }

    [Fact]
    public void Off_motion_never_animates_and_held_never_moves()
    {
        double now = 0;
        using var scene = Make(new AppSettings(), MotionLevel.Off, lit: true);
        var d = new PreviewDriver(scene, () => now) { Pace = PreviewGate.Pace(MotionLevel.Off, false, true, true) };
        d.Open();
        d.SettingChanged(nameof(AppSettings.PinkFilterOpacity));
        d.Click(new SKPoint(120, 300));
        Assert.False(d.WantsClock);
        Assert.Equal(0, RunFrames(d, s => now += s, 3));
        Assert.Equal(0, d.Ticks);

        d.Pace = PreviewGate.Pace(MotionLevel.Full, panelQuiet: true, allowAmbientLoops: false, tierAllowsMotion: true);
        Assert.False(d.Click(new SKPoint(1, 1)));
        d.SettingChanged(nameof(AppSettings.PinkFilterOpacity));
        Assert.Equal(0, RunFrames(d, s => now += s, 3));
    }

    [Fact]
    public void Pink_tints_in_the_filter_colour_at_its_opacity()
    {
        var s = new AppSettings { PinkFilterOpacity = 20, PinkFilterColor = "#00FF00" };
        using var scene = Make(s);
        scene.Start();
        Run(scene, 2);
        var c = scene.TintNow;
        Assert.True(c.Green > 240 && c.Red < 10, $"tint {c}");
        Assert.InRange(c.Alpha, 45, 56);
        Assert.Equal(0, scene.Creep);

        s.PinkFilterColor = "";
        Run(scene, 2);
        Assert.True(scene.TintNow.Red > 240, "the mod / hot pink colour comes back when the pick is cleared");
        scene.Click(new SKPoint(100, 100));
        Assert.Equal(0, scene.OpenHoles);
    }

    [Fact]
    public void The_comfort_limit_caps_the_painted_tint()
    {
        var s = new AppSettings { PinkFilterOpacity = 90, PinkFilterColor = "#FF69B4", PinkComfortLimitOn = true, PinkComfortLimitPct = 20 };
        using var scene = Make(s);
        scene.Start();
        Run(scene, 2);
        Assert.True(scene.TintNow.Alpha <= 0.21 * 255, $"alpha {scene.TintNow.Alpha} past the 20 % limit");
    }

    [Fact]
    public void Steam_creeps_in_from_the_edges_by_its_reach_and_a_click_wipes_a_hole()
    {
        var s = new AppSettings { PinkFilterOpacity = 5, SteamReach = 10, SuperCreepCap = 0.9 };
        using var scene = Make(s, lit: true);
        scene.Start();
        Run(scene, 6);
        Assert.Equal(1, scene.Creep, 3);
        byte tintOnly = RenderAt(scene, 189, 539).Alpha;
        Assert.True(RenderAt(scene, 2, 539).Alpha > tintOnly + 40, "fog at the edge");
        Assert.True(RenderAt(scene, 189, 539).Alpha <= tintOnly + 2, "a thin edge line at reach 10");

        s.SteamReach = 100;
        Assert.True(RenderAt(scene, 189, 539).Alpha > tintOnly + 20, "the whole slice at reach 100");

        scene.Click(new SKPoint(20, 539));
        Assert.Equal(1, scene.OpenHoles);
        Assert.True(RenderAt(scene, 20, 539).Alpha < RenderAt(scene, 20, 700).Alpha);
        Run(scene, PinkFilterPreviewScene.ReturnSeconds * 100.0 / s.SteamFogReturn + 0.2);
        Assert.Equal(0, scene.OpenHoles);
    }

    [Fact]
    [Trait("Category", "Render")]
    public void It_renders_idle_and_mid_effect_and_dumps_when_asked()
    {
        using var empty = Shot(null);
        var s = new AppSettings { PinkFilterOpacity = 18, SteamReach = 60, SuperCreepCap = 0.8 };

        // Idle: the plain tint settled, Steam not lit.
        using (var idle = Make(s))
        {
            idle.Start();
            Run(idle, 1.5);
            using var shot = Shot(idle);
            Dump(shot, "pinkfilter-idle");
            Assert.True(Differs(empty, shot) > 500, "the tint covers the slice");
        }

        // Mid-effect: Steam lit and crept in, a wiped hole near the click.
        using var mid = Make(s, lit: true);
        mid.Start();
        Run(mid, 4);
        mid.Click(new SKPoint(150, 380));
        Run(mid, 0.4);
        using var busy = Shot(mid);
        Dump(busy, "pinkfilter-mid");
        Assert.True(mid.Creep > 0.9);
        Assert.Equal(1, mid.OpenHoles);
        Assert.NotEqual(At(empty, new SKPoint(6, 700)), At(busy, new SKPoint(6, 700)));
    }
}
