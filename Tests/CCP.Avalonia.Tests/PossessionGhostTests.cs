using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Possession;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class PossessionGhostTests
{
    [Fact]
    public void CaptureIgnoresAndRestoresTargetTransform() => AvaloniaTestDispatcher.Run(() =>
    {
        var transform = new TranslateTransform(40, 15);
        var target = new Border { Width = 50, Height = 30, RenderTransform = transform };
        var layer = new Canvas();
        var window = new Window { Width = 200, Height = 100, Content = new Grid { Children = { target, layer } } };
        window.Show(); Dispatcher.UIThread.RunJobs();
        try
        {
            var transformed = target.TransformToVisual(layer)!.Value;
            using var ghost = Assert.IsType<PossessionGhost>(PossessionGhost.Capture(target, layer));
            Assert.Same(transform, target.RenderTransform);
            Assert.Equal(transformed, target.TransformToVisual(layer)!.Value);
            Assert.Equal(50, ghost.Image.Width, 3);
            Assert.Equal(30, ghost.Image.Height, 3);
            Assert.Equal(transformed.M31 - 40, Canvas.GetLeft(ghost.Image), 3);
            Assert.Equal(transformed.M32 - 15, Canvas.GetTop(ghost.Image), 3);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ExplodeIntoTilesReplacesGhostAndPanicClearsTiles() => AvaloniaTestDispatcher.Run(() =>
    {
        var target = new Border { Width = 60, Height = 30 };
        var layer = new Canvas();
        var window = new Window { Width = 200, Height = 100, Content = new Grid { Children = { target, layer } } };
        window.Show(); Dispatcher.UIThread.RunJobs();
        try
        {
            var ghost = Assert.IsType<PossessionGhost>(PossessionGhost.Capture(target, layer));
            var x = Canvas.GetLeft(ghost.Image); var y = Canvas.GetTop(ghost.Image);
            var tiles = ghost.ExplodeIntoTiles(3, 2);
            Assert.Equal(6, tiles.Count);
            Assert.DoesNotContain(ghost.Image, layer.Children);
            Assert.Equal(6, layer.Children.Count);
            Assert.Equal(20, tiles[5].Width, 3);
            Assert.Equal(15, tiles[5].Height, 3);
            Assert.Equal(x + 40, Canvas.GetLeft(tiles[5]), 3);
            Assert.Equal(y + 15, Canvas.GetTop(tiles[5]), 3);
            PossessionRuntime.UndoAllLive();
            Assert.Empty(layer.Children);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void CaptureHideRestorePreservesControlState() => AvaloniaTestDispatcher.Run(() =>
    {
        var target = new Border { Width = 50, Height = 30, Opacity = 0.4, IsHitTestVisible = true };
        var layer = new Canvas { IsHitTestVisible = false };
        var window = new Window { Width = 200, Height = 100, Content = new Grid { Children = { target, layer } } };
        window.Show(); Dispatcher.UIThread.RunJobs();
        try
        {
            using var ghost = Assert.IsType<PossessionGhost>(PossessionGhost.Capture(target, layer));
            Assert.False(ghost.Image.IsHitTestVisible);
            Assert.False(layer.IsHitTestVisible);
            Assert.Single(layer.Children);
            ghost.Hide(true);
            Assert.Equal(0, target.Opacity);
            Assert.False(target.IsHitTestVisible);
            Assert.True(target.IsVisible);
            ghost.Restore();
            Assert.Equal(0.4, target.Opacity);
            Assert.True(target.IsHitTestVisible);
            Assert.True(target.IsVisible);
            Assert.Empty(layer.Children);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void PanicRestoresEveryCapturedControl() => AvaloniaTestDispatcher.Run(() =>
    {
        var first = new Border { Width = 30, Height = 20, Opacity = 0.3 };
        var second = new Border { Width = 30, Height = 20, IsHitTestVisible = false };
        var layer = new Canvas { IsHitTestVisible = false };
        var window = new Window { Width = 200, Height = 100,
            Content = new Grid { Children = { new StackPanel { Children = { first, second } }, layer } } };
        window.Show(); Dispatcher.UIThread.RunJobs();
        try
        {
            var a = Assert.IsType<PossessionGhost>(PossessionGhost.Capture(first, layer));
            var b = Assert.IsType<PossessionGhost>(PossessionGhost.Capture(second, layer));
            a.Hide(); b.Hide(true);
            PossessionRuntime.UndoAllLive();
            Assert.Equal(0.3, first.Opacity);
            Assert.Equal(1, second.Opacity);
            Assert.False(second.IsHitTestVisible);
            Assert.True(first.IsVisible); Assert.True(second.IsVisible);
            Assert.Empty(layer.Children);
        }
        finally { PossessionRuntime.UndoAllLive(); window.Close(); }
    });
}
