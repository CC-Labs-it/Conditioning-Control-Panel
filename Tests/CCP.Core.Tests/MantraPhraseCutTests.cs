using ConditioningControlPanel.Services.Commands;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Review finding T3: an AI mantra card cut at 200 UTF-16 units could end in half an emoji, a character no
/// keyboard types, so a typed card could not be solved.</summary>
public sealed class MantraPhraseCutTests
{
    [Fact]
    public void A_cut_never_splits_an_emoji()
    {
        // Units 200 and 201 (1-based) are the two halves of one emoji.
        var mantra = new string('a', MantraLockScreenCommand.MaxMantraChars - 1) + "\U0001F497" + " more words";
        Assert.True(char.IsHighSurrogate(mantra[MantraLockScreenCommand.MaxMantraChars - 1]));
        Assert.True(char.IsLowSurrogate(mantra[MantraLockScreenCommand.MaxMantraChars]));
        var phrase = MantraLockScreenCommand.Phrase(mantra);
        Assert.Equal(new string('a', MantraLockScreenCommand.MaxMantraChars - 1), phrase);
        Assert.False(char.IsHighSurrogate(phrase[^1]));
    }

    [Fact]
    public void A_whole_emoji_before_the_cut_is_kept()
    {
        var mantra = new string('a', MantraLockScreenCommand.MaxMantraChars - 2) + "\U0001F497" + "tail";
        var phrase = MantraLockScreenCommand.Phrase(mantra);
        Assert.Equal(MantraLockScreenCommand.MaxMantraChars, phrase.Length);
        Assert.EndsWith("\U0001F497", phrase);
    }

    [Fact]
    public void Short_phrases_are_only_trimmed()
    {
        Assert.Equal("good girls obey \U0001F497", MantraLockScreenCommand.Phrase("  good girls obey \U0001F497  "));
        Assert.Equal("", MantraLockScreenCommand.Phrase(null));
        Assert.Equal(MantraLockScreenCommand.MaxMantraChars, MantraLockScreenCommand.Phrase(new string('b', 300)).Length);
    }
}
