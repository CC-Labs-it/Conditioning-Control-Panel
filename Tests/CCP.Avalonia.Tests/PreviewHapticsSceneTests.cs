using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Controls.Preview;
using ConditioningControlPanel.Controls.Preview.Scenes;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Tests;
using SkiaSharp;
using Xunit;
using static CCP.Avalonia.Tests.PreviewSceneShot;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The toy page's Live Preview scene on the Avalonia head (lane P2, 2026-12-09; twin of the WPF
/// PreviewP4Tests). Vibration cannot be seen, so it is WPF's drawn pulse monitor: a plain capsule and a
/// scrolling trace, everything simulated, no toy reached. A source scan proves the scene names nothing that
/// could reach a toy. With env CCP_ROWS_DUMP=&lt;dir&gt; the render test saves haptics-idle.png and
/// haptics-mid.png at the card's size (300 x 520 screen).
/// </summary>
public class PreviewHapticsSceneTests
{
    private static readonly SKRect Card = new(0, 0, 300, 520);

    private static HapticsPreviewScene Make(AppSettings s, MotionLevel level = MotionLevel.Full, int seed = 7)
    {
        var scene = new HapticsPreviewScene(() => s, () => level, () => false, new Random(seed));
        scene.Layout(Card, Card);
        return scene;
    }

    /// <summary>Settings with the show's rows set (on/off, strength) and nothing else changed.</summary>
    private static AppSettings With(bool rows = true, double amp = 0.5)
    {
        var s = new AppSettings();
        foreach (var key in new[] { "FlashDecay", "FlashClick", "SubliminalTrigger", "BubblePop" })
            s.Haptics.V2.Events[key] = new HapticEventRule { Enabled = rows, Intensity = amp };
        return s;
    }

    private static void Run(IPreviewScene scene, double seconds, Action? each = null)
    {
        for (double t = 0; t < seconds; t += 1 / 30.0) { scene.Tick(1 / 30.0); each?.Invoke(); }
    }

    [Fact]
    public void A_watched_setting_wakes_it_and_it_sleeps_after_the_wake_window()
    {
        double now = 50;
        using var scene = Make(With());
        var d = new PreviewDriver(scene, () => now);
        Assert.False(d.WantsClock);
        Assert.False(d.SettingChanged(nameof(AppSettings.SubliminalFrequency)));
        Assert.False(d.WantsClock);

        foreach (var name in new[] { nameof(HapticSettings.GlobalIntensity), nameof(HapticSettings.V2),
                     nameof(AudioSyncSettings.ManualLatencyOffsetMs), nameof(AudioSyncSettings.BassWeight), nameof(AppSettings.Haptics) })
            Assert.Contains(name, scene.Settings);

        Assert.True(d.SettingChanged(nameof(HapticSettings.GlobalIntensity)));
        Assert.True(d.WantsClock);
        Assert.InRange(RunFrames(d, s => now += s, PreviewDriver.WakeSeconds + 1), 280, 310);
        Assert.False(d.WantsClock);
        Assert.Equal(0, RunFrames(d, s => now += s, 4));

        Assert.True(d.Click(new SKPoint(150, 300)));
        Assert.True(d.WantsClock);
    }

    [Fact]
    public void The_trace_never_crosses_the_max_power_line()
    {
        var s = With(amp: 1.0);
        s.Haptics.GlobalIntensity = 1.0;
        s.Haptics.V2.MasterCap = 0.35;
        s.Haptics.V2.Temperament = "cruel";
        s.Haptics.AudioSync.Enabled = true;
        s.Haptics.AudioSync.Sensitivity = 3.0;
        s.Haptics.LuminanceSyncEnabled = true;
        s.Haptics.LuminanceSyncIntensity = 1.0;
        using var scene = Make(s);
        scene.Start();
        double worst = 0;
        int step = 0;
        Run(scene, 8, () =>
        {
            worst = Math.Max(worst, scene.Level);
            if (++step % 9 == 0) scene.Click(new SKPoint(5, 5));
        });
        Assert.Equal(0.35, scene.Cap, 3);
        Assert.True(worst <= scene.Cap + 1e-9, $"level {worst} over the cap {scene.Cap}");
        Assert.True(scene.TraceMax <= scene.Cap + 1e-6, $"trace {scene.TraceMax} over the cap {scene.Cap}");
        Assert.True(scene.TraceMax > scene.Cap - 0.01, "the ceiling was reached and held");

        s.Haptics.V2.MasterCap = double.NaN;
        Assert.Equal(HapticsPreviewScene.DefaultCap, scene.Cap, 3);
    }

    [Fact]
    public void A_click_is_one_test_pulse_and_the_trace_answers_it()
    {
        var s = With(rows: false);
        using var scene = Make(s);
        Run(scene, 2);
        Assert.Equal(0, scene.PulsesSent);
        Assert.Equal(0, scene.TraceMax);

        scene.Click(new SKPoint(scene.Capsule.X, scene.Capsule.Y));
        Assert.Equal(1, scene.PulsesSent);
        Assert.Equal(1, scene.TestPulses);
        double peak = 0;
        Run(scene, 0.3, () => peak = Math.Max(peak, scene.Level));
        Assert.True(peak > 0.3, $"peak {peak}");
        Run(scene, 1.5);
        Assert.Equal(0, scene.Level, 3);
        Assert.Equal(1, scene.PulsesSent);
    }

    [Fact]
    public void Off_motion_never_animates_held_never_moves_and_the_still_is_settled()
    {
        double now = 0;
        using var scene = Make(With(), MotionLevel.Off);
        var d = new PreviewDriver(scene, () => now) { Pace = PreviewGate.Pace(MotionLevel.Off, false, true, true) };
        d.Open();
        d.SettingChanged(nameof(HapticSettings.GlobalIntensity));
        d.Click(new SKPoint(5, 5));
        Assert.False(d.WantsClock);
        Assert.Equal(0, RunFrames(d, s => now += s, 3));
        Assert.Equal(0, d.Ticks);
        Assert.True(scene.TraceMax > 0);
        Assert.Equal(0, scene.Jitter);

        d.Pace = PreviewGate.Pace(MotionLevel.Full, panelQuiet: true, allowAmbientLoops: false, tierAllowsMotion: true);
        Assert.False(d.Click(new SKPoint(1, 1)));
        d.SettingChanged(nameof(HapticSettings.GlobalIntensity));
        Assert.Equal(0, RunFrames(d, s => now += s, 3));
    }

    [Fact]
    public void The_id_haptics_finds_the_class_with_a_public_constructor()
    {
        using var scene = ByName("haptics");
        Assert.IsType<HapticsPreviewScene>(scene);
        Assert.NotEmpty(scene.Settings);
    }

    [Fact]
    public void The_show_kicks_only_through_rows_that_are_on_and_the_master_switch_flattens_it()
    {
        using var off = Make(With(rows: false));
        off.Start();
        Run(off, 6);
        Assert.Equal(0, off.ItemsShown);
        Assert.Equal(0, off.PulsesSent);

        var s = With(amp: 0.8);
        using var on = Make(s);
        on.Start();
        Run(on, 6);
        Assert.InRange(on.ItemsShown, 3, 6);
        Assert.True(on.PulsesSent >= 3);
        Assert.True(on.TraceMax > 0.2);

        s.Haptics.Enabled = false;
        Run(on, HapticsPreviewScene.TraceSeconds + 0.5);
        Assert.True(on.ItemsShown >= 6);
        Assert.Equal(0, on.TraceMax);
    }

    [Fact]
    public void Delay_moves_the_audio_kick_late_and_power_sizes_it()
    {
        int PeakFrame(int delayMs, double power, out double peak)
        {
            var s = With(rows: false);
            s.Haptics.AudioSync.Enabled = true;
            s.Haptics.AudioSync.Smoothing = 0;
            s.Haptics.AudioSync.ManualLatencyOffsetMs = delayMs;
            s.Haptics.AudioSync.LiveIntensity = power;
            using var scene = Make(s);
            var levels = new List<double>();
            Run(scene, 4 * HapticsPreviewScene.BeatSeconds, () => levels.Add(scene.Level));
            int from = 69, to = Math.Min(levels.Count, from + 24);
            int best = from;
            for (int i = from; i < to; i++) if (levels[i] > levels[best]) best = i;
            peak = levels[best];
            return best - from;
        }
        int early = PeakFrame(0, 1.0, out var full);
        int late = PeakFrame(400, 1.0, out _);
        PeakFrame(0, 0.4, out var weak);
        Assert.InRange(late - early, 10, 14);
        Assert.True(weak < full * 0.6, $"power 40% gives {weak} against {full}");
        Assert.True(full > 0.2);
    }

    [Fact]
    public void Stand_aside_flattens_the_floor_after_a_test_pulse_only_with_toy_input_on()
    {
        double FloorAfterPress(bool toyInput)
        {
            var s = With(rows: false);
            s.Haptics.AudioSync.Enabled = true;
            s.Haptics.AudioSync.Smoothing = 0;
            s.Haptics.ToyInputEnabled = toyInput;
            s.Haptics.UserOverrideCooldownSec = 120;
            using var scene = Make(s);
            Run(scene, 1);
            scene.Click(new SKPoint(5, 5));
            Run(scene, 0.7);
            double most = 0;
            Run(scene, 1.6, () => most = Math.Max(most, scene.Level));
            Assert.Equal(toyInput, scene.StandingAside);
            return most;
        }
        Assert.Equal(0, FloorAfterPress(true), 6);
        Assert.True(FloorAfterPress(false) > 0.1);
        Assert.Equal(0.8, HapticsPreviewScene.StandAside(5), 3);
        Assert.Equal(3.5, HapticsPreviewScene.StandAside(120), 3);
    }

    /// <summary>The scene names nothing that could reach a toy: no service, connection or device type.</summary>
    [Fact]
    public void The_scene_names_no_toy_service_connection_or_device()
    {
        var file = Path.Combine(SourceRoots.RepoRoot, "CCP.Avalonia", "Controls", "Preview", "Scenes", "HapticsPreviewScene.cs");
        var text = File.ReadAllText(file);
        string[] banned =
        {
            "App.Haptics", "Services.Haptics", "HapticService", "IHapticProvider", "HapticMixer", "HapticTemperament",
            "Lovense", "Buttplug", "Intiface", "Provider", "Device", "Director", "ToyInputService", "FunScriptService",
            "LockdownDose", "SetLayer", "SendPulse", "Vibrate", "Connect", "HttpClient", "WebSocket", "Socket",
            "Settings.Save", "Settings?.Save", "NAudio", "WaveOut", "PlaySound", ".Rule(",
        };
        var hits = banned.Where(w => text.Contains(w, StringComparison.Ordinal)).ToList();
        Assert.True(hits.Count == 0, "HapticsPreviewScene.cs names " + string.Join(", ", hits));
        Assert.DoesNotContain(".Haptics.", text);
        Assert.DoesNotContain("Events[", text);
    }

    /// <summary>Reading a row the settings do not hold yet writes nothing (a fresh file stays fresh).</summary>
    [Fact]
    public void Running_the_scene_writes_no_haptics_row()
    {
        var s = new AppSettings();
        int events = s.Haptics.V2.Events.Count, layers = s.Haptics.V2.Layers.Count;
        using var scene = Make(s);
        scene.Start();
        Run(scene, 4);
        scene.Click(scene.Capsule);
        Run(scene, 1);
        Assert.Equal(events, s.Haptics.V2.Events.Count);
        Assert.Equal(layers, s.Haptics.V2.Layers.Count);
    }

    [Fact]
    [Trait("Category", "Render")]
    public void It_renders_idle_and_mid_effect_and_dumps_when_asked()
    {
        using var empty = Shot(null, Card);

        // Idle: switched on, every row of the show off, no pulse: a flat trace under a still capsule.
        using (var idle = Make(With(rows: false)))
        {
            idle.Start();
            Run(idle, 2);
            using var shot = Shot(idle, Card);
            Dump(shot, "haptics-idle");
            var m = idle.Monitor;
            Assert.NotEqual(At(empty, new SKPoint(m.MidX, m.Bottom - 20)), At(shot, new SKPoint(m.MidX, m.Bottom - 20)));
        }

        // Mid-effect: show on, audio sync on, a test pulse in flight.
        var s = With(amp: 0.7);
        s.Haptics.AudioSync.Enabled = true;
        s.Haptics.V2.MasterCap = 0.7;
        using var scene = Make(s, seed: 3);
        scene.Start();
        Run(scene, 3.25);
        scene.Click(scene.Capsule);
        Run(scene, 0.12);
        using var busy = Shot(scene, Card);
        Dump(busy, "haptics-mid");
        Assert.True(scene.Level > 0.1);
        Assert.True(scene.TraceMax > 0.2);
    }
}
