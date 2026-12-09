using System;
using System.IO;
using ConditioningControlPanel.Controls.Preview;
using ConditioningControlPanel.Controls.Preview.Scenes;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Tests;
using SkiaSharp;
using Xunit;
using static CCP.Avalonia.Tests.PreviewSceneShot;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The Mind Wipe page's Live Preview scene on the Avalonia head (lane P2, 2026-12-09; twin of the WPF
/// PreviewP3Tests mind wipe part). Mind Wipe is heard, and the preview is silent, so this is WPF's drawn
/// stand-in: a speaker mark sending soft rings. With env CCP_ROWS_DUMP=&lt;dir&gt; the render test saves
/// mindwipe-idle.png and mindwipe-mid.png.
/// </summary>
public class PreviewMindWipeSceneTests
{
    private static MindWipePreviewScene Make(AppSettings s, MotionLevel level = MotionLevel.Full)
    {
        var scene = new MindWipePreviewScene(() => s, () => level, () => false);
        scene.Layout(Screen, Screen);
        return scene;
    }

    [Fact]
    public void The_id_mindwipe_finds_the_class_with_a_public_constructor()
    {
        using var scene = ByName("mindwipe");
        Assert.IsType<MindWipePreviewScene>(scene);
        Assert.Contains(nameof(AppSettings.MindWipeFrequency), scene.Settings);
    }

    [Fact]
    public void A_watched_setting_wakes_it_and_it_sleeps_after_the_wake_window()
    {
        double now = 50;
        using var scene = Make(new AppSettings());
        var d = new PreviewDriver(scene, () => now);
        Assert.False(d.SettingChanged(nameof(AppSettings.SubliminalFrequency)));
        Assert.True(d.SettingChanged(nameof(AppSettings.MindWipeVolume)));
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
        using var scene = Make(new AppSettings(), MotionLevel.Off);
        var d = new PreviewDriver(scene, () => now) { Pace = PreviewGate.Pace(MotionLevel.Off, false, true, true) };
        d.Open();
        d.SettingChanged(nameof(AppSettings.MindWipeVolume));
        d.Click(new SKPoint(120, 300));
        Assert.False(d.WantsClock);
        Assert.Equal(0, RunFrames(d, s => now += s, 3));
        Assert.Equal(0, d.Ticks);

        d.Pace = PreviewGate.Pace(MotionLevel.Full, panelQuiet: true, allowAmbientLoops: false, tierAllowsMotion: true);
        Assert.False(d.Click(new SKPoint(1, 1)));
        d.SettingChanged(nameof(AppSettings.MindWipeVolume));
        Assert.Equal(0, RunFrames(d, s => now += s, 3));
    }

    [Fact]
    public void Mind_wipe_rings_follow_per_hour_volume_and_loop_and_a_click_sends_one_wipe()
    {
        var s = new AppSettings { MindWipeFrequency = 1, MindWipeVolume = 20, MindWipeLoop = false };
        using var slow = Make(s);
        slow.Start();
        Run(slow, 10);
        int few = slow.RingsSent;

        var f = new AppSettings { MindWipeFrequency = 180, MindWipeVolume = 20 };
        using var fast = Make(f);
        fast.Start();
        Run(fast, 10);
        Assert.True(fast.RingsSent >= few * 3, $"{fast.RingsSent} rings at 180 an hour, {few} at 1");

        float small = slow.MaxRadius;
        s.MindWipeVolume = 100;
        Assert.True(slow.MaxRadius > small * 2);

        int sent = slow.RingsSent;
        slow.Click(new SKPoint(10, 10));
        Assert.Equal(sent + MindWipePreviewScene.RingsPerWipe, slow.RingsSent);

        var l = new AppSettings { MindWipeLoop = true, MindWipeFrequency = 1 };
        using var loop = Make(l);
        loop.Start();
        Run(loop, 10);
        Assert.InRange(loop.RingsSent, 8, 10);   // a steady pulse every 1.1 s
    }

    [Fact]
    public void The_scene_names_no_audio_device_or_player()
    {
        var src = File.ReadAllText(Path.Combine(SourceRoots.RepoRoot, "CCP.Avalonia", "Controls", "Preview", "Scenes", "MindWipePreviewScene.cs"));
        foreach (var word in new[] { "LibVLC", "NAudio", "WaveOut", "MediaPlayer", "App.Audio", "PlayOneShot", "MindWipeService" })
            Assert.DoesNotContain(word, src, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Render")]
    public void It_renders_idle_and_mid_effect_and_dumps_when_asked()
    {
        using var empty = Shot(null);
        var s = new AppSettings { MindWipeFrequency = 120, MindWipeVolume = 80 };

        // Idle: the speaker mark between two wipes, no ring out.
        using (var idle = Make(s))
        {
            idle.Start();
            Run(idle, 0.2);
            Assert.Equal(0, idle.RingsOut);
            using var shot = Shot(idle);
            Dump(shot, "mindwipe-idle");
            Assert.NotEqual(At(empty, idle.Speaker), At(shot, idle.Speaker));
        }

        // Mid-effect: a wipe spreading from the speaker.
        using var mid = Make(s);
        mid.Start();
        Run(mid, 1.2);
        mid.Click(new SKPoint(150, 380));
        Run(mid, 0.55);
        Assert.True(mid.RingsOut >= 2, $"{mid.RingsOut} rings out");
        using var busy = Shot(mid);
        Dump(busy, "mindwipe-mid");
        Assert.True(Differs(empty, busy) > 50);
    }
}
