using System;
using System.Collections.Generic;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>WPF Bubble's live fuse, hold-to-defuse channel and detonation (BubbleService.cs
/// :4147-4212, OnPlayerPress :4448, TickChannel :4515) and ChaosModeService OnDefused/OnDetonated's
/// state change, on Core's stepped AmbientBubble.</summary>
public class ChaosLiveBubbleTests
{
    private static EffectBubbleSpec Live(int fuseMs) => new()
        { VariantId = "pink", IsLive = true, FuseMs = fuseMs, SizePx = 200, Payload = new FlashPayload { Strength = 50 } };

    private static (AmbientBubbleField F, AmbientBubble B, List<string> Log) Field(EffectBubbleSpec spec)
    {
        var t = DateTime.UnixEpoch;
        var f = new AmbientBubbleField { Clock = () => t = t.AddMilliseconds(32) };   // 32 ms of wall time a read
        var b = AmbientBubble.SpawnChaos(new Random(1), 0, 0, 0, 1920, 1080, 1, spec);
        f.Bubbles.Add(b);
        var log = new List<string>();
        f.ChaosDetonated = x => log.Add("det:" + (x.BrokenReason ?? "fuse"));
        f.ChaosDefused = x => log.Add(x.DefusedViaChannel ? "snap:held" : "snap:swept");
        return (f, b, log);
    }

    [Fact]
    public void Rain_enters_above_the_screen_moves_down_and_leaves_at_the_bottom()
    {
        // A long treat life keeps rot (WPF BubbleService.cs:3239-3252) out of this motion check.
        var spec = new EffectBubbleSpec { VariantId = "flash", SizePx = 150, Motion = ChaosMotion.RainDown, TreatLifeMs = 10000000 };
        var field = new AmbientBubbleField();
        var bubble = AmbientBubble.SpawnChaos(new Random(2), 0, 0, 0, 1920, 1080, 1, spec, ChaosMotion.RainDown);
        field.Bubbles.Add(bubble);
        Assert.Equal(-150, bubble.Y);
        field.Step();
        Assert.True(bubble.Y > -150);
        int missed = 0;
        for (int i = 0; i < 100_000 && field.Bubbles.Count > 0; i++) missed += field.Step();
        Assert.Equal(1, missed);
        Assert.Empty(field.Bubbles);
    }

    [Fact]
    public void The_fuse_burns_32ms_a_step_at_the_field_pace_and_fuse_out_detonates_once()
    {
        var (f, b, log) = Field(Live(320));
        for (int i = 0; i < 12; i++) f.Step();   // WPF 32 x ts, ts = FIELD_PACE 0.8: 25.6 ms a step, 320 ms lasts 13
        Assert.Empty(log);
        f.Step();
        Assert.Equal(new[] { "det:fuse" }, log);
        Assert.True(b.Popping);
        for (int i = 0; i < 60; i++) f.Step();   // the burst plays out, no second report
        Assert.Single(log);
        Assert.Empty(f.Bubbles);
    }

    [Fact]
    public void A_live_that_escapes_detonates_and_a_treat_that_escapes_is_a_miss()
    {
        var (f, _, log) = Field(Live(int.MaxValue));
        int misses = 0;
        for (int i = 0; i < 100_000 && f.Bubbles.Count > 0; i++) misses += f.Step();
        Assert.Equal(("det:fuse", 1, 0), (log[0], log.Count, misses));

        var (g, _, log2) = Field(new EffectBubbleSpec { VariantId = "flash", SizePx = 200, TreatLifeMs = 10000000 });
        misses = 0;
        for (int i = 0; i < 100_000 && g.Bubbles.Count > 0; i++) misses += g.Step();
        Assert.Equal((0, 1), (log2.Count, misses));
    }

    [Fact]
    public void Expiry_copy_is_present_and_formattable_in_every_language()
    {
        string[] keys = { "chaos_expiry_label", "chaos_expiry_halved", "chaos_expiry_gone",
            "chaos_expiry_name_lucky", "chaos_expiry_name_flash", "chaos_expiry_name_subliminal",
            "chaos_expiry_name_pink", "chaos_expiry_name_spiral", "chaos_expiry_name_braindrain", "chaos_expiry_name_gif" };
        foreach (var language in ConditioningControlPanel.Localization.LocalizationManager.AvailableLanguages)
        {
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, "Localization", "Languages", language.Code + ".json");
            var json = Newtonsoft.Json.Linq.JObject.Parse(System.IO.File.ReadAllText(path));
            foreach (var key in keys) Assert.False(string.IsNullOrWhiteSpace((string?)json[key]), $"{language.Code}: {key}");
            string halved = (string)json["chaos_expiry_halved"]!;
            string gone = (string)json["chaos_expiry_gone"]!;
            Assert.Contains("NAME", string.Format(halved, "NAME", 42));
            Assert.Contains("42", string.Format(halved, "NAME", 42));
            Assert.Contains("NAME", string.Format(gone, "NAME"));
        }
    }

    [Fact]
    public void Treat_rot_waits_for_its_lifetime_pauses_and_dissolves_once()
    {
        var (f, b, _) = Field(new EffectBubbleSpec { SizePx = 200, TreatLifeMs = 320 });
        int expired = 0;
        f.ChaosTreatExpired = x => { Assert.Same(b, x); expired++; };
        for (int i = 0; i < 12; i++) f.Step();   // 12.8 ms left at 25.6 a step
        f.HoldChaos = true;
        for (int i = 0; i < 20; i++) f.Step();
        Assert.Equal(0, expired);
        f.HoldChaos = false;
        f.Step();
        Assert.Equal(1, expired);
        Assert.True(b.Popping);
        double oldScale = b.Scale, oldAngle = b.Angle;
        f.Step();
        Assert.True(b.Scale < oldScale);
        Assert.Equal(oldAngle, b.Angle);
        for (int i = 0; i < 30; i++) f.Step();
        Assert.Equal(1, expired);
        Assert.Empty(f.Bubbles);
    }

    [Fact]
    public void Special_pickups_and_hazards_do_not_rot()
    {
        var specs = new[] {
            new EffectBubbleSpec { IsHeart = true }, new EffectBubbleSpec { IsDroplet = true },
            new EffectBubbleSpec { IsEscort = true }, new EffectBubbleSpec { IsTease = true },
            new EffectBubbleSpec { IsBrittle = true }, new EffectBubbleSpec { IsFreeze = true },
            new EffectBubbleSpec { IsDarter = true }
        };
        foreach (var spec in specs)
        {
            var (f, b, _) = Field(spec);
            int expired = 0;
            f.ChaosTreatExpired = _ => expired++;
            for (int i = 0; i < 160; i++) f.Step();
            // The escort, tease and brittle may still end on their own trunk rules; they never rot.
            Assert.Equal(0, expired);
        }
    }

    [Fact]
    public void A_full_hold_snaps_with_the_bubble_pinned_and_the_fuse_paused()
    {
        var (f, b, log) = Field(Live(5000));
        for (int i = 0; i < 5; i++) f.Step();
        double fuse = b.FuseRemainingMs, x = b.X, y = b.Y;
        f.PressLive(b, canChannel: true, b.CenterX, b.CenterY);
        Assert.True(b.Channeling);
        for (int i = 0; i < 31; i++) f.Step();   // 31 x 32 ms < DEFUSE_HOLD_MS
        Assert.Equal((fuse, x, y, 0), (b.FuseRemainingMs, b.X, b.Y, log.Count));
        Assert.True(b.ChannelScale < 1);
        f.Step();
        Assert.Equal(new[] { "snap:held" }, log);
        Assert.Equal(fuse / 1000.0, b.DefuseJudgeFuseSec, 6);
        Assert.True(b.Deflating);
    }

    [Theory]
    [InlineData(2, false, true, "det:click")]     // let go under CLICK_THRESHOLD_MS
    [InlineData(10, false, true, "det:release")]  // let go later
    [InlineData(10, true, false, "det:release")]  // the cursor strayed off the bubble
    public void A_broken_hold_detonates_with_its_reason(int steps, bool held, bool onBubble, string expected)
    {
        var (f, b, log) = Field(Live(5000));
        f.PressLive(b, canChannel: true, b.CenterX, b.CenterY);
        for (int i = 0; i < steps; i++) f.Step();
        f.Held = held;
        if (!onBubble) f.CursorX = b.X - 500;
        f.Step();
        Assert.Equal(new[] { expected }, log);
    }

    /// <summary>WPF TickChannel (:4531) measures the hold on the wall clock: one late step after a
    /// full second snaps it, however few steps ran.</summary>
    [Fact]
    public void The_hold_is_wall_time_not_steps()
    {
        var (f, b, log) = Field(Live(5000));
        var t = DateTime.UnixEpoch;
        f.Clock = () => t;
        f.PressLive(b, canChannel: true, b.CenterX, b.CenterY);
        t = t.AddMilliseconds(ChaosTuning.DEFUSE_HOLD_MS - 1);
        f.Step();
        Assert.Empty(log);
        t = t.AddMilliseconds(1);
        f.Step();
        Assert.Equal(new[] { "snap:held" }, log);
    }

    [Fact]
    public void No_focus_triggers_in_the_grip_and_a_held_field_cancels_the_hold()
    {
        var (f, b, log) = Field(Live(5000));
        f.PressLive(b, canChannel: false, b.CenterX, b.CenterY);
        Assert.Equal(new[] { "det:nofocus" }, log);

        var (g, c, log2) = Field(Live(5000));
        g.PressLive(c, canChannel: true, c.CenterX, c.CenterY);
        g.HoldChaos = true;
        g.Step();
        Assert.False(c.Channeling);
        g.PressLive(c, canChannel: false, c.CenterX, c.CenterY);   // a held field swallows presses too
        Assert.False(c.Popping);
        Assert.Empty(log2);
    }

    [Fact]
    public void DefuseAllLive_snaps_only_the_lives()
    {
        var (f, b, log) = Field(Live(5000));
        var treat = AmbientBubble.SpawnChaos(new Random(2), 0, 0, 0, 1920, 1080, 1, new EffectBubbleSpec { SizePx = 150 });
        f.Bubbles.Add(treat);
        f.DefuseAllLive();
        Assert.Equal(new[] { "snap:swept" }, log);
        Assert.False(treat.Popping);
        Assert.Equal(b.FuseRemainingMs / 1000.0, b.DefuseJudgeFuseSec, 6);
    }

    private static ChaosRunState State() => new(new ChaosRunConfig { DurationSec = 60, WaveCount = 3 });

    [Fact]
    public void A_held_snap_pays_its_focus_cost_and_wpf_points()
    {
        var s = State();
        s.Focus = 100;
        double heat = s.Heat, focus = s.Focus;
        var spec = Live(5000);
        var (pts, lb, sb) = ChaosFieldMath.ApplyDefuse(s, spec, 3.0, viaChannel: true, free: false, 1.0, 1.0);
        double expected = ChaosRunEngine.BasePoints(spec.Strength) * s.TotalMult * s.BlindfoldPayMult;
        Assert.Equal((expected, 1.0, 1.0), (pts, lb, sb));
        Assert.Equal((1, 1, focus - ChaosTuning.DEFUSE_COST), (s.Defused, s.Combo, s.Focus));
        Assert.Equal(Math.Min(1.0, heat + 0.07), s.Heat, 6);
        Assert.Equal(expected, s.Score, 6);

        // A swept snap is free; Last Breath and a maxed Slowburner pay at the brink.
        s.LastBreathWindowSec = 0.5; s.LastBreathPayMult = 4; s.MaxedBoons.Add("slowburner");
        double f2 = s.Focus;
        var (pts2, lb2, sb2) = ChaosFieldMath.ApplyDefuse(s, spec, 0.4, viaChannel: false, free: false, 1.0, 1.0);
        Assert.Equal((4.0, 3.0, f2), (lb2, sb2, s.Focus));
        Assert.Equal(ChaosRunEngine.BasePoints(spec.Strength) * 12 * s.TotalMult, pts2, 6);   // TotalMult after the combo/heat bump
    }

    // WPF DefuseCostFor (ChaosModeService.cs:1922): a held Bound half costs DEFUSE_COST_BOUND.
    [Fact]
    public void A_held_bound_half_costs_half_a_defuse()
    {
        var s = State();
        s.Focus = 100;
        var (half, _) = ChaosBubbleVariants.BuildBoundPair(1);
        ChaosFieldMath.ApplyDefuse(s, half, 3.0, viaChannel: true, free: false, 1.0, 1.0);
        Assert.Equal(100 - ChaosTuning.DEFUSE_COST_BOUND, s.Focus);
        Assert.Equal(ChaosTuning.DEFUSE_COST_BOUND, ChaosFieldMath.DefuseCost(half));
    }

    [Fact]
    public void A_detonation_counts_then_the_cheapest_protection_pays()
    {
        var s = State();
        s.Shields = 1; s.CollarSaves = 1; s.Combo = 7; s.Heat = 0.5;
        Assert.Equal(ChaosFieldMath.Detonation.SnapChainHeld, ChaosFieldMath.ApplyDetonation(s, invulnerable: true));
        Assert.Equal((1, 1, 1, 7), (s.Detonated, s.EffectsFired, s.Shields, s.Combo));
        Assert.Equal(ChaosFieldMath.Detonation.ShieldAbsorbed, ChaosFieldMath.ApplyDetonation(s, false));
        Assert.Equal((0, 7), (s.Shields, s.Combo));
        Assert.Equal(0.3, s.Heat, 6);
        Assert.Equal(ChaosFieldMath.Detonation.CollarHeld, ChaosFieldMath.ApplyDetonation(s, false));
        Assert.Equal((0, 7), (s.CollarSaves, s.Combo));
        Assert.Equal(ChaosFieldMath.Detonation.Hit, ChaosFieldMath.ApplyDetonation(s, false));
        Assert.Equal((4, 0, 0.0), (s.Detonated, s.Combo, s.Heat));
    }

    /// <summary>WPF's three ring phases (BubbleService.cs:4166-4190): solid yellow while burning,
    /// a yellow/red alternation from RING_FLASH_FROM_MS, solid red with a pulsing opacity in the
    /// brink window; and the danger ramp (:4155) that speeds up the breathe in the last 1200 ms.</summary>
    [Fact]
    public void The_fuse_ring_burns_yellow_then_flashes_then_pulses_red_and_the_danger_ramps()
    {
        var (f, b, _) = Field(Live(5000));
        f.Step();
        Assert.Equal(0xFFFFD228u, b.FuseRingArgb);   // 255,210,40 at full opacity
        Assert.Equal(0, b.DangerFactor);

        b.FuseRemainingMs = 2000;   // flash window: red pole to yellow pole, opacity 0.8..1
        var greens = new HashSet<uint>();
        for (int i = 0; i < 20; i++)
        {
            f.Step();
            uint c = b.FuseRingArgb;
            Assert.Equal(255u, (c >> 16) & 0xFF);
            Assert.InRange((c >> 24) & 0xFF, 203u, 255u);
            greens.Add((c >> 8) & 0xFF);
        }
        Assert.True(greens.Count > 5, "the flash phase alternates");

        b.FuseRemainingMs = 600;   // brink: solid red, opacity pulses 0.65..1
        var alphas = new HashSet<uint>();
        for (int i = 0; i < 10; i++)
        {
            f.Step();
            uint c = b.FuseRingArgb;
            Assert.Equal(0xFF2D2Du, c & 0xFFFFFF);
            Assert.InRange(c >> 24, 165u, 255u);
            alphas.Add(c >> 24);
        }
        Assert.True(alphas.Count > 3, "the brink pulses");

        b.FuseRemainingMs = 600;
        Assert.Equal(0.5, b.DangerFactor, 6);   // half-way through the 1200 ms telegraph
        b.FuseRemainingMs = 1300;
        Assert.Equal(0, b.DangerFactor);
    }
}
