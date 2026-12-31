using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CCP.Core.Vr;
using Xunit;

namespace CCP.Core.Tests.Vr
{
    public class VrBridgeRulesTests
    {
        private static readonly IReadOnlyList<string> Site = VrBridgeRules.NormaliseOrigins(null);

        [Fact]
        public void A_token_is_long_url_safe_and_fresh()
        {
            var a = VrBridgeRules.NewToken();
            var b = VrBridgeRules.NewToken();
            Assert.True(a.Length >= 32);
            Assert.Matches("^[A-Za-z0-9_-]+$", a);
            Assert.NotEqual(a, b);
        }

        [Fact]
        public void The_token_comes_from_the_bearer_header_first_then_the_query()
        {
            Assert.Equal("abc", VrBridgeRules.TokenOf("Bearer abc", "zzz"));
            Assert.Equal("zzz", VrBridgeRules.TokenOf(null, "zzz"));
            Assert.Equal("zzz", VrBridgeRules.TokenOf("Basic abc", "zzz"));
            Assert.Null(VrBridgeRules.TokenOf(null, ""));
        }

        [Fact]
        public void Only_the_exact_token_matches()
        {
            Assert.True(VrBridgeRules.TokenMatches("tok-123", "tok-123"));
            Assert.False(VrBridgeRules.TokenMatches("tok-123", "tok-124"));
            Assert.False(VrBridgeRules.TokenMatches("tok-123", "tok-1234"));
            Assert.False(VrBridgeRules.TokenMatches("tok-123", null));
            Assert.False(VrBridgeRules.TokenMatches("tok-123", ""));
            Assert.False(VrBridgeRules.TokenMatches("", ""));
        }

        [Fact]
        public void The_default_origin_is_the_website_and_only_listed_origins_are_echoed()
        {
            Assert.Equal(new[] { "https://app.cclabs.app" }, Site);
            Assert.Equal("https://app.cclabs.app", VrBridgeRules.AllowedOrigin("https://app.cclabs.app", Site));
            Assert.Equal("https://APP.cclabs.app", VrBridgeRules.AllowedOrigin("https://APP.cclabs.app", Site));
            Assert.Null(VrBridgeRules.AllowedOrigin("http://app.cclabs.app", Site));
            Assert.Null(VrBridgeRules.AllowedOrigin("https://app.cclabs.app.evil.com", Site));
            Assert.Null(VrBridgeRules.AllowedOrigin("https://evil.com", Site));
            Assert.Null(VrBridgeRules.AllowedOrigin("null", Site));
            Assert.Null(VrBridgeRules.AllowedOrigin(null, Site));

            var dev = VrBridgeRules.NormaliseOrigins(new[] { "https://192.168.1.204", "https://192.168.1.204:8601/", "not an origin", "https://x/y" });
            Assert.Equal(new[] { "https://192.168.1.204", "https://192.168.1.204:8601" }, dev);
            Assert.NotNull(VrBridgeRules.AllowedOrigin("https://192.168.1.204:8601", dev));
            Assert.Null(VrBridgeRules.AllowedOrigin("https://app.cclabs.app", dev));
        }

        [Fact]
        public void A_preflight_allows_the_pages_headers_and_plain_asked_names_only()
        {
            var h = VrBridgeRules.AllowHeaders("x-dome-host, Range, bad header, a:b");
            Assert.Contains("Authorization", h);
            Assert.Contains("Range", h);
            Assert.Contains("x-dome-host", h);
            Assert.DoesNotContain("bad header", h);
            Assert.DoesNotContain("a:b", h);
            Assert.Equal(1, h.Split(',').Count(x => x.Trim().Equals("range", StringComparison.OrdinalIgnoreCase)));
        }

        [Fact]
        public void The_accept_page_links_back_only_to_an_allowed_https_page()
        {
            Assert.Equal("https://app.cclabs.app/vr/dome?x=1", VrBridgeRules.ReturnUrl("https://app.cclabs.app/vr/dome?x=1", Site)!.AbsoluteUri);
            Assert.Null(VrBridgeRules.ReturnUrl("http://app.cclabs.app/vr/dome", Site));
            Assert.Null(VrBridgeRules.ReturnUrl("https://evil.com/vr/dome", Site));
            Assert.Null(VrBridgeRules.ReturnUrl("https://user@app.cclabs.app/", Site));
            Assert.Null(VrBridgeRules.ReturnUrl("javascript:alert(1)", Site));
            Assert.Null(VrBridgeRules.ReturnUrl("/vr/dome", Site));
            Assert.Null(VrBridgeRules.ReturnUrl(null, Site));
        }

        [Theory]
        [InlineData("https://app.cclabs.app/vr", "https://app.cclabs.app/vr?bridgeok=1")]
        [InlineData("https://app.cclabs.app/vr/dome?cut=1", "https://app.cclabs.app/vr/dome?cut=1&bridgeok=1")]
        [InlineData("https://app.cclabs.app/vr/dome?bridgeok=0&cut=1#play", "https://app.cclabs.app/vr/dome?cut=1&bridgeok=1#play")]
        [InlineData("https://app.cclabs.app:8443/vr?BRIDGEOK=1", "https://app.cclabs.app:8443/vr?bridgeok=1")]
        public void The_return_address_gains_the_bridgeok_marker_once_and_keeps_the_rest(string back, string marked)
            => Assert.Equal(marked, VrBridgeRules.WithBridgeOk(new Uri(back)).AbsoluteUri);

        [Theory]
        [InlineData(null, 1000, (int)VrBridgeRules.RangeKind.Whole, 0, 999)]
        [InlineData("bytes=0-", 1000, (int)VrBridgeRules.RangeKind.Partial, 0, 999)]
        [InlineData("bytes=100-199", 1000, (int)VrBridgeRules.RangeKind.Partial, 100, 199)]
        [InlineData("bytes=900-5000", 1000, (int)VrBridgeRules.RangeKind.Partial, 900, 999)]
        [InlineData("bytes=-100", 1000, (int)VrBridgeRules.RangeKind.Partial, 900, 999)]
        [InlineData("bytes=-5000", 1000, (int)VrBridgeRules.RangeKind.Partial, 0, 999)]
        [InlineData("bytes=1000-", 1000, (int)VrBridgeRules.RangeKind.Unsatisfiable, 0, 999)]
        [InlineData("bytes=-0", 1000, (int)VrBridgeRules.RangeKind.Unsatisfiable, 0, 999)]
        [InlineData("bytes=0-10,20-30", 1000, (int)VrBridgeRules.RangeKind.Whole, 0, 999)]
        [InlineData("bytes=20-10", 1000, (int)VrBridgeRules.RangeKind.Whole, 0, 999)]
        [InlineData("items=0-10", 1000, (int)VrBridgeRules.RangeKind.Whole, 0, 999)]
        [InlineData("bytes=a-b", 1000, (int)VrBridgeRules.RangeKind.Whole, 0, 999)]
        public void Range_reads_one_bytes_range(string? header, long length, int kind, long start, long end)
        {
            Assert.Equal((VrBridgeRules.RangeKind)kind, VrBridgeRules.ParseRange(header, length, out var s, out var e));
            if ((VrBridgeRules.RangeKind)kind != VrBridgeRules.RangeKind.Unsatisfiable) { Assert.Equal(start, s); Assert.Equal(end, e); }
        }

        [Fact]
        public void Only_a_single_bytes_range_is_passed_upstream()
        {
            Assert.Equal("bytes=0-", VrBridgeRules.CleanRange("bytes=0-"));
            Assert.Equal("bytes=-500", VrBridgeRules.CleanRange(" bytes=-500 "));
            Assert.Null(VrBridgeRules.CleanRange("bytes=0-1,5-6"));
            Assert.Null(VrBridgeRules.CleanRange("bytes=0-1\r\nX: y"));
            Assert.Null(VrBridgeRules.CleanRange(null));
        }

        [Fact]
        public void Only_hypnotube_and_its_subdomains_over_https_are_fetched()
        {
            Assert.True(VrBridgeRules.IsAllowedHost("hypnotube.com"));
            Assert.True(VrBridgeRules.IsAllowedHost("media.hypnotube.com"));
            Assert.True(VrBridgeRules.IsAllowedHost("CDN.HypnoTube.com."));
            Assert.False(VrBridgeRules.IsAllowedHost("evilhypnotube.com"));
            Assert.False(VrBridgeRules.IsAllowedHost("hypnotube.com.evil.com"));
            Assert.False(VrBridgeRules.IsAllowedHost(".hypnotube.com"));
            Assert.False(VrBridgeRules.IsAllowedHost(null));

            Assert.True(VrBridgeRules.IsAllowedUpstream(new Uri("https://media.hypnotube.com/v/1.mp4?sig=x")));
            Assert.False(VrBridgeRules.IsAllowedUpstream(new Uri("http://media.hypnotube.com/v/1.mp4")));
            Assert.False(VrBridgeRules.IsAllowedUpstream(new Uri("https://media.hypnotube.com:8443/v/1.mp4")));
            Assert.False(VrBridgeRules.IsAllowedUpstream(new Uri("https://a:b@media.hypnotube.com/v/1.mp4")));
            Assert.False(VrBridgeRules.IsAllowedUpstream(new Uri("https://example.com/v/1.mp4")));
            Assert.False(VrBridgeRules.IsAllowedUpstream(null));
        }

        [Theory]
        [InlineData("103899", "103899")]
        [InlineData(" 52730 ", "52730")]
        [InlineData("https://hypnotube.com/video/some-title-52730.html", "52730")]
        [InlineData("https://hypnotube.com/video/52730/", "52730")]
        [InlineData("https://www.hypnotube.com/video/52730", "52730")]
        [InlineData("https://evil.com/video/some-title-52730.html", null)]
        [InlineData("https://hypnotube.com:444/video/52730", null)]
        [InlineData("https://hypnotube.com/user/52730", null)]
        [InlineData("1234567890", null)]
        [InlineData("../1", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void A_video_id_is_digits_or_read_from_a_hypnotube_page_address(string? raw, string? id)
            => Assert.Equal(id, VrBridgeRules.VideoIdOf(raw));

        [Theory]
        [InlineData("8.8.8.8", false)]
        [InlineData("2606:4700::1111", false)]
        [InlineData("127.0.0.1", true)]
        [InlineData("10.1.2.3", true)]
        [InlineData("172.16.0.1", true)]
        [InlineData("172.31.255.255", true)]
        [InlineData("172.32.0.1", false)]
        [InlineData("192.168.1.204", true)]
        [InlineData("169.254.1.1", true)]
        [InlineData("100.64.0.1", true)]
        [InlineData("0.0.0.0", true)]
        [InlineData("224.0.0.1", true)]
        [InlineData("::1", true)]
        [InlineData("::", true)]
        [InlineData("fe80::1", true)]
        [InlineData("fd00::1", true)]
        [InlineData("::ffff:192.168.1.1", true)]
        [InlineData("::ffff:8.8.8.8", false)]
        [InlineData("2002:c0a8:0101::1", true)]
        [InlineData("64:ff9b::7f00:1", true)]
        public void The_public_address_rule_matches_the_apps(string ip, bool blocked)
            => Assert.Equal(blocked, VrBridgeRules.IsBlockedAddress(IPAddress.Parse(ip)));

        [Theory]
        [InlineData("192.168.1.204", true)]
        [InlineData("10.0.0.5", true)]
        [InlineData("172.20.1.1", true)]
        [InlineData("127.0.0.1", true)]
        [InlineData("::1", true)]
        [InlineData("0.0.0.0", false)]
        [InlineData("::", false)]
        [InlineData("8.8.8.8", false)]
        [InlineData("169.254.3.3", false)]
        [InlineData("100.64.0.1", false)]
        [InlineData("fd00::1", false)]
        public void The_bridge_listens_only_on_a_private_lan_or_loopback_address(string ip, bool ok)
            => Assert.Equal(ok, VrBridgeRules.IsAcceptableBind(IPAddress.Parse(ip)));

        [Fact]
        public void An_own_file_id_is_opaque_stable_per_key_and_names_no_path()
        {
            var key = new byte[32];
            var key2 = Enumerable.Repeat((byte)7, 32).ToArray();
            var path = @"C:\Users\Someone\assets\images\my secret name.jpg";
            var id = VrBridgeRules.OwnId(key, path);
            Assert.Equal(22, id.Length);
            Assert.Matches("^[A-Za-z0-9_-]{22}$", id);
            Assert.Equal(id, VrBridgeRules.OwnId(key, path));
            Assert.NotEqual(id, VrBridgeRules.OwnId(key2, path));
            Assert.NotEqual(id, VrBridgeRules.OwnId(key, path + "x"));
            Assert.DoesNotContain("secret", id);

            Assert.Equal(id, VrBridgeRules.OwnIdOfPath("/__media/own/" + id + ".jpg"));
            Assert.Null(VrBridgeRules.OwnIdOfPath("/__media/own/" + id));
            Assert.Null(VrBridgeRules.OwnIdOfPath("/__media/own/../../x.jpg"));
            Assert.Null(VrBridgeRules.OwnIdOfPath("/__media/own/short.jpg"));
        }

        [Fact]
        public void Own_files_keep_browser_formats_of_their_kind_only()
        {
            Assert.Equal("jpg", VrBridgeRules.OwnExtension("a.JPG", VrOwnKind.Image));
            Assert.Equal("gif", VrBridgeRules.OwnExtension("a.gif", VrOwnKind.Image));
            Assert.Null(VrBridgeRules.OwnExtension("a.mp4", VrOwnKind.Image));
            Assert.Equal("webm", VrBridgeRules.OwnExtension("a.webm", VrOwnKind.Video));
            Assert.Null(VrBridgeRules.OwnExtension("a.wmv", VrOwnKind.Video));
            Assert.Null(VrBridgeRules.OwnExtension("a", VrOwnKind.Video));
            Assert.Equal("video/mp4", VrBridgeRules.ContentType("m4v"));
            Assert.Equal("image/gif", VrBridgeRules.ContentType("gif"));
        }

        [Fact]
        public async Task The_upstream_connect_refuses_a_name_that_points_at_this_pc()
        {
            await Assert.ThrowsAnyAsync<Exception>(async () =>
                await VrBridgeNet.ConnectPublicAsync(new DnsEndPoint("localhost", 443), CancellationToken.None));
            await Assert.ThrowsAnyAsync<Exception>(async () =>
                await VrBridgeNet.ConnectPublicAsync(new DnsEndPoint("192.168.1.1", 443), CancellationToken.None));
        }

        [Fact]
        public void The_lan_addresses_offered_are_private_ipv4_only()
        {
            foreach (var a in VrBridgeNet.LanAddresses()) Assert.True(VrBridgeRules.IsPrivateLanV4(a), a.ToString());
        }

        [Fact]
        public void A_new_certificate_names_every_lan_address_and_holds_its_key()
        {
            var lan = new[] { IPAddress.Parse("192.168.1.204"), IPAddress.Parse("10.0.0.7") };
            using var cert = VrBridgeCert.Load(VrBridgeCert.Create(lan));
            Assert.Equal("CN=Local Media Bridge", cert.Subject);
            Assert.True(cert.HasPrivateKey);
            Assert.True(VrBridgeCert.Covers(cert, lan[0]));
            Assert.True(VrBridgeCert.Covers(cert, lan[1]));
            Assert.False(VrBridgeCert.Covers(cert, IPAddress.Parse("192.168.1.5")));
            Assert.True(cert.NotAfter > DateTime.Now.AddDays(700));
        }
    }
}
