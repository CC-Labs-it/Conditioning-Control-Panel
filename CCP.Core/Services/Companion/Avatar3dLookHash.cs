using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Services.Companion
{
    /// <summary>
    /// Names a look of the 3D companion for her tube clips (owner pick 2026-12-10, "local bake on close"): the clips
    /// the app bakes on this PC for a look are kept under this name, so a look she wore before swaps back at once.
    /// <para>The name is SHA-256 over the look record in its stored form (<see cref="Avatar3dLookRecord.Normalize"/>,
    /// then every object's keys sorted, so two records that differ only in key order name the same clips) and the
    /// bake revision, as the first 32 lowercase hex characters. Arrays keep their order: the parts list is the
    /// record's own data. No record (empty, unreadable, another version) names her start look, whose clips ship
    /// with the app: <see cref="Of"/> answers null for it and nothing is ever baked for it.</para>
    /// </summary>
    public static class Avatar3dLookHash
    {
        /// <summary>Bump when the baked clips change for the same look (the bake page, its framing, the clip set or
        /// the encode): every kept look then misses and is baked again.</summary>
        public const int BakeRevision = 8;   // 8: a look's pack says where her body stands (stand.json, for the pokes), the antlers' brown part is drawn as cloth, not as an eyebrow (avwear-1215); 7: her turntable clip "turn" and her seven poke clips (the tube turns her under a drag and reacts where a click lands), and a look with bought pieces stands on its own soles with room for its head (avwear-1215 lane TUBE); 6: her hands and feet lose weights from the other side of her body (the spike at the left ring finger), the Santa hat colours by its mask (avwear-1215); 5: piece colours reach the tube (bought pieces, dyed like cloth; avwear-1215); 4: palms and soles take the chosen skin tone (avwear-1215); 3: a worn piece hidden by a bought one no longer hides her hands (avfix-1215); 2: the recorded light laugh (lane zlaugh2)

        /// <summary>Hex characters in a name.</summary>
        public const int Length = 32;

        /// <summary>The name of the look in <paramref name="stored"/> (<c>AppSettings.Avatar3dLook</c>), or null for her
        /// start look (no usable record).</summary>
        public static string? Of(string? stored) => Of(Avatar3dLookRecord.Read(stored));

        /// <summary>The name of <paramref name="record"/> (normalized first), or null when it is not a record.</summary>
        public static string? Of(JToken? record)
        {
            var rec = Avatar3dLookRecord.Normalize(record);
            if (rec == null) return null;
            rec.Remove("mood");   // the baked clips play their own faces: a mood change is not a new look to bake
            var payload = $"avatar3d-look|bake={BakeRevision}|{Sorted(rec).ToString(Formatting.None)}";
            var digest = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
            return Convert.ToHexString(digest, 0, Length / 2).ToLowerInvariant();
        }

        /// <summary>True for a string shaped like a name this class makes (safe as a folder name).</summary>
        public static bool IsWellFormed(string? hash)
            => hash != null && hash.Length == Length && hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

        private static JToken Sorted(JToken token) => token switch
        {
            JObject obj => new JObject(obj.Properties().OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => new JProperty(p.Name, Sorted(p.Value)))),
            JArray arr => new JArray(arr.Select(Sorted)),
            _ => token.DeepClone(),
        };
    }
}
