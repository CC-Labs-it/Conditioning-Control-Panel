using System;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.EmiDesk;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MacAppChordTests
{
    [Theory]
    [InlineData("E", 14)]
    [InlineData("G", 5)]
    [InlineData("k", 40)]
    [InlineData("A", 0)]
    [InlineData("D1", 18)]
    [InlineData("0", 29)]
    [InlineData("M", 46)]
    [InlineData("F12", 111)]
    public void NamedCommandsUsePhysicalPositions(string key, int expected)
    {
        Assert.True(MacAppChord.Translate(ChordMods.Ctrl | ChordMods.Alt, key, out var code, out var flags));
        Assert.Equal((uint)expected, code);
        Assert.Equal(0x1800u, flags);
    }

    [Theory]
    [InlineData(ChordMods.None, "K")]
    [InlineData(ChordMods.Shift, "G")]
    [InlineData(ChordMods.Ctrl | ChordMods.Win, "Escape")]
    [InlineData(ChordMods.Ctrl, "Escape")]
    [InlineData(ChordMods.Win, "Q")]
    [InlineData(ChordMods.Alt, "Tab")]
    [InlineData(ChordMods.Ctrl, "Unrecognized")]
    public void UnsupportedOrUnmodifiedKeysAreNeverRegistered(ChordMods mods, string key) =>
        Assert.False(MacAppChord.Translate(mods, key, out _, out _));

    [Fact]
    public void TestProfilesNeverTakeOverDesktopShortcuts()
    {
        if (Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") == null) return;
        Assert.False(MacAppChord.Arm("emi", ChordMods.Ctrl | ChordMods.Alt, "E", () => Assert.Fail("Unexpected callback")));
    }
}
