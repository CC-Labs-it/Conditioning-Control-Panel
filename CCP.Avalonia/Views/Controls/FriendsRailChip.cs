// PORTED from ConditioningControlPanel/Controls/Friends/FriendsRailChip.cs: your face and name at the
// foot of the rail with a mint pill for friends online; a click opens the drawer upward over the rail.
// The pink unread badge counts the friends feed (WPF UpdateBadge).
// Count bumps run on Helpers/TransformTween (never Animation.RunAsync on a transform). The shell rail is fixed open.
using System;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Styling;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Friends;
using WpfPlacement = ConditioningControlPanel.Avalonia.Controls.WpfPlacement;
using WpfPlacementMode = ConditioningControlPanel.Avalonia.Controls.WpfPlacementMode;

namespace ConditioningControlPanel.Avalonia.Views.Controls;

public sealed partial class FriendsRailChip : Grid
{
    private readonly Border _pill = new(), _badge = new(), _face = new() { Width = 48, Height = 48, CornerRadius = new CornerRadius(14) };
    private readonly TextBlock _pillText = new(), _badgeText = new(), _name;
    private FriendsFeed? _feed;
    private int _lastUnread = -1;
    private System.Threading.CancellationTokenSource? _badgeRun;
    private readonly Popup _popup;
    private IFriendsService? _svc;
    private readonly Func<IFriendsService?> _resolve;
    private Window? _host;
    private DateTime _closedAt = DateTime.MinValue;
    private readonly Grid _nameLine = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
    private int _lastOnline = -1;
    private ConditioningControlPanel.Services.PlayerLook? _look;
    public FriendsRailChip() : this(null) { }
    internal FriendsRailChip(IFriendsService? service)
    {
        // WPF FriendsRailChip.cs:251-263: resolve afresh after account replacement.
        _resolve = service != null ? () => service : () => Platform.FriendsHead.Service;
        Drawer = new FriendsDrawer(service) { Focusable = true };
        Drawer.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsKeyboardFocusWithinProperty)
                _popup.IsLightDismissEnabled = !Drawer.IsKeyboardFocusWithin;
        };
        Drawer.AddHandler(PointerPressedEvent, OnDrawerPressed, RoutingStrategies.Tunnel);
        (Height, Margin, Background, Cursor) = (48, new Thickness(0, 2, 0, 4), Brushes.Transparent, FriendsDrawer.Hand());
        ColumnDefinitions = new ColumnDefinitions("56,*");
        (_pillText.FontFamily, _pillText.FontWeight, _pillText.FontSize, _pillText.Foreground) = (FriendsDrawer.Display, FontWeight.SemiBold, 11, FriendsDrawer.MintInk);
        (_pill.Child, _pill.Background, _pill.CornerRadius, _pill.Padding, _pill.IsVisible, _pill.Tag) = (_pillText, FriendsDrawer.Mint, new CornerRadius(999), new Thickness(5, 0), false, "friends-chip-online");
        (_pill.HorizontalAlignment, _pill.VerticalAlignment, _pill.Margin) = (HorizontalAlignment.Right, VerticalAlignment.Top, new Thickness(0, -2, -4, 0));
        _face.HorizontalAlignment = HorizontalAlignment.Center;
        foreach (var target in new[] { _face, _pill, _badge })
        {
            target.RenderTransform = new ScaleTransform(1, 1);
            target.RenderTransformOrigin = RelativePoint.Center;
        }
        PointerEntered += (_, _) => Hover(true);
        PointerExited += (_, _) => Hover(false);
        // WPF FriendsRailChip.cs:111-128: the pink unread badge, bottom right of the face.
        (_badgeText.FontFamily, _badgeText.FontWeight, _badgeText.FontSize, _badgeText.HorizontalAlignment, _badgeText.Foreground) =
            (FriendsDrawer.Display, FontWeight.SemiBold, 11, HorizontalAlignment.Center, new SolidColorBrush(Color.FromRgb(0x2A, 0x06, 0x1A)));
        (_badge.Child, _badge.Background, _badge.CornerRadius, _badge.Padding, _badge.MinWidth, _badge.IsVisible, _badge.Tag) =
            (_badgeText, FriendsDrawer.Pink, new CornerRadius(999), new Thickness(5, 0), 18, false, "friends-chip-unread");
        (_badge.BorderThickness, _badge.BorderBrush) = (new Thickness(2), new SolidColorBrush(Color.FromRgb(0x0E, 0x09, 0x19)));
        (_badge.HorizontalAlignment, _badge.VerticalAlignment, _badge.Margin) = (HorizontalAlignment.Right, VerticalAlignment.Bottom, new Thickness(0, 0, -4, -2));
        _look = Drawer.MeLook();
        _face.Child = new Grid { Children = { FriendsDrawer.Avatar(Drawer.MeName(), 40, null, _look), _pill, _badge } };
        // The name column is 0 px wide while the rail is shut, so nothing in it may wrap.
        _name = FriendsDrawer.Label(Drawer.MeName(), 14, FriendsDrawer.Text, FriendsDrawer.Display, FontWeight.SemiBold);
        // WPF e9242c3d0: the name already sits in a star column and Label trims with an ellipsis; the tooltip carries it whole.
        _nameLine.Children.Add(_name);
        Grid.SetColumn(_nameLine, 1);
        Children.AddRange(new Control[] { _face, _nameLine });
        UpdateBadge();
        // WPF FriendsRailChip.cs:162-173: PlacementMode.Top puts the popup's left edge on the chip's left edge (+4).
        // Avalonia's Top centres over the target, so the drawer rises from the chip's left edge with TopEdgeAlignedLeft.
        // WPF folds the drawer from the host's PreviewMouseDown and lets that press go on to the control under it,
        // so the light dismiss passes its press through, and a press on the chip itself reaches the chip (Toggle folds).
        _popup = new Popup
        {
            Child = Drawer, Placement = WpfPlacement.ModeFor(WpfPlacementMode.Top), PlacementConstraintAdjustment = WpfPlacement.Adjust(WpfPlacementMode.Top), PlacementTarget = this, HorizontalOffset = 4, VerticalOffset = -6,
            IsLightDismissEnabled = true, OverlayDismissEventPassThrough = true, OverlayInputPassThroughElement = this,
        };
        Children.Add(_popup);
        _popup.Opened += (_, _) => { _face.Background = FriendsDrawer.Raised; DropTopmost(); Platform.FriendsLanding.DrawerOpen(); Drawer.OnOpened(); };
        _popup.Closed += (_, _) => { _closedAt = DateTime.UtcNow; _face.Background = Brushes.Transparent; Platform.FriendsLanding.DrawerClose(); Drawer.OnClosed(); };
        Drawer.OwnerWindow = () => TopLevel.GetTopLevel(this) as Window;
        Drawer.CloseRequested += () => _popup.IsOpen = false;
        Drawer.SettingsRequested += () =>
        {
            if (TopLevel.GetTopLevel(this) is LauncherWindow launcher) launcher.OpenPanel(p => p.ShowTab("appsettings"));
            else (TopLevel.GetTopLevel(this) as MainShellWindow)?.ShowTab("appsettings");
        };
        // WPF FriendsDrawer.cs:495-500, 1082-1086: Sign in and Invite them open the dialog or the card and leave the
        // drawer to its host-deactivate rule (OnHostDeactivated), never folding it first.
        Drawer.SignInRequested += () =>
        {
            if (TopLevel.GetTopLevel(this) is LauncherWindow launcher) launcher.OpenSignIn();
            else _ = (TopLevel.GetTopLevel(this) as MainShellWindow)?.OpenUnifiedLoginDialog();
        };
        Drawer.InvitesRequested += () =>
        {
            if (TopLevel.GetTopLevel(this) is LauncherWindow launcher) launcher.OpenPanel(p => p.OpenInvitesCard());
            else (TopLevel.GetTopLevel(this) as MainShellWindow)?.OpenInvitesCard();
        };
        // Avalonia routes the popup's input through the Popup to this chip; a click inside the drawer is not a chip click.
        PointerReleased += (_, e) =>
        {
            if (e.Source is Visual s && (ReferenceEquals(s, Drawer) || Drawer.IsVisualAncestorOf(s))) return;
            if (e.InitialPressMouseButton == MouseButton.Left) { Toggle(); e.Handled = true; }
        };
        AttachedToVisualTree += (_, _) => { BindHost(); Rebind(); RefreshFace(); LocalizationManager.Instance.LanguageChanged += OnLanguage; Platform.ProfileEquipSync.OwnLookChanged += OnOwnLook; };
        DetachedFromVisualTree += (_, _) => { _popup.IsOpen = false; UnbindHost(); CancelBumps(); Unwire(); Drawer.Unsubscribe(); LocalizationManager.Instance.LanguageChanged -= OnLanguage; Platform.ProfileEquipSync.OwnLookChanged -= OnOwnLook; };
        Rebind();
    }
    internal FriendsDrawer Drawer { get; }
    // WPF FriendsRailChip.cs:210-214: the chip and an open drawer wear a new frame or picture at once.
    private void OnOwnLook() { RefreshFace(); if (IsOpen) Drawer.Render(); }
    internal bool IsOpen => _popup.IsOpen;
    internal void CloseDrawer() => _popup.IsOpen = false;
    /// <summary>The launcher's panic step (PanicSurfaces "launcher-friends"): fold, and forget the worded results
    /// and any pending question, which an ordinary fold keeps as WPF does.</summary>
    internal void CloseDrawerForPanic() { _popup.IsOpen = false; Drawer.ForgetForPanic(); }

    /// <summary>The rail trims the name, so the tooltip leads with it in full (WPF UpdateTooltip).</summary>
    /// <summary>WPF UpdateTooltip runs on a language switch too: the tooltip is code-set, so rebuild it.</summary>
    private void OnLanguage(object? sender, EventArgs e) => UpdateBadge();

    internal static string Tip(string? name, int unread = 0) =>
        (string.IsNullOrWhiteSpace(name) ? "" : name + "\n") + Loc.Get("friends_chip_tooltip")
        + (unread > 0 ? "\n" + Loc.GetF("friends_feed_new", unread) : "");

    /// <summary>The number the pink unread badge shows, 0 while hidden, 10 for "9+".</summary>
    internal int UnreadBadge => !_badge.IsVisible ? 0 : _badgeText.Text == "9+" ? 10 : int.TryParse(_badgeText.Text, out var n) ? n : 0;

    /// <summary>WPF UpdateBadge: the feed's unread count, and the tooltip says it.</summary>
    internal void UpdateBadge(bool animate = false)
    {
        int n = 0;
        try { if (_svc?.Available != false) n = _feed?.Unread ?? 0; } catch { }
        _badgeText.Text = FriendsFeedRules.BadgeText(n);
        _badge.IsVisible = n > 0;
        ToolTip.SetTip(this, Tip(_name.Text, n));
        // WPF FriendsRailChip.cs:358: increases only, never initial binding or decreases.
        if (animate && n > _lastUnread && _lastUnread >= 0 && n > 0) Bump(_badge);
        _lastUnread = n;
    }
    private void OnFeedChanged()
    {
        if (!global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) { global::Avalonia.Threading.Dispatcher.UIThread.Post(OnFeedChanged); return; }
        UpdateBadge(animate: true);
    }

    // WPF FriendsRailChip.cs:363-374: 120 ms rise, then 300 ms elastic return.
    internal static Animation? BadgeAnimation()
    {
        var k = FriendsDrawer.FeedMotionAmount;
        if (k <= 0) return null;
        return new Animation
        {
            Duration = TimeSpan.FromMilliseconds(420), Easing = new BadgeEase(),
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(ScaleTransform.ScaleXProperty, 1d), new Setter(ScaleTransform.ScaleYProperty, 1d) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(ScaleTransform.ScaleXProperty, 1 + 0.45 * k), new Setter(ScaleTransform.ScaleYProperty, 1 + 0.45 * k) } },
            },
        };
    }

    // WPF ElasticEase: one oscillation, springiness 4, EaseOut. The value returns to
    // zero at the end, leaving the badge's base scale at one when the animation releases it.
    private sealed class BadgeEase : Easing
    {
        public override double Ease(double progress)
        {
            if (progress <= 120d / 420) return progress * 420 / 120;
            var t = 1 - (progress * 420 - 120) / 300;
            return (Math.Exp(4 * t) - 1) / (Math.Exp(4) - 1) * Math.Sin(2.5 * Math.PI * t);
        }
    }

    internal int PillCount => _pill.IsVisible && int.TryParse(_pillText.Text, out var n) ? n : 0;
    // WPF Controls/Friends/FriendsRailChip.cs:395-402: request row opens the drawer.
    internal void OpenDrawer(string? friendId)
    {
        if (!_popup.IsOpen) { Rebind(); _popup.IsOpen = true; }
        if (!string.IsNullOrEmpty(friendId)) Drawer.OpenOn(friendId);
    }

    internal void Toggle()
    {
        if (_popup.IsOpen) { _popup.IsOpen = false; return; }
        // WPF FriendsRailChip.cs:383-390: a dismissing press must not reopen it.
        if (DateTime.UtcNow - _closedAt < TimeSpan.FromMilliseconds(250)) return;
        Rebind(); RefreshFace();
        _popup.IsOpen = true;
    }

    // WPF FriendsRailChip.cs:197-228,405-509: follow the owner and release handlers on detach.
    private void BindHost()
    {
        UnbindHost();
        _host = TopLevel.GetTopLevel(this) as Window;
        if (_host == null) return;
        _host.Activated += OnHostActivated;
        _host.Deactivated += OnHostDeactivated;
        _host.AddHandler(PointerPressedEvent, OnHostPressed, RoutingStrategies.Tunnel);
        _host.PositionChanged += OnHostMoved;
        _host.PropertyChanged += OnHostProperty;
    }
    private void UnbindHost()
    {
        if (_host == null) return;
        _host.Activated -= OnHostActivated;
        _host.Deactivated -= OnHostDeactivated;
        _host.RemoveHandler(PointerPressedEvent, OnHostPressed);
        _host.PositionChanged -= OnHostMoved;
        _host.PropertyChanged -= OnHostProperty;
        _host = null;
    }
    // One activation seam: rebind, repaint the face and tier (#3657, WPF FriendsRailChip.cs:224-228,279), drop topmost.
    private void OnHostActivated(object? sender, EventArgs e) { Rebind(); RefreshFace(); if (IsOpen) DropTopmost(); }
    // WPF FriendsRailChip.cs:447-453,468-509.
    private void OnHostDeactivated(object? sender, EventArgs e)
    { if (!Drawer.IsKeyboardFocusWithin) _popup.IsOpen = false; }
    private void OnHostPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsOpen || e.Source is not Visual source) return;
        if (ReferenceEquals(source, this) || this.IsVisualAncestorOf(source) ||
            ReferenceEquals(source, Drawer) || Drawer.IsVisualAncestorOf(source)) return;
        _popup.IsOpen = false;
    }
    private void OnDrawerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_host == null || _host.IsActive) return;
        _host.Activate();
        var source = e.Source as Visual;
        while (source != null && source is not TextBox && !ReferenceEquals(source, Drawer))
            source = source.GetVisualParent();
        var target = source as TextBox;
        Dispatcher.UIThread.Post(() => { if (target != null) target.Focus(); else Drawer.Focus(); }, DispatcherPriority.Input);
    }
    private void OnHostMoved(object? sender, PixelPointEventArgs e) => _popup.IsOpen = false;
    // A hidden host (the launcher handing over to the panel) takes its drawer with it, so the drawer never floats
    // over nothing once the keyboard-focus exception above kept it through the deactivation.
    private void OnHostProperty(object? sender, AvaloniaPropertyChangedEventArgs e)
    { if (e.Property == Window.WindowStateProperty || (e.Property == IsVisibleProperty && e.NewValue is false)) _popup.IsOpen = false; }
    // WPF FriendsRailChip.cs:231-242: the drawer follows the panel behind other apps.
    private void DropTopmost()
    { if (TopLevel.GetTopLevel(Drawer) is WindowBase popup) popup.Topmost = false; }

    private void Rebind()
    {
        var next = _resolve();
        if (!ReferenceEquals(next, _svc)) { Unwire(); _svc = next; if (_svc != null) _svc.SnapshotChanged += OnSnapshot; }
        // WPF RebindFeed: the feed is re-read on every rebind in case the chip was built before it.
        FriendsFeed? feed;
        try { feed = Drawer.FeedSource(); } catch { feed = null; }
        if (!ReferenceEquals(feed, _feed))
        {
            if (_feed != null) _feed.Changed -= OnFeedChanged;
            _feed = feed;
            if (_feed != null) _feed.Changed += OnFeedChanged;
        }
        UpdatePill(false);
    }
    private void Unwire()
    {
        if (_svc != null) _svc.SnapshotChanged -= OnSnapshot;
        if (_feed != null) _feed.Changed -= OnFeedChanged;
        _badgeRun?.Cancel();
        (_svc, _feed) = (null, null);
    }
    // WPF FriendsRailChip.cs:224-227/279-286: rebind and repaint on host activation.
    private void OnSnapshot(FriendsSnapshot _) => UpdatePill();
    internal void UpdatePill(bool animate = true)
    {
        if (!global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) { global::Avalonia.Threading.Dispatcher.UIThread.Post(() => UpdatePill(animate)); return; }
        var name = Drawer.MeName();
        var look = Drawer.MeLook();
        if (_name.Text != name || look != _look)
        {
            (_name.Text, _look) = (name, look);
            // WPF FriendsRailChip.cs:297: your own frame and picture.
            ((Grid)_face.Child!).Children[0] = FriendsDrawer.Avatar(name, 40, null, look);
        }
        int n = 0;
        try { if (_svc?.Available == true) n = _svc.Snapshot?.OnlineCount ?? 0; } catch { }
        _pillText.Text = n.ToString();
        _pill.IsVisible = n > 0;
        if (animate && _lastOnline >= 0 && n > _lastOnline) Bump(_pill);
        _lastOnline = n;
        // A snapshot change can be an account change: the feed then counts another account's lines.
        UpdateBadge(animate);
    }
}
