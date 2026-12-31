using System;
using ConditioningControlPanel.Controls.Preview;
using ConditioningControlPanel.Controls.Preview.Scenes;
using ConditioningControlPanel.Models;
using SkiaSharp;
using Xunit;
using static CCP.Avalonia.Tests.PreviewSceneShot;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The Brain Drain page's Live Preview scene on the Avalonia head (lane P2, 2026-12-09; twin of the WPF
/// PreviewP3Tests brain drain part). The real blur needs a capture of the real screen, so this is WPF's
/// drawn stand-in: the scene's own soft copy of the slice's desktop, with the Undertow lens cut in it.
/// With env CCP_ROWS_DUMP=&lt;dir&gt; the render test saves braindrain-idle.png and braindrain-mid.png.
/// </summary>
public class PreviewBrainDrainSceneTests
{
    private static BrainDrainPreviewScene Make(AppSettings s, MotionLevel level = MotionLevel.Full, bool lit = false)
    {
        var scene = new BrainDrainPreviewScene(() => s, () => level, () => false, () => lit);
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
    public void The_id_braindrain_finds_the_class_with_a_public_constructor()
    {
        using var scene = ByName("braindrain");
        Assert.IsType<BrainDrainPreviewScene>(scene);
        Assert.Contains(nameof(AppSettings.BrainDrainBlurStrength), scene.Settings);
    }

    [Fact]
    public void A_watched_setting_wakes_it_and_it_sleeps_after_the_wake_window()
    {
        double now = 50;
        using var scene = Make(new AppSettings());
        var d = new PreviewDriver(scene, () => now);
        Assert.False(d.SettingChanged(nameof(AppSettings.SubliminalFrequency)));
        Assert.True(d.SettingChanged(nameof(AppSettings.BrainDrainBlurStrength)));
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
        d.SettingChanged(nameof(AppSettings.BrainDrainBlurStrength));
        d.Click(new SKPoint(120, 300));
        Assert.False(d.WantsClock);
        Assert.Equal(0, RunFrames(d, s => now += s, 3));
        Assert.Equal(0, d.Ticks);

        d.Pace = PreviewGate.Pace(MotionLevel.Full, panelQuiet: true, allowAmbientLoops: false, tierAllowsMotion: true);
        Assert.False(d.Click(new SKPoint(1, 1)));
        d.SettingChanged(nameof(AppSettings.BrainDrainBlurStrength));
        Assert.Equal(0, RunFrames(d, s => now += s, 3));
    }

    [Fact]
    public void Brain_drain_softens_by_blur_strength_and_melting_sways_the_bands()
    {
        var s = new AppSettings { BrainDrainBlurStrength = 0, BrainDrainMeltEnabled = false };
        using var scene = Make(s);
        Run(scene, 1.5);
        Assert.Equal(0, scene.VeilOpacity);
        Assert.Equal(0, RenderAt(scene, 300, 600).Alpha);

        s.BrainDrainBlurStrength = 60;
        Assert.True(scene.VeilOpacity > 0.6);
        Assert.True(RenderAt(scene, 300, 600).Alpha > 100);
        Assert.Equal(0, scene.MeltShift(2));
        s.BrainDrainMeltEnabled = true;
        Run(scene, 0.7);
        Assert.NotEqual(0, scene.MeltShift(2));
        Assert.False(scene.LensOn);
        var lensAt = scene.LensAt;
        scene.Click(new SKPoint(50, 50));
        Run(scene, 1);
        Assert.Equal(lensAt, scene.LensAt);   // not lit: the click moves no lens
        Assert.False(scene.LensOn);
    }

    [Fact]
    public void The_undertow_lens_moves_to_the_click_widens_by_click_widen_and_drains()
    {
        var s = new AppSettings { BrainDrainBlurStrength = 70, UndertowClickWiden = 100, UndertowShrinkSpeed = 100 };
        using var scene = Make(s, lit: true);
        Run(scene, 1);
        Assert.True(scene.LensOn);
        var at = scene.LensAt;
        Assert.True(RenderAt(scene, (int)at.X, (int)at.Y).Alpha < 10);
        double r = scene.LensRadius;
        scene.Click(new SKPoint(100, 700));
        Assert.True(scene.LensRadius > r + 40);
        Run(scene, 1.5);
        Assert.InRange(scene.LensAt.Y, 680, 720);
        double wide = scene.LensRadius;
        Run(scene, 3);
        Assert.True(scene.LensRadius < wide, "it drains on its own");

        s.UndertowClickWiden = 0;
        double before = scene.LensRadius;
        scene.Click(new SKPoint(200, 300));
        Assert.Equal(before, scene.LensRadius, 3);
    }

    [Fact]
    [Trait("Category", "Render")]
    public void It_renders_idle_and_mid_effect_and_dumps_when_asked()
    {
        using var empty = Shot(null);
        var s = new AppSettings { BrainDrainBlurStrength = 70, BrainDrainMeltEnabled = true };

        // Idle: the soft copy settled over the slice, Undertow not lit.
        using (var idle = Make(s))
        {
            idle.Start();
            Run(idle, 1.2);
            using var shot = Shot(idle);
            Dump(shot, "braindrain-idle");
            Assert.True(Differs(empty, shot) > 500, "the blur covers the slice");
        }

        // Mid-effect: Undertow lit, the clear lens moved to a click.
        using var mid = Make(s, lit: true);
        mid.Start();
        Run(mid, 1.2);
        mid.Click(new SKPoint(150, 380));
        Run(mid, 1.6);
        using var busy = Shot(mid);
        Dump(busy, "braindrain-mid");
        Assert.True(mid.LensOn);
        // Inside the lens the slice is the sharp desktop again.
        Assert.Equal(At(empty, mid.LensAt), At(busy, mid.LensAt));
    }
}
