using System.Threading;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.SuperCore;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

/// <summary>
/// WPF <c>Services/Super/DeckLookChoice.cs</c>: what the Deck wears right now, asked of <see cref="WornLooks"/>
/// once and kept until it says a slot changed (<see cref="WornLooks.Changed"/> may fire on any thread; it only
/// drops the kept answer, and the next frame asks again). Read per frame by the Deck cards, so a card already on
/// screen takes a new frame at once and a new back on its next flip. <see cref="WornLooks"/> is the same source the
/// bubble skins read on this head (the account look store answers it only for a look the account owns and wears).
/// </summary>
internal static class DeckLookChoice
{
    private static volatile int _back = -1, _whisper = -1;   // -1 = ask again
    private static int _changes;

    static DeckLookChoice() => WornLooks.Changed += slot =>
    {
        if (slot != WornLooks.Card && slot != WornLooks.Behind) return;
        Interlocked.Increment(ref _changes);
        if (slot == WornLooks.Card) _back = -1; else _whisper = -1;
    };

    /// <summary>The spiral back with a phrase on each flip to the back (slot <c>behind</c>). Off (the default row) =
    /// today's card. Taking it off turns a card already on its back to its picture.</summary>
    public static bool Whisper
    {
        get
        {
            int w = _whisper;
            if (w >= 0) return w == 1;
            int seen = Volatile.Read(ref _changes);
            w = DeckWhisper.On(WornLooks.Get(WornLooks.Behind)) ? 1 : 0;
            if (Volatile.Read(ref _changes) == seen) _whisper = w;
            return w == 1;
        }
    }

    /// <summary>The frame every Deck card wears (slot <c>card</c>). Plain (the default row) = today's card, no frame.</summary>
    public static DeckBack Back
    {
        get
        {
            int b = _back;
            if (b >= 0) return (DeckBack)b;
            int seen = Volatile.Read(ref _changes);
            b = (int)DeckLooks.BackOf(WornLooks.Get(WornLooks.Card));
            if (Volatile.Read(ref _changes) == seen) _back = b;   // a change mid-read asks again next frame
            return (DeckBack)b;
        }
    }

    /// <summary>Tests: forget the kept answers (a swapped <see cref="WornLooks.Source"/> without a raise).</summary>
    internal static void Forget()
    {
        Interlocked.Increment(ref _changes);
        _back = -1;
        _whisper = -1;
    }
}
