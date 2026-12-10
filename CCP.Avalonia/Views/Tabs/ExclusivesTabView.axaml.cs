using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Tabs
{
    /// <summary>
    /// PORTED from ConditioningControlPanel/Views/Tabs/ExclusivesTabView.xaml.cs.
    ///
    /// <para>The WPF shell owns only the backdrop and geometry chores; all roster/card logic lives
    /// in MainWindow.Exclusives.cs. What survived here is the ambient canvas tuning (fog + dust +
    /// aurora at 0.75 plus VaultMotes, copied from StartExclusivesMotion - canvas composition, not service logic)
    /// plus the roster/gate repaint (RefreshVault), which reads Core's ExclusiveFeature.All.</para>
    ///
    /// <para>Dropped:
    /// <c>RoundClipOnResize</c> - WPF's ClipToBounds is rectangular, so a rounded host needed clip
    /// geometry tracked against every resize; an Avalonia Border clips its child to its own
    /// CornerRadius, so the helper has no work left. Its two other callers were MainWindow's card
    /// builder, whose cards are this view's ExclusiveCardRow / ExclusiveGroupRow templates (RefreshVault).</para>
    /// </summary>
    public partial class ExclusivesTabView : UserControl
    {
        private readonly AmbientFxCanvas _ambientFx;
        private static readonly Color ZoneGold = Color.FromRgb(0xFF, 0xC8, 0x5A);
        private static readonly Color ZoneCyan = Color.FromRgb(0x6F, 0xE8, 0xFF);
        private static readonly Color ZoneLilac = Color.FromRgb(0xB7, 0x9C, 0xFF);
        private bool _vaultZonesQueued, _vaultZonesPending, _ambientNeedsRefresh;
        internal int VaultZoneUpdates { get; private set; }

        public ExclusivesTabView()
        {
            AvaloniaXamlLoader.Load(this);

            _ambientFx = this.FindControl<AmbientFxCanvas>("ExclusivesAmbientFx")!;
            this.FindControl<Image>("SpotArtImage")!.RenderTransform = _kenBurns;
            foreach (var name in new[] { "SpotVeilLock", "SpotFreeToday" }) _fxParts.Add(this.FindControl<Control>(name)!);

            // WPF EnsureExclusivesBuilt waits for navigation. Hidden tabs must not decode
            // the catalogue, spotlight or backdrop while Home is being constructed.
            Loaded += (_, _) => EnsureVisibleContent();

            // The shell enrolls the room in RegisterTabFx on first arrival at "premium",
            // matching WPF EnsureExclusivesBuilt. This view composes it and stops it on unload;
            // the canvas also self-gates on motion, tier and window focus.
            Loaded += OnLoaded;
            this.FindControl<ScrollViewer>("ContentScroll")!.ScrollChanged += (_, _) => QueueVaultZones();
            this.FindControl<ItemsControl>("ExclusivesShelf")!.SizeChanged += (_, _) => QueueVaultZones();
            _ambientFx.SizeChanged += (_, _) => QueueVaultZones();
            _ambientFx.ClockStarted += () => { if (_vaultZonesPending) QueueVaultZones(); };
            Unloaded += OnUnloaded;
            // PLAYBOOK P01: the shell hides tabs with IsVisible, so the motion clock follows it too.
            PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) { Dispatcher.UIThread.Post(EnsureVisibleContent, DispatcherPriority.Background); WakeMotion(); UpdateMotion(); } };
            // Main bf57cecdf: columns follow the width, cards stretch to fill the row (Core ExclusiveShelfFit).
            this.FindControl<ItemsControl>("ExclusivesShelf")!.SizeChanged += (_, e) => { if (e.WidthChanged) FitShelf(); };
        }

        private readonly HashSet<VaultCardAura> _auras = new();
        // ONE loop for the flair that ignores the performance tier (owned-card auras and the group-sign
        // sheen, WPF MainWindow.Exclusives.Flair.cs:107-110, :128); the ambient _motion clock drives both otherwise.
        private BeatLoop? _flairMotion;
        private long _auraStart;
        private bool _vaultLoaded, _auraOnly;
        internal bool AuraRunning => _auraOnly && _flairMotion?.IsRunning == true;

        private void UpdateFlairMotion()
        {
            bool need = _auraOnly || _signStandalone;
            if (!need) { _flairMotion?.Stop(); _flairMotion = null; }
            else if (_flairMotion == null)
            {
                _flairMotion = new BeatLoop(this, _ => { AuraFrame(); if (_signStandalone) SignTick(); });
                _flairMotion.Start();
            }
        }

        internal void AuraFrame()
        {
            if (!AuraRunning) return;
            double t = FxAdorner.Time.GetElapsedTime(_auraStart).TotalSeconds;
            foreach (var aura in _auras) if (aura.IsVisible) aura.Frame(t, full: AmbientFxCanvas.Env.Level == MotionLevel.Full);
        }

        private void Aura_Loaded(object? sender, RoutedEventArgs e)
        {
            if (sender is VaultCardAura aura && _auras.Add(aura) && _motion == null && !AuraRunning) aura.Rest();
        }

        private void Aura_Unloaded(object? sender, RoutedEventArgs e)
        {
            if (sender is VaultCardAura aura) { aura.Rest(); _auras.Remove(aura); }
        }

        public static readonly StyledProperty<double> CardWidthProperty = AvaloniaProperty.Register<ExclusivesTabView, double>(nameof(CardWidth), Services.UI.ExclusiveShelfFit.BaseWidth);
        public static readonly StyledProperty<double> CardHeightProperty = AvaloniaProperty.Register<ExclusivesTabView, double>(nameof(CardHeight), Services.UI.ExclusiveShelfFit.BaseHeight);
        public static readonly StyledProperty<double> GroupHeadWidthProperty = AvaloniaProperty.Register<ExclusivesTabView, double>(nameof(GroupHeadWidth), double.NaN);

        /// <summary>The fitted card size the shelf templates bind to (WPF FitExclusiveShelf sets it per child).</summary>
        public double CardWidth { get => GetValue(CardWidthProperty); set => SetValue(CardWidthProperty, value); }
        public double CardHeight { get => GetValue(CardHeightProperty); set => SetValue(CardHeightProperty, value); }

        /// <summary>A group header spans the row, so the WrapPanel breaks the line after it.</summary>
        public double GroupHeadWidth { get => GetValue(GroupHeadWidthProperty); set => SetValue(GroupHeadWidthProperty, value); }

        /// <summary>WPF FitExclusiveShelf: every card sized for the shelf's width (each card's right/bottom margin is the Gap).</summary>
        internal void FitShelf()
        {
            double width = this.FindControl<ItemsControl>("ExclusivesShelf")!.Bounds.Width;
            if (width <= 0) return;
            var (_, w, h) = Services.UI.ExclusiveShelfFit.For(width);
            (CardWidth, CardHeight, GroupHeadWidth) = (w, h, Math.Max(0, width - 1));
        }

        private bool _plansMode, _plansActive = true;

        /// <summary>
        /// WPF Views/Tabs/ExclusivesTabView.xaml.cs:133: Settings &gt; Account &amp; Plans hosts this view inline with
        /// its own header, the tier plates and a link to the Premium page; the spotlight and shelf stay on the
        /// Premium page. The inner scroller is unhooked (its content lifted out, as WPF does) so the Settings
        /// page owns the wheel.
        /// </summary>
        public bool PlansMode
        {
            get => _plansMode;
            set
            {
                _plansMode = value;
                this.FindControl<ItemsControl>("ExclusivesShelf")!.IsVisible = !value;
                this.FindControl<Border>("SpotlightCard")!.IsVisible = !value;
                this.FindControl<Button>("BtnSeePremium")!.IsVisible = value;
                this.FindControl<Control>("InvitesHost")!.IsVisible = value;
                BindLoc("TxtVaultTitle", value ? "plans_header_title" : "premium_page_title");
                BindLoc("TxtVaultSub", value ? "plans_header_sub" : "premium_page_sub");
                var scroll = this.FindControl<ScrollViewer>("ContentScroll")!;
                scroll.VerticalScrollBarVisibility =
                    value ? global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
                          : global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
                // WPF ExclusivesTabView.xaml.cs:152-160: lift the content out of the ScrollViewer, so every wheel
                // notch over the embedded page reaches the Settings page's own scroller.
                if (value && scroll.Content is Control content && scroll.Parent is Panel host)
                {
                    var index = host.Children.IndexOf(scroll);
                    scroll.Content = null;
                    host.Children.RemoveAt(index);
                    host.Children.Insert(index, content);
                }
            }
        }

        /// <summary>Rebound, never assigned, so a language switch still repaints it (WPF BindLoc, P09).</summary>
        private void BindLoc(string name, string key) => this.FindControl<TextBlock>(name)!.Bind(TextBlock.TextProperty,
            (global::Avalonia.Data.Binding)new Localization.StrExtension(key).ProvideValue(null!));

        /// <summary>
        /// WPF Views/Tabs/AppSettingsTabView.xaml.cs:177 and MainWindow/MainWindow.Exclusives.cs:296: Settings is one scrolling
        /// page, so the Account &amp; Plans copy is "visible" on every section; its motion follows the lit pill
        /// instead, on while Account is the section in view and parked elsewhere. Becoming active repaints, as
        /// WPF ShowVaultPage runs RefreshVaultCore. The Premium page never clears it.
        /// </summary>
        internal bool PlansActive
        {
            get => _plansActive;
            set
            {
                if (_plansActive == value) return;
                _plansActive = value;
                if (value) RefreshVault();
                if (this.IsAttachedToVisualTree()) { if (value) StartAmbient(); else _ambientFx.Stop(); }
                UpdateMotion();
            }
        }

        private void RefreshJustSubscribed() => this.FindControl<StackPanel>("JustSubscribedRow")!.IsVisible = Platform.EntitlementRefresh.EffectiveTier < 2;

        private async void JustSubscribed_Click(object? sender, RoutedEventArgs e)
        {
            var button = this.FindControl<Button>("BtnJustSubscribed")!;
            var status = this.FindControl<TextBlock>("TxtJustSubscribed")!;
            button.IsEnabled = false;
            status.Text = Loc.Get("plans_just_subscribed_checking");
            try { status.Text = Loc.Get(Services.JustSubscribedRule.LocKey(await Platform.EntitlementRefresh.CheckAsync())); }
            catch (Exception ex) { Serilog.Log.Debug(ex, "Subscription check failed"); status.Text = Loc.Get("plans_just_subscribed_unreachable"); }
            finally { button.IsEnabled = true; }
        }

        private void OnLoaded(object? sender, RoutedEventArgs e)
        {
            Platform.EntitlementRefresh.Changed += RefreshJustSubscribed;
            RefreshJustSubscribed();
            _vaultLoaded = true;
            CoreMods.ModChanged += OnModChanged;
            LocalizationManager.Instance.LanguageChanged += OnLanguageChanged;
            AmbientFxCanvas.Env.MotionGateChanged += RefreshVaultMotion;
            if (_plansActive) StartAmbient();
            UpdateMotion();
        }

        /// <summary>ModChanged may be raised off the UI thread; marshal before touching the Image.</summary>
        private void OnModChanged(object? sender, ModPackage mod) => Dispatcher.UIThread.Post(() =>
        {
            _vaultState = null;   // a same-id reload still repaints every card
            _backdropLoaded = false;
            _catalogueDirty = true;
            EnsureVisibleContent();
        });

        /// <summary>WPF binds the group headers live (BindVaultLoc); here the rows are rebuilt (PLAYBOOK P09).</summary>
        private void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(RefreshVault);

        private bool _backdropLoaded;
        private bool _catalogueDirty = true;
        internal bool CatalogueBuilt { get; private set; }

        private void EnsureVisibleContent()
        {
            if (!IsLoaded || (!CatalogueBuilt && !IsEffectivelyVisible)) return;
            if (!_backdropLoaded) { LoadBackdrop(); _backdropLoaded = true; }
            // ShowTab refreshes synchronously; the queued visibility pass must not rebuild it.
            if (!CatalogueBuilt || _catalogueDirty) RefreshVault();
        }

        /// <summary>WPF Views/Tabs/ExclusivesTabView.xaml.cs:96-103 (1400px cap at :37): null keeps what is already painted rather than blanking the room.</summary>
        private void LoadBackdrop()
        {
            var art = Helpers.ModArt.TryLoad("exclusives/vault_backdrop.png", 1400);
            if (art != null) this.FindControl<Image>("VaultBackdrop")!.Source = art;
        }

        /// <summary>WPF MainWindow.Exclusives.cs StartExclusivesMotion: the Premium page is the vault
        /// (room + motes at 0.75); Account &amp; Plans keeps the plain room at 0.55, no motes.</summary>
        private void StartAmbient()
        {
            var room = AmbientFxLayers.FogDrift | AmbientFxLayers.DustField | AmbientFxLayers.AuroraWash;
            _ambientFx.StartLayers(new AmbientFxConfig
            {
                Layers = _plansMode ? room
                    : AmbientFxCanvas.Env.Level == MotionLevel.Full ? room | AmbientFxLayers.VaultMotes
                    : AmbientFxLayers.VaultMotes,
                Intensity = _plansMode ? 0.55 : 0.75,
                FogPuffs = 3,
            }, preservePause: true);
        }

        private void RefreshVaultMotion()
        {
            _ambientNeedsRefresh = true;
            if (IsEffectivelyVisible && _plansActive)
            {
                StartAmbient();
                _ambientNeedsRefresh = false;
                QueueVaultZones();
            }
            UpdateMotion();
        }

        // Like WPF QueueVaultZones: scroll and size bursts share one pass after layout.
        internal void QueueVaultZones()
        {
            _vaultZonesPending = true;
            if (_vaultZonesQueued || !CanUpdateVaultZones) return;
            _vaultZonesQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                _vaultZonesQueued = false;
                UpdateVaultZones();
            }, DispatcherPriority.Background);
        }

        private bool CanUpdateVaultZones => IsEffectivelyVisible && _ambientFx.IsTicking
            && _ambientFx.Bounds.Width > 0 && _ambientFx.Bounds.Height > 0;

        // Layout changes include scrolling and shelf reflow. Coordinates belong to the canvas,
        // so motes stay on their cards rather than the old scroll position.
        internal void UpdateVaultZones()
        {
            if (!CanUpdateVaultZones) { _vaultZonesPending = true; return; }
            _vaultZonesPending = false;
            VaultZoneUpdates++;
            var zones = new List<VaultZone>();
            foreach (var c in this.GetVisualDescendants().OfType<Control>())
            {
                if (!c.IsEffectivelyVisible || c.Bounds.Width <= 0) continue;
                Services.UI.PremiumGroup group;
                int weight = 2;
                if (c.Name == "ExCard" && c.DataContext is ExclusiveCardRow card)
                {
                    group = Services.UI.PremiumShelfOrder.GroupOf(card.Feature.Key, card.Tier);
                    weight = card.IsLocked ? 1 : 2;
                }
                else if (c.Name == "VaultSign" && c.DataContext is ExclusiveGroupRow head) group = head.Group;
                else continue;
                if (c.TranslatePoint(default, _ambientFx) is not { } at) continue;
                var bounds = new Rect(at, c.Bounds.Size);
                if (bounds.Bottom < 0 || bounds.Top > _ambientFx.Bounds.Height) continue;
                var diamond = group == Services.UI.PremiumGroup.Prime;
                var hue = diamond ? ZoneCyan : group == Services.UI.PremiumGroup.Basic ? ZoneGold : ZoneLilac;
                for (int i = 0; i < weight; i++) zones.Add(new VaultZone(bounds, hue, diamond));
            }
            _ambientFx.SetVaultZones(zones);
        }

        private void OnUnloaded(object? sender, RoutedEventArgs e)
        {
            Platform.EntitlementRefresh.Changed -= RefreshJustSubscribed;
            _vaultLoaded = false;
            CoreMods.ModChanged -= OnModChanged;
            LocalizationManager.Instance.LanguageChanged -= OnLanguageChanged;
            AmbientFxCanvas.Env.MotionGateChanged -= RefreshVaultMotion;
            _vaultState = null;   // detached: a same-id mod reload goes unheard, so repaint on the next show
            _ambientFx.Stop();
            UpdateMotion();
        }

        // ------------------------------------------------------------------
        // The vault (WPF MainWindow.Exclusives.cs EnsureExclusivesBuilt + RefreshExclusivesTab)
        // ------------------------------------------------------------------

        private (ExclusiveFeature Feature, bool Shown, ExclusiveGateState State, bool FreeToday)[]? _vaultState;
        private (ExclusiveFeature Feature, bool Shown, ExclusiveGateState State, bool FreeToday)[] _vaultProbe = new (ExclusiveFeature, bool, ExclusiveGateState, bool)[ExclusiveFeature.All.Count];
        private ExclusiveCardRow?[] _vaultCards = new ExclusiveCardRow?[ExclusiveFeature.All.Count];
        private ObservableCollection<object>? _vaultRows;
        private string? _vaultMod;
        private string? _vaultLanguage;
        private Color _vaultAccent;

        /// <summary>
        /// Repaints the spotlight and the shelf from <see cref="ExclusiveFeature.All"/> and each
        /// feature's live gate. Called on every show of the tab
        /// (MainShellWindow.OnTabShown) and on a mod switch, as WPF's refresh is.
        /// </summary>
        internal void RefreshVault()
        {
            if (!CatalogueBuilt && !IsEffectivelyVisible) { _catalogueDirty = true; return; }
            CatalogueBuilt = true;
            _catalogueDirty = false;
            if (_ambientNeedsRefresh) RefreshVaultMotion();
            QueueVaultZones();
            RefreshJustSubscribed();
            // WPF MainWindow.Exclusives.cs:1022; Core retains the retry and sandbox gates.
            _ = App.DailyFree?.RefreshAsync();
            var mod = CoreMods.ActiveModId;
            var language = LocalizationManager.Instance.CurrentLanguage;
            var state = _vaultProbe;
            var accent = VaultAccent();
            // The accent is a paint input too: untiered card edges and the spotlight rim follow it.
            // Plans mode never publishes _vaultState, so it repaints the chrome on every refresh as before.
            bool rebuild = _vaultState == null || _vaultMod != mod || _vaultLanguage != language || _vaultAccent != accent;
            if (rebuild)
            {
                RetintVaultChrome();
                RefreshHeaderArt();   // mod-keyed art; the tier plates decode uncached
            }
            // WPF MainWindow.Exclusives.cs:969: Plans repaints plates and its throttled invites.
            if (_plansMode)
            {
                RefreshTierPlates();
                _ = this.FindControl<Controls.Invites.InvitePanel>("InvitesCard")!.RefreshAsync();
                return;
            }
            bool changed = rebuild;
            // Probe every door, including hidden ones, without allocating on unchanged visits.
            for (int i = 0; i < state.Length; i++)
            {
                var f = ExclusiveFeature.All[i];
                var gate = f.GateState();
                state[i] = (f, f.Shown(), gate, f.IsFreeToday(gate));
                changed |= _vaultState == null || _vaultState[i] != state[i];
            }
            RefreshTierPlates();
            if (!changed) return;

            // WPF ArrangeVaultShelf (polish 12): Basic, Prime, Free, each under its header, open doors first,
            // roster order within each half (Core PremiumShelfOrder). The two reserved seats are dropped. Just
            // Drop until the server opens its door and the Arcademy behind its build flag are hidden, not veiled.
            var rows = new List<object>();
            if (rebuild) _vaultCards = new ExclusiveCardRow?[state.Length];
            for (int i = 0; i < state.Length; i++)
            {
                var entry = state[i];
                if (_vaultCards[i] is { } existing) existing.UpdateGate(entry.State, entry.FreeToday);
                else if (entry.Shown || i == 0)
                    _vaultCards[i] = new ExclusiveCardRow(entry.Feature, entry.State, entry.FreeToday);
            }
            var cards = state.Select((entry, i) => entry.Shown ? _vaultCards[i] : null).OfType<ExclusiveCardRow>();
            foreach (var (group, items) in Services.UI.PremiumShelfOrder.Arrange(cards, r => r.Feature.Key, r => r.Tier, r => !r.IsLocked))
            {
                var header = rebuild ? null : _vaultRows!.OfType<ExclusiveGroupRow>().FirstOrDefault(r => r.Group == group);
                if (header == null) header = new ExclusiveGroupRow(group, items.Count(r => !r.IsLocked), items.Count);
                else header.UpdateCount(items.Count(r => !r.IsLocked), items.Count);
                rows.Add(header);
                rows.AddRange(items);
            }
            if (rebuild)
                this.FindControl<ItemsControl>("ExclusivesShelf")!.ItemsSource = _vaultRows = new ObservableCollection<object>(rows);
            else
            {
                // WPF retains cards when access reorders the shelf. Move only the affected rows;
                // replacing ItemsSource would re-template every card and decode its art again.
                for (int i = _vaultRows!.Count - 1; i >= 0; i--)
                    if (!rows.Contains(_vaultRows[i])) _vaultRows.RemoveAt(i);
                for (int i = 0; i < rows.Count; i++)
                {
                    int old = _vaultRows.IndexOf(rows[i]);
                    if (old < 0) _vaultRows.Insert(i, rows[i]);
                    else if (old != i) _vaultRows.Move(old, i);
                }
                foreach (var part in _fxParts) Dress(part);
            }

            var spot = _vaultCards[0]!;
            var spotArt = this.FindControl<Image>("SpotArtImage")!;
            if (rebuild)
            {
                var banner = ModArt.FirstOf(new[] { ArtName(spot.Feature.BannerArtResource) }, 1400);
                spotArt.Source = banner ?? spot.Art;
                // WPF ApplySpotlightArt: the Ken Burns zoom centres on a banner, on the focal point of card art.
                spotArt.RenderTransformOrigin = banner != null
                    ? RelativePoint.Center
                    : new RelativePoint(spot.Feature.FocalX, spot.Feature.FocalY, RelativeUnit.Relative);
            }
            this.FindControl<TextBlock>("TxtSpotTitle")!.Text = spot.Title;
            this.FindControl<TextBlock>("TxtSpotTagline")!.Text = spot.Tagline;
            this.FindControl<Border>("SpotBadge")!.IsVisible = spot.HasBadge;
            this.FindControl<TextBlock>("TxtSpotBadge")!.Text = spot.BadgeText;
            this.FindControl<Border>("SpotVeil")!.IsVisible = spot.IsLocked;
            this.FindControl<TextBlock>("TxtSpotFreeToday")!.Text = Loc.Get("mosaic_free_today");
            this.FindControl<Border>("SpotFreeToday")!.IsVisible = spot.HasFreePill;
            var badge = this.FindControl<TierBadge>("SpotTierBadge")!;
            badge.Tier = spot.Tier;
            badge.FreeToday = spot.BadgeFreeToday;
            var card = this.FindControl<Border>("SpotlightCard")!;
            // WPF VaultLivery.Apply at hero weight: tiered = livery + 4px living rim; untiered = resting/gold edge.
            TierFxBorder.SetRimThickness(card, 4);
            TierFxBorder.SetTier(card, spot.Tier);
            card.BorderBrush = spot.Tier > 0 ? ExclusiveCardRow.Livery(spot.Tier) : spot.FreeToday ? ExclusiveCardRow.EdgeFree : new SolidColorBrush(WithAlpha(VaultAccent(), 0x66));
            card.BorderThickness = new Thickness(spot.Tier > 0 ? 4 : spot.FreeToday ? 2 : 1);
            card.Cursor = spot.Cursor;
            ToolTip.SetTip(card, spot.UnavailableTip);
            var open = this.FindControl<Button>("BtnSpotOpen")!;
            open.IsEnabled = spot.IsAvailable;
            ToolTip.SetTip(open, spot.UnavailableTip);
            ToolTip.SetShowOnDisabled(open, true);
            Dress(this.FindControl<Control>("SpotFreeToday")!);
            Dress(this.FindControl<Control>("SpotVeilLock")!);   // WPF :799 breathes only under a shown veil
            // Publish only after a successful repaint. ModChanged clears this even for a same-id reload.
            _vaultProbe = _vaultState ?? new (ExclusiveFeature, bool, ExclusiveGateState, bool)[state.Length];
            (_vaultState, _vaultMod, _vaultLanguage, _vaultAccent) = (state, mod, language, accent);
        }

        private void RefreshHeaderArt()
        {
            // WPF MainWindow.Exclusives.cs:1012-1015; MainWindow.xaml.cs:2761-2776:
            // themed variant first, but a third-party mod owns the base path.
            // null preserves the last painted face; FirstOf caches per active mod (RefreshVault repaints often).
            if (ModArt.FirstOf(FavoritesRailArt.Candidates("features/vault.png",
                    FavoritesRailArt.ThemeSuffix(CoreMods.ActiveModId)), 480) is { } hero)
                ((ImageBrush)this.FindControl<Border>("VaultHero")!.Background!).Source = hero;
            for (int tier = 1; tier <= 2; tier++)
                if (ModArt.TryLoadBuiltIn($"Patreon tier{tier}.png", 160) is { } art)
                    this.FindControl<Image>($"TierPlate{tier}Art")!.Source = art;
        }

        // WPF RetintVaultChrome: only decor follows the mod; gold free-day and tier commerce do not.
        internal static Color VaultAccent()
        {
            var rgb = App.Mods?.GetGlowColorRgb();
            return rgb is { } c ? Color.FromRgb(c.R, c.G, c.B) : AmbientFxCanvas.Env.GlowColor;
        }

        internal static Color WithAlpha(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

        internal static Color VaultPartner()
        {
            var c = VaultAccent();
            var rgb = Services.UI.VaultColor.ShiftHue(c.R, c.G, c.B, Services.UI.VaultColor.PartnerHueShift);
            return Color.FromArgb(c.A, rgb.R, rgb.G, rgb.B);
        }

        private void RetintVaultChrome()
        {
            var accent = VaultAccent();
            var partner = VaultPartner();
            Resources["VaultAccentColor"] = accent;
            Resources["VaultPartnerColor"] = partner;
            Resources["VaultVeilAccentColor"] = WithAlpha(accent, 0xE6);
            Resources["VaultVeilPartnerColor"] = WithAlpha(partner, 0xD9);
        }

        /// <summary>WPF RefreshExclusiveTierPlates: the plate matching the account's access lights and breathes.
        /// The access gates, not the raw tier, so SubscribeStar/whitelist/grace light it as they unlock features.</summary>
        private void RefreshTierPlates()
        {
            var (p1, p2) = (this.FindControl<Border>("TierPlate1")!, this.FindControl<Border>("TierPlate2")!);
            bool lab = CoreEntitlement.HasLab, premium = CoreEntitlement.HasPremium;
            p1.Opacity = lab ? 0.55 : premium ? 1.0 : 0.3;
            p2.Opacity = lab ? 1.0 : 0.3;
            LitPlate = lab ? p2 : premium ? p1 : null;
        }

        /// <summary>The plate the motion clock breathes (0.75..1.0), or null. Test seam.</summary>
        internal Border? LitPlate { get; private set; }

        // ------------------------------------------------------------------
        // Motion (WPF Start/StopExclusivesMotion, ApplyVeilLockBreath, ApplyFreeTodayPulse, sheens)
        // ------------------------------------------------------------------

        private static readonly Color FreeTodayGold = Color.FromRgb(0xFF, 0xD2, 0x7A);
        private readonly ScaleTransform _kenBurns = new();
        private readonly HashSet<Control> _fxParts = new();
        private readonly Dictionary<Control, CardSheenAdorner?> _sheens = new();
        private BeatLoop? _motion;
        private long _motionStart;

        /// <summary>True while the one ambient clock runs and is not parked by a hide. Test seam.</summary>
        internal bool MotionRunning => _motion is { IsRunning: true, Parked: false } && IsVisible;

        /// <summary>Shelf cards currently drawing a sheen (a hidden tab's sheens are parked, not drawn). Test seam.</summary>
        internal int SheenCount => _sheens.Values.Count(s => s is { IsVisible: true });

        /// <summary>The loop and the sheens that survived the last hide (perf: a show re-uses them). Test seam.</summary>
        internal (BeatLoop? Loop, CardSheenAdorner? Sheen) MotionParts => (_motion, _sheens.Values.FirstOrDefault(s => s != null));

        /// <summary>Starts/stops ambient and aura clocks while attached and active (PLAYBOOK P01). A tab hide only parks:
        /// BeatLoop stops its clock and each sheen hides and stops ticking with its card (FxAdorner), so a tab
        /// switch no longer rebuilds the loop and re-attaches every card's sheen on the next show (perf-exclusives-p95).</summary>
        private void UpdateMotion()
        {
            bool want = _plansActive && this.IsAttachedToVisualTree() && AmbientFxCanvas.Env.AllowAmbientLoops;
            // Re-dressed either way: a glow-gate change (performance tier) alone must re-apply the glows.
            if (want == (_motion != null)) { }
            else if (want)
            {
                _motionStart = FxAdorner.Time.GetTimestamp();
                // WPF caps every ambient loop on this tab at AmbientFrameRate 30 (MainWindow.Exclusives.cs:1274); here they ride the window's
                // shared 30 fps beat, which parks while the window is minimised (P82 rule 2).
                _motion = new BeatLoop(this, _ => MotionFrame());
                _motion.Start();
            }
            else
            {
                _motion!.Stop();
                _motion = null;
                foreach (var sheen in _sheens.Values) CardSheenAdorner.Detach(sheen);
                foreach (var k in _sheens.Keys.ToList()) _sheens[k] = null;
            }
            if (_motion == null || !IsVisible)
            {
                _kenBurns.ScaleX = _kenBurns.ScaleY = 1;
                if (LitPlate != null) LitPlate.Opacity = 1;
            }
            // WPF MainWindow.Exclusives.Flair.cs:107-110: aura motion ignores the performance tier.
            bool auraOnly = _vaultLoaded && IsVisible && _plansActive && this.IsAttachedToVisualTree()
                && AmbientFxCanvas.Env.Level != MotionLevel.Off && !want;
            if (auraOnly && !_auraOnly) _auraStart = FxAdorner.Time.GetTimestamp();
            _auraOnly = auraOnly;
            if (!want && !auraOnly) foreach (var aura in _auras) aura.Rest();
            UpdateSignMotion();   // also starts or stops the shared flair loop
            foreach (var part in _fxParts) Dress(part);
        }

        /// <summary>A show of a parked room starts it afresh like WPF (StartExclusivesMotion + AttachExclusiveSheens,
        /// MainWindow.Exclusives.cs:1422-1430,1545-1548): the zoom from 1.0, every sheen re-tinted and sweeping on entry.</summary>
        private void WakeMotion()
        {
            if (!IsVisible || _motion == null) return;
            _motionStart = FxAdorner.Time.GetTimestamp();
            foreach (var s in _sheens.Values) s?.Start();
        }

        /// <summary>One frame of every loop, read from <see cref="FxAdorner.Time"/> so tests step it.</summary>
        internal void MotionFrame()
        {
            if (!MotionRunning) return;   // BeatLoop.Start steps once even when it starts parked (hidden tab)
            double t = FxAdorner.Time.GetElapsedTime(_motionStart).TotalSeconds;
            foreach (var aura in _auras) if (aura.IsVisible) aura.Frame(t);
            SignFrame(t);
            _kenBurns.ScaleX = _kenBurns.ScaleY = Breath(t, 26, 1.0, 1.07);
            if (LitPlate != null) LitPlate.Opacity = Breath(t, 3.4, 0.75, 1.0);
            double glow = Breath(t, 3.4, 0.35, 0.9), fade = Breath(t, 1.9, 0.72, 1.0), swell = Breath(t, 1.9, 1.0, 1.06);
            foreach (var part in _fxParts)
            {
                if (!part.IsEffectivelyVisible) continue;   // a padlock under a hidden veil neither glows nor ticks (WPF :964)
                if (IsPill(part))
                {
                    part.Opacity = fade;
                    if (part.RenderTransform is ScaleTransform s) s.ScaleX = s.ScaleY = swell;
                }
                else if (LockGlow(part) is { IsVisible: true } g) g.Opacity = glow;
            }
            // WPF AttachExclusiveSheens retries cards whose adorner layer was not there yet.
            foreach (var card in _sheens.Where(p => p.Value == null).Select(p => p.Key).ToList())
                _sheens[card] = CardSheenAdorner.Attach(card, 12);
        }

        /// <summary>Sine ease in/out, auto-reversed: WPF's DoubleAnimation(min, max, seconds) recipe.</summary>
        internal static double Breath(double t, double seconds, double min, double max)
        {
            double u = t % (2 * seconds) / seconds;
            if (u > 1) u = 2 - u;
            return min + (max - min) * (1 - Math.Cos(Math.PI * u)) / 2;
        }

        private static bool IsPill(Control part) => part.Name is "FreePill" or "SpotFreeToday";

        /// <summary>The resting look for the current gates. Padlocks and teaser marks glow only while the clock
        /// runs (WPF clears it when loops are off); the FREE TODAY pill keeps a static gold glow wherever glow is allowed.</summary>
        private void Dress(Control part)
        {
            var tier = AmbientFxCanvas.Env.CurrentTier;
            bool glow = AmbientFxCanvas.Env.AllowGlow(tier);
            if (IsPill(part))
            {
                part.Opacity = 1;
                if (part.RenderTransform is ScaleTransform s) s.ScaleX = s.ScaleY = 1;
                // The pill is a Border: its own BoxShadow, not an Effect that makes the swelling pill an offscreen layer (P82).
                ((Border)part).BoxShadow = glow ? Glow(FreeTodayGold, 0.7, Math.Min(16, AmbientFxCanvas.Env.MaxGlowBlurRadius(tier))) : default;
            }
            else
            {
                // WPF ApplyVeilLockBreath (MainWindow.Exclusives.cs:1241) breathes a DropShadowEffect on the glyph. Here
                // that same shadow is baked once into a bitmap behind the glyph (glyph-shaped, GlowBake) and the
                // breath moves only the bitmap's Opacity: a live Effect re-blurs every frame (P82 rule 3).
                if (LockGlow(part) is not { } g || part is not IconGlyph glyph) return;
                g.IsVisible = _motion != null && IsVisible && glow && part.IsEffectivelyVisible;
                if (!g.IsVisible) return;
                double blur = Math.Min(20, AmbientFxCanvas.Env.MaxGlowBlurRadius(tier)), pad = 2 * blur;
                var key = $"{glyph.Kind}|{glyph.Variant}|{glyph.Size}|{AmbientFxCanvas.Env.GlowColor}|{blur}";
                if (!LockGlowBakes.TryGetValue(key, out var baked))
                    LockGlowBakes[key] = baked = GlowBake.Icon(glyph, Brushes.White,
                        new DropShadowEffect { Color = AmbientFxCanvas.Env.GlowColor, BlurRadius = blur, OffsetX = 0, OffsetY = 0, Opacity = 1 }, pad);
                g.Source = baked;
                g.Margin = new Thickness(-pad);
                g.Opacity = 0.8;
            }
        }

        /// <summary>The padlock's glow layer: the lockglow Border beside it (ExclusivesTabView.axaml).</summary>
        internal static Image? LockGlow(Control part) =>
            (part.Parent as Panel)?.Children.OfType<Image>().FirstOrDefault(b => b.Classes.Contains("lockglow"));

        /// <summary>Baked padlock glows, one per glyph size / mod colour / blur (a handful per process).</summary>
        private static readonly Dictionary<string, global::Avalonia.Media.Imaging.Bitmap?> LockGlowBakes = new();

        private static BoxShadows Glow(Color c, double opacity, double blur) =>
            new(new BoxShadow { Blur = blur, Color = Color.FromArgb((byte)Math.Round(255 * opacity), c.R, c.G, c.B) });

        /// <summary>Template parts (padlock, FREE TODAY pill, teaser mark, card) join the clock while realized.</summary>
        private void FxPart_Loaded(object? sender, RoutedEventArgs e)
        {
            if (sender is not Control part) return;
            if (part.Name == "ExCard") { if (!_sheens.ContainsKey(part)) _sheens[part] = MotionRunning ? CardSheenAdorner.Attach(part, 12) : null; return; }
            if (_fxParts.Add(part)) Dress(part);
        }

        private void FxPart_Unloaded(object? sender, RoutedEventArgs e)
        {
            if (sender is not Control part) return;
            if (_sheens.Remove(part, out var sheen)) CardSheenAdorner.Detach(sheen);
            _fxParts.Remove(part);
        }

        /// <summary>"Resources/features/x.png" -> "features/x.png", the name ModArt resolves.</summary>
        internal static string? ArtName(string? resource) =>
            resource?.StartsWith("Resources/", StringComparison.Ordinal) == true ? resource["Resources/".Length..] : resource;

        private void Spotlight_Click(object? sender, RoutedEventArgs e) => Open(ExclusiveFeature.All[0]);

        // WPF MouseLeftButtonUp: left button only.
        private void Spotlight_PointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton == MouseButton.Left) Open(ExclusiveFeature.All[0]);
        }

        private void Card_PointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton == MouseButton.Left && (sender as Control)?.DataContext is ExclusiveCardRow row && IsOnThisBuild(row.Feature.Key))
                OnVaultCardClicked((Control)sender!, row.Feature, () => Open(row.Feature));
        }

        /// <summary>
        /// ponytail: "fyp" opens the feed and "justdrop" opens its GameWindow; Breakout and Down the Rabbit Hole open the
        /// Play wall's doors and Focus Gaze shows its Play-wall switch (OpenExclusiveFeature). Back Room (PR #3553), Goon and
        /// Arcademy follow their registered host (GameWindow.Games), as the Play wall door does (PlayTabView.SetGameDoor).
        /// Cards without a host stay visible but inert (no hand, honest tooltip) and never reach ShowTab or a bark.
        /// </summary>
        internal static bool IsOnThisBuild(string key) => key switch
        {
            "backroom" or "goon" or "arcademy" => Games.GameWindow.Games.ContainsKey(key),
            _ => true,
        };

        /// <summary>WPF Views/Tabs/ExclusivesTabView.xaml.cs:175: Account &amp; Plans links to the full page.</summary>
        private void SeePremium_Click(object? sender, RoutedEventArgs e)
            => (TopLevel.GetTopLevel(this) as Windows.MainShellWindow)?.ShowTab("premium");

        /// <summary>WPF OpenExclusiveFeature: the card never blocks, the destination's own gate does.</summary>
        private void Open(ExclusiveFeature feature)
        {
            if (IsOnThisBuild(feature.Key))
                (TopLevel.GetTopLevel(this) as Windows.MainShellWindow)?.OpenExclusiveFeature(feature.Key);
        }

        // WPF MainWindow.Exclusives.cs:912-943 and Services/MotionFx.cs:75-85:
        // lift even unavailable cards; destinations own the gates.
        private void Card_PointerEntered(object? sender, PointerEventArgs e) => CardHover(sender, true);
        private void Card_PointerExited(object? sender, PointerEventArgs e) => CardHover(sender, false);

        private static void CardHover(object? sender, bool on)
        {
            if (sender is not Border card) return;
            var scale = card.RenderTransform as ScaleTransform ?? (card.RenderTransform as TransformGroup)?.Children.OfType<ScaleTransform>().FirstOrDefault();
            if (scale == null)
            {
                card.RenderTransformOrigin = RelativePoint.Center; // WPF Services/MotionFx.cs:300
                card.RenderTransform = scale = new ScaleTransform();
            }
            scale.Transitions = AmbientFxCanvas.Env.AllowTransitions ? new Transitions
            {
                new DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = TimeSpan.FromMilliseconds(150), Easing = new QuadraticEaseOut() },
                new DoubleTransition { Property = ScaleTransform.ScaleYProperty, Duration = TimeSpan.FromMilliseconds(150), Easing = new QuadraticEaseOut() },
            } : null;
            scale.ScaleX = scale.ScaleY = on ? 1.02 : 1;
            var glow = card.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "HoverGlow");
            if (glow != null)
            {
                var tier = AmbientFxCanvas.Env.CurrentTier;
                glow.IsVisible = on && AmbientFxCanvas.Env.AllowGlow(tier);
                // Read the current mod colour on every hover, just as WPF refreshes its cached bloom.
                glow.BoxShadow = glow.IsVisible
                    ? Glow(AmbientFxCanvas.Env.GlowColor, 0.55, Math.Min(24, AmbientFxCanvas.Env.MaxGlowBlurRadius(tier)))
                    : default;
            }
            if (on) HoverPop.Enter(CardArt(card)); else HoverPop.Leave(CardArt(card));
        }

        private static Control? CardArt(object? card) =>
            (card as Control)?.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "CardArt");
    }

    /// <summary>
    /// One shelf card: an <see cref="ExclusiveFeature"/> plus the state
    /// MainWindow.Exclusives.cs paints onto it (ApplyExclusiveCardState / VaultLivery.Apply).
    /// </summary>
    public sealed class ExclusiveCardRow : INotifyPropertyChanged
    {
        public ExclusiveCardRow(ExclusiveFeature feature) : this(feature, feature.GateState()) { }

        private ExclusiveCardRow(ExclusiveFeature feature, ExclusiveGateState state)
            : this(feature, state, feature.IsFreeToday(state)) { }

        internal ExclusiveCardRow(ExclusiveFeature feature, ExclusiveGateState state, bool freeToday)
        {
            Feature = feature;
            State = state;
            FreeToday = freeToday;
            // WPF ExclusiveArtPath: Takeover forks its art under BambiSleep. FirstOf caches per active mod:
            // every RefreshVault (startup, each tier or daily-free change) rebuilt every row and re-decoded
            // every card, ~1 s of UI thread per repaint under CPU rendering (fix2/startup trace).
            Art = ModArt.FirstOf(new[] { feature.Key == "bambitakeover" && CoreMods.ActiveModId == BuiltInMods.BambiSleepId
                ? "features/bambi takeover.png"
                : ExclusivesTabView.ArtName(feature.ArtResource) }, 700);
        }

        public ExclusiveFeature Feature { get; }
        public ExclusiveGateState State { get; private set; }
        public bool FreeToday { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged;

        internal void UpdateGate(ExclusiveGateState state, bool freeToday)
        {
            if (State == state && FreeToday == freeToday) return;
            (State, FreeToday) = (state, freeToday);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
        public Bitmap? Art { get; }
        public bool IsAvailable => ExclusivesTabView.IsOnThisBuild(Feature.Key);
        public Cursor Cursor => new(IsAvailable ? StandardCursorType.Hand : StandardCursorType.Arrow);
        public string? UnavailableTip => IsAvailable ? null : Loc.Get("exclusives_not_on_this_build");
        public int Tier => Feature.Tier;

        /// <summary>"emoji + title"; WPF ExclusiveTitle takes Takeover's name from the mod.</summary>
        public string Title => $"{Feature.Emoji} " + (Feature.Key == "bambitakeover"
            ? App.Mods?.GetTakeoverLabel() ?? Loc.Get(Feature.TitleLocKey)
            : Loc.Get(Feature.TitleLocKey));
        public string Tagline => Loc.Get(Feature.TaglineLocKey);

        public bool HasBadge => Feature.BadgeLocKey != null;
        public string BadgeText => Feature.BadgeLocKey == null ? "" : Loc.Get(Feature.BadgeLocKey);

        /// <summary>The daily free unlock outranks the padlock.</summary>
        public bool IsLocked => State == ExclusiveGateState.Locked && !FreeToday;

        /// <summary>WPF dims the art to 0.75 under the veil.</summary>
        public double ArtOpacity => IsLocked ? 0.75 : 1.0;

        public bool HasChip => !IsLocked && !FreeToday;

        /// <summary>VaultLivery.Apply: a tiered card says its free day with the badge re-stamp;
        /// only an untiered one wears the gold pill.</summary>
        public bool HasFreePill => FreeToday && Tier <= 0;
        public bool BadgeFreeToday => FreeToday && Tier > 0;

        public Thickness ChipMargin => Tier > 0 ? new Thickness(0, 84, 8, 0) : new Thickness(0, 8, 8, 0);

        public string ChipText => Loc.Get(State == ExclusiveGateState.PassReady
            ? "exclusives_chip_pass_ready"
            : "exclusives_chip_unlocked");

        public IBrush ChipForeground => State == ExclusiveGateState.PassReady ? Brush("#FFD27A") : Brush("#7FE7E0");
        public IBrush ChipBackground => State == ExclusiveGateState.PassReady ? Brush("#33FFD27A") : Brush("#2E7FE7E0");
        public IBrush ChipBorderBrush => State == ExclusiveGateState.PassReady ? Brush("#73FFD27A") : Brush("#667FE7E0");

        /// <summary>
        /// Resting rim (VaultLivery.Apply). Untiered free-today is EdgeFree at 2px.
        /// A tiered card wears its livery at 3px (the template's TierFxBorder laps it).
        /// </summary>
        public IBrush EdgeBrush => Tier > 0 ? Livery(Tier) : FreeToday ? EdgeFree : new SolidColorBrush(ExclusivesTabView.WithAlpha(ExclusivesTabView.VaultPartner(), 0x4D));
        public Thickness EdgeThickness => new(Tier > 0 ? 3 : FreeToday ? 2 : 1);

        // WPF MainWindow.Exclusives.Flair.cs:160-182: owned or daily-free doors wear the group aura.
        public bool IsMine => !IsLocked;
        public Color GroupHue => ExclusiveGroupRow.HueOf(Services.UI.PremiumShelfOrder.GroupOf(Feature.Key, Feature.Tier));
        public int AuraSeed => (ExclusiveFeature.All.ToList().IndexOf(Feature) + 1) * 7 + Feature.Key.Length;
        public Thickness AuraMargin => new(-EdgeThickness.Left);

        /// <summary>VaultLivery.EdgeFree: gold means "open for one day only".</summary>
        internal static IBrush EdgeFree => Brush("#E6FFD27A");

        /// <summary>WPF TierLivery.BorderBrush: gold for Tier 1, diamond for Tier 2, from the shared theme.</summary>
        internal static IBrush Livery(int tier) =>
            Application.Current?.TryGetResource(tier >= 2 ? "Tier2DiamondBorderBrush" : "Tier1GoldBorderBrush", null, out var r) == true
                && r is IBrush b ? b : Brush(tier >= 2 ? "#8FD4EF" : "#F0C24B");

        private static IBrush Brush(string hex) => new SolidColorBrush(Color.Parse(hex));
    }

    /// <summary>
    /// WPF VaultGroupHead (MainWindow.Exclusives.cs, polish 12): a shelf group's header row - the tier
    /// sign (none for Free), the plan's name and one line in its colour, and "n of m yours". Commerce
    /// colours: they never follow the mod accent.
    /// </summary>
    public sealed class ExclusiveGroupRow(Services.UI.PremiumGroup group, int open, int total) : INotifyPropertyChanged
    {
        private static readonly Color BasicGold = Color.FromRgb(0xFF, 0xC8, 0x5A);
        private static readonly Color PrimeCyan = Color.FromRgb(0x6F, 0xE8, 0xFF);
        private static readonly Color FreeLilac = Color.FromRgb(0xB7, 0x9C, 0xFF);

        public Services.UI.PremiumGroup Group { get; } = group;
        private string Key => Group switch
        {
            Services.UI.PremiumGroup.Basic => "basic",
            Services.UI.PremiumGroup.Prime => "prime",
            _ => "free",
        };
        private Color Hue => HueOf(Group);
        internal static Color HueOf(Services.UI.PremiumGroup group) => group switch
        {
            Services.UI.PremiumGroup.Basic => BasicGold,
            Services.UI.PremiumGroup.Prime => PrimeCyan,
            _ => FreeLilac,
        };

        public string Title => Loc.Get($"premium_group_{Key}");
        public string Sub => Loc.Get($"premium_group_{Key}_sub");
        public string Count { get; private set; } = Loc.GetF("premium_group_count", open, total);
        public event PropertyChangedEventHandler? PropertyChanged;

        internal void UpdateCount(int open, int total)
        {
            var count = Loc.GetF("premium_group_count", open, total);
            if (Count == count) return;
            Count = count;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));
        }
        /// <summary>Loaded once per row (ModArt keeps no cache); WPF builds its headers once.</summary>
        public Bitmap? Sign { get; } = group == Services.UI.PremiumGroup.Free ? null : ModArt.TryLoad($"features/tier_badge_t{(group == Services.UI.PremiumGroup.Basic ? 1 : 2)}.png", 240);
        public bool HasSign => Sign != null;
        public IBrush HueBrush => new SolidColorBrush(Hue);
        public IBrush PillBackground => new SolidColorBrush(Color.FromArgb(0x1F, Hue.R, Hue.G, Hue.B));
        public IBrush PillBorder => new SolidColorBrush(Color.FromArgb(0x66, Hue.R, Hue.G, Hue.B));

        /// <summary>A hairline in the plan's colour under the row, fading out to the right.</summary>
        public IBrush Rule => new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.FromArgb(0xAA, Hue.R, Hue.G, Hue.B), 0), new GradientStop(Color.FromArgb(0, Hue.R, Hue.G, Hue.B), 1) },
        };

        public Thickness Margin => new(0, Group == Services.UI.PremiumGroup.Basic ? 0 : 14, 0, 16);
    }
}
