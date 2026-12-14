using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Services.Companion
{
    /// <summary>
    /// THE LOOK RECORD (owner 2026-12-10, "she isnt saving the customization options"): what the 3D companion wears, as
    /// the dressing room saves it and opens with it. One JSON object per account, kept in <c>AppSettings.Avatar3dLook</c>
    /// for now (no server copy yet). This is a fixed contract: the room page writes it, the host only checks and stores
    /// it, and later code (the shop) reads and clamps it but never reshapes it. Shape, version 1:
    /// <code>
    /// { "v": 1,
    ///   "look":   "pinup",                         // the built-in look or wear set it matches, or "custom"
    ///   "parts":  ["outfit_pinup_dress", "w:choker_evie"],  // built-in part ids as in her manifest, and wear ids
    ///                                              //   from wear/index.json prefixed "w:"; base parts (body, bra,
    ///                                              //   briefs) are never listed, an empty list = nothing over them
    ///   "hair":   "own",                           // "own" (the updo she came with) or a hair/index.json id
    ///   "tints":  { "hair": "#2b1a12", "eyes": "#4a7bd0", "outfit_pinup_dress": "#c02060" },
    ///                                              // open map: "hair", "eyes" and tintable part ids today; new
    ///                                              //   colour slots (skin, nails, lips, ...) are new keys
    ///   "morphs": { "Body_Athletic": 0.4 },        // open map: shape key name -> 0..1 (a two-way slider is two keys)
    ///   "mood":   "smirk" }                        // her resting mood in the room, an emotion id; left out for the
    ///                                              //   soft smile she starts with (Mort 2026-12-14: an outfit lost it)
    /// </code>
    /// Ownership is not in the record: everything is wearable today, and a later clamp drops what the account may not
    /// wear. Ids that her files do not know are dropped by the page when it applies the record, never here (the host
    /// does not read her catalogue).
    /// </summary>
    public static class Avatar3dLookRecord
    {
        public const int Version = 1;

        /// <summary>The look name a record carries when it matches no built-in look or wear set.</summary>
        public const string Custom = "custom";

        /// <summary>The hair value for the updo she came with.</summary>
        public const string OwnHair = "own";

        /// <summary>The resting mood she starts with; a record never spells it out.</summary>
        public const string StartMood = "softSmile";

        /// <summary>Caps: a saved record is small and never grows without bound.</summary>
        public const int MaxParts = 40, MaxTints = 48, MaxMorphs = 256, MaxJsonChars = 16 * 1024, MaxIdChars = 64;

        private static readonly Regex IdShape = new("^[A-Za-z0-9_.:-]{1," + MaxIdChars + "}$", RegexOptions.CultureInvariant);
        private static readonly Regex HexShape = new("^#[0-9a-fA-F]{6}$", RegexOptions.CultureInvariant);

        /// <summary>
        /// The record <paramref name="raw"/> holds, checked and in its one stored form (keys in the order above, ids
        /// kept in order without repeats, colours lower case, shape values clamped to 0..1 and rounded to 3 places,
        /// zero shapes dropped), or null when it is not a version 1 record. Unreadable members are dropped one by one;
        /// a record is never refused for one bad id.
        /// </summary>
        public static JObject? Normalize(JToken? raw)
        {
            if (raw is not JObject o) return null;
            if (o["v"] is not JValue { Type: JTokenType.Integer } v || v.Value<long>() != Version) return null;

            var look = o["look"] is JValue { Type: JTokenType.String } l && IdShape.IsMatch((string)l!) ? (string)l! : Custom;

            var parts = new JArray();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (o["parts"] is JArray list)
                foreach (var t in list)
                    if (t is JValue { Type: JTokenType.String } s && IdShape.IsMatch((string)s!) && parts.Count < MaxParts && seen.Add((string)s!))
                        parts.Add((string)s!);

            var hair = o["hair"] is JValue { Type: JTokenType.String } h && IdShape.IsMatch((string)h!) ? (string)h! : OwnHair;

            var tints = new JObject();
            if (o["tints"] is JObject tmap)
                foreach (var p in tmap.Properties())
                    if (tints.Count < MaxTints && IdShape.IsMatch(p.Name) && p.Value is JValue { Type: JTokenType.String } c && HexShape.IsMatch((string)c!))
                        tints[p.Name] = ((string)c!).ToLowerInvariant();

            var morphs = new JObject();
            if (o["morphs"] is JObject mmap)
                foreach (var p in mmap.Properties())
                {
                    if (morphs.Count >= MaxMorphs || !IdShape.IsMatch(p.Name)) continue;
                    if (p.Value is not JValue { Type: JTokenType.Integer or JTokenType.Float } n) continue;
                    var d = n.Value<double>();
                    if (double.IsNaN(d) || double.IsInfinity(d)) continue;
                    d = Math.Round(Math.Clamp(d, 0, 1), 3);
                    if (d > 0) morphs[p.Name] = d;
                }

            var rec = new JObject
            {
                ["v"] = Version,
                ["look"] = look,
                ["parts"] = parts,
                ["hair"] = hair,
                ["tints"] = tints,
                ["morphs"] = morphs,
            };
            // Last and only when it is not her start mood, so every record saved before the key existed keeps its
            // stored form (and its sync comparison) byte for byte.
            if (o["mood"] is JValue { Type: JTokenType.String } m && IdShape.IsMatch((string)m!) && (string)m! != StartMood)
                rec["mood"] = (string)m!;
            return rec;
        }

        /// <summary>The stored text for <paramref name="raw"/> (compact JSON, within <see cref="MaxJsonChars"/>), or
        /// null when it is not a record or too big to keep.</summary>
        public static string? ToStored(JToken? raw)
        {
            var rec = Normalize(raw);
            if (rec == null) return null;
            var json = rec.ToString(Formatting.None);
            return json.Length <= MaxJsonChars ? json : null;
        }

        /// <summary>The saved record in <paramref name="stored"/> (<c>AppSettings.Avatar3dLook</c>), or null when
        /// nothing usable is saved (empty = she wears her start look).</summary>
        public static JObject? Read(string? stored)
        {
            if (string.IsNullOrWhiteSpace(stored) || stored.Length > MaxJsonChars) return null;
            try { return Normalize(JToken.Parse(stored)); }
            catch (JsonException) { return null; }
        }
    }
}
