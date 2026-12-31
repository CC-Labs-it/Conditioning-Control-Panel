using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class AvatarTubeWindowingTests
{
    /// <summary>Preview bug 13 (ccp-bugs #1867): during a Deeper video the free tube popped over and under the Brain
    /// Drain blur, because her 500 ms tick slotted her directly under the stage while the drain's own window sits over
    /// the stage only after the next stage placement. She now goes under the stage and every window drawn over it.</summary>
    [Fact]
    public Task A_free_tube_under_the_stage_also_goes_under_the_drain_drawn_over_it() => Run(detached: true, (main, tube) =>
    {
        var prev = (AvatarTubeWindow.StackUnderStage, AvatarTubeWindow.DrawnOverStage, AvatarTubeWindow.RaiseTopmost,
            SharedOverlayHost.Configure, SharedOverlayHost.LiveVideos, SharedOverlayHost.HeldRound, SharedOverlayHost.StagePlaced,
            CoreSettings.Current.UnifiedOverlayHost);
        var drain = new Window { Width = 50, Height = 50, ShowActivated = false };
        var closedDrain = new Window { Width = 50, Height = 50, ShowActivated = false };
        var calls = new List<(Window W, Window[] Covers)>();
        int raised = 0;
        SharedOverlayHost.Lease? lease = null;
        try
        {
            CoreSettings.Current.UnifiedOverlayHost = true;
            SharedOverlayHost.Configure = (w, b) => { w.Width = 300; w.Height = 200; return true; };
            SharedOverlayHost.LiveVideos = () => Array.Empty<Window>();
            SharedOverlayHost.HeldRound = () => Array.Empty<Window>();
            SharedOverlayHost.StagePlaced = () => { };
            lease = SharedOverlayHost.Acquire(new PixelRect(-20000, -20000, 60000, 60000), syncTint: false);
            Assert.NotNull(lease);
            var stage = tube.StageAnchor();
            Assert.NotNull(stage);

            drain.Show();
            AvatarTubeWindow.DrawnOverStage = () => new[] { drain, closedDrain };
            AvatarTubeWindow.StackUnderStage = (w, covers) => { calls.Add((w, covers.ToArray())); return true; };
            AvatarTubeWindow.RaiseTopmost = _ => { raised++; return true; };

            tube.FullscreenCheckTick();

            var mine = Assert.Single(calls, c => ReferenceEquals(c.W, tube));
            Assert.Same(stage, mine.Covers[0]);              // an unreadable order still puts her directly under the stage
            Assert.Contains(drain, mine.Covers);             // and never over the blur drawn over the stage
            Assert.DoesNotContain(closedDrain, mine.Covers); // a window that is not shown is no cover
            Assert.Equal(0, raised);                         // under the stage, never raised over it

            // ccp-bugs #2060: the picture leaves and its stage with it. The blur is still there, so she stays under it.
            lease!.Dispose(); lease = null;
            calls.Clear();
            Assert.Null(tube.StageAnchor());
            tube.FullscreenCheckTick();
            Assert.Equal(new[] { drain }, Assert.Single(calls, c => ReferenceEquals(c.W, tube)).Covers);
            Assert.Equal(0, raised);

            // No blur either: she comes back on top.
            drain.Hide();
            calls.Clear();
            tube.FullscreenCheckTick();
            Assert.Empty(calls);
            Assert.True(raised > 0);
        }
        finally
        {
            lease?.Dispose();
            drain.Close();
            closedDrain.Close();
            (AvatarTubeWindow.StackUnderStage, AvatarTubeWindow.DrawnOverStage, AvatarTubeWindow.RaiseTopmost,
                SharedOverlayHost.Configure, SharedOverlayHost.LiveVideos, SharedOverlayHost.HeldRound, SharedOverlayHost.StagePlaced,
                CoreSettings.Current.UnifiedOverlayHost) = prev;
        }
    });

    /// <summary>ccp-bugs #2060: "Keep pictures clear" sinks the blur under her, so she never goes looking for a place under it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_blur_that_keeps_pictures_clear_is_no_cover(bool keepClear) => Run(detached: true, (main, tube) =>
    {
        var old = CoreSettings.Current.BrainDrainKeepPicturesClear;
        var hosts = (List<Window>)BrainDrainOverlay.Active;
        var drain = new Window();
        try
        {
            CoreSettings.Current.BrainDrainKeepPicturesClear = keepClear;
            hosts.Add(drain);
            Assert.Equal(!keepClear, AvatarTubeWindow.DrawnOverStage().Contains(drain));
        }
        finally { hosts.Remove(drain); CoreSettings.Current.BrainDrainKeepPicturesClear = old; }
    });
}
