namespace ConditioningControlPanel.Services.Speech;

/// <summary>
/// ccp-bugs #1852: a microphone that opens but delivers only digital silence (a virtual mic whose app is not running)
/// made every voice lock card listen end as a silent timeout, and the card listened forever without offering typing;
/// a strict card with the panic key off could not be solved at all. This counter is fed one fact per finished listen
/// and says when the card should fall back to typing: only when the microphone is DEAD, never because the player
/// stayed quiet. Dead means <see cref="ListensToFallBack"/> listens in a row (about 30 s at the card's 10 s listens)
/// that each timed out with no words AND whose highest level stayed at or under <see cref="Epsilon"/>.
/// </summary>
public sealed class SilentMicCounter
{
    public const int ListensToFallBack = 3;

    /// <summary>
    /// The level the speech engine reports is the RMS of 16-bit PCM over each buffer, 0..1
    /// (<see cref="SpeechEngine"/> Rms: sample / 32768), after a high-pass filter that leaves digital zeros at zero.
    /// Digital silence reads 0, and silence dithered by one step reads at most 1/32768 (about 3e-5); an analogue
    /// microphone in a quiet room sits tens of steps above that (about 1e-3 at -60 dBFS). Two steps (about 6.1e-5,
    /// -84 dBFS) separates the two.
    /// </summary>
    public const double Epsilon = 2.0 / 32768;

    private int _silentListens;

    /// <summary>Silent listens in a row so far.</summary>
    public int SilentListens => _silentListens;

    /// <summary>One finished listen. <paramref name="peakLevel"/> is the highest level seen during it (0 when the
    /// engine raised none). Returns true when the card should fall back to typing.</summary>
    public bool Note(bool timedOut, string? transcript, bool matched, bool louder, double peakLevel)
    {
        var dead = timedOut && string.IsNullOrWhiteSpace(transcript) && !matched && !louder
                   && !(peakLevel > Epsilon);   // NaN counts as no level
        _silentListens = dead ? _silentListens + 1 : 0;
        return _silentListens >= ListensToFallBack;
    }

    public void Reset() => _silentListens = 0;
}
