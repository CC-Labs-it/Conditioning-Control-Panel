using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ConditioningControlPanel.Models;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Read-only cloud (unit 6, part 2): the leaderboard and the profile card lookup, transcribed bodies (field names from
/// WPF LeaderboardService's DTOs, GET /v3/leaderboard and GET /user/lookup) through a fake handler. Same class as the
/// part-1 no-write tests: both touch CoreAccount / CoreSettings statics.
/// </summary>
public sealed partial class AccountSeedTests
{
    private const string Board = """
    { "entries": [
        { "unified_id": "u2", "display_name": "velvet_hush", "level": 32, "xp": 90000, "total_xp_earned": 400000,
          "highest_level_ever": 40, "achievements_count": 12, "is_online": true, "patreon_tier": 2 },
        { "unified_id": "u1", "display_name": "Bambi Prime", "level": 31, "xp": 120000, "total_xp_earned": 300000,
          "highest_level_ever": 31, "achievements_count": 20, "is_season0_og": true, "is_patreon": true },
        { "unified_id": "u7", "display_name": "me", "level": 20, "xp": 50000, "total_xp_earned": 500000,
          "highest_level_ever": 20, "achievements_count": 5 },
        { "unified_id": "u3", "display_name": "Nyx", "level": 29, "xp": 90000, "total_xp_earned": 100000,
          "highest_level_ever": 50, "achievements_count": 9, "discord_id": "33" } ],
      "total_users": 1234, "online_users": 2, "your_rank": 4, "your_total": 1234 }
    """;

    private const string Lookup = """
    { "display_name": "Nyx", "level": 29, "xp": 90000, "total_bubbles_popped": 1208, "total_flashes": 96,
      "total_video_minutes": 75.5, "total_lock_cards_completed": 31, "achievements_count": 2,
      "achievements": ["first_flash", "bubble_100"], "is_online": true, "is_whitelisted": true, "is_staff": true,
      "staff_role": "admin", "patreon_tier": 3, "avatar_url": "https://cdn.example/a.png", "is_season0_og": true }
    """;

    /// <summary>Records every request; answers the board, the lookup, and 500 for anything else.</summary>
    private sealed class BoardWire : HttpMessageHandler
    {
        public readonly List<string> Seen = new();
        /// <summary>When set, every answer waits for it (an in-flight fetch).</summary>
        public TaskCompletionSource? Gate;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Seen.Add($"{r.Method} {r.RequestUri!.PathAndQuery}");
            if (Gate != null) await Gate.Task;
            var (code, body) = r.RequestUri.AbsolutePath switch
            {
                "/v3/leaderboard" => (HttpStatusCode.OK, Board),
                "/user/lookup" => (HttpStatusCode.OK, Lookup),
                _ => (HttpStatusCode.InternalServerError, "{}"),
            };
            return new HttpResponseMessage(code) { Content = new StringContent(body) };
        }
    }

    [Fact]
    public async Task LeaderboardAndProfileCard_ReadTranscribedResponses_WithGetsOnly()
    {
        var wire = new BoardWire();
        var client = new LeaderboardClient(wire);

        var (page, error) = await client.FetchAsync<LeaderboardEntryData>("monthly", "u7", new DateTime(2026, 9, 15, 0, 0, 0, DateTimeKind.Utc));
        Assert.Null(error);
        Assert.Equal("GET /v3/leaderboard?season=2026-09&limit=200&unified_id=u7", wire.Seen[0]);
        Assert.Equal((1234, 2, 4, 1234), (page!.TotalUsers, page.OnlineUsers, page.YourRank, page.YourTotal));

        // Monthly: XP, ties by level (MainWindow.Leaderboard.cs RankLeaderboardEntries).
        var monthly = LeaderboardClient.Rank(page.Entries!, allTime: false);
        Assert.Equal(new[] { "u1", "u2", "u3", "u7" }, monthly.Select(e => e.UnifiedId));
        Assert.Equal(new[] { 1, 2, 3, 4 }, monthly.Select(e => e.Rank));
        // The column formats with the machine culture, as WPF MainWindow.Leaderboard.cs:1430 does ("120,0k" on an Italian PC).
        Assert.Equal(($"{120.0:F1}k", 31, 1, "I"), (monthly[0].XpColumnDisplay, monthly[0].LevelColumnValue, monthly[0].EffectivePatreonTier, monthly[0].PatreonTierRoman));
        // All-time: total XP earned, peak level in the Level column.
        var allTime = LeaderboardClient.Rank(page.Entries!, allTime: true);
        Assert.Equal(new[] { "u7", "u2", "u1", "u3" }, allTime.Select(e => e.UnifiedId));
        Assert.Equal(($"{500.0:F1}k", 20), (allTime[0].XpColumnDisplay, allTime[0].LevelColumnValue));

        await client.FetchAsync<LeaderboardEntryData>("all-time", null, DateTime.UtcNow);
        Assert.Equal("GET /v3/leaderboard?season=all-time&limit=200", wire.Seen[1]);

        // The profile card's read.
        var card = await client.LookupUserAsync("Nyx");
        Assert.Equal("GET /user/lookup?display_name=Nyx", wire.Seen[2]);
        Assert.Equal(("Nyx", 29, 90000, 1208, 96, 75.5, 31), (card!.DisplayName, card.Level, card.Xp, card.BubblesPopped, card.GifsSpawned, card.VideoMinutes, card.LockCardsCompleted));
        Assert.Equal(new[] { "first_flash", "bubble_100" }, card.Achievements);
        Assert.True(card.IsOnline && card.IsWhitelisted && card.IsStaff && card.IsSeason0Og);
        Assert.Equal(("admin", 3, "https://cdn.example/a.png"), (card.StaffRole, card.PatreonTier, card.AvatarUrl));

        // Failures: a non-2xx board is an error string, a failed lookup is null.
        var bad = new LeaderboardClient(new FailWire());
        Assert.Equal("Server returned InternalServerError", (await bad.FetchAsync<LeaderboardEntryData>("monthly", null, DateTime.UtcNow)).error);
        Assert.Null(await bad.LookupUserAsync("x"));

        // Unit 6 is READ-ONLY: the board and the card are GETs, nothing else.
        Assert.All(wire.Seen, r => Assert.True(r.StartsWith("GET "), $"write endpoint called: {r}"));
    }

    private sealed class FailWire : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{}") });
    }

    [Fact]
    public async Task LeaderboardTierBandsAreInertContainers()
    {
        var oldClient = LeaderboardTabView.NewClient;
        var oldOffline = CoreSettings.Current.OfflineMode;
        try
        {
            LeaderboardTabView.NewClient = () => new LeaderboardClient(new BoardWire());
            CoreSettings.Current.OfflineMode = false;
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (Application.Current is null)
                    global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
                var tab = new LeaderboardTabView();
                var host = new Window { Width = 1200, Height = 900, Content = tab };
                try
                {
                    host.Show();
                    await tab.SetLeaderboardMode(false);
                    Dispatcher.UIThread.RunJobs();
                    host.UpdateLayout();
                    var list = tab.FindControl<ListBox>("LstLeaderboard")!;
                    var containers = list.GetVisualDescendants().OfType<ListBoxItem>().ToArray();
                    var bands = containers.Where(c => c.DataContext is LeaderboardTierBand).ToArray();
                    var rows = containers.Where(c => c.DataContext is LeaderboardRow).ToArray();
                    Assert.NotEmpty(bands);
                    Assert.NotEmpty(rows);
                    Assert.All(bands, c => { Assert.False(c.Focusable); Assert.False(c.IsHitTestVisible); });
                    Assert.All(rows, c => { Assert.True(c.Focusable); Assert.True(c.IsHitTestVisible); });
                    var row = rows[0];
                    list.SelectedItem = row.DataContext;
                    row.Focus();
                    host.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, "");
                    Dispatcher.UIThread.RunJobs();
                    Assert.IsType<LeaderboardRow>(list.SelectedItem);
                    var band = bands[0];
                    var point = band.TranslatePoint(new Point(band.Bounds.Width / 2, band.Bounds.Height / 2), host)!.Value;
                    host.MouseDown(point, MouseButton.Left);
                    host.MouseUp(point, MouseButton.Left);
                    Dispatcher.UIThread.RunJobs();
                    Assert.IsType<LeaderboardRow>(list.SelectedItem);
                }
                finally { host.Close(); }
            });
        }
        finally
        {
            LeaderboardTabView.NewClient = oldClient;
            CoreSettings.Current.OfflineMode = oldOffline;
        }
    }

    /// <summary>WPF LeaderboardTabView.xaml:811-812: the search placeholder is TextDimBrush at full strength,
    /// not Fluent's half-opacity grey (NOT READ pass, lane y41).</summary>
    [Fact]
    public async Task LeaderboardSearchPlaceholderIsWpfsDimText()
    {
        var oldOffline = CoreSettings.Current.OfflineMode;
        try
        {
            CoreSettings.Current.OfflineMode = true;
            await AvaloniaTestDispatcher.RunAsync(() =>
            {
                if (Application.Current is null)
                    global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
                var tab = new LeaderboardTabView();
                var host = new Window { Width = 1200, Height = 900, Content = tab };
                try
                {
                    host.Show();
                    Dispatcher.UIThread.RunJobs();
                    host.UpdateLayout();
                    var search = tab.FindControl<TextBox>("TxtLeaderboardSearch")!;
                    var placeholder = search.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "PART_Placeholder");
                    Assert.True(tab.TryFindResource("TextDimBrush", tab.ActualThemeVariant, out var dim));
                    Assert.Equal(((ISolidColorBrush)dim!).Color, ((ISolidColorBrush)placeholder.Foreground!).Color);
                    Assert.Equal(1d, placeholder.Opacity);
                    if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
                    {
                        System.IO.Directory.CreateDirectory(evidence);
                        using var frame = host.CaptureRenderedFrame();
                        frame?.Save(System.IO.Path.Combine(evidence, "Leaderboard-search-placeholder.png"));
                    }
                }
                finally { host.Close(); }
                return Task.CompletedTask;
            });
        }
        finally { CoreSettings.Current.OfflineMode = oldOffline; }
    }

    [Fact]
    public async Task LeaderboardThemeRepaintsThePopulatedBoardWithoutModFetch()
    {
        var wire = new BoardWire();
        var oldClient = LeaderboardTabView.NewClient;
        var oldAccent = CoreMods.AccentColorHexProvider;
        var oldOffline = CoreSettings.Current.OfflineMode;
        var oldId = CoreAccount.UnifiedUserId;
        try
        {
            CoreAccount.UnifiedUserId = "u7";
            LeaderboardTabView.NewClient = () => new LeaderboardClient(wire);
            CoreSettings.Current.OfflineMode = false;
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (Application.Current is null)
                    global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
                var accent = "#123456";
                CoreMods.AccentColorHexProvider = () => accent;
                var tab = new LeaderboardTabView();
                var host = new Window { Width = 1200, Height = 900, Content = tab };
                try
                {
                    host.Show();
                    await tab.SetLeaderboardMode(false);
                    Dispatcher.UIThread.RunJobs();
                    Assert.NotEmpty((IEnumerable<object>)tab.FindControl<ListBox>("LstLeaderboard")!.ItemsSource!);
                    var list = tab.FindControl<ListBox>("LstLeaderboard")!;
                    host.UpdateLayout();
                    var row = list.GetVisualDescendants().OfType<Border>()
                        .First(b => b.Classes.Contains("lbrow") && b.DataContext is LeaderboardRow { IsCurrentUser: true });
                    Color Actual(IBrush? brush) => ((ISolidColorBrush)brush!).Color;
                    Assert.Equal(Color.Parse("#20123456"), Actual(row.Background));
                    Assert.Equal(Color.Parse("#FF123456"), Actual(row.BorderBrush));
                    host.MouseMove(row.TranslatePoint(new Point(30, 10), host)!.Value);
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(Color.Parse("#22123456"), Actual(row.Background));
                    list.SelectedItem = row.DataContext;
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(Color.Parse("#3C123456"), Actual(row.Background));
                    var seen = wire.Seen.Count;
                    Color Brush(string key) => ((ISolidColorBrush)tab.Resources[key]!).Color;
                    Assert.Equal(Color.Parse("#20123456"), Brush("LeaderboardTint20Brush"));
                    Assert.Equal(Color.Parse("#22123456"), Brush("LeaderboardHoverBrush"));
                    Assert.Equal(Color.Parse("#3C123456"), Brush("LeaderboardSelectedBrush"));
                    Assert.Equal(Brush("LeaderboardTint20Brush"), ((ISolidColorBrush)tab.FindControl<Border>("YouBar")!.Background!).Color);
                    accent = "#ABCDEF";
                    CoreMods.RaiseModChanged(null, new ModPackage(new ModManifest(), null, false));
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(seen, wire.Seen.Count);
                    var monthly = tab.FindControl<Button>("BtnLeaderboardMonthly")!;
                    var allTime = tab.FindControl<Button>("BtnLeaderboardAllTime")!;
                    Assert.Equal(Color.Parse("#FFABCDEF"), Actual(monthly.Background));
                    Assert.Equal(Colors.White, Actual(monthly.Foreground));
                    Assert.Equal(Color.Parse("#FFABCDEF"), Actual(allTime.Foreground));
                    Assert.Equal(Color.Parse("#FFABCDEF"), Actual(allTime.BorderBrush));
                    var monthlyBorder = monthly.GetVisualDescendants().OfType<Border>().First(b => b.Name == "MonthlyBorder");
                    var allTimeBorder = allTime.GetVisualDescendants().OfType<Border>().First(b => b.Name == "AllTimeBorder");
                    Assert.Equal(Color.Parse("#FFABCDEF"), Actual(monthlyBorder.BorderBrush));
                    Assert.Equal(Color.Parse("#FFABCDEF"), Actual(allTimeBorder.BorderBrush));
                    Assert.Equal(Color.Parse("#20ABCDEF"), Brush("LeaderboardTint20Brush"));
                    Assert.Equal(Color.Parse("#3CABCDEF"), Actual(row.Background));
                    Assert.Equal(Brush("LeaderboardTint20Brush"), ((ISolidColorBrush)tab.FindControl<Border>("YouBar")!.Background!).Color);
                    await tab.SetLeaderboardMode(true);
                    Assert.Equal(Color.Parse("#20FFD700"), Brush("LeaderboardTint20Brush"));
                    Assert.Equal(Color.Parse("#40FFD700"), ((ISolidColorBrush)tab.FindControl<Border>("YouBar")!.BorderBrush!).Color);
                    seen = wire.Seen.Count;
                    accent = "#654321";
                    CoreMods.RaiseModChanged(null, new ModPackage(new ModManifest(), null, false));
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(seen, wire.Seen.Count);
                    Assert.Equal(Color.Parse("#FF654321"), Actual(monthly.Foreground));
                    Assert.Equal(Color.Parse("#FFFFD700"), Actual(allTime.Background));
                    Assert.Equal(Color.Parse("#FFFFD700"), Actual(allTime.BorderBrush));
                    Assert.Equal(Color.Parse("#FF654321"), Actual(monthlyBorder.BorderBrush));
                    Assert.Equal(Color.Parse("#FFFFD700"), Actual(allTimeBorder.BorderBrush));
                }
                finally { host.Close(); }
            });
        }
        finally
        {
            LeaderboardTabView.NewClient = oldClient;
            CoreMods.AccentColorHexProvider = oldAccent;
            CoreAccount.UnifiedUserId = oldId;
            CoreSettings.Current.OfflineMode = oldOffline;
        }
    }

    [Fact]
    public async Task LeaderboardTab_RendersTheFetchedBoard_SelfRow_AndOfflineHonestly()
    {
        var s = CoreSettings.Current;
        var (oldOffline, oldClient, oldId) = (s.OfflineMode, LeaderboardTabView.NewClient, CoreAccount.UnifiedUserId);
        var wire = new BoardWire();
        try
        {
            LeaderboardTabView.NewClient = () => new LeaderboardClient(wire);
            CoreAccount.UnifiedUserId = "u7";
            s.OfflineMode = false;
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (global::Avalonia.Application.Current is null)
                    global::Avalonia.AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                        .WithInterFont().With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                        .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register).UseSkia().UseHeadless(new global::Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                LocalizationManager.Instance.SetLanguage("en");

                var tab = new LeaderboardTabView();
                T F<T>(string n) where T : Control => tab.FindControl<T>(n)!;
                Assert.Empty(wire.Seen);                                    // nothing before the tab is shown
                await tab.SetLeaderboardMode(false);                        // the monthly board (a fresh tab opens on All-Time)

                Assert.Equal(Loc.GetF("lb_online_and_total", 2, 1234), F<TextBlock>("TxtLeaderboardStatus").Text);
                Assert.Equal(new[] { "u2", "u1", "u3" }, ((IEnumerable<LeaderboardRow>)F<ItemsControl>("PodiumHost").ItemsSource!).Select(r => r.UnifiedId));
                var me = Assert.Single(((IEnumerable<object>)F<ListBox>("LstLeaderboard").ItemsSource!).OfType<LeaderboardRow>());
                Assert.True(me.IsCurrentUser);
                Assert.Equal(Loc.GetF("label_your_rank_0_of_1", 4, 1234), F<TextBlock>("TxtYourRank").Text);
                Assert.Equal("4", F<TextBlock>("TxtYouRankNumber").Text);
                Assert.Equal(Loc.GetF("lb_gap_to_next", 40000.ToString("N0"), "Nyx", 3), F<TextBlock>("TxtYouGap").Text);

                // Offline: no request, the board stays empty and the status says it failed (WPF RefreshAsync).
                s.OfflineMode = true;
                var seen = wire.Seen.Count;
                var offline = new LeaderboardTabView();
                await offline.RefreshLeaderboardAsync();
                Assert.Equal(seen, wire.Seen.Count);
                Assert.Equal(Loc.Get("label_failed_to_load"), offline.FindControl<TextBlock>("TxtLeaderboardStatus")!.Text);
                Assert.Empty((IEnumerable<object>)offline.FindControl<ListBox>("LstLeaderboard")!.ItemsSource!);
            });
            Assert.All(wire.Seen, r => Assert.True(r.StartsWith("GET "), $"write endpoint called: {r}"));
        }
        finally
        {
            (s.OfflineMode, LeaderboardTabView.NewClient, CoreAccount.UnifiedUserId) = (oldOffline, oldClient, oldId);
        }
    }

    /// <summary>Answers every board request with whatever the test hands it: a status, a body or a thrown fault.</summary>
    private sealed class FailingBoardWire : HttpMessageHandler
    {
        public Func<HttpResponseMessage> Answer = () => new HttpResponseMessage(HttpStatusCode.OK);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(Answer());
    }

    /// <summary>WPF MainWindow.Leaderboard.cs:1021 shows LeaderboardService.LastRefreshError (LeaderboardService.cs:96-134):
    /// the server's status, "Request timed out", the exception's own message, or "Invalid response from server". This head
    /// said "Error loading leaderboard" for a fault and "Failed to load" for an empty body.</summary>
    [Fact]
    public async Task LeaderboardRefresh_FailedFetch_SaysWhatWpfSays()
    {
        var s = CoreSettings.Current;
        var (oldOffline, oldClient, oldSync) = (s.OfflineMode, LeaderboardTabView.NewClient, LeaderboardTabView.SyncBeforeRefresh);
        var wire = new FailingBoardWire();
        try
        {
            LeaderboardTabView.NewClient = () => new LeaderboardClient(wire);
            LeaderboardTabView.SyncBeforeRefresh = () => Task.CompletedTask;
            s.OfflineMode = false;
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (global::Avalonia.Application.Current is null)
                    global::Avalonia.AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                        .UseSkia().UseHeadless(new global::Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                LocalizationManager.Instance.SetLanguage("en");
                var tab = new LeaderboardTabView();
                var status = tab.FindControl<TextBlock>("TxtLeaderboardStatus")!;

                wire.Answer = () => new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{}") };
                await tab.RefreshLeaderboardAsync();
                Assert.Equal("Server returned InternalServerError", status.Text);

                wire.Answer = () => throw new TaskCanceledException();
                await tab.RefreshLeaderboardAsync();
                Assert.Equal("Request timed out", status.Text);

                wire.Answer = () => throw new HttpRequestException("No such host is known.");
                await tab.RefreshLeaderboardAsync();
                Assert.Equal("No such host is known.", status.Text);
                if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
                {
                    System.IO.Directory.CreateDirectory(evidence);
                    var host = new Window { Width = 900, Height = 640, Content = tab };
                    host.Show();
                    Dispatcher.UIThread.RunJobs();
                    using (var frame = host.CaptureRenderedFrame())
                        frame?.Save(System.IO.Path.Combine(evidence, "Leaderboard-failed-fetch-status.png"));
                    host.Content = null;
                    host.Close();
                }

                wire.Answer = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
                await tab.RefreshLeaderboardAsync();
                Assert.Equal("Invalid response from server", status.Text);
                Assert.True(tab.FindControl<Button>("BtnRefreshLeaderboard")!.IsEnabled);
            });
        }
        finally
        {
            (s.OfflineMode, LeaderboardTabView.NewClient, LeaderboardTabView.SyncBeforeRefresh) = (oldOffline, oldClient, oldSync);
        }
    }

    /// <summary>WPF MainWindow.Leaderboard.cs:1017: a good refresh tells the companion your server rank and the
    /// board's total (rank 0 when unranked); offline, a failed fetch and a slice dropped by a mode switch tell it nothing.</summary>
    [Fact]
    public async Task LeaderboardRefresh_TellsTheCompanionYourStandingOncePerLoadedBoard()
    {
        var s = CoreSettings.Current;
        var (oldOffline, oldClient, oldId, oldSeam) = (s.OfflineMode, LeaderboardTabView.NewClient, CoreAccount.UnifiedUserId, CoreBark.LeaderboardViewed);
        var seen = new List<(int Rank, int Total)>();
        try
        {
            CoreBark.LeaderboardViewed = (rank, total) => seen.Add((rank, total));
            CoreAccount.UnifiedUserId = "u7";
            s.OfflineMode = false;
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (global::Avalonia.Application.Current is null)
                    global::Avalonia.AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                        .WithInterFont().With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                        .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register).UseSkia().UseHeadless(new global::Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();

                // A loaded board: once, with the server rank and total_users.
                LeaderboardTabView.NewClient = () => new LeaderboardClient(new BoardWire());
                await new LeaderboardTabView().SetLeaderboardMode(false);
                Assert.Equal(new[] { (4, 1234) }, seen);

                // A failed fetch and offline mode: the board never loaded, so nothing is said.
                LeaderboardTabView.NewClient = () => new LeaderboardClient(new FailWire());
                await new LeaderboardTabView().RefreshLeaderboardAsync();
                s.OfflineMode = true;
                await new LeaderboardTabView().RefreshLeaderboardAsync();
                Assert.Single(seen);
                s.OfflineMode = false;

                // A switch mid-fetch drops the old slice and refetches: one notice, for the board that showed.
                var gated = new BoardWire { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
                LeaderboardTabView.NewClient = () => new LeaderboardClient(gated);
                var tab = new LeaderboardTabView();
                var first = tab.RefreshLeaderboardAsync();
                _ = tab.SetLeaderboardMode(false);
                gated.Gate.SetResult();
                await first;
                Assert.Equal(2, gated.Seen.Count);
                Assert.Equal(new[] { (4, 1234), (4, 1234) }, seen);
            });
        }
        finally
        {
            (s.OfflineMode, LeaderboardTabView.NewClient, CoreAccount.UnifiedUserId, CoreBark.LeaderboardViewed) = (oldOffline, oldClient, oldId, oldSeam);
        }
    }

    /// <summary>WPF MainWindow.UiUpdates.cs:570-607: the Hive Mind / Popular Girl header pills read the
    /// leaderboard's last page (online users, server-rank percentile); before a page they say Loading.</summary>
    [Fact]
    public async Task HeaderStatPills_ReadTheLastLeaderboardPage()
    {
        var s = CoreSettings.Current;
        var (oldOffline, oldClient, oldId) = (s.OfflineMode, LeaderboardTabView.NewClient, CoreAccount.UnifiedUserId);
        var oldSkills = s.UnlockedSkills.ToList();
        var (oldMinutes, oldShields) = (s.TotalConditioningMinutes, s.StreakShieldsRemaining);
        var wire = new BoardWire();
        try
        {
            LeaderboardTabView.NewClient = () => new LeaderboardClient(wire);
            CoreAccount.UnifiedUserId = "u7";
            s.OfflineMode = false;
            s.UnlockedSkills.Clear();
            s.UnlockedSkills.AddRange(new[] { "hive_mind", "popular_girl" });
            global::ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow.NoteLeaderboardPage(new ConditioningControlPanel.Services.LeaderboardPage<ConditioningControlPanel.Services.LeaderboardEntryData>());
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (global::Avalonia.Application.Current is null)
                    global::Avalonia.AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                        .WithInterFont().With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                        .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register).UseSkia().UseHeadless(new global::Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                LocalizationManager.Instance.SetLanguage("en");
                var shell = new global::ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow();
                try
                {
                    shell.Show();
                    global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    var online = shell.Named<TextBlock>("TxtPillOnlineUsers")!;
                    var pct = shell.Named<TextBlock>("TxtPillRankPercentile")!;
                    Assert.True(shell.Named<Border>("PillOnlineUsers")!.IsVisible);
                    Assert.Equal(Loc.Get("label_loading_2"), pct.Text);      // no page yet

                    await shell.Named<LeaderboardTabView>("LeaderboardTab")!.SetLeaderboardMode(false);
                    Assert.Equal("2", online.Text);
                    Assert.Equal("Top 1%", pct.Text);                          // ceil(4 / 1234 * 100) = 1

                    // Each pill shows only with its skill (WPF UiUpdates.cs:538-627).
                    Assert.False(shell.Named<Border>("PillConditioningTime")!.IsVisible);
                    Assert.False(shell.Named<Border>("StreakFirePill")!.IsVisible);
                    s.UnlockedSkills.Remove("hive_mind");
                    s.UnlockedSkills.AddRange(new[] { "pink_hours", "good_girl_streak" });
                    s.TotalConditioningMinutes = 61.5;
                    s.StreakShieldsRemaining = 1;
                    shell.UpdateStatPills();
                    Assert.False(shell.Named<Border>("PillOnlineUsers")!.IsVisible);
                    Assert.True(shell.Named<Border>("PillConditioningTime")!.IsVisible);
                    Assert.Equal("1h 1m 30s", shell.Named<TextBlock>("TxtPillConditioningTime")!.Text);
                    Assert.True(shell.Named<Border>("StreakFirePill")!.IsVisible);
                    Assert.True(shell.Named<Control>("TxtStreakShieldIcon")!.IsVisible);
                    s.StreakShieldsRemaining = 0;
                    shell.UpdateStatPills();
                    Assert.False(shell.Named<Control>("TxtStreakShieldIcon")!.IsVisible);
                }
                finally { shell.Close(); }
            });
        }
        finally
        {
            (s.OfflineMode, LeaderboardTabView.NewClient, CoreAccount.UnifiedUserId) = (oldOffline, oldClient, oldId);
            s.UnlockedSkills.Clear();
            s.UnlockedSkills.AddRange(oldSkills);
            global::ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow.NoteLeaderboardPage(new ConditioningControlPanel.Services.LeaderboardPage<ConditioningControlPanel.Services.LeaderboardEntryData>());
            (s.TotalConditioningMinutes, s.StreakShieldsRemaining) = (oldMinutes, oldShields);
        }
    }

    // WPF MainWindow.Leaderboard.cs:785-797 + 809-846: a board switch repaints the pill, theme, header and Level/Peak
    // label at once; the roster is rebuilt only when the fetch succeeds (:997-1005), so a failed fetch leaves the last
    // board's rows (their columns and order) up.
    [Fact]
    public async Task LeaderboardTab_AFailedSwitchLeavesTheLastBoardsRowsUntouched()
    {
        var (oldClient, oldId) = (LeaderboardTabView.NewClient, CoreAccount.UnifiedUserId);
        var oldOffline = CoreSettings.Current.OfflineMode;
        try
        {
            LeaderboardTabView.NewClient = () => new LeaderboardClient(new BoardWire());
            (CoreAccount.UnifiedUserId, CoreSettings.Current.OfflineMode) = ("u7", false);
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (global::Avalonia.Application.Current is null)
                    global::Avalonia.AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                        .WithInterFont().With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                        .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register).UseSkia().UseHeadless(new global::Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                LocalizationManager.Instance.SetLanguage("en");
                var tab = new LeaderboardTabView();
                await tab.RefreshLeaderboardAsync();                       // the All-Time board
                List<LeaderboardRow> Podium() => ((IEnumerable<LeaderboardRow>)tab.FindControl<ItemsControl>("PodiumHost")!.ItemsSource!).ToList();
                var before = Podium();
                Assert.Equal(new[] { "u2", "u7", "u1" }, before.Select(r => r.UnifiedId)); // all-time order, #1 centred
                Assert.All(before, r => Assert.True(r.IsAllTimeView));

                LeaderboardTabView.NewClient = () => new LeaderboardClient(new FailWire());
                await tab.SetLeaderboardMode(false);
                Assert.Equal(Loc.Get("social_lb_month_title"), tab.FindControl<TextBlock>("TxtLeaderboardSeason")!.Text);
                Assert.Equal("Server returned InternalServerError", tab.FindControl<TextBlock>("TxtLeaderboardStatus")!.Text);
                var after = Podium();
                Assert.Equal(before.Select(r => r.UnifiedId), after.Select(r => r.UnifiedId));
                Assert.All(after, r => Assert.True(r.IsAllTimeView));       // the rows still read as the board they are
            });
        }
        finally
        {
            (LeaderboardTabView.NewClient, CoreAccount.UnifiedUserId, CoreSettings.Current.OfflineMode) = (oldClient, oldId, oldOffline);
        }
    }

    [Fact]
    public async Task LeaderboardTab_OneFetchInFlight_AndAModeSwitchMidFetchRefetchesTheNewBoard()
    {
        var (oldClient, oldId) = (LeaderboardTabView.NewClient, CoreAccount.UnifiedUserId);
        var oldOffline = CoreSettings.Current.OfflineMode;
        var wire = new BoardWire { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        try
        {
            LeaderboardTabView.NewClient = () => new LeaderboardClient(wire);
            (CoreAccount.UnifiedUserId, CoreSettings.Current.OfflineMode) = ("u7", false);
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (global::Avalonia.Application.Current is null)
                    global::Avalonia.AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                        .WithInterFont().With(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                        .ConfigureFonts(global::ConditioningControlPanel.Avalonia.Platform.AppFonts.Register).UseSkia().UseHeadless(new global::Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                var tab = new LeaderboardTabView();
                // Seasons are retired (WPF feda9c907): a fresh tab opens on All-Time, titled as such.
                Assert.True(tab.IsAllTimeMode);
                Assert.Equal(Loc.Get("lb_all_time_title"), tab.FindControl<TextBlock>("TxtLeaderboardSeason")!.Text);
                var first = tab.RefreshLeaderboardAsync();        // all-time, held at the gate
                Assert.True(tab.RefreshLeaderboardAsync().IsCompleted); // WPF IsRefreshing: a second press does nothing
                Assert.Single(wire.Seen);
                Assert.Contains("season=all-time", wire.Seen[0]);

                _ = tab.SetLeaderboardMode(false);                // switched mid-fetch; its own refresh is dropped too
                Assert.Single(wire.Seen);
                Assert.Equal(Loc.Get("social_lb_month_title"), tab.FindControl<TextBlock>("TxtLeaderboardSeason")!.Text);
                Assert.Equal(Loc.Get("social_lb_month_sub"), tab.FindControl<TextBlock>("TxtLeaderboardSubtitle")!.Text);
                wire.Gate.SetResult();
                await first;

                Assert.Equal(2, wire.Seen.Count);                 // the all-time slice was dropped, monthly fetched
                Assert.DoesNotContain("season=all-time", wire.Seen[1]); // monthly asks for the calendar month
                var podium = ((IEnumerable<LeaderboardRow>)tab.FindControl<ItemsControl>("PodiumHost")!.ItemsSource!).ToList();
                Assert.Equal(new[] { "u2", "u1", "u3" }, podium.Select(r => r.UnifiedId)); // monthly order, #1 centred
                Assert.All(podium, r => Assert.False(r.IsAllTimeView));
            });
        }
        finally
        {
            (LeaderboardTabView.NewClient, CoreAccount.UnifiedUserId, CoreSettings.Current.OfflineMode) = (oldClient, oldId, oldOffline);
        }
    }
}
