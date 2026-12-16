using System;
using System.Collections.Generic;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class X11KeywordInputTests
{
    [Theory]
    [InlineData(0x61u, 'a')]
    [InlineData(0x41u, 'A')] // XKB has already applied shift or caps
    [InlineData(0xe9u, 'é')]
    [InlineData(0x010020acu, '€')]
    public void CharacterMapsResolvedKeysyms(uint keysym, char expected) =>
        Assert.Equal(expected, X11KeywordInput.Character(keysym));

    [Theory]
    [InlineData(0xff0d, KeywordInputKey.Clear)]
    [InlineData(0xff1b, KeywordInputKey.Clear)]
    [InlineData(0xff09, KeywordInputKey.Clear)]
    [InlineData(0xff08, KeywordInputKey.Backspace)]
    [InlineData(0x20, KeywordInputKey.Space)]
    public void SpecialKeysMapToEngineKeys(uint keysym, KeywordInputKey expected) =>
        Assert.Equal(expected, X11KeywordInput.Special(keysym));

    [Theory]
    [InlineData(1, 0, 1u)]
    [InlineData(2, 2, 16386u)]
    [InlineData(3, 3, 24579u)]
    public void CoreStateCarriesShiftCapsAndGroup(byte modifiers, byte group, uint expected) =>
        Assert.Equal(expected, X11KeywordInput.CoreState(modifiers, group));

    // WPF KeywordTriggerService.cs:2247 ToUnicode buffers Ctrl+letter as a control character, never the letter,
    // so a shortcut cannot complete or join a keyword. X11 maps ControlMask the way XLookupString does.
    [Theory]
    [InlineData(0x63u, '\u0003')] // Ctrl+C
    [InlineData(0x43u, '\u0003')] // Ctrl+Shift+C
    [InlineData(0x40u, '\u0000')]
    [InlineData(0x32u, '\u0000')] // Ctrl+2
    [InlineData(0x33u, '\u001b')] // Ctrl+3
    [InlineData(0x38u, '\u007f')] // Ctrl+8
    [InlineData(0x2fu, '\u001f')] // Ctrl+/
    [InlineData(0x31u, '1')]
    public void ControlMapsCharactersLikeXLookupString(uint keysym, char expected) =>
        Assert.Equal(expected, X11KeywordInput.Character(keysym, control: true));

    [Fact]
    public void ControlCharacterKeepsAWordFromJoiningAcrossAShortcut()
    {
        var input = new KeywordTextInput();
        var now = DateTime.UtcNow;
        foreach (var c in "portw") input.Append(c, now, 1000);
        input.Append(X11KeywordInput.Character(0x63, control: true)!.Value, now, 1000);
        foreach (var c in "ord") input.Append(c, now, 1000);
        Assert.False(KeywordMatchRules.ContainsWholeWord(input.Text, "portword"));
        Assert.False(KeywordMatchRules.ContainsWholeWord(input.Text, "portwcord"));
    }

    [Fact]
    public void InvalidAndNonCharacterKeysymsAreIgnored()
    {
        Assert.Null(X11KeywordInput.Character(0xff0d));
        Assert.Null(X11KeywordInput.Character(0x0100d800));
        Assert.Null(X11KeywordInput.Character(0x0101f600));
        Assert.Null(X11KeywordInput.Special(0x61));
    }

    [Fact]
    public void PanicRunsFirstAndThrowingKeywordDoesNotEscape()
    {
        var seen = new List<string>();
        var previous = X11PanicKey.BoundKeycode;
        X11PanicKey.BindKeycodeForTest(42);
        try
        {
            X11PanicKey.RoutePress(42, () => seen.Add("panic"), _ =>
            {
                seen.Add("keyword");
                throw new InvalidOperationException();
            });
            seen.Add("listener continues");
            Assert.Equal(new[] { "panic", "keyword", "listener continues" }, seen);
        }
        finally { X11PanicKey.BindKeycodeForTest(previous); }
    }
}
