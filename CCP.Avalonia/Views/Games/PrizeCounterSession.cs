using System;
using System.Collections.Generic;
using System.Linq;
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
    /// <summary>
    /// One open of the Prize Counter, whatever shows it (WPF <c>PrizeCounterHostService</c> keeps this state static for
    /// its one counter): the door and tab, the identity pin and its relay, the generation a late answer is checked
    /// against, the page's frames (ready, request, wallet, close, wear, go, signin), the init, and the openers who hear
    /// the close once with its reason. The counter window (<see cref="GameWindow"/>) and the sheet
    /// (<c>PrizeSheetHost</c>) each own one; the seams on <see cref="GameWindow"/> (CounterHttp, CounterSignIn, ...)
    /// serve both.
    /// </summary>
    internal sealed class PrizeCounterSession
    {
        private readonly Action<object> _post;
        private readonly Func<bool> _gone;
        private readonly Action<string> _close;
        private readonly Action<string?> _reload;
        private readonly Func<Window> _owner;
        private readonly List<Action<string>> _onClosed = new();
        private PrizeCounterRelay? _relay;
        private string? _closeReason;
        private bool _signingIn;

        /// <param name="post">Host to page.</param>
        /// <param name="gone">True once the surface is closing: late answers reach nobody.</param>
        /// <param name="close">Close the surface for a reason (the first named wins, <see cref="NoteCloseReason"/>).</param>
        /// <param name="reload">Pin this opener and load the page again with a fresh init (WPF Reload :376).</param>
        /// <param name="owner">The window a sign-in opens over.</param>
        internal PrizeCounterSession(Action<object> post, Func<bool> gone, Action<string> close, Action<string?> reload, Func<Window> owner)
            => (_post, _gone, _close, _reload, _owner) = (post, gone, close, reload, owner);

        internal string From { get; set; } = "wallet";
        internal string? Tab { get; set; }
        internal string? Opener { get; private set; }
        internal int Generation { get; private set; }

        /// <summary>The page said ready and has its init (the host focuses it, marks it ready).</summary>
        internal Action? Ready { get; set; }

        /// <summary>Host extras on every init (the sheet's <c>sheet</c>, <c>walletAt</c>, <c>walletFly</c>).</summary>
        internal Action<JObject>? DecorateInit { get; set; }

        /// <summary>Page frames the session does not speak (the sheet's star flight).</summary>
        internal Action<JObject>? Other { get; set; }

        internal void AddOnClosed(Action<string>? onClosed) { if (onClosed != null) _onClosed.Add(onClosed); }
        internal bool RemoveOnClosed(Action<string> onClosed) => _onClosed.Remove(onClosed);

        /// <summary>WPF CloseFor (:412): the first reason named wins.</summary>
        internal void NoteCloseReason(string reason) => _closeReason ??= reason;

        /// <summary>The surface is gone: unpin, and every opener hears the close once with its reason.</summary>
        internal void Closed()
        {
            ++Generation;
            (_relay, Opener) = (null, null);
            var openers = _onClosed.ToArray();
            _onClosed.Clear();
            PrizeCounterRules.NotifyOpeners(openers, _closeReason ?? PrizeCounterRules.CloseBack);
            _closeReason = null;
            GameWindow.CounterWornItem = null;   // the garage read it in its close hook (WPF WornItem)
        }

        /// <summary>WPF :335 identity pin: a fresh relay for the opener and a new generation (a late reply reaches no new page).</summary>
        internal void Start(string? opener)
        {
            Opener = opener; ++Generation;
            var baseUrl = GameWindow.CounterServerBase();
            _relay = new PrizeCounterRelay(GameWindow.CounterHttp(),
                () => FriendsHead.Identity() is { } id && id.UnifiedId == Opener ? id : null,
                () => baseUrl == null || CoreSettings.Current.OfflineMode,
                (account, fromBuy, sp) => Dispatcher.UIThread.Post(() => V2PurchaseHead.AdoptSp(account, fromBuy, sp)),
                PrizeOwnership.ApplySnapshot, baseUrl)
            {
                BuyLanded = () => Dispatcher.UIThread.Post(() => SeasonFeatureTracking.Track(CoreSettings.Current,
                    ConditioningControlPanel.Models.SeasonFeatureKeys.Shop, GameWindow.CounterNoteEvent, DateTime.UtcNow)),
            };
        }

        /// <summary>WPF OnPageMessage (:441).</summary>
        internal void Handle(JObject o)
        {
            switch ((string?)o["type"])
            {
                case "ready":
                    _post(Init());
                    Ready?.Invoke();
                    break;
                case "request":
                    var relay = _relay;
                    var reqId = (string?)o["reqId"];
                    if (relay == null || string.IsNullOrEmpty(reqId)) return;
                    var (op, body, generation) = ((string?)o["op"], o["body"] as JObject, Generation);
                    var idem = o["idem"]?.Type == JTokenType.String ? (string?)o["idem"] : null;
                    var herTabs = DressingRoomShop.CounterTabsShow();   // her rows sell only while her tabs show
                    _ = Task.Run(async () =>
                    {
                        var rainOn = RainV2Gate.RainDoorsOn;   // Rain wear and prices: the gate on and Rain in the V2 slot
                        var reply = PrizeCounterRules.RefusesBuy(op, body, rainOn) || DressingRoomShop.CounterRefuses(op, body, herTabs)
                            ? PrizeCounterRelay.Refusal("unavailable")
                            : PrizeCounterRules.HideRain(await relay.RelayAsync(op, body, idem).ConfigureAwait(false), rainOn);
                        Dispatcher.UIThread.Post(() => { if (generation == Generation && !_gone()) _post(new { type = "reply", reqId, body = reply }); });
                    });
                    break;
                case "wallet":
                    if (o["sp"] is JValue { Type: JTokenType.Integer } sp && _relay?.HandleWalletFrame(sp.Value<int>()) != true)
                        Log.Debug("PrizeCounter: wallet frame {Sp} names no receipt, ignored", sp);
                    break;
                case "close": _close(PrizeCounterRules.PageCloseReason((string?)o["reason"])); break;
                case "wear":
                    var wearId = o["id"]?.Type == JTokenType.String ? (string?)o["id"] : null;
#if DEBUG
                    // WPF PrizeCounterHostService.cs:528-535: preview wear never reaches the real account.
                    // Profile rows wear in the preview file; non-profile rows answer worn ok:true.
                    if (GameWindow.CounterPreviewOn())
                    {
                        var worn = !IsProfileWearId(wearId) || GameWindow.CounterPreview().WearProfile(wearId);
                        _post(new { type = "worn", id = wearId, ok = worn });
                        break;
                    }
#endif
                    var (wearGeneration, wearFrom) = (Generation, From);
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_gone() || wearGeneration != Generation) return;
                        RouteWear(wearId, wearFrom);
                    });
                    break;
                case "go":
                    // The fitting room's "take me there" (ShownPlaces). Queued: it closes the counter first.
                    var place = o["place"]?.Type == JTokenType.String ? (string?)o["place"] : null;
                    var (goGeneration, goFrom) = (Generation, From);
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_gone() || goGeneration != Generation || !ShownPlaces.Goes(goFrom, CoreSettings.Current.EmiDeskEnabled).Contains(place)) return;
                        _close(PrizeCounterRules.CloseBack);
                        GameWindow.CounterGoTo(place);
                    });
                    break;
                case "signin": Dispatcher.UIThread.Post(() => _ = SignInFromPage()); break;   // never inside the page's message callback
                default:
                    if (Other != null) { Other(o); break; }
                    Log.Debug("PrizeCounter: page message '{Type}' {Msg}", Controls.WebHost.CutPageLog((string?)o["type"]), Controls.WebHost.CutPageLog((string?)o["msg"]));
                    break;
            }
        }

        /// <summary>WPF SignInFromPage (:501): somebody new signed in is pinned and the page reloads; cancelled or closed: nothing.</summary>
        private async Task SignInFromPage()
        {
            if (_signingIn || _gone()) return;
            if (!PrizeCounterRules.SignedInSince(Opener, FriendsHead.Identity()?.UnifiedId))
            {
                _signingIn = true;
                try { await GameWindow.CounterSignIn(_owner()); }
                catch (Exception ex) { Log.Warning(ex, "PrizeCounter: sign-in failed"); }
                finally { _signingIn = false; }
            }
            var now = FriendsHead.Identity()?.UnifiedId;
            if (!_gone() && PrizeCounterRules.SignedInSince(Opener, now)) _reload(now);
        }

        /// <summary>WPF RouteWear (:202): a kart from the garage closes back to it (<see cref="GameWindow.CounterWornItem"/>),
        /// elsewhere it waits for the garage; desk, chess and profile are worn in place and the page hears
        /// <c>worn {id, ok}</c>; anything else is refused. UI thread.</summary>
        /// <summary>Tests: <see cref="RouteWear"/> as a wear frame from the page reaches it (UI thread).</summary>
        internal void RouteWearForTest(string? id) => RouteWear(id, From);

        private void RouteWear(string? id, string? from)
        {
            GameWindow.CounterWornItem = null;
            switch (GameWindow.CounterWearFamily(id))
            {
                case "kart":
                    if (from != "glassroad") { Log.Information("PrizeCounter: wear {Id} waits for the garage", id); return; }
                    GameWindow.CounterWornItem = id;
                    _close(PrizeCounterRules.CloseWear);
                    return;
                case "desk": WearInPlace(id!, GameWindow.CounterWearDesk, "desk"); return;
                case "chess": WearInPlace(id!, GameWindow.CounterWearChess, "chess"); return;
                case "profile": WearInPlace(id!, GameWindow.CounterWearProfile, "profile"); return;
                case "av3d":
                    // her pieces are put on in her dressing room: it slides down in the counter's place (it closes the
                    // counter itself) and opens on her saved look, which keeps what the account owns
                    if (!DressingRoomShop.CounterTabsShow()) { Log.Information("PrizeCounter: wear {Id} refused (her tabs are hidden)", id); return; }
                    Log.Information("PrizeCounter: wear {Id} opens her dressing room", id);
                    OpenDressingRoom();
                    return;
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
            if (!_gone()) _post(new { type = "worn", id, ok });
        }

        /// <summary>What Wear on one of her pieces does (a seam: tests count the opens).</summary>
        internal static Action OpenDressingRoom { get; set; } = static () => DressingRoomHost.Open();

        /// <summary>Her tabs as the page names them ('av3d' clothes, 'av3d-hair') or one of her rows.</summary>
        internal static bool IsHerTab(string? tab) => tab is "av3d" or "av3d-hair" || DressingRoomShop.IsHerRow(tab);

        internal static bool IsProfileWearId(string? wearId) =>
            wearId != null && (wearId.StartsWith("profile.frame.", StringComparison.Ordinal) ||
                wearId.StartsWith("profile.avatar.", StringComparison.Ordinal) ||
                wearId.StartsWith("prime.frame.", StringComparison.Ordinal));

        /// <summary>WPF PrizeCounterHostService._pick: the item the next init opens on (<see cref="GameWindow.LaunchPrizeCounterOn"/>); null = none.</summary>
        internal static string? Pick { get; set; }

        /// <summary>WPF BuildInit (:531, :639). Never the token.</summary>
        internal JObject Init()
        {
            var s = CoreSettings.Current;
            var id = FriendsHead.Identity();
            int sp = s.SkillPoints;
            var herTabs = DressingRoomShop.CounterTabsShow();
#if DEBUG
            if (GameWindow.CounterPreviewOn()) sp = GameWindow.CounterPreview().Sp;   // WPF :636: preview's own wallet, never the real one
#endif
            var init = JObject.FromObject(new
            {
                type = "init", protocol = 1, sp, locale = LocalizationManager.Instance.CurrentLanguage,
                identity = id == null ? null : new { unifiedId = id.Value.UnifiedId },
                lexicon = LocalizationManager.Instance.KeysWithPrefix("shop_").Distinct(StringComparer.Ordinal)
                    .ToDictionary(k => k, k => Loc.Get(k), StringComparer.Ordinal),
                motion = PrizeCounterRules.MotionWire(s.MotionLevel, GentleVisuals.On),
                gentle = GentleVisuals.On, reducedMotion = !UiMotionPreference.AnimationsEnabled,   // WPF :535 ClientAreaAnimation
                tab = (!RainV2Gate.RainDoorsOn && PrizeCounterRules.IsRainId(Tab)) || (!herTabs && IsHerTab(Tab)) ? null : Tab,
                from = From, wears = herTabs ? GameWindow.CounterWearsFor(From).Append("av3d").ToArray() : GameWindow.CounterWearsFor(From),
                // WPF :659: what the account wears now in the in-place families (the sheet's Wearing marks).
                worn = WornNow(),
                goes = ShownPlaces.Goes(From, s.EmiDeskEnabled), platform = "desktop",
                companion = CompanionName.ForActiveMod(), rainV2 = RainV2Gate.RainDoorsOn,
                // the 3D companion's two tabs (the page splits the server's one 'av3d' tab into clothes and hair)
                avatar3d = herTabs,
            });
            // WPF BuildInit (:606): a Studio look row's locked chip (CONTRACT "Studio doors"): the page opens on that
            // item, this open only.
            if (Pick is { } pick) { init["pick"] = pick; Pick = null; }
            DecorateInit?.Invoke(init);
            // WPF :617-622: the active mod's Disco hues (CONTRACT.md, sheet additions), the desktop ball's own palette.
            try
            {
                var pal = DiscoPaletteNow();
                var rgb = new uint[pal.Count];
                for (int i = 0; i < rgb.Length; i++) rgb[i] = pal[i];
                if (SheetHostRules.DiscoWire(rgb) is { } disco) init["disco"] = new JArray(disco);
            }
            catch (Exception ex) { Log.Debug("PrizeCounter: disco hues: {E}", ex.Message); }
            // WPF :626: the colour the pink filter draws (CONTRACT.md, sheet additions): the Two-tone preview's colour one.
            try { init["fogColour"] = SheetHostRules.FogColourWire(s.PinkFilterColor, FilterRgbNow()); }
            catch (Exception ex) { Log.Debug("PrizeCounter: fog colour: {E}", ex.Message); }
            return init;
        }

        /// <summary>WPF DiscoPaletteSource.Current: the active mod's hues, as the desktop ball wears them (settable for tests).</summary>
        internal static Func<ConditioningControlPanel.BubbleCore.DiscoPalette> DiscoPaletteNow { get; set; } =
            ConditioningControlPanel.Avalonia.Views.Overlays.BubbleOverlay.DiscoPaletteNow;

        /// <summary>WPF <c>App.Mods?.GetFilterColorRgb()</c>: the active mod's filter colour, the one the pink tint
        /// overlay falls back to (<c>PinkFilterOverlay</c>) when the player picked none (settable for tests).</summary>
        internal static Func<(byte R, byte G, byte B)?> FilterRgbNow { get; set; } = () => CoreMods.GetFilterColorRgb();

        /// <summary>WPF WornNow (:671): the ids worn now in the families the counter wears in place: the own profile
        /// frame and picture, and EMI's desk hat and toy (the real account only: a preview Wear never reaches the desk).
        /// Never throws.</summary>
        internal static string[] WornNow()
        {
            var ids = new List<string>();
            try
            {
                var own = OwnLookNow();
                if (own.FrameId != null) ids.Add(own.FrameId);
                if (own.AvatarId != null) ids.Add(own.AvatarId);
            }
            catch (Exception ex) { Log.Debug("PrizeCounter: worn profile: {E}", ex.Message); }
#if DEBUG
            if (GameWindow.CounterPreviewOn()) return ids.ToArray();
#endif
            try
            {
                var desk = Windows.EmiDesk.EmiDeskWindow.CurrentDeskItems();
                if (desk.Hat != null) ids.Add(desk.Hat);
                if (desk.Toy != null) ids.Add(desk.Toy);
            }
            catch (Exception ex) { Log.Debug("PrizeCounter: worn desk: {E}", ex.Message); }
            return ids.ToArray();
        }

        /// <summary>WPF OwnProfileLook.Current: the real account's sanitized frame and picture; in the DEBUG shop preview,
        /// the preview's own frame and picture over them (a preview that wears no picture keeps the account's).</summary>
        private static ConditioningControlPanel.Services.ProfileEquip.ProfileSlots OwnLookNow()
        {
            var real = ConditioningControlPanel.Services.ProfileEquip.ProfileSlots.Of(
                Windows.MainShellWindow.SanitizeOwnWardrobe(CoreSettings.Current.ProfileCosmetics));
#if DEBUG
            if (GameWindow.CounterPreviewOn())
            {
                var p = GameWindow.CounterPreview();
                var (frame, avatar) = p.ProfileWorn();
                string? Known(string? id, bool isFrame)
                {
                    if (string.IsNullOrWhiteSpace(id) || ShopCosmeticsRegistry.Find(id) is not { } item || (isFrame ? !item.IsFrame : !item.IsAvatar)) return null;
                    return p.Owns(id) ? id : null;
                }
                return new(Known(frame, true), Known(avatar, false) ?? real.AvatarId);
            }
#endif
            return real;
        }
    }
}
