using System;
using Avalonia;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>7.5.0 on X11 (Linux desk run 2026-12-21, 1366x768): the tube was fitted after its window was already up at
/// the whole 780x1080 canvas, and the first dock undid the resize that was still on its way, so she stood at full size
/// over the rail's Settings and EMI buttons and off the bottom of the screen. She is fitted before the window opens,
/// and a size the window manager took back is asked for again.</summary>
public sealed partial class AvatarTubeWindowingTests
{
    /// <summary>The fit is in the window's Width and Height by the time it opens, so the window maps at that size and
    /// no resize follows the map.</summary>
    [Fact]
    public System.Threading.Tasks.Task TheTubeIsFittedBeforeItsWindowOpens() => Run(detached: false, (main, tube) =>
    {
        var wide = (Work: new PixelRect(0, 0, 2560, 1380), Scaling: 1.0);
        var small = (Work: new PixelRect(0, 0, 1366, 768), Scaling: 1.0);
        var on = wide;
        tube.TubeMonitorOf = _ => on;
        tube.Hide();
        Dispatcher.UIThread.RunJobs();
        tube.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(AvatarTubeWindow.FitScaleFor(wide.Work, wide.Scaling), tube.FitScaleFactor, 6);

        tube.Hide();
        Dispatcher.UIThread.RunJobs();
        on = small;
        double widthAtOpen = double.NaN;
        void OnOpened(object? sender, EventArgs e) => widthAtOpen = tube.Width;
        tube.Opened += OnOpened;
        try { tube.Show(); }
        finally { tube.Opened -= OnOpened; }

        double fit = AvatarTubeWindow.FitScaleFor(small.Work, small.Scaling);
        Assert.Equal(fit, tube.FitScaleFactor, 6);
        Assert.InRange(widthAtOpen, 780 * fit, 780 * fit + 1);   // on whole pixels, rounded up as the layout pass rounds
        Assert.Equal(0, tube.SizeRepairs);
    });

    /// <summary>A window that does not have the fitted size is given it again, and a window manager that keeps its own
    /// size for her is asked three times a fit and then left alone.</summary>
    [Fact]
    public System.Threading.Tasks.Task AFitTheWindowManagerTookBackIsAskedForAgain() => Run(detached: false, (main, tube) =>
    {
        var want = tube.FittedSize;
        tube.CheckFittedSize();
        Assert.Equal(0, tube.SizeRepairs);   // the window has its fitted size: nothing to ask for

        // The window manager put her back at the whole canvas and the window took that for its Width and Height.
        tube.Width = 780;
        tube.Height = 1080;
        Dispatcher.UIThread.RunJobs();
        tube.CheckFittedSize();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, tube.SizeRepairs);
        Assert.Equal(want.Width, tube.Width, 3);
        Assert.InRange(tube.ClientSize.Width, want.Width - 1, want.Width + 1);
        Assert.InRange(tube.ClientSize.Height, want.Height - 1, want.Height + 1);

        // The resize never came back: Width and Height still hold the fit, the platform window does not.
        tube.PlatformSizeOf = _ => new Size(780, 1080);
        for (int attempt = 1; attempt <= 5; attempt++) tube.CheckFittedSize(attempt);
        Assert.Equal(1 + 3, tube.SizeRepairs);
        Assert.Equal(want.Width, tube.Width, 3);
    });
}
