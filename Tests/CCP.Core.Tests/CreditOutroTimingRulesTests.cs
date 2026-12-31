using ConditioningControlPanel.Services.Fyp.Online;
using ConditioningControlPanel.Services.Video;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// Cross-head timing rules for the "via Scrolller" end card (mirrors WPF CreditOutroTimingTests
/// plus RemainingOutroMs from player.js:649-656).
/// </summary>
public class CreditOutroTimingRulesTests
{
    private const int Card = CreditOutroTimingRules.OutroMs;

    [Fact]
    public void OutroMs_MatchesScrolllerCreditRules()
    {
        Assert.Equal(2500, CreditOutroTimingRules.OutroMs);
        Assert.Equal(CreditOutroTimingRules.OutroMs, ScrolllerCreditRules.OutroMs);
    }

    [Fact]
    public void CardStartsOneCardBeforeFileEnd()
    {
        Assert.False(CreditOutroTimingRules.ShouldStart(20_000 - Card - 1, 20_000 - Card - 1, 20_000, 0, Card));
        Assert.True(CreditOutroTimingRules.ShouldStart(20_000 - Card, 20_000 - Card, 20_000, 0, Card));
        Assert.True(CreditOutroTimingRules.ShouldStart(19_900, 19_900, 20_000, 0, Card));
        Assert.True(CreditOutroTimingRules.ShouldStart(20_500, 20_500, 20_000, 0, Card));
    }

    [Fact]
    public void CutClipUsesPlayedTimeAndFileEndStillWins()
    {
        // 10 s cap on a 60 s file with random start at 30 s: played time drives the cut.
        Assert.False(CreditOutroTimingRules.ShouldStart(30_000 + 7_000, 7_000, 60_000, 10_000, Card));
        Assert.True(CreditOutroTimingRules.ShouldStart(30_000 + 7_500, 7_500, 60_000, 10_000, Card));
        // File ending before the cap still starts the card on time.
        Assert.True(CreditOutroTimingRules.ShouldStart(58_000, 4_000, 60_000, 10_000, Card));
    }

    [Fact]
    public void ShortClipKeepsFirstHalfClear()
    {
        // 3 s clip: card waits until 1.5 s (halfway).
        Assert.False(CreditOutroTimingRules.ShouldStart(1_000, 1_000, 3_000, 0, Card));
        Assert.False(CreditOutroTimingRules.ShouldStart(1_499, 1_499, 3_000, 0, Card));
        Assert.True(CreditOutroTimingRules.ShouldStart(1_500, 1_500, 3_000, 0, Card));
        // 100 ms clip: waits until 50 ms.
        Assert.False(CreditOutroTimingRules.ShouldStart(49, 49, 100, 0, Card));
        Assert.True(CreditOutroTimingRules.ShouldStart(50, 50, 100, 0, Card));
    }

    [Fact]
    public void UnknownDurationZeroOutroAndNegativeInputs()
    {
        // Unknown duration with no cap keeps the post-end card (never starts early).
        Assert.False(CreditOutroTimingRules.ShouldStart(500_000, 500_000, 0, 0, Card));
        Assert.False(CreditOutroTimingRules.ShouldStart(1_000, 1_000, -1, 0, Card));
        // Non-positive outroMs disables the card.
        Assert.False(CreditOutroTimingRules.ShouldStart(19_900, 19_900, 20_000, 0, 0));
        Assert.False(CreditOutroTimingRules.ShouldStart(19_900, 19_900, 20_000, 0, -500));
        // Negative position / played values clamp to 0 without throwing or triggering early.
        Assert.False(CreditOutroTimingRules.ShouldStart(-1000, -500, 20_000, 0, Card));
    }

    [Theory]
    [InlineData(null, 2500, 2500)]
    [InlineData(0L, 2500, 2500)]
    [InlineData(1000L, 2500, 1500)]
    [InlineData(2500L, 2500, 0)]
    [InlineData(4000L, 2500, 0)]
    [InlineData(-200L, 2500, 2500)]
    [InlineData(null, 9999, 5000)]
    [InlineData(1000L, 9999, 4000)]
    [InlineData(null, 0, 0)]
    [InlineData(null, -100, 0)]
    public void RemainingOutroMsComputesPostPictureHold(long? shownElapsedMs, int outroMs, long expected)
        => Assert.Equal(expected, CreditOutroTimingRules.RemainingOutroMs(shownElapsedMs, outroMs));
}
