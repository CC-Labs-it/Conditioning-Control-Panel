using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// The one board the app keeps, as WPF's <c>App.Leaderboard</c> (Services/Progression/LeaderboardService.cs):
/// the Leaderboard tab fills it, the Profile tab's search and "My Profile" look in it (All-Time by default, else
/// the board last fetched), the header stat pills read it, and it re-fetches itself every 30 minutes.
/// Read-only: GET /v3/leaderboard only.
///
/// One difference, stricter: a refresh asked for while one runs waits for that one instead of returning false at
/// once, so a search started during a fetch still finds its row and never costs a second GET.
/// </summary>
internal static class LeaderboardCache
{
    /// <summary>WPF LeaderboardService.cs:63: auto-refresh every 30 minutes.</summary>
    internal static readonly TimeSpan AutoRefreshInterval = TimeSpan.FromMinutes(30);

    /// <summary>The last board that landed, rows in canonical rank order (null before the first).</summary>
    internal static LeaderboardPage<LeaderboardRow>? Page { get; private set; }

    /// <summary>WPF LeaderboardService.Entries.</summary>
    internal static IReadOnlyList<LeaderboardRow> Entries => (IReadOnlyList<LeaderboardRow>?)Page?.Entries ?? Array.Empty<LeaderboardRow>();

    /// <summary>WPF LeaderboardService.CurrentMode: seasons are retired, the board opens on All-Time.</summary>
    internal static string CurrentMode { get; private set; } = "all-time";

    /// <summary>WPF LeaderboardService.LastRefreshError: "Server returned X", "Request timed out", the exception's
    /// message, or "Invalid response from server". Cleared by a refresh that lands; left alone by an offline one.</summary>
    internal static string? LastRefreshError { get; private set; }

    internal static bool IsRefreshing => _inFlight != null;

    private static Task<bool>? _inFlight;
    private static global::Avalonia.Threading.DispatcherTimer? _timer;

    /// <summary>WPF LeaderboardService.RefreshAsync. Offline fetches nothing and returns false.</summary>
    internal static async Task<bool> RefreshAsync(string? mode = null)
    {
        if (CoreSettings.Current.OfflineMode)
        {
            Log.Debug("Offline mode enabled, skipping leaderboard refresh");
            return false;
        }
        if (_inFlight is { } running) return await running;
        var fetch = FetchAsync(mode ?? CurrentMode);
        _inFlight = fetch;
        try { return await fetch; }
        finally { if (_inFlight == fetch) _inFlight = null; }
    }

    private static async Task<bool> FetchAsync(string mode)
    {
        try
        {
            Log.Debug("Fetching leaderboard with mode={Mode}", mode);
            var (result, error) = await LeaderboardTabView.NewClient().FetchAsync<LeaderboardRow>(mode, CoreAccount.UnifiedUserId, DateTime.UtcNow);
            if (error != null)
            {
                LastRefreshError = error;
                return false;
            }
            if (result?.Entries != null)
            {
                result.Entries = LeaderboardClient.Rank(result.Entries, mode == "all-time");
                Page = result;
                CurrentMode = mode;
                LastRefreshError = null;
                // The header stat pills read this board (WPF UpdateStatPills reads App.Leaderboard every 30 s).
                Views.Windows.MainShellWindow.NoteLeaderboardPage(result);
                return true;
            }
            LastRefreshError = "Invalid response from server";
            return false;
        }
        catch (TaskCanceledException)
        {
            Log.Warning("Leaderboard fetch timed out");
            LastRefreshError = "Request timed out";
            return false;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to fetch leaderboard");
            LastRefreshError = ex.Message;
            return false;
        }
    }

    /// <summary>WPF LeaderboardService's constructor: the 30-minute auto-refresh, started once for the app.</summary>
    internal static void EnsureAutoRefresh()
    {
        if (_timer != null) return;
        _timer = new global::Avalonia.Threading.DispatcherTimer { Interval = AutoRefreshInterval };
        _timer.Tick += async (_, _) => await RefreshAsync();
        _timer.Start();
    }

    internal static bool AutoRefreshRunning => _timer?.IsEnabled == true;

    internal static TimeSpan? AutoRefreshTimerInterval => _timer?.Interval;

    /// <summary>Tests: forget the board, the mode and the error (WPF builds one service per app run).</summary>
    internal static void ResetForTests()
    {
        Page = null;
        CurrentMode = "all-time";
        LastRefreshError = null;
        _inFlight = null;
    }

    /// <summary>Tests: a board as if a refresh had landed.</summary>
    internal static void SeedForTests(LeaderboardPage<LeaderboardRow> page, string mode = "all-time")
    {
        page.Entries = LeaderboardClient.Rank(page.Entries ?? new List<LeaderboardRow>(), mode == "all-time");
        Page = page;
        CurrentMode = mode;
        LastRefreshError = null;
    }
}
