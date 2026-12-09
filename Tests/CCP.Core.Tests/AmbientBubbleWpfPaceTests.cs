using System;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Audit c8 items 1-3, 6, 7 and audit c11 item 2: the field pace, the treat clock, the deflate and the
/// hold pin of Core's AmbientBubble pinned against WPF Bubble (Services/BubbleService.cs) numbers.</summary>
public class AmbientBubbleWpfPaceTests
{
    private const double Pace = 0.8;   // WPF ChaosTuning.FIELD_PACE

    // WPF Bubble.TimeScale (BubbleService.cs:2639-2640): (spec != null ? timeScaleFn() : 1) * FIELD_PACE, and an
    // ambient trigger is built without a timeScaleFn, so it reads 1 * FIELD_PACE.
    [Theory]
    [InlineData(false, false, 0.5, 0.8)]
    [InlineData(true, true, 0.5, 0.8)]
    [InlineData(true, false, 1.0, 0.8)]
    [InlineData(true, false, 0.5, 0.4)]
    [InlineData(true, false, 0.0, 0.0)]
    public void Time_scale_is_wpfs_formula(bool spec, bool trigger, double chaosScale, double expected)
    {
        var b = new AmbientBubble { Spec = spec ? new EffectBubbleSpec { VariantId = "pink" } : null, AmbientTrigger = trigger };
        Assert.Equal(expected, b.TimeScaleFor(chaosScale), 10);
    }

    [Fact]
    public void Chaos_field_gets_the_pace_once()
    {
        // The Tease had FIELD_PACE written in by hand; now every chaos bubble reads it through ts, so the Tease
        // must still burn its life at 32 x 0.8 x slow-mo a step, not 32 x 0.8 x 0.8.
        var spec = new EffectBubbleSpec { VariantId = "tease", IsTease = true, SizePx = 200, Payload = new FlashPayload() };
        var b = AmbientBubble.SpawnChaos(new Random(1), 0, 0, 0, 1920, 1080, 1, spec);
        double life = ChaosTuning.TEASE_LIFE_MS;
        int expected = (int)Math.Ceiling(life / (AmbientBubble.FuseStepMs * Pace * 0.5));
        int steps = 0;
        while (b.Step(timeScale: 0.5) == AmbientBubble.Result.Alive && steps < 100000) steps++;
        Assert.Equal(expected, steps + 1);
    }

    [Fact]
    public void Live_fuse_burns_at_the_field_pace()
    {
        var spec = new EffectBubbleSpec { VariantId = "pink", IsLive = true, FuseMs = 3000, SizePx = 200, Payload = new FlashPayload() };
        var b = AmbientBubble.SpawnChaos(new Random(1), 0, 0, 0, 1920, 1080, 1, spec);
        double before = b.FuseRemainingMs;
        b.Step(timeScale: 1.0);
        Assert.Equal(before - 32 * Pace, b.FuseRemainingMs, 6);   // WPF :4352 _fuseRemainingMs -= 32 * ts
    }

    [Fact]
    public void Rain_travel_is_scaled_by_the_pace()
    {
        // WPF :4264-4267: rain moves _speed * ts * _frothDrift a frame; a chaos-spec rain row at slow-mo 0.5 goes
        // exactly half as far as at 1, and the 0.8 is in both (pinned by the time-scale theory above).
        var spec = new EffectBubbleSpec { VariantId = "flash", SizePx = 150, Motion = ChaosMotion.RainDown, TreatLifeMs = 10000000 };
        var full = AmbientBubble.SpawnChaos(new Random(2), 0, 0, 0, 1920, 1080, 1, spec, ChaosMotion.RainDown);
        var slow = AmbientBubble.SpawnChaos(new Random(2), 0, 0, 0, 1920, 1080, 1, spec, ChaosMotion.RainDown);
        double y0 = full.Y;
        full.Step(timeScale: 1.0); slow.Step(timeScale: 0.5);
        Assert.Equal((full.Y - y0) / 2, slow.Y - y0, 6);
    }

    [Theory]
    [InlineData(true, 7000)]    // an ambient trigger: the Payloads 7 s treat life
    [InlineData(false, 0)]      // a chaos treat with no TreatLifeMs: WPF TREAT_LIFETIME_MS 5 s
    public void Treat_life_runs_at_the_field_pace_then_dissolves(bool trigger, int life)
    {
        var spec = trigger ? AmbientBubblePayloads.Build("flash")! : new EffectBubbleSpec { VariantId = "flash", SizePx = 150, Payload = new FlashPayload() };
        var b = AmbientBubble.SpawnChaos(new Random(3), 0, 0, 0, 1920, 1080, 1, spec, ChaosMotion.RoamBounce);
        b.AmbientTrigger = trigger;
        double total = life > 0 ? life : 5000;
        int expected = (int)Math.Ceiling(total / (AmbientBubble.FuseStepMs * Pace));
        int steps = 0;
        AmbientBubble.Result r;
        while ((r = b.Step()) == AmbientBubble.Result.Alive && steps < 100000)
        {
            steps++;
            double remaining = total - steps * AmbientBubble.FuseStepMs * Pace;
            // WPF :4407-4409: the danger ramp over the last TREAT_FADE_TELEGRAPH_MS (1500).
            double danger = remaining < 1500 ? Math.Clamp(1 - remaining / 1500, 0, 1) : 0;
            Assert.Equal(danger, b.DangerFactor, 6);
        }
        Assert.Equal(AmbientBubble.Result.TreatExpired, r);
        Assert.Equal(expected, steps + 1);
        Assert.True(b.Popping && b.Dissolving && !b.Deflating);
    }

    [Fact]
    public void Resisted_red_bubble_deflates_with_wpfs_numbers_from_its_held_size()
    {
        var b = new AmbientBubble { Size = 120 };
        b.MarkNatasha();
        Assert.True(b.BeginResist(0));
        Assert.Equal(ConditioningControlPanel.Services.Chaster.NatashasFavourite.HoldStep.Holding, b.StepResist(800, false, true));
        double held = b.ResistScale;
        Assert.True(held < 1);
        var end = b.StepResist(100000, false, true);
        Assert.Equal(ConditioningControlPanel.Services.Chaster.NatashasFavourite.HoldStep.Resisted, end);
        Assert.True(b.Popping && b.Deflating);
        Assert.Equal(held, b.ChannelScale, 10);   // WPF keeps _channelScale: no snap back to full size
        double angle = b.Angle, t = b.TimeAlive;
        b.Step();
        // WPF :3931-3939: scale - 0.085 (floor 0.05), fade - 0.075, a limp wobble sin(t x 40) x 6.
        Assert.Equal(1 - 0.085, b.Scale, 10);
        Assert.Equal(1 - 0.075, b.Fade, 10);
        Assert.Equal(angle + Math.Sin((t + 0.02) * 40) * 6, b.Angle, 10);
    }

    [Fact]
    public void Held_red_bubble_is_pinned()
    {
        var b = AmbientBubble.Spawn(new Random(5), 0, 0, 0, 1920, 1080, 1, new AppSettings(), null, true, MotionLevel.Full);
        b.MarkNatasha();
        b.Step();
        Assert.True(b.BeginResist(0));
        double x = b.X, y = b.Y, t = b.TimeAlive;
        for (int i = 0; i < 10; i++) Assert.Equal(AmbientBubble.Result.Alive, b.Step());
        Assert.Equal((x, y, t), (b.X, b.Y, b.TimeAlive));   // WPF :3992 pins while _isResisting
        b.EndResist();
        b.Step();
        Assert.NotEqual((x, y), (b.X, b.Y));
    }

    [Fact]
    public void Defused_bubble_keeps_its_channel_shrink_into_the_deflate()
    {
        var t = DateTime.UnixEpoch;
        var f = new AmbientBubbleField { Clock = () => t = t.AddMilliseconds(32) };
        var spec = new EffectBubbleSpec { VariantId = "pink", IsLive = true, FuseMs = 60000, SizePx = 200, Payload = new FlashPayload() };
        var b = AmbientBubble.SpawnChaos(new Random(1), 0, 0, 0, 1920, 1080, 1, spec);
        f.Bubbles.Add(b);
        f.PressLive(b, canChannel: true, b.CenterX, b.CenterY);
        for (int i = 0; i < 200 && !b.Popping; i++) f.Step();
        Assert.True(b.Deflating);
        Assert.Equal(ChaosTuning.CHANNEL_MIN_SCALE, b.ChannelScale, 10);
    }

    [Fact]
    public void Froth_leaves_out_a_claimed_or_held_bubble()
    {
        // WPF IsFrothLive (BubbleService.Froth.cs:325-326): !_claimedByAvatar && !_isResisting.
        var trigger = new AmbientBubble { Size = 120, AmbientTrigger = true, Spec = AmbientBubblePayloads.Build("flash") };
        Assert.True(trigger.FrothLive);
        var now = DateTime.UtcNow.AddSeconds(10);
        bool claimed = false;
        for (int seed = 0; seed < 200 && !claimed; seed++)
        {
            var probe = new AmbientBubble { Size = 120, AmbientTrigger = true, Spec = AmbientBubblePayloads.Build("flash") };
            if (probe.TryClaimForAvatar(new Random(seed), now)) { Assert.False(probe.FrothLive); claimed = true; }
        }
        Assert.True(claimed);
        // Only the red bubble can be held under a press, and Froth never takes it (WPF IsFrothKind !_isNatasha).
        var red = new AmbientBubble { Size = 120 };
        red.MarkNatasha();
        red.BeginResist(0);
        Assert.False(red.FrothLive);
    }

    [Theory]
    [InlineData(120, 120, false, 74)]    // winPad = max(34, ceil(54)) = 54 -> 60 + clamp(30, 2, 14) = 74
    [InlineData(60, 60, false, 40)]      // winPad = max(34, 27) = 34 -> 30 + 10
    [InlineData(40, 80, false, 34)]      // winPad = max(34 + 20, 18) = 54 -> 20 + 14
    [InlineData(50, 50, true, 39)]       // darter: max(34, 65) = 65 -> 25 + 14
    [InlineData(20, 20, true, 20)]       // darter: max(34, 26) = 34 -> 10 + 10
    public void Hint_offset_is_wpfs(double size, double hit, bool darter, double expected)
        => Assert.Equal(expected, AmbientBubble.HintYOffset(size, hit, darter), 10);

    [Theory]
    [InlineData(0, 0.55)]
    [InlineData(400, 0.775)]
    [InlineData(800, 1.0)]
    [InlineData(1200, 0.775)]
    [InlineData(1600, 0.55)]
    public void Hint_pulse_is_a_linear_triangle(long ms, double expected)
        => Assert.Equal(expected, AmbientBubble.HintPulse(ms), 10);
}
