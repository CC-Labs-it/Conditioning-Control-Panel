using System;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>
    /// Lane DRESS of the winter build (brief handoff-1201/WINTER-BRIEF.md): what the season puts on.
    /// The bubbles: while <see cref="WinterSeason.IsOn"/>, a new bubble with no bought skin worn becomes a Baubles
    /// ornament, for everyone (no shop item, Frost stays paid). A worn skin is never covered
    /// (<see cref="BubbleCore.BubbleSkinChoice.ForNewBubble"/> asks this only when the worn skin is soap), and the
    /// Locked mod's lock bubble stays a lock bubble. Read per new bubble, so the "Winter look" switch, the season
    /// window and the server flag all reach the next bubble at once without a listener.
    /// </summary>
    public static class WinterDress
    {
        /// <summary>The season's default bubble skin, or null outside the season.</summary>
        public static string? SeasonSkin()
        {
            if (!WinterSeason.IsOn) return null;
            try
            {
                var modId = App.Mods?.ActiveModId;
                if (modId == BubbleCore.BubbleSkinChoice.LockModId && ModResourceResolver.HasActiveModOverride("bubble.png"))
                    return null;   // the lock picture is the Locked mod's bubble: the season leaves it alone
            }
            catch (Exception ex) { Diag.Swallowed(ex, "winter bubble skin"); return null; }
            return BubbleCore.BubbleSkinIds.Baubles;
        }
    }
}
