using System;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MacWindowsTests
{
    private static readonly MacWindows.Bounds Left = new(-1440, -180, 1440, 900);
    private static readonly MacWindows.App App = new(84, "FireFox", true);

    [Fact]
    public void ProcessListIsNormalizedUniqueAndExcludesTheAppAndAgents()
    {
        MacWindows.App[] apps = { App, new(85, "firefox", true), new(30, "CCP", true),
            new(78, "helper", false), new(0, "system", true), new(105, "editor", true) };
        Assert.Equal(new[] { "editor", "firefox" }, MacWindows.Names(apps, 30));
    }

    [Fact]
    public void AllFieldsComeFromOneForegroundWindow()
    {
        var sample = MacWindows.Match(App, 84, 731, 0, "Private Window", Left, new[] { Left });
        Assert.NotNull(sample);
        Assert.Equal("Private Window", sample.Title);
        Assert.Equal("firefox", sample.ProcessName);
        Assert.True(sample.IsFullscreen);
        Assert.Null(MacWindows.Match(App, 85, 731, 0, "Other", Left, new[] { Left }));
        Assert.Null(MacWindows.Match(App, 84, 731, 3, "Panel", Left, new[] { Left }));
        Assert.Null(MacWindows.Match(App, 84, 0, 0, "Gone", Left, new[] { Left }));
    }

    [Fact]
    public void BoundsShareQuartzCoordinatesEvenAboveAndLeftOfMain()
    {
        Assert.True(MacWindows.Covers(Left, Left));
        Assert.False(MacWindows.Covers(Left with { Width = 1439 }, Left));
        Assert.False(MacWindows.Covers(Left with { Y = -179 }, Left));
        Assert.False(MacWindows.Covers(new(0, 0, 1920, 1080), Left));
        Assert.False(MacWindows.Covers(Left, default));
        Assert.False(MacWindows.Match(new(84, "Dock", false), 84, 91, 0, "", Left, new[] { Left })!.IsFullscreen);
    }

    [Fact]
    public void GeometryChecksDoNotReadTitlesAndRevocationDropsAPendingWindow()
    {
        Assert.Empty(MacWindows.Title(false, () => throw new InvalidOperationException()));
        Assert.Equal("title", MacWindows.Title(true, () => "title"));
        Assert.True(MacWindows.StillCurrent(84, 84, true));
        Assert.False(MacWindows.StillCurrent(84, 84, false));
        Assert.False(MacWindows.StillCurrent(84, 85, true));
        Assert.False(MacWindows.StillCurrent(0, 0, true));
    }

    [Fact]
    public void IsolatedMacTestHostsNeverObserveTheDesktop()
    {
        if (!OperatingSystem.IsMacOS() || Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") is null) return;
        Assert.Empty(MacWindows.Running());
        Assert.Empty(MacWindows.ForegroundProcess());
        Assert.Null(MacWindows.Read());
        Assert.Equal(0u, MacWindows.ForegroundPid());
    }
}
