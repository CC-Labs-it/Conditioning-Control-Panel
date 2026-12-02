using System;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Prizes;

namespace ConditioningControlPanel.Services.Season;

public static class WinterGiftService
{
    public static readonly TimeSpan MaxPoll = TimeSpan.FromHours(1);
    public static readonly TimeSpan RetryPoll = TimeSpan.FromMinutes(20);
    public static readonly TimeSpan DayTurnSlack = TimeSpan.FromSeconds(20);

    public static bool ShouldShow(bool seasonOn, bool signedIn, WinterGiftStatus? status) =>
        seasonOn && signedIn && status is { On: true } && (status.Open || status.Claimed);

    public static bool ShouldWiggle(WinterGiftStatus? status, bool ambientAllowed, bool gentle, MotionLevel level) =>
        status is { On: true, Open: true } && ambientAllowed && !gentle && level != MotionLevel.Off;

    public static TimeSpan NextPoll(WinterGiftStatus? status)
    {
        if (status == null) return RetryPoll;
        if (!status.On || status.NextInMs <= 0) return MaxPoll;
        if (status.NextInMs >= (MaxPoll - DayTurnSlack).TotalMilliseconds) return MaxPoll;
        return TimeSpan.FromMilliseconds(status.NextInMs) + DayTurnSlack;
    }

    public static int? WalletAfterClaim(bool sameAccount, WinterGiftClaimOutcome outcome, int localSp)
    {
        if (!outcome.Ok || outcome.Credited <= 0 || outcome.Sp is not int sp || sp < 0) return null;
        return V2WalletAdoption.Decide(sameAccount, fromBuy: false, sp, localSp, out var next) ? next : null;
    }
}
