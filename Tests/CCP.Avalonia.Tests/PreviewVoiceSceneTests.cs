using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ConditioningControlPanel.Controls.Preview;
using ConditioningControlPanel.Controls.Preview.Scenes;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Tests;
using SkiaSharp;
using Xunit;
using static CCP.Avalonia.Tests.PreviewSceneShot;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The Voice tab's (She's Listening) Live Preview scene on the Avalonia head (lane P2, 2026-12-09; twin of
/// the WPF PreviewP6Tests). WPF's drawn stand-in that opens no input device: a listening pill, a wave made
/// in code and neutral words that are "heard". With env CCP_ROWS_DUMP=&lt;dir&gt; the render test saves
/// voice-idle.png, voice-mid.png and voice-still.png at the card's size (374 x 494 screen).
/// </summary>
public class PreviewVoiceSceneTests
{
    private static readonly SKRect Card = new(0, 0, 374, 494);

    private static AppSettings Armed(bool wake = true, bool ptt = false) => new()
    {
        MicConsentGiven = true, SpeechWakeWordEnabled = wake, SpeechPushToTalkEnabled = ptt,
    };

    private static VoicePreviewScene Make(AppSettings s, MotionLevel level = MotionLevel.Full, int seed = 11)
    {
        var scene = new VoicePreviewScene(() => s, () => level, () => false, new Random(seed));
        scene.Layout(Card, Card);
        return scene;
    }

    [Fact]
    public void A_watched_setting_wakes_it_and_it_sleeps_after_the_wake_window()
    {
        double now = 50;
        using var scene = Make(Armed());
        var d = new PreviewDriver(scene, () => now);
        Assert.False(d.WantsClock);
        Assert.False(d.SettingChanged(nameof(AppSettings.SubliminalFrequency)));
        Assert.False(d.WantsClock);

        foreach (var name in new[] { nameof(AppSettings.SpeechWakeWordEnabled), nameof(AppSettings.SpeechPushToTalkEnabled),
                     nameof(AppSettings.SpeechLoudnessThreshold), nameof(AppSettings.SpeechMatchThreshold),
                     nameof(AppSettings.SpeechHeadphonesMode), nameof(AppSettings.MicConsentGiven) })
            Assert.True(d.Watches(name), name);

        Assert.True(d.SettingChanged(nameof(AppSettings.SpeechMatchThreshold)));
        Assert.True(d.WantsClock);
        Assert.InRange(RunFrames(d, s => now += s, PreviewDriver.WakeSeconds + 1), 280, 310);
        Assert.False(d.WantsClock);
        Assert.Equal(0, RunFrames(d, s => now += s, 4));
        Assert.True(scene.WakesHeard + scene.WordsHeard > 0, "something was heard while awake");

        Assert.True(d.Click(new SKPoint(100, 300)));
        Assert.True(d.WantsClock);
    }

    [Fact]
    public void With_the_master_switch_off_no_word_is_ever_heard()
    {
        foreach (var s in new[] { Armed(wake: false, ptt: false), new AppSettings { SpeechWakeWordEnabled = true },
                     new AppSettings { SpeechPushToTalkEnabled = true, SpeechWakeWordEnabled = true } })
        {
            using var scene = Make(s);
            scene.Start();
            for (int i = 0; i < 6; i++) { scene.Click(new SKPoint(150, 200)); Run(scene, 3); }
            Assert.Equal(0, scene.WordsHeard);
            Assert.Equal(0, scene.WakesHeard);
            Assert.Empty(scene.Log);
            Assert.False(scene.Busy);
        }
    }

    [Fact]
    public void With_the_wake_word_on_no_command_lights_before_the_wake_chip()
    {
        var s = Armed(wake: true);
        s.SpeechWakeMatchThreshold = 0.9;
        using var scene = Make(s);
        scene.Start();
        Run(scene, 120);
        Assert.Contains("wake+", scene.Log);
        Assert.Contains("wake-", scene.Log);
        Assert.Contains(scene.Log, e => e.StartsWith("word+:", StringComparison.Ordinal));
        string? last = null;
        foreach (var e in scene.Log)
        {
            if (e.StartsWith("word", StringComparison.Ordinal))
                Assert.True(last == "wake+", $"a command word ({e}) came after '{last}', not a lit wake chip");
            last = e;
        }

        using var bare = Make(Armed(wake: false, ptt: true));
        bare.Start();
        Run(bare, 30);
        Assert.DoesNotContain(bare.Log, e => e.StartsWith("wake", StringComparison.Ordinal));
        Assert.True(bare.WordsHeard > 0);
    }

    [Fact]
    public void A_click_hears_one_word_now()
    {
        using var scene = Make(Armed(wake: false, ptt: true));
        Run(scene, 0.2);
        Assert.Equal(0, scene.WordsHeard);
        scene.Click(new SKPoint(120, 300));
        Assert.True(scene.Busy);
        Run(scene, 1.4);
        Assert.Equal(1, scene.WordsHeard);
        scene.Click(new SKPoint(120, 300));
        Run(scene, 0.3);
        Assert.Equal(1, scene.WordsHeard);
    }

    [Fact]
    public void Precision_and_sensitivity_change_how_often_a_word_is_taken()
    {
        int Taken(double match, double loud)
        {
            var s = Armed(wake: false, ptt: true);
            s.SpeechMatchThreshold = match;
            s.SpeechLoudnessThreshold = loud;
            using var scene = Make(s);
            scene.Start();
            Run(scene, 200);
            return scene.WordsTaken;
        }
        Assert.True(Taken(0.2, 0.010) > Taken(1.0, 0.010) + 5);
        Assert.True(Taken(0.62, 0.045) < Taken(0.62, 0.010));
        Assert.True(VoicePreviewScene.Need(new AppSettings { SpeechLoudnessThreshold = 0.045 })
                    > VoicePreviewScene.Need(new AppSettings { SpeechLoudnessThreshold = 0.004 }));
    }

    [Fact]
    public void Off_motion_never_animates_and_held_never_moves()
    {
        double now = 0;
        using var scene = Make(Armed(), MotionLevel.Off);
        var d = new PreviewDriver(scene, () => now) { Pace = PreviewGate.Pace(MotionLevel.Off, false, true, true) };
        d.Open();
        d.SettingChanged(scene.Settings[0]);
        d.Click(new SKPoint(120, 300));
        Assert.False(d.WantsClock);
        Assert.Equal(0, RunFrames(d, s => now += s, 3));
        Assert.Equal(0, d.Ticks);

        d.Pace = PreviewGate.Pace(MotionLevel.Full, panelQuiet: true, allowAmbientLoops: false, tierAllowsMotion: true);
        Assert.False(d.Click(new SKPoint(1, 1)));
        d.SettingChanged(scene.Settings[0]);
        Assert.Equal(0, RunFrames(d, s => now += s, 3));
    }

    [Fact]
    public void The_id_voice_finds_the_class_with_a_public_constructor()
    {
        using var scene = ByName("voice");
        Assert.IsType<VoicePreviewScene>(scene);
        Assert.NotEmpty(scene.Settings);
    }

    [Fact]
    public void The_scene_touches_no_audio_and_hears_only_neutral_words()
    {
        var path = Path.Combine(SourceRoots.RepoRoot, "CCP.Avalonia", "Controls", "Preview", "Scenes", "VoicePreviewScene.cs");
        var code = File.ReadAllText(path);
        foreach (var banned in new[] { "System.Speech", "SpeechService", "SpeechRecogn", "Recognizer", "Recogniser", "Vosk",
                     "Sherpa", "KeywordSpot", "NAudio", "WaveIn", "Wasapi", "MMDevice", "Microphone", "AudioDevice",
                     "App.Speech", "App.Autonomy", "MediaPlayer", "SoundPlayer", "LibVLC", "PlaySound", "PortAudio", "OpenAL", "PulseAudio" })
            Assert.False(code.Contains(banned, StringComparison.OrdinalIgnoreCase), $"VoicePreviewScene.cs names '{banned}'");

        foreach (var w in VoicePreviewScene.Words)
        {
            var low = w.ToLowerInvariant();
            Assert.DoesNotContain(low, new[] { "red", "safe word", "safeword", "stop everything", "make it stop", "all stop", "stop", "hey bambi", "bambi" });
            Assert.False(Regex.IsMatch(low, @"\bred\b|safe|stop|bambi"), w);
        }
        Assert.Equal(new[] { "RELAX", "DEEPER", "FOCUS", "PAUSE" }, VoicePreviewScene.Words);
    }

    [Fact]
    [Trait("Category", "Render")]
    public void It_renders_idle_and_a_lit_word_and_dumps_when_asked()
    {
        using var empty = Shot(null, Card);
        var s = Armed(wake: true);
        s.SpeechWakeMatchThreshold = 0.3; s.SpeechWakeThreshold = 0.1; s.SpeechMatchThreshold = 0.3;

        // Idle: armed and listening, nothing heard yet.
        using (var idle = Make(s))
        {
            Run(idle, 0.4);
            Assert.False(idle.Busy);
            using var shot = Shot(idle, Card);
            Dump(shot, "voice-idle");
            Assert.NotEqual(At(empty, idle.PillCenter), At(shot, idle.PillCenter));
        }

        // Mid-effect: a command word has just lit and its reaction begins.
        using var scene = Make(s);
        scene.Start();
        for (int i = 0; i < 30 * 30 && !scene.Log.Any(e => e.StartsWith("word+", StringComparison.Ordinal)); i++)
            scene.Tick(1 / 30.0);
        Assert.Contains(scene.Log, e => e.StartsWith("word+", StringComparison.Ordinal));
        Run(scene, 0.12);
        using var busy = Shot(scene, Card);
        Dump(busy, "voice-mid");
        Assert.NotEqual(At(empty, scene.ChipCenter), At(busy, scene.ChipCenter));

        // Motion Off: one composed still with a lit word.
        using var still = Make(s, MotionLevel.Off);
        using var off = Shot(still, Card);
        Dump(off, "voice-still");
        Assert.NotEqual(At(empty, still.ChipCenter), At(off, still.ChipCenter));
    }
}
