using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using CCP.Avalonia.Testing;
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

    [Fact]
    public Task LayoutTilesRebuildsOnlyOnChangeAndDropsOldBindings() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var w = new SpiralOverlayWindow();
        Image[] Tiles() => ((Panel)w.Content!).Children.OfType<Image>().ToArray();
        var two = new[] { new Rect(0, 0, 100, 100), new Rect(100, 0, 100, 100) };
        w.LayoutTiles(two);
        var first = Tiles()[1];
        w.LayoutTiles(two.ToArray());
        Assert.Same(first, Tiles()[1]);
        w.LayoutTiles(new[] { new Rect(0, 0, 50, 50), new Rect(50, 0, 50, 50), new Rect(100, 0, 50, 50) });
        w.Spiral.Source = new WriteableBitmap(new PixelSize(1, 1), new Vector(96, 96));
        Assert.Null(first.Source);
        Assert.Same(w.Spiral.Source, Tiles()[2].Source);
        return Task.CompletedTask;
    });
}
