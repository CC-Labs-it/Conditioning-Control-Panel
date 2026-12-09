using System;
using System.Reflection;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Platform.Deeper;
using ConditioningControlPanel.Services.Deeper;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF WebcamEnhancementEvents: one webcam adapter per engine bind, disposed by the host on unbind, so the
/// player leaves nothing subscribed to the long-lived tracker. The old process-wide adapter stayed on the tracker's
/// gaze for the rest of the run (WebcamCalibrationTests saw it after DeeperPlayerWebcamTests).</summary>
public sealed class TrackerEnhancementWebcamTests
{
    private static Delegate? Field(WebcamTracker tracker, string name) =>
        (Delegate?)typeof(WebcamTracker).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tracker);

    [Fact]
    public void TheAdapterForwardsWhileBoundAndUnhooksTheTrackerOnDispose()
    {
        var tracker = new WebcamTracker();
        var adapter = new TrackerEnhancementWebcam(tracker);
        (double X, double Y)? gaze = null;
        int blinks = 0;
        adapter.OnGazeMove += (x, y) => gaze = (x, y);
        adapter.OnBlink += () => blinks++;
        ((Action<global::Avalonia.Point>)Field(tracker, "OnGazeMove")!).Invoke(new global::Avalonia.Point(12, 34));
        ((Action)Field(tracker, "OnBlink")!).Invoke();
        Assert.Equal((12d, 34d), gaze);
        Assert.Equal(1, blinks);

        adapter.Dispose();
        foreach (var name in new[] { "OnGazeMove", "OnBlink", "OnMouthOpen", "OnFaceLost", "OnFaceFound" })
            Assert.Null(Field(tracker, name));
    }
}
