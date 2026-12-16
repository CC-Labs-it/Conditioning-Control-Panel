using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Safety;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// Gentle visuals (photosensitivity switch, 2026-10-14): the pure rules every surface reads.
/// Each surface's wiring is covered next to that surface; these pin the shared arithmetic.
/// </summary>
[Collection(SessionStatics.Name)]
public class GentleVisualsTests
{
    [Theory]
    [InlineData(0.0, 0.75)]   // an instant appear becomes the gentle fade
    [InlineData(0.4, 0.75)]
    [InlineData(1.5, 1.5)]    // a surface that already fades slower keeps its own length
    public void Fade_OnlyEverLengthens(double normal, double expected)
        => Assert.Equal(expected, GentleVisuals.Fade(normal, on: true, gentleSeconds: 0.75), 6);

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.4)]
    public void Fade_OffLeavesTheSurfaceAlone(double normal)
        => Assert.Equal(normal, GentleVisuals.Fade(normal, on: false, gentleSeconds: 2.0), 6);

    [Fact]
    public void Fade_ClampsAnOutOfRangeChoice()
    {
        Assert.Equal(GentleVisuals.MaxFadeSeconds, GentleVisuals.Fade(0, true, 99), 6);
        Assert.Equal(GentleVisuals.RiseFloorMs / 1000.0, GentleVisuals.Fade(0, true, 0.01), 6);
        Assert.Equal(0.0, GentleVisuals.Fade(double.NaN, false, 1), 6);
    }

    // B33 (review G5): the 0.25 s choice stays stored and listed, but the fade the switch hands out never rises
    // faster than its own 300 ms floor.
    [Theory]
    [InlineData(0.25, 0.3)]
    [InlineData(0.5, 0.5)]
    [InlineData(2.0, 2.0)]
    public void The_fade_handed_out_is_never_under_the_rise_floor(double chosen, double expected)
    {
        Assert.Equal(expected, GentleVisuals.GentleSeconds(chosen), 6);
        Assert.Equal(expected, GentleVisuals.Fade(0, on: true, gentleSeconds: chosen), 6);
        Assert.Equal(0.0, GentleVisuals.Fade(0, on: false, gentleSeconds: chosen), 6);
        var s = new AppSettings { GentleFadeSeconds = chosen };
        Assert.Equal(chosen, s.GentleFadeSeconds, 6);   // the stored choice is untouched
    }

    [Fact]
    public void The_live_fade_with_the_quarter_second_choice_is_the_rise_floor()
    {
        var previous = ConditioningControlPanel.CoreSettings.ServiceProvider;
        var service = new SettingsService(System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"ccp-gentle-{System.Guid.NewGuid():N}.json"));
        try
        {
            ConditioningControlPanel.CoreSettings.ServiceProvider = () => service;
            service.Current.GentleFadeSeconds = 0.25;
            service.Current.GentleVisuals = false;
            Assert.Equal(0.0, GentleVisuals.FadeSeconds, 6);
            service.Current.GentleVisuals = true;
            Assert.Equal(GentleVisuals.RiseFloorMs / 1000.0, GentleVisuals.FadeSeconds, 6);
            Assert.Equal(GentleVisuals.RiseFloorMs, GentleVisuals.FadeMs(0));
        }
        finally { ConditioningControlPanel.CoreSettings.ServiceProvider = previous; }
    }

    [Theory]
    [InlineData(100, 0.5, 200)]
    [InlineData(100, 0.25, 400)]
    [InlineData(100, 1.0, 100)]
    [InlineData(100, 4.0, 100)]   // speed never goes above 1: gentle can only slow things down
    [InlineData(100, 0.0, 400)]   // nor below the floor
    public void ScaleDelay_SlowsByTheChosenSpeed(double delay, double speed, double expected)
        => Assert.Equal(expected, GentleVisuals.ScaleDelayMs(delay, speed), 6);

    [Theory]
    [InlineData(40, true, GentleVisuals.RiseFloorMs)]
    [InlineData(500, true, 500)]
    [InlineData(40, false, 40)]
    public void Rise_HasAFloorWhileOn(int normal, bool on, int expected)
        => Assert.Equal(expected, GentleVisuals.RiseMs(normal, on));

    [Fact]
    public void Settings_ClampAndDefault()
    {
        var s = new AppSettings();
        Assert.False(s.GentleVisuals);
        Assert.Equal(GentleVisuals.DefaultFadeSeconds, s.GentleFadeSeconds, 6);
        Assert.Equal(GentleVisuals.DefaultSpeed, s.GentleSpeed, 6);
        s.GentleFadeSeconds = 10; s.GentleSpeed = 3;
        Assert.Equal(GentleVisuals.MaxFadeSeconds, s.GentleFadeSeconds, 6);
        Assert.Equal(GentleVisuals.MaxSpeed, s.GentleSpeed, 6);
    }

    [Fact]
    public void Choices_StayInsideTheClamp()
    {
        foreach (var f in GentleVisuals.FadeChoices) Assert.Equal(f, GentleVisuals.ClampFade(f), 6);
        foreach (var v in GentleVisuals.SpeedChoices) Assert.Equal(v, GentleVisuals.ClampSpeed(v), 6);
    }
}
