// THE PRIZE COUNTER (7.2 shop) on the shared GameWindow: WPF Services/PrizeCounter/PrizeCounterHostService.cs.
// Requests go through the Core PrizeCounterRelay pinned to the opener. Panic closes it (PanicSurfaces "games",
// WPF GameSurfaces.cs:66), app exit closes it (WPF App.xaml.cs:6433), a first Escape is the page's back
// (PanicPolicy.KeptEscapePage.Counter, WPF MainWindow.xaml.cs:1531). Openers hear the close once, with its reason.
// The page's frames live in PrizeCounterSession (the window and the wallet doors' sheet each own one); the seams,
// the wear families (desk, chess, profile, kart), the fitting room's "go" and the panic closes stay here.
// Part B: Rain wear routing, remaining doors, Rain price cache, boot wallet read.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.PrizeCounter;
using ConditioningControlPanel.Services.Safety;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    internal sealed partial class GameWindow
    {
        internal const string PrizeCounterId = PrizeCounterRules.GameId;

        /// <summary>Test seams: the relay's transport (null = shared client) and server (null = sandbox: offline).</summary>
        internal static Func<HttpClient?> CounterHttp { get; set; } = () => null;
        internal static Func<string?> CounterServerBase { get; set; } = () => PbpServerBase();
        internal static Action<string> CounterNoteEvent { get; set; } = key => App.FeatureDayLog?.Note(key);
        internal static Func<string, bool> CounterWearDesk { get; set; } = Windows.EmiDesk.EmiDeskWindow.WearDeskItemFromCounter;
        internal static Func<string, bool> CounterWearChess { get; set; } = WearChessItemFromCounter;
        internal static Func<string, bool> CounterWearProfile { get; set; } = id => Windows.MainShellWindow.Current?.WearProfileItemFromCounter(id) == true;
        /// <summary>WPF WornItem (:190): the kart a Wear closed the counter for; read by Glassroad's close hook.
        /// Set by the counter's session (PrizeCounterSession.RouteWear), cleared at launch and after the close.</summary>
        internal static string? CounterWornItem { get; set; }
        /// <summary>WPF RequestSignIn: the panel's account sign-in over the counter.</summary>
        internal static Func<Window, Task> CounterSignIn { get; set; } = owner =>
            Windows.MainShellWindow.Current?.OpenUnifiedLoginDialog(owner) ?? Task.CompletedTask;
#if DEBUG
        internal static Func<bool> CounterPreviewOn { get; set; } = () => ShopPreviewBackend.Enabled;
        internal static Func<ShopPreviewBackend> CounterPreview { get; set; } = () => ShopPreviewBackend.Shared;
#endif

        private PrizeCounterSession? _counterSession;
        private PrizeCounterSession Counter => _counterSession ??= new PrizeCounterSession(Post, () => _closing, CloseFor, ReloadCounter, () => this)
        {
            Ready = () =>
            {
                IsReady = true;
                try { Web.Focus(); } catch (Exception ex) { Log.Debug("PrizeCounter: focus: {E}", ex.Message); }
            },
        };

        /// <summary>WPF Launch (:311): open the counter or bring it forward; a door naming another tab reloads it there.</summary>
        internal static GameWindow? LaunchPrizeCounter(string from = "wallet", string? tab = null, Action<string>? onClosed = null)
        {
            tab = PrizeCounterRules.CounterTab(tab);
            // WPF Launch: a wallet door slides the 2D sheet down inside its own window (PrizeSheetHost); its second
            // press closes it; one counter at a time. Game doors keep this window on this head (no game sheet yet).
            var want = CounterSheetRules.PickSurface(from, onClosed != null, force3D: true);   // force3D: no game sheet here, game doors get the window
            if (want == CounterSheetRules.Surface.DoorSheet && PrizeSheetHost.IsOpen)
            {
                if (PrizeSheetHost.TryLaunch(from, tab, onClosed)) return null;
            }
            else if (PrizeSheetHost.IsOpen) PrizeSheetHost.CloseFor(PrizeCounterRules.CloseBack);
            var w = OpenCounterWindow();
            // WPF :336: a modal over the door, no counter open: the sheet would open under it, the chip only nudges.
            if (want == CounterSheetRules.Surface.DoorSheet && w == null && PrizeSheetHost.NudgeIfBusy(from)) return null;
            if (w == null && want == CounterSheetRules.Surface.DoorSheet && PrizeSheetHost.TryLaunch(from, tab, onClosed)) return null;
            if (w != null)
            {
                w.Counter.AddOnClosed(onClosed);
                if (PrizeCounterRules.ReopensOnTab(w.Counter.Tab, tab))
                {
                    (w.Counter.Tab, w.Counter.From) = (tab, string.IsNullOrWhiteSpace(from) ? w.Counter.From : from);   // WPF :320
                    w.ReloadCounter(w.Counter.Opener);
                }
                w.Activate(); return w;
            }
            try
            {
                CounterWornItem = null;   // WPF WornItem: cleared at every launch
                w = new GameWindow(Games[PrizeCounterId]);
                (w.Counter.From, w.Counter.Tab) = (string.IsNullOrWhiteSpace(from) ? "wallet" : from, tab);
                w.Counter.AddOnClosed(onClosed);
                w.Load(Server()); w.CenterDefaultFrame(onMain: true); w.Show();
                // WPF PrizeCounterHostService.cs:412 OwnedByMainWindow.
                if (Windows.MainShellWindow.Current is { } shell) w.AttachEligibleGameOwner(shell);
                return w;
            }
            catch (Exception ex)
            {
                // A window that never opened raises no Closed: its openers hear the failure here.
                Log.Error(ex, "PrizeCounter: launch failed");
                PrizeCounterRules.NotifyOpeners(onClosed == null ? Array.Empty<Action<string>>() : new[] { onClosed }, PrizeCounterRules.CloseFailed);
                return null;
            }
        }

        /// <summary>WPF LaunchOn (:320): a Studio look row's door, the counter opens (from the panel's wallet door) on
        /// <paramref name="itemId"/>. An open counter closes first, so the item always lands in a fresh open.</summary>
        internal static void LaunchPrizeCounterOn(string itemId)
        {
            if (string.IsNullOrWhiteSpace(itemId)) return;
            if (PrizeSheetHost.IsOpen) PrizeSheetHost.CloseFor(PrizeCounterRules.CloseBack);
            OpenCounterWindow()?.CloseFor(PrizeCounterRules.CloseBack);
            PrizeCounterSession.Pick = itemId.Trim();
            LaunchPrizeCounter("wallet");
        }

        /// <summary>WPF App.OnExit (:6433) CloseFor(CloseAppExit).</summary>
        internal static void CloseCounterForExit()
        {
            PrizeSheetHost.CloseForExit();
            OpenCounterWindow()?.CloseFor(PrizeCounterRules.CloseAppExit);
        }

        /// <summary>WPF :1726 CloseFor(ClosePanic): the wallet sheet and the window, whichever shows the counter.</summary>
        internal static void CloseCounterForPanic()
        {
            PrizeSheetHost.CloseForPanic();
            OpenCounterWindow()?.CloseFor(PrizeCounterRules.ClosePanic);
        }
        private static GameWindow? OpenCounterWindow() { lock (Open) return Open.Find(x => x.Spec.Id == PrizeCounterId); }

        /// <summary>WPF MainWindow.xaml.cs:1763-1772 (PanicPolicy.CounterClosesBeforeHandOff): the legacy ladder closes
        /// an open counter (the window or the wallet sheet: WPF IsActive covers both) before a hand-off rung (DtRH, the
        /// Back Room room or Breakout, the feed) takes the press.</summary>
        internal static void CloseCounterBeforeHandOff()
        {
            GameWindow? counter; bool handOff;
            lock (Open)
            {
                counter = Open.Find(x => x.Spec.Id == PrizeCounterId);
                handOff = Open.Any(x => x.IsDtrh || x.IsBreakout || x.Spec.Id == FypId || (x.Spec.Id == BackRoomId && x._room != null));
            }
            if (!PanicPolicy.CounterClosesBeforeHandOff(counter != null || PrizeSheetHost.IsOpen, handOff)) return;
            try { PrizeSheetHost.CloseForPanic(); }
            catch (Exception ex) { Log.Warning(ex, "PrizeCounter: panic close of the sheet before the hand-off failed"); }
            try { counter?.CloseFor(PrizeCounterRules.ClosePanic); }
            catch (Exception ex) { Log.Warning(ex, "PrizeCounter: panic close before the hand-off failed"); }
        }

        /// <summary>WPF CloseFor (:412): the first reason named wins.</summary>
        internal void CloseFor(string reason) { Counter.NoteCloseReason(reason); Close(); }
        private void WireCounter()
        {
            // The lifetime's own close at shutdown is an app exit, never a back to the game under it.
            Closing += (_, e) => { if (e.CloseReason == WindowCloseReason.ApplicationShutdown) Counter.NoteCloseReason(PrizeCounterRules.CloseAppExit); };
            Closed += (_, _) => Counter.Closed();
        }

        private void StartCounter(string? opener) => Counter.Start(opener);

        /// <summary>WPF Reload (:376): the page again in the same window, with a fresh init.</summary>
        private void ReloadCounter(string? opener)
        {
            StartCounter(opener); IsReady = false;
            if (PageUrl != null) Web.Navigate(PageUrl);
        }

        /// <summary>WPF OnPageMessage (:441), through the counter's session.</summary>
        private void HandleCounter(JObject o) => Counter.Handle(o);

        /// <summary>WPF WearFamily (:146): family of a counter row id (Rain remains Part B).</summary>
        internal static string? CounterWearFamily(string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            bool P(string prefix) => id.StartsWith(prefix, StringComparison.Ordinal);
            if (P("desk.hat.") || P("desk.toy.")) return "desk";
            if (P("chess.set.") || P("chess.finish.") || P("chess.board.") || P("chess.companion.") || P("chess.banner.") || P("chess.insignia.") || P("prime.banner.")) return "chess";
            if (P("profile.frame.") || P("profile.avatar.") || P("prime.frame.")) return "profile";
            if (P("kart.") || P("prime.paint.") || P("prime.trail.")) return "kart";
            return null;
        }

        /// <summary>WPF WearsFor (:164): families this host wears; kart is listed only when opened from Glassroad.</summary>
        internal static string[] CounterWearsFor(string? from) =>
            from == "glassroad" ? new[] { "desk", "chess", "profile", "kart" } : new[] { "desk", "chess", "profile" };

        /// <summary>WPF GoTo (:693): the fitting room's "take me there", once the counter has closed. The session has
        /// already refused a place its init did not list. UI thread.</summary>
        internal static void CounterGoTo(string? place)
        {
            try
            {
                switch (place)
                {
                    case ShownPlaces.Chess: Launch(PbpId); return;
                    case ShownPlaces.Race: Launch(GlassroadId); return;
                    case ShownPlaces.Desk: _ = Windows.EmiDesk.EmiDeskService.Instance.Summon("shop"); return;
                }
                void OpenOn(Windows.MainShellWindow panel)
                {
                    var rack = ShownPlaces.RackKey(place);
                    if (rack != null) panel.OpenStudioModule(rack);
                    else { panel.ShowTab(ShownPlaces.ProfileTab); panel.PulseOwnAvatarSoon(); }
                }
                if (Windows.MainShellWindow.Current is { PlatformImpl: not null } panel)
                {
                    // WPF PrizeCounterHostService.GoTo: straight there only when the panel is up and the launcher is not.
                    var launcher = Windows.LauncherWindow.Instance;
                    if (panel.IsVisible && launcher is not { IsVisible: true }) OpenOn(panel);
                    else if (launcher != null) launcher.OpenPanel(OpenOn);
                    else { panel.ShowFromTray(); OpenOn(panel); }
                }
            }
            catch (Exception ex) { Log.Warning(ex, "PrizeCounter: go {Place} failed", place); }
        }
    }
}
