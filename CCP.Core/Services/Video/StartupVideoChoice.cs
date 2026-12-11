using System;

namespace ConditioningControlPanel.Services.Video;

/// <summary>What the start-up video does at launch.</summary>
internal enum StartupVideoPick
{
    /// <summary>No video chosen: a random one plays, as it always did.</summary>
    Random,
    /// <summary>The chosen file is there and plays.</summary>
    Chosen,
    /// <summary>A video was chosen but its file is gone: a random one plays and the player is told.</summary>
    ChosenMissing,
}

/// <summary>
/// The start-up video rule (ccp-bugs #1821, 7.4.5): a chosen file that was moved, renamed or sat on a
/// drive that is not plugged in used to fall back to a random video without a word, while Settings
/// still showed the old name. The random fallback stays so the start still works; the missing case
/// is now its own answer, so the launch can log it and file one Inbox row, and Settings can say so.
/// Moved to Core unchanged (lane zp746) so the WPF and Avalonia heads and the Core scheduler share the one rule.
/// </summary>
internal static class StartupVideoChoice
{
    /// <summary>Inbox row key for the "start-up video is missing" notice (one row, removed when the player picks or clears).</summary>
    public const string InboxKey = "startupvideo:missing";

    public static StartupVideoPick Decide(string? path, Func<string, bool> exists)
    {
        if (string.IsNullOrEmpty(path)) return StartupVideoPick.Random;
        bool there;
        try { there = exists(path); }
        catch (Exception) { there = false; } // swallow: an unreadable path counts as missing, the random fallback still plays
        return there ? StartupVideoPick.Chosen : StartupVideoPick.ChosenMissing;
    }
}
