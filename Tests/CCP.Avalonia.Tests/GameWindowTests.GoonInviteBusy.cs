using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.Friends;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    private static FriendsService NewGoonTestFriends() =>
        new(new FriendsApi(null, () => null, "http://127.0.0.1:9"), () => null, readShared: () => false, writeShared: _ => { });

    private static GameWindow OpenTestGoonWindow()
    {
        var w = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
        w.Load(GameWindow.Server()); w.Show();
        return w;
    }

    [Fact]
    public void GoonInviteBusy_RoomCodeNormalizesReEmitsClearsResetsAndUpdatesPresence() => Run((_, _) =>
    {
        var oldSvc = FriendsHead.Service;
        using var friends = NewGoonTestFriends();
        FriendsHead.Service = friends;
        var changed = 0;
        void OnChanged() => changed++;
        void Throwing() => throw new InvalidOperationException("listener boom");
        GameWindow.GoonRoomCodeChanged += Throwing;
        GameWindow.GoonRoomCodeChanged += OnChanged;
        try
        {
            var w = OpenTestGoonWindow();
            Assert.Equal(PresenceActivity.Goon, friends.Activity);
            Assert.Null(GameWindow.GoonRoomCode); Assert.Null(FriendsInviteCodes.GoonCode());

            // Valid code normalizes, enters GoonHosting, and reaches FriendsInviteCodes.
            w.HandleMessage("{\"type\":\"room-code\",\"code\":\"ab-12 34\"}");
            Assert.Equal("AB1234", GameWindow.GoonRoomCode); Assert.Equal("AB1234", FriendsInviteCodes.GoonCode());
            Assert.Equal(PresenceActivity.GoonHosting, friends.Activity); Assert.Equal(1, changed);

            // Re-telling the same code raises GoonRoomCodeChanged again (again: true).
            w.HandleMessage("{\"type\":\"room-code\",\"code\":\"ab1234\"}");
            Assert.Equal("AB1234", GameWindow.GoonRoomCode); Assert.Equal(2, changed);

            // Empty code clears and drops back to Goon; a repeated empty code is a no-op.
            w.HandleMessage("{\"type\":\"room-code\",\"code\":\"\"}");
            Assert.Null(GameWindow.GoonRoomCode); Assert.Null(FriendsInviteCodes.GoonCode());
            Assert.Equal(PresenceActivity.Goon, friends.Activity); Assert.Equal(3, changed);
            w.HandleMessage("{\"type\":\"room-code\",\"code\":\"\"}");
            Assert.Equal(3, changed);

            // Invalid, short, missing, or non-string codes clear prior code and never store invalid input.
            w.HandleMessage("{\"type\":\"room-code\",\"code\":\"xy-99 00\"}");
            Assert.Equal("XY9900", GameWindow.GoonRoomCode);
            w.HandleMessage("{\"type\":\"room-code\",\"code\":\"bad@code\"}");
            Assert.Null(GameWindow.GoonRoomCode); Assert.Equal(PresenceActivity.Goon, friends.Activity); Assert.Equal(5, changed);
            w.HandleMessage("{\"type\":\"room-code\",\"code\":\"AB\"}");
            w.HandleMessage("{\"type\":\"room-code\",\"code\":1234}");
            w.HandleMessage("{\"type\":\"room-code\"}");
            Assert.Null(GameWindow.GoonRoomCode); Assert.Equal(5, changed);

            // A fresh ready clears the old document's room code while keeping Goon activity.
            w.HandleMessage("{\"type\":\"room-code\",\"code\":\"zz8877\"}");
            w.HandleMessage("{\"type\":\"ready\"}");
            Assert.Null(GameWindow.GoonRoomCode); Assert.Equal(PresenceActivity.Goon, friends.Activity);

            // Window close clears room code and leaves both GoonHosting and Goon.
            w.HandleMessage("{\"type\":\"room-code\",\"code\":\"qq5566\"}");
            w.Close();
            Assert.Null(GameWindow.GoonRoomCode); Assert.Null(FriendsInviteCodes.GoonCode());
            Assert.Equal(PresenceActivity.Panel, friends.Activity);
        }
        finally { GameWindow.GoonRoomCodeChanged -= OnChanged; GameWindow.GoonRoomCodeChanged -= Throwing; FriendsHead.Service = oldSvc; }
    });

    [Fact]
    public void GoonInviteBusy_OpenRoomReusesLiveCodePostsHostNowAndHandlesBusyAndTimeout() => Run((_, _) =>
    {
        var busyCount = 0;
        void OnBusy() => busyCount++;
        void ThrowingBusy() => throw new InvalidOperationException("busy boom");
        GameWindow.GoonHostBusy += ThrowingBusy;
        GameWindow.GoonHostBusy += OnBusy;
        try
        {
            var w = OpenTestGoonWindow();
            w.HandleMessage("{\"type\":\"ready\"}");
            var sent = new List<JObject>();
            w.Posted += json => sent.Add(JObject.Parse(json));

            var waiting = GameWindow.OpenGoonRoomForInviteAsync(TimeSpan.FromSeconds(5));
            Assert.Single(sent, f => (string?)f["type"] == "host-now");
            w.HandleMessage("{\"type\":\"room-code\",\"code\":\"bad@code\"}");
            Assert.False(waiting.IsCompleted);
            w.HandleMessage("{\"type\":\"room-code\",\"code\":\"cd-56 78\"}");
            Assert.True(waiting.Wait(TimeSpan.FromSeconds(5))); Assert.Equal(("CD5678", false), waiting.Result);

            var reused = GameWindow.OpenGoonRoomForInviteAsync(TimeSpan.FromSeconds(5));
            Assert.True(reused.Wait(TimeSpan.FromSeconds(5))); Assert.Equal(("CD5678", false), reused.Result);
            Assert.Single(sent, f => (string?)f["type"] == "host-now");

            w.HandleMessage("{\"type\":\"room-code\",\"code\":\"\"}");
            var busyWait = GameWindow.OpenGoonRoomForInviteAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(2, sent.Count(f => (string?)f["type"] == "host-now"));
            w.HandleMessage("{\"type\":\"host-busy\"}");
            Assert.Equal(1, busyCount);
            Assert.True(busyWait.Wait(TimeSpan.FromSeconds(5))); Assert.Equal((null, true), busyWait.Result);

            var timedOut = GameWindow.OpenGoonRoomForInviteAsync(TimeSpan.FromMilliseconds(20));
            Assert.True(timedOut.Wait(TimeSpan.FromSeconds(5))); Assert.Equal((null, false), timedOut.Result);

            w.Close();
            // The host is registered (#5489): with no window an invite opens one that lands on the host screen once
            // (WPF GoonHostService.cs:163-175 LaunchToHost, :494 autoHost = TakePendingAutoHost()).
            var opened = GameWindow.OpenGoonRoomForInviteAsync(TimeSpan.FromSeconds(5));
            var fresh = GameWindow.OpenForTests("goon")!;
            Assert.NotSame(w, fresh);
            var boot = new List<JObject>();
            fresh.Posted += json => boot.Add(JObject.Parse(json));
            fresh.HandleMessage("{\"type\":\"ready\"}");
            fresh.HandleMessage("{\"type\":\"ready\"}");
            Assert.Equal(new bool?[] { true, false }, boot.Where(f => (string?)f["type"] == "init").Select(f => (bool?)f["autoHost"]));
            Assert.False(GameWindow.TakeGoonPendingAutoHost());
            fresh.HandleMessage("{\"type\":\"room-code\",\"code\":\"ef9012\"}");
            Assert.True(opened.Wait(TimeSpan.FromSeconds(5))); Assert.Equal(("EF9012", false), opened.Result);
            fresh.Close();
        }
        finally { GameWindow.GoonHostBusy -= OnBusy; GameWindow.GoonHostBusy -= ThrowingBusy; }
    });

    [Fact]
    public void GoonInviteBusy_PanicClearsRoomCodeCancelsWaitAndDropsLateFrames() => Run((_, _) =>
    {
        var oldSvc = FriendsHead.Service;
        using var friends = NewGoonTestFriends();
        FriendsHead.Service = friends;
        var busyCount = 0;
        void OnBusy() => busyCount++;
        GameWindow.GoonHostBusy += OnBusy;
        try
        {
            var first = OpenTestGoonWindow();
            first.HandleMessage("{\"type\":\"room-code\",\"code\":\"pk1122\"}");
            Assert.Equal("PK1122", GameWindow.GoonRoomCode); Assert.Equal(PresenceActivity.GoonHosting, friends.Activity);

            GameWindow.CloseAllForPanic();
            Assert.Null(GameWindow.GoonRoomCode); Assert.Null(FriendsInviteCodes.GoonCode());
            Assert.Equal(PresenceActivity.Panel, friends.Activity);

            var second = OpenTestGoonWindow();
            var pending = GameWindow.OpenGoonRoomForInviteAsync(TimeSpan.FromSeconds(5));
            Assert.False(pending.IsCompleted);
            GameWindow.CloseAllForPanic();
            Assert.True(pending.Wait(TimeSpan.FromSeconds(5))); Assert.Equal((null, false), pending.Result);

            second.HandleMessage("{\"type\":\"room-code\",\"code\":\"lt9988\"}");
            second.HandleMessage("{\"type\":\"host-busy\"}");
            Assert.Null(GameWindow.GoonRoomCode); Assert.Equal(0, busyCount);
            Assert.Equal(PresenceActivity.Panel, friends.Activity);
        }
        finally { GameWindow.GoonHostBusy -= OnBusy; FriendsHead.Service = oldSvc; }
    });
}
