using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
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
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>WPF LiveProvider + App.Lobby on this head: shared poll, slow/fast leases, chess join,
/// signed-out login prompt, unported goon join safety, and cleanup on shell close.</summary>
public sealed class BillboardLiveProviderTests
{
    private static void Click(Control c) => c.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [Fact]
    public Task LiveCardShowsFromSharedLobbyJoinsChessOrPromptsLoginAndCleansUpOnClose() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>().WithInterFont().With(ConditioningControlPanel.Avalonia.Platform.AppFonts.Options())
                .ConfigureFonts(ConditioningControlPanel.Avalonia.Platform.AppFonts.Register).UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var (oldSettings, oldSecret, oldLobby, oldSchedule, oldTime) = (CoreSettings.ServiceProvider, CoreSecrets.RetrieveProvider, AvApp.Lobby, BillboardCardHost.Schedule, BillboardCardHost.Time);
        var (oldJoinChess, oldJoinGoon, oldOpenLogin) = (MainShellWindow.BillboardJoinChess, MainShellWindow.BillboardJoinGoon, MainShellWindow.BillboardOpenLogin);
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        string? token = "tok";
        CoreSecrets.RetrieveProvider = k => k == CoreSecrets.AuthToken ? token : null;
        var s = CoreSettings.Current;
        (s.DashboardBrowserCollapsed, s.MotionLevel, s.PerformanceMode, s.OfflineMode, s.UnifiedId) = (true, MotionLevel.Off, false, false, "u_me");
        s.BillboardSnoozedUntil.Clear();
        (BillboardCardHost.Time, BillboardCardHost.Schedule) = (new FrozenClock(), (_, run) => run());
        var chessJoins = new List<string>();
        int loginOpens = 0;
        (MainShellWindow.BillboardJoinChess, MainShellWindow.BillboardJoinGoon, MainShellWindow.BillboardOpenLogin) = (chessJoins.Add, null, _ => loginOpens++);
        var timer = new FakeTimer();
        var chessReply = new PbpLobbyReply(new[] { new PbpOpenSeat("p_abc123", "Alice", 300000, 0, 0) }, Array.Empty<PbpPlayingGame>(), true);
        var goonReply = OpenTablesReply.Empty;
        var lobby = new LobbyPoll(timer, () => true, () => Array.Empty<Friend>(),
            () => Task.FromResult(chessReply), () => Task.FromResult(goonReply),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)));
        AvApp.Lobby = lobby;

        var shell = new MainShellWindow();
        try
        {
            Assert.False(timer.Running);
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(timer.Running);
            Assert.Equal(LobbyPollPlan.Badge, timer.Interval);

            var board = shell.BillboardHost!;
            Assert.Equal(0, board.Deck.Cards.ToList().FindIndex(c => c.Spec.Id == LiveCards.CardTables));
            Assert.Equal(Loc.Get("billboard_card_live_one_title"), board.Deck.Cards[0].Spec.Title);

            // Signed-in chess join invokes OpenChessLobby("join", key); signed out opens unified login.
            Click((Button)board.ChipButtons[0]); Click(board.Cta); Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { "p_abc123" }, chessJoins); Assert.Equal(0, loginOpens);
            token = null; Click(board.Cta); Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, loginOpens); Assert.Single(chessJoins);
            token = "tok";

            // Lobby tab shares App.Lobby (Base pace) and paints the same seat; leaving returns to Badge pace.
            shell.ShowTab("availablesubjects"); Dispatcher.UIThread.RunJobs();
            Assert.Equal(LobbyPollPlan.Base, timer.Interval);
            var tab = shell.FindControl<AvailableSubjectsTabView>("AvailableSubjectsTab")!;
            Assert.Equal("Alice", Assert.IsType<LobbyCardView>(tab.FindControl<ItemsControl>("AvailableSubjectsList")!.Items.Single()).Title);
            shell.ShowTab("settings"); Dispatcher.UIThread.RunJobs();
            Assert.Equal(LobbyPollPlan.Badge, timer.Interval);

            // Two open tables update the deck and CTA opens the Lobby tab; single goon join is safe without host (#5489).
            goonReply = new OpenTablesReply(false, true, new[] { new OpenTable("ABCD", "Bob", 1, null, false, null, false, 0, false, 0) }, null);
            await lobby.RefreshAsync(); Dispatcher.UIThread.RunJobs();
            Assert.Equal(string.Format(Loc.Get("billboard_card_live_many_title"), 2), board.Deck.Cards[0].Spec.Title);
            Click((Button)board.ChipButtons[1]); Click((Button)board.ChipButtons[0]); Click(board.Cta); Dispatcher.UIThread.RunJobs();
            Assert.Equal("availablesubjects", shell.CurrentTab);
            shell.ShowTab("settings"); Dispatcher.UIThread.RunJobs();

            chessReply = new PbpLobbyReply(Array.Empty<PbpOpenSeat>(), Array.Empty<PbpPlayingGame>(), true);
            await lobby.RefreshAsync(); Dispatcher.UIThread.RunJobs();
            Click((Button)board.ChipButtons[1]); Click((Button)board.ChipButtons[0]); Click(board.Cta); Dispatcher.UIThread.RunJobs();
            Assert.Single(chessJoins); Assert.Equal(1, loginOpens);
            Assert.Equal("availablesubjects", shell.CurrentTab); // no Goon host: Join opens the Lobby, where Goon Join shows disabled
            shell.ShowTab("settings"); Dispatcher.UIThread.RunJobs();

            // The launcher reads the same App.Lobby (WPF LauncherWindow.Lobby.cs:80-100) and closing it leaves the poll alive.
            var launcher = new LauncherWindow();
            launcher.Show(); Dispatcher.UIThread.RunJobs();
            Assert.Same(lobby, typeof(LauncherWindow).GetField("_lobby", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(launcher));
            launcher.Close(); Dispatcher.UIThread.RunJobs();
            Assert.True(timer.Running);

            // Minimize drops badge lease; restore re-acquires; close stops polling and unhooks all handlers.
            shell.WindowState = WindowState.Minimized; Dispatcher.UIThread.RunJobs(); Assert.False(timer.Running);
            shell.WindowState = WindowState.Normal; Dispatcher.UIThread.RunJobs(); Assert.True(timer.Running);
            shell.Close(); Dispatcher.UIThread.RunJobs();
            Assert.False(timer.Running);
            Assert.Null(typeof(LobbyPoll).GetField("Changed", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(lobby));

            // Null App.Lobby keeps LIVE card silent.
            AvApp.Lobby = null;
            var silentShell = new MainShellWindow();
            try { silentShell.Show(); Dispatcher.UIThread.RunJobs(); Assert.DoesNotContain(silentShell.BillboardHost!.Deck.Cards, c => c.Spec.Kind == BillboardCardKind.Live); }
            finally { silentShell.Close(); }
        }
        finally
        {
            shell.Close(); lobby.Dispose();
            (CoreSettings.ServiceProvider, CoreSecrets.RetrieveProvider, AvApp.Lobby, BillboardCardHost.Schedule, BillboardCardHost.Time) = (oldSettings, oldSecret, oldLobby, oldSchedule, oldTime);
            (MainShellWindow.BillboardJoinChess, MainShellWindow.BillboardJoinGoon, MainShellWindow.BillboardOpenLogin) = (oldJoinChess, oldJoinGoon, oldOpenLogin);
        }
    });

    private sealed class FakeTimer : IUiTimer
    {
        public TimeSpan Interval { get; set; }
        public event EventHandler? Tick { add { } remove { } }
        public bool Running;
        public void Start() => Running = true;
        public void Stop() => Running = false;
        public void OnUiThread(Action action) => action();
    }
    private sealed class FrozenClock : TimeProvider
    {
        public override long GetTimestamp() => 0;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }
}
