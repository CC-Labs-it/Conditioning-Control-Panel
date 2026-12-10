using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.PrizeCounter;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Games
{
    /// <summary>
    /// THE DRESSING ROOM'S SHOP (owner picks 2026-12-10, ccp-avatar BRIEF-SHOP-LANES.md): the room reads her rows and
    /// buys them through the Prize Counter's own relay (<see cref="PrizeCounterRelay"/>: <c>/v2/shop/state</c> and
    /// <c>/v2/shop/buy</c>, the same receipts, wallet adoption and grants), with the counter page's request frames:
    /// in <c>{type:"request", reqId, op, body, idem}</c>, out <c>{type:"reply", reqId, body}</c>, and the page's
    /// <c>wallet</c> frame after a receipt. Only the state read and a buy of one of HER rows (<see cref="Avatar3dCatalog"/>)
    /// pass; the room never sells anything else. A state reply is cut down to her tab and the wallet fields. The relay
    /// is pinned to the account signed in when the room opened, as the counter's session pins it.
    /// </summary>
    internal static class DressingRoomShop
    {
        private static PrizeCounterRelay? _relay;
        private static string? _account;

        /// <summary>The relay for the account at open (a seam for tests). Null = signed out: requests answer <c>signed_out</c>.</summary>
        internal static Func<string?, PrizeCounterRelay?> RelayFor { get; set; } = account =>
        {
            var baseUrl = GameWindow.CounterServerBase();
            return new PrizeCounterRelay(GameWindow.CounterHttp(),
                () => FriendsHead.Identity() is { } id && id.UnifiedId == account ? id : null,
                () => baseUrl == null || CoreSettings.Current.OfflineMode,
                (acc, fromBuy, sp) => Dispatcher.UIThread.Post(() => V2PurchaseHead.AdoptSp(acc, fromBuy, sp)),
                PrizeOwnership.ApplySnapshot, baseUrl);
        };

        /// <summary>The room opened: pin a relay to the account signed in now.</summary>
        internal static void Start()
        {
            _account = FriendsHead.Identity()?.UnifiedId;
            try { _relay = RelayFor(_account); }
            catch (Exception ex) { Log.Debug("DressingRoom shop: no relay: {E}", ex.Message); _relay = null; }
        }

        /// <summary>The room closed: a late reply reaches nobody.</summary>
        internal static void Stop() => (_relay, _account) = (null, null);

        /// <summary>Whether the room may send <paramref name="op"/> with <paramref name="body"/>: the state read, or a buy
        /// of one of her rows.</summary>
        internal static bool Allows(string? op, JObject? body) => op switch
        {
            PrizeCounterRelay.OpState => true,
            PrizeCounterRelay.OpBuy => body?["itemId"] is JValue { Type: JTokenType.String } id
                && Avatar3dCatalog.Shipped.ByShopId((string?)id) != null,
            _ => false,
        };

        /// <summary>A state body cut down to what the room reads: the wallet, the tier, the catalogue version and week, the
        /// grants and her tab. Anything else passes as it came.</summary>
        internal static JObject Trim(JObject reply)
        {
            if (reply["tabs"] is not JArray tabs) return reply;
            var o = new JObject();
            foreach (var k in new[] { "ok", "reason", "sp", "tier", "catalogVersion", "week", "prizes" })
                if (reply[k] != null) o[k] = reply[k]!.DeepClone();
            o["tabs"] = new JArray(tabs.OfType<JObject>().Where(t => (string?)t["id"] == Avatar3dCatalog.ShopTab).Select(t => t.DeepClone()));
            return o;
        }

        /// <summary>A page frame: true when it was the shop's (<c>request</c> or <c>wallet</c>). <paramref name="post"/>
        /// sends a frame back to the same open of the room (the caller checks the session).</summary>
        internal static bool Handle(JObject m, Action<object> post)
        {
            switch ((string?)m["type"])
            {
                case "request":
                    var reqId = (string?)m["reqId"];
                    if (string.IsNullOrEmpty(reqId)) return true;
                    var (op, body) = ((string?)m["op"], m["body"] as JObject);
                    var idem = m["idem"]?.Type == JTokenType.String ? (string?)m["idem"] : null;
                    var relay = _relay;
                    if (!Allows(op, body)) { post(new { type = "reply", reqId, body = PrizeCounterRelay.Refusal("unavailable") }); return true; }
                    if (relay == null) { post(new { type = "reply", reqId, body = PrizeCounterRelay.Refusal("signed_out") }); return true; }
                    _ = Task.Run(async () =>
                    {
                        JObject reply;
                        try { reply = Trim(await relay.RelayAsync(op, body, idem).ConfigureAwait(false)); }
                        catch (Exception ex) { Log.Debug("DressingRoom shop {Op}: {E}", op, ex.Message); reply = PrizeCounterRelay.Refusal("offline"); }
                        Dispatcher.UIThread.Post(() => { if (ReferenceEquals(relay, _relay)) post(new { type = "reply", reqId, body = reply }); });
                    });
                    return true;
                case "wallet":
                    if (m["sp"] is JValue { Type: JTokenType.Integer } sp && _relay?.HandleWalletFrame(sp.Value<int>()) != true)
                        Log.Debug("DressingRoom shop: wallet frame {Sp} names no receipt, ignored", sp);
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Her saved look as this account may wear it (unknown grants keep it as saved).</summary>
        internal static JObject? ClampForAccount(JObject? record)
            => record == null ? null : Avatar3dShop.Clamp(record, Avatar3dCatalog.Shipped, PrizeOwnership.KnownGrants());
    }
}
