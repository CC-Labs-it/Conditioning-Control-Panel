using ConditioningControlPanel.SuperCore;
using Xunit;

public class SteamReachTests
{
    [Fact]
    public void PartialReachLeavesTheMiddleClear()
    {
        var field = new SteamField(1920, 1080) { Drift = 0 };
        var level = SteamOptions.Level(240, 240, 65);
        Assert.Equal(0.65, level, 8);
        field.Settle(level, 1);
        Assert.True(field.At(960, 100) > 0);
        Assert.Equal(0, field.At(960, 400), 6);
        Assert.Equal(1.5, SteamOptions.Level(240, 240, 100));
    }
}
