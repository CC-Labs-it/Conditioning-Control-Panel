using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// audit-c23 items 1 and 2: WPF's "via Scrolller" chip (Controls/ScrolllerCreditMark.cs) sits in the primary work
/// area's bottom-right corner, 12 px in and 10 px up, sized to its text, and fades out over ~200 ms when the last
/// holder lets go instead of vanishing.
/// </summary>
public sealed class ScrolllerCreditChipTests
{
    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    public void PlacesInTheWorkAreaCornerAtTheContentsSize(double scaling)
    {
        var area = new PixelRect(0, 0, 2560, 1400);   // a work area above a 40 px taskbar
        var r = ScrolllerCreditChip.Place(area, new Size(80, 19), scaling);
        Assert.Equal((int)Math.Ceiling(80 * scaling), r.Width);
        Assert.Equal((int)Math.Ceiling(19 * scaling), r.Height);
        Assert.Equal(area.Right - (int)Math.Round(12 * scaling), r.Right);
        Assert.Equal(area.Bottom - (int)Math.Round(10 * scaling), r.Bottom);
    }

    [Fact]
    public void NoMeasuredSizeFallsBackToWpfsDefault()
    {
        var r = ScrolllerCreditChip.Place(new PixelRect(0, 0, 1920, 1040), default, 1.0);
        Assert.Equal(new PixelRect(1920 - 90 - 12, 1040 - 20 - 10, 90, 20), r);
    }

    [Fact]
    public Task TheChipFitsItsTextAndFadesBeforeItGoes() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var skip = ChaosFlashOverlay.SkipPlatformChecksForTests;
        ChaosFlashOverlay.SkipPlatformChecksForTests = true;
        var (a, b) = (new object(), new object());
        try
        {
            Assert.True(ScrolllerCreditChip.Hold(a, new PixelRect(0, 0, 1920, 1080)));
            var w = Assert.IsType<Window>(ScrolllerCreditChip.CurrentWindow);
            var badge = Assert.IsType<ScrolllerCreditBadge>(w.Content);
            Assert.True(badge.Shown);
            // Sized to the badge, not a fixed 100x25 box that clips the text.
            Assert.Equal(Math.Ceiling(badge.DesiredSize.Width), Math.Ceiling(w.Width));
            Assert.Equal(Math.Ceiling(badge.DesiredSize.Height), Math.Ceiling(w.Height));

            ScrolllerCreditChip.Release(a);
            Assert.Same(w, ScrolllerCreditChip.CurrentWindow);   // still up: the fade runs first
            Assert.False(badge.Shown);

            // Held again mid-fade: the same window fades back in and survives the old timer.
            Assert.True(ScrolllerCreditChip.Hold(b, new PixelRect(0, 0, 1920, 1080)));
            Assert.True(badge.Shown);
            await Task.Delay(ScrolllerCreditBadge.FadeMs * 3);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(w, ScrolllerCreditChip.CurrentWindow);

            ScrolllerCreditChip.Release(b);
            for (int i = 0; i < 40 && ScrolllerCreditChip.CurrentWindow != null; i++)
            {
                await Task.Delay(50);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.Null(ScrolllerCreditChip.CurrentWindow);
            Assert.False(w.IsVisible);
        }
        finally
        {
            ScrolllerCreditChip.Release(a);
            ScrolllerCreditChip.Release(b);
            ChaosFlashOverlay.SkipPlatformChecksForTests = skip;
        }
    });
    /// <summary>A panic closes the chip at once: no fade, every holder dropped, and a later release is a no-op.</summary>
    [Fact]
    public Task PanicClosesTheChipAtOnceWithoutAFade() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var skip = ChaosFlashOverlay.SkipPlatformChecksForTests;
        ChaosFlashOverlay.SkipPlatformChecksForTests = true;
        var (a, b) = (new object(), new object());
        try
        {
            Assert.True(ScrolllerCreditChip.Hold(a, new PixelRect(0, 0, 1920, 1080)));
            Assert.True(ScrolllerCreditChip.Hold(b, new PixelRect(0, 0, 1920, 1080)));
            var w = Assert.IsType<Window>(ScrolllerCreditChip.CurrentWindow);
            var surface = Assert.Single(PanicSurfaces.All, x => x.Id == "scrolller-credit");
            surface.Stop(null);
            Assert.Null(ScrolllerCreditChip.CurrentWindow);
            Assert.False(w.IsVisible);
            Assert.Equal(0, ScrolllerCreditChip.HolderCount);
            ScrolllerCreditChip.Release(a);   // the surface stopping after the panic finds nothing to release
            Assert.Null(ScrolllerCreditChip.CurrentWindow);
        }
        finally
        {
            ScrolllerCreditChip.CloseForPanic();
            ChaosFlashOverlay.SkipPlatformChecksForTests = skip;
        }
        return Task.CompletedTask;
    });
}
