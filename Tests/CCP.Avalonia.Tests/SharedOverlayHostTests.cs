using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using Xunit;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Features;

namespace CCP.Avalonia.Tests;

/// <summary>WPF ChaosBubbleHostOverlay.cs:127-146 and OverlayService.cs:3342-3381: only a pinned shared stage
/// is re-raised, by fullscreen reassertion and by the periodic attention-layer recovery.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class SharedOverlayHostTests
{
    [Fact]
    public Task Reassert_does_not_raise_an_unpinned_shared_stage() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var stage = new SharedOverlayStageWindow { Topmost = false };
        var raised = new List<Window>();
        try
        {
            stage.Show();
            SharedOverlayHost.ReassertEffects(() => new[] { stage }, raised.Add);
            Assert.Empty(raised);
            stage.Topmost = true;
            SharedOverlayHost.ReassertEffects(() => new[] { stage }, raised.Add);
            Assert.Same(stage, Assert.Single(raised));
        }
        finally { stage.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Recovery_reraises_only_a_pinned_stage_and_stops_with_the_last_lease() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var (configure, raise, videos) = (SharedOverlayHost.Configure, SharedOverlayHost.Raise, SharedOverlayHost.LiveVideos);
        var raised = new List<Window>();
        Window? stage = null;
        SharedOverlayHost.Lease? lease = null;
        try
        {
            SharedOverlayHost.Configure = (w, _) => { stage = w; w.Width = 100; w.Height = 100; return true; };
            SharedOverlayHost.Raise = w => { raised.Add(w); return true; };
            SharedOverlayHost.LiveVideos = () => Array.Empty<Window>();
            lease = SharedOverlayHost.Acquire(new PixelRect(7001, 7001, 100, 100));
            Assert.NotNull(lease);
            Assert.True(SharedOverlayHost.IsRecoveryTimerRunning);
            Assert.Contains(stage!, SharedOverlayHost.ActivePinnedStages());

            raised.Clear();
            SharedOverlayHost.RecoverPinnedStages();
            Assert.Contains(stage!, raised);

            stage!.Topmost = false;   // Free Desktop demotion
            Assert.DoesNotContain(stage, SharedOverlayHost.ActivePinnedStages());
            raised.Clear();
            SharedOverlayHost.RecoverPinnedStages();
            Assert.DoesNotContain(stage, raised);

            lease!.Dispose(); lease = null;
            Assert.False(SharedOverlayHost.IsRecoveryTimerRunning);
        }
        finally
        {
            lease?.Dispose();
            (SharedOverlayHost.Configure, SharedOverlayHost.Raise, SharedOverlayHost.LiveVideos) = (configure, raise, videos);
        }
        return Task.CompletedTask;
    });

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
        var unified = ConditioningControlPanel.CoreSettings.Current.UnifiedOverlayHost;
        try
        {
            active.SetValue(null, true);
            ConditioningControlPanel.CoreSettings.Current.ChaosPinOnTop = false;
            // Legacy solid mode: the stage is WPF's ChaosBubbleHostOverlay, which a Free Desktop run demotes (ChaosWindowZ).
            ConditioningControlPanel.CoreSettings.Current.UnifiedOverlayHost = false;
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
            ConditioningControlPanel.CoreSettings.Current.UnifiedOverlayHost = unified;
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

    [Fact]
    public void ActiveStagesWithTarget_TracksTargetPxAndClearsOnClose() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var (configure, raise, videos) = (SharedOverlayHost.Configure, SharedOverlayHost.Raise, SharedOverlayHost.LiveVideos);
        var bounds = new PixelRect(1440, 1404, 3328, 1872);
        SharedOverlayHost.Lease? lease = null;
        try
        {
            SharedOverlayHost.Configure = (w, _) => { w.Width = 100; w.Height = 100; return true; };
            SharedOverlayHost.Raise = _ => true;
            SharedOverlayHost.LiveVideos = () => Array.Empty<Window>();
            lease = SharedOverlayHost.Acquire(bounds);
            Assert.NotNull(lease);
            var active = Assert.Single(SharedOverlayHost.ActiveStagesWithTarget());
            var stage = Assert.IsType<SharedOverlayStageWindow>(active.Window);
            Assert.Equal(bounds, active.TargetPx);
            Assert.Equal(bounds, stage.TargetPx);

            lease!.Dispose();
            lease = null;
            Assert.Empty(SharedOverlayHost.ActiveStagesWithTarget());
        }
        finally
        {
            lease?.Dispose();
            (SharedOverlayHost.Configure, SharedOverlayHost.Raise, SharedOverlayHost.LiveVideos) = (configure, raise, videos);
        }
    });
}
