using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.LogicalTree;
using System.Linq;
using Avalonia.Threading;

namespace ConditioningControlPanel.Avalonia.Views.Controls.Companion
{
    /// <summary>
    /// "Her Room" — the composed Companion tab. See the XAML header for the zone map.
    ///
    /// <para>PORTED from ConditioningControlPanel/Views/Controls/Companion/CompanionRoomView.xaml.cs.
    /// All three page-level behaviours the WPF view owns now cross: the navigator, the shelf
    /// collapse and the clock parking, plus the claim/teardown (<see cref="Claim"/>). ICompanionRoomVm
    /// and its eight zone interfaces stay in the WPF head: this view composes the zones itself, so
    /// there is no ViewModel property and no compat-seam passthroughs (nothing on this head writes
    /// to the room by name); every zone seeds itself from CoreSettings.</para>
    /// </summary>
    public partial class CompanionRoomView : UserControl, ICompanionRoomNavigator
    {
        private bool _isShelfStacked;
        private bool _shelfApplied;
        private Services.ProviderSubscription? _patreon, _substar;

        public CompanionRoomView()
        {
            InitializeComponent();
            // A one-time Bounds read at Loaded — a value, not a binding. SizeChanged owns it from here.
            Loaded += (_, _) => ApplyShelfLayout(Bounds.Width);
            SizeChanged += (_, e) => { if (e.WidthChanged) ApplyShelfLayout(e.NewSize.Width); };
            // WPF CompanionRuntimeContext: the hero reaches the shell and this navigator through us.
            if (HeroZone.ViewModel is { } hero) hero.Host = this;
            // Z2/Z3 over the brain (WPF CompanionRoomVm builds ChatThresholdRuntimeVm / MemoryDiaryRuntimeVm).
            ChatZone.ViewModel = ChatThresholdViewModel.CreateLive();
            MemoryZone.ViewModel = MemoryDiaryViewModel.CreateLive();
            // WPF SetAiProviderMode -> CompanionRoom.SyncBrain (MainWindow.CompanionRoom.cs:300). Posted:
            // the drawer raises Provider before it writes the settings these zones read.
            if (EngineZone.DataContext is EngineRoomVm engine)
                engine.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(EngineRoomVm.Provider)) Dispatcher.UIThread.Post(SyncBrain, DispatcherPriority.Normal);
                };
        }

        /// <summary>WPF CompanionRoomRuntimeVm.SyncBrain: provider, entitlement and budget changed.</summary>
        internal void SyncBrain()
        {
            HeroZone.ViewModel?.Sync();
            ChatZone.ViewModel?.Sync();
            AttentionZone.ViewModel?.Sync();
            (EngineZone.DataContext as EngineRoomVm)?.Sync();
        }

        /// <summary>WPF CompanionRoomRuntimeVm.Sync (the hero is the shell's SyncHero, which reaches
        /// every seated hero card): chat, memory, personality, awareness, attention and the engine room
        /// re-read settings and services.</summary>
        internal void SyncZones()
        {
            ChatZone.ViewModel?.Sync();
            MemoryZone.ViewModel?.Sync();
            PersonalityZone.ViewModel?.Sync();
            AwarenessZone.ViewModel?.Sync();
            AttentionZone.ViewModel?.Sync();
            (EngineZone.DataContext as EngineRoomVm)?.Sync();
        }

        /// <summary>The preview harness's page state: WPF MockCompanionRoomVm's zone bag plus its
        /// navigator fan-out (hero pills, chat jump link, awareness fine-tuning).</summary>
        internal void SetPreviewZones(CompanionRoomPreviewWindow.PreviewPage page)
        {
            var (chat, memory, attention) = (page.Chat, page.Memory, page.Attention);
            var hero = CompanionHeroCardViewModel.CreatePreview(page.Hero);
            hero.Host = this;
            HeroZone.ViewModel = hero;
            PersonalityZone.ViewModel = MakeHerYoursViewModel.CreatePreview(PersonalityZone, page.PersonalityLive);
            AwarenessZone.ViewModel = AwarenessPrivacyViewModel.CreatePreview(
                () => RevealWorkshop(CompanionRoomAnchors.WorkshopAwarenessCell), page.Awareness);
            EngineZone.DataContext = EngineRoomVm.CreatePreview(EngineZone, page.Engine);
            AttentionZone.ViewModel = attention;
            // The replacement detaches the old live chat VM from its session before seating
            // the mock. Wire the navigator now: Loaded does not repeat on a state-strip click.
            chat.OpenEngineRoom = RevealEngineRoom;
            ChatZone.ViewModel = chat;
            MemoryZone.ViewModel = memory; // DataContextChanged -> ForgetConfirm.Bind disarms the two-step
            ChatZone.ScrollThreadToEnd();
            ChatZone.PlayDormantShimmer();
            WorkshopZone.ViewModel = new WorkshopPreviewVm();
            PermissionsZone.UsePreview();
        }

        // =====================================================================================
        //  effective-visibility watch
        // =====================================================================================

        private readonly List<IDisposable> _visibilityWatch = new();

        /// <summary>
        /// WPF hung the clock parking off <c>OnIsVisibleChanged</c>, which reports EFFECTIVE
        /// visibility. Avalonia's <c>IsVisible</c> is this control's LOCAL flag and stays true
        /// under a hidden ancestor, and the shell switches tabs by flipping
        /// <c>CompanionTab.IsVisible</c> two levels up (MainShellWindow.axaml) - so watching our
        /// own property would never fire on a tab switch, which is the only case that matters.
        /// <c>IsEffectivelyVisibleChanged</c> is the exact twin and Avalonia 12 keeps it INTERNAL
        /// (see the same note in Controls/VatGlassCanvas.cs and Controls/TakeoverOrb.cs), so this
        /// watches the chain by hand: our own flag plus every visual ancestor's, re-reading
        /// <see cref="Visual.IsEffectivelyVisible"/> on any of them. Rebuilt on attach because the
        /// chain does not exist before it and can differ after a re-parent.
        /// <para>Under v2 the tab collapses the room (CompanionTabView), so these clocks stay parked
        /// as in WPF; the tab, not the room, raises the shell's visibility edge.</para>
        /// </summary>
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            Claim(true);
            _patreon = Platform.AccountSeed.Patreon; _substar = Platform.AccountSeed.SubscribeStar;
            if (_patreon != null) _patreon.TierChanged += OnTierChanged;
            if (_substar != null) _substar.TierChanged += OnTierChanged;
            Platform.AccountSeed.GraceClosed += PostEntitlement;
            SyncBrain();

            foreach (var v in this.GetSelfAndVisualAncestors())
                _visibilityWatch.Add(v.GetObservable(IsVisibleProperty).Subscribe(new VisibilityObserver(this)));
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (_patreon != null) _patreon.TierChanged -= OnTierChanged;
            if (_substar != null) _substar.TierChanged -= OnTierChanged;
            Platform.AccountSeed.GraceClosed -= PostEntitlement;
            _patreon = _substar = null;
            foreach (var d in _visibilityWatch) d.Dispose();
            _visibilityWatch.Clear();
            // WPF OnUnloaded: Claim(null) + ParkClocks.
            Claim(false);
            ParkClocks();
            base.OnDetachedFromVisualTree(e);
        }

        private void OnTierChanged(object? sender, Models.PatreonTier tier) => PostEntitlement();
        private void PostEntitlement() => Dispatcher.UIThread.Post(() => { if (VisualRoot != null) SyncBrain(); });

        /// <summary>
        /// WPF CompanionRoomView.Claim / CompanionRoomRuntimeVm.Navigator: a torn-down page is never
        /// reachable from a live zone (a deep link from a stale navigator would scroll a dead tree),
        /// and letting go is Z2's teardown signal - the chat stops listening to the brain's turn log
        /// (ChatVm.Detach). Nothing re-attaches the chat here: the next Sync does, as in WPF.
        /// </summary>
        private void Claim(bool claim)
        {
            if (HeroZone.ViewModel is { } hero)
            {
                if (claim) hero.Host = this;
                else if (ReferenceEquals(hero.Host, this)) hero.Host = null;
            }
            if (!claim) ChatZone.ViewModel?.Detach();
        }

        /// <summary>One subscription per link in the chain, all answering the same question.</summary>
        private sealed class VisibilityObserver : IObserver<bool>
        {
            private readonly CompanionRoomView _owner;
            public VisibilityObserver(CompanionRoomView owner) => _owner = owner;
            public void OnCompleted() { }
            public void OnError(Exception error) { }
            public void OnNext(bool value)
            {
                bool shown = _owner.IsEffectivelyVisible;
                if (shown) _owner.ResumeClocks();
                else _owner.ParkClocks();
            }
        }

        /// <summary>WPF MainWindow.Patreon.cs:1344 RestoreCompanionSectionStates: the two drawers'
        /// remembered open/closed state (keys "EngineRoom" / "Workshop"; both default closed).</summary>
        internal void RestoreDrawerStates(IDictionary<string, bool> map)
        {
            if (map.TryGetValue(EngineDrawerKey, out var engineOpen) && EngineZone.DataContext is EngineRoomVm e) e.IsExpanded = engineOpen;
            if (map.TryGetValue(WorkshopDrawerKey, out var shopOpen) && WorkshopZone.DataContext is Runtime.WorkshopRuntimeVm w) w.IsExpanded = shopOpen;
        }

        /// <summary>WPF MainWindow.Patreon.cs:1364 PersistCompanionDrawerStates (the map half; the
        /// caller saves).</summary>
        internal void PersistDrawerStates(IDictionary<string, bool> map)
        {
            if (EngineZone.DataContext is EngineRoomVm e) map[EngineDrawerKey] = e.IsExpanded;
            if (WorkshopZone.DataContext is Runtime.WorkshopRuntimeVm w) map[WorkshopDrawerKey] = w.IsExpanded;
        }

        /// <summary>WPF MainWindow.CompanionEngineDrawerKey / CompanionWorkshopDrawerKey.</summary>
        internal const string EngineDrawerKey = "EngineRoom", WorkshopDrawerKey = "Workshop";

        /// <summary>WPF OnCompanionFxModChanged's UpdateCompanionCardsUI half: the roster's names,
        /// accent ring, supported set and assigned-prompt
        /// labels/tooltips follow a mod switch made while the tab is open.</summary>
        internal Runtime.WorkshopShelfParts? WorkshopParts => (WorkshopZone.DataContext as Runtime.WorkshopRuntimeVm)?.Parts;

        internal void RefreshRoster() => WorkshopParts?.Roster.Refresh();

        /// <summary>WPF UpdateCompanionCardsUI also refreshes the visible room after switching.</summary>
        internal void RefreshCompanionIdentity()
        {
            HeroZone.ApplyAvatarArt();
            HeroZone.RefreshAmbientState();
            RefreshRoster();
        }

        /// <summary>WPF UpdateCommunityPromptsUI on tab show (MainWindow.CompanionTab.cs:147) and after a
        /// deactivate (MainWindow.Patreon.cs:2249): the rows' active dot follows the setting. Skipped while
        /// the cell is detached - it rebuilds on attach, and a detached read would leak a service.</summary>
        internal void RefreshCommunity()
        {
            if ((WorkshopZone.DataContext as Runtime.WorkshopRuntimeVm)?.Parts.Community is { } cell
                && global::Avalonia.VisualTree.VisualExtensions.IsAttachedToVisualTree(cell))
                cell.RefreshInstalledPrompts();
        }

        /// <summary>
        /// True while the shelf is one column. Exposed for the tests and the preview harness — the
        /// collapse is the only piece of layout on this page that a screenshot cannot prove.
        /// </summary>
        internal bool IsShelfStacked => _isShelfStacked;

        // =====================================================================================
        //  clock parking
        // =====================================================================================

        /// <summary>
        /// The tab is switched by visibility in this app, not by unloading, so the zones' own
        /// Unloaded handlers never fire when the user moves to another tab. Without this the
        /// portrait keeps breathing and the wire cursor keeps blinking behind whatever the user is
        /// actually looking at.
        /// </summary>
        private void ResumeClocks()
        {
            try
            {
                // WPF CompanionTabView.IsVisibleChanged -> CompanionRoom.Sync(): the hero re-reads
                // what changed while the tab was hidden (level, mute, awareness, AI pill, mod art).
                HeroZone.ApplyAvatarArt();
                HeroZone.RefreshAmbientState();
                // The zone re-reads its own state rather than being told what to do: it may well
                // have changed while the tab was hidden, and a resume that restored the state at
                // park time would be a lie.
                ChatZone.ViewModel?.Sync();
                ChatZone.SyncThinking();
                MemoryZone.ViewModel?.Sync();
                (EngineZone.DataContext as EngineRoomVm)?.Sync();   // WPF CompanionRoomRuntimeVm.Sync -> EngineVm.Sync
                PersonalityZone.ViewModel.Sync();   // WPF CompanionRoomRuntimeVm.Sync -> PersonalityVm.Sync
                AttentionZone.ViewModel?.Sync();
                // The constellation's one-shot dormant sweep waits for the first time the tab is seen.
                HeroZone.GetLogicalDescendants().OfType<RelationshipConstellation>().FirstOrDefault()?.PlayIntro();
                // WPF UpdateCompanionCardsUI runs on the same show: the roster's levels and ring.
                (WorkshopZone.DataContext as Runtime.WorkshopRuntimeVm)?.Parts.Roster.Refresh();
                RefreshCommunity();
            }
            catch (InvalidOperationException)
            {
                // Decorative animation may never be the reason a tab fails to show.
            }
        }

        private void ParkClocks()
        {
            try
            {
                HeroZone.StopAmbientLoop();
                ChatZone.StopThinking();
                // The privacy card parks itself off its own visibility (AwarenessPrivacyView): under v2 it
                // lives on the Awareness tab, where the room's edges are not its edges.
            }
            catch (InvalidOperationException) { /* already torn down */ }
        }

        // =====================================================================================
        //  the shelf's one-column collapse
        // =====================================================================================

        /// <summary>
        /// Moves the right-hand column below the left one under
        /// <see cref="CompanionShelfLayout.StackBelow"/> and back up above
        /// <see cref="CompanionShelfLayout.UnstackAbove"/>. Only writes on a real threshold
        /// crossing, and the hysteresis gap means the width the new layout produces can never push
        /// it straight back over the line it just crossed.
        /// </summary>
        internal void ApplyShelfLayout(double width)
        {
            bool stack = CompanionShelfLayout.ShouldStack(_isShelfStacked, width);
            if (_shelfApplied && stack == _isShelfStacked) return;

            _isShelfStacked = stack;
            _shelfApplied = true;

            var gutter = Shelf.ColumnDefinitions[1];
            var right = Shelf.ColumnDefinitions[2];
            if (stack)
            {
                gutter.Width = new GridLength(0);
                right.Width = new GridLength(0);
                Grid.SetColumnSpan(ShelfLeft, 3);
                Grid.SetRow(ShelfRight, 1);
                Grid.SetColumn(ShelfRight, 0);
                Grid.SetColumnSpan(ShelfRight, 3);
            }
            else
            {
                gutter.Width = new GridLength(CompanionShelfLayout.GutterWidth);
                right.Width = new GridLength(2, GridUnitType.Star);
                Grid.SetColumnSpan(ShelfLeft, 1);
                Grid.SetRow(ShelfRight, 0);
                Grid.SetColumn(ShelfRight, 2);
                Grid.SetColumnSpan(ShelfRight, 1);
            }
        }

        // =====================================================================================
        //  ICompanionRoomNavigator — the cross-zone links
        // =====================================================================================

        /// <inheritdoc/>
        public void RevealEngineRoom() => EngineZone.ExpandAndReveal();

        /// <inheritdoc/>
        public void RevealWorkshop(string? cellTitle = null)
        {
            // WPF CompanionRoomView.xaml.cs:274: under v2 the Awareness cell is on the Awareness tab.
            if (global::ConditioningControlPanel.Services.Companion.CompanionExperience.IsV2Enabled &&
                cellTitle == CompanionRoomAnchors.WorkshopAwarenessCell && TopLevel.GetTopLevel(this) is Windows.MainShellWindow shell)
            {
                shell.ShowTab("awareness");
                shell.Named<Tabs.AwarenessTabView>("AwarenessTab")?.RevealCompanionTuning(this);
                return;
            }
            WorkshopZone.ExpandAndReveal(cellTitle);
        }

        /// <inheritdoc/>
        /// <remarks>Scroll first, focus second, both deferred one turn at Normal priority — Loaded
        /// priority is starved in this app, and the card may not have been arranged yet.</remarks>
        public void FocusAwareness()
        {
            if (global::ConditioningControlPanel.Services.Companion.CompanionExperience.IsV2Enabled &&
                TopLevel.GetTopLevel(this) is Windows.MainShellWindow shell) shell.ShowTab("awareness");
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    AwarenessZone.BringIntoView();
                    AwarenessZone.Focus();
                }
                catch (InvalidOperationException)
                {
                    // Torn down mid-scroll. A deep link that arrives late is not worth a crash.
                }
            }, DispatcherPriority.Normal);
        }
    }

    /// <summary>
    /// What a zone may ask the page to do. Implemented by <see cref="CompanionRoomView"/>. Port of
    /// the head's ICompanionRoomVm.cs (the navigator half; the viewmodel half stays until its eight
    /// zone interfaces exist here).
    /// </summary>
    public interface ICompanionRoomNavigator
    {
        /// <summary>Expands the Engine Room drawer and scrolls it into view.</summary>
        void RevealEngineRoom();

        /// <summary>Scrolls "What she can see" into view and gives it the keyboard focus.</summary>
        void FocusAwareness();

        /// <summary>Expands the Workshop and, when <paramref name="cellTitle"/> names one of its
        /// pigeonholes, brings that cell into view.</summary>
        void RevealWorkshop(string? cellTitle = null);
    }

    /// <summary>
    /// When the shelf is one column instead of two ("two-column shelf collapses to one below
    /// ~1100px"). Its own type because it is the page's only real decision and must be
    /// unit-testable: a collapse that oscillates is a hang. Verbatim from the WPF head.
    /// </summary>
    public static class CompanionShelfLayout
    {
        /// <summary>Below this width the right column moves under the left one.</summary>
        public const double StackBelow = 1100;

        /// <summary>And it only comes back up above this one. The 60px gap is the hysteresis.</summary>
        public const double UnstackAbove = 1160;

        /// <summary>The gutter column's width while the shelf is two columns.</summary>
        public const double GutterWidth = 16;

        /// <summary>
        /// The next stacked-ness given the current one and a width. A non-positive or non-finite
        /// width changes nothing — the caller keeps whatever it had rather than snapping to a
        /// column count on a number that means "unknown".
        /// </summary>
        public static bool ShouldStack(bool isStacked, double width)
        {
            if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0) return isStacked;
            return isStacked ? width < UnstackAbove : width < StackBelow;
        }
    }
}
