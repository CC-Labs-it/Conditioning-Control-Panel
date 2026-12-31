using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Chaos;
using Xunit;
namespace CCP.Core.Tests;
public class HostedPageMotionTests
{
    [Theory]
    [InlineData(MotionLevel.Off, "--force-prefers-reduced-motion")]
    [InlineData(MotionLevel.Full, "--force-prefers-no-reduced-motion")]
    [InlineData(MotionLevel.Reduced, "--force-prefers-no-reduced-motion")]
    public void MotionFollowsSetting(MotionLevel level, string expected) => Assert.Equal(expected, HostedPageMotion.Argument(level));
    // B30/B31: a page's message hears the member's Motion setting and Gentle Visuals, never the Windows flag.
    [Theory]
    [InlineData(MotionLevel.Full, false, MotionLevel.Full, false)]
    [InlineData(MotionLevel.Full, true, MotionLevel.Reduced, true)]
    [InlineData(MotionLevel.Reduced, false, MotionLevel.Reduced, true)]
    [InlineData(MotionLevel.Reduced, true, MotionLevel.Reduced, true)]
    [InlineData(MotionLevel.Off, false, MotionLevel.Off, true)]
    [InlineData(MotionLevel.Off, true, MotionLevel.Off, true)]
    public void APageHearsMotionAndGentleVisuals(MotionLevel setting, bool gentle, MotionLevel page, bool reduced)
    {
        Assert.Equal(page, HostedPageMotion.ForPage(setting, gentle));
        Assert.Equal(reduced, HostedPageMotion.Reduced(setting, gentle));
    }
    [Fact]
    public void MergeCombinesFeatureListsAndKeepsLastValueForOtherNames() => Assert.Equal(
        "--disable-features=A,B,C --autoplay=last --force-prefers-no-reduced-motion",
        HostedPageMotion.Merge("--disable-features=A,B --autoplay=first --disable-features=B,C --autoplay=last", MotionLevel.Full));
    [Fact]
    public void MergeReplacesMotionSwitchAndKeepsOtherArguments() => Assert.Equal(
        "--autoplay-policy=no-user-gesture-required --force-prefers-no-reduced-motion",
        HostedPageMotion.Merge("--autoplay-policy=no-user-gesture-required --force-prefers-reduced-motion --force-prefers-reduced-motion", MotionLevel.Reduced));
}
