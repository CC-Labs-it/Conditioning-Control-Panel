using Avalonia;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;
using Display = ConditioningControlPanel.Avalonia.Platform.MacDisplayGeometry.Display;

namespace CCP.Avalonia.Tests;

// Synthetic geometry only. No desktop, physical monitor or native framework is needed.
public sealed class MacDisplayGeometryTests
{
    private static readonly Display Main = new(new PixelRect(0, 0, 1440, 900),
        new PixelSize(2880, 1800), 320, 200);
    private static readonly Display Right = new(new PixelRect(1440, -180, 1920, 1080),
        new PixelSize(1920, 1080), 528, 297);
    private static readonly Display Left = new(new PixelRect(-1280, 80, 1280, 720),
        new PixelSize(2560, 1440), 600, 337.5);

    [Theory]
    [InlineData(0, 0, 1440, 900, 32, 20)]
    [InlineData(0, 0, 2880, 1800, 32, 20)]
    [InlineData(1440, -180, 1920, 1080, 52.8, 29.7)]
    [InlineData(2880, -360, 1920, 1080, 52.8, 29.7)]
    [InlineData(-1280, 80, 1280, 720, 60, 33.75)]
    [InlineData(-1280, 80, 2560, 1440, 60, 33.75)]
    [InlineData(-2560, 160, 2560, 1440, 60, 33.75)]
    public void MixedScalesKeepThePhysicalSizeOfTheUniqueDisplay(int x, int y, int width, int height,
        double widthCm, double heightCm)
    {
        var target = new PixelRect(x, y, width, height);
        var size = MacDisplayGeometry.Match(target, [Right, Left, Main]);
        Assert.Equal((widthCm, heightCm), size!.Value);
    }

    [Theory]
    [InlineData(500, 480, 90)]
    [InlineData(480, 500, 270)]
    [InlineData(500, 480, -90)]
    public void NearSquareRotatedPanelsKeepTheCorrectLongAxis(int width, int height, int rotation)
    {
        var panel = new Display(new PixelRect(0, 0, 960, 1000), new PixelSize(960, 1000), width, height, rotation);
        Assert.Equal((48d, 50d), MacDisplayGeometry.Match(panel.Points, [panel])!.Value);
        var square = panel with { Points = new PixelRect(0, 0, 1000, 1000), Backing = new PixelSize(1000, 1000) };
        Assert.Null(MacDisplayGeometry.Match(square.Points, [square]));
    }

    [Fact]
    public void SameSizedDisplaysAreDistinguishedByPosition()
    {
        var other = Right with { Points = new PixelRect(-1920, 0, 1920, 1080), WidthMm = 640, HeightMm = 360 };
        Assert.Equal((64d, 36d), MacDisplayGeometry.Match(other.Points, [Right, Main, other])!.Value);
        Assert.Equal((52.8, 29.7), MacDisplayGeometry.Match(Right.Points, [other, Right, Main])!.Value);
    }

    [Fact]
    public void ABackingOriginThatCouldAlsoBeAnotherScreenIsAmbiguous()
    {
        var near = new Display(new PixelRect(1440, 0, 1280, 720), new PixelSize(1280, 720), 480, 270);
        var far = near with { Points = new PixelRect(2880, 0, 1280, 720) };
        Assert.Null(MacDisplayGeometry.Match(far.Points, [Main, near, far]));
        Assert.Null(MacDisplayGeometry.Match(far.Points, [far, near with { WidthMm = 0 }, Main]));
    }

    [Fact]
    public void EvenPartialOverlapInThePointLayoutIsAmbiguous()
    {
        var overlapping = Right with { Points = new PixelRect(1439, 0, 1920, 1080) };
        Assert.Null(MacDisplayGeometry.Match(overlapping.Points, [overlapping, Main]));
    }

    [Fact]
    public void NoDesktopOrIncompleteSnapshotHasNoAnswer()
    {
        Assert.Null(MacDisplayGeometry.Match(Main.Points, null));
        Assert.Null(MacDisplayGeometry.Match(Main.Points, []));
        Assert.Null(MacDisplayGeometry.Match(Right.Points, [Right]));
        Assert.Null(MacDisplayGeometry.Match(Main.Points, [Main, Main]));
        Assert.Null(MacDisplayGeometry.Match(Main.Points, [Main, default]));
        Assert.Null(MacDisplayGeometry.Match(Main.Points, [Main with { Mirrored = true }]));
        Assert.Null(MacDisplayGeometry.Match(Main.Points, [Main with { Backing = new PixelSize(1440, 901) }]));
    }

    [Theory]
    [InlineData(1441, -180, 1920, 1080)]
    [InlineData(1440, -179, 1920, 1080)]
    [InlineData(1440, -180, 1919, 1080)]
    [InlineData(1440, -180, 1920, 1079)]
    [InlineData(1440, -180, 0, 0)]
    [InlineData(2880, -180, 1920, 1080)]
    public void ACloseRectangleOrAMixedPairOfAxesIsNotAMatch(int x, int y, int width, int height) =>
        Assert.Null(MacDisplayGeometry.Match(new PixelRect(x, y, width, height), [Right, Main]));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(double.NaN, 200)]
    [InlineData(320, double.PositiveInfinity)]
    [InlineData(200, 320)]
    [InlineData(6000, 3750)]
    public void UnknownOrImplausibleDimensionsLeaveTheEstimateInCharge(double width, double height) =>
        Assert.Null(MacDisplayGeometry.Match(Main.Points, [Main with { WidthMm = width, HeightMm = height }]));

    [Theory]
    [InlineData(90)]
    [InlineData(270)]
    [InlineData(-90)]
    public void PortraitHandlesBothRotatedAndOriginalPhysicalDimensions(double rotation)
    {
        var portrait = new Display(new PixelRect(0, 0, 900, 1440), new PixelSize(1800, 2880), 320, 200, rotation);
        Assert.Equal((20d, 32d), MacDisplayGeometry.Match(portrait.Points, [portrait])!.Value);
        var rotated = portrait with { WidthMm = 200, HeightMm = 320 };
        Assert.Equal((20d, 32d), MacDisplayGeometry.Match(portrait.Points, [rotated])!.Value);
        Assert.Equal(portrait.Backing, MacDisplayGeometry.OrientedBacking(portrait.Points,
            new PixelSize(1440, 900), Main.Backing, rotation)!.Value);
        Assert.Equal(portrait.Backing, MacDisplayGeometry.OrientedBacking(portrait.Points,
            new PixelSize(900, 1440), portrait.Backing, rotation)!.Value);
    }

    [Fact]
    public void AChangedModeMustAgreeWithTheLayout()
    {
        Assert.Null(MacDisplayGeometry.OrientedBacking(Main.Points, new PixelSize(900, 1440), Main.Backing, 0));
        Assert.Null(MacDisplayGeometry.OrientedBacking(Main.Points, new PixelSize(1439, 900), Main.Backing, 90));
        Assert.Null(MacDisplayGeometry.Match(Main.Points, [Main with { Rotation = 45 }]));
    }
}
