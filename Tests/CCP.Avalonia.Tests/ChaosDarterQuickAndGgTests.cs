using System;
using System.Collections.Generic;
using System.Linq;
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
using ConditioningControlPanel.Services.Bark;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF ChaosModeService.cs:1879-1889 (GG make more GG) and :2351-2377 / BubbleService.cs:4877-4882
/// (darter quick-catch bonus, bark, sweeper uncatchable click + body sweep + amber trail + cleanup).</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class ChaosDarterQuickAndGgTests
{
    private static void Run(Action<ChaosRunState, List<(Color Color, double Strength)>, List<BarkContext>> body) =>
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();

            var settings = CoreSettings.Current;
            bool skia = settings.ChaosSkiaFxEnabled;
            bool fxSkip = ChaosFieldFxOverlay.SkipPlatformChecksForTests;
            bool bannerSkip = ChaosEffectBannerOverlay.SkipPlatformChecksForTests;
            var oldRng = ChaosRunHost.Rng;
            var oldPulse = ChaosRunHost.PulseFx;
            var oldBark = ChaosRunHost.RunBark;
            var oldFirer = EffectPayload.Firer;
            var oldClock = BubbleOverlay.Field.Clock;

            var pulses = new List<(Color Color, double Strength)>();
            var barks = new List<BarkContext>();
            try
            {
                settings.ChaosSkiaFxEnabled = false;
                ChaosFieldFxOverlay.SkipPlatformChecksForTests = true;
                ChaosEffectBannerOverlay.SkipPlatformChecksForTests = true;
                ChaosRunHost.Rng = new Random(17);
                ChaosRunHost.PulseFx = (c, s) => pulses.Add((c, s));
                ChaosRunHost.RunBark = (t, f) => { var ctx = new BarkContext(t); f?.Invoke(ctx); barks.Add(ctx); };
                EffectPayload.Firer = null;

                ChaosMeta.Init();
                ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3, PendulumSwing = false });
                ChaosRunHost.Overlay!.FinishCountdown();
                ChaosRunHost.StopTimerForTests();
                pulses.Clear();
                barks.Clear();
                body(ChaosRunHost.State!, pulses, barks);
            }
            finally
            {
                ChaosRunHost.ForceShutdown();
                ChaosFieldFxOverlay.CloseActive();
                ChaosSkiaFxOverlay.CloseActive();
                ChaosEffectBannerOverlay.CloseActive();
                ChaosFieldFxOverlay.SkipPlatformChecksForTests = fxSkip;
                ChaosEffectBannerOverlay.SkipPlatformChecksForTests = bannerSkip;
                settings.ChaosSkiaFxEnabled = skia;
                ChaosRunHost.Rng = oldRng;
                ChaosRunHost.PulseFx = oldPulse;
                ChaosRunHost.RunBark = oldBark;
                EffectPayload.Firer = oldFirer;
                BubbleOverlay.Field.Clock = oldClock;
            }
        });

    [Fact]
    public void Quick_catch_after_telegraph_pays_quick_bonus_stronger_pulse_event_and_bark() => Run((s, pulses, barks) =>
    {
        var darter = BubbleOverlay.SpawnChaos(ChaosBubbleVariants.BuildDarter(0.5, atPxX: 500, atPxY: 400), motion: ChaosMotion.RoamBounce);
        // 13 steps finish the 400 ms telegraph; 1 more step puts DarterActiveMs = 32 ms <= 500 ms.
        for (int i = 0; i < 14; i++) BubbleOverlay.Field.Step();
        Assert.True(darter.WasQuickCatch);

        double before = s.Score, mult = s.TotalMult;
        BubbleOverlay.PopChaos(darter);

        Assert.Equal(210 * mult, s.Score - before, 6);
        Assert.Contains(pulses, p => Math.Abs(p.Strength - 0.32) < 1e-6);
        Assert.Contains(s.RecentEvents, e => e.Contains(Loc.Get("chaos_darter_event_quick")));
        var bark = Assert.Single(barks, b => b.Trigger == "ChaosDarterCaught");
        Assert.Equal(210.0, bark.Values["points"]);
        Assert.Equal(true, bark.Values["quick"]);
        Assert.Equal(1.0, bark.Values["combo"]);

        // Now catch a late darter (past the 500 ms quick window) and verify normal 120 pts and 0.24 pulse.
        pulses.Clear();
        barks.Clear();
        BubbleOverlay.Field.ChaosTimeScale = 1.0;
        var late = BubbleOverlay.SpawnChaos(ChaosBubbleVariants.BuildDarter(0.5, atPxX: 500, atPxY: 400), motion: ChaosMotion.RoamBounce);
        for (int i = 0; i < 32; i++) BubbleOverlay.Field.Step();   // 13 telegraph + 19 active (608 ms > 500 ms)
        Assert.False(late.WasQuickCatch);

        before = s.Score;
        mult = s.TotalMult;
        BubbleOverlay.PopChaos(late);

        Assert.Equal(120 * mult, s.Score - before, 6);
        Assert.Contains(pulses, p => Math.Abs(p.Strength - 0.24) < 1e-6);
        var lateBark = Assert.Single(barks, b => b.Trigger == "ChaosDarterCaught");
        Assert.Equal(120.0, lateBark.Values["points"]);
        Assert.Equal(false, lateBark.Values["quick"]);
    });

    [Fact]
    public void Gg_make_more_gg_spawns_three_uncatchable_sweepers_with_amber_trail_that_mow_and_clear_on_panic() => Run((s, _, _) =>
    {
        s.GgRabbitChance = 1.0;
        s.RabbitTrailSec = 0;   // sweepers still emit amber trails without Tail-Plug
        var treat = BubbleOverlay.SpawnChaos(new EffectBubbleSpec
        {
            VariantId = "flash",
            Payload = new FlashPayload { Strength = 20 },
            SizePx = 120,
            SpawnAtPxX = 600,
            SpawnAtPxY = 400,
        });

        BubbleOverlay.PopChaos(treat);

        var sweepers = BubbleOverlay.Field.Bubbles.Where(b => b.Spec is { IsDarter: true, IsSweeper: true }).ToArray();
        Assert.Equal(3, sweepers.Length);
        Assert.All(sweepers, w =>
        {
            Assert.InRange(w.CenterX, 550, 650);
            Assert.InRange(w.CenterY, 350, 450);
        });
        Assert.Contains(s.RecentEvents, e => e.Contains(Loc.Get("chaos_gg_multiply")));

        // Clicking a sweeper re-smacks it instead of catching it (no slow-mo, no pop).
        double scoreBeforeClick = s.Score;
        BubbleOverlay.PopChaos(sweepers[0]);
        Assert.False(sweepers[0].Popping);
        Assert.Equal(0, ChaosRunHost.SlowMoRemainingSec);
        Assert.Equal(scoreBeforeClick, s.Score, 6);

        // Stepping past the 150 ms sweeper telegraph emits amber (Warm) trail sparks on ChaosFieldFxOverlay.
        for (int i = 0; i < 12; i++) BubbleOverlay.StepChaosField();
        Assert.NotNull(ChaosFieldFxOverlay.Active);
        var prims = new List<FieldFxPrim>();
        ChaosFieldFxOverlay.Active!.Model.Frame(ChaosFieldFxOverlay.NowMs(), prims);
        Assert.Contains(prims, p => p.Kind == FieldFxKind.TrailDot && p.Warm);

        // A sweeper's body mows overlapping treats and snaps overlapping live bubbles, sparing freeze/tease.
        var mover = sweepers[0];
        var moverPx = BubbleOverlay.CenterPx(mover);
        s.GgRabbitChance = 0;   // don't cascade during mowing assertion
        var nearbyTreat = BubbleOverlay.SpawnChaos(new EffectBubbleSpec { VariantId = "flash", Payload = new FlashPayload(), SizePx = 120, SpawnAtPxX = moverPx.X, SpawnAtPxY = moverPx.Y });
        var nearbyLive = BubbleOverlay.SpawnChaos(new EffectBubbleSpec { VariantId = "pink", IsLive = true, FuseMs = 5000, SizePx = 120, SpawnAtPxX = moverPx.X, SpawnAtPxY = moverPx.Y });
        var nearbyFreeze = BubbleOverlay.SpawnChaos(new EffectBubbleSpec { VariantId = "freeze", IsFreeze = true, SizePx = 120, SpawnAtPxX = moverPx.X, SpawnAtPxY = moverPx.Y });
        var nearbyTease = BubbleOverlay.SpawnChaos(ChaosBubbleVariants.BuildTease(0.5));
        nearbyTease.X = mover.X; nearbyTease.Y = mover.Y;

        BubbleOverlay.StepChaosField();
        Assert.True(nearbyTreat.Popping);
        Assert.True(nearbyLive.Popping);
        Assert.False(nearbyFreeze.Popping);
        Assert.False(nearbyTease.Popping);

        // Wave-boundary ClearChaos removes sweepers and their trail dictionaries.
        BubbleOverlay.ClearChaos();
        Assert.Empty(BubbleOverlay.Field.Bubbles);
        Assert.Empty(BubbleOverlay.RabbitTrails);
        Assert.Empty(BubbleOverlay.RabbitTrailSteps);

        // Respawn via GG pop and verify panic surfaces clear sweepers, trails, and ChaosFieldFxOverlay.
        s.GgRabbitChance = 1.0;
        var treat2 = BubbleOverlay.SpawnChaos(new EffectBubbleSpec { VariantId = "flash", Payload = new FlashPayload(), SizePx = 120, SpawnAtPxX = 500, SpawnAtPxY = 400 });
        BubbleOverlay.PopChaos(treat2);
        for (int i = 0; i < 8; i++) BubbleOverlay.StepChaosField();
        Assert.Contains(BubbleOverlay.Field.Bubbles, b => b.Spec?.IsSweeper == true);

        PanicSurfaces.All.Single(x => x.Id == "chaos").Stop(null);
        PanicSurfaces.All.Single(x => x.Id == "chaos-field-fx").Stop(null);
        Assert.DoesNotContain(BubbleOverlay.Field.Bubbles, b => b.Spec?.IsSweeper == true);
        Assert.Empty(BubbleOverlay.RabbitTrails);
        Assert.Null(ChaosFieldFxOverlay.Active);
    });

    [Fact]
    public void EndRun_clears_gg_sweepers_trails_and_field_fx() => Run((s, _, _) =>
    {
        s.GgRabbitChance = 1.0;
        var treat = BubbleOverlay.SpawnChaos(new EffectBubbleSpec { VariantId = "flash", Payload = new FlashPayload(), SizePx = 120, SpawnAtPxX = 500, SpawnAtPxY = 400 });
        BubbleOverlay.PopChaos(treat);
        for (int i = 0; i < 10; i++) BubbleOverlay.StepChaosField();
        Assert.Contains(BubbleOverlay.Field.Bubbles, b => b.Spec?.IsSweeper == true);
        Assert.NotNull(ChaosFieldFxOverlay.Active);

        ChaosRunHost.RequestStop();

        Assert.DoesNotContain(BubbleOverlay.Field.Bubbles, b => b.Spec?.IsSweeper == true);
        Assert.Empty(BubbleOverlay.RabbitTrails);
        Assert.Empty(BubbleOverlay.RabbitTrailSteps);
        Assert.Null(ChaosFieldFxOverlay.Active);
    });
}
