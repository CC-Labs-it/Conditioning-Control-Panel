namespace ConditioningControlPanel.Services.Speech;

/// <summary>
/// Review finding T2 (the rest of ccp-bugs #1852): a voice lock card whose phrase the speech model never recognises
/// answered every attempt with "Again, slower" for ever and never offered typing. This counter is fed one fact per
/// finished listen, beside <see cref="SilentMicCounter"/>, and says when the card should fall back to typing:
/// after <see cref="MissesToFallBack"/> misses in a row. A miss is a listen that heard something, did not match and
/// was not a "Louder" near-match (the card's "Again, slower" answer). Only a match resets the count (a new card
/// starts a new counter). A silent listen and a "Louder" answer neither count nor reset: a player who pauses
/// between attempts, or speaks too quietly once, keeps the misses already made. The two counters are separate
/// facts: a miss proves the microphone works (it resets <see cref="SilentMicCounter"/>), and a silent listen proves
/// nothing about the phrase (it leaves this count alone).
/// </summary>
public sealed class PhraseMissCounter
{
    /// <summary>Misses in a row before the card offers typing. The owner may change the number.</summary>
    public const int MissesToFallBack = 5;

    private int _misses;

    /// <summary>Misses in a row so far.</summary>
    public int Misses => _misses;

    /// <summary>The card's own reading of one listen: "Again, slower" is everything that is not a match, not a
    /// "Louder" answer and not a silent timeout.</summary>
    public static bool IsMiss(bool timedOut, string? transcript, bool matched, bool louder) =>
        !matched && !louder && !(timedOut && string.IsNullOrWhiteSpace(transcript));

    /// <summary>One finished listen. Returns true when the card should fall back to typing.</summary>
    public bool Note(bool timedOut, string? transcript, bool matched, bool louder)
    {
        if (matched) _misses = 0;
        else if (IsMiss(timedOut, transcript, matched, louder)) _misses++;
        return _misses >= MissesToFallBack;
    }

    public void Reset() => _misses = 0;
}
