using System;
using System.Collections.Generic;
using System.Reflection;
using Avalonia;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class GazeFocusPopTests
{
    [Fact]
    public void LiveTeaseAndBrittleAreNeverTargetedButPlainBubblePops() => AvaloniaTestDispatcher.Run(() =>
    {
        LabWebcamStatusTests.Setup();
        var popped = new List<AmbientBubble>();
        var gaze = new GazeFocus { CanRun = () => true, PopBubble = b => popped.Add(b) };
        var bubbles = new[]
        {
            new AmbientBubble { X = 100, Y = 100, Size = 100, Clickable = true, Spec = new EffectBubbleSpec { IsLive = true } },
            new AmbientBubble { X = 100, Y = 100, Size = 100, Clickable = true, Spec = new EffectBubbleSpec { IsTease = true } },
            new AmbientBubble { X = 100, Y = 100, Size = 100, Clickable = true, Spec = new EffectBubbleSpec { IsBrittle = true } },
        };
        try
        {
            gaze.MasterEnabled = true;
            foreach (var b in bubbles) BubbleOverlay.Field.Bubbles.Add(b);
            gaze.HandleGazeMove(new Point(150, 150));
            gaze.Tick();
            gaze.HandleBlink();
            Assert.Empty(popped);
            foreach (var b in bubbles) Assert.Equal(1, b.Scale);
            var plain = new AmbientBubble { X = 100, Y = 100, Size = 100, Clickable = true };
            BubbleOverlay.Field.Bubbles.Add(plain);
            try
            {
                gaze.Tick();
                gaze.HandleBlink();
                Assert.Equal(new[] { plain }, popped);
            }
            finally { BubbleOverlay.Field.Bubbles.Remove(plain); }
        }
        finally
        {
            gaze.Stop();
            foreach (var b in bubbles) BubbleOverlay.Field.Bubbles.Remove(b);
        }
    });

    // WPF BubbleService.cs:5654-5661: the gaze target is the centred hit disc, not the sprite.
    [Fact]
    public void GrownHitDiscSetsTheCursorLock() => AvaloniaTestDispatcher.Run(() =>
    {
        LabWebcamStatusTests.Setup();
        var gazeLock = (GazeLock)typeof(WebcamTracker)
            .GetField("_gazeLock", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(WebcamTracker.Instance)!;
        gazeLock.Clear(); gazeLock.Apply(0, 0);
        var previousCalibration = WebcamTracker.Instance.Calibration;
        WebcamTracker.Instance.Calibration = null;
        CoreSettings.Current.FlashGazePopEnabled = false;
        CoreSettings.Current.FlashGazeLingerEnabled = false;
        CoreSettings.Current.VideoGazeClickEnabled = false;
        CoreSettings.Current.RestrictGazeContentToCalibratedScreen = false;
        var gaze = new GazeFocus { CanRun = () => true, PopBubble = _ => { } };
        var bubble = new AmbientBubble { X = 100, Y = 100, Size = 100, Clickable = true, Spec = new EffectBubbleSpec() };
        bubble.ApplyChaosHitbox(2, false);
        Assert.Equal(200, bubble.HitSize);
        BubbleOverlay.Field.Bubbles.Add(bubble);
        try
        {
            gaze.MasterEnabled = true;
            gaze.HandleGazeMove(new Point(150, 150));
            gaze.Tick();
            // Hit 200 gives radius 200 / 2 + 30 = 130; the sprite would give 80.
            var actual = gazeLock.Apply(150 + 130, 150);
            Assert.Equal(150 + 130 * (1 - .93 * .22), actual.X, 6);
        }
        finally
        {
            gaze.Stop(); gazeLock.Clear(); gazeLock.Apply(0, 0);
            WebcamTracker.Instance.Calibration = previousCalibration;
            BubbleOverlay.Field.Bubbles.Remove(bubble);
        }
    });
}
