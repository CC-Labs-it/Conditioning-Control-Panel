using System;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using ConditioningControlPanel.Services.Lobby;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.GoonGame;
using Avalonia.Interactivity;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Launcher;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Launcher slice 1: the shell's back-to-client door, the cards this head can open, and
/// the close rule (WPF LauncherHost, decided by Core LauncherRules).</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class LauncherWindowTests
{
    private static void Run(Action<MainShellWindow> body, bool pumpUntilIdle = true)
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var service = new SettingsService();
            CoreSettings.ServiceProvider = () => service;
            // A welcomed, 18+-accepted install: the age gate would exit a panel it finds hidden.
            CoreSettings.Current.Welcomed = true;
            CoreSettings.Current.HasAcceptedAgeVerification = true;
            // Routing tests: motion off, so a hide is not held for the exit beat and the fade (LauncherFxTests cover those).
            CoreSettings.Current.MotionLevel = MotionLevel.Off;
            var (oldIn, oldLab) = (CoreAccount.IsLoggedInProvider, CoreEntitlement.HasLabProvider);
            var shell = new MainShellWindow();
            try
            {
                shell.Show();
                if (pumpUntilIdle) Dispatcher.UIThread.RunJobs();
                body(shell);
            }
            finally
            {
                LauncherWindow.Instance?.Close();
                LauncherWindow.Boot = BootDecision.PanelFirst;
                ConditioningControlPanel.Avalonia.Platform.StartupLadder.ResetForTests();
                LockdownService.Current = null;
                ConditioningControlPanel.Services.UI.NavBadges.ResetForTests();
                (CoreAccount.IsLoggedInProvider, CoreEntitlement.HasLabProvider) = (oldIn, oldLab);
                shell.Close();
                CoreSettings.ServiceProvider = null;
            }
        });
    }

    [Fact]
    public void GoonTileAppearsOnlyWhenItsGameIsRegistered() => Run(shell =>
    {
        var games = ConditioningControlPanel.Avalonia.Views.Games.GameWindow.Games;
        var had = games.Remove("goon", out var old);
        try
        {
            var card = LauncherCards.Find("goon")!;
            Assert.False(LauncherWindow.Available(card));
            games["goon"] = new("goon", "launcher_game_goon_title", "goon/index.html");
            Assert.True(LauncherWindow.Available(card));
        }
        finally
        {
            games.Remove("goon");
            if (had) games["goon"] = old!;
        }
    });

    [Fact]
    public void GoonTile_ShowsOpenTablesBadge_HiddenAtZero() => Run(shell =>
    {
        var games = ConditioningControlPanel.Avalonia.Views.Games.GameWindow.Games;
        var had = games.Remove("goon", out var old);
        var (oldFetch, oldNow) = (GoonOpenTables.Fetch, GoonOpenTables.UtcNow);
        var clock = DateTime.UtcNow.AddHours(1);
        var reply = OpenTablesReply.Empty;
        try
        {
            GoonOpenTables.ResetForTests();
            games["goon"] = new("goon", "launcher_game_goon_title", "goon/index.html");
            CoreAccount.IsLoggedInProvider = () => true;
            GoonOpenTables.UtcNow = () => clock;
            GoonOpenTables.Fetch = _ => Task.FromResult(reply);
            LauncherWindow.BackToLauncher(shell);
            shell.StepLauncherFade(1);
            Dispatcher.UIThread.RunJobs();
            var w = Seat(LauncherWindow.Instance!);
            Border Badge() => w.FindControl<UniformGrid>("GamesGrid")!.GetVisualDescendants().OfType<Border>()
                .Single(b => Equals(b.Tag, "launcher-open-tables"));
            void Refresh(int n)
            {
                reply = new(true, true, Enumerable.Range(0, n).Select(i => new OpenTable("T" + i, "n", 1, null, false, null, false, 0, false, 0)).ToArray(), null);
                clock = clock.AddMinutes(1);
                RefreshTablesNow();
                Dispatcher.UIThread.RunJobs();
            }
            Refresh(2);
            Assert.True(Badge().IsVisible);
            Assert.Equal(Loc.GetF("launcher_goon_open", 2), ((TextBlock)Badge().Child!).Text);
            Refresh(0);
            Assert.False(Badge().IsVisible);
        }
        finally
        {
            (GoonOpenTables.Fetch, GoonOpenTables.UtcNow) = (oldFetch, oldNow);
            GoonOpenTables.ResetForTests();
            games.Remove("goon");
            if (had) games["goon"] = old!;
        }
    });

    // WPF LauncherWindow.OpenTables.cs:36-55, 92-101: the badge is built visible, so a count already known when the tiles
    // are built shows at once with its tile; only a badge that appears later staggers in by itself.
    [Fact]
    public void GoonTile_KnownCountArrivesWithItsTile_LaterOneStaggersIn() => Run(shell =>
    {
        var games = ConditioningControlPanel.Avalonia.Views.Games.GameWindow.Games;
        var had = games.Remove("goon", out var old);
        var (oldFetch, oldNow) = (GoonOpenTables.Fetch, GoonOpenTables.UtcNow);
        var clock = DateTime.UtcNow.AddHours(1);
        OpenTablesReply Tables(int n) => new(true, true, Enumerable.Range(0, n).Select(i => new OpenTable("T" + i, "n", 1, null, false, null, false, 0, false, 0)).ToArray(), null);
        var reply = Tables(3);
        try
        {
            GoonOpenTables.ResetForTests();
            CoreSettings.Current.MotionLevel = MotionLevel.Full;
            games["goon"] = new("goon", "launcher_game_goon_title", "goon/index.html");
            CoreAccount.IsLoggedInProvider = () => true;
            GoonOpenTables.UtcNow = () => clock;
            GoonOpenTables.Fetch = _ => Task.FromResult(reply);
            RefreshTablesNow();
            LauncherWindow.BackToLauncher(shell);
            shell.StepLauncherFade(1);
            Dispatcher.UIThread.RunJobs();
            var w = Seat(LauncherWindow.Instance!);
            Border Badge() => w.FindControl<UniformGrid>("GamesGrid")!.GetVisualDescendants().OfType<Border>()
                .Single(b => Equals(b.Tag, "launcher-open-tables"));
            Assert.True(Badge().IsVisible);
            Assert.Null(Badge().Transitions);
            Assert.Equal(1, Badge().Opacity);
            void Refresh(int n)
            {
                reply = Tables(n);
                clock = clock.AddMinutes(1);
                RefreshTablesNow();
                Dispatcher.UIThread.RunJobs();
            }
            Refresh(0);
            Assert.False(Badge().IsVisible);
            Refresh(1);
            Assert.True(Badge().IsVisible);
            Assert.NotNull(Badge().Transitions);   // a badge that appears later staggers in
        }
        finally
        {
            (GoonOpenTables.Fetch, GoonOpenTables.UtcNow) = (oldFetch, oldNow);
            GoonOpenTables.ResetForTests();
            games.Remove("goon");
            if (had) games["goon"] = old!;
        }
    });

    /// <summary>The stub fetch answers at once, so a refresh is already done when it returns. Asserted, never waited on:
    /// blocking the UI thread on a fetch that never answers (one left in flight by another test) hung the Linux shard
    /// for its whole 10 min budget (runs 48553636153 to 48687785736).</summary>
    private static void RefreshTablesNow()
    {
        var refresh = GoonOpenTables.RefreshAsync();
        Assert.True(refresh.IsCompleted, "an open-tables refresh was still in flight");
    }

    private sealed class LobbyTimer : IUiTimer
    {
        public TimeSpan Interval { get; set; }
        public event EventHandler? Tick { add { } remove { } }
        public void Start() { }
        public void Stop() { }
        public void OnUiThread(Action action) => action();
    }

    /// <summary>The lobby drop's rows: a card Border per table (WPF DropRow), then the "Open lobby" button.</summary>
    private static Controls LobbyRows(LauncherWindow w) => w.LobbyDropPanel.Children;
    private static Border LobbyRow(LauncherWindow w, int i) => (Border)LobbyRows(w)[i];
    private static Button LobbyOpenPage(LauncherWindow w) => (Button)LobbyRows(w)[^1];
    private static Button JoinButton(Border row) => (Button)((Grid)row.Child!).Children[2];

    [Fact]
    public void RunLeavesNoSocialBadgeBehind()
    {
        // PaintLobby writes the process-wide NavBadges store and the drop marks it seen;
        // a later shell would otherwise show this test's Social badge on its rail.
        Run(_ =>
        {
            ConditioningControlPanel.Services.UI.NavBadges.Set(ConditioningControlPanel.Services.UI.NavSections.Social, 1);
            ConditioningControlPanel.Services.UI.NavBadges.MarkSeen(ConditioningControlPanel.Services.UI.NavSections.Social);
        });
        Assert.Equal(0, ConditioningControlPanel.Services.UI.NavBadges.Get(ConditioningControlPanel.Services.UI.NavSections.Social));
        Assert.Equal(0, ConditioningControlPanel.Services.UI.NavBadges.Seen(ConditioningControlPanel.Services.UI.NavSections.Social));
    }

    [Fact]
    public void ResizeEdgesReachTheWindowManagerOnlyForLeftPressesOnNormalResizableWindow() => Run(shell =>
    {
        var launcher = new LauncherWindow();
        try
        {
            launcher.Show();
            launcher.UpdateLayout();
            var w = launcher.Bounds.Width;
            var h = launcher.Bounds.Height;
            foreach (var (point, edge) in new[]
            {
                (new Point(2, h / 2), WindowEdge.West), (new Point(w - 2, h / 2), WindowEdge.East),
                (new Point(w / 2, 2), WindowEdge.North), (new Point(w / 2, h - 2), WindowEdge.South),
                (new Point(2, 2), WindowEdge.NorthWest), (new Point(w - 2, 2), WindowEdge.NorthEast),
                (new Point(2, h - 2), WindowEdge.SouthWest), (new Point(w - 2, h - 2), WindowEdge.SouthEast),
            })
            {
                launcher.MouseDown(point, MouseButton.Left);
                launcher.MouseUp(point, MouseButton.Left);
                Assert.Equal(edge, launcher.LastResizeEdge);
            }
            launcher.MouseDown(new Point(2, h / 2), MouseButton.Right);
            launcher.MouseUp(new Point(2, h / 2), MouseButton.Right);
            Assert.Equal(WindowEdge.SouthEast, launcher.LastResizeEdge);
            launcher.CanResize = false;
            launcher.MouseDown(new Point(2, h / 2), MouseButton.Left);
            launcher.MouseUp(new Point(2, h / 2), MouseButton.Left);
            Assert.Equal(WindowEdge.SouthEast, launcher.LastResizeEdge);
            launcher.CanResize = true;
            launcher.WindowState = WindowState.Maximized;
            launcher.MouseDown(new Point(2, h / 2), MouseButton.Left);
            launcher.MouseUp(new Point(2, h / 2), MouseButton.Left);
            Assert.Equal(WindowEdge.SouthEast, launcher.LastResizeEdge);
        }
        finally { launcher.Close(); }
    });

    [Fact]
    public void LobbyChipRefreshesOnShowAndOpensLobby() => Run(shell =>
    {
        var calls = 0;
        var launcher = new LauncherWindow();
        typeof(LauncherWindow).GetField("_panel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(launcher, shell);
        launcher.CreateLobby = () => new LobbyPoll(new LobbyTimer(), () => true, () => Array.Empty<Friend>(),
            () => { calls++; return Task.FromResult(new PbpLobbyReply(new[] { new PbpOpenSeat("p_table", "Host", 300000, 0, 0) }, Array.Empty<PbpPlayingGame>(), true)); },
            () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)));
        try
        {
            launcher.Show();
            Assert.Equal(1, calls);
            Assert.Equal(Loc.GetF("launcher_lobby_open", 1), launcher.FindControl<TextBlock>("LobbyChipText")!.Text);
            Assert.Equal(1, ConditioningControlPanel.Services.UI.NavBadges.Get(ConditioningControlPanel.Services.UI.NavSections.Social));
            launcher.Hide();
            launcher.Show();
            Assert.Equal(2, calls);
            launcher.FindControl<Button>("LobbyChip")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(launcher.IsVisible);
            Assert.True(launcher.LobbyDropPopup.IsOpen);
            Assert.Equal(1, ConditioningControlPanel.Services.UI.NavBadges.Seen(ConditioningControlPanel.Services.UI.NavSections.Social));
            Assert.Equal(LauncherWindow.LobbyChipOpacity(1, 1), launcher.FindControl<Button>("LobbyChip")!.Opacity);
            Assert.Equal(0.60, LauncherWindow.LobbyChipOpacity(1, 1), 6);
            Assert.Equal(1.0, LauncherWindow.LobbyChipOpacity(2, 1));
            var card = LobbyRow(launcher, 0);
            var grid = Assert.IsType<Grid>(card.Child);
            Assert.NotNull(Assert.IsType<Border>(grid.Children[0]).Background);
            var words = Assert.IsType<StackPanel>(grid.Children[1]);
            Assert.Contains(words.Children.OfType<TextBlock>(), text => text.Text!.Contains("Host"));
            Assert.IsType<Button>(grid.Children[2]);
            Assert.True(calls >= 3);
            LobbyOpenPage(launcher).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(launcher.LobbyDropPopup.IsOpen);
            Assert.Equal("availablesubjects", shell.CurrentTab);
            Assert.False(launcher.IsVisible);
        }
        finally { launcher.Close(); }
    });

    [Fact]
    public void LobbyCardsHaveGlassShellHoverLiftAndJoinTravel() => Run(shell =>
    {
        var launcher = new LauncherWindow();
        launcher.CreateLobby = () => new LobbyPoll(new LobbyTimer(), () => true, () => Array.Empty<Friend>(),
            () => Task.FromResult(new PbpLobbyReply(new[] { new PbpOpenSeat("p_table", "Host", 300000, 0, 0) }, Array.Empty<PbpPlayingGame>(), true)),
            () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)));
        try
        {
            launcher.Show();
            var chip = launcher.FindControl<Button>("LobbyChip")!;
            chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            // WPF Lobby.cs:45-63: the chip is a Sky pill (fill 0.20, rim 0.40, radius 14) with Fredoka 13 SemiBold white words.
            var pill = Assert.IsType<Border>(chip.Content);
            var sky = global::Avalonia.Media.Color.FromRgb(0x5F, 0xB0, 0xFF);
            Assert.Equal(ConditioningControlPanel.Avalonia.Views.Controls.NavStripRules.WithAlpha(sky, 0.20), ((global::Avalonia.Media.ISolidColorBrush)pill.Background!).Color);
            Assert.Equal(ConditioningControlPanel.Avalonia.Views.Controls.NavStripRules.WithAlpha(sky, 0.40), ((global::Avalonia.Media.ISolidColorBrush)pill.BorderBrush!).Color);
            Assert.Equal(new CornerRadius(14), pill.CornerRadius);
            Assert.Equal(new Thickness(12, 4, 12, 5), pill.Padding);
            Assert.Equal(new Thickness(0, 0, 12, 0), chip.Margin);
            var chipWords = Assert.IsType<TextBlock>(pill.Child);
            Assert.Equal(13, chipWords.FontSize);
            Assert.Equal(global::Avalonia.Media.FontWeight.SemiBold, chipWords.FontWeight);
            Assert.Contains("Fredoka", chipWords.FontFamily.ToString());
            // WPF Lobby.cs:66-75, 131-141: a popup over the chip, 8 px up, holding the glass card.
            Assert.True(launcher.LobbyDropPopup.IsOpen);
            Assert.Equal(PlacementMode.TopEdgeAlignedLeft, launcher.LobbyDropPopup.Placement);   // WPF Top: above the chip, left edges aligned
            Assert.Equal(-8, launcher.LobbyDropPopup.VerticalOffset);
            var shellCard = Assert.IsType<Border>(launcher.LobbyDropPopup.Child);
            Assert.Equal(global::Avalonia.Media.Color.Parse("#F2160B22"), ((global::Avalonia.Media.ISolidColorBrush)shellCard.Background!).Color);
            Assert.Equal(380, shellCard.Width);
            var row = LobbyRow(launcher, 0);
            var frame = row;
            // WPF DropRow: radius 13, padding 8/7, 6 px under, a glass gradient; a 36 px rimmed icon; a Fredoka title.
            Assert.Equal(new CornerRadius(13), row.CornerRadius);
            Assert.Equal(new Thickness(0, 0, 0, 6), row.Margin);
            Assert.IsAssignableFrom<global::Avalonia.Media.ILinearGradientBrush>(row.Background);
            var rowGrid = (Grid)row.Child!;
            var icon = Assert.IsType<Border>(rowGrid.Children[0]);
            Assert.Equal(36, icon.Width);
            Assert.Equal(new CornerRadius(10), icon.CornerRadius);
            var rowTitle = (TextBlock)((StackPanel)rowGrid.Children[1]).Children[0];
            Assert.Contains("Fredoka", rowTitle.FontFamily.ToString());
            Assert.Equal(14, rowTitle.FontSize);
            // The Join key: a #FF8CC0 to #FF5FA2 face over a #B23A6B base, Fredoka 13 Bold #2A0618.
            var keyGrid = (Grid)JoinButton(row).Content!;
            var under = (Border)keyGrid.Children[0];
            var keyFace = (Border)keyGrid.Children[1];
            Assert.Equal(global::Avalonia.Media.Color.FromRgb(0xB2, 0x3A, 0x6B), ((global::Avalonia.Media.ISolidColorBrush)under.Background!).Color);
            var faceStops = ((global::Avalonia.Media.IGradientBrush)keyFace.Background!).GradientStops;
            Assert.Equal(global::Avalonia.Media.Color.FromRgb(0xFF, 0x8C, 0xC0), faceStops[0].Color);
            Assert.Equal(global::Avalonia.Media.Color.FromRgb(0xFF, 0x5F, 0xA2), faceStops[1].Color);
            Assert.True(JoinButton(row).IsEnabled);
            // "Open lobby": centred, #FF9CC8.
            var open = LobbyOpenPage(launcher);
            Assert.Equal(global::Avalonia.Layout.HorizontalAlignment.Center, open.HorizontalAlignment);
            Assert.Equal(global::Avalonia.Media.Color.FromRgb(0xFF, 0x9C, 0xC8), ((global::Avalonia.Media.ISolidColorBrush)((TextBlock)open.Content!).Foreground!).Color);
            // Keyboard: the chip again closes it; Enter on the chip opens it with the focus on the first Join.
            // The chip, like everything in the drop, plays no cue (WPF ToggleLobbyDrop).
            var cues = new List<string>();
            var oldShot = CoreAudio.PlayOneShotProvider;
            CoreAudio.PlayOneShotProvider = (_, _, tag, _, _) => cues.Add(tag);
            try { chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
            finally { CoreAudio.PlayOneShotProvider = oldShot; }
            Assert.DoesNotContain("launcher-click", cues);
            Assert.False(launcher.LobbyDropPopup.IsOpen);
            // A player pressing Enter on the chip has the launcher active; headless focus lands only in the active
            // window, and a window left by an earlier test in the same shard can still hold it (passes alone, red in CI).
            launcher.Activate();
            Dispatcher.UIThread.RunJobs();
            chip.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });   // a Button clicks on Enter
            Dispatcher.UIThread.RunJobs();
            Assert.True(launcher.LobbyDropPopup.IsOpen);
            Assert.True(JoinButton(LobbyRow(launcher, 0)).IsFocused);
            row = LobbyRow(launcher, 0);
            frame = row;
            var scale = Assert.IsType<global::Avalonia.Media.ScaleTransform>(frame.RenderTransform);
            var pointer = new Pointer(1, PointerType.Mouse, true);
            frame.RaiseEvent(new PointerEventArgs(InputElement.PointerEnteredEvent, frame, pointer, launcher, default, 0, PointerPointProperties.None, KeyModifiers.None));
            Assert.Equal(1.02, scale.ScaleX);
            frame.RaiseEvent(new PointerEventArgs(InputElement.PointerExitedEvent, frame, pointer, launcher, default, 0, PointerPointProperties.None, KeyModifiers.None));
            Assert.Equal(1, scale.ScaleX);
            var join = JoinButton(row);
            // WPF: the face travels, the base stays.
            var travel = Assert.IsType<global::Avalonia.Media.TranslateTransform>(((Grid)join.Content!).Children[1].RenderTransform);
            join.RaiseEvent(new PointerPressedEventArgs(join, pointer, launcher, default, 0,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
            Assert.Equal(3, travel.Y);
            join.RaiseEvent(new PointerEventArgs(InputElement.PointerExitedEvent, join, pointer, launcher, default, 0, PointerPointProperties.None, KeyModifiers.None));
            Assert.Equal(0, travel.Y);
        }
        finally { launcher.Close(); }
    });

    [Fact]
    public void LobbyDropClosesOnLockdownAndStalePageActionCannotOpenPanel() => Run(shell =>
    {
        var ld = LockdownService.Current = new LockdownService();
        var launcher = new LauncherWindow();
        typeof(LauncherWindow).GetField("_panel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(launcher, shell);
        launcher.CreateLobby = () => new LobbyPoll(new LobbyTimer(), () => false, () => Array.Empty<Friend>(),
            () => Task.FromResult(PbpLobbyReply.Empty), () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)));
        try
        {
            shell.Hide(); launcher.Show();
            var chip = launcher.FindControl<Button>("LobbyChip")!;
            chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var page = LobbyOpenPage(launcher);
            Assert.True(launcher.LobbyDropPopup.IsOpen);
            ld.Activate(TimeSpan.FromMinutes(30));
            Assert.False(launcher.LobbyDropPopup.IsOpen);
            page.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(launcher.IsVisible); Assert.False(shell.IsVisible);
        }
        finally { ld.Deactivate(); launcher.Close(); }
    });

    [Fact]
    public void LobbyPageHandoffRechecksLockdownAfterFade() => Run(shell =>
    {
        var ld = LockdownService.Current = new LockdownService();
        var launcher = new LauncherWindow();
        typeof(LauncherWindow).GetField("_panel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(launcher, shell);
        launcher.CreateLobby = () => new LobbyPoll(new LobbyTimer(), () => false, () => Array.Empty<Friend>(),
            () => Task.FromResult(PbpLobbyReply.Empty), () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)));
        try
        {
            shell.Hide(); launcher.Show();
            var chip = launcher.FindControl<Button>("LobbyChip")!;
            chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CoreSettings.Current.MotionLevel = MotionLevel.Full;
            LobbyOpenPage(launcher).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(launcher.IsVisible);
            ld.Activate(TimeSpan.FromMinutes(30));
            launcher.FinishExit();
            Assert.True(launcher.IsVisible); Assert.False(shell.IsVisible);
        }
        finally { ld.Deactivate(); launcher.Close(); }
    }, pumpUntilIdle: false);

    [Fact]
    public void LobbyChessJoinHonorsLeashAndReturnsAfterGameCloses() => Run(shell =>
    {
        var oldDue = MainShellWindow.LeashGateDueProvider;
        var oldPresent = MainShellWindow.PresentLeashGateProvider;
        var due = true; var presented = 0; var launches = 0;
        MainShellWindow.LeashGateDueProvider = () => due;
        MainShellWindow.PresentLeashGateProvider = _ => presented++;
        var launcher = new LauncherWindow();
        typeof(LauncherWindow).GetField("_panel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(launcher, shell);
        launcher.ReadLobbyGates = () => LobbyGates.From(true, true, true);
        launcher.CreateLobby = () => new LobbyPoll(new LobbyTimer(), () => true, () => Array.Empty<Friend>(),
            () => Task.FromResult(new PbpLobbyReply(new[] { new PbpOpenSeat("p_table", "Host", 300000, 0, 0) }, Array.Empty<PbpPlayingGame>(), true)),
            () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)));
        var game = new Window();
        launcher.OpenLobbyGame = _ => { launches++; game.Show(); return game; };
        void Join()
        {
            var chip = launcher.FindControl<Button>("LobbyChip")!;
            chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            JoinButton(LobbyRow(launcher, 0)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        try
        {
            shell.Hide(); launcher.Show(); Join();
            Assert.Equal(1, presented); Assert.Equal(0, launches);
            due = false; shell.Hide(); launcher.Show(); Join();
            Assert.Equal(1, launches); Assert.False(launcher.IsVisible);
            game.Close(); Assert.True(launcher.IsVisible);
        }
        finally
        {
            MainShellWindow.LeashGateDueProvider = oldDue;
            MainShellWindow.PresentLeashGateProvider = oldPresent;
            game.Close(); launcher.Close();
        }
    });

    [Fact]
    public void LobbyGoonJoinForwardsCodeHonorsLeashSignInAndOfflineAndReturnsAfterClose() => Run(shell =>
    {
        var root = System.IO.Directory.CreateTempSubdirectory("launcher-goon-join-").FullName;
        using var server = new ConditioningControlPanel.Avalonia.Platform.WebAssetServer(root);
        var oldServer = ConditioningControlPanel.Avalonia.Views.Games.GameWindow.Server;
        var oldDue = MainShellWindow.LeashGateDueProvider;
        var oldPresent = MainShellWindow.PresentLeashGateProvider;
        var oldOffline = CoreSettings.Current.OfflineMode;
        var due = true; var presented = 0; var signedIn = true;
        ConditioningControlPanel.Avalonia.Views.Games.GameWindow.Server = () => server;
        MainShellWindow.LeashGateDueProvider = () => due;
        MainShellWindow.PresentLeashGateProvider = _ => presented++;
        CoreSettings.Current.OfflineMode = false;
        var launcher = new LauncherWindow();
        typeof(LauncherWindow).GetField("_panel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(launcher, shell);
        launcher.ReadLobbyGates = () => LobbyGates.From(signedIn, false, false);
        launcher.CreateLobby = () => new LobbyPoll(new LobbyTimer(), () => signedIn, () => Array.Empty<Friend>(),
            () => Task.FromResult(PbpLobbyReply.Empty),
            () => Task.FromResult(new OpenTablesReply(false, true, new[] { new OpenTable("XY98ZT", "Host", 5, null, false, null, true, 45, true, 10) }, null)),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)));
        void PressJoin()
        {
            var chip = launcher.FindControl<Button>("LobbyChip")!;
            chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var join = JoinButton(LobbyRow(launcher, 0));
            Assert.True(join.IsEnabled);
            join.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        try
        {
            // Leash gate blocks Goon join from launcher.
            shell.Hide(); launcher.Show(); PressJoin();
            Assert.Equal(1, presented);
            Assert.Null(ConditioningControlPanel.Avalonia.Views.Games.GameWindow.OpenForTests(ConditioningControlPanel.Avalonia.Views.Games.GameWindow.GoonId));

            // Signing out after the drop opens routes the Goon Join click to sign-in instead of launching.
            due = false;
            shell.Hide(); launcher.Show();
            var chip = launcher.FindControl<Button>("LobbyChip")!;
            chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var join = JoinButton(LobbyRow(launcher, 0));
            signedIn = false;
            join.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(ConditioningControlPanel.Avalonia.Views.Games.GameWindow.OpenForTests(ConditioningControlPanel.Avalonia.Views.Games.GameWindow.GoonId));
            Assert.True(LoginOpen(launcher));
            foreach (var dialog in launcher.OwnedWindows.Concat(shell.OwnedWindows).ToArray()) dialog.Close();
            signedIn = true;

            // Invalid or empty key refuses without launching.
            var joinMethod = typeof(LauncherWindow).GetMethod("JoinLobbyRow", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            joinMethod.Invoke(launcher, new object[] { new LobbyRow { Game = LobbyGame.Goon, State = LobbyRowState.Open, Key = "" } });
            joinMethod.Invoke(launcher, new object[] { new LobbyRow { Game = LobbyGame.Goon, State = LobbyRowState.Open, Key = "bad@code" } });
            Assert.Null(ConditioningControlPanel.Avalonia.Views.Games.GameWindow.OpenForTests(ConditioningControlPanel.Avalonia.Views.Games.GameWindow.GoonId));

            // OfflineMode refuses Goon join and keeps launcher visible.
            CoreSettings.Current.OfflineMode = true;
            shell.Hide(); launcher.Show(); PressJoin();
            Assert.Null(ConditioningControlPanel.Avalonia.Views.Games.GameWindow.OpenForTests(ConditioningControlPanel.Avalonia.Views.Games.GameWindow.GoonId));
            Assert.True(launcher.IsVisible);

            // Online and signed in: default OpenLobbyGame opens Goon with row.Key, hides launcher, and returns on close.
            CoreSettings.Current.OfflineMode = false;
            PressJoin();
            var goon = ConditioningControlPanel.Avalonia.Views.Games.GameWindow.OpenForTests(ConditioningControlPanel.Avalonia.Views.Games.GameWindow.GoonId);
            Assert.NotNull(goon);
            Assert.False(launcher.IsVisible);
            var frames = new List<Newtonsoft.Json.Linq.JObject>();
            goon!.Posted += json => frames.Add(Newtonsoft.Json.Linq.JObject.Parse(json));
            goon.HandleMessage("{\"type\":\"ready\"}");
            var init = Assert.Single(frames, f => (string?)f["type"] == "init");
            Assert.Equal("XY98ZT", (string?)init["joinCode"]);
            goon.Close();
            Assert.True(launcher.IsVisible);
        }
        finally
        {
            foreach (var dialog in launcher.OwnedWindows.Concat(shell.OwnedWindows).ToArray()) dialog.Close();
            ConditioningControlPanel.Avalonia.Views.Games.GameWindow.CloseAllForPanic();
            MainShellWindow.LeashGateDueProvider = oldDue;
            MainShellWindow.PresentLeashGateProvider = oldPresent;
            CoreSettings.Current.OfflineMode = oldOffline;
            ConditioningControlPanel.Avalonia.Views.Games.GameWindow.Server = oldServer;
            launcher.Close();
            try { System.IO.Directory.Delete(root, true); } catch { }
        }
    });

    [Fact]
    public void LobbyJoinAfterSignOutOpensSignInOverLauncher() => Run(shell =>
    {
        var launcher = new LauncherWindow();
        typeof(LauncherWindow).GetField("_panel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(launcher, shell);
        var signedIn = true;
        launcher.ReadLobbyGates = () => LobbyGates.From(signedIn, true, true);
        launcher.CreateLobby = () => new LobbyPoll(new LobbyTimer(), () => signedIn, () => Array.Empty<Friend>(),
            () => Task.FromResult(new PbpLobbyReply(new[] { new PbpOpenSeat("p_table", "Host", 300000, 0, 0) }, Array.Empty<PbpPlayingGame>(), true)),
            () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)));
        var launches = 0;
        launcher.OpenLobbyGame = _ => { launches++; return null; };
        try
        {
            launcher.Show();
            var chip = launcher.FindControl<Button>("LobbyChip")!;
            chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var join = JoinButton(LobbyRow(launcher, 0));
            signedIn = false;
            join.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.Equal(0, launches);
            Assert.False(launcher.LobbyDropPopup.IsOpen);
            Assert.True(LoginOpen(launcher));
        }
        finally
        {
            foreach (var dialog in launcher.OwnedWindows.Concat(shell.OwnedWindows).ToArray()) dialog.Close();
            launcher.Close();
        }
    });

    [Fact]
    public void LobbyRemoteJoinClaimsAndOpensTheReturnedSession() => Run(shell =>
    {
        var launcher = new LauncherWindow();
        typeof(LauncherWindow).GetField("_panel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(launcher, shell);
        launcher.ReadLobbyGates = () => LobbyGates.From(true, true, true);
        launcher.CreateLobby = () => new LobbyPoll(new LobbyTimer(), () => true, () => Array.Empty<Friend>(),
            () => Task.FromResult(PbpLobbyReply.Empty), () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)new[] { new RemoteSeat("subject", "Host", 1, "light", Array.Empty<string>(), false) }, true)));
        string? claimed = null; string? opened = null;
        launcher.ClaimLobbySubject = (key, _) => { claimed = key; return Task.FromResult<string?>("https://example.invalid/#pin"); };
        launcher.OpenLobbyUrl = url => { opened = url; return true; };
        try
        {
            launcher.Show();
            var chip = launcher.FindControl<Button>("LobbyChip")!;
            chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var row = LobbyRow(launcher, 0);
            var join = JoinButton(row);
            Assert.True(join.IsEnabled);
            join.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("subject", claimed);
            Assert.Equal("https://example.invalid/#pin", opened);
        }
        finally { launcher.Close(); }
    });

    [Fact]
    public void LobbyRemoteClaimInFlightWhenLockdownStarts_IsCancelledAndNeverOpens() => Run(shell =>
    {
        var launcher = new LauncherWindow();
        typeof(LauncherWindow).GetField("_panel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(launcher, shell);
        launcher.ReadLobbyGates = () => LobbyGates.From(true, true, true);
        launcher.CreateLobby = () => new LobbyPoll(new LobbyTimer(), () => true, () => Array.Empty<Friend>(),
            () => Task.FromResult(PbpLobbyReply.Empty), () => Task.FromResult(OpenTablesReply.Empty),
            () => Task.FromResult(((IReadOnlyList<RemoteSeat>)new[] { new RemoteSeat("subject", "Host", 1, "light", Array.Empty<string>(), false) }, true)));
        var reply = new TaskCompletionSource<string?>();
        var token = System.Threading.CancellationToken.None; string? opened = null;
        launcher.ClaimLobbySubject = (_, ct) => { token = ct; return reply.Task; };
        launcher.OpenLobbyUrl = url => { opened = url; return true; };
        var ld = LockdownService.Current = new LockdownService();
        try
        {
            launcher.Show();
            var chip = launcher.FindControl<Button>("LobbyChip")!;
            chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            JoinButton(LobbyRow(launcher, 0)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(token.IsCancellationRequested);
            ld.Activate(TimeSpan.FromMinutes(30));
            Dispatcher.UIThread.RunJobs();
            Assert.True(token.IsCancellationRequested);
            reply.SetResult("https://example.invalid/#pin");
            Dispatcher.UIThread.RunJobs();
            Assert.Null(opened);
        }
        finally { ld.Deactivate(); launcher.Close(); }
    });

    [Fact]
    public void PanicCancelsInFlightLobbyClaimAndIgnoresLateReply() => Run(shell =>
    {
        LauncherWindow.BackToLauncher(shell);
        var launcher = LauncherWindow.Instance!;
        launcher.ReadLobbyGates = () => LobbyGates.From(true, true, true);
        var reply = new TaskCompletionSource<string?>();
        var token = System.Threading.CancellationToken.None; string? opened = null;
        launcher.ClaimLobbySubject = (_, ct) => { token = ct; return reply.Task; };
        launcher.OpenLobbyUrl = url => { opened = url; return true; };
        var row = new LobbyRow { Game = LobbyGame.Remote, State = LobbyRowState.Open, Key = "subject" };
        typeof(LauncherWindow).GetMethod("JoinLobbyRow", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(launcher, new object[] { row });
        Assert.True(token.CanBeCanceled);
        PanicSurfaces.StopAll("lobby test", shell);
        Assert.True(token.IsCancellationRequested);
        reply.SetResult("https://example.invalid/#pin");
        Dispatcher.UIThread.RunJobs();
        Assert.Null(opened);
        launcher.ClaimLobbySubject = (_, ct) => { token = ct; return Task.FromResult<string?>("https://example.invalid/#new"); };
        typeof(LauncherWindow).GetMethod("JoinLobbyRow", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(launcher, new object[] { row });
        Assert.False(token.IsCancellationRequested);
        Assert.Equal("https://example.invalid/#new", opened);
    });

    /// <summary>WPF MainWindow.ClaimRemoteSubjectAsync (MainWindow.RemoteControl.cs:499-512): the lobby is
    /// refreshed only after a claim brought a session url back; a refused or failed claim asks nothing more.</summary>
    [Fact]
    public void LobbyClaimRefreshesTheLobbyOnlyAfterAUrlCameBack() => Run(shell =>
    {
        var rounds = 0;
        var launcher = new LauncherWindow();
        typeof(LauncherWindow).GetField("_panel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(launcher, shell);
        launcher.CreateLobby = () => new LobbyPoll(new LobbyTimer(), () => true, () => Array.Empty<Friend>(),
            () => Task.FromResult(PbpLobbyReply.Empty), () => Task.FromResult(OpenTablesReply.Empty),
            () => { rounds++; return Task.FromResult(((IReadOnlyList<RemoteSeat>)Array.Empty<RemoteSeat>(), true)); });
        launcher.ReadLobbyGates = () => LobbyGates.From(true, true, true);
        launcher.OpenLobbyUrl = _ => true;
        var join = typeof(LauncherWindow).GetMethod("JoinLobbyRow", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var row = new LobbyRow { Game = LobbyGame.Remote, State = LobbyRowState.Open, Key = "subject" };
        try
        {
            launcher.Show();
            Dispatcher.UIThread.RunJobs();
            var before = rounds;
            launcher.ClaimLobbySubject = (_, _) => Task.FromResult<string?>(null);
            join.Invoke(launcher, new object[] { row });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(before, rounds);
            launcher.ClaimLobbySubject = (_, _) => Task.FromResult<string?>("https://example.invalid/#pin");
            join.Invoke(launcher, new object[] { row });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(before + 1, rounds);
        }
        finally { launcher.Close(); }
    });

    [Fact]
    public void HiddenBoot_ConcealsTheWholeWindowUntilRoutingCompletes() => Run(shell =>
    {
        shell.Hide();
        LauncherWindow.Boot = new BootDecision(BootSurface.Launcher, null);
        bool openedConcealed = false;
        shell.Opened += (_, _) => openedConcealed = shell.Opacity == 0
            && !shell.ShowActivated && !shell.ShowInTaskbar && shell.BuildingHiddenForBoot;
        shell.PrepareLauncherBoot();
        shell.Show();
        Assert.True(openedConcealed);
        Assert.False(shell.IsVisible);
        Assert.False(shell.BuildingHiddenForBoot);
        Assert.Equal(1, shell.Opacity);
        Assert.True(shell.ShowInTaskbar);
        LauncherWindow.Instance!.OpenPanel();
        Assert.True(shell.IsVisible);
        Assert.Equal(1, shell.Opacity);
    }, pumpUntilIdle: false);

    [Fact]
    public void LauncherBoot_ParksPassiveOffersInInbox_AndPanelReleasesHold() => Run(shell =>
    {
        ConditioningControlPanel.Avalonia.Platform.StartupLadder.ResetForTests();
        LauncherWindow.Boot = new BootDecision(BootSurface.Launcher, null);
        LauncherWindow.RouteBoot(shell);
        bool opened = false;
        ConditioningControlPanel.Avalonia.Platform.StartupLadder.PresentOrInbox(new()
        {
            Key = "launcher-hold-test", Open = () => opened = true,
        });
        Assert.False(opened);
        Assert.Single(ConditioningControlPanel.Avalonia.Platform.StartupLadder.Inbox.Items);
        LauncherWindow.Instance!.OpenPanel();
        Assert.False(ConditioningControlPanel.Avalonia.Platform.StartupLadder.LauncherHolding);
        ConditioningControlPanel.Avalonia.Platform.StartupLadder.PresentOrInbox(new()
        {
            Key = "panel-offer-test", Open = () => opened = true,
        });
        Assert.True(opened);
    }, pumpUntilIdle: false);

    private sealed class HideThrowsShell : MainShellWindow
    {
        internal bool ThrowOnHide = true;
        public override void Hide()
        {
            if (ThrowOnHide) { ThrowOnHide = false; throw new InvalidOperationException("hide failed"); }
            base.Hide();
        }
    }

    [Fact]
    public void HiddenBoot_RoutingThrows_ReleasesTheStartupLadder() => Run(_ =>
    {
        LauncherWindow.Boot = new BootDecision(BootSurface.Launcher, null);
        var panel = new HideThrowsShell();
        try
        {
            panel.PrepareLauncherBoot();
            Assert.True(ConditioningControlPanel.Avalonia.Platform.StartupLadder.LauncherHolding);
            Assert.Throws<InvalidOperationException>(() => panel.Show());
            Assert.False(ConditioningControlPanel.Avalonia.Platform.StartupLadder.LauncherHolding);
            Assert.False(panel.BuildingHiddenForBoot);
            Assert.Equal(1, panel.Opacity);
        }
        finally { panel.Close(); }
    }, pumpUntilIdle: false);

    [Fact]
    public void LockdownStartingDuringHiddenBoot_KeepsPanelHiddenAndLauncherVeiled() => Run(shell =>
    {
        var ld = LockdownService.Current = new LockdownService();
        try
        {
            // WPF MainWindow.Launcher.cs:74 hides before App.xaml.cs:4290 routes the surface.
            shell.Hide();
            LauncherWindow.Boot = new BootDecision(BootSurface.Launcher, null);
            shell.Opened += (_, _) => ld.Activate(TimeSpan.FromMinutes(30));
            shell.PrepareLauncherBoot();
            shell.Show();
            Assert.False(shell.IsVisible);
            Assert.Equal(1, shell.Opacity);
            Assert.False(shell.BuildingHiddenForBoot);
            Assert.True(LauncherWindow.Instance!.IsVisible);
            Assert.True(LauncherWindow.Instance.FindControl<Border>("LockdownVeil")!.IsVisible);
            Assert.True(ConditioningControlPanel.Avalonia.Platform.StartupLadder.LauncherHolding);
            bool offered = false;
            ConditioningControlPanel.Avalonia.Platform.StartupLadder.PresentOrInbox(new()
            {
                Key = "lockdown-boot-hold-test", Open = () => offered = true,
            });
            Assert.False(offered);
            // The held offer is filed, never opened. A launch intro parked by the same hold may sit beside it.
            Assert.Single(ConditioningControlPanel.Avalonia.Platform.StartupLadder.Inbox.Items, i => i.Key == "lockdown-boot-hold-test");
        }
        finally { ld.Deactivate(); }
    }, pumpUntilIdle: false);

    [Fact]
    public void LauncherHide_BootIsQuiet_AndUserTuckNotifiesOnlyOnce() => Run(shell =>
    {
        int notices = 0;
        var oldSink = ConditioningControlPanel.Avalonia.Platform.OsNotifications.Sink;
        ConditioningControlPanel.Avalonia.Platform.OsNotifications.Sink = (_, _) => notices++;
        shell.TrayHostPresent = () => true;
        try
        {
            shell.HideForLauncher(quiet: true);
            Assert.Equal(0, notices);
            shell.ShowFromTray();
            LauncherWindow.BackToLauncher(shell);
            Assert.Equal(1, notices);
            LauncherWindow.Instance!.OpenPanel();
            LauncherWindow.BackToLauncher(shell);
            Assert.Equal(1, notices);
        }
        finally { ConditioningControlPanel.Avalonia.Platform.OsNotifications.Sink = oldSink; }
    }, pumpUntilIdle: false);

    /// <summary>Declutter 2026-11-15: the tiles live behind the Games door; open its page at once.</summary>
    private static LauncherWindow Seat(LauncherWindow w)
    {
        w.SeatDoorPage(LauncherDoor.Games);
        Dispatcher.UIThread.RunJobs();
        return w;
    }

    private static string[] Tiles(LauncherWindow w) =>
        w.FindControl<UniformGrid>("GamesGrid")!.Children.Select(c => (string)c.Tag!).ToArray();

    private static string?[] Texts(Control c) =>
        c.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();

    // Finite routing/opacity checks drive their own clock; they do not pump the
    // unrelated headless renderer until idle (Skia frames can stay queued under load).
    [Fact]
    public void LockedTile_HasTierBand_SignedOutTileDoesNot() => Run(shell =>
    {
        CoreSettings.Current.MotionLevel = MotionLevel.Full;
        CoreAccount.IsLoggedInProvider = () => true;
        CoreEntitlement.HasLabProvider = () => false;
        var oldPremium = CoreAccount.HasPremiumAccessProvider;
        var oldWeek = CoreSettings.Current.IntakePassSpentWeek;
        try
        {
            // The intake tile padlocks on WPF's !IntakePass.CanStartIntake: free, weekly pass spent.
            CoreAccount.HasPremiumAccessProvider = () => false;
            CoreSettings.Current.IntakePassSpentWeek = ConditioningControlPanel.Services.IntakePassService.CurrentWeekKey();
            LauncherWindow.BackToLauncher(shell);
            shell.StepLauncherFade(1);
            Dispatcher.UIThread.RunJobs();
            var w = Seat(LauncherWindow.Instance!);
            var tile = (Border)w.FindControl<UniformGrid>("GamesGrid")!.Children[^1];
            Assert.True(global::ConditioningControlPanel.Avalonia.Controls.TierFxBorder.HasBand(tile));
            CoreAccount.IsLoggedInProvider = () => false;
            w.BuildTiles();
            Dispatcher.UIThread.RunJobs();
            tile = (Border)w.FindControl<UniformGrid>("GamesGrid")!.Children[^1];
            Assert.False(global::ConditioningControlPanel.Avalonia.Controls.TierFxBorder.HasBand(tile));
        }
        finally
        {
            CoreAccount.HasPremiumAccessProvider = oldPremium;
            CoreSettings.Current.IntakePassSpentWeek = oldWeek;
        }
    });

    [Fact]
    public void FriendsIdentity_RefreshesAfterSignIn_AndAccountSwitchOnActivation() => Run(shell =>
    {
        var oldName = CoreAccount.DisplayNameProvider;
        string name = "";
        try
        {
            CoreAccount.DisplayNameProvider = () => name;
            CoreAccount.IsLoggedInProvider = () => name.Length > 0;
            LauncherWindow.BackToLauncher(shell);
            var w = LauncherWindow.Instance!;
            var chip = w.FindControl<ConditioningControlPanel.Avalonia.Views.Controls.FriendsRailChip>("FriendsChip")!;
            w.OpenSignIn();
            Assert.True(LoginOpen(w));
            name = "Alice";
            foreach (var dialog in w.OwnedWindows.ToArray()) dialog.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("Alice", Texts(chip)); Assert.Contains("A", Texts(chip));
            name = "Bob";
            Assert.IsType<Action>(typeof(global::Avalonia.Platform.IWindowBaseImpl).GetProperty("Activated")!.GetValue(w.PlatformImpl))();
            Assert.Contains("Bob", Texts(chip)); Assert.Contains("B", Texts(chip));
        }
        finally { CoreAccount.DisplayNameProvider = oldName; }
    });

    [Fact]
    public void WhatsNew_OpensCurrentNotesOverLauncher_AndPanicClosesIt() => Run(shell =>
    {
        var oldVersion = CoreReleaseContent.AppVersionProvider;
        var oldNotes = CoreReleaseContent.PatchNotesProvider;
        var oldLanguage = LocalizationManager.Instance.CurrentLanguage;
        try
        {
            LocalizationManager.Instance.SetLanguage("de");
            CoreReleaseContent.AppVersionProvider = () => "7.1.5";
            CoreReleaseContent.PatchNotesProvider = () => "Launcher release notes";
            LauncherWindow.BackToLauncher(shell);
            Dispatcher.UIThread.RunJobs();
            var w = LauncherWindow.Instance!;
            Raise(w, "WhatsNewLink");
            Dispatcher.UIThread.RunJobs();
            var notes = Assert.Single(w.OwnedWindows.OfType<ConditioningControlPanel.Avalonia.Views.Dialogs.WhatsNewDialog>());
            Assert.Equal("Neu in v7.1.5", notes.FindControl<TextBlock>("TxtTitle")!.Text);
            Assert.Equal("Launcher release notes", notes.FindControl<TextBlock>("TxtNotes")!.Text);
            Assert.False(shell.IsVisible);
            PanicSurfaces.All.Single(s => s.Id == "launcher-notes").Stop(shell);
            Dispatcher.UIThread.RunJobs();
            Assert.False(notes.IsVisible);

            // WPF LauncherWindow.xaml.cs:727: "What's New in v" + the version, word for word in English.
            LocalizationManager.Instance.SetLanguage("en");
            Raise(w, "WhatsNewLink");
            Dispatcher.UIThread.RunJobs();
            var english = Assert.Single(w.OwnedWindows.OfType<ConditioningControlPanel.Avalonia.Views.Dialogs.WhatsNewDialog>(), d => d.IsVisible);
            Assert.Equal("What's New in v7.1.5", english.FindControl<TextBlock>("TxtTitle")!.Text);
            PanicSurfaces.All.Single(s => s.Id == "launcher-notes").Stop(shell);
            Dispatcher.UIThread.RunJobs();
        }
        finally { CoreReleaseContent.AppVersionProvider = oldVersion; CoreReleaseContent.PatchNotesProvider = oldNotes; LocalizationManager.Instance.SetLanguage(oldLanguage); }
    });

    [Fact]
    public void FriendsChip_OpensDrawer_SettingsWakePanel_AndPanicFoldsIt() => Run(shell =>
    {
        LauncherWindow.BackToLauncher(shell);
        Dispatcher.UIThread.RunJobs();
        var w = LauncherWindow.Instance!;
        var chip = w.FindControl<ConditioningControlPanel.Avalonia.Views.Controls.FriendsRailChip>("FriendsChip")!;
        chip.Toggle();
        Dispatcher.UIThread.RunJobs();
        Assert.True(chip.IsOpen);
        PanicSurfaces.All.Single(s => s.Id == "launcher-friends").Stop(shell);
        Assert.False(chip.IsOpen);
        chip.Toggle();
        Dispatcher.UIThread.RunJobs();
        chip.Drawer.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, "friends-settings"))
            .RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.False(chip.IsOpen);
        Assert.False(w.IsVisible);
        Assert.True(shell.IsVisible);
        Assert.Equal("appsettings", shell.CurrentTab);
    });

    [Fact]
    public void FriendsDrawer_SignInStaysOverLauncher_InvitesOpenPanel() => Run(shell =>
    {
        CoreAccount.IsLoggedInProvider = () => false;
        LauncherWindow.BackToLauncher(shell);
        Dispatcher.UIThread.RunJobs();
        var w = LauncherWindow.Instance!;
        var chip = w.FindControl<ConditioningControlPanel.Avalonia.Views.Controls.FriendsRailChip>("FriendsChip")!;
        chip.Toggle();
        Dispatcher.UIThread.RunJobs();
        chip.Drawer.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, "friends-sign-in"))
            .RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.True(LoginOpen(w));
        // WPF FriendsDrawer.cs:495-500: Sign in opens the dialog and leaves the drawer to the host-deactivate rule
        // (headless moves no activation, so nothing folds it here); lane y46 item 18.
        Assert.True(chip.IsOpen);
        Assert.False(shell.IsVisible);
        foreach (var dialog in w.OwnedWindows.ToArray()) dialog.Close();
        Dispatcher.UIThread.RunJobs();
        if (!chip.IsOpen) chip.Toggle();
        Dispatcher.UIThread.RunJobs();
        // The subscriber-only link exists in the drawer's add box; its handler uses the same route.
        chip.Drawer.GetVisualDescendants().OfType<TextBlock>().Single(b => Equals(b.Tag, "friends-invite-line"))
            .RaiseEvent(new global::Avalonia.Input.KeyEventArgs { RoutedEvent = global::Avalonia.Input.InputElement.KeyDownEvent, Key = global::Avalonia.Input.Key.Enter });
        Dispatcher.UIThread.RunJobs();
        Assert.False(chip.IsOpen);
        Assert.False(w.IsVisible);
        Assert.True(shell.IsVisible);
        // WPF 7.2.2 MainWindow.InviteTicket.cs:200 OpenInvitesCard: the drawer's invite link opens Settings > Account.
        Assert.Equal("appsettings", shell.CurrentTab);
        Assert.Equal("account", shell.AppSettingsPage?.CheckedSectionKey);
    });

    [Fact]
    public void SignIn_RepeatedPressesKeepOneDialog() => Run(shell =>
    {
        CoreAccount.IsLoggedInProvider = () => false;
        LauncherWindow.BackToLauncher(shell);
        Dispatcher.UIThread.RunJobs();
        var w = LauncherWindow.Instance!;
        Raise(w, "SignInPill");
        Raise(w, "SignInPill");
        Dispatcher.UIThread.RunJobs();
        Assert.Single(w.OwnedWindows.Where(o => o is ConditioningControlPanel.Avalonia.Views.Dialogs.LoginDialog));
        foreach (var dialog in w.OwnedWindows.ToArray()) dialog.Close();
        Dispatcher.UIThread.RunJobs();
        Raise(w, "SignInPill");
        Dispatcher.UIThread.RunJobs();
        Assert.True(LoginOpen(w));
        foreach (var dialog in w.OwnedWindows.ToArray()) dialog.Close();
    });

    [Fact]
    public void BackToLauncher_WithMotion_HoldsTheVisiblePanelForItsFade() => Run(shell =>
    {
        CoreSettings.Current.MotionLevel = MotionLevel.Full;
        Assert.True(LauncherWindow.BackToLauncher(shell));
        Assert.True(shell.IsVisible);
        Assert.Null(LauncherWindow.Instance);
        var root = shell.FindControl<Grid>("RootGrid")!;
        shell.StepLauncherFade(0.09);
        Assert.Equal(0.75, root.Opacity, 6);
        Assert.True(LauncherWindow.BackToLauncher(shell)); // a repeated press must not restart it
        shell.StepLauncherFade(0.09);
        Assert.False(shell.IsVisible);
        Assert.True(LauncherWindow.Instance!.IsVisible);
        Assert.Equal(1, root.Opacity);
    }, pumpUntilIdle: false);

    [Fact]
    public void OpenPanel_WithMotion_FadesThePanelUp_ThenParksOpaque() => Run(shell =>
    {
        LauncherWindow.BackToLauncher(shell); // motion off for initial routing
        var launcher = LauncherWindow.Instance!;
        CoreSettings.Current.MotionLevel = MotionLevel.Full;
        launcher.OpenPanel();
        launcher.StepFx(0.3);
        Assert.True(shell.IsVisible);
        Assert.False(launcher.IsVisible);
        var root = shell.FindControl<Grid>("RootGrid")!;
        Assert.Equal(0, root.Opacity);
        shell.StepLauncherFade(0.13);
        Assert.Equal(0.75, root.Opacity, 6);
        shell.StepLauncherFade(0.13);
        Assert.Equal(1, root.Opacity);
    }, pumpUntilIdle: false);

    [Fact]
    public void TrayShow_InterruptsAPendingLauncherFade_AndRestoresOpacity() => Run(shell =>
    {
        CoreSettings.Current.MotionLevel = MotionLevel.Full;
        LauncherWindow.BackToLauncher(shell);
        shell.StepLauncherFade(0.09);
        shell.ShowFromTray();
        shell.StepLauncherFade(1);
        Assert.True(shell.IsVisible);
        Assert.Null(LauncherWindow.Instance);
        Assert.Equal(1, shell.FindControl<Grid>("RootGrid")!.Opacity);
    }, pumpUntilIdle: false);

    [Fact]
    public void HideDuringPanelFade_StillOpensTheLauncher() => Run(shell =>
    {
        CoreSettings.Current.MotionLevel = MotionLevel.Full;
        LauncherWindow.BackToLauncher(shell);
        shell.StepLauncherFade(0.09);
        shell.Hide(); // WPF guard: the pending step still runs
        Assert.True(LauncherWindow.Instance!.IsVisible);
        Assert.Equal(1, shell.FindControl<Grid>("RootGrid")!.Opacity);
    }, pumpUntilIdle: false);

    [Fact]
    public void LockdownStartingDuringPanelFade_KeepsThePanelVisible() => Run(shell =>
    {
        CoreSettings.Current.MotionLevel = MotionLevel.Full;
        LauncherWindow.BackToLauncher(shell);
        var ld = LockdownService.Current = new LockdownService();
        try
        {
            ld.Activate(TimeSpan.FromMinutes(30));
            shell.StepLauncherFade(1);
            Assert.True(shell.IsVisible);
            Assert.Null(LauncherWindow.Instance);
            Assert.Equal(1, shell.FindControl<Grid>("RootGrid")!.Opacity);
        }
        finally { ld.Deactivate(); }
    }, pumpUntilIdle: false);

    [Fact]
    public void BackToLauncher_TucksThePanel_AndIntakeOpensItOnTheTab() => Run(shell =>
    {
        CoreAccount.IsLoggedInProvider = () => true;
        CoreEntitlement.HasLabProvider = () => true;

        Assert.True(LauncherWindow.BackToLauncher(shell));
        Dispatcher.UIThread.RunJobs();
        var launcher = LauncherWindow.Instance!;
        Assert.True(launcher.IsVisible);
        Assert.False(shell.IsVisible);

        // Declutter 2026-11-15: the launcher opens on its two doors and no tiles; the Games door's page holds
        // WPF's destinations (LauncherCatalogue.Build): the Back Room, Terms & Conditioning, the one Breakout card, Piece by
        // Piece, Racing Thoughts, Down the Rabbit Hole, the Arcademy and Goon game hosts, then the VR page and the intake tab (WPF 7.4.7).
        Assert.Empty(Tiles(launcher));
        Seat(launcher);
        Assert.Equal(new[] { "backroom", "tc", "breakout", "piecebypiece", "race", "raceclassic", "dtrh", "arcademy", "goon", "vr", "intake" }, Tiles(launcher));
        var tile = launcher.FindControl<UniformGrid>("GamesGrid")!.Children[^1];
        Assert.Contains(Loc.Get("launcher_game_intake_title"), Texts(tile));
        Assert.Contains(Loc.Get("launcher_play"), Texts(tile));

        ClickPlay(tile);
        Dispatcher.UIThread.RunJobs();
        Assert.False(launcher.IsVisible);
        Assert.True(shell.IsVisible);
        Assert.Equal("gradedintake", shell.CurrentTab);
    });

    /// <summary>WPF 7.1.5 Tiles.cs:220: a press and release anywhere on the card runs Play; a press
    /// that ends off the card does not.</summary>
    [Fact]
    public void WholeCard_PressAndReleaseOnTheArt_Plays_ReleaseOffTheCardDoesNot() => Run(shell =>
    {
        CoreAccount.IsLoggedInProvider = () => true;
        CoreEntitlement.HasLabProvider = () => true;
        LauncherWindow.BackToLauncher(shell);
        Dispatcher.UIThread.RunJobs();
        var w = Seat(LauncherWindow.Instance!);
        var tile = w.FindControl<UniformGrid>("GamesGrid")!.Children[^1];
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var art = tile.TranslatePoint(new Point(tile.Bounds.Width / 2, tile.Bounds.Height / 4), w)!.Value;
        var off = tile.TranslatePoint(new Point(-40, tile.Bounds.Height / 4), w)!.Value;

        w.MouseDown(art, MouseButton.Left);
        w.MouseUp(off, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.IsVisible);
        Assert.False(shell.IsVisible);

        w.MouseDown(art, MouseButton.Left);
        w.MouseUp(art, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.False(w.IsVisible);
        Assert.True(shell.IsVisible);
        Assert.Equal("gradedintake", shell.CurrentTab);
    });

    /// <summary>WPF 7.1.5 GrowToFitTiles: overflowing tiles grow the window once, within the work area.</summary>
    [Fact]
    public void OverflowingTiles_GrowTheWindowOnce_WithinTheWorkArea() => Run(shell =>
    {
        CoreAccount.IsLoggedInProvider = () => true;
        LauncherWindow.BackToLauncher(shell);
        Dispatcher.UIThread.RunJobs();
        double old = LauncherWindow.Instance!.Bounds.Height;
        // The Games door's ten real tiles (WPF LauncherCatalogue: the Back Room and the Arcademy joined) overflow the 800 px
        // window, so seating it is the one grow; after it the block sits centred, or, when the work area caps the grow short
        // of it, scrolls from the top (WPF FitTiles).
        var w = Seat(LauncherWindow.Instance!);
        var grid = w.FindControl<UniformGrid>("GamesGrid")!;
        double grown = w.Height;
        Assert.True(grown > old + 1, $"{old} -> {grown}");
        var wa = w.Screens.ScreenFromWindow(w)!;
        Assert.True(grown <= wa.WorkingArea.Height / wa.Scaling + 0.5);
        Assert.InRange(w.Position.Y, wa.WorkingArea.Y, wa.WorkingArea.Bottom - (int)Math.Ceiling(grown * wa.Scaling));
        if (grid.VerticalAlignment == global::Avalonia.Layout.VerticalAlignment.Top)
            Assert.True(grown >= wa.WorkingArea.Height / wa.Scaling - 1, $"a scrolling grid needs the grow capped at the work area ({grown})");
        else Assert.Equal(global::Avalonia.Layout.VerticalAlignment.Center, grid.VerticalAlignment);

        // Once: more overflow scrolls rather than growing again, and a hand resize is never fought.
        for (int i = 0; i < 8; i++) grid.Children.Add(new Border());
        w.SeatGrid();
        Assert.Equal(grown, w.Height);
        Assert.Equal(global::Avalonia.Layout.VerticalAlignment.Top, grid.VerticalAlignment);
        w.Height = old;
        Dispatcher.UIThread.RunJobs();
        w.SeatGrid();
        Assert.Equal(old, w.Height);
    });

    /// <summary>WPF LauncherCatalogue.Build (:243-330): the same tiles in the same order, the Back Room and the
    /// Arcademy included; the Back Room never locked, the Arcademy padlocked below Lab.</summary>
    [Fact]
    public void TheGameTiles_AreWpfs_InWpfsOrder() => Run(_ =>
    {
        var lab = CoreEntitlement.HasLabProvider;
        try
        {
            Assert.Equal(new[] { "backroom", "tc", "breakoutdemo", "breakout", "piecebypiece", "race", "raceclassic", "dtrh", "arcademy", "goon", "vr", "intake" },
                LauncherWindow.VisibleCards.Select(c => c.Id).ToArray());
            Assert.False(LauncherWindow.Destinations["backroom"].Locked());
            CoreEntitlement.HasLabProvider = () => false;
            Assert.True(LauncherWindow.Destinations["arcademy"].Locked());
            CoreEntitlement.HasLabProvider = () => true;
            Assert.False(LauncherWindow.Destinations["arcademy"].Locked());
        }
        finally { CoreEntitlement.HasLabProvider = lab; }
    });

    /// <summary>WPF LauncherCatalogue.cs:330: the Goon door is the Games tile, always available and never
    /// locked; its Play opens the Goon window (#5489). CanStartGame also lists the palette row (SettingsPaletteIndex.cs:962).</summary>
    [Fact]
    public void GoonTile_PlayOpensTheGoonGame() => Run(shell =>
    {
        CoreAccount.IsLoggedInProvider = () => true;
        try
        {
            LauncherWindow.BackToLauncher(shell);
            Dispatcher.UIThread.RunJobs();
            var launcher = Seat(LauncherWindow.Instance!);
            Assert.True(LauncherWindow.CanStartGame("goon"));
            Assert.False(LauncherWindow.Destinations["goon"].Locked());
            var tile = launcher.FindControl<UniformGrid>("GamesGrid")!.Children.Single(c => Equals(c.Tag, "goon"));

            ClickPlay(tile);
            Dispatcher.UIThread.RunJobs();
            var goon = ConditioningControlPanel.Avalonia.Views.Games.GameWindow.OpenForTests("goon");
            Assert.NotNull(goon);
            Assert.EndsWith("/goon/index.html", goon!.PageUrl!.AbsolutePath);
        }
        finally { ConditioningControlPanel.Avalonia.Views.Games.GameWindow.CloseAllForPanic(); }
    });

    private static void ClickPlay(Control tile) =>
        tile.GetVisualDescendants().OfType<Button>().Single(b => !Equals(b.Tag, "tile-shortcut"))
            .RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    [Fact]
    public void Lockdown_TilePlayRefuses_LauncherStaysAndPanelStaysTucked() => Run(shell =>
    {
        CoreAccount.IsLoggedInProvider = () => true;
        CoreEntitlement.HasLabProvider = () => true;
        LauncherWindow.BackToLauncher(shell);
        Dispatcher.UIThread.RunJobs();
        var launcher = Seat(LauncherWindow.Instance!);
        var ld = LockdownService.Current = new LockdownService();
        try
        {
            ld.Activate(TimeSpan.FromMinutes(30));
            ClickPlay(launcher.FindControl<UniformGrid>("GamesGrid")!.Children[^1]);
            Dispatcher.UIThread.RunJobs();
            Assert.True(launcher.IsVisible);
            Assert.False(shell.IsVisible);
        }
        finally { ld.Deactivate(); }
    });

    private static bool LoginOpen(LauncherWindow w) =>
        w.OwnedWindows.Any(o => o is ConditioningControlPanel.Avalonia.Views.Dialogs.LoginDialog { IsVisible: true });

    private static void Raise(LauncherWindow w, string name) =>
        w.FindControl<Button>(name)!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    [Fact]
    public void Lockdown_SignedOutCardPress_AndSignInPillOpenNoLogin() => Run(shell =>
    {
        CoreAccount.IsLoggedInProvider = () => false;
        LauncherWindow.BackToLauncher(shell);
        Dispatcher.UIThread.RunJobs();
        var w = Seat(LauncherWindow.Instance!);
        var tile = w.FindControl<UniformGrid>("GamesGrid")!.Children[^1];
        // A real press/release on the art plate (not the Play button), as a user taps the card.
        void Press()
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var p = tile.TranslatePoint(new Point(tile.Bounds.Width / 2, tile.Bounds.Height / 4), w)!.Value;
            w.MouseDown(p, MouseButton.Left);
            w.MouseUp(p, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
        var ld = LockdownService.Current = new LockdownService();
        try
        {
            ld.Activate(TimeSpan.FromMinutes(30));
            Press();
            Assert.False(LoginOpen(w));
            Raise(w, "SignInPill");
            Dispatcher.UIThread.RunJobs();
            Assert.False(LoginOpen(w));
            // Control: the same press reaches the card once Lockdown ends.
            ld.Deactivate();
            Press();
            Assert.True(LoginOpen(w));
        }
        finally
        {
            ld.Deactivate();
            foreach (var o in w.OwnedWindows.ToList()) o.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Theory]
    [InlineData("PanelCta")]
    [InlineData("AccountChipButton")]
    public void Lockdown_PanelCtaAndAccountChip_LeaveThePanelTucked(string button) => Run(shell =>
    {
        CoreAccount.IsLoggedInProvider = () => true;
        LauncherWindow.BackToLauncher(shell);
        Dispatcher.UIThread.RunJobs();
        var w = LauncherWindow.Instance!;
        var ld = LockdownService.Current = new LockdownService();
        try
        {
            ld.Activate(TimeSpan.FromMinutes(30));
            Raise(w, button);
            Dispatcher.UIThread.RunJobs();
            Assert.True(w.IsVisible);
            Assert.False(shell.IsVisible);
        }
        finally { ld.Deactivate(); }
    });

    [Fact]
    public void SignedOut_TheCardAsksForSignIn_AndPlayLeavesThePanelTucked() => Run(shell =>
    {
        CoreAccount.IsLoggedInProvider = () => false;
        LauncherWindow.BackToLauncher(shell);
        Dispatcher.UIThread.RunJobs();
        var tile = Seat(LauncherWindow.Instance!).FindControl<UniformGrid>("GamesGrid")!.Children[^1];
        Assert.Contains(Loc.Get("launcher_sign_in"), Texts(tile));
        Assert.Contains(Loc.Get("launcher_pill_sign_in"), Texts(tile));
        Assert.False(shell.IsVisible);
    });

    [Fact]
    public void Lockdown_RefusesTheDoor() => Run(shell =>
    {
        var ld = LockdownService.Current = new LockdownService();
        ld.Activate(TimeSpan.FromMinutes(30));
        Assert.False(LauncherWindow.BackToLauncher(shell));
        Assert.True(shell.IsVisible);
        Assert.Null(LauncherWindow.Instance);
        ld.Deactivate();
    });

    [Fact]
    public void Close_HidesWhileThePanelIsUp_ExitsWhenNothingIsLeft() => Run(shell =>
    {
        LauncherWindow.BackToLauncher(shell);
        Dispatcher.UIThread.RunJobs();
        var launcher = LauncherWindow.Instance!;

        shell.Show();                               // the panel came back from the tray
        launcher.RequestClose();
        Assert.False(launcher.IsVisible);           // hidden, not exiting
        Assert.True(shell.IsVisible);

        var closed = false;
        shell.Closed += (_, _) => closed = true;
        LauncherWindow.Open();
        shell.Hide();
        launcher.RequestClose();                    // nothing running, panel tucked: leave
        Dispatcher.UIThread.RunJobs();
        Assert.True(closed);
    });
    [Fact]
    public void ClosingTheShell_ClosesTheHiddenLauncher() => Run(shell =>
    {
        LauncherWindow.BackToLauncher(shell);
        var launcher = LauncherWindow.Instance!;
        launcher.Hide();
        shell.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(LauncherWindow.Instance);       // gone, not a hidden window keeping the process up
    });

    [Fact]
    public void Close_HidesWhileTheEngineOrASessionRuns_MinimizesWithNoTray() => Run(shell =>
    {
        var oldSession = CoreSession.IsSessionRunningProvider;
        try
        {
            CoreSettings.Current.FlashEnabled = true;
            shell.StartEngine();
            LauncherWindow.BackToLauncher(shell);
            var launcher = LauncherWindow.Instance!;
            shell.TrayHostPresent = () => true;
            launcher.RequestClose();
            Assert.False(launcher.IsVisible);           // engine running: hide, not exit
            Assert.True(CoreEngine.IsRunning);

            CoreEngine.Stop();
            CoreSession.IsSessionRunningProvider = () => true;
            LauncherWindow.Open();
            launcher.RequestClose();
            Assert.False(launcher.IsVisible);           // session running: hide, not exit
            Assert.Same(launcher, LauncherWindow.Instance);   // hidden, not closed

            LauncherWindow.Open();
            shell.TrayHostPresent = () => false;
            launcher.RequestClose();
            Assert.True(launcher.IsVisible);            // no tray: the way back stays on the taskbar
            Assert.Equal(WindowState.Minimized, launcher.WindowState);
        }
        finally
        {
            CoreSession.IsSessionRunningProvider = oldSession;
            CoreEngine.Stop();
        }
    });

    // ---- slice 2: boot surface, second-instance handoff, tray row, skip box

    [Fact]
    public void BootIntoTheLauncher_TucksThePanel() => Run(shell =>
    {
        LauncherWindow.Boot = BootDecision.LauncherFirst;
        LauncherWindow.RouteBoot(shell);
        Dispatcher.UIThread.RunJobs();
        Assert.False(shell.IsVisible);
        Assert.True(LauncherWindow.Instance!.IsVisible);
        Assert.True(global::ConditioningControlPanel.Avalonia.Platform.StartupLadder.LauncherHolding);
        // restack b07 (#4413): a panel shown by a door other than the launcher's own OpenPanel still lets go.
        LauncherWindow.Instance!.Hide();
        shell.ShowFromTray();
        Assert.False(global::ConditioningControlPanel.Avalonia.Platform.StartupLadder.LauncherHolding);
    });

    [Fact]
    public void BootIntoAGame_OpensItsDestination_UnknownHereShowsTheTiles() => Run(shell =>
    {
        CoreAccount.IsLoggedInProvider = () => true;
        CoreEntitlement.HasLabProvider = () => true;
        LauncherWindow.Boot = BootDecision.GameFirst("intake");
        LauncherWindow.RouteBoot(shell);
        Dispatcher.UIThread.RunJobs();
        Assert.True(shell.IsVisible);
        Assert.Equal("gradedintake", shell.CurrentTab);
        Assert.False(LauncherWindow.Instance!.IsVisible);

        LauncherWindow.Boot = BootDecision.GameFirst("loom");   // a tool, never a --game target (LauncherCards.Find: games only)
        LauncherWindow.RouteBoot(shell);
        Dispatcher.UIThread.RunJobs();
        Assert.False(shell.IsVisible);
        Assert.True(LauncherWindow.Instance!.IsVisible);
    });

    [Fact]
    public void SecondInstance_RoutesTheSurfaceItNames() => Run(shell =>
    {
        // SkipToPanelBox saves true to this run's settings.json, which Run's fresh SettingsService reloads.
        CoreSettings.Current.LauncherSkipToPanel = false;
        LauncherWindow.RouteHandoff(shell, LauncherHandoff.Encode(new[] { "--launcher" }));
        Dispatcher.UIThread.RunJobs();
        var launcher = LauncherWindow.Instance!;
        Assert.True(launcher.IsVisible);
        Assert.False(shell.IsVisible);

        LauncherWindow.RouteHandoff(shell, LauncherHandoff.Encode(new[] { "--panel" }));
        Dispatcher.UIThread.RunJobs();
        Assert.True(shell.IsVisible);
        Assert.False(launcher.IsVisible);

        LauncherWindow.RouteHandoff(shell, "game:nope");
        Dispatcher.UIThread.RunJobs();
        Assert.True(launcher.IsVisible);

        // Bare relaunch with the panel tucked: the launcher, unless "open the panel directly".
        shell.Hide();
        LauncherWindow.RouteHandoff(shell, null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(shell.IsVisible);
        Assert.True(launcher.IsVisible);
        CoreSettings.Current.LauncherSkipToPanel = true;
        LauncherWindow.RouteHandoff(shell, null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(shell.IsVisible);
        Assert.False(launcher.IsVisible);
    });

    [Fact]
    public void SecondInstance_UnderLockdown_NeverTucksThePanel() => Run(shell =>
    {
        var ld = LockdownService.Current = new LockdownService();
        ld.Activate(TimeSpan.FromMinutes(30));
        LauncherWindow.RouteHandoff(shell, "launcher");
        Dispatcher.UIThread.RunJobs();
        Assert.True(shell.IsVisible);
        ld.Deactivate();
    });

    // Row B257: under a Lockdown a second launch naming a game only shows the panel: the game is not opened, and a
    // refused or unknown game no longer falls back to the launcher over the Lockdown.
    [Fact]
    public void SecondInstance_UnderLockdown_AGameHandoffOnlyShowsThePanel() => Run(shell =>
    {
        CoreAccount.IsLoggedInProvider = () => true;
        CoreEntitlement.HasLabProvider = () => true;
        var s = CoreSettings.Current;
        var oldLock = (s.LockdownDoseKeeperEnabled, s.LockdownPossessionEnabled, s.LockdownForceStrictLock, s.LockdownDisablePanicKey, s.LockdownBlockSystemKeys);
        s.LockdownDoseKeeperEnabled = s.LockdownPossessionEnabled = false;
        s.LockdownForceStrictLock = s.LockdownDisablePanicKey = s.LockdownBlockSystemKeys = false;
        var ld = LockdownService.Current = new LockdownService();
        try
        {
            shell.ShowFromTray();
            Dispatcher.UIThread.RunJobs();
            var tab = shell.CurrentTab;
            Assert.NotEqual("gradedintake", tab);
            ld.Activate(TimeSpan.FromMinutes(30));
            foreach (var payload in new[] { "game:intake", "game:nope" })
            {
                LauncherWindow.RouteHandoff(shell, payload);
                Dispatcher.UIThread.RunJobs();
                Assert.True(shell.IsVisible);
                Assert.Equal(tab, shell.CurrentTab);                              // the game's destination never opened
                Assert.False(ConditioningControlPanel.Avalonia.Views.Games.GameWindow.IsAnyOpen());                       // no game window
                Assert.False(LauncherWindow.Instance?.IsVisible == true, payload); // no launcher window
            }
        }
        finally
        {
            if (ld.IsActive) ld.Deactivate();
            (s.LockdownDoseKeeperEnabled, s.LockdownPossessionEnabled, s.LockdownForceStrictLock, s.LockdownDisablePanicKey, s.LockdownBlockSystemKeys) = oldLock;
        }
    });

    private static NativeMenuItem BackRow(MainShellWindow shell) => shell.BuildTrayMenu().Items.OfType<NativeMenuItem>()
        .Single(i => i.Header == Loc.Get("launcher_back_to_client"));

    [Fact]
    public void TrayBackRow_OnlyWhileTheLauncherIsInPlay_GreyedUnderLockdown() => Run(shell =>
    {
        Assert.False(BackRow(shell).IsVisible);             // a panel boot, launcher never built
        LauncherWindow.Boot = BootDecision.LauncherFirst;
        var row = BackRow(shell);
        Assert.True(row.IsVisible);
        Assert.True(row.IsEnabled);

        var ld = LockdownService.Current = new LockdownService();
        ld.Activate(TimeSpan.FromMinutes(30));
        Assert.False(BackRow(shell).IsEnabled);
        ld.Deactivate();

        row.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(shell.IsVisible);
        Assert.True(LauncherWindow.Instance!.IsVisible);
    });

    [Fact]
    public void SkipToPanelBox_ShowsAndSavesTheSetting() => Run(shell =>
    {
        CoreSettings.Current.LauncherSkipToPanel = false;
        var box = LauncherWindow.Open().FindControl<CheckBox>("SkipToPanel")!;
        Assert.False(box.IsChecked);
        Assert.Contains(Loc.Get("launcher_skip_to_panel"), Texts(box));
        box.IsChecked = true;
        box.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.True(CoreSettings.Current.LauncherSkipToPanel);
        // The click saved true to the run's settings.json; put it back so no later test inherits it.
        CoreSettings.Current.LauncherSkipToPanel = false;
        (CoreSettings.ServiceProvider?.Invoke() as SettingsService)?.SaveImmediate();
    });

    [Fact]
    public void BootHiddenPanel_KeepsTheCompanionTubeDown() => Run(_ =>
    {
        var old = CoreSettings.Current.AvatarEnabled;
        CoreSettings.Current.AvatarEnabled = true;
        var panel = new MainShellWindow { BuildingHiddenForBoot = true };   // as App's launcher boot
        try
        {
            panel.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(panel.Tube);                 // built, as WPF does on load
            Assert.False(panel.Tube!.IsVisible);        // but never on screen before the launcher
        }
        finally
        {
            panel.Close();
            CoreSettings.Current.AvatarEnabled = old;
        }
    });

    // ---- slice 3: account chip, mod pill, panel card status/stats (WPF LauncherWindow.xaml.cs:220-606)

    private static string? Text(LauncherWindow w, string name) => w.FindControl<TextBlock>(name)!.Text;

    [Fact]
    public void AccountChip_SignedInShowsNameInitialAndSp_SignedOutShowsThePill() => Run(shell =>
    {
        var s = CoreSettings.Current;
        s.UserDisplayName = "  bambi ";
        s.SkillPoints = 1234;
        CoreAccount.IsLoggedInProvider = () => true;
        LauncherWindow.BackToLauncher(shell);
        Dispatcher.UIThread.RunJobs();
        var w = LauncherWindow.Instance!;
        Assert.True(w.FindControl<Button>("AccountChipButton")!.IsVisible);
        Assert.False(w.FindControl<Button>("SignInPill")!.IsVisible);
        Assert.Equal("bambi", Text(w, "AccountName"));
        Assert.Equal("B", Text(w, "AvatarInitial"));
        Assert.True(w.FindControl<Button>("SpChip")!.IsVisible);
        Assert.Equal(1234.ToString("N0"), Text(w, "SpReadout"));
        Assert.False(w.FindControl<Image>("TierBadge")!.IsVisible);   // no Patreon tier here

        CoreAccount.IsLoggedInProvider = () => false;
        w.RefreshAccount();
        Assert.False(w.FindControl<Button>("AccountChipButton")!.IsVisible);
        Assert.True(w.FindControl<Button>("SignInPill")!.IsVisible);
        Assert.False(w.FindControl<Button>("SpChip")!.IsVisible);
    });

    [Fact]
    public void WalletChip_TracksBalanceAndSignIn() => Run(shell =>
    {
        CoreAccount.IsLoggedInProvider = () => false;
        LauncherWindow.BackToLauncher(shell);
        Dispatcher.UIThread.RunJobs();
        var w = LauncherWindow.Instance!;
        var chip = w.FindControl<Button>("SpChip")!;
        Assert.False(chip.IsVisible);
        CoreSettings.Current.SkillPoints = 1234;
        CoreAccount.IsLoggedInProvider = () => true;
        w.RefreshAccount();
        Assert.True(chip.IsVisible);
        Assert.Equal(1234.ToString("N0"), Text(w, "SpReadout"));
        CoreSettings.Current.SkillPoints = 5678;
        w.RefreshAccount();
        Assert.Equal(5678.ToString("N0"), Text(w, "SpReadout"));
        CoreAccount.IsLoggedInProvider = () => false;
        w.RefreshAccount();
        Assert.False(chip.IsVisible);
    });

    [Fact]
    public void WalletReadout_AnimatesOnShowAndChange_AndParks() => Run(shell =>
    {
        CoreAccount.IsLoggedInProvider = () => true;
        CoreSettings.Current.SkillPoints = 1000;
        LauncherWindow.BackToLauncher(shell);
        var w = LauncherWindow.Instance!;
        CoreSettings.Current.MotionLevel = MotionLevel.Full;
        w.Hide();
        w.Show();
        Assert.Equal(0.ToString("N0"), Text(w, "SpReadout"));
        w.StepFx(0.45);
        Assert.Equal(750.ToString("N0"), Text(w, "SpReadout"));
        w.StepFx(0.45);
        Assert.Equal(1000.ToString("N0"), Text(w, "SpReadout"));
        CoreSettings.Current.SkillPoints = 2000;
        w.RefreshAccount();
        w.StepFx(0.3);
        Assert.Equal(1750.ToString("N0"), Text(w, "SpReadout"));
        CoreSettings.Current.MotionLevel = MotionLevel.Off;
        w.StepFx(0.01);
        Assert.Equal(2000.ToString("N0"), Text(w, "SpReadout"));
        CoreSettings.Current.MotionLevel = MotionLevel.Reduced;
        CoreSettings.Current.SkillPoints = 3000;
        w.RefreshAccount();
        w.StepFx(0.3);
        Assert.Equal(2750.ToString("N0"), Text(w, "SpReadout"));
        w.Hide();
        Assert.Equal(3000.ToString("N0"), Text(w, "SpReadout"));
        Assert.False(w.FxTicking);
    }, pumpUntilIdle: false);

    [Fact]
    public void PanelCard_ShowsStatsAndRunningStatus_StopLinkStopsTheEngine() => Run(shell =>
    {
        var s = CoreSettings.Current;
        (s.PlayerLevel, s.PlayerXP, s.SkillPoints, s.TotalConditioningMinutes) = (3, 50, 7, 125);
        LauncherWindow.BackToLauncher(shell);
        Dispatcher.UIThread.RunJobs();
        var w = LauncherWindow.Instance!;
        Assert.Equal("3", Text(w, "StatLevel"));
        Assert.Equal("7", Text(w, "StatSparkles"));
        Assert.Equal("2h 05m", Text(w, "StatTime"));
        var need = XpCurve.GetXPForLevel(3, XpCurve.EpochOf(s));
        Assert.Equal(Loc.GetF("launcher_stat_xp", "50", ((int)need).ToString("N0")), Text(w, "XpCaption"));
        Assert.Equal(Loc.Get("launcher_panel_idle"), Text(w, "StatusText"));
        Assert.Equal(Loc.Get("launcher_panel_launch"), Text(w, "PanelCtaText"));
        var stop = w.FindControl<Button>("StopLink")!;
        Assert.False(stop.IsVisible);

        try
        {
            s.FlashEnabled = true;
            shell.StartEngine();
            w.RefreshStatus();
            Assert.True(CoreEngine.IsRunning);
            Assert.Equal(Loc.GetF("launcher_panel_running", CoreEngine.StartedUtc!.Value.ToLocalTime().ToString("HH:mm")),
                Text(w, "StatusText"));
            Assert.Equal(Loc.Get("launcher_panel_open"), Text(w, "PanelCtaText"));
            Assert.True(stop.IsVisible);

            stop.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.False(CoreEngine.IsRunning);
            Assert.Null(CoreEngine.StartedUtc);
            Assert.False(stop.IsVisible);
            Assert.Equal(Loc.Get("launcher_panel_idle"), Text(w, "StatusText"));
        }
        finally { CoreEngine.Stop(); }
    });

    [Fact]   // WPF LauncherWindow.xaml:51-54: every LauncherLink underlines under the pointer
    public void EveryLauncherLink_UnderlinesUnderThePointer() => Run(shell =>
    {
        LauncherWindow.BackToLauncher(shell);
        Dispatcher.UIThread.RunJobs();
        var w = LauncherWindow.Instance!;
        foreach (var name in new[] { "StopLink", "ShortcutLink", "DoorBack", "WhatsNewLink" })
        {
            var link = w.FindControl<Button>(name)!;
            var text = (TextBlock)link.Content!;
            Assert.Null(text.TextDecorations);
            ((IPseudoClasses)link.Classes).Set(":pointerover", true);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(global::Avalonia.Media.TextDecorations.Underline, text.TextDecorations);
            ((IPseudoClasses)link.Classes).Set(":pointerover", false);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(text.TextDecorations);
        }
    });

    [Fact]
    public void EngineStoppedOutsideLauncher_ImmediatelyRefreshesThePanelCard() => Run(shell =>
    {
        var oldHook = CoreEngine.StoppedHook;
        CoreEngine.StoppedHook = shell.OnEngineStopped;
        try
        {
            shell.StartEngine();
            Assert.True(CoreEngine.IsRunning);
            LauncherWindow.BackToLauncher(shell);
            var w = LauncherWindow.Instance!;
            Assert.True(w.FindControl<Button>("StopLink")!.IsVisible);
            Assert.Equal(Loc.Get("launcher_panel_open"), Text(w, "PanelCtaText"));

            CoreEngine.Stop(); // session or panic path, not the launcher's Stop button
            Assert.False(w.FindControl<Button>("StopLink")!.IsVisible);
            Assert.Equal(Loc.Get("launcher_panel_idle"), Text(w, "StatusText"));
            Assert.Equal(Loc.Get("launcher_panel_launch"), Text(w, "PanelCtaText"));
        }
        finally { CoreEngine.StoppedHook = oldHook; CoreEngine.Stop(); }
    });

    [Fact]
    public void BreakoutTiles_UseTheirBuiltInCovers() => Run(shell =>
    {
        LauncherWindow.BackToLauncher(shell);
        // WPF Tiles.cs:112-117: the one Breakout card wears the full game's portals cover, the unlisted demo card the
        // demo's; the Games door's reel shows the portals cover too (WPF Doors.cs:242).
        var w = Seat(LauncherWindow.Instance!);
        var tile = w.FindControl<UniformGrid>("GamesGrid")!.Children.Single(c => (string?)c.Tag == "breakout");
        // The art sits in the tile's sliding art host, under the tilt and sheen layers.
        var cover = Assert.Single(global::Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants((Border)tile).OfType<Image>());
        Assert.Same(ConditioningControlPanel.Avalonia.Helpers.BreakoutCardArt.Full, cover.Source);
        Assert.Equal(global::Avalonia.Media.Stretch.UniformToFill, cover.Stretch);
        Assert.Same(ConditioningControlPanel.Avalonia.Helpers.BreakoutCardArt.Demo, LauncherWindow.TileArt(LauncherCards.FindAny("breakoutdemo")!));
        var reel = LauncherWindow.DoorArts(new[] { LauncherCards.FindAny("breakout")! });
        Assert.Same(ConditioningControlPanel.Avalonia.Helpers.BreakoutCardArt.Full, Assert.Single(reel));
        Assert.Empty(LauncherWindow.DoorArts(new[] { LauncherCards.FindAny("breakoutdemo")! }));
    });

    [Fact]
    public void ChipHold_ReachesTheNumberOnAShortOdometer() => Run(shell =>
    {
        var s = CoreSettings.Current;
        var (oldIn, oldSp, oldMotion) = (CoreAccount.IsLoggedInProvider, s.SkillPoints, s.MotionLevel);
        try
        {
            CoreAccount.IsLoggedInProvider = () => true;
            (s.SkillPoints, s.MotionLevel) = (100, MotionLevel.Full);
            LauncherWindow.BackToLauncher(shell);
            shell.StepLauncherFade(1);
            var w = LauncherWindow.Instance!;
            w.RefreshAccount();
            for (int i = 0; i < 30; i++) w.StepFx(0.1);
            Assert.Equal("100", Text(w, "SpReadout"));
            // WPF SparkleFly.cs:54: MotionFx.Odometer(from, value, 0.12), not a snap.
            var hold = typeof(LauncherWindow).GetMethod("HoldChipCount", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            hold.Invoke(w, new object[] { 130 });
            Assert.Equal("100", Text(w, "SpReadout"));
            w.StepFx(0.04);
            Assert.InRange(int.Parse(Text(w, "SpReadout")!), 101, 129);
            w.StepFx(0.1);
            Assert.Equal("130", Text(w, "SpReadout"));
            // Already there: nothing restarts.
            hold.Invoke(w, new object[] { 130 });
            Assert.Equal("130", Text(w, "SpReadout"));
            typeof(LauncherWindow).GetMethod("ReleaseChipCount", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(w, new object[] { true });
            Assert.Equal("100", Text(w, "SpReadout"));
        }
        finally { (CoreAccount.IsLoggedInProvider, s.SkillPoints, s.MotionLevel) = (oldIn, oldSp, oldMotion); }
    });

    [Fact]
    public void LockdownVeil_IsTheTopLayer_OverTheEventCanvasesAndTheSheet_OutsideTheShake() => Run(shell =>
    {
        // WPF LauncherWindow.xaml:597-630: RootGrid holds the content, then the shockwave, trail and burst canvases,
        // then the veil, then the edge; the counter sheet mounts at the veil's index (xaml.cs:71), under it.
        LauncherWindow.BackToLauncher(shell);
        var w = LauncherWindow.Instance!;
        var root = w.FindControl<Panel>("RootGrid")!;
        var veil = w.FindControl<Border>("LockdownVeil")!;
        Assert.Same(root, veil.Parent);
        int at = root.Children.IndexOf(veil);
        foreach (var under in new[] { "ContentRoot", "ShockwaveCanvas", "TrailCanvas", "BurstLayer" })
            Assert.True(root.Children.IndexOf(w.FindControl<Control>(under)!) < at, under);
        Assert.Equal(at + 1, root.Children.IndexOf(w.FindControl<Control>("EdgeHost")!));
        var sheet = Assert.Single(root.Children, c => c.GetType().Name == "CounterSheetView");
        Assert.True(root.Children.IndexOf(sheet) < at);
        Assert.False(w.FindControl<Control>("ContentRoot")!.IsVisualAncestorOf(veil));   // the shake moves ContentRoot only
    });

    [Fact]
    public void ArtlessTools_WearTheGlyphPlate() => Run(shell =>
    {
        LauncherWindow.BackToLauncher(shell);
        // WPF BuildGlyphPlate (Tiles.cs:335-371): a radial in the hue, the perspective road at 0.22, the glyph 12 px
        // up from the centre with its glow (baked here, never an Effect on the tile), the plate itself unpainted.
        var w = LauncherWindow.Instance!;
        w.SeatDoorPage(LauncherDoor.Tools);
        var tile = (Border)w.FindControl<UniformGrid>("GamesGrid")!.Children.Single(c => (string?)c.Tag == "sessioneditor");
        var host = global::Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(tile).OfType<Panel>()
            .Single(p => p.Background is global::Avalonia.Media.RadialGradientBrush);
        var radial = (global::Avalonia.Media.RadialGradientBrush)host.Background!;
        Assert.Equal(0.85, radial.RadiusX.Scalar, 3);
        Assert.Equal(0.95, radial.RadiusY.Scalar, 3);
        Assert.Equal(0.3, radial.Center.Point.Y, 3);
        Assert.Null(((Panel)host.Parent!).Background);
        var road = global::Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(host).OfType<Canvas>().Single();
        Assert.Equal(0.22, road.Opacity, 3);
        Assert.Equal(6, road.Children.Count);
        var glyph = global::Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(host).OfType<TextBlock>().Single();
        Assert.Equal(LauncherCards.FindAny("sessioneditor")!.Glyph, glyph.Text);
        var mark = (Panel)glyph.Parent!;
        Assert.Equal(new Thickness(0, 0, 0, 12), mark.Margin);
        Assert.Equal(0.95, mark.Opacity, 3);
        Assert.NotNull(Assert.Single(mark.Children.OfType<Image>()).Source);
        Assert.Null(glyph.Effect);
        Assert.Null(tile.Effect);
    });

    [Fact]
    public void ModPill_ReadsTheActiveMod_ASwitchRepaintsThePillAndRedrawsTheTiles() => Run(shell =>
    {
        var snapshot = new CoreModsSnapshot();
        // Values too, not only keys: an earlier repaint may already own PinkColor at the top level, and the
        // switch below would leave the Dronification green there for every later test.
        var oldResources = Application.Current!.Resources.ToDictionary(x => x.Key, x => x.Value);
        try
        {
            CoreSettings.Current.ActiveModId = BuiltInMods.CCPDefaultId;
            global::ConditioningControlPanel.Avalonia.App.StartMods();
            var mods = global::ConditioningControlPanel.Avalonia.App.Mods!;
            LauncherWindow.BackToLauncher(shell);
            Dispatcher.UIThread.RunJobs();
            var w = Seat(LauncherWindow.Instance!);
            string Label() => LauncherModMenu.Label(Loc.Get("launcher_mod_label"), mods.ActiveMod.Name, "-");
            Assert.Equal(Label(), Text(w, "ModPillText"));
            var tileBefore = w.FindControl<UniformGrid>("GamesGrid")!.Children[^1];

            w.SwitchMod(BuiltInMods.DronificationId);
            Dispatcher.UIThread.RunJobs();   // the tile redraw is posted, as WPF's
            Assert.Equal(BuiltInMods.DronificationId, mods.ActiveModId);
            Assert.Equal(Label(), Text(w, "ModPillText"));
            Assert.NotSame(tileBefore, w.FindControl<UniformGrid>("GamesGrid")!.Children[^1]);
        }
        finally
        {
            foreach (var key in Application.Current.Resources.Keys.Where(k => !oldResources.ContainsKey(k)).ToList())
                Application.Current.Resources.Remove(key);
            foreach (var entry in oldResources) Application.Current.Resources[entry.Key] = entry.Value;
            snapshot.Dispose();
            global::ConditioningControlPanel.Avalonia.App.ResetReleaseContent();
            CoreSettings.Current.ActiveModId = BuiltInMods.CCPDefaultId;
        }
    });
    [Fact]
    public void Lockdown_StopLinkRefuses_EngineKeepsRunning() => Run(shell =>
    {
        LauncherWindow.BackToLauncher(shell);
        Dispatcher.UIThread.RunJobs();
        var w = LauncherWindow.Instance!;
        var ld = LockdownService.Current = new LockdownService();
        try
        {
            CoreSettings.Current.FlashEnabled = true;
            shell.StartEngine();
            ld.Activate(TimeSpan.FromMinutes(30));
            w.FindControl<Button>("StopLink")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.True(CoreEngine.IsRunning);
        }
        finally { ld.Deactivate(); CoreEngine.Stop(); }
    });

    [Fact]
    public void Lockdown_ModPillOpensNoMenu_AndSwitchModRefuses() => Run(shell =>
    {
        var snapshot = new CoreModsSnapshot();
        // Values too, not only keys: an earlier repaint may already own PinkColor at the top level, and the
        // switch below would leave the Dronification green there for every later test.
        var oldResources = Application.Current!.Resources.ToDictionary(x => x.Key, x => x.Value);
        var ld = LockdownService.Current = new LockdownService();
        try
        {
            CoreSettings.Current.ActiveModId = BuiltInMods.CCPDefaultId;
            global::ConditioningControlPanel.Avalonia.App.StartMods();
            LauncherWindow.BackToLauncher(shell);
            Dispatcher.UIThread.RunJobs();
            var w = LauncherWindow.Instance!;
            ld.Activate(TimeSpan.FromMinutes(30));
            var pill = w.FindControl<Button>("ModPill")!;
            pill.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Null(pill.ContextMenu);
            w.SwitchMod(BuiltInMods.DronificationId);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(BuiltInMods.CCPDefaultId, global::ConditioningControlPanel.Avalonia.App.Mods!.ActiveModId);
        }
        finally
        {
            ld.Deactivate();
            foreach (var key in Application.Current.Resources.Keys.Where(k => !oldResources.ContainsKey(k)).ToList())
                Application.Current.Resources.Remove(key);
            foreach (var entry in oldResources) Application.Current.Resources[entry.Key] = entry.Value;
            snapshot.Dispose();
            global::ConditioningControlPanel.Avalonia.App.ResetReleaseContent();
            CoreSettings.Current.ActiveModId = BuiltInMods.CCPDefaultId;
        }
    });

    [Fact]
    public void StatusTimer_StopsWhenTheLauncherHides() => Run(shell =>
    {
        LauncherWindow.BackToLauncher(shell);
        Dispatcher.UIThread.RunJobs();
        var w = LauncherWindow.Instance!;
        var timer = (DispatcherTimer)typeof(LauncherWindow)
            .GetField("_statusTimer", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;
        Assert.True(timer.IsEnabled);
        w.Hide();
        Assert.False(timer.IsEnabled);
    });

    /// <summary>Lane y46: the rail drawer's results and question outlive a fold now, so the panic pass folds the shell
    /// rail's drawer too ("shell-friends"), the launcher's twin.</summary>
    [Fact]
    public void Panic_FoldsTheShellRailsFriendsDrawer() => Run(shell =>
    {
        var chip = shell.FindControl<ConditioningControlPanel.Avalonia.Views.Controls.FriendsRailChip>("FriendsChip")!;
        if (!chip.IsOpen) chip.Toggle();
        Dispatcher.UIThread.RunJobs();
        Assert.True(chip.IsOpen);
        PanicSurfaces.All.Single(s => s.Id == "shell-friends").Stop(shell);
        Dispatcher.UIThread.RunJobs();
        Assert.False(chip.IsOpen);
        PanicSurfaces.All.Single(s => s.Id == "shell-friends").Stop(null);   // idle and off the desktop path: a no-op
    });

    /// <summary>Lane y46 item 1, WPF FriendsRailChip.cs:162-173: in the shell rail and in the launcher's bottom row,
    /// at each window's smallest size, the drawer rises from the chip's left edge (+4) and stays on the screen.
    /// Stills: y46-rail-drawer.png (one friend card open), y46-launcher-drawer.png.</summary>
    [Fact]
    public void FriendsDrawer_RisesFromTheChipsLeftEdgeInTheRailAndTheLauncher() => Run(shell =>
    {
        var (svc, _) = FriendsDrawerTests.Service();
        var oldHead = ConditioningControlPanel.Avalonia.Platform.FriendsHead.Service;
        var oldIn = CoreAccount.IsLoggedInProvider;
        try
        {
            CoreAccount.IsLoggedInProvider = () => true;
            ConditioningControlPanel.Avalonia.Platform.FriendsHead.Service = svc;
            var refresh = svc.RefreshAsync();
            while (!refresh.IsCompleted) Dispatcher.UIThread.RunJobs();
            (shell.Width, shell.Height, shell.Position) = (shell.MinWidth, shell.MinHeight, new PixelPoint(0, 0));
            Dispatcher.UIThread.RunJobs();
            var railChip = shell.FindControl<ConditioningControlPanel.Avalonia.Views.Controls.FriendsRailChip>("FriendsChip")!;
            Check(shell, railChip, "y46-rail-drawer.png", openCard: true);

            LauncherWindow.BackToLauncher(shell);
            Dispatcher.UIThread.RunJobs();
            var w = LauncherWindow.Instance!;
            (w.Width, w.Height, w.Position) = (w.MinWidth, w.MinHeight, new PixelPoint(0, 0));
            Dispatcher.UIThread.RunJobs();
            Check(w, w.FindControl<ConditioningControlPanel.Avalonia.Views.Controls.FriendsRailChip>("FriendsChip")!, "y46-launcher-drawer.png", openCard: false);
        }
        finally
        {
            ConditioningControlPanel.Avalonia.Platform.FriendsHead.Service = oldHead;
            CoreAccount.IsLoggedInProvider = oldIn;
            svc.Dispose();
        }

        static void Check(Window host, ConditioningControlPanel.Avalonia.Views.Controls.FriendsRailChip chip, string still, bool openCard)
        {
            if (!chip.IsOpen) chip.Toggle();
            Dispatcher.UIThread.RunJobs();
            Assert.True(chip.IsOpen);
            if (openCard) chip.Drawer.Toggle("u_on");
            Dispatcher.UIThread.RunJobs();
            var popup = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(chip.Drawer));
            var chipAt = chip.PointToScreen(new Point(0, 0));
            var drawerAt = chip.Drawer.PointToScreen(new Point(0, 0));
            Assert.InRange(drawerAt.X, chipAt.X + 3, chipAt.X + 5);
            var screen = host.Screens.ScreenFromVisual(host) ?? host.Screens.Primary;
            if (screen != null)
            {
                var area = screen.WorkingArea;
                Assert.True(drawerAt.Y >= area.Y, $"{still}: drawer top {drawerAt.Y} above the screen {area.Y}");
                Assert.True(drawerAt.X + chip.Drawer.Bounds.Width <= area.Right, $"{still}: drawer right edge off the screen");
            }
            FriendsDrawerStills.Save(host, popup, still);
            chip.CloseDrawer();
            Dispatcher.UIThread.RunJobs();
        }
    });

    /// <summary>The part of <paramref name="c"/> that can draw: its window rect cut by every clipping ancestor.</summary>
    private static Rect VisibleRect(Control c, TopLevel top)
    {
        var p = c.TranslatePoint(new Point(0, 0), top)!.Value;
        var r = new Rect(p, c.Bounds.Size);
        for (var a = c.GetVisualParent(); a != null && a != top; a = a.GetVisualParent())
            if (a.ClipToBounds && a is Control ac && ac.TranslatePoint(new Point(0, 0), top) is { } ap)
                r = r.Intersect(new Rect(ap, ac.Bounds.Size));
        return r;
    }

    /// <summary>GAPS Y10-R: at the launcher's minimum 1000x680 the stats row is shorter than the three numbers and the
    /// XP bar. WPF (LauncherWindow.xaml:552, VerticalAlignment Center in a star row) keeps the strip centred and clips
    /// it to the row (layout clipping), so nothing of it reaches the Launch button; this head used to lay it on past
    /// the row and draw the labels and the bar under the button. At 1280x800 it fits and sits centred in its row.</summary>
    [Theory]
    [InlineData(1000, 680, true)]
    [InlineData(1280, 800, false)]
    public void TheStatsStripStaysInItsRowAndCentred(int width, int height, bool overflows) => Run(_ =>
    {
        var lw = new LauncherWindow { Width = width, Height = height };
        try
        {
            lw.Show();
            for (int i = 0; i < 3; i++) { Dispatcher.UIThread.RunJobs(); lw.UpdateLayout(); }
            var strip = (Control)lw.FindControl<Border>("XpTrack")!.GetVisualParent()!;
            var slot = (Control)strip.GetVisualParent()!;
            var cta = lw.FindControl<Button>("PanelCta")!;
            Assert.Equal(overflows, strip.DesiredSize.Height > slot.Bounds.Height + 0.5);
            var ctaTop = cta.TranslatePoint(new Point(0, 0), lw)!.Value.Y;
            var visible = VisibleRect(strip, lw);
            Assert.True(visible.Bottom <= ctaTop + 0.5, $"strip draws to {visible.Bottom:0.#}, Launch starts at {ctaTop:0.#}");
            // Centred like WPF: the strip's middle is its row's middle, whether it fits or overhangs.
            var stripMid = strip.TranslatePoint(new Point(0, strip.Bounds.Height / 2), lw)!.Value.Y;
            var rowMid = slot.TranslatePoint(new Point(0, slot.Bounds.Height / 2), lw)!.Value.Y;
            Assert.InRange(stripMid - rowMid, -1, 1);
        }
        finally { lw.Close(); }
    });
}
