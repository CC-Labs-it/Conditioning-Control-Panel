using System;
using System.Linq;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>ccp-bugs #1639 on Linux: a fullscreen web video's live copies on the other "Show content on" screens come
/// from the host window's Composite picture scaled by Render (X11BrowserCopyThumb), as Windows gets them from a DWM
/// thumbnail. The copy windows, screens and exits are the shared code BrowserEmbeddedFullscreenTests covers.</summary>
public sealed class BrowserCopyX11Tests
{
    [Fact]
    public void EachDesktopGetsItsOwnCopyDrawerAndOtherPlatformsNone()
    {
        Assert.Equal(nameof(Win32BrowserCopyThumb.Open), MainShellWindow.PlatformBrowserCopyThumbnail(windows: true, linux: false)!.Method.Name);
        Assert.Equal(typeof(Win32BrowserCopyThumb), MainShellWindow.PlatformBrowserCopyThumbnail(true, false)!.Method.DeclaringType);
        Assert.Equal(typeof(X11BrowserCopyThumb), MainShellWindow.PlatformBrowserCopyThumbnail(false, true)!.Method.DeclaringType);
        Assert.Null(MainShellWindow.PlatformBrowserCopyThumbnail(false, false));
        // The running head picks its own: Linux is no longer the platform with no copies.
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) Assert.NotNull(MainShellWindow.PlatformBrowserCopyThumbnail(OperatingSystem.IsWindows(), OperatingSystem.IsLinux()));
    }

    [Fact]
    public void ALandscapeHostIsLetterboxedWholeIntoATallerCopy()
    {
        // 1920x1080 into 1280x1024: the width fills, black bars above and below, never cropped.
        var plan = X11BrowserCopyThumb.PlanFor(1920, 1080, 1280, 1024);
        Assert.Equal((0, 152, 1280, 720), (plan.Left, plan.Top, plan.Width, plan.Height));
        Assert.True(plan.Scaled);
        Assert.Equal(98304, plan.ScaleX);   // 1.5 in 16.16: each copy pixel samples 1.5 host pixels
        Assert.Equal(98304, plan.ScaleY);
        Assert.Equal(new[] { (0, 0, 1280, 152), (0, 872, 1280, 152) }, plan.Bars.ToArray());
    }

    [Fact]
    public void ASameSizeScreenCopiesPixelForPixelWithNoBars()
    {
        var plan = X11BrowserCopyThumb.PlanFor(1920, 1080, 1920, 1080);
        Assert.Equal((0, 0, 1920, 1080), (plan.Left, plan.Top, plan.Width, plan.Height));
        Assert.False(plan.Scaled);
        Assert.Equal(65536, plan.ScaleX);
        Assert.Empty(plan.Bars);
    }

    [Fact]
    public void APortraitCopyGetsSideBarsAndAWiderOneGetsThemLeftAndRight()
    {
        var tall = X11BrowserCopyThumb.PlanFor(2560, 1440, 1080, 1920);
        Assert.Equal((0, 656, 1080, 608), (tall.Left, tall.Top, tall.Width, tall.Height));
        Assert.Equal(2, tall.Bars.Count);
        var wide = X11BrowserCopyThumb.PlanFor(1920, 1080, 3440, 1440);
        Assert.Equal((440, 0, 2560, 1440), (wide.Left, wide.Top, wide.Width, wide.Height));
        Assert.Equal(new[] { (0, 0, 440, 1440), (3000, 0, 440, 1440) }, wide.Bars.ToArray());
        Assert.Equal(49152, wide.ScaleX);   // 0.75: the copy is larger, each copy pixel samples three quarters of one
    }

    [Fact]
    public void AnEmptyOrNoHostDrawsNothingAndCrashesNothing()
    {
        var plan = X11BrowserCopyThumb.PlanFor(0, 0, 1920, 1080);
        Assert.Equal((0, 0, 1920, 1080), (plan.Left, plan.Top, plan.Width, plan.Height));
        Assert.Empty(plan.Bars);
        // Off Linux (and under the headless test platform, which has no XID) no copy is ever drawn.
        if (!OperatingSystem.IsLinux()) Assert.Null(X11BrowserCopyThumb.Open(null!, null!));
    }

    [Fact]
    public void TheLinuxFullscreenHostLeavesItsSizeFreeSoTheWindowManagerCanFillTheScreen()
    {
        // X11 turns CanResize = false into min = max size hints, which held the host at its 400x300 start.
        Assert.True(MainShellWindow.PlatformFullscreenCanResize(linux: true));
        Assert.False(MainShellWindow.PlatformFullscreenCanResize(linux: false));
        Assert.Equal(OperatingSystem.IsLinux(), MainShellWindow.FullscreenCanResize);
    }
}
