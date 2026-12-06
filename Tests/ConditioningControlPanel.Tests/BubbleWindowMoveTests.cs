using ConditioningControlPanel.Services;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>The legacy per-window bubble moves with ONE native SetWindowPos a frame, in physical px with
/// the bubble's own DPI scale, and skips the call when the rounded px spot holds (ccp-bugs #1808 trace:
/// Left then Top cost two blocking render-thread round trips a frame).</summary>
public class BubbleWindowMoveTests
{
    [Theory]
    [InlineData(100.0, 50.0, 1.0, 100, 50)]
    [InlineData(100.0, 50.0, 1.5, 150, 75)]
    [InlineData(100.2, 50.4, 1.25, 125, 63)]
    [InlineData(-1280.0, -12.0, 1.0, -1280, -12)]      // a monitor left of / above the primary
    [InlineData(-853.3333333, 10.0, 1.5, -1280, 15)]   // physical / scale round-trips back to the px
    [InlineData(10.0, 10.0, 0.0, 10, 10)]              // a broken scale falls back to 1
    public void Dip_to_px_uses_the_bubbles_own_scale(double left, double top, double scale, int x, int y)
        => Assert.Equal((x, y), BubbleWindowMove.ToPx(left, top, scale));

    [Fact]
    public void The_first_frame_always_moves()
        => Assert.True(BubbleWindowMove.Changed(0, 0, BubbleWindowMove.Unset, BubbleWindowMove.Unset));

    [Fact]
    public void A_held_px_spot_skips_the_call_and_any_change_moves()
    {
        var (x, y) = BubbleWindowMove.ToPx(100.1, 50.1, 1.0);
        var (x2, y2) = BubbleWindowMove.ToPx(100.3, 49.9, 1.0);
        Assert.False(BubbleWindowMove.Changed(x2, y2, x, y));
        Assert.True(BubbleWindowMove.Changed(x, y + 1, x, y));
        Assert.True(BubbleWindowMove.Changed(x - 1, y, x, y));
    }
}
