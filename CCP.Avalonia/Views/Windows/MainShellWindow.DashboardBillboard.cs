// PORTED from ConditioningControlPanel/MainWindow/MainWindow.DashboardBillboard.cs (the Tonight Board
// on Home). This file only hosts the deck: it makes the deck and the card host once, keeps the snoozes
// in AppSettings and runs a card's button. The rules are Core DashboardBillboard/BillboardDeck, the
// drawing is Controls/Billboard/BillboardCardHost. Providers: House, Board, Showcase, Live, Featured,
// Waiting, Resume, Event and Tip.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.BillboardServices;
using ConditioningControlPanel.Avalonia.Controls.Billboard;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Billboard;
using ConditioningControlPanel.Services.Billboard.Providers;
using ConditioningControlPanel.Services.Billboard.Showcase;
using ConditioningControlPanel.Services.Lobby;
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
            var deck = new BillboardDeck(() => providers, BillboardContextNow, snoozes, SaveBillboardSnoozes);
            var cardHost = new BillboardCardHost(deck);
            cardHost.ActionRequested += RunBillboardAction;
            cardHost.EffectiveVisibilityChanged += SyncFeaturedPoll;
            PropertyChanged += OnBillboardWindowPropertyChanged;
            slot.Children.Clear();
            slot.Children.Add(cardHost);
            _billboardHost = cardHost;
            SyncFeaturedPoll();
            cardHost.Begin();
        }

        private IBillboardProvider[] _billboardProviders = Array.Empty<IBillboardProvider>();

        private void OnBillboardWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == IsVisibleProperty || e.Property == WindowStateProperty) SyncFeaturedPoll();
        }

        /// <summary>WPF MainWindow.DashboardBillboard.cs:93-97: poll featured chess only while
        /// the board is on screen, window is not minimized, and OfflineMode is off.</summary>
        internal void SyncFeaturedPoll()
        {
            try
            {
                bool visible = PlatformImpl != null && _billboardHost is { IsOnScreen: true } && IsVisible;
                bool minimized = WindowState == WindowState.Minimized;
                bool offline = CoreSettings.HasProvider && CoreSettings.Current.OfflineMode;
                PbpFeaturedFeed.SetActive(PbpFeaturedPoll.ShouldRun(visible, minimized, offline));
            }
            catch (Exception ex) { Log.Debug("Billboard featured poll gate failed: {E}", ex.Message); }
        }

        /// <summary>A set per shell (WPF has one per process): a closed shell unhooks its providers from
        /// the long-lived services (P41/P68), stops the featured feed and its art frees its player.</summary>
        private void ReleaseBillboard(object? sender, EventArgs e)
        {
            PropertyChanged -= OnBillboardWindowPropertyChanged;
            if (_billboardHost != null) _billboardHost.EffectiveVisibilityChanged -= SyncFeaturedPoll;
            foreach (var p in _billboardProviders) (p as BillboardProviderBase)?.Detach();
            PbpFeaturedFeed.SetActive(false);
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
                new HouseProvider(), new BoardProvider(), MakeShowcase(), new LiveCardsProvider(weak), new FeaturedProvider(weak), new WaitingProvider(head), new ResumeProvider(head), new EventProvider(head), new TipCardsProvider(),
            };
            foreach (var p in providers)
                p.Changed += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    if (Shell() is { PlatformImpl: not null, _billboardHost: { } host }) host.MarkDirty();
                });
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

        /// <summary>WPF RunBillboardAction (MainWindow.DashboardBillboard.cs:118-139): Tab navigates, Link
        /// opens with clipboard fallback (Helpers/BrowserLauncher.cs:62-82), Launch starts a launcher game the way the launcher does,
        /// Callback goes back to its provider.</summary>
        internal void RunBillboardAction(DeckCard card)
        {
            try
            {
                var action = card.Action;
                switch (action.Kind)
                {
                    case BillboardActionKind.Tab: ShowTab(action.Target); break;
                    case BillboardActionKind.Link: _ = OpenBillboardLinkAsync(action.Target, card.Spec.Title); break;
                    case BillboardActionKind.Callback: card.Provider?.Invoke(action.Target); break;
                    case BillboardActionKind.Launch:
                        if (!BillboardLaunchGame(this, action.Target)) Log.Information("Billboard: launch of {Id} was refused", action.Target);
                        break;
                }
            }
            catch (Exception ex) { Log.Warning(ex, "Dashboard billboard: card action failed ({Id})", card.Spec.Id); }
        }

        // WPF MainWindow.DashboardBillboard.cs:128-130 -> Helpers/BrowserLauncher.cs:62-82.
        private async Task OpenBillboardLinkAsync(string url, string? purpose)
        {
            try
            {
                // A sandbox refuses the link; never fall through to the desktop clipboard or prompt.
                if (!BillboardLinkAllowed(url)) return;
                if (!BillboardOpenUrl(url)) await Dialogs.MessageDialog.ShowLinkCopiedAsync(this, url, purpose);
            }
            catch (Exception ex) { Log.Warning(ex, "Dashboard billboard: link fallback failed"); }
        }

        /// <summary>WPF MainWindow.Lab.cs:306 and BackRoomHostService.cs:312: one gated room door.</summary>
        private void OpenBillboardBackRoom()
        {
            try { Games.GameWindow.Launch(Games.GameWindow.BackRoomId, this); }
            catch (Exception ex)
            {
                Log.Warning(ex, "Back Room launch failed");
                _ = Dialogs.MessageDialog.ShowAsync(this, Loc.Get("play_backroom_title"),
                    Loc.GetF("play_backroom_open_failed_body", ex.Message), Dialogs.MessageIcon.Warning);
            }
        }

        /// <summary>The link opener (seam: tests never launch a browser).</summary>
        internal static Func<string, bool> BillboardOpenUrl = Platform.ExternalOpener.Open;

        /// <summary>Test seam for the sandbox check (SandboxNet.Active is process-global).</summary>
        internal static Func<string, bool> BillboardLinkAllowed = url => Platform.ExternalOpener.Allowed(url);

        /// <summary>WPF LauncherHost.LaunchGame (seam: tests never open the launcher).</summary>
        internal static Func<MainShellWindow, string, bool> BillboardLaunchGame = LauncherWindow.LaunchGame;

        /// <summary>Live and Featured card action seams (tests observe joins/spectate/login without opening windows).</summary>
        internal static Action<MainShellWindow> BillboardOpenLogin = shell => _ = OpenBillboardLoginAsync(shell);
        internal static Action<string> BillboardJoinChess = key => Views.Games.GameWindow.OpenChessLobby("join", key);
        internal static Action<string>? BillboardJoinGoon;
        internal static Action<string> BillboardSpectateChess = matchId => Views.Games.GameWindow.OpenChessLobby("spectate", matchId);

        private static async Task OpenBillboardLoginAsync(MainShellWindow shell)
        {
            try { await shell.OpenUnifiedLoginDialog(); }
            catch (Exception ex) { Log.Warning(ex, "Dashboard billboard: login dialog failed"); }
        }

        /// <summary>WPF LiveProvider (LiveProvider.cs:113-139): reads the shared lobby poll snapshot
        /// and joins through each game's door, failing closed in OfflineMode.</summary>
        private sealed class LiveCardsProvider : BillboardProviderBase
        {
            private readonly WeakReference<MainShellWindow> _weak;
            private LobbyPoll? _hooked;
            private Action<LobbySnapshot>? _onChanged;
            private bool _detached;

            public LiveCardsProvider(WeakReference<MainShellWindow> weak)
            {
                _weak = weak;
                OnDetach(() => _detached = true);
            }

            public override string Id => "live";

            public override IEnumerable<BillboardCardSpec> Current(BillboardContext context) => Safe(() =>
            {
                if (_detached || (CoreSettings.HasProvider && CoreSettings.Current.OfflineMode))
                    return Array.Empty<BillboardCardSpec>();
                var lobby = _weak.TryGetTarget(out var shell) ? shell.BillboardLobby : null;
                if (lobby == null) return Array.Empty<BillboardCardSpec>();
                if (!ReferenceEquals(_hooked, lobby))
                {
                    if (_hooked != null && _onChanged != null) _hooked.Changed -= _onChanged;
                    Action<LobbySnapshot> changed = _ => RaiseChanged();
                    lobby.Changed += changed;
                    _hooked = lobby;
                    _onChanged = changed;
                    OnDetach(() =>
                    {
                        lobby.Changed -= changed;
                        if (ReferenceEquals(_hooked, lobby)) { _hooked = null; _onChanged = null; }
                    });
                }
                var card = LiveCards.Decide(lobby.Snapshot, Loc);
                return card == null ? Array.Empty<BillboardCardSpec>() : new[] { card };
            });

            public override void Invoke(string actionTarget)
            {
                if (_detached || !LiveCards.TryParseTarget(actionTarget, out var game, out var key)) return;
                if (LockdownActive) return;
                if (CoreSettings.HasProvider && CoreSettings.Current.OfflineMode) return;
                try
                {
                    if (Platform.FriendsHead.Identity() == null)
                    {
                        if (_weak.TryGetTarget(out var shell)) BillboardOpenLogin(shell);
                        return;
                    }
                    if (LeashBlocksGames)
                    {
                        if (_weak.TryGetTarget(out var shell)) shell.PresentLeashGateFromLauncher();
                        return;
                    }
                    if (game == LobbyGame.Chess) BillboardJoinChess(key);
                    else if ((BillboardJoinGoon ?? Views.Tabs.AvailableSubjectsTabView.JoinGoonTable) is { } joinGoon) joinGoon(key);
                    // No Goon join-code host registered yet: open Lobby tab where Goon Join shows its state.
                    else if (_weak.TryGetTarget(out var s)) s.ShowTab("availablesubjects");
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
