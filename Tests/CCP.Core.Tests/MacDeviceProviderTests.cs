using System;
using System.Collections.Generic;
using System.Reflection;
using ConditioningControlPanel.Services.Haptics;
using ConditioningControlPanel.Services.Haptics.Core;
using Xunit;

namespace CCP.Core.Tests;

public sealed class MacDeviceProviderTests
{
    // Call the same frame decoder as the receive loop, without opening a socket.
    // Record first and assert afterwards because the client catches subscriber errors.
    private static List<(string Key, ToyEventKind Kind, double Value)> Decode(string frame)
    {
        using var client = new LovenseToyEventsClient();
        var events = new List<(string, ToyEventKind, double)>();
        client.ToyEvent += (_, e) => events.Add((e.DeviceKey, e.Kind, e.Value));
        var decoder = typeof(LovenseToyEventsClient).GetMethod("HandleFrame",
            BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new MissingMethodException(nameof(LovenseToyEventsClient), "HandleFrame");
        var handleFrame = decoder.CreateDelegate<Action<string>>(client);
        handleFrame(frame);
        Assert.False(client.IsConnected);
        Assert.Null(client.ActiveEndpoint);
        return events;
    }

    [Fact]
    public void LovenseButtonFramesKeepTheSourceAndOrderOfEachEdge()
    {
        var events = Decode("""
            [
              {"eventType":" BUTTON_DOWN ", "toyId":"alpha", "value":true},
              {"type":"button click", "deviceId":42},
              {"event":"buttonUp", "toy":"alpha", "value":false}
            ]
            """);

        Assert.Collection(events,
            e => Assert.Equal(("lovense:alpha", ToyEventKind.ButtonDown, 1d), e),
            e => Assert.Equal(("lovense:42", ToyEventKind.ButtonPressed, 0d), e),
            e => Assert.Equal(("lovense:alpha", ToyEventKind.ButtonUp, 0d), e));
    }

    [Fact]
    public void LovenseNestedEventsUseTheKindSpecificReading()
    {
        var events = Decode("""
            {"type":"batch","data":{"events":[
              {"name":"battery-changed", "toyId":"alpha", "battery":83, "value":1},
              {"type":"function_strength_changed", "id":"beta", "strength":"7.5", "value":2},
              {"event":"motion", "toyId":"alpha", "value":0.25},
              {"event":"toy-shake", "toyId":"beta", "value":1}
            ]}}
            """);

        Assert.Collection(events,
            e => Assert.Equal(("lovense:alpha", ToyEventKind.BatteryChanged, 83d), e),
            e => Assert.Equal(("lovense:beta", ToyEventKind.StrengthChanged, 7.5d), e),
            e => Assert.Equal(("lovense:alpha", ToyEventKind.MotionChanged, 0.25d), e),
            e => Assert.Equal(("lovense:beta", ToyEventKind.Shake, 1d), e));
    }

    [Fact]
    public void LovenseUnknownAndOverNestedFramesDoNotInventButtonPresses()
    {
        Assert.Empty(Decode("""
            {"payload":[
              null, 3, {"type":"unknown","toyId":"alpha"},
              {"data":{"events":[{"type":"button-pressed","toyId":"beta"}]}}
            ]}
            """));
    }
}
