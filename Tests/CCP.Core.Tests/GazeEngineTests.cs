using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>The gaze half of the webcam pipeline on synthetic iris vectors: no camera, no frames.</summary>
public class GazeEngineTests
{
    // Linear map: x = 1000 + 2000*ix, y = 500 + 1000*iy (7-coeff form, higher terms zero).
    private static WebcamCalibrationData Linear() => new()
    {
        Polynomial = new PolynomialFitData
        {
            X = new double[] { 1000, 2000, 0, 0, 0, 0, 0 },
            Y = new double[] { 500, 0, 1000, 0, 0, 0, 0 },
        },
    };

    [Fact]
    public void Project_UsesPolynomial_ThenHomography_ElseNothing()
    {
        Assert.Equal((1200.0, 600.0), GazeEngine.Project(Linear(), 0.1, 0.1));
        var h = new WebcamCalibrationData { Polynomial = null, Homography = new[] { new[] { 10.0, 0, 5 }, new[] { 0, 10.0, 7 }, new[] { 0, 0, 1.0 } } };
        Assert.Equal((6.0, 8.0), GazeEngine.Project(h, 0.1, 0.1));
        Assert.Null(GazeEngine.Project(null, 0.1, 0.1));
    }

    [Fact]
    public void AxisCurve_InterpolatesAndExtrapolates()
    {
        double[] src = { 0, 100, 200 }, dst = { 0, 50, 200 };
        Assert.Equal(25, GazeEngine.ApplyAxisCurve(src, dst, 50));
        Assert.Equal(350, GazeEngine.ApplyAxisCurve(src, dst, 300));
    }

    [Fact]
    public void Step_AppliesTheQuickRecalOffset_AndSoftEdges()
    {
        var cal = Linear();
        cal.RuntimeOffset = new RuntimeOffsetData { Dx = 40, Dy = -20 };
        var e = new GazeEngine();
        (double X, double Y)? p = null;
        for (int i = 0; i < 60; i++) p = e.Step(cal, 0.1, 0.1, i * 333_333L, out _);   // steady gaze, filters settle
        Assert.Equal(1240, p!.Value.X, 0);
        Assert.Equal(580, p.Value.Y, 0);

        cal.MonitorBounds = new MonitorBoundsRecord { Width = 1920, Height = 1080 };
        var edge = new GazeEngine();
        for (int i = 0; i < 60; i++) p = edge.Step(cal, 5, 0.1, i * 333_333L, out _);   // way off-screen right
        Assert.InRange(p!.Value.X, 1800, 1920);                                          // settles short of the edge
    }

    /// <summary>Quick Recal's nudge is what the calibrated way usually misses the bubbles by. It puts the dot on them
    /// whatever trim comes after it, an old nudge does not count, and one bubble the eyes were not on changes nothing.</summary>
    /// <param name="further">The eyes go further out than they did when the calibration was made, and the dot does not.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void QuickRecalsNudge_PutsTheDotOnTheBubbles(bool trimmed, bool further)
    {
        var cal = Linear();
        if (further) cal.IrisRange = new IrisRangeData { MinX = -.1, MaxX = .1, MinY = -.1, MaxY = .1 };
        if (trimmed) cal.GazeTrim = new GazeTrimData { X0 = 40, X1 = .12, Y0 = -10, Y1 = -.08, CenterX = 960, CenterY = 540 };
        var irises = new (double X, double Y)[] { (-.3, -.3), (.3, -.28), (0, 0), (-.28, .3), (.3, .31) };
        (double X, double Y) Dot((double X, double Y) iris)
        {
            var engine = new GazeEngine();
            (double X, double Y)? p = null;
            for (int i = 0; i < 60; i++) p = engine.Step(cal, iris.X, iris.Y, i * 333_333L, out _);
            return p!.Value;
        }
        // The bubbles are where these eyes look: 60 to the right of the dot and 25 above it. The third time they were elsewhere.
        double kx = trimmed ? 1.12 : 1, ky = trimmed ? .92 : 1;
        var looks = irises.Select((iris, i) => (iris, i == 2 ? (300.0, 900.0) : (Dot(iris).X + 60 * kx, Dot(iris).Y - 25 * ky))).ToList();

        cal.RuntimeOffset = new RuntimeOffsetData { Dx = -90, Dy = 30 };
        var nudge = GazeEngine.OffsetFor(cal, looks)!.Value;
        cal.RuntimeOffset = new RuntimeOffsetData { Dx = nudge.Dx, Dy = nudge.Dy };
        Assert.Equal((60.0, -25.0), (System.Math.Round(nudge.Dx, 3), System.Math.Round(nudge.Dy, 3)));
        for (int i = 0; i < irises.Length; i++)
            if (i != 2) Assert.InRange(System.Math.Abs(Dot(irises[i]).X - looks[i].Item2.Item1) + System.Math.Abs(Dot(irises[i]).Y - looks[i].Item2.Item2), 0, .01);

        Assert.Null(GazeEngine.OffsetFor(null, looks));
        Assert.Null(GazeEngine.OffsetFor(new WebcamCalibrationData(), looks));
        Assert.Null(GazeEngine.OffsetFor(cal, looks.Take(0).ToList()));
    }

    [Fact]
    public void FaceLost_FiresOnceAfterFifteenMissingFrames_OnlyAfterAFace()
    {
        var e = new GazeEngine();
        Assert.Equal(0, Enumerable.Range(0, 30).Count(_ => e.FaceMissing()));   // never seen: never "lost"
        Assert.True(e.FaceSeen());
        Assert.False(e.FaceSeen());
        var fired = Enumerable.Range(1, 40).Where(_ => e.FaceMissing()).ToList();
        Assert.Single(fired);
        Assert.True(e.FaceSeen());
    }

    [Fact]
    public void GazeSide_NeedsThreeStableFrames()
    {
        var cal = Linear();
        cal.LeftRefVec = new[] { -0.2, 0 };
        cal.RightRefVec = new[] { 0.2, 0 };
        var e = new GazeEngine();
        GazeSide side = GazeSide.Center;
        for (int i = 0; i < 30; i++) e.Step(cal, 0, 0, i, out side);
        Assert.Equal(GazeSide.Center, side);
        var seen = new List<GazeSide>();
        for (int i = 30; i < 60; i++) { e.Step(cal, 0.3, 0, i, out side); seen.Add(side); }
        Assert.Equal(4, seen.IndexOf(GazeSide.Right));   // classifier flips on frame 2; three stable frames emit it
        Assert.Equal(GazeSide.Right, seen[^1]);
    }

    [Fact]
    public void TwoEyeGate_HoldsASpike_ButFailsOpen()
    {
        var e = new GazeEngine();
        for (int i = 0; i < 20; i++) Assert.NotNull(e.CombineEyes((0.10, 0), (0.11, 0)));
        Assert.Null(e.CombineEyes((0.10, 0), (0.60, 0)));                       // one eye lies: hold
        for (int i = 0; i < 7; i++) e.CombineEyes((0.10, 0), (0.60, 0));
        Assert.NotNull(e.CombineEyes((0.10, 0), (0.60, 0)));                    // budget spent: accept
    }

    /// <summary>WPF's tuned values (WebcamTrackingService.cs tuning notes). Existing calibrations were fit
    /// against this chain, so a change here is a behaviour change on both heads, never a cleanup.</summary>
    [Fact]
    public void WpfGazeConstants_ArePinned()
    {
        Assert.Equal(15, GazeEngine.FaceLostFramesThreshold);
        Assert.Equal(3, GazeEngine.IrisMedianFrames);          // 2 would turn the median into a max filter
        Assert.Equal(12, GazeEngine.IrisSmoothFrames);
        Assert.Equal(3, GazeEngine.SideStabilityFrames);
        Assert.Equal(8, GazeEngine.MaxGateSkipFrames);
        Assert.Equal(1.4, GazeEngine.OneEuroMinCutoff);
        Assert.Equal(0.06, GazeEngine.ScreenOneEuroBetaDefault);  // DIP/s units, not the iris 0.007
        Assert.Equal((0.22, 0.48, 360.0), (GazeEngine.FollowMinDefault, GazeEngine.FollowMaxDefault, GazeEngine.RampDistDefault));
    }
}
