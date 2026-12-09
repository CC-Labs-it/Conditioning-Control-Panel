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
        foreach (var banned in new[] { "AudioService", "PlayOneShot", "NAudio", "LibVLC", "new Window", ".Show()", "Haptics", "Settings?.Save", "Settings.Save", "FlashOverlay.", "BubbleOverlay.", "SubliminalOverlay.", "BouncingTextOverlay.", "Directory.", "File." })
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
