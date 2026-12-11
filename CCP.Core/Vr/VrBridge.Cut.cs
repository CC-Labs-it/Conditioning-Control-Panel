using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace CCP.Core.Vr
{
    public sealed partial class VrBridge
    {
        internal static readonly TimeSpan ResolveTimeout = TimeSpan.FromSeconds(60);
        internal static readonly TimeSpan HeldFor = TimeSpan.FromHours(4);       // serve-cut HELD_MS
        internal static readonly TimeSpan UpstreamHeadTimeout = TimeSpan.FromSeconds(20);
        internal const int MaxRedirects = 3;

        private static readonly Regex PassPath = new(@"^/__cut/(media|poster)/(\d{1,9})$", RegexOptions.CultureInvariant);

        private sealed record Held(VrVideoInfo Info, DateTime At);
        private readonly Dictionary<string, Held> _held = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Task<Held?>> _inflight = new(StringComparer.Ordinal);
        private readonly object _resolveLock = new();
        private readonly SemaphoreSlim _resolveGate = new(1, 1);   // one page open in the app's browser at a time
        // ids resolved ahead at send time (lane PCUX): the headset's first resolve of one is answered from the held page read
        private readonly Dictionary<string, DateTime> _ahead = new(StringComparer.Ordinal);
        /// <summary>How long a resolve made ahead at send time answers the headset's first resolve (the intent's life).</summary>
        internal static readonly TimeSpan AheadFor = TimeSpan.FromMinutes(10);

        /// <summary>Lane PCUX: the host resolves a video at SEND time (the HypnoTube page opens visible and muted on the PC
        /// then), and the bridge keeps that answer so the headset's first resolve of the id is answered at once instead of
        /// reading the page again. True when the page gave an address on HypnoTube.</summary>
        public async Task<bool> ResolveAheadAsync(string videoId, CancellationToken ct = default)
        {
            var id = VrBridgeRules.VideoIdOf(videoId);
            if (id == null) return false;
            var held = await ResolveAsync(id).WaitAsync(ct).ConfigureAwait(false);
            if (held == null) return false;
            lock (_resolveLock) _ahead[id] = DateTime.UtcNow;
            return true;
        }

        /// <summary>The held answer for an id resolved ahead and not yet asked for (taken once), or null.</summary>
        private Held? TakeAhead(string id)
        {
            lock (_resolveLock)
            {
                if (!_ahead.Remove(id, out var at) || DateTime.UtcNow - at > AheadFor) return null;
                return _held.TryGetValue(id, out var held) ? held : null;
            }
        }
        // ---------------------------------------------------------------- resolve ---------------------------------
        /// <summary>One resolve per id at a time, one page open at a time; the answer is held (memory only) for the
        /// pass-through. Null when the host could not read the page or gave an address off HypnoTube.</summary>
        private Task<Held?> ResolveAsync(string id)
        {
            lock (_resolveLock)
            {
                if (_inflight.TryGetValue(id, out var running)) return running;
                var t = RunResolveAsync(id);
                _inflight[id] = t;
                return t;
            }
        }

        private async Task<Held?> RunResolveAsync(string id)
        {
            await Task.Yield();   // the in-flight entry is in place before this can finish and remove it
            try
            {
                await _resolveGate.WaitAsync(_cts.Token).ConfigureAwait(false);
                try
                {
                    using var t = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                    t.CancelAfter(ResolveTimeout);
                    VrVideoInfo? info;
                    try { info = await _sources.ResolveVideoAsync(id, t.Token).ConfigureAwait(false); }
                    catch { info = null; }
                    if (info == null || !VrBridgeRules.IsAllowedUpstream(info.MediaUrl))
                    {
                        Interlocked.Increment(ref Stats.resolveFailures);
                        return null;
                    }
                    if (info.PosterUrl != null && !VrBridgeRules.IsAllowedUpstream(info.PosterUrl)) info = info with { PosterUrl = null };
                    var held = new Held(info, DateTime.UtcNow);
                    lock (_resolveLock) _held[id] = held;
                    return held;
                }
                finally { _resolveGate.Release(); }
            }
            catch (OperationCanceledException) { return null; }
            finally
            {
                lock (_resolveLock) _inflight.Remove(id);
            }
        }

        private async Task<bool> ResolveRouteAsync(VrHttpConnection http, VrHttpRequest req, List<KeyValuePair<string, string>> headers,
                                                   bool keep, CancellationToken ct)
        {
            // ?id= as the brief names it; ?u= (a page address or an id) as serve-cut takes it
            var id = VrBridgeRules.VideoIdOf(req.QueryValue("id") ?? req.QueryValue("u"));
            if (id == null)
            {
                Interlocked.Increment(ref Stats.refused);
                return await SendJsonAsync(http, 400, headers, Error("not a HypnoTube video address or id"), keep, ct).ConfigureAwait(false);
            }
            var held = TakeAhead(id) ?? await ResolveAsync(id).ConfigureAwait(false);
            if (held == null) return await SendJsonAsync(http, 502, headers, Error("resolve failed"), keep, ct).ConfigureAwait(false);
            Interlocked.Increment(ref Stats.resolves);
            return await SendJsonAsync(http, 200, headers, ResolveJson(id, held.Info), keep, ct).ConfigureAwait(false);
        }

        /// <summary>serve-cut's resolve answer: { id, title, pageUrl, duration, width, height, label, poster, media },
        /// poster and media this bridge's own paths; unknown numbers are null.</summary>
        internal static byte[] ResolveJson(string id, VrVideoInfo info)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("id", id);
                if (string.IsNullOrWhiteSpace(info.Title)) w.WriteNull("title"); else w.WriteString("title", info.Title);
                if (info.PageUrl != null && VrBridgeRules.IsAllowedUpstream(info.PageUrl)) w.WriteString("pageUrl", info.PageUrl.AbsoluteUri);
                else w.WriteNull("pageUrl");
                if (info.DurationS > 0 && double.IsFinite(info.DurationS)) w.WriteNumber("duration", info.DurationS); else w.WriteNull("duration");
                if (info.Width > 0) w.WriteNumber("width", info.Width); else w.WriteNull("width");
                if (info.Height > 0) w.WriteNumber("height", info.Height); else w.WriteNull("height");
                if (string.IsNullOrWhiteSpace(info.Label)) w.WriteNull("label"); else w.WriteString("label", info.Label);
                if (info.PosterUrl != null) w.WriteString("poster", "/__cut/poster/" + id); else w.WriteNull("poster");
                w.WriteString("media", "/__cut/media/" + id);
                w.WriteEndObject();
            }
            return ms.ToArray();
        }

        // ---------------------------------------------------------------- pass-through ----------------------------
        private static readonly string[] PassedHeaders = { "Content-Type", "Content-Range", "Accept-Ranges", "Last-Modified", "ETag" };

        /// <summary>/__cut/media/&lt;id&gt;: the address the open page gave, streamed, never stored. Range passed on, no
        /// referrer, the app's user agent; a 403 or 410 (the signed link ran out) resolves the page once more and tries
        /// again. /__cut/poster/&lt;id&gt; goes to <see cref="PosterAsync"/> and never resolves (lane POSTER).</summary>
        private async Task<bool> PassAsync(VrHttpConnection http, VrHttpRequest req, List<KeyValuePair<string, string>> headers,
                                           string id, bool media, bool keep, CancellationToken ct)
        {
            if (!media) return await PosterAsync(http, headers, id, keep, ct).ConfigureAwait(false);
            Interlocked.Increment(ref Stats.mediaRequests);
            var range = media ? VrBridgeRules.CleanRange(req.Header("Range")) : null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                Held? held;
                lock (_resolveLock) _held.TryGetValue(id, out held);
                if (held == null || attempt > 0 || DateTime.UtcNow - held.At > HeldFor) held = await ResolveAsync(id).ConfigureAwait(false);
                if (held == null) return await SendJsonAsync(http, 502, headers, Error("resolve failed"), keep, ct).ConfigureAwait(false);
                var url = media ? held.Info.MediaUrl : held.Info.PosterUrl;
                if (url == null) return await SendJsonAsync(http, 404, headers, Error(media ? "no media" : "no poster"), keep, ct).ConfigureAwait(false);

                HttpResponseMessage? up;
                try { up = await SendUpstreamAsync(url, range, media ? "*/*" : "image/avif,image/webp,image/*,*/*;q=0.8", ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { up = null; }
                if (up == null)
                {
                    Interlocked.Increment(ref Stats.upstreamErrors);
                    await http.WriteHeadAsync(502, headers, 0, keep, ct).ConfigureAwait(false);
                    return keep;
                }
                using (up)
                {
                    int code = (int)up.StatusCode;
                    if ((code == 403 || code == 410) && attempt == 0)
                    {
                        Interlocked.Increment(ref Stats.upstreamRetries);
                        continue;
                    }
                    foreach (var name in PassedHeaders)
                    {
                        var v = HeaderOf(up, name);
                        if (v != null) headers.Add(new(name, v));
                    }
                    if (media && HeaderOf(up, "Accept-Ranges") == null) headers.Add(new("Accept-Ranges", "bytes"));
                    long? len = up.Content.Headers.ContentLength;
                    bool stillKeep = keep && len.HasValue;
                    await http.WriteHeadAsync(code, headers, len, stillKeep, ct).ConfigureAwait(false);
                    await using var body = await up.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    var buf = new byte[81920];
                    long sent = 0;
                    while (true)
                    {
                        int n = await body.ReadAsync(buf, ct).ConfigureAwait(false);
                        if (n <= 0) break;
                        await http.Stream.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                        sent += n;
                        Interlocked.Add(ref media ? ref Stats.mediaBytes : ref Stats.posterBytes, n);
                    }
                    await http.Stream.FlushAsync(ct).ConfigureAwait(false);
                    return stillKeep && sent == len!.Value;
                }
            }
            Interlocked.Increment(ref Stats.upstreamErrors);
            return await SendJsonAsync(http, 502, headers, Error("refused upstream"), keep, ct).ConfigureAwait(false);
        }

        private static string? HeaderOf(HttpResponseMessage r, string name)
        {
            if (r.Headers.TryGetValues(name, out var a)) return string.Join(", ", a);
            if (r.Content.Headers.TryGetValues(name, out var b)) return string.Join(", ", b);
            return null;
        }

        /// <summary>One GET to an allowed host; redirects followed only to allowed hosts, at most three. Answers the
        /// response with its headers read (the body still streaming), or null when refused. <paramref name="allowed"/>
        /// replaces the HypnoTube rule for every hop (lane POSTER: a catalogue thumbnail stays on its own host).</summary>
        internal async Task<HttpResponseMessage?> SendUpstreamAsync(Uri url, string? range, string accept, CancellationToken ct,
                                                                    Func<Uri, bool>? allowed = null)
        {
            allowed ??= VrBridgeRules.IsAllowedUpstream;
            for (int hop = 0; hop <= MaxRedirects; hop++)
            {
                if (!allowed(url)) return null;
                using var msg = new HttpRequestMessage(HttpMethod.Get, url);
                if (!string.IsNullOrWhiteSpace(_options.UserAgent)) msg.Headers.TryAddWithoutValidation("User-Agent", _options.UserAgent);
                msg.Headers.TryAddWithoutValidation("Accept", accept);
                msg.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
                msg.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
                if (range != null) msg.Headers.TryAddWithoutValidation("Range", range);
                using var head = CancellationTokenSource.CreateLinkedTokenSource(ct);
                head.CancelAfter(UpstreamHeadTimeout);
                var res = await _http.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, head.Token).ConfigureAwait(false);
                int code = (int)res.StatusCode;
                if (code >= 300 && code < 400 && res.Headers.Location != null)
                {
                    var next = res.Headers.Location.IsAbsoluteUri ? res.Headers.Location : new Uri(url, res.Headers.Location);
                    res.Dispose();
                    url = next;
                    continue;
                }
                return res;
            }
            return null;
        }
    }
}
