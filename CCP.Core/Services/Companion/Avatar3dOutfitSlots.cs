using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Services.Companion
{
    /// <summary>
    /// Her saved outfits (round 3, Mort 2026-12-11, "quickslots for saved outfits"): numbered slots of look records,
    /// kept in <c>AppSettings.Avatar3dOutfits</c> as a JSON array (<c>null</c> = an empty slot, a trailing run of empty
    /// slots is never stored). The dressing room fills and empties them (Basic accounts see 3, Prime 6); the Mod Manager
    /// can name one slot per mod to put on when that mod is switched to (<c>AppSettings.ModDefault3dOutfit</c>).
    /// Every record goes through <see cref="Avatar3dLookRecord.Normalize"/>; this machine only, no server copy.
    /// </summary>
    public static class Avatar3dOutfitSlots
    {
        /// <summary>The most slots kept (a Prime account's count); a Basic account sees the first three.</summary>
        public const int Max = 6;

        /// <summary>The stored list, each slot a normalized record or null; never longer than <see cref="Max"/>.</summary>
        public static List<JObject?> Read(string? stored)
        {
            var list = new List<JObject?>();
            if (string.IsNullOrWhiteSpace(stored)) return list;
            JToken? raw;
            try { raw = JToken.Parse(stored); }
            catch (JsonException) { return list; }
            return Normalize(raw);
        }

        /// <summary>A page's list checked: up to <see cref="Max"/> entries, each a version 1 record or null, trailing
        /// nulls dropped. Anything that is not an array is an empty list.</summary>
        public static List<JObject?> Normalize(JToken? raw)
        {
            var list = new List<JObject?>();
            if (raw is not JArray a) return list;
            foreach (var item in a.Take(Max)) list.Add(Avatar3dLookRecord.Normalize(item));
            while (list.Count > 0 && list[^1] == null) list.RemoveAt(list.Count - 1);
            return list;
        }

        /// <summary>The list's one stored form ("" for no slots).</summary>
        public static string ToStored(IReadOnlyList<JObject?> list)
            => list.Count == 0 ? "" : new JArray(list.Select(r => (JToken?)r ?? JValue.CreateNull())).ToString(Formatting.None);

        /// <summary>The record in slot <paramref name="number"/> (1-based, as the room numbers them), or null.</summary>
        public static JObject? Slot(string? stored, int number)
        {
            var list = Read(stored);
            return number >= 1 && number <= list.Count ? list[number - 1] : null;
        }
    }
}
