using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Bubble-field behaviour WPF 7.4.5 has and the q7 walk found missing on this head: the Blindfold's opacity,
/// The Pull and Cam Girl's flee, the Echo, the first-contact verb pills and the run-wide hitbox at spawn.</summary>
public sealed class ChaosBubbleFieldParityTests
{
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

    private static ChaosRunConfig Cfg() => new() { DurationSec = 60, WaveCount = 3, BoonDraftEnabled = false };

    private static Task InRun(Action<ChaosRunState> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup(); FreshMeta();
        var (cue, announcer) = (ChaosRunHost.RunCue, CoreSettings.Current.ChaosAnnouncerEnabled);
        try
        {
            ChaosRunHost.RunCue = (_, _) => { };
            CoreSettings.Current.ChaosAnnouncerEnabled = false;
            ChaosRunHost.StartRun(Cfg()); ChaosRunHost.Overlay!.FinishCountdown(); ChaosRunHost.StopTimerForTests();
            body(ChaosRunHost.State!);
        }
        finally
        {
            ChaosRunHost.ForceShutdown(); ChaosRunHost.RunCue = cue;
            CoreSettings.Current.ChaosAnnouncerEnabled = announcer;
            FreshMeta();
        }
        return Task.CompletedTask;
    });

    private static EffectBubbleSpec Live(string variant = "pink") =>
        new() { VariantId = variant, IsLive = true, FuseMs = 4000, SizePx = 160, Payload = new FlashPayload() };

    // WPF ChaosModeService.cs:368 + BubbleService.cs:3446-3456.
    [Fact]
    public Task Blindfold_dims_plain_effect_bubbles_only() => InRun(state =>
    {
        state.BlindfoldActive = true; state.BlindfoldOpacity = 0.05;
        Assert.Equal(0.2, BubbleOverlay.SpawnChaos(Live()).BaseOpacity, 3);
        Assert.Equal(1.0, BubbleOverlay.SpawnChaos(new EffectBubbleSpec { IsGolden = true, SizePx = 120, Payload = new FlashPayload() }).BaseOpacity);
        Assert.Equal(1.0, BubbleOverlay.SpawnChaos(new EffectBubbleSpec { IsTease = true, SizePx = 200, Payload = new FlashPayload() }).BaseOpacity);
        state.BlindfoldOpacity = 0.6;
        Assert.Equal(0.6, BubbleOverlay.SpawnChaos(Live()).BaseOpacity, 3);
        state.BlindfoldActive = false;
        Assert.Equal(1.0, BubbleOverlay.SpawnChaos(Live()).BaseOpacity);
    });

    // WPF BubbleService.cs:1675 with ChaosModeService.cs:371,378: a spawn that names no hitbox still gets the run's.
    [Fact]
    public Task Every_chaos_spawn_takes_the_run_hitbox() => InRun(state =>
    {
        state.Config.HitboxScale = 1.5;
        var b = BubbleOverlay.SpawnChaos(Live());
        Assert.Equal(AmbientBubble.ChaosHitSize(b.Spec!, b.Size, 1.5, false), b.HitSize, 3);
        Assert.True(b.HitSize > b.Size);
    });

    // WPF BubbleService.cs:4299-4331.
    [Fact]
    public Task Pull_leans_in_and_cam_girl_flees() => InRun(_ =>
    {
        var b = BubbleOverlay.SpawnChaos(Live());
        b.X = 500; b.Y = 500;
        double cx = b.X + b.Size / 2, cy = b.Y + b.Size / 2;
        b.ApplyCursorPull(2, cx + 300, cy, 1);
        Assert.Equal(501.6, b.X, 3);   // WPF pull x ts, ts = FIELD_PACE 0.8
        b.ApplyCursorPull(2, b.X + b.Size / 2 + 10, cy, 1);   // inside the 30 DIP dead zone
        Assert.Equal(501.6, b.X, 3);
        b.ApplyCursorPull(-4, b.X + b.Size / 2 + 130, cy, 1);   // flee at half the radius: half the step
        Assert.Equal(500, b.X, 3);   // 4 x 0.8 x half = 1.6 back
        b.ApplyCursorPull(-4, b.X + b.Size / 2 + 400, cy, 1);   // outside 260: no flee
        Assert.Equal(500, b.X, 3);
        b.Popping = true; b.ApplyCursorPull(2, 0, 0, 1);
        Assert.Equal(500, b.X, 3);
    });

    // WPF ChaosModeService.cs:1244-1260, :1426-1439, :2058-2065; BubbleService.cs:4193-4198.
    [Fact]
    public Task Echo_debuts_then_splits_instead_of_firing() => InRun(state =>
    {
        var echo = ChaosRunHost.SpawnEcho(0.5);
        Assert.True(echo.Spec!.IsEcho && ChaosMeta.State.SeenEcho);
        Assert.Contains("bubble:echo", ChaosMeta.State.DiscoveredCodexIds!);
        Assert.Equal("◌ something doubled stirs below", state.RecentEvents[0]);   // WPF :1254, an English literal
        echo.Popping = true;
        int before = BubbleOverlay.ChaosCount, fired = state.EffectsFired, det = state.Detonated;
        ChaosRunHost.OnDetonated(echo);
        Assert.Equal(before + 2, BubbleOverlay.ChaosCount);
        Assert.Equal(fired, state.EffectsFired);
        Assert.Equal(det + 1, state.Detonated);
        Assert.Contains("◌ it splits — two more", state.RecentEvents);   // WPF :1437
        var children = BubbleOverlay.Field.Bubbles.Where(c => c.Spec is { IsEcho: false, IsLive: true } && !c.Popping).ToList();
        Assert.Equal(2, children.Count);
        Assert.All(children, c => Assert.Equal(ChaosMotion.RoamBounce, c.TriggerMotion));
    });

    // WPF ChaosBubbleHints + BubbleService.cs:4786, :4808, :4419, :5306.
    [Fact]
    public Task Verb_pills_show_until_the_verb_is_learned() => InRun(state =>
    {
        var live = BubbleOverlay.SpawnChaos(Live());
        var treat = BubbleOverlay.SpawnChaos(new EffectBubbleSpec { VariantId = "pink", SizePx = 140, Payload = new FlashPayload() });
        var golden = BubbleOverlay.SpawnChaos(new EffectBubbleSpec { IsGolden = true, SizePx = 120, Payload = new FlashPayload() });
        Assert.Equal("hold to snap", BubbleOverlay.HintText(live));
        Assert.Equal("click to pop", BubbleOverlay.HintText(treat));
        Assert.Equal("pop for gold", BubbleOverlay.HintText(golden));
        BubbleOverlay.Press(treat, treat.CenterX, treat.CenterY);   // a click pop of a treat teaches "treat:pink"
        Assert.Contains("treat:pink", ChaosMeta.State.BubbleHintsLearned);
        var second = BubbleOverlay.SpawnChaos(new EffectBubbleSpec { VariantId = "pink", SizePx = 140, Payload = new FlashPayload() });
        Assert.Null(BubbleOverlay.HintText(second));
        Assert.Equal("hold to snap", BubbleOverlay.HintText(live));   // a live learns on the completed hold, not a click
        ChaosVerbHints.MarkLearned("live:pink");
        Assert.Null(BubbleOverlay.HintText(live));
        state.SpankerActive = true;
        var rabbit = BubbleOverlay.SpawnChaos(new EffectBubbleSpec { IsDarter = true, SizePx = 90, Payload = new FlashPayload() });
        Assert.Null(BubbleOverlay.HintText(rabbit));
        Assert.Null(ChaosVerbHints.KeyFor(new EffectBubbleSpec { IsSweeper = true, IsDarter = true }));
            });

    // WPF ChaosBubbleHints.TextFor writes English literals, so a German player reads these pills in English on both heads.
    [Fact]
    public void Verb_pills_are_wpf_literals_in_every_language()
    {
        var expected = new (EffectBubbleSpec Spec, string Text)[]
        {
            (new EffectBubbleSpec { IsDarter = true }, "click to catch"), (new EffectBubbleSpec { IsFreeze = true }, "click to freeze"),
            (new EffectBubbleSpec { IsTease = true }, "don't touch. let it leave"), (new EffectBubbleSpec { IsBrittle = true }, "glass. dodge it"),
            (new EffectBubbleSpec { IsEscort = true }, "pop me first"), (new EffectBubbleSpec { IsChaperoneLive = true, IsLive = true }, "pop my escort first"),
            (new EffectBubbleSpec { IsEcho = true, IsLive = true }, "hold fully or it splits"), (new EffectBubbleSpec { IsBoundHalf = true, IsLive = true }, "hold both. fast"),
            (new EffectBubbleSpec { IsGolden = true }, "pop for gold"), (new EffectBubbleSpec { IsHeart = true }, "click. +1 resistance"),
            (new EffectBubbleSpec { IsDroplet = true }, "catch the gold"), (new EffectBubbleSpec { IsPrism = true }, "pop. pays 10x"),
            (new EffectBubbleSpec { PayMult = 3 }, "click. pays x3"), (new EffectBubbleSpec { VariantId = "pink", IsLive = true }, "hold to snap"),
            (new EffectBubbleSpec { VariantId = "pink" }, "click to pop"), (new EffectBubbleSpec { IsSweeper = true, IsDarter = true }, ""),
        };
        var language = global::ConditioningControlPanel.Localization.LocalizationManager.Instance.CurrentLanguage;
        try
        {
            foreach (var lang in new[] { "en", "de", "ja" })
            {
                global::ConditioningControlPanel.Localization.LocalizationManager.Instance.SetLanguage(lang);
                foreach (var (spec, text) in expected) Assert.Equal(text, ChaosVerbHints.TextFor(spec));
            }
        }
        finally { global::ConditioningControlPanel.Localization.LocalizationManager.Instance.SetLanguage(language); }
    }

    // WPF BubbleService.cs:1997-2020 (Poppers): an overlapping neighbour pops one hop later; off at reach 1.
    [Fact]
    public Task Chain_reaction_pops_the_overlapping_cluster() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup(); FreshMeta();
        var (cue, announcer) = (ChaosRunHost.RunCue, CoreSettings.Current.ChaosAnnouncerEnabled);
        var strays = new System.Collections.Generic.List<AmbientBubble>();
        try
        {
            ChaosRunHost.RunCue = (_, _) => { };
            CoreSettings.Current.ChaosAnnouncerEnabled = false;
            ChaosRunHost.StartRun(Cfg()); ChaosRunHost.Overlay!.FinishCountdown(); ChaosRunHost.StopTimerForTests();
            AmbientBubble Treat(double x)
            {
                var b = BubbleOverlay.SpawnChaos(new EffectBubbleSpec { VariantId = "pink", SizePx = 100, Payload = new FlashPayload() });
                b.X = x; b.Y = 400; return b;
            }
            var a = Treat(300); double size = a.Size;
            var near = Treat(300 + size * 1.15); var far = Treat(300 + size * 4);
            var tease = BubbleOverlay.SpawnChaos(new EffectBubbleSpec { IsTease = true, SizePx = 100, Payload = new FlashPayload() });
            tease.X = 300 - tease.Size - size * 0.1; tease.Y = 400;
            BubbleOverlay.PopChaos(a);
            await Task.Delay(BubbleOverlay.ChainHopMs * 3);
            Assert.False(near.Popping);   // reach 1 = off
            ChaosRunHost.State!.ChainReactionReach = 1.6;
            // WPF Bubble.IsChainable (BubbleService.cs:3141) asks only for a spec, so a dashboard trigger bubble caught in
            // the burst pops too (as itself, through its own pop), and being an ambient pop it chains no further.
            var trigger = new AmbientBubble { AmbientTrigger = true, Size = size, X = 300 - size * 1.15, Y = 400 + size * 0.5,
                Spec = new EffectBubbleSpec { VariantId = "pink" } };
            var beyond = new AmbientBubble { AmbientTrigger = true, Size = size, X = 300 - size * 2.2, Y = 400 + size * 0.5,
                Spec = new EffectBubbleSpec { VariantId = "pink" } };
            var plain = new AmbientBubble { Size = size, X = 300 + size * 0.2, Y = 400 - size * 0.5 };
            strays.AddRange(new[] { trigger, beyond, plain });   // EndChaos keeps ambient bubbles: removed in finally
            BubbleOverlay.Field.Bubbles.Add(trigger); BubbleOverlay.Field.Bubbles.Add(beyond); BubbleOverlay.Field.Bubbles.Add(plain);
            Assert.True(BubbleOverlay.IsChainable(trigger));
            Assert.False(BubbleOverlay.IsChainable(plain));   // no spec: a plain ambient bubble never chains
            var b2 = Treat(300);
            BubbleOverlay.PopChaos(b2);
            Assert.False(near.Popping);   // the hop is staggered
            for (var end = DateTime.UtcNow.AddSeconds(3); !(near.Popping && trigger.Popping) && DateTime.UtcNow < end;) await Task.Delay(15);
            Assert.True(near.Popping);
            Assert.True(trigger.Popping);
            await Task.Delay(BubbleOverlay.ChainHopMs * 3);
            Assert.False(beyond.Popping);   // the trigger's own pop sweeps nothing
            Assert.False(plain.Popping);
            Assert.False(far.Popping);
            Assert.False(tease.Popping);   // the Tease never chains
        }
        finally
        {
            foreach (var s in strays) BubbleOverlay.Field.Bubbles.Remove(s);
            ChaosRunHost.ForceShutdown(); ChaosRunHost.RunCue = cue;
            CoreSettings.Current.ChaosAnnouncerEnabled = announcer;
            FreshMeta();
        }
    });

    // WPF BubbleService.cs:1781-1796 + Bubble.Pop :4823-4891: the player's ripple reaches a dashboard trigger bubble like any
    // spec'd bubble, and its pop is the trigger's own benign pop (5 XP from the ambient bucket), never a chaos treat the run
    // scores; a paused run (:4839) swallows that pop too.
    [Fact]
    public Task A_sweep_pops_a_trigger_bubble_as_its_own_pop() => InRun(state =>
    {
        var trigger = new AmbientBubble { AmbientTrigger = true, Size = 120, X = 400, Y = 400, Spec = new EffectBubbleSpec { VariantId = "pink" } };
        BubbleOverlay.Field.Bubbles.Add(trigger);
        try
        {
            var score = state.Score;
            var c = BubbleOverlay.CenterPx(trigger);
            BubbleOverlay.HoldChaos(true);
            BubbleOverlay.PopChaos(trigger);
            BubbleOverlay.Pop(trigger);
            Assert.False(trigger.Popping);   // held: swallowed
            BubbleOverlay.HoldChaos(false);
            BubbleOverlay.TriggerPlayerRipple(c, 200, 100);
            for (int i = 0; i < 6 && !trigger.Popping; i++) BubbleOverlay.StepPlayerRipples();
            Assert.True(trigger.Popping);
            Assert.Equal(score, state.Score);   // the run never scored it as a chaos treat
        }
        finally { BubbleOverlay.Field.Bubbles.Remove(trigger); }
    });

    // WPF BubbleLayer.cs:371-376 (the Echo's ghost ring) and BubbleService.cs:5300-5340 (the verb pill), drawn by the
    // overlay. CCP_Q7_PROOF=<dir> also writes the frame there for a human look.
    [Fact]
    public Task Echo_ring_and_verb_pill_draw() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup(); FreshMeta();
        var window = new BubbleOverlayWindow(0, new PixelRect(0, 0, 520, 360), 1) { Width = 520, Height = 360 }; window.Show();
        var echo = AmbientBubble.SpawnChaos(new Random(1), 0, 0, 0, 520, 360, 1, ChaosBubbleVariants.BuildEcho(0.5));
        var live = AmbientBubble.SpawnChaos(new Random(2), 0, 0, 0, 520, 360, 1, Live("spiral"));
        echo.X = 40; echo.Y = 60; echo.Angle = 0; live.X = 290; live.Y = 60; live.Angle = 0;
        BubbleOverlay.Field.Bubbles.Add(echo); BubbleOverlay.Field.Bubbles.Add(live);
        try
        {
            Assert.Equal("hold fully or it splits", BubbleOverlay.HintText(echo));
            Assert.Equal("hold to snap", BubbleOverlay.HintText(live));
            window.Sync(); Dispatcher.UIThread.RunJobs();
            using var frame = window.CaptureRenderedFrame()!;
            var dir = Environment.GetEnvironmentVariable("CCP_Q7_PROOF");
            if (!string.IsNullOrEmpty(dir)) { System.IO.Directory.CreateDirectory(dir); frame.Save(System.IO.Path.Combine(dir, "echo-ring-and-verb-pills.png")); }
            Assert.Equal(new PixelSize(520, 360), frame.PixelSize);
        }
        finally { BubbleOverlay.Field.Bubbles.Remove(echo); BubbleOverlay.Field.Bubbles.Remove(live); window.Close(); FreshMeta(); }
        return Task.CompletedTask;
    });

    // WPF ChaosModeService.cs:883-927, :1223.
    [Fact]
    public void Perf_governor_degrades_at_once_and_eases_back()
    {
        var g = new ChaosPerfGovernor();
        g.OnFrameGap(45); g.OnFrameGap(30);
        Assert.False(g.Tick()); Assert.Equal(1.0, g.Backoff);   // one stray hitch changes nothing
        g.Reset();
        for (int i = 0; i < 2; i++) g.OnFrameGap(130);          // two real stalls: score 6
        Assert.True(g.Tick()); Assert.Equal(1.5, g.Backoff);
        for (int i = 0; i < 3; i++) g.OnFrameGap(200);
        Assert.True(g.Tick()); Assert.Equal(2.0, g.Backoff);
        int ticks = 0;
        while (g.Backoff > 1.0 && ticks < 500) { g.Tick(); ticks++; }
        Assert.InRange(ticks, 20, 120);
        Assert.Equal(ChaosFieldMath.SpawnIntervalMs(0.5, 1, 1) * 2, ChaosFieldMath.SpawnIntervalMs(0.5, 1, 1, 1, 2.0), 3);
    }
}
