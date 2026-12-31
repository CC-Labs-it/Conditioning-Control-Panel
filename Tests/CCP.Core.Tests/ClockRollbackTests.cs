using System;
using ConditioningControlPanel.Services.Chaster;
using Xunit;

namespace CCP.Core.Tests;

public class ClockRollbackTests
{
    [Theory]
    [InlineData(0, 120)]
    [InlineData(-1, 120)]
    [InlineData(-2, 120)]
    [InlineData(1, 0)]
    [InlineData(-365, 0)]
    public void ClockCorrectionDoesNotResetPushOrUseCounts(int offset, int expected)
    {
        var local = new DateTime(2026, 12, 17);
        var day = CircesTab.DayKey(local);
        var state = new TabState { PushDay = day, PushDaySeconds = 120, UsesDay = day,
            Uses = new() { ["escape"] = 3 } };
        Assert.Equal(expected, CircesTab.PushedToday(state, local.AddDays(offset)));
        Assert.Equal(expected == 0 ? 0 : 3, CircesTab.UsesToday(state, "escape", local.AddDays(offset)));
        Assert.Equal(120, CircesTab.PushedToday(state, local));
    }
}
