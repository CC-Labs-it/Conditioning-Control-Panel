using System.Collections.Generic;
using System.Linq;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Safety;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    // WPF GlassroadHostService.cs:37: the race's net relay gives up after 20 s (the chess client's 30 s is not its ceiling).
    [Fact]
    public void Glassroad_NetRelayGivesUpAfterTwentySeconds() =>
        Assert.Equal(System.TimeSpan.FromSeconds(20), GameWindow.GlassroadNetTimeout);

    [Fact]
    public void Glassroad_CounterDoor_ReturnsOwnedAndPanicClosesBoth() => RunGlassroad((shell, _, _) =>
    {
        var race = GameWindow.Launch(GameWindow.GlassroadId)!;
        var sent = new List<JObject>();
        race.Posted += json => sent.Add(JObject.Parse(json));
        race.HandleMessage("{\"type\":\"ready\"}");
        var raceInit = sent.Single(o => (string?)o["type"] == "init");
        Assert.True((bool)raceInit["caps"]!["prizeCounter"]!);
        sent.Clear();
        race.HandleMessage("{\"type\":\"open-prize-counter\"}");
        Dispatcher.UIThread.RunJobs();
        Assert.True((bool)sent.Single(o => (string?)o["type"] == "pause")["on"]!);
        // WPF GameCounterSheet: the counter is the sheet inside the race's own window, never a separate counter window.
        var counter = CounterUnderTest.Now();
        Assert.NotNull(counter);
        Assert.True(counter!.IsSheetOver(race));
        counter.Ready();
        var init = counter.Sent.Single(o => (string?)o["type"] == "init");
        Assert.Equal(("glassroad", "kart"), ((string?)init["from"], (string?)init["tab"]));
        Assert.Null(init["sheet"]);   // over a game the page draws its own wallet line
        race.HandleMessage("{\"type\":\"open-prize-counter\"}");
        Dispatcher.UIThread.RunJobs();
        Assert.Same(counter.Surface, CounterUnderTest.Now()!.Surface);   // brought forward, never a second one
        sent.Clear();
        counter.HandleMessage("{\"type\":\"close\"}");
        Dispatcher.UIThread.RunJobs();
        Assert.Single(sent.Where(o => (string?)o["type"] == "owned"));
        Assert.Null(CounterUnderTest.Now());

        race.HandleMessage("{\"type\":\"open-prize-counter\"}");
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(CounterUnderTest.Now());
        sent.Clear();
        GameWindow.CloseCounterForExit();
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(sent, o => (string?)o["type"] == "owned");

        race.HandleMessage("{\"type\":\"open-prize-counter\"}");
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(CounterUnderTest.Now());
        sent.Clear();
        PanicSurfaces.All.Single(p => p.Id == "games").Stop(shell);
        Dispatcher.UIThread.RunJobs();
        Assert.False(GameWindow.IsAnyOpen());
        Assert.Null(CounterUnderTest.Now());
        Assert.DoesNotContain(sent, o => (string?)o["type"] == "owned");
    });

    [Fact]
    public void Glassroad_LinuxShellCounterReturnFocusesShell() => RunShellRace((_, race, host, process, _) =>
    {
        host.Receive(JObject.Parse("{\"type\":\"ready\"}"));
        host.Receive(JObject.Parse("{\"type\":\"open-prize-counter\"}"));
        Dispatcher.UIThread.RunJobs();
        string NextType()
        {
            var read = process.StandardOutput.ReadLineAsync();
            Assert.True(read.Wait(5000));
            return (string)JObject.Parse(read.Result!)["type"]!;
        }
        Assert.Equal("init", NextType());
        Assert.Equal("focus", NextType());
        Assert.Equal("pause", NextType());
        GameWindow.OpenForTests(GameWindow.PrizeCounterId)!.CloseFor("back");
        Assert.Equal("owned", NextType());
        Assert.Equal("focus", NextType());
    });

    [Fact]
    public void Glassroad_QueuedCounterDoorCannotReopenAfterPanic() => RunGlassroad((shell, _, _) =>
    {
        var race = GameWindow.Launch(GameWindow.GlassroadId)!;
        race.HandleMessage("{\"type\":\"open-prize-counter\"}");
        PanicSurfaces.All.Single(p => p.Id == "games").Stop(shell);
        Dispatcher.UIThread.RunJobs();
        Assert.False(GameWindow.IsAnyOpen());
    });
}
