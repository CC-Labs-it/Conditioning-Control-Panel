using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>When the eyes came to rest on a calibration dot, on irises that never existed. A dot stays up only half a
/// second longer than the eyes usually need, so it has to notice the ones that need more.</summary>
public sealed class CalibrationRestTests
{
    private static readonly (double X, double Y) Before = (.02, -.05), Here = (.11, -.05);   // neighbouring dots are about this far apart

    private static List<(double X, double Y, double Yaw, double Pitch, bool HasPose)> Irises(double jitter, params ((double X, double Y) At, int Count)[] parts)
    {
        var r = new Random(4);
        double Bell() => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());
        return parts.SelectMany(p => Enumerable.Range(0, p.Count).Select(_ => (p.At.X + Bell() * jitter, p.At.Y + Bell() * jitter, 0.0, 0.0, true))).ToList();
    }

    [Theory]
    [InlineData(.004)]
    [InlineData(.012)]   // a poor webcam: three times as restless
    public void EyesThatRestedAllAlong_AreAtRestFromTheStart(double jitter) =>
        Assert.Equal(0, WebcamCalibrationFit.RestFrom(Irises(jitter, (Here, 16)), Before));

    [Theory]
    [InlineData(3)]
    [InlineData(8)]
    [InlineData(13)]
    public void EyesThatCameLate_AreAtRestFromWhenTheyCame(int late)
    {
        int rest = WebcamCalibrationFit.RestFrom(Irises(.005, (Before, late), (Here, 20 - late)), Before);
        Assert.InRange(rest, late - 1, late + 2);
        Assert.InRange(WebcamCalibrationFit.RestFrom(Irises(.005, (Before, late), (Here, 20 - late))), late - 1, late + 2);   // the very first dot has none before it
    }

    [Fact]
    public void EyesStillOnTheDotBefore_AreNotAtRestHere()
    {
        var there = Irises(.005, (Before, 16));
        Assert.Equal(16, WebcamCalibrationFit.RestFrom(there, WebcamCalibrationFit.RestOf(Irises(.005, (Before, 30)))));
        Assert.Equal(0, WebcamCalibrationFit.RestFrom(there));   // which nobody can know without the dot before
    }

    /// <summary>A slow webcam gives seven of a bubble, not twelve.</summary>
    [Fact]
    public void SevenIrises_AreEnoughToTell()
    {
        Assert.InRange(WebcamCalibrationFit.RestFrom(Irises(.005, (Before, 3), (Here, 4)), Before), 2, 5);
        Assert.Equal(7, WebcamCalibrationFit.RestFrom(Irises(.005, (Before, 7)), Before));
        Assert.Equal(0, WebcamCalibrationFit.RestFrom(Irises(.005, (Here, 7)), Before));
    }

    /// <summary>One glance away among the seven samples of a slow webcam does not pull the bubble's place along, as it does
    /// not among twelve.</summary>
    [Theory]
    [InlineData(6)]
    [InlineData(11)]
    public void OneWrongIris_IsLeftOut_AlsoWhenThereAreFew(int right)
    {
        var (x, y, _, kept) = WebcamCalibrationFit.RobustPerDotMean(Irises(.004, (Here, right / 2), (Before, 1), (Here, right - right / 2)));
        Assert.InRange(kept.Count, right - 2, right);
        Assert.InRange(Math.Abs(x - Here.X) + Math.Abs(y - Here.Y), 0, .006);
    }

    [Fact]
    public void TooFewToTell_CountAsResting() =>
        Assert.Equal(0, WebcamCalibrationFit.RestFrom(Irises(.005, (Before, 2), (Here, 3)), Before));
}
