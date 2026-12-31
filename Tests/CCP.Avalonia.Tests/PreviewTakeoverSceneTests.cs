using System;
using ConditioningControlPanel.Controls.Preview;
using ConditioningControlPanel.Controls.Preview.Scenes;
using ConditioningControlPanel.Models;
using SkiaSharp;
using Xunit;
using static CCP.Avalonia.Tests.PreviewSceneShot;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The Takeover tab's Live Preview scene on the Avalonia head (lane P2, 2026-12-09; twin of the WPF
/// PreviewP5Tests). WPF's drawn stand-in: one mock browser window, no real browser, site or sound, with a
/// compressed takeover playing each beat only while its switch is on. With env CCP_ROWS_DUMP=&lt;dir&gt; the
/// render test saves takeover-idle.png, takeover-mid.png and takeover-notice.png at the card's real size.
/// </summary>
public class PreviewTakeoverSceneTests
{
    /// <summary>The card: 296 square, the bezel inside it.</summary>
    private const float CardW = 296, CardH = 296;
    private static readonly SKRect Card = new(0, 0, CardW - 2 * PreviewDesktop.Bezel, CardH - 2 * PreviewDesktop.Bezel);

    private static AppSettings Everything() => new()
    {
        AutonomyRandomIntervalSeconds = 30, AutonomyCooldownSeconds = 10, AutonomyIntensity = 7,
        AutonomyAnnouncementChance = 100, AutonomyRandomTriggerEnabled = true, AutonomyIdleTriggerEnabled = false,
        AutonomyCanTriggerWebVideo = true, AutonomyCanTriggerWallpaper = true, WallpaperEnabled = false, WallpaperPulseSeconds = 10,
        AutonomyCanTriggerVoiceCommand = true, MicConsentGiven = true, MantraChantEnabled = true, MantraChantGapSeconds = 5,
        MantraChantVolume = 60, ShowTakeoverCountdownBar = true,
    };

    private static AppSettings Nothing() => new()
    {
        AutonomyAnnouncementChance = 0, AutonomyRandomTriggerEnabled = true, AutonomyCanTriggerWebVideo = false,
        AutonomyCanTriggerWallpaper = false, AutonomyCanTriggerVoiceCommand = false, MicConsentGiven = true,
        MantraChantEnabled = false, ShowTakeoverCountdownBar = false, AutonomyRandomIntervalSeconds = 30, AutonomyCooldownSeconds = 10,
    };

    private static TakeoverPreviewScene Scene(AppSettings s, MotionLevel level = MotionLevel.Full, int seed = 3)
    {
        var scene = new TakeoverPreviewScene(() => s, () => level, () => false, new Random(seed));
        scene.Layout(Card, Card);
        return scene;
    }

    private static void Run(IPreviewScene scene, double seconds, Action? each = null)
    {
        for (double t = 0; t < seconds; t += 1 / 30.0) { scene.Tick(1 / 30.0); each?.Invoke(); }
    }

    [Fact]
    public void The_id_takeover_finds_the_class_and_it_has_a_real_parameterless_constructor()
    {
        Assert.NotNull(typeof(TakeoverPreviewScene).GetConstructor(Type.EmptyTypes));
        using var scene = ByName("takeover");
        Assert.IsType<TakeoverPreviewScene>(scene);
        Assert.IsNotAssignableFrom<IPreviewWallpaperScene>(scene);   // it paints its own wall AND the browser over it
    }

    [Fact]
    public void It_wakes_on_a_watched_setting_and_sleeps_after_the_window()
    {
        using var scene = Scene(Everything());
        double now = 50;
        var d = new PreviewDriver(scene, () => now);
        foreach (var n in new[] { nameof(AppSettings.AutonomyCanTriggerWebVideo), nameof(AppSettings.WallpaperEnabled),
                     nameof(AppSettings.MantraChantEnabled), nameof(AppSettings.ShowTakeoverCountdownBar), nameof(AppSettings.AutonomyRandomIntervalSeconds) })
            Assert.True(d.Watches(n), n);
        Assert.False(d.SettingChanged(nameof(AppSettings.SubliminalFrequency)));
        Assert.False(d.WantsClock);
        Assert.True(d.SettingChanged(nameof(AppSettings.AutonomyCanTriggerWebVideo)));
        Assert.True(d.WantsClock);
        Assert.InRange(RunFrames(d, s => now += s, 12), 280, 310);
        Assert.False(d.WantsClock);
        Assert.Equal(0, RunFrames(d, s => now += s, 3));
        Assert.True(scene.Takeovers >= 1);   // the change played a takeover inside the window
        d.Pace = PreviewGate.Pace(MotionLevel.Full, panelQuiet: true, allowAmbientLoops: false, tierAllowsMotion: true);
        d.SettingChanged(nameof(AppSettings.MantraChantEnabled));
        Assert.False(d.Click(new SKPoint(100, 100)));
        Assert.Equal(0, RunFrames(d, s => now += s, 3));
    }

    [Fact]
    public void Every_beat_plays_when_its_switch_is_on()
    {
        using var scene = Scene(Everything());
        scene.Start();
        double notice = 0, grow = 0, mantra = 0, chant = 0, wall = 0, countdown = 0;
        Run(scene, 8, () =>
        {
            notice = Math.Max(notice, scene.Notice); grow = Math.Max(grow, scene.Grow); mantra = Math.Max(mantra, scene.Mantra);
            chant = Math.Max(chant, scene.Chant); wall = Math.Max(wall, scene.WallMix); countdown = Math.Max(countdown, scene.Countdown);
        });
        Assert.True(scene.Takeovers >= 1);
        Assert.True(notice > 0.95, $"notice {notice}");
        Assert.True(grow > 0.95, $"grow {grow}");
        Assert.True(mantra > 0.95, $"mantra {mantra}");
        Assert.True(chant > 0.3, $"chant {chant}");
        Assert.True(wall > 0.95, $"wall {wall}");
        Assert.True(countdown > 0.95, $"countdown {countdown}");
        Assert.Contains(scene.Word, TakeoverPreviewScene.Words);
    }

    [Fact]
    public void A_beat_whose_switch_is_off_never_draws()
    {
        using var scene = Scene(Nothing());
        scene.Start();
        Run(scene, 20, () =>
        {
            Assert.Equal(0, scene.Notice);
            Assert.Equal(0, scene.Grow);
            Assert.Equal(0, scene.Mantra);
            Assert.Equal(0, scene.Chant);
            Assert.Equal(0, scene.WallMix);
            Assert.Equal(0, scene.Countdown);
        });
        Assert.True(scene.Takeovers >= 2);

        var s = Nothing();
        s.AutonomyCanTriggerVoiceCommand = true; s.MicConsentGiven = false;
        using var noMic = Scene(s);
        noMic.Start();
        Run(noMic, 8, () => Assert.Equal(0, noMic.Mantra));
    }

    [Fact]
    public void A_switch_turned_off_mid_takeover_fades_its_beat_out()
    {
        var s = Everything();
        using var scene = Scene(s);
        scene.Click(new SKPoint(50, 50));
        Run(scene, 2.6);
        Assert.True(scene.Grow > 0.9);
        s.AutonomyCanTriggerWebVideo = false;
        scene.SettingChanged(nameof(AppSettings.AutonomyCanTriggerWebVideo));
        scene.Tick(1 / 30.0);
        Assert.True(scene.Grow > 0.5, "no cut: it eases back");
        Run(scene, 0.5);
        Assert.Equal(0, scene.Grow);
    }

    [Fact]
    public void A_click_starts_a_takeover_now_and_not_twice_at_once()
    {
        var s = Everything();
        s.AutonomyRandomTriggerEnabled = false;
        using var scene = Scene(s);
        Run(scene, 5);
        Assert.Equal(0, scene.Takeovers);
        scene.Click(new SKPoint(120, 120));
        Assert.True(scene.InTakeover);
        Assert.Equal(1, scene.Takeovers);
        scene.Click(new SKPoint(120, 120));
        Assert.Equal(1, scene.Takeovers);
        Run(scene, 10);
        Assert.False(scene.InTakeover);
        Assert.Equal(1, scene.Takeovers);
        Assert.True(double.IsPositiveInfinity(scene.NextAt));
    }

    [Fact]
    public void The_interval_sets_the_wait_to_the_next_takeover()
    {
        double Wait(int interval)
        {
            var s = Nothing();
            s.AutonomyRandomIntervalSeconds = interval; s.AutonomyCooldownSeconds = 10;
            using var scene = Scene(s);
            scene.Click(default);
            while (scene.InTakeover) scene.Tick(1 / 30.0);
            return scene.NextAt - scene.Clock;
        }
        Assert.InRange(Wait(30), 1.9, 2.1);
        Assert.InRange(Wait(300), 5.9, 6.1);
    }

    [Fact]
    public void The_wallpaper_comes_back_unless_keep_is_on()
    {
        var s = Everything();
        s.AutonomyRandomTriggerEnabled = false; s.WallpaperPulseSeconds = 10;
        using var scene = Scene(s);
        scene.Click(default);
        Run(scene, 2.5);
        Assert.Equal(1, scene.WallMix);
        Run(scene, 6);
        Assert.False(scene.InTakeover);
        Assert.Equal(0, scene.WallMix);

        s.WallpaperEnabled = true;   // Keep
        using var kept = Scene(s);
        kept.Click(default);
        Run(kept, 15);
        Assert.False(kept.InTakeover);
        Assert.Equal(1, kept.WallMix);
        s.WallpaperEnabled = false;
        kept.SettingChanged(nameof(AppSettings.WallpaperEnabled));
        Run(kept, 9);
        Assert.Equal(0, kept.WallMix);
    }

    [Fact]
    public void Motion_off_is_a_still_of_the_middle_and_never_animates()
    {
        using var scene = Scene(Everything(), MotionLevel.Off);
        double now = 0;
        var d = new PreviewDriver(scene, () => now)
        {
            Pace = PreviewGate.Pace(MotionLevel.Off, panelQuiet: false, allowAmbientLoops: true, tierAllowsMotion: true),
        };
        Assert.True(d.Open());
        Assert.False(d.WantsClock);
        Assert.Equal(0, RunFrames(d, s => now += s, 5));
        double clock = scene.Clock;
        Assert.True(scene.InTakeover);
        Assert.Equal(1, scene.Grow);
        Assert.Equal(1, scene.Mantra);
        Assert.Equal(1, scene.WallMix);
        Assert.Equal(0, scene.Notice);
        d.SettingChanged(nameof(AppSettings.MantraChantVolume));
        d.Click(new SKPoint(20, 20));
        Assert.Equal(clock, scene.Clock);
        Assert.Equal(1, scene.Takeovers);
        Assert.Equal(1, scene.Grow);
    }

    [Fact]
    [Trait("Category", "Render")]
    public void It_renders_idle_and_mid_takeover_and_dumps_when_asked()
    {
        using var empty = Shot(null, Card);

        // Idle: between takeovers, the browser at rest and the countdown bar running.
        var si = Everything();
        si.AutonomyAnnouncementChance = 0;
        using (var idle = Scene(si, seed: 10))
        {
            idle.Click(default);
            while (idle.InTakeover) idle.Tick(1 / 30.0);
            Run(idle, 0.6);
            Assert.False(idle.InTakeover);
            Assert.True(idle.Countdown > 0.9);
            using var shot = Shot(idle, Card);
            Dump(shot, "takeover-idle");
            var win = idle.RestWindow();
            Assert.NotEqual(At(empty, new SKPoint(win.Left + 40, win.MidY)), At(shot, new SKPoint(win.Left + 40, win.MidY)));
        }

        // Mid takeover, every beat on: notice gone, wall up, window full, mantra and chant on.
        var s = Everything();
        using var scene = Scene(s, seed: 11);
        scene.Start();
        Run(scene, 0.9);
        Assert.True(scene.InTakeover);
        Run(scene, 2.75);
        Assert.True(scene.Grow > 0.9 && scene.Mantra > 0.9 && scene.WallMix > 0.9);
        using var busy = Shot(scene, Card);
        Dump(busy, "takeover-mid");
        var probe = new SKPoint(Card.Width * 0.75f, Card.Height * 0.75f);
        Assert.NotEqual(At(empty, probe), At(busy, probe));

        // The start of a takeover with the notice in, the wallpaper off.
        var s2 = Everything();
        s2.AutonomyCanTriggerWallpaper = false;
        using var rest = Scene(s2, seed: 12);
        rest.Start();
        Run(rest, 1.3);
        Assert.True(rest.Notice > 0.9);
        using var shot2 = Shot(rest, Card);
        Dump(shot2, "takeover-notice");
    }
}
