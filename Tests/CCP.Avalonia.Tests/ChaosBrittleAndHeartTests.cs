using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class ChaosBrittleAndHeartTests
{
    private sealed class SequenceRandom : Random
    {
        private readonly Queue<double> _doubles;
        private readonly double _fallback;

        public SequenceRandom(double fallback, params double[] values)
        {
            _fallback = fallback;
            _doubles = new Queue<double>(values);
        }

        public override double NextDouble() => _doubles.Count > 0 ? _doubles.Dequeue() : _fallback;
        public override int Next(int minValue, int maxValue) => minValue;
    }

    private static void Setup()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static void FreshMeta()
    {
        for (int s = 1; s <= 3; s++) ChaosMetaStore.Delete(s);
        ChaosMeta.Init();
    }

    private static ChaosRunConfig Cfg(bool popupHeart = false, ChaosDifficulty difficulty = ChaosDifficulty.Medium) => new()
    {
        DurationSec = 60,
        WaveCount = 3,
        BoonDraftEnabled = false,
        PopupHeartEnabled = popupHeart,
        Difficulty = difficulty,
        EnabledVariants = new() { "flash" },
        ColorFlashesEnabled = true,
        ScreenShakeEnabled = true,
        ShakeIntensity = 1.0,
    };

    [Fact]
    public async Task PopupHeart_spawns_once_per_wave_pays_resistance_and_focus_and_panic_clears()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            Setup(); FreshMeta();
            var (rng, art, audio, announcer, popText, pulse, firer) = (
                ChaosRunHost.Rng, CoreModArt.AudioOverridePathProvider, CoreAudio.PlayOneShotProvider,
                CoreSettings.Current.ChaosAnnouncerEnabled, ChaosRunHost.PopText, ChaosRunHost.PulseFx, EffectPayload.Firer);
            var chime = Path.GetTempFileName();
            var absorb = Path.GetTempFileName();
            var played = new List<(string Path, string Tag)>();
            var labels = new List<(string Word, Color Color)>();
            var pulses = new List<(Color Color, double Strength)>();
            int payloadsFired = 0;
            try
            {
                CoreModArt.AudioOverridePathProvider = key =>
                    key.StartsWith("chime", StringComparison.Ordinal) ? chime
                    : key == "chaos/resist_absorb.mp3" ? absorb : null;
                CoreAudio.PlayOneShotProvider = (path, _, tag, _, done) => { played.Add((path, tag)); done?.Invoke(); };
                CoreSettings.Current.ChaosAnnouncerEnabled = true; ChaosAnnouncerOverlay.CloseActive();
                ChaosRunHost.PopText = (_, _, word, color) => labels.Add((word, color));
                ChaosRunHost.PulseFx = (c, s) => pulses.Add((c, s));
                EffectPayload.Firer = _ => payloadsFired++;

                // Disabled: no heart spawns through an entire wave.
                ChaosRunHost.Rng = new SequenceRandom(0.0);
                ChaosRunHost.StartRun(Cfg(popupHeart: false));
                ChaosRunHost.Overlay!.FinishCountdown();
                ChaosRunHost.StopTimerForTests();
                BubbleOverlay.Field.Bubbles.Clear();
                for (int i = 0; i < 60; i++) ChaosRunHost.Tick();
                Assert.DoesNotContain(BubbleOverlay.Field.Bubbles, b => b.Spec?.IsHeart == true);
                ChaosRunHost.ForceShutdown();

                // Enabled: arms at 0.20 + 0.5 * 0.60 = 0.50 progress (10s into 20s wave = 40 ticks).
                // Clearing the field makes the next tick's empty-field rescue (WPF ChaosModeService.cs:981) spawn at once,
                // and that spawn's golden roll (:1165) draws first: 0.99 keeps it ordinary, then the heart's two rolls.
                ChaosRunHost.Rng = new SequenceRandom(0.0, 0.99, 0.10, 0.50, 0.99, 0.10, 0.25);
                var cfg = Cfg(popupHeart: true);
                cfg.HitboxScale = 2.0;
                // A returning player: fresh meta would offer the Ripple at 6 s (WPF ChaosModeService.cs:990-999), and that
                // teach card holds the announcer when the heart's RESIST call is checked below.
                ChaosMeta.State.SeenRippleTeach = true;
                ChaosRunHost.StartRun(cfg);
                ChaosRunHost.Overlay!.FinishCountdown();
                ChaosRunHost.StopTimerForTests();
                BubbleOverlay.Field.Bubbles.Clear();
                played.Clear();

                for (int i = 0; i < 30; i++) ChaosRunHost.Tick();
                Assert.DoesNotContain(BubbleOverlay.Field.Bubbles, b => b.Spec?.IsHeart == true);

                for (int i = 0; i < 20; i++) ChaosRunHost.Tick();
                var heart = Assert.Single(BubbleOverlay.Field.Bubbles, b => b.Spec?.IsHeart == true);
                Assert.Equal(ChaosMotion.RainDown, heart.TriggerMotion);
                Assert.Equal(heart.Size, heart.HitSize);
                Assert.Contains(played, p => p.Tag == "bubble-chime");

                // Remaining ticks in wave 1 never spawn a second heart.
                for (int i = 0; i < 20; i++) ChaosRunHost.Tick();
                Assert.Single(BubbleOverlay.Field.Bubbles, b => b.Spec?.IsHeart == true);

                var state = ChaosRunHost.State!;
                int shieldsBefore = state.Shields;
                double scoreBefore = state.Score, focusBefore = state.Focus;
                int comboBefore = state.Combo;
                played.Clear(); labels.Clear(); pulses.Clear();
                ChaosAnnouncerOverlay.CloseActive();   // the ripple offer (elapsed > 6 s) holds the line; the heart's announce would queue behind it

                BubbleOverlay.PopChaos(heart);

                Assert.Equal(shieldsBefore + 1, state.Shields);
                Assert.Equal(focusBefore + ChaosTuning.FOCUS_PER_HEART, state.Focus);
                Assert.Equal(scoreBefore, state.Score);
                Assert.Equal(comboBefore, state.Combo);
                Assert.Equal(0, payloadsFired);
                Assert.Contains(labels, l => l.Word == "RESIST");
                Assert.Equal(Loc.Get("chaos_announce_resist"), ChaosAnnouncerOverlay.Active!.Current!.Text);
                Assert.Equal("resistance", ChaosAnnouncerOverlay.Active!.Current!.ArtKey);
                Assert.Equal(Loc.Get("chaos_heart_event"), state.RecentEvents[0]);
                Assert.Contains(pulses, p => p.Color == Color.FromRgb(120, 220, 160) && Math.Abs(p.Strength - 0.25) < 0.001);
                Assert.Contains(played, p => p.Path == absorb);

                // Wave 2 re-rolls and spawns another heart; panic clears it and stops further spawns.
                BubbleOverlay.Field.Bubbles.Clear();
                for (int i = 0; i < 45; i++) ChaosRunHost.Tick();
                Assert.Single(BubbleOverlay.Field.Bubbles, b => b.Spec?.IsHeart == true);

                PanicSurfaces.StopAll("test");
                Assert.Empty(BubbleOverlay.Field.Bubbles);
                Assert.False(ChaosRunHost.IsActive);
                ChaosRunHost.Tick();
                Assert.Empty(BubbleOverlay.Field.Bubbles);
            }
            finally
            {
                ChaosRunHost.ForceShutdown(); ChaosAnnouncerOverlay.CloseActive(); FreshMeta();
                (ChaosRunHost.Rng, CoreModArt.AudioOverridePathProvider, CoreAudio.PlayOneShotProvider,
                    CoreSettings.Current.ChaosAnnouncerEnabled, ChaosRunHost.PopText, ChaosRunHost.PulseFx, EffectPayload.Firer)
                    = (rng, art, audio, announcer, popText, pulse, firer);
                File.Delete(chime); File.Delete(absorb);
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Brittle_spawn_respects_rank_gentle_halving_debut_natural_hitbox_and_panic_clear()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            Setup(); FreshMeta();
            var (rng, announcer, darter) = (ChaosRunHost.Rng, CoreSettings.Current.ChaosAnnouncerEnabled, ChaosRunHost.RollDarter);
            try
            {
                CoreSettings.Current.ChaosAnnouncerEnabled = true; ChaosAnnouncerOverlay.CloseActive();
                ChaosRunHost.RollDarter = (_, _) => null;

                // Curious (0 completed runs): never spawns even on a 0 roll.
                ChaosMeta.State.RunsCompleted = 0;
                ChaosRunHost.Rng = new SequenceRandom(0.0);
                ChaosRunHost.StartRun(Cfg(difficulty: ChaosDifficulty.Medium));
                ChaosRunHost.Overlay!.FinishCountdown();
                ChaosRunHost.StopTimerForTests();
                BubbleOverlay.Field.Bubbles.Clear();
                ChaosRunHost.State!.GoldenChance = 0;
                ChaosRunHost.SpawnTick();
                Assert.DoesNotContain(BubbleOverlay.Field.Bubbles, b => b.Spec?.IsBrittle == true);
                ChaosRunHost.ForceShutdown();

                // Tempted (3 runs) on Easy (Gentle): half odds = 0.0175; 0.02 misses, 0.01 hits.
                ChaosMeta.State.RunsCompleted = 3;
                var easyCfg = Cfg(difficulty: ChaosDifficulty.Easy);
                easyCfg.HitboxScale = 2.0;
                ChaosRunHost.StartRun(easyCfg);
                ChaosRunHost.Overlay!.FinishCountdown();
                ChaosRunHost.StopTimerForTests();
                ChaosRunHost.State!.GoldenChance = 0;
                ChaosRunHost.State!.MagnetEnabled = true;

                // Roll order at Tempted: Echo (miss 0.99), Chaperone (miss 0.99), Golden (miss 0.99), Brittle (0.02 -> miss on Easy).
                BubbleOverlay.Field.Bubbles.Clear();
                ChaosRunHost.Rng = new SequenceRandom(fallback: 0.99, 0.99, 0.99, 0.99, 0.02);
                ChaosRunHost.SpawnTick();
                Assert.DoesNotContain(BubbleOverlay.Field.Bubbles, b => b.Spec?.IsBrittle == true);
                Assert.False(ChaosMeta.State.SeenBrittle);

                // Roll 0.01 (< 0.0175) hits on Easy and triggers debut announcement + event line.
                BubbleOverlay.Field.Bubbles.Clear();
                ChaosRunHost.Rng = new SequenceRandom(fallback: 0.99, 0.99, 0.99, 0.99, 0.01);
                ChaosRunHost.SpawnTick();
                var brittle = Assert.Single(BubbleOverlay.Field.Bubbles, b => b.Spec?.IsBrittle == true);
                Assert.Equal(brittle.Size, brittle.HitSize);
                Assert.Equal(brittle.Spec!.Motion, brittle.TriggerMotion);
                Assert.True(ChaosMeta.State.SeenBrittle);
                Assert.Contains("bubble:brittle", ChaosMeta.State.DiscoveredCodexIds);
                Assert.Equal($"{Loc.Get("chaos_brittle_title")}: {Loc.Get("chaos_brittle_hint")}", ChaosAnnouncerOverlay.Active!.Current!.Text);
                Assert.Equal("brittle", ChaosAnnouncerOverlay.Active!.Current!.ArtKey);
                Assert.Equal(Loc.Get("chaos_brittle_event"), ChaosRunHost.State.RecentEvents[0]);

                // Second Brittle spawn does not re-announce debut.
                ChaosAnnouncerOverlay.CloseActive();
                BubbleOverlay.Field.Bubbles.Clear();
                ChaosRunHost.Rng = new SequenceRandom(fallback: 0.99, 0.99, 0.99, 0.99, 0.01);
                ChaosRunHost.SpawnTick();
                Assert.Single(BubbleOverlay.Field.Bubbles, b => b.Spec?.IsBrittle == true);
                Assert.Null(ChaosAnnouncerOverlay.Active?.Current);

                PanicSurfaces.StopAll("test");
                Assert.Empty(BubbleOverlay.Field.Bubbles);
                Assert.False(ChaosRunHost.IsActive);
                ChaosRunHost.SpawnTick();
                Assert.Empty(BubbleOverlay.Field.Bubbles);
            }
            finally
            {
                ChaosRunHost.ForceShutdown(); ChaosAnnouncerOverlay.CloseActive(); FreshMeta();
                (ChaosRunHost.Rng, CoreSettings.Current.ChaosAnnouncerEnabled, ChaosRunHost.RollDarter) = (rng, announcer, darter);
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Brittle_shatters_on_armed_hover_and_press_with_shield_absorb_and_bare_payload_sparing_streak()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            Setup(); FreshMeta();
            var (art, audio, popText, pulse, shake, firer) = (
                CoreModArt.AudioOverridePathProvider, CoreAudio.PlayOneShotProvider,
                ChaosRunHost.PopText, ChaosRunHost.PulseFx, ChaosRunHost.ShakeFx, EffectPayload.Firer);
            var shatterSfx = Path.GetTempFileName();
            var crumbleSfx = Path.GetTempFileName();
            var played = new List<string>();
            var labels = new List<(string Word, Color Color)>();
            var pulses = new List<(Color Color, double Strength)>();
            var shakes = new List<(double Intensity, int Ms)>();
            int fired = 0;
            try
            {
                CoreModArt.AudioOverridePathProvider = key =>
                    key == "chaos/glass_shatter.mp3" ? shatterSfx
                    : key == "chaos/resist_crumble.mp3" ? crumbleSfx : null;
                CoreAudio.PlayOneShotProvider = (path, _, _, _, done) => { played.Add(path); done?.Invoke(); };
                ChaosRunHost.PopText = (_, _, word, color) => labels.Add((word, color));
                ChaosRunHost.PulseFx = (c, s) => pulses.Add((c, s));
                ChaosRunHost.ShakeFx = (i, ms) => shakes.Add((i, ms));
                EffectPayload.Firer = _ => fired++;

                ChaosRunHost.StartRun(Cfg());
                ChaosRunHost.Overlay!.FinishCountdown();
                ChaosRunHost.StopTimerForTests();
                BubbleOverlay.Field.Bubbles.Clear();
                var state = ChaosRunHost.State!;
                state.Shields = 1;
                state.Heat = 0.5;
                state.Combo = 7;

                var spec1 = new EffectBubbleSpec
                {
                    VariantId = "brittle",
                    IsBrittle = true,
                    SizePx = 160,
                    Payload = new FlashPayload { Strength = 60 },
                    Motion = ChaosMotion.FloatUp,
                };
                var b1 = BubbleOverlay.SpawnChaos(spec1, motion: spec1.Motion);

                // Instant sweep/PopChaos cannot shatter a Brittle.
                BubbleOverlay.PopChaos(b1);
                Assert.False(b1.Popping);

                // Hover during arm grace (28 steps < 900ms) does not shatter; clearing hover prevents stale shatter.
                BubbleOverlay.SetHover(0, b1.CenterX, b1.CenterY);
                for (int i = 0; i < 28; i++) BubbleOverlay.Field.Step();
                Assert.False(b1.Popping);
                BubbleOverlay.ClearHover(0);
                for (int i = 0; i < 5; i++) BubbleOverlay.Field.Step();
                Assert.False(b1.Popping);

                // Hover while frozen is safe to cross.
                BubbleOverlay.Field.FreezeChaos = true;
                BubbleOverlay.SetHover(0, b1.CenterX, b1.CenterY);
                BubbleOverlay.Field.Step();
                Assert.False(b1.Popping);
                BubbleOverlay.Field.FreezeChaos = false;

                // Held (manual pause) swallows even a deliberate press.
                BubbleOverlay.HoldChaos(true);
                BubbleOverlay.Press(b1, b1.CenterX, b1.CenterY);
                Assert.False(b1.Popping);
                BubbleOverlay.HoldChaos(false);

                // Releasing a hold after hover already exited leaves no stale cursor to phantom-shatter Brittle.
                BubbleOverlay.PointerHold(true, b1.CenterX, b1.CenterY);
                BubbleOverlay.ClearHover(0);
                BubbleOverlay.PointerHold(false, b1.CenterX, b1.CenterY);
                BubbleOverlay.Field.Step();
                Assert.False(b1.Popping);

                // Armed hover shatters it; shield absorbs the payload and spares the streak.
                BubbleOverlay.SetHover(0, b1.CenterX, b1.CenterY);
                BubbleOverlay.Field.Step();
                Assert.True(b1.Popping);
                Assert.Equal(0, state.Shields);
                Assert.Equal(0.3, state.Heat, 5);
                Assert.Equal(0, fired);
                Assert.Equal(0, state.EffectsFired);
                Assert.Equal(0, state.Detonated);
                Assert.Equal(7, state.Combo);
                Assert.Contains(labels, l => l.Word == "SHATTER" && l.Color == Color.FromRgb(0xCF, 0xEC, 0xFF));
                Assert.Contains(pulses, p => p.Color == Color.FromRgb(0xBF, 0xE6, 0xFF) && Math.Abs(p.Strength - 0.32) < 0.001);
                Assert.Contains(shatterSfx, played);
                Assert.Contains(crumbleSfx, played);
                Assert.Equal(Loc.GetF("chaos_brittle_absorbed", "flash"), state.RecentEvents[0]);

                // Bare shatter via deliberate press (even during arm grace and while frozen): fires payload, spares streak.
                played.Clear(); labels.Clear(); pulses.Clear(); shakes.Clear();
                BubbleOverlay.ClearHover(0);
                var b2 = BubbleOverlay.SpawnChaos(new EffectBubbleSpec
                {
                    VariantId = "brittle",
                    IsBrittle = true,
                    SizePx = 160,
                    Payload = new FlashPayload { Strength = 60 },
                    Motion = ChaosMotion.RainDown,
                }, motion: ChaosMotion.RainDown);
                BubbleOverlay.Field.FreezeChaos = true;
                BubbleOverlay.Press(b2, b2.CenterX, b2.CenterY);
                Assert.True(b2.Popping);
                Assert.Equal(1, fired);
                Assert.Equal(1, state.EffectsFired);
                Assert.Equal(0, state.Detonated);
                Assert.Equal(7, state.Combo);
                Assert.Single(shakes, s => s.Ms == 300);
                Assert.Contains(labels, l => l.Word == "SHATTER" && l.Color == Color.FromRgb(0xCF, 0xEC, 0xFF));
                Assert.Contains(pulses, p => p.Color == Color.FromRgb(0xBF, 0xE6, 0xFF) && Math.Abs(p.Strength - 0.32) < 0.001);
                Assert.Contains(shatterSfx, played);
                Assert.Equal(Loc.GetF("chaos_brittle_shattered", "flash"), state.RecentEvents[0]);

                // Pressing an already-shattered Brittle does not double-fire.
                BubbleOverlay.Press(b2, b2.CenterX, b2.CenterY);
                Assert.Equal(1, fired);
            }
            finally
            {
                ChaosRunHost.ForceShutdown(); FreshMeta();
                (CoreModArt.AudioOverridePathProvider, CoreAudio.PlayOneShotProvider,
                    ChaosRunHost.PopText, ChaosRunHost.PulseFx, ChaosRunHost.ShakeFx, EffectPayload.Firer)
                    = (art, audio, popText, pulse, shake, firer);
                File.Delete(shatterSfx); File.Delete(crumbleSfx);
            }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Brittle_cracks_telegraph_grace_armed_frozen_and_mimic_ghost_ends_with_the_shatter()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            Setup();
            bool oldFreeze = BubbleOverlay.Field.FreezeChaos;
            var w = new BubbleOverlayWindow(0, new PixelRect(0, 0, 400, 300), 1);
            try
            {
                var b = new AmbientBubble { Screen = 0, X = 100, Y = 100, Size = 100,
                    Spec = new EffectBubbleSpec { IsBrittle = true, MimicVariantId = "flash", Motion = ChaosMotion.FloatUp } };
                BubbleOverlay.Field.Bubbles.Clear();
                BubbleOverlay.Field.Bubbles.Add(b);
                var layer = (global::Avalonia.Controls.Control)w.Content!;
                layer.Measure(new Size(400, 300)); layer.Arrange(new Rect(0, 0, 400, 300));
                using (var frame = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(400, 300))) frame.Render(layer);   // draw path does not throw

                // WPF BubbleService.cs:4464-4474: 0.25 through the 900 ms grace.
                Assert.True(b.BrittleArmRemainingMs > 0);
                Assert.Equal(0.25, BubbleOverlayWindow.BrittleCrackOpacity(b));
                int ticks = 0;
                while (b.BrittleArmRemainingMs > 0) { b.Step(false, -1e6, -1e6); ticks++; }
                // Armed: WPF's pulse 0.70 + 0.25 sin(_timeAlive * 6) on the bubble clock (+0.02 per step, :3965), not wall time.
                for (int i = 0; i < 40; i++, ticks++)
                {
                    Assert.Equal(0.70 + 0.25 * Math.Sin(ticks * 0.02 * 6), BubbleOverlayWindow.BrittleCrackOpacity(b), 9);
                    b.Step(false, -1e6, -1e6);
                }
                // Frozen: steady 0.45.
                BubbleOverlay.Field.FreezeChaos = true;
                Assert.Equal(0.45, BubbleOverlayWindow.BrittleCrackOpacity(b));
                BubbleOverlay.Field.FreezeChaos = false;

                // No ghost until it shatters; then 0.6 fading to 0 as the pop finishes.
                Assert.Equal(0, BubbleOverlayWindow.BrittleGhostOpacity(b));
                Assert.Equal(AmbientBubble.Result.Shattered, b.Step(false, b.CenterX, b.CenterY));
                Assert.Equal(0.6, BubbleOverlayWindow.BrittleGhostOpacity(b), 6);
                using (var frame = new global::Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(400, 300))) frame.Render(layer);
                int steps = 0;
                while (b.Step() != AmbientBubble.Result.Done && ++steps < 100) { }
                Assert.True(steps < 100);
                Assert.Equal(0, BubbleOverlayWindow.BrittleGhostOpacity(b));
            }
            finally
            {
                BubbleOverlay.Field.Bubbles.Clear();
                BubbleOverlay.Field.FreezeChaos = oldFreeze;
                w.Close();
            }
            return Task.CompletedTask;
        });
    }
}
