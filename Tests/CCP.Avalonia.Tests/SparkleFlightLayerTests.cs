using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Services.Prizes;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Row ctrl-sparkle-flight, the drawing (WPF Controls/SparkleFlightLayer.cs, SparkleStar.cs): the one star
/// picture loads, stars fly the Core paths and land once each, a landing pings, Clear drops everything without a
/// landing, and the kick rises then settles back on one.</summary>
public sealed class SparkleFlightLayerTests
{
    [Fact]
    public void StarsFlyTheirPathsAndLandOnceEach() => AvaloniaTestDispatcher.Run(() =>
    {
        CounterSheetViewTests.Platform();
        Assert.NotNull(SparkleStar.Shared);
        var layer = new SparkleFlightLayer();
        var root = new Panel { Background = new SolidColorBrush(Color.FromRgb(0x14, 0x0C, 0x1E)) };
        root.Children.Add(layer);
        var w = new Window { Width = 600, Height = 400, Content = root };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        var landed = new List<int>();
        var paths = SparkleFlightPlan.Gain(300, 360, 520, 30, 16, new System.Random(7));
        layer.Fly(paths, landed.Add);
        Assert.Equal(16, layer.StarsInAir);
        layer.FrameAt(800);
        layer.Ping(new Point(520, 30), big: false);
        CounterSheetViewTests.ShootIf(w, "star-flight-layer.png");
        layer.FrameAt(SparkleFlightPlan.WatchdogMs);
        Assert.Equal(0, layer.StarsInAir);
        Assert.Equal(16, landed.Count);
        Assert.Equal(16, new HashSet<int>(landed).Count);   // each star lands once

        layer.Fly(paths, landed.Add);
        layer.Clear();   // panic: the stars just go, no landing runs
        layer.FrameAt(SparkleFlightPlan.WatchdogMs);
        Assert.Equal(16, landed.Count);
        w.Close();
    });

    [Fact]
    public void TheWalletKickRisesThenSettlesOnOne()
    {
        Assert.Equal(1, StarKick.At(0, 0.45, 90, 340, 0.8));
        Assert.Equal(1.45, StarKick.At(90, 0.45, 90, 340, 0.8), 3);
        Assert.Equal(1, StarKick.At(340, 0.45, 90, 340, 0.8));
        Assert.InRange(StarKick.At(250, 0.45, 90, 340, 0.8), 0.9, 1.2);   // the back-ease dips under and settles
    }
}
