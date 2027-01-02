using System;
using System.Collections.Generic;
using System.Text.Json;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MacWebStateTests
{
    [Fact]
    public void HidingBeforeAttachmentCanBeReplayedAndOnlyOurOwnHideIsUndone()
    {
        var state = new MacWebVisibility();
        bool hidden = false;
        var writes = new List<bool>();
        bool Apply(int view, bool shown) => state.Apply((IntPtr)view, shown, () => hidden, value =>
        {
            writes.Add(value);
            hidden = value;
        });

        Assert.False(Apply(0, false));
        Assert.True(Apply(1, false));
        Assert.True(Apply(1, false));
        Assert.True(Apply(1, true));
        Assert.True(Apply(1, true));
        hidden = true; // Hidden independently.
        Assert.True(Apply(1, false));
        Assert.False(Apply(1, true));
        Assert.True(hidden);
        Assert.Equal(new[] { true, false }, writes);
    }

    [Fact]
    public void ShowingAReplacementNeverRevealsItsIndependentlyHiddenView()
    {
        var state = new MacWebVisibility();
        bool hidden = false;
        Assert.True(state.Apply((IntPtr)1, false, () => hidden, value => hidden = value));
        Assert.False(state.Apply((IntPtr)2, true, () => true, _ => Assert.Fail("Unexpected reveal")));
        Assert.False(state.Apply((IntPtr)1, true, () => true, _ => Assert.Fail("Stale reveal")));
    }

    [Fact]
    public void CompletedNativeTransitionsOnlyAndQueuedNotificationsDieOnDetach()
    {
        var calls = new List<bool>();
        using var watch = new MacWebFullscreen(() => calls.Add(true), () => calls.Add(false));
        foreach (var state in new[] { 0, 1, 0, 1, 4, 3 }) watch.Changed(state);
        Assert.Empty(calls);
        foreach (var state in new[] { 2, 2, 3, 2, 3, 0, 0 }) watch.Changed(state);
        watch.Dispose();
        watch.Changed(2);
        Assert.Equal(new[] { true, false }, calls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("about:blank")]
    [InlineData("https://127.0.0.1:7654")]
    [InlineData("http://localhost:7654")]
    [InlineData("http://127.0.0.1:7654/another")]
    [InlineData("http://127.0.0.1:7654?unexpected")]
    [InlineData("http://127.0.0.1:0")]
    public void NoOutputScriptOutsideTheSharedServerOrigin(string? origin) =>
        Assert.Null(MacWebOutput.Script(origin, "sample"));

    [Fact]
    public void OnlyAnExplicitOutputOnTheLocalMainFrameAndNoPermissionRequests()
    {
        const string origin = "http://127.0.0.1:7654";
        const string label = "A \"local\" output\n<sample>";
        Assert.Null(MacWebOutput.Script(origin, null));
        Assert.Null(MacWebOutput.Script(origin, "  "));
        var script = MacWebOutput.Script(origin, label);
        Assert.NotNull(script);
        Assert.Contains("window !== window.top", script);
        Assert.Contains("location.origin !== " + JsonSerializer.Serialize(origin), script);
        Assert.Contains(JsonSerializer.Serialize(label), script);
        Assert.Contains("matches.length === 1", script);
        Assert.Contains("d.kind === 'audiooutput'", script);
        Assert.Contains("typeof target.setSinkId", script);
        Assert.DoesNotContain("getUserMedia", script);
        Assert.DoesNotContain("permissions", script);
        Assert.DoesNotContain("selectAudioOutput", script);
        Assert.DoesNotContain("postMessage", script);
    }
}
