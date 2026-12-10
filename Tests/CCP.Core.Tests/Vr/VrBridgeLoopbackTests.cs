using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CCP.Core.Vr;
using Xunit;

namespace CCP.Core.Tests.Vr
{
    /// <summary>The server over a real loopback HTTPS connection: token, CORS, accept page, own files, words, stats, lifecycle.</summary>
    public sealed class VrBridgeLoopbackTests : VrBridgeTestBase
    {
        // ------------------------------------------------------------------ token, CORS ----------------------------
        [Fact]
        public async Task Hello_answers_the_app_and_its_routes_over_https_with_cors_for_the_site()
        {
            Assert.Equal("https", _bridge.BaseUrl.Scheme);
            Assert.True(_bridge.Token.Length >= 32);
            var (r, j) = await Json("/__bridge/hello");
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal("ccp", j.GetProperty("app").GetString());
            Assert.Equal("9.9.9", j.GetProperty("version").GetString());
            Assert.Contains("/__cut/resolve", j.GetProperty("routes").EnumerateArray().Select(x => x.GetString()));
            Assert.Equal(Site, r.Headers.GetValues("Access-Control-Allow-Origin").Single());
            Assert.Contains("Origin", r.Headers.Vary);
            Assert.Contains("Content-Range", r.Headers.GetValues("Access-Control-Expose-Headers").Single());
            Assert.True(r.Headers.CacheControl!.NoStore);
            Assert.StartsWith("application/json", r.Content.Headers.ContentType!.ToString());
        }

        [Fact]
        public async Task A_missing_or_wrong_token_gets_401_with_no_body_and_the_query_token_works()
        {
            var none = await _client.SendAsync(Get("/__bridge/hello", token: false));
            Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);
            Assert.Empty(await none.Content.ReadAsByteArrayAsync());

            var wrong = Get("/__bridge/hello", token: false);
            wrong.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _bridge.Token + "x");
            Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(wrong)).StatusCode);

            var q = await _client.SendAsync(Get("/__bridge/hello?t=" + Uri.EscapeDataString(_bridge.Token), token: false));
            Assert.Equal(HttpStatusCode.OK, q.StatusCode);
            Assert.True(_bridge.Stats.Unauthorized >= 2);
        }

        [Fact]
        public async Task Another_sites_origin_is_refused_and_gets_no_cors()
        {
            var r = await _client.SendAsync(Get("/__bridge/hello", origin: "https://evil.example"));
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            Assert.False(r.Headers.Contains("Access-Control-Allow-Origin"));
        }

        [Fact]
        public async Task A_preflight_is_204_without_a_token_and_names_the_page_headers()
        {
            var m = new HttpRequestMessage(HttpMethod.Options, "/__cut/media/52730");
            m.Headers.TryAddWithoutValidation("Origin", Site);
            m.Headers.TryAddWithoutValidation("Access-Control-Request-Method", "GET");
            m.Headers.TryAddWithoutValidation("Access-Control-Request-Headers", "authorization, range, x-dome");
            m.Headers.TryAddWithoutValidation("Access-Control-Request-Private-Network", "true");
            var r = await _client.SendAsync(m);
            Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
            Assert.Equal(Site, r.Headers.GetValues("Access-Control-Allow-Origin").Single());
            var allow = r.Headers.GetValues("Access-Control-Allow-Headers").Single();
            Assert.Contains("Authorization", allow);
            Assert.Contains("x-dome", allow);
            Assert.Equal("true", r.Headers.GetValues("Access-Control-Allow-Private-Network").Single());
        }

        [Fact]
        public async Task Other_methods_and_unknown_routes_are_refused()
        {
            var head = new HttpRequestMessage(HttpMethod.Head, "/__bridge/hello");
            head.Headers.Authorization = new("Bearer", _bridge.Token);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, (await _client.SendAsync(head)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await _client.SendAsync(Get("/__dome/pool.json"))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await _client.SendAsync(Get("/__cut/tracks.json"))).StatusCode);
        }

        [Fact]
        public async Task The_accept_page_says_connected_and_links_back_only_to_the_site()
        {
            var back = Uri.EscapeDataString("https://app.cclabs.app/vr/dome?cut=1");
            var r = await _client.SendAsync(Get($"/__bridge/accept?t={_bridge.Token}&return={back}", token: false, origin: null));
            var html = await r.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.StartsWith("text/html", r.Content.Headers.ContentType!.ToString());
            Assert.Contains("The CCP app on this PC is connected", html);
            Assert.Contains("href=\"https://app.cclabs.app/vr/dome?cut=1&amp;bridgeok=1\"", html);
            Assert.DoesNotContain("!", html.Replace("<!DOCTYPE", ""));

            var evil = Uri.EscapeDataString("https://evil.example/");
            var r2 = await _client.SendAsync(Get($"/__bridge/accept?t={_bridge.Token}&return={evil}", token: false, origin: null));
            var evilHtml = await r2.Content.ReadAsStringAsync();
            Assert.DoesNotContain("evil", evilHtml);
            Assert.DoesNotContain("<script", evilHtml);
            Assert.DoesNotContain("http-equiv", evilHtml);
            Assert.Equal(2, _bridge.Stats.Accepts);
        }

        [Fact]
        public async Task The_accept_page_goes_back_by_itself_with_the_bridgeok_marker_under_its_own_nonce()
        {
            var back = Uri.EscapeDataString("https://app.cclabs.app/vr?play=1");
            var r = await _client.SendAsync(Get($"/__bridge/accept?t={_bridge.Token}&return={back}", token: false, origin: null));
            var html = await r.Content.ReadAsStringAsync();
            var csp = r.Headers.GetValues("Content-Security-Policy").Single();

            // The script runs only under the nonce the header names, and nothing else may run.
            var nonce = System.Text.RegularExpressions.Regex.Match(csp, "script-src 'nonce-([A-Za-z0-9_-]+)'").Groups[1].Value;
            Assert.True(nonce.Length >= 32);
            Assert.Contains("default-src 'none'", csp);
            Assert.Contains($"<script nonce=\"{nonce}\">setTimeout(function(){{location.replace(\"https://app.cclabs.app/vr?play=1\\u0026bridgeok=1\")}},1500)</script>", html);
            // The meta refresh backs the script up, and the link stays as the last fallback.
            Assert.Contains("<meta http-equiv=\"refresh\" content=\"3;url=https://app.cclabs.app/vr?play=1&amp;bridgeok=1\">", html);
            Assert.Contains(">Back to the hypnodrome</a>", html);

            // A second visit gets a fresh nonce.
            var r2 = await _client.SendAsync(Get($"/__bridge/accept?t={_bridge.Token}&return={back}", token: false, origin: null));
            Assert.DoesNotContain(nonce, r2.Headers.GetValues("Content-Security-Policy").Single());
        }

        [Fact]
        public void A_return_address_cannot_break_out_of_the_accept_pages_script()
        {
            var html = VrBridge.AcceptHtml(new Uri("https://app.cclabs.app/vr?x=%3C/script%3E%3Cscript%3Ealert(1)%3C/script%3E"), "n0nce");
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<script"));
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "</script>"));
        }

        [Fact]
        public async Task Hello_is_counted_for_the_pcs_checklist()
        {
            Assert.Equal(0, _bridge.Stats.Hellos);
            await Json("/__bridge/hello");
            await _client.SendAsync(Get("/__bridge/hello", token: false));   // refused: not counted
            Assert.Equal(1, _bridge.Stats.Hellos);
        }

        // ------------------------------------------------------------------ own library ----------------------------
        [Fact]
        public async Task The_manifest_lists_own_files_by_id_and_each_is_served_with_range()
        {
            var jpg = _sources.Add("my private picture.jpg", VrOwnKind.Image, 300);
            _sources.Add("clip.mp4", VrOwnKind.Video, 5000);
            _sources.Add("notes.txt", VrOwnKind.Image, 10);
            var (r, j) = await Json("/__media/manifest.json");
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var raw = JsonSerializer.Serialize(j);
            Assert.DoesNotContain("private", raw);
            Assert.DoesNotContain(_dir.Replace("\\", "\\\\"), raw);
            Assert.Equal("mixed", j.GetProperty("web").GetProperty("source").GetString());
            var img = j.GetProperty("images")[0].GetProperty("url").GetString()!;
            var vid = j.GetProperty("videos")[0].GetProperty("url").GetString()!;

            var whole = await _client.SendAsync(Get(img));
            Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
            Assert.Equal(File.ReadAllBytes(jpg), await whole.Content.ReadAsByteArrayAsync());
            Assert.Equal("image/jpeg", whole.Content.Headers.ContentType!.MediaType);

            var part = Get(vid);
            part.Headers.TryAddWithoutValidation("Range", "bytes=4990-");
            var pr = await _client.SendAsync(part);
            Assert.Equal(HttpStatusCode.PartialContent, pr.StatusCode);
            Assert.Equal(10, (await pr.Content.ReadAsByteArrayAsync()).Length);
            Assert.Equal("bytes 4990-4999/5000", pr.Content.Headers.ContentRange!.ToString());

            var past = Get(vid);
            past.Headers.TryAddWithoutValidation("Range", "bytes=5000-");
            var r416 = await _client.SendAsync(past);
            Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, r416.StatusCode);
            Assert.Equal("bytes */5000", r416.Content.Headers.ContentRange!.ToString());

            Assert.Equal(HttpStatusCode.NotFound, (await _client.SendAsync(Get("/__media/own/AAAAAAAAAAAAAAAAAAAAAA.jpg"))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await _client.SendAsync(Get("/__media/own/..%2F..%2Fx.jpg"))).StatusCode);
        }

        [Fact]
        public async Task A_file_unticked_after_the_manifest_is_no_longer_served()
        {
            _sources.Add("a.png", VrOwnKind.Image, 50);
            var (_, j) = await Json("/__media/manifest.json");
            var url = j.GetProperty("images")[0].GetProperty("url").GetString()!;
            _sources.Files.Clear();
            await Json("/__media/manifest.json");
            Assert.Equal(HttpStatusCode.NotFound, (await _client.SendAsync(Get(url))).StatusCode);
        }

        // ------------------------------------------------------------------ words and stats -----------------------
        [Fact]
        public async Task Phrases_and_fyp_stats_are_answered_as_the_dome_kit_does()
        {
            var (r, j) = await Json("/__dome/subliminals.json");
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal(new[] { "good", "deeper" }, j.GetProperty("phrases").EnumerateArray().Select(x => x.GetString()).ToArray());

            Assert.Equal(HttpStatusCode.NotFound, (await _client.SendAsync(Get("/__dome/fyp_stats.json"))).StatusCode);
            _sources.Stats = "{ not json";
            Assert.Equal(HttpStatusCode.NotFound, (await _client.SendAsync(Get("/__dome/fyp_stats.json"))).StatusCode);
            _sources.Stats = "{\"seen\":{\"a\":3}}";
            var (r2, j2) = await Json("/__dome/fyp_stats.json");
            Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
            Assert.Equal(3, j2.GetProperty("seen").GetProperty("a").GetInt32());
        }

        // ------------------------------------------------------------------ the server itself ---------------------
        [Fact]
        public async Task Requests_share_one_kept_alive_connection()
        {
            for (int i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(Get("/__bridge/hello"))).StatusCode);
            Assert.Equal(1, _bridge.Stats.Connections);
            Assert.Equal(5, _bridge.Stats.Requests);
        }

        [Fact]
        public async Task Plain_http_never_gets_an_answer()
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(_bridge.EndPoint);
            var s = tcp.GetStream();
            await s.WriteAsync(Encoding.ASCII.GetBytes("GET /__bridge/hello HTTP/1.1\r\nHost: x\r\n\r\n"));
            var buf = new byte[64];
            int n;
            try { n = await s.ReadAsync(buf).AsTask().WaitAsync(TimeSpan.FromSeconds(15)); } catch (IOException) { n = 0; }
            Assert.False(n > 0 && Encoding.ASCII.GetString(buf, 0, n).StartsWith("HTTP/"));
        }

        [Fact]
        public async Task The_certificate_names_the_address_is_kept_in_the_data_folder_and_reused()
        {
            Assert.True(VrBridgeCert.Covers(_bridge.Certificate, IPAddress.Loopback));
            Assert.True(File.Exists(Path.Combine(_dir, "data", VrBridgeCert.FileName)));
            var first = _bridge.CertificateSha256;
            var tokenBefore = _bridge.Token;
            await _bridge.DisposeAsync();
            _client.Dispose();
            _bridge = await Start(_dir, _sources, _upstream);
            (_client, _handler) = ClientFor(_bridge);
            Assert.Equal(first, _bridge.CertificateSha256);
            Assert.NotEqual(tokenBefore, _bridge.Token);
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(Get("/__bridge/hello"))).StatusCode);
        }

        [Fact]
        public async Task A_taken_port_moves_to_the_next_and_a_stopped_bridge_no_longer_listens()
        {
            var taken = new TcpListener(IPAddress.Loopback, 0);
            taken.Start();
            int port = ((IPEndPoint)taken.LocalEndpoint).Port;
            await using (var other = await Start(Path.Combine(_dir, "two"), _sources, new FakeUpstream(), port))
            {
                Assert.NotEqual(port, other.EndPoint.Port);
                Assert.Equal(other.EndPoint.Port, other.BaseUrl.Port);
            }
            taken.Stop();

            var ep = _bridge.EndPoint;
            await _bridge.DisposeAsync();
            using var tcp = new TcpClient();
            await Assert.ThrowsAnyAsync<SocketException>(() => tcp.ConnectAsync(ep.Address, ep.Port));
            _bridge = await Start(_dir, _sources, _upstream);   // for DisposeAsync
        }

        [Fact]
        public async Task A_public_or_any_address_is_refused_as_the_listening_address()
        {
            foreach (var ip in new[] { IPAddress.Any, IPAddress.Parse("8.8.8.8"), IPAddress.IPv6Any })
                await Assert.ThrowsAsync<ArgumentException>(() => VrBridge.StartAsync(
                    new VrBridgeOptions(Path.Combine(_dir, "bad"), new[] { Site }, 0, ip), _sources, CancellationToken.None));
        }
    }
}
