using System;
using System.IO;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MacExternalPowerTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(-1, false)]
    [InlineData(2, false)]
    public void OnlyAnAffirmativeReadingPermitsBackgroundWork(int state, bool expected)
    {
        Assert.Equal(expected, MacExternalPower.Confirmed(() => state));
    }

    [Fact]
    public void MissingAndIncompatibleHelpersHoldTheBake()
    {
        Assert.False(MacExternalPower.Confirmed(() => throw new DllNotFoundException()));
        Assert.False(MacExternalPower.Confirmed(() => throw new EntryPointNotFoundException()));
        Assert.False(MacExternalPower.Confirmed(() => throw new BadImageFormatException()));
        Assert.False(MacExternalPower.Confirmed(() => throw new IOException()));
    }

    [Fact]
    public void UnpluggingAndReconnectingDoNotReuseAnEarlierReading()
    {
        var index = 0;
        int[] states = [1, 0, 0, 1];
        int Read() => states[index++];
        Assert.True(MacExternalPower.Confirmed(Read));
        Assert.False(MacExternalPower.Confirmed(Read));
        Assert.False(MacExternalPower.Confirmed(Read));
        Assert.True(MacExternalPower.Confirmed(Read));
        Assert.Equal(states.Length, index);
    }
}
