using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The leaderboard's row Discord chip (WPF MainWindow.Leaderboard.cs:916-935) and the refresh's profile sync
/// first (:972-994).</summary>
public sealed class LeaderboardRowDoorsTests
{
    private sealed class BoardWire : HttpMessageHandler
    {
        public Func<string>? Before;
        public readonly List<string> Seen = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (Before != null) Seen.Add(Before());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""
                { "entries": [
                    { "unified_id": "a", "display_name": "Alpha", "total_xp_earned": 300, "discord_id": "123456789012345678" },
                    { "unified_id": "b", "display_name": "Bravo", "total_xp_earned": 200 },
                    { "unified_id": "c", "display_name": "Charlie", "total_xp_earned": 100 },
                    { "unified_id": "d", "display_name": "Delta", "total_xp_earned": 50, "discord_id": "987654321098765432" }
                ], "total_users": 4 }
                """) });
        }
    }

    [Theory]
    [InlineData("123456789012345678", "https://discord.com/users/123456789012345678")]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("12\"3", null)]
    [InlineData("12'3", null)]
    [InlineData("12\n3", null)]
    [InlineData("12 3", null)]
    [InlineData("12\u00073", null)]
    public void The_chip_link_is_an_absolute_discord_profile_and_refuses_quotes_and_control_characters(string? id, string? url) =>
        Assert.Equal(url, LeaderboardTabView.DiscordProfileUrl(id));

    [Fact]
    public Task A_click_on_a_rows_Discord_chip_opens_that_subjects_profile() => Run(async (tab, window, wire) =>
    {
        var opened = new List<string>();
        var old = LeaderboardTabView.OpenDiscordProfile;
        try
        {
            LeaderboardTabView.OpenDiscordProfile = u => { opened.Add(u); return true; };
            await tab.RefreshLeaderboardAsync();
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            // Delta (rank 4) is a roster row; the podium cards carry the same chip for the top three.
            var chips = tab.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("lbdiscord") && b.IsEffectivelyVisible).ToList();
            Assert.Equal(2, chips.Count);
            foreach (var chip in chips) chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(new[] { "https://discord.com/users/123456789012345678", "https://discord.com/users/987654321098765432" }.OrderBy(x => x),
                opened.OrderBy(x => x));
        }
        finally { LeaderboardTabView.OpenDiscordProfile = old; }
    });

    [Fact]
    public Task A_refresh_syncs_the_profile_first_and_says_Syncing() => Run(async (tab, window, wire) =>
    {
        var status = tab.FindControl<TextBlock>("TxtLeaderboardStatus")!;
        var steps = new List<string>();
        var old = LeaderboardTabView.SyncBeforeRefresh;
        try
        {
            LeaderboardTabView.SyncBeforeRefresh = () => { steps.Add("sync:" + status.Text); return Task.CompletedTask; };
            wire.Before = () => "fetch:" + status.Text;
            await tab.RefreshLeaderboardAsync();
            Assert.Equal(new[] { "sync:" + Loc.Get("label_syncing") }, steps);
            Assert.Equal(new[] { "fetch:" + Loc.Get("label_loading_2") }, wire.Seen);

            // a local fault in the sync ends the refresh in the error line, as WPF's outer catch does
            steps.Clear(); wire.Seen.Clear();
            LeaderboardTabView.SyncBeforeRefresh = () => throw new InvalidOperationException("boom");
            await tab.RefreshLeaderboardAsync();
            Assert.Empty(wire.Seen);
            Assert.Equal(Loc.Get("label_error_loading_leaderboard"), status.Text);
            Assert.True(tab.FindControl<Button>("BtnRefreshLeaderboard")!.IsEnabled);
        }
        finally { LeaderboardTabView.SyncBeforeRefresh = old; }
    });

    private static Task Run(Func<LeaderboardTabView, Window, BoardWire, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current == null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var settings = CoreSettings.Current;
        var old = (settings.OfflineMode, LeaderboardTabView.NewClient);
        var path = Path.Combine(CorePaths.UserData, "leaderboard_ranks.json");
        var saved = File.Exists(path) ? File.ReadAllText(path) : null;
        Window? window = null;
        try
        {
            settings.OfflineMode = false;
            var wire = new BoardWire();
            LeaderboardTabView.NewClient = () => new LeaderboardClient(wire);
            var tab = new LeaderboardTabView();
            window = new Window { Content = tab, Width = 1200, Height = 850 };
            window.Show(); Dispatcher.UIThread.RunJobs();
            await body(tab, window, wire);
        }
        finally
        {
            window?.Close();
            (settings.OfflineMode, LeaderboardTabView.NewClient) = old;
            if (saved == null) File.Delete(path); else File.WriteAllText(path, saved);
            LeaderboardRankSnapshotService.ResetForTests();
        }
    });
}
