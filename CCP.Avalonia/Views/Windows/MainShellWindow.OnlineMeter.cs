using System;
using Avalonia;
using Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using F = ConditioningControlPanel.Avalonia.Views.Controls.FriendsDrawer;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.Fyp.Online;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// The title bar's "Online 42%" pill (WPF MainWindow.OnlineMeter.cs PaintOnlineMeterPill / OnlineMeterPill_Click):
    /// visible from every tab while online media is in the source, consented and switched on; a click opens the Assets
    /// tab, where the card sits. Percent only, never MB.
    /// <para>The ring inside the pill (OnlineMeterRing) and the spent hover card with its "See plans" are both here,
    /// and so is the spent corner notice (WPF MainWindow.OnlineMeter.cs:497-552).</para>
    /// </summary>
    public partial class MainShellWindow
    {
        private bool _onlinePillWired;
        private Popup? _onlineHover;
        private DispatcherTimer? _onlineHoverLeave, _onlineSpentWait;
        private readonly OnlineSpentNoticeQueue _onlineSpentQueue = new();
        internal bool OnlineSpentPolling => _onlineSpentWait?.IsEnabled == true;
        internal StackPanel? OnlineHoverBody => _onlineHover?.Child is Border { Child: Border card } ? card.Child as StackPanel : null;

        // This window loads with AvaloniaXamlLoader.Load (no generated fields): the pill's parts by name.
        internal Border? OnlinePill => Named<Border>("OnlineMeterPill");
        internal TextBlock? OnlinePillText => Named<TextBlock>("TxtOnlineMeterPill");
        internal OnlineMeterRing? OnlinePillRing => Named<OnlineMeterRing>("OnlineMeterPillRing");

        private void WireOnlineMeterPill()
        {
            if (_onlinePillWired) return;
            _onlinePillWired = true;
            try
            {
                OnlineMeterHead.Start();
                OnlineMeterHead.Refresh += RefreshOnlineMeterPill;
                // WPF MainWindow.OnlineMeter.cs:64-68: the spent notice waits out a hold on a 3 s poll.
                _onlineSpentWait = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                _onlineSpentWait.Tick += (_, _) => ReleaseOnlineSpentNotice();
                ScrolllerAllowance.SpentReached += OnOnlineAllowanceSpent;
                Closed += (_, _) =>
                {
                    OnlineMeterHead.Refresh -= RefreshOnlineMeterPill;
                    ScrolllerAllowance.SpentReached -= OnOnlineAllowanceSpent;
                    _onlineSpentWait.Stop();
                    CloseOnlineHover();
                };
                // WPF closes the hover only on pointer leave or its timer, never on deactivation (audit-c23 item 8).
                if (OnlinePill is not { } pill) return;
                _onlineHoverLeave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
                _onlineHoverLeave.Tick += (_, _) =>
                {
                    _onlineHoverLeave.Stop();
                    if (!pill.IsPointerOver && _onlineHover?.Child?.IsPointerOver != true) CloseOnlineHover();
                };
                pill.PointerEntered += (_, _) => { _onlineHoverLeave.Stop(); OpenOnlineHover(OnlineMeterHead.Now()); };
                pill.PointerExited += (_, _) => _onlineHoverLeave.Start();
                pill.PointerPressed += (_, e) =>
                {
                    e.Handled = true;   // never a title bar drag
                    // WPF MainWindow.xaml:244 MouseLeftButtonDown: only the left button opens the Assets tab.
                    if (e.GetCurrentPoint(pill).Properties.IsLeftButtonPressed) OnlineMeterPillClick();
                };
            }
            catch (Exception ex) { Log.Warning(ex, "Online meter pill wiring failed"); }
            RefreshOnlineMeterPill();
        }

        /// <summary>WPF MainWindow.OnlineMeter.cs:199-212 OnlineMeterPill_Click: the Assets tab, then the Remote media
        /// block brought into view (the Media source block and the card sit at its top).</summary>
        internal void OnlineMeterPillClick()
        {
            CloseOnlineHover();
            try
            {
                ShowTab("assets");
                Dispatcher.UIThread.Post(() =>
                {
                    try { Named<Tabs.AssetsTabView>("AssetsTab")?.RemoteMediaBlock?.BringIntoView(); }
                    catch { /* tab gone */ }
                }, DispatcherPriority.Loaded);   // after the tab's layout, as the help glyph path below
            }
            catch (Exception ex) { Log.Debug("Online meter pill click: {E}", ex.Message); }
        }

        internal void OpenOnlinePlans(int tier)
        {
            CloseOnlineHover();
            if (LockdownActive) return;
            if (ConditioningControlPanel.Services.TierGate.ReconnectIsTheAnswer()) { _ = ReconnectFromGate(); return; }
            ShowVaultGate(null, tier);
        }

        internal void OpenOnlineHover(OnlineMeterState st)
        {
            if (!st.Show || !st.Spent || OnlinePill == null) return;
            if (_onlineHover == null)
            {
                // WPF :222: a transparent holder with a 6 px top pad (the gap under the pill, still hover ground)
                // around the card (:303-311).
                var holder = new Border
                {
                    Padding = new Thickness(0, 6, 0, 0), Background = Brushes.Transparent,
                    Child = new Border
                    {
                        Padding = new Thickness(16, 14), CornerRadius = new CornerRadius(12),
                        Background = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x30)),
                        BorderBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x5C)), BorderThickness = new Thickness(1),
                        Child = new StackPanel { Width = 276 },
                    },
                };
                holder.PointerEntered += (_, _) => _onlineHoverLeave?.Stop();
                holder.PointerExited += (_, _) => _onlineHoverLeave?.Start();
                holder.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
                {
                    if (!IsActive) Activate();
                    e.Handled = true; // The overlay's logical parent is inside the draggable title bar.
                }, RoutingStrategies.Bubble, handledEventsToo: true);
                _onlineHover = new Popup
                {
                    Child = holder, PlacementTarget = OnlinePill,   // WPF MainWindow.OnlineMeter.cs:232 Bottom, left edges level
                    Placement = WpfPlacement.ModeFor(WpfPlacementMode.Bottom), PlacementConstraintAdjustment = WpfPlacement.Adjust(WpfPlacementMode.Bottom),
                    IsLightDismissEnabled = false, Focusable = false, Topmost = false, ShouldUseOverlayLayer = true,
                };
                if (OnlinePill.Parent is Panel host) host.Children.Add(_onlineHover);
            }
            PaintOnlineHover(st);
            _onlineHover.IsOpen = true;
        }

        private void PaintOnlineHover(OnlineMeterState st)
        {
            if (OnlineHoverBody is not { } body) return;
            body.Children.Clear();
            void Line(string key, Color ink) => body.Children.Add(new TextBlock
            {
                Text = Loc.Get(key), TextWrapping = TextWrapping.Wrap, FontSize = 12,
                Foreground = new SolidColorBrush(ink), Margin = new Thickness(0, 6, 0, 0),   // WPF :283, :290
            });
            var help = F.Pill(new TextBlock
            {
                Text = "?", FontFamily = F.Display, FontWeight = FontWeight.Bold, FontSize = 16 * 0.62,   // WPF OnlineHelpGlyph size * 0.62
                Foreground = F.Lilac, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            }, new SolidColorBrush(Color.FromRgb(0x24, 0x18, 0x38)), F.Lilac, "online-help-open",
                new SolidColorBrush(Color.FromArgb(0x66, 0xB9, 0x9C, 0xFF)));
            help.Width = help.Height = 16;
            help.MinWidth = help.MinHeight = 0;
            help.Padding = new Thickness(0);
            help.Margin = new Thickness(8, 0, 0, 0);
            help.Focusable = false;
            help.VerticalAlignment = VerticalAlignment.Top;
            help.Cursor = new Cursor(StandardCursorType.Help);
            global::Avalonia.Automation.AutomationProperties.SetName(help, Loc.Get(OnlineMeterRules.HelpTitleKey));
            help.Click += (_, e) => { e.Handled = true; OpenOnlineMeterHelp(); };
            var head = new DockPanel();
            DockPanel.SetDock(help, Dock.Right);
            head.Children.Add(help);
            head.Children.Add(new TextBlock { Text = Loc.Get("online_hover_title"), FontSize = 13, FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF5)) });
            body.Children.Add(head);
            Line("online_hover_body", Color.FromRgb(0xCC, 0xCC, 0xE0));
            if (st.UpsellKey != null) Line(st.UpsellKey, Color.FromRgb(0xE0, 0xB0, 0xFF));
            if (st.SeePlansTier is int tier)
            {
                var plans = new Button { Content = Loc.Get("online_see_plans"), HorizontalAlignment = HorizontalAlignment.Left,
                    Theme = this.FindResource("SmallPinkButton") as ControlTheme, Padding = new Thickness(12, 5), FontSize = 12,
                    Margin = new Thickness(0, 10, 0, 0) };   // WPF :298
                plans.Click += (_, _) => OpenOnlinePlans(tier);
                body.Children.Add(plans);
            }
        }

        private void OpenOnlineMeterHelp()
        {
            CloseOnlineHover();
            ShowTab("assets");
            Dispatcher.UIThread.Post(() =>
            {
                if (Named<Tabs.AssetsTabView>("AssetsTab") is not { } tab) return;
                tab.RemoteMediaBlock.BringIntoView();
                // WPF MainWindow.OnlineMeter.cs:353: pinned only when the "?" is on screen. The card lives in RemoteMediaDetails
                // (WPF AssetsTabView.xaml:350), which the tab folds away while the media source is local. WPF's IsVisible is
                // false for a control not in a shown tree; Avalonia's IsEffectivelyVisible stays true on a "?" whose folded
                // ContentControl was never measured (no template, so no visual parent), so the visual tree is asked too.
                if (tab.OnlineHelp is { IsEffectivelyVisible: true } help && TopLevel.GetTopLevel(help) is not null)
                    global::ConditioningControlPanel.Avalonia.Views.Controls.Leash.LeashHelpButton.Pin(help);
            }, DispatcherPriority.Loaded);
        }

        private void CloseOnlineHover()
        {
            _onlineHoverLeave?.Stop();
            if (_onlineHover != null) _onlineHover.IsOpen = false;
        }

        /// <summary>Entry for the spent hover card's help glyph and the shell's tests (WPF OpenOnlineHelp).</summary>
        internal void OpenOnlineHelp()
        {
            OpenOnlineMeterHelp();
        }

        private void OnOnlineAllowanceSpent(object? sender, EventArgs e) => Dispatcher.UIThread.Post(QueueOnlineSpentNotice);

        private static bool OnlineNoticeHolding()
        {
            try { return FriendsLanding.World().Holding; } catch { return true; }
        }

        /// <summary>SpentReached (once per local day): the notice waits while a session, Lockdown, Strict Lock or
        /// program holds (WPF MainWindow.OnlineMeter.cs:497-504).</summary>
        internal void QueueOnlineSpentNotice()
        {
            RefreshOnlineMeterPill();
            _onlineSpentQueue.Arm(ScrolllerAllowance.Now());
            ReleaseOnlineSpentNotice();
        }

        /// <summary>WPF MainWindow.OnlineMeter.cs:506-518.</summary>
        internal void ReleaseOnlineSpentNotice()
        {
            try
            {
                if (_onlineSpentQueue.TryRelease(ScrolllerAllowance.Now(), OnlineNoticeHolding()) && ScrolllerAllowance.Spent)
                    ShowOnlineSpentNotice();
                if (_onlineSpentQueue.Pending) _onlineSpentWait?.Start();
                else _onlineSpentWait?.Stop();
            }
            catch (Exception ex) { Log.Debug("Online spent notice queue: {E}", ex.Message); }
        }

        /// <summary>WPF MainWindow.OnlineMeter.cs:522-552: a corner notice in the shared FriendNotices stack, bottom
        /// right of the game, panel or launcher screen. A hold that folds it before it is read puts it back in the queue.</summary>
        private void ShowOnlineSpentNotice()
        {
            try
            {
                RefreshOnlineMeterPill();
                var tier = OnlineMeterRules.SpentNoticePlansTier(ScrolllerAllowance.Plan, LockdownActive);
                var notice = new FriendNotice(NoticeKind.Watch, "ccp:online-media", Loc.Get("online_meter_label"),
                    DateTimeOffset.UtcNow, OnlineMeterRules.NoticeLifetimeMs);
                FriendNotices.Present(FriendsLanding.NoticeAnchor(), notice, new NoticeLook   // WPF MainWindow.OnlineMeter.cs:530
                {
                    Line = Loc.Get("online_toast_spent"),
                    Icon = () => new Grid
                    {
                        Width = 34,
                        VerticalAlignment = VerticalAlignment.Top,
                        Children = { new OnlineMeterRing { Width = 22, Height = 22, Tone = OnlineMeterTone.Spent, Percent = 100, Margin = new Thickness(0, 4, 0, 0) } },
                    },
                    ActionLabel = tier != null ? Loc.Get("online_see_plans") : null,
                    Act = tier is int t ? _ => OpenOnlinePlans(t) : null,
                    // Missed = ran out, pushed off, or folded by a hold; only the hold brings it back.
                    Missed = _ =>
                    {
                        if (!OnlineNoticeHolding()) return;
                        _onlineSpentQueue.Arm(ScrolllerAllowance.Now());
                        _onlineSpentWait?.Start();
                    },
                });
            }
            catch (Exception ex) { Log.Debug("Online spent notice: {E}", ex.Message); }
        }

        internal void RefreshOnlineMeterPill()
        {
            try
            {
                var st = OnlineMeterHead.Now();
                PaintOnlineMeterPill(st);
                OfferOnlineLicenceCard(st);   // WPF RefreshOnlineMeter :163 (MainShellWindow.OnlineLicence.cs)
            }
            catch (Exception ex) { Log.Debug("Online meter pill refresh failed: {E}", ex.Message); }
        }

        internal void PaintOnlineMeterPill(OnlineMeterState st)
        {
            if (OnlinePill is not { } pill || OnlinePillText is not { } text) return;
            pill.IsVisible = st.Show;
            if (!st.Show || !st.Spent) CloseOnlineHover();
            else if (_onlineHover?.IsOpen == true) PaintOnlineHover(st);
            if (!st.Show) return;
            text.Text = OnlineMeterHead.PillText(st);
            // WPF MainWindow.OnlineMeter.cs:188 OnlineText2 (#CCCCE0, :30) once the daily share is spent.
            text.Foreground = st.Spent ? new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xE0)) : Brushes.White;
            if (OnlinePillRing is { } ring) { ring.Percent = st.Percent; ring.Tone = st.Tone; }
            pill.Background = new SolidColorBrush(st.Tone switch
            {
                OnlineMeterTone.Spent => Color.FromRgb(0x2E, 0x2E, 0x4A),
                OnlineMeterTone.Amber => Color.FromRgb(0x2E, 0x24, 0x16),
                _ => Color.FromRgb(0x25, 0x1A, 0x38),
            });
            ToolTip.SetTip(pill, st.Spent ? null : Loc.Get("online_meter_label"));
        }
    }
}
