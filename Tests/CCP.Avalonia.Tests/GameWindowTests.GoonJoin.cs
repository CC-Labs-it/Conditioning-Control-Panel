using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    [Fact]
    public void GoonJoin_LaunchGoonPassesNormalizedJoinCodeOnceAndResetsOnReloadCloseAndRecovery() => Run((_, launcher) =>
    {
        var oldNow = GameWindow.GoonUtcNow;
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        GameWindow.GoonUtcNow = () => now;
        try
        {
            launcher.Hide();
            var w = GameWindow.LaunchGoon(duckMainWindow: false, joinCode: "ab-12 34");
            Assert.NotNull(w);
            var frames = new List<JObject>();
            w!.Posted += json => frames.Add(JObject.Parse(json));

            // First ready consumes joinCode; reload gets empty string.
            w.HandleMessage("{\"type\":\"ready\"}");
            w.HandleMessage("{\"type\":\"ready\"}");
            var inits = frames.Where(f => (string?)f["type"] == "init").ToArray();
            Assert.Equal(2, inits.Length);
            Assert.Equal("AB1234", (string?)inits[0]["joinCode"]);
            Assert.False((bool?)inits[0]["autoHost"]);
            Assert.Equal("", (string?)inits[1]["joinCode"]);

            // Recovery relaunch must not replay the old joinCode.
            now = now.AddSeconds(21);
            w.CheckGoonWatch(now);
            var recovered = Assert.Single(GameWindow.OpenWindowsForTests(), x => x.Spec.Id == GameWindow.GoonId);
            Assert.NotSame(w, recovered);
            var recoveredFrames = new List<JObject>();
            recovered.Posted += json => recoveredFrames.Add(JObject.Parse(json));
            recovered.HandleMessage("{\"type\":\"ready\"}");
            var recoveredInit = Assert.Single(recoveredFrames, f => (string?)f["type"] == "init");
            Assert.Equal("", (string?)recoveredInit["joinCode"]);
            Assert.False((bool?)recoveredInit["autoHost"]);
            recovered.Close();

            // Closing before ready clears pending joinCode so the next plain launch gets empty string.
            var closedEarly = GameWindow.LaunchGoon(duckMainWindow: false, joinCode: "XY98ZT");
            Assert.NotNull(closedEarly);
            closedEarly!.Close();
            var plain = GameWindow.Launch(GameWindow.GoonId);
            Assert.NotNull(plain);
            var plainFrames = new List<JObject>();
            plain!.Posted += json => plainFrames.Add(JObject.Parse(json));
            plain.HandleMessage("{\"type\":\"ready\"}");
            Assert.Equal("", (string?)Assert.Single(plainFrames, f => (string?)f["type"] == "init")["joinCode"]);
            plain.Close();
        }
        finally { GameWindow.GoonUtcNow = oldNow; }
    });

    [Fact]
    public void GoonJoin_LiveWindowReceivesJoinCodeFrameAndRestoresWithoutSecondWindow() => Run((_, launcher) =>
    {
        launcher.Hide();
        var live = GameWindow.Launch(GameWindow.GoonId)!;
        live.WindowState = WindowState.Minimized;
        var frames = new List<JObject>();
        live.Posted += json => frames.Add(JObject.Parse(json));

        var again = GameWindow.LaunchGoon(duckMainWindow: false, joinCode: "cd-56 78");
        Assert.Same(live, again);
        Assert.Single(GameWindow.OpenWindowsForTests(), x => x.Spec.Id == GameWindow.GoonId);
        Assert.Equal(WindowState.Normal, live.WindowState);
        var msg = Assert.Single(frames, f => (string?)f["type"] == "join-code");
        Assert.Equal("CD5678", (string?)msg["code"]);
        live.Close();
    });

    [Fact]
    public void GoonJoin_RefusesOfflineAndInvalidCodes() => Run((_, launcher) => WithGoonAccount(() =>
    {
        var s = CoreSettings.Current;
        var oldOffline = s.OfflineMode;
        try
        {
            launcher.Hide();
            // Invalid join codes fail closed before opening or posting.
            s.OfflineMode = false;
            Assert.True(GameWindow.GoonCanHost);
            Assert.True(GameWindow.GoonJoiningAllowed);
            foreach (var bad in new[] { "", "   ", "AB", "bad@code", "ABCDEFGHIJKLM" })
            {
                Assert.Null(GameWindow.LaunchGoon(duckMainWindow: false, joinCode: bad));
                Assert.Null(GameWindow.OpenForTests(GameWindow.GoonId));
            }

            // OfflineMode refuses coded join and LaunchGoonToHost, and disables online caps in init.
            s.OfflineMode = true;
            Assert.False(GameWindow.GoonCanHost);
            Assert.False(GameWindow.GoonJoiningAllowed);
            Assert.Null(GameWindow.LaunchGoon(duckMainWindow: false, joinCode: "AB1234"));
            Assert.False(GameWindow.LaunchGoonToHost(duckMainWindow: false));
            Assert.Null(GameWindow.OpenForTests(GameWindow.GoonId));

            // Even with a live window, offline coded join and host-now post nothing and refuse.
            var live = GameWindow.Launch(GameWindow.GoonId)!;
            var frames = new List<JObject>();
            live.Posted += json => frames.Add(JObject.Parse(json));
            Assert.Null(GameWindow.LaunchGoon(duckMainWindow: false, joinCode: "AB1234"));
            Assert.False(GameWindow.LaunchGoonToHost(duckMainWindow: false));
            Assert.DoesNotContain(frames, f => (string?)f["type"] is "join-code" or "host-now");

            live.HandleMessage("{\"type\":\"ready\"}");
            var init = Assert.Single(frames, f => (string?)f["type"] == "init");
            Assert.False((bool?)init["caps"]?["canHost"]);
            Assert.False((bool?)init["caps"]?["canJoin"]);
            Assert.False((bool?)init["caps"]?["mediaTransfer"]);
            Assert.Equal("", (string?)init["joinCode"]);
            Assert.False((bool?)init["autoHost"]);

            // Live window online still refuses invalid codes without posting join-code.
            s.OfflineMode = false;
            frames.Clear();
            Assert.Null(GameWindow.LaunchGoon(duckMainWindow: false, joinCode: "bad@code"));
            Assert.DoesNotContain(frames, f => (string?)f["type"] == "join-code");
            live.Close();
        }
        finally { s.OfflineMode = oldOffline; }
    }));

    [Fact]
    public void GoonJoin_LaunchGoonToHostPassesAutoHostOnceAndResetsOnEarlyClose() => Run((_, launcher) =>
    {
        launcher.Hide();
        Assert.True(GameWindow.LaunchGoonToHost(duckMainWindow: false));
        var w = GameWindow.OpenForTests(GameWindow.GoonId);
        Assert.NotNull(w);
        var frames = new List<JObject>();
        w!.Posted += json => frames.Add(JObject.Parse(json));
        w.HandleMessage("{\"type\":\"ready\"}");
        w.HandleMessage("{\"type\":\"ready\"}");
        var inits = frames.Where(f => (string?)f["type"] == "init").ToArray();
        Assert.Equal(2, inits.Length);
        Assert.True((bool?)inits[0]["autoHost"]);
        Assert.Equal("", (string?)inits[0]["joinCode"]);
        Assert.False((bool?)inits[1]["autoHost"]);
        w.Close();

        // Closing before ready clears pending autoHost.
        Assert.True(GameWindow.LaunchGoonToHost(duckMainWindow: false));
        GameWindow.OpenForTests(GameWindow.GoonId)!.Close();
        var plain = GameWindow.Launch(GameWindow.GoonId)!;
        var plainFrames = new List<JObject>();
        plain.Posted += json => plainFrames.Add(JObject.Parse(json));
        plain.HandleMessage("{\"type\":\"ready\"}");
        Assert.False((bool?)Assert.Single(plainFrames, f => (string?)f["type"] == "init")["autoHost"]);
        plain.Close();
    });
}
