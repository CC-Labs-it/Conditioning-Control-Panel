// THE PRIZE COUNTER (7.2 shop) on the shared GameWindow: WPF Services/PrizeCounter/PrizeCounterHostService.cs.
// Requests go through the Core PrizeCounterRelay pinned to the opener. Panic closes it (PanicSurfaces "games",
// WPF GameSurfaces.cs:66), app exit closes it (WPF App.xaml.cs:6433), a first Escape is the page's back
// (PanicPolicy.KeptEscapePage.Counter, WPF MainWindow.xaml.cs:1531). Openers hear the close once, with its reason.
// Part B: Rain wear routing, remaining doors and Rain price cache.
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
        /// <summary>WPF WornItem (:190): the kart a Wear closed the counter for; read by Glassroad's close hook.</summary>
        internal static string? CounterWornItem { get; private set; }
        /// <summary>WPF RequestSignIn: the panel's account sign-in over the counter.</summary>
        internal static Func<Window, Task> CounterSignIn { get; set; } = owner =>
            Windows.MainShellWindow.Current?.OpenUnifiedLoginDialog(owner) ?? Task.CompletedTask;

        private string _counterFrom = "wallet";
        private string? _counterTab, _counterOpener, _closeReason;
        private PrizeCounterRelay? _counterRelay;
        private int _counterGeneration; private bool _counterSigningIn;
        private readonly List<Action<string>> _counterOnClosed = new();

        /// <summary>WPF Launch (:311): open the counter or bring it forward; a door naming another tab reloads it there.</summary>
        internal static GameWindow? LaunchPrizeCounter(string from = "wallet", string? tab = null, Action<string>? onClosed = null)
        {
            tab = PrizeCounterRules.CounterTab(tab);
            var w = OpenCounterWindow();
            if (w != null)
            {
                if (onClosed != null) w._counterOnClosed.Add(onClosed);
                if (PrizeCounterRules.ReopensOnTab(w._counterTab, tab))
                {
                    (w._counterTab, w._counterFrom) = (tab, string.IsNullOrWhiteSpace(from) ? w._counterFrom : from);   // WPF :320
                    w.ReloadCounter(w._counterOpener);
                }
                w.Activate(); return w;
            }
            try
            {
                CounterWornItem = null;
                w = new GameWindow(Games[PrizeCounterId]) { _counterFrom = string.IsNullOrWhiteSpace(from) ? "wallet" : from, _counterTab = tab };
                if (onClosed != null) w._counterOnClosed.Add(onClosed);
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

        /// <summary>WPF App.OnExit (:6433) CloseFor(CloseAppExit).</summary>
        internal static void CloseCounterForExit() => OpenCounterWindow()?.CloseFor(PrizeCounterRules.CloseAppExit);
        internal static void CloseCounterForPanic() => OpenCounterWindow()?.CloseFor(PrizeCounterRules.ClosePanic);
        private static GameWindow? OpenCounterWindow() { lock (Open) return Open.Find(x => x.Spec.Id == PrizeCounterId); }

        /// <summary>WPF MainWindow.xaml.cs:1763-1772 (PanicPolicy.CounterClosesBeforeHandOff): the legacy ladder closes
        /// an open counter before a hand-off rung (DtRH, the Back Room room or Breakout, the feed) takes the press.</summary>
        internal static void CloseCounterBeforeHandOff()
        {
            GameWindow? counter; bool handOff;
            lock (Open)
            {
                counter = Open.Find(x => x.Spec.Id == PrizeCounterId);
                handOff = Open.Any(x => x.IsDtrh || x.IsBreakout || x.Spec.Id == FypId || (x.Spec.Id == BackRoomId && x._room != null));
            }
            if (!PanicPolicy.CounterClosesBeforeHandOff(counter != null, handOff)) return;
            try { counter!.CloseFor(PrizeCounterRules.ClosePanic); }
            catch (Exception ex) { Log.Warning(ex, "PrizeCounter: panic close before the hand-off failed"); }
        }

        /// <summary>WPF CloseFor (:412): the first reason named wins.</summary>
        internal void CloseFor(string reason) { _closeReason ??= reason; Close(); }
        private void WireCounter()
        {
            // The lifetime's own close at shutdown is an app exit, never a back to the game under it.
            Closing += (_, e) => { if (e.CloseReason == WindowCloseReason.ApplicationShutdown) _closeReason ??= PrizeCounterRules.CloseAppExit; };
            Closed += (_, _) =>
            {
                ++_counterGeneration;
                (_counterRelay, _counterOpener) = (null, null);
                var openers = _counterOnClosed.ToArray();
                _counterOnClosed.Clear();
                PrizeCounterRules.NotifyOpeners(openers, _closeReason ?? PrizeCounterRules.CloseBack);
                CounterWornItem = null;
            };
        }

        /// <summary>WPF :335 identity pin: a fresh relay for the opener and a new generation (a late reply reaches no new page).</summary>
        private void StartCounter(string? opener)
        {
            _counterOpener = opener; ++_counterGeneration;
            var baseUrl = CounterServerBase();
            _counterRelay = new PrizeCounterRelay(CounterHttp(),
                () => FriendsHead.Identity() is { } id && id.UnifiedId == _counterOpener ? id : null,
                () => baseUrl == null || CoreSettings.Current.OfflineMode,
                (account, fromBuy, sp) => Dispatcher.UIThread.Post(() => V2PurchaseHead.AdoptSp(account, fromBuy, sp)),
                PrizeOwnership.ApplySnapshot, baseUrl)
            {
                BuyLanded = () => Dispatcher.UIThread.Post(() => SeasonFeatureTracking.Track(CoreSettings.Current,
                    ConditioningControlPanel.Models.SeasonFeatureKeys.Shop, CounterNoteEvent, DateTime.UtcNow)),
            };
        }

        /// <summary>WPF Reload (:376): the page again in the same window, with a fresh init.</summary>
        private void ReloadCounter(string? opener)
        {
            StartCounter(opener); IsReady = false;
            if (PageUrl != null) Web.Navigate(PageUrl);
        }

        /// <summary>WPF OnPageMessage (:441).</summary>
        private void HandleCounter(JObject o)
        {
            switch ((string?)o["type"])
            {
                case "ready":
                    IsReady = true;
                    Post(CounterInit());
                    try { Web.Focus(); } catch (Exception ex) { Log.Debug("PrizeCounter: focus: {E}", ex.Message); }
                    break;
                case "request":
                    var relay = _counterRelay;
                    var reqId = (string?)o["reqId"];
                    if (relay == null || string.IsNullOrEmpty(reqId)) return;
                    var (op, body, generation) = ((string?)o["op"], o["body"] as JObject, _counterGeneration);
                    var idem = o["idem"]?.Type == JTokenType.String ? (string?)o["idem"] : null;
                    _ = Task.Run(async () =>
                    {
                        var rainOn = RainV2Gate.On;
                        var reply = PrizeCounterRules.RefusesBuy(op, body, rainOn) ? PrizeCounterRelay.Refusal("unavailable")
                            : PrizeCounterRules.HideRain(await relay.RelayAsync(op, body, idem).ConfigureAwait(false), rainOn);
                        Dispatcher.UIThread.Post(() => { if (generation == _counterGeneration && !_closing) Post(new { type = "reply", reqId, body = reply }); });
                    });
                    break;
                case "wallet":
                    if (o["sp"] is JValue { Type: JTokenType.Integer } sp && _counterRelay?.HandleWalletFrame(sp.Value<int>()) != true)
                        Log.Debug("PrizeCounter: wallet frame {Sp} names no receipt, ignored", sp);
                    break;
                case "close": CloseFor(PrizeCounterRules.PageCloseReason((string?)o["reason"])); break;
                case "wear":
                    var wearId = o["id"]?.Type == JTokenType.String ? (string?)o["id"] : null;
                    var wearGeneration = _counterGeneration;
                    var wearFrom = _counterFrom;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_closing || wearGeneration != _counterGeneration) return;
                        RouteCounterWear(wearId, wearFrom);
                    });
                    break;
                case "go":
                    var place = o["place"]?.Type == JTokenType.String ? (string?)o["place"] : null;
                    var goGeneration = _counterGeneration;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_closing || goGeneration != _counterGeneration || !ShownPlaces.Goes(_counterFrom, CoreSettings.Current.EmiDeskEnabled).Contains(place)) return;
                        CloseFor(PrizeCounterRules.CloseBack);
                        try
                        {
                            switch (place)
                            {
                                case ShownPlaces.Chess: Launch(PbpId); return;
                                case ShownPlaces.Race: Launch(GlassroadId); return;
                                case ShownPlaces.Desk: _ = Windows.EmiDesk.EmiDeskService.Instance.Summon("shop"); return;
                            }
                            void Open(Windows.MainShellWindow panel)
                            {
                                var rack = ShownPlaces.RackKey(place);
                                if (rack != null) panel.OpenStudioModule(rack);
                                else panel.ShowTab(ShownPlaces.ProfileTab);
                            }
                            if (Windows.MainShellWindow.Current is { } panel)
                            {
                                // WPF PrizeCounterHostService.GoTo: straight there only when the panel is up and the launcher is not.
                                var launcher = Windows.LauncherWindow.Instance;
                                if (panel.IsVisible && launcher is not { IsVisible: true }) Open(panel);
                                else if (launcher != null) launcher.OpenPanel(Open);
                                else { panel.ShowFromTray(); Open(panel); }
                            }
                        }
                        catch (Exception ex) { Log.Warning(ex, "PrizeCounter: go {Place} failed", place); }
                    });
                    break;
                case "signin": Dispatcher.UIThread.Post(() => _ = SignInFromCounterPage()); break;   // never inside the page's message callback
                default:
                    Log.Debug("PrizeCounter: page message '{Type}' {Msg}", (string?)o["type"], (string?)o["msg"]);
                    break;
            }
        }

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

        /// <summary>WPF RouteWear (:202): kart from Glassroad closes back to it; desk, chess and profile wear in place.</summary>
        private void RouteCounterWear(string? id, string? from)
        {
            CounterWornItem = null;
            switch (CounterWearFamily(id))
            {
                case "kart":
                    if (from != "glassroad") { Log.Information("PrizeCounter: wear {Id} waits for the garage", id); return; }
                    CounterWornItem = id;
                    CloseFor(PrizeCounterRules.CloseWear);
                    return;
                case "desk": WearInPlace(id!, CounterWearDesk, "desk"); return;
                case "chess": WearInPlace(id!, CounterWearChess, "chess"); return;
                case "profile": WearInPlace(id!, CounterWearProfile, "profile"); return;
                default:
                    Log.Information("PrizeCounter: wear {Id} refused (nothing to wear)", id ?? "(none)");
                    return;
            }
        }

        private void WearInPlace(string id, Func<string, bool> wear, string family)
        {
            bool ok = false;
            try { ok = wear(id); }
            catch (Exception ex) { Log.Warning(ex, "PrizeCounter: {Family} wear {Id} failed", family, id); }
            Log.Information("PrizeCounter: wear {Id} ({Family}) {Result}", id, family, ok ? "on" : "refused");
            if (!_closing) Post(new { type = "worn", id, ok });
        }

        /// <summary>WPF SignInFromPage (:501): somebody new signed in is pinned and the page reloads; cancelled or closed: nothing.</summary>
        private async Task SignInFromCounterPage()
        {
            if (_counterSigningIn || _closing) return;
            if (!PrizeCounterRules.SignedInSince(_counterOpener, FriendsHead.Identity()?.UnifiedId))
            {
                _counterSigningIn = true;
                try { await CounterSignIn(this); }
                catch (Exception ex) { Log.Warning(ex, "PrizeCounter: sign-in failed"); }
                finally { _counterSigningIn = false; }
            }
            var now = FriendsHead.Identity()?.UnifiedId;
            if (!_closing && PrizeCounterRules.SignedInSince(_counterOpener, now)) ReloadCounter(now);
        }

        /// <summary>WPF BuildInit (:531). Never the token.</summary>
        private object CounterInit()
        {
            var s = CoreSettings.Current;
            var id = FriendsHead.Identity();
            return new
            {
                type = "init", protocol = 1, sp = s.SkillPoints, locale = LocalizationManager.Instance.CurrentLanguage,
                identity = id == null ? null : new { unifiedId = id.Value.UnifiedId },
                lexicon = LocalizationManager.Instance.KeysWithPrefix("shop_").Distinct(StringComparer.Ordinal)
                    .ToDictionary(k => k, k => Loc.Get(k), StringComparer.Ordinal),
                motion = PrizeCounterRules.MotionWire(s.MotionLevel, GentleVisuals.On),
                gentle = GentleVisuals.On, reducedMotion = !UiMotionPreference.AnimationsEnabled,   // WPF :535 ClientAreaAnimation
                tab = !RainV2Gate.On && PrizeCounterRules.IsRainId(_counterTab) ? null : _counterTab,
                from = _counterFrom, wears = CounterWearsFor(_counterFrom), goes = ShownPlaces.Goes(_counterFrom, s.EmiDeskEnabled), platform = "desktop",
                companion = CompanionName.ForActiveMod(), rainV2 = RainV2Gate.On,
            };
        }
    }
}
