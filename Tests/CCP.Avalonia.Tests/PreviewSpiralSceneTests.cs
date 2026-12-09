using System;
using ConditioningControlPanel.Controls.Preview;
using ConditioningControlPanel.Controls.Preview.Scenes;
using ConditioningControlPanel.Models;
using SkiaSharp;
using Xunit;
using static CCP.Avalonia.Tests.PreviewSceneShot;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The Spiral page's Live Preview scene on the Avalonia head (lane P2, 2026-12-09; twin of the WPF
/// PreviewP3Tests spiral part). The spiral is the CCP.Core Loom weave and the Whirlpool is the real
/// CCP.Core <c>Whirlpool</c> + <c>WhirlpoolDraw</c>. With env CCP_ROWS_DUMP=&lt;dir&gt; the render test saves
/// spiral-idle.png and spiral-mid.png.
/// </summary>
public class PreviewSpiralSceneTests
{
    private static SpiralPreviewScene Make(AppSettings s, MotionLevel level = MotionLevel.Full, Func<bool>? lit = null)
    {
        var scene = new SpiralPreviewScene(() => s, () => level, () => false, lit ?? (() => false));
        scene.Layout(Screen, Screen);
        return scene;
    }

    [Fact]
    public void The_id_spiral_finds_the_class_with_a_public_constructor()
    {
        using var scene = ByName("spiral");
        Assert.IsType<SpiralPreviewScene>(scene);
        Assert.Contains(nameof(AppSettings.SpiralOpacity), scene.Settings);
    }

    [Fact]
    public void A_watched_setting_wakes_it_and_it_sleeps_after_the_wake_window()
    {
        double now = 50;
        using var scene = Make(new AppSettings());
        var d = new PreviewDriver(scene, () => now);
        Assert.False(d.SettingChanged(nameof(AppSettings.SubliminalFrequency)));
        Assert.False(d.WantsClock);
        Assert.True(d.SettingChanged(nameof(AppSettings.SpiralOpacity)));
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
        using var scene = Make(new AppSettings(), MotionLevel.Off, () => true);
        var d = new PreviewDriver(scene, () => now) { Pace = PreviewGate.Pace(MotionLevel.Off, false, true, true) };
        d.Open();
        d.SettingChanged(nameof(AppSettings.SpiralOpacity));
        d.Click(new SKPoint(120, 300));
        Assert.False(d.WantsClock);
        Assert.Equal(0, RunFrames(d, s => now += s, 3));
        Assert.Equal(0, d.Ticks);

        d.Pace = PreviewGate.Pace(MotionLevel.Full, panelQuiet: true, allowAmbientLoops: false, tierAllowsMotion: true);
        Assert.False(d.Click(new SKPoint(1, 1)));
        d.SettingChanged(nameof(AppSettings.SpiralOpacity));
        Assert.Equal(0, RunFrames(d, s => now += s, 3));
    }

    [Fact]
    public void Spiral_follows_its_opacity_turns_only_with_motion_and_holds_still_off()
    {
        var s = new AppSettings { SpiralOpacity = 20 };
        using var scene = Make(s);
        Run(scene, 1.5);
        double low = scene.DrawOpacity;
        s.SpiralOpacity = 90;
        Assert.True(scene.DrawOpacity > low * 2);
        Assert.True(scene.Angle > 30);
        Assert.Equal(0, SpiralPreviewScene.PreviewOpacity(0));
        Assert.False(scene.PoolOn);

        using var off = Make(s, MotionLevel.Off);
        Run(off, 1.5);
        Assert.Equal(0, off.Angle);
        Assert.Equal(1, off.Shown);
    }

    [Fact]
    public void The_whirlpool_trails_to_the_click_and_stay_centered_keeps_it_in_the_middle()
    {
        var s = new AppSettings { SpiralOpacity = 60, WhirlpoolStayCentred = false };
        bool lit = false;
        using var scene = Make(s, lit: () => lit);
        scene.Click(new SKPoint(60, 200));   // not lit: nothing to move
        scene.Start();
        Run(scene, 1);
        Assert.False(scene.PoolOn);

        lit = true;
        Run(scene, 1);
        Assert.True(scene.PoolOn);
        Assert.True(scene.PoolRadius > 30, $"pool radius {scene.PoolRadius:0}");
        scene.Click(new SKPoint(80, 260));
        Run(scene, 2);
        Assert.InRange(scene.PoolAt.X, 70, 90);
        Assert.InRange(scene.PoolAt.Y, 250, 270);

        double r = scene.PoolRadius;
        s.WhirlpoolSize = 150;
        Run(scene, 0.1);
        Assert.True(scene.PoolRadius > r * 1.3);

        s.WhirlpoolStayCentred = true;
        scene.SettingChanged(nameof(AppSettings.WhirlpoolStayCentred));
        scene.Click(new SKPoint(40, 900));
        Run(scene, 2.5);
        Assert.InRange(scene.PoolAt.X, scene.Band.MidX - 6, scene.Band.MidX + 6);
        Assert.InRange(scene.PoolAt.Y, scene.Band.MidY - 6, scene.Band.MidY + 6);
    }

    [Fact]
    [Trait("Category", "Render")]
    public void It_renders_idle_and_mid_effect_and_dumps_when_asked()
    {
        using var empty = Shot(null);
        var s = new AppSettings { SpiralOpacity = 60, WhirlpoolSize = 110 };

        // Idle: the spiral settled over the slice, the Whirlpool not lit.
        using (var idle = Make(s))
        {
            idle.Start();
            Run(idle, 1.2);
            using var shot = Shot(idle);
            Dump(shot, "spiral-idle");
            Assert.True(Differs(empty, shot) > 500, "the spiral covers the slice");
        }

        // Mid-effect: the Whirlpool lit and trailed to a click.
        using var mid = Make(s, lit: () => true);
        mid.Start();
        Run(mid, 1.2);
        mid.Click(new SKPoint(150, 380));
        Run(mid, 1.6);
        using var busy = Shot(mid);
        Dump(busy, "spiral-mid");
        Assert.True(mid.PoolOn);
        Assert.NotEqual(At(empty, mid.PoolAt), At(busy, mid.PoolAt));
    }
}
