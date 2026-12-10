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
    /// <summary>A real HTTPS bridge on 127.0.0.1 per test, with stand-in sources and a stand-in upstream (no network).</summary>
    public abstract class VrBridgeTestBase : IAsyncLifetime
    {
        protected const string Site = "https://app.cclabs.app";
        protected readonly string _dir = Path.Combine(Path.GetTempPath(), "ccp-vrbridge-tests", Guid.NewGuid().ToString("N"));
        protected readonly FakeSources _sources = new();
        protected readonly FakeUpstream _upstream = new();
        protected VrBridge _bridge = null!;
        protected HttpClient _client = null!;
        protected SocketsHttpHandler _handler = null!;

        public async ValueTask InitializeAsync()
        {
            Directory.CreateDirectory(Path.Combine(_dir, "assets"));
            _sources.Dir = Path.Combine(_dir, "assets");
            _bridge = await Start(_dir, _sources, _upstream);
            (_client, _handler) = ClientFor(_bridge);
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _bridge.DisposeAsync();
            try { Directory.Delete(_dir, true); } catch { }
        }

        internal static Task<VrBridge> Start(string dir, IVrBridgeSources sources, HttpMessageHandler upstream, int port = 0)
            => VrBridge.StartAsync(new VrBridgeOptions(Path.Combine(dir, "data"), new[] { Site }, port, IPAddress.Loopback,
                                                       "ConditioningControlPanel/0.0.0-test (+https://cclabs.app)", "9.9.9"),
                                   sources, CancellationToken.None, upstream);

        internal static (HttpClient, SocketsHttpHandler) ClientFor(VrBridge bridge)
        {
            var handler = new SocketsHttpHandler { UseProxy = false };
            handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, _) =>
                cert != null && Convert.ToHexString(SHA256.HashData(cert.GetRawCertData())) == bridge.CertificateSha256;
            return (new HttpClient(handler) { BaseAddress = bridge.BaseUrl, Timeout = TimeSpan.FromSeconds(30) }, handler);
        }

        protected HttpRequestMessage Get(string path, bool token = true, string? origin = Site)
        {
            var m = new HttpRequestMessage(HttpMethod.Get, path);
            if (token) m.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _bridge.Token);
            if (origin != null) m.Headers.TryAddWithoutValidation("Origin", origin);
            return m;
        }

        protected async Task<(HttpResponseMessage R, JsonElement J)> Json(string path)
        {
            var r = await _client.SendAsync(Get(path));
            var text = await r.Content.ReadAsStringAsync();
            return (r, JsonDocument.Parse(text).RootElement);
        }

        // ------------------------------------------------------------------ stand-ins -----------------------------
        protected sealed class FakeSources : IVrBridgeSources
        {
            public string Dir = "";
            public readonly List<VrOwnFile> Files = new();
            public readonly ConcurrentQueue<string> Resolved = new();
            public Func<string, Uri?> MediaFor = id => new Uri($"https://media.hypnotube.com/videos/{id}.mp4?sig=abc");
            /// <summary>Lane POSTER: the catalogue thumbnail the app knows (CCP's own storage, never a HypnoTube page).</summary>
            public Func<string, Uri?> PosterFor = id => new Uri($"https://thumbs.catalogue.example/enhancements/thumbnails/{id}.jpg");
            public readonly ConcurrentQueue<string> PosterAsked = new();
            public string? Stats;

            public string Add(string name, VrOwnKind kind, int bytes)
            {
                var p = Path.Combine(Dir, name);
                File.WriteAllBytes(p, Enumerable.Range(0, bytes).Select(i => (byte)(i % 251)).ToArray());
                Files.Add(new VrOwnFile(p, kind));
                return p;
            }

            public Task<VrVideoInfo?> ResolveVideoAsync(string videoId, CancellationToken ct)
            {
                Resolved.Enqueue(videoId);
                var media = MediaFor(videoId);
                return Task.FromResult(media == null ? null : new VrVideoInfo(videoId, "A title", 612.5, 1920, 1080, "1080p", media,
                    new Uri($"https://cdn.hypnotube.com/thumbs/{videoId}.jpg")) { PageUrl = new Uri($"https://hypnotube.com/video/a-{videoId}.html") });
            }

            public VrMediaSettings GetMediaSettings() => new("mixed", true, false);
            public IReadOnlyList<VrOwnFile> GetOwnFiles() => Files.ToList();
            public IReadOnlyList<string> GetActivePhrases() => new[] { "good", " ", "deeper" };
            public string? GetFypStatsJson() => Stats;

            public Task<Uri?> GetPosterUrlAsync(string videoId, CancellationToken ct)
            {
                PosterAsked.Enqueue(videoId);
                return Task.FromResult(PosterFor(videoId));
            }
        }

        /// <summary>A host from before lane POSTER: it does not answer GetPosterUrlAsync (the interface default).</summary>
        protected sealed class OldSources : IVrBridgeSources
        {
            public readonly ConcurrentQueue<string> Resolved = new();
            public Task<VrVideoInfo?> ResolveVideoAsync(string videoId, CancellationToken ct)
            {
                Resolved.Enqueue(videoId);
                return Task.FromResult<VrVideoInfo?>(null);
            }
            public VrMediaSettings GetMediaSettings() => new("local", false, false);
            public IReadOnlyList<VrOwnFile> GetOwnFiles() => Array.Empty<VrOwnFile>();
            public IReadOnlyList<string> GetActivePhrases() => Array.Empty<string>();
            public string? GetFypStatsJson() => null;
        }

        public sealed record Seen(string Host, string? Range, Uri? Referrer, string UserAgent);

        protected sealed class FakeUpstream : HttpMessageHandler
        {
            public readonly ConcurrentQueue<Seen> Requests = new();
            public bool ForbidFirst;
            public Uri? RedirectTo;
            /// <summary>Lane POSTER: the catalogue thumbnail host answers a redirect here, or this status.</summary>
            public Uri? PosterRedirectTo;
            public HttpStatusCode? PosterStatus;
            private int _count;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                var u = request.RequestUri!;
                var range = request.Headers.TryGetValues("Range", out var rv) ? string.Join(",", rv) : null;
                Requests.Enqueue(new Seen(u.Host, range, request.Headers.Referrer, request.Headers.UserAgent.ToString()));
                if (ForbidFirst && Interlocked.Increment(ref _count) == 1) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
                if (RedirectTo != null && u.Host == "media.hypnotube.com")
                {
                    var red = new HttpResponseMessage(HttpStatusCode.Found);
                    red.Headers.Location = RedirectTo;
                    return Task.FromResult(red);
                }
                if (u.Host.StartsWith("thumbs."))
                {
                    if (PosterRedirectTo != null)
                    {
                        var red = new HttpResponseMessage(HttpStatusCode.Found);
                        red.Headers.Location = PosterRedirectTo;
                        return Task.FromResult(red);
                    }
                    if (PosterStatus != null) return Task.FromResult(new HttpResponseMessage(PosterStatus.Value));
                }
                var data = Enumerable.Range(0, 1000).Select(i => (byte)i).ToArray();
                var poster = u.Host.StartsWith("cdn.") || u.Host.StartsWith("thumbs.");
                HttpResponseMessage res;
                if (range == "bytes=10-19")
                {
                    res = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(data, 10, 10) };
                    res.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(10, 19, 1000);
                }
                else res = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
                res.Content.Headers.ContentType = new(poster ? "image/jpeg" : "video/mp4");
                return Task.FromResult(res);
            }
        }
    }
}
