using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Services.Companion
{
    /// <summary>One sold piece or hairstyle of the 3D companion (a row of the room's <c>items.json</c>).</summary>
    /// <param name="RoomId">The id as the look record writes it: <c>w:&lt;wear id&gt;</c> for a piece, the bare hair id for a hairstyle.</param>
    /// <param name="ShopId">The shop row id, <c>av3d.wear.&lt;slug&gt;</c> or <c>av3d.hair.&lt;slug&gt;</c>.</param>
    public sealed record Avatar3dItem(string RoomId, bool IsHair, string ShopId, string Tier, bool Prime, string? Label)
    {
        /// <summary>The grant a buy writes (<c>cos.</c> + the row id).</summary>
        public string Grant => "cos." + ShopId;
    }

    /// <summary>
    /// THE 3D COMPANION'S SHOP CATALOGUE (owner picks 2026-12-10, ccp-avatar BRIEF-SHOP-LANES.md): which of her pieces and
    /// hairstyles are sold, as shipped in <c>Resources/web/dressing/room/items.json</c>, which the room page reads too.
    /// Anything not listed is free for everyone (both built-in looks, her base underwear, the slip, her updo and the long
    /// waves). Prices are the server's (its shop state); a row's tier only paints a price before that state arrives.
    /// PURE apart from <see cref="Load"/>.
    /// </summary>
    public sealed class Avatar3dCatalog
    {
        public const int Rev = 1;
        public const string WearPrefix = "w:";
        public const string ShopTab = "av3d";
        public const string FileName = "items.json";

        public static readonly Avatar3dCatalog Empty = new(Array.Empty<Avatar3dItem>());

        private static readonly Lazy<Avatar3dCatalog> _shipped = new(() => Load());

        /// <summary>The shipped catalogue, read once.</summary>
        public static Avatar3dCatalog Shipped => _shipped.Value;

        private readonly Dictionary<string, Avatar3dItem> _wear = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Avatar3dItem> _hair = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Avatar3dItem> _byShop = new(StringComparer.Ordinal);

        public IReadOnlyList<Avatar3dItem> Items { get; }

        private Avatar3dCatalog(IReadOnlyList<Avatar3dItem> items)
        {
            Items = items;
            foreach (var i in items)
            {
                (i.IsHair ? _hair : _wear)[i.RoomId] = i;
                _byShop[i.ShopId] = i;
            }
        }

        /// <summary>The sold piece a look record part names (<c>w:zara_top</c>), or null for a free or unknown part.</summary>
        public Avatar3dItem? Part(string? partId) => partId != null && _wear.TryGetValue(partId, out var i) ? i : null;

        /// <summary>The sold hairstyle (<c>lyra</c>), or null for a free or unknown one.</summary>
        public Avatar3dItem? Hair(string? hairId) => hairId != null && _hair.TryGetValue(hairId, out var i) ? i : null;

        /// <summary>The item for a shop row id, or null.</summary>
        public Avatar3dItem? ByShopId(string? shopId) => shopId != null && _byShop.TryGetValue(shopId, out var i) ? i : null;

        /// <summary>A room id as a shop slug: underscores become hyphens (shop ids never carry underscores).</summary>
        public static string Slug(string roomId) => roomId.Replace('_', '-');

        /// <summary>Parses items.json; bad rows are skipped, anything unreadable or of another rev is <see cref="Empty"/>.</summary>
        public static Avatar3dCatalog Parse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return Empty;
            JObject root;
            try { root = JObject.Parse(json); }
            catch (JsonException) { return Empty; }
            if (root["rev"] is not JValue { Type: JTokenType.Integer } rev || rev.Value<long>() != Rev) return Empty;

            var items = new List<Avatar3dItem>();
            void Read(JToken? list, bool hair)
            {
                if (list is not JArray rows) return;
                foreach (var row in rows.OfType<JObject>())
                {
                    var id = (string?)row["id"];
                    var tier = (string?)row["tier"];
                    if (string.IsNullOrWhiteSpace(id) || id.Contains(':') || tier is not ("S" or "M" or "L" or "XL")) continue;
                    var shop = "av3d." + (hair ? "hair." : "wear.") + Slug(id);
                    items.Add(new Avatar3dItem(hair ? id : WearPrefix + id, hair, shop, tier,
                        row.Value<bool?>("prime") == true, (string?)row["label"]));
                }
            }
            Read(root["wear"], false);
            Read(root["hair"], true);
            return new Avatar3dCatalog(items);
        }

        /// <summary>The shipped catalogue next to the exe; <see cref="Empty"/> (everything free) when it is missing.</summary>
        public static Avatar3dCatalog Load(string? path = null)
        {
            path ??= Path.Combine(AppContext.BaseDirectory, "Resources", "web", "dressing", "room", FileName);
            try { return File.Exists(path) ? Parse(File.ReadAllText(path)) : Empty; }
            catch (Exception) { return Empty; }
        }
    }

    /// <summary>
    /// What the account may wear of her (the shop's clamp, the brief's "may this account wear X"). A sold item is
    /// wearable when the account holds its grant; free and unknown ids always are (the page drops ids her files do not
    /// know). With the grants not known yet (null: no snapshot for this account) the stored picks stay, as every other
    /// look store here does, so a slow sign-in never strips what she wears. A Prime piece bought while Prime stays
    /// wearable after Prime ends (owned grants are kept), and so do colours picked on the Prime colour wheel.
    /// PURE.
    /// </summary>
    public static class Avatar3dShop
    {
        public static bool MayWearPart(Avatar3dCatalog catalog, string? partId, ISet<string>? grants)
            => catalog.Part(partId) is not { } item || grants == null || grants.Contains(item.Grant);

        public static bool MayWearHair(Avatar3dCatalog catalog, string? hairId, ISet<string>? grants)
            => catalog.Hair(hairId) is not { } item || grants == null || grants.Contains(item.Grant);

        /// <summary>
        /// <paramref name="record"/> (a look record) with every sold piece and hairstyle the account does not hold taken
        /// off: a piece leaves <c>parts</c>, a hairstyle falls back to her updo. Colours and shapes are never touched.
        /// Null when it is not a record. The result is normalised (<see cref="Avatar3dLookRecord.Normalize"/>).
        /// </summary>
        public static JObject? Clamp(JToken? record, Avatar3dCatalog catalog, ISet<string>? grants)
        {
            var rec = Avatar3dLookRecord.Normalize(record);
            if (rec == null) return null;
            if (grants == null) return rec;
            var parts = new JArray(((JArray)rec["parts"]!).Select(t => (string)t!).Where(id => MayWearPart(catalog, id, grants)));
            rec["parts"] = parts;
            if (!MayWearHair(catalog, (string?)rec["hair"], grants)) rec["hair"] = Avatar3dLookRecord.OwnHair;
            return rec;
        }

        /// <summary>The sold ids <paramref name="record"/> names that the account does not hold, room ids in record order
        /// (pieces first, then the hairstyle). Empty when the grants are unknown.</summary>
        public static IReadOnlyList<string> Blockers(JToken? record, Avatar3dCatalog catalog, ISet<string>? grants)
        {
            var rec = Avatar3dLookRecord.Normalize(record);
            if (rec == null || grants == null) return Array.Empty<string>();
            var list = ((JArray)rec["parts"]!).Select(t => (string)t!).Where(id => !MayWearPart(catalog, id, grants)).ToList();
            var hair = (string?)rec["hair"];
            if (!MayWearHair(catalog, hair, grants)) list.Add(hair!);
            return list;
        }

        /// <summary>The stored text <see cref="Clamp"/> keeps, or null when <paramref name="stored"/> holds no record.</summary>
        public static string? ClampStored(string? stored, Avatar3dCatalog catalog, ISet<string>? grants)
            => Avatar3dLookRecord.Read(stored) is { } rec ? Avatar3dLookRecord.ToStored(Clamp(rec, catalog, grants)) : null;
    }
}
