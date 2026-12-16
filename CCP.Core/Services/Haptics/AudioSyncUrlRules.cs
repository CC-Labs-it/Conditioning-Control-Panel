using System;
using System.Net;
using System.Net.Sockets;

namespace ConditioningControlPanel.Services.Haptics
{
    /// <summary>
    /// Who may ask the app to fetch a video for haptic audio sync, and which addresses that fetch
    /// may reach. PURE, so every rule is unit tested without a network.
    ///
    /// The in-app browser takes an <c>audioSyncVideoDetected</c> message and the app downloads the
    /// URL in it itself. Before this, any page or iframe could post one: the app then fetched any
    /// URL (loopback and LAN included) with no size cap and fed the file to the local decoder and
    /// the toy. Four gates now stand in front of that download:
    /// <list type="bullet">
    /// <item>the SENDER (the page or frame that posted) must be a site the sync script is built
    /// for. The script is injected on HypnoTube pages (MainWindow.Browser.cs NavigationCompleted
    /// and the connect re-arm both match "hypnotube") and by the video takeover, which only
    /// opens HypnoTube and BambiCloud links, so the list is those two sites and their
    /// subdomains, over https;</item>
    /// <item>the VIDEO URL must be https and must not name a local or private host or address
    /// (the host may be any public CDN: HypnoTube serves its files from other hosts);</item>
    /// <item>the resolved ADDRESSES are checked again at connect time
    /// (<see cref="IsBlockedAddress"/>), which also covers redirects and DNS names that point
    /// inward;</item>
    /// <item>the file may not pass <see cref="MaxDownloadBytes"/>.</item>
    /// </list>
    /// </summary>
    public static class AudioSyncUrlRules
    {
        /// <summary>Sites whose pages may send audioSyncVideoDetected. A subdomain of one counts.</summary>
        public static readonly string[] AllowedSenderHosts = { "hypnotube.com", "bambicloud.com" };

        /// <summary>
        /// Largest video the sync will download: 1.5 GB. The whole file is cached in the media temp
        /// folder for the length of the video. A HypnoTube upload is at most 1080p H.264 at a few
        /// Mbit/s, so an hour runs to roughly 1 to 1.4 GB; anything bigger is not a page video.
        /// </summary>
        public const long MaxDownloadBytes = 1536L * 1024 * 1024;

        /// <summary>True when the page or frame URL that posted the message is an allowed site over https.</summary>
        public static bool IsAllowedSender(string? sourceUrl)
        {
            if (string.IsNullOrWhiteSpace(sourceUrl)) return false;
            if (!Uri.TryCreate(sourceUrl.Trim(), UriKind.Absolute, out var uri)) return false;
            if (uri.Scheme != Uri.UriSchemeHttps) return false;
            return IsAllowedSenderHost(uri.IdnHost);
        }

        /// <summary>The host is an allowed site or a subdomain of one. Lookalikes such as
        /// <c>evilhypnotube.com</c> or <c>hypnotube.com.evil.net</c> are not.</summary>
        public static bool IsAllowedSenderHost(string? host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            var h = host.TrimEnd('.').ToLowerInvariant();
            foreach (var allowed in AllowedSenderHosts)
            {
                if (h == allowed || h.EndsWith("." + allowed, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Checks the video URL before any connection: absolute https, a host, no user info, and a
        /// host that is not a local name or a blocked address literal. <paramref name="reason"/> is
        /// a short fixed word for the log (never the URL).
        /// </summary>
        public static bool IsAllowedDownloadUrl(string? url, out string reason)
        {
            reason = "ok";
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            {
                reason = "unparseable";
                return false;
            }
            if (uri.Scheme != Uri.UriSchemeHttps)
            {
                reason = "scheme";
                return false;
            }
            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                reason = "userinfo";
                return false;
            }
            var host = uri.IdnHost;
            if (string.IsNullOrEmpty(host))
            {
                reason = "nohost";
                return false;
            }
            if (IsLocalHostName(host))
            {
                reason = "localname";
                return false;
            }
            if (IPAddress.TryParse(host.Trim('[', ']'), out var literal) && IsBlockedAddress(literal))
            {
                reason = "address";
                return false;
            }
            return true;
        }

        /// <summary>Names that only ever mean this machine or the local network.</summary>
        public static bool IsLocalHostName(string? host)
        {
            if (string.IsNullOrEmpty(host)) return true;
            var h = host.TrimEnd('.').ToLowerInvariant();
            if (h.Length == 0) return true;
            if (h == "localhost" || h.EndsWith(".localhost", StringComparison.Ordinal)) return true;
            if (h.EndsWith(".local", StringComparison.Ordinal)) return true;
            if (h.EndsWith(".internal", StringComparison.Ordinal)) return true;
            if (h.EndsWith(".lan", StringComparison.Ordinal) || h.EndsWith(".home.arpa", StringComparison.Ordinal)) return true;
            // A single label with no dot ("router", "nas") resolves through the local network only.
            if (!h.Contains('.') && !h.Contains(':')) return true;
            return false;
        }

        /// <summary>
        /// True for any address the sync must never connect to: loopback, unspecified, private,
        /// link-local, CGNAT, multicast, reserved and broadcast (IPv4), and loopback, unspecified,
        /// link-local, site-local, unique-local and multicast (IPv6). IPv4 carried inside IPv6
        /// (mapped, 6to4, NAT64) is judged as the IPv4 address.
        /// </summary>
        public static bool IsBlockedAddress(IPAddress? address)
        {
            if (address == null) return true;

            if (address.IsIPv4MappedToIPv6)
                return IsBlockedIPv4(address.MapToIPv4());

            if (address.AddressFamily == AddressFamily.InterNetwork)
                return IsBlockedIPv4(address);

            if (address.AddressFamily != AddressFamily.InterNetworkV6)
                return true;

            if (IPAddress.IPv6Loopback.Equals(address) || IPAddress.IPv6Any.Equals(address)) return true;
            if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast) return true;

            var b = address.GetAddressBytes();
            // fc00::/7 unique local
            if ((b[0] & 0xFE) == 0xFC) return true;
            // 2002::/16 6to4: the next four bytes are an IPv4 address
            if (b[0] == 0x20 && b[1] == 0x02)
                return IsBlockedIPv4(new IPAddress(new[] { b[2], b[3], b[4], b[5] }));
            // 64:ff9b::/96 NAT64: the last four bytes are an IPv4 address
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B
                && b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0 && b[8] == 0 && b[9] == 0 && b[10] == 0 && b[11] == 0)
                return IsBlockedIPv4(new IPAddress(new[] { b[12], b[13], b[14], b[15] }));
            // ::/96 IPv4-compatible (deprecated) and other addresses that start with 80 zero bits
            bool leadingZeros = true;
            for (int i = 0; i < 10; i++) if (b[i] != 0) { leadingZeros = false; break; }
            if (leadingZeros) return true;
            return false;
        }

        private static bool IsBlockedIPv4(IPAddress address)
        {
            var b = address.GetAddressBytes();
            if (b.Length != 4) return true;
            return b[0] == 0                                   // 0.0.0.0/8 this network
                || b[0] == 10                                  // 10/8 private
                || b[0] == 127                                 // loopback
                || (b[0] == 100 && (b[1] & 0xC0) == 64)        // 100.64/10 CGNAT
                || (b[0] == 169 && b[1] == 254)                // link-local
                || (b[0] == 172 && (b[1] & 0xF0) == 16)        // 172.16/12 private
                || (b[0] == 192 && b[1] == 168)                // 192.168/16 private
                || (b[0] == 192 && b[1] == 0 && b[2] == 0)     // 192.0.0/24 protocol assignments
                || (b[0] == 198 && (b[1] & 0xFE) == 18)        // 198.18/15 benchmarking
                || b[0] >= 224;                                // multicast, reserved, broadcast
        }

        /// <summary>
        /// Size decision for the download: refuse when the declared length or the bytes read so far
        /// pass <see cref="MaxDownloadBytes"/>.
        /// </summary>
        public static bool ExceedsSizeCap(long? declaredLength, long bytesSoFar)
            => (declaredLength.HasValue && declaredLength.Value > MaxDownloadBytes)
               || bytesSoFar > MaxDownloadBytes;
    }
}
