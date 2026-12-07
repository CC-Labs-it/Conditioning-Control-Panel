using System;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Prizes;

namespace ConditioningControlPanel.Services.Season;

/// <summary>EMI'S GIFT A DAY, the pure rules of the present (WPF WinterGiftService "pure rules"), shared by both
/// heads. The service lifecycle (polling timer, claim, wallet write) stays with each head.</summary>
public static class WinterGiftRules
{
    /// <summary>Refresh at least this often while the season runs and the server answered.</summary>
    public static readonly TimeSpan MaxPoll = TimeSpan.FromHours(1);
    /// <summary>Retry after no answer.</summary>
    public static readonly TimeSpan RetryPoll = TimeSpan.FromMinutes(20);
    /// <summary>A beat after the server's UTC midnight so its clock has turned too.</summary>
    public static readonly TimeSpan DayTurnSlack = TimeSpan.FromSeconds(20);
    /// <summary>Outside the winter look the server is asked this seldom, and only inside the Year One window.</summary>
    public static readonly TimeSpan OffSeasonPoll = TimeSpan.FromHours(6);

    /// <summary>Ask the server at all: signed in, and either the winter look is on or a Year One card may be owed
    /// (the gift days and the weeks after them, whatever the look switch says).</summary>
    public static bool ShouldAsk(bool seasonOn, bool signedIn, DateTime utcNow)
        => signedIn && (seasonOn || YearOneRules.InWindow(utcNow));

    /// <summary>The present is on the bar: season look on, signed in, the server flag on and today a gift day
    /// (open, or already opened today).</summary>
    public static bool ShouldShow(bool seasonOn, bool signedIn, WinterGiftStatus? status) =>
        seasonOn && signedIn && status is { On: true } && (status.Open || status.Claimed);

    /// <summary>The present wiggles: unopened today, ambient loops allowed, Gentle visuals off, motion not Off.</summary>
    public static bool ShouldWiggle(WinterGiftStatus? status, bool ambientAllowed, bool gentle, MotionLevel level) =>
        status is { On: true, Open: true } && ambientAllowed && !gentle && level != MotionLevel.Off;

    /// <summary>When to ask again: just after the UTC day turns, never later than <see cref="MaxPoll"/>.</summary>
    public static TimeSpan NextPoll(WinterGiftStatus? status)
    {
        if (status == null) return RetryPoll;
        if (!status.On || status.NextInMs <= 0) return MaxPoll;
        // Compared in ms first: a huge nextInMs would overflow TimeSpan.
        if (status.NextInMs >= (MaxPoll - DayTurnSlack).TotalMilliseconds) return MaxPoll;
        return TimeSpan.FromMilliseconds(status.NextInMs) + DayTurnSlack;
    }

    /// <summary>The balance to write for a claim receipt, or null for none (raise only, same account).</summary>
    public static int? WalletAfterClaim(bool sameAccount, WinterGiftClaimOutcome outcome, int localSp)
    {
        if (!outcome.Ok || outcome.Credited <= 0 || outcome.Sp is not int sp) return null;
        return V2WalletAdoption.Decide(sameAccount, fromBuy: false, sp, localSp, out var next) ? next : null;
    }
}
