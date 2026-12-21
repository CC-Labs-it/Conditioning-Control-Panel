using ConditioningControlPanel.Avalonia.Views.Overlays;
using Xunit;

namespace CCP.Avalonia.Tests;

public class SnowPacingTests
{
    [Fact]
    public void NormalIdleBeatsAndSingleStallsDoNotParkThePanel()
    {
        var pressure = new ConditioningControlPanel.Avalonia.Controls.Fx.IdleFramePressure();
        bool Sample(int ms) => pressure.Sample(System.TimeSpan.FromMilliseconds(ms), true);
        for (int i = 0; i < 50; i++) Assert.False(Sample(i * 67));
        Assert.False(Sample(3900));
        Assert.False(Sample(3967));
        for (int i = 1; i < 6; i++) Assert.False(Sample(3967 + i * 150));
        Assert.True(Sample(3967 + 6 * 150));
        Assert.False(Sample(5200));
        Assert.True(pressure.Reset());
        Assert.False(pressure.Reset());
        Assert.False(Sample(5500));
    }

    [Fact]
    public void SustainedLoadBacksOffAndSmoothFramesRestoreTheRequestedDensity()
    {
        var clock = new SnowPacing();
        double now = 0;
        void Run(int count, double seconds)
        {
            for (int i = 0; i < count; i++) clock.Step(now += seconds, true);
        }
        Run(80, 1d / 30);
        Run(1, .6);
        Run(80, 1d / 30);
        Assert.Equal(30, clock.Rate);
        Run(55, .1);
        Assert.Equal(15, clock.Rate);
        Assert.Equal(.5f, clock.Scale);
        for (int i = 0; i < 265; i++) clock.Step(now += 1d / clock.Rate, true);
        Assert.Equal(30, clock.Rate);
        Assert.Equal(1f, clock.Scale);
    }

    [Fact]
    public void IntentionalIdleCadenceDoesNotCountAsMissedFrames()
    {
        var clock = new SnowPacing();
        for (int i = 0; i < 80; i++) Assert.False(clock.Step(i / 15d, true, idle: true));
        Assert.Equal(1f, clock.Scale);
    }

    [Fact]
    public void DisablingAutoOrStoppingTheFallResetsTheBudget()
    {
        var clock = new SnowPacing();
        for (int i = 0; i < 30; i++) clock.Step(i * .12, true);
        Assert.Equal(15, clock.Rate);
        Assert.True(clock.Step(4, false));
        Assert.Equal(30, clock.Rate);
        Assert.False(clock.Step(1000, true));
    }
}
