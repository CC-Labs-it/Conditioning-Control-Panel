using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.Friends;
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
        live.HandleMessage("{\"type\":\"ready\"}");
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

    [Fact]
    public void GoonJoin_OfflineModeHidesStaleRoomCodeIgnoresRoomCodeFramesAndFailsOpenInvite() => Run((_, launcher) => WithGoonAccount(() =>
    {
        var s = CoreSettings.Current;
        var oldOffline = s.OfflineMode;
        var oldSvc = FriendsHead.Service;
        using var friends = NewGoonTestFriends();
        FriendsHead.Service = friends;
        try
        {
            launcher.Hide();
            s.OfflineMode = false;
            var w = GameWindow.Launch(GameWindow.GoonId)!;
            w.HandleMessage("{\"type\":\"ready\"}");
            var frames = new List<JObject>();
            w.Posted += json => frames.Add(JObject.Parse(json));

            // Publish a live room code while online.
            w.HandleMessage("{\"type\":\"room-code\",\"code\":\"AB1234\"}");
            Assert.Equal("AB1234", GameWindow.GoonRoomCode);
            Assert.Equal("AB1234", FriendsInviteCodes.GoonCode());
            Assert.Equal(PresenceActivity.GoonHosting, friends.Activity);

            // Flipping OfflineMode hides the stale code and fails OpenGoonRoomForInviteAsync immediately.
            s.OfflineMode = true;
            Assert.Null(GameWindow.GoonRoomCode);
            Assert.Null(FriendsInviteCodes.GoonCode());
            var offlineOpen = GameWindow.OpenGoonRoomForInviteAsync(TimeSpan.FromSeconds(5));
            Assert.True(offlineOpen.Wait(TimeSpan.FromSeconds(5)));
            Assert.Equal((null, false), offlineOpen.Result);
            Assert.DoesNotContain(frames, f => (string?)f["type"] == "host-now");

            // A room-code frame arriving while offline clears the stale code and leaves GoonHosting.
            w.HandleMessage("{\"type\":\"room-code\",\"code\":\"CD5678\"}");
            Assert.Null(GameWindow.GoonRoomCode);
            Assert.Equal(PresenceActivity.Goon, friends.Activity);
            s.OfflineMode = false;
            Assert.Null(GameWindow.GoonRoomCode);

            // An in-flight OpenGoonRoomForInviteAsync interrupted by OfflineMode resolves (null, false) on room-code.
            var waiting = GameWindow.OpenGoonRoomForInviteAsync(TimeSpan.FromSeconds(5));
            Assert.False(waiting.IsCompleted);
            s.OfflineMode = true;
            w.HandleMessage("{\"type\":\"room-code\",\"code\":\"EF9012\"}");
            Assert.True(waiting.Wait(TimeSpan.FromSeconds(5)));
            Assert.Equal((null, false), waiting.Result);
            Assert.Null(GameWindow.GoonRoomCode);
            Assert.Equal(PresenceActivity.Goon, friends.Activity);
            w.Close();
        }
        finally
        {
            s.OfflineMode = oldOffline;
            FriendsHead.Service = oldSvc;
        }
    }));

    [Fact]
    public void GoonJoin_CloseAllForPanicClearsPendingFlagsAndRoomCodeEvenWithNoOpenWindow() => Run((_, launcher) =>
    {
        launcher.Hide();
        Assert.Null(GameWindow.OpenForTests(GameWindow.GoonId));
        var flags = BindingFlags.NonPublic | BindingFlags.Static;
        typeof(GameWindow).GetField("_goonPendingJoinCode", flags)!.SetValue(null, "STALE1");
        typeof(GameWindow).GetField("_goonPendingAutoHost", flags)!.SetValue(null, true);
        typeof(GameWindow).GetField("_goonRoomCode", flags)!.SetValue(null, "ROOM99");

        GameWindow.CloseAllForPanic();

        Assert.Null(GameWindow.GoonRoomCode);
        Assert.Null(GameWindow.TakeGoonPendingJoinCode());
        Assert.False(GameWindow.TakeGoonPendingAutoHost());

        // A subsequent plain launch receives neither stale joinCode nor autoHost.
        var fresh = GameWindow.Launch(GameWindow.GoonId)!;
        var frames = new List<JObject>();
        fresh.Posted += json => frames.Add(JObject.Parse(json));
        fresh.HandleMessage("{\"type\":\"ready\"}");
        var init = Assert.Single(frames, f => (string?)f["type"] == "init");
        Assert.Equal("", (string?)init["joinCode"]);
        Assert.False((bool?)init["autoHost"]);
        fresh.Close();
    });

    [Fact]
    public void GoonJoin_BootingUnreadyWindowUpdatesPendingIntentInsteadOfPostingEarly() => Run((_, launcher) =>
    {
        launcher.Hide();
        // Start with an unready live window: join then host-now before ready -> latest intent (autoHost) wins.
        var booting = GameWindow.Launch(GameWindow.GoonId)!;
        booting.WindowState = WindowState.Minimized;
        var frames = new List<JObject>();
        booting.Posted += json => frames.Add(JObject.Parse(json));
        Assert.False(booting.IsReady);

        Assert.Same(booting, GameWindow.LaunchGoon(duckMainWindow: false, joinCode: "ab-12 34"));
        Assert.Equal(WindowState.Normal, booting.WindowState);
        Assert.True(GameWindow.LaunchGoonToHost(duckMainWindow: false));
        Assert.DoesNotContain(frames, f => (string?)f["type"] is "join-code" or "host-now");

        booting.HandleMessage("{\"type\":\"ready\"}");
        var init = Assert.Single(frames, f => (string?)f["type"] == "init");
        Assert.True((bool?)init["autoHost"]);
        Assert.Equal("", (string?)init["joinCode"]);
        booting.Close();

        // Reverse order on a fresh unready window: host-now then coded join before ready -> joinCode wins.
        Assert.True(GameWindow.LaunchGoonToHost(duckMainWindow: false));
        var second = GameWindow.OpenForTests(GameWindow.GoonId)!;
        Assert.False(second.IsReady);
        var secondFrames = new List<JObject>();
        second.Posted += json => secondFrames.Add(JObject.Parse(json));
        Assert.Same(second, GameWindow.LaunchGoon(duckMainWindow: false, joinCode: "xy-98 zt"));
        Assert.DoesNotContain(secondFrames, f => (string?)f["type"] is "join-code" or "host-now");

        second.HandleMessage("{\"type\":\"ready\"}");
        var secondInit = Assert.Single(secondFrames, f => (string?)f["type"] == "init");
        Assert.Equal("XY98ZT", (string?)secondInit["joinCode"]);
        Assert.False((bool?)secondInit["autoHost"]);
        second.Close();
    });
}
