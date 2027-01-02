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
    /// <summary>The HypnoTube routes over loopback HTTPS: resolve through the host, the held address, the pass-through rules.</summary>
    public sealed class VrBridgeCutTests : VrBridgeTestBase
    {
        // ------------------------------------------------------------------ HypnoTube -----------------------------
        [Fact]
        public async Task Resolve_answers_serve_cuts_shape_with_the_bridges_own_paths()
        {
            var (r, j) = await Json("/__cut/resolve?id=52730");
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal("52730", j.GetProperty("id").GetString());
            Assert.Equal("A title", j.GetProperty("title").GetString());
            Assert.Equal(612.5, j.GetProperty("duration").GetDouble());
            Assert.Equal(1920, j.GetProperty("width").GetInt32());
            Assert.Equal(1080, j.GetProperty("height").GetInt32());
            Assert.Equal("1080p", j.GetProperty("label").GetString());
            Assert.Equal("/__cut/poster/52730", j.GetProperty("poster").GetString());
            Assert.Equal("/__cut/media/52730", j.GetProperty("media").GetString());
            Assert.Equal("https://hypnotube.com/video/a-52730.html", j.GetProperty("pageUrl").GetString());

            var (r2, _) = await Json("/__cut/resolve?u=" + Uri.EscapeDataString("https://hypnotube.com/video/a-title-52730.html"));
            Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await _client.SendAsync(Get("/__cut/resolve?id=../etc"))).StatusCode);
            Assert.Equal(new[] { "52730", "52730" }, _sources.Resolved.ToArray());
        }

        [Fact]
        public async Task A_host_answer_off_hypnotube_or_none_is_a_failed_resolve()
        {
            _sources.MediaFor = _ => new Uri("https://evil.example/v.mp4");
            Assert.Equal(HttpStatusCode.BadGateway, (await _client.SendAsync(Get("/__cut/resolve?id=1"))).StatusCode);
            _sources.MediaFor = _ => null;
            Assert.Equal(HttpStatusCode.BadGateway, (await _client.SendAsync(Get("/__cut/resolve?id=2"))).StatusCode);
            Assert.Equal(2, _bridge.Stats.ResolveFailures);
        }

        [Fact]
        public async Task A_resolve_made_ahead_at_send_time_answers_the_headsets_first_resolve_without_a_second_page_read()
        {
            Assert.True(await _bridge.ResolveAheadAsync("52730"));
            Assert.Single(_sources.Resolved);

            var (r, j) = await Json("/__cut/resolve?id=52730");
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal("/__cut/media/52730", j.GetProperty("media").GetString());
            Assert.Single(_sources.Resolved);          // the held page read answered the headset at once

            await _client.SendAsync(Get("/__cut/resolve?id=52730"));
            Assert.Equal(2, _sources.Resolved.Count);  // taken once: a later resolve reads the page again, as before

            Assert.False(await _bridge.ResolveAheadAsync("not-an-id"));
            _sources.MediaFor = _ => null;
            Assert.False(await _bridge.ResolveAheadAsync("9"));
        }

        [Fact]
        public async Task Media_passes_through_with_range_no_referrer_and_the_apps_user_agent()
        {
            await _client.SendAsync(Get("/__cut/resolve?id=52730"));
            var m = Get("/__cut/media/52730");
            m.Headers.TryAddWithoutValidation("Range", "bytes=10-19");
            m.Headers.Referrer = new Uri("https://app.cclabs.app/vr/dome");
            var r = await _client.SendAsync(m);
            Assert.Equal(HttpStatusCode.PartialContent, r.StatusCode);
            Assert.Equal(Enumerable.Range(10, 10).Select(i => (byte)i).ToArray(), await r.Content.ReadAsByteArrayAsync());
            Assert.Equal("bytes 10-19/1000", r.Content.Headers.ContentRange!.ToString());
            Assert.Equal(Site, r.Headers.GetValues("Access-Control-Allow-Origin").Single());

            var sent = _upstream.Requests.Last();
            Assert.Equal("media.hypnotube.com", sent.Host);
            Assert.Equal("bytes=10-19", sent.Range);
            Assert.Null(sent.Referrer);
            Assert.StartsWith("ConditioningControlPanel/", sent.UserAgent);
            Assert.Equal(10, _bridge.Stats.MediaBytes);
            Assert.Single(_sources.Resolved);   // the held answer served the media, no second page open
        }

        [Fact]
        public async Task Media_never_resolved_opens_the_page_first()
        {
            var r = await _client.SendAsync(Get("/__cut/media/778"));
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal("media.hypnotube.com", _upstream.Requests.Last().Host);
            Assert.Equal(new[] { "778" }, _sources.Resolved.ToArray());
        }

        // ------------------------------------------------------------------ posters (lane POSTER) -----------------
        [Fact]
        public async Task A_poster_is_the_catalogue_thumbnail_and_never_opens_a_page()
        {
            var r = await _client.SendAsync(Get("/__cut/poster/777"));
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal("image/jpeg", r.Content.Headers.ContentType!.MediaType);
            Assert.Equal(1000, (await r.Content.ReadAsByteArrayAsync()).Length);
            Assert.Equal(Site, r.Headers.GetValues("Access-Control-Allow-Origin").Single());
            var sent = _upstream.Requests.Single();
            Assert.Equal("thumbs.catalogue.example", sent.Host);
            Assert.Null(sent.Referrer);
            Assert.StartsWith("ConditioningControlPanel/", sent.UserAgent);
            Assert.Empty(_sources.Resolved);
            Assert.Equal(0, _bridge.Stats.Resolves);
            Assert.Equal(1, _bridge.Stats.PosterFetches);
        }

        [Fact]
        public async Task A_page_of_posters_is_one_fetch_each_and_never_a_resolve_and_a_second_look_comes_from_memory()
        {
            var ids = Enumerable.Range(1000, 24).Select(i => i.ToString()).ToArray();
            var first = await Task.WhenAll(ids.Select(id => _client.SendAsync(Get("/__cut/poster/" + id))));
            Assert.All(first, x => Assert.Equal(HttpStatusCode.OK, x.StatusCode));
            Assert.Equal(24, _upstream.Requests.Count);
            Assert.Empty(_sources.Resolved);

            var again = await Task.WhenAll(ids.Concat(ids).Select(id => _client.SendAsync(Get("/__cut/poster/" + id))));
            Assert.All(again, x => Assert.Equal(HttpStatusCode.OK, x.StatusCode));
            Assert.Equal(24, _upstream.Requests.Count);   // all from memory
            Assert.Empty(_sources.Resolved);
            Assert.Equal(72, _bridge.Stats.PosterRequests);
            Assert.Equal(24, _bridge.Stats.PosterFetches);
            foreach (var response in first.Concat(again))
                Assert.Equal(1000, (await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken)).Length);

            // The client can finish reading before the bridge counts the bytes after FlushAsync.
            const long expectedBytes = 72 * 1000;
            for (var i = 0; i < 300 && _bridge.Stats.PosterBytes < expectedBytes; i++)
                await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.Equal(expectedBytes, _bridge.Stats.PosterBytes);
        }

        [Fact]
        public async Task No_thumbnail_is_a_404_without_a_page_or_a_fetch()
        {
            _sources.PosterFor = _ => null;
            var r = await _client.SendAsync(Get("/__cut/poster/4040"));
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
            Assert.Empty(_sources.Resolved);
            Assert.Empty(_upstream.Requests);
            Assert.Equal(new[] { "4040" }, _sources.PosterAsked.ToArray());
        }

        [Fact]
        public async Task The_playing_videos_poster_may_come_from_its_held_page_read_without_a_second_read()
        {
            _sources.PosterFor = _ => null;
            Assert.Equal(HttpStatusCode.OK, (await Json("/__cut/resolve?id=5150")).R.StatusCode);
            var r = await _client.SendAsync(Get("/__cut/poster/5150"));
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal("cdn.hypnotube.com", _upstream.Requests.Last().Host);
            Assert.Equal(new[] { "5150" }, _sources.Resolved.ToArray());
        }

        [Fact]
        public async Task A_bad_thumbnail_address_or_a_redirect_off_its_host_is_never_fetched()
        {
            foreach (var bad in new[] { "http://thumbs.catalogue.example/a.jpg", "https://user@thumbs.catalogue.example/a.jpg",
                                        "https://thumbs.catalogue.example:8443/a.jpg", "https://192.168.1.10/a.jpg", "https://localhost/a.jpg" })
            {
                _sources.PosterFor = _ => new Uri(bad);
                var r = await _client.SendAsync(Get("/__cut/poster/" + (6000 + bad.Length)));
                Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
            }
            Assert.Empty(_upstream.Requests);

            _sources.PosterFor = id => new Uri($"https://thumbs.catalogue.example/t/{id}.jpg");
            _upstream.PosterRedirectTo = new Uri("https://evil.example/x.jpg");
            Assert.Equal(HttpStatusCode.BadGateway, (await _client.SendAsync(Get("/__cut/poster/7001"))).StatusCode);
            Assert.DoesNotContain(_upstream.Requests, x => x.Host == "evil.example");

            _upstream.PosterRedirectTo = null;
            _upstream.PosterStatus = HttpStatusCode.Forbidden;
            Assert.Equal(HttpStatusCode.BadGateway, (await _client.SendAsync(Get("/__cut/poster/7002"))).StatusCode);
            Assert.Empty(_sources.Resolved);   // a refused thumbnail never falls back to opening the page
        }

        [Fact]
        public async Task Posters_in_memory_stay_under_the_cap()
        {
            for (int i = 0; i < VrBridge.PosterKeep + 6; i++)
                Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(Get("/__cut/poster/" + (8000 + i)))).StatusCode);
            Assert.Equal(VrBridge.PosterKeep, _bridge.PostersKept);
            var before = _upstream.Requests.Count;
            Assert.Equal(HttpStatusCode.OK, (await _client.SendAsync(Get("/__cut/poster/8000"))).StatusCode);   // the oldest went
            Assert.Equal(before + 1, _upstream.Requests.Count);
        }

        [Fact]
        public async Task A_host_that_does_not_answer_the_poster_lookup_has_no_posters_and_opens_no_page()
        {
            var dir = Path.Combine(_dir, "old");
            var old = new OldSources();
            var up = new FakeUpstream();
            await using var bridge = await Start(dir, old, up);
            var (client, _) = ClientFor(bridge);
            using (client)
            {
                var m = new HttpRequestMessage(HttpMethod.Get, "/__cut/poster/123");
                m.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bridge.Token);
                Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(m)).StatusCode);
            }
            Assert.Empty(old.Resolved);
            Assert.Empty(up.Requests);
        }

        [Fact]
        public async Task An_expired_link_resolves_the_page_once_more()
        {
            _upstream.ForbidFirst = true;
            var r = await _client.SendAsync(Get("/__cut/media/4242"));
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal(2, _sources.Resolved.Count);
            Assert.Equal(1, _bridge.Stats.UpstreamRetries);
        }

        [Fact]
        public async Task A_redirect_off_hypnotube_is_never_followed()
        {
            _upstream.RedirectTo = new Uri("https://evil.example/x.mp4");
            var r = await _client.SendAsync(Get("/__cut/media/31"));
            Assert.Equal(HttpStatusCode.BadGateway, r.StatusCode);
            Assert.DoesNotContain(_upstream.Requests, x => x.Host == "evil.example");

            _upstream.RedirectTo = new Uri("https://media2.hypnotube.com/v.mp4");
            var r2 = await _client.SendAsync(Get("/__cut/media/32"));
            Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
            Assert.Contains(_upstream.Requests, x => x.Host == "media2.hypnotube.com");
        }
    }
}
