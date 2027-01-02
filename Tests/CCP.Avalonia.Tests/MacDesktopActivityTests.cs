using System;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Fyp.Online;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MacDesktopActivityTests
{
    [Fact]
    public void ReadOnlyIdleTimeKeepsTheOriginalThreshold()
    {
        Assert.Equal(0, MacDesktopActivity.Seconds(0));
        Assert.Equal(179, MacDesktopActivity.Seconds(179.9999));
        Assert.Equal(180, MacDesktopActivity.Seconds(180));
        Assert.Equal(int.MaxValue, MacDesktopActivity.Seconds(int.MaxValue));
        foreach (double bad in new[] { -1d, double.NaN, double.PositiveInfinity, double.MaxValue })
            Assert.Null(MacDesktopActivity.Seconds(bad));
    }

    [Fact]
    public void OnlyAnEntireSleepingDesktopCountsAsOff()
    {
        uint[] ids = [42, 71, 0];
        Assert.Equal(ScrolllerAwayRule.DisplayOff, MacDesktopActivity.Power(0, ids, 2, _ => 1));
        Assert.Equal(ScrolllerAwayRule.DisplayOn, MacDesktopActivity.Power(0, ids, 2, id => id == 42 ? 0u : 1u));
        Assert.Equal(ScrolllerAwayRule.DisplayOn, MacDesktopActivity.Power(0, ids, 2, id => id == 71 ? 0u : 1u));
        Assert.Equal(ScrolllerAwayRule.DisplayOff, MacDesktopActivity.Power(0, ids, 1, _ => 1));
    }

    [Fact]
    public void IncompleteTopologyCannotWakeOrBlankTheTracker()
    {
        static uint Unexpected(uint id) => throw new InvalidOperationException();
        Assert.Null(MacDesktopActivity.Power(1, [1, 0], 1, Unexpected));
        Assert.Null(MacDesktopActivity.Power(0, [0, 0], 1, Unexpected));
        Assert.Null(MacDesktopActivity.Power(0, [1, 2], 2, Unexpected));
        Assert.Null(MacDesktopActivity.Power(0, [1, 2], 3, Unexpected));
        Assert.Null(MacDesktopActivity.Power(0, [1, 0], 0, Unexpected));
    }

    [Fact]
    public void SandboxedChecksDoNotReadDesktopIdleTime()
    {
        Assert.True(SandboxNet.Active);
        Assert.Null(MacDesktopActivity.IdleSeconds());
    }
}
