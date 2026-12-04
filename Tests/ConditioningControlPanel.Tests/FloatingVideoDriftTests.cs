using System;
using System.IO;
using System.Linq;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Flash;
using ConditioningControlPanel.Services.Video.Floating;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// ccp-bugs #1810 with #1788 (owner call 2026-12-04): a real floating mandatory video drifts and
/// bounces by itself the way the Settings preview shows it, at the "Drift speed" setting, on the
/// preview's own curve. Throwing still works and hands its heading to the drift. Only Full motion
/// with gentle visuals off drifts.
/// </summary>
public class FloatingVideoDriftTests
{
    // A 400 x 240 window in a 1920 x 1040 work area that starts at (0, 0).
    private static FloatingVideoMotion Window(double x = 600, double y = 300, double speed = 1.0)
        => new(x, y, 400, 240, 0, 0, 1920, 1040) { Speed = speed };

    [Theory]
    [InlineData(0.10, 19.0)]
    [InlineData(0.35, 36.5)]
    [InlineData(1.00, 82.0)]
    [InlineData(5.00, 82.0)]     // clamped to the fastest
    [InlineData(0.00, 19.0)]     // clamped to the slowest
    public void The_drift_speed_is_the_previews_curve(double speed, double dipsPerSecond)
    {
        Assert.Equal(dipsPerSecond, FloatingVideoMotion.DriftDipsPerSecond(speed), 9);
    }

    [Theory]
    [InlineData(MotionLevel.Full, false, true)]
    [InlineData(MotionLevel.Full, true, false)]
    [InlineData(MotionLevel.Reduced, false, false)]
    [InlineData(MotionLevel.Off, false, false)]
    [InlineData(MotionLevel.Off, true, false)]
    public void Only_full_motion_without_gentle_visuals_drifts(MotionLevel level, bool gentle, bool drifts)
    {
        Assert.Equal(drifts, FloatingVideoMotion.DriftAllowed(level, gentle));
    }

    [Fact]
    public void An_idle_window_stays_put_when_drift_is_not_allowed()
    {
        var m = Window();
        m.AimDrift(0);
        Assert.True(m.Drifting);
        Assert.False(m.Step(0.5));
        Assert.False(m.Step(0.5, drift: false));
        Assert.Equal((600.0, 300.0), (m.X, m.Y));
    }

    [Fact]
    public void A_window_with_no_heading_does_not_drift()
    {
        var m = Window();
        Assert.False(m.Drifting);
        Assert.False(m.Step(0.5, drift: true));
        Assert.Equal((600.0, 300.0), (m.X, m.Y));
    }

    [Fact]
    public void An_idle_window_drifts_at_the_drift_speed_in_device_pixels()
    {
        var m = Window(speed: 0.35);
        m.PxPerDip = 1.5;   // a 144 dpi monitor
        m.AimDrift(0);      // to the right
        Assert.True(m.Step(1.0, drift: true));
        Assert.Equal(600.0 + 36.5 * 1.5, m.X, 6);
        Assert.Equal(300.0, m.Y, 6);
        Assert.False(m.Active);   // drifting is not a throw: a press still catches it cleanly
    }

    [Fact]
    public void A_drifting_window_bounces_off_every_edge_without_slowing_and_never_leaves()
    {
        var m = Window(speed: 1.0);
        m.PxPerDip = 4.0;                 // fast enough to meet every edge inside the test
        m.AimDrift(Math.PI / 5);
        bool left = false, right = false, top = false, bottom = false;
        for (int i = 0; i < 30 * 120; i++)
        {
            double hx = m.DriftHeading.X, hy = m.DriftHeading.Y;
            m.Step(1.0 / 30.0, drift: true);
            Assert.InRange(m.X, 0, 1920 - 400);
            Assert.InRange(m.Y, 0, 1040 - 240);
            if (hx > 0 && m.DriftHeading.X < 0) right = true;
            if (hx < 0 && m.DriftHeading.X > 0) left = true;
            if (hy > 0 && m.DriftHeading.Y < 0) bottom = true;
            if (hy < 0 && m.DriftHeading.Y > 0) top = true;
            // Elastic like the preview: the heading stays a unit vector, the speed never drops.
            Assert.Equal(1.0, Math.Sqrt(m.DriftHeading.X * m.DriftHeading.X + m.DriftHeading.Y * m.DriftHeading.Y), 9);
        }
        Assert.True(left && right && top && bottom, "it bounced off all four edges");
        Assert.Equal(82.0 * 4.0, m.DriftPxPerSec, 9);
    }

    [Fact]
    public void A_press_stops_the_drift_and_a_placement_lets_it_carry_on_its_way()
    {
        var m = Window();
        m.AimDrift(Math.PI / 2);   // down
        m.Step(0.1, drift: true);
        var y = m.Y;

        m.Press(m.X + 50, m.Y + 50, 0);
        Assert.False(m.Drifting);
        Assert.False(m.Step(0.5, drift: true));   // a still hand: the window stays under it
        Assert.Equal(y, m.Y, 9);

        m.Move(m.X + 80, m.Y + 50, 400);
        m.Move(m.X + 81, m.Y + 50, 700);
        Assert.Equal(FlashDragOutcome.Place, m.Release(900, MotionLevel.Full));
        Assert.True(m.Drifting);
        var placedY = m.Y;
        Assert.True(m.Step(0.5, drift: true));
        Assert.True(m.Y > placedY, "the drift picks up again, still heading down");
    }

    [Fact]
    public void A_settled_throw_hands_its_heading_to_the_drift()
    {
        var m = Window();
        m.AimDrift(Math.PI);   // left
        double px = m.X + 50, py = m.Y + 50;
        m.Press(px, py, 0);
        m.Move(px + 80, py, 100);
        m.Move(px + 92.8, py, 116);
        m.Step(0.016);
        Assert.Equal(FlashDragOutcome.Fling, m.Release(120, MotionLevel.Full));

        // A short flight right, settled by friction before it reaches the far edge.
        int steps = 0;
        while (m.Active && steps++ < 2000) m.Step(1.0 / 30.0, drift: true);
        Assert.False(m.Active);
        Assert.True(m.DriftHeading.X > 0.99, $"the drift now heads right, heading {m.DriftHeading}");
    }

    [Fact]
    public void A_speed_change_reaches_a_drifting_window_at_once()
    {
        var m = Window(speed: 1.0);
        m.AimDrift(0);
        m.Speed = 0.1;
        var x = m.X;
        m.Step(1.0, drift: true);
        Assert.Equal(x + 19.0, m.X, 6);
    }

    [Fact]
    public void A_window_wider_than_its_area_parks_on_that_axis_and_keeps_its_heading()
    {
        var m = new FloatingVideoMotion(0, 300, 2400, 240, 0, 0, 1920, 1040);
        m.AimDrift(Math.PI / 4);
        for (int i = 0; i < 30; i++) m.Step(1.0 / 30.0, drift: true);
        Assert.Equal(0.0, m.X);
        Assert.True(m.Y > 300);
        Assert.True(m.DriftHeading.X > 0, "the parked axis keeps its heading");
    }

    // ---- source pins ----

    [Fact]
    public void The_preview_and_the_frame_share_the_drift_and_its_gates()
    {
        var root = RepoRoot();
        var preview = File.ReadAllText(Path.Combine(root, "ConditioningControlPanel", "Controls", "Preview", "Scenes", "MandatoryVideoPreviewScene.cs"));
        Assert.Contains("FloatingVideoMotion.DriftDipsPerSecond(", preview);

        var dir = Path.Combine(root, "ConditioningControlPanel", "Services", "Video", "Floating");
        var frame = File.ReadAllText(Path.Combine(dir, "FloatingVideoFrame.cs"));
        Assert.Contains("FloatingVideoMotion.DriftAllowed(level, GentleOn())", frame);
        Assert.Contains("GentleVisuals.On", frame);
        Assert.Contains("_motion.AimDrift(", frame);
        Assert.Contains("_motion.PxPerDip = PxPerDip();", frame);
        Assert.Contains("MotionFx.AmbientChanged += OnAmbientChanged;", frame);

        var detach = frame.Substring(frame.IndexOf("public void Detach()", StringComparison.Ordinal));
        detach = detach.Substring(0, detach.IndexOf("// ---- window ----", StringComparison.Ordinal));
        Assert.Contains("MotionFx.AmbientChanged -= OnAmbientChanged;", detach);

        // Moved natively, never through WPF Left/Top (each set is a blocking SyncFlush), never resized.
        foreach (var file in Directory.GetFiles(dir, "*.cs"))
        {
            var src = File.ReadAllText(file);
            Assert.DoesNotContain(".Left = ", src);
            Assert.DoesNotContain(".Top = ", src);
        }
        var moves = frame.Split("SetWindowPos(_hwnd").Skip(1).ToArray();
        Assert.All(moves, m => Assert.Contains("SWP_NOSIZE", m.Substring(0, Math.Min(260, m.Length))));
    }

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "ConditioningControlPanel", "Services")))
            d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
