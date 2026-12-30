using ConditioningControlPanel.Services;
using Xunit;

namespace ConditioningControlPanel.Tests;

public class SpiralFramesTests
{
    [Theory]
    [InlineData(-5, 100)]
    [InlineData(0, 100)]
    [InlineData(9, 100)]
    [InlineData(10, 10)]
    [InlineData(16, 16)]
    [InlineData(30, 30)]
    [InlineData(500, 500)]
    [InlineData(1200, 1200)]
    [InlineData(2000, 2000)]
    [InlineData(3500, 2000)]
    public void NormalizeDelayMs_AppliesBrowserDefaultAndCap(int rawMs, int expectedMs)
        => Assert.Equal(expectedMs, SpiralFrames.NormalizeDelayMs(rawMs));

    [Fact]
    public void Plan_UsesNormalizedDelayAndCapsStridedDelayAt2000Ms()
    {
        // Corrupt < 10 ms falls back to 100 ms; valid 10..20 ms delays are preserved
        Assert.Equal((640, 480, 12, 1, 100), SpiralFrames.Plan(640, 480, 12, 0));
        Assert.Equal((640, 480, 12, 1, 10), SpiralFrames.Plan(640, 480, 12, 10));
        Assert.Equal((640, 480, 12, 1, 16), SpiralFrames.Plan(640, 480, 12, 16));
        // Long hold (800 ms) with stride 3 is capped at 2000 ms
        Assert.Equal((1280, 853, 72, 2, 1600), SpiralFrames.Plan(2400, 1600, 120, 800));
        Assert.Equal((1280, 853, 72, 4, 2000), SpiralFrames.Plan(2400, 1600, 240, 800));
    }
}
