using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.Race;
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
        race.RaceNewCloudFetch = () => new RaceCloudFetch(System.IO.Path.GetTempPath(), new RaceCloudDownHandler(new List<string>()));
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

    private sealed class RaceCloudDownHandler(List<string> seen) : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, System.Threading.CancellationToken ct)
        {
            lock (seen) seen.Add(request.Method + " " + request.RequestUri);
            return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        }
    }

    /// <summary>WPF CaucusHostService.cs:1248,1310-1360: a cloud track is probed and fetched for charting;
    /// a site that will not hand it over posts fetching progress then the cloud-down error.</summary>
    [Fact]
    public void RaceCloud_TrackIsProbedAndFetchedForChart() => RunRace("rt.original.03", (_, _, _) =>
    {
        var race = OpenRetiredRace();
        var frames = new List<JObject>();
        race.Posted += json => { lock (frames) frames.Add(JObject.Parse(json)); };
        var seen = new List<string>();
        race.RaceNewCloudFetch = () => new RaceCloudFetch(System.IO.Path.GetTempPath(), new RaceCloudDownHandler(seen));
        race.HandleMessage("{\"type\":\"cloud-open\"}");
        Dispatcher.UIThread.RunJobs();
        var cloud = (RaceCloudWindow)typeof(GameWindow).GetField("_raceCloud", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(race)!;
        cloud.Web.ScriptInvoker = _ => Task.FromResult<string?>("ok");
        cloud.Web.OnNavigationCompleted(new Uri("https://bambicloud.com/"));
        cloud.Web.OnWebMessage("{\"type\":\"cloud-track\",\"src\":\"https://bambicloud.com/no-such-track.mp3\",\"title\":\"T\",\"durationSec\":100}");
        Settle(race);
        Assert.Contains(frames, f => (string?)f["type"] == "track-progress" && (string?)f["stage"] == "fetching" && (string?)f["name"] == "T");
        Assert.Contains(seen, r => r.StartsWith("HEAD https://bambicloud.com/no-such-track.mp3"));
        Assert.Contains(seen, r => r.StartsWith("GET https://bambicloud.com/no-such-track.mp3"));
        Assert.Contains(frames, f => (string?)f["type"] == "track-error" && (string?)f["message"] == ConditioningControlPanel.Localization.Loc.Get("race_cloud_down"));
        // WPF CaucusHostService.cs:1091 CloudDownMessage, character for character.
        Assert.Equal("bambicloud is not answering, load a file instead", ConditioningControlPanel.Localization.Loc.Get("race_cloud_down"));
        GameWindow.CloseAllForPanic();
    });
}
