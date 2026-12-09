using System;
using System.Collections.Generic;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF App.xaml.cs:4105-4234: the game shortcuts on the command line. Exact, ordinal flags in WPF's order;
/// --fyp asks the non-interactive tier check and only logs a refusal; --race-track and --race-cloud take the race's
/// dev door; WPF LogPipeline.VerboseRequested (:65-86) for --verbose.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class GameWindowArgsTests
{
    private static List<string> Record(string[] args, bool fypAllowed = true)
    {
        var seen = new List<string>();
        var saved = (GameWindow.ArgsLaunch, GameWindow.ArgsLaunchRaceDev, GameWindow.ArgsFypVerdict);
        try
        {
            GameWindow.ArgsLaunch = id => { seen.Add(id); return null; };
            GameWindow.ArgsLaunchRaceDev = (track, cloud) => { seen.Add("race-dev:" + (track ?? "") + ":" + cloud); return null; };
            GameWindow.ArgsFypVerdict = () => new TierVerdict(fypAllowed, "For You", ConditioningControlPanel.Models.PatreonTier.Level1, fypAllowed ? "" : "denied");
            GameWindow.LaunchShortcutsFromArgs(args);
        }
        finally { (GameWindow.ArgsLaunch, GameWindow.ArgsLaunchRaceDev, GameWindow.ArgsFypVerdict) = saved; }
        return seen;
    }

    [Theory]
    [InlineData("--race", "raceclassic")]
    [InlineData("--goon", "goon")]
    [InlineData("--fyp", "fyp")]
    [InlineData("--arcademy", "arcademy")]
    [InlineData("--race-cloud", "race-dev::True")]
    public void EachShortcutOpensWhatWpfOpens(string flag, string expected)
        => Assert.Equal(new[] { expected }, Record(new[] { flag }));

    [Fact]
    public void RaceTrackTakesTheFileAfterIt()
    {
        Assert.Equal(new[] { "race-dev:C:/x.mp3:False" }, Record(new[] { "--race-track", "C:/x.mp3" }));
        Assert.Empty(Record(new[] { "--race-track" }));
    }

    [Fact]
    public void FlagsAreExactOrdinalAndInWpfOrder()
    {
        Assert.Empty(Record(new[] { "--RACE", "--goon-vectors", "--fyp=1", "-race" }));
        Assert.Equal(new[] { "raceclassic", "race-dev::True", "goon", "fyp", "arcademy" },
            Record(new[] { "--arcademy", "--fyp", "--goon", "--race-cloud", "--race" }));
    }

    [Fact]
    public void FypRefusedByItsTierOnlyLogs() => Assert.Empty(Record(new[] { "--fyp" }, fypAllowed: false));

    [Theory]
    [InlineData(new[] { "--verbose" }, null, true)]
    [InlineData(new[] { "/VERBOSE" }, null, true)]
    [InlineData(new[] { "-verbose" }, null, true)]
    [InlineData(new string[0], "1", true)]
    [InlineData(new string[0], "TRUE", true)]
    [InlineData(new string[0], "0", false)]
    [InlineData(new[] { "--verbose=1" }, null, false)]
    public void VerboseAsksForDebugOnDisk(string[] args, string? env, bool expected)
        => Assert.Equal(expected, ConditioningControlPanel.Avalonia.Program.VerboseRequested(args, _ => env));
}
