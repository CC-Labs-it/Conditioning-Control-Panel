using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.BillboardServices;
using ConditioningControlPanel.Avalonia.Controls.Billboard;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Billboard;
using ConditioningControlPanel.Services.Billboard.Providers;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.GoonGame;
using ConditioningControlPanel.Services.Lobby;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.UI;
using Newtonsoft.Json.Linq;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Tonight Board LIVE + FEATURED MATCH providers (parity lanes M8 + N12):
/// wire/poll/card rules, LIVE lobby cards + TierLockHold + join/login actions,
/// FEATURED MATCH cards + spectate/login actions, OfflineMode fail-closed suppression,
/// and zero timer/event/subscription leaks on TopLevel.Closed and DetachedFromVisualTree.
/// </summary>
public sealed class BillboardLiveAndFeaturedTests
{
    private const string SampleMatchId = "m_0123456789abcdef";

    private static void Click(Control c) => c.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void EnsureHeadlessApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>()
                .WithInterFont().With(ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                .ConfigureFonts(ConditioningControlPanel.Avalonia.Platform.AppFonts.Register).UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static string FeaturedBody(string matchJson, bool pinned = false) =>
        "{\"match\":" + matchJson + ",\"pinned\":" + (pinned ? "true" : "false") + ",\"rotate_ms\":20000,\"server_now_ms\":1760000012345}";

    private static string FeaturedMatchJson(string id = SampleMatchId, string white = "\"Ann\"", string black = "\"Bo\"", int moves = 12, int watchers = 3) =>
        "{\"id\":\"" + id + "\",\"white\":" + white + ",\"black\":" + black + ",\"moves\":" + moves +
        ",\"watchers\":" + watchers + ",\"started_ms\":1760000000000,\"initial_ms\":300000,\"increment_ms\":2000}";

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CCP.Core", "CCP.Core.csproj")))
            dir = dir.Parent;
        Assert.True(dir != null, "could not locate repo root");
        return dir!.FullName;
    }

    // ---- Pure wire, poll, card and localization checks ---------------------------------------

    [Fact]
    public void FeaturedWirePollAndCardRulesMatchWpf()
    {
        var (outcome, reply) = PbpFeaturedWire.Parse(200, FeaturedBody(FeaturedMatchJson()));
        Assert.Equal(PbpFeaturedOutcome.Ok, outcome);
        Assert.Equal(new PbpFeaturedMatch(SampleMatchId, "Ann", "Bo", 12, 3), reply.Match);
        Assert.False(reply.Pinned);

        var (_, pinnedReply) = PbpFeaturedWire.Parse(200, FeaturedBody(
            FeaturedMatchJson(white: "{\"display_name\":\" Ann \"}", black: "{\"name\":\"Bo\"}", watchers: 0), pinned: true));
        Assert.True(pinnedReply.Pinned);
        Assert.Equal("Ann", pinnedReply.Match!.White);
        Assert.Equal("Bo", pinnedReply.Match.Black);

        Assert.Equal(PbpFeaturedOutcome.Ok, PbpFeaturedWire.Parse(200, "{\"match\":null}").Outcome);
        Assert.Null(PbpFeaturedWire.Parse(200, "{\"match\":null}").Reply.Match);
        Assert.Equal(PbpFeaturedOutcome.Dark, PbpFeaturedWire.Parse(404, "{\"error\":\"not_deployed\"}").Outcome);
        Assert.Equal(PbpFeaturedOutcome.Error, PbpFeaturedWire.Parse(500, FeaturedBody(FeaturedMatchJson())).Outcome);
        Assert.Null(PbpFeaturedWire.Parse(200, FeaturedBody(FeaturedMatchJson(id: "u_bad"))).Reply.Match);

        var longName = new string('x', 80);
        var (_, clamped) = PbpFeaturedWire.Parse(200, FeaturedBody(FeaturedMatchJson(white: "\"" + longName + "\"", moves: -5, watchers: -2)));
        Assert.Equal(PbpFeaturedWire.MaxName, clamped.Match!.White.Length);
        Assert.Equal(0, clamped.Match.Moves);
        Assert.Equal(0, clamped.Match.Watchers);

        Assert.True(PbpFeaturedPoll.ShouldRun(boardVisible: true, minimized: false, offlineMode: false));
        Assert.False(PbpFeaturedPoll.ShouldRun(boardVisible: true, minimized: false, offlineMode: true));
        Assert.False(PbpFeaturedPoll.ShouldRun(boardVisible: true, minimized: true, offlineMode: false));
        Assert.False(PbpFeaturedPoll.ShouldRun(boardVisible: false, minimized: false, offlineMode: false));

        Assert.Equal(TimeSpan.FromSeconds(40), PbpFeaturedPoll.Next(PbpFeaturedPoll.Base, PbpFeaturedOutcome.Error));
        Assert.Equal(PbpFeaturedPoll.Dark, PbpFeaturedPoll.Next(PbpFeaturedPoll.Base, PbpFeaturedOutcome.Dark));
        Assert.Equal(PbpFeaturedPoll.Base, PbpFeaturedPoll.Next(PbpFeaturedPoll.Max, PbpFeaturedOutcome.Ok));
        Assert.Equal(reply, PbpFeaturedPoll.After(reply, PbpFeaturedOutcome.Error, PbpFeaturedReply.None, TimeSpan.FromSeconds(30)));
        Assert.Null(PbpFeaturedPoll.After(reply, PbpFeaturedOutcome.Error, PbpFeaturedReply.None, TimeSpan.FromMinutes(5)).Match);
        Assert.Null(PbpFeaturedPoll.After(reply, PbpFeaturedOutcome.Dark, PbpFeaturedReply.None, TimeSpan.Zero).Match);

        var enPath = Path.Combine(RepoRoot(), "CCP.Core", "Localization", "Languages", "en.json");
        var en = JObject.Parse(File.ReadAllText(enPath)).Properties().ToDictionary(p => p.Name, p => (string?)p.Value ?? "");
        string LocEn(string k) => en.TryGetValue(k, out var v) ? v : k;

        Assert.Null(FeaturedCards.Decide(null, LocEn));
        Assert.Null(FeaturedCards.Decide(PbpFeaturedReply.None, LocEn));

        var rotated = FeaturedCards.Decide(reply, LocEn)!;
        Assert.Equal(FeaturedCards.CardId, rotated.Id);
        Assert.Equal(BillboardCardKind.Live, rotated.Kind);
        Assert.Equal("live now", rotated.Eyebrow);
        Assert.Equal("Ann vs Bo", rotated.Title);
        Assert.Equal("12 moves, 3 watching", rotated.Line);
        Assert.Equal(BillboardActionKind.Callback, rotated.Action.Kind);
        Assert.Equal("watch:" + SampleMatchId, rotated.Action.Target);
        Assert.Equal("Watch", rotated.Action.Label);
        Assert.Equal(CardArt.Poster, rotated.ArtKey);
        Assert.True(File.Exists(Path.Combine(RepoRoot(), "Assets", (string)rotated.ArtData!)));

        var pinnedCard = FeaturedCards.Decide(pinnedReply, LocEn)!;
        Assert.Equal("featured match", pinnedCard.Eyebrow);
        Assert.Equal("12 moves", pinnedCard.Line);

        Assert.True(FeaturedCards.TryParseTarget("watch:" + SampleMatchId, out var parsed));
        Assert.Equal(SampleMatchId, parsed);
        Assert.False(FeaturedCards.TryParseTarget("watch:u_invalid", out _));
        Assert.False(FeaturedCards.TryParseTarget("join:chess:" + SampleMatchId, out _));
    }

    [Fact]
    public void AllLanguageFilesCarryLiveAndFeaturedKeys()
    {
        var langDir = Path.Combine(RepoRoot(), "CCP.Core", "Localization", "Languages");
        var files = Directory.GetFiles(langDir, "*.json");
        Assert.Equal(10, files.Length);
        var keys = new[]
        {
            "billboard_card_live_eyebrow", "billboard_card_live_friend_title", "billboard_card_live_friend_line",
            "billboard_card_live_one_title", "billboard_card_live_many_title", "billboard_card_live_line_one",
            "billboard_card_live_line_many", "billboard_card_live_playing_title", "billboard_card_live_playing_line",
            "billboard_card_live_join", "billboard_card_live_look", "billboard_card_live_lobby",
            "billboard_card_featured_pinned", "billboard_card_featured_rotating", "billboard_card_featured_line_watching",
            "lobby_row_versus", "lobby_moves", "lobby_btn_watch",
        };
        foreach (var file in files)
        {
            var dict = JObject.Parse(File.ReadAllText(file)).Properties().ToDictionary(p => p.Name, p => (string?)p.Value ?? "");
            foreach (var key in keys)
                Assert.True(dict.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val), Path.GetFileName(file) + " missing " + key);
        }
    }

    // ---- LIVE provider + LobbyPoll TierLockHold + OfflineMode + Actions ----------------------

    [Fact]
    public Task LiveProviderRendersCardsRespectsOfflineEmptyAndTierLockAndCleansUpOnClose() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureHeadlessApp();
        LocalizationManager.Instance.SetLanguage("en");
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        string? token = "tok";
        CoreSecrets.RetrieveProvider = k => k == CoreSecrets.AuthToken ? token : null;
        var s = CoreSettings.Current;
        (s.DashboardBrowserCollapsed, s.MotionLevel, s.PerformanceMode, s.OfflineMode, s.UnifiedId) = (true, MotionLevel.Off, false, false, "u_me");
        s.BillboardSnoozedUntil.Clear();
        BillboardCardHost.Time = new FrozenClock();
        BillboardCardHost.Schedule = (_, run) => run();

        var chessJoins = new List<string>();
        var goonJoins = new List<string>();
        int loginOpens = 0;
        MainShellWindow.BillboardJoinChess = chessJoins.Add;
        MainShellWindow.BillboardJoinGoon = null;
        MainShellWindow.BillboardOpenLogin = _ => loginOpens++;

        // Keep featured feed silent in this test so LIVE assertions are isolated.
        PbpFeaturedFeed.ResetForTests();
        var featuredTimer = new FakeTimer();
        PbpFeaturedFeed.CreateTimer = () => featuredTimer;
        PbpFeaturedFeed.Fetch = _ => Task.FromResult((200, (string?)"{\"match\":null}"));

        var lobbyTimer = new FakeTimer();
        long nowMs = 1_000_000;
        int raceCalls = 0;
        var friends = Array.Empty<Friend>();
        var chessReply = new PbpLobbyReply(new[] { new PbpOpenSeat("p_abc123", "Alice", 300000, 0, 0) }, Array.Empty<PbpPlayingGame>(), true);
        var goonReply = OpenTablesReply.Empty;
        using var lobby = new LobbyPoll(lobbyTimer, () => token != null && !CoreSettings.Current.OfflineMode, () => friends,
            () => Task.FromResult(chessReply),
            () => Task.FromResult(goonReply),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)),
            () => { raceCalls++; return Task.FromResult(new RaceOpenReply(Array.Empty<RaceOpenRoom>(), true, "tier")); })
        { NowMs = () => nowMs };

        var shell = new MainShellWindow { GetLobby = () => lobby };
        var lobbyGoonJoin = AvailableSubjectsTabView.JoinGoonTable;
        try
        {
            Assert.False(lobbyTimer.Running);
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(lobbyTimer.Running);
            Assert.Equal(LobbyPollPlan.Badge, lobbyTimer.Interval);
            Assert.Equal(1, raceCalls);
            Assert.True(lobby.LastRoundOk);

            // Second round inside TierLockHold reuses the cached race tier refusal.
            nowMs += 60_000;
            await lobby.RefreshAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, raceCalls);

            // Single open chess table renders LIVE card at slot 0; Join calls chess join or prompts login.
            var board = shell.BillboardHost!;
            Assert.Equal(0, board.Deck.Cards.ToList().FindIndex(c => c.Spec.Id == LiveCards.CardTables));
            Assert.Equal(Loc.Get("billboard_card_live_one_title"), board.Deck.Cards[0].Spec.Title);

            Click((Button)board.ChipButtons[0]);
            Click(board.Cta);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { "p_abc123" }, chessJoins);
            Assert.Equal(0, loginOpens);

            token = null;
            Click(board.Cta);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, loginOpens);
            Assert.Single(chessJoins);
            token = "tok";

            // Friend waiting takes priority 0 with live.friend card (replaces live.tables on next card change).
            friends = new[] { new Friend("u_alice", "Alice", null, 5, true, FriendPresence.None, false) };
            await lobby.RefreshAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.True(board.Deck.IsDirty);
            board.Advance();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(LiveCards.CardJoinFriend, board.Deck.Cards[0].Spec.Id);
            Assert.Contains("Alice", board.Deck.Cards[0].Spec.Title);
            friends = Array.Empty<Friend>();

            // Two open tables: CTA opens Lobby tab ("availablesubjects").
            goonReply = new OpenTablesReply(false, true, new[] { new OpenTable("ABCD", "Bob", 1, null, false, null, false, 0, false, 0) }, null);
            await lobby.RefreshAsync();
            Dispatcher.UIThread.RunJobs();
            board.Advance();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(string.Format(Loc.Get("billboard_card_live_many_title"), 2), board.Deck.Cards[0].Spec.Title);
            Click((Button)board.ChipButtons[1]); Click((Button)board.ChipButtons[0]); Click(board.Cta);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("availablesubjects", shell.CurrentTab);
            shell.ShowTab("settings");
            Dispatcher.UIThread.RunJobs();

            // Single Goon table without Goon host falls back to Lobby tab; with seam forwards join code.
            // #6469 (goon coded-join, 8 Dec) gave AvailableSubjectsTabView.JoinGoonTable a real default that
            // launches Goon straight into the table code, as WPF LiveProvider.cs:34 does, so "no Goon host"
            // now only exists when both seams are empty: clear the lobby's one here (restored in finally),
            // which also keeps this test from opening a real Goon window.
            AvailableSubjectsTabView.JoinGoonTable = null;
            chessReply = new PbpLobbyReply(Array.Empty<PbpOpenSeat>(), Array.Empty<PbpPlayingGame>(), true);
            await lobby.RefreshAsync();
            Dispatcher.UIThread.RunJobs();
            Click((Button)board.ChipButtons[1]); Click((Button)board.ChipButtons[0]); Click(board.Cta);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("availablesubjects", shell.CurrentTab);
            shell.ShowTab("settings");
            Dispatcher.UIThread.RunJobs();

            MainShellWindow.BillboardJoinGoon = goonJoins.Add;
            Click((Button)board.ChipButtons[0]); Click(board.Cta);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { "ABCD" }, goonJoins);

            // Friend playing with no open tables renders live.playing card.
            goonReply = OpenTablesReply.Empty;
            friends = new[] { new Friend("u_bob", "Bob", null, 3, true, new FriendPresence(PresenceActivity.Chess, null, DateTimeOffset.UtcNow), false) };
            await lobby.RefreshAsync();
            Dispatcher.UIThread.RunJobs();
            board.Advance();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(LiveCards.CardPlaying, board.Deck.Cards[0].Spec.Id);
            friends = Array.Empty<Friend>();

            // Empty lobby suppresses LIVE card.
            await lobby.RefreshAsync();
            Dispatcher.UIThread.RunJobs();
            board.Advance();
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(board.Deck.Cards, c => c.Spec.Kind == BillboardCardKind.Live);

            // Restore open table, show it on screen, then toggle OfflineMode ON: LIVE card is immediately swept and lease stops.
            chessReply = new PbpLobbyReply(new[] { new PbpOpenSeat("p_live99", "Cara", 300000, 0, 0) }, Array.Empty<PbpPlayingGame>(), true);
            await lobby.RefreshAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(board.Deck.Cards, c => c.Spec.Id == LiveCards.CardTables);
            Click((Button)board.ChipButtons[0]);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(LiveCards.CardTables, board.CurrentCard!.Spec.Id);

            s.OfflineMode = true;
            shell.SyncOfflineModeState();
            Dispatcher.UIThread.RunJobs();
            Assert.False(lobbyTimer.Running);
            Assert.DoesNotContain(board.Deck.Cards, c => c.Spec.Kind == BillboardCardKind.Live);

            // Toggle OfflineMode OFF: lease resumes and LIVE card returns.
            s.OfflineMode = false;
            shell.SyncOfflineModeState();
            Dispatcher.UIThread.RunJobs();
            Assert.True(lobbyTimer.Running);
            Assert.Contains(board.Deck.Cards, c => c.Spec.Id == LiveCards.CardTables);

            // Closing the shell drops all leases, stops timers, and removes every Changed subscriber.
            shell.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.False(lobbyTimer.Running);
            Assert.Null(typeof(LobbyPoll).GetField("Changed", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(lobby));
            Assert.False(PbpFeaturedFeed.IsActive);
            Assert.False(PbpFeaturedFeed.HasSubscribers);
            Assert.False(featuredTimer.Running);
            Assert.False(featuredTimer.HasTickSubscribers);

            // Null lobby keeps LIVE silent without throwing.
            var silentShell = new MainShellWindow { GetLobby = () => null };
            try
            {
                silentShell.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.DoesNotContain(silentShell.BillboardHost!.Deck.Cards, c => c.Spec.Id == LiveCards.CardTables);
            }
            finally { silentShell.Close(); }
        }
        finally
        {
            shell.Close();
            AvailableSubjectsTabView.JoinGoonTable = lobbyGoonJoin;
            PbpFeaturedFeed.ResetForTests();
        }
    });

    // ---- FEATURED MATCH provider + OfflineMode + Visibility + Detach/Close teardown ----------

    [Fact]
    public Task FeaturedProviderRendersWatchCardRespectsOfflineAndTearsDownOnDetachAndClose() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureHeadlessApp();
        LocalizationManager.Instance.SetLanguage("en");
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        string? token = "tok";
        CoreSecrets.RetrieveProvider = k => k == CoreSecrets.AuthToken ? token : null;
        var s = CoreSettings.Current;
        (s.DashboardBrowserCollapsed, s.MotionLevel, s.PerformanceMode, s.OfflineMode, s.UnifiedId) = (true, MotionLevel.Off, false, false, "u_me");
        s.BillboardSnoozedUntil.Clear();
        BillboardCardHost.Time = new FrozenClock();
        BillboardCardHost.Schedule = (_, run) => run();

        var spectated = new List<string>();
        int loginOpens = 0;
        MainShellWindow.BillboardSpectateChess = spectated.Add;
        MainShellWindow.BillboardOpenLogin = _ => loginOpens++;

        PbpFeaturedFeed.ResetForTests();
        var nowUtc = new DateTime(2026, 12, 8, 18, 0, 0, DateTimeKind.Utc);
        PbpFeaturedFeed.UtcNow = () => nowUtc;
        var featuredTimers = new List<FakeTimer>();
        PbpFeaturedFeed.CreateTimer = () => { var t = new FakeTimer(); featuredTimers.Add(t); return t; };

        int fetchCalls = 0;
        int fetchStatus = 200;
        string? fetchBody = FeaturedBody(FeaturedMatchJson(moves: 18, watchers: 4), pinned: true);
        PbpFeaturedFeed.Fetch = _ =>
        {
            fetchCalls++;
            return Task.FromResult<(int, string?)>((fetchStatus, fetchBody));
        };

        var shell = new MainShellWindow { GetLobby = () => null };
        try
        {
            shell.Show();
            await PbpFeaturedFeed.Pending;
            Dispatcher.UIThread.RunJobs();

            Assert.True(PbpFeaturedFeed.IsActive);
            Assert.Equal(1, fetchCalls);
            Assert.True(featuredTimers.Last().Running);

            var board = shell.BillboardHost!;
            var featuredIdx = board.Deck.Cards.ToList().FindIndex(c => c.Spec.Id == FeaturedCards.CardId);
            Assert.True(featuredIdx >= 0, "featured match card should enter the deck");
            var card = board.Deck.Cards[featuredIdx].Spec;
            Assert.Equal(Loc.Get("billboard_card_featured_pinned"), card.Eyebrow);
            Assert.Equal("Ann vs Bo", card.Title);
            Assert.Equal("18 moves, 4 watching", card.Line);

            // Watch button calls BillboardSpectateChess when signed in, login when signed out.
            Click((Button)board.ChipButtons[featuredIdx]);
            Click(board.Cta);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { SampleMatchId }, spectated);
            Assert.Equal(0, loginOpens);

            token = null;
            Click(board.Cta);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, loginOpens);
            Assert.Single(spectated);
            token = "tok";

            // Switching to another tab pauses the featured poll; returning resumes it without spamming.
            shell.ShowTab("presets");
            Dispatcher.UIThread.RunJobs();
            Assert.False(PbpFeaturedFeed.IsActive);
            Assert.All(featuredTimers, t => Assert.False(t.Running));

            shell.ShowTab("settings");
            Dispatcher.UIThread.RunJobs();
            Assert.True(PbpFeaturedFeed.IsActive);
            Assert.Equal(1, fetchCalls); // interval not elapsed yet: no redundant fetch on quick tab hop

            // Minimize pauses the poll; restore resumes.
            shell.WindowState = WindowState.Minimized;
            Dispatcher.UIThread.RunJobs();
            Assert.False(PbpFeaturedFeed.IsActive);
            shell.WindowState = WindowState.Normal;
            Dispatcher.UIThread.RunJobs();
            Assert.True(PbpFeaturedFeed.IsActive);

            // Dark 404 marks dirty and clears the card on next card change; backs off to Dark interval (10 min).
            nowUtc = nowUtc.AddSeconds(25);
            fetchStatus = 404;
            fetchBody = "{\"error\":\"not_deployed\"}";
            featuredTimers.Last().Fire();
            await PbpFeaturedFeed.Pending;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, fetchCalls);
            Assert.Equal(PbpFeaturedPoll.Dark, PbpFeaturedFeed.CurrentInterval);
            board.Advance();
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(board.Deck.Cards, c => c.Spec.Id == FeaturedCards.CardId);

            // Valid rotated match re-enters the deck.
            nowUtc = nowUtc.AddMinutes(11);
            fetchStatus = 200;
            fetchBody = FeaturedBody(FeaturedMatchJson(moves: 7, watchers: 0), pinned: false);
            featuredTimers.Last().Fire();
            await PbpFeaturedFeed.Pending;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(3, fetchCalls);
            var rotatedIdx = board.Deck.Cards.ToList().FindIndex(c => c.Spec.Id == FeaturedCards.CardId);
            Assert.True(rotatedIdx >= 0);
            var rotated = board.Deck.Cards[rotatedIdx].Spec;
            Assert.Equal(Loc.Get("billboard_card_featured_rotating"), rotated.Eyebrow);
            Assert.Equal("7 moves", rotated.Line);

            // Select the featured card so it is on screen, then toggle OfflineMode ON: immediately swept.
            Click((Button)board.ChipButtons[rotatedIdx]);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(FeaturedCards.CardId, board.CurrentCard!.Spec.Id);

            s.OfflineMode = true;
            shell.SyncOfflineModeState();
            Dispatcher.UIThread.RunJobs();
            Assert.False(PbpFeaturedFeed.IsActive);
            Assert.All(featuredTimers, t => Assert.False(t.Running));
            Assert.DoesNotContain(board.Deck.Cards, c => c.Spec.Id == FeaturedCards.CardId);

            // Even direct SetActive(true) while offline must fail closed with zero fetches.
            int callsBeforeOfflineActivate = fetchCalls;
            PbpFeaturedFeed.SetActive(true);
            await PbpFeaturedFeed.Pending;
            Assert.False(PbpFeaturedFeed.IsActive);
            Assert.Equal(callsBeforeOfflineActivate, fetchCalls);

            // Back online resumes and shows the featured match again.
            s.OfflineMode = false;
            shell.SyncOfflineModeState();
            await PbpFeaturedFeed.Pending;
            Dispatcher.UIThread.RunJobs();
            Assert.True(PbpFeaturedFeed.IsActive);
            Assert.Equal(callsBeforeOfflineActivate + 1, fetchCalls);
            Assert.Contains(board.Deck.Cards, c => c.Spec.Id == FeaturedCards.CardId);

            // DetachedFromVisualTree on BillboardCardHost stops the featured poll and clears watches.
            var slot = (Panel)board.Parent!;
            slot.Children.Remove(board);
            Dispatcher.UIThread.RunJobs();
            Assert.False(PbpFeaturedFeed.IsActive);
            Assert.All(featuredTimers, t => { Assert.False(t.Running); Assert.False(t.HasTickSubscribers); });
            Assert.Null(typeof(BillboardCardHost).GetField("_visibilityWatch", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(board));
            Assert.Null(typeof(BillboardCardHost).GetField("_topLevel", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(board));
            Assert.False(board.HoldRunning);

            // Re-attach then close window: TopLevel.Closed tears down everything cleanly with zero static leaks.
            slot.Children.Add(board);
            Dispatcher.UIThread.RunJobs();
            Assert.True(PbpFeaturedFeed.IsActive);

            shell.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.False(PbpFeaturedFeed.IsActive);
            Assert.False(PbpFeaturedFeed.HasSubscribers);
            Assert.All(featuredTimers, t => { Assert.False(t.Running); Assert.False(t.HasTickSubscribers); });
            Assert.Null(typeof(BillboardCardHost).GetField("_visibilityWatch", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(board));
            Assert.Null(typeof(BillboardCardHost).GetField("_topLevel", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(board));
        }
        finally
        {
            shell.Close();
            PbpFeaturedFeed.ResetForTests();
        }
    });

    [Fact]
    public Task OfflineStartupNeverFetchesLobbyOrFeaturedMatch() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureHeadlessApp();
        LocalizationManager.Instance.SetLanguage("en");
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        CoreSecrets.RetrieveProvider = k => k == CoreSecrets.AuthToken ? "tok" : null;
        var s = CoreSettings.Current;
        (s.DashboardBrowserCollapsed, s.MotionLevel, s.PerformanceMode, s.OfflineMode, s.UnifiedId) = (true, MotionLevel.Off, false, true, "u_me");
        s.BillboardSnoozedUntil.Clear();
        BillboardCardHost.Time = new FrozenClock();
        BillboardCardHost.Schedule = (_, run) => run();

        PbpFeaturedFeed.ResetForTests();
        var featuredTimer = new FakeTimer();
        PbpFeaturedFeed.CreateTimer = () => featuredTimer;
        int featuredFetches = 0;
        PbpFeaturedFeed.Fetch = _ => { featuredFetches++; return Task.FromResult((200, (string?)FeaturedBody(FeaturedMatchJson()))); };

        var lobbyTimer = new FakeTimer();
        int lobbyFetches = 0;
        using var lobby = new LobbyPoll(lobbyTimer, () => true, () => Array.Empty<Friend>(),
            () => { lobbyFetches++; return Task.FromResult(new PbpLobbyReply(new[] { new PbpOpenSeat("p_1", "A", 300000, 0, 0) }, Array.Empty<PbpPlayingGame>(), true)); },
            () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)));

        var shell = new MainShellWindow { GetLobby = () => lobby };
        try
        {
            shell.Show();
            await PbpFeaturedFeed.Pending;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(0, featuredFetches);
            Assert.Equal(0, lobbyFetches);
            Assert.False(featuredTimer.Running);
            Assert.False(lobbyTimer.Running);
            Assert.False(PbpFeaturedFeed.IsActive);
            Assert.DoesNotContain(shell.BillboardHost!.Deck.Cards, c => c.Spec.Kind == BillboardCardKind.Live);
        }
        finally
        {
            shell.Close();
            PbpFeaturedFeed.ResetForTests();
        }
    });

    // ---- Regression tests for review findings ------------------------------------------------

    [Fact]
    public Task FeaturedFeedDeactivateReactivateInflightDoesNotBackoffOrThrottle() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureHeadlessApp();
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        CoreSettings.Current.OfflineMode = false;

        PbpFeaturedFeed.ResetForTests();
        var nowUtc = new DateTime(2026, 12, 8, 18, 0, 0, DateTimeKind.Utc);
        PbpFeaturedFeed.UtcNow = () => nowUtc;
        var timers = new List<FakeTimer>();
        PbpFeaturedFeed.CreateTimer = () => { var t = new FakeTimer(); timers.Add(t); return t; };

        var tcsList = new List<TaskCompletionSource<(int, string?)>>();
        var tokens = new List<CancellationToken>();
        PbpFeaturedFeed.Fetch = ct =>
        {
            var tcs = new TaskCompletionSource<(int, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
            tcsList.Add(tcs);
            tokens.Add(ct);
            return tcs.Task;
        };

        try
        {
            // 1. Initial in-flight fetch cancelled by a quick tab hop must not consume _lastAskUtc (no 20 s blank board).
            PbpFeaturedFeed.SetActive(true);
            var firstRound = PbpFeaturedFeed.Pending;
            Assert.Single(tcsList);

            PbpFeaturedFeed.SetActive(false);
            Assert.True(tokens[0].IsCancellationRequested);

            // Immediately return to Home at the exact same timestamp: must fetch again right away.
            PbpFeaturedFeed.SetActive(true);
            var secondRound = PbpFeaturedFeed.Pending;
            Assert.Equal(2, tcsList.Count);

            // Complete the stale cancelled fetch AFTER the second fetch is already running.
            tcsList[0].TrySetCanceled(tokens[0]);
            await firstRound;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(PbpFeaturedPoll.Base, PbpFeaturedFeed.CurrentInterval);

            // Second fetch succeeds with match 1.
            tcsList[1].TrySetResult((200, FeaturedBody(FeaturedMatchJson(id: SampleMatchId, moves: 10, watchers: 2))));
            await secondRound;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(SampleMatchId, PbpFeaturedFeed.Current.Match?.Id);
            Assert.Equal(PbpFeaturedPoll.Base, PbpFeaturedFeed.CurrentInterval);

            // 2. Subsequent in-flight fetch cancelled by SetActive(false) -> SetActive(true) must preserve Current,
            // keep Base interval (even past KeepOnError), and not block immediate retry.
            nowUtc = nowUtc.AddSeconds(25);
            timers.Last().Fire();
            var thirdRound = PbpFeaturedFeed.Pending;
            Assert.Equal(3, tcsList.Count);

            PbpFeaturedFeed.SetActive(false);
            Assert.True(tokens[2].IsCancellationRequested);

            // Move past KeepOnError so an erroneously applied Error would wipe Current as well as double _interval.
            nowUtc = nowUtc.AddMinutes(5);
            PbpFeaturedFeed.SetActive(true);
            var fourthRound = PbpFeaturedFeed.Pending;
            Assert.Equal(4, tcsList.Count);

            tcsList[2].TrySetCanceled(tokens[2]);
            await thirdRound;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(PbpFeaturedPoll.Base, PbpFeaturedFeed.CurrentInterval);
            Assert.Equal(SampleMatchId, PbpFeaturedFeed.Current.Match?.Id);

            const string nextMatchId = "m_fedcba9876543210";
            tcsList[3].TrySetResult((200, FeaturedBody(FeaturedMatchJson(id: nextMatchId, moves: 22, watchers: 5))));
            await fourthRound;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(nextMatchId, PbpFeaturedFeed.Current.Match?.Id);
            Assert.Equal(PbpFeaturedPoll.Base, PbpFeaturedFeed.CurrentInterval);
        }
        finally
        {
            PbpFeaturedFeed.ResetForTests();
        }
    });

    [Fact]
    public Task LiveAndFeaturedRespectLockdownLeashAndMidFlightPanicPressGuard() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureHeadlessApp();
        LocalizationManager.Instance.SetLanguage("en");
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        string? token = "tok";
        CoreSecrets.RetrieveProvider = k => k == CoreSecrets.AuthToken ? token : null;
        var s = CoreSettings.Current;
        (s.DashboardBrowserCollapsed, s.MotionLevel, s.PerformanceMode, s.OfflineMode, s.UnifiedId) = (true, MotionLevel.Off, false, false, "u_me");
        s.BillboardSnoozedUntil.Clear();

        Action? pendingPress = null;
        BillboardCardHost.Time = new FrozenClock();
        BillboardCardHost.Schedule = (_, run) => pendingPress = run;

        var chessJoins = new List<string>();
        var goonJoins = new List<string>();
        var spectated = new List<string>();
        int loginOpens = 0;
        int leashGateCalls = 0;
        MainShellWindow.BillboardJoinChess = chessJoins.Add;
        MainShellWindow.BillboardJoinGoon = goonJoins.Add;
        MainShellWindow.BillboardSpectateChess = spectated.Add;
        MainShellWindow.BillboardOpenLogin = _ => loginOpens++;

        var oldLockdown = LockdownService.Current;
        var oldLeashDue = MainShellWindow.LeashGateDueProvider;
        var oldLeashPresent = MainShellWindow.PresentLeashGateProvider;
        bool leashDue = false;
        MainShellWindow.LeashGateDueProvider = () => leashDue;
        MainShellWindow.PresentLeashGateProvider = _ => leashGateCalls++;

        PbpFeaturedFeed.ResetForTests();
        var featuredTimer = new FakeTimer();
        PbpFeaturedFeed.CreateTimer = () => featuredTimer;
        PbpFeaturedFeed.Fetch = _ => Task.FromResult((200, (string?)FeaturedBody(FeaturedMatchJson())));

        var lobbyTimer = new FakeTimer();
        var chessReply = new PbpLobbyReply(new[] { new PbpOpenSeat("p_gate1", "Alice", 300000, 0, 0) }, Array.Empty<PbpPlayingGame>(), true);
        var goonReply = OpenTablesReply.Empty;
        using var lobby = new LobbyPoll(lobbyTimer, () => token != null && !CoreSettings.Current.OfflineMode, () => Array.Empty<Friend>(),
            () => Task.FromResult(chessReply),
            () => Task.FromResult(goonReply),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)));

        using var lockdown = new LockdownService();
        var shell = new MainShellWindow { GetLobby = () => lobby };
        try
        {
            shell.Show();
            await PbpFeaturedFeed.Pending;
            Dispatcher.UIThread.RunJobs();
            var board = shell.BillboardHost!;

            void ClickCard(string id)
            {
                int idx = board.Deck.Cards.ToList().FindIndex(c => c.Spec.Id == id);
                Assert.True(idx >= 0, "expected card " + id);
                pendingPress = null;
                Click((Button)board.ChipButtons[idx]);
                Click(board.Cta);
                Assert.NotNull(pendingPress);
                pendingPress!();
                Dispatcher.UIThread.RunJobs();
            }

            // Lockdown refuses LIVE Chess, FEATURED Watch, LIVE Goon, and even signed-out Login clicks.
            LockdownService.Current = lockdown;
            lockdown.Activate(TimeSpan.FromMinutes(30));
            ClickCard(LiveCards.CardTables);
            ClickCard(FeaturedCards.CardId);
            token = null;
            ClickCard(LiveCards.CardTables);
            ClickCard(FeaturedCards.CardId);
            token = "tok";
            chessReply = new PbpLobbyReply(Array.Empty<PbpOpenSeat>(), Array.Empty<PbpPlayingGame>(), true);
            goonReply = new OpenTablesReply(false, true, new[] { new OpenTable("G123", "Bob", 1, null, false, null, false, 0, false, 0) }, null);
            await lobby.RefreshAsync();
            Dispatcher.UIThread.RunJobs();
            board.Advance();
            Dispatcher.UIThread.RunJobs();
            ClickCard(LiveCards.CardTables);
            Assert.Empty(chessJoins);
            Assert.Empty(goonJoins);
            Assert.Empty(spectated);
            Assert.Equal(0, loginOpens);
            Assert.Equal(0, leashGateCalls);
            lockdown.Deactivate();
            LockdownService.Current = null;

            // LeashBlocksGames presents the leash gate and refuses Chess, Goon, and Featured Watch.
            leashDue = true;
            ClickCard(LiveCards.CardTables); // Goon
            ClickCard(FeaturedCards.CardId); // Featured Chess Watch
            chessReply = new PbpLobbyReply(new[] { new PbpOpenSeat("p_gate1", "Alice", 300000, 0, 0) }, Array.Empty<PbpPlayingGame>(), true);
            goonReply = OpenTablesReply.Empty;
            await lobby.RefreshAsync();
            Dispatcher.UIThread.RunJobs();
            board.Advance();
            Dispatcher.UIThread.RunJobs();
            ClickCard(LiveCards.CardTables); // Chess
            Assert.Empty(chessJoins);
            Assert.Empty(goonJoins);
            Assert.Empty(spectated);
            Assert.Equal(3, leashGateCalls);

            // Signed out still prompts login before the leash gate when Lockdown is off.
            token = null;
            ClickCard(LiveCards.CardTables);
            Assert.Equal(1, loginOpens);
            Assert.Equal(3, leashGateCalls);
            token = "tok";
            leashDue = false;

            // Mid-flight panic during the 120 ms Press delay aborts the action.
            int featIdx = board.Deck.Cards.ToList().FindIndex(c => c.Spec.Id == FeaturedCards.CardId);
            pendingPress = null;
            Click((Button)board.ChipButtons[featIdx]);
            Click(board.Cta);
            Assert.NotNull(pendingPress);
            PanicAftermath.ArmQuiet();
            pendingPress!();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(spectated);

            // A fresh click during the 5-min post-panic quiet window still works (PanicCount only, not TriggersSilenced).
            Assert.True(PanicAftermath.TriggersSilenced());
            ClickCard(FeaturedCards.CardId);
            Assert.Equal(new[] { SampleMatchId }, spectated);

            // Leaving the screen during the 120 ms Press delay also aborts the action.
            pendingPress = null;
            Click(board.Cta);
            Assert.NotNull(pendingPress);
            shell.ShowTab("presets");
            Dispatcher.UIThread.RunJobs();
            pendingPress!();
            Dispatcher.UIThread.RunJobs();
            Assert.Single(spectated);
        }
        finally
        {
            lockdown.Deactivate();
            LockdownService.Current = oldLockdown;
            MainShellWindow.LeashGateDueProvider = oldLeashDue;
            MainShellWindow.PresentLeashGateProvider = oldLeashPresent;
            PanicAftermath.EndQuiet();
            shell.Close();
            PbpFeaturedFeed.ResetForTests();
        }
    });

    [Fact]
    public Task ClosedWindowAndDetachedProvidersNeverRestartTimersOrResubscribe() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureHeadlessApp();
        LocalizationManager.Instance.SetLanguage("en");
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        CoreSecrets.RetrieveProvider = k => k == CoreSecrets.AuthToken ? "tok" : null;
        var s = CoreSettings.Current;
        (s.DashboardBrowserCollapsed, s.MotionLevel, s.PerformanceMode, s.OfflineMode, s.UnifiedId) = (true, MotionLevel.Full, false, false, "u_me");
        s.BillboardSnoozedUntil.Clear();
        BillboardCardHost.Time = new FrozenClock();
        BillboardCardHost.Schedule = (_, run) => run();

        PbpFeaturedFeed.ResetForTests();
        var featuredTimer = new FakeTimer();
        PbpFeaturedFeed.CreateTimer = () => featuredTimer;
        PbpFeaturedFeed.Fetch = _ => Task.FromResult((200, (string?)FeaturedBody(FeaturedMatchJson())));

        var lobbyTimer = new FakeTimer();
        using var lobby = new LobbyPoll(lobbyTimer, () => true, () => Array.Empty<Friend>(),
            () => Task.FromResult(new PbpLobbyReply(new[] { new PbpOpenSeat("p_closed1", "Alice", 300000, 0, 0) }, Array.Empty<PbpPlayingGame>(), true)),
            () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)));

        var shell = new MainShellWindow { GetLobby = () => lobby };
        try
        {
            shell.Show();
            await PbpFeaturedFeed.Pending;
            Dispatcher.UIThread.RunJobs();
            var board = shell.BillboardHost!;
            Assert.True(board.IsOnScreen);
            Assert.True(board.HoldRunning);
            Assert.True(PbpFeaturedFeed.HasSubscribers);

            // OfflineMode guard on PaintLobbyBadge keeps Social badge at 0 even if a non-empty snapshot arrives.
            s.OfflineMode = true;
            typeof(MainShellWindow).GetMethod("PaintLobbyBadge", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(shell, new object[] { lobby.Snapshot });
            Assert.Equal(0, NavBadges.Get(NavSections.Social));
            s.OfflineMode = false;

            var providers = (IBillboardProvider[])typeof(MainShellWindow)
                .GetField("_billboardProviders", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shell)!;

            shell.Close();
            Dispatcher.UIThread.RunJobs();

            Assert.False(board.IsOnScreen);
            Assert.False(board.HoldRunning);
            Assert.False(board.HoldMayRun);
            Assert.False(PbpFeaturedFeed.HasSubscribers);
            Assert.Null(typeof(LobbyPoll).GetField("Changed", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(lobby));

            // Stale MarkDirty / RefreshMotion after Window.Close() must never restart timers or re-subscribe.
            board.MarkDirty();
            board.RefreshMotion();
            Dispatcher.UIThread.RunJobs();
            Assert.False(board.HoldRunning);
            Assert.False(board.HoldMayRun);
            Assert.False(PbpFeaturedFeed.HasSubscribers);
            Assert.Null(typeof(LobbyPoll).GetField("Changed", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(lobby));

            // Calling Current() directly on detached FeaturedProvider / LiveCardsProvider never re-subscribes.
            var ctx = new BillboardContext(BillboardTier.Free, DateTime.UtcNow, DateTime.Now);
            foreach (var p in providers)
            {
                if (p.Id is "featured" or "live") Assert.Empty(p.Current(ctx));
            }
            Assert.False(PbpFeaturedFeed.HasSubscribers);
            Assert.Null(typeof(LobbyPoll).GetField("Changed", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(lobby));

            // Even a FeaturedProvider detached before Current() was ever called never subscribes afterwards.
            var neverRead = new FeaturedProvider(new WeakReference<MainShellWindow>(shell));
            neverRead.Detach();
            Assert.Empty(neverRead.Current(ctx));
            Assert.False(PbpFeaturedFeed.HasSubscribers);
        }
        finally
        {
            shell.Close();
            PbpFeaturedFeed.ResetForTests();
        }
    });

    private sealed class FakeTimer : IUiTimer
    {
        public TimeSpan Interval { get; set; }
        public event EventHandler? Tick;
        public bool Running;
        public bool HasTickSubscribers => Tick != null;
        public void Start() => Running = true;
        public void Stop() => Running = false;
        public void OnUiThread(Action action) => action();
        public void Fire() { if (Running) Tick?.Invoke(this, EventArgs.Empty); }
    }

    private sealed class FrozenClock : TimeProvider
    {
        public override long GetTimestamp() => 0;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }
}
