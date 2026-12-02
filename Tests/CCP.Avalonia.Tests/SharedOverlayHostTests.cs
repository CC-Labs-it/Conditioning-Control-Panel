using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using Xunit;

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
}
