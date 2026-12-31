using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Prizes;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Row ctrl-sparkle-flight, the sheet's last leg (WPF SparkleFlightDirector PageStars / PageLanded, CONTRACT.md
/// "Sheet additions"): with the sheet down over the launcher the page is told the host flies (init.walletFly), a credit
/// under the sheet waits for the page's stars, and the page's <c>wallet-stars</c> paths fly in the host's layer with the
/// chip counting as they land; <c>wallet-land</c> alone counts and settles the chip.</summary>
public sealed partial class GameWindowTests
{
    private static string StarsFrame(int n) => new JObject
    {
        ["type"] = "wallet-stars", ["dir"] = "in", ["n"] = n,
        ["stars"] = new JArray(Enumerable.Range(0, 6).Select(i => new JObject
        {
            ["d"] = i * 40, ["ms"] = 900,
            ["k"] = new JArray(new JArray(0, 300 + i * 20, 400, 0.4, 0, 1), new JArray(0.6, 600, 120, 1, 90, 1), new JArray(1, 880, -30, 0.5, 180, 1)),
        })),
    }.ToString();

    [Fact]
    public void SheetStars_ThePageHandsItsStarsToTheHost_TheChipCountsAsTheyLand() => RunSheet((shell, launcher, sent) =>
    {
        var s = CoreSettings.Current;
        var (oldStop, oldSound) = (CoreAudio.PlayStoppableProvider, s.LauncherSoundEnabled);
        try
        {
            CoreAudio.PlayStoppableProvider = (_, _, _, _, done) => { done?.Invoke(); return () => { }; };   // silent
            (s.MotionLevel, s.SkillPoints) = (MotionLevel.Full, 100);
            launcher.RefreshAccount();
            launcher.Activate();
            // RED-1: the chip counts up from 0 on show (WPF LauncherWindow.Choreo.cs:89, :618-638, 0.9 s), so a read
            // before the frame clock has run catches a number on its way up ("0", "31"). Land it first, as SparkleFlight does.
            launcher.StepFx(1);
            launcher.FindControl<Button>("SpChip")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var view = ReadySheet(sent);
            Assert.True((bool)sent.Single(o => (string?)o["type"] == "init")["walletFly"]!);
            Assert.True(SparkleFlightDirector.PageFliesOver!(launcher));

            // A buy lands under the sheet: the number waits for the page's stars.
            SparklesLedger.Write(s, 160, SparkleSource.CounterBuy);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("100", Readout(launcher));
            view.HandleMessage(StarsFrame(60));
            // The layer runs on a real clock until pinned, and the flight lasts about a second: a loaded runner's
            // RunJobs below landed all six before the count (Linux shard 2 of #6785, "Expected 6, Actual 0").
            // The hand-over is synchronous, so pin the clock at the flight's start before any job runs.
            var layer = SparkleFlightDirector.LayerOf(launcher)!;
            layer.FrameAt(0);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(6, layer.StarsInAir);
            layer.FrameAt(600);
            Assert.Equal((6, "100"), (layer.StarsInAir, Readout(launcher)));   // in the air, nothing landed yet
            if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 })
                CounterSheetViewTests.ShootIf(launcher, "star-flight-sheet.png");
            layer.FrameAt(SheetStarPlan.MaxEndMs);
            Assert.Equal(0, layer.StarsInAir);
            launcher.StepFx(0.2);   // WPF SparkleFly.cs:54: each landing reaches the number on a 0.12 s odometer
            Assert.Equal("160", Readout(launcher));

            // wallet-land alone (a page that draws every star itself): the chip counts and settles on the last.
            SparklesLedger.Write(s, 200, SparkleSource.CounterBuy);
            Dispatcher.UIThread.RunJobs();
            view.HandleMessage("{\"type\":\"wallet-land\",\"k\":0.5}");
            launcher.StepFx(0.2);
            Assert.Equal("180", Readout(launcher));
            view.HandleMessage("{\"type\":\"wallet-land\",\"k\":1}");
            launcher.StepFx(0.2);
            Assert.Equal("200", Readout(launcher));
        }
        finally { (CoreAudio.PlayStoppableProvider, s.LauncherSoundEnabled) = (oldStop, oldSound); }
    });
}
