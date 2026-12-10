using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace CCP.Core.Vr
{
    /// <summary>The bridge's pure decisions: token, CORS, Range, hosts, addresses, ids. No I/O here.</summary>
    internal static class VrBridgeRules
    {
        public const string DefaultOrigin = "https://app.cclabs.app";

        // ---------------------------------------------------------------- token -----------------------------------
        /// <summary>A fresh token: 32 random bytes as url-safe base64, 43 characters.</summary>
        public static string NewToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

        public static string Base64Url(byte[] bytes)
            => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        /// <summary>The token a request carries: <c>Authorization: Bearer x</c> first, else the <c>t</c> query.</summary>
        public static string? TokenOf(string? authorization, string? queryToken)
        {
            if (!string.IsNullOrEmpty(authorization)
                && authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                return authorization.Substring(7).Trim();
            return string.IsNullOrEmpty(queryToken) ? null : queryToken;
        }

        /// <summary>Constant-time comparison; a missing or empty candidate never matches.</summary>
        public static bool TokenMatches(string expected, string? candidate)
        {
            if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(candidate)) return false;
            var a = Encoding.UTF8.GetBytes(expected);
            var b = Encoding.UTF8.GetBytes(candidate);
            return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
        }

        // ---------------------------------------------------------------- CORS ------------------------------------
        /// <summary>The allowed list as normalised origins (scheme://host[:port], lower case, no slash); the default
        /// origin when the list is empty. Entries that are not an http(s) origin are dropped.</summary>
        public static IReadOnlyList<string> NormaliseOrigins(IReadOnlyList<string>? origins)
        {
            var list = new List<string>();
            foreach (var o in origins ?? Array.Empty<string>())
            {
                var n = NormaliseOrigin(o);
                if (n != null && !list.Contains(n)) list.Add(n);
            }
            if (list.Count == 0) list.Add(DefaultOrigin);
            return list;
        }

        public static string? NormaliseOrigin(string? origin)
        {
            if (string.IsNullOrWhiteSpace(origin)) return null;
            if (!Uri.TryCreate(origin.Trim(), UriKind.Absolute, out var u)) return null;
            if (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp) return null;
            if (!string.IsNullOrEmpty(u.UserInfo)) return null;
            if (u.AbsolutePath != "/" || !string.IsNullOrEmpty(u.Query) || !string.IsNullOrEmpty(u.Fragment)) return null;
            return u.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
        }

        /// <summary>The Origin header to echo, or null when it is not on the list.</summary>
        public static string? AllowedOrigin(string? requestOrigin, IReadOnlyList<string> normalisedAllowed)
        {
            var n = NormaliseOrigin(requestOrigin);
            return n != null && normalisedAllowed.Contains(n) ? requestOrigin!.Trim() : null;
        }

        private static readonly Regex HeaderName = new("^[A-Za-z0-9-]{1,64}$", RegexOptions.CultureInvariant);

        /// <summary>The headers a preflight may ask for: the page's own ones plus any plain header names it asked
        /// for (Access-Control-Request-Headers), so a page change never needs a desktop release.</summary>
        public static string AllowHeaders(string? requested)
        {
            var list = new List<string> { "Authorization", "Range", "Content-Type", "Accept" };
            foreach (var raw in (requested ?? "").Split(','))
            {
                var h = raw.Trim();
                if (HeaderName.IsMatch(h) && !list.Exists(x => string.Equals(x, h, StringComparison.OrdinalIgnoreCase)))
                    list.Add(h);
                if (list.Count >= 16) break;
            }
            return string.Join(", ", list);
        }

        /// <summary>The <c>return</c> link of the accept page: an https address whose origin is allowed, else null.</summary>
        public static Uri? ReturnUrl(string? raw, IReadOnlyList<string> normalisedAllowed)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.Length > 2048) return null;
            if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var u)) return null;
            if (u.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(u.UserInfo)) return null;
            var origin = u.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
            return normalisedAllowed.Contains(origin) ? u : null;
        }

        /// <summary>The marker the accept page adds to its return address (lane PCUX and lane HSUX's shared seam): the
        /// headset page sees <c>bridgeok=1</c> in its query and connects on its own.</summary>
        public const string BridgeOkParam = "bridgeok";

        /// <summary>The return address with <c>bridgeok=1</c> in its query: any earlier bridgeok pair is replaced, every
        /// other pair and the fragment are kept as they were.</summary>
        public static Uri WithBridgeOk(Uri back)
        {
            var b = new UriBuilder(back);
            var kept = new List<string>();
            foreach (var pair in b.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                var name = eq < 0 ? pair : pair.Substring(0, eq);
                if (!string.Equals(name, BridgeOkParam, StringComparison.OrdinalIgnoreCase)) kept.Add(pair);
            }
            kept.Add(BridgeOkParam + "=1");
            b.Query = string.Join("&", kept);
            if (b.Uri.IsDefaultPort) b.Port = -1;
            return b.Uri;
        }

        // ---------------------------------------------------------------- Range -----------------------------------
        public enum RangeKind { Whole, Partial, Unsatisfiable }

        /// <summary>One <c>bytes=</c> range against a known length. Anything unreadable or a multi-range means the
        /// whole file (as browsers expect); a readable range past the end is unsatisfiable (416).</summary>
        public static RangeKind ParseRange(string? header, long length, out long start, out long end)
        {
            start = 0; end = length - 1;
            var s = (header ?? "").Trim();
            if (!s.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return RangeKind.Whole;
            var spec = s.Substring(6).Trim();
            if (spec.Contains(',')) return RangeKind.Whole;
            int dash = spec.IndexOf('-');
            if (dash < 0) return RangeKind.Whole;
            var a = spec.Substring(0, dash).Trim();
            var b = spec.Substring(dash + 1).Trim();
            if (a.Length == 0)
            {
                if (!long.TryParse(b, System.Globalization.NumberStyles.None, null, out var suffix)) return RangeKind.Whole;
                if (suffix == 0 || length == 0) return RangeKind.Unsatisfiable;
                start = Math.Max(0, length - suffix);
                end = length - 1;
                return RangeKind.Partial;
            }
            if (!long.TryParse(a, System.Globalization.NumberStyles.None, null, out var from)) return RangeKind.Whole;
            long to = length - 1;
            if (b.Length > 0)
            {
                if (!long.TryParse(b, System.Globalization.NumberStyles.None, null, out to)) return RangeKind.Whole;
                if (to < from) return RangeKind.Whole;
            }
            if (from >= length) return RangeKind.Unsatisfiable;
            start = from;
            end = Math.Min(to, length - 1);
            return RangeKind.Partial;
        }

        private static readonly Regex PassRange = new(@"^bytes=(\d{1,18}-\d{0,18}|-\d{1,18})$", RegexOptions.CultureInvariant);

        /// <summary>serve-cut's cleanRange: a single bytes range is passed upstream as is, anything else is dropped.</summary>
        public static string? CleanRange(string? header)
        {
            var s = (header ?? "").Trim();
            return PassRange.IsMatch(s) ? s : null;
        }

        // ---------------------------------------------------------------- HypnoTube -------------------------------
        /// <summary>hypnotube.com and its subdomains only.</summary>
        public static bool IsAllowedHost(string? host)
        {
            var h = (host ?? "").Trim().TrimEnd('.').ToLowerInvariant();
            return h == "hypnotube.com" || (h.EndsWith(".hypnotube.com", StringComparison.Ordinal) && h.Length > 14);
        }

        /// <summary>An address the pass-through may fetch: https, an allowed host, default port, no user info.</summary>
        public static bool IsAllowedUpstream(Uri? u)
            => u != null && u.IsAbsoluteUri && u.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(u.UserInfo)
               && u.IsDefaultPort && IsAllowedHost(u.Host);

        /// <summary>Lane POSTER: a catalogue thumbnail the app handed over may be fetched when it is https on the default
        /// port, with no user info, on a host NAME (never an address literal); the connect rule still refuses any host that
        /// resolves to a private address.</summary>
        public static bool IsAllowedPosterUrl(Uri? u)
            => u != null && u.IsAbsoluteUri && u.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(u.UserInfo)
               && u.IsDefaultPort && Uri.CheckHostName(u.IdnHost) == UriHostNameType.Dns && u.IdnHost.Contains('.');

        /// <summary>A redirect from a catalogue thumbnail is followed only on the thumbnail's own host.</summary>
        public static bool IsSamePosterHost(Uri? u, string host)
            => IsAllowedPosterUrl(u) && string.Equals(u!.IdnHost.TrimEnd('.'), host.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);

        private static readonly Regex BareId = new(@"^\d{1,9}$", RegexOptions.CultureInvariant);
        private static readonly Regex PatternA = new(@"^/video/(\d{1,9})(?:[/.\-]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex PatternB = new(@"^/video/.+-(\d{1,9})\.html$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>serve-cut's htTarget, id only: a bare id, or a HypnoTube page address in either shape; else null.</summary>
        public static string? VideoIdOf(string? raw)
        {
            var s = (raw ?? "").Trim();
            if (BareId.IsMatch(s)) return s;
            if (!Uri.TryCreate(s, UriKind.Absolute, out var u)) return null;
            if (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp) return null;
            if (!string.IsNullOrEmpty(u.UserInfo) || !u.IsDefaultPort || !IsAllowedHost(u.Host)) return null;
            var m = PatternB.Match(u.AbsolutePath);
            if (m.Success) return m.Groups[1].Value;
            m = PatternA.Match(u.AbsolutePath);
            return m.Success ? m.Groups[1].Value : null;
        }

        // ---------------------------------------------------------------- addresses -------------------------------
        /// <summary>The app's AudioSyncUrlRules.IsBlockedAddress, copied (Core cannot reach the app): true for any
        /// address that is not public. IPv4 carried inside IPv6 is judged as the IPv4 address.</summary>
        public static bool IsBlockedAddress(IPAddress? address)
        {
            if (address == null) return true;
            if (address.IsIPv4MappedToIPv6) return IsBlockedIPv4(address.MapToIPv4());
            if (address.AddressFamily == AddressFamily.InterNetwork) return IsBlockedIPv4(address);
            if (address.AddressFamily != AddressFamily.InterNetworkV6) return true;
            if (IPAddress.IPv6Loopback.Equals(address) || IPAddress.IPv6Any.Equals(address)) return true;
            if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast) return true;
            var b = address.GetAddressBytes();
            if ((b[0] & 0xFE) == 0xFC) return true;                                   // fc00::/7
            if (b[0] == 0x20 && b[1] == 0x02) return IsBlockedIPv4(new IPAddress(new[] { b[2], b[3], b[4], b[5] }));
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B
                && b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0 && b[8] == 0 && b[9] == 0 && b[10] == 0 && b[11] == 0)
                return IsBlockedIPv4(new IPAddress(new[] { b[12], b[13], b[14], b[15] }));
            for (int i = 0; i < 10; i++) if (b[i] != 0) return false;
            return true;
        }

        private static bool IsBlockedIPv4(IPAddress address)
        {
            var b = address.GetAddressBytes();
            if (b.Length != 4) return true;
            return b[0] == 0 || b[0] == 10 || b[0] == 127
                || (b[0] == 100 && (b[1] & 0xC0) == 64)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 172 && (b[1] & 0xF0) == 16)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 192 && b[1] == 0 && b[2] == 0)
                || (b[0] == 198 && (b[1] & 0xFE) == 18)
                || b[0] >= 224;
        }

        /// <summary>10/8, 172.16/12 or 192.168/16: a home LAN address the headset can reach.</summary>
        public static bool IsPrivateLanV4(IPAddress? a)
        {
            if (a == null || a.AddressFamily != AddressFamily.InterNetwork) return false;
            var b = a.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && (b[1] & 0xF0) == 16) || (b[0] == 192 && b[1] == 168);
        }

        /// <summary>An address the bridge may listen on: a private LAN IPv4 or loopback. Never Any, never public.</summary>
        public static bool IsAcceptableBind(IPAddress? a)
            => a != null && (IsPrivateLanV4(a) || IPAddress.IsLoopback(a));

        // ---------------------------------------------------------------- own files -------------------------------
        public const long MaxImageBytes = 50L * 1024 * 1024;   // DtrhAssetManifest / serve-dtrh caps
        public const long MaxVideoBytes = 500L * 1024 * 1024;
        public const int MaxEntries = 5000;

        /// <summary>The browser-decodable extension of an own file for its kind (lower case, no dot), else null.</summary>
        public static string? OwnExtension(string fullPath, VrOwnKind kind)
        {
            var ext = Path.GetExtension(fullPath ?? "").TrimStart('.').ToLowerInvariant();
            return kind switch
            {
                VrOwnKind.Image when ext is "jpg" or "jpeg" or "png" or "webp" or "gif" => ext,
                VrOwnKind.Video when ext is "mp4" or "webm" or "m4v" => ext,
                _ => null,
            };
        }

        public static string ContentType(string ext) => ext switch
        {
            "jpg" or "jpeg" => "image/jpeg",
            "png" => "image/png",
            "webp" => "image/webp",
            "gif" => "image/gif",
            "mp4" or "m4v" => "video/mp4",
            "webm" => "video/webm",
            _ => "application/octet-stream",
        };

        /// <summary>An opaque id for an own file: a keyed hash of its full path (the key is fresh per bridge start),
        /// 22 url-safe characters, so no path or file name ever leaves the PC.</summary>
        public static string OwnId(byte[] key, string fullPath)
        {
            var mac = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(fullPath ?? ""));
            return Base64Url(mac.AsSpan(0, 16).ToArray());
        }

        private static readonly Regex OwnPathRx = new(@"^/__media/own/([A-Za-z0-9_-]{22})\.([a-z0-9]{2,4})$", RegexOptions.CultureInvariant);

        /// <summary>The id of a <c>/__media/own/&lt;id&gt;.&lt;ext&gt;</c> path, else null.</summary>
        public static string? OwnIdOfPath(string path)
        {
            var m = OwnPathRx.Match(path ?? "");
            return m.Success ? m.Groups[1].Value : null;
        }
    }
}
