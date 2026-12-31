// PORTED from ConditioningControlPanel/Controls/Friends/FriendsDrawer.cs (+ .Honesty, .Blocked, .Presence):
// your head with the presence switch, the list (online, requests,
// offline, blocked), a friend's card with the menu (squelch, remove and block after a confirm,
// report), request answers, add by code and your own code. Driven only by IFriendsService.
// The send pickers (poke / invite / watch) are in FriendsDrawer.Pickers.cs.
// Open goon tables are in FriendsDrawer.Tables.cs.
// The "What happened" feed and the send trails are in FriendsDrawer.Feed.cs.
// The blocked fallback and once-only presence ask share Core rules with WPF.
// The rail drawer hosts the leash section (Tabs.LeashTabView asDrawer: offers, own card, held
// cards, WPF LeashDrawerSection.cs); the Friends page leaves it to the Leash page.
// Rows carry the WPF hover wash and sheen (AttachHover); a friend card hosts the leash offer chip (FriendLeashOffer.cs). A word WPF throws outside the drawer
// (FriendsLanding.Tell) is a FloatingWord over the rail chip's window (OwnerWindow).
using System;
using System.Linq;
using System.Collections.Generic;
using Avalonia.Input.Platform;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.Dares;
using ConditioningControlPanel.Controls.Friends;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Friends;

namespace ConditioningControlPanel.Avalonia.Views.Controls;

public sealed partial class FriendsDrawer : Border
{
    // WPF FriendsLook's palette.
    internal static readonly IBrush Raised = Rgb(0x2C, 0x14, 0x50), Line = Rgb(0x3A, 0x2A, 0x5E), Line2 = Rgb(0x4D, 0x3A, 0x78),
        Text = Rgb(0xF1, 0xEA, 0xFF), Muted = Rgb(0xA3, 0x95, 0xC4), Dim = Rgb(0x6F, 0x62, 0x9A), Lilac = Rgb(0xB9, 0x9C, 0xFF),
        Pink = Rgb(0xFF, 0x5F, 0xB4), Mint = Rgb(0x5F, 0xFF, 0xD0), Gold = Rgb(0xFF, 0xCF, 0x6B), Red = Rgb(0xFF, 0x5F, 0x7A),
        MintInk = Rgb(0x06, 0x2A, 0x1F), Foot = Rgb(0x16, 0x0E, 0x29), OfflineDot = Rgb(0x4A, 0x3F, 0x66),
        ButtonHover = Rgb(0x3A, 0x1F, 0x66), PanelRing = Rgb(0x1C, 0x12, 0x33);
    internal static readonly IBrush HeadBrush = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.FromRgb(0x2C, 0x14, 0x50), 0), new GradientStop(Color.FromRgb(0x1C, 0x12, 0x33), 1) },
    }.ToImmutable();   // a shared static brush must not belong to the thread that first touched the class
    internal static readonly FontFamily Display = new("Fredoka, Segoe UI"), Mono = new("Consolas, Courier New");
    private static IBrush Rgb(byte r, byte g, byte b) => new ImmutableSolidColorBrush(Color.FromRgb(r, g, b));
    public const double DrawerWidth = 300, DrawerMaxHeight = 548;
    /// <summary>The page body's widest: a list wider than this reads as a table, not a list (WPF PageMaxWidth).</summary>
    public const double PageMaxWidth = 620;

    /// <summary>True when this drawer is the body of the Social > Friends PAGE rather than the rail
    /// chip's popup: it fills its column, leaves the leash to the Leash page, and never claims
    /// Escape (on a page Escape belongs to the panic key, nothing to fold). WPF feda9c907.</summary>
    internal bool AsPage { get; }

    internal static Cursor? Hand() { try { return new Cursor(StandardCursorType.Hand); } catch { return null; } }
    private readonly Func<IFriendsService?> _resolve;
    private IFriendsService? _svc;
    private bool _subscribed, _isOpen, _showBlocked, _folded;
    private TopLevel? _watchedTop;
    private string? _openId;
    private (string Id, string What)? _confirm;
    private readonly Dictionary<string, (string Text, bool Good)> _results = new();
    private readonly Border _head = new(), _addBox = new(), _foot = new();
    private readonly Border _ask = new() { Tag = "friends-presence-ask", Margin = new Thickness(10, 8, 10, 0) };
    private readonly StackPanel _list = new();
    private readonly TextBox _codeBox = new();
    private readonly Button _addGo;
    private readonly TextBlock _addResult = Label("", 11.5, Muted, Display);
    public event Action? CloseRequested;
    public event Action? SettingsRequested;
    public event Action? SignInRequested;
    /// <summary>The "Invite them" link: the host opens the invites card (WPF LauncherHost.OpenPanelInvites).</summary>
    public event Action? InvitesRequested;
    private readonly TextBlock _inviteLine;
    /// <summary>WPF RefreshInviteLine: subscribers only (an invite week holds no codes).</summary>
    internal Func<bool> OffersInviteLink { get; set; } = () => ConditioningControlPanel.Services.Invites.InviteTicketRule.OffersInviteLink(
        CoreAccount.HasPremiumAccess, ConditioningControlPanel.Services.ProviderSubscription.IsInviteWeekOnly(AccountSeed.Patreon, AccountSeed.SubscribeStar, CoreSettings.Current));
    internal Tabs.LeashTabView? LeashSection { get; }
    public FriendsDrawer() : this(null) { }
    internal FriendsDrawer(IFriendsService? service, bool asPage = false)
    {
        AsPage = asPage;
        _resolve = service != null ? () => service : () => FriendsHead.Service;
        _svc = _resolve();
        OwnerWindow = () => TopLevel.GetTopLevel(this) as Window;
        CopyText = async text =>
        {
            try
            {
                if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return false;
                await clipboard.SetTextAsync(text);
                return true;
            }
            catch { return false; }
        };
        if (asPage) (MaxWidth, CornerRadius) = (PageMaxWidth, new CornerRadius(16));
        else
        {
            (Width, MaxHeight, CornerRadius) = (DrawerWidth, DrawerMaxHeight, new CornerRadius(16));
            // WPF FriendsDrawer.cs:111-114 DropShadowEffect (Blur 30, Depth 10 down, Opacity 0.55) as BoxShadow (P82).
            BoxShadow = new BoxShadows(new BoxShadow { OffsetX = 0, OffsetY = 10, Blur = 30, Color = Color.FromArgb(0x8C, 0, 0, 0) });
            EscapeClaim.Mark(this); // WPF FriendsDrawer.cs:163-175: only the popup folds on Escape.
        }
        Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.FromRgb(0x24, 0x17, 0x42), 0), new GradientStop(Color.FromRgb(0x1C, 0x12, 0x33), 1) },
        };
        (BorderBrush, BorderThickness, ClipToBounds, Focusable) = (Line2, new Thickness(1), false, true);
        // WPF FriendsLook.Pill: a disabled pill keeps its own (usually transparent) face and fades to 0.4.
        // Fluent's disabled state would paint the grey ButtonBackgroundDisabled plate instead.
        Styles.Add(new Style(x => x.OfType<Button>().Class(PillClass).Class(":disabled")) { Setters = { new Setter(OpacityProperty, 0.4) } });
        Styles.Add(new Style(x => x.OfType<Button>().Class(PillClass).Class(":disabled").Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, new TemplateBinding(Button.BackgroundProperty)),
                new Setter(ContentPresenter.BorderBrushProperty, new TemplateBinding(Button.BorderBrushProperty)),
                new Setter(ContentPresenter.ForegroundProperty, new TemplateBinding(Button.ForegroundProperty)),
            },
        });
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto") };
        if (!asPage)
        {
            LeashSection = new Tabs.LeashTabView(() => Platform.LeashHead.Service, asDrawer: true, () => OwnerWindow());
            _leashBody.Child = LeashSection;
            LeashSection.Changed += FillLeashFold;
        }
        var (scroll, top, line) = (new ScrollViewer { Content = LeashSection == null ? _list : new StackPanel { Children = { _leashFold, _list } }, Padding = new Thickness(6, 4, 6, 8), MinHeight = 120 }, new Thickness(0, 1, 0, 0), Line);
        (_head.Background, _head.CornerRadius, _head.BorderBrush, _head.BorderThickness, _head.Padding) = (HeadBrush, new CornerRadius(15, 15, 0, 0), line, new Thickness(0, 0, 0, 1), new Thickness(12, 12, 12, 10));
        (_addBox.IsVisible, _addBox.Tag, _addBox.Padding, _addBox.BorderBrush, _addBox.BorderThickness) = (false, "friends-add-box", new Thickness(10, 8, 10, 8), line, top);
        (_foot.Background, _foot.BorderBrush, _foot.BorderThickness, _foot.CornerRadius, _foot.Padding) = (Foot, line, top, new CornerRadius(0, 0, 15, 15), new Thickness(8));
        Grid.SetRow(_ask, 1);
        Grid.SetRow(scroll, 2);
        Grid.SetRow(_addBox, 3);
        Grid.SetRow(_foot, 4);
        root.Children.AddRange(new Control[] { _head, _ask, scroll, _addBox, _foot });
        Child = new Grid { Children = { root, _linkFx } };
        // WPF BuildAddBox: friend code, token or pasted first-party link.
        (_codeBox.FontFamily, _codeBox.Tag) = (Mono, "friends-code-box");
        (_codeBox.MaxLength, _codeBox.FontSize, _codeBox.Foreground, _codeBox.Background) = (64, 14, Text, Ground);
        (_codeBox.BorderBrush, _codeBox.CaretBrush, _codeBox.Padding, _codeBox.VerticalContentAlignment) = (Line2, Lilac, new Thickness(6, 3, 6, 3), VerticalAlignment.Center);
        ToolTip.SetTip(_codeBox, Loc.Get("friends_add_hint"));
        _addGo = Pill(Loc.Get("friends_add_go"), Mint, MintInk, "friends-add-go", Mint, Mint);
        _addGo.IsEnabled = false;
        // WPF FriendsDrawer.cs:1050-1052: radius 8, padding 12,4, FriendsLook.Pill's 13 pt.
        _addGo.Padding = new Thickness(12, 4, 12, 4);
        if (_addGo.Content is TextBlock addWords) addWords.FontSize = 13;
        _addGo.Margin = new Thickness(6, 0, 0, 0);
        _addGo.Click += (_, _) => _ = AddByCodeAsync();
        var prefix = Label(FriendsDrawerRules.CodePrefix, 14, Dim, Mono);
        prefix.Margin = new Thickness(0, 0, 4, 0);
        prefix.Tag = "friends-code-prefix";
        prefix.VerticalAlignment = VerticalAlignment.Center;
        var boxBefore = "";
        bool normalising = false;
        _codeBox.TextChanged += (_, _) =>
        {
            if (normalising) return;
            var raw = _codeBox.Text ?? "";
            var (n, isToken) = FriendsLinkRules.BoxText(raw, raw.Length == boxBefore.Length + 1);
            boxBefore = n;
            normalising = true;
            if (n != raw) { _codeBox.Text = n; _codeBox.CaretIndex = n.Length; }
            normalising = false;
            prefix.IsVisible = !isToken;
            _addGo.IsEnabled = n.Length == (isToken ? FriendsLinkRules.TokenLength : FriendsDrawerRules.CodeLength);
        };
        _codeBox.KeyDown += (_, e) => { if (e.Key == Key.Enter && _addGo.IsEnabled) { _ = AddByCodeAsync(); e.Handled = true; } };
        var addRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(_codeBox, 1);
        Grid.SetColumn(_addGo, 2);
        addRow.Children.AddRange(new Control[] { prefix, _codeBox, _addGo });
        _addResult.Margin = new Thickness(2, 5, 0, 0);
        _addResult.Tag = "friends-add-result";
        // No account yet? A subscriber has an invite code for that (WPF FriendsDrawer.cs:1065-1088): a Segoe UI
        // line whose last words are a pink underlined Hyperlink opening the invites card. Shown only to subscribers.
        _inviteLine = LinkLine(Loc.Get("friends_invite_line") + " ", Loc.Get("friends_invite_link"), () => InvitesRequested?.Invoke(), "friends-invite-line");
        _addBox.Child = new StackPanel { Children = { addRow, _addResult, _inviteLine, NewLinkLine() } };
        // Esc closes the add box, then the drawer (WPF OnKey). A page never claims it.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || AsPage) return;
            EscapeClaim.Taken();
            if (_addBox.IsVisible && _codeBox.IsFocused) _addBox.IsVisible = false;
            else if (_picker != null) { _picker = null; Render(); }
            else CloseRequested?.Invoke();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        AttachedToVisualTree += (_, _) => WatchTopLevel(TopLevel.GetTopLevel(this));
        DetachedFromVisualTree += (_, _) => { WatchTopLevel(null); OnClosed(); };
        Render();
    }
    private void WatchTopLevel(TopLevel? top)
    {
        if (ReferenceEquals(_watchedTop, top)) return;
        if (_watchedTop != null) _watchedTop.Closed -= OnTopLevelClosed;
        _watchedTop = top;
        if (_watchedTop != null) _watchedTop.Closed += OnTopLevelClosed;
    }
    private void OnTopLevelClosed(object? sender, EventArgs e)
    {
        WatchTopLevel(null);
        OnClosed();
    }
    internal IFriendsService? Service => _svc;

    /// <summary>The name in the header (WPF App.UserDisplayName, else "you").</summary>
    internal Func<string> MeName { get; set; } = () =>
        string.IsNullOrWhiteSpace(CoreAccount.DisplayName) ? Loc.Get("friends_you") : CoreAccount.DisplayName!.Trim();
    // WPF FriendsDrawer.cs:1222: the account's Basic/Prime plate.
    // WPF FriendsDrawer.cs:1230: your own frame and picture, signed in only.
    internal Func<ConditioningControlPanel.Services.PlayerLook?> MeLook { get; set; } = () =>
    {
        try
        {
            if (!CoreAccount.IsLoggedIn) return null;
            var own = Windows.MainShellWindow.SanitizeOwnWardrobe(CoreSettings.Current.ProfileCosmetics);
            return new ConditioningControlPanel.Services.PlayerLook(own.AvatarId, own.FrameId);
        }
        catch { return null; }
    };
    internal Func<int> MeTier { get; set; } = () => FriendsDrawerRules.DisplayTier((int)(AccountSeed.Patreon?.CurrentTier ?? ConditioningControlPanel.Models.PatreonTier.None));
    public void OnOpened()
    {
        (_isOpen, _folded) = (true, false);
        LeashSection?.SetDrawerOpen(true);
        Rebind();
        try { _svc?.SetDrawerOpen(true); } catch { }
        if (_svc?.Available == true) _ = SafeRefreshAsync();
        try { if (_svc?.Available == true) StartTables(); } catch { }
        Render();
        PlayEntrance();   // WPF FriendsDrawer.cs:197
        Dispatcher.UIThread.Post(() => Focus());
    }
    public void OnClosed()
    {
        (_isOpen, _folded, _openId, _confirm, _picker, _addBox.IsVisible, _foldTurned) = (false, true, null, null, null, false, null);
        try { _svc?.SetDrawerOpen(false); } catch { }
        Unsubscribe(); // a folded drawer redraws nothing (OnOpened re-subscribes); also stops the tables poll
        FeedFolded();
        StopLoops();
        StopAmbient();
        StopLinkNoteTimer();
        _copyReset?.Dispose();
        _copyReset = null;
        // WPF FriendsDrawer.cs:203-213: the worded results and their 5 s holds outlive the fold, so a drawer
        // reopened inside the hold still says "Sent" (or the error). Only a panic forgets them (ForgetForPanic).
        _linkFx.Children.Clear();
        LeashSection?.SetDrawerOpen(false);
    }

    /// <summary>Panic: the worded results, their holds and a pending question go at once (stricter than WPF,
    /// which never clears them on a panic; called where a panic folds this drawer).</summary>
    internal void ForgetForPanic()
    {
        foreach (var t in _resultTimers.Values) t.Dispose();
        _resultTimers.Clear();
        _results.Clear();
        _confirm = null;
    }
    private void Rebind()
    {
        var next = _resolve();
        if (!ReferenceEquals(next, _svc)) { Unsubscribe(); _svc = next; }
        if (_subscribed || _svc == null) return;
        _svc.SnapshotChanged += OnSnapshot;
        _svc.SentTrailsChanged += OnTrailsChanged;
        _subscribed = true;
    }
    public void Unsubscribe()
    {
        if (_subscribed && _svc != null) { _svc.SnapshotChanged -= OnSnapshot; _svc.SentTrailsChanged -= OnTrailsChanged; }
        _subscribed = false;
        _copyReset?.Dispose();
        _copyReset = null;
        UnhookDares();
        StopTables();
    }
    private async Task SafeRefreshAsync()
    {
        try { if (_svc != null) await _svc.RefreshAsync(); }
        catch (Exception ex) { Serilog.Log.Debug("[Friends] refresh failed: {E}", ex.Message); }
    }
    internal void Render()
    {
        var snap = FriendsSnapshot.Empty;
        try { if (_svc?.Available == true) snap = _svc.Snapshot ?? FriendsSnapshot.Empty; } catch { }
        _last = snap;
        RenderHead();
        RenderAsk();
        RenderList(snap);
        StartAmbient();
        FillLeashFold();
        RenderFoot(snap);
    }
    private bool Shared() { try { return _svc?.Available == true && _svc.PresenceShared; } catch { return false; } }
    private void RenderHead()
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var name = MeName();
        var avatar = Avatar(name, 40, _svc?.Available == true ? Shared() : null, MeLook());   // WPF FriendsDrawer.cs:304
        avatar.Margin = new Thickness(0, 0, 10, 0);
        var who = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var nameLine = new StackPanel { Orientation = Orientation.Horizontal };
        nameLine.Children.Add(Label(name, 16, Text, Display, FontWeight.SemiBold));
        if (TierPlate(MeTier(), 15) is { } plate) nameLine.Children.Add(plate);
        who.Children.Add(nameLine);
        if (_svc?.Available != true)
            who.Children.Add(Tagged(Label(Loc.Get("friends_me_signed_out"), 12, Muted), "friends-me-status"));
        else
        {
            // The status line IS the presence switch (WPF FriendsDrawer.Presence.cs).
            bool shared = Shared();
            var words = Label(Loc.Get(shared ? "friends_me_sharing" : "friends_me_hidden"), 12, shared ? Mint : Muted);
            words.Tag = "friends-me-status-text";
            var dot = new Ellipse { Width = 7, Height = 7, Fill = shared ? Mint : OfflineDot, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            var pill = Pill(new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, words } }, Brushes.Transparent, Muted, "friends-me-status", Line);
            // WPF FriendsDrawer.Presence.cs:62-63: radius 9, padding 7,2,8,2.
            (pill.CornerRadius, pill.Padding) = (new CornerRadius(9), new Thickness(7, 2, 8, 2));
            pill.HorizontalAlignment = HorizontalAlignment.Left;
            pill.Margin = new Thickness(0, 3, 0, 0);
            ToolTip.SetTip(pill, Loc.Get("friends_presence_toggle_tip"));
            pill.Click += (_, _) => TogglePresence();
            who.Children.Add(pill);
        }
        Grid.SetColumn(who, 1);
        g.Children.Add(avatar);
        g.Children.Add(who);
        _head.Child = g;
    }

    /// <summary>WPF FriendsDrawer.RenderAsk: choosing No is an answer, never a request to ask again.</summary>
    private void RenderAsk()
    {
        _ask.Child = null;
        _ask.IsVisible = false;
        if (!FriendsPresenceAsk.ShouldAsk(_svc?.Available == true, Shared(), PresenceAsk.Asked())) return;
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Wrap(Label(Loc.Get("friends_presence_ask"), 12.5, Text, null, FontWeight.SemiBold)));
        var sub = Wrap(Label(Loc.Get("friends_presence_ask_sub"), 11, Muted));
        sub.Margin = new Thickness(0, 2, 0, 0);
        words.Children.Add(sub);
        var yes = Pill(Loc.Get("friends_presence_yes"), Mint, MintInk, "friends-presence-yes", Mint, Mint);
        var no = Pill(Loc.Get("friends_presence_no"), Raised, Text, "friends-presence-no", Line2);
        foreach (var b in new[] { yes, no }) { b.FontSize = 12; b.CornerRadius = new CornerRadius(8); b.Padding = new Thickness(9, 3, 9, 3); }
        no.Margin = new Thickness(6, 0, 0, 0);
        yes.Click += (_, _) => AnswerPresence(true);
        no.Click += (_, _) => AnswerPresence(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0), Children = { yes, no } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { words, buttons } };
        Grid.SetColumn(buttons, 1);
        _ask.Child = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x1F, 0x5F, 0xFF, 0xD0)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x5F, 0xFF, 0xD0)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 6, 6, 6), Child = grid,
        };
        _ask.IsVisible = true;
    }

    private void AnswerPresence(bool shared)
    {
        if (shared) FriendsPresenceSetting.Write(true, _svc, _ => { }, PresenceAsk.MarkAsked);
        else PresenceAsk.MarkAsked();
        Render();
    }

    internal void TogglePresence()
    {
        if (_svc?.Available != true) return;
        // WPF FriendsDrawer.Presence.cs:76-81, same Core rule; answering here counts as answering the ask
        var next = !FriendsPresenceSetting.Read(_svc, () => false);
        FriendsPresenceSetting.Write(next, _svc, _ => { }, () => PresenceAsk.MarkAsked());
        Render();
    }
    private void RenderList(FriendsSnapshot snap)
    {
        _list.Children.Clear();
        _rows.Clear();
        _avatars.Clear();
        if (_svc?.Available != true)
        {
            var box = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(18, 28, 18, 28) };
            var line = EmptyLine(Loc.Get("friends_signed_out"));
            line.Margin = new Thickness(0, 0, 0, 12);
            // WPF SignInBlock: mint border, radius 10, padding 16,6, 13pt.
            var btn = Pill(Loc.Get("friends_sign_in"), Mint, MintInk, "friends-sign-in", Mint, Mint);
            (btn.Padding, btn.CornerRadius, btn.HorizontalAlignment) = (new Thickness(16, 6, 16, 6), new CornerRadius(10), HorizontalAlignment.Center);
            if (btn.Content is TextBlock t) t.FontSize = 13;
            btn.Click += (_, _) => SignInRequested?.Invoke();
            box.Children.Add(line);
            box.Children.Add(btn);
            _list.Children.Add(box);
            return;
        }
        AddFeed();
        AddDares();
        var (online, offline) = FriendsDrawerRules.Split(snap);
        (online, offline) = FriendsDrawerRules.HostingFirst(online, offline, f => TableFor(f) != null);
        if (_openId != null && !Contains(snap, _openId)) (_openId, _picker) = (null, null);
        if (_confirm is { } c && !Contains(snap, c.Id)) _confirm = null;
        if (online.Count > 0)
        {
            Section("friends_section_online", online.Count);
            foreach (var f in online) _list.Children.Add(FriendRow(f));
        }
        // Requests sit above the offline list: they are something to answer.
        int req = snap.Incoming.Count + snap.Outgoing.Count;
        if (req > 0)
        {
            Section("friends_section_requests", req);
            foreach (var r in snap.Incoming) _list.Children.Add(RequestRow(r, incoming: true));
            foreach (var r in snap.Outgoing) _list.Children.Add(RequestRow(r, incoming: false));
        }
        if (offline.Count > 0)
        {
            Section("friends_section_offline", offline.Count);
            foreach (var f in offline) _list.Children.Add(FriendRow(f));
        }
        if (online.Count + offline.Count + req == 0 && !_showBlocked) _list.Children.Add(AsPage ? PageEmptyBlock() : EmptyLine(Loc.Get("friends_empty")));
        if (!_showBlocked) return;
        var blocked = FriendsBlockList.Shared.Rows(FriendsBlockList.Account(), snap.Blocked);   // WPF reads it only while shown
        Section("friends_section_blocked", blocked.Count);
        if (blocked.Count == 0)
            // WPF FriendsDrawer.Blocked.cs:191-196: margin 10,4,10,8.
            _list.Children.Add(Spaced(Tagged(Wrap(Label(Loc.Get(snap.Blocked != null ? "friends_blocked_none" : "friends_blocked_empty"), 11.5, Muted)), "friends-blocked-empty"), new Thickness(10, 4, 10, 8)));
        foreach (var b in blocked) _list.Children.Add(BlockedRow(b));
    }
    private static bool Contains(FriendsSnapshot snap, string id)
    {
        foreach (var f in snap.Friends) if (f.Id == id) return true;
        return false;
    }
    private void Section(string key, int count)
    {
        var g = new Grid { Margin = new Thickness(8, 10, 8, 4) };
        var t = Label(Loc.Get(key).ToUpperInvariant(), 10, Dim, Mono);
        var n = Label(count.ToString(), 10, Dim, Mono);
        n.HorizontalAlignment = HorizontalAlignment.Right;
        g.Children.Add(t);
        g.Children.Add(n);
        _list.Children.Add(g);
    }
    private Control FriendRow(Friend f)
    {
        bool open = _openId == f.Id;
        var table = TableFor(f);
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("38,*,Auto"), Background = Brushes.Transparent, Tag = "friends-row-head" };
        // WPF e0065f6b76 FriendsDrawer.cs:535: the header (never the open card) says what a right-click holds.
        ToolTip.SetTip(top, Loc.Get(DaresSnap().Available ? "friends_row_tip_dare" : "friends_row_tip"));
        var avatar = _avatars[f.Id] = Avatar(f.Name, 38, f.Online || table != null, f.Look, f.AvatarUrl);   // WPF FriendsDrawer.cs:538
        if (!f.Online && table == null) avatar.Opacity = 0.55;
        var mid = new StackPanel { Margin = new Thickness(10, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        var nameLine = new StackPanel { Orientation = Orientation.Horizontal };
        nameLine.Children.Add(Label(f.Name, 14, f.Online ? Text : Muted, Display, FontWeight.Medium));
        if (TierPlate(f.Tier, 12) is { } plate) nameLine.Children.Add(plate);
        if (f.Squelched)
        {
            var sq = Tagged(Label(Loc.Get("friends_squelched_tag"), 9, Dim, Mono), "friends-squelched");
            sq.Margin = new Thickness(6, 1, 0, 0);
            nameLine.Children.Add(sq);
        }
        AddPlatformMarks(nameLine, f);
        mid.Children.Add(nameLine);
        mid.Children.Add(table != null ? HostingLine() : ActivityLine(f));
        // What you last sent them and how far it got (sent, arrived, seen, answered).
        if (TrailLine(f) is { } trail) mid.Children.Add(trail);
        Grid.SetColumn(mid, 1);
        top.Children.Add(avatar);
        top.Children.Add(mid);
        if (LockChip(f) is { } lockChip) { Grid.SetColumn(lockChip, 2); top.Children.Add(lockChip); }
        if (table != null)
        {
            top.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            var join = TableJoinButton(f, table);
            Grid.SetColumn(join, 3);
            top.Children.Add(join);
        }
        var outer = new StackPanel { Children = { top } };
        if (open) outer.Children.Add(Card(f));
        if (_results.TryGetValue(f.Id, out var res))
        {
            var line = Tagged(Label(res.Text, 11.5, res.Good ? Mint : Gold, Display), "friends-result");
            line.Margin = new Thickness(48, 4, 0, 0);
            outer.Children.Add(line);
        }
        var row = new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 1),
            Background = open ? Raised : Brushes.Transparent, Cursor = Hand(),
            Tag = "friends-row:" + f.Id, Child = outer, ContextMenu = Menu(f),
        };
        if (table != null && !open) DressHostingRow(row);
        AttachHover(row, open);
        _rows[f.Id] = row;
        // A click on the row (not inside the open card) opens or folds its card.
        row.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            if (e.Source is Visual source && source.GetSelfAndVisualAncestors().OfType<Control>().Any(c => Equals(c.Tag, "friends-card"))) return;
            Toggle(f.Id); e.Handled = true;
        };
        return row;
    }
    private TextBlock ActivityLine(Friend f)
    {
        var t = new TextBlock { FontSize = 11.5, Foreground = Muted, TextTrimming = TextTrimming.CharacterEllipsis, Tag = "friends-activity" };
        if (f.Online)
        {
            // WPF "● " presence pip, a Fluent circle here (fluent-icons 2026-10-10).
            t.Inlines!.Add(new InlineUIContainer(new IconGlyph { Kind = IconKind.Circle, Variant = IconVariant.Filled, Size = 8, Foreground = Mint, Margin = new Thickness(0, 0, 5, 0) })
                { BaselineAlignment = BaselineAlignment.Center });
            t.Inlines.Add(new global::Avalonia.Controls.Documents.Run(Loc.Get(FriendsDrawerRules.ActivityKey(f.Presence.Activity))));
        }
        else
        {
            var (key, arg) = FriendsDrawerRules.SeenKey(f.Presence.LastSeen, DateTimeOffset.UtcNow);
            t.Text = arg is int n ? Loc.GetF(key, n) : Loc.Get(key);
        }
        return t;
    }
    // WPF Controls/Friends/FriendsDrawer.cs:1189: keep the selected friend open.
    internal string? OpenId => _openId;
    internal void OpenOn(string friendId)
    {
        if (_openId != friendId) Toggle(friendId);
    }

    internal void Toggle(string friendId)
    {
        // WPF FriendsDrawer.cs:1196-1202: folding or switching a card clears the picker only. A Remove / Block
        // question stays (Blocked.cs:34-39 draws it again when that card reopens); a drawer fold forgets it (OnClosed).
        _openId = _openId == friendId ? null : friendId;
        _picker = null;
        Render();
        // WPF FriendsDrawer.cs:1201, Juice.cs:59-63: the card that just opened grows in under its row.
        if (_openId != null && FeedMotionAmount > 0 && _rows.TryGetValue(_openId, out var row)) StaggerIn(new[] { row });
    }

    /// <summary>The open card: the menu one press away, or the Remove / Block question.</summary>
    private Control Card(Friend f)
    {
        var card = new StackPanel { Margin = new Thickness(0, 8, 0, 2), Background = Brushes.Transparent, Tag = "friends-card" };
        // WPF FriendsDrawer.cs:668-695 keeps actions, the leash chip and More above the question.
        card.Children.Add(CardActions(f));
        if (FriendLeashOffer.Create(f, Render) is { } offer) card.Children.Add(offer);
        if (_confirm is { } c && c.Id == f.Id)
        {
            bool block = c.What == "block";
            var keep = Pill(Loc.Get("friends_confirm_keep"), Raised, Text, "friends-confirm-keep", Line2);
            keep.Click += (_, _) => { FriendsSfx.Click(); _confirm = null; Render(); };   // WPF FriendsDrawer.Blocked.cs:112
            var yes = Pill(Loc.Get(block ? "friends_menu_block" : "friends_confirm_yes_remove"), Red, Rgb(0x2A, 0x06, 0x10), "friends-confirm-yes", Red, Red);
            yes.Margin = new Thickness(6, 0, 0, 0);
            keep.Padding = yes.Padding = new Thickness(10, 3, 10, 3);
            yes.Click += async (_, _) => await ConfirmAsync(f.Id, f.Name, c.What);
            card.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0x5F, 0x7A)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0x5F, 0x7A)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 7, 7, 7), Tag = "friends-confirm:" + c.What,
                // WPF FriendsDrawer.Blocked.cs:76-96: box margin 0,6,0,2, the sub-line 0,2,0,6, Keep / Yes padding 10,3.
                Margin = new Thickness(0, 6, 0, 2),
                Child = new StackPanel
                {
                    Children =
                    {
                        Wrap(Label(Loc.GetF(block ? "friends_confirm_block" : "friends_confirm_remove", f.Name), 12.5, Text, null, FontWeight.SemiBold)),
                        Spaced(Tagged(Wrap(Label(Loc.Get(block ? "friends_confirm_block_sub" : "friends_confirm_remove_sub"), 11, Muted)), "friends-confirm-sub"), new Thickness(0, 2, 0, 6)),
                        new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { keep, yes } },
                    },
                },
            });
        }
        else if (_picker != null)
        {
            // WPF 67fadbf70f: the open picker lands in a tray labelled with its action.
            var tray = DareLook.Tray(Loc.Get("friends_action_" + _picker), Picker(f), "friends-tray:" + _picker);
            tray.Margin = new Thickness(0, 2, 0, 0);
            card.Children.Add(tray);
        }
        return card;
    }

    /// <summary>Right-click and "more" (WPF BuildMenu): squelch, remove, block, report by reason.</summary>
    private ContextMenu Menu(Friend f)
    {
        var items = new List<Control>();
        foreach (var id in FriendsDrawerRules.MenuItems(f.Squelched, DaresSnap().Available))
        {
            if (id == null) { items.Add(new Separator { Background = Line }); continue; }
            var mi = MenuItem(id);
            if (id == "dare") DressDareItem(mi);
            if (id == "report")
            {
                var subs = new List<MenuItem>();
                foreach (var reason in ReportReason.All)
                {
                    var sub = MenuItem("report_" + reason);
                    sub.Click += async (_, _) => await ReportAsync(f.Id, reason);
                    subs.Add(sub);
                }
                mi.ItemsSource = subs;
            }
            else mi.Click += async (_, _) => await RunMenuAsync(f, id);
            items.Add(mi);
        }
        return SkinnedMenu(items, "friends-menu:" + f.Id);
    }
    /// <summary>WPF BuildMenu (FriendsDrawer.Pickers.cs:325-370) and BuildRequestMenu (.Honesty.cs:80-90) skin.</summary>
    private static ContextMenu SkinnedMenu(IEnumerable<Control> items, string tag) => new()
    {
        ItemsSource = items, Tag = tag, Background = new SolidColorBrush(Color.FromRgb(0x22, 0x16, 0x41)),
        BorderBrush = Line2, Foreground = Text, FontFamily = Display, FontSize = 13.5,
    };
    private static MenuItem MenuItem(string id) => new()
    {
        Header = new TextBlock { Text = Loc.Get(id == "dare" ? "dares_menu_dare" : "friends_menu_" + id) }, Tag = "friends-menu-item:" + id,
        Foreground = id is "block" or "report" ? Red : Text, Background = Brushes.Transparent,
    };

    internal async Task RunMenuAsync(Friend f, string what)
    {
        if (what == "dare") { OpenDareSlip(f); return; }   // WPF FriendsDrawer.Pickers.cs:408
        if (_svc == null) return;
        // WPF AskConfirm (FriendsDrawer.Blocked.cs:66-75): the question opens with a click and forgets the send picker.
        if (what is "remove" or "block") { FriendsSfx.Click(); _confirm = (f.Id, what); _openId = f.Id; _picker = null; Render(); return; }
        ActResult r = ActResult.TryLater;
        try { r = await _svc.SetSquelchAsync(f.Id, what == "squelch"); }
        catch (Exception ex) { Serilog.Log.Debug("[Friends] menu {What} failed: {E}", what, ex.Message); }
        // WPF FriendsDrawer.Pickers.cs:395-401: click after success, denied after refusal.
        if (r == ActResult.Done)
        {
            FriendsSfx.Click();
            ShowTimed(f.Id, Loc.Get(what == "squelch" ? "friends_squelch_done" : "friends_unsquelch_done"), true);
        }
        else ShowActResult(f.Id, r);
        await SafeRefreshAsync();
    }
    internal Task<ActResult> ReportAsync(string friendId, string reason) => ReportAsync(friendId, friendId, reason);

    /// <summary>WPF ReportAsync (FriendsDrawer.Honesty.cs:105): <paramref name="rowId"/> is where the words go.</summary>
    internal async Task<ActResult> ReportAsync(string rowId, string accountId, string reason)
    {
        if (_svc == null) return ActResult.TryLater;
        FriendsSfx.Click();
        ActResult r;
        try { r = await _svc.ReportAsync(accountId, reason); } catch { r = ActResult.TryLater; }
        if (r == ActResult.Done) ShowTimed(rowId, Loc.Get("friends_report_done"), true);
        else ShowActResult(rowId, r);
        return r;
    }

    /// <summary>WPF ShowActResult (FriendsDrawer.Honesty.cs:119): the denied cue, then the words.</summary>
    private void ShowActResult(string rowId, ActResult r)
    {
        FriendsSfx.Denied();
        ShowTimed(rowId, Loc.Get(FriendsDrawerRules.ActResultKey(r)), false);
    }

    internal async Task<ActResult> ConfirmAsync(string id, string name, string what)
    {
        _confirm = null;
        if (_svc == null) return ActResult.TryLater;
        ActResult r;
        try { r = what == "block" ? await _svc.BlockAsync(id) : await _svc.RemoveAsync(id); }
        catch { r = ActResult.TryLater; }
        if (r == ActResult.Done)
        {
            FriendsSfx.Dismiss();
            if (what == "block") RememberBlock(id, name);
            if (_openId == id) _openId = null;
            // The row is gone after the refresh, so the word goes where the player is looking.
            Say(Loc.GetF(what == "block" ? "friends_blocked_done" : "friends_removed_done", name), true);
        }
        else ShowActResult(id, r);
        await SafeRefreshAsync();
        Render();
        return r;
    }
    private Control RequestRow(FriendRequest r, bool incoming)
    {
        var rowId = (incoming ? "in:" : "out:") + r.Id;
        var mid = new StackPanel { Margin = new Thickness(10, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        mid.Children.Add(Label(r.Name, 14, Text, Display, FontWeight.Medium));
        string sub = !incoming ? Loc.Get("friends_request_waiting")
            : !string.IsNullOrEmpty(r.Via) ? Loc.GetF("friends_request_via", r.Via!)
            : Loc.Get("friends_request_new");
        var (agoKey, agoArg) = FriendsDrawerRules.RequestAgo(r.At, DateTimeOffset.UtcNow);
        if (agoKey != null) sub = (agoArg is int n ? Loc.GetF(agoKey, n) : Loc.Get(agoKey)) + " \u00B7 " + sub;
        mid.Children.Add(Tagged(Label(sub, 11.5, Muted), "friends-request-sub"));
        if (_results.TryGetValue(rowId, out var res)) mid.Children.Add(Tagged(Label(res.Text, 11.5, res.Good ? Mint : Gold, Display), "friends-result"));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (incoming)
        {
            // Drawn in an open drawer: the one who asked may hear it was seen (once per request).
            if (_isOpen) FriendsSeen.Shared.RequestSeen(_svc, r);
            var accept = Pill(Loc.Get("friends_request_accept"), Mint, MintInk, "friends-accept", Mint, Mint);
            accept.Click += async (_, _) => await AnswerRequestAsync(r, "accept", accept);
            var decline = Pill(Loc.Get("friends_request_decline"), Raised, Text, "friends-decline", Line2);
            decline.Margin = new Thickness(6, 0, 0, 0);
            decline.Click += async (_, _) => await AnswerRequestAsync(r, "decline");
            var more = Pill(new IconGlyph { Kind = IconKind.MoreHorizontal, Size = 11 }, Brushes.Transparent, Muted, "friends-request-more", hoverBg: Hover);
            more.Padding = new Thickness(5, 4, 5, 4);
            more.Margin = new Thickness(2, 0, 0, 0);
            ToolTip.SetTip(more, Loc.Get("friends_action_more"));
            AutomationProperties.SetName(more, Loc.Get("friends_action_more"));
            more.ContextMenu = RequestMenu(r);
            // WPF FriendsDrawer.cs:799-817: the "more" pill opens the request menu below itself.
            WpfPlacement.Apply(more.ContextMenu, WpfPlacementMode.Bottom);   // WPF Bottom: left edges level, not centred
            more.Click += (_, _) => { FriendsSfx.Click(); more.ContextMenu.Open(more); };
            buttons.Children.Add(accept);
            buttons.Children.Add(decline);
            buttons.Children.Add(more);
            // WPF keeps the age readable when translated action labels grow too wide.
            if (agoKey != null)
            {
                var need = Label(Loc.GetF("friends_notice_minutes", 59) + "…", 11.5, Muted);
                need.Measure(Size.Infinity);
                double buttonsWidth = 0;
                foreach (var button in new[] { accept, decline, more })
                {
                    var content = (Control)button.Content!;
                    content.Measure(Size.Infinity);
                    buttonsWidth += content.DesiredSize.Width + button.Padding.Left + button.Padding.Right
                        + button.BorderThickness.Left + button.BorderThickness.Right + button.Margin.Left + button.Margin.Right;
                }
                double room = DrawerWidth - 2 - 12 - 16 - 16 - 38 - 16;
                if (buttonsWidth + need.DesiredSize.Width > room)
                    accept.Padding = decline.Padding = new Thickness(5, 3, 5, 3);
            }
        }
        else
        {
            var cancel = Pill(Loc.Get("friends_request_cancel"), Raised, Muted, "friends-cancel", Line2);
            cancel.Click += async (_, _) => await AnswerRequestAsync(r, "cancel");
            buttons.Children.Add(cancel);
        }
        Grid.SetColumn(mid, 1);
        Grid.SetColumn(buttons, 2);
        var row = new Border
        {
            ContextMenu = incoming ? RequestMenu(r) : null,
            Background = Brushes.Transparent, // WPF FriendsDrawer.cs:752: padding participates in hit testing.
            CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 1),
            Tag = (incoming ? "friends-request-in:" : "friends-request-out:") + r.Id,
            Child = new Grid { ColumnDefinitions = new ColumnDefinitions("38,*,Auto"), Children = { Avatar(r.Name, 38, null, r.Look, r.AvatarUrl), mid, buttons } },   // WPF FriendsDrawer.cs:760
        };
        AttachHover(row, false);
        _rows[rowId] = row;
        return row;
    }

    // WPF FriendsDrawer.Juice.cs:93-134: the wash, and one non-interactive lilac sweep per entry (open rows too).
    private static void AttachHover(Border row, bool open)
    {
        // WPF lays the band over the row's own content grid; wrap a non-grid child so it has one.
        if (row.Child is not Grid && row.Child is { } content)
        {
            row.Child = null;
            row.Child = new Grid { Children = { content } };
        }
        row.ClipToBounds = true;   // the band starts and ends outside the row
        var rest = row.Background;
        row.PointerEntered += (_, _) =>
        {
            if (!open) row.Background = Hover;
            SweepRow(row);
        };
        row.PointerExited += (_, _) => { if (!open) row.Background = rest; };
    }

    /// <summary>WPF FriendsDrawer.Juice.cs:104-133: a 70 px band from -90 to max(width, 200)+20, quadratic,
    /// 520 ms at Full, half the opacity at twice the time on Reduced (Gentle Visuals caps to Reduced), none on Off.
    /// The animation runs on the band (a Visual), never on its transform.</summary>
    private static async void SweepRow(Border row)
    {
        var level = AmbientFxCanvas.Env.Level;
        if (level == Models.MotionLevel.Off || row.Child is not Grid host) return;
        double amount = level == Models.MotionLevel.Reduced ? 0.5 : 1;
        var band = new Rectangle
        {
            Width = 70, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false,
            Opacity = 0.9 * amount, Tag = "friends-sheen",
            Fill = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new(Color.FromArgb(0, 0xB9, 0x9C, 0xFF), 0),
                    new(Color.FromArgb(0x30, 0xB9, 0x9C, 0xFF), 0.5),
                    new(Color.FromArgb(0, 0xB9, 0x9C, 0xFF), 1),
                },
            },
            RenderTransform = new TranslateTransform(-90, 0),
        };
        Grid.SetRowSpan(band, Math.Max(1, host.RowDefinitions.Count));
        Grid.SetColumnSpan(band, Math.Max(1, host.ColumnDefinitions.Count));
        host.Children.Add(band);
        var sweep = new global::Avalonia.Animation.Animation
        {
            Duration = TimeSpan.FromMilliseconds(520 / amount),
            Easing = new global::Avalonia.Animation.Easings.QuadraticEaseInOut(),
        };
        sweep.Children.Add(new global::Avalonia.Animation.KeyFrame { Cue = new global::Avalonia.Animation.Cue(0), Setters = { new Setter(TranslateTransform.XProperty, -90d) } });
        sweep.Children.Add(new global::Avalonia.Animation.KeyFrame { Cue = new global::Avalonia.Animation.Cue(1), Setters = { new Setter(TranslateTransform.XProperty, Math.Max(row.Bounds.Width, 200) + 20) } });
        try { await sweep.RunAsync(band); } catch { }
        finally { host.Children.Remove(band); }
    }

    /// <summary>WPF BuildRequestMenu (FriendsDrawer.Honesty.cs:80) + AddRequestMenuExtras (.Blocked.cs:126):
    /// Block, then Report with one line per reason, worded on the request row.</summary>
    private ContextMenu RequestMenu(FriendRequest r)
    {
        var block = MenuItem("block");
        block.Click += async (_, _) => await BlockRequesterAsync(r);
        var subs = new List<MenuItem>();
        foreach (var reason in ReportReason.All)
        {
            var sub = MenuItem("report_" + reason);
            sub.Click += async (_, _) => await ReportAsync("in:" + r.Id, r.Id, reason);
            subs.Add(sub);
        }
        var report = MenuItem("report");
        report.ItemsSource = subs;
        return SkinnedMenu(new[] { block, report }, "friends-request-menu:" + r.Id);
    }

    private void RememberBlock(string id, string name)
    {
        if (_svc?.Snapshot.Blocked == null)
            FriendsBlockList.Shared.Add(FriendsBlockList.Account(), id, name, DateTimeOffset.UtcNow);
    }

    internal async Task<ActResult> BlockRequesterAsync(FriendRequest request)
    {
        if (_svc == null) return ActResult.TryLater;
        ActResult result;
        try { result = await _svc.BlockAsync(request.Id); } catch { result = ActResult.TryLater; }
        if (result == ActResult.Done)
        {
            FriendsSfx.Dismiss();
            RememberBlock(request.Id, request.Name);
            Say(Loc.GetF("friends_blocked_done", request.Name), true);
        }
        else ShowActResult("in:" + request.Id, result);
        await SafeRefreshAsync();
        Render();
        return result;
    }

    internal async Task<ActResult> AnswerRequestAsync(FriendRequest r, string what, Control? from = null)
    {
        if (_svc == null) return ActResult.TryLater;
        FriendsSfx.Click();   // WPF FriendsDrawer.Honesty.cs:52-74: click, then accepted / sink / denied
        ActResult res;
        try
        {
            res = what switch
            {
                "accept" => await _svc.AcceptAsync(r.Id),
                "decline" => await _svc.DeclineAsync(r.Id),
                _ => await _svc.CancelRequestAsync(r.Id),
            };
        }
        catch { res = ActResult.TryLater; }
        // WPF Honesty.cs AnswerRequestAsync: an accept answered after the drawer folded is said where the player is looking.
        if (res == ActResult.Done && what == "accept" && !_isOpen) Say(Loc.Get("friends_add_accepted"), true);
        if (res == ActResult.Done)
        {
            if (what == "accept")
            {
                if (from != null) PlayLinkFx(from, true);   // WPF FriendsDrawer.Honesty.cs:69
                FriendsSfx.Accepted();
            }
            else FriendsSfx.Dismiss();
        }
        else ShowActResult((what == "cancel" ? "out:" : "in:") + r.Id, res);
        await SafeRefreshAsync();
        return res;
    }
    private Control BlockedRow(BlockedEntry b)
    {
        var avatar = Avatar(b.Name, 30, null);
        avatar.Opacity = 0.5;
        var mid = new StackPanel { Margin = new Thickness(10, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        mid.Children.Add(Label(b.Name, 13, Muted, Display, FontWeight.Medium));
        if (_results.TryGetValue("blocked:" + b.Id, out var res)) mid.Children.Add(Label(res.Text, 11, res.Good ? Mint : Gold, Display));
        var unblock = Pill(Loc.Get("friends_unblock"), Raised, Text, "friends-unblock", Line2);
        unblock.Click += async (_, _) => await UnblockAsync(b);
        Grid.SetColumn(mid, 1);
        Grid.SetColumn(unblock, 2);
        return new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 1), Tag = "friends-blocked:" + b.Id,
            Child = new Grid { ColumnDefinitions = new ColumnDefinitions("30,*,Auto"), Children = { avatar, mid, unblock } },
        };
    }
    internal Task<ActResult> UnblockAsync(BlockedFriend b) =>
        UnblockAsync(new BlockedEntry(FriendsBlockList.Account() ?? "", b.Id, b.Name, DateTimeOffset.MinValue));

    internal async Task<ActResult> UnblockAsync(BlockedEntry b)
    {
        if (_svc == null) return ActResult.TryLater;
        FriendsSfx.Click();   // WPF FriendsDrawer.Blocked.cs:240-247
        ActResult r;
        try { r = await _svc.UnblockAsync(b.Id); } catch { r = ActResult.TryLater; }
        if (r == ActResult.Done)
        {
            FriendsBlockList.Shared.Remove(b.Account, b.Id);
            FriendsSfx.Accepted();
            Say(Loc.GetF("friends_unblocked_done", b.Name), true);
            await SafeRefreshAsync();
            Render();
        }
        else ShowActResult("blocked:" + b.Id, r);
        return r;
    }
    internal void ToggleBlocked() { FriendsSfx.Click(); _showBlocked = !_showBlocked; Render(); }   // WPF FriendsDrawer.Blocked.cs:185
    private void RenderFoot(FriendsSnapshot snap)
    {
        var settings = Pill(GlyphContent(IconKind.Settings, Loc.Get("friends_settings"), glyphFg: null), Brushes.Transparent, Muted, "friends-settings", hoverBg: Hover);   // WPF E713
        settings.Click += (_, _) => { SettingsRequested?.Invoke(); CloseRequested?.Invoke(); };
        var bell = NoticesButton();
        var blocked = Pill(new IconGlyph { Kind = IconKind.PersonProhibited, Size = 13 }, Brushes.Transparent, _showBlocked ? Lilac : Dim, "friends-blocked-toggle", hoverBg: Hover);   // WPF E8F8
        ToolTip.SetTip(blocked, Loc.Get("friends_blocked_title"));
        AutomationProperties.SetName(blocked, Loc.Get("friends_blocked_title"));
        blocked.IsEnabled = _svc?.Available == true;
        blocked.Click += (_, _) => ToggleBlocked();
        var add = Pill(GlyphContent(IconKind.PersonAdd, Loc.Get("friends_add_title"), glyphFg: null), Brushes.Transparent, Muted, "friends-add-open", hoverBg: Hover);   // WPF E8FA
        add.HorizontalAlignment = HorizontalAlignment.Right;
        add.IsEnabled = _svc?.Available == true;
        add.Click += (_, _) => ToggleAddBox(!_addBox.IsVisible);
        Grid.SetColumn(add, 1);
        // WPF FriendsDrawer.cs:961-975 FootButton, :881-882 the bell, Blocked.cs:164-165: radius 9, padding 8,6,8,6.
        foreach (var footButton in new[] { settings, bell, blocked, add })
            (footButton.CornerRadius, footButton.Padding) = (new CornerRadius(9), new Thickness(8, 6, 8, 6));
        var left = new StackPanel { Orientation = Orientation.Horizontal, Children = { settings, bell, blocked } };
        // WPF FriendsDrawer.cs:909-922: Add friend keeps its words while they fit beside the left buttons.
        // In a longer language it is the glyph alone, the words its tooltip and accessible name.
        double PillWidth(Button b)
        {
            var content = (Control)b.Content!;
            content.Measure(Size.Infinity);
            return content.DesiredSize.Width + b.Padding.Left + b.Padding.Right + b.BorderThickness.Left + b.BorderThickness.Right + b.Margin.Left + b.Margin.Right;
        }
        if (PillWidth(settings) + PillWidth(bell) + PillWidth(blocked) + PillWidth(add) > DrawerWidth - BorderThickness.Left - BorderThickness.Right - _foot.Padding.Left - _foot.Padding.Right
            && add.Content is StackPanel addParts)
        {
            addParts.Children[0].Margin = default;
            addParts.Children[1].IsVisible = false;
            ToolTip.SetTip(add, Loc.Get("friends_add_title"));
            AutomationProperties.SetName(add, Loc.Get("friends_add_title"));
        }
        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { left, add } };
        var foot = new StackPanel();
        if (!string.IsNullOrEmpty(snap.MyCode))
        {
            // Your code on a row of its own: it is what a friend types to add you.
            var code = snap.MyCode;
            var copied = Tagged(Label(Loc.Get("friends_my_code"), 9, Dim, Mono), "friends-copy-label");
            copied.VerticalAlignment = VerticalAlignment.Center;
            var copy = Pill(new IconGlyph { Kind = IconKind.Copy, Size = 11 }, Brushes.Transparent, Muted, "friends-copy");   // WPF E8C8
            // WPF FriendsDrawer.cs:937-946: radius 6, padding 5,3,5,3, margin 4,0,0,0.
            (copy.CornerRadius, copy.Padding, copy.Margin) = (new CornerRadius(6), new Thickness(5, 3, 5, 3), new Thickness(4, 0, 0, 0));
            ToolTip.SetTip(copy, Loc.Get("friends_copy"));
            AutomationProperties.SetName(copy, Loc.Get("friends_copy"));
            copy.Click += async (_, _) =>
            {
                if (!await CopyText(code)) return;
                FriendsSfx.Click();   // WPF FriendsDrawer.cs:980 CopyCode
                PlayLinkFx(copy, false);   // WPF FriendsDrawer.cs:995: the lilac pop
                copied.Text = Loc.Get("friends_copied");
                copied.Foreground = Mint;
                _copyReset?.Dispose();
                // WPF FriendsDrawer.cs:985-995: restore the label after two seconds.
                _copyReset = After(() => { copied.Text = Loc.Get("friends_my_code"); copied.Foreground = Dim; }, TimeSpan.FromSeconds(2));
            };
            var mine = new StackPanel { Orientation = Orientation.Horizontal, Children = { Tagged(Label(code, 12, Lilac, Mono, FontWeight.SemiBold), "friends-my-code"), copy, LinkPill() } };
            mine.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(mine, 1);
            foot.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(8, 0, 2, 4), Children = { copied, mine } });
            if (LinkNote() is { } note) foot.Children.Add(note);   // WPF FriendsDrawer.cs:955, inside the MyCode block
        }
        foot.Children.Add(buttons);
        _foot.Child = foot;
    }

    internal async Task<AddResult> AddByCodeAsync(string? typed = null)
    {
        if (FriendsLinkRules.ParseToken(typed ?? _codeBox.Text) is { } token) return await ClaimTypedAsync(token);
        var full = FriendsDrawerRules.FullCode(typed ?? _codeBox.Text);
        if (full == null || _svc == null) return AddResult.NotFound;
        _addGo.IsEnabled = false;
        AddResult r;
        try { r = await _svc.AddByCodeAsync(full); } catch { r = AddResult.TryLater; }
        bool good = FriendsDrawerRules.IsGood(r);
        _addResult.Text = Loc.Get(FriendsDrawerRules.AddResultKey(r));
        _addResult.Foreground = good ? Mint : Gold;
        // WPF FriendsDrawer.cs:1120-1130: accepted on a good result, denied otherwise.
        if (good) { PlayLinkFx(_addGo, true); FriendsSfx.Accepted(); _codeBox.Text = ""; }   // WPF FriendsDrawer.cs:1122
        else { FriendsSfx.Denied(); _addGo.IsEnabled = FriendsDrawerRules.NormaliseCode(_codeBox.Text).Length == FriendsDrawerRules.CodeLength; }
        await SafeRefreshAsync();
        return r;
    }


    private IDisposable? _copyReset;

    /// <summary>One-shot UI timer for the copy reset and result holds; tests swap it to step time (P08).</summary>
    internal Func<Action, TimeSpan, IDisposable> After { get; set; } = (a, t) => DispatcherTimer.RunOnce(a, t);
    private readonly Dictionary<string, IDisposable> _resultTimers = new();
    private void ShowTimed(string rowId, string text, bool good)
    {
        if (_resultTimers.Remove(rowId, out var previous)) previous.Dispose();
        // WPF ShowTimed (FriendsDrawer.cs:1154-1168) words a folded drawer's row too: it shows on reopen inside the hold.
        _results[rowId] = (text, good);
        RenderUnlessFolded();
        _resultTimers[rowId] = After(() => { _resultTimers.Remove(rowId); if (_results.Remove(rowId)) RenderUnlessFolded(); },
            TimeSpan.FromSeconds(FriendsDrawerRules.ResultHoldSeconds));
    }
    /// <summary>The window a word outside the drawer flies over. The drawer lives in a popup (not a Window) and is
    /// detached once folded, so its host (the rail chip) sets this to its own window.</summary>
    internal Func<Window?> OwnerWindow { get; set; }
    /// <summary>WPF TellOutside(always) -> FriendsLanding.Tell: a floating word over the active game, the
    /// panel or the launcher, else over the drawer's own window.</summary>
    private void Say(string text, bool good) => Platform.FriendsLanding.Tell(text, good, OwnerWindow());
    internal static TextBlock Label(string text, double size, IBrush fg, FontFamily? font = null, FontWeight weight = FontWeight.Normal) => new()
    {
        Text = text, FontSize = size, Foreground = fg, FontFamily = font ?? FontFamily.Default, FontWeight = weight,
        TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
    };
    private static TextBlock Wrap(TextBlock t) { t.TextWrapping = TextWrapping.Wrap; t.TextTrimming = TextTrimming.None; return t; }
    private static T Tagged<T>(T c, string tag) where T : Control { c.Tag = tag; return c; }
    private static T Spaced<T>(T c, Thickness margin) where T : Control { c.Margin = margin; return c; }
    /// <summary>A held result changes while folded without a redraw (a folded drawer redraws nothing, P07);
    /// OnOpened draws whatever is still held.</summary>
    private void RenderUnlessFolded() { if (!_folded) Render(); }
    /// <summary>Opens (or folds) the add-by-code box under the list. The foot's Add friend and the
    /// page's empty state both come here (WPF ToggleAddBox).</summary>
    internal void ToggleAddBox(bool show)
    {
        _addBox.IsVisible = show;
        if (show) { _addResult.Text = ""; _inviteLine.IsVisible = OffersInviteLink(); _codeBox.Focus(); StaggerIn(new[] { _addBox }); }   // WPF FriendsDrawer.cs:458
    }

    internal bool AddBoxOpen => _addBox.IsVisible;

    /// <summary>The page's empty state: one line and one button ("No friends yet. Add one").</summary>
    private Control PageEmptyBlock()
    {
        var line = EmptyLine(Loc.Get("social_friends_empty"));
        line.Margin = new Thickness(0, 0, 0, 12);
        var btn = Pill(Loc.Get("social_friends_empty_add"), Mint, MintInk, "friends-page-empty-add", Mint, Mint);
        (btn.Padding, btn.CornerRadius, btn.HorizontalAlignment) = (new Thickness(16, 6, 16, 6), new CornerRadius(10), HorizontalAlignment.Center);
        if (btn.Content is TextBlock t) t.FontSize = 13;
        btn.Click += (_, _) => ToggleAddBox(true);
        return new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(18, 28, 18, 28), Tag = "friends-page-empty", Children = { line, btn } };
    }

    private static TextBlock EmptyLine(string text)
    {
        var t = Wrap(Label(text, 12.5, Muted));
        t.TextAlignment = TextAlignment.Center;
        t.HorizontalAlignment = HorizontalAlignment.Center;
        t.Margin = new Thickness(18, 28, 18, 28);
        t.Tag = "friends-empty";
        return t;
    }

    /// <summary>The class every <see cref="Pill"/> carries (the drawer's disabled-pill style keys on it).</summary>
    internal const string PillClass = "friends-pill";

    /// <summary>A pill button (WPF FriendsLook.Pill): rounded border, hover colour, 1.02 hover lift,
    /// 0.97 press squish (snapped at Motion Off). Text goes in a TextBlock: Avalonia reads "_" in a
    /// Button's Content as an access key.</summary>
    internal static Button Pill(object content, IBrush bg, IBrush fg, string tag, IBrush? border = null, IBrush? hoverBg = null)
    {
        var edge = border ?? Brushes.Transparent;
        var hover = hoverBg ?? ButtonHover;
        var b = new Button
        {
            Classes = { PillClass },
            Content = content is string s ? new TextBlock { Text = s, FontFamily = Display, FontSize = 12 } : content,
            Background = bg, Foreground = fg, BorderBrush = edge, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 3, 9, 3), Tag = tag,
            VerticalAlignment = VerticalAlignment.Center, Cursor = Hand(),
            RenderTransformOrigin = RelativePoint.Center, RenderTransform = new ScaleTransform(1, 1),
        };
        foreach (var state in new[] { "PointerOver", "Pressed" })
            (b.Resources["ButtonBackground" + state], b.Resources["ButtonForeground" + state], b.Resources["ButtonBorderBrush" + state]) = (hover, fg, edge);
        // WPF FriendsLook.cs:131-134 and MotionFx.cs:136-161: hover lift (1.02 / 150 ms) and press squish (0.97 / 80 ms).
        static void Move(Button target, double value, int ms)
        {
            if (target.RenderTransform is not ScaleTransform scale)
            {
                scale = new ScaleTransform(1, 1);
                target.RenderTransformOrigin = RelativePoint.Center;
                target.RenderTransform = scale;
            }
            var settings = CoreSettings.Current;
            var level = UiMotionPreference.ResolveLevel(settings.MotionLevel, UiMotionPreference.AnimationsEnabled, settings.GentleVisuals);
            if (level == Models.MotionLevel.Off) scale.Transitions = null;
            else
            {
                // Keep one Transitions collection so interrupted hover/press starts from the current visible scale.
                scale.Transitions ??= new global::Avalonia.Animation.Transitions
                {
                    new global::Avalonia.Animation.DoubleTransition { Property = ScaleTransform.ScaleXProperty, Easing = new global::Avalonia.Animation.Easings.QuadraticEaseOut() },
                    new global::Avalonia.Animation.DoubleTransition { Property = ScaleTransform.ScaleYProperty, Easing = new global::Avalonia.Animation.Easings.QuadraticEaseOut() },
                };
                foreach (var transition in scale.Transitions)
                    ((global::Avalonia.Animation.DoubleTransition)transition).Duration = TimeSpan.FromMilliseconds(ms);
            }
            scale.ScaleX = scale.ScaleY = value;
        }
        IBrush HoverBrush() => b.Resources.TryGetValue("ButtonBackgroundPointerOver", out var v) && v is IBrush ov ? ov : hover;
        IBrush? rest = bg;
        bool hovering = false;
        b.PointerEntered += (_, _) =>
        {
            if (!b.IsEnabled) return;
            if (!hovering) rest = b.Background;
            hovering = true;
            b.Background = HoverBrush();
            Move(b, 1.02, 150);
        };
        b.PointerExited += (_, _) =>
        {
            if (hovering) { hovering = false; b.Background = rest; }
            if (b.IsEnabled || (b.RenderTransform is ScaleTransform s && s.GetBaseValue(ScaleTransform.ScaleXProperty).GetValueOrDefault(1d) != 1d))
                Move(b, 1, 150);
        };
        b.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (b.IsEnabled && e.GetCurrentPoint(b).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
                Move(b, ConditioningControlPanel.Services.UI.InteractionPressMotion.ScaleFor(true),
                    ConditioningControlPanel.Services.UI.InteractionPressMotion.DurationMs);
        }, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
        b.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left)
                Move(b, ConditioningControlPanel.Services.UI.InteractionPressMotion.ScaleFor(false),
                    ConditioningControlPanel.Services.UI.InteractionPressMotion.DurationMs);
        }, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
        b.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsEnabledProperty) return;
            if (!b.IsEnabled)
            {
                if (hovering) { hovering = false; b.Background = rest; }
                if (b.RenderTransform is ScaleTransform s && s.GetBaseValue(ScaleTransform.ScaleXProperty).GetValueOrDefault(1d) != 1d)
                    Move(b, 1, 150);
            }
            else if (b.IsPointerOver)
            {
                if (!hovering) rest = b.Background;
                hovering = true;
                b.Background = HoverBrush();
                Move(b, 1.02, 150);
            }
        };
        return b;
    }

    /// <summary>WPF ButtonContent/FootButton: the action's MDL2 glyph (a Fluent icon here, fluent-icons 2026-10-10)
    /// before its label. Action buttons (WPF ButtonContent: glyph 14 lilac, gap 8, text 13 Medium) pass glyphFg;
    /// foot buttons (WPF FootButton: glyph 13, gap 6, text 12.5) pass null and inherit the pill's ink.</summary>
    internal static StackPanel GlyphContent(IconKind kind, string text, bool center = false, IBrush? glyphFg = null)
    {
        bool action = glyphFg != null;
        var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Left };
        var g = new IconGlyph { Kind = kind, Size = action ? 14 : 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, action ? 8 : 6, 0) };
        if (glyphFg != null) g.Foreground = glyphFg;
        sp.Children.Add(g);
        sp.Children.Add(new TextBlock
        {
            Text = text, FontFamily = Display, FontSize = action ? 13 : 12.5, FontWeight = action ? FontWeight.Medium : FontWeight.Normal,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return sp;
    }

    /// <summary>Initials on the roster's per-name gradient (WPF FriendsLook.Avatar), with a presence dot
    /// (mint on, grey off, none for null). A proxy picture replaces the initials once it loads (Parity.cs).</summary>
    internal static Control Avatar(string name, double size, bool? dot, ConditioningControlPanel.Services.PlayerLook? look = null, string? url = null)
    {
        var g = new Grid { Width = size, Height = size };
        g.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(size / 2), Background = SafeAvatarBrush(name),
            Child = new TextBlock
            {
                Text = FriendsDrawerRules.Initials(name), FontFamily = Display, FontWeight = FontWeight.SemiBold, FontSize = size * 0.4,
                Foreground = new SolidColorBrush(Color.FromRgb(0x0B, 0x07, 0x16)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        });
        if (look is { IsEmpty: false })
        {
            // WPF FriendsLook.cs:204: the preset only stands in when there is no picture.
            if (string.IsNullOrEmpty(url) && Helpers.ModArt.AvatarPreset(look.AvatarId) is { } art && g.Children[0] is Border disc)
            {
                disc.Background = new ImageBrush(art) { Stretch = Stretch.UniformToFill };
                disc.Child = null;
            }
            if (Helpers.ModArt.ShopFrame(look.FrameId, size / ConditioningControlPanel.Services.ShopCosmeticsRegistry.FrameWindowRatio) is { } frameArt)   // WPF FriendsLook.cs:210
            {
                var frame = size / ConditioningControlPanel.Services.ShopCosmeticsRegistry.FrameWindowRatio;
                g.Children.Add(new Image { Source = frameArt, Width = frame, Height = frame, Stretch = Stretch.Fill,
                    Margin = new Thickness(-(frame - size) / 2), IsHitTestVisible = false, Tag = "friends-frame" });
            }
        }
        // WPF FriendsLook.cs:226-243: at least 10 px, tagged, a mint glow when online.
        if (dot is bool on)
            g.Children.Add(new Ellipse
            {
                // WPF FriendsLook.cs:234: the ring is PanelBrush (1C1233).
                Width = Math.Max(10, size * 0.3), Height = Math.Max(10, size * 0.3), Fill = on ? Mint : OfflineDot, Stroke = PanelRing, StrokeThickness = 2,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -1, -1),
                Tag = on ? "friends-dot-on" : "friends-dot-off",
                Effect = on ? new DropShadowEffect { Color = ((ISolidColorBrush)Mint).Color, BlurRadius = 8, Opacity = 0.9, OffsetX = 0, OffsetY = 0 } : null,
            });
        if (!string.IsNullOrEmpty(url) && g.Children[0] is Border face) _ = PaintPhotoAsync(face, url);
        return g;
    }

    /// <summary>WPF FriendsLook.SafeAvatarBrush: the leaderboard's deterministic gradient, lilac if it throws.</summary>
    private static IBrush SafeAvatarBrush(string name)
    {
        try { return Tabs.LeaderboardRow.BuildAvatarBrush(name); }
        catch { return Lilac; }
    }
}

/// <summary>The heads' shared marker rule, with replaceable delegates for sandboxed UI tests.</summary>
internal static class PresenceAsk
{
    internal static Func<bool> Asked { get; set; } = () => FriendsPresenceAsk.Asked(CorePaths.UserData);
    internal static Action MarkAsked { get; set; } = () => FriendsPresenceAsk.MarkAsked(CorePaths.UserData);
}
