using ConditioningControlPanel.Avalonia.Views.Overlays;
using Xunit;

namespace CCP.Avalonia.Tests;

public partial class LightsDownOverlayTests
{
    /// <summary>WPF LightsDownService.OnRendering draws at the asked 30 fps (every second 60 Hz frame). This head's timer
    /// ticks every 15.6 ms on Windows (and 15 ms elsewhere); "a whole step since the last frame" drew on every third tick,
    /// 21 fps. On the slot schedule a second of ticks draws 29 to 31 frames, and 19 to 21 on the Performance tier.</summary>
    [Theory]
    [InlineData(0.015625, 1.0 / 30, 29, 31)]
    [InlineData(0.015, 1.0 / 30, 29, 31)]
    [InlineData(0.015625, 1.0 / 20, 19, 21)]
    public void The_dim_keeps_its_frame_rate_on_a_coarse_timer(double tick, double step, int min, int max)
    {
        double due = step;
        int frames = 0;
        for (double now = tick; now <= 1.0; now += tick)
            if (LightsDownOverlay.FrameDue(ref due, now, step)) frames++;
        Assert.InRange(frames, min, max);
    }

    /// <summary>A long stall (a busy UI thread) draws one frame when it ends, never a burst of catch-up frames.</summary>
    [Fact]
    public void A_stall_draws_one_frame_not_a_burst()
    {
        double step = 1.0 / 30, due = step;
        Assert.True(LightsDownOverlay.FrameDue(ref due, 0.5, step));
        Assert.False(LightsDownOverlay.FrameDue(ref due, 0.5156, step));
        Assert.False(LightsDownOverlay.FrameDue(ref due, 0.5312, step));
        Assert.True(LightsDownOverlay.FrameDue(ref due, 0.5468, step));
    }
}
