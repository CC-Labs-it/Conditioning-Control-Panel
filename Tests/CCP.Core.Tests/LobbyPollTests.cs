using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.GoonGame;
using ConditioningControlPanel.Services.Lobby;
using ConditioningControlPanel.Services.PieceByPiece;
using Xunit;
namespace CCP.Core.Tests;
public sealed class LobbyPollTests {
    [Fact]
    public void TableIdsMatchWpfBoundaries() {
        foreach (var id in new[] { "p_a", "p_Az09_-", "p_" + new string('a', 62) }) Assert.True(PbpWatchRules.IsTableId(id));
        foreach (var id in new string?[] { null, "", "p_", "P_a", "m_a", "p_é", "p_a/", "p_a b", "p_a\n", "p_" + new string('a', 63) }) Assert.False(PbpWatchRules.IsTableId(id));
    }
    private sealed class Timer : IUiTimer {
        public TimeSpan Interval { get; set; }
        public event EventHandler? Tick;
        public bool Running;
        public void Start() => Running = true;
        public void Stop() => Running = false;
        public void OnUiThread(Action action) => action();
        public void Fire() { if (Running) Tick?.Invoke(this, EventArgs.Empty); }
    }
    [Fact]
    public async Task SignedOutDoesNotFetchAndLastLeaseStopsTimer() {
        var timer = new Timer(); var calls = 0;
        using var lobby = new LobbyPoll(timer, () => false, () => Array.Empty<Friend>(),
            () => { calls++; return Task.FromResult(PbpLobbyReply.Empty); },
            () => throw new Exception(), () => throw new Exception());
        var a = lobby.Watch(); var b = lobby.Watch();
        Assert.True(timer.Running);
        await lobby.RefreshAsync();
        Assert.Equal(0, calls);
        Assert.Equal(LobbySnapshot.Empty, lobby.Snapshot);
        a.Dispose(); a.Dispose(); Assert.True(timer.Running);
        b.Dispose(); Assert.False(timer.Running);
    }
    [Fact]
    public async Task ConcurrentWatchersShareRoundMergeAllSourcesAndBackoffResets() {
        var timer = new Timer();
        var pending = new TaskCompletionSource<PbpLobbyReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var fail = false;
        using var lobby = new LobbyPoll(timer, () => true, () => Array.Empty<Friend>(),
            () => { calls++; return fail ? Task.FromResult(PbpLobbyReply.Empty) : pending.Task; },
            () => Task.FromResult(new OpenTablesReply(false, true, new[] { new OpenTable("CODE", "Goon", 1, null, false, null, false, 0, false, 0) }, null)),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)new[] { new RemoteSeat("r", "Remote", 1, "light", Array.Empty<string>(), true) }, !fail)));
        using var a = lobby.Watch(); using var b = lobby.Watch();
        var round = lobby.RefreshAsync();
        Assert.Same(round, lobby.RefreshAsync()); Assert.Equal(1, calls);
        pending.SetResult(new PbpLobbyReply(new[] { new PbpOpenSeat("p", "Chess", 300000, 0, 0) }, Array.Empty<PbpPlayingGame>(), true));
        await round;
        Assert.Equal(2, lobby.Snapshot.Open.Count);
        Assert.Single(lobby.Snapshot.Playing);
        Assert.True(lobby.LastRoundOk);
        fail = true;
        foreach (var seconds in new[] { 20, 40, 60, 60 }) {
            await lobby.RefreshAsync(); Assert.Equal(TimeSpan.FromSeconds(seconds), timer.Interval);
        }
        Assert.False(lobby.LastRoundOk);
        fail = false; await lobby.RefreshAsync(); Assert.Equal(LobbyPollPlan.Base, timer.Interval);
    }
    [Fact]
    public async Task SignOutDuringRoundClearsRowsAndDisposedRoundCannotPublish() {
        var timer = new Timer(); var signedIn = true; var changed = 0;
        var pending = new TaskCompletionSource<PbpLobbyReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lobby = new LobbyPoll(timer, () => signedIn, () => Array.Empty<Friend>(), () => pending.Task,
            () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)));
        lobby.Changed += _ => changed++;
        var round = lobby.RefreshAsync(); signedIn = false;
        pending.SetResult(new PbpLobbyReply(new[] { new PbpOpenSeat("p", "Chess", 1, 0, 0) }, Array.Empty<PbpPlayingGame>(), true));
        await round; Assert.Equal(LobbySnapshot.Empty, lobby.Snapshot);
        lobby.Dispose(); timer.Fire(); await lobby.RefreshAsync(); Assert.Equal(1, changed);
    }
    [Fact]
    public async Task RaceRoomsJoinTheRoundAndAnsweringRaceKeepsTheRoundOk() {
        var timer = new Timer(); var raceCalls = 0;
        using var lobby = new LobbyPoll(timer, () => true, () => Array.Empty<Friend>(),
            () => throw new Exception(), () => throw new Exception(),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), false)),
            () => { raceCalls++; return Task.FromResult(new RaceOpenReply(new[] { new RaceOpenRoom("room1", "threshold", "Host", 4, 1, 3, false, null, false) }, true)); });
        await lobby.RefreshAsync();
        Assert.Equal(1, raceCalls);
        Assert.True(lobby.LastRoundOk);
        var row = Assert.Single(lobby.Snapshot.Open);
        Assert.Equal(LobbyGame.Race, row.Game); Assert.Equal("room1", row.Key);
        using var faulty = new LobbyPoll(new Timer(), () => true, () => Array.Empty<Friend>(),
            () => Task.FromResult(PbpLobbyReply.Empty), () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), false)),
            () => throw new Exception());
        await faulty.RefreshAsync();
        Assert.False(faulty.LastRoundOk); Assert.True(faulty.Snapshot.IsEmpty);
    }
    [Fact]
    public async Task RaceRidesTheSameRoundAndAloneKeepsTheRoundOk() {
        // WPF LobbyService.RunAsync (LobbyService.cs:110-118): one round, ok = chess || remote || race.
        var timer = new Timer(); var raceOk = true;
        using var lobby = new LobbyPoll(timer, () => true, () => Array.Empty<Friend>(),
            () => Task.FromResult(PbpLobbyReply.Empty), () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), false)),
            () => raceOk ? Task.FromResult(new RaceOpenReply(new[] { new RaceOpenRoom("abcdefghijkl", "keep", "Host", 8, 2, 3, false, null, false) }, true))
                : throw new Exception());
        await lobby.RefreshAsync();
        var row = Assert.Single(lobby.Snapshot.Open);
        Assert.Equal(LobbyGame.Race, row.Game); Assert.Equal("abcdefghijkl", row.Key);
        Assert.True(lobby.LastRoundOk); Assert.Equal(LobbyPollPlan.Base, timer.Interval);
        raceOk = false; await lobby.RefreshAsync();
        Assert.Empty(lobby.Snapshot.Open); Assert.False(lobby.LastRoundOk);
    }
    private sealed class DirectoryHandler : HttpMessageHandler {
        public bool Fail;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) {
            Assert.Equal("/v2/directory/list", request.RequestUri!.AbsolutePath);
            Assert.Equal("caller", Assert.Single(request.Headers.GetValues("X-Caller-Unified-Id")));
            Assert.Equal("test-token", Assert.Single(request.Headers.GetValues("X-Auth-Token")));
            return Task.FromResult(new HttpResponseMessage(Fail ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK) {
                Content = new StringContent("{\"entries\":[{\"unified_id\":\"subject\",\"claimed\":true,\"tags\":[\"tag\",\"\"]},{\"level\":\"invalid\"}]}")
            });
        }
    }
    [Fact]
    public async Task DirectoryUsesCallerHeadersDefaultsSkipsMalformedEntriesAndRetainsLastGoodOnError() {
        var handler = new DirectoryHandler(); using var http = new HttpClient(handler);
        var api = new RemoteLobbyApi(http, () => ("caller", "test-token"), () => "https://example.invalid");
        var good = await api.FetchAsync(); Assert.True(good.Ok);
        var seat = Assert.Single(good.Seats);
        Assert.Equal("subject", seat.UnifiedId); Assert.Equal("Anonymous", seat.Name);
        Assert.Equal(1, seat.Level); Assert.Equal("light", seat.Tier); Assert.True(seat.Claimed);
        Assert.Equal("tag", Assert.Single(seat.Tags));
        handler.Fail = true;
        var bad = await api.FetchAsync(); Assert.False(bad.Ok); Assert.Same(good.Seats, bad.Seats);
        var signedOut = new RemoteLobbyApi(http, () => null, () => "https://example.invalid");
        Assert.Empty((await signedOut.FetchAsync()).Seats);
    }
    [Fact]
    public void WatchBadgeUsesSlowPaceYieldsToFullWatchAndStopsOnLastLease() {
        var timer = new Timer(); var calls = 0; long now = 10_000;
        using var lobby = new LobbyPoll(timer, () => true, () => Array.Empty<Friend>(),
            () => { calls++; return Task.FromResult(new PbpLobbyReply(Array.Empty<PbpOpenSeat>(), Array.Empty<PbpPlayingGame>(), true)); },
            () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true))) { NowMs = () => now };
        var badge = lobby.WatchBadge();
        Assert.True(timer.Running); Assert.Equal(LobbyPollPlan.Badge, timer.Interval); Assert.Equal(1, calls);
        var full = lobby.Watch();
        Assert.Equal(LobbyPollPlan.Base, timer.Interval); Assert.Equal(2, calls);
        full.Dispose();
        Assert.True(timer.Running); Assert.Equal(LobbyPollPlan.Badge, timer.Interval);
        badge.Dispose();
        Assert.False(timer.Running);
        now += 1_000; // fresher than Badge pace: no round on re-acquiring badge lease
        using var fresh = lobby.WatchBadge();
        Assert.True(timer.Running); Assert.Equal(LobbyPollPlan.Badge, timer.Interval); Assert.Equal(2, calls);
    }
    [Fact]
    public void BadgePlanWaitsBadgePaceAndWantsRoundOnlyWhenStale() {
        // WPF LobbyPaceTests.cs:29-43 (origin/main).
        Assert.Equal(LobbyPollPlan.Badge, LobbyPollPlan.Next(LobbyPollPlan.Base, ok: true, badgeOnly: true));
        Assert.Equal(LobbyPollPlan.Badge, LobbyPollPlan.Next(LobbyPollPlan.Max, ok: false, badgeOnly: true));
        Assert.True(LobbyPollPlan.Badge >= TimeSpan.FromMinutes(1));
        long badgeMs = (long)LobbyPollPlan.Badge.TotalMilliseconds;
        Assert.True(LobbyPollPlan.BadgeWantsRoundNow(1_000, 0));
        Assert.False(LobbyPollPlan.BadgeWantsRoundNow(1_000 + badgeMs - 1, 1_000));
        Assert.True(LobbyPollPlan.BadgeWantsRoundNow(1_000 + badgeMs, 1_000));
    }
    [Fact]
    public async Task RaceTierRefusalIsHeldForTierLockHoldThenReasked() {
        // WPF LobbyPaceTests.cs:46-59, LobbyService.cs:235-252 (origin/main).
        long now = 1_000_000; var calls = 0;
        using var lobby = new LobbyPoll(new Timer(), () => true, () => Array.Empty<Friend>(),
            () => Task.FromResult(PbpLobbyReply.Empty), () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), false)),
            () => { calls++; return Task.FromResult(new RaceOpenReply(Array.Empty<RaceOpenRoom>(), true, "tier")); }) { NowMs = () => now };
        await lobby.RefreshAsync();
        Assert.Equal(1, calls); Assert.True(lobby.LastRoundOk);
        await lobby.RefreshAsync();
        Assert.Equal(1, calls); Assert.True(lobby.LastRoundOk);
        now += (long)LobbyPollPlan.TierLockHold.TotalMilliseconds - 1;
        await lobby.RefreshAsync();
        Assert.Equal(1, calls);
        now += 1;
        await lobby.RefreshAsync();
        Assert.Equal(2, calls);
    }
    [Fact]
    public async Task OpenRaceListIsAskedEveryRound() {
        // WPF LobbyPaceTests.cs:62-70 (origin/main).
        long now = 1_000_000; var calls = 0;
        using var lobby = new LobbyPoll(new Timer(), () => true, () => Array.Empty<Friend>(),
            () => Task.FromResult(PbpLobbyReply.Empty), () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)),
            () => { calls++; return Task.FromResult(new RaceOpenReply(Array.Empty<RaceOpenRoom>(), true)); }) { NowMs = () => now };
        await lobby.RefreshAsync();
        await lobby.RefreshAsync();
        Assert.Equal(2, calls);
    }
    [Fact]
    public async Task OpeningFullWatchClearsRaceTierLockHold() {
        // WPF LobbyPaceTests.cs:73-84, LobbyService.cs:102-104 (origin/main).
        long now = 1_000_000; var calls = 0;
        using var lobby = new LobbyPoll(new Timer(), () => true, () => Array.Empty<Friend>(),
            () => Task.FromResult(PbpLobbyReply.Empty), () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)),
            () => { calls++; return Task.FromResult(new RaceOpenReply(Array.Empty<RaceOpenRoom>(), true, "tier")); }) { NowMs = () => now };
        await lobby.RefreshAsync();
        Assert.Equal(1, calls);
        using (var first = lobby.Watch()) {
            await lobby.RefreshAsync();
            Assert.Equal(2, calls);
            // Second full watcher beside an active one does not re-clear the hold.
            using var second = lobby.Watch();
            await lobby.RefreshAsync();
            Assert.Equal(2, calls);
        }
        // Re-opening after all full watchers left clears the hold again.
        using var reopened = lobby.Watch();
        await lobby.RefreshAsync();
        Assert.Equal(3, calls);
    }
    [Fact]
    public async Task WatchBadgeStaysSlowAcrossFailuresAndReasksOnceStale() {
        // WPF LobbyPaceTests.cs:87-109, LobbyService.cs:114-149,205-215 (origin/main).
        var timer = new Timer(); var calls = 0; long now = 1_000_000; var ok = false;
        using var lobby = new LobbyPoll(timer, () => true, () => Array.Empty<Friend>(),
            () => { calls++; return Task.FromResult(ok ? new PbpLobbyReply(Array.Empty<PbpOpenSeat>(), Array.Empty<PbpPlayingGame>(), true) : PbpLobbyReply.Empty); },
            () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), ok))) { NowMs = () => now };
        var badge = lobby.WatchBadge();
        await lobby.RefreshAsync();
        Assert.True(lobby.IsWatched); Assert.True(lobby.BadgeOnly); Assert.Equal(LobbyPollPlan.Badge, lobby.CurrentInterval); Assert.False(lobby.LastRoundOk);
        ok = true;
        var page = lobby.Watch();
        await lobby.RefreshAsync();
        Assert.False(lobby.BadgeOnly); Assert.Equal(LobbyPollPlan.Base, lobby.CurrentInterval);
        // Taking a badge lease while a full watcher is active keeps full pace and triggers no extra round.
        int callsBeforeExtraBadge = calls;
        var extraBadge = lobby.WatchBadge();
        Assert.Equal(LobbyPollPlan.Base, lobby.CurrentInterval); Assert.Equal(callsBeforeExtraBadge, calls);
        extraBadge.Dispose();
        page.Dispose();
        Assert.True(lobby.BadgeOnly); Assert.Equal(LobbyPollPlan.Badge, lobby.CurrentInterval);
        badge.Dispose();
        Assert.False(timer.Running); Assert.False(lobby.IsWatched); Assert.False(lobby.BadgeOnly);
        int callsAfterStop = calls;
        now += (long)LobbyPollPlan.Badge.TotalMilliseconds - 1;
        using (lobby.WatchBadge()) Assert.Equal(callsAfterStop, calls);
        now += 1;
        using (lobby.WatchBadge()) Assert.Equal(callsAfterStop + 1, calls);
    }
    [Fact]
    public void TickWithNoLeaseStopsTimerWithoutRound() {
        // WPF LobbyService.OnTick (origin/main): an unwatched tick stops the timer and asks nobody.
        var timer = new Timer(); var calls = 0;
        using var lobby = new LobbyPoll(timer, () => true, () => Array.Empty<Friend>(),
            () => { calls++; return Task.FromResult(PbpLobbyReply.Empty); },
            () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)));
        timer.Start();
        timer.Fire();
        Assert.False(timer.Running); Assert.Equal(0, calls);
    }
}
