using System;

namespace ConditioningControlPanel.Services.Video;

/// <summary>
/// Cross-head timing rules for the "via Scrolller" end card on an online clip (ported from WPF
/// <c>Services/Video/CreditOutroTiming.cs</c> and <c>player.js:649-656</c>). The card lays over the
/// clip while it is ending, so the picture and card finish together. The end is whichever comes first:
/// the file's end, or the player's longest-video limit on a cut clip (played time, so a random start
/// does not move it). A clip with no known end keeps the full card after picture end.
/// </summary>
public static class CreditOutroTimingRules
{
    /// <summary>Default end-card duration in milliseconds (WPF <c>ScrolllerCredit.OutroMs</c>).</summary>
    public const int OutroMs = 2500;

    /// <summary>Upper clamp on end-card duration in milliseconds (WPF <c>player.js:649</c>).</summary>
    public const int MaxOutroMs = 5000;

    /// <summary>Whether the end card should start laying over the playing clip now.</summary>
    /// <param name="positionMs">Current position in the file.</param>
    /// <param name="playedMs">Time played (seeks and pauses excluded).</param>
    /// <param name="durationMs">File duration in milliseconds, 0 when unknown.</param>
    /// <param name="capMs">Longest-video cap in milliseconds, 0 when none.</param>
    /// <param name="outroMs">How long the card shows.</param>
    public static bool ShouldStart(long positionMs, long playedMs, long durationMs, long capMs, int outroMs = OutroMs)
    {
        if (outroMs <= 0) return false;
        long remaining = long.MaxValue;
        if (durationMs > 0) remaining = durationMs - Math.Max(0, positionMs);
        if (capMs > 0) remaining = Math.Min(remaining, capMs - Math.Max(0, playedMs));
        if (remaining == long.MaxValue) return false;
        // A clip shorter than two cards keeps its first half clear of the card.
        long lead = Math.Min(outroMs, (Math.Max(0, playedMs) + Math.Max(0, remaining)) / 2);
        return remaining <= lead;
    }

    /// <summary>
    /// Remaining milliseconds to hold the end card once the clip's picture reaches its end
    /// (WPF <c>player.js:649-656</c>). When <paramref name="shownElapsedMs"/> is null (the card was not
    /// started early, e.g. unknown duration), returns the full clamped <paramref name="outroMs"/>.
    /// </summary>
    public static long RemainingOutroMs(long? shownElapsedMs, int outroMs = OutroMs)
    {
        var clamped = Math.Clamp(outroMs, 0, MaxOutroMs);
        if (clamped <= 0) return 0;
        if (shownElapsedMs is not { } elapsed) return clamped;
        return Math.Max(0, clamped - Math.Max(0, elapsed));
    }
}
