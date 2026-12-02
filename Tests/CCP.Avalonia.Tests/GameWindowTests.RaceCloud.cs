using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Games;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    [Fact]
    public void RaceCloud_PanicDisposesOpenWindow() => RunRace("rt.original.03", (_, _, _) =>
    {
        var race = OpenRetiredRace();
        race.HandleMessage("{\"type\":\"cloud-open\"}");
        Dispatcher.UIThread.RunJobs();
        var cloud = typeof(GameWindow).GetField("_raceCloud", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(race) as RaceCloudWindow;
        Assert.NotNull(cloud);
        Assert.True(cloud.IsOpen);
        race.HandleMessage("{\"type\":\"ready\"}");
        GameWindow.CloseAllForPanic();
        Dispatcher.UIThread.RunJobs();
        Assert.False(cloud.IsOpen);
    });
    [Fact]
    public void RaceCloud_QueuedOpenCannotOutlivePanic() => RunRace("rt.original.03", (_, _, _) =>
    {
        var race = OpenRetiredRace();
        race.HandleMessage("{\"type\":\"ready\"}");
        race.HandleMessage("{\"type\":\"cloud-open\"}");
        GameWindow.CloseAllForPanic();
        Dispatcher.UIThread.RunJobs();
        var cloud = typeof(GameWindow).GetField("_raceCloud", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(race);
        Assert.Null(cloud);
        race.HandleMessage("{\"type\":\"exit-done\"}");
    });
    [Fact]
    public void RaceCloud_ClockAndPauseReachTheOtherPage() => RunRace("rt.original.03", (_, _, _) =>
    {
        var race = OpenRetiredRace();
        var frames = new List<JObject>();
        race.Posted += json => frames.Add(JObject.Parse(json));
        race.HandleMessage("{\"type\":\"cloud-open\"}");
        Dispatcher.UIThread.RunJobs();
        var cloud = (RaceCloudWindow)typeof(GameWindow).GetField("_raceCloud", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(race)!;
        var scripts = new List<string>();
        cloud.Web.ScriptInvoker = script => { scripts.Add(script); return Task.FromResult<string?>("ok"); };
        cloud.Web.OnNavigationCompleted(new Uri("https://bambicloud.com/"));
        cloud.Web.OnWebMessage("{\"type\":\"cloud-track\",\"src\":\"https://bambicloud.com/audio.mp3\",\"durationSec\":100}");
        cloud.Web.OnWebMessage("{\"type\":\"cloud-clock\",\"t\":12.5,\"playing\":true,\"durationSec\":100}");
        cloud.Web.OnWebMessage("{\"type\":\"cloud-play\"}");
        race.PostRaceClock();
        Assert.Contains(frames, f => (string?)f["type"] == "cloud-run");
        Assert.Contains(frames, f => (string?)f["type"] == "track-clock" && (double?)f["t"] == 12.5 && (bool?)f["playing"] == true);
        scripts.Clear();
        race.HandleMessage("{\"type\":\"track-pause\",\"on\":true}");
        Assert.Contains(scripts, script => script.Contains("cloud-set-paused"));
        GameWindow.CloseAllForPanic();
    });

}
