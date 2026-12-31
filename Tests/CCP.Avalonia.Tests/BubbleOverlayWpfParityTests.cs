using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.BubbleCore;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Audit c8 items 3, 4, 8, 9, 10, 12, 14, 15, 16 and audit c11 item 1: the ambient bubble overlay and the
/// Bubble Count windows against WPF BubbleService, BubbleLayer and BubbleCount*Window.</summary>
public sealed class BubbleOverlayWpfParityTests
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

    private static AmbientBubble Trigger(string id)
    {
        var spec = AmbientBubblePayloads.Build(id)!;
        var b = AmbientBubble.SpawnChaos(new Random(1), 0, 0, 0, 1920, 1080, 1, spec, ChaosMotion.RoamBounce);
        b.AmbientTrigger = true;
        return b;
    }

    [Fact]
    public void An_unpopped_trigger_bubble_floats_faded_and_its_pop_flashes_its_word() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        var host = new Window();
        var shown = new List<(string Text, Color Color)>();
        var old = (ChaosRunHost.PopText, BubbleOverlay.SkipPlatformChecksForTests, CoreAudio.PlayOneShotProvider);
        var (oldShow, oldOneShot) = (CoreSubliminal.ShowProvider, SubliminalWhisperShow.OneShot);
        try
        {
            ChaosRunHost.PopText = (_, _, text, color) => shown.Add((text, color));
            CoreAudio.PlayOneShotProvider = (_, _, _, _, _) => { };
            BubbleOverlay.SkipPlatformChecksForTests = true;
            host.Show(); BubbleOverlay.Start(host);
            BubbleOverlay.Field.Bubbles.Clear();

            // WPF Dissolve (BubbleService.cs:5042-5050): "FADED" in #B8B8D0, through the chaos pop text.
            var b = Trigger("glitch");
            b.Y = 300;
            BubbleOverlay.Field.Bubbles.Add(b);
            for (int i = 0; i < 400 && !b.Popping; i++) BubbleOverlay.Field.Step();
            Assert.True(b.Dissolving);
            Assert.Equal(("FADED", Color.FromRgb(0xB8, 0xB8, 0xD0)), shown.Single());

            // WPF Bubble.Pop :4890: a trigger bubble's pop flashes ChaosBubbleVariants.PopWordFor in its tint.
            shown.Clear();
            CoreSubliminal.ShowProvider = _ => { };
            SubliminalWhisperShow.OneShot = _ => { };
            var popped = new AmbientBubble
            {
                Size = 120, X = 300, Y = 300, AmbientTrigger = true,
                Spec = new EffectBubbleSpec { VariantId = "subliminal", Tint = 0xFF66CCAAu, TreatLifeMs = 7000, Payload = new SubliminalPayload { Ambient = true } },
            };
            BubbleOverlay.Field.Bubbles.Add(popped);
            BubbleOverlay.Pop(popped);
            Assert.Equal(("WHISPER", Color.FromUInt32(0xFF66CCAAu)), shown.Single());
        }
        finally
        {
            BubbleOverlay.Stop();
            (ChaosRunHost.PopText, BubbleOverlay.SkipPlatformChecksForTests, CoreAudio.PlayOneShotProvider) = old;
            (CoreSubliminal.ShowProvider, SubliminalWhisperShow.OneShot) = (oldShow, oldOneShot);
            host.Close();
        }
    });

    [Fact]
    public void Pause_and_resume_only_stop_and_restart_the_spawn_timer() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        var host = new Window();
        var oldChecks = BubbleOverlay.SkipPlatformChecksForTests;
        var timerField = typeof(BubbleOverlay).GetField("_spawnTimer", BindingFlags.Static | BindingFlags.NonPublic)!;
        try
        {
            BubbleOverlay.SkipPlatformChecksForTests = true;
            host.Show(); BubbleOverlay.Start(host, frequency: 7);
            var timer = (DispatcherTimer)timerField.GetValue(null)!;
            var interval = timer.Interval;
            BubbleOverlay.Field.Bubbles.Add(new AmbientBubble { Size = 100, X = 300, Y = 300 });
            var windows = BubbleOverlay.OpenWindows.Count;

            // WPF PauseAndClear (BubbleService.cs:929-938): the timer stops and the field is wiped; the service runs on.
            BubbleOverlay.PauseAndClear();
            Assert.True(BubbleOverlay.IsRunning);
            Assert.Empty(BubbleOverlay.Field.Bubbles);
            Assert.False(timer.IsEnabled);
            Assert.Equal(windows, BubbleOverlay.OpenWindows.Count);

            // WPF Resume (:943-951): the same timer restarts with its interval (an AI frequency survives), no spawn now.
            BubbleOverlay.Resume();
            Assert.Same(timer, timerField.GetValue(null));
            Assert.True(timer.IsEnabled);
            Assert.Equal(interval, timer.Interval);
            Assert.Empty(BubbleOverlay.Field.Bubbles);

            // Resume without a pause, or after a Stop, does nothing.
            BubbleOverlay.Stop();
            BubbleOverlay.Resume();
            Assert.False(BubbleOverlay.IsRunning);
        }
        finally
        {
            BubbleOverlay.Stop();
            BubbleOverlay.SkipPlatformChecksForTests = oldChecks;
            host.Close();
        }
    });

    [Fact]
    public void Each_spawn_resolves_the_target_screens_again() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        var host = new Window();
        var s = CoreSettings.Current;
        var old = (ScreenList.QueryOverride, BubbleOverlay.SkipPlatformChecksForTests, s.DualMonitorEnabled, s.UnifiedOverlayHost);
        try
        {
            var screens = new[] { MakeScreen(0, true), MakeScreen(1920, false) };
            ScreenList.QueryOverride = _ => screens;
            BubbleOverlay.SkipPlatformChecksForTests = true;
            s.UnifiedOverlayHost = false;
            s.DualMonitorEnabled = false;
            host.Show(); BubbleOverlay.Start(host);
            Assert.Single(BubbleOverlay.OpenWindows);
            Assert.Equal(new[] { 0 }, BubbleOverlay.SpawnTargets(s));

            // WPF SpawnBubble (BubbleService.cs:1001-1004) calls App.ResolveScreens on every spawn: switching the second
            // monitor on reaches the next bubble without a restart.
            s.DualMonitorEnabled = true;
            Assert.Equal(new[] { 0, 1 }, BubbleOverlay.SpawnTargets(s));
            Assert.Equal(2, BubbleOverlay.OpenWindows.Count);
            s.DualMonitorEnabled = false;
            Assert.Equal(new[] { 0 }, BubbleOverlay.SpawnTargets(s));

            // An empty enumeration (mid display change) keeps the open targets.
            ScreenList.QueryOverride = _ => Array.Empty<Screen>();
            Assert.Equal(new[] { 0, 1 }, BubbleOverlay.SpawnTargets(s));
        }
        finally
        {
            BubbleOverlay.Stop();
            (ScreenList.QueryOverride, BubbleOverlay.SkipPlatformChecksForTests, s.DualMonitorEnabled, s.UnifiedOverlayHost) = old;
            host.Close();
        }
    });

    [Fact]
    public void Every_ambient_bubble_keeps_the_worn_skin_for_its_pop_and_the_lock_takes_the_plain_sprite()
    {
        var oldLock = BubbleOverlay.ImageCarriesLock;
        try
        {
            BubbleOverlay.ImageCarriesLock = false;
            // A trigger with variant art draws no skin, but WPF's _skin still picks its pop sound.
            var video = Trigger("video");
            Assert.NotNull(BubbleOverlay.VariantImage(video.Spec));
            BubbleOverlay.ApplySkin(video, BubbleSkinIds.Champagne);
            Assert.Null(video.Skin);
            Assert.Equal(BubbleSkinIds.Champagne, video.PopSkin);
            Assert.False(video.PlainSprite);

            var plain = new AmbientBubble { Size = 100 };
            BubbleOverlay.ApplySkin(plain, null);
            Assert.Equal(BubbleSkinIds.Soap, plain.PopSkin);

            // WPF SpriteForNewBubble (BubbleService.cs:1299-1321): under the Locked mod's lock picture a worn skin takes the
            // plain bubble; soap keeps the lock.
            BubbleOverlay.ImageCarriesLock = true;
            var skinned = new AmbientBubble { Size = 100 };
            BubbleOverlay.ApplySkin(skinned, BubbleSkinIds.Heart);
            Assert.True(skinned.PlainSprite);
            var soap = new AmbientBubble { Size = 100 };
            BubbleOverlay.ApplySkin(soap, BubbleSkinIds.Soap);
            Assert.False(soap.PlainSprite);
        }
        finally { BubbleOverlay.ImageCarriesLock = oldLock; }
    }

    [Fact]
    public void Tint_is_wpfs_radial_gradient()
    {
        // WPF BubbleLayer.cs:277-288: centre (0.35, 0.30) of the sprite, radius half the body, alpha 150 -> 90.
        var brush = Assert.IsType<ImmutableRadialGradientBrush>(BubbleOverlayWindow.TintGradient(0xFF336699u, 1.0));
        Assert.Equal(new RelativePoint(0.35, 0.30, RelativeUnit.Relative), brush.Center);
        Assert.Equal(new RelativeScalar(0.5, RelativeUnit.Relative), brush.RadiusX);
        Assert.Equal(new[] { (byte)150, (byte)90 }, brush.GradientStops.Select(g => g.Color.A));
        Assert.Equal(Color.FromArgb(150, 0x33, 0x66, 0x99), brush.GradientStops[0].Color);
        Assert.Equal(0.55, BubbleOverlayWindow.TintOpacity);
        // A Froth-grown body keeps the centre at the same DIP offset from the bubble's middle.
        var grown = (ImmutableRadialGradientBrush)BubbleOverlayWindow.TintGradient(0xFF336699u, 2.0);
        Assert.Equal(0.5 - 0.15 / 2, grown.Center.Point.X, 10);
    }

    /// <summary>Proof still (C:/Projects/ccp-p9-proof/y8/ when C:/Projects exists): the tint over the sprite at rest and
    /// at a 1.6 pop scale (unscaled, as WPF), a live bubble's hint pill, and a Froth gold rim on a grown bubble with its
    /// fixed 3 and 7 DIP pens.</summary>
    [Fact]
    public void Proof_still_of_tint_hint_and_froth_rim() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        var w = new BubbleOverlayWindow(0, new PixelRect(0, 0, 760, 300), 1);
        try
        {
            BubbleOverlay.Field.Bubbles.Clear();
            var tint = new EffectBubbleSpec { VariantId = "no-such-variant", Label = "", Tint = 0xFF33CCFFu };
            BubbleOverlay.Field.Bubbles.Add(new AmbientBubble { Screen = 0, X = 30, Y = 60, Size = 120, Spec = tint });
            BubbleOverlay.Field.Bubbles.Add(new AmbientBubble { Screen = 0, X = 210, Y = 60, Size = 120, Spec = tint, Scale = 1.6 });
            var live = new EffectBubbleSpec { VariantId = "no-such-variant", Label = "", IsLive = true, FuseMs = 5000, Tint = 0xFFFF69B4u };
            BubbleOverlay.Field.Bubbles.Add(AmbientBubble.SpawnChaos(new Random(1), 0, 0, 0, 760, 300, 1, live) is var lb ? Place(lb, 400, 50, 110) : null!);
            var ripe = new AmbientBubble { Screen = 0, X = 600, Y = 70, Size = 100, Scale = 1.3 };
            typeof(AmbientBubble).GetField("_frothRim", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(ripe, 1.0);
            BubbleOverlay.Field.Bubbles.Add(ripe);
            var layer = (Control)w.Content!;
            layer.Measure(new Size(760, 300));
            layer.Arrange(new Rect(0, 0, 760, 300));
            using var image = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(760, 300));
            using (var ctx = image.CreateDrawingContext())
                ctx.FillRectangle(new ImmutableSolidColorBrush(Color.FromRgb(0x2A, 0x24, 0x30)), new Rect(0, 0, 760, 300));
            image.Render(layer);
            if (System.IO.Directory.Exists("C:/Projects"))
            {
                System.IO.Directory.CreateDirectory("C:/Projects/ccp-p9-proof/y8");
                image.Save("C:/Projects/ccp-p9-proof/y8/tint-hint-froth-rim.png");
            }
        }
        finally
        {
            BubbleOverlay.Field.Bubbles.Clear();
            w.Close();
        }

        static AmbientBubble Place(AmbientBubble b, double x, double y, double size) { b.X = x; b.Y = y; b.Size = size; return b; }
    });

    [Fact]
    public void Mercy_fallback_uses_the_vocab_collective()
        => Assert.Equal($"{ConditioningControlPanel.Localization.VocabTokens.Collective.ToUpperInvariant()} PAY ATTENTION",
            BubbleCountResultWindow.MercyFallbackPhrase());

    [Theory]
    [InlineData(true, false, false, false, false)]   // non-strict: WPF OnClosed only unregisters
    [InlineData(true, true, false, false, true)]     // strict: the stricter stop, a wrong answer
    [InlineData(false, true, false, false, false)]
    [InlineData(true, true, true, false, false)]
    [InlineData(true, true, false, true, false)]
    public void Closing_the_round_from_outside_fails_it_only_in_strict_mode(bool primary, bool strict, bool done, bool cleaning, bool fails)
        => Assert.Equal(fails, BubbleCountWindow.ClosedFromOutsideFails(primary, strict, done, cleaning));
}
