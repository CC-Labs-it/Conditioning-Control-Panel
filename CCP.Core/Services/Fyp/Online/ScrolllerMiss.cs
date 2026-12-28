namespace ConditioningControlPanel.Services.Fyp.Online;

/// <summary>Why a player who asked for Scrolller pictures got none. Ordered: when several things went wrong in one
/// wave, the highest value is the one worth telling the player.</summary>
internal enum ScrolllerMiss
{
    /// <summary>Nothing to report (pictures arrived, a wave is still running, or nobody is watching).</summary>
    None = 0,
    /// <summary>Scrolller answered and had nothing usable.</summary>
    Empty = 1,
    /// <summary>The post list or the picture files did not come through.</summary>
    Unreachable = 2,
    /// <summary>The picture arrived and this PC could not keep it (disk full, folder locked or read-only).</summary>
    NotSaved = 3,
    /// <summary>Today's online share is used up (<see cref="ScrolllerAllowance.Spent"/>).</summary>
    ShareUsedUp = 4,
}
