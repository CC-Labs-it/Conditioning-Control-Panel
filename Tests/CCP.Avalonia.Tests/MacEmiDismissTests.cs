using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MacEmiDismissTests
{
    [Theory]
    [InlineData("NSWindow", 7, true)]
    [InlineData("NSView", 7, true)]
    [InlineData("NSWINDOW", 0, false)]
    [InlineData("Headless", 7, false)]
    [InlineData(null, 0, false)]
    public void OnlyAnAppKitSurfaceCanReplacePolling(string? descriptor, int handle, bool expected) =>
        Assert.Equal(expected, MacEmiDismiss.NativeSurface(descriptor, handle));

    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static Window Target()
    {
        var window = new Window
        {
            Width = 960, Height = 140,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Position = new PixelPoint(40, 50),
            Content = new Border { Background = Brushes.Black }
        };
        window.Show();
        HeadlessPointerFrame.Render(window);
        return window;
    }

    private static void Click(Window window, Point position, MouseButton button)
    {
        window.MouseDown(position, button);
        window.MouseUp(position, button);
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public Task LocalPressReachesTheOriginalTargetAndOnlyTheActiveListener() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var observed = new List<PixelPoint?>();
        using var listener = MacEmiDismiss.Listen((at, key) =>
        {
            Assert.False(key);
            observed.Add(at);
        });
        // A window created after opening the panel also participates.
        var window = Target();
        try
        {
            int delivered = 0;
            ((Border)window.Content!).PointerPressed += (_, e) =>
            {
                Assert.False(e.Handled);
                delivered++;
                e.Handled = true;
            };
            var first = new Point(32, 45);
            var second = new Point(120, 55);
            Click(window, first, MouseButton.Left);
            Click(window, second, MouseButton.Right);
            Click(window, second, MouseButton.Middle);
            Assert.Equal(3, delivered);
            Assert.Equal(new PixelPoint?[] { window.PointToScreen(first), window.PointToScreen(second) }, observed);

            listener.Dispose();
            Click(window, first, MouseButton.Left);
            Assert.Equal(4, delivered);
            Assert.Equal(2, observed.Count);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task OptionsFoldOnAnotherWindowAndReleaseTheirListenerBetweenOpenings() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        int presses = 0, polls = 0;
        var panel = new EmiOptionsWindow
        {
            StartDismissListener = notify => MacEmiDismiss.Listen((at, key) => { presses++; notify(at, key); }),
            ReadPointer = () => { polls++; return null; }
        };
        var target = Target();
        try
        {
            var outside = new Point(900, 60);
            panel.OpenPanel();
            Assert.True(panel.IsOpen);
            Click(target, outside, MouseButton.Middle);
            Assert.True(panel.IsOpen);
            Click(target, outside, MouseButton.Right);
            Assert.False(panel.IsOpen);
            Click(target, outside, MouseButton.Left);
            Assert.Equal(1, presses);

            panel.OpenPanel();
            Click(target, outside, MouseButton.Left);
            Assert.False(panel.IsOpen);
            Assert.Equal(2, presses);
            Assert.Equal(0, polls);
        }
        finally { panel.Kill(); target.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task RingKeepsTheBodyHotAndStopsListeningOnClose() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var target = Target();
        var inside = new Point(400, 70);
        var center = target.PointToScreen(inside);
        var body = new PixelRect(center.X - 30, center.Y - 40, 60, 80);
        int presses = 0;
        var ring = new EmiRingWindow(body, center)
        {
            StartDismissListener = notify => MacEmiDismiss.Listen((at, key) => { presses++; notify(at, key); })
        };
        try
        {
            ring.OpenRing();
            Assert.True(ring.IsOpen);
            Click(target, inside, MouseButton.Left);
            Assert.True(ring.IsOpen);
            Assert.Equal(1, presses);
            ring.CloseRing();
            Click(target, inside, MouseButton.Right);
            Assert.Equal(1, presses);
        }
        finally { ring.Kill(); target.Close(); }
        return Task.CompletedTask;
    });
}
