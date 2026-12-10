using System;
using System.Collections.Generic;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Core.Tests;

// WPF BubbleService ambient field: the daily XP bucket, FloatUp motion + pop burst, the
// allocation-free step, and the engine arming the field.
[Collection(SessionStatics.Name)]
public sealed class AmbientBubblesTests
{
    // WPF BubbleService.cs:3277-3286, ContainsPx :3023-3027 (restack b120, includes #3500).
    [Theory]
    [InlineData(false, 1.25, false, 250)]
    [InlineData(true, 1.25, true, 350)]
    [InlineData(false, 1.25, true, 250)]
    [InlineData(true, 4, true, 400)]
    [InlineData(true, 0.5, false, 200)]
    public void Chaos_hit_disc_samples_boon_and_live_magnet_without_growing_the_sprite(bool live, double scale, bool magnet, double expected)
    {
        var spec = new ConditioningControlPanel.Services.Chaos.EffectBubbleSpec { SizePx = 200, IsLive = live };
        var b = AmbientBubble.SpawnChaos(new Random(1), 0, 0, 0, 1920, 1080, 1, spec);
        b.ApplyChaosHitbox(scale, magnet);
        Assert.Equal(200, b.Size);
        Assert.Equal(expected, b.HitSize);
        Assert.True(b.Contains(b.CenterX + expected / 2, b.CenterY));
        Assert.False(b.Contains(b.CenterX + expected / 2 + 0.01, b.CenterY));
    }

    [Theory]
    [InlineData("darter")]
    [InlineData("freeze")]
    [InlineData("golden")]
    [InlineData("heart")]
    [InlineData("droplet")]
    [InlineData("prism")]
    [InlineData("escort")]
    [InlineData("tease")]
    [InlineData("brittle")]
    public void Precision_pickups_keep_the_natural_hit_disc(string kind)
    {
        var spec = new ConditioningControlPanel.Services.Chaos.EffectBubbleSpec {
            SizePx = 200, IsLive = true, IsDarter = kind == "darter", IsFreeze = kind == "freeze",
            IsGolden = kind == "golden", IsHeart = kind == "heart", IsDroplet = kind == "droplet",
            IsPrism = kind == "prism", IsEscort = kind == "escort", IsTease = kind == "tease", IsBrittle = kind == "brittle" };
        Assert.Equal(200, AmbientBubble.ChaosHitSize(spec, 200, 2, true));
        var b = AmbientBubble.SpawnChaos(new Random(1), 0, 0, 0, 1920, 1080, 1, spec);
        b.ApplyChaosHitbox(2, true);
        Assert.Equal(200, b.HitSize);
        Assert.False(b.Contains(b.CenterX + 101, b.CenterY));
    }

    [Theory]
    [InlineData(500, 300, 1.0)]
    [InlineData(-1500, 400, 1.5)]
    [InlineData(2200, -200, 2.0)]
    public void Chaos_pinned_spawn_centres_on_physical_point(double x, double y, double scale)
    {
        var spec = ConditioningControlPanel.Services.Chaos.ChaosBubbleVariants.BuildDarter(1, false, x, y);
        var b = AmbientBubble.SpawnChaos(new Random(7), 0, 0, 0, 1920, 1080, scale, spec);
        Assert.Equal(x / scale, b.CenterX, 8);
        Assert.Equal(y / scale, b.CenterY, 8);
        b.Step();
        Assert.InRange(Math.Abs(b.X - (x / scale - b.Size / 2)), 0, 45);
    }

    [Fact]
    public void Unpinned_chaos_spawn_still_starts_at_bottom()
    {
        var spec = ConditioningControlPanel.Services.Chaos.ChaosBubbleVariants.BuildDarter(1);
        var b = AmbientBubble.SpawnChaos(new Random(7), 0, 100, 200, 1920, 1080, 2, spec);
        Assert.Equal(640, b.Y);
    }

    private static AmbientBubble Darter(EffectBubbleSpec spec) => AmbientBubble.SpawnChaos(new Random(7), 0, 0, 0, 1920, 1080, 1, spec, ChaosMotion.RoamBounce);

    [Fact]
    public void Darter_holds_then_moves_at_its_fixed_speed_and_expires()
    {
        var b = Darter(new EffectBubbleSpec { IsDarter = true, SizePx = 72, TelegraphMs = 64, LifetimeMs = 160, DarterSpeed = 9 });
        double x = b.X, y = b.Y;
        Assert.Equal(AmbientBubble.Result.Alive, b.Step()); Assert.Equal(AmbientBubble.Result.Alive, b.Step());
        Assert.Equal(x, b.X); Assert.Equal(y, b.Y);
        Assert.Equal(AmbientBubble.Result.Alive, b.Step());
        Assert.Equal(9 * ChaosTuning.FIELD_PACE, Math.Sqrt(Math.Pow(b.X - x, 2) + Math.Pow(b.Y - y, 2)), 8);   // WPF _vx * ts, ts = 0.8
        for (int i = 0; i < 3; i++) Assert.Equal(AmbientBubble.Result.Alive, b.Step());   // life burns 32 x 0.8 a step: 160 ms lasts 7
        Assert.Equal(AmbientBubble.Result.Done, b.Step());
    }

    [Fact]
    public void Darter_reflects_three_times_then_leaves_without_a_miss()
    {
        var b = Darter(new EffectBubbleSpec { IsDarter = true, SizePx = 72, LifetimeMs = 8000, DarterSpeed = 9 });
        for (int i = 0; i < 3; i++)
        {
            b.X = 2000;
            Assert.Equal(AmbientBubble.Result.Alive, b.Step());
            Assert.Equal(1920 - 72, b.X);
        }
        b.X = 2200; Assert.Equal(AmbientBubble.Result.Done, b.Step());
    }

    [Fact]
    public void Darter_telegraph_throbs_bounces_and_sweeper_smack_redirects_with_cooldown()
    {
        var spec = new EffectBubbleSpec { IsDarter = true, IsSweeper = true, SizePx = 72, TelegraphMs = 64, LifetimeMs = 8000, DarterSpeed = 9 };
        AmbientBubble a = Darter(spec), b = Darter(spec), c = Darter(spec);
        Assert.Equal(1, a.TelegraphFraction); Assert.True(a.Spanked);
        a.Step(); Assert.Equal(.5, a.TelegraphFraction); Assert.NotEqual(1, a.DrawScale);
        b.Step(); c.Step(); a.Step(); b.Step(); c.Step(); Assert.Equal(0, a.TelegraphFraction);
        a.X = b.X = c.X = 2000; a.Step(); b.Step(); c.Step(); a.Step(); b.Step(); c.Step();
        Assert.True(a.DrawScale > 1.1); // wall punch survives into the next frame
        a.Spank(new Random(2), 3); c.Spank(new Random(2), 3);
        Assert.Equal(1, a.SpankGrowth); // born spanked, no growth
        a.Spank(new Random(3), 3); // guarded for 250 ms
        a.X = b.X = c.X = 900; a.Y = b.Y = c.Y = 500;
        a.Step(); b.Step(); c.Step();
        Assert.True(Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) > .01);
        Assert.Equal(c.X, a.X, 8); Assert.Equal(c.Y, a.Y, 8);
        var plain = Darter(new EffectBubbleSpec { IsDarter = true, SizePx = 72, LifetimeMs = 8000, DarterSpeed = 9 });
        plain.Spank(new Random(2), 1.5); Assert.True(plain.Spanked); Assert.Equal(1.5, plain.SpankGrowth);
        for (int i = 0; i < 8; i++) plain.Step();
        plain.Spank(new Random(3), 3); Assert.Equal(1.5, plain.SpankGrowth);
    }

    [Fact]
    public void Pull_turns_a_rabbit_at_most_0065_rad_and_a_caught_rabbit_bursts_slow_and_big()
    {
        var b = Darter(new EffectBubbleSpec { IsDarter = true, SizePx = 72, LifetimeMs = 8000, DarterSpeed = 9 });
        b.Step(); double x = b.X, y = b.Y, heading = Math.Atan2(b.Y - y, b.X - x);
        b.Step(); heading = Math.Atan2(b.Y - y, b.X - x); x = b.X; y = b.Y;
        b.SteerToward(b.CenterX - 500 * Math.Cos(heading), b.CenterY - 500 * Math.Sin(heading), 1);
        b.Step();
        Assert.Equal(0.065 * ChaosTuning.FIELD_PACE, Math.Abs(Math.IEEERemainder(Math.Atan2(b.Y - y, b.X - x) - heading, 2 * Math.PI)), 6);
        Assert.Equal(9 * ChaosTuning.FIELD_PACE, Math.Sqrt(Math.Pow(b.X - x, 2) + Math.Pow(b.Y - y, 2)), 6);
        b.Popping = true; double scale = b.Scale; b.Step();
        Assert.Equal(scale + 0.07, b.Scale, 6); Assert.Equal(0.97, b.Fade, 6);
    }

    [Theory]
    [InlineData(false, false, false, false, 0)]
    [InlineData(true, false, true, false, 8)]
    [InlineData(true, false, false, false, 0)]
    [InlineData(false, true, false, false, 16)]
    [InlineData(false, true, true, true, 0)]
    [InlineData(true, true, true, true, 8)]
    public void Pop_particles_follow_skill_glow_and_paid_lucky_rules(bool boost, bool lucky, bool glow, bool dry, int count)
    {
        // WPF BubbleService.cs:1105-1108, :4430-4472.
        var s = new AppSettings { FlashGlowEnabled = glow };
        if (boost) s.UnlockedSkills.Add("sparkle_boost_1");
        if (lucky) s.UnlockedSkills.Add("lucky_bubbles");
        if (dry) AmbientBubbleXp.Take(s, AmbientBubbleXp.DailyXpCap);
        var field = new AmbientBubbleField(new LuckyRandom());
        var b = new AmbientBubble { Size = 100 };
        field.Pop(b, s);
        Assert.Equal(count, b.Sparkles.Length);
        Assert.Equal(lucky && !dry, b.Lucky);
        var particles = b.Sparkles;
        field.Pop(b, s);
        Assert.Same(particles, b.Sparkles); // repeat input must not restart the burst
        foreach (var sp in particles)
        {
            Assert.Equal(50, sp.X);
            Assert.Equal(50, sp.Y);
            Assert.Equal(1, sp.Alpha);
            Assert.Equal(2.04, Math.Sqrt(sp.VelX * sp.VelX + sp.VelY * sp.VelY), 8);
            Assert.Equal(b.Lucky ? 4.04 : 3.03, sp.Size, 8);
        }
        b.Step();
        for (var i = 0; i < particles.Length; i++)
        {
            var sp = particles[i];
            Assert.Equal(50 + sp.VelX, sp.X, 8);
            Assert.Equal(50 + sp.VelY - 0.15, sp.Y, 8);
            Assert.Equal(b.Lucky ? 0.96 : 0.94, sp.Alpha, 8);
        }
        field.Bubbles.Add(b);
        for (var i = 0; i < 24; i++) field.Step();
        Assert.Empty(field.Bubbles); // particles cannot keep a completed bubble alive
    }

    [Fact]
    public void Perk_effects_off_pops_plain_but_still_pays_the_lucky_roll()
    {
        // WPF BubbleService.cs:1108-1111 (owner 2026-11-05): no gold glow or sparkle burst.
        var s = new AppSettings { FlashGlowEnabled = true, PerkEffects = PerkEffectsMode.Off };
        s.UnlockedSkills.Add("sparkle_boost_1");
        s.UnlockedSkills.Add("lucky_bubbles");
        var field = new AmbientBubbleField(new LuckyRandom());
        var b = new AmbientBubble { Size = 100 };
        Assert.Equal(100, field.Pop(b, s));
        Assert.Empty(b.Sparkles);
    }

    private sealed class LuckyRandom : Random
    {
        public override double NextDouble() => 0.01; // force a lucky roll without a probabilistic test
    }

    [Fact]
    public void Bucket_pays_up_to_300_a_day_then_the_remainder_then_nothing()
    {
        var s = new AppSettings { AmbientBubbleXpDayKey = "2000-01-01", AmbientBubbleXpPaidToday = 999 };
        Assert.Equal(0, AmbientBubbleXp.PaidToday(s));          // stale day reads 0, untouched
        Assert.Equal(999, s.AmbientBubbleXpPaidToday);
        Assert.Equal(5, AmbientBubbleXp.Take(s, 5));            // rollover on first pop
        Assert.Equal(5, AmbientBubbleXp.PaidToday(s));
        s.AmbientBubbleXpPaidToday = 290;
        Assert.Equal(10, AmbientBubbleXp.Take(s, 100));         // lucky near the ceiling pays the remainder
        Assert.Equal(0, AmbientBubbleXp.Take(s, 5));
        Assert.Equal(0, AmbientBubbleXp.RemainingToday(s));
    }

    [Fact]
    public void Bubble_floats_up_off_screen_and_a_pop_bursts_out_in_16_steps()
    {
        var s = new AppSettings();
        var f = new AmbientBubbleField();
        var b = AmbientBubble.Spawn(new Random(1), 0, 0, 0, 1920, 1080, 1, s, null, true, MotionLevel.Full);
        Assert.Equal(1080, b.Y);                                // WPF: starts at the bottom
        Assert.InRange(b.Size, BubbleSizing.BaseMinDip, BubbleSizing.BaseMaxDip);
        f.Bubbles.Add(b);
        var y = b.Y;
        f.Step();
        Assert.InRange(y - b.Y, 0.8, 1.6);                      // WPF _speed 1..2 x ts (FIELD_PACE 0.8) a step
        var missed = 0;
        for (var i = 0; i < 2000 && f.Bubbles.Count > 0; i++) missed += f.Step();
        Assert.Equal(1, missed);                                // left through the top

        var p = AmbientBubble.Spawn(new Random(2), 0, 0, 0, 1920, 1080, 1, s, null, true, MotionLevel.Full);
        f.Bubbles.Add(p);
        Assert.Equal(5, f.Pop(p, s));
        Assert.Equal(0, f.Pop(p, s));                           // never twice
        var steps = 0;
        while (f.Bubbles.Count > 0) { Assert.Equal(0, f.Step()); steps++; }
        Assert.Equal(16, steps);                                // fade 0.066 a step
        Assert.True(p.Scale > 1.6);
    }

    [Fact]
    public void Only_a_plain_bubble_leaving_raises_the_ambient_miss()
    {
        var f = new AmbientBubbleField();
        var raised = new List<AmbientBubble>();
        f.AmbientMissed = raised.Add;
        var plain = new AmbientBubble { Y = -1000, Size = 100 };
        f.Bubbles.Add(plain);
        f.Bubbles.Add(new AmbientBubble { Y = -1000, Size = 100, Spec = new ConditioningControlPanel.Services.Chaos.EffectBubbleSpec() });
        Assert.Equal(2, f.Step());                              // the chaos run's count is unchanged
        Assert.Equal(new[] { plain }, raised);                  // WPF BubbleService.cs:4458: if (_spec == null) _onMiss
        Assert.Empty(f.Bubbles);
    }

    [Fact]
    public void Step_and_hit_test_allocate_nothing_with_a_full_field()
    {
        var s = new AppSettings();
        var f = new AmbientBubbleField();
        var r = new Random(3);
        f.HostLatched = true;   // the ambient game latched the shared host (WPF MAX_BUBBLES_HOST)
        while (f.CanSpawn()) f.Bubbles.Add(AmbientBubble.Spawn(r, 0, 0, 0, 1920, 50000, 1, s, null, true, MotionLevel.Full));
        Assert.Equal(40, f.Bubbles.Count);
        f.Step();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++) { f.Step(); f.HitTest(0, 500, 500); }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void Freeze_visuals_pulse_and_shudder_only_chaos_bubbles_then_clear()
    {
        var field = new AmbientBubbleField(new Random(7)) { FreezeChaos = true, FreezeVibrateRemainingMs = 200 };
        var chaos = new AmbientBubble { X = 100, Y = 200, Size = 100, Spec = new ConditioningControlPanel.Services.Chaos.EffectBubbleSpec() };
        var ambient = new AmbientBubble { X = 300, Y = 200, Size = 100 };
        field.Bubbles.Add(chaos);
        field.Bubbles.Add(ambient);
        double initialAura = field.FreezeAuraOpacity;
        field.Step();
        Assert.NotEqual(initialAura, field.FreezeAuraOpacity);
        Assert.InRange(field.FreezeAuraOpacity, 0.025, 0.2);
        Assert.NotEqual(0, chaos.FreezeOffsetX);
        Assert.InRange(chaos.FreezeOffsetX, -4, 4);
        Assert.InRange(chaos.FreezeOffsetY, -4, 4);
        Assert.Equal(0, ambient.FreezeOffsetX);
        Assert.True(chaos.Contains(chaos.CenterX, chaos.CenterY));
        for (int i = 0; i < 7; i++) field.Step();
        Assert.Equal(0, field.FreezeVibrateRemainingMs);
        Assert.Equal(0, chaos.FreezeOffsetX);
        Assert.Equal(0, chaos.FreezeOffsetY);
        Assert.True(field.FreezeAuraOpacity > 0);
        field.FreezeVibrateRemainingMs = 200;
        field.Step();
        field.FreezeChaos = false;
        field.ClearFreezeVisuals();
        Assert.Equal(0, field.FreezeAuraOpacity);
        Assert.Equal(0, field.FreezeVibrateRemainingMs);
        Assert.Equal(0, chaos.FreezeOffsetX);
        Assert.Equal(0, chaos.FreezeOffsetY);
    }

    [Fact]
    public void Engine_arms_bubbles_by_the_saved_flag_and_applies_them_live()
    {
        var s = CoreSettings.Current;
        int start = 0, stop = 0;
        CoreBubbles.StartAction = () => start++;
        CoreBubbles.StopAction = () => stop++;
        try
        {
            s.BubblesEnabled = true;
            CoreEngine.Start();
            Assert.Equal(1, start);
            CoreEngine.ApplyLive("bubbles", false);
            Assert.Equal(1, stop);
            CoreEngine.Stop();
            Assert.Equal(2, stop);
            CoreEngine.ApplyLive("bubbles", true);                // stopped: nothing
            Assert.Equal(1, start);
        }
        finally { CoreEngine.Stop(); CoreBubbles.StartAction = CoreBubbles.StopAction = null; s.BubblesEnabled = false; }
    }
}
