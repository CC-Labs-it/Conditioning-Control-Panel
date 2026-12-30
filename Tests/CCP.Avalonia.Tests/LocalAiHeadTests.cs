using System;
using System.IO;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Tests;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class LocalAiHeadTests
{
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]   // headless: no real launch
    [InlineData(true, true, false)]
    public void OnlyARealLaunchOutsideASandboxRunsAnything(bool realLaunch, bool sandboxed, bool runs) =>
        Assert.Equal(runs, LocalAiHead.MayRun(realLaunch, sandboxed));

    [Fact]
    public void TheEndpointSourceIsSetRightAfterTheSettingsAndBeforeAnyAiCall()
    {
        var app = File.ReadAllText(Path.Combine(SourceRoots.RepoRoot, "CCP.Avalonia", "App.axaml.cs"));
        int settings = app.IndexOf("CoreSettings.ServiceProvider = () => Settings;", StringComparison.Ordinal),
            start = app.IndexOf("Platform.LocalAiHead.Start(Settings);", StringComparison.Ordinal);
        Assert.True(settings > 0 && start > settings);
        Assert.True(start < app.IndexOf("new ConditioningControlPanel.Services.Companion.Brain.CompanionBrain(Ai)", StringComparison.Ordinal));
    }
}
