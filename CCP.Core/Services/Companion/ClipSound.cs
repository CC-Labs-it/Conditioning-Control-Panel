using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Services.Companion
{
    /// <summary>
    /// A tube clip that carries its own recorded sound (owner pick 2026-12-10: the 3D companion's giggle is the recorded
    /// light laugh, hand to her mouth, with one of nine recorded laughs, the sound 1.1 s into the clip). Pure rules: how
    /// clip_timing.json names it, which file plays next, and when the tube may play it at all. The files ship inside her
    /// encrypted pack and are played from memory by the head.
    /// </summary>
    public static class ClipSound
    {
        /// <summary>The longest pool read from one clip entry.</summary>
        public const int MaxPool = 32;

        /// <summary>A canned giggle the line itself played this recently (ms) keeps the clip's laugh quiet, so two
        /// giggles never play over each other (the canned ones run up to about 2.8 s).</summary>
        public const int CannedGiggleQuietMs = 3000;

        /// <summary>A plain sound file name: letters, digits, <c>_</c>, <c>-</c> and one <c>.mp3</c> ending, nothing that
        /// could leave its folder.</summary>
        public static bool IsSoundName(string? name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 80 || !name.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)) return false;
            var stem = name[..^4];
            return stem.Length > 0 && stem.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
        }

        /// <summary>
        /// The sound of one clip_timing.json entry: <c>soundStartMs</c> (0 or more) and <c>soundPool</c> (a list of file
        /// names), or the single <c>sound</c> the clip was baked to when there is no pool. Unsafe or repeated names are
        /// dropped; null when the entry names no playable sound. Never throws.
        /// </summary>
        public static (int StartMs, IReadOnlyList<string> Pool)? Read(JObject? entry)
        {
            if (entry == null) return null;
            try
            {
                if (entry["soundStartMs"] is not JValue { Type: JTokenType.Integer or JTokenType.Float } at) return null;
                double start = at.Value<double>();
                if (double.IsNaN(start) || start < 0 || start > 60_000) return null;
                var names = new List<string>();
                if (entry["soundPool"] is JArray pool)
                {
                    foreach (var t in pool)
                        if (t is JValue { Type: JTokenType.String } v && v.Value<string>() is { } n && IsSoundName(n) && !names.Contains(n, StringComparer.OrdinalIgnoreCase))
                            names.Add(n);
                }
                else if (entry["sound"] is JValue { Type: JTokenType.String } one && one.Value<string>() is { } n && IsSoundName(n))
                    names.Add(n);
                if (names.Count == 0) return null;
                return ((int)Math.Round(start), names.Take(MaxPool).ToArray());
            }
            catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or ArgumentException) { return null; }
        }

        /// <summary>One file from <paramref name="pool"/> at random, never <paramref name="last"/> again when the pool has
        /// another; null for an empty pool.</summary>
        public static string? Pick(IReadOnlyList<string> pool, string? last, Random random)
        {
            if (pool == null || pool.Count == 0) return null;
            var choices = pool.Count > 1 && last != null ? pool.Where(n => !string.Equals(n, last, StringComparison.OrdinalIgnoreCase)).ToList() : pool.ToList();
            if (choices.Count == 0) choices = pool.ToList();
            return choices[random.Next(choices.Count)];
        }

        /// <summary>
        /// Whether the tube plays the clip's sound now. Silent when the mod keeps giggle sounds quiet
        /// (<see cref="ModAudioPolicy.SuppressesGiggleSfx"/>: CCP Default and every Bambi mod), the companion's voice
        /// level comes to nothing (master volume or voice level at 0), the output is down, the tube is hidden or muted,
        /// a spoken line's own audio is playing or about to (its voice, or its canned giggle within
        /// <see cref="CannedGiggleQuietMs"/>), or the line that brought the clip was held silent (the show is on).
        /// </summary>
        public static bool MayPlay(bool giggleSfxSuppressed, float voiceGain, bool outputSuppressed, bool tubeShown, bool tubeMuted,
            bool lineAudioLive, bool lineHeldSilent, long msSinceCannedGiggle)
            => !giggleSfxSuppressed && voiceGain > 0f && !outputSuppressed && tubeShown && !tubeMuted
               && !lineAudioLive && !lineHeldSilent && msSinceCannedGiggle >= CannedGiggleQuietMs;
    }
}
