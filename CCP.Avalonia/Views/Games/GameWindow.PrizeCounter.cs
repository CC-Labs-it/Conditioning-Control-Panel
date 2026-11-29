// THE PRIZE COUNTER (7.2 shop) over Core ICounterSurface: WPF Services/PrizeCounter/PrizeCounterHostService.cs.
// Requests go through the Core PrizeCounterRelay pinned to the opener. Panic closes it (PanicSurfaces "games",
// WPF GameSurfaces.cs:71), app exit closes it (WPF App.xaml.cs:6433), a first Escape is the page's back
// (PanicPolicy.KeptEscapePage.Counter, WPF MainWindow.xaml.cs:1555). Openers hear the close once, with its reason.
// One active counter session lives on ICounterSurface (WindowCounterSurface or a sheet/test surface).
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
        internal static Func<string, bool> CounterWearChess { get; set; } = WearChessFromCounter;
        internal static Func<string, bool> CounterWearDesk { get; set; } = Windows.EmiDesk.EmiDeskWindow.WearDeskFromCounter;
        internal static Func<string, bool> CounterWearProfile { get; set; } = id => Windows.MainShellWindow.Current?.WearProfileItemFromCounter(id) == true;
        internal static Func<string, bool>? CounterOpenRainWardrobe { get; set; }
        /// <summary>WPF WornItem: the kart a Wear closed the counter for (CloseWear); cleared on launch or non-wear close.</summary>
        internal static string? CounterWornItem { get; private set; }
        /// <summary>WPF RequestSignIn: the panel's account sign-in over the counter.</summary>
        internal static Func<Window?, Task> CounterSignIn { get; set; } = owner =>
            Windows.MainShellWindow.Current?.OpenUnifiedLoginDialog(owner) ?? Task.CompletedTask;
        /// <summary>Host/test seam: custom <see cref="ICounterSurface"/> and URL on fresh launch; null uses <see cref="WindowCounterSurface"/>.</summary>
        internal static Func<string, string?, (ICounterSurface Surface, string Url)?>? CounterSurfaceFactory { get; set; }
#if DEBUG
        internal static Func<bool> CounterPreviewOn { get; set; } = () => ShopPreviewBackend.Enabled;
        internal static Func<ShopPreviewBackend> CounterPreview { get; set; } = () => ShopPreviewBackend.Shared;
#endif

        private static ICounterSurface? _counterSurface;
        private static PrizeCounterRelay? _counterRelay;
        private static string _counterFrom = "wallet";
        private static string? _counterTab, _counterOpener, _closeReason, _counterUrl;
        private static int _counterGeneration;
        private static object? _counterSignInToken;
        private static bool _counterDisposing;
        private static readonly List<Action<string>> _counterOnClosed = new();

        private Action? _counterReady;
        private Action<JObject>? _counterMessage;
        internal bool IsClosingForSurface => _closing;

        internal static bool IsCounterActive => _counterSurface != null;
        internal static bool IsCounterInFront => _counterSurface?.IsForeground == true;
        internal static bool IsCounterReady => _counterSurface?.IsReady == true;

        /// <summary>WPF PostKeptEscape (:427): hand the page a kept Escape and focus its surface.</summary>
        internal static void PostCounterKeptEscape()
        {
            try { _counterSurface?.Post(new { type = "kept-escape" }); _counterSurface?.FocusWeb(); }
            catch (Exception ex) { Log.Debug("PrizeCounter: kept Escape post failed: {E}", ex.Message); }
        }

        /// <summary>WPF Launch (:324): open the counter or bring it forward; a door naming another tab reloads it there.</summary>
        internal static GameWindow? LaunchPrizeCounter(string from = "wallet", string? tab = null, Action<string>? onClosed = null)
        {
            tab = PrizeCounterRules.CounterTab(tab);
            if (_counterSurface != null)
            {
                if (onClosed != null) _counterOnClosed.Add(onClosed);
                if (PrizeCounterRules.ReopensOnTab(_counterTab, tab))
                {
                    (_counterTab, _counterFrom) = (tab, string.IsNullOrWhiteSpace(from) ? _counterFrom : from);   // WPF :343
                    ReloadCounter(_counterOpener);
                }
                _counterSurface?.FocusWeb();
                return (_counterSurface as WindowCounterSurface)?.Host;
            }
            if (onClosed != null) _counterOnClosed.Add(onClosed);
            CounterWornItem = null;
            try
            {
                (_counterFrom, _counterTab, _closeReason) = (string.IsNullOrWhiteSpace(from) ? "wallet" : from, tab, null);
                if (CounterSurfaceFactory?.Invoke(_counterFrom, _counterTab) is { } custom)
                {
                    AttachCounterSurface(custom.Surface, custom.Url, focus: true);
                    return (custom.Surface as WindowCounterSurface)?.Host;
                }
                var w = new GameWindow(Games[PrizeCounterId]);
                w.Load(Server()); w.CenterDefaultFrame(onMain: true); w.Show();
                _counterSurface?.FocusWeb();
                return w;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "PrizeCounter: launch failed");
                CloseCounterFor(PrizeCounterRules.CloseFailed);
                return null;
            }
        }

        /// <summary>WPF App.OnExit (:6433) CloseFor(CloseAppExit).</summary>
        internal static void CloseCounterForExit() => CloseCounterFor(PrizeCounterRules.CloseAppExit);

        /// <summary>WPF CloseFor (:442): idempotent close across any active <see cref="ICounterSurface"/>.</summary>
        internal static void CloseCounterFor(string reason)
        {
            if (_counterDisposing) return;
            _counterDisposing = true;
            Action<string>[] openers;
            string finalReason;
            try
            {
                ++_counterGeneration;
                finalReason = _closeReason ?? reason;
                var surface = _counterSurface;
                (_counterSurface, _counterRelay, _counterOpener, _counterUrl, _closeReason, _counterSignInToken) = (null, null, null, null, null, null);
                if (surface != null)
                {
                    // Calm closes (back, wear) animate; panic, app-exit and failed cut immediately.
                    try { surface.Close(finalReason == PrizeCounterRules.CloseBack || finalReason == PrizeCounterRules.CloseWear); }
                    catch (Exception ex) { Log.Debug("PrizeCounter: surface close failed: {E}", ex.Message); }
                }
            }
            finally
            {
                openers = _counterOnClosed.ToArray();
                _counterOnClosed.Clear();
                _counterDisposing = false;
            }
            if (finalReason != PrizeCounterRules.CloseWear) CounterWornItem = null;
            PrizeCounterRules.NotifyOpeners(openers, finalReason);
        }

        /// <summary>Close this window; when it is the active counter surface, route through <see cref="CloseCounterFor"/>.</summary>
        internal void CloseFor(string reason)
        {
            if (Spec.Id == PrizeCounterId && ReferenceEquals(_counterSurface?.Window, this)) { CloseCounterFor(reason); return; }
            Close();
        }

        internal void SetCounterCallbacks(Action ready, Action<JObject> message) => (_counterReady, _counterMessage) = (ready, message);

        internal void ResetReadyForCounterNavigation(string url)
        {
            IsReady = false;
            if (!string.IsNullOrEmpty(url)) { PageUrl = new Uri(url); Web.Navigate(PageUrl); }
            else if (PageUrl != null) Web.Navigate(PageUrl);
        }

        private void OnCounterWindowMessage(JObject o)
        {
            if ((string?)o["type"] == "ready")
            {
                IsReady = true;
                _counterReady?.Invoke();
                try { Web.Focus(); } catch (Exception ex) { Log.Debug("PrizeCounter: focus: {E}", ex.Message); }
                return;
            }
            _counterMessage?.Invoke(o);
        }

        private void WireCounter()
        {
            Web.BrowserProcessFailed += () => { if (ReferenceEquals(_counterSurface?.Window, this)) CloseCounterFor(PrizeCounterRules.CloseFailed); };
            // The lifetime's own close at shutdown is an app exit, never a back to the game under it.
            Closing += (_, e) => { if (ReferenceEquals(_counterSurface?.Window, this) && e.CloseReason == WindowCloseReason.ApplicationShutdown) _closeReason ??= PrizeCounterRules.CloseAppExit; };
            Closed += (_, _) => { if (ReferenceEquals(_counterSurface?.Window, this)) CloseCounterFor(_closeReason ?? PrizeCounterRules.CloseBack); };
        }

        private static void AttachCounterSurface(ICounterSurface surface, string url, bool focus)
        {
            (_counterSurface, _counterUrl) = (surface, url);
            NavigateCounterSurface(surface, url, FriendsHead.Identity()?.UnifiedId);
            if (focus) surface.FocusWeb();
        }

        private static void NavigateCounterSurface(ICounterSurface surface, string url, string? opener)
        {
            StartCounter(opener);
            var generation = _counterGeneration;
            surface.NavigatePage(url, () => OnCounterReady(generation), m => HandleCounter(m, generation));
        }

        /// <summary>WPF :357 identity pin: a fresh relay for the opener and a new generation (a late reply reaches no new page).</summary>
        private static void StartCounter(string? opener)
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

        /// <summary>WPF Reload (:406): the page again in the same surface, with a fresh init.</summary>
        private static void ReloadCounter(string? opener)
        {
            if (_counterSurface is not { } surface) return;
            try { NavigateCounterSurface(surface, _counterUrl ?? string.Empty, opener); }
            catch (Exception ex) { Log.Warning(ex, "PrizeCounter: reload failed, closing"); CloseCounterFor(PrizeCounterRules.CloseFailed); }
        }

        private static void OnCounterReady(int generation)
        {
            if (generation == _counterGeneration && _counterSurface != null) _counterSurface.Post(CounterInit());
        }

        /// <summary>WPF OnPageMessage (:476).</summary>
        private static void HandleCounter(JObject o, int generation)
        {
            if (generation != _counterGeneration || _counterSurface == null) return;
            switch ((string?)o["type"])
            {
                case "request":
                    var relay = _counterRelay;
                    var reqId = (string?)o["reqId"];
                    if (relay == null || string.IsNullOrEmpty(reqId)) return;
                    var (op, body) = ((string?)o["op"], o["body"] as JObject);
                    var idem = o["idem"]?.Type == JTokenType.String ? (string?)o["idem"] : null;
                    _ = Task.Run(async () =>
                    {
                        var rainOn = RainV2Gate.On;
                        var reply = PrizeCounterRules.RefusesBuy(op, body, rainOn) ? PrizeCounterRelay.Refusal("unavailable")
                            : PrizeCounterRules.HideRain(await relay.RelayAsync(op, body, idem).ConfigureAwait(false), rainOn);
                        Dispatcher.UIThread.Post(() => { if (generation == _counterGeneration && _counterSurface != null) _counterSurface.Post(new { type = "reply", reqId, body = reply }); });
                    });
                    break;
                case "wallet":
                    if (o["sp"] is JValue { Type: JTokenType.Integer } sp && _counterRelay?.HandleWalletFrame(sp.Value<int>()) != true)
                        Log.Debug("PrizeCounter: wallet frame {Sp} names no receipt, ignored", sp);
                    break;
                case "close": CloseCounterFor(PrizeCounterRules.PageCloseReason((string?)o["reason"])); break;
                case "wear":
                    var wearId = o["id"]?.Type == JTokenType.String ? (string?)o["id"] : null;
#if DEBUG
                    // WPF PrizeCounterHostService.cs:528-535: preview wear never reaches the real account.
                    // Profile rows wear in the preview file; non-profile rows answer worn ok:true.
                    if (CounterPreviewOn())
                    {
                        var worn = PrizeCounterRules.WearFamily(wearId) != PrizeCounterRules.FamilyProfile || CounterPreview().WearProfile(wearId);
                        _counterSurface.Post(new { type = "worn", id = wearId, ok = worn });
                        break;
                    }
#endif
                    var wearFrom = _counterFrom;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (generation != _counterGeneration || _counterSurface == null) return;
                        try { RouteWear(wearId, wearFrom); }
                        catch (Exception ex) { Log.Warning(ex, "PrizeCounter: wear failed"); }
                    });
                    break;
                case "signin": Dispatcher.UIThread.Post(() => { if (generation == _counterGeneration) _ = SignInFromCounterPage(generation); }); break;
                default:
                    Log.Debug("PrizeCounter: page message '{Type}' {Msg}", (string?)o["type"], (string?)o["msg"]);
                    break;
            }
        }

        /// <summary>WPF SignInFromPage (:568): somebody new signed in is pinned and the page reloads; cancelled or closed: nothing.</summary>
        private static async Task SignInFromCounterPage(int generation)
        {
            if (_counterSignInToken != null || _counterSurface == null || generation != _counterGeneration) return;
            if (!PrizeCounterRules.SignedInSince(_counterOpener, FriendsHead.Identity()?.UnifiedId))
            {
                var token = new object();
                _counterSignInToken = token;
                try { await CounterSignIn(_counterSurface.Window as Window); }
                catch (Exception ex) { Log.Warning(ex, "PrizeCounter: sign-in failed"); }
                finally { if (ReferenceEquals(_counterSignInToken, token)) _counterSignInToken = null; }
            }
            var now = FriendsHead.Identity()?.UnifiedId;
            if (generation == _counterGeneration && _counterSurface != null && PrizeCounterRules.SignedInSince(_counterOpener, now))
            {
                ReloadCounter(now);
                _counterSurface?.FocusWeb();
            }
        }

        /// <summary>WPF RouteWear (:228): route an owned card's Wear by family and report what happened.</summary>
        internal static string RouteWear(string? id, string? from)
        {
            CounterWornItem = null;
            switch (PrizeCounterRules.WearFamily(id))
            {
                case PrizeCounterRules.FamilyRain:
                    // No Avalonia Rain wardrobe yet (docs/avalonia-decisions.html): refused while the seam is null.
                    if (!RainV2Gate.On || CounterOpenRainWardrobe == null)
                    {
                        Log.Information("PrizeCounter: wear {Id} refused (Rain V2 is off)", id);
                        return "refused";
                    }
                    bool opened;
                    try { opened = CounterOpenRainWardrobe(id!); }
                    catch (Exception ex) { Log.Warning(ex, "PrizeCounter: wardrobe open failed"); return "refused"; }
                    if (!opened) return "refused";
                    CloseCounterFor(PrizeCounterRules.CloseWear);
                    return PrizeCounterRules.FamilyRain;
                case PrizeCounterRules.FamilyKart:
                    if (from != "glassroad") { Log.Information("PrizeCounter: wear {Id} waits for the garage", id); return "garage"; }
                    CounterWornItem = id;
                    CloseCounterFor(PrizeCounterRules.CloseWear);
                    return PrizeCounterRules.FamilyKart;
                case PrizeCounterRules.FamilyDesk: return WornInPlace(id!, CounterWearDesk, PrizeCounterRules.FamilyDesk);
                case PrizeCounterRules.FamilyChess: return WornInPlace(id!, CounterWearChess, PrizeCounterRules.FamilyChess);
                case PrizeCounterRules.FamilyProfile: return WornInPlace(id!, CounterWearProfile, PrizeCounterRules.FamilyProfile);
                default:
                    Log.Information("PrizeCounter: wear {Id} refused (nothing to wear)", id ?? "(none)");
                    return "refused";
            }
        }

        private static string WornInPlace(string id, Func<string, bool> wear, string family)
        {
            bool ok;
            try { ok = wear(id); }
            catch (Exception ex) { Log.Warning(ex, "PrizeCounter: wear {Id} failed", id); ok = false; }
            Log.Information("PrizeCounter: wear {Id} ({Family}) {Result}", id, family, ok ? "on" : "refused");
            try { _counterSurface?.Post(new { type = "worn", id, ok }); } catch (Exception ex) { Diag.Swallowed(ex); }
            return ok ? family : "refused";
        }

        /// <summary>WPF BuildInit (:599). Never the token.</summary>
        private static object CounterInit()
        {
            var s = CoreSettings.Current;
            var id = FriendsHead.Identity();
            int sp = s.SkillPoints;
#if DEBUG
            if (CounterPreviewOn()) sp = CounterPreview().Sp;   // WPF :636: preview's own wallet, never the real one
#endif
            return new
            {
                type = "init", protocol = 1, sp, locale = LocalizationManager.Instance.CurrentLanguage,
                identity = id == null ? null : new { unifiedId = id.Value.UnifiedId },
                lexicon = LocalizationManager.Instance.KeysWithPrefix("shop_").Distinct(StringComparer.Ordinal)
                    .ToDictionary(k => k, k => Loc.Get(k), StringComparer.Ordinal),
                motion = PrizeCounterRules.MotionWire(s.MotionLevel, GentleVisuals.On),
                gentle = GentleVisuals.On, reducedMotion = !UiMotionPreference.AnimationsEnabled,   // WPF :632 ClientAreaAnimation
                tab = !RainV2Gate.On && PrizeCounterRules.IsRainId(_counterTab) ? null : _counterTab,
                from = _counterFrom, wears = PrizeCounterRules.WearsFor(_counterFrom, RainV2Gate.On), platform = "desktop",
                companion = CompanionName.ForActiveMod(), rainV2 = RainV2Gate.On,
            };
        }
    }

    /// <summary>The standalone counter window as an <see cref="ICounterSurface"/> (WPF WindowCounterSurface).</summary>
    internal sealed class WindowCounterSurface : ICounterSurface
    {
        private readonly GameWindow _window;
        public WindowCounterSurface(GameWindow window) => _window = window;

        internal GameWindow Host => _window;
        public Window? Window => _window;
        object? ICounterSurface.Window => _window;
        public bool IsReady => _window.IsReady && !_window.IsClosingForSurface;
        public bool IsForeground => _window.IsActive && !_window.IsClosingForSurface;
        public void NavigatePage(string url, Action ready, Action<JObject> message) { _window.SetCounterCallbacks(ready, message); _window.ResetReadyForCounterNavigation(url); }
        public void Post(object msg) => _window.Post(msg);
        public void FocusWeb() { if (_window.IsClosingForSurface) return; _window.Activate(); try { _window.Web.Focus(); } catch (Exception ex) { Log.Debug("PrizeCounter: focus: {E}", ex.Message); } }
        public void Close(bool animate) { if (!_window.IsClosingForSurface) _window.Close(); }
    }
}
