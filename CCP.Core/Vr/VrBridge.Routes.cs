using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace CCP.Core.Vr
{
    public sealed partial class VrBridge
    {
        /// <summary>The routes /__bridge/hello lists (the page's connect check).</summary>
        public static readonly IReadOnlyList<string> Routes = new[]
        {
            "/__bridge/hello", "/__bridge/accept", "/__cut/resolve", "/__cut/media/", "/__cut/poster/",
            "/__media/manifest.json", "/__media/own/", "/__dome/subliminals.json", "/__dome/fyp_stats.json",
        };

        private VrOwnLibrary? _library;
        private DateTime _libraryAt;
        private readonly SemaphoreSlim _libraryGate = new(1, 1);

        /// <summary>Answers one request; true when the connection may carry the next one.</summary>
        private async Task<bool> HandleAsync(VrHttpConnection http, VrHttpRequest req, CancellationToken ct)
        {
            Interlocked.Increment(ref Stats.requests);
            bool keep = req.KeepAlive;
            var headers = NoStore();
            headers.Add(new("Vary", "Origin"));
            var originHeader = req.Header("Origin");
            var origin = VrBridgeRules.AllowedOrigin(originHeader, _origins);
            if (origin != null)
            {
                headers.Add(new("Access-Control-Allow-Origin", origin));
                headers.Add(new("Access-Control-Expose-Headers", "Content-Range, Accept-Ranges, Content-Length"));
            }

            if (req.Method == "OPTIONS")
            {
                if (origin != null)
                {
                    headers.Add(new("Access-Control-Allow-Methods", "GET, OPTIONS"));
                    headers.Add(new("Access-Control-Allow-Headers", VrBridgeRules.AllowHeaders(req.Header("Access-Control-Request-Headers"))));
                    headers.Add(new("Access-Control-Max-Age", "600"));
                    if (string.Equals(req.Header("Access-Control-Request-Private-Network"), "true", StringComparison.OrdinalIgnoreCase))
                        headers.Add(new("Access-Control-Allow-Private-Network", "true"));
                }
                await http.WriteHeadAsync(204, headers, 0, keep, ct).ConfigureAwait(false);
                return keep;
            }
            if (req.Method != "GET")
            {
                headers.Add(new("Allow", "GET, OPTIONS"));
                await http.WriteHeadAsync(405, headers, 0, keep, ct).ConfigureAwait(false);
                return keep;
            }
            // an Origin header that is not on the list is another site's page: refused whatever it carries
            if (originHeader != null && origin == null)
            {
                Interlocked.Increment(ref Stats.refused);
                await http.WriteHeadAsync(403, headers, 0, keep, ct).ConfigureAwait(false);
                return keep;
            }
            if (!VrBridgeRules.TokenMatches(Token, VrBridgeRules.TokenOf(req.Header("Authorization"), req.QueryValue("t"))))
            {
                Interlocked.Increment(ref Stats.unauthorized);
                await http.WriteHeadAsync(401, headers, 0, keep, ct).ConfigureAwait(false);
                return keep;
            }

            switch (req.Path)
            {
                case "/__bridge/hello":
                    Interlocked.Increment(ref Stats.hellos);
                    return await SendJsonAsync(http, 200, headers, Hello(), keep, ct).ConfigureAwait(false);
                case "/__bridge/accept": return await SendAcceptAsync(http, req, headers, keep, ct).ConfigureAwait(false);
                case "/__cut/resolve": return await ResolveRouteAsync(http, req, headers, keep, ct).ConfigureAwait(false);
                case "/__media/manifest.json": return await ManifestAsync(http, headers, keep, ct).ConfigureAwait(false);
                case "/__dome/subliminals.json": return await PhrasesAsync(http, headers, keep, ct).ConfigureAwait(false);
                case "/__dome/fyp_stats.json": return await FypStatsAsync(http, headers, keep, ct).ConfigureAwait(false);
            }
            var pm = PassPath.Match(req.Path);
            if (pm.Success) return await PassAsync(http, req, headers, pm.Groups[2].Value, pm.Groups[1].Value == "media", keep, ct).ConfigureAwait(false);
            var ownId = VrBridgeRules.OwnIdOfPath(req.Path);
            if (ownId != null) return await OwnFileAsync(http, req, headers, ownId, keep, ct).ConfigureAwait(false);

            Interlocked.Increment(ref Stats.notFound);
            return await SendJsonAsync(http, 404, headers, Error("no such route"), keep, ct).ConfigureAwait(false);
        }

        // ---------------------------------------------------------------- small answers ---------------------------
        private byte[] Hello()
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("app", "ccp");
                w.WriteString("version", _version);
                w.WriteStartArray("routes");
                foreach (var r in Routes) w.WriteStringValue(r);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            return ms.ToArray();
        }

        private static byte[] Error(string text) => JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["error"] = text });

        private static async Task<bool> SendJsonAsync(VrHttpConnection http, int status, List<KeyValuePair<string, string>> headers,
                                                      byte[] body, bool keep, CancellationToken ct)
        {
            headers.Add(new("Content-Type", "application/json; charset=utf-8"));
            await http.WriteHeadAsync(status, headers, body.Length, keep, ct).ConfigureAwait(false);
            await http.Stream.WriteAsync(body, ct).ConfigureAwait(false);
            await http.Stream.FlushAsync(ct).ConfigureAwait(false);
            return keep;
        }

        // Words on the accept page are PROPOSALS for the owner (lane CORE report; the auto-return words lane PCUX).
        internal const string AcceptHeading = "The CCP app on this PC is connected";
        internal const string AcceptLine = "This page goes back to the hypnodrome by itself in a moment, and the button below does the same if the page stays here.";
        internal const string AcceptLineNoReturn = "Press back in the headset browser to return to the hypnodrome.";
        internal const string AcceptLink = "Back to the hypnodrome";

        /// <summary>How long the accept page stays before it goes back by itself (lane PCUX: "about 1.5 s").</summary>
        internal const int AcceptReturnMs = 1500;
        /// <summary>The meta refresh that backs the script up, in whole seconds.</summary>
        internal const int AcceptFallbackSeconds = 3;

        /// <summary>The accept page (lane PCUX, BRIEF-UX): the certificate was just trusted, so the page goes back to the
        /// headset page by itself after <see cref="AcceptReturnMs"/> with <c>bridgeok=1</c> added to the return address,
        /// and that page connects on its own. The link stays as the fallback; a meta refresh backs the script up.</summary>
        private async Task<bool> SendAcceptAsync(VrHttpConnection http, VrHttpRequest req, List<KeyValuePair<string, string>> headers,
                                                 bool keep, CancellationToken ct)
        {
            Interlocked.Increment(ref Stats.accepts);
            var back = VrBridgeRules.ReturnUrl(req.QueryValue("return"), _origins);
            var nonce = back == null ? null : VrBridgeRules.NewToken();
            var body = Encoding.UTF8.GetBytes(AcceptHtml(back, nonce));
            headers.Add(new("Content-Type", "text/html; charset=utf-8"));
            var script = nonce == null ? "" : $"; script-src 'nonce-{nonce}'";
            headers.Add(new("Content-Security-Policy", $"default-src 'none'; style-src 'unsafe-inline'{script}; base-uri 'none'; form-action 'none'"));
            headers.Add(new("Referrer-Policy", "no-referrer"));
            await http.WriteHeadAsync(200, headers, body.Length, keep, ct).ConfigureAwait(false);
            await http.Stream.WriteAsync(body, ct).ConfigureAwait(false);
            await http.Stream.FlushAsync(ct).ConfigureAwait(false);
            return keep;
        }

        /// <summary>The accept page's HTML. With a return address: the marked address (<c>bridgeok=1</c>) behind a timed
        /// <c>location.replace</c> under <paramref name="nonce"/>, a meta refresh and the link. Without one: the press-back line.</summary>
        internal static string AcceptHtml(Uri? back, string? nonce)
        {
            var marked = back == null ? null : VrBridgeRules.WithBridgeOk(back);
            var href = marked == null ? null : WebUtility.HtmlEncode(marked.AbsoluteUri);
            var head = new StringBuilder("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\">")
                .Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>CCP app connected</title>");
            if (href != null) head.Append($"<meta http-equiv=\"refresh\" content=\"{AcceptFallbackSeconds};url={href}\">");
            head.Append("<style>body{margin:0;min-height:100vh;display:flex;align-items:center;justify-content:center;")
                .Append("background:#15121c;color:#f3eef8;font:20px/1.5 system-ui,sans-serif;text-align:center}")
                .Append("main{max-width:32em;padding:2em}a{display:inline-block;margin-top:.5em;padding:.6em 1.2em;border-radius:12px;")
                .Append("background:#f6b6d8;color:#15121c;font-weight:700;text-decoration:none;font-size:1.1em}</style></head><body><main>")
                .Append($"<h1>{AcceptHeading}</h1>");
            if (marked == null) return head.Append($"<p>{AcceptLineNoReturn}</p></main></body></html>").ToString();
            head.Append($"<p>{AcceptLine}</p><p><a href=\"{href}\">{AcceptLink}</a></p></main>");
            if (nonce != null)
            {
                // The address as a JSON string: quotes, angle brackets and slashes escaped, so it cannot close the script.
                var js = JsonSerializer.Serialize(marked.AbsoluteUri);
                head.Append($"<script nonce=\"{nonce}\">setTimeout(function(){{location.replace({js})}},{AcceptReturnMs})</script>");
            }
            return head.Append("</body></html>").ToString();
        }

        private async Task<bool> PhrasesAsync(VrHttpConnection http, List<KeyValuePair<string, string>> headers, bool keep, CancellationToken ct)
        {
            IReadOnlyList<string>? list;
            try { list = await Task.Run(() => _sources.GetActivePhrases(), ct).ConfigureAwait(false); }
            catch { list = null; }
            if (list == null) return await SendJsonAsync(http, 404, headers, Error("no subliminal pool"), keep, ct).ConfigureAwait(false);
            Interlocked.Increment(ref Stats.phrases);
            var body = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string[]>
            {
                ["phrases"] = list.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray(),
            });
            return await SendJsonAsync(http, 200, headers, body, keep, ct).ConfigureAwait(false);
        }

        private async Task<bool> FypStatsAsync(VrHttpConnection http, List<KeyValuePair<string, string>> headers, bool keep, CancellationToken ct)
        {
            string? text;
            try { text = await Task.Run(() => _sources.GetFypStatsJson(), ct).ConfigureAwait(false); }
            catch { text = null; }
            if (!string.IsNullOrWhiteSpace(text))
            {
                try
                {
                    using (JsonDocument.Parse(text)) { }   // only well-formed JSON is handed on, as serve-dome does
                    Interlocked.Increment(ref Stats.fypStats);
                    return await SendJsonAsync(http, 200, headers, Encoding.UTF8.GetBytes(text), keep, ct).ConfigureAwait(false);
                }
                catch (JsonException) { }
            }
            return await SendJsonAsync(http, 404, headers, Error("no stats"), keep, ct).ConfigureAwait(false);
        }

        // ---------------------------------------------------------------- own library ------------------------------
        /// <summary>The own library: the held one, or built again. A manifest always builds it again; an unknown id builds it
        /// again at most every five seconds (a page asking for stale ids cannot make the app walk the folder per request).</summary>
        private async Task<VrOwnLibrary> LibraryAsync(bool rebuild, CancellationToken ct, bool always = false)
        {
            await _libraryGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_library != null && !rebuild) return _library;
                if (!always && _library != null && DateTime.UtcNow - _libraryAt < TimeSpan.FromSeconds(5)) return _library;
                var lib = await Task.Run(() => VrOwnLibrary.Build(_sources.GetOwnFiles(), _sources.GetMediaSettings(), _idKey), ct)
                    .ConfigureAwait(false);
                _library = lib;
                _libraryAt = DateTime.UtcNow;
                return lib;
            }
            finally { _libraryGate.Release(); }
        }

        private async Task<bool> ManifestAsync(VrHttpConnection http, List<KeyValuePair<string, string>> headers, bool keep, CancellationToken ct)
        {
            VrOwnLibrary lib;
            try { lib = await LibraryAsync(rebuild: true, ct, always: true).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch { return await SendJsonAsync(http, 500, headers, Error("manifest failed"), keep, ct).ConfigureAwait(false); }
            Interlocked.Increment(ref Stats.manifests);
            return await SendJsonAsync(http, 200, headers, lib.ManifestJson, keep, ct).ConfigureAwait(false);
        }

        private async Task<bool> OwnFileAsync(VrHttpConnection http, VrHttpRequest req, List<KeyValuePair<string, string>> headers,
                                              string id, bool keep, CancellationToken ct)
        {
            Interlocked.Increment(ref Stats.ownRequests);
            VrOwnLibrary.Entry? entry = null;
            try
            {
                var lib = await LibraryAsync(rebuild: false, ct).ConfigureAwait(false);
                if (!lib.Files.TryGetValue(id, out entry))
                    (await LibraryAsync(rebuild: true, ct).ConfigureAwait(false)).Files.TryGetValue(id, out entry);
            }
            catch (OperationCanceledException) { throw; }
            catch { entry = null; }
            FileStream? fs = null;
            if (entry != null)
            {
                try { fs = new FileStream(entry.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, useAsync: true); }
                catch { fs = null; }
            }
            if (fs == null)
            {
                Interlocked.Increment(ref Stats.notFound);
                return await SendJsonAsync(http, 404, headers, Error("no such file"), keep, ct).ConfigureAwait(false);
            }
            await using (fs)
            {
                long len = fs.Length;
                long cap = entry!.Kind == VrOwnKind.Image ? VrBridgeRules.MaxImageBytes : VrBridgeRules.MaxVideoBytes;
                if (len <= 0 || len > cap)
                {
                    Interlocked.Increment(ref Stats.notFound);
                    return await SendJsonAsync(http, 404, headers, Error("no such file"), keep, ct).ConfigureAwait(false);
                }
                headers.Add(new("Accept-Ranges", "bytes"));
                var kind = VrBridgeRules.ParseRange(req.Header("Range"), len, out long start, out long end);
                if (kind == VrBridgeRules.RangeKind.Unsatisfiable)
                {
                    headers.Add(new("Content-Range", $"bytes */{len}"));
                    await http.WriteHeadAsync(416, headers, 0, keep, ct).ConfigureAwait(false);
                    return keep;
                }
                headers.Add(new("Content-Type", VrBridgeRules.ContentType(entry.Ext)));
                if (kind == VrBridgeRules.RangeKind.Partial) headers.Add(new("Content-Range", $"bytes {start}-{end}/{len}"));
                long count = end - start + 1;
                await http.WriteHeadAsync(kind == VrBridgeRules.RangeKind.Partial ? 206 : 200, headers, count, keep, ct).ConfigureAwait(false);
                fs.Seek(start, SeekOrigin.Begin);
                var buf = new byte[65536];
                long left = count;
                while (left > 0)
                {
                    int n = await fs.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, left)), ct).ConfigureAwait(false);
                    if (n <= 0) return false;   // the file shrank under us: the length promised cannot be kept
                    await http.Stream.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    left -= n;
                    Interlocked.Add(ref Stats.ownBytes, n);
                }
                await http.Stream.FlushAsync(ct).ConfigureAwait(false);
                return keep;
            }
        }
    }
}
