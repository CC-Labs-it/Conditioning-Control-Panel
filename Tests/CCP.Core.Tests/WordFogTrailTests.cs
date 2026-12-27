using System;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.SuperCore;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>The bouncing word's trail through the fog: a long phrase is covered from end to end and the trail
/// turns with the word (tester report of 13 December 2026: "the longer word is just 3 dots spread pretty wide
/// apart").</summary>
public class WordFogTrailTests
{
    [Fact]
    public void A_short_word_keeps_its_three_points_where_they_were()
    {
        double h = 60, w = 180, r = WordFogTrail.Radius(h, 1);
        Assert.Equal(42, r, 6);
        Assert.Equal(3, WordFogTrail.Count(w, r));
        double half = WordFogTrail.HalfSpan(w, r);
        Assert.Equal(w * 0.32, half, 6);
        for (int i = 0; i < 3; i++)
        {
            var p = WordFogTrail.Point(i, 3, 500, 300, half, 0);
            Assert.Equal(500 + (i - 1) * w * 0.32, p.X, 6);
            Assert.Equal(300, p.Y, 6);
        }
    }

    [Theory]
    [InlineData(600)]
    [InlineData(900)]
    [InlineData(1400)]
    public void A_long_phrase_is_wiped_from_end_to_end_without_gaps(double w)
    {
        double h = 60, r = WordFogTrail.Radius(h, 1);
        int n = WordFogTrail.Count(w, r);
        double half = WordFogTrail.HalfSpan(w, r);
        Assert.True(n > 3, $"a {w} px phrase still got {n} points");
        Assert.True(n <= WordFogTrail.MaxPoints);
        // The last wipe reaches the end of the word, and neighbours overlap as they did on a short word.
        Assert.True(half + r >= w / 2 - 1e-6);
        double spacing = 2 * half / (n - 1);
        if (n < WordFogTrail.MaxPoints)
            Assert.True(spacing <= WordFogTrail.SpacingRadii * r + 1e-6, $"spacing {spacing} over {WordFogTrail.SpacingRadii * r}");
        // The old three points left gaps on the same phrase, which is what the tester saw as dots.
        Assert.True(w * 0.32 > 2 * r, "the phrase is long enough for the old points not to touch");
    }

    [Fact]
    public void The_trail_turns_with_the_word()
    {
        double w = 900, r = WordFogTrail.Radius(60, 1);
        int n = WordFogTrail.Count(w, r);
        double half = WordFogTrail.HalfSpan(w, r);
        var first = WordFogTrail.Point(0, n, 1000, 500, half, 90);
        var last = WordFogTrail.Point(n - 1, n, 1000, 500, half, 90);
        // A quarter turn clockwise: the trail runs straight down through the centre.
        Assert.Equal(1000, first.X, 6);
        Assert.Equal(1000, last.X, 6);
        Assert.Equal(500 - half, first.Y, 6);
        Assert.Equal(500 + half, last.Y, 6);
        var mid = WordFogTrail.Point((n - 1) / 2, n, 1000, 500, half, 37);
        if (n % 2 == 1) { Assert.Equal(1000, mid.X, 6); Assert.Equal(500, mid.Y, 6); }
        // Every point stays on the word's line at any angle.
        for (int i = 0; i < n; i++)
        {
            var p = WordFogTrail.Point(i, n, 1000, 500, half, 37);
            double along = (p.X - 1000) * Math.Cos(37 * Math.PI / 180) + (p.Y - 500) * Math.Sin(37 * Math.PI / 180);
            double across = -(p.X - 1000) * Math.Sin(37 * Math.PI / 180) + (p.Y - 500) * Math.Cos(37 * Math.PI / 180);
            Assert.Equal(0, across, 6);
            Assert.InRange(along, -half - 1e-6, half + 1e-6);
        }
    }

    [Fact]
    public void The_count_never_passes_the_cap_and_odd_sizes_do_not_throw()
    {
        Assert.Equal(WordFogTrail.MaxPoints, WordFogTrail.Count(100000, 30));
        Assert.Equal(3, WordFogTrail.Count(0, 30));
        Assert.Equal(3, WordFogTrail.Count(500, 0));
        Assert.Equal(0, WordFogTrail.HalfSpan(0, 30), 6);
        var p = WordFogTrail.Point(0, 1, 10, 20, 50, 45);
        Assert.Equal(10, p.X, 6);
        Assert.Equal(20, p.Y, 6);
    }

    // Reported on Discord, 7.5.2: the Whirlpool can hold a word against one wall and slam it there for XP.
    [Theory]
    [InlineData(true, 30)]
    [InlineData(false, 150)]
    public void A_word_the_pool_slams_into_one_wall_earns_two_hits_a_minute(bool pooled, int expected)
    {
        var saved = CoreProgression.AddXPProvider;
        double xp = 0;
        try
        {
            CoreProgression.AddXPProvider = (amount, _) => xp += amount;
            var now = new DateTime(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
            var engine = new BouncingTextEngine(new Random(1)) { Now = () => now };
            engine.SetBounds(0, 0, 1000, 600);
            var logo = new BouncingTextEngine.Logo { Text = "DEEPER", PosX = 500, PosY = 250, VelX = 100, TextWidth = 200, TextHeight = 60 };
            var settings = new AppSettings();
            for (int hit = 0; hit < 19; hit++)
            {
                // Left, right, left for a free word; always the right wall for one the pool sends back.
                bool right = pooled || hit % 2 == 0;
                logo.VelX = right ? 100 : -100;
                logo.PosX = right ? 999.5 - logo.TextWidth : 0.5;   // a hit can change the word and its width
                logo.PoolTurned = pooled;
                Assert.True(engine.Step(logo, 0.02, settings).Bounced);
                now = now.AddSeconds(3);
            }
            // The first slam against that wall is an ordinary hit.
            Assert.Equal(pooled ? expected + 15 : expected, xp);
        }
        finally { CoreProgression.AddXPProvider = saved; }
    }

    [Fact]
    public void The_engine_remembers_how_the_word_was_last_drawn()
    {
        var engine = new BouncingTextEngine();
        var logo = new BouncingTextEngine.Logo { TextWidth = 400, TextHeight = 60 };
        var settings = new AppSettings { BouncingTextFxSpin = false, BouncingTextFxWobble = false, BouncingTextFxBreathing = false, BouncingTextFxVelocityTilt = false };
        var (sx, sy, angle) = engine.ComputeEffectTransform(logo, settings);
        Assert.Equal(angle, logo.DrawnAngle, 6);
        Assert.Equal(sx, logo.DrawnScaleX, 6);
        Assert.Equal(sy, logo.DrawnScaleY, 6);
        logo.SpinAngle = 65;
        settings.BouncingTextFxSpin = true;
        (_, _, angle) = engine.ComputeEffectTransform(logo, settings);
        Assert.Equal(angle, logo.DrawnAngle, 6);
        Assert.InRange(logo.DrawnAngle, 64.9, 120);
    }
}
