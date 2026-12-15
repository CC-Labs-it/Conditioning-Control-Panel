using System;
using System.Collections.Generic;

namespace ConditioningControlPanel.Services.Companion
{
    /// <summary>
    /// Pokes on the 3D companion in the tube (owner 2026-12-15, on the test page: "remove chest n hips , the rest is cool"):
    /// where a click lands on her standing pose picks her reaction, and a run of pokes climbs a small ladder. Pure rules;
    /// the head maps the pointer into clip pixels and plays the clip.
    /// </summary>
    public static class TubePoke
    {
        /// <summary>Her clips are this size; the zones are in these pixels.</summary>
        public const int ClipWidth = 384, ClipHeight = 618;

        /// <summary>Pokes closer together than this (ms) make one run.</summary>
        public const int ComboWindowMs = 4500;

        /// <summary>A reaction runs at least this long (ms) before the next poke counts.</summary>
        public const int SettleMs = 450;

        /// <summary>After the 6th poke she ignores pokes this long (ms), then forgives.</summary>
        public const int SulkMs = 5000;

        /// <summary>A poke that interrupts a running clip cross-fades over this long (ms) instead of a cut.</summary>
        public const int CrossFadeMs = 110;

        /// <summary>The clip names in her set (each "poke_" + reaction).</summary>
        public const string Pat = "poke_pat", Face = "poke_face", Laugh = "poke_laugh", Tickle = "poke_tickle",
            Startle = "poke_startle", No = "poke_no", Annoyed = "poke_annoyed";

        /// <summary>Every poke clip; a set missing any of them keeps the random click emote.</summary>
        public static readonly IReadOnlyList<string> Clips = new[] { Pat, Face, Laugh, Tickle, Startle, No, Annoyed };

        /// <summary>
        /// The reaction for a poke at (<paramref name="x"/>, <paramref name="y"/>) in clip pixels on her standing pose: head =
        /// pat, face = face, tummy = laugh, legs and feet = startle; chest, hips and anything off her = null (she keeps doing
        /// what she was doing).
        /// </summary>
        public static string? Zone(double x, double y)
        {
            if (double.IsNaN(x) || double.IsNaN(y) || x < 95 || x > 290 || y < 128 || y > 618) return null;
            if (y < 166) return Pat;
            if (y < 208) return Face;
            if (y < 290) return null;   // chest
            if (y < 350) return Laugh;
            if (y < 408) return null;   // hips
            return Startle;
        }

        /// <summary>
        /// Where her body stands in a baked look's clips: tall boots lift her and a hat can draw her smaller, so a row y
        /// there shows the part of her that the start look, which <see cref="Zone"/> is drawn on, shows at y * K + D.
        /// </summary>
        public readonly record struct Stand(double K, double D)
        {
            /// <summary>Her start look, and a look whose pack says nothing.</summary>
            public static readonly Stand Plain = new(1, 0);

            /// <summary>The start look's point for (<paramref name="x"/>, <paramref name="y"/>) of this look.</summary>
            public (double X, double Y) Map(double x, double y) => (ClipWidth / 2.0 + (x - ClipWidth / 2.0) * K, Math.Min(y * K + D, ClipHeight));   // tall soles still count as her feet

            /// <summary>Reads <c>{k, d}</c>; null when it is missing or makes no sense.</summary>
            public static Stand? Read(Newtonsoft.Json.Linq.JToken? json)
            {
                if (json is not Newtonsoft.Json.Linq.JObject o || !Number(o["k"], out double k) || !Number(o["d"], out double d)) return null;
                return k is >= 0.5 and <= 3 && Math.Abs(d) <= 618 ? new Stand(k, d) : null;
            }

            public string ToJson() => FormattableString.Invariant($"{{\"k\":{K},\"d\":{D}}}");

            private static bool Number(Newtonsoft.Json.Linq.JToken? t, out double v)
            {
                v = 0;
                if (t is not { Type: Newtonsoft.Json.Linq.JTokenType.Float or Newtonsoft.Json.Linq.JTokenType.Integer }) return false;
                v = (double)t;
                return double.IsFinite(v);
            }
        }

        /// <summary>When her laughs play in a reaction (ms from its start): one in laugh, two in tickle, none elsewhere.</summary>
        public static IReadOnlyList<int> LaughTimes(string? clip) => clip switch
        {
            Laugh => new[] { 350 },
            Tickle => new[] { 350, 2300 },
            _ => Array.Empty<int>(),
        };

        /// <summary>The run of pokes: the 5th in a row says no, the 6th turns away and starts a sulk; a second tummy poke in a
        /// run is the tickle. Times are any steady ms clock.</summary>
        public sealed class Ladder
        {
            private int _combo;
            private long _lastPoke = long.MinValue / 4, _sulkUntil = long.MinValue / 4, _reactionAt = long.MinValue / 4;
            private string? _lastZone;

            /// <summary>Pokes in the current run.</summary>
            public int Combo => _combo;

            /// <summary>True while she ignores pokes after the 6th.</summary>
            public bool Sulking(long now) => now < _sulkUntil;

            /// <summary>The reaction for a poke in <paramref name="zone"/> (a <see cref="Zone"/> result) at <paramref name="now"/>,
            /// or null when the poke does nothing: off her or on chest or hips, within <see cref="SettleMs"/> of the last
            /// reaction, or during the sulk.</summary>
            public string? Poke(string? zone, long now)
            {
                if (zone == null) return null;
                if (now - _reactionAt < SettleMs) return null;
                if (now < _sulkUntil) return null;
                _combo = now - _lastPoke < ComboWindowMs ? _combo + 1 : 1;
                _lastPoke = now;
                _reactionAt = now;
                if (_combo >= 6) { _sulkUntil = now + SulkMs; _combo = 0; _lastZone = null; return Annoyed; }
                if (_combo == 5) return No;
                bool again = zone == Laugh && _lastZone == Laugh && _combo > 1;
                _lastZone = zone;
                return again ? Tickle : zone;
            }

            /// <summary>Forgets the run and the sulk (panic, another set).</summary>
            public void Reset()
            {
                _combo = 0; _lastZone = null;
                _lastPoke = _sulkUntil = _reactionAt = long.MinValue / 4;
            }
        }
    }
}
