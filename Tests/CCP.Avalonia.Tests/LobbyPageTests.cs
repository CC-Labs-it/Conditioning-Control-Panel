using System;
using System.Linq;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.GoonGame;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Lobby;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class LobbyPageTests
{
    private static T Named<T>(Control parent, string name) where T : Control =>
        parent is MainShellWindow shell ? shell.FindControl<T>(name)! : parent.FindControl<T>(name)!;

    [Fact]
    public void EmptyLobbyHasNoFabricatedRowsAndNarrowButtonsSwitchColumns() => Run(() =>
    {
        var page = new AvailableSubjectsTabView();
        Assert.Empty(Named<ItemsControl>(page, "AvailableSubjectsList").Items);
        Assert.Equal(Loc.Get("lobby_signed_out"), Named<TextBlock>(page, "TxtLobbyEmpty").Text);
        page.SetNarrow(true);
        Assert.True(Named<StackPanel>(page, "LobbyTabStrip").IsVisible);
        Named<Button>(page, "TabFriends").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(2, page.SelectedColumn);
        Assert.False(Named<Border>(page, "LobbyOpenColumn").IsVisible);
        Assert.True(Named<Border>(page, "LobbyFriendsSection").IsVisible);
        Assert.Equal(3, Grid.GetColumnSpan(Named<Border>(page, "LobbyFriendsSection")));
        page.SetNarrow(false);
        foreach (var (name, index) in new[] { ("LobbyOpenColumn", 0), ("LobbyPlayingSection", 1), ("LobbyFriendsSection", 2) })
        {
            var column = Named<Border>(page, name);
            Assert.True(column.IsVisible);
            Assert.Equal(index, Grid.GetColumn(column));
            Assert.Equal(1, Grid.GetColumnSpan(column));
        }
        Assert.Equal(0.6, Named<Button>(page, "TabOpen").Opacity);
        Assert.Equal(1, Named<Button>(page, "TabFriends").Opacity);
    });

    [Fact]
    public void EveryLobbyPillHasATemplateAndDrawsAtANonZeroSize() => Run(() =>
    {
        var page = new AvailableSubjectsTabView();
        var window = new Window { Width = 900, Height = 700, Content = page };
        window.Show();
        try
        {
            page.SetNarrow(true);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var names = new[] { "BtnHostChess", "BtnHostGoon", "BtnBecomeASubject", "TabOpen", "TabPlaying", "TabFriends", "BtnEmptyHostChess", "BtnEmptyHostGoon" };
            foreach (var name in names)
            {
                var pill = Named<Button>(page, name);
                Assert.True(pill.Template is not null, name + " has no Template");
                Assert.True(pill.Bounds.Width > 0 && pill.Bounds.Height > 0, name + " has zero size " + pill.Bounds);
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void LobbyPillShowsGlassSheenAndPressTravel() => Run(() =>
    {
        var page = new AvailableSubjectsTabView();
        var window = new Window { Width = 900, Height = 700, Content = page };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            page.SetNarrow(true);
            window.UpdateLayout();
            HeadlessInput.RenderLiveTree(window);
            var pill = Named<Button>(page, "TabOpen");
            var parts = pill.GetVisualDescendants().OfType<Control>().ToList();
            var face = parts.OfType<Border>().Single(x => x.Name == "bd");
            var sheen = parts.OfType<Border>().Single(x => x.Name == "sheen");
            var root = parts.OfType<Grid>().Single(x => x.Name == "pillRoot");
            Assert.IsAssignableFrom<ILinearGradientBrush>(face.Background);
            Assert.IsAssignableFrom<ILinearGradientBrush>(face.BorderBrush);
            Assert.Equal(0, sheen.Opacity);
            var at = pill.TranslatePoint(new Point(pill.Bounds.Width / 2, pill.Bounds.Height / 2), window)!.Value;
            window.MouseMove(at);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, sheen.Opacity);
            window.MouseDown(at, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, Assert.IsType<TranslateTransform>(root.RenderTransform).Y);
            window.MouseMove(new Point(1, 1), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(1, 1), MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, sheen.Opacity);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void LobbyCardHoverShowsSheenAndPinkRim() => Run(() =>
    {
        var page = new AvailableSubjectsTabView();
        var window = new Window { Width = 900, Height = 700, Content = page };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            page.PaintSnapshot(new LobbySnapshot(new[] { new LobbyRow { Game = LobbyGame.Race, Key = "aaaaaaaaaaaa", HostName = "Host" } }, Array.Empty<LobbyRow>(), Array.Empty<LobbyRow>(), true), LobbyGates.From(true, false, false));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            HeadlessInput.RenderLiveTree(window);
            var item = Named<ItemsControl>(page, "AvailableSubjectsList").ContainerFromIndex(0)!;
            var card = item.GetVisualDescendants().OfType<Border>().Single(x => x.Classes.Contains("card"));
            var sheen = item.GetVisualDescendants().OfType<Rectangle>().Single(x => Equals(x.Tag, "lobby-sheen"));
            Assert.Equal(0, sheen.Opacity);
            var at = card.TranslatePoint(new Point(15, 15), window)!.Value;
            window.MouseMove(at);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, sheen.Opacity);
            Assert.Equal(Color.Parse("#66FF8CC0"), Assert.IsAssignableFrom<ISolidColorBrush>(card.BorderBrush).Color);
            window.MouseMove(new Point(1, 1));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, sheen.Opacity);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void LobbyRowTitleUsesFredokaAtFifteen() => Run(() =>
    {
        var page = new AvailableSubjectsTabView();
        var row = new LobbyRow { Game = LobbyGame.Race, Key = "aaaaaaaaaaaa", HostName = "Host" };
        var window = new Window { Width = 900, Height = 700, Content = page };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            page.PaintSnapshot(new LobbySnapshot(new[] { row }, Array.Empty<LobbyRow>(), Array.Empty<LobbyRow>(), true), LobbyGates.From(true, false, false));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var card = Named<ItemsControl>(page, "AvailableSubjectsList").ContainerFromIndex(0)!;
            var title = card.GetVisualDescendants().OfType<TextBlock>().First(x => x.Text == ((LobbyCardView)card.DataContext!).Title);
            Assert.Equal(15, title.FontSize);
            Assert.Contains("Fredoka", title.FontFamily.Name);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void SnapshotPaintsAllThreeListsCountsErrorsAndRemoteGate() => Run(() =>
    {
        var page = new AvailableSubjectsTabView();
        var open = new LobbyRow { Game = LobbyGame.Remote, Key = "r", HostName = "Remote", RemoteTier = "light" };
        var playing = new LobbyRow { Game = LobbyGame.Chess, State = LobbyRowState.Playing, HostName = "A", OpponentName = "B", InitialMs = 300000 };
        var friend = open with { Key = "friend", Friend = true };
        page.PaintSnapshot(new LobbySnapshot(new[] { open }, new[] { playing }, new[] { friend }, true), LobbyGates.From(true, false, false), true);
        Assert.Equal("1", Named<TextBlock>(page, "LobbyOpenCount").Text);
        Assert.Equal("1", Named<TextBlock>(page, "LobbyPlayingCount").Text);
        Assert.Equal("1", Named<TextBlock>(page, "LobbyFriendsCount").Text);
        Assert.Equal(Loc.GetF("lobby_open_count", 2), Named<TextBlock>(page, "TxtLobbyCount").Text);
        Assert.False(Named<Border>(page, "AvailableSubjectsEmptyPanel").IsVisible);
        Assert.True(Named<Border>(page, "AvailableSubjectsErrorPanel").IsVisible);
        Assert.True(Named<TextBlock>(page, "TxtBecomeASubjectSubtitle").IsVisible);
        var row = Assert.IsType<LobbyCardView>(Named<ItemsControl>(page, "LobbyPlayingList").Items.Single());
        Assert.Equal("A vs B", row.Title);
        Assert.False(row.HasButton);
        Assert.Contains("5+0", row.Line);
        Assert.True(Assert.IsType<LobbyCardView>(Named<ItemsControl>(page, "LobbyFriendsList").Items.Single()).Friend);
    });

    [Fact]
    public void EntitlementEventRepaintsHostLocksAndSignOutClearsRoster() => Run(() =>
    {
        var shell = new MainShellWindow();
        try
        {
            var page = Named<AvailableSubjectsTabView>(shell, "AvailableSubjectsTab");
            page.ReadGates = () => LobbyGates.From(true, false, false);
            page.PaintSnapshot(new LobbySnapshot(new[] { new LobbyRow { Key = "r", HostName = "Subject" } },
                Array.Empty<LobbyRow>(), Array.Empty<LobbyRow>(), true), page.ReadGates());
            Assert.True(Named<Control>(page, "GoonHostLock").IsVisible);
            page.ReadGates = () => LobbyGates.From(true, true, true);
            shell.RefreshEntitlementVeils();
            Assert.False(Named<Control>(page, "GoonHostLock").IsVisible);
            page.ReadGates = () => LobbyGates.From(false, false, false);
            shell.RefreshEntitlementVeils();
            Assert.Empty(Named<ItemsControl>(page, "AvailableSubjectsList").Items);
        }
        finally { shell.Close(); }
    });
    [Fact]
    public void SignedOutChessRowAsksForSignIn() => Run(() =>
    {
        var shell = new MainShellWindow();
        shell.Show();
        var page = Named<AvailableSubjectsTabView>(shell, "AvailableSubjectsTab");
        page.ReadGates = () => LobbyGates.From(false, false, false);
        var button = new Button { DataContext = new LobbyCardView(new LobbyRow { Game = LobbyGame.Chess, Key = "p_table" }, page.ReadGates()) };
        try
        {
            typeof(AvailableSubjectsTabView).GetMethod("BtnLobbyRow_Click", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(page, new object[] { button, new RoutedEventArgs(Button.ClickEvent) });
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(shell.OwnedWindows, w => w is LoginDialog);
        }
        finally { foreach (var w in shell.OwnedWindows.ToArray()) w.Close(); shell.Close(); }
    });
    private sealed class LobbyTimer : IUiTimer
    {
        public TimeSpan Interval { get; set; }
        public event EventHandler? Tick { add { } remove { } }
        public bool Running;
        public int Starts;
        public void Start() { Running = true; Starts++; }
        public void Stop() => Running = false;
        public void OnUiThread(Action action) => action();
    }
    [Fact]
    public void OpeningHidingAndDetachingTabOwnsDiscoveryLeaseAndPaintsRealSnapshot() => Run(() =>
    {
        var timer = new LobbyTimer();
        var calls = 0;
        var service = new LobbyPoll(timer, () => true, () => Array.Empty<Friend>(),
            () => { calls++; return Task.FromResult(new PbpLobbyReply(new[] { new PbpOpenSeat("p_table", "Live", 300000, 0, 0) }, Array.Empty<PbpPlayingGame>(), true)); },
            () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((System.Collections.Generic.IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)));
        var page = new AvailableSubjectsTabView { CreateLobby = () => service, IsVisible = false };
        page.ReadGates = () => LobbyGates.From(true, false, false);
        var window = new Window { Content = page };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.False(timer.Running);
            page.IsVisible = true;
            Assert.True(timer.Running);
            Assert.Equal("Live", Assert.IsType<LobbyCardView>(Named<ItemsControl>(page, "AvailableSubjectsList").Items.Single()).Title);
            Assert.Equal(1, calls);
            page.IsVisible = false; Assert.False(timer.Running);
            page.IsVisible = true; Assert.Equal(2, calls);
            window.Content = null; Assert.False(timer.Running);
        }
        finally { window.Close(); }
    });
    [Fact]
    public void ReopeningTheTabAfterAFailedRoundKeepsTheErrorPanel() => Run(() =>
    {
        var timer = new LobbyTimer();
        var service = new LobbyPoll(timer, () => true, () => Array.Empty<Friend>(),
            () => Task.FromResult(new PbpLobbyReply(Array.Empty<PbpOpenSeat>(), Array.Empty<PbpPlayingGame>(), false)),
            () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((System.Collections.Generic.IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), false)));
        var page = new AvailableSubjectsTabView { CreateLobby = () => service, IsVisible = false };
        page.ReadGates = () => LobbyGates.From(true, false, false);
        var window = new Window { Content = page };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            page.IsVisible = true;
            Assert.False(service.LastRoundOk);
            page.Repaint(); // tier change / reopen path: repaints without a new round
            Assert.True(Named<Border>(page, "AvailableSubjectsErrorPanel").IsVisible);
        }
        finally { window.Close(); }
    });
    [Fact]
    public void RaceRowsComeFromTheSharedPollAndJoinOnlyAValidRoomWhenSignedIn() => Run(() =>
    {
        var timer = new LobbyTimer();
        var service = new LobbyPoll(timer, () => true, () => Array.Empty<Friend>(),
            () => Task.FromResult(new PbpLobbyReply(new[] { new PbpOpenSeat("p_table", "Live", 300000, 0, 0) }, Array.Empty<PbpPlayingGame>(), true)),
            () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((System.Collections.Generic.IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)),
            () => Task.FromResult(new RaceOpenReply(new[] { new RaceOpenRoom("abcdefghijkl", "keep", "Host", 8, 2, 3, false, null, false) }, true)));
        string? joined = null;
        var page = new AvailableSubjectsTabView { CreateLobby = () => service, IsVisible = false, OpenRace = room => joined = room };
        page.ReadGates = () => LobbyGates.From(true, false, false);
        var window = new Window { Content = page };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            page.IsVisible = true;
            var cards = Named<ItemsControl>(page, "AvailableSubjectsList").Items.Cast<LobbyCardView>().ToList();
            Assert.Contains(cards, c => c.Row.Game == LobbyGame.Chess);
            var race = Assert.Single(cards, c => c.Row.Game == LobbyGame.Race);
            Assert.True(race.DoorAvailable);
            Assert.Contains("The Keep", race.Line);
            var button = new Button { DataContext = race };
            typeof(AvailableSubjectsTabView).GetMethod("BtnLobbyRow_Click", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(page, new object[] { button, new RoutedEventArgs(Button.ClickEvent) });
            Assert.Equal("abcdefghijkl", joined);
            joined = null;
            page.PressRaceRow(race.Row with { Key = "bad" });
            page.ReadGates = () => LobbyGates.From(false, false, false);
            page.PressRaceRow(race.Row);
            Assert.Null(joined);
        }
        finally { window.Close(); }
    });
    // Restack b212 (#4056): WPF MainWindow.Lobby.cs:243-271 and MainWindow.RemoteControl.cs:499-512.
    [Fact]
    public void RemoteJoinClaimsOnceOpensTheSessionAndRefreshesTheRoster() => Run(() =>
    {
        var timer = new LobbyTimer();
        int rounds = 0, claims = 0;
        string? subject = null, opened = null;
        var pending = new TaskCompletionSource<(RemoteClaimStatus, string?)>();
        var service = new LobbyPoll(timer, () => true, () => Array.Empty<Friend>(),
            () => { rounds++; return Task.FromResult(PbpLobbyReply.Empty); },
            () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((System.Collections.Generic.IReadOnlyList<RemoteSeat>)new[] { new RemoteSeat("u_subject", "Sub", 3, "light", Array.Empty<string>(), false) }, true)));
        var page = new AvailableSubjectsTabView { CreateLobby = () => service, IsVisible = false };
        page.ReadGates = () => LobbyGates.From(true, false, false);
        page.ClaimRemoteSubject = id => { claims++; subject = id; return pending.Task; };
        page.OpenClaimUrl = url => { opened = url; return true; };
        var window = new Window { Width = 1000, Height = 700, Content = page };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            page.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            var card = Assert.Single(Named<ItemsControl>(page, "AvailableSubjectsList").Items.Cast<LobbyCardView>(), c => c.Row.Game == LobbyGame.Remote);
            Assert.True(card.DoorAvailable);
            var button = new Button { DataContext = card };
            var press = page.PressRemoteRow(card, button);
            Assert.False(button.IsEnabled);
            Assert.Equal(1, claims); Assert.Equal("u_subject", subject); Assert.Null(opened);
            var before = rounds;
            pending.SetResult((RemoteClaimStatus.Success, "https://example.test/#pin"));
            Dispatcher.UIThread.RunJobs();
            Assert.True(press.IsCompleted);
            Assert.Equal("https://example.test/#pin", opened);
            Assert.True(button.IsEnabled);
            Assert.True(rounds > before);
        }
        finally { window.Close(); }
    });
    [Fact]
    public void RemoteJoinAsksForSignInFirstAndAConflictRefreshesWithoutOpening() => Run(() =>
    {
        var timer = new LobbyTimer();
        int rounds = 0, claims = 0, opens = 0;
        var service = new LobbyPoll(timer, () => true, () => Array.Empty<Friend>(),
            () => { rounds++; return Task.FromResult(PbpLobbyReply.Empty); },
            () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((System.Collections.Generic.IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)));
        bool signedIn = false;
        var page = new AvailableSubjectsTabView { CreateLobby = () => service };
        page.ReadGates = () => LobbyGates.From(signedIn, false, false);
        page.ClaimRemoteSubject = _ => { claims++; return Task.FromResult((RemoteClaimStatus.Conflict, (string?)null)); };
        page.OpenClaimUrl = _ => { opens++; return true; };
        var window = new Window { Width = 1000, Height = 700, Content = page };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var card = new LobbyCardView(new LobbyRow { Game = LobbyGame.Remote, State = LobbyRowState.Open, Key = "u_subject", HostName = "Sub" }, LobbyGates.From(true, false, false));
            var button = new Button { DataContext = card };
            Assert.True(page.PressRemoteRow(card, button).IsCompleted);
            Assert.Equal(0, claims);
            signedIn = true;
            var before = rounds;
            Assert.True(page.PressRemoteRow(card, button).IsCompleted);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, claims); Assert.Equal(0, opens);
            Assert.True(button.IsEnabled);
            Assert.True(rounds > before);
            page.ClaimRemoteSubject = _ => { claims++; return Task.FromResult((RemoteClaimStatus.Error, (string?)null)); };
            before = rounds;
            _ = page.PressRemoteRow(card, button);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, claims); Assert.Equal(0, opens); Assert.Equal(before, rounds);
        }
        finally { window.Close(); }
    });
    [Fact]
    public void HostLocksFollowTheirOwnGates() => Run(() =>
    {
        var page = new AvailableSubjectsTabView();
        foreach (var signedIn in new[] { false, true })
        foreach (var premium in new[] { false, true })
        {
            var gates = LobbyGates.From(signedIn, premium, premium);
            page.PaintSnapshot(LobbySnapshot.Empty, gates);
            foreach (var game in new[] { LobbyGame.Chess, LobbyGame.Goon, LobbyGame.Remote })
            {
                var name = game.ToString();
                Assert.Equal(!gates.CanHost(game), Named<Control>(page, name + "HostLock").IsVisible);
                Assert.Equal(gates.CanHost(game) ? 1 : 0.7,
                    Named<Button>(page, game == LobbyGame.Remote ? "BtnBecomeASubject" : "BtnHost" + name).Opacity);
            }
        }
    });
    [Fact]
    public void ShowingTheTabAgainRedrawsSignInGateAndLanguage() => Run(() =>
    {
        var page = new AvailableSubjectsTabView();
        page.ReadGates = () => LobbyGates.From(false, false, false);
        page.IsVisible = false;
        page.IsVisible = true;
        Assert.Equal(Loc.Get("lobby_signed_out"), Named<TextBlock>(page, "TxtLobbyEmpty").Text);
        page.IsVisible = false;
        page.ReadGates = () => LobbyGates.From(true, false, false);
        try
        {
            LocalizationManager.Instance.SetLanguage("de");
            page.IsVisible = true;
            Assert.Equal(Loc.Get("lobby_empty_open"), Named<TextBlock>(page, "TxtLobbyEmpty").Text);
            Assert.True(Named<TextBlock>(page, "TxtBecomeASubjectSubtitle").IsVisible);
            Assert.Equal(Loc.Get("lobby_list_open") + "  0", Named<Button>(page, "TabOpen").Content);
        }
        finally { LocalizationManager.Instance.SetLanguage("en"); }
    });

    [Theory]
    [InlineData("BtnBecomeASubject")]
    [InlineData("BtnHostChess")]
    [InlineData("BtnEmptyHostChess")]
    [InlineData("BtnHostGoon")]
    [InlineData("BtnEmptyHostGoon")]
    public void SignedOutHostButtonOpensSignIn(string button) => Run(() => WithGoonRegistered(() =>
    {
        var shell = new MainShellWindow();
        shell.Show();
        try
        {
            var page = Named<AvailableSubjectsTabView>(shell, "AvailableSubjectsTab");
            page.ReadGates = () => LobbyGates.From(false, false, false);
            shell.ShowTab("availablesubjects");
            Named<Button>(page, button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(shell.OwnedWindows, w => w is LoginDialog);
            Assert.True(page.IsVisible);
        }
        finally
        {
            foreach (var child in shell.OwnedWindows.ToArray()) child.Close();
            shell.Close();
        }
    }));

    [Theory]
    [InlineData("BtnHostGoon")]
    [InlineData("BtnEmptyHostGoon")]
    public void GoonHostButtonsStayClosedUntilGoonIsRegistered(string button) => Run(() =>
    {
        var hadGoon = GameWindow.Games.Remove("goon", out var previous);
        var shell = new MainShellWindow();
        try { Assert.False(Named<Button>(Named<AvailableSubjectsTabView>(shell, "AvailableSubjectsTab"), button).IsEnabled); }
        finally
        {
            shell.Close();
            if (hadGoon) GameWindow.Games["goon"] = previous!;
        }
    });

    private static void WithGoonRegistered(Action body)
    {
        var hadGoon = GameWindow.Games.TryGetValue("goon", out var previous);
        GameWindow.Games["goon"] = new("goon", "launcher_game_goon_title", "");
        try { body(); }
        finally
        {
            if (hadGoon) GameWindow.Games["goon"] = previous!;
            else GameWindow.Games.Remove("goon");
        }
    }

    [Theory]
    [InlineData("BtnHostGoon")]
    [InlineData("BtnEmptyHostGoon")]
    public void GoonHostButtonsRequireSignInThenPremiumBeforeLaunching(string button) => Run(() => WithGoonRegistered(() =>
    {
        var premium = CoreEntitlement.HasPremiumProvider;
        var free = CoreEntitlement.IsFreeTodayProvider;
        var refusal = CoreEntitlement.ShowDeniedHandler;
        var launch = PlayTabView.LaunchGame;
        var launched = new System.Collections.Generic.List<string>();
        var denied = new System.Collections.Generic.List<ConditioningControlPanel.Services.TierVerdict>();
        var shell = new MainShellWindow();
        shell.Show();
        try
        {
            var page = Named<AvailableSubjectsTabView>(shell, "AvailableSubjectsTab");
            page.ReadGates = () => LobbyGates.From(false, false, false);
            CoreEntitlement.HasPremiumProvider = () => false;
            CoreEntitlement.IsFreeTodayProvider = _ => true;
            CoreEntitlement.ShowDeniedHandler = v => denied.Add(v);
            PlayTabView.LaunchGame = launched.Add;
            shell.ShowTab("availablesubjects");
            var pill = Named<Button>(page, button);
            Assert.True(pill.IsEnabled);

            pill.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(shell.OwnedWindows, w => w is LoginDialog);
            Assert.Empty(denied);
            Assert.Empty(launched);
            foreach (var child in shell.OwnedWindows.ToArray()) child.Close();

            page.ReadGates = () => LobbyGates.From(true, false, false);
            pill.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var verdict = Assert.Single(denied);
            Assert.Equal(Loc.Get("lobby_game_goon"), verdict.Feature);
            Assert.Equal(ConditioningControlPanel.Models.PatreonTier.Level1, verdict.Required);
            Assert.Empty(launched);

            page.ReadGates = () => LobbyGates.From(true, true, true);
            CoreEntitlement.HasPremiumProvider = () => true;
            pill.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(denied);
            Assert.Equal("goon", Assert.Single(launched));

            PlayTabView.LaunchGame = _ => throw new InvalidOperationException("host launch failed");
            pill.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        finally
        {
            foreach (var child in shell.OwnedWindows.ToArray()) child.Close();
            shell.Close();
            CoreEntitlement.HasPremiumProvider = premium;
            CoreEntitlement.IsFreeTodayProvider = free;
            CoreEntitlement.ShowDeniedHandler = refusal;
            PlayTabView.LaunchGame = launch;
        }
    }));

    [Fact]
    public void RemoteHostButtonChecksGateThenOpensConsentPageWithoutStartingSession() => Run(() =>
    {
        var premium = CoreEntitlement.HasPremiumProvider;
        var free = CoreEntitlement.IsFreeTodayProvider;
        var refusal = CoreEntitlement.ShowDeniedHandler;
        var denied = 0;
        var shell = new MainShellWindow();
        shell.Show();
        try
        {
            var page = Named<AvailableSubjectsTabView>(shell, "AvailableSubjectsTab");
            page.ReadGates = () => LobbyGates.From(true, false, false);
            CoreEntitlement.HasPremiumProvider = () => false;
            CoreEntitlement.IsFreeTodayProvider = _ => false;
            CoreEntitlement.ShowDeniedHandler = _ => denied++;
            shell.ShowTab("availablesubjects");
            Named<Button>(page, "BtnBecomeASubject").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, denied);
            Assert.True(page.IsVisible);
            CoreEntitlement.IsFreeTodayProvider = key => key == "remote";
            Named<Button>(page, "BtnBecomeASubject").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(Named<RemoteControlTabView>(shell, "RemoteControlTab").IsVisible);
            Assert.False(page.IsVisible);
            Assert.False(Named<CheckBox>(Named<RemoteControlTabView>(shell, "RemoteControlTab"), "ChkRemoteControlEnabled").IsChecked == true);
        }
        finally
        {
            foreach (var child in shell.OwnedWindows.ToArray()) child.Close();
            shell.Close();
            CoreEntitlement.HasPremiumProvider = premium;
            CoreEntitlement.IsFreeTodayProvider = free;
            CoreEntitlement.ShowDeniedHandler = refusal;
        }
    });

    [Fact]
    public void ProductionPageAndShellResolveTheSameAppOwnedService() => Run(() =>
    {
        var shell = new MainShellWindow();
        try
        {
            var page = Named<AvailableSubjectsTabView>(shell, "AvailableSubjectsTab");
            var shared = shell.GetLobby();
            Assert.Same(shared, page.GetLobby());
            LobbyHead.Stop();
            Assert.NotSame(shared, page.GetLobby());
            Assert.Same(page.GetLobby(), shell.GetLobby());
        }
        finally { shell.Close(); LobbyHead.Stop(); }
    });

    // WPF MainWindow.Lobby.cs:38-68,84-102: both consumers lease the same service.
    [Fact]
    public void SharedPageAndRailKeepOneTimerAndReleaseOnlyTheirOwnLeases() => Run(() =>
    {
        var timer = new LobbyTimer();
        var signedIn = true;
        using var service = new LobbyPoll(timer, () => signedIn, () => Array.Empty<Friend>(),
            () => Task.FromResult(new PbpLobbyReply(new[] { new PbpOpenSeat("p_shared", "Shared", 300000, 0, 0) }, Array.Empty<PbpPlayingGame>(), true)),
            () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((System.Collections.Generic.IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)));
        var shell = new MainShellWindow { GetLobby = () => service };
        var page = Named<AvailableSubjectsTabView>(shell, "AvailableSubjectsTab");
        page.GetLobby = () => service;
        page.ReadGates = () => LobbyGates.From(signedIn, false, false);
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(timer.Running); // badge runs while a different tab is selected
            Assert.Equal(1, timer.Starts);
            Assert.Equal(1, ConditioningControlPanel.Services.UI.NavBadges.Get(ConditioningControlPanel.Services.UI.NavSections.Social));
            shell.ShowTab("availablesubjects");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Shared", Assert.IsType<LobbyCardView>(Named<ItemsControl>(page, "AvailableSubjectsList").Items.Single()).Title);
            Assert.Equal(1, timer.Starts); // page did not create a second timer
            shell.WindowState = WindowState.Minimized;
            Assert.True(timer.Running); // page still owns its independent lease, as in WPF
            shell.ShowTab("settings");
            Assert.False(timer.Running);
            shell.WindowState = WindowState.Normal;
            Assert.True(timer.Running);
            Assert.Equal(2, timer.Starts);
            shell.Hide();
            Assert.False(timer.Running);
            shell.Show();
            Assert.True(timer.Running);
            signedIn = false;
            service.RefreshAsync().GetAwaiter().GetResult();
            Assert.Equal(0, ConditioningControlPanel.Services.UI.NavBadges.Get(ConditioningControlPanel.Services.UI.NavSections.Social));
            shell.Close();
            Assert.False(timer.Running);
            ConditioningControlPanel.Services.UI.NavBadges.Set(ConditioningControlPanel.Services.UI.NavSections.Social, 7);
            service.RefreshAsync().GetAwaiter().GetResult();
            Assert.Equal(7, ConditioningControlPanel.Services.UI.NavBadges.Get(ConditioningControlPanel.Services.UI.NavSections.Social)); // closed shell unsubscribed
        }
        finally
        {
            shell.Close();
            ConditioningControlPanel.Services.UI.NavBadges.Set(ConditioningControlPanel.Services.UI.NavSections.Social, 0);
        }
    });

    // WPF MainWindow.Lobby.cs:98: the rail badge is set from Lobby.Changed; here it is set on the UI thread
    // even when a poll's timer hands Changed over on a worker thread.
    [Fact]
    public void RailBadgeIsSetOnTheUiThreadWhenChangedArrivesOffThread() => Run(() =>
    {
        var seats = 1;
        using var service = new LobbyPoll(new LobbyTimer(), () => true, () => Array.Empty<Friend>(),
            () => Task.FromResult(new PbpLobbyReply(Enumerable.Range(0, seats)
                .Select(i => new PbpOpenSeat("p_bg" + i, "Bg" + i, 300000, 0, 0)).ToArray(), Array.Empty<PbpPlayingGame>(), true)),
            () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((System.Collections.Generic.IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)));
        var shell = new MainShellWindow { GetLobby = () => service };
        Named<AvailableSubjectsTabView>(shell, "AvailableSubjectsTab").GetLobby = () => service;
        var offThread = 0;
        void Watch(string section, int _) { if (section == ConditioningControlPanel.Services.UI.NavSections.Social && !Dispatcher.UIThread.CheckAccess()) offThread++; }
        ConditioningControlPanel.Services.UI.NavBadges.Changed += Watch;
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, ConditioningControlPanel.Services.UI.NavBadges.Get(ConditioningControlPanel.Services.UI.NavSections.Social));
            seats = 3;
            Task.Run(() => service.RefreshAsync()).GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, offThread);
            Assert.Equal(3, ConditioningControlPanel.Services.UI.NavBadges.Get(ConditioningControlPanel.Services.UI.NavSections.Social));
        }
        finally
        {
            ConditioningControlPanel.Services.UI.NavBadges.Changed -= Watch;
            shell.Close();
            ConditioningControlPanel.Services.UI.NavBadges.Set(ConditioningControlPanel.Services.UI.NavSections.Social, 0);
        }
    });

    [Fact]
    public void DetachingSharedPageKeepsRailServiceAliveAndReattachPaintsCachedSnapshot() => Run(() =>
    {
        var timer = new LobbyTimer();
        var pending = new TaskCompletionSource<PbpLobbyReply>();
        var first = true;
        using var service = new LobbyPoll(timer, () => true, () => Array.Empty<Friend>(),
            () => { if (!first) return pending.Task; first = false; return Task.FromResult(new PbpLobbyReply(new[] { new PbpOpenSeat("p_cached", "Cached", 300000, 0, 0) }, Array.Empty<PbpPlayingGame>(), true)); },
            () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((System.Collections.Generic.IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)));
        using var rail = service.Watch();
        var page = new AvailableSubjectsTabView { GetLobby = () => service };
        page.ReadGates = () => LobbyGates.From(true, false, false);
        var window = new Window { Content = page };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Cached", Assert.IsType<LobbyCardView>(Named<ItemsControl>(page, "AvailableSubjectsList").Items.Single()).Title);
            window.Content = null;
            Assert.True(timer.Running); // page must not dispose the app-owned service
            window.Content = page;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Cached", Assert.IsType<LobbyCardView>(Named<ItemsControl>(page, "AvailableSubjectsList").Items.Single()).Title);
            Assert.Equal(1, timer.Starts);
        }
        finally { window.Close(); pending.TrySetResult(PbpLobbyReply.Empty); }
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
