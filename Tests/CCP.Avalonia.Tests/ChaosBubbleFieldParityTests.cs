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
        Assert.Equal(502, b.X, 3);
        b.ApplyCursorPull(2, b.X + b.Size / 2 + 10, cy, 1);   // inside the 30 DIP dead zone
        Assert.Equal(502, b.X, 3);
        b.ApplyCursorPull(-4, b.X + b.Size / 2 + 130, cy, 1);   // flee at half the radius: half the step
        Assert.Equal(500, b.X, 3);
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
        echo.Popping = true;
        int before = BubbleOverlay.ChaosCount, fired = state.EffectsFired, det = state.Detonated;
        ChaosRunHost.OnDetonated(echo);
        Assert.Equal(before + 2, BubbleOverlay.ChaosCount);
        Assert.Equal(fired, state.EffectsFired);
        Assert.Equal(det + 1, state.Detonated);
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
        Assert.Equal("chaos_hint_live", BubbleOverlay.HintKey(live));
        Assert.Equal("chaos_hint_treat", BubbleOverlay.HintKey(treat));
        Assert.Equal("chaos_hint_golden", BubbleOverlay.HintKey(golden));
        BubbleOverlay.Press(treat, treat.CenterX, treat.CenterY);   // a click pop of a treat teaches "treat:pink"
        Assert.Contains("treat:pink", ChaosMeta.State.BubbleHintsLearned);
        var second = BubbleOverlay.SpawnChaos(new EffectBubbleSpec { VariantId = "pink", SizePx = 140, Payload = new FlashPayload() });
        Assert.Null(BubbleOverlay.HintKey(second));
        Assert.Equal("chaos_hint_live", BubbleOverlay.HintKey(live));   // a live learns on the completed hold, not a click
        ChaosVerbHints.MarkLearned("live:pink");
        Assert.Null(BubbleOverlay.HintKey(live));
        state.SpankerActive = true;
        var rabbit = BubbleOverlay.SpawnChaos(new EffectBubbleSpec { IsDarter = true, SizePx = 90, Payload = new FlashPayload() });
        Assert.Null(BubbleOverlay.HintKey(rabbit));
        Assert.Null(ChaosVerbHints.KeyFor(new EffectBubbleSpec { IsSweeper = true, IsDarter = true }));
        Assert.Equal("chaos_hint_escort", ChaosVerbHints.TextKeyFor(new EffectBubbleSpec { IsEscort = true }));
        Assert.Equal("chaos_hint_chaperone_live", ChaosVerbHints.TextKeyFor(new EffectBubbleSpec { IsChaperoneLive = true, IsLive = true }));
    });

    [Fact]
    public void Every_verb_pill_key_is_in_every_language()
    {
        var specs = new[]
        {
            new EffectBubbleSpec { IsDarter = true }, new EffectBubbleSpec { IsFreeze = true }, new EffectBubbleSpec { IsTease = true },
            new EffectBubbleSpec { IsBrittle = true }, new EffectBubbleSpec { IsEscort = true }, new EffectBubbleSpec { IsChaperoneLive = true, IsLive = true },
            new EffectBubbleSpec { IsEcho = true, IsLive = true }, new EffectBubbleSpec { IsBoundHalf = true, IsLive = true },
            new EffectBubbleSpec { IsGolden = true }, new EffectBubbleSpec { IsHeart = true }, new EffectBubbleSpec { IsDroplet = true },
            new EffectBubbleSpec { IsPrism = true }, new EffectBubbleSpec { PayMult = 3 }, new EffectBubbleSpec { VariantId = "pink", IsLive = true },
            new EffectBubbleSpec { VariantId = "pink" },
        };
        var dir = System.IO.Path.Combine(AppContext.BaseDirectory, "Localization", "Languages");
        if (!System.IO.Directory.Exists(dir)) dir = FindLanguages();
        var files = System.IO.Directory.GetFiles(dir, "*.json");
        Assert.Equal(10, files.Length);
        foreach (var f in files)
        {
            var text = System.IO.File.ReadAllText(f);
            foreach (var s in specs) Assert.Contains($"\"{ChaosVerbHints.TextKeyFor(s)}\":", text);
            foreach (var k in new[] { "chaos_echo_title", "chaos_echo_hint", "chaos_echo_event", "chaos_echo_split_event" })
                Assert.Contains($"\"{k}\":", text);
        }
    }

    // WPF BubbleService.cs:1997-2020 (Poppers): an overlapping neighbour pops one hop later; off at reach 1.
    [Fact]
    public Task Chain_reaction_pops_the_overlapping_cluster() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup(); FreshMeta();
        var (cue, announcer) = (ChaosRunHost.RunCue, CoreSettings.Current.ChaosAnnouncerEnabled);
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
            var b2 = Treat(300);
            BubbleOverlay.PopChaos(b2);
            Assert.False(near.Popping);   // the hop is staggered
            for (var end = DateTime.UtcNow.AddSeconds(3); !near.Popping && DateTime.UtcNow < end;) await Task.Delay(15);
            Assert.True(near.Popping);
            Assert.False(far.Popping);
            Assert.False(tease.Popping);   // the Tease never chains
        }
        finally
        {
            ChaosRunHost.ForceShutdown(); ChaosRunHost.RunCue = cue;
            CoreSettings.Current.ChaosAnnouncerEnabled = announcer;
            FreshMeta();
        }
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
            Assert.Equal("chaos_hint_echo", BubbleOverlay.HintKey(echo));
            Assert.Equal("chaos_hint_live", BubbleOverlay.HintKey(live));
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

    private static string FindLanguages()
    {
        var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !System.IO.Directory.Exists(System.IO.Path.Combine(d.FullName, "CCP.Core", "Localization", "Languages"))) d = d.Parent;
        return System.IO.Path.Combine(d!.FullName, "CCP.Core", "Localization", "Languages");
    }
}
