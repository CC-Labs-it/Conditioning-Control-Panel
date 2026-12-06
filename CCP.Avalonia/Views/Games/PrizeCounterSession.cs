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
    /// against, the page's frames (ready, request, wallet, close, wear, signin), the init, and the openers who hear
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
                    _ = Task.Run(async () =>
                    {
                        var rainOn = RainV2Gate.On;
                        var reply = PrizeCounterRules.RefusesBuy(op, body, rainOn) ? PrizeCounterRelay.Refusal("unavailable")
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
                    var wearGeneration = Generation;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_gone() || wearGeneration != Generation || !IsProfileWearId(wearId)) return;
                        bool ok = false;
                        try { ok = GameWindow.CounterWearProfile(wearId!); }
                        catch (Exception ex) { Log.Warning(ex, "PrizeCounter: profile wear failed"); }
                        _post(new { type = "worn", id = wearId, ok });
                    });
                    break;
                case "signin": Dispatcher.UIThread.Post(() => _ = SignInFromPage()); break;   // never inside the page's message callback
                default:
                    if (Other != null) { Other(o); break; }
                    Log.Debug("PrizeCounter: page message '{Type}' {Msg}", (string?)o["type"], (string?)o["msg"]);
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

        internal static bool IsProfileWearId(string? wearId) =>
            wearId != null && (wearId.StartsWith("profile.frame.", StringComparison.Ordinal) ||
                wearId.StartsWith("profile.avatar.", StringComparison.Ordinal) ||
                wearId.StartsWith("prime.frame.", StringComparison.Ordinal));

        /// <summary>WPF BuildInit (:531, :639). Never the token.</summary>
        internal JObject Init()
        {
            var s = CoreSettings.Current;
            var id = FriendsHead.Identity();
            int sp = s.SkillPoints;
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
                tab = !RainV2Gate.On && PrizeCounterRules.IsRainId(Tab) ? null : Tab,
                from = From, wears = new[] { "profile" }, platform = "desktop",
                companion = CompanionName.ForActiveMod(), rainV2 = RainV2Gate.On,
            });
            DecorateInit?.Invoke(init);
            return init;
        }
    }
}
