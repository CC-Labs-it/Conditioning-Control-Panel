using System.IO;
using System.Net.Http;
using System.Threading;

namespace CCP.Core.Vr
{
    // Lane POSTER (2026-12-10): the headset's level picker asks /__cut/poster/<id> for every card on a page. A poster used
    // to RESOLVE the video, i.e. open that video's HypnoTube page in the app's browser and read it, one page per card
    // (24 cards = 24 page loads, ads included, each cancelling the last). A poster now comes from the catalogue thumbnail
    // the app already knows (IVrBridgeSources.GetPosterUrlAsync), fetched here with the app's honest user agent and no
    // referrer, and kept in memory under a small cap. The only other source is the poster of a video already resolved
    // (the one playing). A poster request never starts a resolve.
    public sealed partial class VrBridge
    {
        /// <summary>Pictures kept in memory, and their total bytes; the oldest go first.</summary>
        internal const int PosterKeep = 64;
        internal const long PosterKeepBytes = 16L * 1024 * 1024;
        /// <summary>A thumbnail bigger than this is refused (a catalogue thumbnail is tens of kilobytes).</summary>
        internal const int PosterMaxBytes = 2 * 1024 * 1024;
        internal static readonly TimeSpan PosterFetchTimeout = TimeSpan.FromSeconds(30);
        internal static readonly TimeSpan PosterKeptFor = TimeSpan.FromHours(4);
        private const string PosterAccept = "image/avif,image/webp,image/*,*/*;q=0.8";

        private sealed record PosterPicture(byte[] Data, string ContentType, DateTime At);
        private enum PosterMiss { None, NoPoster, Upstream }

        private readonly object _posterLock = new();
        private readonly Dictionary<string, PosterPicture> _posters = new(StringComparer.Ordinal);
        private readonly LinkedList<string> _posterOrder = new();   // oldest first
        private readonly Dictionary<string, Task<(PosterPicture? Pic, PosterMiss Miss)>> _posterInflight = new(StringComparer.Ordinal);
        private long _posterKeptBytes;

        /// <summary>Pictures in memory now (tests).</summary>
        internal int PostersKept { get { lock (_posterLock) return _posters.Count; } }

        /// <summary>/__cut/poster/&lt;id&gt;: the picture from memory, else fetched once (requests for the same id share one
        /// fetch). 404 when the app knows no thumbnail for the id, 502 when the thumbnail's host failed.</summary>
        private async Task<bool> PosterAsync(VrHttpConnection http, List<KeyValuePair<string, string>> headers, string id,
                                             bool keep, CancellationToken ct)
        {
            Interlocked.Increment(ref Stats.posterRequests);
            (PosterPicture? Pic, PosterMiss Miss) got;
            try { got = await PosterOfAsync(id).WaitAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { got = (null, PosterMiss.Upstream); }
            if (got.Pic == null)
            {
                if (got.Miss == PosterMiss.Upstream) Interlocked.Increment(ref Stats.upstreamErrors);
                return got.Miss == PosterMiss.Upstream
                    ? await SendJsonAsync(http, 502, headers, Error("poster unavailable"), keep, ct).ConfigureAwait(false)
                    : await SendJsonAsync(http, 404, headers, Error("no poster"), keep, ct).ConfigureAwait(false);
            }
            headers.Add(new("Content-Type", got.Pic.ContentType));
            await http.WriteHeadAsync(200, headers, got.Pic.Data.Length, keep, ct).ConfigureAwait(false);
            await http.Stream.WriteAsync(got.Pic.Data, ct).ConfigureAwait(false);
            await http.Stream.FlushAsync(ct).ConfigureAwait(false);
            Interlocked.Add(ref Stats.posterBytes, got.Pic.Data.Length);
            return keep;
        }

        private Task<(PosterPicture? Pic, PosterMiss Miss)> PosterOfAsync(string id)
        {
            lock (_posterLock)
            {
                if (_posters.TryGetValue(id, out var kept))
                {
                    if (DateTime.UtcNow - kept.At <= PosterKeptFor) return Task.FromResult<(PosterPicture?, PosterMiss)>((kept, PosterMiss.None));
                    ForgetPoster(id);
                }
                if (_posterInflight.TryGetValue(id, out var running)) return running;
                var t = RunPosterFetchAsync(id);
                _posterInflight[id] = t;
                return t;
            }
        }

        private async Task<(PosterPicture? Pic, PosterMiss Miss)> RunPosterFetchAsync(string id)
        {
            await Task.Yield();   // the in-flight entry is in place before this can finish and remove it
            try
            {
                using var t = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                t.CancelAfter(PosterFetchTimeout);

                // 1. the catalogue thumbnail the app knows (never a HypnoTube page)
                Uri? url = null;
                try { url = await _sources.GetPosterUrlAsync(id, t.Token).ConfigureAwait(false); }
                catch { url = null; }
                Func<Uri, bool>? allowed = null;
                if (url != null && VrBridgeRules.IsAllowedPosterUrl(url))
                {
                    var host = url.IdnHost;
                    allowed = u => VrBridgeRules.IsSamePosterHost(u, host);
                }
                else
                {
                    // 2. the poster of a video already resolved (the one playing), from its held page read; never a new read
                    url = null;
                    Held? held;
                    lock (_resolveLock) _held.TryGetValue(id, out held);
                    if (held != null && DateTime.UtcNow - held.At <= HeldFor && VrBridgeRules.IsAllowedUpstream(held.Info.PosterUrl))
                        url = held.Info.PosterUrl;
                }
                if (url == null) return (null, PosterMiss.NoPoster);

                Interlocked.Increment(ref Stats.posterFetches);
                using var up = await SendUpstreamAsync(url, null, PosterAccept, t.Token, allowed).ConfigureAwait(false);
                if (up == null || !up.IsSuccessStatusCode) return (null, PosterMiss.Upstream);
                var type = up.Content.Headers.ContentType?.MediaType;
                if (type == null || !type.StartsWith("image/", StringComparison.OrdinalIgnoreCase) || type.Length > 64)
                    return (null, PosterMiss.Upstream);
                if (up.Content.Headers.ContentLength is long declared && declared > PosterMaxBytes) return (null, PosterMiss.Upstream);

                await using var body = await up.Content.ReadAsStreamAsync(t.Token).ConfigureAwait(false);
                using var ms = new MemoryStream();
                var buf = new byte[16384];
                while (true)
                {
                    int n = await body.ReadAsync(buf, t.Token).ConfigureAwait(false);
                    if (n <= 0) break;
                    if (ms.Length + n > PosterMaxBytes) return (null, PosterMiss.Upstream);
                    ms.Write(buf, 0, n);
                }
                if (ms.Length == 0) return (null, PosterMiss.Upstream);
                var pic = new PosterPicture(ms.ToArray(), type.ToLowerInvariant(), DateTime.UtcNow);
                KeepPoster(id, pic);
                return (pic, PosterMiss.None);
            }
            catch { return (null, PosterMiss.Upstream); }
            finally
            {
                lock (_posterLock) _posterInflight.Remove(id);
            }
        }

        private void KeepPoster(string id, PosterPicture pic)
        {
            lock (_posterLock)
            {
                ForgetPoster(id);
                _posters[id] = pic;
                _posterOrder.AddLast(id);
                _posterKeptBytes += pic.Data.Length;
                while ((_posters.Count > PosterKeep || _posterKeptBytes > PosterKeepBytes) && _posterOrder.First != null)
                    ForgetPoster(_posterOrder.First.Value);
            }
        }

        /// <summary>Caller holds <see cref="_posterLock"/>.</summary>
        private void ForgetPoster(string id)
        {
            if (!_posters.Remove(id, out var old)) return;
            _posterOrder.Remove(id);
            _posterKeptBytes -= old.Data.Length;
        }
    }
}
