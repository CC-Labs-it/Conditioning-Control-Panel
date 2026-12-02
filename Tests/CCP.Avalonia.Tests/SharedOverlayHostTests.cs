using System;
using Avalonia;
using Avalonia.Controls;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Features;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class SharedOverlayHostTests
{
    [Fact]
    public void FreeDesktopRaiseDemotesEvenWhenAlreadyNonTopmost() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var active = typeof(ChaosRunHost).GetField("_active", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var oldActive = active.GetValue(null);
        var pin = ConditioningControlPanel.CoreSettings.Current.ChaosPinOnTop;
        var configure = SharedOverlayHost.Configure;
        var demote = SharedOverlayHost.Demote;
        var raise = SharedOverlayHost.Raise;
        Window? stage = null;
        int demotions = 0, raises = 0;
        SharedOverlayHost.Configure = (w, _) => { stage = w; w.Width = 300; w.Height = 200; return true; };
        SharedOverlayHost.Demote = w => { Assert.Same(stage, w); Assert.False(w.Topmost); demotions++; return true; };
        SharedOverlayHost.Raise = _ => { raises++; return true; };
        try
        {
            active.SetValue(null, true);
            ConditioningControlPanel.CoreSettings.Current.ChaosPinOnTop = false;
            using var lease = SharedOverlayHost.Acquire(new PixelRect(0, 0, 300, 200))!;
            lease.Raise();
            lease.Raise();
            Assert.Equal(2, demotions);
            Assert.Equal(0, raises);
            active.SetValue(null, false);   // run over: the next raise must put the stage back on top
            lease.Raise();
            Assert.True(stage!.Topmost);
            Assert.Equal(1, raises);
        }
        finally
        {
            active.SetValue(null, oldActive);
            ConditioningControlPanel.CoreSettings.Current.ChaosPinOnTop = pin;
            SharedOverlayHost.Configure = configure;
            SharedOverlayHost.Demote = demote;
            SharedOverlayHost.Raise = raise;
        }
    });

    [Fact]
    public void FreeDesktopStagePlacesWithoutOverrideRedirect() => AvaloniaTestDispatcher.Run(() =>
    {
        if (OperatingSystem.IsWindows()) return; // X11 path only; Windows demotes via SetOverrideRedirect
        SubliminalSilentHintTests.EnsureAvalonia();
        var w = new Window { Topmost = false };
        var savedScreens = ScreenList.QueryOverride;
        // Secondary screen at 2x: the stage must size with that screen's scaling, not the window's.
        ScreenList.QueryOverride = _ => new[] { GameWindowTests.DefaultFrameScreen(new PixelRect(0, 0, 1600, 900), true),
            GameWindowTests.DefaultFrameScreen(new PixelRect(1600, 0, 2000, 1000), false, 2) };
        try
        {
            // Headless has no XID, so an override-redirect request would fail: true proves it was skipped.
            Assert.True(SharedOverlayHost.Place(w, new PixelRect(1600, 0, 2000, 1000)));
            Assert.Equal(new PixelPoint(1600, 0), w.Position);
            Assert.Equal(1000, w.Width);
            Assert.Equal(500, w.Height);
            w.Topmost = true;
            Assert.False(SharedOverlayHost.Place(w, new PixelRect(40, 30, 300, 200)));
        }
        finally { w.Close(); ScreenList.QueryOverride = savedScreens; }
    });
}
