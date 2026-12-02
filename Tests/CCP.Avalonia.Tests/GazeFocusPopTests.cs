using System;
using System.Collections.Generic;
using Avalonia;
using CCP.Avalonia.Testing;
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
}
