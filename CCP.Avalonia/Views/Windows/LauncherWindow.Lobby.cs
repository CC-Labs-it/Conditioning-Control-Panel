using System;
using System.Linq;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Avalonia.VisualTree;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Avalonia.Helpers;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using ConditioningControlPanel.Avalonia.Views.Games;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Lobby;
using ConditioningControlPanel.Services.UI;
using Env = ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.GoonGame;

namespace ConditioningControlPanel.Avalonia.Views.Windows;

public partial class LauncherWindow
{
    internal Func<LobbyPoll> CreateLobby = AvailableSubjectsTabView.BuildLobby;
    internal Func<LobbyGates> ReadLobbyGates = () => LobbyGates.From(Platform.FriendsHead.Identity() != null,
        TierGate.HasPremium, TierGate.RequiresPremium(Loc.Get("tab_remote_control"), "remote").Allowed);
    internal Func<LobbyRow, Window?> OpenLobbyGame = row => row.Game switch
    {
        LobbyGame.Chess => GameWindow.OpenChessLobby("join", row.Key),
        LobbyGame.Goon => GameWindow.LaunchGoon(duckMainWindow: true, joinCode: row.Key),   // WPF Lobby.cs:262
        _ => GameWindow.LaunchFriendRace(row.Key),
    };
    // One claim path: the Subjects page client (honest user agent, merged-account recovery). The url holds the PIN.
    internal Func<string, System.Threading.CancellationToken, System.Threading.Tasks.Task<string?>> ClaimLobbySubject =
        async (key, ct) => await new RemoteDirectoryClaimClient().ClaimAsync(key, ct) is { Status: RemoteClaimStatus.Success } r
            ? r.SessionUrl : null;
    internal Func<string, bool> OpenLobbyUrl = Platform.ExternalOpener.Open;
    private LobbyPoll? _lobby;
    private DispatcherTimer? _lobbyTimer;
    private IDisposable? _lobbyLease;
    private System.Threading.CancellationTokenSource? _lobbyClaim;

    private void StartLobby()
    {
        HookLobbyDrop();
        if (_lobby == null)
        {
            _lobby = CreateLobby();
            _lobby.Changed += PaintLobby;
        }
        PaintLobby(_lobby.Snapshot);
        _ = _lobby.RefreshAsync();
        _lobbyTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _lobbyTimer.Tick -= LobbyTick;
        _lobbyTimer.Tick += LobbyTick;
        _lobbyTimer.Start();
        // WPF LauncherWindow.OpenTables.cs:58-71: the Goon "N open" badge rides the same visible-only 60 s clock.
        if (!_openTablesHooked) { GoonOpenTables.Changed += OnOpenTablesChanged; _openTablesHooked = true; }
        _ = GoonOpenTables.RefreshAsync();
    }

    private void LobbyTick(object? sender, EventArgs e)
    {
        _ = _lobby?.RefreshAsync();
        _ = GoonOpenTables.RefreshAsync();
    }
    private void StopLobby()
    {
        _lobbyTimer?.Stop();
        if (_openTablesHooked) { GoonOpenTables.Changed -= OnOpenTablesChanged; _openTablesHooked = false; }
        LobbyDrop.IsOpen = false;
        _lobbyLease?.Dispose();
        _lobbyLease = null;
    }
    private bool _openTablesHooked;
    private Border? _openTablesBadge;

    /// <summary>WPF LauncherWindow.OpenTables.cs:32-56: the badge for a playable Goon tile, null for every other tile. It is
    /// built visible as WPF's is, so a count already known when the tiles are built arrives with its tile; only a badge
    /// that appears later staggers in on its own (OpenTables.cs:95-100).</summary>
    private Border? OpenTablesBadgeFor(string id, bool show)
    {
        if (id != "goon") return null;
        if (!show) return _openTablesBadge = null;
        _openTablesBadge = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0xFF, 0x5F, 0xA2)), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 2, 9, 3), Margin = new Thickness(10, 10, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false, Tag = "launcher-open-tables", RenderTransform = new TranslateTransform(),
            Child = new TextBlock { FontSize = 12, FontWeight = FontWeight.Bold, FontFamily = new FontFamily("Fredoka, Segoe UI"),
                Foreground = new SolidColorBrush(Color.FromRgb(0x2A, 0x06, 0x18)) },
        };
        PaintOpenTables(GoonOpenTables.Latest);
        return _openTablesBadge;
    }

    private void OnOpenTablesChanged(OpenTablesReply reply) => Dispatcher.UIThread.Post(() => PaintOpenTables(reply));

    /// <summary>WPF LauncherWindow.OpenTables.cs:92-101: hidden at zero; a badge that appears staggers in.</summary>
    private void PaintOpenTables(OpenTablesReply reply)
    {
        if (_openTablesBadge is not { Child: TextBlock text, RenderTransform: TranslateTransform slide } badge) return;
        int n = GoonOpenTables.OpenCount(reply);
        bool was = badge.IsVisible;
        badge.IsVisible = n > 0;
        if (n <= 0) return;
        text.Text = Loc.GetF("launcher_goon_open", n);
        if (was || !Env.AllowTransitions) return;
        // WPF MotionFx.StaggerIn for one element: 220 ms fade (Gentle floor), 10 px rise over 260 ms.
        badge.Transitions = slide.Transitions = null;
        badge.Opacity = 0;
        slide.Y = 10;
        badge.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty,
            Duration = TimeSpan.FromSeconds(EntranceFadeSeconds), Easing = new QuadraticEaseOut() } };
        slide.Transitions = new Transitions { new DoubleTransition { Property = TranslateTransform.YProperty,
            Duration = TimeSpan.FromMilliseconds(260), Easing = new QuadraticEaseOut() } };
        Dispatcher.UIThread.Post(() => { badge.Opacity = 1; slide.Y = 0; }, DispatcherPriority.Render);
    }

    private void PaintLobby(LobbySnapshot snapshot)
    {
        NavBadges.Set(NavSections.Social, snapshot.OpenCount);
        LobbyChip.Opacity = LobbyChipOpacity(snapshot.OpenCount, NavBadges.Seen(NavSections.Social));
        LobbyChipText.Text = snapshot.OpenCount > 0
            ? Loc.GetF("launcher_lobby_open", snapshot.OpenCount) : Loc.Get("launcher_lobby");
        // WPF PaintLobbyChip refills the drop with every change, open or not.
        FillLobbyDrop(snapshot);
    }

    private bool _lobbyKeyed, _lobbyDropHooked;

    /// <summary>The drop's popup (WPF LauncherWindow.Lobby.cs:66-86) and its rows (tests).</summary>
    internal Popup LobbyDropPopup => LobbyDrop;
    internal StackPanel LobbyDropPanel => LobbyDropRows;

    /// <summary>WPF ToggleLobbyDrop: the chip opens and closes the drop, freshly painted. Stricter here, kept: never
    /// under Lockdown. A drop opened from the keyboard puts the focus on its first button.</summary>
    private void LobbyChip_Click(object? sender, RoutedEventArgs e)
    {
        bool keyed = _lobbyKeyed;
        _lobbyKeyed = false;
        if (MainShellWindow.LockdownActive || _lobby == null) return;
        HookLobbyDrop();
        if (LobbyDrop.IsOpen) { LobbyDrop.IsOpen = false; return; }
        PaintLobby(_lobby.Snapshot);
        LobbyDrop.IsOpen = true;
        // Keyboard opening puts the focus on the first Join (or "Open lobby"), once the drop's root is up.
        if (keyed)
            Dispatcher.UIThread.Post(() =>
            {
                if (LobbyDrop.IsOpen && LobbyDropRows.GetLogicalDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyEnabled) is { } first)
                    first.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Input);
    }

    private void HookLobbyDrop()
    {
        if (_lobbyDropHooked) return;
        _lobbyDropHooked = true;
        LobbyChip.AddHandler(KeyDownEvent, (_, e) => { if (e.Key is Key.Enter or Key.Space) _lobbyKeyed = true; }, RoutingStrategies.Tunnel);
        LobbyDrop.Opened += (_, _) =>
        {
            _lobbyLease ??= _lobby?.Watch();
            // Opening the drop is seeing the tables: the chip dims until more open.
            NavBadges.MarkSeen(NavSections.Social);
            LobbyChip.Opacity = LobbyChipOpacity(NavBadges.Get(NavSections.Social), NavBadges.Seen(NavSections.Social));
            FadeInLobbyDrop();
        };
        LobbyDrop.Closed += (_, _) => { _lobbyLease?.Dispose(); _lobbyLease = null; };
    }

    /// <summary>WPF PopupAnimation.Fade when transitions are allowed (it opens without one otherwise, and closes at
    /// once either way, as WPF's does). Gentle Visuals only lengthens it.</summary>
    private void FadeInLobbyDrop()
    {
        LobbyDropShell.Transitions = null;
        if (!Env.AllowTransitions) { LobbyDropShell.Opacity = 1; return; }
        LobbyDropShell.Opacity = 0;
        LobbyDropShell.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty,
            Duration = TimeSpan.FromMilliseconds(GentleVisuals.FadeMs(LobbyDropFadeMs)), Easing = new LinearEasing() } };
        Dispatcher.UIThread.Post(() => LobbyDropShell.Opacity = 1, DispatcherPriority.Render);
    }

    /// <summary>WPF's Popup fade length (PopupAnimation.Fade).</summary>
    private const int LobbyDropFadeMs = 150;

    internal static double LobbyChipOpacity(int count, int seen) =>
        count <= 0 || NavBadges.IsFresh(count, seen) ? 1.0 : MainShellWindow.NavBadgeSeenOpacity + 0.15;

    private static readonly FontFamily LobbyFont = new("Fredoka, Segoe UI");

    /// <summary>WPF FillLobbyDrop (Lobby.cs:153-178): at most six joinable tables, friends first, then "Open lobby" in
    /// #FF9CC8; with none, the empty line at 0.75.</summary>
    private void FillLobbyDrop(LobbySnapshot snapshot)
    {
        var panel = LobbyDropRows;
        panel.Children.Clear();
        var rows = snapshot.Joinable.Take(6).ToList();
        if (rows.Count == 0)
            panel.Children.Add(LobbyLine(Loc.Get(snapshot.SignedIn ? "lobby_empty_open" : "lobby_signed_out"), 13, 0.75, new Thickness(6, 4, 6, 10)));
        var gates = ReadLobbyGates();
        foreach (var row in rows) panel.Children.Add(LobbyDropRow(new LobbyCardView(row, gates)));

        var label = LobbyLine(Loc.Get("launcher_lobby_open_page"), 13, 1, new Thickness(0));
        label.Foreground = LobbyOpenPageInk;
        var open = new Button
        {
            Content = label, Theme = (ControlTheme)this.FindResource("LauncherBareButton")!,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0), Tag = "lobby-open-page",
        };
        AutomationProperties.SetName(open, label.Text);
        open.Click += (_, e) =>
        {
            e.Handled = true;
            LobbyDrop.IsOpen = false;
            OpenPanel(p => p.ShowTab("availablesubjects"));
        };
        panel.Children.Add(open);
    }

    private static readonly IBrush LobbyOpenPageInk = new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0x9C, 0xC8));
    private static readonly IBrush LobbyIconRim = new ImmutableSolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
    private static readonly IBrush LobbyKeyBase = new ImmutableSolidColorBrush(Color.FromRgb(0xB2, 0x3A, 0x6B));
    private static readonly IBrush LobbyKeyInk = new ImmutableSolidColorBrush(Color.FromRgb(0x2A, 0x06, 0x18));
    private static IBrush Vertical(Color top, Color bottom) => new ImmutableLinearGradientBrush(
        new[] { new ImmutableGradientStop(0, top), new ImmutableGradientStop(1, bottom) },
        startPoint: new RelativePoint(0, 0, RelativeUnit.Relative), endPoint: new RelativePoint(0, 1, RelativeUnit.Relative));
    // WPF LinearGradientBrush(a, b, 90): top to bottom.
    private static readonly IBrush LobbyKeyFace = Vertical(Color.FromRgb(0xFF, 0x8C, 0xC0), Color.FromRgb(0xFF, 0x5F, 0xA2));
    private static readonly IBrush LobbyCardFill = Vertical(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x0C, 0xFF, 0xFF, 0xFF));
    private static readonly IBrush LobbyCardRim = Vertical(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF));

    /// <summary>WPF DropRow (Lobby.cs:180-262): the Lobby page's card. The game's art in a 36 px rimmed square, the
    /// title in Fredoka, the line at 0.72, and a Join key: a pink gradient face on a darker base that travels 3 px
    /// down while pressed. The card lifts 1.02 on hover.</summary>
    private Border LobbyDropRow(LobbyCardView card)
    {
        var row = card.Row;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var icon = new Border
        {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center, BorderBrush = LobbyIconRim, BorderThickness = new Thickness(1),
            Background = card.ArtBrush,
        };
        var title = LobbyLine(card.Title, 14, 1, new Thickness(0));
        title.FontFamily = LobbyFont;
        title.FontWeight = FontWeight.SemiBold;
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, LobbyLine(card.Line, 11.5, 0.72, new Thickness(0, 1, 0, 0)) } };
        Grid.SetColumn(text, 1);

        var travel = new TranslateTransform();
        // WPF ButtonText puts a padlock before Join on a locked table; the Lobby page draws that padlock as an icon.
        var words = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        if (card.Locked && row.CanJoin)
            words.Children.Add(new ConditioningControlPanel.Avalonia.Controls.IconGlyph
            {
                Kind = IconKind.LockClosed, Size = 12, Foreground = LobbyKeyInk,
                VerticalAlignment = VerticalAlignment.Center,
            });
        words.Children.Add(new TextBlock
        {
            Text = card.ButtonText, FontFamily = LobbyFont, FontSize = 13, FontWeight = FontWeight.Bold, Foreground = LobbyKeyInk,
        });
        var face = new Border
        {
            CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 4, 14, 5), Margin = new Thickness(0, 0, 0, 3),
            RenderTransform = travel, Background = LobbyKeyFace, Child = words,
        };
        var key = new Grid();
        key.Children.Add(new Border { CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 3, 0, 0), Background = LobbyKeyBase });
        key.Children.Add(face);
        var join = new Button
        {
            Content = key, Theme = (ControlTheme)this.FindResource("LauncherBareButton")!,
            Opacity = card.ButtonOpacity, VerticalAlignment = VerticalAlignment.Center, Tag = "lobby-join",
        };
        AutomationProperties.SetName(join, card.ButtonText + ", " + card.Title);
        join.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(join).Properties.IsLeftButtonPressed) travel.Y = 3;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        join.AddHandler(InputElement.PointerReleasedEvent, (_, _) => travel.Y = 0, RoutingStrategies.Tunnel, handledEventsToo: true);
        join.PointerExited += (_, _) => travel.Y = 0;
        join.PointerCaptureLost += (_, _) => travel.Y = 0;
        join.Click += (_, e) => { e.Handled = true; LobbyDrop.IsOpen = false; JoinLobbyRow(row); };
        Grid.SetColumn(join, 2);
        grid.Children.Add(icon); grid.Children.Add(text); grid.Children.Add(join);

        var frame = new Border
        {
            CornerRadius = new CornerRadius(13), Padding = new Thickness(8, 7, 8, 7), Background = LobbyCardFill,
            BorderBrush = LobbyCardRim, BorderThickness = new Thickness(1), Child = grid, Margin = new Thickness(0, 0, 0, 6),
            Tag = "lobby-row",
        };
        var scale = new ScaleTransform(1, 1);
        frame.RenderTransform = scale;
        void Lift(bool on)
        {
            // WPF MotionFx.HoverLift: 1.02 over 150 ms, quad out; snaps with transitions off.
            scale.Transitions = Env.AllowTransitions ? new Transitions
            {
                new DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = TimeSpan.FromMilliseconds(150), Easing = new QuadraticEaseOut() },
                new DoubleTransition { Property = ScaleTransform.ScaleYProperty, Duration = TimeSpan.FromMilliseconds(150), Easing = new QuadraticEaseOut() },
            } : null;
            scale.ScaleX = scale.ScaleY = on ? 1.02 : 1;
        }
        frame.PointerEntered += (_, _) => Lift(true);
        frame.PointerExited += (_, _) => Lift(false);
        return frame;
    }

    /// <summary>WPF Line (Lobby.cs:264-272): white words at an opacity, trimmed.</summary>
    private static TextBlock LobbyLine(string text, double size, double opacity, Thickness margin) => new()
    {
        Text = text, FontSize = size, Foreground = Brushes.White, Opacity = opacity, Margin = margin,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };
    private void JoinLobbyRow(LobbyRow row)
    {
        if (MainShellWindow.LockdownActive || !row.CanJoin || string.IsNullOrEmpty(row.Key)) return;
        var gates = ReadLobbyGates();
        if (!gates.SignedIn || !gates.CanJoin(row.Game))
        {
            OpenSignIn();
            return;
        }
        if ((row.Game == LobbyGame.Chess || row.Game == LobbyGame.Goon) && MainShellWindow.LeashBlocksGames)
        {
            OpenPanel(p => p.PresentLeashGateFromLauncher());
            return;
        }
        if (row.Game == LobbyGame.Chess) HandoffLobbyGame(OpenLobbyGame(row), "piecebypiece");
        else if (row.Game == LobbyGame.Goon && GoonJoinCode.Normalize(row.Key) != null) HandoffLobbyGame(OpenLobbyGame(row), "goon");
        else if (row.Game == LobbyGame.Race && RaceJoinLink.IsRoomId(row.Key)) _ = OpenLobbyGame(row);
        else if (row.Game == LobbyGame.Remote) _ = ClaimRemoteLobby(row.Key!);
    }
    /// <summary>WPF JoinFromDrop (Lobby.cs:259-266) ends in LauncherHost.LaunchGame for chess and Goon: the launcher hides
    /// behind the game and the game becomes what Continue offers next (LauncherHost.cs:380-381, NoteLaunched).</summary>
    private void HandoffLobbyGame(Window? game, string launcherId)
    {
        HandoffGame(game, launcherId);
        if (game != null && ConditioningControlPanel.Services.Launcher.LauncherCards.FindAny(launcherId) is { } card) NoteLaunched(card);
    }

    /// <summary>WPF MainWindow.ClaimRemoteSubjectAsync (MainWindow.RemoteControl.cs:499). Lockdown starting
    /// mid-claim cancels it, and a url that still comes back is not opened through the veil.</summary>
    private async System.Threading.Tasks.Task ClaimRemoteLobby(string key)
    {
        var token = (_lobbyClaim ??= new System.Threading.CancellationTokenSource()).Token;
        string? url = null;
        try { url = await ClaimLobbySubject(key, token); }
        catch (OperationCanceledException) { }
        if (string.IsNullOrEmpty(url)) return;   // WPF :501: no claim, no lobby refresh (a 409 re-fetches its own list only)
        if (!token.IsCancellationRequested && !MainShellWindow.LockdownActive) OpenLobbyUrl(url);
        _ = _lobby?.RefreshAsync();
    }
    internal static void CancelLobbyClaimForPanic()
    {
        Instance?.CancelLobbyClaim();
        if (Instance is { } w) w.LobbyDrop.IsOpen = false;   // like launcher-notes and launcher-friends: no join card survives a panic
    }

    private void CancelLobbyClaim()
    {
        _lobbyClaim?.Cancel();
        _lobbyClaim = null;
    }

}
