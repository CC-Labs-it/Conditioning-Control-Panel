using System.Collections.Generic;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// ccp-bugs #1760, #1759: Auto performance recomputed the tier on every read at exactly 8 and 16
/// heavy elements, so a count hovering at a threshold flipped every rendering knob many times a
/// second. The tier now has a buffer on the way down and a 2 s hold between changes.
/// </summary>
public class AutoTierGateTests
{
    private sealed class Clock { public long Ms; }

    private static (AutoTierGate gate, Clock clock, List<string> log) Make()
    {
        var clock = new Clock { Ms = 1_000_000 };
        var log = new List<string>();
        var gate = new AutoTierGate(() => clock.Ms, (from, to, count) => log.Add($"{from}->{to}@{count}"));
        return (gate, clock, log);
    }

    [Theory]
    // From Quality: up at 8 and 16, nothing below 8.
    [InlineData(PerformanceTier.Quality, 0, PerformanceTier.Quality)]
    [InlineData(PerformanceTier.Quality, 7, PerformanceTier.Quality)]
    [InlineData(PerformanceTier.Quality, 8, PerformanceTier.Balanced)]
    [InlineData(PerformanceTier.Quality, 15, PerformanceTier.Balanced)]
    [InlineData(PerformanceTier.Quality, 16, PerformanceTier.Performance)]
    // From Balanced: held down to 7, Quality at 6 or fewer, Performance at 16.
    [InlineData(PerformanceTier.Balanced, 7, PerformanceTier.Balanced)]
    [InlineData(PerformanceTier.Balanced, 6, PerformanceTier.Quality)]
    [InlineData(PerformanceTier.Balanced, 15, PerformanceTier.Balanced)]
    [InlineData(PerformanceTier.Balanced, 16, PerformanceTier.Performance)]
    // From Performance: held down to 13, below it only at 12 or fewer.
    [InlineData(PerformanceTier.Performance, 15, PerformanceTier.Performance)]
    [InlineData(PerformanceTier.Performance, 13, PerformanceTier.Performance)]
    [InlineData(PerformanceTier.Performance, 12, PerformanceTier.Balanced)]
    [InlineData(PerformanceTier.Performance, 7, PerformanceTier.Balanced)]
    [InlineData(PerformanceTier.Performance, 6, PerformanceTier.Quality)]
    [InlineData(PerformanceTier.Performance, 0, PerformanceTier.Quality)]
    public void The_target_tier_has_a_buffer_on_the_way_down(PerformanceTier current, int count, PerformanceTier expected)
        => Assert.Equal(expected, AutoTierGate.Target(current, count));

    [Fact]
    public void A_count_hovering_at_16_does_not_flip_the_tier()
    {
        var (gate, clock, log) = Make();
        Assert.Equal(PerformanceTier.Performance, gate.Resolve(16));
        for (int i = 0; i < 50; i++)
        {
            clock.Ms += 500;
            Assert.Equal(PerformanceTier.Performance, gate.Resolve(i % 2 == 0 ? 15 : 16));
        }
        Assert.Equal(new[] { "Quality->Performance@16" }, log);
    }

    [Fact]
    public void A_tier_is_held_two_seconds_before_it_may_change_again()
    {
        var (gate, clock, log) = Make();
        Assert.Equal(PerformanceTier.Balanced, gate.Resolve(8));

        clock.Ms += AutoTierGate.HoldMs - 1;
        Assert.Equal(PerformanceTier.Balanced, gate.Resolve(30));   // too soon, even going up
        Assert.Equal(PerformanceTier.Balanced, gate.Resolve(0));    // and going down

        clock.Ms += 1;
        Assert.Equal(PerformanceTier.Performance, gate.Resolve(30));

        clock.Ms += 100;
        Assert.Equal(PerformanceTier.Performance, gate.Resolve(0)); // held again after the change

        clock.Ms += AutoTierGate.HoldMs;
        Assert.Equal(PerformanceTier.Quality, gate.Resolve(0));

        Assert.Equal(new[] { "Quality->Balanced@8", "Balanced->Performance@30", "Performance->Quality@0" }, log);
    }

    [Fact]
    public void Each_change_is_reported_once()
    {
        var (gate, clock, log) = Make();
        for (int i = 0; i < 10; i++) gate.Resolve(10);
        clock.Ms += 5000;
        for (int i = 0; i < 10; i++) gate.Resolve(20);
        Assert.Equal(new[] { "Quality->Balanced@10", "Balanced->Performance@20" }, log);
    }

    [Fact]
    public void The_first_change_needs_no_wait()
    {
        var (gate, _, _) = Make();
        Assert.Equal(PerformanceTier.Performance, gate.Resolve(40));
    }
}
