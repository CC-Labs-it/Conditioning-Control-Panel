using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The Trainer Card (unit 6, part 3), read-only: own card from local settings, another trainer's card from the
/// transcribed board + GET /user/lookup, unknown and offline states, and nothing but GETs on the wire.
/// Same class as the other cloud tests: they share the CoreSettings / CoreAccount statics.
/// </summary>
public sealed partial class AccountSeedTests
{
    // Real catalogue ids plus one the catalogue does not know (dropped, as WPF drops a tile it cannot resolve).
    private const string CardLookup = """
    { "display_name": "Nyx", "level": 29, "xp": 90000, "achievements_count": 3,
      "achievements": ["plastic_initiation", "dumb_bimbo", "not_a_real_id"], "is_online": false,
      "is_whitelisted": true, "is_staff": true, "staff_role": "owner" }
    """;

    private sealed class CardWire : HttpMessageHandler
    {
        public readonly List<string> Seen = new();
        /// <summary>When set, every answer waits for it (a fetch in flight).</summary>
        public TaskCompletionSource? Gate;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Seen.Add($"{r.Method} {r.RequestUri!.PathAndQuery}");
            if (Gate != null) await Gate.Task;
            var body = r.RequestUri.AbsolutePath switch { "/v3/leaderboard" => Board, "/user/lookup" => CardLookup, _ => null };
            return new HttpResponseMessage(body == null ? HttpStatusCode.InternalServerError : HttpStatusCode.OK)
                { Content = new StringContent(body ?? "{}") };
        }
    }

    // WPF Browser.cs:1665-1682 + 1924-1931: "My Profile" on an empty board draws your own card at once and the fetch
    // swaps in your row; off the fetched board your own card stays (WPF's plate there is a defect, decisions row
    // 2026-12-10). A plain Search on an empty board changes nothing until the fetch lands (:1958-1986), and a row whose
    // display_name came back null reads "Unknown" (:2280).
    [Fact]
    public async Task TrainerCard_MyProfileOnAnEmptyBoard_DrawsYourCardAtOnce_AndKeepsItOffTheBoard()
    {
        var s = CoreSettings.Current;
        var old = (s.OfflineMode, s.UserDisplayName, s.PlayerLevel, LeaderboardTabView.NewClient, CoreAccount.UnifiedUserId);
        var wire = new CardWire();
        try
        {
            LeaderboardTabView.NewClient = () => new LeaderboardClient(wire);
            CoreAccount.UnifiedUserId = "u9";
            (s.UserDisplayName, s.OfflineMode, s.PlayerLevel) = ("Nyx", false, 5);
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (global::Avalonia.Application.Current is null)
                    global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                        .UseSkia().UseHeadless(new global::Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                LocalizationManager.Instance.SetLanguage("en");
                var tab = new DiscordTabView();
                T F<T>(string n) where T : Control => tab.FindControl<T>(n)!;

                // On the board: your own card at once, your board row once the fetch lands.
                wire.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var me = tab.ViewMyProfileAsync();
                Assert.True(F<Grid>("ProfileCardWrapper").IsVisible);
                Assert.False(F<Border>("NoProfileSelected").IsVisible);
                Assert.Equal("Nyx", F<TextBlock>("TxtProfileViewerName").Text);
                Assert.Equal("5", F<TextBlock>("TxtProfileViewerLevel").Text);                         // local stats
                wire.Gate.SetResult();
                await me;
                Assert.Equal("29", F<TextBlock>("TxtProfileViewerLevel").Text);                       // the board row

                // Off the fetched board: your own card stays, never the plate.
                global::ConditioningControlPanel.Avalonia.Platform.LeaderboardCache.ResetForTests();
                s.UserDisplayName = "not_on_board";
                await tab.ViewMyProfileAsync();
                Assert.True(F<Grid>("ProfileCardWrapper").IsVisible);
                Assert.False(F<Border>("NoProfileSelected").IsVisible);
                Assert.Equal("not_on_board", F<TextBlock>("TxtProfileViewerName").Text);

                // A plain Search on an empty board leaves the screen alone until the fetch answers, then the plate.
                global::ConditioningControlPanel.Avalonia.Platform.LeaderboardCache.ResetForTests();
                wire.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var search = tab.SearchAsync("nobody_by_that_name");
                Assert.True(F<Grid>("ProfileCardWrapper").IsVisible);
                wire.Gate.SetResult();
                await search;
                Assert.False(F<Grid>("ProfileCardWrapper").IsVisible);
                Assert.True(F<Border>("NoProfileSelected").IsVisible);

                // A null display name reads WPF's "Unknown" and asks no lookup.
                s.OfflineMode = true;
                tab.DisplayProfileEntry(new LeaderboardRow { DisplayName = null! });
                Assert.Equal("Unknown", F<TextBlock>("TxtProfileViewerName").Text);

                if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } evidence)
                {
                    // Your own card, off the board (offline here, so nothing is fetched).
                    s.UserDisplayName = "not_on_board";
                    await tab.ViewMyProfileAsync();
                    var host = new Window { Width = 1100, Height = 820, Content = tab };
                    try
                    {
                        host.Show();
                        global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                        System.IO.Directory.CreateDirectory(evidence);
                        using var frame = host.CaptureRenderedFrame();
                        frame?.Save(System.IO.Path.Combine(evidence, "TrainerCard-my-profile-off-board.png"));
                    }
                    finally { host.Close(); }
                }
            });
        }
        finally
        {
            global::ConditioningControlPanel.Avalonia.Platform.LeaderboardCache.ResetForTests();
            (s.OfflineMode, s.UserDisplayName, s.PlayerLevel, LeaderboardTabView.NewClient, CoreAccount.UnifiedUserId) = old;
        }
    }

    // WPF DiscordTabView.xaml:436-437 (chip 150 ms / 60 s, tip MaxWidth 340), :477-478 (readout 200 ms / 20 s),
    // :655-656 (Descent receipt 150 ms / 30 s).
    [Fact]
    public Task TrainerCard_VatAndReceiptTooltipsKeepWpfsTimings() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (global::Avalonia.Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new global::Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var tab = new DiscordTabView();
        foreach (var (name, delay, duration) in new[] { ("ProfileVatChip", 150, 60000), ("ProfileVatReadout", 200, 20000), ("ProfileDescentReceipt", 150, 30000) })
        {
            var c = tab.FindControl<Control>(name)!;
            Assert.Equal(delay, ToolTip.GetShowDelay(c));
            Assert.Equal(duration, global::ConditioningControlPanel.Avalonia.Controls.ToolTipLifetime.GetDuration(c));
        }
        var tip = Assert.IsType<ToolTip>(ToolTip.GetTip(tab.FindControl<Control>("ProfileVatChip")!));
        Assert.Equal(340, tip.MaxWidth);
        return Task.CompletedTask;
    });

    [Fact]
    public async Task TrainerCard_ArtAndPatreon()
    {
        var settings = CoreSettings.Current;
        var old = (settings.PatreonTier, settings.OfflineMode, CoreAccount.IsWhitelistedProvider);
        try
        {
            await AvaloniaTestDispatcher.RunAsync(() =>
            {
                if (global::Avalonia.Application.Current is null)
                    global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                        .UseSkia().UseHeadless(new global::Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                var tab = new DiscordTabView();
                T F<T>(string name) where T : Control => tab.FindControl<T>(name)!;
                foreach (var name in new[] { "ImgStatXp", "ImgStatBubbles", "ImgStatVideos", "ImgStatGifs", "ImgStatLockCards", "ImgStatAchievements" })
                    Assert.NotNull(F<Image>(name).Source);
                settings.PatreonTier = 2;
                tab.DisplayOwnProfile();
                Assert.True(F<Image>("ProfilePatreonBadge").IsVisible);
                Assert.NotNull(F<Image>("ProfilePatreonTierBadge").Source);
                Assert.True(F<Border>("ProfilePatreonTierBanner").IsVisible);
                Assert.NotNull(F<Image>("ImgPatreonTierBanner").Source);
                settings.PatreonTier = 3;
                tab.DisplayOwnProfile();
                Assert.NotNull(F<Image>("ImgPatreonTierBanner").Source);
                settings.PatreonTier = 0;
                CoreAccount.IsWhitelistedProvider = () => true;
                tab.DisplayOwnProfile();
                Assert.False(F<Image>("ProfilePatreonBadge").IsVisible);
                Assert.True(F<Image>("ProfilePatreonTierBadge").IsVisible);
                Assert.True(F<Border>("ProfilePatreonTierBanner").IsVisible);
                settings.OfflineMode = true;
                tab.DisplayProfileEntry(new LeaderboardRow { DisplayName = "other", IsPatreon = false, PatreonTier = 2 });
                Assert.False(F<Image>("ProfilePatreonBadge").IsVisible);
                Assert.False(F<Image>("ProfilePatreonTierBadge").IsVisible);
                Assert.False(F<Border>("ProfilePatreonTierBanner").IsVisible);
                tab.ShowAchievements(new[] { "plastic_initiation", "not_a_real_id" }, "");
                F<Expander>("ProfileAllAchievementsExpander").IsExpanded = true;
                var tile = Assert.Single((IEnumerable<ProfileAchievementTile>)F<ItemsControl>("ProfileAchievementGrid").ItemsSource!);
                Assert.NotNull(tile.Image);
                return Task.CompletedTask;
            });
        }
        finally { (settings.PatreonTier, settings.OfflineMode, CoreAccount.IsWhitelistedProvider) = old; }
    }

    [Fact]
    public async Task TrainerCard_OwnCard_LookedUpCard_Unknown_Offline_GetsOnly()
    {
        var s = CoreSettings.Current;
        var old = (s.OfflineMode, s.UserDisplayName, s.PlayerLevel, s.PlayerXP, s.IsSeason0Og, s.DescentEpoch,
                   LeaderboardTabView.NewClient, CoreAccount.UnifiedUserId);
        var wire = new CardWire();
        try
        {
            LeaderboardTabView.NewClient = () => new LeaderboardClient(wire);
            CoreAccount.UnifiedUserId = "u9";
            (s.UserDisplayName, s.PlayerLevel, s.PlayerXP, s.IsSeason0Og, s.OfflineMode) = ("not_on_board", 5, 120, true, false);
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (global::Avalonia.Application.Current is null)
                    global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                        .UseSkia().UseHeadless(new global::Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                LocalizationManager.Instance.SetLanguage("en");

                var tab = new DiscordTabView();
                T F<T>(string n) where T : Control => tab.FindControl<T>(n)!;
                string Text(string n) => F<TextBlock>(n).Text ?? "";
                Assert.False(F<Grid>("ProfileCardWrapper").IsVisible);          // no sample card
                Assert.Empty(wire.Seen);

                // Own card: you are not on the board, so the local card from settings.
                await tab.ViewMyProfileAsync();
                Assert.True(F<Grid>("ProfileCardWrapper").IsVisible);
                Assert.Equal("not_on_board", Text("TxtProfileViewerName"));
                Assert.Equal("5", Text("TxtProfileViewerLevel"));
                Assert.Equal("#4", Text("TxtProfileViewerRank"));             // server your_rank from the board
                Assert.Equal(TrainerCardText.Number(XpCurve.GetTotalXP(5, 120, s.DescentEpoch)), Text("TxtProfileViewerXp"));
                Assert.Equal(Loc.GetF("profile_xp_progress", "120", $"{XpCurve.GetXPForLevel(5, s.DescentEpoch):N0}"), Text("TxtProfileXpProgress"));
                Assert.Equal(Loc.Get("label_online"), Text("TxtProfileViewerOnline"));
                Assert.True(F<Border>("OgBannerBadge").IsVisible);
                Assert.Equal(Loc.Get("label_no_achievements_yet"), Text("TxtNoAchievements"));

                // Another trainer: partial name, board row now, lookup (badges, presence, tiles) after. The app's board
                // is All-Time on a fresh run (WPF LeaderboardService.CurrentMode), so Nyx stands fourth on it.
                Assert.Contains(wire.Seen, r => r.Contains("season=all-time"));
                await tab.OpenProfileAsync("ny");
                Assert.Equal("Nyx", Text("TxtProfileViewerName"));
                Assert.Equal(("29", "#4", $"{90.0:F1}k", "9 / "), (Text("TxtProfileViewerLevel"), Text("TxtProfileViewerRank"),
                    Text("TxtProfileViewerXp"), Text("TxtProfileViewerAchievements")[..4]));
                Assert.False(F<Border>("OgBannerBadge").IsVisible);
                for (var i = 0; i < 50 && !wire.Seen.Any(r => r.Contains("/user/lookup")); i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
                await Task.Delay(50); Dispatcher.UIThread.RunJobs();
                Assert.Contains("GET /user/lookup?display_name=Nyx", wire.Seen);
                Assert.Equal("Offline", Text("TxtProfileViewerOnline"));      // the lookup's fresh presence
                Assert.True(F<Border>("StaffBadge").IsVisible && F<Border>("WhitelistBadge").IsVisible);
                F<Expander>("ProfileAllAchievementsExpander").IsExpanded = true;
                var tiles = ((IEnumerable<ProfileAchievementTile>)F<ItemsControl>("ProfileAchievementGrid").ItemsSource!).ToList();
                Assert.Equal(new[] { "plastic_initiation", "dumb_bimbo" }, tiles.Select(t => t.Id));

                // Unknown trainer: the "search for a user" plate, no card.
                await tab.OpenProfileAsync("nobody_by_that_name");
                Assert.False(F<Grid>("ProfileCardWrapper").IsVisible);
                Assert.True(F<Border>("NoProfileSelected").IsVisible);
                // One board GET for the own card and all three searches: WPF searches the app's board and fetches
                // only while it holds no rows (MainWindow.Browser.cs:1924-1930).
                Assert.Single(wire.Seen, r => r.Contains("/v3/leaderboard"));

                // Offline: nothing on the wire. The board is the app's, so a fresh tab still finds Nyx on it.
                s.OfflineMode = true;
                var seen = wire.Seen.Count;
                var offline = new DiscordTabView();
                await offline.OpenProfileAsync("Nyx");
                Assert.Equal("Nyx", offline.FindControl<TextBlock>("TxtProfileViewerName")!.Text);
                // With no board at all, nobody is found and your card is local with no rank.
                global::ConditioningControlPanel.Avalonia.Platform.LeaderboardCache.ResetForTests();
                var empty = new DiscordTabView();
                await empty.OpenProfileAsync("Nyx");
                Assert.True(empty.FindControl<Border>("NoProfileSelected")!.IsVisible);
                await empty.ViewMyProfileAsync();
                Assert.Equal("#-", empty.FindControl<TextBlock>("TxtProfileViewerRank")!.Text);
                Assert.Equal(seen, wire.Seen.Count);

                // Me-first and a double-click search in flight together share ONE board GET.
                s.OfflineMode = false;
                wire.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var boardBefore = wire.Seen.Count(r => r.Contains("/v3/leaderboard"));
                var both = new DiscordTabView();
                var me = both.ViewMyProfileAsync();
                var them = both.OpenProfileAsync("Nyx");
                wire.Gate.SetResult();
                await Task.WhenAll(me, them);
                Assert.Equal(boardBefore + 1, wire.Seen.Count(r => r.Contains("/v3/leaderboard")));
                Assert.Equal("Nyx", both.FindControl<TextBlock>("TxtProfileViewerName")!.Text);  // the newest request wins
            });
            Assert.All(wire.Seen, r => Assert.True(r.StartsWith("GET "), $"write endpoint called: {r}"));
        }
        finally
        {
            (s.OfflineMode, s.UserDisplayName, s.PlayerLevel, s.PlayerXP, s.IsSeason0Og, s.DescentEpoch,
             LeaderboardTabView.NewClient, CoreAccount.UnifiedUserId) = old;
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(750)]
    public async Task LeaderboardRowDoubleClick_OpensThatTrainersCard(int renderDelayMs)
    {
        var s = CoreSettings.Current;
        var old = (s.OfflineMode, LeaderboardTabView.NewClient, CoreAccount.UnifiedUserId);
        var wire = new CardWire();
        try
        {
            LeaderboardTabView.NewClient = () => new LeaderboardClient(wire);
            (s.OfflineMode, CoreAccount.UnifiedUserId) = (false, "u9");
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (global::Avalonia.Application.Current is null)
                    global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                        .UseSkia().UseHeadless(new global::Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                var w = new global::ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow();
                w.Show();
                w.ShowTab("leaderboard");
                var board = w.Named<LeaderboardTabView>("LeaderboardTab")!;
                await board.RefreshLeaderboardAsync();
                // Pointer input uses the compositor's last scene, not the newly arranged row bounds.
                // Land the entrance and await that scene before sampling the double-click target.
                w.CompleteTabTransition();
                Dispatcher.UIThread.RunJobs();
                using var frame = w.CaptureRenderedFrame(); // settle layout and the hit-test tree before taking row coordinates
                int BoardGets() => wire.Seen.Count(r => r.Contains("/v3/leaderboard"));
                var boardTabGets = BoardGets();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                w.UpdateLayout();
                var list = board.FindControl<ListBox>("LstLeaderboard")!;
                w.CaptureRenderedFrame()?.Dispose();
                var row = list.GetRealizedContainers().First(c => c.DataContext is LeaderboardRow);
                var name = ((LeaderboardRow)row.DataContext!).DisplayName;
                var at = row.TranslatePoint(new Point(40, row.Bounds.Height / 2), w)!.Value;
                w.MouseDown(at, global::Avalonia.Input.MouseButton.Left);
                w.MouseUp(at, global::Avalonia.Input.MouseButton.Left);
                Assert.False(w.ProfilePage!.IsEffectivelyVisible);
                Assert.DoesNotContain(wire.Seen, r => r.Contains("/user/lookup"));
                await Task.Delay(renderDelayMs); // emulate a slow render between clicks
                // Headless stamps input with the wall clock, so a >500 ms stall between two real clicks (CI load)
                // counts them as two singles. The second press carries ClickCount 2 itself (AssetsTabTests precedent).
                var hit = (global::Avalonia.Interactivity.Interactive)w.InputHitTest(at)!;
                hit.RaiseEvent(new PointerPressedEventArgs(hit, new global::Avalonia.Input.Pointer(global::Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true), w, at, 0,
                    new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 2));
                w.MouseUp(at, global::Avalonia.Input.MouseButton.Left);
                for (var i = 0; i < 50 && !wire.Seen.Any(r => r.Contains("/user/lookup")); i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }

                var card = w.ProfilePage!;
                Assert.True(card.IsEffectivelyVisible);                          // the Profile tab is up
                Assert.Equal(name, card.FindControl<TextBox>("TxtProfileSearch")!.Text);
                Assert.Equal(name, card.FindControl<TextBlock>("TxtProfileViewerName")!.Text);
                // WPF MainWindow.Leaderboard.cs:938-955: the search looks on the board that was clicked (the app's one
                // board, here All-Time), so it costs no GET and the card carries that board's standing.
                Assert.Equal(boardTabGets, BoardGets());
                Assert.Contains(wire.Seen, r => r.Contains("season=all-time"));
                Assert.DoesNotContain(wire.Seen, r => r.Contains("/v3/leaderboard") && !r.Contains("season=all-time"));
                Assert.Equal(TrainerCardText.Rank(((LeaderboardRow)row.DataContext!).Rank), card.FindControl<TextBlock>("TxtProfileViewerRank")!.Text);
                w.Close();

                // Offline, a card with no board of its own searches the Leaderboard tab's last ranked page (WPF's cache).
                var w2 = new global::ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow();
                w2.Show();
                await w2.Named<LeaderboardTabView>("LeaderboardTab")!.SetLeaderboardMode(false); // the monthly board (opens on All-Time)
                s.OfflineMode = true;
                var seen = wire.Seen.Count;
                await w2.ProfilePage!.OpenProfileAsync("Nyx");
                Assert.Equal("Nyx", w2.ProfilePage.FindControl<TextBlock>("TxtProfileViewerName")!.Text);
                Assert.Equal("#3", w2.ProfilePage.FindControl<TextBlock>("TxtProfileViewerRank")!.Text);
                Assert.Equal(seen, wire.Seen.Count);
                w2.Close();
            });
            Assert.All(wire.Seen, r => Assert.True(r.StartsWith("GET "), $"write endpoint called: {r}"));
        }
        finally
        {
            (s.OfflineMode, LeaderboardTabView.NewClient, CoreAccount.UnifiedUserId) = old;
        }
    }

    [Fact]
    public async Task Logout_ClearsCardAndDropsPendingRequests()
    {
        var s = CoreSettings.Current;
        var old = (s.OfflineMode, LeaderboardTabView.NewClient);
        var wire = new CardWire();
        try
        {
            s.OfflineMode = false;
            LeaderboardTabView.NewClient = () => new LeaderboardClient(wire);
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (global::Avalonia.Application.Current is null)
                    global::Avalonia.AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                        .UseSkia().UseHeadless(new global::Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                var w = new global::ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow();
                var card = w.ProfilePage!;
                await card.OpenProfileAsync("Nyx");
                Assert.True(card.FindControl<Grid>("ProfileCardWrapper")!.IsVisible);
                await w.LogoutAsync();
                Assert.False(card.FindControl<Grid>("ProfileCardWrapper")!.IsVisible);
                Assert.True(card.FindControl<Border>("NoProfileSelected")!.IsVisible);
                w.Close();

                // A board search that finishes after logout must not show a card (a fresh run: the board is empty).
                global::ConditioningControlPanel.Avalonia.Platform.LeaderboardCache.ResetForTests();
                wire.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var w2 = new global::ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow();
                var pending = w2.ProfilePage!.OpenProfileAsync("Nyx");
                await w2.LogoutAsync();
                wire.Gate.SetResult();
                await pending;
                Assert.False(w2.ProfilePage.FindControl<Grid>("ProfileCardWrapper")!.IsVisible);
                w2.Close();

                // A lookup for a displayed row must not restore badges after logout.
                wire.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var w3 = new global::ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow();
                w3.ProfilePage!.DisplayProfileEntry(new LeaderboardRow { DisplayName = "Nyx" });
                await w3.LogoutAsync();
                wire.Gate.SetResult();
                for (var i = 0; i < 20; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
                Assert.False(w3.ProfilePage.FindControl<Border>("StaffBadge")!.IsVisible);
                Assert.Null(w3.ProfilePage.FindControl<ItemsControl>("ProfileAchievementGrid")!.ItemsSource);
                w3.Close();
            });
        }
        finally { (s.OfflineMode, LeaderboardTabView.NewClient) = old; }
    }

    [Fact]
    public void TrainerCardText_MatchesWpfRules()
    {
        Assert.Equal(($"{1.2:F1}M", $"{3.4:F1}k", "999"), (TrainerCardText.Number(1_234_567), TrainerCardText.Number(3_420), TrainerCardText.Number(999)));
        Assert.Equal(($"{1.3:F1}h", "59m"), (TrainerCardText.Video(75.5), TrainerCardText.Video(59)));
        Assert.Equal(("#12", "#-", "#-"), (TrainerCardText.Rank(12), TrainerCardText.Rank(0), TrainerCardText.Rank(null)));
    }
}
