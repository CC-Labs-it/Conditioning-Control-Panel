using System;
using Avalonia;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MacStartupDisplayTests
{
    private static readonly PixelRect Main = new(0, 0, 1920, 1080);
    private static readonly PixelRect Left = new(-3840, -150, 3840, 2160);
    private static readonly PixelRect Above = new(135, -1080, 1920, 1080);

    private static PixelRect? UnexpectedLookup() => throw new InvalidOperationException();

    [Fact]
    public void EmptyAndInvalidSnapshotsDoNotChooseAnOrigin()
    {
        Assert.Equal(-1, MacStartupDisplay.Pick(Array.Empty<PixelRect>(), -1, UnexpectedLookup));
        Assert.Equal(-1, MacStartupDisplay.Pick(
            new[] { default(PixelRect), new PixelRect(int.MaxValue, 0, 1600, 900) }, 0, UnexpectedLookup));
    }

    [Fact]
    public void PrimaryAndSoleLiveScreenNeedNoKeyWindow()
    {
        Assert.Equal(1, MacStartupDisplay.Pick(new[] { Left, Main, Above }, 1, UnexpectedLookup));
        Assert.Equal(1, MacStartupDisplay.Pick(new[] { default(PixelRect), Above }, 0, UnexpectedLookup));
    }

    [Fact]
    public void MissingPrimaryOnlyUsesAnExactUniqueLocalKeyScreen()
    {
        var screens = new[] { Main, Left, Above };
        Assert.Equal(2, MacStartupDisplay.Pick(screens, -1, () => Above));
        Assert.Equal(1, MacStartupDisplay.Pick(screens, 6, () => Left));
        Assert.Equal(0, MacStartupDisplay.Pick(screens, -1, () => null));
        Assert.Equal(0, MacStartupDisplay.Pick(screens, -1, () => new PixelRect(136, -1080, 1920, 1080)));
        Assert.Equal(0, MacStartupDisplay.Pick(new[] { Main, Left, Left }, -1, () => Left));
    }

    [Fact]
    public void ShellSkipsTheEmptyPrimaryOnMacOnly()
    {
        var screens = new[] { default(PixelRect), Left };
        Assert.Equal(OperatingSystem.IsMacOS() ? 1 : 0, StartupPlacement.PickForShell(screens, 0, null));
    }

    [Fact]
    public void RetinaOnTheLeftAndFractionalScaleAboveKeepTheirDesktopOrigins()
    {
        Assert.Equal(new PixelPoint(-2320, 705),
            MacStartupDisplay.Center(Left, new PixelRect(-3840, -90, 3840, 2020), 400, 215, 2));
        Assert.Equal(new PixelPoint(845, -675),
            MacStartupDisplay.Center(Above, new PixelRect(135, -1056, 1920, 1032), 400, 215, 1.25));
    }

    [Fact]
    public void InvalidWorkAreasCannotSwitchTheSplashToManual()
    {
        Assert.Null(MacStartupDisplay.Center(Main, default, 400, 215, 1));
        Assert.Null(MacStartupDisplay.Center(Main, Left, 400, 215, 1));
        Assert.Null(MacStartupDisplay.Center(Main, new PixelRect(1919, 0, 1920, 1080), 400, 215, 1));
        Assert.Null(MacStartupDisplay.Center(Main, new PixelRect(0, int.MaxValue, 1920, 1080), 400, 215, 1));
    }

    [Fact]
    public void PartialOverlapIsClippedBeforeCentering()
    {
        var bounds = new PixelRect(-1920, 0, 1920, 1080);
        var work = new PixelRect(-2000, 24, 2012, 1016);
        Assert.Equal(new PixelPoint(-1160, 424), MacStartupDisplay.Center(bounds, work, 400, 215, 1));
    }

    [Fact]
    public void SmallWorkAreaKeepsTopLeftReachable()
    {
        var work = new PixelRect(-300, -176, 300, 176);
        Assert.Equal(work.Position, MacStartupDisplay.Center(new PixelRect(-300, -200, 300, 200), work, 400, 215, 1));
    }

    [Theory]
    [InlineData(double.NaN, 215, 1)]
    [InlineData(400, double.PositiveInfinity, 1)]
    [InlineData(0, 215, 1)]
    [InlineData(400, -1, 1)]
    [InlineData(400, 215, 0)]
    [InlineData(400, 215, double.NaN)]
    [InlineData(400, 215, double.PositiveInfinity)]
    [InlineData(double.MaxValue, 215, 2)]
    public void InvalidMeasurementsLeavePlacementToAvalonia(double width, double height, double scale) =>
        Assert.Null(MacStartupDisplay.Center(Main, Main, width, height, scale));
}
