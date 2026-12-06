// PORTED from ConditioningControlPanel/MainWindow/MainWindow.DashboardBillboard.cs (the Tonight Board
// on Home). This file only hosts the deck: it makes the deck and the card host once, keeps the snoozes
// in AppSettings and runs a card's button. The rules are Core DashboardBillboard/BillboardDeck, the
// drawing is Controls/Billboard/BillboardCardHost. Providers so far: the house cards and the Prime
// tips, Core's Waiting/Resume/Event adapters over this head's services, and the premium showcase.
// Live waits on a Lobby service (none on this head); Board uses the marquee feed.

using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls.Billboard;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Billboard;
using ConditioningControlPanel.Services.Billboard.Providers;
using ConditioningControlPanel.Services.Billboard.Showcase;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        private BillboardCardHost? _billboardHost;

        /// <summary>The card host once Home has shown the board (test seam).</summary>
        internal BillboardCardHost? BillboardHost => _billboardHost;

        private Tabs.SettingsTabView? Dash => Named<Tabs.SettingsTabView>("SettingsTab");

        /// <summary>WPF ApplyBillboard: the fold's hook - the board exists only while the browser is shut.</summary>
        private void ApplyBillboard(bool show)
        {
            var host = Dash?.FindControl<Border>("DashBillboard");
            if (host == null) return;
            host.IsVisible = show;
            if (show) EnsureBillboard();
            _billboardHost?.RefreshMotion();
        }

        /// <summary>WPF EnsureBillboard: the deck over the saved snoozes, the host in its slot, the
        /// first card still.</summary>
        private void EnsureBillboard()
        {
            if (_billboardHost != null) return;
            var slot = Dash?.FindControl<Grid>("BillboardHostSlot");
            if (slot == null) return;

            // A static seam: hold the shell weakly so a closed shell is never rooted by it.
            var weak = new WeakReference<MainShellWindow>(this);
            HouseProvider.OpenBackRoom = () => { if (weak.TryGetTarget(out var shell)) shell.OpenBillboardBackRoom(); };
            var settings = CoreSettings.Current;
            var snoozes = settings.BillboardSnoozedUntil ??= new Dictionary<string, DateTime>(StringComparer.Ordinal);
            if (DashboardBillboard.PruneSnoozes(snoozes, DateTime.UtcNow)) SaveBillboardSnoozes();

            var providers = BillboardProviders(weak);
            _billboardProviders = providers;
            // A method, not a lambda: a lambda here would capture cardHost/this into the display class
            // the static OpenBackRoom already holds (via `weak`), rooting the closed shell.
            Closed += ReleaseBillboard;
            HookBillboardLobbyLease();
            var deck = new BillboardDeck(() => providers, BillboardContextNow, snoozes, SaveBillboardSnoozes);
            var cardHost = new BillboardCardHost(deck);
            cardHost.ActionRequested += RunBillboardAction;
            slot.Children.Clear();
            slot.Children.Add(cardHost);
            _billboardHost = cardHost;
            cardHost.Begin();
        }

        private IBillboardProvider[] _billboardProviders = Array.Empty<IBillboardProvider>();
        private IDisposable? _billboardLobbyLease;
        private bool _billboardLobbyHooked;

        /// <summary>WPF MainWindow.Lobby.cs:31-72: slow badge lease on App.Lobby while visible and not minimized.</summary>
        private void HookBillboardLobbyLease()
        {
            if (!_billboardLobbyHooked) { _billboardLobbyHooked = true; Opened += OnBillboardWindowOpened; PropertyChanged += OnBillboardWindowPropertyChanged; }
            SyncBillboardLobbyLease();
        }

        private void OnBillboardWindowOpened(object? sender, EventArgs e) => SyncBillboardLobbyLease();

        private void OnBillboardWindowPropertyChanged(object? sender, global::Avalonia.AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == IsVisibleProperty || e.Property == WindowStateProperty) SyncBillboardLobbyLease();
        }

        private void SyncBillboardLobbyLease()
        {
            if (App.Lobby is { } lobby && IsEffectivelyVisible && WindowState != WindowState.Minimized) _billboardLobbyLease ??= lobby.WatchBadge();
            else { _billboardLobbyLease?.Dispose(); _billboardLobbyLease = null; }
        }

        /// <summary>A set per shell (WPF has one per process): a closed shell unhooks its providers from
        /// the long-lived services (P41/P68) and its art frees its player.</summary>
        private void ReleaseBillboard(object? sender, EventArgs e)
        {
            foreach (var p in _billboardProviders) (p as BillboardProviderBase)?.Detach();
            _billboardLobbyLease?.Dispose(); _billboardLobbyLease = null;
            if (_billboardLobbyHooked) { _billboardLobbyHooked = false; Opened -= OnBillboardWindowOpened; PropertyChanged -= OnBillboardWindowPropertyChanged; }
            _billboardHost?.ReleaseArt();
        }

        /// <summary>WPF BillboardWiring.Start + BillboardProviders.CreateAll, in deck order, over this
        /// head's services: a service that is not up (null) leaves its provider silent. A provider's
        /// Changed may come from any thread; the deck is marked dirty on the UI thread (WPF
        /// MainWindow.DashboardBillboard ProvidersChanged). Everything holds the shell weakly.</summary>
        internal static IBillboardProvider[] BillboardProviders(WeakReference<MainShellWindow> weak)
        {
            MainShellWindow? Shell() => weak.TryGetTarget(out var s) ? s : null;
            var head = new BillboardHead
            {
                Quests = () => App.Quests,
                Programs = () => App.Programs,
                SessionLog = () => App.Sessions?.SessionLog,
                Chaster = () => Platform.ChasterHead.Service,
                SessionRunning = () => App.Sessions?.IsRunning == true,
                StartSession = id => Shell()?.StartSessionFromBillboard(id) == true,
                PlayDeeper = path => Shell()?.PlayDeeperLibraryEntry(path),
                ShowTab = tab => Shell()?.ShowTab(tab),
                OpenInvites = () => Shell()?.OpenInvitesCard(),
            };
            _ = ShowcaseArt.Value;
            var providers = new IBillboardProvider[]
            {
                new HouseProvider(), new ConditioningControlPanel.Avalonia.BillboardServices.BoardProvider(), MakeShowcase(), new LiveCardsProvider(weak), new WaitingProvider(head), new ResumeProvider(head), new EventProvider(head), new TipCardsProvider(),
            };
            foreach (var p in providers)
                p.Changed += (_, _) => Dispatcher.UIThread.Post(() => Shell()?._billboardHost?.MarkDirty());
            return providers;
        }

        /// <summary>WPF ShowcaseArtRegistration.Register, once per process.</summary>
        private static readonly Lazy<bool> ShowcaseArt = new(() =>
        {
            // WPF BuiltInArt.Register: posters (house scenes), tables, wheel, spiral, calendar, tips,
            // invite and quests.
            BuiltInArt.Register();
            // WPF BoardArtRegistration.Register (BillboardWiring): the Tonight Board's tiles.
            BillboardArt.Register(BoardTileView.ArtKey, data => new BoardTileView(data));
            BillboardArt.Register(ShowcaseRules.ArtKey, data => new ClipArtView(data as ShowcaseClipArt));
            return true;
        });

        /// <summary>WPF new ShowcaseProvider(): the manifest and clips cached under user data (seam).
        /// It holds no service subscription, so a closed shell has nothing to detach from it.</summary>
        internal static Func<IBillboardProvider> MakeShowcase = () => new ShowcaseProvider();

        // WPF MainWindow/MainWindow.CompanionAsks.cs:22-37 reads plain data and returns empty on failure.
        // This head's rack lookup uses a UI name scope, including after a contended brain await.
        internal IReadOnlyList<ConditioningControlPanel.Services.Companion.Asks.AskOption> CompanionSessionOptions()
        {
            try
            {
                if (!Dispatcher.UIThread.CheckAccess())
                    return Dispatcher.UIThread.Invoke(CompanionSessionOptions);
                return Named<Tabs.PresetsTabView>("PresetsTab")?.CompanionSessionOptions()
                    ?? Array.Empty<ConditioningControlPanel.Services.Companion.Asks.AskOption>();
            }
            catch (Exception ex)
            {
                Log.Debug("Companion session options failed: {Error}", ex.Message);
                return Array.Empty<ConditioningControlPanel.Services.Companion.Asks.AskOption>();
            }
        }

        /// <summary>WPF MainWindow.StartSessionFromCompanion: the Sessions page's own Start path (it
        /// asks first). False while a session runs or when the session is gone.</summary>
        internal bool StartSessionFromBillboard(string sessionId)
        {
            if (App.Sessions?.IsRunning == true) return false;
            var session = Named<Tabs.PresetsTabView>("PresetsTab")?.RevealSession(sessionId);
            if (session is not { IsAvailable: true }) return false;
            BtnStartSession_Click(session);
            return true;
        }

        /// <summary>The motion gate or the tab's visibility changed: the board re-reads its gates.</summary>
        private void RefreshBillboardMotion() => _billboardHost?.RefreshMotion();

        /// <summary>WPF BillboardWiring.Context: Prime = Lab access, Basic = Premium access.</summary>
        private static BillboardContext BillboardContextNow()
        {
            var tier = CoreAccount.HasLabAccess ? BillboardTier.Prime
                : CoreAccount.HasPremiumAccess ? BillboardTier.Basic : BillboardTier.Free;
            return new BillboardContext(tier, DateTime.UtcNow, DateTime.Now);
        }

        private static void SaveBillboardSnoozes()
        {
            try { CoreSettings.Save(); }
            catch (Exception ex) { Log.Debug("Billboard snooze save failed: {E}", ex.Message); }
        }

        /// <summary>WPF RunBillboardAction: Tab navigates, Link leaves through the one opener, Callback
        /// goes back to its provider. Launch cards come from providers not on this head yet.</summary>
        private void RunBillboardAction(DeckCard card)
        {
            try
            {
                var action = card.Action;
                switch (action.Kind)
                {
                    case BillboardActionKind.Tab: ShowTab(action.Target); break;
                    case BillboardActionKind.Link: BillboardOpenUrl(action.Target); break;
                    case BillboardActionKind.Callback: card.Provider?.Invoke(action.Target); break;
                    case BillboardActionKind.Launch: Log.Information("Billboard: launch {Id} not on this head", action.Target); break;
                }
            }
            catch (Exception ex) { Log.Warning(ex, "Dashboard billboard: card action failed ({Id})", card.Spec.Id); }
        }

        /// <summary>WPF OpenBackRoomInApp: signed out, sign-in first. The Back Room itself is not on
        /// this head, so a signed-in player lands on Play, where its door will live.</summary>
        private void OpenBillboardBackRoom()
        {
            if (Platform.FriendsHead.Identity() == null) { _ = OpenUnifiedLoginDialog(); return; }
            ShowTab("play");
        }

        /// <summary>The link opener (seam: tests never launch a browser).</summary>
        internal static Action<string> BillboardOpenUrl = url => Platform.ExternalOpener.Open(url);
        /// <summary>Live card join seams (tests observe joins and login prompts without launching windows).</summary>
        internal static Action<MainShellWindow> BillboardOpenLogin = shell => _ = shell.OpenUnifiedLoginDialog();
        internal static Action<string> BillboardJoinChess = key => Views.Games.GameWindow.OpenChessLobby("join", key);
        internal static Action<string>? BillboardJoinGoon;

        /// <summary>WPF LiveProvider (LiveProvider.cs:113-139 on origin/main): reads App.Lobby
        /// and joins through each game's door (Goon host join waits on #5489).</summary>
        private sealed class LiveCardsProvider(WeakReference<MainShellWindow> weak) : BillboardProviderBase
        {
            private Services.Lobby.LobbyPoll? _hooked;
            private Action<Services.Lobby.LobbySnapshot>? _onChanged;

            public override string Id => "live";

            public override IEnumerable<BillboardCardSpec> Current(BillboardContext context) => Safe(() =>
            {
                var lobby = App.Lobby;
                if (lobby == null) return Array.Empty<BillboardCardSpec>();
                if (!ReferenceEquals(_hooked, lobby))
                {
                    if (_hooked != null && _onChanged != null) _hooked.Changed -= _onChanged;
                    Action<Services.Lobby.LobbySnapshot> changed = _ => RaiseChanged();
                    lobby.Changed += changed;
                    _hooked = lobby; _onChanged = changed;
                    OnDetach(() => { lobby.Changed -= changed; if (ReferenceEquals(_hooked, lobby)) { _hooked = null; _onChanged = null; } });
                }
                var card = LiveCards.Decide(lobby.Snapshot, Loc);
                return card == null ? Array.Empty<BillboardCardSpec>() : new[] { card };
            });

            public override void Invoke(string actionTarget)
            {
                if (!LiveCards.TryParseTarget(actionTarget, out var game, out var key)) return;
                try
                {
                    if (Platform.FriendsHead.Identity() == null) { if (weak.TryGetTarget(out var shell)) BillboardOpenLogin(shell); return; }
                    if (game == Services.Lobby.LobbyGame.Chess) BillboardJoinChess(key);
                    else if (BillboardJoinGoon != null) BillboardJoinGoon(key);
                    // No Goon host yet (#5489): the Lobby tab shows the row with its Join visibly disabled.
                    else if (weak.TryGetTarget(out var s)) s.ShowTab("availablesubjects");
                }
                catch (Exception ex) { Log.Warning(ex, "[Billboard] live join {Game} failed", game); }
            }
        }

        /// <summary>WPF TipProvider: the tier is all it reads.</summary>
        private sealed class TipCardsProvider : IBillboardProvider
        {
            public string Id => "tip";
            public IEnumerable<BillboardCardSpec> Current(BillboardContext context) => TipCards.Decide(context.Tier, context.NowUtc, Loc.Get);
            public void Invoke(string actionTarget) { }
            public event EventHandler? Changed { add { } remove { } }
        }
    }
}
