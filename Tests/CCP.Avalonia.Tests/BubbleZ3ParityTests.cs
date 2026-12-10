using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Platform;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit d4 part A (lane z3): the ambient cap latched as WPF latches it, the pause clearing in the caller's
/// own call, a frozen Chaos field holding its hazards, and a run's bubbles on the primary screen.</summary>
public sealed class BubbleZ3ParityTests
{
    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static Screen MakeScreen(int x, bool primary)
    {
        var screen = (Screen)Activator.CreateInstance(typeof(PlatformScreen),
            new object[] { new PlatformHandle(new IntPtr(x + 1), "headless-test") })!;
        var bounds = new PixelRect(x, 0, 1920, 1080);
        typeof(Screen).GetProperty(nameof(Screen.Scaling))!.SetValue(screen, 1.0);
        typeof(Screen).GetProperty(nameof(Screen.Bounds))!.SetValue(screen, bounds);
        typeof(Screen).GetProperty(nameof(Screen.WorkingArea))!.SetValue(screen, bounds);
        typeof(Screen).GetProperty(nameof(Screen.IsPrimary))!.SetValue(screen, primary);
        return screen;
    }

    // A1. WPF MaxAmbientBubbles (BubbleService.cs:36) reads _ambientHost, latched by Start (:226) when Solid mode OR the
    // unified renderer is on (:864-870) and dropped by Stop (:853). SpawnOnce never latches it.
    [Fact]
    public void The_ambient_cap_is_latched_by_the_game_start_from_solid_mode_or_the_unified_renderer() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        var host = new Window();
        var s = CoreSettings.Current;
        var old = (BubbleOverlay.SkipPlatformChecksForTests, s.BubbleSharedHost, s.UnifiedOverlayHost);
        try
        {
            BubbleOverlay.SkipPlatformChecksForTests = true;
            host.Show();

            // Solid mode off, the unified renderer on (WPF's default renderer): the game fills to 40, not 3.
            s.BubbleSharedHost = false; s.UnifiedOverlayHost = true;
            BubbleOverlay.Start(host);
            Assert.True(BubbleOverlay.Field.HostLatched);
            Assert.Equal(40, BubbleOverlay.Field.Cap());
            // Read once at Start: flipping both off mid-game keeps the latch, as WPF's _ambientHost does.
            s.UnifiedOverlayHost = false;
            Assert.Equal(40, BubbleOverlay.Field.Cap());
            BubbleOverlay.Stop();
            Assert.False(BubbleOverlay.Field.HostLatched);
            Assert.Equal(3, BubbleOverlay.Field.Cap());

            // Both off: WPF's per-window path, 3.
            BubbleOverlay.Start(host);
            Assert.Equal(3, BubbleOverlay.Field.Cap());
            BubbleOverlay.Stop();

            // A keyword bubble while the game is stopped caps at 3 even with Solid mode on.
            s.BubbleSharedHost = true; s.UnifiedOverlayHost = true;
            for (var i = 0; i < 6; i++) BubbleOverlay.SpawnOnce(host);
            Assert.False(BubbleOverlay.IsRunning);
            Assert.Equal(3, BubbleOverlay.Field.Bubbles.Count);
            // The game starting over the one-shot windows latches the host before its first spawn.
            BubbleOverlay.Start(host);
            Assert.True(BubbleOverlay.IsRunning);
            Assert.Equal(40, BubbleOverlay.Field.Cap());
            Assert.Equal(4, BubbleOverlay.Field.Bubbles.Count);
        }
        finally
        {
            BubbleOverlay.Stop();
            (BubbleOverlay.SkipPlatformChecksForTests, s.BubbleSharedHost, s.UnifiedOverlayHost) = old;
            host.Close();
        }
    });

    /// <summary>A still of the default WPF setup (Solid mode off, the unified renderer on): the field fills past 3.</summary>
    [Fact]
    public void A_full_field_with_solid_mode_off_draws_past_three() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        var host = new Window();
        var s = CoreSettings.Current;
        var old = (ScreenList.QueryOverride, BubbleOverlay.SkipPlatformChecksForTests, s.BubbleSharedHost, s.UnifiedOverlayHost, s.DualMonitorEnabled);
        BubbleOverlayWindow? w = null;
        try
        {
            var screens = new[] { MakeScreen(0, true) };
            ScreenList.QueryOverride = _ => screens;
            BubbleOverlay.SkipPlatformChecksForTests = true;
            s.BubbleSharedHost = false; s.UnifiedOverlayHost = true; s.DualMonitorEnabled = false;
            BubbleOverlay.Image ??= global::ConditioningControlPanel.Avalonia.Helpers.ModArt.TryLoad("bubble.png");
            host.Show(); BubbleOverlay.Start(host);
            for (int i = 0; i < 60; i++)
            {
                BubbleOverlay.Spawn();
                for (int k = 0; k < 6; k++) BubbleOverlay.Field.Step();
            }
            Assert.InRange(BubbleOverlay.Field.Bubbles.Count, 4, 40);
            w = new BubbleOverlayWindow(0, new PixelRect(0, 0, 1920, 1080), 1);
            var layer = (Control)w.Content!;
            layer.Measure(new Size(1920, 1080));
            layer.Arrange(new Rect(0, 0, 1920, 1080));
            using var image = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(1920, 1080));
            image.Render(layer);
            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
            {
                Directory.CreateDirectory(evidence);
                image.Save(Path.Combine(evidence, "ambient-field-solid-off-unified-on.png"));
            }
        }
        finally
        {
            w?.Close();
            BubbleOverlay.Stop();
            (ScreenList.QueryOverride, BubbleOverlay.SkipPlatformChecksForTests, s.BubbleSharedHost, s.UnifiedOverlayHost, s.DualMonitorEnabled) = old;
            host.Close();
        }
    });

    // A3. WPF PauseAndClear (BubbleService.cs:929-938) clears in the caller's own call on the UI thread.
    [Fact]
    public void The_pause_seam_clears_the_field_inside_the_callers_call_on_the_ui_thread() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        var host = new Window();
        var oldChecks = BubbleOverlay.SkipPlatformChecksForTests;
        try
        {
            BubbleOverlay.SkipPlatformChecksForTests = true;
            host.Show(); BubbleOverlay.Start(host);
            BubbleOverlay.Field.Bubbles.Add(new AmbientBubble { Size = 100, X = 300, Y = 300 });
            BubbleOverlay.OnUi(BubbleOverlay.PauseAndClear);
            Assert.Empty(BubbleOverlay.Field.Bubbles);   // no dispatcher turn in between
            BubbleOverlay.OnUi(BubbleOverlay.Resume);
            Assert.True(BubbleOverlay.IsRunning);
        }
        finally
        {
            BubbleOverlay.Stop();
            BubbleOverlay.SkipPlatformChecksForTests = oldChecks;
            host.Close();
        }
    });

    [Fact]
    public void App_seeds_the_pause_and_resume_through_the_inline_seam()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "CCP.Avalonia", "App.axaml.cs"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        var src = File.ReadAllText(Path.Combine(dir!, "CCP.Avalonia", "App.axaml.cs"));
        Assert.Contains("CoreBubbles.PauseAction = () => Views.Overlays.BubbleOverlay.OnUi(Views.Overlays.BubbleOverlay.PauseAndClear);", src);
        Assert.Contains("CoreBubbles.ResumeAction = () => Views.Overlays.BubbleOverlay.OnUi(Views.Overlays.BubbleOverlay.Resume);", src);
    }

    // WPF TickFieldHazards (BubbleService.cs:1754): `if (!_chaosActive || _chaosFrozen) return;` - the freeze pickup
    // holds the Size Queen ring and the player's ripple as it holds the bubbles.
    [Fact]
    public void A_frozen_field_holds_the_size_queen_ring_and_the_players_ripple() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        var stateField = typeof(ChaosRunHost).GetField("_state", BindingFlags.NonPublic | BindingFlags.Static)!;
        var savedState = stateField.GetValue(null);
        var now = ChaosFieldFxOverlay.NowMs;
        var settings = CoreSettings.Current;
        var enabled = settings.ChaosSkiaFxEnabled;
        try
        {
            stateField.SetValue(null, new ChaosRunState(new ChaosRunConfig()) { RippleEnabled = true });
            settings.ChaosSkiaFxEnabled = false;
            ChaosFieldFxOverlay.SkipPlatformChecksForTests = true;
            ChaosFieldFxOverlay.NowMs = () => 0;
            BubbleOverlay.BeginChaos(new Border(), _ => { });
            AmbientBubble Add(double x)
            {
                var b = new AmbientBubble { X = x - 10, Y = -10, Size = 20, Spec = new EffectBubbleSpec() };
                BubbleOverlay.Field.Bubbles.Add(b);
                return b;
            }
            var source = new AmbientBubble { X = -10, Y = -10, Size = 20, Spec = new EffectBubbleSpec() };
            var near = Add(24);
            BubbleOverlay.TriggerChaosRipple(source);
            BubbleOverlay.Field.FreezeChaos = true;
            for (int i = 0; i < 20; i++) BubbleOverlay.TickChaosRipples();
            Assert.False(near.Popping);
            BubbleOverlay.Field.FreezeChaos = false;
            BubbleOverlay.TickChaosRipples();
            Assert.True(near.Popping);

            var wave = Add(20);   // 400 * 32 / 400 = 32 px after one unfrozen step
            BubbleOverlay.TriggerPlayerRipple(new Point(0, 0), 400, 400);
            BubbleOverlay.Field.FreezeChaos = true;
            for (int i = 0; i < 20; i++) BubbleOverlay.StepPlayerRipples();
            Assert.False(wave.Popping);
            BubbleOverlay.Field.FreezeChaos = false;
            BubbleOverlay.StepPlayerRipples();
            Assert.True(wave.Popping);
        }
        finally
        {
            BubbleOverlay.Field.FreezeChaos = false;
            BubbleOverlay.EndChaos();
            BubbleOverlay.Field.Bubbles.Clear();
            ChaosFieldFxOverlay.CloseActive();
            ChaosFieldFxOverlay.SkipPlatformChecksForTests = false;
            ChaosFieldFxOverlay.NowMs = now;
            settings.ChaosSkiaFxEnabled = enabled;
            stateField.SetValue(null, savedState);
        }
    });

    // WPF PickScreenFor (BubbleService.cs:1639-1644): a run plays on the primary screen even with dual-monitor flashes on.
    [Fact]
    public void A_runs_bubbles_land_on_the_primary_screen_even_with_two_screens_open() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        var host = new Window();
        var s = CoreSettings.Current;
        var old = (ScreenList.QueryOverride, BubbleOverlay.SkipPlatformChecksForTests, s.DualMonitorEnabled, s.UnifiedOverlayHost);
        try
        {
            var screens = new[] { MakeScreen(0, false), MakeScreen(1920, true) };
            ScreenList.QueryOverride = _ => screens;
            BubbleOverlay.SkipPlatformChecksForTests = true;
            s.UnifiedOverlayHost = false;
            s.DualMonitorEnabled = true;
            host.Show(); BubbleOverlay.Start(host);
            Assert.Equal(2, BubbleOverlay.OpenWindows.Count);
            int primary = BubbleOverlay.PrimaryTarget();
            for (int seed = 0; seed < 12; seed++)
            {
                var b = BubbleOverlay.SpawnChaos(new EffectBubbleSpec { SizePx = 150 }, new Random(seed));
                Assert.Equal(primary, b.Screen);
                Assert.InRange(b.X, 1920 - 400, 3840);
            }
            // A pinned spawn still lands on the screen holding its point.
            var pinned = BubbleOverlay.SpawnChaos(new EffectBubbleSpec { SizePx = 150, SpawnAtPxX = 200, SpawnAtPxY = 300 }, new Random(1));
            Assert.NotEqual(primary, pinned.Screen);
        }
        finally
        {
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.Stop();
            (ScreenList.QueryOverride, BubbleOverlay.SkipPlatformChecksForTests, s.DualMonitorEnabled, s.UnifiedOverlayHost) = old;
            host.Close();
        }
    });
}
