using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Newtonsoft.Json;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The sticky you-bar as WPF 7.4.5 fills it (MainWindow.Leaderboard.cs:1372-1419): off the fetched board the achievements
/// read the player's own shelf (App.Achievements.GetUnlockedCount()), and with no server rank a player found in the
/// fetched board by display name still reads "Top X%" (LeaderboardService.GetPlayerPercentile, Core PlayerPercentile).
/// Stills go to CCP_TEST_EVIDENCE_DIR.
/// </summary>
public sealed class LeaderboardYouBarTests
{
    private sealed class BoardWire : HttpMessageHandler
    {
        public string Response = "";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Response) });
    }

    private static string Board(int count, int? yourRank, int? yourTotal) => JsonConvert.SerializeObject(new
    {
        entries = Enumerable.Range(1, count).Select(i => new
        {
            unified_id = "yb" + i, display_name = "Subject " + i, total_xp_earned = 100_000 - i * 10, achievements_count = 40 + i,
        }),
        total_users = 400,
        your_rank = yourRank,
        your_total = yourTotal,
    });

    [Fact]
    public Task Off_the_board_the_bar_counts_your_own_shelf() => Run(async (tab, window) =>
    {
        CoreAccount.UnifiedUserId = "far-away";
        LeaderboardTabView.UnlockedAchievementCount = () => 23;
        await Load(tab, window, Board(30, 350, 400));
        Save(window, "leaderboard-youbar-off-board.png");
        var earnable = Math.Max(1, global::ConditioningControlPanel.Models.Achievement.All.Values.Count(a => !a.IsHidden));
        Assert.Equal($"23 / {earnable}", tab.FindControl<TextBlock>("TxtYouAchievements")!.Text);
        Assert.Equal(23, tab.FindControl<ProgressBar>("BarYouAchievements")!.Value);
        // the server rank still wins the percentile: ceil(350 / 400 * 100) = 88
        Assert.Equal(Loc.GetF("lb_top_percent", 88), tab.FindControl<TextBlock>("TxtYouPercent")!.Text);
    });

    [Fact]
    public Task On_the_board_the_bar_counts_your_row_not_the_shelf() => Run(async (tab, window) =>
    {
        CoreAccount.UnifiedUserId = "yb5";
        LeaderboardTabView.UnlockedAchievementCount = () => 23;
        await Load(tab, window, Board(30, 5, 400));
        Assert.StartsWith("45 / ", tab.FindControl<TextBlock>("TxtYouAchievements")!.Text);
    });

    [Fact]
    public Task With_no_server_rank_a_name_match_on_the_board_still_reads_top_percent() => Run(async (tab, window) =>
    {
        CoreAccount.UnifiedUserId = "not-on-board";
        CoreAccount.DisplayNameProvider = () => "subject 12";   // WPF matches the name ignoring case
        LeaderboardTabView.UnlockedAchievementCount = () => 9;
        await Load(tab, window, Board(30, null, null));
        Save(window, "leaderboard-youbar-name-match.png");
        var pct = tab.FindControl<TextBlock>("TxtYouPercent")!;
        // position 12 of 400 users: ceil(12 / 400 * 100) = 3
        Assert.True(pct.IsVisible);
        Assert.Equal(Loc.GetF("lb_top_percent", 3), pct.Text);
    });

    [Fact]
    public Task With_no_server_rank_and_no_match_there_is_no_percent() => Run(async (tab, window) =>
    {
        CoreAccount.UnifiedUserId = "not-on-board";
        CoreAccount.DisplayNameProvider = () => "Nobody Here";
        await Load(tab, window, Board(30, null, null));
        Assert.False(tab.FindControl<TextBlock>("TxtYouPercent")!.IsVisible);
    });

    private static async Task Load(LeaderboardTabView tab, Window window, string board)
    {
        var wire = new BoardWire { Response = board };
        LeaderboardTabView.NewClient = () => new LeaderboardClient(wire);
        await tab.RefreshLeaderboardAsync();
        window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
    }

    private static void Save(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        HeadlessRendering.RenderLiveTree(window);
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(Path.Combine(dir, name));
    }

    private static Task Run(Func<LeaderboardTabView, Window, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current == null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        if (!FontManager.Current.TryGetGlyphTypeface(new Typeface(new FontFamily("fonts:Inter#Inter"), FontStyle.Normal, FontWeight.Bold), out _))
            FontManager.Current.AddFontCollection(new global::Avalonia.Fonts.Inter.InterFontCollection());
        var settings = CoreSettings.Current;
        var old = (settings.MotionLevel, settings.OfflineMode, LeaderboardTabView.NewClient, CoreAccount.UnifiedUserId,
            CoreAccount.DisplayNameProvider, LeaderboardTabView.UnlockedAchievementCount, LeaderboardTabView.SyncBeforeRefresh);
        var path = Path.Combine(CorePaths.UserData, "leaderboard_ranks.json");
        var saved = File.Exists(path) ? File.ReadAllText(path) : null;
        Window? window = null;
        try
        {
            settings.MotionLevel = MotionLevel.Off;
            settings.OfflineMode = false;
            LeaderboardTabView.SyncBeforeRefresh = () => Task.CompletedTask;
            var tab = new LeaderboardTabView();
            window = new Window { Content = tab, Width = 1200, Height = 850 };
            window.Show(); Dispatcher.UIThread.RunJobs();
            await body(tab, window);
        }
        finally
        {
            window?.Close();
            (settings.MotionLevel, settings.OfflineMode, LeaderboardTabView.NewClient, CoreAccount.UnifiedUserId,
                CoreAccount.DisplayNameProvider, LeaderboardTabView.UnlockedAchievementCount, LeaderboardTabView.SyncBeforeRefresh) = old;
            if (saved == null) File.Delete(path); else File.WriteAllText(path, saved);
            LeaderboardRankSnapshotService.ResetForTests();
        }
    });
}
