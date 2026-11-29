using Avalonia;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WashTiles (WPF ConditioningControlPanel/Chaos/WashTiles.cs): one tile per screen in window DIPs.</summary>
public sealed class WashTilesTests
{
    [Fact]
    public void OneTilePerScreenRelativeToTheStage()
    {
        var tiles = WashTiles.For(new PixelRect(-1600, -200, 3520, 1280),
            new[] { new PixelRect(0, 0, 1920, 1080), new PixelRect(-1600, -200, 1600, 900) }, 1);
        Assert.Equal(new[] { new Rect(0, 0, 1600, 900), new Rect(1600, 200, 1920, 1080) }, tiles);
    }

    [Fact]
    public void ScalesCutsDedupesAndNeverEmpty()
    {
        var stage = new PixelRect(0, 0, 3840, 1080);
        Assert.Equal(new[] { new Rect(0, 0, 960, 540), new Rect(960, 0, 960, 540) },
            WashTiles.For(stage, new[] { new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1080), new PixelRect(1920, 0, 2400, 1080), new PixelRect(9000, 0, 10, 10) }, 2));
        Assert.Equal(new[] { new Rect(0, 0, 3840, 1080) }, WashTiles.For(stage, new PixelRect[0], 0));
    }
}
