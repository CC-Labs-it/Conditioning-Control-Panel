using System;
using System.IO;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using Xunit;

namespace CCP.Avalonia.Tests;

// game-dtrh: the --dtrh startup shortcut and the app-exit close (WPF App.xaml.cs:3239-3249,5948).
public sealed partial class GameWindowTests
{
    /// <summary>App exit closes a ready DtRH mid-run now (the end-run watchdog cannot tick during exit)
    /// and still banks the run once.</summary>
    [Fact]
    public void Dtrh_AppExitClosesTheWindowNowAndBanksTheRun() => RunDtrh(lab: true, (_, xp, runs, _) =>
    {
        var w = GameWindow.Launch("dtrh")!;
        w.HandleMessage("{\"type\":\"ready\"}");
        w.HandleMessage("{\"type\":\"run-started\"}");
        w.HandleMessage("{\"type\":\"run-progress\",\"score\":100,\"durationSec\":180}");
        GameWindow.CloseDtrhForExit();
        Assert.False(w.IsVisible);
        Assert.False(GameWindow.IsDtrhOpen());
        Assert.Single(xp);
        Assert.Single(runs);

        var dir = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(dir, "CCP.Avalonia"))) dir = Path.GetDirectoryName(dir)!;
        var src = File.ReadAllText(Path.Combine(dir, "CCP.Avalonia", "App.axaml.cs"));
        Assert.Contains("GameWindow.CloseDtrhForExit()", src[src.IndexOf("private void OnDesktopExit", StringComparison.Ordinal)..]);
    });

    [Fact]
    public void Dtrh_CliFlagOpensOnlyForAnAllowedTierAndNeverAsks() => RunDtrh(lab: false, (_, _, _, denied) =>
    {
        Assert.Null(GameWindow.LaunchDtrhFromArgs(new[] { "--panel" }));
        Assert.Null(GameWindow.LaunchDtrhFromArgs(new[] { "--dtrh" }));
        Assert.False(GameWindow.IsDtrhOpen());
        Assert.Empty(denied);   // a refusal only logs
        CoreEntitlement.HasLabProvider = () => true;   // RunDtrh restores it
        CoreEntitlement.HasPremiumProvider = () => true;
        Assert.NotNull(GameWindow.LaunchDtrhFromArgs(new[] { "--dtrh" }));
        Assert.True(GameWindow.IsDtrhOpen());
    });
}
