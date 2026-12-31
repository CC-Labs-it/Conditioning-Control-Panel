using System;
using System.Collections.Generic;
using ConditioningControlPanel.Services.Season;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// The holiday card's rules: when it is owed (once per winter, only while the winter look is on) and which
/// card a day gets (the gift card until the 31st while a gift can be opened, the thanks card otherwise).
/// </summary>
public class HolidayCardRulesTests
{
    private static readonly WinterGiftStatus OpenToday = new(true, true, false, 25, "2026-12-20", "2026-12-31", 3_600_000);
    private static readonly DateTime Dec20 = new(2026, 12, 20, 21, 0, 0);

    [Fact]
    public void It_is_owed_once_per_winter_and_only_while_the_winter_look_is_on()
    {
        var stamps = new Dictionary<string, string>(StringComparer.Ordinal);
        Assert.False(HolidayCardRules.Owed(false, stamps, Dec20));
        Assert.True(HolidayCardRules.Owed(true, stamps, Dec20));
        Assert.True(HolidayCardRules.Owed(true, null, Dec20));

        stamps[HolidayCardRules.StampKey] = HolidayCardRules.SeasonKey(Dec20);
        Assert.False(HolidayCardRules.Owed(true, stamps, Dec20));
        Assert.False(HolidayCardRules.Owed(true, stamps, new DateTime(2026, 12, 31)));
        // January belongs to the winter that began in December
        Assert.False(HolidayCardRules.Owed(true, stamps, new DateTime(2027, 1, 6)));
        // and the next winter owes a new card
        Assert.True(HolidayCardRules.Owed(true, stamps, new DateTime(2027, 12, 15)));
    }

    [Fact]
    public void The_debug_switch_shows_it_whatever_was_seen()
    {
        var stamps = new Dictionary<string, string> { [HolidayCardRules.StampKey] = "2026" };
        Assert.True(HolidayCardRules.Owed(false, stamps, Dec20, forced: true));
    }

    [Fact]
    public void The_gift_card_needs_a_gift_that_opens_today()
    {
        Assert.Equal(HolidayCardKind.Gift, HolidayCardRules.Kind(Dec20, OpenToday));
        Assert.Equal(HolidayCardKind.Gift, HolidayCardRules.Kind(new DateTime(2026, 12, 24, 23, 59, 0), OpenToday));
        // the window runs to the 31st since 2026-12-01 (owner): Christmas, the 26th and New Year's Eve still give
        Assert.Equal(HolidayCardKind.Gift, HolidayCardRules.Kind(new DateTime(2026, 12, 25, 9, 0, 0), OpenToday));
        Assert.Equal(HolidayCardKind.Gift, HolidayCardRules.Kind(new DateTime(2026, 12, 31, 23, 59, 0), OpenToday));
        // signed out, offline or never fetched; the server switch off; today's already opened
        Assert.Equal(HolidayCardKind.Thanks, HolidayCardRules.Kind(Dec20, null));
        Assert.Equal(HolidayCardKind.Thanks, HolidayCardRules.Kind(Dec20, OpenToday with { On = false }));
        Assert.Equal(HolidayCardKind.Thanks, HolidayCardRules.Kind(Dec20, OpenToday with { Open = false, Claimed = true }));
    }

    [Fact]
    public void After_the_31st_the_card_only_says_thanks()
    {
        Assert.Equal(HolidayCardKind.Thanks, HolidayCardRules.Kind(new DateTime(2027, 1, 1), OpenToday));
        Assert.Equal(HolidayCardKind.Thanks, HolidayCardRules.Kind(new DateTime(2027, 1, 3), OpenToday));
        Assert.Equal(HolidayCardKind.Thanks, HolidayCardRules.Kind(new DateTime(2027, 1, 6, 23, 0, 0), OpenToday));
    }
}
