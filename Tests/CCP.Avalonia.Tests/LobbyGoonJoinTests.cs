using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.GoonGame;
using ConditioningControlPanel.Services.Lobby;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class LobbyGoonJoinTests
{
    private sealed class FakeTimer : IUiTimer
    {
        public TimeSpan Interval { get; set; }
        public event EventHandler? Tick { add { } remove { } }
        public void Start() { }
        public void Stop() { }
        public void OnUiThread(Action action) => action();
    }

    private static LobbyPoll PollWith(params OpenTable[] tables) => new(
        new FakeTimer(), () => true, () => Array.Empty<Friend>(),
        () => Task.FromResult(PbpLobbyReply.Empty),
        () => Task.FromResult(new OpenTablesReply(false, true, tables, null)),
        () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)));

    private static Button RowJoinButton(AvailableSubjectsTabView page)
    {
        var list = page.FindControl<ItemsControl>("AvailableSubjectsList")!;
        var container = list.ContainerFromIndex(0)!;
        return container.GetVisualDescendants().OfType<Button>().Single();
    }

    private static void WithGoonJoin(Action<string>? join, Action body)
    {
        var previous = AvailableSubjectsTabView.JoinGoonTable;
        AvailableSubjectsTabView.JoinGoonTable = join;
        try { body(); }
        finally { AvailableSubjectsTabView.JoinGoonTable = previous; }
    }

    [Fact]
    public void OpenGoonRow_IsWiredByDefaultAndLaunchesGoonWithJoinCode() => Run(() =>
    {
        Assert.NotNull(AvailableSubjectsTabView.JoinGoonTable);
        var root = System.IO.Directory.CreateTempSubdirectory("lobby-goon-join-").FullName;
        using var server = new WebAssetServer(root);
        var oldServer = GameWindow.Server;
        var oldOffline = ConditioningControlPanel.CoreSettings.Current.OfflineMode;
        GameWindow.Server = () => server;
        ConditioningControlPanel.CoreSettings.Current.OfflineMode = false;
        var table = new OpenTable("ABCD12", "GoonHost", 5, null, false, null, true, 45, true, 12);
        var page = new AvailableSubjectsTabView { CreateLobby = () => PollWith(table), IsVisible = false };
        page.ReadGates = () => LobbyGates.From(true, false, false);
        var window = new Window { Width = 1000, Height = 700, Content = page };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            page.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var card = Assert.Single(page.FindControl<ItemsControl>("AvailableSubjectsList")!.Items.Cast<LobbyCardView>());
            Assert.Equal(LobbyGame.Goon, card.Row.Game);
            Assert.True(card.HasButton);
            Assert.True(card.DoorAvailable);
            var button = RowJoinButton(page);
            Assert.True(button.IsEnabled);

            ConditioningControlPanel.CoreSettings.Current.OfflineMode = true;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Null(GameWindow.OpenForTests(GameWindow.GoonId));

            ConditioningControlPanel.CoreSettings.Current.OfflineMode = false;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var goon = GameWindow.OpenForTests(GameWindow.GoonId);
            Assert.NotNull(goon);
            var frames = new List<Newtonsoft.Json.Linq.JObject>();
            goon!.Posted += json => frames.Add(Newtonsoft.Json.Linq.JObject.Parse(json));
            goon.HandleMessage("{\"type\":\"ready\"}");
            var init = Assert.Single(frames, f => (string?)f["type"] == "init");
            Assert.Equal("ABCD12", (string?)init["joinCode"]);
            Assert.False((bool?)init["autoHost"]);
            goon.Close();

            WithGoonJoin(null, () =>
            {
                var disabled = new LobbyCardView(card.Row, page.ReadGates());
                Assert.False(disabled.DoorAvailable);
                page.PressGoonRow(card.Row);
                Assert.Null(GameWindow.OpenForTests(GameWindow.GoonId));
            });
        }
        finally
        {
            GameWindow.CloseAllForPanic();
            window.Close();
            ConditioningControlPanel.CoreSettings.Current.OfflineMode = oldOffline;
            GameWindow.Server = oldServer;
            try { System.IO.Directory.Delete(root, true); } catch { }
        }
    });

    [Fact]
    public void HostGoonButton_DefaultSeamLaunchesGoonWithAutoHost() => Run(() =>
    {
        var root = System.IO.Directory.CreateTempSubdirectory("lobby-goon-host-").FullName;
        using var server = new WebAssetServer(root);
        var oldServer = GameWindow.Server;
        var oldOffline = ConditioningControlPanel.CoreSettings.Current.OfflineMode;
        var oldPremium = ConditioningControlPanel.CoreEntitlement.HasPremiumProvider;
        GameWindow.Server = () => server;
        ConditioningControlPanel.CoreSettings.Current.OfflineMode = false;
        ConditioningControlPanel.CoreEntitlement.HasPremiumProvider = () => true;
        var shell = new MainShellWindow();
        var page = shell.FindControl<AvailableSubjectsTabView>("AvailableSubjectsTab")!;
        page.CreateLobby = () => PollWith();
        page.ReadGates = () => LobbyGates.From(true, true, true);
        shell.Show();
        try
        {
            shell.ShowTab("availablesubjects");
            Dispatcher.UIThread.RunJobs();
            var hostBtn = page.FindControl<Button>("BtnHostGoon")!;
            Assert.True(hostBtn.IsEnabled);
            hostBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var goon = GameWindow.OpenForTests(GameWindow.GoonId);
            Assert.NotNull(goon);
            var frames = new List<Newtonsoft.Json.Linq.JObject>();
            goon!.Posted += json => frames.Add(Newtonsoft.Json.Linq.JObject.Parse(json));
            goon.HandleMessage("{\"type\":\"ready\"}");
            var init = Assert.Single(frames, f => (string?)f["type"] == "init");
            Assert.True((bool?)init["autoHost"]);
            Assert.Equal("", (string?)init["joinCode"]);
            goon.Close();
        }
        finally
        {
            GameWindow.CloseAllForPanic();
            foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
            shell.Close();
            ConditioningControlPanel.CoreEntitlement.HasPremiumProvider = oldPremium;
            ConditioningControlPanel.CoreSettings.Current.OfflineMode = oldOffline;
            GameWindow.Server = oldServer;
            try { System.IO.Directory.Delete(root, true); } catch { }
        }
    });

    [Fact]
    public void OpenGoonRow_ForwardsJoinCodeAndSkipsUnjoinableRows() => Run(() =>
    {
        var joined = new List<string>();
        WithGoonJoin(joined.Add, () =>
        {
        var table = new OpenTable("ABCD12", "GoonHost", 5, null, false, null, true, 45, true, 12);
        var page = new AvailableSubjectsTabView
        {
            CreateLobby = () => PollWith(table),
            IsVisible = false,
        };
        page.ReadGates = () => LobbyGates.From(true, false, false);
        var window = new Window { Width = 1000, Height = 700, Content = page };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            page.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var button = RowJoinButton(page);
            Assert.True(button.IsEnabled);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("ABCD12", Assert.Single(joined));

            page.PressGoonRow(new LobbyRow { Game = LobbyGame.Goon, State = LobbyRowState.Playing, Key = "ABCD12", HostName = "GoonHost" });
            page.PressGoonRow(new LobbyRow { Game = LobbyGame.Goon, State = LobbyRowState.Open, Key = "", HostName = "GoonHost" });
            page.PressGoonRow(new LobbyRow { Game = LobbyGame.Chess, State = LobbyRowState.Open, Key = "p_1", HostName = "ChessHost" });
            Assert.Single(joined);
        }
        finally { window.Close(); }
        });
    });

    [Fact]
    public void OpenGoonRow_SignedOutAndGateDeniedOpenSignInWithoutLaunching() => Run(() =>
    {
        var joined = new List<string>();
        WithGoonJoin(joined.Add, () =>
        {
        var shell = new MainShellWindow();
        var page = shell.FindControl<AvailableSubjectsTabView>("AvailableSubjectsTab")!;
        var row = new LobbyRow { Game = LobbyGame.Goon, State = LobbyRowState.Open, Key = "XY98ZT", HostName = "Host" };
        page.CreateLobby = () => PollWith();
        shell.Show();
        try
        {
            shell.ShowTab("availablesubjects");
            Dispatcher.UIThread.RunJobs();

            page.ReadGates = () => LobbyGates.From(false, false, false);
            page.PaintSnapshot(new LobbySnapshot(new[] { row }, Array.Empty<LobbyRow>(), Array.Empty<LobbyRow>(), true), page.ReadGates());
            shell.UpdateLayout();

            var button = RowJoinButton(page);
            Assert.True(button.IsEnabled);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(shell.OwnedWindows, w => w is LoginDialog);
            Assert.Empty(joined);

            foreach (var w in shell.OwnedWindows.ToArray()) w.Close();

            page.ReadGates = () => new LobbyGates(SignedIn: true, ChessHost: true, ChessJoin: true,
                GoonHost: false, GoonJoin: false, RemoteHost: false, RemoteJoin: true);
            page.PaintSnapshot(new LobbySnapshot(new[] { row }, Array.Empty<LobbyRow>(), Array.Empty<LobbyRow>(), true), page.ReadGates());
            shell.UpdateLayout();

            button = RowJoinButton(page);
            Assert.True(button.IsEnabled);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(shell.OwnedWindows, w => w is LoginDialog);
            Assert.Empty(joined);
        }
        finally
        {
            foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
            shell.Close();
        }
        });
    });

    private static void Run(Action body) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register).UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
        body();
        Dispatcher.UIThread.RunJobs();
    });
}
