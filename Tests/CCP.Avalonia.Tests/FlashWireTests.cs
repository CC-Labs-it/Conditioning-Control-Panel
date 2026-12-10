using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Flash;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>What a flash pays and plays beyond the pop (WPF FlashService SpawnFlashWindow /
/// OnFlashClicked / FlashLayer): XP, the achievement + quest tick, the lucky chime, the glow card,
/// the hydra multiply on a pop, and the TvOff whiten, Glitch slices and Pop sparks of a leave.</summary>
public sealed class FlashWireTests
{
    private sealed class SteppedClock : TimeProvider
    {
        public long Now = 1_000_000;
        public override long GetTimestamp() => Now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    private static readonly System.Reflection.PropertyInfo AchievementsProp = typeof(AvApp).GetProperty("Achievements",
        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!;

    /// <summary>Settings, clock, seams and App.Achievements restored after every test (P02).</summary>
    private static Task OnUi(Action<AppSettings, SteppedClock, List<(double Xp, string Source)>, AchievementEngine> body) =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<AvApp>().WithInterFont()
                    .With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                    .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register)
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var s = CoreSettings.Current;
            var saved = (s.FlashExitStyle, s.MotionLevel, s.HydraLinkedTiming, s.CorruptionMode, s.HydraLimit,
                s.FlashGlowEnabled, s.PerformanceMode, s.FlashClickable, s.FlashStayUntilPopped, Skills: s.UnlockedSkills.ToList());
            var (clockWas, present, multiply, chime, xpWas, achWas) = (FlashOverlay.Clock, FlashOverlay.Present,
                FlashOverlay.Multiply, FlashOverlay.LuckyChime, CoreProgression.AddXPProvider, AchievementsProp.GetValue(null));
            var dir = Directory.CreateTempSubdirectory("ccp-flash-wire-").FullName;
            var clock = new SteppedClock();
            var xp = new List<(double, string)>();
            try
            {
                FlashOverlay.Clock = clock;
                FlashOverlay.Present = (_, _, _) => true;
                CoreProgression.AddXPProvider = (a, src) => xp.Add((a, src));
                var engine = new AchievementEngine(new AchievementStore(Path.Combine(dir, "achievements.json")));
                AchievementsProp.SetValue(null, engine);
                (s.MotionLevel, s.PerformanceMode, s.FlashStayUntilPopped) = (MotionLevel.Full, false, false);
                s.UnlockedSkills.Clear();
                body(s, clock, xp, engine);
            }
            finally
            {
                FlashOverlay.CloseAll(final: false);
                (FlashOverlay.Clock, FlashOverlay.Present, FlashOverlay.Multiply, FlashOverlay.LuckyChime, CoreProgression.AddXPProvider) =
                    (clockWas, present, multiply, chime, xpWas);
                AchievementsProp.SetValue(null, achWas);
                (s.FlashExitStyle, s.MotionLevel, s.HydraLinkedTiming, s.CorruptionMode, s.HydraLimit,
                    s.FlashGlowEnabled, s.PerformanceMode, s.FlashClickable, s.FlashStayUntilPopped) =
                    (saved.FlashExitStyle, saved.MotionLevel, saved.HydraLinkedTiming, saved.CorruptionMode, saved.HydraLimit,
                        saved.FlashGlowEnabled, saved.PerformanceMode, saved.FlashClickable, saved.FlashStayUntilPopped);
                s.UnlockedSkills.Clear();
                s.UnlockedSkills.AddRange(saved.Skills);
                Directory.Delete(dir, recursive: true);
            }
            return Task.CompletedTask;
        });

    [Fact]
    public Task Display_change_skips_one_shot_before_starting_a_burst() => OnUi((_, _, _, _) =>
    {
        var available = FlashOverlay.OverlaysAvailable;
        var attempted = false;
        var host = new Window();
        try
        {
            FlashOverlay.OverlaysAvailable = () => { attempted = true; return true; };
            ConditioningControlPanel.Services.UI.DisplayChangeCoordinator.NotifyDisplayChange("test");
            Assert.True(ConditioningControlPanel.Services.UI.DisplayChangeCoordinator.SpawnsSuppressed);
            FlashOverlay.TriggerOnce(host);
            Assert.False(attempted);
            Assert.False(FlashOverlay.IsBusy);
            Assert.Empty(FlashOverlay.Active);
            Assert.Empty(FlashOverlay.Hosted);
        }
        finally
        {
            ConditioningControlPanel.Services.UI.DisplayChangeCoordinator.ResetForTests();
            FlashOverlay.OverlaysAvailable = available;
            host.Close();
        }
    });

    private static Bitmap Picture() => new(global::ConditioningControlPanel.Avalonia.Helpers.ShippedAsset.Open("features/flash.png"));

    /// <summary>One flash through the real show path (lucky roll, glow, Spawn, pay), clickable.</summary>
    private static FlashOverlayWindow ShowOne(int hydraGeneration = 0, bool ambient = false, TimeSpan? lifetime = null, string path = "a.png")
    {
        var screen = new Window().Screens.All[0];
        Assert.True(FlashOverlay.Show(Picture(), new PixelRect(100, 100, 400, 300), path, screen, 1, TimeSpan.Zero,
            lifetime ?? TimeSpan.FromSeconds(6), clickable: true, ambient, hydraGeneration));
        return FlashOverlay.Active[^1].Window;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public Task Hydra_loads_real_disk_images_and_stop_drops_queued_children(int stop) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            await OnUi((_, _, _, _) => { }); // initialize the real head and reset queued spawns
            var root = Directory.CreateTempSubdirectory("ccp-hydra-disk-").FullName;
            var assets = CorePaths.EffectiveAssetsProvider;
            var present = FlashOverlay.Present;
            var probe = new Window();
            var sc = probe.Screens.All[0];
            probe.Close();
            var parent = new FlashOverlayWindow(Picture()) { SpawnScreen = sc, Ambient = true,
                MotionStyle = FlashMotionStyle.Still };
            try
            {
                var images = Directory.CreateDirectory(Path.Combine(root, "images")).FullName;
                using (var picture = Picture()) picture.Save(Path.Combine(images, "child.png"));
                CorePaths.EffectiveAssetsProvider = () => root;
                FlashOverlay.Present = (_, _, _) => true;
                var pending = FlashOverlay.SpawnChildrenAsync(parent, 2, TimeSpan.FromSeconds(8), 1);
                if (stop == 1) FlashOverlay.CloseAll(final: false); // load still in flight
                await pending;
                if (stop == 2) FlashOverlay.CloseAll(final: false); // dispatcher spawns queued
                if (stop != 0)
                {
                    await Task.Delay(250);
                    Assert.Empty(FlashOverlay.Active);
                }
                else
                {
                    for (var i = 0; i < 100 && FlashOverlay.Active.Count < 2; i++) await Task.Delay(20);
                    Assert.Equal(2, FlashOverlay.Active.Count);
                    Assert.All(FlashOverlay.Active, a =>
                    {
                        Assert.Equal(1, a.Window.HydraGeneration);
                        Assert.Same(sc, a.Window.SpawnScreen);
                        Assert.True(a.Window.Ambient);
                        Assert.Equal(TimeSpan.FromSeconds(8), a.Window.Lifetime);
                    });
                }
            }
            finally
            {
                FlashOverlay.CloseAll(final: false);
                parent.Close();
                CorePaths.EffectiveAssetsProvider = assets;
                FlashOverlay.Present = present;
                Directory.Delete(root, true);
            }
        });

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    public Task Solid_mode_controls_presented_clickability_and_stay(bool unified, bool solid, bool expected) => OnUi((s, _, _, _) =>
    {
        var saved = (s.UnifiedOverlayHost, s.FlashSolidMode, s.FlashClickable, s.FlashStayUntilPopped);
        var present = FlashOverlay.Present;
        try
        {
            (s.UnifiedOverlayHost, s.FlashSolidMode, s.FlashClickable, s.FlashStayUntilPopped) = (unified, solid, true, true);
            bool? presented = null;
            FlashOverlay.Present = (_, _, clickable) => { presented = clickable; return true; };
            ShowOne(ambient: true);
            Assert.Equal(expected, presented);
            Assert.Equal(expected, FlashOverlay.Stays(s, ambient: true));
        }
        finally
        {
            FlashOverlay.Present = present;
            (s.UnifiedOverlayHost, s.FlashSolidMode, s.FlashClickable, s.FlashStayUntilPopped) = saved;
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_lowered_cap_skips_one_frame_but_platform_refusal_stops_the_burst(bool platformRefused) => OnUi((s, _, xp, _) =>
    {
        using var cache = new FlashLuminanceCacheIsolation();
        var warning = typeof(FlashOverlay).GetField("_warnedUnavailable", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var warned = (bool)warning.GetValue(null)!;
        FlashOverlay.CloseAll(final: false);
        s.HydraLimit = 20;
        var prior = ShowOne();
        var screen = prior.SpawnScreen!;
        var rect = new PixelRect(100, 100, 400, 300);
        var flashes = new List<(Bitmap, PixelRect, string, Screen)> {
            (Picture(), rect, "b.png", screen), (Picture(), rect, "c.png", screen) };
        var ticks = new List<Action>();
        var schedule = FlashOverlay.After;
        try
        {
            FlashOverlay.After = (tick, _) => ticks.Add(tick);
            var completed = 0;
            FlashOverlay.Schedule(flashes, 0, 100, FlashOverlay.Generation, 1d, TimeSpan.Zero, TimeSpan.FromSeconds(6),
                true, false, 0, () => completed++);
            Assert.Equal(2, ticks.Count);
            s.HydraLimit = 1;
            if (platformRefused)
            {
                prior.Close();
                FlashOverlay.Present = (_, _, _) => false;
            }
            ticks[0]();
            if (!platformRefused) { Assert.Single(FlashOverlay.Active); prior.Close(); }
            FlashOverlay.Present = (_, _, _) => true;
            ticks[1]();
            Assert.Equal(platformRefused ? 0 : 1, FlashOverlay.Active.Count);
            Assert.Equal(platformRefused ? 1 : 2, xp.Count);
            Assert.Equal(1, completed);
        }
        finally { FlashOverlay.After = schedule; warning.SetValue(null, warned); }
    });

    [Fact]
    public Task A_shown_flash_pays_4_xp_and_ticks_the_flash_achievement_counter() => OnUi((s, _, xp, engine) =>
    {
        ShowOne();
        Assert.Equal(new[] { (4.0, "Flash") }, xp);   // no flash voice in this burst: WPF's no-sound 4
        Assert.Equal(1, engine.Progress.TotalFlashImages);
    });

    // WPF FlashService.cs:2045-2059 and FlashLayer.cs:484.
    [Fact]
    public Task Scrolller_credit_follows_the_real_show_path_and_leaves_before_exit_fragments() => OnUi((_, _, _, _) =>
    {
        var flash = ShowOne(path: "ccp_temp_remote_picture.jpg");
        var mark = Assert.IsType<ConditioningControlPanel.Avalonia.Controls.ScrolllerCreditBadge>(flash.CreditMark);
        Assert.Equal("via Scrolller", Assert.IsType<TextBlock>(mark.Child).Text);
        Assert.Equal("via Scrolller", global::Avalonia.Automation.AutomationProperties.GetName(mark));
        Assert.True(mark.Shown);
        Assert.True(mark.IsVisible);
        Assert.Equal(0.75, mark.Opacity);
        Assert.False(mark.IsHitTestVisible);
        Assert.False(mark.Focusable);
        Assert.Equal(11, Assert.IsType<TextBlock>(mark.Child).FontSize);
        Assert.Equal(global::Avalonia.Layout.HorizontalAlignment.Right, mark.HorizontalAlignment);
        Assert.Equal(global::Avalonia.Layout.VerticalAlignment.Bottom, mark.VerticalAlignment);
        Assert.Equal(new Thickness(0, 0, 6, 4), mark.Margin);
        var root = Assert.IsType<Panel>(flash.Content);
        var card = Assert.IsType<Panel>(Assert.Single(root.Children));
        Assert.Contains(mark, card.Children);
        Assert.Null(ShowOne(path: "local.jpg").CreditMark);
        Assert.Null(ShowOne(path: "ccp_pack_picture.jpg").CreditMark);
        Assert.NotNull(ShowOne(path: "https://images.scrolller.com/picture.jpg").CreditMark);
        flash.BeginExit(FlashExit.Begin(FlashExitStyle.Glitch, MotionLevel.Full, 1));
        Assert.False(mark.IsVisible);
    });

    [Fact]
    public Task An_independent_hydra_grandchild_pays_1_xp_and_is_not_counted() => OnUi((s, _, xp, engine) =>
    {
        s.HydraLinkedTiming = false;
        ShowOne(hydraGeneration: 2);
        Assert.Equal(new[] { (1.0, "Flash") }, xp);
        Assert.Equal(0, engine.Progress.TotalFlashImages);
    });

    [Fact]
    public Task A_lucky_flash_chimes_and_pays_ten_times() => OnUi((s, _, xp, _) =>
    {
        var chimes = 0;
        FlashOverlay.LuckyChime = _ => chimes++;
        var quiet = s.PerkEffects;
        try
        {
            s.PerkEffects = ConditioningControlPanel.Models.PerkEffectsMode.Full;
            FlashOverlay.Paid("a.png", s, 0, FlashFxRules.LuckyMultiplier);
            Assert.Equal(1, chimes);
            Assert.Equal(new[] { (40.0, "Flash") }, xp);

            s.PerkEffects = ConditioningControlPanel.Models.PerkEffectsMode.NoCards;   // WPF PlayLuckyFlashSound returns early; the XP still pays
            FlashOverlay.Paid("a.png", s, 0, FlashFxRules.LuckyMultiplier);
            Assert.Equal(1, chimes);
            Assert.Equal(2, xp.Count);
        }
        finally { s.PerkEffects = quiet; }
    });

    [Fact]
    public void A_hydra_child_takes_its_parents_motion_not_the_setting()
    {
        var seam = PrizeOwnership.IsGranted;
        try
        {
            PrizeOwnership.IsGranted = _ => true;
            var (rect, screen) = (new PixelRect(100, 100, 400, 300), new PixelRect(0, 0, 1920, 1080));
            var s = new AppSettings { FlashMotionStyle = FlashMotionStyle.DriftBounce, FlashDriftSpeed = 1, MotionLevel = MotionLevel.Full };
            Assert.Null(FlashOverlay.BuildMotion(rect, screen, s, new Random(3), inherit: FlashMotionStyle.Still));
            s.FlashMotionStyle = FlashMotionStyle.Still;
            Assert.Equal(FlashMotionStyle.DriftBounce, FlashOverlay.BuildMotion(rect, screen, s, new Random(3), inherit: FlashMotionStyle.DriftBounce)!.Style);
        }
        finally { PrizeOwnership.IsGranted = seam; }
    }

    [Fact]
    public Task Sparkle_boost_wraps_the_flash_in_a_pink_glow_card_and_grows_the_window_round_it() => OnUi((s, _, _, _) =>
    {
        PixelRect presented = default;
        FlashOverlay.Present = (_, r, _) => { presented = r; return true; };
        s.FlashGlowEnabled = true;
        s.UnlockedSkills.Add("sparkle_boost_1");
        var w = ShowOne();
        Assert.Equal(1, w.GlowShadow.Count);
        var glow = w.GlowShadow[0];
        Assert.Equal(24, glow.Blur);   // tier 1: hot pink 25 @ 0.5, capped at 24 (WPF MaxGlowBlurRadius)
        Assert.Equal(Color.FromArgb(127, 0xFF, 0x69, 0xB4), glow.Color);
        Assert.True(w.GlowPadPx > 0);
        Assert.Equal(new PixelRect(100 - w.GlowPadPx, 100 - w.GlowPadPx, 400 + 2 * w.GlowPadPx, 300 + 2 * w.GlowPadPx), presented);

        s.FlashGlowEnabled = false;   // the global glow toggle
        Assert.Equal(0, ShowOne().GlowShadow.Count);
    });

    [Fact]
    public Task A_pop_in_corruption_mode_spawns_two_hydra_children_with_the_parents_remaining_time() => OnUi((s, clock, _, _) =>
    {
        var spawned = new List<(int Count, TimeSpan Life, int Gen)>();
        FlashOverlay.Multiply = (_, n, life, gen) => spawned.Add((n, life, gen));
        (s.FlashExitStyle, s.CorruptionMode, s.HydraLimit, s.HydraLinkedTiming) = (FlashExitStyle.None, true, 10, true);
        var w = ShowOne(lifetime: TimeSpan.FromSeconds(6));
        clock.Now += 2 * TimeSpan.TicksPerSecond;
        w.MouseDown(new Point(50, 50), MouseButton.Left);
        Assert.Equal(new[] { (2, TimeSpan.FromSeconds(4), 1) }, spawned);

        s.CorruptionMode = false;
        ShowOne().MouseDown(new Point(50, 50), MouseButton.Left);
        Assert.Single(spawned);
    });

    [Fact]
    public Task No_glow_keeps_a_black_backing_even_behind_transparent_image_pixels() => OnUi((s, _, _, _) =>
    {
        s.FlashGlowEnabled = false;
        var w = ShowOne();
        Assert.Contains(w.GetVisualDescendants().OfType<Border>(), b =>
            b.Background is ISolidColorBrush brush && brush.Color == Colors.Black);
    });

    [Fact]
    public Task Glitch_draws_opposed_tinted_ghosts_beneath_its_seven_slices() => OnUi((s, clock, _, _) =>
    {
        s.FlashExitStyle = FlashExitStyle.Glitch;
        var w = ShowOne();
        w.Width = 400; w.Height = 300;
        w.CaptureRenderedFrame();
        w.UpdateLayout();
        w.MouseDown(new Point(50, 50), MouseButton.Left);
        w.CaptureRenderedFrame();
        w.UpdateLayout();
        clock.Now += TimeSpan.TicksPerSecond / 10;
        w.ExitFrame();
        var images = w.GetVisualDescendants().OfType<Image>().ToArray();
        var red = Assert.Single(images, i => i.Name == "FlashGlitchRed");
        var cyan = Assert.Single(images, i => i.Name == "FlashGlitchCyan");
        var split = FlashExit.Sample(w.Exit!).Glitch * 0.04 * red.Bounds.Width;
        Assert.True(split > 0.5);
        Assert.Equal(-split, ((TranslateTransform)red.RenderTransform!).X, 6);
        Assert.Equal(split, ((TranslateTransform)cyan.RenderTransform!).X, 6);
        Assert.InRange(red.Opacity, 0.001, 0.5);
        Assert.NotSame(red.Source, cyan.Source);
        Assert.Equal(7, w.Slices!.Children.Count);
        var redFrame = (Bitmap)red.Source!;
        using var encoded = new MemoryStream();
        redFrame.Save(encoded);
        using var pixels = SkiaSharp.SKBitmap.Decode(encoded.ToArray());
        var pixel = pixels.GetPixel(pixels.Width / 2, pixels.Height / 2);
        Assert.True(pixel.Red > pixel.Green); // modulation, not two untinted copies
    });

    [Fact]
    public Task Tv_off_whitens_glitch_slices_and_pop_sprays_sparks() => OnUi((s, clock, _, _) =>
    {
        FlashOverlayWindow Leave(FlashExitStyle style)
        {
            s.FlashExitStyle = style;
            var w = ShowOne();
            w.UpdateLayout();
            w.MouseDown(new Point(50, 50), MouseButton.Left);
            w.UpdateLayout();
            clock.Now += TimeSpan.TicksPerSecond / 10;
            w.ExitFrame();
            return w;
        }

        var tv = Leave(FlashExitStyle.TvOff);
        Assert.True(tv.WhitenOpacity > 0);
        Assert.Equal(FlashExit.Sample(tv.Exit!).Whiten, tv.WhitenOpacity, 6);

        var glitch = Leave(FlashExitStyle.Glitch);
        Assert.Equal(7, glitch.Slices!.Children.Count);
        Assert.Contains(glitch.Slices.Children, c => ((TranslateTransform)c.RenderTransform!).X != 0);

        var pop = Leave(FlashExitStyle.Pop);
        Assert.Equal(FlashExit.SparkCount(pop.Exit!), pop.Sparks!.Children.Count);
        Assert.Contains(pop.Sparks.Children, c => c.IsVisible && Canvas.GetLeft(c) > 0);
    });

    // WPF FlashLayer.cs:826-842 draws each spark at its own alpha outside the flash's faded draw. A classic window can
    // only fade as a whole, so a spark is drawn at its alpha over the window's and reads at its own alpha on the desktop.
    [Fact]
    public Task A_classic_pops_sparks_read_at_their_own_alpha_through_the_window_fade() => OnUi((s, clock, _, _) =>
    {
        s.FlashExitStyle = FlashExitStyle.Pop;
        var w = ShowOne();
        Assert.False(w.OnCompositor);
        w.UpdateLayout();
        w.MouseDown(new Point(50, 50), MouseButton.Left);
        w.UpdateLayout();
        var exit = w.Exit!;
        while (FlashExit.Sample(exit).Alpha >= 0.7 && !exit.Done) { clock.Now += TimeSpan.TicksPerSecond / 60; w.ExitFrame(); }
        Assert.False(exit.Done);
        var window = w.DisplayedAlpha;
        Assert.InRange(window, 0.01, 0.69);
        var drawn = 0;
        for (var i = 0; i < w.Sparks!.Children.Count; i++)
        {
            var dot = w.Sparks.Children[i];
            if (!dot.IsVisible) continue;
            drawn++;
            Assert.Equal(FlashExit.Spark(exit, i).Alpha, dot.Opacity * window, 6);   // the pop's fade outruns its sparks
        }
        Assert.True(drawn > 0);
        Assert.Equal(0.4, FlashOverlayWindow.SparkOpacity(0.2, staged: false, windowAlpha: 0.5), 9);
        Assert.Equal(1, FlashOverlayWindow.SparkOpacity(0.9, staged: false, windowAlpha: 0.5));   // capped at the window's own
        Assert.Equal(0.9, FlashOverlayWindow.SparkOpacity(0.9, staged: true, windowAlpha: 0.5), 9);
        Assert.Equal(0, FlashOverlayWindow.SparkOpacity(0.3, staged: false, windowAlpha: 0));
    });
}
