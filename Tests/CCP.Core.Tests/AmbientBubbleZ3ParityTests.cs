using System;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Audit d4 part A (lane z3) against WPF BubbleService.</summary>
public class AmbientBubbleZ3ParityTests
{
    // WPF BeginAmbientHostIfEnabled (BubbleService.cs:864-870) and MaxAmbientBubbles (:36).
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    public void The_host_is_wanted_with_solid_mode_or_the_unified_renderer(bool solid, bool unified, bool wanted)
    {
        var s = new AppSettings { BubbleSharedHost = solid, UnifiedOverlayHost = unified };
        Assert.Equal(wanted, AmbientBubbleField.HostWanted(s));
        Assert.Equal(wanted ? 40 : 3, AmbientBubbleField.Cap(AmbientBubbleField.HostWanted(s)));
    }

    [Fact]
    public void A_field_nobody_latched_caps_at_three()
    {
        var f = new AmbientBubbleField();
        Assert.False(f.HostLatched);
        Assert.Equal(3, f.Cap());
        for (int i = 0; i < 3; i++) f.Bubbles.Add(new AmbientBubble { Size = 100 });
        Assert.False(f.CanSpawn());
        f.HostLatched = true;
        Assert.True(f.CanSpawn());
    }

    // A2. WPF BubbleService.cs:4270-4271: a roaming bubble's drift is damped by the Whirlpool like every other row.
    [Fact]
    public void A_roaming_bubble_inside_the_pool_loses_its_drift()
    {
        var spec = new EffectBubbleSpec { SizePx = 150 };
        var free = AmbientBubble.SpawnChaos(new Random(5), 0, 0, 0, 1920, 1080, 1, spec, ChaosMotion.RoamBounce);
        var pooled = AmbientBubble.SpawnChaos(new Random(5), 0, 0, 0, 1920, 1080, 1, spec, ChaosMotion.RoamBounce);
        pooled.FrothStep(0.1, new FrothPush(0, 0, 1, Inside: true, Eaten: false), 60, gentle: false);
        Assert.True(pooled.FrothDrift < 1);
        double fx = free.X, fy = free.Y, px = pooled.X, py = pooled.Y;
        free.Step();
        pooled.Step();
        Assert.NotEqual(0, free.X - fx);
        Assert.Equal((free.X - fx) * pooled.FrothDrift, pooled.X - px, 6);
        Assert.Equal((free.Y - fy) * pooled.FrothDrift, pooled.Y - py, 6);
    }

    // WPF Bubble ctor (BubbleService.cs:3433-3434): _size = Math.Max(60, (int)Math.Round(spec.SizePx)).
    [Theory]
    [InlineData(58, 60)]
    [InlineData(150.4, 150)]
    [InlineData(150.6, 151)]
    public void A_specd_bubble_is_whole_dips_and_never_under_sixty(double sizePx, double size)
    {
        var b = AmbientBubble.SpawnChaos(new Random(1), 0, 0, 0, 1920, 1080, 1, new EffectBubbleSpec { SizePx = sizePx });
        Assert.Equal(size, b.Size);
    }
}
