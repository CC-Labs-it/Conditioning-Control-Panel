using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Controls.Preview;
using ConditioningControlPanel.Controls.Preview.Scenes;
using ConditioningControlPanel.Looks;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Tests;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Live Preview scenes A on the Avalonia head (parity lane P1, 2026-12-09): Flash, Bubbles, Bubble Count,
/// Bouncing Text and Subliminals, ported from WPF 7.4.5 with the WPF tests (PreviewP2Tests, EffectPreviewTests)
/// as their twins. Each scene is pinned on an injected clock: wakes on a watched setting, sleeps after the
/// wake window, Off motion never animates, its limits and its click. With env CCP_P9_PROOF=&lt;dir&gt; the
/// render test saves &lt;scene&gt;-idle.png and &lt;scene&gt;-mid.png (the slice alone, 378 x 1078 DIP at 1.5x).
/// </summary>
public class PreviewScenesATests
{
    private static readonly SKRect Screen = new(0, 0, 378, 1078);

    private static T Laid<T>(T scene, SKRect? visible = null) where T : IPreviewScene
    {
        scene.Layout(Screen, visible ?? Screen);
        return scene;
    }

    private static void Run(IPreviewScene scene, double seconds)
    {
        for (double t = 0; t < seconds; t += 1 / 30.0) scene.Tick(1 / 30.0);
    }

    /// <summary>The shared wake rule, through the real driver on an injected clock, for one scene and one of its settings.</summary>
    private static void WakesAndSleeps(IPreviewScene scene, string watched, string unwatched)
    {
        double now = 50;
        var d = new PreviewDriver(scene, () => now);
        Assert.False(d.WantsClock);
        Assert.False(d.SettingChanged(unwatched));
        Assert.False(d.WantsClock);
        Assert.True(d.SettingChanged(watched));
        Assert.True(d.WantsClock);
        int frames = 0;
        for (double t = 0; t < PreviewDriver.WakeSeconds + 3; t += 1 / 30.0)
        {
            now += 1 / 30.0;
            if (d.WantsClock && d.Frame()) frames++;
        }
        Assert.InRange(frames, 280, 310);
        Assert.False(d.WantsClock);
        // A click wakes it again.
        d.Click(new SKPoint(5, 5));
        Assert.True(d.WantsClock);
        // The show running (panel quiet) holds it: nothing moves on a change or a click.
        d.Pace = PreviewGate.Pace(MotionLevel.Full, panelQuiet: true, allowAmbientLoops: false, tierAllowsMotion: true);
        now += PreviewDriver.WakeSeconds + 1;
        d.SettingChanged(watched);
        Assert.False(d.Click(new SKPoint(10, 10)));
        Assert.False(d.Frame());
    }

    private static void OffNeverAnimates(IPreviewScene scene, string watched)
    {
        double now = 0;
        var d = new PreviewDriver(scene, () => now) { Pace = PreviewGate.Pace(MotionLevel.Off, false, true, true) };
        d.Open();
        d.SettingChanged(watched);
        now += 4;
        Assert.False(d.WantsClock);
        Assert.False(d.Frame());
        Assert.Equal(0, d.Ticks);
    }

    /// <summary>The page names a scene by id; the host finds the class by name and builds it with no arguments.</summary>
    private static IPreviewScene ById(string id)
    {
        var type = typeof(IPreviewScene).Assembly.GetTypes().Single(t =>
            t.Namespace == "ConditioningControlPanel.Controls.Preview.Scenes"
            && string.Equals(t.Name, id + "PreviewScene", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(type.GetConstructor(Type.EmptyTypes));
        return (IPreviewScene)Activator.CreateInstance(type)!;
    }

    private static string SceneSource(string name)
        => File.ReadAllText(Path.Combine(SourceRoots.RepoRoot, "CCP.Avalonia", "Controls", "Preview", "Scenes", name + ".cs"));

    /// <summary>No scene reads media, fires a real effect, makes a sound or writes a setting.</summary>
    private static void KeepsToItself(string name)
    {
        var src = SceneSource(name);
        foreach (var banned in new[]
        {
            // WPF EffectPreviewTests' list: no media lists, packs, Scrolller, audio, haptics or settings writes.
            "GetChaosImagePaths", "GetNextImages", "LoadImageAsync", "ImagePaths", "assets/images", @"assets\images",
            "PackEncryption", "DecryptFile", "ContentPack", "ModResourceResolver", "Scrolller",
            "NAudio", "WaveOut", "LibVLC", "MediaPlayer", "SoundPlayer", "AudioService", "App.Audio", "PlaySound", "PlayOneShot",
            "Haptics", "Settings?.Save", "Settings.Save", "SaveSettings", "App.Flash",
            // This head: no real overlay, no window, no file access.
            "new Window", ".Show()", "FlashOverlay.", "BubbleOverlay.", "SubliminalOverlay.", "BouncingTextOverlay.", "Directory.", "File.",
        })
            Assert.DoesNotContain(banned, src, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\bs\.[A-Z]\w+\s*=[^=>]", src);   // never writes a setting
    }

    // ---------------------------------------------------------------- Subliminals

    private static AppSettings SubSettings() => new()
    {
        SubliminalFrequency = 30, SubliminalDuration = 2, SubliminalOpacity = 80,
    };

    private static SubliminalPreviewScene Sub(AppSettings s, MotionLevel level = MotionLevel.Full)
        => Laid(new SubliminalPreviewScene(() => s, () => level, () => false, () => (WordStyle.Classic, WordMotion.Full), new Random(2)));

    [Fact]
    public void Subliminals_wake_and_sleep_and_off_never_animates()
    {
        using var scene = Sub(SubSettings());
        WakesAndSleeps(scene, nameof(AppSettings.SubliminalFrequency), nameof(AppSettings.FlashFrequency));
        using var off = Sub(SubSettings(), MotionLevel.Off);
        OffNeverAnimates(off, nameof(AppSettings.SubTextColor));
        Assert.True(off.CardUp);   // the settled still shows a card
    }

    [Fact]
    public void Subliminal_cards_use_neutral_words_the_frequency_and_the_duration()
    {
        var s = SubSettings();
        using var fast = Sub(s);
        fast.Start();
        Run(fast, 10);
        Assert.InRange(fast.Shown, 8, 11);
        Assert.Contains(fast.LastWord, SubliminalPreviewScene.Words);

        var slow = SubSettings(); slow.SubliminalFrequency = 1;
        using var few = Sub(slow);
        few.Start();
        Run(few, 10);
        Assert.InRange(few.Shown, 2, 3);

        var longer = SubSettings(); longer.SubliminalDuration = 10;
        using var l = Sub(longer);
        l.Start();
        Run(l, 0.5);
        Assert.True(l.LastCardSeconds > fast.LastCardSeconds + 0.1);
        // A click brings the next card now.
        int shown = few.Shown;
        few.Click(new SKPoint(10, 10));
        Run(few, 0.2);
        Assert.Equal(shown + 1, few.Shown);
    }

    [Fact]
    public void Subliminal_is_found_by_its_id_and_keeps_to_itself()
    {
        using var scene = ById("subliminal");
        Assert.IsType<SubliminalPreviewScene>(scene);
        KeepsToItself(nameof(SubliminalPreviewScene));
    }

    // ---------------------------------------------------------------- Bouncing Text

    private static AppSettings TextSettings() => new()
    {
        BouncingTextSpeed = 5, BouncingTextSize = 100, BouncingTextOpacity = 100, BouncingTextColorMode = 0,
        BouncingTextSecondText = false,
    };

    private static BouncingTextPreviewScene Text(AppSettings s, MotionLevel level = MotionLevel.Full, bool scrawl = false, SKRect? visible = null)
        => Laid(new BouncingTextPreviewScene(() => s, () => level, () => false, () => scrawl, new Random(3)), visible);

    [Fact]
    public void Bouncing_text_wakes_and_sleeps_and_off_never_animates()
    {
        using var scene = Text(TextSettings());
        WakesAndSleeps(scene, nameof(AppSettings.BouncingTextSpeed), nameof(AppSettings.FlashFrequency));
        using var off = Text(TextSettings(), MotionLevel.Off);
        OffNeverAnimates(off, nameof(AppSettings.BouncingTextSize));
    }

    [Fact]
    public void The_word_stays_inside_the_band_second_text_adds_one_and_a_click_makes_it_jump()
    {
        var s = TextSettings(); s.BouncingTextSpeed = 10;
        var band = new SKRect(0, 300, 378, 800);
        using var scene = Text(s, visible: band);
        scene.Start();
        Assert.Equal(1, scene.WordCount);
        for (int i = 0; i < 900; i++)
        {
            scene.Tick(1 / 30.0);
            foreach (var w in scene.Placed)
            {
                Assert.InRange(w.X, band.Left, band.Right - w.W + 0.01);
                Assert.InRange(w.Y, band.Top, band.Bottom - w.H + 0.01);
            }
        }
        s.BouncingTextSecondText = true;
        scene.SettingChanged(nameof(AppSettings.BouncingTextSecondText));
        Assert.Equal(2, scene.WordCount);

        var w0 = scene.Placed[0];
        scene.Click(new SKPoint((float)(w0.X + w0.W / 2), (float)(w0.Y + w0.H / 2)));
        Assert.True(scene.Placed[0].Vy < -200);
        // A click beside the word does nothing.
        using var other = Text(TextSettings());
        other.Start();
        var before = other.Placed[0].Vy;
        other.Click(new SKPoint(-50, -50));
        Assert.Equal(before, other.Placed[0].Vy);
    }

    [Fact]
    public void Scrawl_leaves_stamps_at_the_walls_within_its_cap_and_none_when_dark()
    {
        var s = TextSettings(); s.BouncingTextSpeed = 10; s.ScrawlStampCap = 6; s.ScrawlStampSeconds = 60;
        using var lit = Text(s, scrawl: true, visible: new SKRect(0, 0, 378, 400));
        lit.Start();
        Run(lit, 9);
        Assert.InRange(lit.Stamps, 1, 6);
        using var dark = Text(s, scrawl: false, visible: new SKRect(0, 0, 378, 400));
        dark.Start();
        Run(dark, 9);
        Assert.Equal(0, dark.Stamps);
    }

    [Fact]
    public void Bouncing_text_is_found_by_its_id_and_keeps_to_itself()
    {
        using var scene = ById("bouncingtext");
        Assert.IsType<BouncingTextPreviewScene>(scene);
        KeepsToItself(nameof(BouncingTextPreviewScene));
    }

    // ---------------------------------------------------------------- Bubbles

    private static AppSettings BubbleSettings() => new()
    {
        BubblesFrequency = 60, BubbleSpeedBoost = 0, BubblesSize = 100, BubblesClickable = true,
        BubbleMotionStyle = BubbleMotionStyle.FloatUp,
    };

    private static BubblesPreviewScene Bubbles(AppSettings s, MotionLevel level = MotionLevel.Full, bool froth = false, int seed = 5, SKRect? visible = null, Func<string, bool>? owns = null)
        => Laid(new BubblesPreviewScene(() => s, () => level, () => false, owns ?? (_ => false), () => froth, new Random(seed)) { Particles = () => true }, visible);

    [Fact]
    public void Bubbles_wake_on_a_watched_setting_and_sleep_after_the_window()
    {
        var s = BubbleSettings();
        using var scene = Bubbles(s);
        WakesAndSleeps(scene, nameof(AppSettings.BubblesFrequency), nameof(AppSettings.FlashFrequency));
        using var off = Bubbles(s, MotionLevel.Off);
        OffNeverAnimates(off, nameof(AppSettings.BubblesSize));
        Assert.True(off.OnScreen > 0);   // the settled still has bubbles in it
    }

    [Fact]
    public void Bubbles_rise_in_the_visible_band_never_past_the_limit_and_per_min_sets_the_pace()
    {
        var s = BubbleSettings();
        var band = new SKRect(0, 400, 378, 960);
        using var scene = Bubbles(s, visible: band);
        scene.Start();
        for (int i = 0; i < 600; i++)
        {
            scene.Tick(1 / 30.0);
            Assert.True(scene.OnScreen <= BubblesPreviewScene.MaxBubbles);
            Assert.All(scene.Items, it => Assert.InRange(it.CenterYPx, band.Top - it.SizeDip, band.Bottom + it.SizeDip));
        }
        Assert.True(scene.OnScreen >= 4);

        // 1 a minute: far fewer in the same time.
        s.BubblesFrequency = 1;
        using var slow = Bubbles(s);
        slow.Start();
        Run(slow, 4);
        Assert.InRange(slow.OnScreen, 1, 2);

        // Speed boost: the same bubble climbs further in a second.
        var fast = BubbleSettings(); fast.BubbleSpeedBoost = 400; fast.BubblesFrequency = 1;
        var calm = BubbleSettings(); calm.BubblesFrequency = 1;
        using var plainRise = Bubbles(calm, seed: 9);
        using var fastRise = Bubbles(fast, seed: 9);
        plainRise.Start(); fastRise.Start();
        Run(plainRise, 0.6); Run(fastRise, 0.6);
        Assert.True(fastRise.Items.Single().CenterYPx < plainRise.Items.Single().CenterYPx - 50);
    }

    [Fact]
    public void Rain_falls_only_when_owned()
    {
        var s = BubbleSettings(); s.BubbleMotionStyle = BubbleMotionStyle.Rain; s.BubblesFrequency = 1;
        using var owned = Bubbles(s, owns: id => id == ConditioningControlPanel.Services.Prizes.PrizeGrants.BubbleRain);
        owned.Start();
        Run(owned, 0.2);
        double y0 = owned.Items.Single().CenterYPx;
        Run(owned, 0.5);
        Assert.True(owned.Items.Single().CenterYPx > y0 + 10, "an owned Rain bubble falls");
        using var unowned = Bubbles(s);
        unowned.Start();
        Run(unowned, 0.2);
        y0 = unowned.Items.Single().CenterYPx;
        Run(unowned, 0.5);
        Assert.True(unowned.Items.Single().CenterYPx < y0 - 10, "without the prize it floats up");
    }

    [Fact]
    public void A_bubble_pops_on_a_click_only_while_clickable_and_froth_merges_touching_bubbles()
    {
        var s = BubbleSettings(); s.BubblesFrequency = 1;
        using var scene = Bubbles(s);
        scene.Start();
        Run(scene, 0.8);
        var item = scene.Items.Single();
        s.BubblesClickable = false;
        scene.Click(new SKPoint((float)item.CenterXPx, (float)item.CenterYPx));
        Assert.Equal(1, scene.OnScreen);
        s.BubblesClickable = true;
        scene.Click(new SKPoint((float)item.CenterXPx, (float)item.CenterYPx));
        Assert.Equal(0, scene.OnScreen);

        // Froth lit: a busy field grows merged bubbles, never past the gold box's biggest size.
        var f = BubbleSettings(); f.BubblesSize = 150; f.FrothMaxSize = 2.5;
        using var froth = Bubbles(f, froth: true, visible: new SKRect(0, 0, 378, 300));
        froth.Start();
        Run(froth, 14);
        Assert.True(froth.Merged > 0);
        Assert.All(froth.Items, i => Assert.True(i.FrothScale <= 2.5f + 1e-3));
        using var plain = Bubbles(f, froth: false, visible: new SKRect(0, 0, 378, 300));
        plain.Start();
        Run(plain, 14);
        Assert.Equal(0, plain.Merged);
    }

    [Fact]
    public void Bubbles_are_found_by_their_id_and_keep_to_themselves()
    {
        using var scene = ById("bubbles");
        Assert.IsType<BubblesPreviewScene>(scene);
        KeepsToItself(nameof(BubblesPreviewScene));
        KeepsToItself(nameof(PreviewBubbleGlass));
    }

    // ---------------------------------------------------------------- Bubble Count

    private static BubbleCountPreviewScene Count(AppSettings s, MotionLevel level = MotionLevel.Full, int seed = 4)
        => Laid(new BubbleCountPreviewScene(() => s, () => level, () => false, new Random(seed)) { Particles = () => true });

    [Fact]
    public void Bubble_count_wakes_and_sleeps_and_off_never_animates()
    {
        using var scene = Count(new AppSettings());
        WakesAndSleeps(scene, nameof(AppSettings.BubbleCountDifficulty), nameof(AppSettings.FlashFrequency));
        using var off = Count(new AppSettings(), MotionLevel.Off);
        OffNeverAnimates(off, nameof(AppSettings.BubbleCountFrequency));
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(1, 5)]
    [InlineData(2, 8)]
    public void A_round_pops_the_difficultys_count_then_the_pad_types_it(int difficulty, int baseCount)
    {
        var s = new AppSettings { BubbleCountDifficulty = difficulty, BubbleCountFrequency = 10 };
        using var scene = Count(s);
        scene.Start();
        Run(scene, 0.3);
        Assert.Equal(BubbleCountPreviewScene.Phase.Bubbles, scene.Now);
        Assert.InRange(scene.Target, Math.Max(3, baseCount - 1), baseCount + 1);
        int guard = 0;
        while (scene.Now == BubbleCountPreviewScene.Phase.Bubbles && guard++ < 600) scene.Tick(1 / 30.0);
        Assert.Equal(BubbleCountPreviewScene.Phase.Card, scene.Now);
        Assert.Equal(scene.Target, scene.Popped);
        Run(scene, 1.0);
        Assert.True(scene.DigitsLit >= 1);
        Run(scene, 3);
        Assert.Equal(1, scene.Rounds);
    }

    [Fact]
    public void A_click_pops_a_bubble_of_the_round_early()
    {
        var s = new AppSettings { BubbleCountDifficulty = 2 };
        using var scene = Count(s);
        scene.Start();
        Run(scene, 0.5);
        var item = scene.Items.First();
        int popped = scene.Popped;
        scene.Click(new SKPoint((float)item.CenterXPx, (float)item.CenterYPx));
        Assert.Equal(popped + 1, scene.Popped);
        scene.Click(new SKPoint(-40, -40));
        Assert.Equal(popped + 1, scene.Popped);
    }

    [Fact]
    public void Bubble_count_is_found_by_its_id_and_keeps_to_itself()
    {
        using var scene = ById("bubblecount");
        Assert.IsType<BubbleCountPreviewScene>(scene);
        KeepsToItself(nameof(BubbleCountPreviewScene));
    }

    // ---------------------------------------------------------------- Flash

    private static AppSettings FlashSettings() => new()
    {
        FlashFrequency = 180, SimultaneousImages = 4, SimultaneousImagesRandom = false, HydraLimit = 8,
        FlashClickable = true, FlashStayUntilPopped = false, CorruptionMode = true, HydraLinkedTiming = true,
        ImageScale = 100, FlashOpacity = 100, FadeDuration = 30, FlashGlowEnabled = false, FlashAvoidCenter = false,
    };

    private static FlashPreviewScene Flash(AppSettings s, MotionLevel level = MotionLevel.Full, bool owns = false, int seed = 7, float height = 1100, SKRect? visible = null)
    {
        var scene = new FlashPreviewScene(() => s, () => level, () => false, _ => owns, new Random(seed));
        var screen = new SKRect(0, 0, 378, height - 22);
        scene.Layout(screen, visible ?? screen);
        return scene;
    }

    private static SKPoint Centre(PreviewFlashCards.FlashItem i) => new(i.X + i.W / 2, i.Y + i.H / 2);

    [Fact]
    public void Flash_wakes_and_sleeps_and_off_jumps_to_the_settled_still()
    {
        using var scene = Flash(FlashSettings());
        WakesAndSleeps(scene, nameof(AppSettings.FlashFrequency), nameof(AppSettings.SubliminalFrequency));

        double now = 0;
        var s = FlashSettings();
        using var off = Flash(s, MotionLevel.Off);
        var d = new PreviewDriver(off, () => now) { Pace = PreviewGate.Pace(MotionLevel.Off, false, true, true) };
        d.Open();
        Assert.False(d.WantsClock);
        Assert.Equal(0, d.Ticks);
        // The settle ran the still forward: the burst is in, every picture at its full opacity.
        Assert.True(off.OnScreen > 0);
        Assert.All(off.Items, i => Assert.Equal(s.FlashOpacity / 100.0, i.Opacity, 3));
        s.ImageScale = 150;
        d.SettingChanged(nameof(AppSettings.ImageScale));
        now += 3;
        Assert.False(d.WantsClock);
        Assert.Equal(0, d.Ticks);
    }

    [Fact]
    public void Max_on_screen_is_never_exceeded()
    {
        var s = FlashSettings();
        s.SimultaneousImages = 12; s.HydraLimit = 3; s.FlashStayUntilPopped = true;
        using var scene = Flash(s);
        scene.Start();
        for (int i = 0; i < 300; i++)
        {
            scene.Tick(1 / 30.0);
            Assert.True(scene.OnScreen <= 3, $"{scene.OnScreen} on screen at {scene.Clock:0.0}s");
            if (i % 20 == 0 && scene.Items.FirstOrDefault() is { } first) scene.Click(Centre(first));
        }
        s.HydraLimit = 2;
        scene.SettingChanged(nameof(AppSettings.HydraLimit));
        Run(scene, 1);
        Assert.True(scene.OnScreen <= 2);
    }

    [Fact]
    public void Hydra_adds_two_and_a_plain_click_only_pops()
    {
        var s = FlashSettings();
        s.SimultaneousImages = 1; s.FlashStayUntilPopped = true; s.FlashFrequency = 1;
        using var scene = Flash(s);
        scene.Start();
        Run(scene, 0.8);
        Assert.Equal(1, scene.OnScreen);
        scene.Click(Centre(scene.Items.Single()));
        Assert.Equal(2, scene.OnScreen);

        s.CorruptionMode = false;
        Run(scene, 0.5);   // the two new ones fade in before they take a click
        scene.Click(Centre(scene.Items.First()));
        Assert.Equal(1, scene.OnScreen);
    }

    [Fact]
    public void A_flash_click_with_click_off_does_nothing()
    {
        var s = FlashSettings();
        s.SimultaneousImages = 2; s.FlashClickable = false; s.FlashFrequency = 1;
        using var scene = Flash(s);
        scene.Start();
        Run(scene, 0.8);
        int before = scene.OnScreen;
        Assert.True(before > 0);
        foreach (var item in scene.Items.ToList()) scene.Click(Centre(item));
        Assert.Equal(before, scene.OnScreen);
    }

    [Fact]
    public void New_pictures_land_in_the_band_that_is_on_screen()
    {
        var s = FlashSettings();
        s.SimultaneousImages = 6; s.HydraLimit = 20; s.FlashStayUntilPopped = true;
        var band = new SKRect(0, 900, 378, 1300);
        using var scene = Flash(s, height: 1800, visible: band);
        scene.Start();
        Run(scene, 3);
        Assert.True(scene.OnScreen >= 6);
        Assert.All(scene.Items, i => Assert.InRange(i.Y + i.H / 2, band.Top, band.Bottom));

        // With the whole slice on screen they spread over all of it, top half and bottom half.
        using var all = Flash(s, height: 1800, seed: 3);
        all.Start();
        Run(all, 5);
        Assert.Contains(all.Items, i => i.Y + i.H / 2 < 889);
        Assert.Contains(all.Items, i => i.Y + i.H / 2 > 889);

        // A sliver under 160 DIP falls back to the top of the slice, as the mockup does.
        scene.Layout(new SKRect(0, 0, 378, 1778), new SKRect(0, 1700, 378, 1778));
        Assert.Equal(0, scene.SpawnBand.Top);
    }

    [Fact]
    public void Avoid_screen_center_keeps_the_middle_of_the_visible_band_free()
    {
        var s = FlashSettings();
        s.SimultaneousImages = 1; s.HydraLimit = 20; s.FlashStayUntilPopped = true;
        s.FlashAvoidCenter = true; s.FlashCenterExclusionPercent = 40; s.ImageScale = 50;
        var band = new SKRect(0, 400, 378, 1000);
        using var scene = Flash(s, height: 1800, visible: band);
        scene.Start();
        Run(scene, 14);
        Assert.True(scene.OnScreen >= 5);
        Assert.All(scene.Items, i => Assert.False(i.X + i.W / 2 > 160 && i.X + i.W / 2 < 218 && i.Y + i.H / 2 > 671 && i.Y + i.H / 2 < 729,
            $"a picture sits in the keep-out at {i.X + i.W / 2:0},{i.Y + i.H / 2:0}"));
    }

    [Fact]
    public void Owned_shatter_breaks_a_popped_picture_into_core_shards()
    {
        var s = FlashSettings();
        s.SimultaneousImages = 1; s.FlashStayUntilPopped = true; s.FlashFrequency = 1; s.CorruptionMode = false; s.FlashShatterEnabled = true;
        using var scene = Flash(s, owns: true);
        scene.Start();
        Run(scene, 0.8);
        var item = scene.Items.Single();
        scene.Click(Centre(item));
        Assert.Equal(0, scene.OnScreen);
        Assert.NotNull(item.Shatter);
        Assert.True(item.Shatter!.Shards.Length > 0);
        Run(scene, 3);   // the break runs out and the picture is gone
        Assert.True(item.Shatter.Done);
    }

    [Fact]
    public void Flash_is_found_by_its_id_and_keeps_to_itself()
    {
        using var scene = ById("flash");
        Assert.IsType<FlashPreviewScene>(scene);
        KeepsToItself(nameof(FlashPreviewScene));
        KeepsToItself(nameof(PreviewFlashCards));
    }

    // ---------------------------------------------------------------- renders

    [Fact]
    [Trait("Category", "Render")]
    public void Each_scene_renders_idle_and_mid_effect_and_dumps_when_asked() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        var dir = Environment.GetEnvironmentVariable("CCP_P9_PROOF");

        var ss = SubSettings(); ss.SubliminalDuration = 10; ss.SubliminalFrequency = 1;
        Shoot("subliminal", new SubliminalPreviewScene(() => ss, () => MotionLevel.Full, () => false, () => (WordStyle.Classic, WordMotion.Full), new Random(1)), 0.4, dir);

        var ts = TextSettings(); ts.BouncingTextSecondText = true; ts.BouncingTextOutline = true; ts.BouncingTextSize = 140;
        Shoot("bouncingtext", new BouncingTextPreviewScene(() => ts, () => MotionLevel.Full, () => false, () => true, new Random(6)), 7.0, dir);

        Assert.NotNull(PreviewBubbleGlass.GlassSprite());   // the shipped sprite, not the fallback disc
        var bs = BubbleSettings(); bs.BubblesSize = 120;
        var bubbles = new BubblesPreviewScene(() => bs, () => MotionLevel.Full, () => false, _ => false, () => true, new Random(8)) { Particles = () => true };
        Shoot("bubbles", bubbles, 0, dir, () =>
        {
            Run(bubbles, 6.2);
            // A pop mid-burst: the real ChaosFxLayer sparks over the field.
            var hit = bubbles.Items.OrderBy(i => Math.Abs(i.CenterYPx - 600)).First();
            bubbles.Click(new SKPoint((float)hit.CenterXPx, (float)hit.CenterYPx));
            Run(bubbles, 0.1);
        });

        var cs = new AppSettings { BubbleCountDifficulty = 1, BubbleCountStrictLock = true };
        var count = new BubbleCountPreviewScene(() => cs, () => MotionLevel.Full, () => false, new Random(4)) { Particles = () => true };
        Shoot("bubblecount", count, 0, dir, () =>
        {
            int g = 0;
            while (count.Now != BubbleCountPreviewScene.Phase.Card && g++ < 900) count.Tick(1 / 30.0);
            for (int i = 0; i < 18; i++) count.Tick(1 / 30.0);
        });
        // Mid-round: the bubbles rising and popping before the card.
        var rising = new BubbleCountPreviewScene(() => cs, () => MotionLevel.Full, () => false, new Random(4)) { Particles = () => true };
        Shoot("bubblecount-round", rising, 1.6, dir);
        // Bubble Count's own page is short (about 220 DIP): the card shrinks to the band.
        var shortCount = new BubbleCountPreviewScene(() => cs, () => MotionLevel.Full, () => false, new Random(4)) { Particles = () => true };
        Shoot("bubblecount-short", shortCount, 0, dir, () =>
        {
            int g = 0;
            while (shortCount.Now != BubbleCountPreviewScene.Phase.Card && g++ < 900) shortCount.Tick(1 / 30.0);
            for (int i = 0; i < 18; i++) shortCount.Tick(1 / 30.0);
        }, height: 208, minDiff: 800);

        var fs = FlashSettings();
        fs.FlashGlowEnabled = true; fs.FlashRoundedCorners = true; fs.FlashStayUntilPopped = true;
        fs.SimultaneousImages = 3; fs.HydraLimit = 9; fs.FlashExitStyle = FlashExitStyle.Pop;
        var flash = new FlashPreviewScene(() => fs, () => MotionLevel.Full, () => false, _ => true, new Random(11));
        Shoot("flash", flash, 0, dir, () =>
        {
            Run(flash, 3.4);
            Assert.True(flash.OnScreen >= 6);
            // A pop mid-burst: owned Shatter (on by default) breaks it into Core's shards while the rest glow on.
            flash.Click(Centre(flash.Items.First()));
            Run(flash, 0.12);
        });
    });

    private static void Shoot(string name, IPreviewScene scene, double seconds, string? dir, Action? advance = null, float height = 1078, int minDiff = 2000)
    {
        var screen = new SKRect(0, 0, Screen.Width, height);
        scene.Layout(screen, screen);
        var idle = Shot(scene, screen);
        scene.Start();
        if (advance != null) advance(); else Run(scene, seconds);
        var mid = Shot(scene, screen);
        if (dir is { Length: > 0 })
        {
            Directory.CreateDirectory(dir);
            Save(idle, Path.Combine(dir, name + "-idle.png"));
            Save(mid, Path.Combine(dir, name + "-mid.png"));
        }
        Assert.True(Differs(idle, mid) > minDiff, $"{name}: the scene drew almost nothing over the desktop");
        idle.Dispose(); mid.Dispose();
        scene.Dispose();
    }

    private const float ShotScale = 1.5f;

    private static SKBitmap Shot(IPreviewScene scene, SKRect screen)
    {
        var bmp = new SKBitmap((int)Math.Ceiling(screen.Width * ShotScale), (int)Math.Ceiling(screen.Height * ShotScale), SKColorType.Bgra8888, SKAlphaType.Premul);
        using var c = new SKCanvas(bmp);
        c.Scale(ShotScale);
        c.ClipRect(screen);
        PreviewDesktop.Paint(c, screen.Width, screen.Height);
        scene.Render(c, screen, screen);
        c.Flush();
        return bmp;
    }

    private static int Differs(SKBitmap a, SKBitmap b)
    {
        int n = 0;
        for (int y = 0; y < a.Height; y++)
            for (int x = 0; x < a.Width; x++)
            {
                SKColor p = a.GetPixel(x, y), q = b.GetPixel(x, y);
                if (Math.Abs(p.Red - q.Red) + Math.Abs(p.Green - q.Green) + Math.Abs(p.Blue - q.Blue) > 30) n++;
            }
        return n;
    }

    private static void Save(SKBitmap b, string path)
    {
        using var img = SKImage.FromBitmap(b);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        using var fs = File.Create(path);
        data.SaveTo(fs);
    }

    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont()
                .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }
}
