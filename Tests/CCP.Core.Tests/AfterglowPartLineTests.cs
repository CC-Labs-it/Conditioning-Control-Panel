using ConditioningControlPanel.Models;
using ConditioningControlPanel.SuperCore;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Preview bug 26 (owner 2026-12-13, "Fade a part line"): a Super Afterglow line that holds fewer ghosts than
/// a full line fades after about 20 s without a new subliminal, so a few words never look stuck on the screen.</summary>
public sealed class AfterglowPartLineTests
{
    private static void Run(AfterglowLine l, double seconds)
    {
        for (double t = 0; t < seconds; t += 0.05) l.Step(0.05);
    }

    [Fact]
    public void A_part_line_is_gone_about_twenty_seconds_after_its_last_word()
    {
        var l = new AfterglowLine();
        l.Add("drop");
        l.Add("deeper");
        Run(l, 17);
        Assert.Equal(2, l.Count);
        Assert.Equal(l.Ghost, l.Alpha(0), 3);   // still resting at full ghost strength
        Run(l, 2);
        Assert.Equal(2, l.Count);
        Assert.True(l.Alpha(0) < l.Ghost);      // fading out
        Assert.True(l.Animating);               // the head repaints the fade
        Run(l, 1.5);
        Assert.Equal(0, l.Count);
    }

    [Fact]
    public void A_new_word_restarts_the_twenty_seconds()
    {
        var l = new AfterglowLine();
        l.Add("drop");
        Run(l, 15);
        l.Add("deeper");
        Run(l, 15);
        Assert.Equal(2, l.Count);
        Assert.Equal(l.Ghost, l.Alpha(0), 3);
    }

    [Fact]
    public void A_full_line_still_plays_its_finale()
    {
        var l = new AfterglowLine();
        foreach (var w in new[] { "a", "b", "c", "d" }) l.Add(w);
        Run(l, AfterglowLine.LandSeconds + 0.1);
        Assert.True(l.InFinale);
    }

    [Theory]
    [InlineData(false, 2.0, 1.5)]   // off: the built fade
    [InlineData(true, 2.0, 2.0)]    // on: lengthened to the gentle fade
    [InlineData(true, 0.5, 1.5)]    // on: a gentle length under the built one never shortens it
    public void The_fade_out_asks_gentle_visuals(bool gentle, double gentleSeconds, double expected)
    {
        var l = new AfterglowLine();
        AfterglowLineRules.Apply(l, new AppSettings { GentleVisuals = gentle, GentleFadeSeconds = gentleSeconds });
        Assert.Equal(expected, l.FadeOut, 3);
        Assert.Equal(ConditioningControlPanel.Services.Safety.GentleVisuals.Fade(AfterglowLine.FadeOutSeconds, gentle, gentleSeconds), l.FadeOut, 3);
    }

    [Fact]
    public void A_longer_fade_starts_earlier_and_still_ends_at_twenty_seconds()
    {
        var l = new AfterglowLine { FadeOut = 6 };
        l.Add("drop");
        Run(l, 15);
        Assert.True(l.Alpha(0) < l.Ghost);
        Run(l, 4.5);
        Assert.Equal(1, l.Count);
        Run(l, 1);
        Assert.Equal(0, l.Count);
    }

    /// <summary>The 180 s rule is unchanged for what it still covers; the part-line rule is the shorter one.</summary>
    [Fact]
    public void The_part_line_rule_is_shorter_than_the_stale_rule()
        => Assert.True(AfterglowLine.PartLineSeconds < AfterglowLine.StaleSeconds);
}
