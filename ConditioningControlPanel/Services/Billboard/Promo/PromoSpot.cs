using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ConditioningControlPanel.Services.Announcements;

namespace ConditioningControlPanel.Services.Billboard.Promo
{
    /// <summary>
    /// The one partner offer in <c>promo.json</c>, once it has passed every limit in
    /// <see cref="PromoSpotRules"/>. The same file feeds the block on cclabs.app, so one edit
    /// changes both and neither needs a release.
    /// </summary>
    public sealed record PromoSpot(
        string Id,
        string Title,
        string Line,
        Uri? Image,
        string? Code,
        Uri Link,
        string Accent,
        DateTimeOffset Start,
        DateTimeOffset End)
    {
        /// <summary>The offer runs from its start up to, not including, its end.</summary>
        public bool IsLive(DateTimeOffset now) => Start <= now && now < End;
    }

    /// <summary>
    /// Reads <c>promo.json</c>. Pure: no WPF, no I/O. Shape:
    /// <code>
    /// { "promo": { "id": "partner-2026-12", "title": "...", "line": "...",
    ///   "image": "https://cclabs.app/promo/x.webp", "code": "CODE", "link": "https://www.lovense.com/...",
    ///   "accent": "#ff4fa8", "start": "2026-12-20T00:00:00Z", "end": "2026-12-27T00:00:00Z" } }
    /// </code>
    /// <c>image</c>, <c>line</c>, <c>code</c> and <c>accent</c> may be left out. <c>{ "promo": null }</c>
    /// is the resting state: nothing shows. A field that breaks a limit drops the whole offer.
    /// </summary>
    public static class PromoSpotRules
    {
        public const int MaxTitle = 40;
        public const int MaxLine = 90;

        /// <summary>
        /// Where the button may lead. A partner that is not listed needs no release either: point
        /// the link at a cclabs.app address that redirects to the partner.
        /// </summary>
        public static readonly IReadOnlyList<string> LinkHosts = new[]
        {
            "cclabs.app", "app.cclabs.app", "www.patreon.com", "patreon.com", "www.lovense.com", "lovense.com",
        };

        private static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9-]{0,39}$", RegexOptions.CultureInvariant);
        private static readonly Regex CodePattern = new("^[A-Za-z0-9-]{3,20}$", RegexOptions.CultureInvariant);

        /// <summary>The offer in the file, or null when there is none or it cannot be trusted.</summary>
        public static PromoSpot? Parse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
                if (!doc.RootElement.TryGetProperty("promo", out var p) || p.ValueKind != JsonValueKind.Object) return null;

                var id = Str(p, "id");
                if (id == null || !IdPattern.IsMatch(id)) return null;

                var title = Str(p, "title")?.Trim();
                if (string.IsNullOrEmpty(title) || !IsPlain(title, MaxTitle)) return null;
                var line = Str(p, "line")?.Trim() ?? string.Empty;
                if (!IsPlain(line, MaxLine)) return null;

                var code = Str(p, "code");
                if (string.IsNullOrEmpty(code)) code = null;
                else if (!CodePattern.IsMatch(code)) return null;

                var link = PromoCardRules.SafeHttps(Str(p, "link"), LinkHosts);
                if (link == null) return null;

                // Pictures come from our own hosts only, so a card on screen tells no partner who is looking.
                Uri? image = null;
                var rawImage = Str(p, "image");
                if (!string.IsNullOrEmpty(rawImage))
                {
                    image = PromoCardRules.SafeHttps(rawImage, PromoCardRules.StickerHosts);
                    if (image == null) return null;
                }

                if (!TryTime(p, "start", out var start) || !TryTime(p, "end", out var end) || end <= start) return null;

                return new PromoSpot(id, title, line, image, code, link, DashboardBillboard.Accent(Str(p, "accent")), start, end);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static bool TryTime(JsonElement o, string name, out DateTimeOffset at) =>
            DateTimeOffset.TryParse(Str(o, name), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out at);

        private static string? Str(JsonElement o, string name) =>
            o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static bool IsPlain(string s, int max)
        {
            if (s.Length > max) return false;
            foreach (var c in s) if (char.IsControl(c)) return false;
            return true;
        }
    }
}
