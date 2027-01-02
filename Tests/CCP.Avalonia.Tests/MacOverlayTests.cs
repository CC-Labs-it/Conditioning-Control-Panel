using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class MacOverlayTests
{
    [Theory]
    [InlineData("NSWindow", 42, true)]
    [InlineData("NSVIEW", 42, true)]
    [InlineData("NSView", 0, false)]
    [InlineData("HWND", 42, false)]
    [InlineData("XID", 42, false)]
    [InlineData("NSWindowController", 42, false)]
    public void OnlyAppKitDescriptorsAreCandidates(string name, int value, bool expected) =>
        Assert.Equal(expected, MacOverlay.Supports(new PlatformHandle(new IntPtr(value), name)));

    [Fact]
    public void MissingHandleAndHeadlessWindowsCannotChangeNativeState() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        Assert.False(MacOverlay.Supports(null));
        var window = new Window();
        try
        {
            Assert.False(MacOverlay.SetClickThrough(window, true));
            Assert.False(MacOverlay.Configure(window, true, true));
            Assert.False(MacOverlay.SetOpacity(window, 0.3));
            Assert.False(MacOverlay.Stack(window, true));
            Assert.False(MacOverlay.Passive(window));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void SpacesMaskMatchesTheAppKitProbe() => Assert.Equal(0x151, MacOverlay.Spaces);

    [Theory]
    [InlineData(1, true, 12.25, 12, 12)]
    [InlineData(2, false, 59.75, 24, 24)]
    [InlineData(1.5, true, 12.25, 18, 18)]
    public void UsesTheLocalScaleAndViewDirection(double scale, bool flipped, double y, int px, int py) =>
        Assert.Equal<PixelPoint?>(new PixelPoint(px, py), MacPointer.Local(12.25, y, new Size(112, 72), scale, flipped));

    [Theory]
    [InlineData(-0.1, 0, 1)]
    [InlineData(0, -0.1, 2)]
    [InlineData(112, 0, 1)]
    [InlineData(0, 72, 1)]
    [InlineData(0, 0, 0)]
    [InlineData(double.NaN, 0, 1)]
    [InlineData(0, 0, double.PositiveInfinity)]
    public void InvalidOrOutsidePointsAreIgnored(double x, double y, double scale) =>
        Assert.Null(MacPointer.Local(x, y, new Size(112, 72), scale, true));

    [Fact]
    public void ProbeTileUsesTheSameOutsideInsideOutsideSequenceAndExcludesFarEdges()
    {
        var input = new MacOverlay.Input();
        var rects = new[] { new PixelRect(28, 20, 56, 32), new PixelRect(0, 0, 112, 72) };
        input.Region(rects, 1, null);
        rects[0] = default;
        Assert.True(input.Poll);
        Assert.True(input.Through(new PixelPoint(4, 4)));
        Assert.False(input.Through(new PixelPoint(56, 36)));
        Assert.True(input.Through(new PixelPoint(27, 36)));
        Assert.False(input.Through(new PixelPoint(28, 20)));
        Assert.True(input.Through(new PixelPoint(84, 36)));
        Assert.True(input.Through(new PixelPoint(56, 52)));
        Assert.True(input.Through(null));
    }

    [Fact]
    public void SwitchingToWholeWindowInputOrClearingTheUnionStopsPolling()
    {
        var input = new MacOverlay.Input();
        var rects = new[] { new PixelRect(50, 50, 10, 10) };
        input.Region(rects, 1, (x, y) => x == 9 && y == 4);
        Assert.False(input.Through(new PixelPoint(9, 4)));
        Assert.False(input.Through(new PixelPoint(50, 50)));
        Assert.True(input.Through(new PixelPoint(9, 5)));
        input.Set(false);
        Assert.False(input.Poll);
        Assert.False(input.Ignore);
        Assert.False(input.Through(new PixelPoint(1, 1)));
        input.Region(rects, 0, (x, _) => x == 5);
        Assert.True(input.Poll);
        Assert.False(input.Through(new PixelPoint(5, 1)));
        input.Region(rects, 0, null);
        Assert.True(input.Ignore);
        Assert.False(input.Poll);
        Assert.True(input.Through(new PixelPoint(5, 1)));
    }
}
