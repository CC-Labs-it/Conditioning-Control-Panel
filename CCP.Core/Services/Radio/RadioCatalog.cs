using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ConditioningControlPanel.Services.Radio
{
    /// <summary>One song on CC Labs Radio. <see cref="LocalPath"/> = shipped with the installer; else <see cref="Url"/> + <see cref="Sha256"/> from radio.json.</summary>
    public sealed record RadioTrack(string Id, string Title, string Playlist, double Duration, string? LocalPath, string? Url, string? Sha256);

    /// <summary>The season block of radio.json: <c>"winter": {"on": true, "from": "2026-12-15", "to": "2027-01-06"}</c>.</summary>
    public sealed record RadioWinter(bool On, DateTime? From, DateTime? To);

    /// <summary>
    /// The radio's track list and playlists (owner 2026-12-01, handoff-1201/WINTER-BRIEF.md). Pure rules, no audio:
    /// wave-1 tracks come from the installed T&amp;C lo-fi list (<c>Resources/web/fuzz/assets/lofi/tracks.js</c>), everything
    /// else from radio.json on the media host (<see cref="Content.MediaHost"/>, Cloudflare R2 since 7.4.3; it was the
    /// GitHub release tag "radio"). A manifest row with the id of a shipped track never replaces the shipped file (the
    /// installed copy is always there and costs nothing), so the T&amp;C 1.0 rows tracks.js lists without an installed mp3
    /// play from their radio.json row and never twice.
    /// </summary>
    public static class RadioCatalog
    {
        public const string Mix = "mix";
        public const string Winter = "winter";

        /// <summary>The lo-fi stations, in the order the list shows them.</summary>
        public static readonly IReadOnlyList<string> Stations = new[] { "bimbo", "sissy", "drone", "trance", "infection", "chastity", "goon", "censored" };

        /// <summary>radio.json on the media host (the one mutable file there, served with a five-minute cache).</summary>
        public const string ManifestUrl = Content.MediaHost.RadioManifest;

        /// <summary>The playlist that fits the active mod (Bambi Sleep -> bimbo, Sissy -> sissy, Drone -> drone, Locked -> chastity,
        /// Infection Control -> infection), else the Mix.</summary>
        public static string AutoFor(string? modId) => modId switch
        {
            Models.BuiltInMods.BambiSleepId => "bimbo",
            Models.BuiltInMods.SissyHypnoId => "sissy",
            Models.BuiltInMods.DronificationId => "drone",
            Models.BuiltInMods.LockedId => "chastity",
            Models.BuiltInMods.InfectionControlId => "infection",
            _ => Mix,
        };

        public static bool IsKnownPlaylist(string? id) => id == Mix || id == Winter || (id != null && Stations.Contains(id));

        /// <summary>The playlist chips in order: during the season Winter comes first; outside it Winter is offered only
        /// when it is the current pick (the radio is year-round, the Christmas list is not).</summary>
        public static IReadOnlyList<string> Order(bool seasonActive, string? current)
        {
            var list = new List<string>();
            if (seasonActive) list.Add(Winter);
            list.Add(Mix);
            list.AddRange(Stations);
            if (!seasonActive && current == Winter) list.Add(Winter);
            return list;
        }

        /// <summary>Tracks of a playlist. Mix = every station track (the Winter songs stay in their own list).</summary>
        public static IReadOnlyList<RadioTrack> ListFor(IEnumerable<RadioTrack> all, string playlist) =>
            playlist == Mix
                ? all.Where(t => t.Playlist != Winter).ToList()
                : all.Where(t => t.Playlist == playlist).ToList();

        /// <summary>The track after <paramref name="currentId"/> in <paramref name="list"/>, wrapping; the first when the current one is not in it.</summary>
        public static RadioTrack? NextIn(IReadOnlyList<RadioTrack> list, string? currentId)
        {
            if (list.Count == 0) return null;
            int i = -1;
            for (int k = 0; k < list.Count; k++) if (list[k].Id == currentId) { i = k; break; }
            return list[(i + 1) % list.Count];
        }

        /// <summary>Parses the installed <c>tracks.js</c> (<c>window.FUZZ_TRACKS = [...];</c>). Only rows whose mp3 exists
        /// under <paramref name="audioDir"/> are kept (a Debug tree with LFS off has none). Never throws.</summary>
        public static List<RadioTrack> ParseTracksJs(string? js, string audioDir, Func<string, bool>? fileExists = null)
        {
            var result = new List<RadioTrack>();
            if (string.IsNullOrEmpty(js)) return result;
            fileExists ??= File.Exists;
            try
            {
                int a = js.IndexOf('['), b = js.LastIndexOf(']');
                if (a < 0 || b <= a) return result;
                using var doc = JsonDocument.Parse(js.Substring(a, b - a + 1));
                foreach (var row in doc.RootElement.EnumerateArray())
                {
                    var id = Str(row, "id");
                    var station = Str(row, "station");
                    if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(station)) continue;
                    var path = Path.Combine(audioDir, id + ".mp3");
                    if (!fileExists(path)) continue;
                    result.Add(new RadioTrack(id, Str(row, "title") ?? id, station, Num(row, "duration"), path, null, null));
                }
            }
            catch (Exception ex) { Serilog.Log.Debug("RadioCatalog.ParseTracksJs: {E}", ex.Message); }
            return result;
        }

        /// <summary>Parses radio.json. Rows need an id, a known playlist and an https url. Never throws.</summary>
        public static (List<RadioTrack> Tracks, RadioWinter? Winter) ParseManifest(string? json)
        {
            var tracks = new List<RadioTrack>();
            RadioWinter? winter = null;
            if (string.IsNullOrWhiteSpace(json)) return (tracks, winter);
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.TryGetProperty("winter", out var w) && w.ValueKind == JsonValueKind.Object)
                {
                    bool on = !w.TryGetProperty("on", out var o) || o.ValueKind != JsonValueKind.False;
                    winter = new RadioWinter(on, Date(Str(w, "from")), Date(Str(w, "to")));
                }
                if (root.TryGetProperty("tracks", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var row in arr.EnumerateArray())
                    {
                        var id = Str(row, "id");
                        var pl = Str(row, "playlist");
                        var url = Str(row, "url");
                        if (string.IsNullOrEmpty(id) || !IsKnownPlaylist(pl) || pl == Mix) continue;
                        if (!SafeId(id)) continue;
                        var hash = Str(row, "sha256");
                        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps
                            || address.UserInfo.Length != 0 || address.Port != 443
                            || !string.Equals(address.IdnHost, new Uri(Content.MediaHost.Base).Host, StringComparison.OrdinalIgnoreCase)
                            || hash is not { Length: 64 } || !hash.All(Uri.IsHexDigit)) continue;
                        tracks.Add(new RadioTrack(id, Str(row, "title") ?? id, pl!, Num(row, "duration"), null, url, hash));
                    }
                }
            }
            catch (Exception ex) { Serilog.Log.Debug("RadioCatalog.ParseManifest: {E}", ex.Message); }
            return (tracks, winter);
        }

        public static bool CanReplaceManifest(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return false;
                if (!root.TryGetProperty("tracks", out var rows))
                    return root.TryGetProperty("winter", out var winter) && winter.ValueKind == JsonValueKind.Object;
                return rows.ValueKind == JsonValueKind.Array &&
                    (rows.GetArrayLength() == 0 || ParseManifest(json).Tracks.Count > 0);
            }
            catch (JsonException) { return false; }
        }

        /// <summary>The T&amp;C season block of radio.json (7.4.10): <c>"tc": { "christmas": "off" }</c> or <c>"on"</c>, exactly.
        /// Anything else (no block, another shape, another value, a broken file) is <see cref="Tc.TcChristmas.Unset"/>.
        /// Read apart from <see cref="ParseManifest"/> so the winter block's reading never changes. Never throws.</summary>
        public static Tc.TcChristmas ParseTcChristmas(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return Tc.TcChristmas.Unset;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return Tc.TcChristmas.Unset;
                if (!root.TryGetProperty("tc", out var tc) || tc.ValueKind != JsonValueKind.Object) return Tc.TcChristmas.Unset;
                return Str(tc, "christmas") switch
                {
                    "off" => Tc.TcChristmas.Off,
                    "on" => Tc.TcChristmas.On,
                    _ => Tc.TcChristmas.Unset,
                };
            }
            catch (Exception ex) { Serilog.Log.Debug("RadioCatalog.ParseTcChristmas: {E}", ex.Message); return Tc.TcChristmas.Unset; }
        }

        /// <summary>Shipped tracks first, then manifest rows whose id is not shipped. Keeps the manifest order.</summary>
        public static List<RadioTrack> Merge(IEnumerable<RadioTrack> shipped, IEnumerable<RadioTrack> remote)
        {
            var list = shipped.ToList();
            var have = new HashSet<string>(list.Select(t => t.Id), StringComparer.OrdinalIgnoreCase);
            foreach (var t in remote) if (have.Add(t.Id)) list.Add(t);
            return list;
        }

        /// <summary>An id is used as a cache file name: lower-case letters, digits and dashes only.</summary>
        public static bool SafeId(string id) =>
            id.Length is > 0 and <= 80 && id.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');

        public static string FormatDuration(double seconds)
        {
            if (seconds <= 0 || double.IsNaN(seconds)) return "";
            var s = (int)Math.Round(seconds);
            return $"{s / 60}:{s % 60:00}";
        }

        private static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static double Num(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : 0;

        private static DateTime? Date(string? s) =>
            DateTime.TryParseExact(s, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var d) ? d : null;
    }
}
