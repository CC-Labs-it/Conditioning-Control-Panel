using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;

// Moved to CCP.Core on the port line (z747 merge of WPF 7.4.7): Core AppSettings and the Core catalogue
// entry read VrWire and VrCaps, and both heads share the wire words. Namespace kept.
namespace ConditioningControlPanel.Services.Vr
{
    /// <summary>The three things the desktop can send to the headset (API.md, POST /api/vr/intent).</summary>
    public enum VrMode { Drift, Session, Play }

    /// <summary>What the headset reports through its heartbeat (GET /api/vr/headset).</summary>
    public enum VrHeadsetState { None, Idle, Inside }

    /// <summary>The wire words of the VR remote (contract C:/wt-vr-kit/ccp/API.md, routes in cclabs-web).</summary>
    public static class VrWire
    {
        public const string SiteBaseUrl = "https://app.cclabs.app";
#if DEBUG
        /// <summary>DEBUG-only test switch (kit end-to-end run): env CCP_VR_BASE_URL points the desktop's VR
        /// calls (VrRemoteClient, VrIndexService) at the kit's stand-in website. A Release build keeps the const.</summary>
        public static string BaseUrl { get; } = DebugBaseUrl(Environment.GetEnvironmentVariable("CCP_VR_BASE_URL")) ?? SiteBaseUrl;

        /// <summary>Pure: http://127.0.0.1:&lt;port&gt; or any https URL, as scheme + authority with no
        /// trailing slash; null for anything else (the site address then stays).</summary>
        public static string? DebugBaseUrl(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw) || !Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var u)) return null;
            if (!string.IsNullOrEmpty(u.UserInfo) || !string.IsNullOrEmpty(u.Query) || !string.IsNullOrEmpty(u.Fragment)) return null;
            if (u.AbsolutePath != "/") return null;
            var loopback = u.Scheme == Uri.UriSchemeHttp && u.Host == "127.0.0.1" && !u.IsDefaultPort;
            if (!loopback && u.Scheme != Uri.UriSchemeHttps) return null;
            return u.GetLeftPart(UriPartial.Authority);
        }
#else
        public const string BaseUrl = SiteBaseUrl;
#endif
        public const string HeadsetLobbyUrl = "https://app.cclabs.app/vr";
        /// <summary>The panel page's ShowTab key (lane-registered in MainWindow.Vr.cs).</summary>
        public const string PanelTabKey = "vr";

        public const string ShowPlain = "plain";
        public const string ShowDeeper = "deeper";

        public const string Easy = "easy";
        public const string Medium = "medium";
        public const string Hard = "hard";

        public const string StopPanic = "panic";
        public const string StopLockdown = "lockdown";
        public const string StopUser = "user";

        /// <summary>The headset's seven niche presets (dome/presets/table.js PRESET_IDS), default first.</summary>
        public static readonly IReadOnlyList<string> Niches =
            new[] { "trance", "bimbo", "sissy", "drone", "goon", "chastity", "censored" };

        public static readonly IReadOnlyList<string> Difficulties = new[] { Easy, Medium, Hard };

        public static string ModeWord(VrMode mode) => mode switch
        {
            VrMode.Session => "session",
            VrMode.Play => "play",
            _ => "drift",
        };

        public static VrMode? ParseMode(string? word) => (word ?? "").Trim().ToLowerInvariant() switch
        {
            "drift" => VrMode.Drift,
            "session" => VrMode.Session,
            "play" => VrMode.Play,
            _ => null,
        };

        public static string NormalizeShow(string? show) =>
            string.Equals(show, ShowDeeper, StringComparison.OrdinalIgnoreCase) ? ShowDeeper : ShowPlain;

        public static string NormalizeDifficulty(string? d)
        {
            var w = (d ?? "").Trim().ToLowerInvariant();
            return w is Easy or Hard ? w : Medium;
        }

        /// <summary>A niche the headset knows, or null (the headset keeps its own).</summary>
        public static string? NormalizeNiche(string? niche)
        {
            var w = (niche ?? "").Trim().ToLowerInvariant();
            foreach (var n in Niches) if (n == w) return n;
            return null;
        }

        /// <summary>The niche a player who never picked one starts on: the active mod's own, else trance
        /// (the headset's default, CCP Default's words).</summary>
        public static string NicheForMod(string? modId) => (modId ?? "").ToLowerInvariant() switch
        {
            "builtin-bambisleep" => "bimbo",
            "builtin-sissyhypno" => "sissy",
            "drone-mode" => "drone",
            _ => "trance",
        };

        /// <summary>The pairing code as the claim route takes it: case, spaces and dashes forgiven,
        /// 8 symbols from the code alphabet. Null when it cannot be one.</summary>
        public static string? NormalizeCode(string? typed)
        {
            if (string.IsNullOrWhiteSpace(typed)) return null;
            var chars = new List<char>(8);
            foreach (var c in typed.Trim().ToUpperInvariant())
            {
                if (c == ' ' || c == '-' || c == '_') continue;
                if (CodeAlphabet.IndexOf(c) < 0) return null;
                chars.Add(c);
            }
            return chars.Count == 8 ? new string(chars.ToArray()) : null;
        }

        public const string CodeAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
    }

    /// <summary>The address and token of a running bridge, as the intent carries them.</summary>
    public sealed record VrBridgeLink(Uri Url, string Token);

    /// <summary>One send to the headset. <see cref="ToJson"/> is the body of POST /api/vr/intent.</summary>
    public sealed record VrIntent(VrMode Mode, string? Track, string Show, string Difficulty, string? Niche, bool Gentle,
        string? Title = null)
    {
        /// <summary>The home bridge on this PC (BRIEF-BRIDGE), when one runs: the headset reads the player's videos,
        /// pictures, words and stats from it. Additive field "bridge": { "url", "token" }.</summary>
        public VrBridgeLink? Bridge { get; init; }

        public static VrIntent Drift(string? niche, bool gentle) =>
            new(VrMode.Drift, null, VrWire.ShowPlain, VrWire.Medium, niche, gentle);

        public static VrIntent Session(string track, string? show, string? niche, bool gentle, string? title = null) =>
            new(VrMode.Session, track, VrWire.NormalizeShow(show), VrWire.Medium, niche, gentle, title);

        public static VrIntent PlayLevel(string track, string? difficulty, string? niche, bool gentle, string? title = null) =>
            new(VrMode.Play, track, VrWire.ShowPlain, VrWire.NormalizeDifficulty(difficulty), niche, gentle, title);

        /// <summary>The title as the route takes it (API.md: at most 120 characters, no control characters),
        /// or null when nothing is left.</summary>
        public static string? CleanTitle(string? title)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;
            var chars = new System.Text.StringBuilder(title.Length);
            foreach (var c in title) if (!char.IsControl(c)) chars.Append(c);
            var t = chars.ToString().Trim();
            if (t.Length > 120) t = t.Substring(0, 120).TrimEnd();
            return t.Length == 0 ? null : t;
        }

        /// <summary>True when the intent can be sent: a session or a level names a numeric HypnoTube id.</summary>
        public bool IsValid => Mode == VrMode.Drift || IsTrackId(Track);

        public static bool IsTrackId(string? id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 12) return false;
            foreach (var c in id) if (c < '0' || c > '9') return false;
            return true;
        }

        public JObject ToJson()
        {
            var o = new JObject { ["mode"] = VrWire.ModeWord(Mode) };
            if (Mode != VrMode.Drift) o["track"] = Track;
            if (Mode == VrMode.Session) o["show"] = VrWire.NormalizeShow(Show);
            if (Mode == VrMode.Play) o["difficulty"] = VrWire.NormalizeDifficulty(Difficulty);
            // The headset's press-to-enter button names the video (API.md "title", optional).
            if (Mode != VrMode.Drift && CleanTitle(Title) is { } title) o["title"] = title;
            var niche = VrWire.NormalizeNiche(Niche);
            if (niche != null) o["niche"] = niche;
            // Gentle Visuals rides in every intent (owner rule: GENTLE VISUALS asks on every new effect).
            o["gentle"] = Gentle;
            if (Bridge != null)
                o["bridge"] = new JObject { ["url"] = Bridge.Url.AbsoluteUri, ["token"] = Bridge.Token };
            return o;
        }
    }

    /// <summary>The headset as the desktop last heard of it (GET /api/vr/headset).</summary>
    public sealed record VrHeadset(bool Paired, VrHeadsetState State, VrMode? Where, DateTimeOffset? SeenAt)
    {
        public static readonly VrHeadset Unknown = new(false, VrHeadsetState.None, null, null);

        public static VrHeadsetState ParseState(string? word) => (word ?? "").Trim().ToLowerInvariant() switch
        {
            "inside" => VrHeadsetState.Inside,
            "idle" => VrHeadsetState.Idle,
            _ => VrHeadsetState.None,
        };

        /// <summary>Reads the route's answer; anything missing reads as "not paired, not seen".</summary>
        public static VrHeadset Parse(JObject? o)
        {
            if (o == null) return Unknown;
            DateTimeOffset? seen = null;
            var seenText = o["seenAt"]?.Type == JTokenType.Date
                ? o["seenAt"]!.Value<DateTime>().ToString("o", CultureInfo.InvariantCulture)
                : o["seenAt"]?.ToString();
            if (!string.IsNullOrEmpty(seenText)
                && DateTimeOffset.TryParse(seenText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var s))
                seen = s;
            return new VrHeadset(
                o["paired"]?.Type == JTokenType.Boolean && o["paired"]!.Value<bool>(),
                ParseState(o["state"]?.ToString()),
                VrWire.ParseMode(o["where"]?.ToString()),
                seen);
        }
    }

    /// <summary>What a catalogue track offers in the headset (the `vr` object on a catalogue entry).</summary>
    public sealed record VrCaps(bool Session, bool Show, bool Play)
    {
        public bool Any => Session || Play;

        /// <summary>The `vr` field of a catalogue entry; null for null, absent or all-false.</summary>
        public static VrCaps? Parse(JToken? token)
        {
            if (token is not JObject o) return null;
            static bool B(JToken? t) => t?.Type == JTokenType.Boolean && t.Value<bool>();
            var caps = new VrCaps(B(o["session"]), B(o["show"]), B(o["play"]));
            return caps.Any ? caps : null;
        }
    }

    /// <summary>One row of GET /api/vr/index, plus the title the page shows when one is known.</summary>
    public sealed record VrIndexEntry(string Ht, VrCaps Caps, string? Title = null, string? Thumbnail = null);
}
