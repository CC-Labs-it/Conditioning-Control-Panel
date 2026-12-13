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

        /// <summary>Whether the room may send <paramref name="op"/> with <paramref name="body"/>: the state read, a buy of
        /// one of her rows, or the account's saving-for goal set to one of her rows or cleared (round 3: the Prize
        /// Counter's own one-row list, never a second one).</summary>
        internal static bool Allows(string? op, JObject? body) => op switch
        {
            PrizeCounterRelay.OpState => true,
            PrizeCounterRelay.OpBuy => body?["itemId"] is JValue { Type: JTokenType.String } id
                && Avatar3dCatalog.Shipped.ByShopId((string?)id) != null,
            PrizeCounterRelay.OpGoal => body?["itemId"] is JValue { Type: JTokenType.Null } || body?["itemId"] is null
                || body["itemId"] is JValue { Type: JTokenType.String } g && Avatar3dCatalog.Shipped.ByShopId((string?)g) != null,
            _ => false,
        };

        /// <summary>A state body cut down to what the room reads: the wallet, the tier, the catalogue version and week, the
        /// grants, the saving-for goal and her tab. Anything else passes as it came.</summary>
        internal static JObject Trim(JObject reply)
        {
            if (reply["tabs"] is not JArray tabs) return reply;
            var o = new JObject();
            foreach (var k in new[] { "ok", "reason", "sp", "tier", "catalogVersion", "week", "prizes", "goal" })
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

        /// <summary>Whether the Prize Counter shows her two tabs (clothes, hair) and wears her pieces (a seam): the 3D
        /// switch on, the active mod's V2 slot holding her (not Rain) and her room's files installed. Unlike the hanger
        /// the pill may be on Classic, so a player can shop for her before switching to her.</summary>
        internal static Func<bool> CounterTabsShow { get; set; } = static () =>
        {
            try
            {
                var v2 = Views.AvatarTube.AvatarTubeWindow.PlayableV2Folder(
                    Views.AvatarTube.AvatarTubeWindow.EmoteGenerationFolder(CoreMods.ActiveModId, AvatarGenerationRule.V2));
                return CounterTabsRule(RainV2Gate.On, v2, DressingRoom.FilesFolder() != null || Helpers.Avatar3dShipped.HasRoom);
            }
            catch (Exception ex) { Log.Debug("DressingRoom: counter tab check failed ({E})", ex.Message); return false; }
        };

        internal static bool CounterTabsRule(bool gateOn, string? v2Folder, bool roomInstalled)
            => gateOn && !string.IsNullOrEmpty(v2Folder) && !RainV2Gate.IsRainFolder(v2Folder) && roomInstalled;

        /// <summary>One of her shop rows (<c>av3d.wear.*</c>, <c>av3d.hair.*</c>).</summary>
        internal static bool IsHerRow(string? id) => id != null && id.StartsWith("av3d.", StringComparison.Ordinal);

        /// <summary>A counter request the host refuses while her tabs are hidden: a buy of one of her rows.</summary>
        internal static bool CounterRefuses(string? op, JObject? body, bool tabsShow)
            => !tabsShow && op == "shop-buy" && IsHerRow(body?["itemId"]?.Type == JTokenType.String ? (string?)body["itemId"] : null);
    }
}
