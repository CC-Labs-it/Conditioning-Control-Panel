using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls.Documents;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using ConditioningControlPanel.Localization;
using F = ConditioningControlPanel.Avalonia.Views.Controls.FriendsDrawer;
using Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Leash;

namespace ConditioningControlPanel.Avalonia.Views.Tabs;

/// <summary>Social &gt; Leash. WPF page repaint and the leashed account's own card.</summary>
public partial class LeashTabView : UserControl
{
    private readonly Func<ILeashService?> _resolve;
    private readonly Func<Window?> _owner;
    private readonly bool _asDrawer;
    private bool _drawerOpen;
    private ILeashService? _service;
    private LeashSelfCard? _self;
    private readonly Dictionary<string, LeashHolderCard> _holders = new();

    internal Button Help { get; }

    /// <summary>The empty page's "open Friends" pill (WPF LeashTabView.EmptyButton).</summary>
    internal Button EmptyButton { get; }

    public LeashTabView() : this(() => LeashHead.Service) { }
    internal LeashTabView(Func<ILeashService?> service, bool asDrawer = false, Func<Window?>? ownerWindow = null)
    {
        _resolve = service;
        _owner = ownerWindow ?? (() => TopLevel.GetTopLevel(this) as Window);
        _asDrawer = asDrawer;
        InitializeComponent();
        if (asDrawer)
        {
            ((Panel)SectionHost.Parent!).Children.Remove(SectionHost);
            Content = SectionHost;
        }
        // WPF LeashTabView.xaml.cs:36, Explain/LeashExplainer.cs:220-234: own to the host window even from a drawer popup.
        Help = LeashExplainWindow.HelpButton("leashed", _owner);
        HelpHost.Child = Help;
        // WPF LeashTabView.xaml.cs:41-47: FriendsLook.Pill in mint (radius 10, padding 16,6, 13 pt, mint hover), so it
        // lifts on hover and squishes on press as every drawer pill does.
        var emptyLabel = new TextBlock { FontFamily = F.Display, FontSize = 13 };
        emptyLabel.Bind(TextBlock.TextProperty, new Binding("[social_leash_empty_open]") { Source = LocalizationManager.Instance, Mode = BindingMode.OneWay });
        EmptyButton = F.Pill(emptyLabel, F.Mint, F.MintInk, "leash-page-open-friends", F.Mint, F.Mint);
        (EmptyButton.CornerRadius, EmptyButton.Padding, EmptyButton.HorizontalAlignment) = (new CornerRadius(10), new Thickness(16, 6, 16, 6), HorizontalAlignment.Center);
        EmptyButton.Click += (_, _) => (TopLevel.GetTopLevel(this) as MainShellWindow)?.ShowTab("friends");
        EmptyButtonHost.Child = EmptyButton;
        // WPF Controls/Leash/LeashDrawerSection.cs:37-59, 92-111: bind when hosted, release when hidden/detached,
        // and re-subscribe + repaint + report seen when becoming visible again.
        AttachedToVisualTree += (_, _) => { LeashHead.ServiceChanged += OnServiceChanged; OnServiceChanged(); };
        DetachedFromVisualTree += (_, _) => { LeashHead.ServiceChanged -= OnServiceChanged; Unsubscribe(fold: true); };
        PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            if (!IsVisible) Unsubscribe(fold: true);
            else if (!_asDrawer && VisualRoot != null && IsEffectivelyVisible) OnShown();
        };
    }

    internal bool ShowingEmpty => EmptyPanel.IsVisible;
    /// <summary>The drawer's leash fold reads these for its header (WPF LeashDrawerSection.cs:32,46-49).</summary>
    internal event Action? Changed;
    internal LeashSnapshot Current { get; private set; } = LeashSnapshot.Empty;
    internal ILeashService? Service => _service;
    internal bool HasCards => SectionHost.Children.Count > 0;
    internal LeashSelfCard? SelfCard => _self;

    // WPF FriendsDrawer.cs:189-218: the drawer owns the section while open.
    internal void SetDrawerOpen(bool open)
    {
        _drawerOpen = open;
        if (open) OnShown(); else Unsubscribe(fold: true);
    }

    internal void OnShown()
    {
        Unsubscribe(fold: false);
        try { _service = _resolve(); } catch { _service = null; }
        if (_service != null) { _service.SnapshotChanged += OnSnapshot; _service.ReceiptsChanged += OnReceipts; }
        SafeRender();
    }

    private void Unsubscribe(bool fold)
    {
        if (_service != null) { _service.SnapshotChanged -= OnSnapshot; _service.ReceiptsChanged -= OnReceipts; }
        if (fold) foreach (var card in _holders.Values) card.Fold();
    }
    private void OnServiceChanged()
    {
        if (!global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            global::Avalonia.Threading.Dispatcher.UIThread.Post(OnServiceChanged);
            return;
        }
        if (VisualRoot != null && (_asDrawer ? _drawerOpen : IsEffectivelyVisible)) OnShown();
    }
    private void OnSnapshot(LeashSnapshot _) => SafeRender();
    private void OnReceipts() => SafeRender();
    private void SafeRender()
    {
        try { Render(); }
        catch (Exception ex) { Serilog.Log.Debug("[Leash] page repaint failed: {E}", ex.Message); }
    }

    // WPF LeashDrawerSection.cs:41 NoteOnScreen: offers and today's task are seen once on screen; punishments on the gate.
    internal void NoteOnScreen() => NoteShownIfVisible(Current);

    private void Render()
    {
        var snap = LeashSnapshot.Empty;
        try { if (_service?.Available == true) snap = _service.Snapshot ?? LeashSnapshot.Empty; }
        catch { snap = LeashSnapshot.Empty; }
        var me = snap.Me;
        Current = snap;
        var cards = new List<Control>();
        // WPF LeashDrawerSection.cs:118, :94: offers precede the own card and are seen on screen.
        foreach (var offer in snap.Offers) cards.Add(OfferRow(offer));
        if (me != null)
        {
            if (_self == null) _self = new LeashSelfCard(me, () => _service);
            else _self.Update(me);
            cards.Add(_self);
        }
        else _self = null;
        // WPF LeashDrawerSection.cs:113-150: keep each held card and its open sheet across polls.
        foreach (var held in snap.Holding)
        {
            if (!_holders.TryGetValue(held.Who.Id, out var card))
                _holders[held.Who.Id] = card = new LeashHolderCard(held, () => _service);
            else card.Update(held);
            cards.Add(card);
        }
        foreach (var id in _holders.Keys.Except(snap.Holding.Select(h => h.Who.Id)).ToArray()) _holders.Remove(id);
        foreach (var gone in SectionHost.Children.Where(c => !cards.Contains(c)).ToArray()) SectionHost.Children.Remove(gone);
        for (var i = 0; i < cards.Count; i++)
            if (i >= SectionHost.Children.Count || !ReferenceEquals(SectionHost.Children[i], cards[i]))
            {
                SectionHost.Children.Remove(cards[i]);
                SectionHost.Children.Insert(i, cards[i]);
            }
        SectionHost.IsVisible = cards.Count > 0;
        EmptyPanel.IsVisible = cards.Count == 0;
        NoteShownIfVisible(snap);
        Changed?.Invoke();
    }

    // WPF LeashDrawerSection.cs:92-111: offers and today's assignment are seen here; punishments are seen on the gate.
    private void NoteShownIfVisible(LeashSnapshot snap)
    {
        var svc = _service;
        if (svc == null || !IsEffectivelyVisible) return;
        try
        {
            foreach (var offer in snap.Offers) svc.NoteShown(offer.Id);
            if (snap.Me?.Assignment is { } a) svc.NoteShown(a.Aid);
        }
        catch (Exception ex) { Serilog.Log.Debug("[Leash] seen note failed: {E}", ex.Message); }
    }

    // WPF LeashDrawerSection.cs:159-196: sender, copy and Look pill.
    private Control OfferRow(LeashOffer o)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var av = F.Avatar(o.From.Name, 34, null, o.From.Look, o.From.AvatarUrl);
        av.Margin = new Thickness(0, 0, 8, 0);
        g.Children.Add(av);
        // WPF LeashDrawerSection.cs:184 sets no font: the drawer's inherited Segoe UI (MainWindow.xaml:28, LauncherWindow.xaml:22).
        var t = new TextBlock { FontSize = 12.5, Foreground = F.Text, FontFamily = F.Body, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        t.Inlines = new InlineCollection
        {
            new Run(o.From.Name) { Foreground = F.Gold, FontWeight = FontWeight.SemiBold },
            new Run(" " + Loc.Get("leash_ask_title")),
        };
        Grid.SetColumn(t, 1);
        g.Children.Add(t);
        // WPF LeashLook.Chunky gold: lit top, pale rim and soft gold glow.
        var gold = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.Parse("#FFE3A0"), 0), new GradientStop(Color.Parse("#FFCF6B"), 1) },
        };
        // WPF LeashLook.cs:97-98: the gold body is also its hover (FriendsLook.Pill's hoverBg), never the purple wash.
        var look = F.Pill(Loc.Get("leash_offer_look"), gold, LeashAskCard.Ink, "leash-offer-look", new SolidColorBrush(Color.Parse("#33FFFFFF")), gold);
        look.Padding = new Thickness(8, 7);
        look.CornerRadius = new CornerRadius(11);
        if (look.Content is TextBlock label) label.FontWeight = FontWeight.SemiBold;
        // WPF Controls/Leash/LeashSurfaces.cs:230-245: own the ask overlay to the host window even from a drawer popup.
        look.Click += (_, _) => LeashAskWindow.Open(o, () => _service, _owner());
        // A sibling shadow keeps the glow without re-blurring the button on every frame (P82).
        var glow = new Border
        {
            Tag = "leash-offer-look-glow", IsHitTestVisible = false, Background = gold, CornerRadius = new CornerRadius(11),
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 12, Color = Color.FromArgb(89, 0xFF, 0xCF, 0x6B) }),
        };
        var lookHost = new Grid { Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { glow, look } };
        Grid.SetColumn(lookHost, 2);
        g.Children.Add(lookHost);
        return new Border
        {
            Background = LeashAskCard.Card, BorderBrush = LeashAskCard.GoldDeep, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 8, 8, 8), Margin = new Thickness(0, 4, 0, 4),
            Tag = "leash-offer-row:" + o.From.Id, Child = g,
        };
    }
}
